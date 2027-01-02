# Outpost Space Generation (Worldgen + Safe Zone) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

> **Post-implementation note:** kept as written below for the historical
> record, but two tasks turned out wrong and were corrected on top, not
> here. Task 3's `attachworldgen` command duplicated the engine's
> existing `applyworldgenconfig` and was deleted in favor of it. Task
> 5's `density *= remaining / (float)baseline` step was backwards —
> `density` is a minimum *spacing*, so scaling it down packs points
> closer together instead of thinning them — fixed by leaving spacing
> alone and rejecting generated points probabilistically instead. See
> the spec's "Post-implementation corrections" section and the
> `worldgen-followup-fixes` branch (merged into `staging-stable`) for
> the full detail.

**Goal:** Turn on the engine's existing Worldgen system for the Outpost map so open space around the station generates automatically as players fly into it, keep a ~1km safe zone around the station free of debris, and make mined-out areas visibly sparser on return instead of silently refreshing to full — all without changing the existing resource profile of debris far from players.

**Architecture:** Reuses the engine's Worldgen chunk-streaming system almost entirely as-is. Three small additions: (1) a generic radius-gating field on `BiomePrototype`, checked in `BiomeSelectionSystem`, so a biome can be restricted to within/outside a distance of a point — used to carve out the safe zone; (2) a generic admin command that calls the existing (currently unused) `WorldgenConfigPrototype.Apply()` to attach Worldgen components to a live map — no new per-map bootstrapping code; (3) a per-chunk ore-depletion counter on `WorldControllerComponent` (survives restarts — it's on the map entity itself, not the null-space chunk bookkeeping entities), fed by counting `GatherableComponent` children of debris grids in `DebrisFeaturePlacerSystem`, which scales spawn density down on revisits.

**Tech Stack:** C# (RobustToolbox ECS), YAML prototypes, Content.IntegrationTests (NUnit + `PoolManager`).

**Spec:** `docs/superpowers/specs/2027-01-02-outpost-worldgen-design.md`

## Global Constraints

- Safe zone is a hard edge (no gradient), centered on the station's real world position `(-48.571354, -855.15106)` (not map origin), radius `1024` world units (~1km).
- Reuse `AsteroidsStandard` as the real-field biome content as-is — no new debris entities or biomes to author for ore/wrecks.
- Depletion tracking must not change the existing behavior of deleting debris when no one's nearby — no new long-lived entities, no unbounded growth over a round that never resets.
- Target hardware is modest (4 cores, 14GB RAM) and shared with other services — changes must not add ongoing per-tick cost beyond what Worldgen already does.
- This is deploy-bundled, non-urgent work: nothing in this plan deploys or restarts the live server. The one-time admin command that turns Worldgen on for the live Outpost map is documented for manual use after the next deploy, not executed here.

## Review Focus

- A chunk with zero debris ever spawned in it (baseline 0): depletion math must not divide by zero or mis-scale density.
- The exact chunk straddling the safe-zone radius boundary: confirm which side of `1024` units wins (inclusive/exclusive), since a hard edge has no margin for a mistake here.
- A chunk containing multiple debris pieces, unloaded and reloaded more than once: baseline/remaining totals must accumulate correctly across visits, not reset or double-count.
- A biome prototype with no `maxRadius`/`originOffset` set (every biome other than `StationSafeZone`): must behave exactly as before this change — radius gating is opt-in per biome.
- `WorldControllerComponent`'s new dictionaries round-trip through a save/load cycle (the actual mechanism this whole feature's restart-durability depends on) — this needs an explicit test, not just an assumption.

---

### Task 1: Radius gating on biome selection

**Files:**
- Modify: `Content.Server/Worldgen/Prototypes/BiomePrototype.cs`
- Modify: `Content.Server/Worldgen/Systems/Biomes/BiomeSelectionSystem.cs:87` (`CheckBiomeValidity`)
- Test: `Content.IntegrationTests/Tests/Worldgen/BiomeRadiusTest.cs`

**Interfaces:**
- Produces: `BiomePrototype.OriginOffset` (`Vector2`, default `Vector2.Zero`), `BiomePrototype.MaxRadius` (`float?`, default `null`), `BiomePrototype.MinRadius` (`float?`, default `null`). Consumed by Task 2's `StationSafeZone` prototype and by `BiomeSelectionSystem.CheckBiomeValidity`.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Worldgen/BiomeRadiusTest.cs
[TestFixture]
public sealed class BiomeRadiusTest
{
    [Test]
    public async Task MaxRadius_ExcludesBiomeBeyondDistance()
    {
        // Arrange: a BiomePrototype with originOffset (0,0), maxRadius 128 (1 chunk).
        // Act: call BiomeSelectionSystem's biome-validity check (via a WorldChunkComponent
        // at chunk coords (0,0) vs (10,0)) for that biome.
        // Assert: valid at (0,0), invalid at (10,0).
    }

    [Test]
    public async Task MaxRadius_BoundaryChunkMatchesDocumentedSide()
    {
        // Arrange: same biome as above, maxRadius 128.
        // Act: check validity at the chunk whose centered world distance
        // (WorldGen.ChunkToWorldCoordsCentered) is exactly 128, and at the
        // chunk one unit further out.
        // Assert: exactly 128 is valid (matches the strict "<" used for the existing
        // noise-range check), one unit further out is not. Pins the boundary behavior
        // so it can't silently flip later.
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~BiomeRadiusTest`
Expected: FAIL (prototype fields don't exist yet / biome always valid regardless of radius)

- [ ] **Step 3: Add `OriginOffset`, `MaxRadius`, `MinRadius` to `BiomePrototype`**

```csharp
[DataField("originOffset")] public Vector2 OriginOffset = Vector2.Zero;
[DataField("maxRadius")] public float? MaxRadius;
[DataField("minRadius")] public float? MinRadius;
```

- [ ] **Step 4: Implement the radius check in `CheckBiomeValidity`**

After the existing `foreach (var (noise, ranges) in biome.NoiseRanges)` loop (which must still pass as today), compute `var dist = (WorldGen.ChunkToWorldCoordsCentered(coords) - biome.OriginOffset).Length();` and return `false` if `biome.MaxRadius.HasValue && dist > biome.MaxRadius.Value`, or if `biome.MinRadius.HasValue && dist < biome.MinRadius.Value`. The boundary value itself (`dist == MaxRadius`) counts as still inside — only strictly exceeding it is rejected.

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~BiomeRadiusTest`
Expected: PASS

- [ ] **Step 6: Commit**

```bash
git add Content.Server/Worldgen/Prototypes/BiomePrototype.cs Content.Server/Worldgen/Systems/Biomes/BiomeSelectionSystem.cs Content.IntegrationTests/Tests/Worldgen/BiomeRadiusTest.cs
git commit -m "feat: add radius gating to Worldgen biome selection"
```

---

### Task 2: Station safe zone biome and Outpost worldgen config

**Files:**
- Create: `Resources/Prototypes/World/Biomes/station_safe_zone.yml`
- Create: `Resources/Prototypes/World/outpost_worldgen.yml`
- Test: `Content.IntegrationTests/Tests/Worldgen/OutpostWorldgenConfigTest.cs`

**Interfaces:**
- Consumes: `BiomePrototype.OriginOffset`/`MaxRadius` (Task 1).
- Produces: biome id `StationSafeZone`, worldgenConfig id `Outpost` (with `biomes: [StationSafeZone, AsteroidsStandard, AsteroidsFallback, Failsafe]`). Consumed by Task 3's admin command.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Worldgen/OutpostWorldgenConfigTest.cs
[TestFixture]
public sealed class OutpostWorldgenConfigTest
{
    [Test]
    public async Task OutpostConfig_PicksSafeZoneInsideRadiusAndFieldOutside()
    {
        // Arrange: load real prototypes via a server pair, get BiomeSelectionSystem.
        // Act: GetBiomeForChunk for a chunk at the station's own coordinates
        // (WorldGen.WorldToChunkCoords((-48.571354, -855.15106))) and for a chunk
        // 20 chunks further out along the same axis.
        // Assert: first resolves to "StationSafeZone", second to "AsteroidsStandard".
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~OutpostWorldgenConfigTest`
Expected: FAIL (prototypes don't exist)

- [ ] **Step 3: Write `station_safe_zone.yml`**

```yaml
- type: spaceBiome
  id: StationSafeZone
  priority: 100 # higher than AsteroidsStandard's 0 - wins inside the radius.
  noiseRanges: {} # required field; nothing to constrain here, radius does the gating.
  originOffset: -48.571354,-855.15106 # the live station's actual world position.
  maxRadius: 1024 # ~1km.
  chunkComponents: {} # nothing spawns here.
```

- [ ] **Step 4: Write `outpost_worldgen.yml`**

```yaml
- type: worldgenConfig
  id: Outpost
  components:
    - type: WorldController
    - type: BiomeSelection
      biomes:
        - StationSafeZone
        - AsteroidsStandard
        - AsteroidsFallback
        - Failsafe
```

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~OutpostWorldgenConfigTest`
Expected: PASS

- [ ] **Step 6: Commit**

```bash
git add Resources/Prototypes/World/Biomes/station_safe_zone.yml Resources/Prototypes/World/outpost_worldgen.yml Content.IntegrationTests/Tests/Worldgen/OutpostWorldgenConfigTest.cs
git commit -m "feat: add Outpost worldgen config with a station safe zone"
```

---

### Task 3: Admin command to attach Worldgen to a live map

**Files:**
- Create: `Content.Server/Administration/Commands/AttachWorldgenCommand.cs`
- Test: `Content.IntegrationTests/Tests/Worldgen/AttachWorldgenCommandTest.cs`

**Interfaces:**
- Consumes: `WorldgenConfigPrototype.Apply(EntityUid target, ISerializationManager, IEntityManager)` (already exists, `Content.Server/Worldgen/Prototypes/WorldgenConfigPrototype.cs:64`); the `Outpost` config id from Task 2.
- Produces: console command `attachworldgen <mapId> <worldgenConfigId>`.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Worldgen/AttachWorldgenCommandTest.cs
[TestFixture]
public sealed class AttachWorldgenCommandTest
{
    [Test]
    public async Task AttachWorldgen_AddsControllerAndBiomeSelectionToMap()
    {
        // Arrange: create a blank test map, get its MapId.
        // Act: execute "attachworldgen <mapId> Outpost" via the server's console shell.
        // Assert: the map entity now has WorldControllerComponent and
        // BiomeSelectionComponent, and BiomeSelectionComponent.Biomes contains
        // "StationSafeZone".
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~AttachWorldgenCommandTest`
Expected: FAIL (command doesn't exist)

- [ ] **Step 3: Implement `AttachWorldgenCommand`**

```csharp
[AdminCommand(AdminFlags.Mapping)]
public sealed partial class AttachWorldgenCommand : IConsoleCommand
{
    [Dependency] private readonly IEntityManager _entManager = default!;
    [Dependency] private readonly IPrototypeManager _protoManager = default!;
    [Dependency] private readonly ISerializationManager _serManager = default!;

    public string Command => "attachworldgen";
    public string Description => "Attaches the given worldgen config's components to a map, enabling Worldgen chunk generation on it.";
    public string Help => "Usage: attachworldgen <mapId> <worldgenConfigId>";

    public void Execute(IConsoleShell shell, string argStr, string[] args) { /* ... */ }
}
```

Follow the existing pattern in `Content.Server/Administration/Commands/AddEntityStorageCommand.cs` for argument parsing/error reporting style. Resolve the map entity via `_entManager.System<SharedMapSystem>().TryGetMap(new MapId(int.Parse(args[0])), out var mapUid)`; resolve the config via `_protoManager.TryIndex<WorldgenConfigPrototype>(args[1], out var config)`; call `config.Apply(mapUid.Value, _serManager, _entManager)`.

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~AttachWorldgenCommandTest`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add Content.Server/Administration/Commands/AttachWorldgenCommand.cs Content.IntegrationTests/Tests/Worldgen/AttachWorldgenCommandTest.cs
git commit -m "feat: add attachworldgen admin command"
```

---

### Task 4: Depletion bookkeeping

**Files:**
- Modify: `Content.Server/Worldgen/Components/WorldControllerComponent.cs`
- Modify: `Content.Server/Worldgen/Systems/Debris/DebrisFeaturePlacerSystem.cs` (`OnChunkLoaded` at line ~140, `OnChunkUnloaded` at line ~94)
- Test: `Content.IntegrationTests/Tests/Worldgen/DepletionBookkeepingTest.cs`

**Interfaces:**
- Produces: `WorldControllerComponent.ChunkOreBaseline` (`Dictionary<Vector2i, int>`), `WorldControllerComponent.ChunkOreRemaining` (`Dictionary<Vector2i, int>`). Consumed by Task 5.
- Produces: private helper `DebrisFeaturePlacerSystem.CountGatherableChildren(EntityUid grid) -> int`.

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Worldgen/DepletionBookkeepingTest.cs
[TestFixture]
public sealed class DepletionBookkeepingTest
{
    [Test]
    public async Task ChunkUnload_RecordsBaselineAndRemainingOreCounts()
    {
        // Arrange: spawn a WorldController-ed test map with AsteroidsStandard,
        // force-load a chunk (raise WorldChunkLoadedEvent / let DebrisFeaturePlacerSystem
        // spawn debris), then delete one debris grid's GatherableComponent children
        // to simulate mining before the chunk unloads.
        // Act: raise WorldChunkUnloadedEvent for that chunk.
        // Assert: WorldControllerComponent.ChunkOreBaseline[coords] equals the total
        // GatherableComponent count recorded at spawn; ChunkOreRemaining[coords] is
        // lower, reflecting the mined entities.
    }

    [Test]
    public async Task RepeatedLoadUnloadCycles_AccumulateRatherThanReset()
    {
        // Arrange: same setup as above.
        // Act: load -> unload -> load -> unload the same chunk twice in a row
        // (simulating a player leaving and returning more than once), mining some
        // ore during the second load.
        // Assert: ChunkOreBaseline[coords] is the sum across both loads (not just the
        // most recent one), and ChunkOreRemaining[coords] reflects both unloads summed
        // - confirms the bookkeeping accumulates instead of overwriting.
    }

    [Test]
    public async Task WorldControllerComponent_DepletionDictsSurviveSaveLoad()
    {
        // Arrange: a map with WorldControllerComponent.ChunkOreBaseline/ChunkOreRemaining
        // populated with at least one entry.
        // Act: TrySaveMap the map to a temp path, then TryLoadMap it back.
        // Assert: the reloaded map's WorldControllerComponent has the same
        // ChunkOreBaseline/ChunkOreRemaining entries - this is the test that actually
        // proves the restart-durability claim in the spec's Constraints section,
        // rather than assuming it from where the fields live.
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~DepletionBookkeepingTest`
Expected: FAIL (fields/counting don't exist yet)

- [ ] **Step 3: Add the two dictionaries to `WorldControllerComponent`**

```csharp
[DataField("chunkOreBaseline")] public Dictionary<Vector2i, int> ChunkOreBaseline = new();
[DataField("chunkOreRemaining")] public Dictionary<Vector2i, int> ChunkOreRemaining = new();
```

- [ ] **Step 4: Implement `CountGatherableChildren` and record baseline in `OnChunkLoaded`**

```csharp
private int CountGatherableChildren(EntityUid grid)
{
    var count = 0;
    foreach (var child in Transform(grid).ChildEntities)
    {
        if (HasComp<GatherableComponent>(child))
            count++;
    }
    return count;
}
```

In `OnChunkLoaded`, right after `component.OwnedDebris.Add(point, ent);` (current line ~222), resolve the map's `WorldControllerComponent` (`TryComp<WorldControllerComponent>(chunkMap, out var controller)`) and add `CountGatherableChildren(ent)` into `controller.ChunkOreBaseline[chunk.Coordinates]` (accumulate with `GetValueOrDefault`, don't overwrite).

- [ ] **Step 5: Record remaining ore in `OnChunkUnloaded`**

Before the existing `foreach (var debris in component.OwnedDebris) QueueDel(debris.Value);` loop, resolve `WorldChunkComponent` on `uid` to get `chunkComp.Map`, resolve that map's `WorldControllerComponent`, sum `CountGatherableChildren` over every non-null, existing `debris.Value` in `component.OwnedDebris`, and accumulate that sum into `controller.ChunkOreRemaining[args.Coords]` (`GetValueOrDefault` + add, same as baseline).

- [ ] **Step 6: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~DepletionBookkeepingTest`
Expected: PASS

- [ ] **Step 7: Commit**

```bash
git add Content.Server/Worldgen/Components/WorldControllerComponent.cs Content.Server/Worldgen/Systems/Debris/DebrisFeaturePlacerSystem.cs Content.IntegrationTests/Tests/Worldgen/DepletionBookkeepingTest.cs
git commit -m "feat: track per-chunk ore depletion on WorldControllerComponent"
```

---

### Task 5: Depletion-scaled spawn density

**Files:**
- Modify: `Content.Server/Worldgen/Systems/Debris/DebrisFeaturePlacerSystem.cs` (`OnChunkLoaded`, density calculation at line ~157-159)
- Test: `Content.IntegrationTests/Tests/Worldgen/DepletionDensityTest.cs`

**Interfaces:**
- Consumes: `WorldControllerComponent.ChunkOreBaseline`/`ChunkOreRemaining` (Task 4).

- [ ] **Step 1: Write the failing test**

```csharp
// Content.IntegrationTests/Tests/Worldgen/DepletionDensityTest.cs
[TestFixture]
public sealed class DepletionDensityTest
{
    [Test]
    public async Task RevisitingDepletedChunk_SpawnsFewerDebrisThanFreshVisit()
    {
        // Arrange: a chunk with WorldControllerComponent.ChunkOreBaseline[coords] = 100
        // and ChunkOreRemaining[coords] = 20 (80% depleted).
        // Act: trigger OnChunkLoaded for that chunk twice - once with those values set,
        // once with no entry (fresh chunk) - recording point counts generated each time.
        // Assert: the depleted chunk generates fewer points (count scaled by ~0.2)
        // than the fresh one, for the same noise-derived base density.
    }

    [Test]
    public async Task UntouchedChunk_SpawnsAtFullDensity()
    {
        // Arrange: a chunk with no ChunkOreBaseline/ChunkOreRemaining entry at all.
        // Act: trigger OnChunkLoaded.
        // Assert: density used equals the raw noise-channel value, unscaled
        // (guards the zero-baseline case from Review Focus).
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~DepletionDensityTest`
Expected: FAIL (density isn't scaled yet)

- [ ] **Step 3: Scale `density` by remaining/baseline**

Right after the existing `if (density == 0) return;` check (current line ~159), before `GeneratePointsInChunk` is reached:

```csharp
if (TryComp<WorldControllerComponent>(chunkMap, out var controller)
    && controller.ChunkOreBaseline.TryGetValue(chunk.Coordinates, out var baseline)
    && baseline > 0)
{
    var remaining = controller.ChunkOreRemaining.GetValueOrDefault(chunk.Coordinates);
    density *= remaining / (float)baseline;
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~DepletionDensityTest`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add Content.Server/Worldgen/Systems/Debris/DebrisFeaturePlacerSystem.cs Content.IntegrationTests/Tests/Worldgen/DepletionDensityTest.cs
git commit -m "feat: scale Worldgen debris density by chunk ore depletion"
```

---

### Task 6: Build verification and deploy documentation

**Files:**
- Modify: `/home/lordrepizz/SpaceStation14/NOTES.md` (untracked operator runbook, outside this git repo)

- [ ] **Step 1: Full solution build**

Run: `dotnet build Content.Server/Content.Server.csproj -c Release`
Expected: 0 Errors, warning count unchanged from the pre-existing baseline.

- [ ] **Step 2: Run the full Worldgen test subset together**

Run: `dotnet test Content.IntegrationTests --filter FullyQualifiedName~Worldgen`
Expected: all PASS

- [ ] **Step 3: Add a "Pending for next deploy" entry to NOTES.md**

Summarize: what was added (Outpost worldgen config, station safe zone, depletion tracking), that nothing is live yet, and the exact one-time step to run after the next deploy: `attachworldgen <Outpost's MapId> Outpost` in the server admin console. Note that `<Outpost's MapId>` must be read from the live server (e.g. via an existing `mapid`/`listmaps`-style admin command) at deploy time, since it isn't a fixed value.

- [ ] **Step 4: Commit**

```bash
git add -A
git commit -m "docs: note Worldgen rollout step for next deploy"
```
