#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Prototypes;
using Content.Server.Worldgen.Systems;
using Content.Server.Worldgen.Systems.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Manager;

namespace Content.IntegrationTests.Tests.Worldgen;

[TestFixture]
public sealed class BiomeRadiusTest : GameTest
{
    private const string TestBiomeId = "BiomeRadiusTestBiome";
    private const string TightBiomeId = "BiomeRadiusTestTightBiome";
    private const string FallbackBiomeId = "BiomeRadiusTestFallback";
    private const string WideConfigId = "BiomeRadiusTestWideConfig";
    private const string TightConfigId = "BiomeRadiusTestTightConfig";

    [TestPrototypes]
    private const string Prototypes = $$"""
        - type: spaceBiome
          id: {{TestBiomeId}}
          priority: 0
          noiseRanges: {}
          originOffset: 64,64
          maxRadius: 128

        - type: spaceBiome
          id: {{TightBiomeId}}
          priority: 0
          noiseRanges: {}
          originOffset: 64,64
          maxRadius: 127

        - type: spaceBiome
          id: {{FallbackBiomeId}}
          priority: -1
          noiseRanges: {}

        - type: worldgenConfig
          id: {{WideConfigId}}
          components:
            - type: WorldController
            - type: BiomeSelection
              biomes:
                - {{TestBiomeId}}
                - {{FallbackBiomeId}}

        - type: worldgenConfig
          id: {{TightConfigId}}
          components:
            - type: BiomeSelection
              biomes:
                - {{TightBiomeId}}
                - {{FallbackBiomeId}}
        """;

    [SidedDependency(Side.Server)]
    private ISerializationManager _serMan = null!;

    private void ApplyConfig(string configId)
    {
        var server = Pair.Server;
        var config = server.ProtoMan.Index<WorldgenConfigPrototype>(configId);
        config.Apply(TestMap!.MapUid, _serMan, server.EntMan);
    }

    private Entity<WorldChunkComponent> MakeChunk(Vector2i coords)
    {
        var server = Pair.Server;
        var controller = server.EntMan.System<WorldControllerSystem>();
        var chunkUid = controller.GetOrCreateChunk(coords, TestMap!.MapUid)!.Value;
        return new Entity<WorldChunkComponent>(chunkUid, server.EntMan.GetComponent<WorldChunkComponent>(chunkUid));
    }

    [Test]
    public async Task MaxRadius_ExcludesBiomeBeyondDistance()
    {
        var server = Pair.Server;
        var biomeSelection = server.EntMan.System<BiomeSelectionSystem>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            ApplyConfig(WideConfigId);

            // originOffset (64,64) cancels ChunkToWorldCoordsCentered's +half-chunk, so
            // distance from the origin is simply |coords| * ChunkSize.
            var near = MakeChunk(new Vector2i(0, 0)); // distance 64 < 128: inside.
            var far = MakeChunk(new Vector2i(10, 0)); // distance 1280 > 128: outside.

            Assert.That(biomeSelection.GetBiomeForChunk(near)?.ID, Is.EqualTo(TestBiomeId));
            Assert.That(biomeSelection.GetBiomeForChunk(far)?.ID, Is.EqualTo(FallbackBiomeId),
                "beyond maxRadius, selection must fall through to the next-priority biome, not pick the radius-limited one");
        });
    }

    [Test]
    public async Task MaxRadius_BoundaryChunkMatchesDocumentedSide()
    {
        var server = Pair.Server;
        var biomeSelection = server.EntMan.System<BiomeSelectionSystem>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            ApplyConfig(WideConfigId);

            // coords (1,0) with originOffset (64,64): distance is exactly ChunkSize == 128.
            var boundary = MakeChunk(new Vector2i(1, 0));

            Assert.That(biomeSelection.GetBiomeForChunk(boundary)?.ID, Is.EqualTo(TestBiomeId),
                "distance exactly equal to maxRadius (128) must still count as inside");

            server.EntMan.RemoveComponent<BiomeSelectionComponent>(TestMap!.MapUid);
            ApplyConfig(TightConfigId);
            Assert.That(biomeSelection.GetBiomeForChunk(boundary)?.ID, Is.EqualTo(FallbackBiomeId),
                "the same distance (128) against a maxRadius of 127 must be rejected");
        });
    }
}
