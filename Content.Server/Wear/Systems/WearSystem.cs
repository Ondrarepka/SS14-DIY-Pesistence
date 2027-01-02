using Content.Server.Popups;
using Content.Server.Wear.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Content.Shared.Tools.Systems;
using Content.Shared.Wear;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server.Wear.Systems;

/// <summary>
/// Raised on an entity when a wear-based failure roll succeeds.
/// </summary>
[ByRefEvent]
public readonly record struct MachineWearFailureEvent(EntityUid Uid);

/// <summary>
/// Raised on an entity when it has been successfully repaired, resetting its wear to zero.
/// </summary>
/// <param name="WasFailed">
/// True only when the repair actually cleared an <see cref="WearComponent.IsFailed"/> state, as
/// opposed to repairing a machine that was merely worn but never failed. Listeners that restore
/// power/function on repair (e.g. <c>PowerWearSystem</c>) must gate on this so they don't
/// re-energize something the player deliberately switched off themselves (final review finding I8).
/// </param>
[ByRefEvent]
public readonly record struct MachineWearRepairedEvent(EntityUid Uid, bool WasFailed);

/// <summary>
/// Accumulates wear on <see cref="WearComponent"/> entities based on usage, telegraphs rising wear
/// via sparks and examine text, and periodically rolls a chance for the entity to fail outright.
/// </summary>
public sealed partial class WearSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedToolSystem _toolSystem = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedStackSystem _stack = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WearComponent, ExaminedEvent>(OnExamined);
        // Ordered explicitly before WeldableSystem (final review finding I7): both systems subscribe to
        // InteractUsingEvent, and a welder is the repair tool, so without a declared order the two would
        // race on which one handles a welder click on a worn-but-weldable entity (e.g. an airlock).
        // Repair going first matches today's incidental behavior and is the more sensible default: it
        // means a worn machine gets serviced before it can be welded shut instead of bricked.
        SubscribeLocalEvent<WearComponent, InteractUsingEvent>(OnRepairInteract, before: new[] { typeof(WeldableSystem) });
        SubscribeLocalEvent<WearComponent, WearRepairDoAfterEvent>(OnRepairDoAfter);
    }

    /// <summary>
    /// Adds wear to an entity proportional to how loaded it is and how long that load was applied.
    /// Does nothing if the entity has already failed.
    /// </summary>
    public void AddWear(EntityUid uid, float loadFraction, float frameTime, WearComponent? wear = null)
    {
        if (!Resolve(uid, ref wear, false) || wear.IsFailed)
            return;

        loadFraction = Math.Clamp(loadFraction, 0f, 1f);
        wear.Wear = Math.Clamp(wear.Wear + loadFraction * wear.WearPerLoadPerSecond * frameTime, 0f, 1f);
    }

    /// <summary>
    /// Adds a flat, fixed amount of wear (e.g. one airlock door cycle), rather than a load/time product.
    /// Does nothing if the entity has already failed. Exists so callers with a fixed per-event wear
    /// pulse never need to fake a frameTime via division (which risks NaN if a rate field is ever zero -
    /// final review finding M11).
    /// </summary>
    public void AddWearPulse(EntityUid uid, float amount, WearComponent? wear = null)
    {
        if (!Resolve(uid, ref wear, false) || wear.IsFailed)
            return;

        wear.Wear = Math.Clamp(wear.Wear + amount, 0f, 1f);
    }

    /// <summary>
    /// Deals a jolt of shock damage to living crew (not structures, and not the failing machine itself)
    /// standing near <paramref name="uid"/>. Shared by PowerWearSystem and AirlockWearSystem's
    /// on-failure consequence (final review finding I9) - identifies crew via
    /// <see cref="MobStateComponent"/> rather than any damageable entity in range, so the shock never
    /// damages the machine itself or nearby structures.
    /// </summary>
    public void ShockNearbyCrew(EntityUid uid, float range, float damage, ProtoId<DamageTypePrototype> damageType)
    {
        var spec = new DamageSpecifier(_proto.Index(damageType), damage);
        var nearby = _lookup.GetEntitiesInRange<MobStateComponent>(Transform(uid).Coordinates, range);
        foreach (var victim in nearby)
        {
            _damageable.TryChangeDamage(victim.Owner, spec);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<WearComponent>();
        while (query.MoveNext(out var uid, out var wear))
        {
            // A machine must have shown telegraphing (tier 1+) before it can ever roll for failure —
            // no zero-warning failures.
            if (wear.Wear < wear.TelegraphTier1Threshold)
            {
                // Not telegraphing (includes a fresh repair resetting Wear to 0): clear any pending
                // check so the next crossing re-arms the delay below instead of rolling immediately
                // against a stale timestamp (final review finding C3).
                wear.NextFailureCheck = default;
            }
            else if (!wear.IsFailed)
            {
                if (wear.NextFailureCheck == default)
                {
                    // Just crossed the telegraph floor this tick: guarantee one immediate, certain spark
                    // so the player gets at least one definite warning, and delay the first failure roll
                    // by a full interval instead of letting it fire same-tick (final review finding C3).
                    SpawnAttachedTo("EffectSparks", Transform(uid).Coordinates);
                    wear.NextFailureCheck = _timing.CurTime + wear.FailureCheckInterval;
                }
                else if (_timing.CurTime >= wear.NextFailureCheck)
                {
                    var failureChance = Math.Clamp(wear.Wear * wear.FailureChanceAtMaxWear, 0f, 1f);
                    if (_random.Prob(failureChance))
                    {
                        wear.IsFailed = true;
                        var ev = new MachineWearFailureEvent(uid);
                        RaiseLocalEvent(uid, ref ev);
                    }

                    wear.NextFailureCheck = _timing.CurTime + wear.FailureCheckInterval;
                }
            }

            if (wear.Wear >= wear.TelegraphTier2Threshold)
            {
                var sparkChance = Math.Clamp(wear.SparkChancePerSecondTier2 * frameTime, 0f, 1f);
                if (_random.Prob(sparkChance))
                    SpawnAttachedTo("EffectSparks", Transform(uid).Coordinates);
            }
            else if (wear.Wear >= wear.TelegraphTier1Threshold)
            {
                var sparkChance = Math.Clamp(wear.SparkChancePerSecondTier1 * frameTime, 0f, 1f);
                if (_random.Prob(sparkChance))
                    SpawnAttachedTo("EffectSparks", Transform(uid).Coordinates);
            }
        }
    }

    private void OnExamined(Entity<WearComponent> ent, ref ExaminedEvent args)
    {
        var wear = ent.Comp;
        if (wear.IsFailed)
        {
            args.PushMarkup(Loc.GetString("wear-examine-failed"));
        }
        else if (wear.Wear >= wear.TelegraphTier2Threshold)
        {
            args.PushMarkup(Loc.GetString("wear-examine-tier2"));
        }
        else if (wear.Wear >= wear.TelegraphTier1Threshold)
        {
            args.PushMarkup(Loc.GetString("wear-examine-tier1"));
        }
    }

    /// <summary>
    /// Finds the first item held by <paramref name="user"/> that is a stack of the repair material
    /// required by <paramref name="wear"/>, with enough in it to cover the repair cost.
    /// </summary>
    private bool TryFindRepairMaterial(EntityUid user, WearComponent wear, out EntityUid stack)
    {
        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (!TryComp<StackComponent>(held, out var stackComp))
                continue;

            if (stackComp.StackTypeId != wear.RepairMaterial)
                continue;

            if (_stack.GetCount((held, stackComp)) < wear.RepairMaterialAmount)
                continue;

            stack = held;
            return true;
        }

        stack = default;
        return false;
    }

    private void OnRepairInteract(EntityUid uid, WearComponent wear, InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (wear.Wear <= 0f && !wear.IsFailed)
            return;

        if (!_toolSystem.HasQuality(args.Used, wear.RepairToolQuality))
        {
            // Not a repair attempt at all - don't pop up a "wrong tool" message for every ordinary
            // interaction (screwdriver, crowbar, ID card, ...) on a machine that merely has nonzero
            // wear, which is nearly every airlock in play (final review finding I6).
            return;
        }

        if (!TryFindRepairMaterial(args.User, wear, out _))
        {
            _popup.PopupEntity(Loc.GetString("wear-repair-no-material"), uid, args.User);
            return;
        }

        args.Handled = _toolSystem.UseTool(args.Used, args.User, uid, wear.RepairDoAfterDelay, wear.RepairToolQuality, new WearRepairDoAfterEvent());
    }

    private void OnRepairDoAfter(EntityUid uid, WearComponent wear, WearRepairDoAfterEvent args)
    {
        if (args.Cancelled)
            return;

        // The player may have dropped or spent the material while the DoAfter was running.
        if (!TryFindRepairMaterial(args.User, wear, out var stack))
        {
            _popup.PopupEntity(Loc.GetString("wear-repair-no-material"), uid, args.User);
            return;
        }

        var wasFailed = wear.IsFailed;

        _stack.TryUse(stack, wear.RepairMaterialAmount);
        wear.Wear = 0f;
        wear.IsFailed = false;

        var ev = new MachineWearRepairedEvent(uid, wasFailed);
        RaiseLocalEvent(uid, ref ev);

        args.Handled = true;
    }
}
