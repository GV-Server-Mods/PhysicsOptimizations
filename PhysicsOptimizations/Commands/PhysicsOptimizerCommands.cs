using System;
using System.Globalization;
using System.Text;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;

namespace PhysicsOptimizer.Commands
{
    [Category("phys")]
    public class PhysicsOptimizerCommands : CommandModule
    {
        private PhysicsOptimizerPlugin Plugin => PhysicsOptimizerPlugin.Instance;

        [Command("status", "Shows current Physics Optimizer status and active settings.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Status()
        {
            if (Plugin?.Config == null)
            {
                Context.Respond("PhysicsOptimizer is not initialized.");
                return;
            }

            var cfg = Plugin.Config;
            var sb = new StringBuilder();
            sb.AppendLine("=== [Physics Optimizer Status v2.6.0] ===");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Plugin Master: {0}", cfg.Enabled));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Physics Optimizations: {0}", cfg.EnablePhysicsOptimizations));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Grid Defender: {0}", cfg.EnableGridDefender));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Debug Logging: {0} | Telemetry Interval: {1}s", cfg.EnableDebugLogging, cfg.ConsoleTelemetryIntervalSeconds));
            sb.AppendLine();
            sb.AppendLine("* Wheel Optimizer:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0} | Symmetrical Masking: {1}", cfg.EnableWheelOptimizer, cfg.EnableWheelCollisionFilter));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Parked Rover Sleep: {0} (Delay: {1:F1}s)", cfg.SleepParkedRovers, cfg.RoverSleepDelaySeconds));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Sleep < {0:F2} m/s, {1:F3} rad/s | Wake > {2:F2} m/s, {3:F3} rad/s x{4} samples", cfg.RoverSleepLinearThreshold, cfg.RoverSleepAngularThreshold, cfg.RoverWakeLinearThreshold, cfg.RoverWakeAngularThreshold, cfg.RoverWakeConsecutiveSamples));
            sb.AppendLine();
            sb.AppendLine("* Rigid Body Sleep:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0}", cfg.EnableRigidBodySleep));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Thresholds: Lin < {0:F2} m/s, Ang < {1:F3} rad/s for {2}s", cfg.SleepLinearVelocityThreshold, cfg.SleepAngularVelocityThreshold, cfg.IdleSecondsBeforeSleep));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Quiet Terrain Sleep: {0} (deep from {1:F2} m, moving from {2:F2} m/s)", cfg.EnableQuietTerrainSleep, Modules.SleepContactRules.DeepMeters(cfg.QuietContactMaxDepth, cfg.PushApartEmbeddedDepth), cfg.QuietContactMaxSpeed));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Thrust Sleep: {0} | {1}", cfg.EnableThrustSleep, Plugin.RigidBodySleep?.ThrustSleepText ?? "Not running."));
            sb.AppendLine();
            sb.AppendLine("* Concealed Craft Hold:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0} | Held now: {1:N0}", cfg.EnableConcealedHold, Plugin.ConcealedHold?.HeldCount ?? 0));
            sb.AppendLine("  - " + (Plugin.ConcealedHold?.StatusText ?? "Not running."));
            sb.AppendLine();
            sb.AppendLine("* Ore Merge:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0}", cfg.EnableOreMerge));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Auto-Merge: {0} (Radius: {1:F1}m, Interval: {2} ticks)", cfg.AutoMergeNearbyOre, cfg.OreMergeRadiusMeters, cfg.OreMergeIntervalTicks));
            sb.AppendLine();
            sb.AppendLine("* Subgrid Stabilizer:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0} | Stabilization: {1}", cfg.EnableSubgridStabilizer, cfg.EnableSubgridStabilization));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Mask Small Utility Subgrids: {0} (Max: {1} blocks)", cfg.MaskSmallUtilitySubgrids, cfg.MaskSmallUtilitySubgridMaxBlocks));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Rest Velocity: {0:F3} rad/s for {1} frames", cfg.SubgridRestVelocityThreshold, cfg.SubgridRestFramesThreshold));
            sb.AppendLine();
            sb.AppendLine("* Adaptive Collision:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0}", cfg.EnableAdaptiveCollision));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Large Grid Discrete Override: {0} (Min: {1} blks)", cfg.EnforceDiscreteLargeGrids, cfg.DiscreteLargeGridMinBlocks));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Small Grid Discrete Override: {0} (Min: {1} blks)", cfg.EnforceDiscreteSmallGrids, cfg.DiscreteSmallGridMinBlocks));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Speed Limits: Enabled={0} (Discrete < {1:F1} m/s | Continuous > {2:F1} m/s)", cfg.EnableSpeedThresholds, cfg.DiscreteCollisionSpeedThreshold, cfg.ContinuousCollisionSpeedThreshold));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Safety Overrides: Proximity Revert ({0}, {1:F0}m) | Terrain Alt Revert ({2}, < {3:F1}m)", cfg.RevertNearOtherDynamicGrids, cfg.DynamicGridProximityRevertDistanceMeters, cfg.EnableAltitudeTOIReversion, cfg.ContinuousAltitudeThreshold));
            sb.AppendLine();
            sb.AppendLine("* Grid Defender:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0} (Allowed Multiplier: {1:F2})", cfg.EnableGridDefender, cfg.DeformationMultiplier));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Ship Ramming: {0} | Voxel Crash: {1} | Stations: {2} | Subgrids: {3} | Debris: {4}", cfg.ProtectShipsAgainstRamming, cfg.ProtectShipsAgainstVoxels, cfg.ProtectStaticGrids, cfg.ProtectSubgrids, cfg.ProtectAgainstFloatingObjects));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Fallback Gates (Applicable={0}): Safe Harbor < {1:F1} m/s | Max Deform < {2:F1} m/s | Cooldown: {3} frames", cfg.IsSpeedGatesApplicable, cfg.MinDrivingVelocity, cfg.MaxDeformationVelocity, cfg.DeformationCooldownFrames));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Push-Apart: {0} (Base: {1:F2}m, Max: {2:F2}m, Threshold: {3} frames, Max Attempts: {4}, Station On Give-Up: {5}, Debug GPS: {6}, Exclude Wheels: {7}, Embed Depth: {8:F2}m, Clang Rate: {9}/s)", cfg.EnablePushApart, cfg.PushApartDistance, cfg.PushApartMaxNudgeDistance, cfg.PushApartThreshold, cfg.PushApartMaxAttempts, cfg.ConvertToStaticOnPushApartGiveUp, cfg.EnablePushApartDebugDraw, cfg.ExcludeWheelSubgridsFromPushApart, cfg.PushApartEmbeddedDepth, cfg.PushApartClangRateThreshold));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Voxel Normal Arbitrator: {0} (Debug GPS: {1})", cfg.EnableVoxelNormalArbitrator, cfg.EnableVoxelNormalArbitratorDebugDraw));
            sb.AppendLine();
            sb.AppendLine("* Player-Made Missiles (PMWs):");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - PMW Damage Allowed: {0} (Piloted Buggy Exemption: {1})", cfg.AllowMissileDamage, cfg.ExemptPilotedFromMissileStatus));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Small Grid PMW: {0}-{1} blks | Large Grid PMW: {2}-{3} blks | Min Vel: {4:F1} m/s", cfg.SmallGridMissileMinBlocks, cfg.SmallGridMissileMaxBlocks, cfg.LargeGridMissileMinBlocks, cfg.LargeGridMissileMaxBlocks, cfg.MissileMinVelocity));
            sb.AppendLine();
            sb.AppendLine("* Layered Armor Occlusion:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0} (Armor-Only Occlusion: {1})", cfg.EnableLayeredArmorOcclusion, cfg.ArmorOnlyOcclusion));
            sb.AppendLine();

            sb.AppendLine("* Active Push-Apart Separation:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0} (Ships: {3:F0}% of their width a push, terrain: {1:F2}m, after {2} frames)", cfg.EnablePushApart, cfg.PushApartDistance, cfg.PushApartThreshold, cfg.PushApartSizePercent));
            sb.AppendLine();
            sb.AppendLine("* Vehicle Self-Rescue (!unstuckit):");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Enabled: {0} | Cooldown: {1}s | Combat Cooldown: {2}s | Warmup: {3}s", cfg.EnablePlayerRescue, cfg.PlayerRescueCooldownSeconds, cfg.PlayerRescueCombatCooldownSeconds, cfg.PlayerRescueWarmupSeconds));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Max Speed: {0:F1} m/s | Enemy Proximity: {1:F0}m | Push Dist: {2:F1}m | On-Foot Max: {3:F0}m | Upright: {4}", cfg.PlayerRescueMaxSpeed, cfg.PlayerRescueEnemyProximityMeters, cfg.PlayerRescuePushDistance, cfg.PlayerRescueOnFootMaxDistanceMeters, cfg.PlayerRescueUprightFlipped));
            sb.AppendLine();
            sb.AppendLine("* Server Grid Conversion:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Server-Raised Requests Pass Ownership Check: {0} (allowed since plugin load: {1})", cfg.EnableServerConversionRights, Modules.PhysicsOptimizerPatches.ServerConversionsAllowed));
            sb.AppendLine();
            sb.AppendLine("* Voxel & Terrain Protection:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Suppress Voxel Cutouts: {0}", cfg.SuppressAllVoxelExplosionDamage));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Tree Physics Removal: {0} | Vanilla Trim: {1} (details: !phys trim)", cfg.DisableTreePhysics, cfg.EnableVanillaTrim));
            sb.AppendLine();
            sb.AppendLine("* Water Mod:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Station Check Limit: {0} (every {1} s) | Dry Land Skip: {2}", cfg.EnableWaterStationLimit, cfg.WaterStationCheckSeconds, cfg.EnableWaterDryLandSkip));
            sb.AppendLine("  - " + (Plugin.WaterTrim?.StatusText ?? "Not running."));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Ship Damage Check Limit: {0}. {1}", cfg.EnableWaterShipDamageLimit, Plugin.WaterTrim?.ShipLimitStatusText));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Large Ships at Half Rate: {0}. {1}", cfg.EnableWaterHalfRateShips, Plugin.WaterTrim?.HalfRateStatusText));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Faster Block Check: {0}. {1}", cfg.EnableWaterFastCheck, Plugin.WaterTrim?.FastCheckStatusText));
            sb.AppendLine();
            sb.AppendLine("* Keen Fixes & Timer Limit (since plugin load):");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Palette Guard: {0} ({1} refused) | Mod Update Check: {2} ({3} found) | Refinery Queue Trim: {4} ({5} skipped)", cfg.EnableColorPaletteGuard, Modules.KeenFixes.PaletteRequestsRefused, cfg.EnableModUpdateCheckFix, Modules.KeenFixes.StaleModsFound, cfg.EnableRefineryQueueTrim, Modules.KeenFixes.RefineryBroadcastsSkipped));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Trigger Now Limit: {0} (1 per {1} ticks, {2} dropped)", cfg.EnableTimerTriggerLimit, cfg.TimerTriggerMinIntervalTicks, Modules.TimerTriggerLimit.TriggersDropped));
            sb.AppendLine();

            Context.Respond(sb.ToString());
        }

        [Command("stats", "Displays live physics solver gauges and cumulative optimization counters.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Stats()
        {
            if (Plugin?.Telemetry == null)
            {
                Context.Respond("PhysicsOptimizer telemetry is not available.");
                return;
            }

            var t = Plugin.Telemetry;
            var sb = new StringBuilder();
            sb.AppendLine("=== [Physics Optimizer Live Telemetry v2.6.0] ===");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Server Sim Speed: {0}", PhysicsOptimizerPlugin.DescribeSimSpeed(t.ServerSimulationSpeed)));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Active Rigid Bodies: {0:N0}", t.ActiveRigidBodies));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Sleeping Rigid Bodies: {0:N0}", t.SleepingRigidBodies));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Parked Rovers Asleep: {0:N0} / {1:N0} ({2:N0} / {3:N0} wheels)", t.ParkedRoversAsleep, t.TrackedRoversCount, t.SleepingWheelsCount, t.TotalRoverWheelsCount));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Dynamic Grids Asleep: {0:N0} / {1:N0} (Total Sleep Events: {2:N0})", t.GridsCurrentlyForcedSleep, t.TrackedGridsCount, t.ForcedSleepEventsTotal));
            sb.AppendLine("  - Quiet Terrain Sleep: " + (Plugin?.RigidBodySleep?.QuietTerrainText ?? "Not running."));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Concealed Grids Held: {0:N0}", Plugin?.ConcealedHold?.HeldCount ?? 0));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Subgrid Joints Stabilized: {0:N0} / {1:N0}", t.StabilizedSubgridConstraints, t.TrackedSubgridConstraints));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - TOI Grids: {0:N0} Discrete, {1:N0} Continuous, {2:N0} asleep", t.DiscreteTOIGridsCount, t.ContinuousTOIGridsCount, t.AsleepTOIGridsCount));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Floating Objects: {0:N0} (Merged: {1:N0} stacks, {2:N0} eliminated)", t.ActiveFloatingObjectsCount, t.OreStacksMergedTotal, t.OreEntitiesEliminatedTotal));

            if (Plugin?.DefenseStats != null)
            {
                var d = Plugin.DefenseStats;
                sb.AppendLine();
                sb.AppendLine("=== [Collision Defense & Armor Telemetry] ===");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Evaluated Collisions: {0:N0} (Blocked: {1:N0} [{2:F1}%], Allowed: {3:N0})", d.TotalEvaluated, d.TotalBlocked, d.BlockRatio, d.TotalAllowed));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Low-Speed Blocked: {0:N0} | Voxel Crashes: {1:N0} | Ramming: {2:N0}", d.LowSpeedBlocked, d.VoxelCrashesBlocked, d.RammingBlocked));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - PMW Torpedo Impacts Allowed: {0:N0} | Piloted Buggy Saves: {1:N0}", d.MissileHitsAllowed, d.PilotedBuggySaves));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Layered Armor Hits Saved: {0:N0} | Dual-Sided Clamps Inverted: {1:N0}", d.ArmorHitsOccluded, d.VoxelNormalsInverted));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Grids Nudged Apart: {0:N0}", d.GridsSeparated));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Vehicle Rescues Executed: {0:N0} (Players: {1:N0}, Admins: {2:N0})", d.TotalRescuesExecuted, d.PlayerRescuesExecuted, d.AdminRescuesExecuted));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Thruster Obstructions Burned: {0:N0} | Voxel Cutouts Prevented: {1:N0}", d.ThrusterObstructionsVaporized, d.VoxelCutoutsPrevented));

                var offenders = Modules.GridDefender.GetActiveClangers(minRate: 1, maxResults: 5);
                if (offenders != null && offenders.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("=== [Active Clangers] ===");
                    foreach (var o in offenders)
                    {
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  * '{0}' (Id: {1}) - {2} clangs/s (Total: {3:N0} blocked)", o.Name, o.Id, o.Rate, o.Total));
                    }
                }
            }

            Context.Respond(sb.ToString());
        }

        [Command("sleepall", "Forces all eligible idle dynamic grids into Havok sleep mode.")]
        [Permission(MyPromoteLevel.Admin)]
        public void SleepAll()
        {
            if (Plugin?.RigidBodySleep == null)
            {
                Context.Respond("Rigid Body Sleep is not initialized.");
                return;
            }

            var cfg = Plugin.Config;
            if (!cfg.EnableRigidBodySleep)
            {
                Context.Respond("Rigid Body Sleep is disabled. Enable it with '!phys toggle sleep' before using !phys sleepall.");
                return;
            }

            int count = Plugin.RigidBodySleep.ForceSleepAllIdleGrids();
            Context.Respond(string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Force-slept {0} idle dynamic grids.", count));
        }

        [Command("mergeore", "Executes an immediate proximity merge sweep on all floating ores and items.")]
        [Permission(MyPromoteLevel.Admin)]
        public void MergeOre()
        {
            if (Plugin?.OreMerge == null)
            {
                Context.Respond("Ore Optimizer is not initialized.");
                return;
            }

            int eliminated = Plugin.OreMerge.MergeProximityFloatingObjects();
            Context.Respond(string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Proximity merge complete: eliminated {0} redundant floating entities.", eliminated));
        }

        [Command("toggle", "Toggles an individual optimization or feature. Usage: !phys toggle <all|wheels|mask|parkedsleep|sleep|ore|subgridstabilizer|subgrids|utilitymask|toi|defender|speedthresholds|discretelarge|discretesmall|pmw|armor|pushapart|pushstation|rescue|normal|voxelarbdebug|thruster|thrustermode|cutout|debug|telemetry|wheelpushapart|wheelstabilizer|serverconvert|palette|modupdate|refineryqueue|timerlimit|trees|trim|concealhold|quietterrain|thrustsleep>")]
        [Permission(MyPromoteLevel.Admin)]
        public void Toggle(string featureName)
        {
            if (Plugin?.Config == null)
            {
                Context.Respond("PhysicsOptimizer is not initialized.");
                return;
            }

            // A broken config file is never written: fix it and reload first (GVK-Settings#916)
            if (Plugin.ConfigFileBroken)
            {
                Context.Respond("[PhysicsOptimizer] Config file is broken, so settings are locked and nothing is saved. Fix the file, then run !phys reload.");
                return;
            }

            var cfg = Plugin.Config;
            string stateMsg;

            switch (featureName.ToLowerInvariant())
            {
                case "all":
                    cfg.Enabled = !cfg.Enabled;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Master Plugin is now {0}.", cfg.Enabled ? "ENABLED" : "DISABLED");
                    break;
                case "wheels":
                case "wheel":
                case "wheeloptimizer":
                    cfg.EnableWheelOptimizer = !cfg.EnableWheelOptimizer;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Wheel Optimizer is now {0}.", cfg.EnableWheelOptimizer ? "ENABLED" : "DISABLED");
                    break;
                case "mask":
                    cfg.EnableWheelCollisionFilter = !cfg.EnableWheelCollisionFilter;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Wheel Broadphase Masking is now {0}.", cfg.EnableWheelCollisionFilter ? "ENABLED" : "DISABLED");
                    break;
                case "parkedsleep":
                    cfg.SleepParkedRovers = !cfg.SleepParkedRovers;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Parked Rover Suspension Sleep is now {0}.", cfg.SleepParkedRovers ? "ENABLED" : "DISABLED");
                    break;
                case "sleep":
                case "rigidbodysleep":
                    cfg.EnableRigidBodySleep = !cfg.EnableRigidBodySleep;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Rigid Body Sleep is now {0}.", cfg.EnableRigidBodySleep ? "ENABLED" : "DISABLED");
                    break;
                case "ore":
                case "oremerge":
                    cfg.EnableOreMerge = !cfg.EnableOreMerge;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Ore Merge is now {0}.", cfg.EnableOreMerge ? "ENABLED" : "DISABLED");
                    break;
                case "subgridstabilizer":
                case "stabilizer":
                    cfg.EnableSubgridStabilizer = !cfg.EnableSubgridStabilizer;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Subgrid Stabilizer is now {0}.", cfg.EnableSubgridStabilizer ? "ENABLED" : "DISABLED");
                    break;
                case "subgrids":
                case "subgridstabilization":
                    cfg.EnableSubgridStabilization = !cfg.EnableSubgridStabilization;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Subgrid Joint Stabilization is now {0}.", cfg.EnableSubgridStabilization ? "ENABLED" : "DISABLED");
                    break;
                case "utilitymask":
                case "subgridmask":
                    cfg.MaskSmallUtilitySubgrids = !cfg.MaskSmallUtilitySubgrids;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Small Utility Subgrid Masking is now {0}.", cfg.MaskSmallUtilitySubgrids ? "ENABLED" : "DISABLED");
                    break;
                case "toi":
                case "adaptivecollision":
                    cfg.EnableAdaptiveCollision = !cfg.EnableAdaptiveCollision;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Adaptive Collision is now {0}.", cfg.EnableAdaptiveCollision ? "ENABLED" : "DISABLED");
                    break;
                case "defender":
                case "griddefender":
                    cfg.EnableGridDefender = !cfg.EnableGridDefender;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Grid Defender is now {0}.", cfg.EnableGridDefender ? "ENABLED" : "DISABLED");
                    break;
                case "debug":
                    cfg.EnableDebugLogging = !cfg.EnableDebugLogging;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Debug Logging is now {0}.", cfg.EnableDebugLogging ? "ENABLED" : "DISABLED");
                    break;
                case "telemetry":
                case "telem":
                    cfg.EnablePeriodicConsoleTelemetry = !cfg.EnablePeriodicConsoleTelemetry;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Periodic Console Telemetry is now {0}.", cfg.EnablePeriodicConsoleTelemetry ? "ENABLED" : "DISABLED");
                    break;
                case "pmw":
                    cfg.AllowMissileDamage = !cfg.AllowMissileDamage;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "PMW Missile Damage is now {0}.", cfg.AllowMissileDamage ? "ENABLED" : "DISABLED");
                    break;
                case "armor":
                    cfg.EnableLayeredArmorOcclusion = !cfg.EnableLayeredArmorOcclusion;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Layered Armor Occlusion is now {0}.", cfg.EnableLayeredArmorOcclusion ? "ENABLED" : "DISABLED");
                    break;
                case "pushapart":
                case "push":
                    cfg.EnablePushApart = !cfg.EnablePushApart;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Active Push-Apart is now {0}.", cfg.EnablePushApart ? "ENABLED" : "DISABLED");
                    break;
                case "voxelarbitrator":
                case "normal":
                    cfg.EnableVoxelNormalArbitrator = !cfg.EnableVoxelNormalArbitrator;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Voxel Normal Force Arbitrator is now {0}.", cfg.EnableVoxelNormalArbitrator ? "ENABLED" : "DISABLED");
                    break;
                case "voxelarbdebug":
                case "arbdebug":
                    cfg.EnableVoxelNormalArbitratorDebugDraw = !cfg.EnableVoxelNormalArbitratorDebugDraw;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Voxel Arbitrator debug GPS markers are now {0}.", cfg.EnableVoxelNormalArbitratorDebugDraw ? "ENABLED" : "DISABLED");
                    break;
                case "thruster":
                    cfg.EnableThrusterClearance = !cfg.EnableThrusterClearance;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Thruster Clearance Optimizer is now {0}.", cfg.EnableThrusterClearance ? "ENABLED" : "DISABLED");
                    break;
                case "thrustermode":
                    cfg.ThrusterDamageMode = cfg.ThrusterDamageMode == PhysicsOptimizer.Config.ThrusterDamageMode.Optimized
                        ? PhysicsOptimizer.Config.ThrusterDamageMode.VanillaLike
                        : PhysicsOptimizer.Config.ThrusterDamageMode.Optimized;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Thruster Damage Mode is now {0}.", cfg.ThrusterDamageMode);
                    break;
                case "discretelarge":
                case "largediscrete":
                    cfg.EnforceDiscreteLargeGrids = !cfg.EnforceDiscreteLargeGrids;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Large Grid Discrete Physics Override is now {0}.", cfg.EnforceDiscreteLargeGrids ? "ENABLED" : "DISABLED");
                    break;
                case "discretesmall":
                case "smalldiscrete":
                    cfg.EnforceDiscreteSmallGrids = !cfg.EnforceDiscreteSmallGrids;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Small Grid Discrete Physics Override is now {0}.", cfg.EnforceDiscreteSmallGrids ? "ENABLED" : "DISABLED");
                    break;
                case "speedthresholds":
                case "speedtoi":
                    cfg.EnableSpeedThresholds = !cfg.EnableSpeedThresholds;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Dynamic Speed Thresholds are now {0}.", cfg.EnableSpeedThresholds ? "ENABLED" : "DISABLED");
                    break;
                case "cutout":
                    cfg.SuppressAllVoxelExplosionDamage = !cfg.SuppressAllVoxelExplosionDamage;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Voxel Cutout Explosion Suppression is now {0}.", cfg.SuppressAllVoxelExplosionDamage ? "ENABLED" : "DISABLED");
                    break;
                case "wheelpushapart":
                case "excludewheelpushapart":
                    cfg.ExcludeWheelSubgridsFromPushApart = !cfg.ExcludeWheelSubgridsFromPushApart;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Wheel subgrid exclusion from Push-Apart is now {0}.", cfg.ExcludeWheelSubgridsFromPushApart ? "ENABLED" : "DISABLED");
                    break;
                case "wheelstabilizer":
                case "excludewheelstabilizer":
                    cfg.ExcludeWheelSubgridsFromSubgridStabilizer = !cfg.ExcludeWheelSubgridsFromSubgridStabilizer;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Wheel subgrid exclusion from Subgrid Stabilizer is now {0}.", cfg.ExcludeWheelSubgridsFromSubgridStabilizer ? "ENABLED" : "DISABLED");
                    break;
                case "pushstation":
                case "pushapartstation":
                case "stationongiveup":
                    cfg.ConvertToStaticOnPushApartGiveUp = !cfg.ConvertToStaticOnPushApartGiveUp;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Converting to static station on push-apart give up is now {0}.", cfg.ConvertToStaticOnPushApartGiveUp ? "ENABLED" : "DISABLED");
                    break;
                case "rescue":
                case "playerrescue":
                case "unstuckit":
                    cfg.EnablePlayerRescue = !cfg.EnablePlayerRescue;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Vehicle Self-Rescue (!unstuckit) is now {0}.", cfg.EnablePlayerRescue ? "ENABLED" : "DISABLED");
                    break;
                case "serverconvert":
                case "serverconversion":
                    cfg.EnableServerConversionRights = !cfg.EnableServerConversionRights;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Server-raised grid conversion rights are now {0}.", cfg.EnableServerConversionRights ? "ENABLED" : "DISABLED");
                    break;
                case "palette":
                    cfg.EnableColorPaletteGuard = !cfg.EnableColorPaletteGuard;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Palette change guard is now {0}.", cfg.EnableColorPaletteGuard ? "ENABLED" : "DISABLED");
                    break;
                case "modupdate":
                    cfg.EnableModUpdateCheckFix = !cfg.EnableModUpdateCheckFix;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Mod update check fix is now {0} (applies at the next world load).", cfg.EnableModUpdateCheckFix ? "ENABLED" : "DISABLED");
                    break;
                case "refineryqueue":
                    cfg.EnableRefineryQueueTrim = !cfg.EnableRefineryQueueTrim;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Refinery queue trim is now {0}.", cfg.EnableRefineryQueueTrim ? "ENABLED" : "DISABLED");
                    break;
                case "timerlimit":
                case "triggerlimit":
                    cfg.EnableTimerTriggerLimit = !cfg.EnableTimerTriggerLimit;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Timer Trigger Now limit is now {0}.", cfg.EnableTimerTriggerLimit ? "ENABLED" : "DISABLED");
                    break;
                case "trees":
                case "treephysics":
                    cfg.DisableTreePhysics = !cfg.DisableTreePhysics;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Tree physics removal is now {0} (on: trees already loaded lose collision at once; off: applies to tree sectors loaded from now on).", cfg.DisableTreePhysics ? "ENABLED" : "DISABLED");
                    break;
                case "waterstations":
                    cfg.EnableWaterStationLimit = !cfg.EnableWaterStationLimit;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Water Mod station check limit is now {0}.", cfg.EnableWaterStationLimit ? "ENABLED" : "DISABLED");
                    break;
                case "waterdryland":
                    cfg.EnableWaterDryLandSkip = !cfg.EnableWaterDryLandSkip;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Water Mod dry land skip is now {0}.", cfg.EnableWaterDryLandSkip ? "ENABLED" : "DISABLED");
                    break;
                case "waterships":
                    cfg.EnableWaterShipDamageLimit = !cfg.EnableWaterShipDamageLimit;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Water Mod ship damage check limit is now {0}.", cfg.EnableWaterShipDamageLimit ? "ENABLED" : "DISABLED");
                    break;
                case "waterhalfrate":
                    cfg.EnableWaterHalfRateShips = !cfg.EnableWaterHalfRateShips;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Water Mod half rate for large ships is now {0}.", cfg.EnableWaterHalfRateShips ? "ENABLED" : "DISABLED");
                    break;
                case "waterfastcheck":
                    cfg.EnableWaterFastCheck = !cfg.EnableWaterFastCheck;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Water Mod faster block check is now {0}.", cfg.EnableWaterFastCheck ? "ENABLED" : "DISABLED");
                    break;
                case "concealhold":
                case "hold":
                    cfg.EnableConcealedHold = !cfg.EnableConcealedHold;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Concealed craft hold is now {0}{1}.", cfg.EnableConcealedHold ? "ENABLED" : "DISABLED", cfg.EnableConcealedHold ? "" : " (every held craft gets its gravity and speed back)");
                    break;
                case "quietterrain":
                case "quietsleep":
                    cfg.EnableQuietTerrainSleep = !cfg.EnableQuietTerrainSleep;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Quiet terrain sleep is now {0} ({1}).", cfg.EnableQuietTerrainSleep ? "ENABLED" : "DISABLED", cfg.EnableQuietTerrainSleep ? "grids that jitter on terrain may sleep; deep or moving contact keeps them awake" : "the plugin never sleeps a grid touching terrain; Havok still sleeps a truly still one");
                    break;
                case "thrustsleep":
                    cfg.EnableThrustSleep = !cfg.EnableThrustSleep;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Thrust sleep is now {0} ({1}).", cfg.EnableThrustSleep ? "ENABLED" : "DISABLED", cfg.EnableThrustSleep ? "a craft standing on terrain or a station may sleep while its thrusters fire; hovering, afloat or overridden craft stay awake" : "craft whose thrusters carry part of their weight stay awake");
                    break;
                case "trim":
                case "vanillatrim":
                    cfg.EnableVanillaTrim = !cfg.EnableVanillaTrim;
                    stateMsg = string.Format(CultureInfo.InvariantCulture, "Vanilla Trim is now {0} (turret trim at once, skipped components and encounter density at the next restart).", cfg.EnableVanillaTrim ? "ENABLED" : "DISABLED");
                    break;
                default:
                    Context.Respond(string.Format(CultureInfo.InvariantCulture, "Unknown setting '{0}'. Valid options: all, wheels, mask, parkedsleep, sleep, ore, subgridstabilizer, subgrids, utilitymask, toi, defender, speedthresholds, discretelarge, discretesmall, pmw, armor, pushapart, pushstation, rescue, normal, voxelarbdebug, thruster, thrustermode, cutout, debug, telemetry, wheelpushapart, wheelstabilizer, serverconvert, palette, modupdate, refineryqueue, timerlimit, trees, trim, waterstations, waterdryland, waterships, waterhalfrate, waterfastcheck, concealhold, quietterrain, thrustsleep.", featureName));
                    return;
            }

            Plugin.SaveConfig();
            Context.Respond(string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] {0}", stateMsg));
        }

        [Command("awake", "Lists what Havok is simulating now: awake bodies by kind, awake grids by what keeps them awake, and the largest of them.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Awake()
        {
            if (Plugin == null)
            {
                Context.Respond("PhysicsOptimizer is not initialized.");
                return;
            }

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("=== [Physics Optimizer Awake List] ===");
                foreach (string line in Modules.AwakeList.Take(Plugin.RigidBodySleep).Lines(10)) sb.AppendLine(line);
                Context.Respond(sb.ToString());
            }
            catch (Exception ex)
            {
                Context.Respond(string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Could not list awake bodies: {0}", ex.Message));
            }
        }

        [Command("wakeall", "Wakes all dynamic grids and rovers currently sleeping.")]
        [Permission(MyPromoteLevel.Admin)]
        public void WakeAll()
        {
            int count = 0;
            try
            {
                var entities = Sandbox.Game.Entities.MyEntities.GetEntities();
                foreach (var entity in entities)
                {
                    if (entity is Sandbox.Game.Entities.MyCubeGrid grid && !grid.IsStatic && !grid.MarkedForClose && grid.Physics?.RigidBody != null)
                    {
                        if (!grid.Physics.RigidBody.IsActive)
                        {
                            Plugin?.RigidBodySleep?.WakeGrid(grid, "Admin wakeall command");
                            Plugin?.WheelOptimizer?.WakeRover(grid.EntityId, "Admin wakeall command");
                            count++;
                        }
                    }
                }
                Context.Respond(string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Woke {0} sleeping dynamic grids/rovers.", count));
            }
            catch (Exception ex)
            {
                Context.Respond(string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Error waking grids: {0}", ex.Message));
            }
        }

        [Command("reload", "Reloads the PhysicsOptimizer configuration from disk.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Reload()
        {
            if (Plugin == null)
            {
                Context.Respond("PhysicsOptimizer is not initialized.");
                return;
            }

            Context.Respond(Plugin.LoadConfig()
                ? "[PhysicsOptimizer] Configuration reloaded from disk."
                : "[PhysicsOptimizer] Config file is broken; kept the running settings (copy and error in the Torch log). Fix the file and reload again.");
        }

        [Command("trim", "Shows Vanilla Trim settings and what was skipped at the last world load.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Trim()
        {
            if (Plugin?.Config == null)
            {
                Context.Respond("PhysicsOptimizer is not initialized.");
                return;
            }

            var cfg = Plugin.Config;
            var sb = new StringBuilder();
            sb.AppendLine("=== [Vanilla Trim] ===");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Enabled: {0} (component changes apply on restart)", cfg.EnableVanillaTrim));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Planetary Encounters: {0} | Item Contracts: {1} | Grid Contracts: {2} | Contract Risk: {3}", cfg.TrimPlanetaryEncounters, cfg.TrimItemTriggeredContracts, cfg.TrimGridTriggeredContracts, cfg.TrimContractRisk));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - Disable Procedural Encounters: {0} | Entities Not Tracked: {1}", cfg.DisableProceduralEncounters, Modules.VanillaTrim.EntitiesNotTracked));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - WC Vanilla Turret Logic: {0}, WeaponCore loaded: {3} (searches skipped: {1}, ammo pulls skipped: {2})", cfg.TrimWcVanillaTurretLogic, Modules.VanillaTrimBlocks.TurretSearchesSkipped, Modules.VanillaTrimBlocks.TurretAmmoPullsSkipped, Modules.VanillaTrimBlocks.WeaponCoreLoaded));
            sb.AppendLine("Skipped at last world load: " + Modules.VanillaTrim.GetSkippedSummary());
            sb.AppendLine(Modules.VanillaTrim.GetEncounterDensitySummary());
            Context.Respond(sb.ToString());
        }

        [Command("measure", "Times where the server's tick goes, by mod and class, then writes a report. Changes nothing in game. Usage: !phys measure [seconds|stop|status|report]")]
        [Permission(MyPromoteLevel.Admin)]
        public void Measure(string action = null)
        {
            var meter = Plugin?.CostMeter;
            if (meter == null)
            {
                Context.Respond("PhysicsOptimizer is not initialized.");
                return;
            }

            // Kept for the answer when the run ends, long after this command has returned
            var context = Context;
            switch (action?.ToLowerInvariant())
            {
                case null:
                    Context.Respond(meter.RequestStart(Modules.CostMeter.DefaultSeconds, text => context.Respond(text)));
                    break;
                case "stop":
                    Context.Respond(meter.RequestStop());
                    break;
                case "status":
                    Context.Respond(meter.StatusText);
                    break;
                case "report":
                    Context.Respond(meter.Report.Length == 0 ? "No report yet. Run !phys measure first." : meter.Summary + Environment.NewLine + "Full report: " + meter.ReportFile);
                    break;
                default:
                    Context.Respond(int.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
                        ? meter.RequestStart(seconds, text => context.Respond(text))
                        : "Usage: !phys measure [seconds|stop|status|report]");
                    break;
            }
        }

        [Command("resetstats", "Resets the live telemetry gauges and defense counters.")]
        [Permission(MyPromoteLevel.Admin)]
        public void ResetStats()
        {
            Plugin?.Telemetry?.ResetLiveCounters();
            Plugin?.DefenseStats?.Reset();
            Context.Respond("[PhysicsOptimizer] Live telemetry and defense counters reset.");
        }

        [Command("dampen", "Dampens velocities and arrests physics on all active clangers or a specific grid ID.")]
        [Permission(MyPromoteLevel.Admin)]
        public void Dampen(long gridId = 0L)
        {
            if (gridId != 0L)
            {
                bool success = Modules.GridDefender.DampenConstruct(gridId);
                Context.Respond(success
                    ? string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Successfully dampened construct {0}.", gridId)
                    : string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Grid {0} not found or closed.", gridId));
            }
            else
            {
                int count = Modules.GridDefender.DampenAllClangers();
                Context.Respond(count > 0
                    ? string.Format(CultureInfo.InvariantCulture, "[PhysicsOptimizer] Dampened velocities across {0} active clanger constructs.", count)
                    : "[PhysicsOptimizer] No active clangers detected above threshold.");
            }
        }

        [Command("rescue", "Rescues your current vehicle, or crosshair-targeted construct if on foot/spectator. Usage: !phys rescue [gridNameOrId]")]
        [Permission(MyPromoteLevel.None)]
        public void Rescue(string targetFilter = null)
        {
            Services.PlayerRescueService.RequestRescue(Context, targetFilter);
        }

        [Command("unstuckit", "Rescues your current vehicle, or crosshair-targeted construct if on foot/spectator. Usage: !phys unstuckit [gridNameOrId]")]
        [Permission(MyPromoteLevel.None)]
        public void UnstuckIt(string targetFilter = null)
        {
            Services.PlayerRescueService.RequestRescue(Context, targetFilter);
        }
    }
}


