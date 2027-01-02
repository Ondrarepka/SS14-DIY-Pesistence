using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Robust.Shared.GameObjects;

namespace Content.Server.Doors.Systems;

/// <summary>
/// Adds a fixed wear pulse to airlocks every door cycle, blocks opening a failed airlock until it's
/// repaired, and deals a jolt of shock damage to anyone standing next to an airlock that fails.
/// </summary>
public sealed partial class AirlockWearSystem : EntitySystem
{
    [Dependency] private WearSystem _wear = default!;

    private const float FailureShockRange = 1f;
    private const float FailureShockDamage = 5f;
    private const string FailureShockDamageType = "Shock";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WearComponent, DoorStateChangedEvent>(OnDoorStateChanged);
        SubscribeLocalEvent<WearComponent, BeforeDoorOpenedEvent>(OnBeforeDoorOpened);
        // Subscribed on AirlockComponent (not WearComponent) so this naturally only fires for airlocks,
        // and so it doesn't collide with other systems/tests that subscribe to
        // <WearComponent, MachineWearFailureEvent> for their own host component (e.g. PowerWearSystem,
        // test listener systems) — Robust's event bus allows only one subscriber per (component, event) pair.
        SubscribeLocalEvent<AirlockComponent, MachineWearFailureEvent>(OnWearFailure);
    }

    private void OnDoorStateChanged(Entity<WearComponent> ent, ref DoorStateChangedEvent args)
    {
        // DoorStateChangedEvent fires for Opening/Open/Closing/Closed - only pulse once per cycle, on
        // the transition that starts it (final review finding I5). Use the flat-amount pulse (not
        // AddWear's load/time product) to avoid the NaN risk of faking a frameTime via division, and to
        // read the per-cycle rate from WearComponent itself rather than a separate undocumented
        // constant (final review finding M11).
        if (args.State != DoorState.Opening)
            return;

        _wear.AddWearPulse(ent, ent.Comp.WearPerDoorCycle, ent.Comp);
    }

    private void OnBeforeDoorOpened(Entity<WearComponent> ent, ref BeforeDoorOpenedEvent args)
    {
        if (ent.Comp.IsFailed)
            args.Cancel();
    }

    private void OnWearFailure(Entity<AirlockComponent> ent, ref MachineWearFailureEvent args)
    {
        _wear.ShockNearbyCrew(ent, FailureShockRange, FailureShockDamage, FailureShockDamageType);
    }
}
