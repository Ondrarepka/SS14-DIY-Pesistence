using Content.IntegrationTests.Tests.Atmos;
using Content.Server.Atmos.Piping.EntitySystems;
using Content.Server.Atmos.Piping.Unary.Components;
using Content.Server.Atmos.Piping.Unary.EntitySystems;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.Components;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Wear;

/// <summary>
/// Exercises <see cref="GasVentPumpSystem"/> and <see cref="GasVentScrubberSystem"/>'s integration with
/// the wear system: throughput feeds wear, a failed device stops moving gas until repaired, and vent
/// failure releases a burst of pipe gas.
/// </summary>
[TestFixture]
[TestOf(typeof(GasVentPumpSystem))]
[TestOf(typeof(GasVentScrubberSystem))]
public sealed class AtmosWearTest : AtmosTest
{
    protected override ResPath? TestMapPath => new("Maps/Test/Atmospherics/DeltaPressure/deltapressuretest.yml");

    private readonly record struct VentFixture(
        EntityUid Uid,
        GasVentPumpComponent Vent,
        WearComponent Wear,
        PipeNode Pipe,
        GasMixture Environment);

    /// <summary>
    /// Spawns a real "GasVentPump" at the given tile, fills its pipe with <paramref name="pipeMoles"/>
    /// moles of gas, and vacuums the tile it sits on so there's always a pressure delta to push gas
    /// through (bypassing the under-pressure lockout's leak-only throttling).
    /// </summary>
    private async Task<VentFixture> SpawnVent(Vector2i pos, float pipeMoles)
    {
        EntityUid uid = default;
        GasVentPumpComponent vent = null!;
        WearComponent wear = null!;
        PipeNode pipe = null!;
        GasMixture environment = null!;

        await Server.WaitAssertion(() =>
        {
            var coords = new EntityCoordinates(MapData.Grid.Owner, pos.X, pos.Y);
            uid = SSpawnAtPosition("GasVentPump", coords);

            // No power network wired up here; force it powered so we're testing atmos/wear, not power.
            SComp<ApcPowerReceiverComponent>(uid).Powered = true;

            // Form the single-node pipe network and (re)join the atmos device loop synchronously,
            // rather than waiting on real ticks for the queued node-group reflood to process.
            Server.System<NodeGroupSystem>().ForceUpdate();
            Server.System<AtmosDeviceSystem>().RejoinAtmosphere(SEntity<AtmosDeviceComponent>(uid));

            vent = SComp<GasVentPumpComponent>(uid);
            vent.PressureLockoutOverride = true;
            wear = SComp<WearComponent>(uid);

            Assert.That(Server.System<NodeContainerSystem>().TryGetNode(uid, vent.Inlet, out PipeNode p), Is.True);
            pipe = p;
            pipe.Air.Clear();
            pipe.Air.Temperature = Atmospherics.T20C;
            if (pipeMoles > 0f)
                pipe.Air.AdjustMoles(Gas.Nitrogen, pipeMoles);

            environment = SAtmos.GetTileMixture(MapData.Grid.Owner, MapData.MapUid, pos, true)!;
            environment.Clear();
        });

        return new VentFixture(uid, vent, wear, pipe, environment);
    }

    private readonly record struct ScrubberFixture(
        EntityUid Uid,
        GasVentScrubberComponent Scrubber,
        WearComponent Wear,
        PipeNode Outlet,
        GasMixture Environment);

    /// <summary>
    /// Spawns a real "GasVentScrubber" at the given tile and fills the *tile* (not the pipe — a
    /// scrubber pulls gas from the environment into its outlet pipe) with <paramref name="environmentMoles"/>
    /// moles of gas.
    /// </summary>
    private async Task<ScrubberFixture> SpawnScrubber(Vector2i pos, float environmentMoles)
    {
        EntityUid uid = default;
        GasVentScrubberComponent scrubber = null!;
        WearComponent wear = null!;
        PipeNode outlet = null!;
        GasMixture environment = null!;

        await Server.WaitAssertion(() =>
        {
            var coords = new EntityCoordinates(MapData.Grid.Owner, pos.X, pos.Y);
            uid = SSpawnAtPosition("GasVentScrubber", coords);

            // No power network wired up here; force it powered so we're testing atmos/wear, not power.
            SComp<ApcPowerReceiverComponent>(uid).Powered = true;

            // Form the single-node pipe network and (re)join the atmos device loop synchronously,
            // rather than waiting on real ticks for the queued node-group reflood to process.
            Server.System<NodeGroupSystem>().ForceUpdate();
            Server.System<AtmosDeviceSystem>().RejoinAtmosphere(SEntity<AtmosDeviceComponent>(uid));

            scrubber = SComp<GasVentScrubberComponent>(uid);
            wear = SComp<WearComponent>(uid);

            Assert.That(Server.System<NodeContainerSystem>().TryGetNode(uid, scrubber.OutletName, out PipeNode p), Is.True);
            outlet = p;
            outlet.Air.Clear();
            outlet.Air.Temperature = Atmospherics.T20C;

            environment = SAtmos.GetTileMixture(MapData.Grid.Owner, MapData.MapUid, pos, true)!;
            environment.Clear();
            environment.Temperature = Atmospherics.T20C;
            if (environmentMoles > 0f)
                environment.AdjustMoles(Gas.Nitrogen, environmentMoles);
        });

        return new ScrubberFixture(uid, scrubber, wear, outlet, environment);
    }

    private void RunAtmosTick()
    {
        SAtmos.RunProcessingFull(ProcessEnt, MapData.Grid.Owner, SAtmos.AtmosTickRate);
    }

    [Test]
    public async Task HighThroughputVent_WearsFasterThanLowThroughputOne()
    {
        var high = await SpawnVent(new Vector2i(1, 0), pipeMoles: 1000f);
        var low = await SpawnVent(new Vector2i(4, 0), pipeMoles: 0f);

        await Server.WaitAssertion(() =>
        {
            for (var i = 0; i < 5; i++)
                RunAtmosTick();

            Assert.That(high.Wear.Wear, Is.GreaterThan(low.Wear.Wear));
            Assert.That(low.Wear.Wear, Is.EqualTo(0f));
        });
    }

    [Test]
    public async Task FailedVent_StopsTransferringGasUntilRepaired()
    {
        var fixture = await SpawnVent(new Vector2i(1, 0), pipeMoles: 1000f);

        await Server.WaitAssertion(() =>
        {
            fixture.Wear.IsFailed = true;

            var pipeMolesBefore = fixture.Pipe.Air.TotalMoles;
            var environmentMolesBefore = fixture.Environment.TotalMoles;

            RunAtmosTick();

            Assert.That(fixture.Pipe.Air.TotalMoles, Is.EqualTo(pipeMolesBefore));
            Assert.That(fixture.Environment.TotalMoles, Is.EqualTo(environmentMolesBefore));

            // Simulate a completed repair (WearSystem clears IsFailed before raising the repaired event).
            fixture.Wear.IsFailed = false;

            RunAtmosTick();

            Assert.That(fixture.Pipe.Air.TotalMoles, Is.LessThan(pipeMolesBefore));
        });
    }

    [Test]
    public async Task PumpRequestingMoreThanAvailable_OnlyCreditsWearForMolesActuallyMoved()
    {
        // Final review finding M10 (same class of bug as scrubber finding C1): GasMixture.Remove()
        // silently clamps to what's actually available, so the pump must credit wear from gas actually
        // moved, not the larger amount it requested. Disabling the external-pressure-bound check (which
        // would otherwise clamp the request to what the environment can safely supply) lets the request
        // wildly exceed the environment's real, tiny supply.
        var fixture = await SpawnVent(new Vector2i(1, 0), pipeMoles: 0f);

        await Server.WaitAssertion(() =>
        {
            fixture.Vent.PumpDirection = VentPumpDirection.Siphoning;
            fixture.Vent.PressureChecks = VentPressureBound.InternalBound;
            fixture.Vent.InternalPressureBound = 1000f;
            fixture.Vent.TargetPressureChange = 1_000_000f;
            fixture.Wear.WearPerLoadPerSecond = 1f; // make the load fraction directly observable in one tick

            // Only a trickle of gas actually available to siphon - far less than the pump's demanded transfer.
            fixture.Environment.AdjustMoles(Gas.Nitrogen, 1f);

            RunAtmosTick();

            // Nearly everything available moved into the pipe...
            Assert.That(fixture.Pipe.Air.TotalMoles, Is.EqualTo(1f).Within(0.05f));
            // ...but wear must reflect that tiny actual transfer, not the much larger requested one (which
            // would have pegged the load fraction at 1.0 and produced far more wear in a single tick).
            Assert.That(fixture.Wear.Wear, Is.LessThan(0.1f));
        });
    }

    [Test]
    public async Task OnFailure_VentReleasesGasBurstIntoEnvironment()
    {
        var fixture = await SpawnVent(new Vector2i(1, 0), pipeMoles: 1000f);

        await Server.WaitAssertion(() =>
        {
            var environmentMolesBefore = fixture.Environment.TotalMoles;

            var failure = new MachineWearFailureEvent(fixture.Uid);
            SEntMan.EventBus.RaiseLocalEvent(fixture.Uid, ref failure);

            Assert.That(fixture.Environment.TotalMoles, Is.GreaterThan(environmentMolesBefore));
        });
    }

    [Test]
    public async Task HighThroughputScrubber_WearsFasterThanLowThroughputOne()
    {
        var high = await SpawnScrubber(new Vector2i(1, 0), environmentMoles: 1000f);
        var low = await SpawnScrubber(new Vector2i(4, 0), environmentMoles: 0f);

        await Server.WaitAssertion(() =>
        {
            for (var i = 0; i < 5; i++)
                RunAtmosTick();

            Assert.That(high.Wear.Wear, Is.GreaterThan(low.Wear.Wear));
            Assert.That(low.Wear.Wear, Is.EqualTo(0f));
        });
    }

    [Test]
    public async Task FailedScrubber_StopsScrubbingUntilRepaired()
    {
        var fixture = await SpawnScrubber(new Vector2i(1, 0), environmentMoles: 1000f);

        await Server.WaitAssertion(() =>
        {
            fixture.Wear.IsFailed = true;

            var outletMolesBefore = fixture.Outlet.Air.TotalMoles;
            var environmentMolesBefore = fixture.Environment.TotalMoles;

            RunAtmosTick();

            Assert.That(fixture.Outlet.Air.TotalMoles, Is.EqualTo(outletMolesBefore));
            Assert.That(fixture.Environment.TotalMoles, Is.EqualTo(environmentMolesBefore));

            // Simulate a completed repair (WearSystem clears IsFailed before raising the repaired event).
            fixture.Wear.IsFailed = false;

            RunAtmosTick();

            Assert.That(fixture.Outlet.Air.TotalMoles, Is.GreaterThan(outletMolesBefore));
        });
    }

    [Test]
    public async Task CleanAir_ScrubberAccumulatesNoWear()
    {
        // Final review finding C1: a scrubber must only wear from gas it actually filters into its
        // outlet, not the raw tile sample it draws. Ordinary station air is ~79% N2 (deliberately just
        // under the scrubber's 80% filter-limit threshold, so normal breathing mix is never scrubbed)
        // and ~21% O2, neither of which the default filter set removes, so a scrubber sitting over
        // clean air should accumulate ~zero wear no matter how many updates run.
        var fixture = await SpawnScrubber(new Vector2i(1, 0), environmentMoles: 0f);

        await Server.WaitAssertion(() =>
        {
            fixture.Environment.AdjustMoles(Gas.Nitrogen, 82.1f);
            fixture.Environment.AdjustMoles(Gas.Oxygen, 21.8f);

            for (var i = 0; i < 300; i++)
                RunAtmosTick();

            Assert.That(fixture.Wear.Wear, Is.EqualTo(0f).Within(0.0001f));
        });
    }

    [Test]
    public async Task OverPressurizedOutlet_ScrubberDoesNotAccumulateWear()
    {
        // The public Scrub(...) core refuses to move any gas once the destination (outlet) pipe is at
        // or above 50 atmospheres - the wrapper must not credit wear for a scrub that didn't happen.
        var fixture = await SpawnScrubber(new Vector2i(1, 0), environmentMoles: 1000f);

        await Server.WaitAssertion(() =>
        {
            var pressurizedMoles = 60f * Atmospherics.OneAtmosphere * fixture.Outlet.Air.Volume / (Atmospherics.R * Atmospherics.T20C);
            fixture.Outlet.Air.AdjustMoles(Gas.Nitrogen, pressurizedMoles);
            Assert.That(fixture.Outlet.Air.Pressure, Is.GreaterThanOrEqualTo(50f * Atmospherics.OneAtmosphere));

            var outletMolesBefore = fixture.Outlet.Air.TotalMoles;

            RunAtmosTick();

            Assert.That(fixture.Outlet.Air.TotalMoles, Is.EqualTo(outletMolesBefore));
            Assert.That(fixture.Wear.Wear, Is.EqualTo(0f));
        });
    }
}
