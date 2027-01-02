#nullable enable annotations
using Content.IntegrationTests.Fixtures;
using Content.Server.Doors.Systems;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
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
        var map = await Pair.CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            var wear = SEntMan.AddComponent<WearComponent>(uid);

            for (var i = 0; i < 10; i++)
            {
                var ev = new DoorStateChangedEvent(DoorState.Closed);
                SEntMan.EventBus.RaiseLocalEvent(uid, ev);
            }

            Assert.That(wear.Wear, Is.EqualTo(0.1f).Within(0.001f));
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
            var repaired = new MachineWearRepairedEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref repaired);

            var ev2 = new BeforeDoorOpenedEvent();
            SEntMan.EventBus.RaiseLocalEvent(uid, ev2);
            Assert.That(ev2.Cancelled, Is.False);
        });
    }

    [Test]
    public async Task OnFailure_NearbyDamageableEntityTakesShockDamage()
    {
        var map = await Pair.CreateTestMap();
        var listener = Server.System<DamageDeltaListenerSystem>();
        listener.LastDamage = null;

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            SEntMan.AddComponent<WearComponent>(uid);
            SEntMan.AddComponent<AirlockComponent>(uid);

            var dummyCoords = new EntityCoordinates(map.GridCoords.EntityId, 0.5f, 0f);
            var dummy = SEntMan.SpawnAttachedTo(null, dummyCoords);
            SEntMan.AddComponent<DamageableComponent>(dummy);
            SEntMan.AddComponent<InjurableComponent>(dummy);
            SEntMan.AddComponent<DamageSpyComponent>(dummy);

            var failure = new MachineWearFailureEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref failure);

            Assert.That(listener.LastDamage, Is.Not.Null);
            Assert.That(listener.LastDamage!.DamageDict["Shock"].Float(), Is.EqualTo(5f).Within(0.01f));
        });
    }
}
