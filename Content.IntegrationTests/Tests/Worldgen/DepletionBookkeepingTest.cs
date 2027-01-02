#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Worldgen;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Server.Worldgen.Prototypes;
using Content.Server.Worldgen.Systems;
using Content.Shared.CCVar;
using Content.Shared.Gatherable.Components;
using Content.Shared.Mining.Components;
using System;
using System.Collections.Generic;
using System.Linq;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Worldgen;

[TestFixture]
public sealed class DepletionBookkeepingTest : GameTest
{
    // Pure server-side bookkeeping test that churns through many debris grids rapidly;
    // a connected client's PVS replication can't keep up with that pace, so run disconnected.
    public override PoolSettings PoolSettings => PsDisconnected;

    private const string AsteroidConfigId = "DepletionBookkeepingTestConfig";
    private const string IronrockConfigId = "IronrockDepletionTestConfig";
    private const string ScrapConfigId = "ScrapDepletionTestConfig";

    [TestPrototypes]
    private const string Prototypes = $$"""
        - type: worldgenConfig
          id: {{AsteroidConfigId}}
          components:
            - type: WorldController
            - type: BiomeSelection
              biomes:
                - AsteroidsStandard
        - type: spaceBiome
          id: IronrockOnlyTestBiome
          priority: 0
          noiseRanges: {}
          chunkComponents:
            - type: DebrisFeaturePlacerController
              densityNoiseChannel: Density
            - type: SimpleDebrisSelector
              debrisTable:
                - id: IronrockDebrisSmall
        - type: worldgenConfig
          id: {{IronrockConfigId}}
          components:
            - type: WorldController
            - type: BiomeSelection
              biomes:
                - IronrockOnlyTestBiome
        - type: spaceBiome
          id: ScrapOnlyTestBiome
          priority: 0
          noiseRanges: {}
          chunkComponents:
            - type: DebrisFeaturePlacerController
              densityNoiseChannel: Density
            - type: SimpleDebrisSelector
              debrisTable:
                - id: ScrapDebrisSmall
        - type: worldgenConfig
          id: {{ScrapConfigId}}
          components:
            - type: WorldController
            - type: BiomeSelection
              biomes:
                - ScrapOnlyTestBiome
        """;

    [SidedDependency(Side.Server)]
    private ISerializationManager _serMan = null!;

    [SidedDependency(Side.Server)]
    private IConfigurationManager _cfg = null!;

    private EntityUid LoadChunk(IEntityManager entMan, EntityUid mapUid, Vector2i coords)
    {
        var controller = entMan.System<WorldControllerSystem>();
        var chunkUid = controller.GetOrCreateChunk(coords, mapUid)!.Value;
        var chunkComp = entMan.GetComponent<WorldChunkComponent>(chunkUid);

        var loadEv = new WorldChunkLoadedEvent(chunkUid, chunkComp.Coordinates);
        entMan.EventBus.RaiseLocalEvent(chunkUid, ref loadEv);
        return chunkUid;
    }

    /// <summary>
    ///     Debris content (ore walls) is populated lazily via LocalStructureLoadedEvent, normally gated on a
    ///     player being physically close - in tests there's no player, so this raises it directly on each
    ///     debris grid to force content generation.
    /// </summary>
    private void PopulateDebris(IEntityManager entMan, List<EntityUid> debris)
    {
        foreach (var uid in debris)
        {
            var ev = new LocalStructureLoadedEvent();
            entMan.EventBus.RaiseLocalEvent(uid, ev);
        }
    }

    /// <summary>
    ///     AsteroidsStandard's debris density and ore-wall placement are both driven by procedural noise/RNG
    ///     seeded per test run, so not every chunk coordinate is guaranteed to spawn debris with any ore in it.
    ///     Scans a small deterministic range of candidates and loads+populates the first one that actually
    ///     produces at least one gatherable ore entity.
    /// </summary>
    private (EntityUid ChunkUid, Vector2i Coords, List<EntityUid> Debris) LoadChunkWithDebris(
        IEntityManager entMan, EntityLookupSystem lookup, EntityUid mapUid, int xOffset = 0)
    {
        for (var x = xOffset; x < xOffset + 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                var coords = new Vector2i(x, y);
                var chunkUid = LoadChunk(entMan, mapUid, coords);
                var debris = GetOwnedDebris(entMan, chunkUid);

                var total = 0;
                if (debris.Count > 0)
                {
                    PopulateDebris(entMan, debris);
                    foreach (var grid in debris)
                        total += CountGatherableChildren(entMan, lookup, grid);
                }

                if (total > 0)
                    return (chunkUid, coords, debris);

                // Not a keeper - tear it back down so the scan doesn't litter the map with
                // dozens of abandoned, never-unloaded debris grids.
                UnloadChunk(entMan, chunkUid, coords);
            }
        }

        Assert.Fail("No chunk in the scanned 8x8 range produced any gatherable ore - check AsteroidsStandard's density channel and debris floor plan tables.");
        throw new InvalidOperationException(); // unreachable, satisfies the compiler.
    }

    private void UnloadChunk(IEntityManager entMan, EntityUid chunkUid, Vector2i coords)
    {
        var unloadEv = new WorldChunkUnloadedEvent(chunkUid, coords);
        entMan.EventBus.RaiseLocalEvent(chunkUid, ref unloadEv);
    }

    private List<EntityUid> GetOwnedDebris(IEntityManager entMan, EntityUid chunkUid)
    {
        var result = new List<EntityUid>();
        foreach (var (uid, comp) in entMan.AllComponentsList<OwnedDebrisComponent>())
        {
            if (comp.OwningController == chunkUid && entMan.EntityExists(uid))
                result.Add(uid);
        }
        return result;
    }

    private int CountGatherableChildren(IEntityManager entMan, EntityLookupSystem lookup, EntityUid grid)
    {
        var set = new HashSet<Entity<GatherableComponent>>();
        lookup.GetGridEntities(grid, set);
        return set.Count;
    }

    /// <summary>
    ///     Finds any one gatherable ore entity among the children of the given debris grids.
    /// </summary>
    private EntityUid FindGatherableChild(IEntityManager entMan, EntityLookupSystem lookup, List<EntityUid> grids)
    {
        foreach (var grid in grids)
        {
            var set = new HashSet<Entity<GatherableComponent>>();
            lookup.GetGridEntities(grid, set);
            if (set.Count > 0)
                return set.First().Owner;
        }

        Assert.Fail("No gatherable child entity found among the given debris grids.");
        throw new InvalidOperationException(); // unreachable, satisfies the compiler.
    }

    [Test]
    public async Task ChunkUnload_RecordsBaselineAndRemainingOreCounts()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        var lookup = entMan.System<EntityLookupSystem>();
        await Pair.CreateTestMap();

        Vector2i coords = default;
        EntityUid chunkUid = default;
        int baseline = 0;

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(AsteroidConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);

            var (loadedChunkUid, loadedCoords, debris) = LoadChunkWithDebris(entMan, lookup, TestMap!.MapUid);
            chunkUid = loadedChunkUid;
            coords = loadedCoords;

            foreach (var grid in debris)
                baseline += CountGatherableChildren(entMan, lookup, grid);

            // Mine out one ore entity to simulate player mining.
            entMan.QueueDeleteEntity(FindGatherableChild(entMan, lookup, debris));
        });

        await server.WaitRunTicks(1);

        await server.WaitAssertion(() =>
        {
            UnloadChunk(entMan, chunkUid, coords);

            var controller = entMan.GetComponent<WorldControllerComponent>(TestMap!.MapUid);
            Assert.That(controller.ChunkOreBaseline[coords], Is.EqualTo(baseline));
            Assert.That(controller.ChunkOreRemaining[coords], Is.EqualTo(baseline - 1));
        });
    }

    [Test]
    public async Task RepeatedLoadUnloadCycles_AccumulateRatherThanReset()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        var lookup = entMan.System<EntityLookupSystem>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(AsteroidConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);
        });

        // DebrisFeaturePlacerControllerComponent.OnDebrisShutdown only clears a debris's OwnedDebris entry
        // when Terminating(uid) is observed true; occasionally (a pre-existing, unrelated lifecycle-timing
        // gap) it isn't, leaving a stale null entry that permanently blocks that one chunk from ever
        // re-spawning debris (OnChunkLoaded sees OwnedDebris.Count != 0 and reuses the now-empty point list).
        // Retry with a fresh, never-before-touched chunk range when that happens, rather than treating it
        // as this test's own failure.
        Vector2i coords = default;
        EntityUid chunkUid = default;
        int firstBaseline = 0;
        int secondBaseline = 0;
        var succeeded = false;

        for (var attempt = 0; attempt < 20 && !succeeded; attempt++)
        {
            var xOffset = attempt * 8;
            firstBaseline = 0;
            secondBaseline = 0;

            // Cycle 1: load then unload, no mining.
            await server.WaitAssertion(() =>
            {
                var (loadedChunkUid, loadedCoords, debris) = LoadChunkWithDebris(entMan, lookup, TestMap!.MapUid, xOffset);
                chunkUid = loadedChunkUid;
                coords = loadedCoords;
                foreach (var grid in debris)
                    firstBaseline += CountGatherableChildren(entMan, lookup, grid);

                UnloadChunk(entMan, chunkUid, coords);
            });

            await server.WaitRunTicks(5); // let the queued deletions from cycle 1 actually process.

            // Cycle 2: load the same chunk again (re-spawns since the prior debris is gone), mine one, then unload.
            await server.WaitAssertion(() =>
            {
                chunkUid = LoadChunk(entMan, TestMap!.MapUid, coords);
                var debris = GetOwnedDebris(entMan, chunkUid);
                if (debris.Count == 0)
                    return; // Hit the stale-entry race; the outer loop will retry on a fresh chunk.

                PopulateDebris(entMan, debris);
                foreach (var grid in debris)
                    secondBaseline += CountGatherableChildren(entMan, lookup, grid);

                if (secondBaseline == 0)
                    return; // Unlucky floor-plan roll produced no ore this time; retry on a fresh chunk.

                entMan.QueueDeleteEntity(FindGatherableChild(entMan, lookup, debris));
                succeeded = true;
            });

            if (!succeeded)
                await server.WaitAssertion(() => UnloadChunk(entMan, chunkUid, coords));
        }

        Assert.That(succeeded, Is.True,
            "expected at least one of 20 chunk attempts to spawn debris again on reload");

        await server.WaitRunTicks(1);

        await server.WaitAssertion(() =>
        {
            UnloadChunk(entMan, chunkUid, coords);
        });

        await server.WaitAssertion(() =>
        {
            var controller = entMan.GetComponent<WorldControllerComponent>(TestMap!.MapUid);
            Assert.That(controller.ChunkOreBaseline[coords], Is.EqualTo(firstBaseline + secondBaseline),
                "baseline must accumulate across both loads, not just reflect the most recent one");
            Assert.That(controller.ChunkOreRemaining[coords], Is.EqualTo(firstBaseline + secondBaseline - 1),
                "remaining must accumulate across both unloads, not just reflect the most recent one");
        });
    }

    [Test]
    public async Task WorldControllerComponent_DepletionDictsSurviveSaveLoad()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        var mapLoader = entMan.System<MapLoaderSystem>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var worldController = entMan.System<WorldControllerSystem>();
        var resManager = server.ResolveDependency<IResourceManager>();
        var mapPath = new ResPath("/Maps/Test/DepletionBookkeepingSaveLoadTest.yml");

        var coords = new Vector2i(3, 4);
        MapId savedMapId = default;

        await server.WaitAssertion(() =>
        {
            resManager.UserData.CreateDir(mapPath.Directory);

            mapSystem.CreateMap(out var mapId);
            savedMapId = mapId;
            var mapUid = mapSystem.GetMap(mapId);

            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(AsteroidConfigId);
            config.Apply(mapUid, _serMan, entMan);

            // Populate the dicts directly via the public bookkeeping API - this test is only about the
            // dictionaries surviving serialization, not about real debris/mining, so it doesn't need to
            // spawn or unload any debris grids.
            worldController.AddOreBaseline(mapUid, coords, 5);
            worldController.AddOreRemaining(mapUid, coords, 3);

            var controller = entMan.GetComponent<WorldControllerComponent>(mapUid);
            Assert.That(controller.ChunkOreBaseline, Does.ContainKey(coords));
            Assert.That(controller.ChunkOreRemaining, Does.ContainKey(coords));
        });

        await server.WaitAssertion(() =>
        {
            Assert.That(mapLoader.TrySaveMap(savedMapId, mapPath));
        });

        await server.WaitIdleAsync();

        MapId newMapId = default;
        await server.WaitAssertion(() =>
        {
            mapSystem.DeleteMap(savedMapId);
            Assert.That(mapLoader.TryLoadMap(mapPath, out var map, out _));
            newMapId = map!.Value.Comp.MapId;
        });

        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            var newMapUid = mapSystem.GetMap(newMapId);
            var controller = entMan.GetComponent<WorldControllerComponent>(newMapUid);
            Assert.That(controller.ChunkOreBaseline[coords], Is.EqualTo(5));
            Assert.That(controller.ChunkOreRemaining[coords], Is.EqualTo(3));
        });
    }

    /// <summary>
    ///     Ore walls that drop loot via OreVeinComponent on destruction (e.g. the Ironrock family) carry no
    ///     GatherableComponent at all - only the "reuse prior points" style Wall/Chromite/Andesite families do.
    ///     IronrockOnlyTestBiome's debris table spawns nothing else, so any nonzero baseline here proves
    ///     OreVein-bearing walls are counted, not just GatherableComponent ones.
    /// </summary>
    private int CountOreChildren(IEntityManager entMan, EntityLookupSystem lookup, EntityUid grid)
    {
        var gatherable = new HashSet<Entity<GatherableComponent>>();
        lookup.GetGridEntities(grid, gatherable);
        var oreVein = new HashSet<Entity<OreVeinComponent>>();
        lookup.GetGridEntities(grid, oreVein);

        var uids = new HashSet<EntityUid>();
        foreach (var e in gatherable)
            uids.Add(e.Owner);
        foreach (var e in oreVein)
            uids.Add(e.Owner);
        return uids.Count;
    }

    [Test]
    public async Task IronrockDebris_ContributesToOreBaseline()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        var lookup = entMan.System<EntityLookupSystem>();
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(IronrockConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);

            for (var x = 0; x < 8; x++)
            {
                for (var y = 0; y < 8; y++)
                {
                    var coords = new Vector2i(x, y);
                    var chunkUid = LoadChunk(entMan, TestMap!.MapUid, coords);
                    var debris = GetOwnedDebris(entMan, chunkUid);
                    if (debris.Count == 0)
                    {
                        UnloadChunk(entMan, chunkUid, coords);
                        continue;
                    }

                    PopulateDebris(entMan, debris);
                    var total = 0;
                    foreach (var grid in debris)
                        total += CountOreChildren(entMan, lookup, grid);

                    UnloadChunk(entMan, chunkUid, coords);

                    if (total == 0)
                        continue; // density noise produced no content here - try the next coordinate.

                    var controller = entMan.GetComponent<WorldControllerComponent>(TestMap!.MapUid);
                    Assert.That(controller.ChunkOreBaseline.GetValueOrDefault(coords), Is.EqualTo(total),
                        $"Ironrock-only debris at {coords} should record its ore walls (OreVein-bearing, " +
                        "no GatherableComponent) in the chunk's ore baseline.");
                    return;
                }
            }

            Assert.Fail("No chunk in the scanned 8x8 range produced any Ironrock debris content - check IronrockOnlyTestBiome's density channel.");
        });
    }

    /// <summary>
    ///     Scrap wrecks populate WallSolid (a construction-capable entity) on their Plating tiles at prob: 1.
    ///     ConstructionSystem.OnConstructionMapInit strips OwnedDebrisComponent from any grid a construction-
    ///     capable entity map-inits onto - meant to stop worldgen garbage-collecting a grid a player has built
    ///     on, but it fires just as readily for a wreck's own baked-in scenery, before any player is involved.
    /// </summary>
    [Test]
    public async Task PopulatingScrapWreck_DoesNotDisownTheDebrisGrid()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(ScrapConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);

            for (var x = 0; x < 8; x++)
            {
                for (var y = 0; y < 8; y++)
                {
                    var coords = new Vector2i(x, y);
                    var chunkUid = LoadChunk(entMan, TestMap!.MapUid, coords);
                    var debris = GetOwnedDebris(entMan, chunkUid);
                    if (debris.Count == 0)
                    {
                        UnloadChunk(entMan, chunkUid, coords);
                        continue;
                    }

                    PopulateDebris(entMan, debris);

                    foreach (var grid in debris)
                    {
                        Assert.That(entMan.HasComponent<OwnedDebrisComponent>(grid), Is.True,
                            $"Debris grid {grid} should still be owned after populating its scrap wreck " +
                            "content - ConstructionSystem shouldn't disown it just for spawning WallSolid.");
                    }

                    return;
                }
            }

            Assert.Fail("No chunk in the scanned 8x8 range produced any scrap debris - check ScrapOnlyTestBiome's density channel.");
        });
    }

    /// <summary>
    ///     Every other test in this file raises WorldChunkLoadedEvent/WorldChunkUnloadedEvent directly,
    ///     bypassing WorldControllerSystem's real tick-driven loader-detection and unload-delay timer
    ///     entirely. This one drives that real path instead: a WorldLoaderComponent loads the chunk, removing
    ///     it lets the configured worldgen.chunk_unload_delay elapse in real simulated ticks, and
    ///     UpdateLoadedChunks (called from WorldControllerSystem.Update every tick) should unload it on its
    ///     own, recording depletion bookkeeping exactly as the directly-raised-event tests already prove it
    ///     does when invoked manually.
    /// </summary>
    [Test]
    public async Task RealLoaderTimer_UnloadsChunkAfterConfiguredDelay()
    {
        var server = Pair.Server;
        var entMan = server.EntMan;
        await Pair.CreateTestMap();

        var coords = new Vector2i(0, 0);
        EntityUid chunkUid = default;
        EntityUid loaderUid = default;
        var previousDelay = _cfg.GetCVar(CCVars.WorldChunkUnloadDelay);

        await server.WaitAssertion(() =>
        {
            _cfg.SetCVar(CCVars.WorldChunkUnloadDelay, 1); // 1 simulated second, for a fast test.

            var config = server.ProtoMan.Index<WorldgenConfigPrototype>(AsteroidConfigId);
            config.Apply(TestMap!.MapUid, _serMan, entMan);

            var worldPos = WorldGen.ChunkToWorldCoordsCentered(coords);
            loaderUid = entMan.Spawn(null, new MapCoordinates(worldPos, TestMap!.MapId));
            entMan.EnsureComponent<WorldLoaderComponent>(loaderUid);
        });

        // CheckChunksToLoad only runs once every 60 ticks (WorldControllerSystem.ChunkLoaderTickDelay) -
        // wait a full cycle plus margin so it's guaranteed to notice the loader and load the chunk.
        await server.WaitRunTicks(130);

        await server.WaitAssertion(() =>
        {
            var controller = entMan.System<WorldControllerSystem>();
            chunkUid = controller.GetOrCreateChunk(coords, TestMap!.MapUid)!.Value;
            Assert.That(entMan.HasComponent<LoadedChunkComponent>(chunkUid), Is.True,
                "the chunk should have loaded via the real WorldLoaderComponent-detection path.");

            entMan.DeleteEntity(loaderUid); // nothing loading it anymore - eligible to unload once the delay passes.
        });

        // 1 configured second at the default 30 TPS is 30 ticks; wait well past that for margin.
        await server.WaitRunTicks(90);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<LoadedChunkComponent>(chunkUid), Is.False,
                "the real chunk_unload_delay timer in WorldControllerSystem.UpdateLoadedChunks should have " +
                "unloaded the chunk on its own, not just when a test raises the unload event directly - the " +
                "other tests in this file already prove OnChunkUnloaded's bookkeeping is correct once that " +
                "real event fires.");

            _cfg.SetCVar(CCVars.WorldChunkUnloadDelay, previousDelay);
        });
    }
}
