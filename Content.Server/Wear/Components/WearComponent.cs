using Content.Shared.Stacks;
using Content.Shared.Tools;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager.Attributes;
using Robust.Shared.ViewVariables;

namespace Content.Server.Wear.Components;

/// <summary>
/// Tracks accumulated wear on a piece of station equipment. As <see cref="Wear"/> rises, the
/// entity telegraphs stress (sparks, examine text) and eventually rolls a chance to fail outright.
/// </summary>
[RegisterComponent]
public sealed partial class WearComponent : Component
{
    [DataField] public float Wear;

    [DataField] public bool IsFailed;

    // Retuned for a persistent server that never resets (final review finding C4): at sustained full
    // load this reaches TelegraphTier1Threshold in ~4.7h and max wear in ~13.9h - roughly 1000x slower
    // than the original "first-cut" 0.02f, which reached tier-1 in ~17s. See final-fix-report.md for
    // the full derivation.
    [DataField] public float WearPerLoadPerSecond = 0.00002f;

    // Per-door-cycle wear pulse for airlocks (see AirlockWearSystem), kept as its own field rather than
    // derived from WearPerLoadPerSecond so it can't divide-by-zero into NaN (final review finding M11).
    // Sized assuming ~1 cycle is roughly equivalent to 10s of continuous full load, so it lands on the
    // same ~4.7h/~13.9h tier-1/max-wear horizon as WearPerLoadPerSecond above under heavy sustained traffic.
    [DataField] public float WearPerDoorCycle = 0.0002f;

    [DataField] public float TelegraphTier1Threshold = 0.34f;

    [DataField] public float TelegraphTier2Threshold = 0.67f;

    // Per-second spark chance while telegraphing. Deliberately left at the original "first-cut" rate:
    // this is a real-time visual warning cue, not a wear-accumulation knob, and slowing it down along
    // with the rates above would make an already-rare warning even harder to notice (final review C4).
    [DataField] public float SparkChancePerSecondTier1 = 0.05f;

    [DataField] public float SparkChancePerSecondTier2 = 0.2f;

    // Retuned alongside FailureChanceAtMaxWear (final review C4): once telegraphing, mean time to
    // failure is now ~16.7h at max wear and ~2 days at wear just past the tier-1 floor (~900x slower
    // than the original 10s/0.15f, which gave 67-200s). See final-fix-report.md for the derivation.
    [DataField] public TimeSpan FailureCheckInterval = TimeSpan.FromMinutes(20);

    [DataField] public float FailureChanceAtMaxWear = 0.02f;

    [ViewVariables] public TimeSpan NextFailureCheck;

    [DataField] public ProtoId<ToolQualityPrototype> RepairToolQuality = "Welding";

    [DataField] public float RepairDoAfterDelay = 3f;

    [DataField] public ProtoId<StackPrototype> RepairMaterial = "Steel";

    [DataField] public int RepairMaterialAmount = 1;
}
