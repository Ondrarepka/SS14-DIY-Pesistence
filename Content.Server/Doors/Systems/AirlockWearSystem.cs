using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Server.Doors.Systems;

/// <summary>
/// Adds a fixed wear pulse to airlocks every door cycle, blocks opening a failed airlock until it's
/// repaired, and deals a jolt of shock damage to anyone standing next to an airlock that fails.
/// </summary>
public sealed partial class AirlockWearSystem : EntitySystem
{
    [Dependency] private WearSystem _wear = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    private const float WearPerCyclePulse = 0.01f;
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
        _wear.AddWear(ent, loadFraction: 1f, frameTime: WearPerCyclePulse / ent.Comp.WearPerLoadPerSecond, ent.Comp);
    }

    private void OnBeforeDoorOpened(Entity<WearComponent> ent, ref BeforeDoorOpenedEvent args)
    {
        if (ent.Comp.IsFailed)
            args.Cancel();
    }

    private void OnWearFailure(Entity<AirlockComponent> ent, ref MachineWearFailureEvent args)
    {
        var damage = new DamageSpecifier(_proto.Index<DamageTypePrototype>(FailureShockDamageType), FailureShockDamage);
        var nearby = _lookup.GetEntitiesInRange<DamageableComponent>(Transform(ent).Coordinates, FailureShockRange);
        foreach (var victim in nearby)
        {
            _damageable.TryChangeDamage(victim.Owner, damage);
        }
    }
}
