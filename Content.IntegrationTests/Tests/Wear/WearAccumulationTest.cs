using System;
using Content.IntegrationTests.Fixtures;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Wear;

[TestFixture]
[TestOf(typeof(WearComponent))]
public sealed class WearAccumulationTest : GameTest
{
    [Test]
    public async Task AddWear_AccumulatesProportionallyToLoadAndClampsAtOne()
    {
        var server = Pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var wearSystem = server.System<WearSystem>();
        var map = await Pair.CreateTestMap();

        EntityUid uid = default;
        WearComponent comp = null!;
        await server.WaitAssertion(() =>
        {
            uid = entMan.SpawnAttachedTo(null, map.GridCoords);
            comp = entMan.AddComponent<WearComponent>(uid);
            comp.WearPerLoadPerSecond = 0.1f;

            for (var i = 0; i < 5; i++)
            {
                wearSystem.AddWear(uid, loadFraction: 1f, frameTime: 1f);
            }

            Assert.That(comp.Wear, Is.EqualTo(0.5f).Within(0.0001f));

            wearSystem.AddWear(uid, loadFraction: 1f, frameTime: 10f);

            Assert.That(comp.Wear, Is.EqualTo(1.0f));
        });
    }

    [Test]
    public async Task AddWear_ZeroLoadNeverAccumulates()
    {
        var server = Pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var wearSystem = server.System<WearSystem>();
        var map = await Pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var uid = entMan.SpawnAttachedTo(null, map.GridCoords);
            var comp = entMan.AddComponent<WearComponent>(uid);
            comp.WearPerLoadPerSecond = 0.1f;

            wearSystem.AddWear(uid, loadFraction: 0f, frameTime: 5f);

            Assert.That(comp.Wear, Is.EqualTo(0f));
        });
    }

    [Test]
    public async Task FailedMachine_StopsAccumulatingAndStopsRollingForFailureAgain()
    {
        var server = Pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var wearSystem = server.System<WearSystem>();
        var listener = server.System<WearFailureListenerSystem>();
        listener.FailureCount = 0;
        var map = await Pair.CreateTestMap();

        EntityUid uid = default;
        WearComponent comp = null!;
        await server.WaitAssertion(() =>
        {
            uid = entMan.SpawnAttachedTo(null, map.GridCoords);
            comp = entMan.AddComponent<WearComponent>(uid);
            comp.Wear = 1.0f;
            comp.IsFailed = true;
            comp.FailureCheckInterval = TimeSpan.Zero;

            wearSystem.AddWear(uid, loadFraction: 1f, frameTime: 1f);
        });

        await server.WaitRunTicks(1);

        await server.WaitAssertion(() =>
        {
            Assert.That(comp.Wear, Is.EqualTo(1.0f));
            Assert.That(listener.FailureCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task HighWear_EventuallyRollsAFailure()
    {
        var server = Pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var listener = server.System<WearFailureListenerSystem>();
        listener.FailureCount = 0;
        var map = await Pair.CreateTestMap();

        EntityUid uid = default;
        WearComponent comp = null!;
        await server.WaitAssertion(() =>
        {
            uid = entMan.SpawnAttachedTo(null, map.GridCoords);
            comp = entMan.AddComponent<WearComponent>(uid);
            comp.Wear = 1.0f;
            comp.FailureChanceAtMaxWear = 1.0f;
            comp.FailureCheckInterval = TimeSpan.Zero;
            comp.IsFailed = false;
        });

        // Final review finding C3: the first tick after crossing the telegraph floor only arms the
        // failure-check timer (and fires a guaranteed spark) - it never rolls for failure on that same
        // tick. The roll itself happens on a later tick, once CurTime has advanced past NextFailureCheck.
        await server.WaitRunTicks(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(listener.FailureCount, Is.EqualTo(1));
            Assert.That(comp.IsFailed, Is.True);
        });
    }

    [Test]
    public async Task LowWear_NeverRollsFailureEvenWithGuaranteedChance()
    {
        // Below TelegraphTier1Threshold the machine has shown zero warning signs, so it must never
        // roll for failure even with a guaranteed-success chance and a due check.
        var server = Pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var listener = server.System<WearFailureListenerSystem>();
        listener.FailureCount = 0;
        var map = await Pair.CreateTestMap();

        EntityUid uid = default;
        WearComponent comp = null!;
        await server.WaitAssertion(() =>
        {
            uid = entMan.SpawnAttachedTo(null, map.GridCoords);
            comp = entMan.AddComponent<WearComponent>(uid);
            comp.Wear = 0.1f;
            comp.TelegraphTier1Threshold = 0.34f;
            comp.FailureChanceAtMaxWear = 1.0f;
            comp.FailureCheckInterval = TimeSpan.Zero;
            comp.IsFailed = false;
        });

        await server.WaitRunTicks(1);

        await server.WaitAssertion(() =>
        {
            Assert.That(listener.FailureCount, Is.EqualTo(0));
            Assert.That(comp.IsFailed, Is.False);
            Assert.That(comp.Wear, Is.EqualTo(0.1f));
            Assert.That(comp.NextFailureCheck, Is.EqualTo(default(TimeSpan)));
        });
    }

    [Test]
    public async Task WearComponent_SurvivesSaveLoad()
    {
        var server = Pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapLoader = entMan.System<MapLoaderSystem>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var resManager = server.ResolveDependency<IResourceManager>();
        var mapPath = new ResPath($"/Maps/Test/WearSaveLoad-{Guid.NewGuid():N}.yml");

        var map = await Pair.CreateTestMap();
        var mapId = map.MapId;

        await server.WaitAssertion(() =>
        {
            var uid = entMan.SpawnAttachedTo(null, map.GridCoords);
            var comp = entMan.AddComponent<WearComponent>(uid);
            comp.Wear = 0.42f;
            comp.IsFailed = true;

            resManager.UserData.CreateDir(mapPath.Directory);
            Assert.That(mapLoader.TrySaveMap(mapId, mapPath));
        });

        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            mapSystem.DeleteMap(mapId);
        });

        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            Assert.That(mapLoader.TryLoadMap(mapPath, out _, out var grids));

            var found = false;
            foreach (var grid in grids!)
            {
                var children = entMan.GetComponent<TransformComponent>(grid.Owner).ChildEnumerator;
                while (children.MoveNext(out var child))
                {
                    if (!entMan.TryGetComponent<WearComponent>(child, out var wear))
                        continue;

                    found = true;
                    Assert.That(wear.Wear, Is.EqualTo(0.42f));
                    Assert.That(wear.IsFailed, Is.True);
                }
            }

            Assert.That(found, Is.True);
        });
    }
}
