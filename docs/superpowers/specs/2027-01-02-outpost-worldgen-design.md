# Outpost space generation (Worldgen + safe zone)

## Intent and why

The server is moving to a "persistent baseline station" model: one station
(Outpost) that players build up over weeks/months, reset only by an admin,
never by a round timer or vote. Salvaging, shuttle travel, and exploration
of the space around the station are meant to be a core, ongoing part of
that experience, not a one-off event.

Three complementary ways to gather resources/discover things are planned,
each with a different cost/convenience trade-off, all player-built (nothing
is handed to players beyond a small starting shuttle):

1. **Open space around the station** — explored by flying out in a
   player-built shuttle. Slower, more effort, but open-ended: you go
   wherever you fly, and whatever's out there (ore, wrecks, salvage,
   eventually lore points of interest, science/botany specimens) gets
   visibly thinner the more it's mined, rather than fully refreshing
   every time someone flies back through.
2. **Salvage Magnet** — a player-built machine that pulls a piece of debris
   to the station. Convenient, no shuttle needed, but you can't choose what
   you get.
3. **Salvage Expeditions** — a player-built console that sends the crew to
   a temporary, instanced site with a time limit. Existing vanilla system,
   already works as-is, out of scope for this doc.

This doc covers **only piece 1**: generating that open, persistent space
around the station, and making sure it doesn't generate on top of the
station itself. Pieces 2 and 3 need no new engineering — they're already
normal player-constructible machines (`SalvageMagnet`,
`ComputerSalvageExpedition`), and Outpost doesn't pre-place either, so the
"build it yourself" requirement is already satisfied for them.

## Goals

- Space around Outpost generates automatically as players fly into it,
  using the engine's existing Worldgen system.
- A safe radius around the station (~1km, see Approaches) never generates
  debris on top of the station.
- Past that radius, a real debris field generates: ore/mineable asteroids
  and salvage wrecks, using content that already exists in the repo.
- A chunk a player has already mined stays stripped: the more ore/wrecks
  that got cleared out of it, the less spawns there on a later visit,
  instead of a full fresh batch every time. This holds within a server
  session and across restarts, without keeping anything loaded/costing
  server resources while no one's nearby — the existing
  delete-debris-when-no-one's-around behavior is kept exactly as it is
  today.
- It survives server restarts and plays along with the existing
  autosave/`persistencesave` flow with no special-casing.

## Non-goals (this doc)

- Authoring new lore points of interest, or science/botany specimen debris.
  The mechanism this doc builds supports adding that later the same way
  `AsteroidsStandard` is defined now; writing that content is a separate,
  follow-up pass.
- Anything about the Magnet or Expeditions systems.
- A soft/gradient transition at the safe zone edge (see Approaches — hard
  edge was the chosen approach).
- Changing how autosave or `persistencesave` work.

## Anti-goals

- Nothing should require an admin to hand-place debris going forward
  (that's the whole point of switching from `GridSpawner` markers to real
  Worldgen).
- Nothing should spawn debris that never unloads. Since this round never
  resets, anything generated has to be capable of unloading the way
  Worldgen already does for unvisited chunks — a one-shot "scatter debris
  at startup" approach was rejected for exactly this reason.
- The station itself must never be at risk of debris spawning on it.

## Constraints

- Outpost's station grid and the generated field share one `MapId`
  (confirmed: Worldgen chunk loading is driven by proximity to any entity
  with a Mind, anywhere on the map with a `WorldControllerComponent` —
  including players standing on the station itself).
- Whatever gets attached to the live map has to survive a restart. The
  map entity's own components are part of what `TrySaveMap`/autosave
  serializes (confirmed via the `maps:` section format used by every map
  file, including `outpost.yml`), so once the right components are on the
  live map entity, no special reapplication-on-boot logic is needed.
- The `Default` worldgen config shipped in
  `Resources/Prototypes/World/worldgen_default.yml` references biome IDs
  (`FrozenCrystalBiome`, `IronrockBiome`, `VoidBiome`, `BaseBiome`, etc.)
  that don't exist anywhere in this repo — it can't be used as-is. Only
  `AsteroidsStandard` (the real content biome) and the two
  `AsteroidsFallback`/`Failsafe` catch-alls are real, working prototypes.
  A new config has to be written for Outpost specifically.
- `AsteroidsStandard` (the biome this doc reuses) is **not** driven by
  `WorldControllerSystem.DoEntitySpawns`/`ChunkOwnedEntitySystem` — those
  exist in the engine but aren't used by any real biome in this repo.
  Its actual content comes from `DebrisFeaturePlacerSystem`
  (`Content.Server/Worldgen/Systems/Debris/DebrisFeaturePlacerSystem.cs`),
  driven by the `DebrisFeaturePlacerController`/`SimpleDebrisSelector`/
  `NoiseDrivenDebrisSelector` components its `chunkComponents:` list
  attaches. Confirmed by reading that system in full. Each "debris"
  entity (`AsteroidDebrisSmall`, etc.) is itself a small `MapGrid` with
  real mineable ore walls, procedurally built fresh every time one spawns
  (`BlobFloorPlanBuilderSystem`/`SimpleFloorPlanPopulatorSystem`) — so an
  already-mined asteroid can't be "remembered and respawned" from just its
  prototype id; respawning it would hand back a fresh, fully-intact
  asteroid with a brand-new random layout, not the stripped-down one a
  player left.
- As written today, `OnChunkUnloaded` in that system deletes every
  still-standing debris grid the moment its chunk unloads, and the
  following visit spawns a full fresh batch again — no memory of what
  was mined. This doc's depletion goal requires changing this, without
  giving up the existing "nothing costs memory/CPU while no one's
  nearby" behavior (explicit ask, to protect this hardware — 4 cores,
  14GB RAM, round never resets).
- The per-chunk bookkeeping entities Worldgen creates
  (`WorldChunkComponent`, `LoadedChunkComponent`, and
  `DebrisFeaturePlacerControllerComponent`) are spawned in null-space
  (`Spawn(controller.ChunkProto, MapCoordinates.Nullspace)`) and never
  reparented onto the real map. Confirmed via RobustToolbox's
  `MapLoaderSystem.Save.cs`: `TrySaveMap` only serializes the map entity
  and its actual transform-tree children, so these chunk entities — and
  anything stored only on them — do **not** survive a save/restart at
  all. The map entity's own components (`WorldControllerComponent`,
  `BiomeSelectionComponent`) do not have this problem: they're the thing
  being saved, not children of it. Any state that needs to survive a
  restart has to live there, not on the chunk entities.
- Mined ore walls (`WallRock` and its ore-specific variants) carry
  `GatherableComponent` (`Content.Shared/Gatherable/Components/
  GatherableComponent.cs`) until destroyed; their `Destructible` threshold
  triggers a `Destruction` act on enough damage, which deletes the wall
  entity. Counting remaining `GatherableComponent` children of a debris
  grid is therefore a simple, accurate proxy for "how much of this rock is
  left" — no separate ore-tracking state needed.

## Approaches

**For generating the field at all:**

- **Worldgen (chosen).** Built-in, automatic: any player's proximity
  triggers nearby chunks to generate (via a biome's entity table) and
  unload again once nobody's nearby. Self-bounding — it only ever
  generates where someone actually flies. The repo already has one fully
  working biome (`AsteroidsStandard`: ore asteroids + scrap/salvage
  wrecks) that can be reused directly, so there's no new debris content
  to write for a first working version.
- **Hand-placed `GridSpawner` markers** (what was done tonight for
  shuttles). Rejected for this purpose: doesn't scale, needs continuous
  admin effort, isn't "space that grows as you explore."
- **One-shot scatter at roundstart.** Rejected: nothing would ever
  unload, so in a round that never resets this grows the save file
  forever.

**For keeping debris off the station (the safe zone):**

- **Hard edge (chosen): no debris within N chunks of the station, full
  density immediately past it.** Biome selection already works per-chunk,
  so a hard cutoff is what the system gives for free — no biome-blending
  logic needs to be written.
- **Gradient (sparse near the edge, denser further out).** Would need new
  code to blend between two biomes' chunk content by distance; the
  system has no such blending today. Rejected for this pass as real
  extra engineering for a softer feel that wasn't asked for strongly
  enough to justify it. Can be revisited later without redoing the hard
  edge's plumbing — it would slot in at the same point.

**For making revisited chunks stay as the player left them:**

- **Never delete standing debris on unload.** Simplest possible change
  (delete one loop), and perfectly faithful — nothing is ever
  reconstructed from memory, it just never goes away. Rejected: this is
  exactly the unbounded-growth anti-goal above. It trades a known,
  already-accepted memory profile (debris only exists near a player, ever)
  for an open-ended one bounded only by how far players explore over
  months of a round that never resets — not an acceptable trade on this
  hardware.
- **Remember exact prototype + position, respawn it on return.** Doesn't
  actually work for this biome's content (see Constraints): each debris
  piece is a procedurally-built grid, so "respawn the same prototype"
  produces a fresh, fully-intact asteroid with new random internal
  layout, not the mined-down one a player left. Rejected as not solving
  the actual problem for this content.
- **Track a per-chunk depletion fraction, scale spawn density by it
  (chosen).** Add two small dictionaries to `WorldControllerComponent`
  (survives restarts, see Constraints): running totals of how much
  mineable ore has ever existed in a chunk versus how much was left the
  last time it unloaded. When a debris grid's chunk unloads, count its
  remaining `GatherableComponent` children before deleting it as today,
  and roll that into the chunk's totals. When the chunk is next loaded,
  scale the biome's normal spawn density down by how depleted the chunk
  is. Keeps today's delete-when-unvisited behavior and its resource
  profile exactly as is — nothing new stays loaded or grows unbounded —
  while making a heavily-mined area visibly sparser on return instead of
  silently refreshing to full. Doesn't preserve exact wall-by-wall state
  (a revisited chunk gets fewer new asteroids, not the literal leftover
  ones), which is the trade for keeping the memory profile unchanged.

## Decisions made in conversation

- Safe zone radius: **~1km**, which is 8 chunks
  (`WorldGen.ChunkSize = 128` units/chunk, so 8 × 128 = 1024 ≈ 1km).
- Safe zone shape/transition: **hard edge**, not gradient (see above).
- Field content for the first working version: reuse `AsteroidsStandard`
  as-is (ore + salvage wrecks). No new debris entities needed to ship
  this.
- Depletion tracking ships as part of this first version (not deferred),
  as a per-chunk depletion fraction (not exact per-debris memory — see
  Approaches), explicitly to avoid any change to the existing
  resource/memory profile of debris far from players.
- This is deploy-bundled work, not urgent — rides along with the
  reconnect fix and grid-spawner work already committed and waiting for
  "next deploy."

## What's left to the builder

1. **A way to express "within N world units of a point" as a biome
   condition.** Noise channels can't do this — traced
   `NoiseChannelConfig.Evaluate()` in full: every output still runs
   through the underlying Perlin/Cellular function, there's no way to
   make it return a literal distance. Instead, add two nullable fields
   directly to `BiomePrototype`
   (`Content.Server/Worldgen/Prototypes/BiomePrototype.cs`):
   `[DataField("originOffset")] public Vector2 OriginOffset` (default
   zero) and `[DataField("maxRadius")] public float? MaxRadius` (a
   `minRadius` counterpart isn't needed for this doc but costs nothing to
   add alongside it for symmetry/future reuse). In
   `BiomeSelectionSystem.CheckBiomeValidity`
   (`Content.Server/Worldgen/Systems/Biomes/BiomeSelectionSystem.cs:87`),
   after the existing noise-range loop, reject the biome if
   `MaxRadius.HasValue` and
   `(WorldGen.ChunkToWorldCoordsCentered(coords) - OriginOffset).Length()`
   exceeds it.
   The live station is at world position `(-48.571354, -855.15106)`
   (read directly from `Resources/Maps/outpost.yml`'s grid transform),
   not `(0, 0)` — confirmed a real difference, not a hypothetical one.
   `StationSafeZone`'s `originOffset` must use that value.
2. **A new `StationSafeZone` spaceBiome prototype**: empty
   `chunkComponents` (nothing spawns), `noiseRanges: {}` (required field,
   but nothing to constrain here), `originOffset: -48.571354,-855.15106`,
   `maxRadius: 1024` (1024 world units ≈ 1km), and a `priority` higher
   than `AsteroidsStandard`'s (currently `0`) so it wins inside the
   radius.
3. **A new `worldgenConfig` prototype** for Outpost (not the broken
   `Default`), listing `StationSafeZone`, `AsteroidsStandard`,
   `AsteroidsFallback`, `Failsafe` — priority ordering is driven by each
   biome's own `priority` field, not list order, so just get the
   priorities right.
4. **A one-time way to attach `WorldController` + `BiomeSelection`
   (pointed at the new config) to the live Outpost map entity.** No
   existing admin command adds arbitrary components to an entity. The
   builder should add a small, admin-only console command for this
   (follow the existing pattern in `Content.Server/Administration/
   Commands/`) rather than hand-editing the live save file directly —
   given the tile-corruption incident from manual map editing earlier
   this session, hand-editing `/current`'s YAML directly should be
   avoided. Run once, after deploy; the components then persist through
   normal autosave/restart like any other map data.
5. Confirm in a build/test pass that chunk loading actually behaves as
   read in `WorldControllerSystem` once live (automatic unload after
   `CCVars.WorldChunkUnloadDelay`, generation capped by
   `MaxLoadedChunkUpdatesPerTick`) — this was read in the source but
   never exercised against a running persistent round.
6. **Depletion tracking.** Add two `[DataField]` dictionaries to
   `WorldControllerComponent`, keyed by `Vector2i` chunk coordinates:
   cumulative ore baseline and cumulative ore remaining. In
   `DebrisFeaturePlacerSystem.OnChunkUnloaded`, before `QueueDel`-ing
   each entry in `component.OwnedDebris`, count its children carrying
   `GatherableComponent` and add that count to the chunk's running
   "remaining" total; the "baseline" total for a debris grid is recorded
   once, right after it's spawned in `OnChunkLoaded` (count its
   `GatherableComponent` children immediately after `Spawn()` returns —
   confirmed safe: `BlobFloorPlanBuilderSystem`/
   `SimpleFloorPlanPopulatorSystem` both build the grid synchronously via
   local events fired during that same `Spawn()` call, nothing is
   deferred to a later tick). In `OnChunkLoaded`, after the existing
   `density` calculation (current line ~157-159), scale it by
   `1 - (remaining / baseline)` for this chunk before generating spawn
   points, guarding the zero-baseline case (untouched chunk) as no
   reduction.
7. Before relying on (6), confirm that debris entities are actually
   deleted (not converted into a leftover/husk entity that sticks
   around) when a player mines or salvages them. If some debris survives
   harvesting as a different entity, it would get wrongly counted as
   "remaining" and under-deplete the chunk.

## Post-implementation corrections

Built as `worldgen-depletion`, reviewed, then fixed on
`worldgen-followup-fixes` (both merged into `staging-stable`, deployed
2027-01-02). Everything above is the design-time analysis, kept as
written; this section corrects the parts later found wrong during
implementation and review, so a future reader doesn't take the
original claims at face value.

- **Item 4 was wrong.** "No existing admin command adds arbitrary
  components to an entity" — `WorldgenConfigSystem` already registered
  `applyworldgenconfig <mapId> <worldgenConfigId>`, doing exactly this,
  before this feature existed. The plan built a redundant
  `attachworldgen` command as a result; final review caught the
  duplication, and it was deleted in favor of the existing command.
- **The "simple, accurate proxy" claim (just above Approaches) was
  incomplete.** Not every ore-bearing wall carries `GatherableComponent`
  — the `IronRock*` family (used at real probability in
  `AsteroidsStandard`'s own debris table) drops ore via
  `OreVeinComponent` on destruction instead, with no `GatherableComponent`
  at all. Those chunks' ore was invisible to depletion tracking until
  fixed: both the baseline and remaining counts now check for either
  component.
- **Item 6's formula was backwards as literally stated.** `density` in
  `DebrisFeaturePlacerSystem` is the Poisson sampler's *minimum spacing*
  between points, not a point count — scaling it down (by either
  `remaining/baseline` or `1-(remaining/baseline)`) packs points *closer
  together*, the opposite of thinning them out. The actual fix leaves
  spacing untouched and instead rejects already-generated points
  probabilistically, with `remaining/baseline` as the *keep* chance (not
  `1 -` that) per point.
- **Item 7's instinct was right, but the actual cause was different.**
  Debris entities mined via `GatherableComponent` are deleted cleanly, as
  assumed — no husk problem there. The real issue was
  `ConstructionSystem.OnConstructionMapInit` stripping a debris grid's
  ownership marker the moment any construction-capable entity (e.g.
  `WallSolid`, which scrap wrecks place on every Plating tile) map-inits
  onto it — meant to stop worldgen garbage-collecting a grid a player
  built on, but firing just as readily for a wreck's own baked-in
  scenery. That permanently blocked the chunk from ever spawning new
  debris again. Fixed without touching `ConstructionSystem`: the wreck's
  own population step now restores ownership if this happens as a side
  effect of spawning its own content.
- **Item 5 was confirmed, not just read.** A test now drives the real
  `WorldLoaderComponent`-detection and `chunk_unload_delay` timer path
  end-to-end (not a directly-raised event) and passed without needing
  any code change.
- **One deliberate non-fix:** depletion's cumulative counters mean a
  heavily-mined chunk left alone slowly drifts back toward full density
  over repeated untouched revisits. Raised during review as a possible
  concern; the owner's call was that this is the intended feel
  (depletion reflects recent activity, not a timer or a permanent
  state), so it was left as designed rather than "fixed."
