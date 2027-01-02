using Content.Server.Power.Components;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Robust.Shared.GameObjects;

namespace Content.Server.Power.EntitySystems;

/// <summary>
/// Feeds power-network batteries' load (SMES, substations, APCs) into <see cref="WearSystem"/> every tick,
/// and reacts to wear failure/repair by disabling/restoring their discharge (and, for APCs, their breaker),
/// plus dealing a jolt of shock damage to anyone standing next to a battery that fails.
/// </summary>
public sealed partial class PowerWearSystem : EntitySystem
{
    [Dependency] private WearSystem _wear = default!;

    private const float FailureShockRange = 1f;
    private const float FailureShockDamage = 5f;
    private const string FailureShockDamageType = "Shock";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PowerNetworkBatteryComponent, MachineWearFailureEvent>(OnWearFailure);
        SubscribeLocalEvent<PowerNetworkBatteryComponent, MachineWearRepairedEvent>(OnWearRepaired);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<WearComponent, PowerNetworkBatteryComponent>();
        while (query.MoveNext(out var uid, out var wear, out var battery))
        {
            if (wear.IsFailed)
            {
                // Re-enforce every tick while failed (final review finding C2): other systems
                // (ApcSystem's breaker toggle, BatteryInterfaceSystem's output breaker, and
                // PowerGridCheckRule's end-of-event restoration pass) can otherwise switch a failed
                // machine back on for free, after which it never wears or fails again.
                battery.CanDischarge = false;

                if (TryComp<ApcComponent>(uid, out var apc))
                    apc.MainBreakerEnabled = false;

                continue;
            }

            var load = battery.MaxSupply > 0f ? battery.CurrentSupply / battery.MaxSupply : 0f;
            _wear.AddWear(uid, load, frameTime, wear);
        }
    }

    private void OnWearFailure(Entity<PowerNetworkBatteryComponent> ent, ref MachineWearFailureEvent args)
    {
        ent.Comp.CanDischarge = false;

        if (TryComp<ApcComponent>(ent, out var apc))
            apc.MainBreakerEnabled = false;

        _wear.ShockNearbyCrew(ent, FailureShockRange, FailureShockDamage, FailureShockDamageType);
    }

    private void OnWearRepaired(Entity<PowerNetworkBatteryComponent> ent, ref MachineWearRepairedEvent args)
    {
        // Only restore power if the repair actually cleared a failure - don't re-energize a battery
        // the player deliberately switched off themselves (final review finding I8).
        if (!args.WasFailed)
            return;

        ent.Comp.CanDischarge = true;

        if (TryComp<ApcComponent>(ent, out var apc))
            apc.MainBreakerEnabled = true;
    }
}
