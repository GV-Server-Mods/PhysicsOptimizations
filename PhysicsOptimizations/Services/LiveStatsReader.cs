using PhysicsOptimizer.Config;
using PhysicsOptimizer.Modules;

namespace PhysicsOptimizer.Services
{
    /// <summary>Takes one <see cref="LiveStatsSnapshot"/> from the running modules, on the Torch UI thread. Reads only.</summary>
    public static class LiveStatsReader
    {
        public static LiveStatsSnapshot Read(PhysicsOptimizerPlugin plugin)
        {
            var s = new LiveStatsSnapshot();
            PhysicsOptimizerConfig cfg = plugin?.Config;
            if (cfg == null) return s;
            bool suite = cfg.Enabled && cfg.EnablePhysicsOptimizations;

            DefenseStatistics d = plugin.DefenseStats;
            OptimizationTelemetry t = plugin.Telemetry;
            if (t != null) ReadTelemetry(s, t);
            if (d != null) ReadDefense(s, d, cfg);

            s.ConfigBroken = plugin.ConfigFileBroken;
            s.DebugLoggingOn = cfg.EnableDebugLogging;
            var latest = GridDefender.GetRecentIncidents(1);
            if (latest.Count > 0) s.LastIncidentTime = latest[0].FormattedTime;
            if (PhysicsOptimizerPlugin.IsServerOnline)
            {
                s.ClangingShips = d?.ActiveClangersCount ?? 0;
                GridDefender.ClangOffender top = d?.TopOffender;
                s.TopClanger = top?.DisplayName;
                s.TopClangerRate = top?.CurrentRate ?? 0;
            }

            if (plugin.ConcealedHold != null)
            {
                s.HoldStatus = plugin.ConcealedHold.StatusText;
                s.Hold = plugin.ConcealedHold.Counts;
            }

            RigidBodySleep sleep = plugin.RigidBodySleep;
            s.SleepOn = sleep?.IsEnabled ?? false;
            s.QuietRuleOn = cfg.EnableQuietTerrainSleep;
            if (sleep != null)
            {
                s.AsleepOnTerrain = sleep.AsleepOnTerrain;
                s.QuietSleeps = sleep.QuietTerrainSleepsTotal;
                s.KeptDeep = sleep.KeptAwakeDeep;
                s.KeptMoving = sleep.KeptAwakeMoving;
                s.KeptRescue = sleep.KeptAwakeRescue;
            }

            s.WaterStationOn = suite && cfg.EnableWaterStationLimit;
            s.WaterDryLandOn = suite && cfg.EnableWaterDryLandSkip;
            s.WaterShipLimitOn = suite && cfg.EnableWaterShipDamageLimit;
            s.WaterHalfRateOn = suite && cfg.EnableWaterHalfRateShips;
            s.WaterFastOn = suite && cfg.EnableWaterFastCheck;
            if (plugin.WaterTrim != null)
            {
                s.WaterStatus = plugin.WaterTrim.StatusText;
                s.WaterWantedPerTick = WaterTrim.WantedPerTick;
                s.WaterSkippedPerTick = WaterTrim.SkippedPerTick;
                s.WaterHeldLastSecond = WaterTrim.HeldLastSecond;
                s.WaterHeldTotal = WaterTrim.HeldTotal;
                s.WaterLargeShips = WaterTrim.LargeShips;
                s.WaterHalvedLastSecond = WaterTrim.HalvedLastSecond;
                s.FastStatus = plugin.WaterTrim.FastCheckStatusText;
                s.FastChecks = WaterFastCheck.ChecksLastSecond;
                s.FastBlocks = WaterFastCheck.BlocksLastSecond;
                s.FastCompared = WaterFastCheck.Compared;
                s.FastLeft = WaterFastCheck.LeftLastSecond;
            }

            s.TrimSkipped = VanillaTrim.GetSkippedSummary();
            s.DensityForcedFrom = VanillaTrim.DensityForcedFrom;
            s.EntitiesNotTracked = VanillaTrim.EntitiesNotTracked;
            s.TurretSearches = VanillaTrimBlocks.TurretSearchesSkipped;
            s.TurretAmmoPulls = VanillaTrimBlocks.TurretAmmoPullsSkipped;

            s.PaletteOn = cfg.EnableColorPaletteGuard;
            s.PaletteRefused = KeenFixes.PaletteRequestsRefused;
            s.ModCheckOn = cfg.EnableModUpdateCheckFix;
            s.StaleMods = KeenFixes.StaleModsFound;
            s.RefineryOn = cfg.EnableRefineryQueueTrim;
            s.RefinerySkipped = KeenFixes.RefineryBroadcastsSkipped;
            s.TimerOn = cfg.EnableTimerTriggerLimit;
            s.TriggersDropped = TimerTriggerLimit.TriggersDropped;
            s.ConversionOn = cfg.EnableServerConversionRights;
            s.ConversionsAllowed = PhysicsOptimizerPatches.ServerConversionsAllowed;
            return s;
        }

        private static void ReadTelemetry(LiveStatsSnapshot s, OptimizationTelemetry t)
        {
            s.SimSpeed = t.ServerSimulationSpeedDisplay;
            s.SimSpeedColor = t.ServerSimulationSpeedColor;
            s.ActiveBodies = t.ActiveRigidBodies;
            s.SleepEvents = t.ForcedSleepEventsTotal;

            s.GridCountsOn = t.IsRigidBodySleepEnabled;
            s.DynamicGrids = t.DynamicGridsCount;
            s.StaticGrids = t.StaticGridsCount;
            s.SleepingGrids = t.SleepingRigidBodies;
            s.ForcedAsleep = t.GridsCurrentlyForcedSleep;

            s.OreOn = t.IsOreMergeEnabled;
            s.OreStacksMerged = t.OreStacksMergedTotal;
            s.OreRemoved = t.OreEntitiesEliminatedTotal;
            s.FloatingObjects = t.ActiveFloatingObjectsCount;

            s.WheelsOn = t.IsWheelOptimizerEnabled;
            s.Rovers = t.TrackedRoversCount;
            s.RoversParked = t.ParkedRoversAsleep;
            s.Wheels = t.TotalRoverWheelsCount;
            s.WheelsAsleep = t.SleepingWheelsCount;

            s.JointsOn = t.IsSubgridStabilizerEnabled;
            s.Joints = t.TrackedSubgridConstraints;
            s.JointsDampened = t.StabilizedSubgridConstraints;

            s.ToiOn = t.IsAdaptiveCollisionEnabled;
            s.ToiDiscrete = t.DiscreteTOIGridsCount;
            s.ToiContinuous = t.ContinuousTOIGridsCount;
            s.ToiAsleep = t.AsleepTOIGridsCount;
            s.ToiDiscretePercent = t.DiscreteTOIRatioPercent;
            s.ToiAwakePercent = t.AwakeTOIRatioPercent;

            s.ThrustersOn = t.IsThrusterClearanceEnabled;
            s.Thrusters = t.ActiveThrustersCount;
        }

        private static void ReadDefense(LiveStatsSnapshot s, DefenseStatistics d, PhysicsOptimizerConfig cfg)
        {
            s.DefenderOn = cfg.Enabled && cfg.EnableGridDefender;
            s.Evaluated = d.TotalEvaluated;
            s.Blocked = d.TotalBlocked;
            s.Allowed = d.TotalAllowed;
            s.LowSpeedBlocked = d.LowSpeedBlocked;
            s.VoxelCrashesBlocked = d.VoxelCrashesBlocked;
            s.RammingBlocked = d.RammingBlocked;
            s.PilotedSaves = d.PilotedBuggySaves;

            s.MissilesOn = d.IsPmwEnabled;
            s.MissileHits = d.MissileHitsAllowed;
            s.ArmorOn = d.IsArmorOcclusionEnabled;
            s.ArmorSaved = d.ArmorHitsOccluded;
            s.PushApartOn = d.IsPushApartEnabled;
            s.GridsNudged = d.GridsSeparated;
            s.Pushes = d.PushApartActionsExecuted;
            s.RescueOn = d.IsPlayerRescueEnabled;
            s.PlayerRescues = d.PlayerRescuesExecuted;
            s.AdminRescues = d.AdminRescuesExecuted;
            s.ArbitratorOn = d.IsVoxelArbitratorEnabled;
            s.NormalsCorrected = d.VoxelNormalsInverted;
            s.CutoutGuardOn = d.IsVoxelCutoutSuppressionEnabled;
            s.HolesStopped = d.VoxelCutoutsPrevented;
            s.ThrusterBurns = d.ThrusterObstructionsVaporized;
            s.CarvedRegions = d.VoxelBucketsCached;
            s.TerrainCached = d.TerrainCacheEntries;
            s.ContactsPerSecond = d.ContactCallbacksPerSecond;
            s.RaycastsPerSecond = d.VoxelRaycastsPerSecond;
        }
    }
}
