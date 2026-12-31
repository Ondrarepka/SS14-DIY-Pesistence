using System.Collections.Generic;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Players.PlayTimeTracking;
using Content.Shared._Persistence14.Background.Prototypes;
using Content.Shared.CCVar;
using Content.Shared.Players.PlayTimeTracking;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Persistence14;

/// <summary>
/// Checks that a <see cref="UniverseOriginPrototype"/>'s <see cref="UniverseOriginPrototype.Requirements"/>
/// gate correctly on playtime, reusing the same <see cref="JobRequirement"/> machinery as Jobs.
/// </summary>
public sealed class UniverseOriginRequirementTest : GameTest
{
    private const string OriginId = "UniverseOriginRequirementTestOrigin";

    [TestPrototypes]
    private const string Prototypes = $"""
        - type: universeOrigin
          id: {OriginId}
          name: Requirement Test Origin
          description: A test-only origin used to verify playtime gating.
          requirements:
          - !type:OverallPlaytimeRequirement
            time: 10h
        """;

    [Test]
    public async Task RequirementGatesOnOverallPlaytime()
    {
        var server = Pair.Server;

        await server.WaitAssertion(() =>
        {
            var origin = server.ProtoMan.Index<UniverseOriginPrototype>(OriginId);
            Assert.That(origin.Requirements, Is.Not.Null);

            var profile = new HumanoidCharacterProfile();

            var belowPlayTimes = new Dictionary<string, TimeSpan>
            {
                [PlayTimeTrackingShared.TrackerOverall] = TimeSpan.FromHours(5),
            };
            Assert.That(
                JobRequirements.TryRequirementsMet(origin.Requirements, belowPlayTimes, out _, server.EntMan, server.ProtoMan, profile),
                Is.False);

            var abovePlayTimes = new Dictionary<string, TimeSpan>
            {
                [PlayTimeTrackingShared.TrackerOverall] = TimeSpan.FromHours(15),
            };
            Assert.That(
                JobRequirements.TryRequirementsMet(origin.Requirements, abovePlayTimes, out _, server.EntMan, server.ProtoMan, profile),
                Is.True);
        });
    }

    /// <summary>
    /// Checks the actual entry point added by this feature: <see cref="HumanoidCharacterProfile.EnsureValid"/>
    /// resets <see cref="HumanoidCharacterProfile.UniverseOrigin"/> when its requirements aren't met, but only
    /// while <see cref="CCVars.GameRoleTimers"/> is on (matching every other requirement-check call site).
    /// </summary>
    [Test]
    public async Task EnsureValidResetsUniverseOriginAccordingToCvarAndPlaytime()
    {
        var server = Pair.Server;
        var session = ServerSession!;
        var collection = server.InstanceDependencyCollection;

        // Cvar on, requirement unmet (fresh test session has far less than 10h) -> reset to null.
        await OverrideCVar(Side.Server, CCVars.GameRoleTimers, true);
        await server.WaitAssertion(() =>
        {
            var profile = new HumanoidCharacterProfile { UniverseOrigin = OriginId };
            profile.EnsureValid(session, collection);
            Assert.That(profile.UniverseOrigin, Is.Null);
        });

        // Cvar off, requirement still unmet -> left alone (the cvar bypasses the check entirely).
        await OverrideCVar(Side.Server, CCVars.GameRoleTimers, false);
        await server.WaitAssertion(() =>
        {
            var profile = new HumanoidCharacterProfile { UniverseOrigin = OriginId };
            profile.EnsureValid(session, collection);
            Assert.That(profile.UniverseOrigin, Is.EqualTo((ProtoId<UniverseOriginPrototype>)OriginId));
        });

        // Cvar on again, requirement now met -> left alone.
        await OverrideCVar(Side.Server, CCVars.GameRoleTimers, true);
        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<PlayTimeTrackingManager>().AddTimeToOverallPlaytime(session, TimeSpan.FromHours(15));

            var profile = new HumanoidCharacterProfile { UniverseOrigin = OriginId };
            profile.EnsureValid(session, collection);
            Assert.That(profile.UniverseOrigin, Is.EqualTo((ProtoId<UniverseOriginPrototype>)OriginId));
        });
    }
}
