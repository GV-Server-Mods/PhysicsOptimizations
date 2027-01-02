using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Havok;
using Sandbox;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Torch.Managers.PatchManager;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;
using PhysicsOptimizer.Config;
using PhysicsOptimizer.Services;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Rigid body sleep manager: deactivates Havok rigid bodies on unpiloted, at-rest dynamic grids.
    /// Also owns the cross-feature wake hooks (cockpit input, grid damage) that wake both this
    /// feature and WheelOptimizer suspension sleep.
    /// </summary>
    public class RigidBodySleep : IPhysicsOptimizer
    {
        private const string LogSource = "RigidBodySleep";
        // Havok re-wake backoff: after this many consecutive deactivations that Havok undoes,
        // stop retrying the grid for BackoffSeconds (avoids a deactivate/reactivate loop every second).
        private const int MaxFailedSleepAttempts = 3;
        private const int BackoffSeconds = 60;
        // No-op mass refresh guard: below these deltas a vanilla mass re-apply is skipped on force-slept grids
        private const float NegligibleMassRatio = 0.01f;
        private const float NegligibleComShiftSq = 0.1f * 0.1f;
        private static readonly FieldInfo _gridShapeMassProps = typeof(MyGridShape).GetField("m_massProperties", BindingFlags.Instance | BindingFlags.NonPublic);

        public string Name => "Rigid Body Sleep";
        public bool IsEnabled => _plugin?.Config != null && _plugin.Config.Enabled && _plugin.Config.EnablePhysicsOptimizations && _plugin.Config.EnableRigidBodySleep;

        private PhysicsOptimizerPlugin _plugin;

        public class GridIdleTracker
        {
            public long GridEntityId;
            public WeakReference<MyCubeGrid> GridRef;
            public int IdleSeconds;
            public bool IsForcedSleep;
            public int FailedSleepAttempts;
            public ulong RetryAfterFrame;
            public bool SleptAsParkedRover;
            /// <summary>Slept while touching terrain: only the quiet terrain rule allows that.</summary>
            public bool SleptOnTerrain;
            /// <summary>Slept with its thrusters carrying part of its weight: only the thrust sleep switch allows that.</summary>
            public bool SleptOnThrust;
            /// <summary>What kept it awake at the last check, for the awake list.</summary>
            public AwakeReason Reason = AwakeReason.NotCheckedYet;
            // Debug-only wake probe: logs who re-activated a forced-sleep body
            public ulong SleptAtSimFrame;
            public bool WakeLogged;
            public MyPhysicsComponentBase ProbedPhysics;
            public Action<MyPhysicsComponentBase, bool> WakeProbe;
        }

        private readonly ConcurrentDictionary<long, GridIdleTracker> _trackers = new();
        private readonly List<long> _cleanupBuffer = [];
        private readonly SleepSupport _support = new();
        private bool _wasEnabled;
        private long _quietTerrainSleepsTotal;
        private long _thrustSleepsTotal;
        private readonly List<MyCubeGrid> _thrustGroup = [];

        /// <summary>Quiet terrain sleep counts from the last check (GVK-Settings#977). Read on the game thread.</summary>
        public int AsleepOnTerrain { get; private set; }
        public int KeptAwakeDeep { get; private set; }
        public int KeptAwakeMoving { get; private set; }
        public int KeptAwakeRescue { get; private set; }
        public long QuietTerrainSleepsTotal => _quietTerrainSleepsTotal;
        /// <summary>Craft asleep with their thrusters firing, from the last check (GVK-Settings#990). Game thread.</summary>
        public int AsleepOnThrust { get; private set; }
        public long ThrustSleepsTotal => _thrustSleepsTotal;

        /// <summary>One line for !phys status.</summary>
        public string ThrustSleepText
        {
            get
            {
                var cfg = _plugin?.Config;
                if (cfg == null) return "Not running.";
                if (!IsEnabled) return "Rigid Body Sleep is off.";
                if (!cfg.EnableThrustSleep) return "Off: craft whose thrusters carry part of their weight stay awake.";
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:N0} asleep with thrusters firing now ({1:N0} since load).", AsleepOnThrust, _thrustSleepsTotal);
            }
        }

        /// <summary>One line for !phys stats and the settings tab.</summary>
        public string QuietTerrainText
        {
            get
            {
                var cfg = _plugin?.Config;
                if (cfg == null) return "Not running.";
                if (!IsEnabled) return "Rigid Body Sleep is off.";
                if (!cfg.EnableQuietTerrainSleep) return "Off: the plugin never sleeps a grid touching terrain (Havok still sleeps a truly still one).";
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:N0} asleep on terrain now ({1:N0} since load). Kept awake: {2:N0} pressed deep, {3:N0} grinding or bouncing, {4:N0} clanging or being pushed apart.",
                    AsleepOnTerrain, _quietTerrainSleepsTotal, KeptAwakeDeep, KeptAwakeMoving, KeptAwakeRescue);
            }
        }

        public void Init(PhysicsOptimizerPlugin plugin)
        {
            _plugin = plugin;
            _trackers.Clear();
            Log.Info(LogSource, "Initialized successfully.");
        }

        public void Update(ulong frameCounter)
        {
            // Debug-only wake tracer follows the debug logging toggle at runtime
            SleepWakeTracer.Sync(_plugin?.Config != null && _plugin.Config.EnableDebugLogging);

            bool enabled = IsEnabled && _plugin?.Config != null;
            if (!enabled)
            {
                // Feature disabled: wake every grid we deactivated, or it stays frozen until damage/cockpit input.
                if (_wasEnabled)
                {
                    WakeAllTrackedGrids("Feature disabled");
                    _trackers.Clear();
                    _wasEnabled = false;
                }
                return;
            }

            _wasEnabled = true;

            // Run evaluation every 60 frames (1 second)
            if (frameCounter % 60 != 0)
            {
                return;
            }

            EvaluateGrids(frameCounter);
        }

        private void EvaluateGrids(ulong frameCounter)
        {
            try
            {
                var config = _plugin.Config;
                float linThreshSq = config.SleepLinearVelocityThreshold * config.SleepLinearVelocityThreshold;
                float angThreshSq = config.SleepAngularVelocityThreshold * config.SleepAngularVelocityThreshold;
                float roverLin = Math.Max(0f, config.RoverSleepLinearThreshold);
                float roverAng = Math.Max(0f, config.RoverSleepAngularThreshold);
                float roverLinThreshSq = roverLin * roverLin;
                float roverAngThreshSq = roverAng * roverAng;
                int requiredSeconds = config.IdleSecondsBeforeSleep;

                int activeBodies = 0;
                int sleepingBodies = 0;
                int staticGrids = 0;
                bool quietRule = config.EnableQuietTerrainSleep;
                bool thrustRule = config.EnableThrustSleep;
                int deepBlocks = 0, movingBlocks = 0, rescueBlocks = 0;

                _cleanupBuffer.Clear();

                // Scan all entities currently in scene
                var entities = MyEntities.GetEntities();
                foreach (var entity in entities)
                {
                    if (entity is MyCubeGrid grid)
                    {
                        if (grid.MarkedForClose || grid.IsStatic || grid.Physics?.RigidBody == null)
                            if (grid.MarkedForClose || grid.Closed)
                            {
                                continue;
                            }

                        if (grid.IsStatic)
                        {
                            staticGrids++;
                            continue;
                        }

                        if (grid.Physics?.RigidBody == null)
                        {
                            continue;
                        }

                        var rb = grid.Physics.RigidBody;
                        bool isActive = rb.IsActive;

                        if (isActive)
                        {
                            activeBodies++;
                        }
                        else
                        {
                            sleepingBodies++;
                        }

                        // Wheels share a Havok constraint island with their chassis: deactivating one alone is
                        // undone immediately. They sleep/wake with the chassis, so never target them directly.
                        if (GridDefender.IsWheelSubgrid(grid, out _))
                        {
                            continue;
                        }

                        // Concealed and held where it was: the hold puts it to sleep and wakes it on reveal
                        if (ConcealedHold.IsHeld(grid.EntityId))
                        {
                            continue;
                        }

                        bool isPiloted = IsGridPiloted(grid);
                        float linSq = (float)grid.Physics.LinearVelocity.LengthSquared();
                        float angSq = (float)grid.Physics.AngularVelocity.LengthSquared();

                        if (!_trackers.TryGetValue(grid.EntityId, out var tracker))
                        {
                            tracker = new()
                            {
                                GridEntityId = grid.EntityId,
                                GridRef = new(grid),
                                IdleSeconds = 0,
                                IsForcedSleep = false
                            };
                            _trackers[grid.EntityId] = tracker;
                        }

                        if (tracker.WakeProbe != null && !config.EnableDebugLogging)
                        {
                            DetachWakeProbe(tracker);
                        }

                        if (tracker.IsForcedSleep)
                        {
                            if (isActive)
                            {
                                // Havok re-activated a body we deactivated (constraint island or contact woke it).
                                // Clear the flag so telemetry reflects reality, and back off repeat offenders.
                                tracker.IsForcedSleep = false;
                                tracker.SleptAsParkedRover = false;
                                tracker.IdleSeconds = 0;
                                if (++tracker.FailedSleepAttempts >= MaxFailedSleepAttempts)
                                {
                                    tracker.FailedSleepAttempts = 0;
                                    tracker.RetryAfterFrame = frameCounter + (ulong)(BackoffSeconds * 60);
                                    GridDefender.RecordIncident("⏸", $"Grid '{grid.DisplayName}' (id {grid.EntityId}) keeps waking in Havok; sleep paused {BackoffSeconds}s.");

                                    if (config.EnableDebugLogging)
                                    {
                                        Log.Info(LogSource, $"Grid '{grid.DisplayName}' re-woken by Havok {MaxFailedSleepAttempts}x; pausing sleep attempts for {BackoffSeconds}s.");
                                    }
                                }
                            }
                            else
                            {
                                tracker.FailedSleepAttempts = 0;
                            }
                        }

                        // Parked rovers: suspension jitter exceeds the general thresholds and wheel-terrain contact is
                        // forwarded to the chassis, so gate on rover thresholds and the chassis's own voxel contact only.
                        var wheelSystem = grid.GridSystems?.WheelSystem;
                        bool isParkedRover = wheelSystem != null && wheelSystem.WheelCount > 0 && wheelSystem.HandBrake;
                        bool linOk = linSq <= (isParkedRover ? roverLinThreshSq : linThreshSq);
                        bool angOk = angSq <= (isParkedRover ? roverAngThreshSq : angThreshSq);
                        // A rover slept as parked must wake when its handbrake is released (timer/PB), not stay frozen
                        bool handbrakeReleased = tracker.SleptAsParkedRover && !isParkedRover;
                        // Piloted, then moving, then what holds it up (GVK-Settings#990)
                        SleepFacts facts = ReadFacts(grid, isPiloted, !linOk || !angOk, isParkedRover, thrustRule);
                        AwakeReason blocked = ThrustSleepRules.Verdict(facts, thrustRule);
                        if (blocked == AwakeReason.None && handbrakeReleased) blocked = AwakeReason.HandbrakeReleased;
                        bool onThrust = ThrustSleepRules.SleepsOnThrust(facts, thrustRule);
                        // GridDefender: sleeping bodies emit no contact callbacks - keep stuck grids awake so push-apart can rescue them.
                        // Quiet terrain sleep lets resting contact through; deep or moving contact still blocks (GVK-Settings#977).
                        bool touchingTerrain = false;
                        if (blocked == AwakeReason.None)
                        {
                            touchingTerrain = isParkedRover ? GridDefender.HadRecentOwnVoxelContact(grid.EntityId) : GridDefender.HadRecentVoxelContact(grid.EntityId);
                            blocked = TerrainVerdict(grid, isParkedRover, quietRule);
                            if (SleepContactRules.IsTerrainReason(blocked)) CountTerrainBlock(blocked, ref deepBlocks, ref movingBlocks, ref rescueBlocks);
                        }

                        if (blocked == AwakeReason.None)
                        {
                            tracker.IdleSeconds++;
                            bool readyToSleep = tracker.IdleSeconds >= requiredSeconds && isActive && frameCounter >= tracker.RetryAfterFrame;
                            tracker.Reason = !isActive ? AwakeReason.None
                                : frameCounter < tracker.RetryAfterFrame ? AwakeReason.PausedAfterRewakes
                                : AwakeReason.CountingDown;
                            if (readyToSleep && !_support.IsHeldUp(grid))
                            {
                                // Hanging or falling, not parked: the wait starts over (GVK-Settings#950). With thrusters
                                // firing and nothing under it, it is hovering.
                                tracker.IdleSeconds = 0;
                                tracker.Reason = onThrust ? AwakeReason.ThrustInGravity : AwakeReason.NotHeldUp;
                            }
                            else if (readyToSleep)
                            {
                                // Deactivate Havok rigid body into sleep mode
                                ForceDeactivate(grid);
                                tracker.Reason = AwakeReason.None;
                                tracker.IsForcedSleep = true;
                                tracker.SleptAsParkedRover = isParkedRover;
                                tracker.SleptOnTerrain = touchingTerrain;
                                tracker.SleptOnThrust = onThrust;
                                if (touchingTerrain) _quietTerrainSleepsTotal++;
                                if (onThrust) _thrustSleepsTotal++;
                                tracker.SleptAtSimFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
                                tracker.WakeLogged = false;
                                if (config.EnableDebugLogging)
                                {
                                    AttachWakeProbe(grid, tracker);
                                }
                                _plugin.Telemetry?.IncrementForcedSleepEvents();
                                GridDefender.RecordIncident("💤", $"Grid '{grid.DisplayName}' (id {grid.EntityId}) put to Havok sleep (idle {requiredSeconds}s).");

                                if (config.EnableDebugLogging)
                                {
                                    Log.Info(LogSource, $"Put idle grid '{grid.DisplayName}' ({grid.BlocksCount} blocks) into Havok SLEEP.");
                                }
                            }
                        }
                        else
                        {
                            // Conditions no longer hold (pilot entered, drifting, bumped): reactivate the frozen body.
                            // Cockpit/damage wake hooks cannot fire while the body stays deactivated.
                            bool wasForcedSleep = tracker.IsForcedSleep;
                            // Clear before Activate so the debug wake probe ignores our own wake
                            tracker.IdleSeconds = 0;
                            tracker.IsForcedSleep = false;
                            tracker.SleptAsParkedRover = false;
                            tracker.SleptOnTerrain = false;
                            tracker.SleptOnThrust = false;
                            tracker.Reason = blocked;
                            if (wasForcedSleep)
                            {
                                rb.Activate();
                                GridDefender.RecordIncident("⚡", $"Grid '{grid.DisplayName}' (id {grid.EntityId}) awakened ({SleepContactRules.Describe(blocked)}).");
                            }
                        }
                    }
                }

                // Cold-path cleanup of stale trackers (entity eviction handles immediate removals)
                if (frameCounter % 300 == 0)
                {
                    foreach (var kvp in _trackers)
                    {
                        if (!kvp.Value.GridRef.TryGetTarget(out var g) || g.MarkedForClose || g.Closed || g.IsStatic)
                        {
                            _cleanupBuffer.Add(kvp.Key);
                        }
                    }

                    for (int i = 0; i < _cleanupBuffer.Count; i++)
                    {
                        if (_trackers.TryRemove(_cleanupBuffer[i], out var stale))
                        {
                            DetachWakeProbe(stale);
                        }
                    }
                    _cleanupBuffer.Clear();
                }

                int currentlyForcedSleep = 0, asleepOnTerrain = 0, asleepOnThrust = 0;
                foreach (var kvp in _trackers)
                {
                    if (kvp.Value.IsForcedSleep)
                    {
                        currentlyForcedSleep++;
                        if (kvp.Value.SleptOnTerrain) asleepOnTerrain++;
                        if (kvp.Value.SleptOnThrust) asleepOnThrust++;
                    }
                }
                AsleepOnTerrain = asleepOnTerrain;
                AsleepOnThrust = asleepOnThrust;
                KeptAwakeDeep = deepBlocks;
                KeptAwakeMoving = movingBlocks;
                KeptAwakeRescue = rescueBlocks;

                _plugin?.Telemetry?.UpdateActiveAndSleepingRigidBodies(activeBodies, sleepingBodies);
                _plugin?.Telemetry?.UpdateActiveAndSleepingRigidBodies(activeBodies, sleepingBodies, staticGrids);
                _plugin?.Telemetry?.UpdateGridSleepTelemetry(_trackers.Count, currentlyForcedSleep);
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Error during grid sleep evaluation!");
            }
        }

        /// <summary>The terrain's say on sleep; the old any-contact rule when Grid Defender is not running.</summary>
        private AwakeReason TerrainVerdict(MyCubeGrid grid, bool ownOnly, bool quietRule)
        {
            var defender = _plugin?.GridDefender;
            if (defender != null) return defender.TerrainSleepVerdict(grid, ownOnly, quietRule);
            bool touching = ownOnly ? GridDefender.HadRecentOwnVoxelContact(grid.EntityId) : GridDefender.HadRecentVoxelContact(grid.EntityId);
            return touching ? AwakeReason.TerrainContact : AwakeReason.None;
        }

        /// <summary>Still enough to sleep, by the sleep check's limits. Parked rovers jitter on their suspension and get the rover limits.</summary>
        private static bool IsStill(MyCubeGrid grid, PhysicsOptimizerConfig config, out bool isParkedRover)
        {
            var wheelSystem = grid.GridSystems?.WheelSystem;
            isParkedRover = wheelSystem != null && wheelSystem.WheelCount > 0 && wheelSystem.HandBrake;
            float lin = isParkedRover ? Math.Max(0f, config.RoverSleepLinearThreshold) : config.SleepLinearVelocityThreshold;
            float ang = isParkedRover ? Math.Max(0f, config.RoverSleepAngularThreshold) : config.SleepAngularVelocityThreshold;
            return grid.Physics.LinearVelocity.LengthSquared() <= lin * lin && grid.Physics.AngularVelocity.LengthSquared() <= ang * ang;
        }

        private static void CountTerrainBlock(AwakeReason reason, ref int deep, ref int moving, ref int rescue)
        {
            if (reason == AwakeReason.DeepTerrainContact) deep++;
            else if (reason == AwakeReason.MovingTerrainContact) moving++;
            else if (reason == AwakeReason.Clanging || reason == AwakeReason.BeingPushedApart) rescue++;
        }

        /// <summary>What kept the grid awake at the last check. Game thread.</summary>
        public AwakeReason ReasonFor(MyCubeGrid grid)
        {
            if (!IsEnabled) return AwakeReason.SleepOff;
            if (ConcealedHold.IsHeld(grid.EntityId)) return AwakeReason.ConcealedHold;
            if (GridDefender.IsWheelSubgrid(grid, out _)) return AwakeReason.Wheel;
            return _trackers.TryGetValue(grid.EntityId, out var tracker) ? tracker.Reason : AwakeReason.NotCheckedYet;
        }

        public bool IsGridPiloted(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return false;
            var controlSystem = grid.GridSystems?.ControlSystem;
            if (controlSystem == null) return false;

            if (controlSystem.IsControlled) return true;

            var controller = controlSystem.GetShipController();
            if (controller != null)
            {
                if (controller.Pilot != null) return true;
                if (controller.ControllerInfo?.Controller != null) return true;
                if (controller is MyShipController sc && sc.IsAutopilotControlled) return true;
            }

            return false;
        }

        /// <summary>What the sleep rule needs, read from the game. Thrusters are read only when nothing before them decides.</summary>
        private SleepFacts ReadFacts(MyCubeGrid grid, bool piloted, bool moving, bool parkedRover, bool thrustRule)
        {
            var facts = new SleepFacts { Piloted = piloted, Moving = moving, ParkedRover = parkedRover };
            if (piloted || moving) return facts;
            if (grid?.Physics == null)
            {
                // Nothing to read: count it as carried by its thrusters, which keeps it awake
                facts.InGravity = true;
                facts.LiftShare = float.MaxValue;
                return facts;
            }
            Vector3 gravity = grid.Physics.Gravity;
            facts.InGravity = gravity.LengthSquared() >= 0.1f;
            if (!facts.InGravity || parkedRover) return facts; // SleepSupport checks for ground under it before it sleeps

            var landingSystem = grid.GridSystems?.LandingSystem;
            if (landingSystem != null && (landingSystem.Locked == VRage.MyMultipleEnabledEnum.AllEnabled || landingSystem.Locked == VRage.MyMultipleEnabledEnum.Mixed))
            {
                // Locked gear is sleep-safe only when attached to terrain or a static grid; a gear
                // locked to another dynamic grid (trailer, docked ship, carrier deck) must stay awake.
                facts.GearLocked = true;
                facts.GearOnShip = !IsLockedToImmovable(landingSystem);
                return facts;
            }

            ReadThrust(grid, gravity, ref facts);
            if (thrustRule && !facts.Driven && facts.LiftShare > ThrustSleepRules.IdleLiftShare) facts.Afloat = SleepWater.IsAfloat(grid);
            return facts;
        }

        /// <summary>
        /// Overrides and the share of the weight the thrusters carry, over the grid and the parts joined to it by rotors,
        /// pistons, hinges and wheels. CurrentStrength is what a thruster makes now; ThrustForceLength is its most.
        /// </summary>
        private void ReadThrust(MyCubeGrid grid, Vector3 gravity, ref SleepFacts facts)
        {
            float g = gravity.Length();
            Vector3D up = -gravity / g;
            double upward = 0;
            float mass = 0f;
            _thrustGroup.Clear();
            GridUtils.GetMechanicalGroupMembers(grid, _thrustGroup);
            if (_thrustGroup.Count == 0) _thrustGroup.Add(grid);
            foreach (MyCubeGrid member in _thrustGroup)
            {
                if (member.Physics == null || member.IsStatic) continue;
                mass += member.Physics.Mass;
                MatrixD world = member.WorldMatrix;
                foreach (var thruster in member.GetFatBlocks<MyThrust>())
                {
                    if (!thruster.IsWorking) continue;
                    if (thruster.IsOverridden && thruster.ThrustOverrideOverForceLen >= ThrustSleepRules.DrivenOverride) facts.Driven = true;
                    float strength = thruster.CurrentStrength;
                    if (!(strength > 0f)) continue;
                    Vector3D push = Vector3D.TransformNormal(-(Vector3D)thruster.ThrustForwardVector, world);
                    upward += strength * thruster.ThrustForceLength * Vector3D.Dot(push, up);
                }
            }
            _thrustGroup.Clear();
            facts.LiftShare = ThrustSleepRules.LiftShare((float)upward, mass, g);
        }

        /// <summary>
        /// True when every locked landing gear is attached to terrain or a static grid (sleep-safe),
        /// false when any gear is locked to another dynamic grid.
        /// </summary>
        private static bool IsLockedToImmovable(MyGridLandingSystem landingSystem)
        {
            var attached = landingSystem.GetAttachedEntities();
            if (attached == null || attached.Count == 0) return false;

            foreach (var entity in attached)
            {
                if (entity is MyCubeGrid grid && !grid.IsStatic)
                {
                    return false; // locked to a dynamic grid (trailer/docked ship) - keep awake
                }
                // Attached to a voxel or static grid: immovable and sleep-safe.
            }

            return true;
        }

        /// <summary>The concealed craft hold took the grid over: start afresh after it lets go.</summary>
        public void Forget(long gridEntityId)
        {
            if (_trackers.TryRemove(gridEntityId, out var tracker))
            {
                DetachWakeProbe(tracker);
            }
        }

        public bool IsGridSleeping(long gridEntityId)
        {
            return _trackers.TryGetValue(gridEntityId, out var tracker) && tracker.IsForcedSleep;
        }

        /// <summary>Activates every grid we put to sleep; runs on toggle-off and shutdown so nothing stays frozen.</summary>
        private void WakeAllTrackedGrids(string reason)
        {
            int woke = 0;
            foreach (var kvp in _trackers)
            {
                kvp.Value.IsForcedSleep = false;
                DetachWakeProbe(kvp.Value);
                if (!kvp.Value.GridRef.TryGetTarget(out var grid)) continue;
                var rb = grid.Physics?.RigidBody;
                if (rb != null && !grid.Closed && !grid.MarkedForClose && !rb.IsActive)
                {
                    rb.Activate();
                    woke++;
                }
            }

            if (woke > 0)
            {
                Log.Info(LogSource, $"Woke {woke} tracked grids ({reason}).");
            }
        }

        /// <summary>
        /// Forces the grid's whole simulation island (chassis + wheels/subgrids) asleep. HkEntity.Deactivate()
        /// is only a request (HkRigidBody_RequestDeactivation) that Havok ignores while the island still fails
        /// its own rest test - e.g. suspension jitter on a parked rover - so it rarely sticks on constrained grids.
        /// </summary>
        private static void ForceDeactivate(MyCubeGrid grid)
        {
            var rb = grid.Physics.RigidBody;
            var world = grid.Physics.HavokWorld;
            if (world != null)
            {
                try
                {
                    world.DeactivateSimulationIslandRigidBodies(rb);
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warn(ex, LogSource, $"Island deactivation failed on '{grid.DisplayName}'; falling back to deactivation request.");
                }
            }
            rb.Deactivate();
        }

        /// <summary>
        /// Debug-only: hooks the body's activation event to log what re-activates a forced-sleep grid.
        /// Fires synchronously, so the stack shows a managed caller (block/system/mod) or the Havok step
        /// (contact/island wake). Detached on the update thread only (the event is not thread safe).
        /// </summary>
        private void AttachWakeProbe(MyCubeGrid grid, GridIdleTracker tracker)
        {
            var physics = grid.Physics;
            if (physics == null) return;
            if (tracker.WakeProbe != null)
            {
                if (ReferenceEquals(tracker.ProbedPhysics, physics)) return;
                DetachWakeProbe(tracker); // physics body was rebuilt
            }

            string name = grid.DisplayName;
            tracker.WakeProbe = (body, active) =>
            {
                if (!active || !tracker.IsForcedSleep || tracker.WakeLogged) return;
                tracker.WakeLogged = true;
                ulong now = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
                Log.Info(LogSource, $"Havok WAKE PROBE: forced-sleep grid '{name}' re-activated {now - tracker.SleptAtSimFrame} frames after sleep. Caller:\n{TrimStack(Environment.StackTrace)}");
            };
            tracker.ProbedPhysics = physics;
            physics.OnBodyActiveStateChanged += tracker.WakeProbe;
        }

        private static void DetachWakeProbe(GridIdleTracker tracker)
        {
            if (tracker.WakeProbe == null) return;
            try
            {
                if (tracker.ProbedPhysics != null)
                {
                    tracker.ProbedPhysics.OnBodyActiveStateChanged -= tracker.WakeProbe;
                }
            }
            catch (Exception)
            {
                // Body already torn down
            }
            tracker.WakeProbe = null;
            tracker.ProbedPhysics = null;
        }

        private static string TrimStack(string stack)
        {
            var lines = stack.Split('\n');
            var sb = new System.Text.StringBuilder();
            int kept = 0;
            foreach (var line in lines)
            {
                if (line.Contains("System.Environment") || line.Contains("AttachWakeProbe")) continue;
                sb.Append("    ").AppendLine(line.Trim());
                if (++kept >= 16) break;
            }
            return sb.ToString();
        }

        public void OnEntityAdded(MyEntity entity)
        {
        }

        public void OnEntityRemoved(MyEntity entity)
        {
            if (entity == null) return;
            if (_trackers.TryRemove(entity.EntityId, out var tracker))
            {
                DetachWakeProbe(tracker);
            }
        }

        public void WakeGrid(MyCubeGrid grid, string reason = "External event")
        {
            // Feature disabled: we must not wake grids; WheelOptimizer has its own wake path.
            if (!IsEnabled) return;
            if (grid?.Physics?.RigidBody == null || grid.MarkedForClose || grid.Closed) return;
            // A held craft stays asleep until Concealment reveals it
            if (ConcealedHold.IsHeld(grid.EntityId)) return;

            bool wasForcedSleep = _trackers.TryGetValue(grid.EntityId, out var tracker) && tracker.IsForcedSleep;
            if (tracker != null)
            {
                // Clear before Activate so the debug wake probe ignores our own wake
                tracker.IsForcedSleep = false;
            }

            if (!grid.Physics.RigidBody.IsActive)
            {
                grid.Physics.RigidBody.Activate();
                if (_plugin?.Config != null && _plugin.Config.EnableDebugLogging)
                {
                    Log.Info(LogSource, $"Woke grid '{grid.DisplayName}' (Reason: {reason}).");
                }
            }

            if (wasForcedSleep)
            {
                GridDefender.RecordIncident("⚡", $"Grid '{grid.DisplayName}' (id {grid.EntityId}) awakened ({reason}).");
            }

            if (tracker != null)
            {
                tracker.IdleSeconds = 0;
                tracker.IsForcedSleep = false;
                tracker.SleptAsParkedRover = false;
            }
        }

        public int ForceSleepAllIdleGrids()
        {
            // Feature disabled: do not force-sleep grids; the UI/admin button should be a no-op.
            if (!IsEnabled) return 0;

            int sleptCount = 0;
            try
            {
                var config = _plugin.Config;
                var entities = MyEntities.GetEntities();
                foreach (var entity in entities)
                {
                    if (entity is MyCubeGrid grid && !grid.IsStatic && !grid.MarkedForClose && grid.Physics?.RigidBody != null)
                    {
                        SleepFacts facts = default;
                        // The same tests as the sleep check, without the wait. Moving craft stay awake: quiet contact says
                        // nothing about a rover rolling along or a ship sliding over the ground.
                        if (!IsGridPiloted(grid) && grid.Physics.RigidBody.IsActive
                            && !GridDefender.IsWheelSubgrid(grid, out _) // wheels follow the chassis island
                            && !ConcealedHold.IsHeld(grid.EntityId)
                            && IsStill(grid, config, out bool isParkedRover)
                            && ThrustSleepRules.Verdict(facts = ReadFacts(grid, false, false, isParkedRover, config.EnableThrustSleep), config.EnableThrustSleep) == AwakeReason.None
                            && TerrainVerdict(grid, isParkedRover, config.EnableQuietTerrainSleep) == AwakeReason.None
                            && _support.IsHeldUp(grid))
                        {
                            bool touchingTerrain = isParkedRover ? GridDefender.HadRecentOwnVoxelContact(grid.EntityId) : GridDefender.HadRecentVoxelContact(grid.EntityId);
                            ForceDeactivate(grid);
                            // Tracked like the sleep check's own: the check wakes it if it starts moving, and stats count it
                            var tracker = _trackers.GetOrAdd(grid.EntityId, _ => new() { GridEntityId = grid.EntityId, GridRef = new(grid) });
                            tracker.IsForcedSleep = true;
                            tracker.SleptAsParkedRover = isParkedRover;
                            tracker.SleptOnTerrain = touchingTerrain;
                            tracker.SleptOnThrust = ThrustSleepRules.SleepsOnThrust(facts, config.EnableThrustSleep);
                            if (tracker.SleptOnThrust) _thrustSleepsTotal++;
                            tracker.Reason = AwakeReason.None;
                            tracker.SleptAtSimFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
                            tracker.WakeLogged = false;
                            if (touchingTerrain) _quietTerrainSleepsTotal++;
                            sleptCount++;
                            _plugin.Telemetry?.IncrementForcedSleepEvents();
                        }
                    }
                }
                Log.Info(LogSource, $"Force-slept {sleptCount} idle dynamic grids.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Error in ForceSleepAllIdleGrids!");
            }
            return sleptCount;
        }

        public void Dispose()
        {
            // Bodies stay deactivated after the patches revert, so explicitly wake everything we slept.
            WakeAllTrackedGrids("Plugin shutdown");
            _trackers.Clear();
            _cleanupBuffer.Clear();
            _plugin = null;
        }

        public void UpdateConfig(PhysicsOptimizerConfig config)
        {
        }

        /// <summary>
        /// Registers the cockpit-input and grid-damage wake hooks. These wake BOTH this feature and
        /// WheelOptimizer suspension sleep (cross-feature wake by design - do not remove the
        /// WheelOptimizer.WakeRover calls).
        /// </summary>
        /// <param name="ctx">Torch patch context.</param>
        public static void RegisterPatches(PatchContext ctx)
        {
            try
            {
                var moveMethod = typeof(Sandbox.Game.Entities.MyShipController).GetMethod("MoveAndRotate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, [typeof(VRageMath.Vector3), typeof(VRageMath.Vector2), typeof(float)], null);
                if (moveMethod != null)
                {
                    var postfixMethod = typeof(RigidBodySleep).GetMethod(nameof(MoveAndRotatePostfix), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    ctx.GetPattern(moveMethod).Suffixes.Add(postfixMethod);
                    PatchConflictAudit.RegisterTarget(moveMethod);
                    Log.Info(LogSource, "Registered MyShipController.MoveAndRotate wake hook.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to register MyShipController wake hook!");
            }

            try
            {
                var damageMethod = typeof(MyDamageSystem).GetMethod(
                    "RaiseAfterDamageApplied",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null,
                    [typeof(object), typeof(MyDamageInformation)],
                    null);

                if (damageMethod != null)
                {
                    var postfixMethod = typeof(RigidBodySleep).GetMethod(nameof(RaiseAfterDamageAppliedPostfix), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    ctx.GetPattern(damageMethod).Suffixes.Add(postfixMethod);
                    PatchConflictAudit.RegisterTarget(damageMethod);
                    Log.Info(LogSource, "Registered MyDamageSystem.RaiseAfterDamageApplied wake hook.");
                }
                else
                {
                    Log.Error(LogSource, "Could not find MyDamageSystem.RaiseAfterDamageApplied method!");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to register MyDamageSystem wake hook!");
            }

            try
            {
                var setMassST = typeof(MyGridShape).GetMethod("SetMassPropertiesST", BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(MyPhysicsBody)], null);
                if (setMassST != null && _gridShapeMassProps != null)
                {
                    var prefixMethod = typeof(RigidBodySleep).GetMethod(nameof(SetMassPropertiesSTPrefix), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    ctx.GetPattern(setMassST).Prefixes.Add(prefixMethod);
                    PatchConflictAudit.RegisterTarget(setMassST);
                    Log.Info(LogSource, "Registered MyGridShape.SetMassPropertiesST no-op mass refresh guard.");
                }
                else
                {
                    Log.Warn(LogSource, "Could not find MyGridShape.SetMassPropertiesST / m_massProperties; no-op mass refresh guard disabled.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Failed to register MyGridShape mass refresh guard!");
            }
        }

        /// <summary>
        /// Prefix on MyGridShape.SetMassPropertiesST. Vanilla re-applies grid mass and force-activates the body on
        /// inventory change events even when nothing meaningful changed: the deferred (async) path resets the
        /// "adjusted mass" baseline to 0, so the 5% change threshold always passes. Skips it for grids we force-slept
        /// when mass and centre of mass are effectively unchanged; real cargo changes still apply and wake the grid.
        /// </summary>
        /// <returns>False to skip the no-op mass refresh; true to run vanilla.</returns>
        public static bool SetMassPropertiesSTPrefix(MyGridShape __instance, MyPhysicsBody rb)
        {
            try
            {
                var sleep = PhysicsOptimizerPlugin.Instance?.RigidBodySleep;
                if (sleep == null || !sleep.IsEnabled) return true;
                if (rb?.RigidBody == null) return true; // (SE 1.211 removed body welding, and IsWelded/WeldedRigidBody with it)
                if (rb.Entity is not MyCubeGrid grid || !sleep.IsGridSleeping(grid.EntityId)) return true;

                var rigidBody = rb.RigidBody;
                float currentMass = rigidBody.Mass;
                if (rigidBody.IsActive || currentMass <= 0f) return true;

                var props = (HkMassProperties)_gridShapeMassProps.GetValue(__instance);
                if (Math.Abs(props.Mass - currentMass) / currentMass > NegligibleMassRatio) return true;
                if (Vector3.DistanceSquared(props.CenterOfMass, rigidBody.CenterOfMassLocal) > NegligibleComShiftSq) return true;

                if (PhysicsOptimizerPlugin.Instance.Config?.EnableDebugLogging == true)
                {
                    Log.Info(LogSource, $"Skipped no-op mass refresh on forced-sleep grid '{grid.DisplayName}' (kept asleep).");
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// Postfix after <see cref="Sandbox.Game.Entities.MyShipController.MoveAndRotate(VRageMath.Vector3, VRageMath.Vector2, float)"/>
        /// to wake sleeping suspensions and rigid bodies on pilot input.
        /// </summary>
        public static void MoveAndRotatePostfix(Sandbox.Game.Entities.MyShipController __instance, VRageMath.Vector3 moveIndicator, VRageMath.Vector2 rotationIndicator, float rollIndicator)
        {
            if (__instance == null || __instance.CubeGrid == null || __instance.CubeGrid.MarkedForClose || __instance.CubeGrid.Closed) return;

            // Check if player provided non-zero directional or rotational input
            if (moveIndicator == VRageMath.Vector3.Zero && rotationIndicator == VRageMath.Vector2.Zero && Math.Abs(rollIndicator) <= 0.001f) return;

            var plugin = PhysicsOptimizerPlugin.Instance;
            if (plugin == null || plugin.Config == null || !plugin.Config.Enabled || !plugin.Config.EnablePhysicsOptimizations) return;

            long gridId = __instance.CubeGrid.EntityId;

            // Cross-feature wake: rover suspension sleep lives in WheelOptimizer (independent toggle)
            if (plugin.WheelOptimizer != null && plugin.WheelOptimizer.IsGridSuspensionAsleep(gridId))
            {
                plugin.WheelOptimizer.WakeRover(gridId, "Cockpit movement input");
            }

            // Rigid-body wake is gated by this feature's own toggle
            if (plugin.RigidBodySleep != null && plugin.RigidBodySleep.IsEnabled && plugin.RigidBodySleep.IsGridSleeping(gridId))
            {
                plugin.RigidBodySleep.WakeGrid(__instance.CubeGrid, "Cockpit movement input");
            }
        }

        /// <summary>
        /// Postfix after <see cref="MyDamageSystem.RaiseAfterDamageApplied(object, MyDamageInformation)"/>
        /// to wake sleeping suspensions and rigid bodies when damage is applied.
        /// </summary>
        public static void RaiseAfterDamageAppliedPostfix(object target, MyDamageInformation info)
        {
            if (info.Amount <= 0f || target == null) return;

            var slim = target as MySlimBlock;
            var grid = slim?.CubeGrid ?? target as MyCubeGrid;
            if (grid == null || grid.MarkedForClose || grid.Closed) return;

            PlayerRescueService.RecordGridDamage(grid.EntityId);
            // A held craft that is hit is revealed rather than woken where it hangs
            ConcealedHold.OnDamaged(grid.EntityId);

            var plugin = PhysicsOptimizerPlugin.Instance;
            if (plugin?.Config != null && plugin.Config.Enabled && plugin.Config.EnablePhysicsOptimizations)
            {
                // Cross-feature wake: rover suspension sleep lives in WheelOptimizer (independent toggle)
                plugin.WheelOptimizer?.WakeRover(grid.EntityId, "Grid took damage");

                // Cross-feature wake: damage to a rotor/piston/hinge must clear stabilization, or the
                // velocity-sync fights the deformation for up to 0.5s (SubgridStabilizer, independent toggle).
                if (slim?.FatBlock is Sandbox.Game.Entities.Blocks.MyMechanicalConnectionBlockBase mech)
                {
                    plugin.SubgridStabilizer?.WakeJoint(mech.EntityId);
                }

                // Rigid-body wake is gated by this feature's own toggle
                if (plugin.RigidBodySleep != null && plugin.RigidBodySleep.IsEnabled)
                {
                    plugin.RigidBodySleep.WakeGrid(grid, "Grid took damage");
                }
            }
        }
    }
}
