#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Worldgen;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Prototypes;
using Content.Server.Worldgen.Systems;
using Content.Server.Worldgen.Systems.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Manager;
using System.Numerics;

namespace Content.IntegrationTests.Tests.Worldgen;

[TestFixture]
public sealed class OutpostWorldgenConfigTest : GameTest
{
    private static readonly Vector2 StationPosition = new(-48.571354f, -855.15106f);
    private const string OutpostConfigId = "Outpost";
    private const string StationSafeZoneId = "StationSafeZone";
    private const string AsteroidsStandardId = "AsteroidsStandard";

    [SidedDependency(Side.Server)]
    private ISerializationManager _serMan = null!;

    [Test]
    public async Task OutpostConfig_PicksSafeZoneInsideRadiusAndFieldOutside()
    {
        var server = Pair.Server;
        var biomeSelection = server.EntMan.System<BiomeSelectionSystem>();
        var controller = server.EntMan.System<WorldControllerSystem>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(OutpostConfigId);
            config.Apply(TestMap!.MapUid, _serMan, server.EntMan);

            var stationChunk = WorldGen.WorldToChunkCoords(StationPosition).Floored();
            var farChunk = stationChunk + new Vector2i(20, 0);

            var near = controller.GetOrCreateChunk(stationChunk, TestMap!.MapUid)!.Value;
            var far = controller.GetOrCreateChunk(farChunk, TestMap!.MapUid)!.Value;

            var nearEntity = new Entity<WorldChunkComponent>(near, server.EntMan.GetComponent<WorldChunkComponent>(near));
            var farEntity = new Entity<WorldChunkComponent>(far, server.EntMan.GetComponent<WorldChunkComponent>(far));

            Assert.That(biomeSelection.GetBiomeForChunk(nearEntity)?.ID, Is.EqualTo(StationSafeZoneId));
            Assert.That(biomeSelection.GetBiomeForChunk(farEntity)?.ID, Is.EqualTo(AsteroidsStandardId));
        });
    }
}
