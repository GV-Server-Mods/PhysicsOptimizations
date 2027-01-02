# ⚡ GVK Physics Optimizer

**Unified High-Performance Havok Physics Optimization & Collision Defense Engine for Space Engineers Dedicated Servers (Torch)**

* **Plugin Type**: Torch Dedicated Server Plugin (.NET Framework 4.8, x64, WPF UI)
* **Target Environment**: Space Engineers Dedicated Servers / Torch (Universal Standalone Plugin, battle-tested on GV: Deserts of Kharak)
* **Package**: `GVK_PhysicsOptimizations.zip` (plugin DLL + manifest; Release builds carry no PDB and no local paths, Debug builds add the PDB)
* **Build**: `dotnet build -c Release` from `PhysicsOptimizations/` (set `TorchDir` in the `.csproj` to your Torch folder); the build copies the zip into `<TorchDir>\Plugins` unless you add `-p:SkipTorchDeploy=true`
* **Version**: 2.6.0 (in-log branding, `manifest.xml`, and `.csproj` `<Version>` all read 2.6.0)

---

## 1. Project Intent & Core Philosophy

In Space Engineers, Havok physics calculations consume up to 60-70% of server CPU time on rover-heavy and combat worlds. When rovers collide with voxels, thrusters burn internal armor, or idle grids drift, the server sim-speed craters.

**`PhysicsOptimizer` (v2.0)** is a unified server-side physics overhaul. It permanently fuses high-performance suspension and rigid body deactivation routines with the battle-tested structural collision defenses formerly housed in `GridDefender`. The engine delivers a locked **60 TPS server sim-speed** while actively preventing Clang kraken events, phantom forces, and voxel tunneling.

The plugin is built from exactly **13 Torch PatchManager patch targets** across 8 patch files, **5 stepped simulation modules**, **1 event-driven collision defense engine**, and **1 event-driven thruster clearance engine**. All 13 targets are enumerated in Section 4; every feature system that consumes them is documented in Section 5.

### Key Performance & Defense Pillars:
* 🏎️ **Consolidated Wheel & Suspension Physics**: Eliminates wheel-well armor compound queries via symmetrical broadphase collision masks, discovers world rovers on server cold-start, and sleeps 60Hz raycasts on parked rovers with a ~1ns short-circuit flag.
* 💤 **Aggressive Rigid Body Sleeping**: Actively forces motionless unpiloted dynamic grids into Havok sleep mode (`rigidBody.Deactivate()`), backed by fail-safe gravity/landing-gear/thruster guards and three independent instant-wake paths.
* ⛏️ **$O(N)$ Proximity Ore & Item Merging**: Merges floating ore boulders and dropped components using spatial grid hashing and object pooling, slashing active rigid body counts with zero heap allocations.
* 🦾 **Subgrid Constraint Stabilizer & Detach Reset**: Synchronizes Havok micro-velocities across resting mechanical subgrids (rotors/hinges/pistons) to kill Clang vibration loops, masks tiny utility subgrids out of broadphase, and forces an immediate broadphase refresh on detach/split to eliminate the persistent subgrid "ghost" collision bug.
* 🚀 **Adaptive TOI & Heightmap Reversion**: Dynamically assigns discrete collision quality to cruising grids to cut continuous TOI pairs, while reverting to Continuous TOI near planetary surfaces, near other dynamic grids, for small craft, and always for PMW missiles.
* 🎯 **Deformation Defense Engine (8-Stage Pipeline)**: A single gate on `MyGridPhysics.PerformDeformation` that classifies every collision - subgrid contacts, floating debris, PMW missiles, docking bumps, station strikes, terrain crashes, ship ramming - and suppresses or scales deformation damage accordingly.
* 🛡️ **Layered Armor Occlusion**: A `MyDamageSystem` before-damage handler that shields interior components behind true structural armor blocks from spherical deformation damage bleed.
* 🔥 **Instant Thruster Clearance & Vaporization** (own module, `ThrusterClearance`): Replaces expensive volumetric Havok shape casts with tiered 1/5/9-ray nozzle raycasts. External grids (landing pads) receive immunity in Optimized mode, while illegally buried thrusters instantly vaporize their own obstructing blocks.
* ⛰️ **Voxel Normal Arbitrator & Cutout Suppression**: Eliminates "Voxel-Vice" terrain trapping by detecting inverted downward contact normals against voxels and correcting them, and suppresses explosive voxel carving to preserve planetary terrain.
* 🎪 **Active Push-Apart**: Detects physically embedded or wedged grids, and translates them out of terrain or overlapping grids along the resolved escape vector or gravity up-vector.
* ⚡ **Zero Hot-Path Allocations**: Zero memory allocations in simulation loops with stepped evaluation intervals (30-120 frames), atomic telemetry updates, pooled collections, and deterministic entity eviction on despawn.

---

## 2. System Architecture

```mermaid
graph TD
    UI[WPF 6-Tab Dashboard<br/>Physics Optimizations - Water Mod - Grid Defender - Vanilla Trim - Live Telemetry - Server Costs] --> Plugin
    CFG[(PhysicsOptimizer.cfg)] --> Plugin
    Plugin[PhysicsOptimizerPlugin<br/>Torch lifecycle + 60Hz frame dispatcher] --> Tel[Live Telemetry + Defense Statistics]
    Plugin --> Audit[PatchConflictAudit<br/>first-tick conflict scan of all 13 targets]

    Plugin --> Modules[7 Self-Contained Feature Modules<br/>1. WheelOptimizer - 30 frame interval<br/>2. RigidBodySleep - 60 frame interval<br/>3. OreMerge - 120 tick interval<br/>4. SubgridStabilizer - 30 frame interval<br/>5. AdaptiveCollision - 30 frame interval<br/>6. GridDefender - event-driven + tick queue<br/>7. ThrusterClearance - event-driven]

    Modules --> Patches[13 Torch PatchManager Targets Embedded in Modules<br/>WheelOptimizer: MotorSuspension x3<br/>RigidBodySleep: ShipController x1, DamageSystem x1<br/>SubgridStabilizer: Detach x1, CreateSplit x1<br/>GridDefender: GridPhysics x2, Explosion x2, Occlusion x1<br/>ThrusterClearance: ThrustDamage x1]

    Patches --> Game[SE Game Code<br/>MyMotorSuspension - MyShipController - MyDamageSystem<br/>MyGridPhysics - MyExplosion - MyThrust<br/>MyMechanicalConnectionBlockBase - MyCubeGrid]
```

All patches are registered through **Torch PatchManager** (`PatchContext.GetPattern` + `Prefixes`/`Suffixes`) - Torch's own MSIL rewriter, not Harmony. Every target is also registered into `PatchConflictAudit`, which runs once on the first session tick and warns on any foreign detour (Torch or raw-Harmony) touching our methods.

### Project Structure & Component Index

| Component | File | Description |
| :--- | :--- | :--- |
| **Plugin Entry** | [`PhysicsOptimizerPlugin.cs`](PhysicsOptimizations/PhysicsOptimizerPlugin.cs) | Central lifecycle manager (`TorchPluginBase`, `IWpfPlugin`). Frame-counter dispatcher for all modules, patch registration, entity add/remove hooks, config persistence, and console telemetry heartbeat. |
| **Config Model** | [`Config/PhysicsOptimizerConfig.cs`](PhysicsOptimizations/Config/PhysicsOptimizerConfig.cs) | Persistent ViewModel managing all engine toggles, thresholds, logging flags, and collision defense properties. |
| **Optimizer Interface** | [`Modules/IPhysicsOptimizer.cs`](PhysicsOptimizations/Modules/IPhysicsOptimizer.cs) | Common contract for all feature optimizers: `Init`, `Update`, `OnEntityAdded/Removed`, `UpdateConfig`, `Dispose`. |
| **Optimization Telemetry** | [`Services/OptimizationTelemetry.cs`](PhysicsOptimizations/Services/OptimizationTelemetry.cs) | Thread-safe live gauges for active/sleeping bodies, rovers, wheels, ore merges, TOI states, and subgrids. Includes diagnostic clipboard export. |
| **Defense Statistics** | [`Services/DefenseStatistics.cs`](PhysicsOptimizations/Services/DefenseStatistics.cs) | Cumulative counters: evaluated/blocked/allowed deformations, missile hits, ramming/voxel/subgrid/low-speed/station/debris/cooldown blocks, clang arrests, grids separated, armor occlusions, voxel normals inverted, thruster vaporizations, voxel cutouts prevented, piloted buggy saves. |
| **Module 1: Wheel Optimizer** | [`Modules/WheelOptimizer.cs`](PhysicsOptimizations/Modules/WheelOptimizer.cs) | Symmetrical broadphase collision masking (`subSystemDontCollideWith = 3`), cold-start rover discovery, and parked suspension sleeping. Owns 3 `MyMotorSuspension` detours. |
| **Module 2: Rigid Body Sleep** | [`Modules/RigidBodySleep.cs`](PhysicsOptimizations/Modules/RigidBodySleep.cs) | Stepped evaluator forcing idle dynamic grids into Havok sleep mode (`rigidBody.Deactivate()`) with safety guards. Owns cockpit input and damage wake detours. Its quiet terrain rules and the awake list tally are game-free and unit tested in [`SleepContactRules.cs`](PhysicsOptimizations/Modules/SleepContactRules.cs); [`AwakeList.cs`](PhysicsOptimizations/Modules/AwakeList.cs) walks the awake bodies. |
| **Module 3: Ore Merge** | [`Modules/OreMerge.cs`](PhysicsOptimizations/Modules/OreMerge.cs) | $O(N)$ spatial grid cell bucketing merging nearby matching ore and dropped item stacks with pooled collections. |
| **Module 4: Subgrid Stabilizer** | [`Modules/SubgridStabilizer.cs`](PhysicsOptimizations/Modules/SubgridStabilizer.cs) | Havok micro-velocity synchronization across resting mechanical subgrids, collision masking of tiny utility subgrids, and broadphase ID resets on detach and split. |
| **Module 5: Adaptive Collision** | [`Modules/AdaptiveCollision.cs`](PhysicsOptimizations/Modules/AdaptiveCollision.cs) | Switches slow cruising grids to discrete collision quality while preserving Continuous TOI via a 4-level safety priority chain. |
| **Module 6: Grid Defender** | [`Modules/GridDefender.cs`](PhysicsOptimizations/Modules/GridDefender.cs) | Zero-cost collision defense: 8-stage deformation pipeline, PMW engagement tracking, anti-clang vibration arrest, push-apart queue, and layered armor occlusion. Owns 6 detours. |
| **Module 7: Thruster Clearance** | [`Modules/ThrusterClearance.cs`](PhysicsOptimizations/Modules/ThrusterClearance.cs) | Replaces Keen's volumetric thruster flame shape-casts with tiered 1/5/9-ray nozzle raycasts; own-construct obstructions vaporize in Optimized mode, external grids immune. Owns 1 `MyThrust` detour. |
| **Keen Fixes** | [`Modules/KeenFixes.cs`](PhysicsOptimizations/Modules/KeenFixes.cs) | DePatch's Keen fixes that 1.211 and the other plugins still don't cover: palette guard, mod update check, refinery queue trim. Owns 3 detours. |
| **Trigger Now Limit** | [`Modules/TimerTriggerLimit.cs`](PhysicsOptimizations/Modules/TimerTriggerLimit.cs) | One Trigger Now per timer every 10 ticks. Owns 2 `MyTimerBlock` detours. |
| **Fix Rules** | [`Modules/GameFixRules.cs`](PhysicsOptimizations/Modules/GameFixRules.cs) | Game-free decisions for both, unit tested in [`PhysicsOptimizations.Tests`](PhysicsOptimizations.Tests) (`dotnet test`). |
| **Server Costs** | [`Modules/CostMeter.cs`](PhysicsOptimizations/Modules/CostMeter.cs) | Starts, ends and saves a measurement (System 18). [`CostHooks.cs`](PhysicsOptimizations/Modules/CostHooks.cs) and [`WaterModHooks.cs`](PhysicsOptimizations/Modules/WaterModHooks.cs) hold the on-demand patches, [`CostRun.cs`](PhysicsOptimizations/Modules/CostRun.cs) collects. |
| **Server Costs Rules** | [`Modules/CostReport.cs`](PhysicsOptimizations/Modules/CostReport.cs) | Game-free and unit tested: the report text, the nested stopwatch ([`CostTally.cs`](PhysicsOptimizations/Modules/CostTally.cs)), and reading Water Mod's block checks ([`WaterCheckRules.cs`](PhysicsOptimizations/Modules/WaterCheckRules.cs)). |
| **Server Costs: Physics** | [`Modules/PhysicsHooks.cs`](PhysicsOptimizations/Modules/PhysicsHooks.cs) | The on-demand physics patches and the one-cluster step; [`PhysicsRun.cs`](PhysicsOptimizations/Modules/PhysicsRun.cs) collects and names ships, owners and factions. Game-free and unit tested: the weights, their fit and the sharing ([`PhysicsCostRules.cs`](PhysicsOptimizations/Modules/PhysicsCostRules.cs)) and the report text ([`PhysicsCostReport.cs`](PhysicsOptimizations/Modules/PhysicsCostReport.cs)). |
| **Concealed Craft Hold** | [`Modules/ConcealedHold.cs`](PhysicsOptimizations/Modules/ConcealedHold.cs) | Holds craft that Concealment conceals and gives back their motion on reveal (System 20). Its game-free, unit tested rules and ledger are in [`ConcealedHoldRules.cs`](PhysicsOptimizations/Modules/ConcealedHoldRules.cs). |
| **Water Mod** | [`Modules/WaterTrim.cs`](PhysicsOptimizations/Modules/WaterTrim.cs) | Station block check limit, dry land skip, ship damage check limit and half rate for large ships (System 19). [`WaterFastCheck.cs`](PhysicsOptimizations/Modules/WaterFastCheck.cs) does the block check itself, with the game-free, unit tested sea depth in [`WaterSea.cs`](PhysicsOptimizations/Modules/WaterSea.cs) and [`WaveNoise.cs`](PhysicsOptimizations/Modules/WaveNoise.cs). [`WaterTrimRules.cs`](PhysicsOptimizations/Modules/WaterTrimRules.cs) holds the game-free, unit tested schedules and height rule, [`WaterModCode.cs`](PhysicsOptimizations/Modules/WaterModCode.cs) recognizes the Water Mod version. |
| **Logging Facade** | [`Utils/Log.cs`](PhysicsOptimizations/Utils/Log.cs) | Centralized logging facade with standard `[{tag}] message` formatting. |
| **Patch Conflict Audit** | [`Utils/PatchConflictAudit.cs`](PhysicsOptimizations/Utils/PatchConflictAudit.cs) | One-shot first-tick audit of all 13 targets: checks Torch PatchManager rewrite patterns for foreign detours and raw-Harmony patch ownership. Also warns at registration when a target is so small (16 bytes of IL or less, not virtual) that the runtime copies it into its callers, where a patch never runs. |
| **Grid Utilities** | [`Utils/GridUtils.cs`](PhysicsOptimizations/Utils/GridUtils.cs) | High-performance grid size queries, linear speed calculations, and mechanical/logical grouping checks. |
| **Admin Commands** | [`Commands/PhysicsOptimizerCommands.cs`](PhysicsOptimizations/Commands/PhysicsOptimizerCommands.cs) | In-game and Torch console admin commands under the `!phys` prefix using culture-invariant parsing and plain ASCII. |
| **WPF GUI Control** | [`Views/PhysicsOptimizerControl.xaml`](PhysicsOptimizations/Views/PhysicsOptimizerControl.xaml) | 6-tab WPF interface: **Physics Optimizations** (Wheel Optimizer, Rigid Body Sleep, Ore Merge, Subgrid Stabilizer, Adaptive Collision, and Thruster Clearance sections), **Water Mod**, **Grid Defender**, **Vanilla Trim**, **Live Telemetry**, and **Server Costs**. |

---

## 3. The 6 Self-Contained Feature Modules

All modules are driven off the plugin's shared frame counter, run server-authoritative only, and evaluate on stepped intervals with zero hot-path allocations.

| # | Module | Interval | Purpose |
| :- | :--- | :--- | :--- |
| 1 | `WheelOptimizer` | 30 frames (0.5s) | Rover discovery/tracking, symmetrical wheel broadphase masking, parked suspension sleep. |
| 2 | `RigidBodySleep` | 60 frames (1s) | Forced Havok deactivation of idle unpiloted dynamic grids + gated wake paths. |
| 3 | `OreMerge` | `OreMergeIntervalTicks` (min 30, default 120) | Spatial-hash proximity merge of floating ore/items (server only). |
| 4 | `SubgridStabilizer` | 30 frames (0.5s) | Micro-velocity sync of resting mechanical joints + small utility subgrid masking + detach broadphase refresh. |
| 5 | `AdaptiveCollision` | 30 frames (0.5s) | Dynamic Discrete/Continuous TOI collision quality management. |
| 6 | `GridDefender` | 60Hz + event-driven | Zero-cost collision defense, anti-clang damping, push-apart, layered armor occlusion. |
| 7 | `ThrusterClearance` | Event-driven (static) | Tiered nozzle raycast thruster clearance. |

---

## 4. The 28 Torch PatchManager Patch Targets

Every game method this plugin patches, in registration order. All targets are registered into `PatchConflictAudit` at registration time.

| # | Patched Game Method | Type | Declaring Module | Consumed By |
| :- | :--- | :--- | :--- | :--- |
| 1 | `MyMotorSuspension.CreateConstraint` | Suffix | `WheelOptimizer.cs` | System 1 (Wheel Masking) |
| 2 | `MyMotorSuspension.CubeGrid_OnPhysicsChanged` | Suffix | `WheelOptimizer.cs` | System 1 (Wheel Masking re-apply) |
| 3 | `MyMotorSuspension.Update` | Prefix | `WheelOptimizer.cs` | System 1 (Parked Suspension Sleep) |
| 4 | `MyShipController.MoveAndRotate(Vector3, Vector2, float)` | Suffix | `RigidBodySleep.cs` | System 2 (Instant Pilot Wake) |
| 5 | `MyDamageSystem.RaiseAfterDamageApplied` | Suffix | `RigidBodySleep.cs` | System 2 (Universal Damage Wake) |
| 6 | `MyGridPhysics.PerformDeformation` | Prefix | `GridDefender.cs` | System 7 (Defense Pipeline) |
| 7 | `MyGridPhysics.RigidBody_ContactPointCallbackImpl` | Prefix | `GridDefender.cs` | Systems 7, 8, 12 (Impact Context + Voxel Normal Arbitrator) |
| 8 | `MyExplosion.ApplyExplosionOnVoxel` | Prefix | `GridDefender.cs` | System 13 (Voxel Cutout Suppression) |
| 9 | `MyExplosion.CutOutVoxelMap` | Prefix | `GridDefender.cs` | System 13 (Voxel Cutout Suppression) |
| 10 | `MyDamageSystem.LoadData` (fallback `Init`) | Suffix | `GridDefender.cs` | System 10 (Layered Armor Occlusion handler registration) |
| 11 | `MyThrust.ThrustDamageAsync` (fallback `DamageGrid`) | Prefix | `ThrusterClearance.cs` | System 11 (Thruster Clearance) |
| 12 | `MyMechanicalConnectionBlockBase.Detach(MyCubeGrid, bool)` | Suffix | `SubgridStabilizer.cs` | System 5 (Detach Broadphase Reset) |
| 13 | `MyCubeGrid.CreateSplit` (static) | Suffix | `SubgridStabilizer.cs` | System 5 (Grid Split Broadphase Reset) |
| 14 | `MyEnvironmentSector.EnablePhysics(bool)` | Prefix | `TreePhysicsOptimizer.cs` | Tree & Flora Physics Optimizer |
| 15 | `MySession.TryRegisterSessionComponent` (private) | Prefix | `VanillaTrim.cs` | System 14 (Session Component Trim) |
| 16 | `MyProceduralWorldGenerator.TrackEntity(MyEntity)` | Prefix | `VanillaTrim.cs` | System 14 (Procedural Tracking Trim) |
| 17 | `MyProceduralWorldGenerator.LoadData` + `MySession.GetCheckpoint(string, bool)` | Prefix + Suffix | `VanillaTrim.cs` | System 14 (Encounter Density 0 for the session, world value kept in the save) |
| 18 | `MyLargeTurretTargetingSystem.CheckAndSelectNearTargetsParallel` | Prefix | `VanillaTrimBlocks.cs` | System 14 (WC Vanilla Turret Logic Trim) |
| 19 | `MyLargeConveyorTurretBase.UpdateBeforeSimulation100` (block override) | Prefix | `VanillaTrimBlocks.cs` | System 14 (WC Vanilla Turret Logic Trim) |
| 20 | `MyCubeGrid.OnConvertToDynamic` | Suffix | `PhysicsOptimizerPatches.cs` | Systems 2, 6, 7 (wake and state reset after a station becomes a ship) |
| 21 | `MyCubeGrid.OnConvertedToShipRequest` (private) | Prefix | `PhysicsOptimizerPatches.cs` | Terminal "Convert to Ship" auto-rescue (`EnableTerminalConvertToShipAutoRescue`) |
| 22 | `MyCubeGrid.HasConversionRights(ulong)` (private) | Prefix | `PhysicsOptimizerPatches.cs` | System 15 (Server Grid Conversion) |
| 23 | `MyGridShape.SetMassPropertiesST(MyPhysicsBody)` (private) | Prefix | `RigidBodySleep.cs` | System 2 (no-op mass refresh guard for force-slept grids) |
| 24 | `MyPlayerCollection.OnPlayerColorsChangedRequest` (private static event) | Prefix | `KeenFixes.cs` | System 16 (Palette Guard) |
| 25 | `MyWorkshopItem.IsUpToDate` | Suffix | `KeenFixes.cs` | System 16 (Mod Update Check) |
| 26 | `MyProductionBlock.OnRemoveQueueItemRequest` (private) | Prefix | `KeenFixes.cs` | System 16 (Refinery Queue Trim) |
| 27 | `MyTimerBlock.OnTrigger` (private) | Prefix | `TimerTriggerLimit.cs` | System 17 (Trigger Now Limit) |
| 28 | `MyTimerBlock.Trigger` (private event) | Prefix | `TimerTriggerLimit.cs` | System 17 (Trigger Now Limit, client requests) |

**Hard rules**: never add another target without running the compatibility audit (see Design Notes); never patch `MyEntityComponentUpdater.*` / the per-entity update dispatch family (Concealment's home turf); never strip `GC.Collect` call sites transpiled by `se-performance-improvements`.

---

## 5. Feature Systems Deep-Dive

#### 🏎️ System 1: Wheel & Suspension Physics Optimizer
*File: `Modules/WheelOptimizer.cs` (targets 1-3)*

* **Symmetrical Broadphase Collision Masking**: Vanilla SE sets asymmetrical collision masks (`1, 1` on wheels vs `0, 0` on chassis), forcing Havok to run expensive compound shape tree queries against nearby armor blocks (fenders, wheel skirts) every tick. The optimizer applies `HkGroupFilter.CalcFilterInfo(layer, systemId, 1, 3)` (sub-system bits 0 and 1 ignored) to the wheel body via the `CreateConstraint` and `CubeGrid_OnPhysicsChanged` suffixes, then calls `MyPhysics.RefreshCollisionFilter` on both grids - eliminating redundant checks while preserving wheel-to-ground contact.
* **Cold-Start Rover Discovery**: Scans world entities on module init (`DiscoverExistingRovers`) and via `MyEntities.OnEntityAdd` to immediately index and mask pre-existing and newly spawned rovers (any grid whose `GridSystems.WheelSystem` reports wheels).
* **Parked Rover Suspension Sleep**: Evaluated every 30 frames. When a rover's handbrake is engaged and it remains below `RoverSleepLinearThreshold` / `RoverSleepAngularThreshold` (default 0.3 m/s, 0.05 rad/s) for `RoverSleepDelaySeconds` (default 2.0s), the `MyMotorSuspension.Update` prefix returns `false`, skipping the expensive per-frame suspension math, 60Hz ground raycasts, air-shock checks, and artificial braking impulses. Uses a static `volatile bool HasAnySleepingRovers` flag so active rovers skip dictionary lookups in ~1ns. Wake uses hysteresis: a sleeping rover only wakes after `RoverWakeConsecutiveSamples` consecutive samples above the higher `RoverWakeLinearThreshold` / `RoverWakeAngularThreshold`, so parked suspension jitter cannot flap sleep/wake.
* **Instant Wakeup**: Handbrake release, velocity drift (sliding down a Pertam dune while parked), pilot movement input (System 2), or external damage (System 2) all wake the suspension instantly.

### 💤 System 2: Rigid Body Sleep Manager & Universal Wake Paths
*File: `Modules/RigidBodySleep.cs` (targets 4-5, 23)*

* **Stepped Scan**: Every 60 frames, sweeps all entities for dynamic grids (static grids skipped) without hot-path allocations.
* **Sleep Conditions**: An unpiloted dynamic grid sustaining linear velocity < 0.05 m/s and angular velocity < 0.01 rad/s for `IdleSecondsBeforeSleep` (default 3s) is deactivated with `grid.Physics.RigidBody.Deactivate()`. Grids with a voxel contact in the last 30 sim frames are never force-slept - sleeping bodies emit no contact callbacks, so terrain-grinding grids must stay awake for push-apart to rescue them. With `EnableQuietTerrainSleep` on, only hard contact blocks sleep (see Quiet Terrain Sleep below). Wheel subgrids are never targeted (they share a Havok constraint island with the chassis and sleep/wake with it). A wheel subgrid is the small grid (4 blocks at most) of a wheel block, for this and for every other wheel rule in the plugin; a ship with a piston, or a rotor or hinge part, is no wheel. Handbraked rovers instead use `RoverSleepLinearThreshold` / `RoverSleepAngularThreshold` and only the chassis's own voxel contact (wheel-terrain contact is ignored); releasing the handbrake wakes them. If Havok re-activates a deactivated grid 3 times in a row, the forced-sleep flag is cleared and attempts pause for 60s (`⏸` ticker entry), so telemetry reflects real Havok state.
* **Support Check** (`Modules/SleepSupport.cs`, rule in `SleepSupportRules.cs`): in gravity, a grid that is due to sleep must have terrain or a station touching the box around it or around anything joined to it (0.25 m margin), handbrake or not. Other ships count only if the chain ends on terrain or a station (8 ships at most), so two ships stuck together in the air stay awake. If nothing is found, the idle wait starts over. It runs only when a grid is due to sleep, and for `ForceSleepAllIdleGrids`.
* **Gravity Support Guard** (`IsGridSafelySupportedOrNotInGravity`), checked every second before that:
  * Grids outside significant gravity sleep freely.
  * Grids in gravity must be supported: wheels with handbrake engaged, landing gear / magnetic feet locked (`LandingSystem.IsParked` or gear lock All/Mixed), or be an unpowered wreck at rest on terrain.
  * Grids with thrusters actively fighting gravity (`IsWorking` and `ThrustForceLength > 0.01` or `ThrustOverride > 0`) are never frozen mid-air.
* **Pilot Guard**: Grids with seated pilots never sleep; `ForceSleepAllIdleGrids` (admin command) also skips piloted grids.
* **Instant Wake Paths** (each gated by its owning feature toggle):
  1. **Pilot input**: the `MyShipController.MoveAndRotate` suffix detects any non-zero move/rotation/roll input. It wakes parked rover suspensions (`WheelOptimizer`) and, only when `EnableRigidBodySleep` is true, wakes the grid rigid body (`RigidBodySleep`).
  2. **Damage**: the `MyDamageSystem.RaiseAfterDamageApplied` suffix wakes the owning grid on any damage event with `Amount > 0` - catches vanilla ballistics/missiles, WeaponCore projectiles and energy beams, grinder ticks, explosions, and physical impacts. The handler accepts both `MySlimBlock` and `MyCubeGrid` targets. Rigid-body wake only fires while `EnableRigidBodySleep` is true; suspension wake is controlled by `EnableWheelOptimizer`.
* **Quiet Terrain Sleep** (`EnableQuietTerrainSleep`, off by default; rules in `Modules/SleepContactRules.cs`, GVK-Settings#977): a truly still grid already sleeps, since Havok deactivates it by itself; the switch reaches only grids on terrain that jitter or creep and so never sleep, which the plugin otherwise leaves awake. The terrain contact callback notes only contact that is deep (pressed in at least `QuietContactMaxDepth`, 0.05 m) or moving (separating speed of at least `QuietContactMaxSpeed`, 0.10 m/s). The depth never exceeds push-apart's own: 0.10 m (a grid with its centre in rock) or `PushApartEmbeddedDepth`, whichever is less, so every grid push-apart could free stays awake. A grid stays awake when, within the last second, it or any grid joined to it (rotor, hinge, piston, connector, landing gear) had deep or moving contact, or when, within two seconds, any of them touched the terrain and clanged, push-apart pushed it, or push-apart gave up and is waiting for it. A wheel's own contact is the tyre on the ground and counts only as its vehicle's. Resting contact writes nothing, so the callback costs one comparison per contact point; with the switch or Rigid Body Sleep off it writes nothing new at all. Switched on, the old rule decides for one more second, since no deep or moving contact was noted before; the same happens after the sleep checks pause for over two seconds. `!phys stats` shows how many grids sleep on terrain now and since load, and how many the last check kept awake for deep contact, moving contact, or clanging and pushes.
* **Awake List** (`Modules/AwakeList.cs`, tally in `AwakeTally.cs`): `!phys awake` and every Server Costs report list the bodies in Havok's awake list, by kind (large and small ship grids, stations, wheels, rotor/hinge/piston parts, characters, floating objects, debris, other). The other bodies are named by entity type, and a block's own body (a door leaf, a subpart) by block type and the grid it sits on, each with how Havok treats it: simulated, fixed, keyframed or phantom. Vehicles are listed with their awake wheels and parts, by what keeps them awake (piloted, moving, thrust in gravity, terrain contact and its kind, counting down, sleep paused after rewakes, nothing holding it up, concealed hold), and the largest by name. A station is a kind of its own: the sleep check leaves stations alone, so it has no reason for one. The reason is the one the sleep check recorded once a second, so the list walks the awake bodies once and costs nothing until asked for.
* **Disable behavior**: When `EnableRigidBodySleep` is turned off, all forced-sleep trackers are cleared on the next update so previously sleeping grids cannot be woken by this system.

### ⛏️ System 3: Floating Object & Ore Optimizer
*File: `Modules/OreMerge.cs`*

* **O(N) Spatial Grid Hashing**: Replaces O(N^2) all-pairs distance loops with spatial cell bucketing (cell size = merge radius), scanning only adjacent neighborhood cells with a same-cell dedup offset.
* **Zero-Allocation Pooling**: Pooled list buffers and bucket recycling (`RecycleBuckets`) eliminate GC allocations during proximity sweeps; all buffers cleared in `finally`.
* **Entity Elimination**: Matching `TypeId` + `SubtypeName` pairs within `OreMergeRadiusMeters` (default 3.0m, squared-distance check) merge their amounts into the primary stack (`primary.Amount.Value +=`, `RefreshDisplayName`) and the redundant entity is `Close()`d - reducing debris rigid body counts directly at the Havok source.
* **Server Authority**: Merge passes run only when `Sync.IsServer`.

### 🦾 System 4: Subgrid Constraint Stabilizer & Small Utility Masking
*File: `Modules/SubgridStabilizer.cs`*

* **Joint Rest Detection**: Every 30 frames, monitors all `MyMechanicalConnectionBlockBase` joints (suspensions excluded) with a `TopGrid`. A joint is at rest when the subgrid's relative linear velocity is negligible, relative angular velocity is below `SubgridRestVelocityThreshold` (0.005 rad/s), and the joint is uncommanded (rotor unlocked with ~0 target RPM; piston idle and not extending/retracting).
* **Micro-Velocity Synchronization**: After `SubgridRestFramesThreshold` (default 60 frames worth of 30-tick passes, ~1s) of continuous rest, the joint is marked stabilized and - on every subsequent pass - the subgrid's `AngularVelocity` and `LinearVelocity` are hard-synced to the parent grid whenever they diverge. This kills constraint solver micro-oscillations and Clang vibration feedback loops at the source. Any pilot command or motion immediately de-stabilizes the joint.
* **Small Utility Subgrid Masking** (`MaskSmallUtilitySubgrids`, max `MaskSmallUtilitySubgridMaxBlocks` = 10): Subgrids at or under the block cap get the same symmetrical broadphase mask as wheels (`CalcFilterInfo(layer, systemId, 1, 3)` + filter refresh) so their chassis pairs stop generating contact work. **Hard blacklist**: any subgrid containing user-controllable guns, ship tools, or warheads is never masked - closing the phantom-hull and retracting-weapon exploits (see Graveyard entry 2).

### 🧲 System 5: Detach & Grid-Split Broadphase Reset
*File: `Modules/SubgridStabilizer.cs` (targets 12-13)*

* **The Bug**: In vanilla SE, detaching a rotor head, hinge, or splitting a grid leaves stale Havok collision filter bits. The detached grid often phases invisibly through the parent grid or gets trapped in phantom contact loops.
* **The Fix**: Suffixes on `MyMechanicalConnectionBlockBase.Detach` and `MyCubeGrid.CreateSplit` reset both affected grids: a fresh collision system group is drawn from the Havok world's collision filter, written into `MyGridPhysics.HavokCollisionSystemID` (reflection), and `MyPhysics.RefreshCollisionFilter` fires immediately - making detached subgrids and split-off hull sections 100% physically solid on Tick 0.
* **Gating**: Active while both `EnableSubgridStabilization` and `MaskSmallUtilitySubgrids` are enabled (the reset exists to keep masked subgrids safe).

### 🚀 System 6: Adaptive TOI (Continuous Collision Detection) & Safety Reversions
*File: `Modules/AdaptiveCollision.cs`*

* **Zero-Touch Sleep Guard**: Bodies already asleep (`!rb.IsActive`) skip evaluation entirely.
* **Dynamic Priority Chain** (evaluated every 30 frames, in order):
  1. **PMW Missiles**: Grids currently qualifying as missiles (System 9) always retain Continuous TOI - zero tunneling for torpedoes.
  2. **Grid-Size Discrete Overrides** (off by default): `EnforceDiscreteLargeGrids` / `EnforceDiscreteSmallGrids` unconditionally assign Discrete (`HkCollidableQualityType.Debris`) to grids meeting their minimum block counts (20 / 40). Missiles bypass these overrides.
  3. **Force-Continuous Safety Reversions** (when `EnableSpeedThresholds` is on):
     * Speed at or above `ContinuousCollisionSpeedThreshold` (40 m/s).
     * Altitude below `ContinuousAltitudeThreshold` (50m) from the closest planetary surface point (`MyGamePruningStructure.GetClosestPlanet` + `GetClosestSurfacePointGlobal`).
     * Another dynamic grid within `DynamicGridProximityRevertDistanceMeters` (500m) - protects dogfights and ramming encounters.
     * Small craft of 40 blocks or fewer always stay continuous (torpedo/buggy safety).
  4. **Discrete Demotion**: Non-overridden grids cruising at or below `DiscreteCollisionSpeedThreshold` (15 m/s) are demoted to `Debris` quality, cutting continuous TOI pair generation.
* **Quality Restoration**: Original `HkCollidableQualityType` is cached per grid and restored on demotion reversal, entity removal, admin restore, and plugin dispose - grids never stay stranded in the wrong quality tier.
* **Real-Setting Re-check**: The game sets a body back to Continuous when a grid undocks from a station or a wheel is knocked off. Each pass reads the body's actual setting, so such grids are demoted again.
* **Panel Counts**: Dynamic grids are shown by the setting on their body right now: Discrete, Continuous or asleep.

### 🎯 System 7: Deformation Defense Engine (8-Stage Collision Pipeline)
*File: `Modules/GridDefender.cs` (target 6)*

The `PerformDeformation` prefix routes every grid collision deformation through a single sequential gate. `impactSpeed` is computed from grid speeds and the separating velocity. Stages, in order:

1. **Subgrid / Mechanical Protection** (`ProtectSubgrids`): Collisions between grids in the same mechanical group (pistons, rotors, hinges, connectors) or same logical group are blocked outright, with anti-clang applied.
2. **Floating Debris Protection** (`ProtectAgainstFloatingObjects`): Deformation caused by `MyFloatingObject` (loose ore, dropped items) is blocked.
3. **Speed Classification**: Impact speed computed once, squared-distance math throughout.
4. **PMW Missile Gate**: See System 9.
5. **Safe Docking / Parking Floor** (`MinDrivingVelocity`, default 10 m/s): Any impact below this speed is suppressed as a docking bump or parking fender-bender.
6. **Extreme Velocity Anti-Freeze Ceiling** (`MaxDeformationVelocity`, default 110 m/s): Non-missile impacts *above* this speed are suppressed with impact damping - ultra-high-speed wrecks don't trigger catastrophic Havok depenetration impulses.
7. **Structural Protection Tiers** (each blocks damage + applies impact damping + anti-clang):
   * A. **Static Stations** (`ProtectStaticGrids`): dynamic grids striking static stations.
   * B. **Terrain Crashes** (`ProtectShipsAgainstVoxels`): grid vs voxel impacts.
   * C. **Ship Ramming** (`ProtectShipsAgainstRamming`): grid vs grid impacts.
8. **Deformation Cooldown** (`DeformationCooldownFrames`, default 30): Rate-limits any remaining unprotected continuous deformation per grid (grinding chains, repeated contact pulses).

**Allow path**: `AllowOrScale` scales the separating velocity by `DeformationMultiplier` (0.0-1.0, default 1.0; 0 disables deformation entirely) and records the cooldown frame.

**Global Voxel Fakes**: While `SuppressAllVoxelExplosionDamage` is on, the engine holds `MyFakes.DEFORMATION_EXPLOSIONS = false`, disabling Keen's deformation-carving path globally, and restores the vanilla flag on dispose.

### 🧲 System 8: Active Push-Apart
*File: `Modules/GridDefender.cs`*

* **Contact Frame Tracking**: Consecutive-frame contact counts are tracked per grid (reset when frames skip).
* **Active Push-Apart** (`PushApartThreshold`, default 25 contact frames): Separation is queued (never applied inline on the physics thread path) and drained on the plugin's cache sweep. Two ships stuck in each other go apart the shortest way (below); grid-on-voxel pushes pick an escape direction in two tiers: on **unmodified voxel regions** (per-region RangeChanged tracking reports them pristine) it is a zero-raycast fast path - the cached contact normal is accepted directly, with any gravity-downward normal reversed as pointing into the planet core (same correction rule as the Normal Force Arbitrator), falling back to the gravity up-vector. On **modified voxel regions** (tracked per carve operation via `MyVoxelBase.RangeChanged` into coarse 32m buckets, so a drilled planet only pays raycasts near actual carving; drilled caves/cutouts have real ceilings) every candidate is raycast-confirmed: contact normal, then gravity-up, then 4 world horizontals - so grids wedged against cliff faces escape sideways instead of staircasing skyward. Each push moves the group by `PushApartDistance` (default 0.5m) with a small 0.8 m/s separation velocity and zeroed angular velocity. Escape direction is sanity-checked against the contact-to-grid-center vector (normals pointing into terrain are flipped), direction is locked across repeated failed rescues with distance escalating 1x to 3x up to `PushApartMaxNudgeDistance` (default 2.0m) to dig out submerged wheels, and gravity-up is the unconditional final fallback - a stuck grid always receives an escape direction and is never pushed downward. An escape-attempt cap (`PushApartMaxAttempts`, default 3, 0 = disabled) stands down pushes on grids that stay voxel-embedded after repeated attempts. A grid that is not stationed at give-up stays stood down until it has asked for no push for at least 10 s (it left the terrain or was freed), so a wedged ship is not nudged in endless rounds (GVK-Settings#916). A capped nudge from open air whose end point would put the grid's centre in rock is skipped (it still counts as an attempt). A grid whose centre is already in rock (a mine wall, an asteroid) is still walked out in capped steps, except a step that would leave it under undug rock with no air above, which would earn the lift through the rock. Suspension wheel subgrids are skipped when `ExcludeWheelSubgridsFromPushApart` is enabled to prevent normal driving from being treated as stuck. Mechanically/logically connected subgrids and static grids are excluded. A construct with any static member is never pushed or stationed (GVK-Settings#916): a piston or rotor drill rig on a station touches terrain on purpose, and the construct's biggest grid can be the station itself. Grids docked to a station by connector count too. Terrain contact by a moving part that carries a tool (a grid joined by a piston, rotor or hinge, at either end of the joint, whose branch carries a drill, grinder or welder; the branch is every grid reached through joints without passing the build's biggest grid, so reversed joints and a drill several joints out count; such as a drill arm on a rover or ship) never moves or stations the build carrying it. Tools are known by block type or by a subtype naming a drill, grinder, welder, multitool or salvage beam, so ToolCore tools count. Other moving parts (trailers on hinges, mech legs, rotor wheels) and the build's own body still do; the build's biggest grid is always the body, even when it hangs on an upside-down rotor. Each push is applied to the **entire mechanical group** (wheels are separate physics bodies - moving only the main grid leaves wheels buried), wakes every member's rigid body before applying velocity, and resets the group's contact counters so wheels do not re-clang.
* **Two ships stuck in each other** (*`Modules/ShipPairTracker.cs`, `Modules/PairExitRules.cs`, `Modules/StuckShipWorld.cs`*): the damage hook counts the blocked clangs between each two ships, and the game thread decides once per `PushApartThreshold` frames. Only clangs between those two ships count, at `PushApartClangRateThreshold` a second or more on one of them, for two checks in a row.
  * **Damage off** (GVK-Settings#949): with *Allow Damage* or block destruction off, or in a safe zone that forbids damage, the game reports no clangs, only contacts, at most 10 per body and frame. There the contact hook counts the frames instead: a pair is stuck when the two are at least 0.1 m deep in each other (0.25 m where one is a single block, as wheels are) in at least half of the frames and move against each other at 0.1 m/s or more in at least a quarter, for two checks in a row, or for as many as one touch of a second cannot fill (four at the default 25 frames). Once pushed, a quarter of the frames is enough: ships that bounce back into each other are out of touch part of the time. Ships that rest on, scrape along or push each other touch at about zero depth, a landing or a bump is over sooner, and ships at rest do not move. Drill, grinder and welder arms do not count. Where damage reaches either ship only the clangs decide, so nothing counts twice.
  * **Push distance** (GVK-Settings#972): each ship goes by a share of its own width, `PushApartSizePercent` (default 10%) at the first push, twice that at the second and three times from the third on, at least 0.25 m and at most 20 m a push. The width is the middle one of the length, width and height of the box around all its grids. A 3 m small-grid buggy goes 0.3, 0.6 and 0.9 m, a 20 m rover 2, 4 and 6 m, a 60 m one 6, 12 and 18 m. So two ships up to 100 m wide are apart after three pushes, however deep in each other, if there is room around them. Together they never go further than just clear. If only one of them can move (the other has locked landing gear), it goes at least the fixed distance, `PushApartDistance` times the attempt up to `PushApartMaxNudgeDistance`. At 0% every ship goes the fixed distance.
  * **Pushes**: both ships are pushed away from each other, the shortest way out: along the length or width of either hull, measured with the boxes around all their grids. Up counts only when a single lift of at most the fixed distance clears the upper ship, since gravity takes it back down between smaller ones; then only that ship moves. No push moves blocks into a station, a third ship or rock: the whole way is checked, not only its end, and a ship with something in the way stops short of it. If the two do not have room for the whole push, up to two other ways are tried and the one that leaves the least to clear is taken. A ship with locked landing gear is not pushed, only the other one is. A push that is not made still counts as an attempt. Where the check takes too long, for a very large ship close to a station, only the fixed distance is checked and used, or none at all, which keeps it to a few milliseconds.
  * **Anchoring**: ships still stuck after `PushApartMaxAttempts` pushes both become stations if `ConvertToStaticOnPushApartGiveUp` is on, whoever owns them: one player, two players or factions, nobody, NPCs or a tied ownership. So a player who rams and sticks in another player's ship gets both anchored. The attempts start over after 10 s without hard clanging.
  * **Left alone**: ships docked or locked to each other (landing gear and trading connectors included), to a third ship or to a station. Players aboard make no difference: their ships are pushed and anchored like any other.
  * **Wheels** count as part of their ship, whatever `ExcludeWheelSubgridsFromPushApart` says: that switch is about terrain.
  * **Terrain**: while a ship is stuck in another one, its clangs do not count as terrain clangs, and the terrain rule never anchors it on its own. The same goes for a ship stuck in a station.
  * **Log**: `[PUSH-APART PAIR]` for pushes and pairs left alone, `[PUSH-APART GIVE-UP]` for the end of the attempts.
* **A ship stuck in a station** (GVK-Settings#964; *`Modules/StationExitRules.cs`, `Modules/StationSamples.cs`, `Modules/StationProbe.cs`*): only the ship is pushed, and after the last push only the ship becomes a station (same `ConvertToStaticOnPushApartGiveUp` switch), whoever owns either. The station never moves.
  * **When**: always by the contact rule under *Damage off* above, with damage on too. Clang counts alone never act on a ship at a station, since a rough landing pad clangs as well.
  * **Way out**: the ship's blocks are tested against the station's blocks along the length, width and height of both, and the shortest way that clears them wins, as far as the pushes left can reach (32 m at most). Pushes are as long as for two ships, by the ship's width, but never shorter than the fixed distance, since the station does not move. A push stops 0.1 m past clear. Up counts only when a single lift of at most the fixed distance clears it, down never in gravity. A way through a wall never counts. If no way clears within reach, the ship is not pushed, and the attempt still counts. A ship only leaning in, too shallow for the block test, goes the shortest way that leaves it touching nothing, up included, or else the level way that leaves it touching less, by at most the fixed distance, and never into another part of the station. Every part of the ship and the station gets its share of the search, and one ship is searched for per tick: under 0.5 ms for a 21-block ship, 14 ms for a 1,200-block ship in a station of 3,200 (measured 2026-12-27).
  * **Left alone**: a ship docked or locked to the station, to another ship or to the ground, and a drill, grinder or welder arm working on the station. Everything on a station's pistons, rotors and hinges is part of the station: never pushed, never converted.
* **Why nothing happened**: the console heartbeat lists each active clanger with its entity id and push-apart's last decision about it, or what its last clang came from if there was none, so a clanger that is not acted on always has a reason in the log.
* **Dug ground is not buried ground** (GVK-Settings#916): the planet heightmap ignores digging, so a grid's centre under it is checked against the voxels themselves (this also sees digging done before a restart). Centre in open air under the original surface (a dug pit, trench or tunnel): treated like a grid on the surface (it needs real penetration or clanging to be pushed), pushed along the contact normal instead of the heightmap normal, never lifted to the surface and never turned into a station on give-up. A shallow pit (centre less than 1 m under the original surface) is pushed like the surface but is never stationed either. Centre in rock under undug terrain, with the hull pressed at least 0.1 m into it: really buried, lifted clear of the surface as before (a centre point alone can fall inside a rock hump under a parked arch-shaped ship). Centre in rock with open air above it (a mine wall): freed with capped nudges along the contact normal, never lifted through the rock and never stationed. A grid more than 128m under the surface is never lifted to it. Asteroids have no heightmap, so they count as surface, but a grid with its centre in open air and rock along at least four of the six axis directions (a dug cave or tunnel) is never turned into a station on give-up; it stands down instead.
* **Memory Hygiene**: All frame trackers and missile engagements are evicted via `MyEntities.OnEntityRemove` plus a cold-path sweep every 600 frames.

### 🚀 System 9: PMW Kinetic Manager & Piloted Exemption
*File: `Modules/GridDefender.cs`*

* **PMW Classification** (`IsMissile`): An unpiloted dynamic grid is a Player-Made Missile when its own speed meets `MissileMinVelocity` (default 20 m/s) and its block count falls within the size band for its grid size - small grids 4-150 blocks, large grids 3-50 blocks. In a collision each grid is judged by its own speed, not the closing speed, so a parked unpiloted grid that gets rammed is never the missile.
* **Piloted Exemption** (`ExemptPilotedFromMissileStatus`): A grid with an active pilot (`GridSystems.ControlSystem.IsControlled`) is *never* classified as a PMW. When such a vehicle would otherwise qualify, the save is counted (`PilotedBuggySaves`) - light rover combat and ramming tactics remain completely organic.
* **Missile Engagement Window**: When a qualifying missile strikes a target, an engagement is registered with a 60-frame (~1s) penetration window so follow-up contacts during the same penetration keep dealing damage instead of being re-classified. Both grids are tracked through `OnClose` and `OnGridSplit` (splits inherit the engagement).
* **Split Friendly-Fire Shield**: Multiple contacts between two halves of the *same* missile engagement (after it snaps in half on impact) are suppressed, so the missile doesn't damage itself.
* **Adaptive TOI Guarantee**: PMWs always retain Continuous TOI (System 6), guaranteeing zero tunneling through armor or terrain.

### 🛡️ System 10: Layered Armor Occlusion
*File: `Modules/GridDefender.cs` (target 10)*

* **The Problem**: Vanilla deformation damage spreads chaotically in a spherical radius. When a railgun or collision strikes an exterior armor plate, the deformation bypasses the armor and directly destroys hydrogen tanks, batteries, or gyroscopes behind it.
* **Registration**: A priority-100 `RegisterBeforeDamageHandler` is attached via a suffix on `MyDamageSystem.LoadData` (fallback `Init`), with a direct-registration fallback if the session damage system already exists at patch time.
* **Impact Context**: The contact callback (target 7) records the last global impact position per grid; the handler transforms it into local grid coordinates.
* **$O(1)$ Directional Occlusion**: For `Deformation` damage only, the handler computes the direction from the impact point to the target block's center, rounds it to a single grid-space step, and inspects exactly one neighbor block:
  * **Strict mode** (`ArmorOnlyOcclusion`, default): the neighbor shields only if it is cube armor with no fat block (`FatBlock == null`: light and heavy armor blocks, slopes, corners, round armor, on both grid sizes) and still has at least 50% of its integrity. Collision dents cost integrity (`MyGridPhysics.DeformBones`), so a shot-up or crushed plate stops shielding until it is welded back above half. Armor panels, blast doors and modded armor with its own model are fat blocks and never shield. Dents are not read directly: `MySlimBlock.MaxDeformation` is a cache a dedicated server never refreshes.
  * **Relaxed mode**: any neighbor shields, whatever its health, unless it is a fat block without its own physics (interior lights, decorative blocks; most fat blocks share the grid's physics, so few qualify).
  * A destroyed neighbor never shields. A shielded hit sets `info.Amount = 0f`.
  * No impact context (e.g. deformation from a source that never produced a contact point) passes through untouched.
* **Counter**: Occlusions increment `ArmorHitsOccluded` for telemetry.

### 🔥 System 11: Instant Thruster Clearance & Vaporization
*File: `Modules/ThrusterClearance.cs` (target 11)*

* **The Problem**: Vanilla thruster flame damage uses expensive volumetric Havok shape casts. When players bury thrusters inside hulls, the continuous flame recalculates compound physics shapes every frame, severely lagging the server.
* **The Fix**: The `MyThrust.ThrustDamageAsync` prefix (fallback `DamageGrid`) replaces vanilla's volumetric cast with per-flame-dummy 1D raycasts, tiered by nozzle radius to kill every bunker exploit:
  * **Nozzle radius <= 0.75m** (small thrusters): 1 center ray.
  * **Nozzle radius <= 2.0m**: 5-ray crosshair (center + 4 cardinal rays at 0.7R).
  * **Nozzle radius > 2.0m** (large/Titan bells, 5x5 and 7x7): 9-ray radial fan (center + 4 cardinals at 0.75R + 4 diagonals) eliminating all corner blind spots on square nozzles.
  * **Reach**: rays end where the vanilla flame ends (the capsule in `MyThrust.GetDamageCapsuleLine`), so the reach follows thrust. The game flickers the flame between 60% and 100% of its length: at full thrust a large-grid small hydrogen thruster burns about 3 to 5 m and a large one about 10 to 17 m. Three reaches come from it (`FlameReaches`):
    * **The ship itself** (`Optimized`): the longest flame at full thrust, whatever the thrust is now, so an idle thruster clears the same blocks as one at full thrust. In a solid line behind a vanilla hydrogen thruster that is 3 blocks (large grid, small), 7 (large grid, large), 2 (small grid, small) and 8 (small grid, large). The longest vanilla flame is the large-grid Prototech thruster's, about 24 m.
    * **Attached grids of the same owner or docked** (`Optimized`): the longest flame at the current thrust. Idle, only what touches the nozzle.
    * **Everything that burns, and characters**: the vanilla flame, flicker included. Idle, only what touches the nozzle.
  * **Ray start**: half a cell inside the thruster. Several flame dummies sit up to 0.1m past the block, inside whatever touches the nozzle, and a Havok ray never hits a shape it starts in. Until 2026-12-24 rays started at the dummy and ran `Radius * FlameDamageLengthScale * 2.5`, so large-grid small hydrogen thrusters damaged nothing.
  * World setting `ThrusterDamage` off, or `FlameDamageLengthScale` 0 on a thruster: no damage, as in vanilla.
  * Blocks with no recognized flame dummies, and any internal error, fall back to vanilla behavior (never silently breaks thrust damage).
* **Damage Routing**:
  * **Characters**: 50 Environment burn damage - player safety fully preserved.
  * **Own construct** (the ship itself: the same grid and its rotor, piston and hinge parts; and attached grids: connector-docked ones, and ones held by landing gear or a magnetic plate that the thruster's owner or faction owns): In `Optimized` mode every block within its reach (above), through other blocks, is instantly vaporized on first contact (`DoDamage(1e9f)` - large but finite; `float.MaxValue` overflows Keen's damage pipeline into `Infinity`/`NaN`), terminating the compound shape invalidation loop at the root. In `VanillaLike` mode everything in the flame burns at the vanilla rate. The thruster's own slim block is never damaged (hard `ReferenceEquals` guard).
  * **External grids** (landing pads, carrier decks, enemy hulls): In `Optimized` mode, 100% immune. In `VanillaLike` mode, gradual thermal damage at vanilla rates.
  * **Foreign grids held by landing gear** (another player's or faction's grid locked by gear or a magnetic plate): gradual thermal damage at vanilla rates in both modes, never vaporized.
* **Vanilla rate**: `FlameDamage` times the frames since the thruster's last check (normally 100), as Keen does. Small-grid thrusters cannot burn blocks with a `DeformationRatio` of 0.25 or less.
* **Damage type**: always `Thruster`. `Deformation` would let Layered Armor Occlusion (System 10) cancel it after a crash.
* **Idle Thrusters**: a thruster that is on but not thrusting still runs the flame check, as in vanilla (`MyFakes.INACTIVE_THRUSTER_DMG`, on by default), so a block built behind it later goes too. The check repeats every 100 ticks (about 1.7 s) while the thruster works; the game slows it to once a minute, or pauses it, on grids with no player near. Switched off or out of fuel, a thruster deals no damage.
* **Mode Switching**: `ThrusterDamageMode` is `Optimized` (default) or `VanillaLike`.

### ⛰️ System 12: Voxel Normal Arbitrator
*File: `Modules/GridDefender.cs` (target 7)*

* **The Problem (Voxel-Vice)**: When high-speed rovers compress terrain meshes, Havok frequently calculates inverted contact normals pointing *downward* or *inward* into the planet core. This pulls the vehicle into the ground, trapping it in continuous solver feedback loops that drop sim-speed to 0.20.
* **The Fix**: The `RigidBody_ContactPointCallbackImpl` prefix inspects contact events where either body is a voxel and the grid is in gravity:
  1. Computes the macroscopic terrain surface face normal via cached 5-point heightmap sampling (`SampleMacroTerrainNormal`) and evaluates grid submersion.
  2. Evaluates multi-condition wedging triggers: active contact (`havokDist < 0.05m`) combined with inward terrain force (`surfaceDot < -0.1f`), downward core force (`upDot < -0.2f`), or submerged terrain clamping (`surfaceDot < 0.2f`).
  3. In dug ground only, confirms open air above the contact point by reading the voxel 1 m above it (GVK-Settings#916). Dug ground is a region dug this session (per-region `RangeChanged` tracking) or a contact more than 1 m under the original surface (a tunnel or pit dug in any session). Rock 1 m above such a contact is a cave or tunnel ceiling, and the contact is left alone. The check depends only on the contact point, so a big ship outside with its nose in a tunnel is handled too. Untouched hillsides skip the read and are turned as before, since on a steep slope the point above a contact can be inside the hill. A grid in dug ground is never treated as sunk into terrain.
  4. Redirects Havok's native contact normal outward along the macroscopic terrain face normal without calling `cp.Flip()` (preserving Havok's true signed penetration distance for Push-Apart).
  5. Reflects inward velocity in Havok's active solver buffer with restitution and enforces proportional Baumgarte separation contact bias.
  6. **Wheel Handling**: Wheel subgrids strictly preserve tire friction to maintain steering, traction, and driveability (non-wheel hull friction is zeroed to prevent snagging). A 5cm deadzone allows normal suspension compression while rescuing severe terrain wedges and lifting the base chassis when submerged.
* **Dual Duty**: The same prefix feeds the global impact-position tracker consumed by Layered Armor Occlusion (System 10) and seeds Push-Apart (System 7) with accurate Havok penetration distances and cached macroscopic terrain normals.
* **Counter**: Inversions increment `VoxelNormalsInverted`.

### 🌋 System 13: Explosive Voxel Cutout Suppression
*File: `Modules/GridDefender.cs` (targets 8-9)*

* **Prefixes on `MyExplosion.ApplyExplosionOnVoxel` and `MyExplosion.CutOutVoxelMap`**: When `SuppressAllVoxelExplosionDamage` is enabled, both methods are skipped entirely - warhead and missile detonations deal their normal block damage but carve **zero** craters into terrain meshes, saving the massive CPU cost of voxel deformation while keeping mining drills (which don't route through explosions) fully functional. Each suppressed cutout increments `VoxelCutoutsPrevented`.
* **Global Flag Sync**: The defense engine additionally holds `MyFakes.DEFORMATION_EXPLOSIONS = false` for the lifetime of the config, disabling Keen's deformation-explosion carve path at the source, and restores the vanilla flag on plugin dispose.
* **Replaces DePatch's `StopExplosion`** (GVK-Settings#774 part 1). DePatch forced `MyExplosionInfo.AffectVoxels` to false; on 1.211 `ApplyExplosionOnVoxel` is the only reader of that flag, so skipping the method has the same effect, and no second patch is needed. Leave the world's `EnableVoxelDestruction` on: it also lets blocks break off when a grid hits terrain.

### ✂️ System 14: Vanilla Trim
*File: `Modules/VanillaTrim.cs`*

* **Prefix on `MySession.TryRegisterSessionComponent`**: Skips vanilla (non-mod) session components that can never act on GVK before they are constructed, so their `LoadData`, event hooks and ticks never run. Decided at world load; restart to apply changes. Nothing is written to the save's `SessionComponentDisabled`, so removing the plugin restores vanilla.
* **Allowlist only** (audited against the decompiled server: not `IsRequiredByGame`, no un-null-checked references in game code or installed mods): `MyPlanetaryEncountersGenerator` (hooks every grid add/remove/static change even with planetary encounters off), `MySessionComponentItemTriggeredContracts` and `MySessionComponentGridTriggeredContracts` (react only to Keen-spawner grids with `EnableEconomy` on), `MyContractRiskSessionComponent` (ambush drones for Keen economy Deliver/Grid Hauling contracts only).
* **Never trim**: `MySessionComponentEconomy` (every store block's buy/sell/offer path and faction reputation math) and `MySessionComponentContractSystem` (MES missions use `MyAPIGateway.ContractSystem`).
* **Prefix on `MyProceduralWorldGenerator.TrackEntity`**: With `EnableEconomy` off and `ProceduralDensity`/`EncounterDensity` both 0, no generator module can produce anything, so newly added characters and grids are not tracked. The generator stays loaded because respawn, jump drives and planet init query it. Any of those settings on restores vanilla tracking.
* **Prefix on `MyProceduralWorldGenerator.LoadData`, suffix on `MySession.GetCheckpoint`**: The prefix sets `EncounterDensity` to 0 in memory right before the generator reads it, so the encounter module never loads, and it stays 0 for the session. Keen's `ShouldSerializeEncounterDensity()` only writes the value when it is above 0, while the field default is 0.35, so a configured 0 is dropped on save and reloads as 0.35. The suffix puts the world's own value into the checkpoint each save writes (a copy of the settings; GVK-Settings#916), so the file keeps it: left at 0, a world set lower than 0.35 would reload at 0.35 the moment the trim was off. A joining player's world request (`isClientRequest`) keeps 0: a player's game that sees a value above 0 places encounter asteroids locally that the server never has.
* **Rejected: idle seat trim.** Keen already stops per-frame updates on empty seats: `MyCockpit` only registers `EACH_FRAME` while a pilot is attached (`Init` with a saved pilot, `AttachPilot`, `OnControlAcquired`) and `OnControlReleased` clears it. Cryo chambers inherit this. The steady cockpit cost in block-type profiles comes from piloted seats and the 10/100-tick updates (oxygen, screens, AI pilot) every seat keeps.
* **WC Vanilla Turret Logic Trim** (WeaponCore-only servers; runs only while a loaded mod script defines WeaponCore's `CoreSystems.Session`, checked once per world load, so a server without WeaponCore keeps vanilla turret targeting and ammo pulls with default settings, GVK-Settings#916):
  * Prefix on `MyLargeTurretTargetingSystem.CheckAndSelectNearTargetsParallel`: vanilla keeps running this server target search every 10 ticks under WeaponCore because it is gated by working/target flags/ammo, never `AiEnabled`. Skipped when the owner is a `MyLargeTurretBase`, or a `MyTurretControlBlock` with `AIEnabled == false` (WC's `ControlComponent` forces that on every controller it takes over, and vanilla only uses the result when AI is on). Searchlights share the same class and are never skipped.
  * Prefix on `MyLargeConveyorTurretBase.UpdateBeforeSimulation100`: the only server work is the vanilla conveyor ammo pull, duplicated by WC's own inventory pulls. The prefix runs the block's 100-tick game logic itself (the rest of the base chain is client-only sound) and skips the pull.
  * ToolCore tools are conveyor sorters fired through a piloted seat, so no block trim touches them.
* **Rejected: slowing projector buildability re-checks.** On GVK every welding projection is run by the Multigrid Projector plugin, which prefixes `MyProjectorBase.UpdateAfterSimulation` and replaces the vanilla body (and its 2000 ms cadence) with its own. Under MGP, `MyShipWelder.FindProjectedBlocks` and M&M read MGP's cached block states, so slowing that cadence would delay combat repairs. Patching the vanilla constant would only reach projections MGP does not handle.

### 🔁 System 15: Server Grid Conversion
*File: `Modules/PhysicsOptimizerPatches.cs`*

* **The SE 1.211 change**: `MyCubeGrid.HasConversionRights` (private) now gates both "Convert to Ship" and "Convert to Station" requests, and passes only one of the grid's main owners or a Space Master with creative tools on. In 1.211.017 this also refused requests the server raised itself. By 1.211.019 Keen lets those through (`MyEventContext.Current.IsLocallyInvoked`), so AutoStation, Offline Safe Zones `/convert` and mods that set `IMyCubeGrid.IsStatic` work without this patch. A plugin that calls the handler directly, outside any network event, still carries sender 0 and is refused with no error: CrunchUtils `!convert` to station does this, because Torch runs chat commands on a later game tick.
* **Prefix on `MyCubeGrid.HasConversionRights(ulong)`**: when the sender is `Sync.ServerId`, `Sync.MyId` or 0, returns `true` and skips the vanilla check. Every other sender (a player's Terminal button) runs vanilla unchanged, so players still need ownership. Remote senders cannot be 0 or the server's id. Gated by `EnableServerConversionRights` (live) only: it is a compatibility fix, so the master switch does not turn it off. The other conversion gates (safe zones, voxel contact, `ShouldBeStatic`) are untouched.
* **Not covered**: a plugin that calls a conversion handler directly inside a player's network event carries that player's id and gets the vanilla check.
* **This plugin adds no convert command.** AutoStation, `!convert` (CrunchUtils) and `/convert` (the Offline Safe Zones mod, 1502020913) each need their own plugin or mod loaded; without it nothing happens.
* `!phys status` shows the switch and how many requests it let through since plugin load (on 1.211.019 only direct calls such as `!convert` to station count); with `EnableDebugLogging` on, each one is logged with the grid name and id.

### 🛠 System 16: Keen Fixes (from DePatch)
*File: `Modules/KeenFixes.cs` (targets 24-26)*

DePatch's always-on fixes (GVK-Settings#774 part 6), each checked against the 1.211 server code, Performance Improvements, Multigrid Projector and Torch. Only the ones nothing else covers are ported. Each has its own switch and ignores the master switch.

* **Palette guard** (`EnableColorPaletteGuard`): refuses a palette change request that doesn't carry exactly 14 colours, logs the player, and records a validation failure. Keen clamps the count for a live player, but still stores any count for a player id without one. On 1.211 Keen's `ValidationFailed` only records the failure; it no longer drops the client.
* **Mod update check** (`EnableModUpdateCheckFix`): a mod whose Workshop copy is newer than the installed one counts as out of date, so it downloads at world load. Keen trusts Steam's update flag alone except for legacy items.
* **Refinery queue trim** (`EnableRefineryQueueTrim`): a refinery's partial queue removal runs on the server without the broadcast. Clients only use the refinery queue's emptiness, and every queue rebuild re-sends the whole queue. The removal that empties an entry goes out as "drop the whole entry", because clients were never told of the earlier ones; DePatch skipped both and left emptied entries on clients. Until 2026-12-24 the hook sat on `RemoveFirstQueueItemAnnounce`, which the runtime copies into `MyRefinery.ChangeRequirementsToResults` (10 bytes of IL), so it never ran.
* **Dropped, with what covers them**:
  * Assembler inventory check (`MyAssembler.CheckInventory`) and power availability (`MyResourceSinkComponent.ResourceAvailableByType`): Keen reworked assembler power in 1.211. The power state now compares the input against the block's own required input, and an assembler only asks for operational power when a queued item can be made (`CheckQueueInventory`). DePatch's power check would run a second inventory check on every call, and its sink patch reported the grid's maximum output instead of what is left for every powered block.
  * Thruster rendering (`MyThrust.RenderUpdate`): Keen fixed it. `InvokeRenderUpdate` skips the dedicated server, and `RenderUpdate` reads `Render as MyRenderComponentThrust` and does nothing when that is null, which is what DePatch's prefix checked.

### ⏱ System 17: Trigger Now Limit
*File: `Modules/TimerTriggerLimit.cs` (targets 27-28)*

* A timer accepts one Trigger Now per `TimerTriggerMinIntervalTicks` (default 10, the timer's own countdown step) from any source: buttons, sensors, event controllers, other timers, programmable blocks, mods and the terminal. Extra triggers in the window are **dropped**, not delayed. Countdowns are unaffected: a finished countdown fires from `UpdateAfterSimulation10`, not `Trigger`.
* **Why `OnTrigger`**: every server-side source calls `MyTimerBlock.OnTrigger`, which raises the `Trigger` event. On the server, `MyReplicationLayer.DispatchEvent` sends an event to clients before it runs it locally, so a prefix on `Trigger` alone (DePatch's spot) can't stop the broadcast. The prefix on `OnTrigger` drops the request before the event exists.
* **Client requests**: a Trigger Now clicked in a client's terminal arrives as the `Trigger` event. The `Trigger` prefix limits it and calls `MyEventContext.ValidationFailed()`, which stops the server re-broadcasting it without kicking anyone. The same prefix also limits any local run that skipped `OnTrigger`.
* Because extra triggers are dropped, a loop of timers that Trigger Now each other stops after one round, and a timer that triggers itself fires once.
* Per-timer state lives in a `ConditionalWeakTable`, so closed timers need no cleanup. `!phys status` shows how many triggers were dropped. Switch: `EnableTimerTriggerLimit` (live), ignores the master switch.

### ⏱️ System 18: Server Costs (measuring only)
Shows where a slow server's tick goes, by name. It reads the clock and changes nothing in the game. It runs only when an admin starts it, for 5 to 600 seconds, and works with the master switch off. While it is off, no game method is patched and the plugin does one check per tick.

The report lists, in milliseconds per tick:
* **Session components**: each one with its mod name, Workshop ID and full class name, so two mods that both call theirs `Session` can be told apart.
* **Mod logic on blocks and entities**, by mod and class. This time is part of `MySector`.
* **Each mod's total** from the game's own timers, which also covers event handlers, messages and finished background jobs.
* **Water Mod**, when the world loads it: block checks and their time for stations, large ships and small grids, the costliest grids, and the extra checks that block loss forces.
* **Physics**, below.
* **The rest of the tick**: player sync, plugins, garbage collections, slow ticks, and the counts of grids, blocks and physics clusters.
* **The awake list** at the end of the run (System 2): awake bodies by kind, the other bodies by type, awake vehicles by what keeps them awake, and the 20 largest.

**Physics** (GVK-Settings#989). MyPhysics is usually the biggest line on a busy server. The report splits it four ways:
* **What kind of work**, measured on every normal tick: queued forces and collision filter changes, ray casts, the Havok step (all clusters together on Havok's threads, starting each cluster, finishing each cluster on the game thread), physics actions, moving grids and other bodies after the step, characters and cluster upkeep. Beside it, the CPU time of the game's contact point code on Havok's threads, and Grid Defender's own share of it.
* **Where**: each physics cluster with its time stepped on its own (measured), its share of the normal step (estimated), its finish time, its awake bodies, its costliest ships and a GPS.
* **Which ships**: a ship is its grids joined by rotors, pistons, hinges and wheels. A ship docked by connector or landing gear counts on its own and says what it is docked to. Each ship's line gives its step share, the time to move it after the step and its contact code time, and what drives its cost in plain words ("wheels on terrain 60%, awake bodies 25%").
* **Whose**: the ships' totals by the main grid's owner and by faction. NPC identities, NPC factions and unowned grids get rows of their own.

How the ship numbers come about:
* Havok steps all clusters at once and keeps no time per cluster or per body. One tick in five, the plugin steps one cluster on its own first with the game's own `StepSingleWorld`, times it, and has the joint step pass it over, so every cluster is still stepped once a tick. The cluster timed longest ago goes next. A server that steps its clusters one by one (parallel scheduling off) is timed on every tick.
* A cluster's measured time is shared between its ships by what each makes Havok do in that step: awake bodies, collision shapes, wheel and hull contact points on terrain, contacts with other grids and with characters or items, continuous collision (TOI) contacts, rotors, pistons, hinges and wheels, and contact code time. A ship alone in its cluster gets the cluster's time less the cluster's own upkeep. The weights were measured on test scenes with real Havok. They are scaled to the server's speed, and replaced by weights fitted on the run itself when those miss the measured cluster times by less on clusters they were not fitted on. The report names the weights it used and how far they miss.
* The clusters' times alone add up to more than the normal step, because they run side by side. A cluster's share of the step is its time alone scaled down by that. What no ship causes stays "not put on any ship".
* The timings are saved beside the report as `server-costs-<date>-physics.csv`, one row per ship per timing, to fit the weights again elsewhere.
* The report states what the measuring cost: the extra physics time on the ticks a cluster was stepped alone, spread over all ticks, the clock reads on the game thread, and the contact counting on Havok's threads.
* When physics is the biggest cost, the chat summary adds the three costliest ships.

How to use it:
1. Wait until the server is slow, with players on.
2. Press **Start** on the Server Costs tab, or type `!phys measure 60`.
3. When it is done, press **Copy Report**, or send the text file from `PhysicsOptimizerCosts` in the Torch instance folder.
4. Run the Profiler plugin commands that the report names at its end, one at a time and not during a measurement.

Limits:
* Applying and removing the timers can cause a short hitch. The first 60 ticks are thrown away.
* Only the game thread is timed. Block logic on worker threads is counted in the notes.
* A mod's `elsewhere` time is a lower limit: the game's timers drop up to a microsecond per call.
* When another plugin or a game update blocks one part, the report says so under NOTES and shows the other parts.
* A cluster is stepped alone only when the joint step is the one the plugin knows (two cluster checks, one start and one finish call) and no other plugin has a prefix that could replace it. Otherwise the ship shares come from clusters the game itself steps one by one, if any, and the report says why.
* Step shares are estimates inside a cluster with more than one ship; the column "cluster" says `shared` or `alone`. The weights come from one PC: they set the shares between ships, not the milliseconds on another server.

### 🌊 System 19: Water Mod Checks
Cuts the time Water Mod (Workshop 2200451495) spends on grids that its physics cannot move, and on ships. Water Mod goes through every block of a grid near water several times a second to work out lift, drag, crush damage and which blocks run under water. Nothing happens in a world without Water Mod, or when its code is not the version this plugin was written for (3.25): the **Live Telemetry & Actions** tab and `!phys status` then say so.

* **Station checks** (`EnableWaterStationLimit`, on by default): a station gets its block check every `WaterStationCheckSeconds` (10) instead of four times a second. Each station has its own tick, so they are not all checked at once. In between, Water Mod does its light depth and pressure maths on a station once a second.
  * When blocks are added or lost, or a block must be switched on or off by the water, the station is checked within a second. Water Mod does this on the next tick. The limit keeps a station under fire from being checked on every tick.
  * What a station notices later, by up to 10 seconds: the sea level, tide or waves reaching a block that must stop or start in water, and crush damage. Crush damage comes in bigger, rarer steps at the same rate.
  * A station that becomes a ship gets its check on its next update.
* **Dry land skip** (`EnableWaterDryLandSkip`, off by default): skips Water Mod's update on grids whose lowest point is above the highest wave and tide, weather included. The height is read on every tick, so a grid that drives, falls or jumps to the sea gets its updates back before it can touch a wave. One update in ten still runs, so depth readings for parachutes and displays are up to 10 ticks old.
  * It looks at height, not terrain. To Water Mod the sea is a sphere that also runs under the hills, so a basement below sea level counts as in the water, and stays checked.
* **Ship damage check limit** (`EnableWaterShipDamageLimit`, on by default): Water Mod goes through a ship's blocks every few ticks (large ships: 4 from 500 blocks on, one more per 3,000 blocks; small grids: 1 to 3, and more from 3,000 blocks on). It also does so on the next tick whenever the ship loses or gains a block, so a ship under fire is checked on every tick. With the limit, the next scheduled check covers the loss.
  * A hit changes the ship's lift, drag and trim less than one interval later: at most 3 ticks (0.05 s) up to 3,000 blocks, 6 ticks (0.1 s) at 9,000, 13 ticks (0.22 s) at 30,000. Each check works everything out afresh from the blocks that are left, so a holed ship ends up at the same depth and sinks the same way. The first check of a new grid, such as a piece that breaks off, is never put off.
  * Water Mod deals crush damage per check, so it used to crush a deep ship faster while that ship lost blocks. With the limit it deals the damage at the ship's normal rate.
* **Half rate for large ships** (`EnableWaterHalfRateShips`, off by default): doubles the time between two scheduled checks of large-grid ships of 500 blocks or more: 8 ticks instead of 4 up to 3,000 blocks, 28 instead of 14 at 30,000. Lift and drag follow waves and turns that much later, so sail a ship before you leave it on. Crush damage keeps its rate.
  * Damage is not slowed further: with the limit above on, a hit still gets its check within the ship's own interval; with it off, on the next tick. A ship that has just reached the water is checked as without the switch.
* **Faster block check** (`EnableWaterFastCheck`, off by default): the plugin does the block check in Water Mod's place, with the same results. Water Mod works out the waves at every block; the plugin does so only for blocks near the waterline, since the others are above every wave or below every trough. On a test server one check of a 6,104-block ship afloat fell from 1.31 to 0.42 ms. The gain depends on how many blocks sit near the waterline: test layouts came out 3 to 9 times faster. It works for stations and ships, with any of the switches above, which still decide when a check is due.
  * Same results means lift, centre of buoyancy, drag, tank fill, build progress, sealed rooms, blocks that switch off or on in water, crush damage and damage from hitting the water. Very large sums can differ in the last digit, as Water Mod's own do from one check to the next.
  * It checks itself. It starts only when the methods it stands in for are those of Water Mod 3.25. On the first check in a planet's sea it compares the water depth at 400 points with Water Mod's. Water Mod still does the first check of every grid, and one more every 10 seconds, and the plugin compares its own answer with that. After any difference or error it switches itself off, Water Mod does its own checks again, and `!phys status` and the **Live Telemetry & Actions** tab say why. To try again, turn the switch off and on or reload the world.
  * Water with currents (Water Mod's volumetric water) and grids whose sealed rooms are still being worked out are left to Water Mod. The status line counts those checks.

All switches are live, and Water Mod is back to its own timing within 15 ticks of switching off. `!phys status` has a line for each ship switch and for the faster block check, and the **Live Telemetry & Actions** tab shows their numbers. Server Costs shows how many updates were skipped, how many ship checks were put off, and what the rest cost.

### 🧊 System 20: Concealed Craft Hold
*Files: `Modules/ConcealedHold.cs`, game-free rules in `Modules/ConcealedHoldRules.cs`*

Concealment (TorchAPI) stops the block logic of grids far from players, but Havok keeps moving them: a hovering ship loses its thrusters and falls, a ship in flight coasts on. With `EnableConcealedHold` on (off by default), the plugin holds each concealed craft where it was, in the air, in space, afloat or on the ground.

* **On conceal**: right after Concealment conceals a group, the plugin notes each grid's speed and spin, stops it, turns its gravity off and puts its body to sleep. Every ship grid of the group is held, so rotor heads, pistons, wheels and docked ships stay together. Groups already concealed when the hold starts are held at once, and one Concealment conceals in the tick the hold starts is held as soon as Concealment lists it, a few ticks later.
* **On reveal**: just before Concealment reveals the group, each grid gets its gravity back and the speed and spin it had, in the same tick. A hovering ship picks up where it was; a falling one keeps falling.
* **Groups on a station** are left alone: a group with any station grid in it (joined by connector, landing gear, rotor or piston) is anchored by the station and is not held. A held grid that becomes a station is let go within a second with its gravity back, so it falls again once it is a ship; the rest of its group is let go at rest.
* **Woken craft**: a collision or a physics change can wake a held body. The plugin stops it and puts it back to sleep within a second, so a held craft can be nudged but never drops.
* **Damage**: a hit on a held craft asks Concealment to reveal its group in the same tick, then once a second, up to 10 times. If Concealment does not, the craft stays held; a hit 10 seconds after the last request asks again.
* **Other systems skip held craft**: Rigid Body Sleep, the Subgrid Stabilizer (sync and utility mask), Adaptive Collision, parked rover sleep, Push-Apart and Water Mod's checks leave them alone, and the self-rescue push refuses them.
* **Pushes**: every push the game or a mod puts on a held grid through the game's `AddForce` is dropped, so nothing moves it: not Water Mod's lift and drag, not thrusters. A held ship afloat neither rises nor drifts. On reveal it is back in the water where it was, so Water Mod's lift there is what held it up before.
* **Water Mod**: with Water Mod 3.25, the version this plugin knows, its update is skipped for held grids as well, which saves its block checks and crush damage. Any other version still runs on held craft, but none of its pushes reach them, so craft afloat are held too. `!phys status` and the **Live Telemetry & Actions** tab say which of the two is happening.
* **Letting go**: turning off the switch, `EnablePhysicsOptimizations` or `Enabled`, unloading the plugin, or an error in the hold gives every held craft its gravity and speed back at once, on the game thread. A grid that loses its concealment some other way is let go within a second, and a grid the hold cannot handle is let go on its own.
* **World unload**: craft stay held while the world unloads, so the save the server makes then (`RestartSave`) lists them; the patches come off once the world is closed. A world that keeps running 5 seconds after Torch said it unloads gets its craft back.
* **Save and restart**: every save lists the held grids, with the speed and spin each had and where it was, in the world's own checkpoint (`Sandbox.sbc`, script variable `PhysicsOptimizer.ConcealedHold`), stamped with the save's game time. Only the game's own saves carry it: the world a joining player downloads never does, so players cannot read where concealed craft are. The list is added after every mod's SaveData has run, so the variables mods write there are saved as usual. The grids themselves are saved standing still, and gravity is never saved. When the world loads, the hold starts 10 ticks in and holds those grids again where they are, before they have fallen more than about 15 cm. They are not concealed yet: Concealment waits 30 seconds after a server start. Once it conceals them they are held as usual and get their old speed back on reveal. Until then they are checked 6 times a second, and the whole craft (every grid joined to it) is let go together, with its gravity:
  * with its old speed when a player's conceal-distance sphere touches it (as Concealment judges it), it is hit, Concealment is switched off, or Concealment has not concealed it 30 seconds, one conceal interval and 10 seconds after the load;
  * at rest when it has moved more than half a metre (an admin moved it) or gained or lost blocks, since that speed is no longer its own;
  * as usual when the switch is turned off.

  A craft is held from the save only when every grid joined to it is still a ship with the same blocks within half a metre of where the save had it, Concealment's own rules would conceal it (no working refinery, pirates or keep-alive), the save's game time is that of the loaded world (a list left by an older save, or by a world saved without the plugin, is ignored), and Concealment is installed and on. A switch turned on later in the world holds nothing from the save. A crash without a clean save loads the last completed save, whose list matches its own grids. A world loaded without the plugin ignores the list, and its craft load with normal gravity.
* **Without Concealment** the switch does nothing, and `!phys status` and the **Live Telemetry & Actions** tab say so.

The plugin patches two of Concealment's own methods (`ConcealGroup.Conceal`, suffix; `ConcealGroup.Reveal`, prefix), the game's `MyPhysicsBody.AddForce` and `MyCubeGrid.UpdateGravity` (prefixes), and with Water Mod 3.25 its `WaterPhysicsComponentGrid.UpdateAfter1` (prefix), only while the hold runs. With nothing held each costs one read per call, with craft held one lookup (`AddForce` on grids only). A Harmony patch on `AddForce` by another plugin stops the hold with a status line rather than being switched off, and one on `UpdateGravity` turns off only the hold from the save; they are not among the 28 targets of section 4. `!phys status` and the **Live Telemetry & Actions** tab show how many craft are held, and `!phys stats` has a line for them.

---

## 6. In-Game & Console Admin Commands (`!phys`)

All commands require `Admin` permission level (`MyPromoteLevel.Admin`) and work both in-game and from the Torch console.

| Command | Description |
| :--- | :--- |
| `!phys status` | Prints the full status of every optimization and defense subsystem with current thresholds. |
| `!phys stats` | Prints live physics solver gauges and cumulative optimization/defense counters. |
| `!phys sleepall` | Forces all eligible idle dynamic grids into Havok sleep mode immediately: the sleep check's tests (still, unpiloted, held up, the terrain rules) without the idle wait. The sleep check wakes them again if that changes. |
| `!phys awake` | Lists the bodies in Havok's awake list now: by kind, the other bodies by type, the awake vehicles by what keeps them awake, and the 10 largest (System 2). |
| `!phys wakeall` | Wakes all sleeping dynamic grids and parked rovers immediately. |
| `!phys mergeore` | Executes an immediate proximity merge sweep on all floating ores and items. |
| `!phys toggle <feature>` | Toggles a single feature (see token list below). Saves config automatically. |
| `!phys reload` | Reloads configuration from `PhysicsOptimizer.cfg` on disk. |
| `!phys measure [seconds\|stop\|status\|report]` | Measures where the server's tick goes (System 18), 60 s unless a number is given. The biggest costs come back in chat, the full report as a file. |
| `!phys resetstats` | Resets all live telemetry gauges and defense counters to zero. |
| `!phys trim` | Shows Vanilla Trim settings, the components skipped at the last world load, and entities not tracked by the procedural generator. |

**`!phys toggle` feature tokens** (aliases in parentheses):

| Token | Toggles |
| :--- | :--- |
| `all` | Master plugin toggle (`Enabled`). Off stops every feature except the Keen fixes, Trigger Now limit and server conversion rights, which have their own switches. |
| `wheels` | Wheel & Suspension Optimizer. |
| `mask` | Symmetrical wheel broadphase masking. |
| `parkedsleep` | Parked rover suspension sleep. |
| `sleep` | Aggressive rigid body sleeping. |
| `ore` | Floating object / ore merging. |
| `subgrids` | Subgrid constraint stabilization. |
| `utilitymask` (`subgridmask`) | Small utility subgrid broadphase masking. |
| `toi` | Adaptive TOI collision pruning. |
| `speedthresholds` (`speedtoi`) | Dynamic speed-based quality thresholds. |
| `discretelarge` (`largediscrete`) | Forced discrete collision for qualifying large grids. |
| `discretesmall` (`smalldiscrete`) | Forced discrete collision for qualifying small grids. |
| `defender` (`griddefender`) | Grid Defender (`EnableGridDefender`). Off stops collision damage defense, push-apart, the voxel normal arbitrator and layered armor occlusion. |
| `pmw` | PMW missile damage allowance. |
| `armor` | Layered armor occlusion. |
| `anticlang` | Anti-clang vibration arrest. |
| `pushapart` / `push` | Active Push-Apart master toggle (independent of `anticlang`). |
| `normal` (`voxelarbitrator`) | Voxel Normal Arbitrator. |
| `voxelarbdebug` (`arbdebug`) | Voxel Arbitrator debug GPS markers (orange/cyan contact normals at each inversion). |
| `thruster` | Thruster Clearance Engine. |
| `thrustermode` | Cycles `ThrusterDamageMode` between `Optimized` and `VanillaLike`. |
| `cutout` | Voxel cutout explosion suppression. Off brings crash and explosion craters back at once, no restart. |
| `debug` | Verbose debug logging. Reset to off on every plugin load. |
| `telemetry` (`telem`) | Periodic console telemetry heartbeat. |
| `wheelanticlang` | Exclude suspension wheel subgrids from Anti-Clang damping. |
| `wheelpushapart` | Exclude suspension wheel subgrids from Active Push-Apart. |
| `wheelstabilizer` | Exclude suspension wheel subgrids from Subgrid Stabilizer. |
| `serverconvert` (`serverconversion`) | Server-raised ship/station conversions pass the ownership check (`EnableServerConversionRights`). |
| `palette` | Palette change guard (`EnableColorPaletteGuard`). |
| `modupdate` | Mod update check fix (`EnableModUpdateCheckFix`), applies at the next world load. |
| `refineryqueue` | Refinery queue trim (`EnableRefineryQueueTrim`). |
| `timerlimit` (`triggerlimit`) | Timer Trigger Now limit (`EnableTimerTriggerLimit`). |
| `trees` (`treephysics`) | Tree & flora physics removal (`DisableTreePhysics`); applies to tree sectors as they load. |
| `trim` (`vanillatrim`) | Vanilla Trim master (`EnableVanillaTrim`); the turret trim follows at once, skipped components and encounter density at the next restart. |
| `waterstations` | Water Mod station check limit (`EnableWaterStationLimit`). |
| `waterdryland` | Water Mod dry land skip (`EnableWaterDryLandSkip`). |
| `waterships` | Water Mod ship damage check limit (`EnableWaterShipDamageLimit`). |
| `waterhalfrate` | Water Mod half rate for large ships (`EnableWaterHalfRateShips`). |
| `waterfastcheck` | Water Mod faster block check (`EnableWaterFastCheck`). |
| `concealhold` (`hold`) | Concealed craft hold (`EnableConcealedHold`). Off gives every held craft its gravity and speed back. |
| `quietterrain` (`quietsleep`) | Quiet terrain sleep (`EnableQuietTerrainSleep`). |

---

## 7. Complete Configuration Reference (`PhysicsOptimizer.cfg`)

Configuration persists to `Instance\PhysicsOptimizer.cfg` under the Torch server folder via the Torch `Persistent<T>` serializer. Defaults below match the shipped code exactly. Debug-only diagnostics (`EnableDebugLogging` and both debug GPS marker draws) are additionally forced off on every plugin load, so enabling them at runtime lasts for the current session only. A file that does not read cleanly never falls back to the defaults (GVK-Settings#916): at startup the plugin runs with **every switch off** (the Keen fixes, Trigger Now limit and server conversion rights included). On `!phys reload` it keeps the settings already running. Either way the file is locked until a reload reads it cleanly: `!phys toggle` refuses, the Torch settings screen is greyed out with a warning, and shutdown leaves the file as it is. After a reload the settings screen shows the settings just read, so it can never save older ones over them. Either way the broken file is copied to `PhysicsOptimizer.cfg.broken-<date>-<time>` and the error is logged; fix the file and run `!phys reload`.

### General & Logging
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `Enabled` | `bool` | `true` | Master plugin toggle. Off stops every feature except the Keen fixes, Trigger Now limit and server conversion rights. |
| `EnablePhysicsOptimizations` | `bool` | `true` | Master toggle gating all Tab-1 physics optimization modules (wheels, sleep, ore, subgrids, TOI, thrusters). |
| `EnableDebugLogging` | `bool` | `false` | Enables verbose trace logging in the Torch console. |
| `EnablePeriodicConsoleTelemetry` | `bool` | `true` | Periodically prints a telemetry heartbeat to the server log. |
| `ConsoleTelemetryIntervalSeconds` | `int` | `30` | Interval (seconds) between console telemetry heartbeats. |
| `LogGridDefender` | `bool` | `false` | Logs kinetic collision damping and defender events. |
| `LogThrusterClearance` | `bool` | `false` | Logs thruster clearance raycasts and vaporizations. |
| `LogMissileDefense` | `bool` | `false` | Logs kinetic PMW missile impact events. |
| `LogVoxelNormals` | `bool` | `false` | Logs Voxel Normal Arbitrator inversions. |
| `LogAntiClang` | `bool` | `false` | Logs Anti-Clang velocity damping, vibration and torque arrest, death-spin zeroing, and phasing diagnostics. |
| `EnableVoxelNormalArbitratorDebugDraw` | `bool` | `false` | Spawns a GPS marker pair (orange = pre-invert normal, cyan = post-invert normal) at each contact point where the arbitrator flips a downward normal; auto-expires after 10s. Capped at 10 live markers server-wide, one pair per grid (re-inversions refresh the pair). |

### Module 1: Wheel Optimizer
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableWheelOptimizer` | `bool` | `true` | Master toggle for suspension optimizations and rover tracking. |
| `EnableWheelCollisionFilter` | `bool` | `true` | Enforces symmetrical broadphase masking for wheel wells (`subSystemDontCollideWith = 3`). |
| `SleepParkedRovers` | `bool` | `true` | Pauses 60Hz raycasts and suspension math when rovers are parked. |
| `RoverSleepDelaySeconds` | `float` | `2.0` | Motionless seconds (with handbrake) before parked rover suspensions sleep. |
| `RoverSleepLinearThreshold` | `float` | `0.3` | Linear speed (m/s) a parked rover must stay below to sleep. |
| `RoverSleepAngularThreshold` | `float` | `0.05` | Angular speed (rad/s) a parked rover must stay below to sleep. |
| `RoverWakeLinearThreshold` | `float` | `1.0` | Linear speed (m/s) that wakes a sleeping rover (clamped >= sleep threshold). |
| `RoverWakeAngularThreshold` | `float` | `0.15` | Angular speed (rad/s) that wakes a sleeping rover (clamped >= sleep threshold). |
| `RoverWakeConsecutiveSamples` | `int` | `2` | Consecutive 0.5s samples above wake thresholds required to wake (filters jitter). |

### Module 2: Rigid Body Sleep
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableRigidBodySleep` | `bool` | `true` | Master toggle for idle dynamic grid rigid body deactivation. |
| `SleepLinearVelocityThreshold` | `float` | `0.05` | Linear velocity (m/s) below which a grid is sleep-eligible. |
| `SleepAngularVelocityThreshold` | `float` | `0.01` | Angular velocity (rad/s) below which a grid is sleep-eligible. |
| `IdleSecondsBeforeSleep` | `int` | `3` | Motionless seconds required before deactivating grid physics. |
| `EnableQuietTerrainSleep` | `bool` | `false` | Lets the plugin sleep grids on terrain that jitter or creep and so never sleep by themselves: only deep or moving terrain contact, clanging or a push-apart in progress stops it (System 2). Off: the plugin never sleeps a grid that touched terrain in the last half second. Havok sleeps a truly still grid either way. |
| `QuietContactMaxDepth` | `float` | `0.05` | Terrain penetration (m) that counts as deep (0 to 0.10). Never deeper than push-apart's own depths. |
| `QuietContactMaxSpeed` | `float` | `0.10` | Speed (m/s) into or away from the terrain at a contact that counts as moving (0.01 to 2). |
| `EnableConcealedHold` | `bool` | `false` | Holds every craft Concealment conceals where it was, and gives back its gravity and speed on reveal (System 20). Needs the Concealment plugin. |

### Module 3: Ore Merge
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableOreMerge` | `bool` | `true` | Master toggle for spatial ore and dropped item merging. |
| `AutoMergeNearbyOre` | `bool` | `true` | Automatically merges matching floating items within proximity. |
| `OreMergeRadiusMeters` | `float` | `3.0` | Spatial radius (meters) for clustering floating items. |
| `OreMergeIntervalTicks` | `int` | `120` | Simulation ticks between merge passes (clamped to >= 30; 60 ticks = 1s). |

### Module 4: Subgrid Stabilizer
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableSubgridStabilizer` | `bool` | `true` | Master toggle for the Subgrid Stabilizer module (stabilization + masking). |
| `EnableSubgridStabilization` | `bool` | `true` | Joint rest detection and Havok micro-velocity synchronization. |
| `SubgridRestVelocityThreshold` | `float` | `0.005` | Relative joint angular speed (rad/s) below which a subgrid is considered at rest. |
| `SubgridRestFramesThreshold` | `int` | `60` | Rest frames (~1s) required before a joint is marked stabilized. |
| `MaskSmallUtilitySubgrids` | `bool` | `true` | Masks collision pairs on tiny aesthetic subgrids (<= MaxBlocks, no weapons/tools/warheads). |
| `MaskSmallUtilitySubgridMaxBlocks` | `int` | `10` | Max block count for small utility subgrids eligible for masking. |

### Module 5: Adaptive Collision
> **Priority**: PMW Missiles (always Continuous) > Grid-Size Discrete Overrides > Safety Reversions (speed >= 40 m/s, altitude < 50m, dynamic grid within 500m, small craft <= 40 blocks) > Discrete Demotion (<= 15 m/s).

| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableAdaptiveCollision` | `bool` | `true` | Master toggle for dynamic discrete/continuous collision quality optimization. |
| `EnforceDiscreteLargeGrids` | `bool` | `false` | Unconditionally assigns qualifying Large Grids to Discrete collision. |
| `DiscreteLargeGridMinBlocks` | `int` | `20` | Minimum block count for large grids to qualify for forced discrete. |
| `EnforceDiscreteSmallGrids` | `bool` | `false` | Unconditionally assigns qualifying Small Grids to Discrete collision. |
| `DiscreteSmallGridMinBlocks` | `int` | `40` | Minimum block count for small grids to qualify for forced discrete. |
| `EnableSpeedThresholds` | `bool` | `true` | Toggles dynamic speed-based quality adjustments and safety reversions for non-overridden grids. |
| `DiscreteCollisionSpeedThreshold` | `float` | `15.0` | Demotion ceiling (m/s): un-overridden grids at or below this speed switch to Discrete. |
| `ContinuousCollisionSpeedThreshold` | `float` | `40.0` | Promotion floor (m/s): grids at or above this speed revert to Continuous TOI. |
| `RevertNearOtherDynamicGrids` | `bool` | `true` | Forces Continuous TOI whenever another dynamic grid enters proximity. |
| `DynamicGridProximityRevertDistanceMeters` | `float` | `500.0` | Proximity radius (meters) enforcing Continuous TOI. |
| `EnableAltitudeTOIReversion` | `bool` | `true` | Forces Continuous TOI when flying close to planetary surfaces. |
| `ContinuousAltitudeThreshold` | `float` | `50.0` | Terrain altitude floor (meters) below which Continuous TOI is enforced. |

### Module 6: Grid Defender
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableGridDefender` | `bool` | `true` | Master toggle for the deformation defense engine pipeline, push-apart, the voxel normal arbitrator and layered armor occlusion. |
| `MaxDeformationVelocity` | `float` | `110.0` | Extreme-velocity ceiling (m/s): non-missile impacts **above** this speed are suppressed with damping (anti-freeze). |
| `MinDrivingVelocity` | `float` | `10.0` | Low-speed floor (m/s) below which collisions are suppressed as docking bumps. |
| `ProtectShipsAgainstRamming` | `bool` | `true` | Suppresses grid-on-grid ramming damage. |
| `ProtectShipsAgainstVoxels` | `bool` | `true` | Suppresses vehicle-on-terrain collision damage. |
| `ProtectStaticGrids` | `bool` | `true` | Protects stations from dynamic grid impacts. |
| `ProtectSubgrids` | `bool` | `true` | Suppresses internal collision damage between connected subgrids. |
| `ProtectAgainstFloatingObjects` | `bool` | `true` | Suppresses deformation damage caused by loose ore and floating items. |
| `SuppressAllVoxelExplosionDamage` | `bool` | `true` | Prevents explosive impacts from carving voxel cutouts (also holds `MyFakes.DEFORMATION_EXPLOSIONS = false`; switching it or the master switch off gives the game its own value back at once). |
| `DeformationCooldownFrames` | `int` | `30` | Rate-limiting frame window between deformation events on the same grid. |
| `DeformationMultiplier` | `float` | `1.0` | Global scaling of allowed deformation separating velocity (0.0-1.0; 0 disables deformation). |
| `EnablePushApart` | `bool` | `true` | Nudges grids apart when physics bodies stay in sustained contact. |
| `PushApartThreshold` | `int` | `25` | Consecutive contact frames before push-apart triggers. |
| `PushApartDistance` | `float` | `0.5` | Fixed push distance (meters, 0-5.0) out of terrain; ships stuck in a ship or a station go by `PushApartSizePercent` instead; grid-on-voxel pushes use the first raycast-confirmed clear direction (contact normal, gravity-up, horizontals). Pushes apply to the whole mechanical group and wake sleeping bodies. |
| `PushApartMaxAttempts` | `int` | `3` | Max consecutive pushes out of terrain, or off another ship, before giving up (0 = never give up, max 1000). The terrain budget refunds when the grid loses voxel contact, the ship budget after 10 s without a request. |
| `EnablePushApartDebugDraw` | `bool` | `false` | Spawns a bright GPS marker pair (magenta = voxel push, yellow = grid push) at each applied push origin and end; auto-expires after 10s. Capped at 10 live markers server-wide, one pair per grid (re-pushes refresh the pair). |
| `PushApartMaxNudgeDistance` | `float` | `2.0` | Ceiling for repeated positional nudges within the same ~5-second stuck window. First nudge uses `PushApartDistance`, then 2x, 3x, up to this cap. |
| `PushApartSizePercent` | `float` | `10` | First push of a ship stuck in a ship or a station, in % of its width (0-25); then twice and three times that. 0 = the fixed distance for every ship. |
| `ExcludeWheelSubgridsFromPushApart` | `bool` | `true` | When enabled, wheel-terrain contacts do not count toward Active Push-Apart, preventing rovers from being micro-teleported while driving. |
| `ExcludeWheelSubgridsFromSubgridStabilizer` | `bool` | `true` | When enabled, suspension wheel joints are not stabilized, leaving the suspension solver alone during driving. |
| `PushApartMinImpactSpeed` | `float` | `1.0` | Pushes only trigger from contacts at or above this impact speed in m/s (0 = no gate); keeps resting/docked grids from being nudged. |
| `PushApartEmbeddedDepth` | `float` | `0.20` | Physical penetration depth into voxel mesh (meters) required to treat grid as embedded/wedged; prevents heavy resting vehicles from falsely triggering pushes. |
| `AllowMissileDamage` | `bool` | `true` | Allows qualified kinetic torpedoes to inflict deformation damage. |
| `ExemptPilotedFromMissileStatus` | `bool` | `true` | Actively piloted vehicles (`IsControlled`) are never treated as PMWs. |
| `SmallGridMissileMinBlocks` | `int` | `4` | Minimum blocks to qualify as a small grid PMW. |
| `SmallGridMissileMaxBlocks` | `int` | `150` | Maximum blocks to qualify as a small grid PMW. |
| `LargeGridMissileMinBlocks` | `int` | `3` | Minimum blocks to qualify as a large grid PMW. |
| `LargeGridMissileMaxBlocks` | `int` | `50` | Maximum blocks to qualify as a large grid PMW. |
| `MissileMinVelocity` | `float` | `20.0` | Minimum velocity (m/s) for a PMW to deliver kinetic damage. |
| `EnableLayeredArmorOcclusion` | `bool` | `true` | Enables $O(1)$ directional structural armor shielding against deformation. |
| `ArmorOnlyOcclusion` | `bool` | `true` | Strict mode: ONLY cube armor blocks (no fat block; not armor panels, blast doors or model armor) occlude, and only while at least 50% intact. Off = any neighbor block counts as armor, with no health check, except physics-less fat blocks. |
| `EnableVoxelNormalArbitrator` | `bool` | `true` | Corrects phantom downward contact normals to eliminate Voxel-Vice terrain trapping. |
| `EnableThrusterClearance` | `bool` | `true` | Replaces volumetric Havok shape casts with tiered 1/5/9-ray nozzle raycasts. |
| `ThrusterDamageMode` | `enum` | `Optimized` | `Optimized` (anti-exploit: a working thruster, idle included, vaporizes its own ship's blocks anywhere in its full-thrust flame; landing pads immune) or `VanillaLike` (gradual thermal damage on own construct and external grids). |

### Vanilla Trim
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableVanillaTrim` | `bool` | `true` | Master toggle for all trims below. |
| `TrimPlanetaryEncounters` | `bool` | `true` | Skip loading `MyPlanetaryEncountersGenerator` (restart required). |
| `TrimItemTriggeredContracts` | `bool` | `true` | Skip loading `MySessionComponentItemTriggeredContracts` (restart required). |
| `TrimGridTriggeredContracts` | `bool` | `true` | Skip loading `MySessionComponentGridTriggeredContracts` (restart required). |
| `TrimContractRisk` | `bool` | `true` | Skip loading `MyContractRiskSessionComponent` (restart required). |
| `DisableProceduralEncounters` | `bool` | `true` | Load the procedural generator without its encounter module (`EncounterDensity` read as 0; the world keeps its own value in the save), and stop entity tracking while economy is off and asteroid density is 0 too. Restart required. |
| `TrimWcVanillaTurretLogic` | `bool` | `true` | Skip vanilla target search and conveyor ammo pull on vanilla turret types, and target search on AI-off Custom Turret Controllers. Only while WeaponCore is loaded (checked per world load). Live. |

### Water Mod
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableWaterStationLimit` | `bool` | `true` | Check stations every `WaterStationCheckSeconds` instead of four times a second. Live. |
| `WaterStationCheckSeconds` | `int` | `10` | Seconds between two block checks of a station (1 to 60). Live. |
| `EnableWaterDryLandSkip` | `bool` | `false` | Skip Water Mod's update on grids above the highest wave and tide. Live. |
| `EnableWaterShipDamageLimit` | `bool` | `true` | Leave the check after a lost or added block to the ship's next scheduled one. Live. |
| `EnableWaterHalfRateShips` | `bool` | `false` | Double the time between two scheduled checks of large ships of 500 blocks or more. Live. |
| `EnableWaterFastCheck` | `bool` | `false` | Do Water Mod's block checks in the plugin, with the same results in less time. Live. |

### Server Grid Conversion
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableServerConversionRights` | `bool` | `true` | Ship/station conversion requests raised by the server itself (sender = server id or 0) pass the SE 1.211 ownership check; player requests still need ownership. Live. |

### Keen Fixes & Trigger Now Limit
| Setting | Type | Default | Description |
| :--- | :---: | :---: | :--- |
| `EnableColorPaletteGuard` | `bool` | `true` | Refuse palette change requests without exactly 14 colours. Live. |
| `EnableModUpdateCheckFix` | `bool` | `true` | Treat a mod as out of date when its Workshop copy is newer than the installed one. Applies at world load. |
| `EnableRefineryQueueTrim` | `bool` | `true` | Don't broadcast partial refinery queue removals. Live. |
| `EnableTimerTriggerLimit` | `bool` | `true` | One Trigger Now per timer per window; extras are dropped. Live. |
| `TimerTriggerMinIntervalTicks` | `int` | `10` | The window, in ticks (1-600). |

Players are told about the Trigger Now limit in a written note only, with no in-game message: the "Timer blocks" item on gvk-wiki `wiki/topics/whats-new-in-season-11.md` (player site, What's New in Season 11) and the Steam guide list on GVK-Settings#645.

---

## 8. Torch WPF Server Interface (6-Tab Dashboard)

The Torch server window hosts the plugin's management UI across 6 tabs:

### Tab 1: Physics Optimizations
Every optimizer module shares this consolidated tab: Wheel Optimizer (symmetrical wheel well collision filtering, parked rover suspension sleeping), Rigid Body Sleep (linear/angular velocity thresholds, idle countdown, quiet terrain sleep switch), Concealed Craft Hold (switch), Ore Merge (proximity radius, interval tick rate, floating object density), Subgrid Stabilizer (joint angular velocity threshold, motionless frame window, small utility subgrid collision masking), Adaptive Collision (discrete demotion / continuous promotion speed thresholds, grid-size overrides, terrain altitude floor, dynamic grid proximity bubbles), and Thruster Clearance.

### Tab 2: Water Mod
The Water Mod switches: station checks, dry land skip, ship damage check limit, half rate for large ships, faster block check.

### Tab 3: Grid Defender
Comprehensive defense controls: collision speed floor/ceiling, structural protection checkboxes (ramming, voxels, stations, subgrids, debris), voxel normal force arbitrator, PMW missile sizing and velocity gating, layered armor occlusion, anti-clang vibration arrest, push-apart separation, vehicle self-rescue, server grid conversion, and voxel cutout suppression.

### Tab 4: Vanilla Trim
Master toggle, per-component session trims, the procedural generator trims, the live WC turret logic trim, and the Keen fixes and Trigger Now limit from DePatch.

### Tab 5: Live Telemetry
The status line above the tab states only what the plugin measures, never why a server is slow:

| Line | Colour | When |
|---|---|---|
| `PAUSED` | grey | The world is not being stepped (an empty server with *Pause game when empty*). |
| `RESUMING` | amber | The first moments after a start or a pause, while sim speed is still being counted. |
| `CRITICAL CLANG` | red | A clanging ship, with sim speed under 0.90 or 20 or more clangs a second. |
| `LOW SIM SPEED` | red | Sim speed under 0.80 with no clanging ship. The cause is unknown. |
| `CLANG ADVISORY` | yellow | A clanging ship while sim speed holds up. |
| `SIM SPEED DIP` | yellow | Sim speed under 0.95. The cause is unknown. |
| `HIGH CONTACT LOAD` | yellow | More than 50,000 physics contacts a second. The limit is built in, not a setting. |
| `OPTIMAL` | green | None of the above. |

The contact rate is measured by the console telemetry heartbeat, so it updates once per `ConsoleTelemetryIntervalSeconds`.

Below the status banner are five equal tiles, updating at the UI rate (default 500 ms): **Sim speed** (with the lowest of the last 60 seconds), **Clanging ships** (with the worst one), **Awake grids**, **Floating objects**, and **Needs attention**, which counts a broken config file and switched-on features that are not running.

The detail sits in five fold-away sections. The first starts open and the other four start closed. Each shows its state on its header and stays as you left it while values refresh:
- **Trend, incidents and clang culprits**: the sim speed, contact and clang graph (the last 60 readings, 30 seconds at the default rate), the incident ticker and the Wall of Clang.
- **Physics and sleep**: Havok Health & Sleep, Mobility & Subgrids, Rigid Body Sleep (quiet terrain sleep included).
- **Collisions and server rules**: Collision & Armor Defense, Grid Defender Detail, Keen Fixes & Server Rules.
- **Concealment, Water Mod, Vanilla Trim**: one box each.
- **Diagnostic switches**: debug logging, console telemetry heartbeat, push-apart and voxel arbitrator debug output, player chat alerts.

Nothing on the tab moves as values change: every label, value and header is one line (the full label and any longer explanation are in the tooltip), the banner and tiles have fixed heights, a feature that cannot run says why in a space its box always keeps, and the incident ticker and Wall of Clang have fixed heights. A switched-off feature reads `[Disabled]` in its box and `Off` on a tile; one that is on but not running or not yet measured reads `—`.
- **Bottom Action Strip**: Quick solver interventions: **Sleep All Grids**, **Wake All Grids**, **Merge Ore Now**, **Copy Diagnostic Summary**, **🚨 Dampen All Clangers**, and **Reset Counters**.

### Tab 6: Server Costs
Seconds to measure, Start and Stop, the report, a button that copies it, and one that opens the folder with every saved report. The tab stays usable while the config file is broken.

---

## 9. Engineering Graveyard: Deliberately Rejected Concepts

To prevent re-exploring failed ideas in future cycles, this section documents concepts that were evaluated and **deliberately rejected**:

### 🪦 1. Throttling / Batching Havok Compound Shape Rebuilds
* **The Pitch**: Intercept `MyGridPhysics.UpdateShape` / `AddDirtyBlock` during damage, grinding, or welding, and rate-limit compound shape updates to 5 Hz instead of 60 Hz.
* **Why Rejected**:
  1. **Periodic Stutter Spikes**: Dumping 15 frames of accumulated dirty block bounds into a single tick causes 5-8ms frame hitches and severe player rubberbanding.
  2. **PvP Ghost Hitboxes**: Destroyed armor blocks leave phantom Havok collision boxes in mid-air for 200ms, causing railgun shells and missiles to detonate on thin air.
  3. **Redundant**: **Instant Thruster Vaporization** (System 11) already cuts the compound shape recalculation loop at the root by vaporizing obstructing blocks on first contact.

### 🪦 2. Blanket Subgrid Collision Disabling
* **The Pitch**: Turn off all Havok collision pairs between parent chassis and mechanical subgrids.
* **Why Rejected**:
  1. **The Phantom Hull Exploit**: Players mount duplicate armor shells on rotors aligned inside the main hull, doubling HP pool with zero added exterior volume.
  2. **The Invulnerable Retracting Weapon Exploit**: Turrets retracted completely inside solid airtight heavy armor shoot through the hull without needing hatches.
* **Approved Solution**: Restrict collision masking strictly to **tiny utility/aesthetic subgrids** (<= 10 blocks) with an absolute blacklist on weapons, tools, and warheads (System 4).

### 🪦 3. 1D Single-Ray Clearance on Large Thrusters
* **The Pitch**: Test thruster flame clearance using a single center ray for all thrusters.
* **Why Rejected**:
  * **The Needle-Hole Bunker Exploit**: Large Grid Large Thrusters have a 7.5m nozzle bell. A single 0-width center ray allows players to armor over 95% of the nozzle face, leaving a tiny 0.5m hole in the center for 100% thrust from an invulnerable armor bunker.
* **Approved Solution**: Tiered raycasting (System 11): 1 center ray for small nozzles (<= 1.5m diameter), a **5-ray crosshair** (center + 4 cardinal rays at 0.7R) for medium nozzles, and a **9-ray radial fan** (cardinals at 0.75R + diagonals) for giant nozzles.

### 🪦 4. Blanket Discrete Collision on Low-Altitude / Ground Grids
* **The Pitch**: Force discrete collision (`Debris`) on all cruising grids regardless of altitude.
* **Why Rejected**:
  1. **Rover Phasing & Clang Launches**: Two 2,000-block rovers ramming at 40 m/s penetrate deep before discrete detection catches them, triggering catastrophic Havok depenetration impulse launches into orbit.
  2. **Impulse Calculation Corruption**: Deep penetrations corrupt contact point velocities used by kinetic collision dampeners.
* **Approved Solution**: Strict safety gating (System 6): discrete collision only with reversions at 50m altitude and a 500m dynamic grid proximity bubble.

### 🪦 5. Keen's Native "Selective Physics Updates" (`EnableSelectivePhysicsUpdates`)
* **The Pitch**: Enable Keen's native server setting (`<EnableSelectivePhysicsUpdates>true</EnableSelectivePhysicsUpdates>`) to freeze physics in unobserved clusters.
* **Why It Must Remain OFF (The NPC & Torpedo Freeze Trap)**:
  1. **NPC Drone Freezing**: Keen's `MyWorldObserver` stops stepping physics for unobserved clusters. NPC convoys and Gaalsien raiders crossing cluster boundaries freeze mid-air, then rubberband violently or slam into the ground when players approach.
  2. **Frozen Torpedoes (PMWs)**: Long-range cruise missiles freeze stationary in space the moment they cross into an unobserved cluster.
  3. **Disables Native Havok Optimizers**: In `MyPhysics.cs`, Keen hardcoded:
     ```csharp
     if (Game.IsDedicated && MySession.Static.Settings.EnableSelectivePhysicsUpdates) return;
     ```
     Enabling this setting permanently disables Keen's own Havok step optimizers on dedicated servers.
* **Approved Solution**: Keep `EnableSelectivePhysicsUpdates` **FALSE** in dedicated server settings. Rely on **System 2 (Rigid Body Sleep Manager)** to deactivate idle grids individually (`rigidBody.Deactivate()`) with zero-latency wakeups, and far-field Concealment for logic pauses (see Design Notes).

---

## 10. Design Notes

### Compatibility: `se-performance-improvements` (viktor-ferenczi)

Audited against the plugin's full patch surface (all 13 targets, Section 4). Verified **zero method-level overlap** with their targets:

* Their physics layer is transpilers only: `MyPhysics.LoadData` (Havok thread count, .NET Framework only), `MyPhysicsBody.RigidBody` getter, `MyClusterTree.ReorderClusters` - none of these are patched by us.
* Their wheel patch is a client-side `MyWheel.CheckTrail` fix; our suspension patches (`CreateConstraint`, `CubeGrid_OnPhysicsChanged`, `Update`) do not collide.
* Their grid patches hit `MyCubeGrid.MergeGridInternal` / `PasteBlocksServer`; we patch `CreateSplit`. Different methods.
* Their voxel patch is `IMyStorageExtensions.GetMaterialAt` pooling; our explosion/voxel patches hit `MyExplosion.ApplyExplosionOnVoxel` / `CutOutVoxelMap` and `MyGridPhysics` contact callbacks. No interplay.
* Vanilla Trim targets (`MySession.TryRegisterSessionComponent`, `MyProceduralWorldGenerator.TrackEntity`) are outside their `MySession` `GC.Collect` sites (ctor/`Unload`) and outside Concealment's update-dispatch family.

**Hard rule**: never patch the methods listed above. Their patches carry `EnsureCode` original-IL hash verification - if another patcher touches those methods first, their patch fails closed with a logged error at their startup. Also avoid stripping `GC.Collect` call sites they transpile (`MyPlanetTextureMapProvider.*`, `HkBaseSystem.Quit`, `MySession.Unload`/ctor, `MySimpleProfiler.LogPerformanceTestResults`).

**Runtime tripwire**: `PatchConflictAudit` runs once on the first session tick (after all plugins have registered) and checks **both patch engines** for overlap on every method we register:

1. **Torch PatchManager** (our engine - its own MSIL rewriter, *not* Harmony): enumerates the rewrite pattern of each target and warns if any detour comes from an assembly other than ours. This catches other Torch plugins stepping on our targets.
2. **Raw Harmony** (their engine): if a `HarmonyLib` runtime is present in the process (i.e. a raw-Harmony plugin is installed), it reads Harmony patch ownership for our targets and warns on any hit, plus logs a one-line inventory of all loaded Harmony patchers.

**Why both engines matter**: Torch PatchManager and raw Harmony are two *independent* IL rewriting stacks. Both targeting the same method means two rewriters fighting over one JIT'd method - undefined territory, not a clean prefix/postfix stack. The tripwire names the method, the detour, and the owning assembly so the overlap is visible in the boot log immediately - no manual diffing required.

---

### Compatibility: Profiler (TorchAPI / HnZGaming)

Server Costs patches these only during a run and takes them off at its end; they are not among the 28 targets of section 4: `MySession.Update`, `MySession.UpdateComponents`, the seven `IMyGameLogicComponent` updates of `MyGameLogicComponent`, `MySimpleProfiler.Commit`, Water Mod's `WaterPhysicsComponentGrid.UpdateAfter1`, and for physics `MyPhysics.Simulate`, `ProcessCollisionFilterRefreshes`, `ExecuteParallelRayCasts`, `StepWorlds`, `StepWorldsParallel` (a transpiler that puts a clock on its calls, plus a prefix and a suffix), `StepSingleWorld`, `UpdateActiveRigidBodies`, `UpdateCharacters`, `EnsureClusterSpace`, `MyGridPhysics.RigidBody_ContactPointCallback` and `MyPhysicsBody.OnMotionDynamic`.

* Profiler's `!profile physics` post-transpiles `StepWorldsParallel` and looks for the calls by name. While a Server Costs run is on, those calls go through our wrappers, so run the two one at a time, as the report says.

* Profiler patches `MySession.Update` and `UpdateComponents` with post-transpilers only. Our transpiler runs before them and leaves the component calls in place, so both record.
* Profiler wraps every static call whose name matches its patterns (`UpdateBeforeSimulation`, `Simulate`, `RunCallbacks` and the like). Keep those words out of the names in `CostHooks`.
* Never use `PostTranspilers` in an on-demand patch: Torch's `PatchContext.RemoveAll` does not remove them.
* Each part has its own patch context, and a method that carries a raw Harmony patch is skipped, since Torch would rewrite it from the original code.
* Never give a patch that is added on demand a higher `[PatchPriority]` than one that may already be on the same method: Torch's sort (`MethodRewritePattern.MergeSort`) then throws and the commit fails. `WaterTrim`'s prefix calls the report's timer itself for that reason.

`WaterTrim` patches the same `WaterPhysicsComponentGrid.UpdateAfter1` for as long as one of its switches is on in a world with Water Mod. `WaterFastCheck` adds a suffix to `WaterPhysicsComponentBase.UpdateAfter1` while its switch is on.

### Updating for a new Water Mod version

The **Live Telemetry & Actions** tab shows the new code's fingerprint. Before putting it into `WaterModCode.KnownFingerprint`, compare the methods listed there with 3.25: when a check runs, what `_nextRecalculate`, `_recalculateFrequency` and `NeedsRecalculateBuoyancy` do, and what adds to the water's height (`WaterComponent.GetClosestSurfacePointFromNormalLocal`).

The faster block check has a second fingerprint, `WaterModCode.KnownFastCheckFingerprint`; its line in the Water Mod group there shows the new one. A change that shows only there stops only the faster check. Before updating it, compare the methods in `WaterModCode.FastCheckMethods` with 3.25 and bring `WaterFastCheck`, `WaterSea` and `WaveNoise` in line. Water Mod has no licence: write what changed from its behavior, never copy its code.

### Compatibility: Concealment (TorchAPI / Bishbash777)

Audited against the plugin's full source (Bishbash777's repo verified byte-identical to upstream `TorchAPI/Concealment` master, including the SE 207 `MyEntityComponentUpdater` fix, PR #35). With the Concealed Craft Hold off (the default), verified **zero patch overlap and zero state-domain overlap**; the hold's own contact points are listed after the interplay list:

* **Engine**: pure Torch PatchManager in its own context, and **no Harmony** (`packages.config` = NLog only; no `0Harmony` reference in the csproj). No two-rewriter scenario exists.
* **Their patch surface**: a single update-skip prefix, `PrefixUpdate(MyEntity __instance)`, registered on the per-entity update dispatch path (`MyEntityComponentUpdater.*` / `MyEntity` update family). Its signature cannot bind to any of our 13 targets, and none of our targets could serve their purpose.
* **Their conceal mechanism is update-registration surgery, not physics surgery**: `Conceal()` invokes `MyEntityComponentUpdater.OnEntityClosing` via reflection, calls `MyEntities.UnregisterForUpdate`, unregisters game-logic updates, sets one `EntityFlags` bit, and disables active projectors; `Reveal()` reverses all of it. They never touch `grid.Physics`, rigid bodies, collision filters, or Havok worlds. Havok keeps stepping concealed grids (gravity, collisions, and damage remain live) - only per-block logic pauses.
* **System interplay**:
  * **Rigid Body Sleep (System 2)**: synergy. They pause far-field block logic; we sleep the leftover Havok bodies. They never read body activity, we never read their state.
  * **Adaptive TOI (System 6)**: they never read `rb.Quality`; our inactive-body guard already skips slept bodies.
  * **Wheel / Subgrid filters** (`HavokCollisionSystemID`, velocity sync): untouched by them.
  * **Ore merge (System 3)**: they never conceal `MyFloatingObject` (grid groups + characters only), so our `Close()` has nothing to race.
  * **`MyEntities.OnEntityAdd/Remove`** (our tracker eviction) never fires on conceal/reveal - concealment only flips update registration, so our trackers stay valid for the grid's full life.
* **Concealed Craft Hold (System 20), when on**: suffixes `ConcealGroup.Conceal(Action<MyEntity>)` and prefixes `ConcealGroup.Reveal(MyEntityComponentUpdater)`, Concealment's own methods, not the update-dispatch family. It reads `ConcealGroup.Grids` and `IsConcealed`, the plugin's `ConcealedGroups`, and the `EntityFlags` bit 4 Concealment sets (the game uses no bit 4); it calls the public `RevealGroup` after a hit. It finds the plugin through Torch's plugin list, falling back to `DynamicConcealmentManager._pluginRef`, and takes `ConcealGroup` from that plugin's own assembly, so an older copy left by a plugin reload is never used. A missing member stops the hold with a status line, never Concealment. Re-check these names when Concealment updates.

**Known composed behaviors (support triage, not bugs)**:

1. *"My base was frozen when I came back"*: if the Sleep Manager deactivated a body while Concealment had the grid hidden, `Reveal()` does not wake Havok bodies (correct Keen/Havok semantics). Wake paths: physical contact, any damage (`GridDamageWakePatch` fires even beyond reveal distance, e.g. SRBM bombardment), cockpit input (`CockpitInputWakePatch`), gear-lock changes. With the Concealed Craft Hold on, a held craft is woken on reveal by design.
2. **Concealed NPC convoys pause far from players** - Concealment's intended far-field design, same category as the `EnableSelectivePhysicsUpdates` graveyard entry above. Keep `EnableSelectivePhysicsUpdates` FALSE; Concealment (far-field logic pause) + our Sleep Manager (near-field body sleep) achieve the CPU win without Keen's broken implementation.

**Hard rules** (keep this audit true):

* Never patch `MyEntityComponentUpdater.*` or the `MyEntity` update-dispatch family (`BeforeUpdate`/`AfterUpdate`/`UpdateBeforeSimulation`/`UpdateAfterSimulation`) - Concealment's home turf, and Keen actively reworks it (SE 207).
* Never patch `MyEntityComponentUpdater.OnEntityClosing` / `AddEntityComponents` and never toggle `MyProjectorBase.Enabled` from patch code - their reflection spine and state.
* `PatchConflictAudit` logs a boot line when the `Concealment` assembly is detected - re-audit if either plugin updates.

---

### Sleep/quality lifecycle on toggle-off and shutdown (v2.0.0 review pass)

Every module that mutates Havok state must undo it when its toggle or the master switch flips off; otherwise the mutation outlives the feature:

* **Rigid Body Sleep**: toggle-off and plugin shutdown `Activate()` every tracked sleeping grid (deactivated bodies stay frozen after the patches revert - Havok state persists, patch state does not).
* **Wheel Optimizer**: toggle-off and shutdown wake all suspension-sleeping rovers; the `MyMotorSuspension.Update` prefix checks only the static sleep flag, so a stale flag means suspension updates keep being skipped with no wake path.
* **Adaptive Collision**: toggle-off restores original collision qualities for any grid currently forced into `Debris`.
* **Rigid Body Sleep** also `Activate()`s in the evaluation's else-branch whenever a tracked grid stops being sleep-eligible (pilot entered, drifting, bumped) - the cockpit/damage wake hooks are gated on the feature toggle and cannot fire while the body stays deactivated.
* Direct damage to a rotor/piston/hinge block now clears SubgridStabilizer state for that joint via the shared damage wake hook, so stabilized velocity-sync cannot fight an active deformation.

### Thruster Clearance damage parity

Parallel ray fans (1/5/9 rays per flame) previously applied full damage per ray to the same target; hits are now deduped per flame pass (characters and blocks), matching vanilla's single shape-cast per flame. Own-construct vaporization uses `1e9f` instead of `float.MaxValue` - `MaxValue` overflows Keen's damage pipeline into `Infinity`/`NaN`.

### WPF UI threading

Sleep All / Wake All / Merge Ore buttons dispatch through `MySandboxGame.Static.Invoke` and report back on the WPF dispatcher. `MyEntities`/Havok calls from the Torch UI thread race the simulation loop; console commands (`!phys ...`) already ran on the game thread.

The clanger banner, Wall of Clang, alert strip and Discord report read a copy of the clanger list that the game thread rebuilds every 30 ticks (`GridDefender.UiTopClangers`); the UI thread never walks grid groups, power distributors or the planet tree. Copy GPS uses the position stored in that copy. Save hands the settings to the modules through `MySandboxGame.Static.Invoke`, since applying them can switch tree physics off at once.

### One clock for stamps and deadlines

Every stored frame stamp and deadline (`!unstuckit` warm-up, Push-Apart stand-down, cache ages, toast cooldowns) uses `MySandboxGame.Static.SimulationFrameCounter`. The plugin's own tick count starts at 0 and pauses while the master switch is off, so it only paces work (every N ticks) and is never compared with a stamp (`SimClockRules`).

---

### Havok contact-point coupling (engine version pinned)

The Voxel Normal Arbitrator, Push-Apart, and Layered Armor Occlusion read raw Havok contact data in `RigidBody_ContactPointCallbackImpl`, including `HkContactPoint.NormalAndDistance.W` (byte 28) because `HavokWrapper.dll`'s `HkContactPoint.Distance` property has a `[FieldOffset(20)]` layout bug that aliases `Normal.Y`. These offsets and the `AccessVelocities`/`UpdateVelocities` solver-buffer contract are pinned to the game build this plugin ships against. Re-verify before promoting to a new SE major/minor release.

`EnableVoxelNormalArbitrator` defaults to `true`; it is the only feature that performs per-voxel-contact work (planet reflection, `GetClosestPlanet`, and one 2x2x2 voxel read above each contact it is about to turn) amortized by the per-frame `_macroTerrainCache`. If profiling shows the contact path dominating sim cost under heavy rover combat, A/B this toggle first, alongside the `Hot:` counters now emitted in the console heartbeat.

## 11. License & Credits

* **Authors**: GVK Modding & Engineering Team
* **Target Server**: [GV: Deserts of Kharak (GVK)](https://steamcommunity.com/sharedfiles/filedetails/?id=2781522559)
* **License**: AGPL-3.0 (see [LICENSE.txt](LICENSE.txt))
* **Third-party code**: the 3D noise in [`WaveNoise.cs`](PhysicsOptimizations/Modules/WaveNoise.cs) is from FastNoiseLite by Jordan Peck and contributors (MIT; notice in the file)
