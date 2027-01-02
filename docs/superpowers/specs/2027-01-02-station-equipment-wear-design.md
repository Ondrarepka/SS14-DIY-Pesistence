# Station equipment wear (engineering maintenance)

## Intent and why

The server is a persistent baseline station (see the worldgen design doc),
so unlike a normal SS14 round nothing resets — whatever the crew builds
and runs stays running for weeks/months. Right now equipment never
degrades: the only failures in the base game are one-off random
`StationEvents` (`GasLeakRule`, `PowerGridCheckRule`, `VentClogRule`,
`BreakerFlipRule`, etc.), unrelated to how hard anything is actually being
run. The owner wants maintenance to be a real, ongoing engineering job:
neglected equipment should be able to genuinely fail and hurt people or
black out systems, not just tick through flavor events.

This is meant to feel earned, not random: a crew that's paying attention
sees a machine getting worse before it fails and can intervene; a crew
that ignores the warning signs is gambling with rising odds, not certain
doom on a fixed schedule.

## Goals

- Machines accumulate wear from being **used/loaded hard**, not from the
  passage of time alone. An idle SMES at trickle charge should barely
  wear; one running near capacity constantly should wear fast.
- As wear climbs, the machine **telegraphs** it — visible/audible signs
  (sparking, flickering, rising gauge readouts, an appearance-layer
  change) that don't require a tool to notice.
- A deeper, **instrumented** layer exists for engineers who want the
  exact number (e.g. via a diagnostic tool or an existing console), but
  it's optional, not required to know something's wrong.
- At high wear, the machine can **actually fail** — a real, harmful
  consequence appropriate to that machine type (power surge, gas
  release, door malfunction), not just a cosmetic state.
- Failure is **probabilistic and scales with wear**: higher wear means a
  higher chance per check, never a guaranteed deadline. Vigilance lowers
  risk; it never drops it to exactly zero on its own (no such thing as
  "safe because the number hasn't hit 100% yet").
- **Repairing** a telegraphing machine takes the matching tool, time (a
  DoAfter), and **consumes a part** sourced from the existing
  material/mining economy (the same refined-material pool the
  ore-depletion worldgen system feeds) — neglect now competes with
  everything else those materials are used for, the same way depleting a
  chunk's ore does.
- First pass is scoped to **engineering's own systems**: power (SMES,
  substations, APCs) and atmos (vent pumps, scrubbers), plus airlocks.
- Wear state **survives server restarts** with no special persistence
  code, by living as a component directly on the same entities the
  station grid already saves.

## Non-goals (this doc)

- Any department besides engineering (medical/science/etc. equipment
  wear is a later, separate pass if it happens at all).
- Atmos pipes/canisters themselves, disposal, or other machine types
  beyond the five call out above (SMES, substations, APCs, vent pumps,
  vent scrubbers) plus airlocks.
- New bespoke part/material prototypes ("a capacitor item", "a door
  motor item"). MVP repairs consume existing material stacks (steel/glass
  sheets, cable coils — whatever's already produced by smelting mined
  ore). Flavorful dedicated part items can follow later without changing
  the wear mechanism itself.
- Time-based/idle decay. Raised and explicitly rejected in favor of pure
  usage/load-based wear.
- A skill-check or minigame for repair. It's tool + DoAfter + part,
  matching how repairs already work elsewhere in the game.
- Reworking the existing random `StationEvents` (`GasLeakRule` etc.) —
  they keep existing independently; this system is additive.

## Anti-goals

- A machine must never fail with **zero** prior telegraphing. That's the
  one thing keeping "real risk" from reading as bad luck instead of
  earned consequence.
- A sufficiently diligent crew must **not** be able to reduce failure
  risk to provably zero just by servicing on a schedule — it's
  probabilistic by design (mirrors the worldgen depletion system's own
  "reflects recent activity, not a solvable state" philosophy).
- No new persistence plumbing should be needed. If an approach would
  require special-casing save/load (the way worldgen's null-space chunk
  entities did), that's a sign it's the wrong approach here — see
  Constraints.
- Tuning one machine type's wear/failure curve should not require
  touching a different machine type's code (the shared core exists
  precisely to keep the five integrations from drifting independently).

## Constraints

- All five in-scope machine types (`SmesComponent`, the
  `PowerNetworkBatteryComponent` substations use, `ApcComponent`,
  `GasVentPumpComponent`, `GasVentScrubberComponent`) and airlocks
  (`AirlockComponent`/`SharedAirlockSystem`) are ordinary entities parented
  onto the station grid, saved the normal way every grid entity is.
  Unlike Worldgen's chunk bookkeeping entities (spawned into
  null-space, never part of the map's transform tree, and therefore
  **not** saved — see the worldgen doc's Constraints), a `[DataField]`
  component placed directly on these entities persists through normal
  autosave/restart with no extra work. This is a real difference from
  the worldgen case and the reason wear can be "just a component."
- Per-system load signals already exist, confirmed by reading each
  component/system, and differ in shape per machine type — there is no
  single existing "load fraction" field to read uniformly:
  - SMES and substations both drive through
    `PowerNetworkBatteryComponent` (`Content.Server/Power/Components/
    PowerNetworkBatteryComponent.cs`), which exposes `CurrentSupply` and
    `MaxSupply` — `CurrentSupply / MaxSupply` is a ready-made load
    fraction.
  - `GasVentPumpSystem.OnGasVentPumpUpdated`
    (`Content.Server/Atmos/Piping/Unary/EntitySystems/
    GasVentPumpSystem.cs`) computes a local `transferMoles` value each
    `AtmosDeviceUpdateEvent` tick — a ready per-tick throughput number,
    but it's a local variable today, not stored on the component; reading
    it means a small plumbing change (store it on the component, or fire
    a local event with the value) rather than reading an existing public
    field.
  - `GasVentScrubberComponent.TransferRate` is closer to a configured
    rate than an actual achieved flow; the scrubber system needs the same
    kind of check as the pump before deciding what "load" means for it.
  - Airlocks have no existing load/throughput field at all. The natural
    signal is **cycle frequency** — how often it's opened/closed per unit
    time — read via `DoorStateChangedEvent`
    (`Content.Shared/Doors/DoorEvents.cs`), not from a stored field.
- The mining/smelting material economy already produces standard stack
  prototypes (steel/glass sheets, cable coils, etc. — confirmed present
  under `Resources/Prototypes/Entities/Objects/Materials/` and consumed
  by the existing `Lathe`/construction systems). Repair parts for MVP
  should be an amount of one of these existing stacks, not a new
  prototype, per the Non-goals above.
- The repo already has a generic visual-layer-swap pattern used by
  several systems (e.g. `DamageStateVisualLayers`,
  `GunVisualLayers`/`AmmoVisualLayers` in `Content.Client`) — telegraphing
  should reuse that `AppearanceComponent` + client visualizer pattern
  rather than inventing a new client-side framework.

## Approaches

**For the core bookkeeping architecture:**

- **Shared `WearComponent` + `WearSystem` (chosen).** A generic
  component (current wear value, telegraph tier, cooldown on the next
  failure roll) on any eligible entity. Each host system
  (`SmesSystem`/power-net code, `GasVentPumpSystem`,
  `GasVentScrubberSystem`, the airlock system) calls
  `WearSystem.AddWear(uid, loadFraction, frameTime)` once per its own
  update — one line of integration each. `WearSystem` alone owns
  telegraphing, the probabilistic failure roll, and repair handling; on
  a failure roll succeeding it fires a generic `MachineWearFailureEvent`
  that each host system subscribes to, to implement its own specific
  consequence (surge/leak/jam). Centralizes the parts that should stay
  consistent (the failure curve, telegraph tiers, repair interaction)
  while leaving each machine type in charge of what "failing" actually
  does.
- **Fully bespoke, duplicated per system.** Rejected: the failure-curve
  math and telegraphing would be written five times and drift out of
  sync as each gets tuned independently, and adding a sixth machine type
  later (e.g. pipes) means starting over rather than reusing anything.
- **Reuse Damageable/Destructible.** Rejected: that framework is
  deterministic-threshold-based with no native probabilistic-roll
  concept, and several unrelated systems (explosions, fire, medical)
  already key off `TotalDamage`/damage thresholds — folding wear into it
  risks those systems reacting to something that was never meant to be
  "damage." A clean separate component avoids that cross-talk.

**For how wear is read into the shared system (the load signal):**

- **Direct per-tick call from each host system (chosen).** Each system's
  own `Update`/event handler computes its own load fraction however makes
  sense for that machine (see Constraints) and pushes it with one call.
  No new event/interface layer; each system already has an update loop to
  hook into.
- **A generic polling interface** (`IWearLoadSource` or similar) that
  `WearSystem` calls out to each tick. Rejected as unnecessary
  indirection for five fixed, known machine types — direct calls are
  simpler and just as decoupled in practice, since `WearSystem` never
  needs to enumerate source types.

## Decisions made in conversation

- Real risk: neglected machines can genuinely fail and hurt people/black
  out systems (not a pure economy/efficiency sink).
- Scope (first pass): power — SMES, substations, APCs; atmos — vent
  pumps, vent scrubbers; plus airlocks. Engineering department's
  responsibility.
- Wear driven by **usage/load**, not time — explicitly chosen over
  time-based or a hybrid, specifically so neglect reflects how the
  station is actually being run rather than a flat calendar checklist.
- Telegraphing: visible/audible symptoms as wear rises (no tool needed to
  notice), with an instrumented diagnostic layer as a deeper optional
  check for exact numbers. Chosen over pure "go scan everything" so
  non-engineers can also notice and report something's wrong.
- Failure is **probabilistic**, scaling with wear — chosen explicitly
  over a deterministic 100%-wear-means-failure bar, because the owner
  wants ongoing risk management ("thinking about why things are
  stressed"), not a solvable scheduling problem.
- Repair = tool + DoAfter + a consumed part drawn from the **existing
  material economy** (same pool the ore-depletion worldgen system feeds),
  not a free/costless action.
- Core architecture: shared `WearComponent`/`WearSystem`, with each of
  the five host systems integrating via one direct call per update tick.
- **On failure, the machine goes non-functional (offline/broken) until
  repaired** — not "bad thing happens once, keeps running at the same
  wear." Chosen specifically so a failure is a clear, self-evident
  emergency (a blackout, a leak that persists until fixed) rather than a
  one-off event with no lasting state. This means every host system
  needs a gate in its normal update/function path checking
  `WearComponent`'s failed state, and `MachineWearFailureEvent` handlers
  must both apply the one-off consequence *and* flip the machine into
  that non-functioning mode.
- **Repair is available at any wear level, not gated on telegraphing
  having started**, so a proactive crew can service machines before
  symptoms appear — this is what makes "maintenance" an ongoing job
  rather than pure incident response. **A successful repair fully resets
  wear to zero** (not a partial reduction); the cost/friction is in the
  tool + DoAfter + consumed part, not in needing repeated repairs to
  clear one machine.
- **Deliberately overloading a machine to induce failure (griefing/
  sabotage) is accepted as emergent gameplay for v1**, the same category
  as flooding atmos or overloading a singularity today — no abuse
  mitigation (load-source discrimination, admin logging of induced
  failures, etc.) is in scope for this pass.

## What's left to the builder

1. **Exact load-fraction formula per machine type.** SMES/substations:
   `CurrentSupply / MaxSupply` off `PowerNetworkBatteryComponent` is the
   obvious candidate, but confirm it behaves sanely at edge cases (zero
   `MaxSupply`, a battery that's disconnected). APCs draw from the same
   network plumbing — confirm whether `ApcComponent` needs its own signal
   or can read off the same battery data. Vent pumps/scrubbers: decide how
   to surface `transferMoles`/actual achieved flow out of the per-tick
   local computation (store on the component vs. a local event) and what
   "fully loaded" means as a denominator. Airlocks: define the
   cycle-frequency window (e.g. cycles per minute, decayed over time)
   that becomes the load fraction from `DoorStateChangedEvent`.
2. **Telegraph tiers and their visuals/audio**, and exactly which
   `AppearanceComponent` layers/states each machine type gets at each
   tier (how many tiers, what they look/sound like per machine).
3. **The failure probability curve** (wear → chance per check, and how
   often checks happen) and **the actual failure consequence per machine
   type**: what a SMES/substation surge does to connected devices, what a
   vent pump/scrubber failure releases/where, what an airlock failure
   does (stuck open/closed, electrify, etc.) — each implemented as a
   handler for `MachineWearFailureEvent` in that machine's own system.
4. **Repair specifics per machine type**: which tool, which existing
   material stack and how much of it, and the DoAfter duration. Can
   reasonably differ per machine type or be a single shared default to
   start.
5. **The instrumented diagnostic layer's exact form** — a new
   multitool/diagnostic-tool verb, or hooking into the existing
   `PowerMonitoringConsoleSystem` for the power-side machines (atmos and
   airlocks would still need something of their own either way).
6. **Tuning numbers** generally — all of the above is a first cut; actual
   wear-accumulation rates, failure probabilities, and telegraph
   thresholds need playtesting on the live persistent server to land on
   "real risk" without being either toothless or unfair.
7. **Confirm `WearComponent` attaches correctly to the already-placed
   SMES/substations/APCs/vents/scrubbers/airlocks on the currently-live
   persistent map**, not just newly-spawned ones, once added to their
   prototypes. Expected to work fine under Robust Toolbox's normal
   prototype/entity-diff loading (this is standard behavior for adding a
   component to an existing prototype, not something special to this
   feature), but worth a quick empirical check given this ships onto a
   live server rather than a fresh map — not planned around further, per
   builder-check feedback rating this low-stakes.
