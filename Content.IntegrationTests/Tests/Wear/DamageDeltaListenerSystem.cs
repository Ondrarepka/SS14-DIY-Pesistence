#nullable enable annotations
using System.Collections.Generic;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Reflection;

namespace Content.IntegrationTests.Tests.Wear;

/// <summary>
/// Marker component for <see cref="DamageDeltaListenerSystem"/>: add to a test dummy to have its
/// dealt damage recorded.
/// </summary>
[RegisterComponent]
public sealed partial class DamageSpyComponent : Component;

/// <summary>
/// Test-only system that records the last <see cref="DamageDealtEvent.Damage"/> seen on a
/// <see cref="DamageSpyComponent"/> entity, for asserting on damage dealt in <see cref="PowerWearTest"/>
/// without relying on the obsolete total-damage query methods.
/// </summary>
[Reflect(false)]
public sealed class DamageDeltaListenerSystem : EntitySystem
{
    public DamageSpecifier? LastDamage;

    /// <summary>
    /// Every <see cref="DamageSpyComponent"/> entity that has seen at least one <see cref="DamageDealtEvent"/>,
    /// for asserting that damage was (or wasn't) dealt to a specific entity rather than just "someone".
    /// </summary>
    public readonly HashSet<EntityUid> DamagedEntities = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DamageSpyComponent, DamageDealtEvent>(OnDamageDealt);
    }

    private void OnDamageDealt(EntityUid uid, DamageSpyComponent component, ref DamageDealtEvent args)
    {
        LastDamage = args.Damage;
        DamagedEntities.Add(uid);
    }
}
