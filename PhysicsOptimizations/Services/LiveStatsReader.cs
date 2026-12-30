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

            OptimizationTelemetry t = plugin.Telemetry;
            if (t != null)
            {
                s.ActiveBodies = t.ActiveRigidBodies;
                s.SleepEvents = t.ForcedSleepEventsTotal;
                s.OreOn = t.IsOreMergeEnabled;
                s.FloatingObjects = t.ActiveFloatingObjectsCount;
            }

            DefenseStatistics d = plugin.DefenseStats;
            if (d != null)
            {
                s.DefenderOn = cfg.Enabled && cfg.EnableGridDefender;
                s.Allowed = d.TotalAllowed;
                s.LowSpeedBlocked = d.LowSpeedBlocked;
                s.VoxelCrashesBlocked = d.VoxelCrashesBlocked;
                s.RammingBlocked = d.RammingBlocked;
                s.PilotedSaves = d.PilotedBuggySaves;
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
    }
}
