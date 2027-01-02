#nullable enable annotations
using Content.IntegrationTests.Fixtures;
using Content.Server.Doors.Systems;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Content.Shared.Mobs.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Wear;

[TestFixture]
[TestOf(typeof(AirlockWearSystem))]
public sealed class AirlockWearTest : GameTest
{
    [Test]
    public async Task EachCycle_AddsAFixedWearPulse()
    {
        // Final review finding I5 (and the matching ledger gap: no test drove a real Airlock prototype
        // through an actual cycle): DoorStateChangedEvent fires for Opening/Open/Closing/Closed, so a
        // naive test that raises it synthetically N times isn't exercising the real bug (pulsing on
        // every transition, 4x the intended rate) or its fix (pulsing only on Opening). Drive a real
        // "Airlock" prototype through one genuine open/close cycle via the door state machine itself.
        var map = await Pair.CreateTestMap();
        var doorSystem = Server.System<DoorSystem>();

        EntityUid uid = default;
        WearComponent wear = null!;
        DoorComponent door = null!;

        await Server.WaitAssertion(() =>
        {
            var coords = new EntityCoordinates(map.GridCoords.EntityId, 0f, 0f);
            uid = SSpawnAtPosition("Airlock", coords);
            wear = SEntMan.GetComponent<WearComponent>(uid);
            door = SEntMan.GetComponent<DoorComponent>(uid);

            doorSystem.StartOpening(uid, door);
        });

        await Server.WaitRunTicks(120);

        await Server.WaitAssertion(() =>
        {
            Assert.That(door.State, Is.EqualTo(DoorState.Open));

            doorSystem.StartClosing(uid, door);
        });

        await Server.WaitRunTicks(120);

        await Server.WaitAssertion(() =>
        {
            Assert.That(door.State, Is.EqualTo(DoorState.Closed));

            // Exactly one pulse for the whole open-close cycle, not one per transition.
            Assert.That(wear.Wear, Is.EqualTo(wear.WearPerDoorCycle).Within(0.0001f));
        });
    }

    [Test]
    public async Task FailedAirlock_CannotBeOpened_UntilRepaired()
    {
        var map = await Pair.CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            var wear = SEntMan.AddComponent<WearComponent>(uid);
            wear.IsFailed = true;

            var ev = new BeforeDoorOpenedEvent();
            SEntMan.EventBus.RaiseLocalEvent(uid, ev);
            Assert.That(ev.Cancelled, Is.True);

            // Mirrors WearSystem.OnRepairDoAfter, which resets IsFailed before raising the event.
            wear.IsFailed = false;
            var repaired = new MachineWearRepairedEvent(uid, WasFailed: true);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref repaired);

            var ev2 = new BeforeDoorOpenedEvent();
            SEntMan.EventBus.RaiseLocalEvent(uid, ev2);
            Assert.That(ev2.Cancelled, Is.False);
        });
    }

    [Test]
    public async Task OnFailure_NearbyCrewTakesShockDamage_ButNotNearbyStructures()
    {
        // Final review finding I9: the shock-on-failure consequence must target living crew
        // (MobStateComponent) specifically, never any damageable entity in range - so a nearby
        // structure (or the failing airlock itself) is never destroyed by its own repeated failures.
        var map = await Pair.CreateTestMap();
        var listener = Server.System<DamageDeltaListenerSystem>();
        listener.LastDamage = null;
        listener.DamagedEntities.Clear();

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            SEntMan.AddComponent<WearComponent>(uid);
            SEntMan.AddComponent<AirlockComponent>(uid);

            var crewCoords = new EntityCoordinates(map.GridCoords.EntityId, 0.5f, 0f);
            var crew = SEntMan.SpawnAttachedTo(null, crewCoords);
            SEntMan.AddComponent<DamageableComponent>(crew);
            SEntMan.AddComponent<InjurableComponent>(crew);
            SEntMan.AddComponent<MobStateComponent>(crew);
            SEntMan.AddComponent<DamageSpyComponent>(crew);

            var structureCoords = new EntityCoordinates(map.GridCoords.EntityId, -0.5f, 0f);
            var structure = SEntMan.SpawnAttachedTo(null, structureCoords);
            SEntMan.AddComponent<DamageableComponent>(structure);
            SEntMan.AddComponent<InjurableComponent>(structure);
            SEntMan.AddComponent<DamageSpyComponent>(structure);

            var failure = new MachineWearFailureEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref failure);

            Assert.That(listener.LastDamage, Is.Not.Null);
            Assert.That(listener.LastDamage!.DamageDict["Shock"].Float(), Is.EqualTo(5f).Within(0.01f));
            Assert.That(listener.DamagedEntities, Does.Contain(crew));
            Assert.That(listener.DamagedEntities, Does.Not.Contain(structure));
            Assert.That(listener.DamagedEntities, Does.Not.Contain(uid));
        });
    }
}
