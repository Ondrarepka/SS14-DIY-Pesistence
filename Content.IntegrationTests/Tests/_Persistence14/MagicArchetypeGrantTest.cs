#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Shared._Persistence14.Background.Alignment;
using Content.Shared._Persistence14.Background.Prototypes;
using Content.Shared.CrewMetaRecords;
using Content.Shared.GameTicking;
using Content.Shared.Preferences;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Persistence14;

/// <summary>
/// Checks that <see cref="HumanoidCharacterProfile.MagicArchetype"/>'s effects are granted on spawn,
/// but only when the profile's <see cref="HumanoidCharacterProfile.UniverseOrigin"/> resolves to a
/// <see cref="UniverseOriginPrototype"/> with <see cref="UniverseOriginPrototype.MagicEligible"/> set.
/// </summary>
public sealed class MagicArchetypeGrantTest : GameTest
{
    private const string EligibleOriginId = "MagicArchetypeGrantTestEligibleOrigin";
    private const string IneligibleOriginId = "MagicArchetypeGrantTestIneligibleOrigin";
    private const string ArchetypeId = "MagicArchetypeGrantTestArchetype";
    private const string EffectId = "MagicArchetypeGrantTestEffect";

    [TestPrototypes]
    private const string Prototypes = $"""
        - type: universeOrigin
          id: {EligibleOriginId}
          name: Eligible Test Origin
          description: A test-only origin flagged as magic-eligible.
          magicEligible: true

        - type: universeOrigin
          id: {IneligibleOriginId}
          name: Ineligible Test Origin
          description: A test-only origin NOT flagged as magic-eligible.

        - type: backgroundEffect
          id: {EffectId}
          description: Grants the Good trait for test purposes.
          traits:
          - Good

        - type: magicArchetype
          id: {ArchetypeId}
          name: Test Archetype
          description: A test-only magic archetype.
          effects:
          - {EffectId}
        """;

    private async System.Threading.Tasks.Task<Robust.Shared.GameObjects.EntityUid> SpawnTestMobAsync(string? originId)
    {
        var server = Pair.Server;
        Robust.Shared.GameObjects.EntityUid mob = default;

        await server.WaitAssertion(() =>
        {
            mob = server.EntMan.SpawnEntity(null, MapCoordinates.Nullspace);
            server.EntMan.AddComponent<CrewMetaRecordsComponent>(mob);

            var profile = new HumanoidCharacterProfile
            {
                UniverseOrigin = originId,
                MagicArchetype = ArchetypeId,
            };

            var ev = new PlayerSpawnCompleteEvent(mob,
                ServerSession!,
                null,
                false,
                true,
                1,
                Robust.Shared.GameObjects.EntityUid.Invalid,
                profile);

            server.EntMan.EventBus.RaiseLocalEvent(mob, ev, true);
        });

        return mob;
    }

    [Test]
    public async Task EligibleOriginGrantsArchetypeEffects()
    {
        var mob = await SpawnTestMobAsync(EligibleOriginId);
        var server = Pair.Server;

        await server.WaitAssertion(() =>
        {
            Assert.That(server.EntMan.HasComponent<AlignmentComponent>(mob), Is.True);
        });
    }

    [Test]
    public async Task IneligibleOriginDoesNotGrantArchetypeEffects()
    {
        var mob = await SpawnTestMobAsync(IneligibleOriginId);
        var server = Pair.Server;

        await server.WaitAssertion(() =>
        {
            Assert.That(server.EntMan.HasComponent<AlignmentComponent>(mob), Is.False);
        });
    }
}
