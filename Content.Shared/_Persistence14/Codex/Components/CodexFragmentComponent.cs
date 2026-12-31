using Content.Shared._Persistence14.Codex.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;
using System;
using System.Collections.Generic;
using System.Text;

namespace Content.Shared._Persistence14.Codex.Components;

[RegisterComponent]
public sealed partial class CodexFragmentComponent : Component
{
    [DataField]
    public List<ProtoId<CodexEntryPrototype>> PossibleEntries = new();

    /// <summary>
    /// Chance, on use, to silently grant <see cref="BonusAction"/> in addition to (or instead of) the normal
    /// lore unlock. Used by rare, otherwise-unlabeled Fragment variants - no popup/message fires for this,
    /// whether or not the roll succeeds, by design (Task 8: obscure magic-discovery path).
    /// </summary>
    [DataField]
    public float BonusActionChance;

    /// <summary>
    /// The action granted on a successful <see cref="BonusActionChance"/> roll. Null means this Fragment has
    /// no bonus action at all (the normal case for every non-rare Fragment).
    /// </summary>
    [DataField]
    public EntProtoId? BonusAction;

}
