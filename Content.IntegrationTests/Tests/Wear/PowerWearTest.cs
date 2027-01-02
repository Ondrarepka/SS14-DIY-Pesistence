using Content.IntegrationTests.Fixtures;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Damage.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Wear;

[TestFixture]
[TestOf(typeof(PowerWearSystem))]
public sealed class PowerWearTest : GameTest
{
    [Test]
    public async Task HighLoadBattery_AccumulatesWearFasterThanIdleOne()
    {
        var map = await Pair.CreateTestMap();

        EntityUid fullLoad = default;
        WearComponent fullWear = null!;
        EntityUid idle = default;
        WearComponent idleWear = null!;

        await Server.WaitAssertion(() =>
        {
            fullLoad = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            fullWear = SEntMan.AddComponent<WearComponent>(fullLoad);
            var fullBattery = SEntMan.AddComponent<PowerNetworkBatteryComponent>(fullLoad);
            fullBattery.MaxSupply = 100f;
            fullBattery.CurrentSupply = 100f;

            idle = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            idleWear = SEntMan.AddComponent<WearComponent>(idle);
            var idleBattery = SEntMan.AddComponent<PowerNetworkBatteryComponent>(idle);
            idleBattery.MaxSupply = 100f;
            idleBattery.CurrentSupply = 0f;
        });

        await Server.WaitRunTicks(10);

        await Server.WaitAssertion(() =>
        {
            Assert.That(fullWear.Wear, Is.GreaterThan(idleWear.Wear));
            Assert.That(idleWear.Wear, Is.EqualTo(0f));
        });
    }

    [Test]
    public async Task ZeroMaxSupply_NeverWearsAndNeverDivides()
    {
        var map = await Pair.CreateTestMap();

        EntityUid uid = default;
        WearComponent wear = null!;

        await Server.WaitAssertion(() =>
        {
            uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            wear = SEntMan.AddComponent<WearComponent>(uid);
            var battery = SEntMan.AddComponent<PowerNetworkBatteryComponent>(uid);
            battery.MaxSupply = 0f;
            battery.CurrentSupply = 0f;
        });

        await Server.WaitRunTicks(10);

        await Server.WaitAssertion(() =>
        {
            Assert.That(wear.Wear, Is.EqualTo(0f));
        });
    }

    [Test]
    public async Task OnFailure_BatteryCanDischargeIsDisabled_AndRestoredOnRepair()
    {
        var map = await Pair.CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            SEntMan.AddComponent<WearComponent>(uid);
            var battery = SEntMan.AddComponent<PowerNetworkBatteryComponent>(uid);
            battery.CanDischarge = true;

            var failure = new MachineWearFailureEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref failure);

            Assert.That(battery.CanDischarge, Is.False);

            var repaired = new MachineWearRepairedEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref repaired);

            Assert.That(battery.CanDischarge, Is.True);
        });
    }

    [Test]
    public async Task ApcFailure_AlsoTripsMainBreaker_AndRestoredOnRepair()
    {
        var map = await Pair.CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            SEntMan.AddComponent<WearComponent>(uid);
            SEntMan.AddComponent<PowerNetworkBatteryComponent>(uid);
            var apc = SEntMan.AddComponent<ApcComponent>(uid);
            apc.MainBreakerEnabled = true;

            var failure = new MachineWearFailureEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref failure);

            Assert.That(apc.MainBreakerEnabled, Is.False);

            var repaired = new MachineWearRepairedEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref repaired);

            Assert.That(apc.MainBreakerEnabled, Is.True);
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
            SEntMan.AddComponent<PowerNetworkBatteryComponent>(uid);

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
