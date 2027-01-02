#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.Server.Worldgen.Components;
using Robust.Shared.Console;

namespace Content.IntegrationTests.Tests.Worldgen;

[TestFixture]
public sealed class AttachWorldgenCommandTest : GameTest
{
    [Test]
    public async Task AttachWorldgen_AddsControllerAndBiomeSelectionToMap()
    {
        var server = Pair.Server;
        var consoleHost = server.ResolveDependency<IConsoleHost>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            consoleHost.ExecuteCommand($"attachworldgen {TestMap!.MapId} Outpost");

            Assert.That(server.EntMan.HasComponent<WorldControllerComponent>(TestMap!.MapUid));
            Assert.That(server.EntMan.TryGetComponent<BiomeSelectionComponent>(TestMap!.MapUid, out var selection));
            Assert.That(selection!.Biomes, Does.Contain("StationSafeZone"));
        });
    }
}
