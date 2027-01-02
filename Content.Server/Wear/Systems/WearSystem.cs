using Content.Server.Wear.Components;
using Content.Shared.Examine;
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
/// Accumulates wear on <see cref="WearComponent"/> entities based on usage, telegraphs rising wear
/// via sparks and examine text, and periodically rolls a chance for the entity to fail outright.
/// </summary>
public sealed partial class WearSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WearComponent, ExaminedEvent>(OnExamined);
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
}
