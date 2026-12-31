using System.Collections.Generic;
using Content.IntegrationTests.Fixtures;
using Content.Shared._Persistence14.Background.Prototypes;
using Content.Shared.Players.PlayTimeTracking;
using Content.Shared.Preferences;
using Content.Shared.Roles;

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
}
