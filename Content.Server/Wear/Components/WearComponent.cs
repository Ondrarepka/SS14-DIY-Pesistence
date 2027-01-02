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

    [DataField] public float WearPerLoadPerSecond = 0.02f;

    [DataField] public float TelegraphTier1Threshold = 0.34f;

    [DataField] public float TelegraphTier2Threshold = 0.67f;

    [DataField] public float SparkChancePerSecondTier1 = 0.05f;

    [DataField] public float SparkChancePerSecondTier2 = 0.2f;

    [DataField] public TimeSpan FailureCheckInterval = TimeSpan.FromSeconds(10);

    [DataField] public float FailureChanceAtMaxWear = 0.15f;

    [ViewVariables] public TimeSpan NextFailureCheck;

    [DataField] public ProtoId<ToolQualityPrototype> RepairToolQuality = "Welding";

    [DataField] public float RepairDoAfterDelay = 3f;

    [DataField] public ProtoId<StackPrototype> RepairMaterial = "Steel";

    [DataField] public int RepairMaterialAmount = 1;
}
