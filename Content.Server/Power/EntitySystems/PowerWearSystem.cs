using Content.Server.Power.Components;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Server.Power.EntitySystems;

/// <summary>
/// Feeds power-network batteries' load (SMES, substations, APCs) into <see cref="WearSystem"/> every tick,
/// and reacts to wear failure/repair by disabling/restoring their discharge (and, for APCs, their breaker),
/// plus dealing a jolt of shock damage to anyone standing next to a battery that fails.
/// </summary>
public sealed partial class PowerWearSystem : EntitySystem
{
    [Dependency] private WearSystem _wear = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private IPrototypeManager _proto = default!;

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
            var load = battery.MaxSupply > 0f ? battery.CurrentSupply / battery.MaxSupply : 0f;
            _wear.AddWear(uid, load, frameTime, wear);
        }
    }

    private void OnWearFailure(Entity<PowerNetworkBatteryComponent> ent, ref MachineWearFailureEvent args)
    {
        ent.Comp.CanDischarge = false;

        if (TryComp<ApcComponent>(ent, out var apc))
            apc.MainBreakerEnabled = false;

        var damage = new DamageSpecifier(_proto.Index<DamageTypePrototype>(FailureShockDamageType), FailureShockDamage);
        var nearby = _lookup.GetEntitiesInRange<DamageableComponent>(Transform(ent).Coordinates, FailureShockRange);
        foreach (var victim in nearby)
        {
            _damageable.TryChangeDamage(victim.Owner, damage);
        }
    }

    private void OnWearRepaired(Entity<PowerNetworkBatteryComponent> ent, ref MachineWearRepairedEvent args)
    {
        ent.Comp.CanDischarge = true;

        if (TryComp<ApcComponent>(ent, out var apc))
            apc.MainBreakerEnabled = true;
    }
}
