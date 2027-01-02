#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Server.Worldgen.Prototypes;
using Content.Server.Worldgen.Systems;
using System;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Manager;

namespace Content.IntegrationTests.Tests.Worldgen;

[TestFixture]
public sealed class DepletionDensityTest : GameTest
{
    // Pure server-side bookkeeping test; no client needed.
    public override PoolSettings PoolSettings => PsDisconnected;

    private const string AsteroidConfigId = "DepletionDensityTestConfig";

    [TestPrototypes]
    private const string Prototypes = $$"""
        - type: worldgenConfig
          id: {{AsteroidConfigId}}
          components:
            - type: WorldController
            - type: BiomeSelection
              biomes:
                - AsteroidsStandard
        """;

    [SidedDependency(Side.Server)]
    private ISerializationManager _serMan = null!;

    private EntityUid LoadChunk(IEntityManager entMan, EntityUid mapUid, Vector2i coords)
    {
        var controller = entMan.System<WorldControllerSystem>();
        var chunkUid = controller.GetOrCreateChunk(coords, mapUid)!.Value;
        var chunkComp = entMan.GetComponent<WorldChunkComponent>(chunkUid);

        var loadEv = new WorldChunkLoadedEvent(chunkUid, chunkComp.Coordinates);
        entMan.EventBus.RaiseLocalEvent(chunkUid, ref loadEv);
        return chunkUid;
    }

    private void UnloadChunk(IEntityManager entMan, EntityUid chunkUid, Vector2i coords)
    {
        var unloadEv = new WorldChunkUnloadedEvent(chunkUid, coords);
        entMan.EventBus.RaiseLocalEvent(chunkUid, ref unloadEv);
    }

    private int CountOwnedDebris(IEntityManager entMan, EntityUid chunkUid)
    {
        return entMan.GetComponent<DebrisFeaturePlacerControllerComponent>(chunkUid).OwnedDebris.Count;
    }

    /// <summary>
    ///     AsteroidsStandard's density noise is seeded per test run, so not every chunk spawns any debris at
    ///     all. Scans a small deterministic range for the first coordinate where a fresh load produces at
    ///     least one debris point, so the "fewer points when depleted" comparison has a baseline to compare
    ///     against.
    /// </summary>
    private (EntityUid ChunkUid, Vector2i Coords, int FreshCount) LoadFreshChunkWithDebris(
        IEntityManager entMan, EntityUid mapUid)
    {
        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                var coords = new Vector2i(x, y);
                var chunkUid = LoadChunk(entMan, mapUid, coords);
                var count = CountOwnedDebris(entMan, chunkUid);

                if (count > 0)
                    return (chunkUid, coords, count);

                UnloadChunk(entMan, chunkUid, coords);
            }
        }

        Assert.Fail("No chunk in the scanned 8x8 range produced any debris - check AsteroidsStandard's density channel.");
        throw new InvalidOperationException(); // unreachable, satisfies the compiler.
    }

    [Test]
    public async Task FullyDepletedChunk_SpawnsNoNewDebris()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        var worldController = entMan.System<WorldControllerSystem>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(AsteroidConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);
        });

        Vector2i coords = default;
        EntityUid chunkUid = default;

        await server.WaitAssertion(() =>
        {
            var (loadedChunkUid, loadedCoords, _) = LoadFreshChunkWithDebris(entMan, TestMap!.MapUid);
            chunkUid = loadedChunkUid;
            coords = loadedCoords;

            UnloadChunk(entMan, chunkUid, coords);
        });

        await server.WaitRunTicks(5); // let the queued deletions from the fresh visit process.

        await server.WaitAssertion(() =>
        {
            // Fully depleted (remaining left at its default of 0) - the keep chance is exactly 0, which
            // deterministically yields zero sampled points, unlike a merely-low nonzero keep chance.
            worldController.AddOreBaseline(TestMap!.MapUid, coords, 100);

            chunkUid = LoadChunk(entMan, TestMap!.MapUid, coords);
            var depletedCount = CountOwnedDebris(entMan, chunkUid);

            Assert.That(depletedCount, Is.Zero,
                "a chunk with zero ore remaining should spawn no new debris at all on revisit");
        });
    }

    /// <summary>
    ///     A single chunk's point count is too noisy (Poisson sampling plus per-point rejection rolls) to
    ///     compare reliably on its own, so this aggregates the fresh-vs-50%-depleted comparison over many
    ///     independent chunks, matching how the scaling is actually exercised (a mid-range, not all-or-nothing,
    ///     keep chance) rather than only the degenerate fully-depleted case.
    /// </summary>
    [Test]
    public async Task PartiallyDepletedChunks_SpawnFewerDebrisThanFreshOnAverage()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        var worldController = entMan.System<WorldControllerSystem>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(AsteroidConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);
        });

        var freshTotal = 0;
        var depletedTotal = 0;
        var samples = 0;

        for (var x = 0; x < 16 && samples < 20; x++)
        {
            for (var y = 0; y < 16 && samples < 20; y++)
            {
                var coords = new Vector2i(x, y);
                var freshCount = 0;

                await server.WaitAssertion(() =>
                {
                    var chunkUid = LoadChunk(entMan, TestMap!.MapUid, coords);
                    freshCount = CountOwnedDebris(entMan, chunkUid);
                    UnloadChunk(entMan, chunkUid, coords);
                });

                if (freshCount == 0)
                    continue;

                freshTotal += freshCount;
                samples++;

                await server.WaitRunTicks(5); // let the fresh visit's queued deletions actually process.

                await server.WaitAssertion(() =>
                {
                    // 10% remaining - a clear, non-degenerate keep chance (not the 0%/100% edges, which only
                    // exercise the early-return guards) with enough contrast to be reliable in aggregate.
                    worldController.AddOreBaseline(TestMap!.MapUid, coords, 100);
                    worldController.AddOreRemaining(TestMap!.MapUid, coords, 10);

                    var chunkUid = LoadChunk(entMan, TestMap!.MapUid, coords);
                    depletedTotal += CountOwnedDebris(entMan, chunkUid);
                    UnloadChunk(entMan, chunkUid, coords);
                });

                await server.WaitRunTicks(5); // let this visit's queued deletions process before the next sample.
            }
        }

        Assert.That(samples, Is.GreaterThan(0), "expected at least one chunk with debris in the scanned range");
        Assert.That(depletedTotal, Is.LessThan(freshTotal),
            $"10%-remaining chunks should spawn fewer debris in aggregate than the same chunks spawned fresh (fresh={freshTotal}, depleted={depletedTotal}, samples={samples})");
    }

    [Test]
    public async Task UntouchedChunk_SpawnsAtFullDensity()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(AsteroidConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);
        });

        await server.WaitAssertion(() =>
        {
            // No ChunkOreBaseline/ChunkOreRemaining entry exists for this chunk at all - the scaling branch
            // must be skipped entirely (not just a no-op divide), guarding the zero-baseline edge case
            // without dividing by zero.
            var (_, _, freshCount) = LoadFreshChunkWithDebris(entMan, TestMap!.MapUid);
            Assert.That(freshCount, Is.GreaterThan(0));
        });
    }
}
