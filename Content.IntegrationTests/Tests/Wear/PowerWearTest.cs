using Content.IntegrationTests.Fixtures;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Mobs.Components;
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

            var repaired = new MachineWearRepairedEvent(uid, WasFailed: true);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref repaired);

            Assert.That(battery.CanDischarge, Is.True);
        });
    }

    [Test]
    public async Task RepairingAMachineThatWasNeverFailed_DoesNotReEnergizeADeliberatelyOffBreaker()
    {
        // Final review finding I8: repair is allowed at any wear level, not just on a failed machine, so
        // repairing a machine the player deliberately switched off themselves (breaker open, not due to
        // failure) must not unconditionally restore it.
        var map = await Pair.CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            SEntMan.AddComponent<WearComponent>(uid);
            var battery = SEntMan.AddComponent<PowerNetworkBatteryComponent>(uid);
            battery.CanDischarge = false; // deliberately switched off, never failed

            var repaired = new MachineWearRepairedEvent(uid, WasFailed: false);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref repaired);

            Assert.That(battery.CanDischarge, Is.False);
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

            var repaired = new MachineWearRepairedEvent(uid, WasFailed: true);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref repaired);

            Assert.That(apc.MainBreakerEnabled, Is.True);
        });
    }

    [Test]
    public async Task OnFailure_NearbyCrewTakesShockDamage_ButNotTheBatteryItselfOrNearbyStructures()
    {
        // Final review finding I9: BaseAPC carries InjurableComponent via StructuralInorganic, so the
        // shock-on-failure consequence must target living crew (MobStateComponent) specifically - never
        // any damageable entity in range, or repeated failures would eventually destroy the battery
        // itself (observed in testing: by the 9th failure) or nearby structures.
        var map = await Pair.CreateTestMap();
        var listener = Server.System<DamageDeltaListenerSystem>();
        listener.LastDamage = null;
        listener.DamagedEntities.Clear();

        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnAttachedTo(null, map.GridCoords);
            SEntMan.AddComponent<WearComponent>(uid);
            SEntMan.AddComponent<PowerNetworkBatteryComponent>(uid);
            SEntMan.AddComponent<DamageableComponent>(uid);
            SEntMan.AddComponent<InjurableComponent>(uid);
            SEntMan.AddComponent<DamageSpyComponent>(uid);

            var crewCoords = new EntityCoordinates(map.GridCoords.EntityId, 0.5f, 0f);
            var crew = SEntMan.SpawnAttachedTo(null, crewCoords);
            SEntMan.AddComponent<DamageableComponent>(crew);
            SEntMan.AddComponent<InjurableComponent>(crew);
            SEntMan.AddComponent<MobStateComponent>(crew);
            SEntMan.AddComponent<DamageSpyComponent>(crew);

            var failure = new MachineWearFailureEvent(uid);
            SEntMan.EventBus.RaiseLocalEvent(uid, ref failure);

            Assert.That(listener.LastDamage, Is.Not.Null);
            Assert.That(listener.LastDamage!.DamageDict["Shock"].Float(), Is.EqualTo(5f).Within(0.01f));
            Assert.That(listener.DamagedEntities, Does.Contain(crew));
            Assert.That(listener.DamagedEntities, Does.Not.Contain(uid));
        });
    }
}
