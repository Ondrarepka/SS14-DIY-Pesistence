using Content.Server.Atmos.EntitySystems;
using Content.Server.Atmos.Monitor.Systems;
using Content.Server.Atmos.Piping.Unary.Components;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.EntitySystems;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Administration.Logs;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Monitor;
using Content.Shared.Atmos.Piping.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Atmos.Piping.Unary.Visuals;
using Content.Shared.Audio;
using Content.Shared.Database;
using Content.Shared.DeviceNetwork;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.DeviceNetwork.Events;
using Content.Shared.Labels.Components;
using Content.Shared.Power;
using Content.Shared.Tools.Systems;
using JetBrains.Annotations;
using Robust.Server.GameObjects;

namespace Content.Server.Atmos.Piping.Unary.EntitySystems
{
    [UsedImplicitly]
    public sealed partial class GasVentScrubberSystem : EntitySystem
    {
        [Dependency] private ISharedAdminLogManager _adminLogger = default!;
        [Dependency] private AtmosphereSystem _atmosphereSystem = default!;
        [Dependency] private DeviceNetworkSystem _deviceNetSystem = default!;
        [Dependency] private NodeContainerSystem _nodeContainer = default!;
        [Dependency] private SharedAmbientSoundSystem _ambientSoundSystem = default!;
        [Dependency] private TransformSystem _transformSystem = default!;
        [Dependency] private SharedAppearanceSystem _appearance = default!;
        [Dependency] private WeldableSystem _weldable = default!;
        [Dependency] private PowerReceiverSystem _powerReceiverSystem = default!;
        [Dependency] private WearSystem _wear = default!;

        // How many moles actually filtered into the outlet pipe in one update counts as "full load" for
        // wear purposes. Lowered from the original 50f (final review finding C1): now that wear is
        // credited from the outlet pipe's actual gain (not the raw tile sample drawn, most of which is
        // unfiltered gas merged straight back - see Scrub() below), realistic sustained heavy filtering
        // (e.g. a tile saturated with a filtered gas) moves on the order of a few moles per update, not
        // tens, so 50f would never be reachable and a genuinely overloaded scrubber would show near-zero
        // wear.
        private const float MaxWearLoadMoles = 5f;

        public override void Initialize()
        {
            base.Initialize();

            SubscribeLocalEvent<GasVentScrubberComponent, AtmosDeviceUpdateEvent>(OnVentScrubberUpdated);
            SubscribeLocalEvent<GasVentScrubberComponent, MachineWearFailureEvent>(OnWearFailure);
            SubscribeLocalEvent<GasVentScrubberComponent, AtmosDeviceEnabledEvent>(OnVentScrubberEnterAtmosphere);
            SubscribeLocalEvent<GasVentScrubberComponent, AtmosDeviceDisabledEvent>(OnVentScrubberLeaveAtmosphere);
            SubscribeLocalEvent<GasVentScrubberComponent, AtmosAlarmEvent>(OnAtmosAlarm);
            SubscribeLocalEvent<GasVentScrubberComponent, PowerChangedEvent>(OnPowerChanged);
            SubscribeLocalEvent<GasVentScrubberComponent, DeviceNetworkPacketEvent>(OnPacketRecv);
            SubscribeLocalEvent<GasVentScrubberComponent, WeldableChangedEvent>(OnWeldChanged);
        }

        private void OnVentScrubberUpdated(EntityUid uid, GasVentScrubberComponent scrubber, ref AtmosDeviceUpdateEvent args)
        {
            if (TryComp<WearComponent>(uid, out var wear) && wear.IsFailed)
                return;

            if (_weldable.IsWelded(uid))
                return;

            var timeDelta = args.dt;

            if (!_powerReceiverSystem.IsPowered(uid))
                return;

            if (!scrubber.Enabled || !_nodeContainer.TryGetNode(uid, scrubber.OutletName, out PipeNode? outlet))
                return;

            if (args.Grid is not { } grid)
                return;

            var position = _transformSystem.GetGridTilePositionOrDefault(uid);
            var environment = _atmosphereSystem.GetTileMixture(grid, args.Map, position, true);

            var transferMoles = Scrub(timeDelta, scrubber, environment, outlet);
            _wear.AddWear(uid, Math.Clamp(transferMoles / MaxWearLoadMoles, 0f, 1f), timeDelta, wear);

            if (!scrubber.WideNet)
                return;

            // Scrub adjacent tiles too.
            var enumerator = _atmosphereSystem.GetAdjacentTileMixtures(grid, position, false, true);
            while (enumerator.MoveNext(out var adjacent))
            {
                Scrub(timeDelta, scrubber, adjacent, outlet);
            }
        }

        /// <summary>
        /// On a wear failure, blows a quarter of the connected outlet pipe's gas straight into the
        /// environment as a one-off burst, distinct from the scrubber's normal regulated transfer.
        /// </summary>
        private void OnWearFailure(Entity<GasVentScrubberComponent> ent, ref MachineWearFailureEvent args)
        {
            if (!_nodeContainer.TryGetNode(ent.Owner, ent.Comp.OutletName, out PipeNode? outlet))
                return;

            if (_atmosphereSystem.GetContainingMixture(ent.Owner, true, true) is not { } environment)
                return;

            _atmosphereSystem.Merge(environment, outlet.Air.Remove(outlet.Air.TotalMoles * 0.25f));
        }

        private void OnVentScrubberLeaveAtmosphere(EntityUid uid, GasVentScrubberComponent component,
            AtmosDeviceDisabledEvent args) => UpdateState(uid, component);

        private void OnVentScrubberEnterAtmosphere(EntityUid uid, GasVentScrubberComponent component,
            AtmosDeviceEnabledEvent args) => UpdateState(uid, component);

        /// <summary>
        /// Scrubs a tile and returns how many moles were actually credited to the outlet pipe by it, for
        /// wear purposes. This is the outlet's TotalMoles gain, not the raw tile sample drawn - most of
        /// a Scrubbing-mode draw is unfiltered gas merged straight back into the tile and represents no
        /// real work done by the machine (final review finding C1).
        /// </summary>
        private float Scrub(float timeDelta, GasVentScrubberComponent scrubber, GasMixture? tile, PipeNode outlet)
        {
            if (tile == null)
                return 0f;

            var outletMolesBefore = outlet.Air.TotalMoles;

            var scrubbed = Scrub(timeDelta, scrubber.TransferRate * _atmosphereSystem.PumpSpeedup(), scrubber.PumpDirection, scrubber.FilterGases, scrubber.FilterGasLimits, tile, outlet.Air); // Persistence: Add scrubber.FilterGasLimits

            // The outlet may have been too pressurized (or the tile too empty) to actually scrub anything;
            // don't credit wear for gas that never moved.
            if (!scrubbed)
                return 0f;

            return MathF.Max(0f, outlet.Air.TotalMoles - outletMolesBefore);
        }

        /// <summary>
        /// True if we were able to scrub, false if we were not.
        /// </summary>
        public bool Scrub(float timeDelta, float transferRate, ScrubberPumpDirection mode, HashSet<Gas> filterGases, Dictionary<Gas, float> filterLimits, GasMixture? tile, GasMixture destination) // Persistence: Add Dictionary<Gas, float> filterLimits
        {
            // Cannot scrub if tile is null or air-blocked.
            if (tile == null
                || destination.Pressure >= 50 * Atmospherics.OneAtmosphere) // Cannot scrub if pressure too high.
            {
                return false;
            }

            // Take a gas sample.
            var ratio = MathF.Min(1f, timeDelta * transferRate / tile.Volume);
            var removed = tile.RemoveRatio(ratio);

            // Nothing left to remove from the tile.
            if (MathHelper.CloseToPercent(removed.TotalMoles, 0f))
                return false;

            if (mode == ScrubberPumpDirection.Scrubbing)
            {
                _atmosphereSystem.ScrubInto(removed, destination, filterGases, filterLimits); // Persistence: Add filterLimits

                // Remix the gases.
                _atmosphereSystem.Merge(tile, removed);
            }
            else if (mode == ScrubberPumpDirection.Siphoning)
            {
                _atmosphereSystem.Merge(destination, removed);
            }
            return true;
        }

        private void OnAtmosAlarm(EntityUid uid, GasVentScrubberComponent component, AtmosAlarmEvent args)
        {
            if (args.AlarmType == AtmosAlarmType.Danger)
            {
                component.Enabled = false;
            }
            else if (args.AlarmType == AtmosAlarmType.Normal)
            {
                component.Enabled = true;
            }

            UpdateState(uid, component);
        }

        private void OnPowerChanged(EntityUid uid, GasVentScrubberComponent component, ref PowerChangedEvent args)
        {
            UpdateState(uid, component);
        }

        private void OnPacketRecv(EntityUid uid, GasVentScrubberComponent component, DeviceNetworkPacketEvent args)
        {
            if (!TryComp(uid, out DeviceNetworkComponent? netConn)
                || !args.Data.TryGetValue(DeviceNetworkConstants.Command, out var cmd))
                return;

            var payload = new NetworkPayload();

            switch (cmd)
            {
                case AtmosDeviceNetworkSystem.SyncData:
                    payload.Add(DeviceNetworkConstants.Command, AtmosDeviceNetworkSystem.SyncData);

                    var name = "";
                    if (TryComp<LabelComponent>(uid, out var labelComponent))
                        name = labelComponent.CurrentLabel ?? "";
                    var alarmData = component.ToAirAlarmData();
                    alarmData.Name = name;

                    payload.Add(AtmosDeviceNetworkSystem.SyncData, alarmData);

                    _deviceNetSystem.QueuePacket(uid, args.SenderAddress, payload, device: netConn);

                    return;
                case DeviceNetworkConstants.CmdSetState:
                    if (!args.Data.TryGetValue(DeviceNetworkConstants.CmdSetState, out GasVentScrubberData? setData))
                        break;

                    var previous = component.ToAirAlarmData();

                    if (previous.Enabled != setData.Enabled)
                    {
                        string enabled = setData.Enabled ? "enabled" : "disabled";
                        _adminLogger.Add(LogType.AtmosDeviceSetting, LogImpact.Medium, $"{ToPrettyString(uid)} {enabled}");
                    }

                    // TODO: IgnoreAlarms?

                    if (previous.PumpDirection != setData.PumpDirection)
                        _adminLogger.Add(LogType.AtmosDeviceSetting, LogImpact.Medium, $"{ToPrettyString(uid)} direction changed to {setData.PumpDirection}");

                    // TODO: This is iterating through both sets, it could probably be faster but they're both really small sets anyways
                    foreach (Gas gas in previous.FilterGases)
                        if (!setData.FilterGases.Contains(gas))
                            _adminLogger.Add(LogType.AtmosDeviceSetting, LogImpact.Medium, $"{ToPrettyString(uid)} {gas} filtering disabled");

                    foreach (Gas gas in setData.FilterGases)
                        if (!previous.FilterGases.Contains(gas))
                            _adminLogger.Add(LogType.AtmosDeviceSetting, LogImpact.Medium, $"{ToPrettyString(uid)} {gas} filtering enabled");

                    if (previous.VolumeRate != setData.VolumeRate)
                    {
                        _adminLogger.Add(
                            LogType.AtmosDeviceSetting,
                            LogImpact.Medium,
                            $"{ToPrettyString(uid)} volume rate changed from {previous.VolumeRate} L to {setData.VolumeRate} L"
                        );
                    }

                    if (previous.WideNet != setData.WideNet)
                    {
                        string enabled = setData.WideNet ? "enabled" : "disabled";
                        _adminLogger.Add(LogType.AtmosDeviceSetting, LogImpact.Medium, $"{ToPrettyString(uid)} WideNet {enabled}");
                    }

                    component.FromAirAlarmData(setData);
                    UpdateState(uid, component);

                    return;
            }
        }

        /// <summary>
        ///     Updates a scrubber's appearance and ambience state.
        /// </summary>
        private void UpdateState(EntityUid uid, GasVentScrubberComponent scrubber,
            AppearanceComponent? appearance = null)
        {
            if (!Resolve(uid, ref appearance, false))
                return;

            _ambientSoundSystem.SetAmbience(uid, true);
            if (_weldable.IsWelded(uid))
            {
                _ambientSoundSystem.SetAmbience(uid, false);
                _appearance.SetData(uid, ScrubberVisuals.State, ScrubberState.Welded, appearance);
            }
            else if (!_powerReceiverSystem.IsPowered(uid) || !scrubber.Enabled)
            {
                _ambientSoundSystem.SetAmbience(uid, false);
                _appearance.SetData(uid, ScrubberVisuals.State, ScrubberState.Off, appearance);
            }
            else if (scrubber.PumpDirection == ScrubberPumpDirection.Scrubbing)
            {
                _appearance.SetData(uid, ScrubberVisuals.State, scrubber.WideNet ? ScrubberState.WideScrub : ScrubberState.Scrub, appearance);
            }
            else if (scrubber.PumpDirection == ScrubberPumpDirection.Siphoning)
            {
                _appearance.SetData(uid, ScrubberVisuals.State, ScrubberState.Siphon, appearance);
            }
        }

        private void OnWeldChanged(EntityUid uid, GasVentScrubberComponent component, ref WeldableChangedEvent args)
        {
            UpdateState(uid, component);
        }
    }
}
