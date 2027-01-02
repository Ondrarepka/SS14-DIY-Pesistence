using Content.Server.Popups;
using Content.Server.Wear.Components;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Stacks;
using Content.Shared.Tools.Systems;
using Content.Shared.Wear;
using Robust.Shared.GameObjects;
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
[ByRefEvent]
public readonly record struct MachineWearRepairedEvent(EntityUid Uid);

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

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WearComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<WearComponent, InteractUsingEvent>(OnRepairInteract);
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

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<WearComponent>();
        while (query.MoveNext(out var uid, out var wear))
        {
            // A machine must have shown telegraphing (tier 1+) before it can ever roll for failure —
            // no zero-warning failures.
            if (!wear.IsFailed && wear.Wear >= wear.TelegraphTier1Threshold && _timing.CurTime >= wear.NextFailureCheck)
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
            _popup.PopupEntity(Loc.GetString("wear-repair-no-tool"), uid, args.User);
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

        _stack.TryUse(stack, wear.RepairMaterialAmount);
        wear.Wear = 0f;
        wear.IsFailed = false;

        var ev = new MachineWearRepairedEvent(uid);
        RaiseLocalEvent(uid, ref ev);

        args.Handled = true;
    }
}
