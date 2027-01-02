# Station Equipment Wear (Engineering Maintenance) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give engineering a real maintenance job: SMES/substations/APCs, gas vent pumps/scrubbers, and airlocks accumulate wear from how hard they're actually used, telegraph that wear before anything goes wrong, and can genuinely fail (probabilistically, scaling with wear) until repaired with a tool, a DoAfter, and a part drawn from the existing material economy.

**Architecture:** One shared, server-only `WearComponent` + `WearSystem` (`Content.Server/Wear/`) owns wear accumulation, the probabilistic failure roll, telegraphing (periodic spark effects + tiered examine text — no new art/appearance plumbing needed), and the repair interaction. Each of the three host-system families (power network batteries, atmos vents, airlocks) pushes its own per-tick load fraction into `WearSystem.AddWear` with one call, and reacts to two events it raises: `MachineWearFailureEvent` (apply a real consequence, go non-functional) and `MachineWearRepairedEvent` (restore normal function). No event/interface abstraction beyond that — five fixed, known integrations, not a plugin system.

**Tech Stack:** C# (RobustToolbox ECS), YAML prototypes, Content.IntegrationTests (NUnit + `PoolManager`).

**Spec:** `docs/superpowers/specs/2027-01-02-station-equipment-wear-design.md`

**Not in this plan:** the spec's deeper "instrumented diagnostic" layer (an exact-number readout via a tool or console) is explicitly left open-ended by the spec itself ("What's left to the builder" item 5, with no exact form chosen yet) — qualitative telegraphing (Task 1) ships now; the numeric layer is a follow-up once its exact form (new tool verb vs. `PowerMonitoringConsoleSystem` hook) is decided.

## Global Constraints

- Wear accumulates from usage/load only — never from elapsed time alone.
- A machine must show telegraphing (spark effects + examine text) before it can fail — never a zero-warning failure.
- Failure is probabilistic and scales with wear — never a deterministic "100% wear = guaranteed failure" bar.
- Repair is available at any wear level (not gated on telegraphing having started) and a successful repair fully resets wear to zero.
- Repair costs a tool (quality `Welding`), a DoAfter, and consumes an existing material stack (`Steel`, amount pinned per task — see Task 1's `WearComponent.RepairMaterialAmount`) — never free.
- On failure the machine goes non-functional until repaired — never "bad thing happens once, keeps running."
- Scope is exactly: SMES, substations, APCs (power); gas vent pumps, gas vent scrubbers (atmos); airlocks. No other machine type, no other department.
- Deliberately inducing failure by overloading a machine is accepted emergent gameplay — no abuse mitigation in this plan.
- `WearComponent` must be a plain component directly on the host entity (no null-space bookkeeping entity, no new save/load code) — it persists because the host entities already save normally as part of the station grid.
- No new material/part prototypes — reuse the existing `Steel` stack prototype (`Resources/Prototypes/Stacks/Sheets/metal.yml`).

## Review Focus

- A `PowerNetworkBatteryComponent` with `MaxSupply == 0` (disconnected/unbuilt battery): the load-fraction calculation must not divide by zero or wear the machine from nothing.
- `WearComponent.Wear` must clamp to `[0, 1]` — accumulating load must never push it above 1, and repeated `AddWear` calls with zero load must never push it below 0.
- A machine already `IsFailed` must not re-roll for failure, re-fire `MachineWearFailureEvent`, or keep accumulating wear past 1 while broken and unrepaired.
- Attempting repair without the required `Steel` in hand (or with too little) must fail cleanly — no wear reset, no event fired, no silent material consumption — and tell the user why via a popup.
- `WearComponent`'s `Wear`/`IsFailed` fields must survive a save/restart cycle on the host entity, proving the "no new persistence code" claim rather than assuming it from where the fields live.

---

### Task 1: Core `WearComponent` and wear accumulation/failure loop

**Files:**
- Create: `Content.Server/Wear/Components/WearComponent.cs`
- Create: `Content.Server/Wear/Systems/WearSystem.cs`
- Test: `Content.IntegrationTests/Tests/Wear/WearAccumulationTest.cs`

**Interfaces:**
- Produces: `WearComponent` (fields below); `WearSystem.AddWear(EntityUid uid, float loadFraction, float frameTime, WearComponent? wear = null)`; `MachineWearFailureEvent(EntityUid Uid)` (`[ByRefEvent] readonly record struct`, raised locally on the host entity when a failure roll succeeds). Consumed by Tasks 2–5.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Wear/WearAccumulationTest.cs
[TestFixture]
public sealed class WearAccumulationTest
{
    [Test]
    public async Task AddWear_AccumulatesProportionallyToLoadAndClampsAtOne()
    {
        // Arrange: spawn a test entity with WearComponent (WearPerLoadPerSecond = 0.1f).
        // Act: call WearSystem.AddWear(uid, loadFraction: 1f, frameTime: 1f) five times (sequentially).
        // Assert: Wear == 0.5f after five calls; one more call with loadFraction: 1f, frameTime: 10f
        // clamps Wear at exactly 1.0f, never above.
    }

    [Test]
    public async Task AddWear_ZeroLoadNeverAccumulates()
    {
        // Arrange: same WearComponent as above, Wear starts at 0.
        // Act: call AddWear(uid, loadFraction: 0f, frameTime: 5f).
        // Assert: Wear is still exactly 0 (and never negative).
    }

    [Test]
    public async Task FailedMachine_StopsAccumulatingAndStopsRollingForFailureAgain()
    {
        // Arrange: a WearComponent with Wear = 1.0f, IsFailed = true, FailureCheckInterval = 0
        // (so a check would be due immediately if IsFailed were ignored).
        // Act: call AddWear(uid, loadFraction: 1f, frameTime: 1f), then run one WearSystem.Update tick.
        // Assert: Wear unchanged at 1.0f, and no MachineWearFailureEvent is raised a second time
        // (subscribe a counter to the event before the tick).
    }

    [Test]
    public async Task HighWear_EventuallyRollsAFailure()
    {
        // Arrange: a WearComponent with Wear = 1.0f, FailureChanceAtMaxWear = 1.0f (guaranteed roll),
        // FailureCheckInterval = TimeSpan.Zero, IsFailed = false. Subscribe to MachineWearFailureEvent.
        // Act: run one WearSystem.Update tick.
        // Assert: MachineWearFailureEvent was raised exactly once for this entity, and
        // WearComponent.IsFailed is now true.
    }

    [Test]
    public async Task WearComponent_SurvivesSaveLoad()
    {
        // Arrange: an entity on a real (non-nullspace) test map with WearComponent.Wear = 0.42f.
        // Act: TrySaveMap the map to a temp path, then TryLoadMap it back.
        // Assert: the reloaded entity's WearComponent.Wear == 0.42f — proves the spec's
        // "no new persistence code" claim rather than assuming it.
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~WearAccumulationTest`
Expected: FAIL (`WearComponent`/`WearSystem` don't exist yet)

- [ ] **Step 3: Write `WearComponent`**

```csharp
[RegisterComponent]
public sealed partial class WearComponent : Component
{
    [DataField] public float Wear;
    [DataField] public bool IsFailed;
    [DataField] public float WearPerLoadPerSecond = 0.02f;
    [DataField] public float TelegraphTier1Threshold = 0.34f;
    [DataField] public float TelegraphTier2Threshold = 0.67f;
    [DataField] public float SparkChancePerSecondTier1 = 0.05f;
    [DataField] public float SparkChancePerSecondTier2 = 0.2f;
    [DataField] public TimeSpan FailureCheckInterval = TimeSpan.FromSeconds(10);
    [DataField] public float FailureChanceAtMaxWear = 0.15f;
    [ViewVariables] public TimeSpan NextFailureCheck;

    [DataField] public ProtoId<ToolQualityPrototype> RepairToolQuality = "Welding";
    [DataField] public float RepairDoAfterDelay = 3f;
    [DataField] public ProtoId<StackPrototype> RepairMaterial = "Steel";
    [DataField] public int RepairMaterialAmount = 1;
}
```

- [ ] **Step 4: Implement `WearSystem.AddWear`**

```csharp
public void AddWear(EntityUid uid, float loadFraction, float frameTime, WearComponent? wear = null)
{
    if (!Resolve(uid, ref wear, false) || wear.IsFailed)
        return;

    loadFraction = Math.Clamp(loadFraction, 0f, 1f);
    wear.Wear = Math.Clamp(wear.Wear + loadFraction * wear.WearPerLoadPerSecond * frameTime, 0f, 1f);
}
```

- [ ] **Step 5: Implement the failure-roll and telegraphing loop in `Update(float frameTime)`**

Iterate `EntityQueryEnumerator<WearComponent>()`. For each non-`IsFailed` entry where `wear.Wear >= wear.TelegraphTier1Threshold` (a machine below its own telegraph floor must never roll for failure — this is what makes "never a zero-warning failure" hold): if `_timing.CurTime >= wear.NextFailureCheck`, roll `_random.Prob(Math.Clamp(wear.Wear * wear.FailureChanceAtMaxWear, 0f, 1f))`; on success, set `wear.IsFailed = true` and raise `new MachineWearFailureEvent(uid)` via `RaiseLocalEvent(uid, ref ev)`; either way set `wear.NextFailureCheck = _timing.CurTime + wear.FailureCheckInterval`. Independently of the failure check, for every non-`IsFailed` entry regardless of threshold: if `wear.Wear >= wear.TelegraphTier2Threshold`, roll `_random.Prob(Math.Clamp(wear.SparkChancePerSecondTier2 * frameTime, 0f, 1f))`; else if `wear.Wear >= wear.TelegraphTier1Threshold`, roll `_random.Prob(Math.Clamp(wear.SparkChancePerSecondTier1 * frameTime, 0f, 1f))`; on success spawn the existing `"EffectSparks"` entity prototype at `Transform(uid).Coordinates`.

- [ ] **Step 6: Add tiered examine text**

`SubscribeLocalEvent<WearComponent, ExaminedEvent>` — if `wear.IsFailed`, push a loc string saying it's dead/non-functional; else if `Wear >= TelegraphTier2Threshold`, a "crackles with sparks, clearly failing" line; else if `Wear >= TelegraphTier1Threshold`, a "shows signs of stress" line; else nothing added. Add the three loc strings to `Resources/Locale/en-US/wear/wear.ftl`.

- [ ] **Step 7: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~WearAccumulationTest`
Expected: PASS

- [ ] **Step 8: Commit**

```bash
git add Content.Server/Wear Content.IntegrationTests/Tests/Wear/WearAccumulationTest.cs Resources/Locale/en-US/wear
git commit -m "feat: add core WearComponent/WearSystem with failure rolls and telegraphing"
```

---

### Task 2: Repair interaction

**Files:**
- Modify: `Content.Server/Wear/Systems/WearSystem.cs`
- Test: `Content.IntegrationTests/Tests/Wear/WearRepairTest.cs`

**Interfaces:**
- Consumes: `WearComponent` (Task 1).
- Produces: `MachineWearRepairedEvent(EntityUid Uid)` (`[ByRefEvent] readonly record struct`, raised on successful repair). Consumed by Tasks 3–5.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Wear/WearRepairTest.cs
[TestFixture]
public sealed class WearRepairTest
{
    [Test]
    public async Task Repair_WithToolAndMaterial_ResetsWearAndFiresRepairedEvent()
    {
        // Arrange: an entity with WearComponent.Wear = 0.8f, IsFailed = true. A welder tool
        // (quality "Welding") with fuel, and a held Steel stack of count >= RepairMaterialAmount (1).
        // Act: raise InteractUsingEvent (welder on entity), then complete the resulting DoAfter.
        // Assert: Wear == 0, IsFailed == false, the Steel stack's count dropped by
        // RepairMaterialAmount, and MachineWearRepairedEvent was raised exactly once.
    }

    [Test]
    public async Task Repair_WithoutEnoughMaterial_FailsWithoutConsumingOrResettingAnything()
    {
        // Arrange: same as above but the held Steel stack's count is 0 (no stack held at all).
        // Act: raise InteractUsingEvent (welder on entity).
        // Assert: no DoAfter starts (or it starts and the completion handler no-ops — either way
        // Wear is unchanged, IsFailed is unchanged, and MachineWearRepairedEvent is never raised).
    }

    [Test]
    public async Task Repair_AtLowWearBeforeAnyTelegraphing_StillWorks()
    {
        // Arrange: an entity with WearComponent.Wear = 0.1f (below TelegraphTier1Threshold),
        // IsFailed = false, welder + sufficient Steel held.
        // Act: raise InteractUsingEvent, complete the DoAfter.
        // Assert: Wear == 0 — proves repair isn't gated on telegraphing having started.
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~WearRepairTest`
Expected: FAIL (no repair interaction exists yet)

- [ ] **Step 3: Add the repair hook and a material-check helper**

```csharp
private bool TryFindRepairMaterial(EntityUid user, WearComponent wear, out EntityUid stack)
```

Implemented via `_hands.EnumerateHeld(user)`, returning the first held entity with a `StackComponent` whose `Prototype == wear.RepairMaterial` and `_stack.GetCount(...) >= wear.RepairMaterialAmount`; `stack = default` and return `false` if none found.

`SubscribeLocalEvent<WearComponent, InteractUsingEvent>(OnRepairInteract)`: if `wear.Wear <= 0` and not `IsFailed`, return (nothing to repair). If `!_toolSystem.HasQuality(args.Used, wear.RepairToolQuality)` or `!TryFindRepairMaterial(args.User, wear, out _)`, pop up why (no tool / no material) and return without handling. Otherwise call `_toolSystem.UseTool(args.Used, args.User, uid, wear.RepairDoAfterDelay, wear.RepairToolQuality, new WearRepairDoAfterEvent())` and set `args.Handled` to its result.

- [ ] **Step 4: Handle the DoAfter completion**

`SubscribeLocalEvent<WearComponent, WearRepairDoAfterEvent>(OnRepairDoAfter)`: if `args.Cancelled`, return. Re-run `TryFindRepairMaterial` (the player may have dropped it mid-DoAfter); if it still fails, popup and return. Otherwise `_stack.TryUse(foundStack, wear.RepairMaterialAmount)`, set `wear.Wear = 0f`, `wear.IsFailed = false`, raise `new MachineWearRepairedEvent(uid)`, and set `args.Handled = true`.

At the bottom of the file, alongside `MachineWearFailureEvent`:

```csharp
[ByRefEvent]
public readonly record struct MachineWearRepairedEvent(EntityUid Uid);

[Serializable, NetSerializable]
public sealed partial class WearRepairDoAfterEvent : SimpleDoAfterEvent;
```

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~WearRepairTest`
Expected: PASS

- [ ] **Step 6: Commit**

```bash
git add Content.Server/Wear/Systems/WearSystem.cs Content.IntegrationTests/Tests/Wear/WearRepairTest.cs
git commit -m "feat: add tool+DoAfter+material repair interaction to WearSystem"
```

---

### Task 3: Power network wear integration (SMES, substations, APCs)

**Files:**
- Create: `Content.Server/Power/EntitySystems/PowerWearSystem.cs`
- Modify: `Resources/Prototypes/Entities/Structures/Power/smes.yml` (add `WearComponent` to the `BaseSMES` prototype)
- Modify: `Resources/Prototypes/Entities/Structures/Power/substation.yml` (add `WearComponent` to the `CoreSubstation` prototype — the abstract root both `BaseSubstation` and `BaseSubstationWall` inherit from, so both regular and wall-mount substations get it)
- Modify: `Resources/Prototypes/Entities/Structures/Power/apc.yml` (add `WearComponent` to the `BaseAPC` prototype)
- Test: `Content.IntegrationTests/Tests/Wear/PowerWearTest.cs`

**Interfaces:**
- Consumes: `WearSystem.AddWear` (Task 1), `MachineWearFailureEvent`/`MachineWearRepairedEvent` (Tasks 1–2), `PowerNetworkBatteryComponent.CurrentSupply`/`MaxSupply`/`CanDischarge`, `ApcComponent.MainBreakerEnabled`.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Wear/PowerWearTest.cs
[TestFixture]
public sealed class PowerWearTest
{
    [Test]
    public async Task HighLoadBattery_AccumulatesWearFasterThanIdleOne()
    {
        // Arrange: two entities with WearComponent + PowerNetworkBatteryComponent,
        // one with CurrentSupply == MaxSupply (full load), one with CurrentSupply == 0 (idle).
        // Act: run PowerWearSystem.Update for several ticks on both.
        // Assert: the full-load entity's WearComponent.Wear is higher than the idle one's.
    }

    [Test]
    public async Task ZeroMaxSupply_NeverWearsAndNeverDivides()
    {
        // Arrange: an entity with WearComponent + PowerNetworkBatteryComponent,
        // MaxSupply == 0, CurrentSupply == 0.
        // Act: run PowerWearSystem.Update for several ticks.
        // Assert: no exception thrown, Wear stays exactly 0.
    }

    [Test]
    public async Task OnFailure_BatteryCanDischargeIsDisabled_AndRestoredOnRepair()
    {
        // Arrange: an entity with WearComponent + PowerNetworkBatteryComponent, CanDischarge = true.
        // Act: raise MachineWearFailureEvent for it directly.
        // Assert: CanDischarge is now false.
        // Act: raise MachineWearRepairedEvent for it directly.
        // Assert: CanDischarge is true again.
    }

    [Test]
    public async Task ApcFailure_AlsoTripsMainBreaker_AndRestoredOnRepair()
    {
        // Arrange: an entity with WearComponent + PowerNetworkBatteryComponent + ApcComponent,
        // MainBreakerEnabled = true.
        // Act: raise MachineWearFailureEvent.
        // Assert: MainBreakerEnabled is now false.
        // Act: raise MachineWearRepairedEvent.
        // Assert: MainBreakerEnabled is true again.
    }

    [Test]
    public async Task OnFailure_NearbyDamageableEntityTakesShockDamage()
    {
        // Arrange: an entity with WearComponent + PowerNetworkBatteryComponent, and a
        // DamageableComponent-bearing test dummy placed 0.5 tiles away.
        // Act: raise MachineWearFailureEvent.
        // Assert: the dummy's total Shock damage increased by the pinned amount (Step 4).
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~PowerWearTest`
Expected: FAIL (`PowerWearSystem` doesn't exist, prototypes lack `WearComponent`)

- [ ] **Step 3: Implement `PowerWearSystem.Update`**

```csharp
public override void Update(float frameTime)
{
    var query = EntityQueryEnumerator<WearComponent, PowerNetworkBatteryComponent>();
    while (query.MoveNext(out var uid, out var wear, out var battery))
    {
        var load = battery.MaxSupply > 0f ? battery.CurrentSupply / battery.MaxSupply : 0f;
        _wear.AddWear(uid, load, frameTime, wear);
    }
}
```

- [ ] **Step 4: Subscribe to failure/repair for gating and the consequence**

`SubscribeLocalEvent<PowerNetworkBatteryComponent, MachineWearFailureEvent>`: set `battery.CanDischarge = false`; if `TryComp<ApcComponent>(uid, out var apc)`, set `apc.MainBreakerEnabled = false`; deal `5` `Shock` damage (`new DamageSpecifier(_proto.Index<DamageTypePrototype>("Shock"), 5)`) via `_damageable.TryChangeDamage` to every entity with `DamageableComponent` found by an entity-lookup within `1f` tile of `uid`. `SubscribeLocalEvent<PowerNetworkBatteryComponent, MachineWearRepairedEvent>`: set `battery.CanDischarge = true`; if `TryComp<ApcComponent>(uid, out var apc)`, set `apc.MainBreakerEnabled = true`.

- [ ] **Step 5: Add `WearComponent` to the three base prototypes**

Add `- type: Wear` to the `components:` list of `BaseSMES` (`smes.yml`), `CoreSubstation` (`substation.yml`), and `BaseAPC` (`apc.yml`) (defaults from Task 1 apply; no per-prototype overrides needed for a first pass).

- [ ] **Step 6: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~PowerWearTest`
Expected: PASS

- [ ] **Step 7: Commit**

```bash
git add Content.Server/Power/EntitySystems/PowerWearSystem.cs Resources/Prototypes/Entities/Structures/Power/smes.yml Resources/Prototypes/Entities/Structures/Power/substation.yml Resources/Prototypes/Entities/Structures/Power/apc.yml Content.IntegrationTests/Tests/Wear/PowerWearTest.cs
git commit -m "feat: wire wear into SMES/substation/APC power batteries"
```

---

### Task 4: Atmos wear integration (gas vent pumps, gas vent scrubbers)

**Files:**
- Modify: `Content.Server/Atmos/Piping/Unary/EntitySystems/GasVentPumpSystem.cs`
- Modify: `Content.Server/Atmos/Piping/Unary/EntitySystems/GasVentScrubberSystem.cs`
- Modify: `Resources/Prototypes/Entities/Structures/Piping/Atmospherics/unary.yml` (add `WearComponent` to the base `GasVentPump` and `GasVentScrubber` prototypes)
- Test: `Content.IntegrationTests/Tests/Wear/AtmosWearTest.cs`

**Interfaces:**
- Consumes: `WearSystem.AddWear`, `MachineWearFailureEvent`/`MachineWearRepairedEvent` (Tasks 1–2).
- Produces: a `WearComponent`-gated early return at the top of each system's `AtmosDeviceUpdateEvent` handler, so a failed vent/scrubber stops pumping/scrubbing entirely until repaired.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Wear/AtmosWearTest.cs
[TestFixture]
public sealed class AtmosWearTest
{
    [Test]
    public async Task HighThroughputVent_WearsFasterThanLowThroughputOne()
    {
        // Arrange: two GasVentPump entities with WearComponent, one moving a large
        // transferMoles value per update (large pressure delta between pipe and environment),
        // one moving a near-zero amount.
        // Act: run several AtmosDeviceUpdateEvent ticks on both.
        // Assert: the high-throughput vent's WearComponent.Wear is higher.
    }

    [Test]
    public async Task FailedVent_StopsTransferringGasUntilRepaired()
    {
        // Arrange: a GasVentPump with WearComponent.IsFailed = true and a pipe/environment
        // pressure delta that would normally cause a transfer.
        // Act: raise AtmosDeviceUpdateEvent.
        // Assert: no gas moved (environment/pipe moles unchanged from before the tick).
        // Act: raise MachineWearRepairedEvent, then raise AtmosDeviceUpdateEvent again.
        // Assert: gas now transfers normally.
    }

    [Test]
    public async Task OnFailure_VentReleasesGasBurstIntoEnvironment()
    {
        // Arrange: a GasVentPump with a pipe network holding a nonzero amount of gas.
        // Act: raise MachineWearFailureEvent.
        // Assert: the environment tile's gas moles increased (a one-off release distinct
        // from the vent's normal regulated transfer).
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~AtmosWearTest`
Expected: FAIL

- [ ] **Step 3: Feed achieved throughput into `AddWear` in both systems**

In `GasVentPumpSystem.OnGasVentPumpUpdated`, after `transferMoles` is computed (current line ~133/172) but before it's applied, if `TryComp<WearComponent>(uid, out var wear)`, call `_wear.AddWear(uid, Math.Clamp(transferMoles / MaxWearLoadMoles, 0f, 1f), (float)timeDelta.TotalSeconds, wear)`, where `MaxWearLoadMoles` is a new `private const float MaxWearLoadMoles = 50f;` (a reasonable full-load reference point — tune later). Do the equivalent in `GasVentScrubberSystem` using its own transfer-moles computation.

- [ ] **Step 4: Gate normal operation on `IsFailed`**

At the top of both systems' `AtmosDeviceUpdateEvent` handlers, if `TryComp<WearComponent>(uid, out var wear) && wear.IsFailed`, return before any gas is moved.

- [ ] **Step 5: Subscribe to failure for the release consequence, and to repair for nothing extra**

`SubscribeLocalEvent<GasVentPumpComponent, MachineWearFailureEvent>` (and the scrubber equivalent): `_atmosphereSystem.Merge(environment, pipe.Air.Remove(pipe.Air.TotalMoles * 0.25f))` — release a quarter of the connected pipe's gas directly into the environment as the failure's consequence. (Repair needs no extra handler here — Step 4's `IsFailed` gate already resumes normal operation once `WearSystem` clears it.)

- [ ] **Step 6: Add `WearComponent` to both base prototypes**

Add `- type: Wear` to the base `GasVentPump` and `GasVentScrubber` entity prototypes in `unary.yml`.

- [ ] **Step 7: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~AtmosWearTest`
Expected: PASS

- [ ] **Step 8: Commit**

```bash
git add Content.Server/Atmos/Piping/Unary/EntitySystems/GasVentPumpSystem.cs Content.Server/Atmos/Piping/Unary/EntitySystems/GasVentScrubberSystem.cs Resources/Prototypes/Entities/Structures/Piping/Atmospherics/unary.yml Content.IntegrationTests/Tests/Wear/AtmosWearTest.cs
git commit -m "feat: wire wear into gas vent pumps and scrubbers"
```

---

### Task 5: Airlock wear integration

**Files:**
- Create: `Content.Server/Doors/Systems/AirlockWearSystem.cs`
- Modify: `Resources/Prototypes/Entities/Structures/Doors/Airlocks/base_structureairlocks.yml` (add `WearComponent` to the base `Airlock` prototype)
- Test: `Content.IntegrationTests/Tests/Wear/AirlockWearTest.cs`

**Interfaces:**
- Consumes: `WearSystem.AddWear`, `MachineWearFailureEvent`/`MachineWearRepairedEvent` (Tasks 1–2), `DoorStateChangedEvent` (`Content.Shared/Doors/DoorEvents.cs`), `BeforeDoorOpenedEvent` (`Content.Shared/Doors/Systems/SharedDoorSystem.cs`).

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Wear/AirlockWearTest.cs
[TestFixture]
public sealed class AirlockWearTest
{
    [Test]
    public async Task EachCycle_AddsAFixedWearPulse()
    {
        // Arrange: an Airlock entity with WearComponent, Wear = 0.
        // Act: raise DoorStateChangedEvent(DoorState.Closed) on it 10 times in a row
        // (simulating 10 open/close cycles).
        // Assert: Wear increased by 10 * WearPerCyclePulse (Step 3's pinned constant),
        // clamped at 1 if it would exceed it.
    }

    [Test]
    public async Task FailedAirlock_CannotBeOpened_UntilRepaired()
    {
        // Arrange: an Airlock entity with WearComponent.IsFailed = true, DoorState.Closed.
        // Act: raise BeforeDoorOpenedEvent on it.
        // Assert: the event is now Cancelled.
        // Act: raise MachineWearRepairedEvent, then raise BeforeDoorOpenedEvent again.
        // Assert: not Cancelled.
    }

    [Test]
    public async Task OnFailure_NearbyDamageableEntityTakesShockDamage()
    {
        // Arrange: an Airlock entity with WearComponent, and a DamageableComponent-bearing
        // test dummy adjacent to it.
        // Act: raise MachineWearFailureEvent.
        // Assert: the dummy's total Shock damage increased by the pinned amount (Step 4).
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~AirlockWearTest`
Expected: FAIL (`AirlockWearSystem` doesn't exist, `Airlock` prototype lacks `WearComponent`)

- [ ] **Step 3: Add a per-cycle wear pulse**

`private const float WearPerCyclePulse = 0.01f;` `SubscribeLocalEvent<WearComponent, DoorStateChangedEvent>`: call `_wear.AddWear(uid, loadFraction: 1f, frameTime: WearPerCyclePulse / wear.WearPerLoadPerSecond, wear)` — reuses `AddWear`'s existing `loadFraction * WearPerLoadPerSecond * frameTime` formula to apply exactly `WearPerCyclePulse` regardless of `WearPerLoadPerSecond`'s configured value, so cycle wear stays a fixed, predictable amount per cycle rather than scaling with an unrelated per-second rate.

- [ ] **Step 4: Gate opening and add the failure consequence**

`SubscribeLocalEvent<WearComponent, BeforeDoorOpenedEvent>`: if `wear.IsFailed`, call `args.Cancel()`. `SubscribeLocalEvent<WearComponent, MachineWearFailureEvent>` (scoped to entities that also have `AirlockComponent` — check with `HasComp<AirlockComponent>(uid)` and return early otherwise, since `WearComponent` is shared across machine types): deal `5` `Shock` damage via `_damageable.TryChangeDamage` to every `DamageableComponent`-bearing entity found within `1f` tile of `uid` (same pattern as Task 3 Step 4).

- [ ] **Step 5: Add `WearComponent` to the base `Airlock` prototype**

Add `- type: Wear` to its `components:` list in `base_structureairlocks.yml`.

- [ ] **Step 6: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~AirlockWearTest`
Expected: PASS

- [ ] **Step 7: Commit**

```bash
git add Content.Server/Doors/Systems/AirlockWearSystem.cs Resources/Prototypes/Entities/Structures/Doors/Airlocks/base_structureairlocks.yml Content.IntegrationTests/Tests/Wear/AirlockWearTest.cs
git commit -m "feat: wire wear into airlocks"
```

---

### Task 6: Build verification and rollout note

**Files:**
- Modify: `/home/lordrepizz/SpaceStation14/NOTES.md` (untracked operator runbook, outside this git repo)

- [ ] **Step 1: Full solution build**

Run: `dotnet build Content.Server/Content.Server.csproj -c Release`
Expected: 0 Errors, warning count unchanged from the pre-existing baseline.

- [ ] **Step 2: Run the full Wear test subset together**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~Wear`
Expected: all PASS

- [ ] **Step 3: Add a "Pending for next deploy" entry to NOTES.md**

Summarize: what was added (wear/failure/repair on SMES, substations, APCs, gas vent pumps/scrubbers, airlocks), that existing live entities pick up `WearComponent` automatically once the prototypes ship (no migration command needed — confirm this empirically against the live persistent save before marking it done, per the spec's "What's left to the builder" item 7), and that all numeric tuning (wear rates, failure chances, telegraph thresholds, spark chances) is a first-cut default meant to be adjusted after playtesting on the live server.

- [ ] **Step 4: Commit**

```bash
git add -A
git commit -m "docs: note equipment wear rollout for next deploy"
```
