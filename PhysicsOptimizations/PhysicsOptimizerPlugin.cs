using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Controls;
using System.Xml.Serialization;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using Torch;
using Torch.API;
using Torch.API.Plugins;
using Torch.API.Session;
using Torch.Managers.PatchManager;
using VRage.Game.Entity;
using PhysicsOptimizer.Config;
using PhysicsOptimizer.Modules;
using PhysicsOptimizer.Services;
using PhysicsOptimizer.Views;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer
{
    public enum ServerLifecycleState
    {
        Offline,
        Starting,
        Online,
        Stopping
    }

    public class PhysicsOptimizerPlugin : TorchPluginBase, IWpfPlugin, INotifyPropertyChanged
    {
        private const string LogSource = "Plugin";

        public static PhysicsOptimizerPlugin Instance { get; private set; }

        private volatile Persistent<PhysicsOptimizerConfig> _config;
        // Settings used while the config file is broken at startup. Kept out of Torch's Persistent on purpose: that
        // wrapper saves on every change and again when finalized, which would write "every feature off" over the file.
        private volatile PhysicsOptimizerConfig _unsavedConfig;
        // The file did not read cleanly (at startup or on a reload): nothing writes it until a reload reads it cleanly
        private volatile bool _configFileBroken;
        private PhysicsOptimizerControl _control;
        private ulong _frameCounter;
        private ulong _logTickCounter;
        private readonly SimPauseTracker _pauseTracker = new();
        private readonly object _configLock = new();

        // Heartbeat rate-trackers (deltas between telemetry lines) and GC baselines.
        private long _prevContactCallbacks;
        private long _prevVoxelArbRaycasts;
        private long _prevPushApartExecuted;
        private int _prevGc0 = -1;
        private int _prevGc1 = -1;
        private int _prevGc2 = -1;

        public PhysicsOptimizerConfig Config => _unsavedConfig ?? _config?.Data;

        /// <summary>True while the config file is broken (at startup or on a reload): nothing is saved until a reload reads it cleanly.</summary>
        public bool ConfigFileBroken => _configFileBroken;

        /// <summary>The settings screen is locked while the file is broken, so it can neither save nor change the running settings.</summary>
        public bool ConfigEditable => !_configFileBroken;

        /// <summary>
        /// Raised when the settings object or the broken-file state changes, so the Torch settings screen rebinds to the
        /// running settings instead of editing (and auto-saving) a replaced copy (GVK-Settings#916).
        /// </summary>
        public event PropertyChangedEventHandler PropertyChanged;

        private void RaiseConfigChanged()
        {
            var handler = PropertyChanged;
            if (handler == null) return;
            handler(this, new PropertyChangedEventArgs(nameof(Config)));
            handler(this, new PropertyChangedEventArgs(nameof(ConfigFileBroken)));
            handler(this, new PropertyChangedEventArgs(nameof(ConfigEditable)));
        }
        public OptimizationTelemetry Telemetry { get; private set; }
        public DefenseStatistics DefenseStats { get; private set; }

        public WheelOptimizer WheelOptimizer { get; private set; }
        public RigidBodySleep RigidBodySleep { get; private set; }
        public OreMerge OreMerge { get; private set; }
        public SubgridStabilizer SubgridStabilizer { get; private set; }
        public AdaptiveCollision AdaptiveCollision { get; private set; }
        public GridDefender GridDefender { get; private set; }
        public TreePhysicsOptimizer TreePhysicsOptimizer { get; private set; }
        public VanillaTrim VanillaTrim { get; private set; }
        public WaterTrim WaterTrim { get; private set; }
        public ConcealedHold ConcealedHold { get; private set; }
        public CostMeter CostMeter { get; private set; }
        /// <summary>The Live Telemetry tab's feature groups, filled by the settings screen's refresh timer.</summary>
        public LiveStatsBoard LiveStats { get; } = new();

        private readonly List<IPhysicsOptimizer> _optimizers = [];
        // Set first in Dispose: a settings apply queued on the game thread may still run while Torch shuts down
        private volatile bool _disposed;

        public static ServerLifecycleState GetServerLifecycleState()
        {
            try
            {
                var torch = Instance?.Torch;
                if (torch != null)
                {
                    if (torch is ITorchServer server)
                    {
                        if (server.State == ServerState.Stopped || server.State == ServerState.Error)
                            return ServerLifecycleState.Offline;

                        if (server.State == ServerState.Starting)
                            return ServerLifecycleState.Starting;
                    }

                    var session = torch.CurrentSession;
                    if (session == null)
                        return ServerLifecycleState.Offline;

                    if (session.State == TorchSessionState.Loading)
                        return ServerLifecycleState.Starting;

                    if (session.State == TorchSessionState.Unloading || session.State == TorchSessionState.Unloaded)
                        return ServerLifecycleState.Stopping;

                    if (session.State != TorchSessionState.Loaded)
                        return ServerLifecycleState.Offline;
                }

                if (Sandbox.Game.World.MySession.Static == null || Sandbox.MySandboxGame.Static == null)
                    return ServerLifecycleState.Offline;

                return ServerLifecycleState.Online;
            }
            catch
            {
                return ServerLifecycleState.Offline;
            }
        }

        public static bool IsServerOnline => GetServerLifecycleState() == ServerLifecycleState.Online;

        /// <summary>Whether the world is being stepped, so that the sim speed number means something.</summary>
        public static SimRunState GetSimRunState() => Instance?._pauseTracker.State ?? SimRunState.Running;

        /// <summary>The sim speed for logs and chat replies: "paused" rather than the number left over from before.</summary>
        public static string DescribeSimSpeed(float speed)
        {
            SimRunState state = GetSimRunState();
            return state == SimRunState.Running
                ? speed.ToString("F2", CultureInfo.InvariantCulture)
                : state.ToString().ToLowerInvariant();
        }

        public override void Init(ITorchBase torch)
        {
            base.Init(torch);
            Instance = this;

            LoadConfig();
            Telemetry = new OptimizationTelemetry();
            Telemetry.Init(this);
            DefenseStats = new DefenseStatistics();
            CostMeter = new CostMeter(StoragePath);

            InitializeOptimizers();

            RegisterPatches();

            MyEntities.OnEntityAdd += OnEntityAdded;
            MyEntities.OnEntityRemove += OnEntityRemoved;

            if (torch?.Managers?.GetManager(typeof(ITorchSessionManager)) is ITorchSessionManager sessionMgr)
            {
                sessionMgr.SessionStateChanged += OnSessionStateChanged;
            }

            Log.Info(LogSource, "Plugin v2.6.0 initialized successfully. Unified Havok engine is ACTIVE.");
        }

        private void InitializeOptimizers()
        {
            WheelOptimizer = new WheelOptimizer();
            RigidBodySleep = new RigidBodySleep();
            OreMerge = new OreMerge();
            SubgridStabilizer = new SubgridStabilizer();
            AdaptiveCollision = new AdaptiveCollision();
            GridDefender = new GridDefender();
            TreePhysicsOptimizer = new TreePhysicsOptimizer();
            VanillaTrim = new VanillaTrim();
            WaterTrim = new WaterTrim();
            ConcealedHold = new ConcealedHold();

            _optimizers.Add(WheelOptimizer);
            _optimizers.Add(RigidBodySleep);
            _optimizers.Add(OreMerge);
            _optimizers.Add(SubgridStabilizer);
            _optimizers.Add(AdaptiveCollision);
            _optimizers.Add(GridDefender);
            _optimizers.Add(TreePhysicsOptimizer);
            _optimizers.Add(VanillaTrim);
            _optimizers.Add(WaterTrim);
            _optimizers.Add(ConcealedHold);

            foreach (var optimizer in _optimizers)
            {
                optimizer.Init(this);
            }
        }

        private void RegisterPatches()
        {
            try
            {
                if (Torch.Managers.GetManager(typeof(PatchManager)) is PatchManager patchManager)
                {
                    PatchConflictAudit.CapturePatchManager(patchManager);
                    var ctx = patchManager.AcquireContext();

                    WheelOptimizer.RegisterPatches(ctx);
                    RigidBodySleep.RegisterPatches(ctx);
                    SubgridStabilizer.RegisterPatches(ctx);
                    GridDefender.RegisterPatches(ctx);
                    ThrusterClearance.RegisterPatches(ctx);
                    TreePhysicsOptimizer.RegisterPatches(ctx);
                    VanillaTrim.RegisterPatches(ctx);
                    PhysicsOptimizerPatches.RegisterPatches(ctx);
                    KeenFixes.RegisterPatches(ctx);
                    TimerTriggerLimit.RegisterPatches(ctx);
                    SleepWakeTracer.Init(patchManager);
                    CostMeter.Init(patchManager);
                    WaterTrim.Init(patchManager);
                    Modules.ConcealedHold.Init(patchManager);

                    patchManager.Commit();
                    Log.Info(LogSource, "All patches successfully registered with Torch PatchManager.");
                }
                else
                {
                    Log.Warn(LogSource, "Torch PatchManager not found. Optimizations requiring patches will not function.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Critical error during patch registration.");
            }
        }

        private void OnEntityAdded(MyEntity entity)
        {
            foreach (var optimizer in _optimizers)
            {
                optimizer.OnEntityAdded(entity);
            }
        }

        private void OnEntityRemoved(MyEntity entity)
        {
            if (entity != null)
            {
                PlayerRescueService.OnEntityRemoved(entity.EntityId);
            }

            foreach (var optimizer in _optimizers)
            {
                optimizer.OnEntityRemoved(entity);
            }
        }

        public override void Update()
        {
            base.Update();
            PatchConflictAudit.RunOnce();
            // Ahead of the master switch: comparing a run with the plugin on and off is the point of it
            CostMeter?.Update();

            // Ahead of the master switch: the status line must tell paused from slow while the plugin is off too
            var session = Sandbox.Game.World.MySession.Static;
            if (session == null) _pauseTracker.Reset();
            else _pauseTracker.Observe(session.GameplayFrameCounter);

            // Flush coalesced repeat summaries every 10s, even when optimizations are disabled.
            _logTickCounter++;
            if (_logTickCounter % 600UL == 0UL) Log.FlushRepeats();

            // The Torch UI reads the clanger list from this copy, rebuilt here twice a second (audit C2)
            if (_logTickCounter % 30UL == 0UL) GridDefender.RefreshUiSnapshot();

            // The physics modules run every tick whatever the switches say: each checks its own switch (master and
            // physics optimizations included) and, when it goes off, wakes the rovers and grids it put to sleep and
            // restores collision quality. Skipped here, they stayed frozen until a restart (GVK-Settings#916).
            WheelOptimizer?.Update(_frameCounter);
            RigidBodySleep?.Update(_frameCounter);
            AdaptiveCollision?.Update(_frameCounter);
            WaterTrim?.Update(_frameCounter);
            ConcealedHold?.Update(_frameCounter);

            if (Config == null || !Config.Enabled)
            {
                // Warm-up deadlines run on the game's clock, which keeps going while the plugin is off: a rescue left
                // pending would fire the moment it came back on, wherever the vehicle had got to
                PlayerRescueService.CancelPending("[Rescue] Rescue aborted: the physics plugin was turned off.");
                return;
            }

            _frameCounter++;

            if (Sync.ServerSimulationRatio > 0f)
            {
                Telemetry?.UpdateServerSimulationSpeed(Sync.ServerSimulationRatio);
            }

            if (Config.EnablePhysicsOptimizations)
            {
                OreMerge?.Update(_frameCounter);
                SubgridStabilizer?.Update(_frameCounter);
            }

            // _frameCounter only paces work; stamps and deadlines use the game's frame (audit C3)
            ulong simFrame = MySandboxGame.Static?.SimulationFrameCounter ?? 0;
            GridDefender?.Update(_frameCounter, simFrame);
            PlayerRescueService.Update(_frameCounter, simFrame);

            int intervalTicks = Math.Max(1, Config.ConsoleTelemetryIntervalSeconds) * 60;
            if (Config.EnablePeriodicConsoleTelemetry && _frameCounter % (ulong)intervalTicks == 0)
            {
                EmitConsoleTelemetryHeartbeat();
            }

            // Hourly Defense Digest (every 216,000 frames = 1 hour at 60 TPS)
            if (Config.EnableHourlyChatDigest && _frameCounter > 0 && _frameCounter % 216000UL == 0 && DefenseStats != null)
            {
                DefenseStats.GetHourlyDigest(out long hourBlk, out long allBlk, out long hourSep, out long allSep, out _, out _);
                ChatNotificationService.SendHourlyDefenseDigest(hourBlk, allBlk, hourSep, allSep);
            }

            // Prune expired cooldowns periodically (every 10s)
            if (_frameCounter % 600UL == 0)
            {
                ChatNotificationService.PruneExpiredCooldowns(simFrame);
            }
        }

        private void EmitConsoleTelemetryHeartbeat()
        {
            if (Telemetry == null) return;

            string speed = DescribeSimSpeed(Telemetry.ServerSimulationSpeed);
            int act = Telemetry.ActiveRigidBodies;
            int slp = Telemetry.SleepingRigidBodies;
            int parked = Telemetry.ParkedRoversAsleep;
            int rovers = Telemetry.TrackedRoversCount;
            int whl = Telemetry.SleepingWheelsCount;
            int disc = Telemetry.DiscreteTOIGridsCount;
            int cont = Telemetry.ContinuousTOIGridsCount;
            long blk = DefenseStats?.TotalBlocked ?? 0;
            long pmw = DefenseStats?.MissileHitsAllowed ?? 0;
            long inv = DefenseStats?.VoxelNormalsInverted ?? 0;
            long sep = DefenseStats?.GridsSeparated ?? 0;

            double seconds = Math.Max(1, Config?.ConsoleTelemetryIntervalSeconds ?? 30);
            long cb = DefenseStats?.ContactCallbacks ?? 0;
            long ar = DefenseStats?.VoxelArbitratorRaycasts ?? 0;
            long ps = DefenseStats?.PushApartActionsExecuted ?? 0;
            double cbRate = (cb - _prevContactCallbacks) / seconds;
            double arRate = (ar - _prevVoxelArbRaycasts) / seconds;
            double psRate = (ps - _prevPushApartExecuted) / seconds;
            _prevContactCallbacks = cb;
            _prevVoxelArbRaycasts = ar;
            _prevPushApartExecuted = ps;

            int gc0 = GC.CollectionCount(0);
            int gc1 = GC.CollectionCount(1);
            int gc2 = GC.CollectionCount(2);
            int dGc0 = _prevGc0 < 0 ? gc0 : gc0 - _prevGc0;
            int dGc1 = _prevGc1 < 0 ? gc1 : gc1 - _prevGc1;
            int dGc2 = _prevGc2 < 0 ? gc2 : gc2 - _prevGc2;
            string gcStr = string.Format(CultureInfo.InvariantCulture, "{0}/{1}/{2}", dGc0, dGc1, dGc2);
            _prevGc0 = gc0;
            _prevGc1 = gc1;
            _prevGc2 = gc2;
            double managedMb = GC.GetTotalMemory(false) / 1048576.0;

            DefenseStats?.UpdateRates(cbRate, arRate, psRate, dGc0, dGc1, dGc2, managedMb);

            string offendersStr = "";
            var offenders = Modules.GridDefender.GetActiveClangers(minRate: 10, maxResults: 2);
            if (offenders != null && offenders.Count > 0)
            {
                offendersStr = " | Clangers: " + string.Join(", ", System.Linq.Enumerable.Select(offenders, o => $"'{o.Name}' #{o.Id} ({o.Rate} clangs/s, push-apart: {Modules.GridDefender.DescribePushVerdict(o.Id, Config)})"));
            }

            Log.Info(LogSource, string.Format(CultureInfo.InvariantCulture,
                "[PhysOpt Heartbeat] Sim: {0} | Bodies: {1} Act, {2} Slp | Rovers: {3}/{4} Slp ({5} whl) | TOI: {6} Disc, {7} Cont | Def: {8} Blk ({9} PMW) | Fixes: {10} Invert, {11} Nudge | Hot: {12:F0} cb/s, {13:F1} ar/s, {14:F2} push/s | GC: {15} ({16:F0} MB){17}",
                speed, act, slp, parked, rovers, whl, disc, cont, blk, pmw, inv, sep, cbRate, arRate, psRate, gcStr, managedMb, offendersStr));
        }

        public override void Dispose()
        {
            _disposed = true;
            CostMeter?.StopNow("the plugin was unloaded");
            if (Torch?.Managers?.GetManager(typeof(ITorchSessionManager)) is ITorchSessionManager sessionMgr)
            {
                sessionMgr.SessionStateChanged -= OnSessionStateChanged;
            }

            MyEntities.OnEntityAdd -= OnEntityAdded;
            MyEntities.OnEntityRemove -= OnEntityRemoved;
            Log.FlushRepeats();

            IPhysicsOptimizer[] optimizers;
            lock (_optimizers)
            {
                optimizers = _optimizers.ToArray();
                _optimizers.Clear();
            }
            foreach (var optimizer in optimizers)
            {
                optimizer.Dispose();
            }

            base.Dispose();
            Instance = null;
        }

        private void OnSessionStateChanged(ITorchSession session, TorchSessionState newState)
        {
            if (newState == TorchSessionState.Unloading)
            {
                CostMeter?.StopNow("the world was unloaded");
                WaterTrim?.OnWorldUnloading();
                Modules.SleepWater.OnWorldUnloading();
                ConcealedHold?.OnWorldUnloading();
            }

            if (newState == TorchSessionState.Loaded)
            {
                ConcealedHold?.OnWorldLoaded();
            }

            // Torch raises Loading after Keen has already registered session components, so reset on Unloaded instead.
            if (newState == TorchSessionState.Unloaded)
            {
                ConcealedHold?.OnWorldUnloaded();
                Modules.VanillaTrim.ResetSessionStatus();
            }

            if (newState != TorchSessionState.Loaded)
            {
                Telemetry?.UpdateServerSimulationSpeed(0f);
            }
            DefenseStats?.NotifyAll();
        }

        /// <summary>
        /// Loads PhysicsOptimizer.cfg. A file that does not read cleanly never falls back to the defaults, which
        /// would silently turn features back on (GVK-Settings#916): a reload keeps the running settings, a startup
        /// runs with every feature off. The broken file is copied aside first, since any later change saves over it.
        /// Returns false if the file was broken.
        /// </summary>
        public bool LoadConfig()
        {
            var configPath = Path.Combine(StoragePath, "PhysicsOptimizer.cfg");
            bool fileExists = File.Exists(configPath);
            PhysicsOptimizerConfig parsed = null;
            Exception parseError = null;
            if (fileExists)
            {
                try
                {
                    using (var reader = File.OpenText(configPath))
                    {
                        parsed = new XmlSerializer(typeof(PhysicsOptimizerConfig)).Deserialize(reader) as PhysicsOptimizerConfig;
                    }
                }
                catch (Exception ex)
                {
                    parseError = ex;
                }
            }

            Persistent<PhysicsOptimizerConfig> previous = _config;
            ConfigLoadOutcome outcome = ConfigLoadRules.Decide(fileExists, parsed != null, previous?.Data != null);
            switch (outcome)
            {
                case ConfigLoadOutcome.UseFile:
                    ReplaceConfig(new Persistent<PhysicsOptimizerConfig>(configPath, parsed), previous);
                    ResetDebugOnlyDiagnostics();
                    Log.Info(LogSource, $"Loaded config from {configPath}");
                    break;

                case ConfigLoadOutcome.CreateDefaults:
                    ReplaceConfig(new Persistent<PhysicsOptimizerConfig>(configPath, new PhysicsOptimizerConfig()), previous);
                    TrySaveConfigFile("Could not write the default config file");
                    Log.Info(LogSource, $"Created default config at {configPath}");
                    break;

                case ConfigLoadOutcome.KeepCurrent:
                    string keptCopy = BackUpBrokenConfig(configPath);
                    // The running settings stay, but nothing may write them over the broken file: not a toggle, the
                    // settings screen, a change's auto-save, or Torch's save when the wrapper is finalized at shutdown
                    _configFileBroken = ConfigLoadRules.LocksFile(outcome);
                    RetireConfigWrapper(previous);
                    RaiseConfigChanged();
                    Log.Error(parseError, LogSource, $"Config file {configPath} is broken; kept the running settings and nothing is saved to it. Copy saved as {keptCopy ?? "(copy failed)"}. Fix the file, then run !phys reload.");
                    return false;

                case ConfigLoadOutcome.AllOff:
                    string copy = BackUpBrokenConfig(configPath);
                    // Never wrapped in a Persistent: nothing may write these settings to disk (see _unsavedConfig)
                    _unsavedConfig = CreateAllOffConfig();
                    _configFileBroken = ConfigLoadRules.LocksFile(outcome);
                    RaiseConfigChanged();
                    ApplyConfigToOptimizers();
                    Log.Error(parseError, LogSource, $"Config file {configPath} is broken; EVERY FEATURE IS OFF until it is fixed and nothing is saved to it. Copy saved as {copy ?? "(copy failed)"}. Fix the file, then run !phys reload.");
                    return false;
            }

            ApplyConfigToOptimizers();
            return true;
        }

        private void ReplaceConfig(Persistent<PhysicsOptimizerConfig> next, Persistent<PhysicsOptimizerConfig> previous)
        {
            lock (_configLock)
            {
                _config = next;
                _unsavedConfig = null;
                _configFileBroken = false;
            }
            // The replaced copy must not write old settings back later
            if (!ReferenceEquals(previous, next)) RetireConfigWrapper(previous);
            RaiseConfigChanged();
        }

        /// <summary>
        /// Stops a Persistent from ever writing PhysicsOptimizer.cfg again. Torch's Persistent saves 1 s after any
        /// settings change and again when disposed or finalized, and its handler and timer are private: so point it
        /// at a scratch file first, then Dispose unhooks the handler, stops the timer and makes its last save there.
        /// The settings object it held stays usable.
        /// </summary>
        private static void RetireConfigWrapper(Persistent<PhysicsOptimizerConfig> wrapper)
        {
            if (wrapper == null) return;
            string scratch = Path.Combine(Path.GetTempPath(), "PhysicsOptimizer-retired.cfg");
            wrapper.Path = scratch;
            wrapper.Dispose();
            GC.SuppressFinalize(wrapper);
            try
            {
                File.Delete(scratch);
            }
            catch (Exception)
            {
                // A scratch file left in the temp folder is harmless
            }
        }

        /// <summary>Every switch off, including the fixes that ignore the master switch.</summary>
        private static PhysicsOptimizerConfig CreateAllOffConfig()
        {
            return new PhysicsOptimizerConfig
            {
                Enabled = false,
                EnableColorPaletteGuard = false,
                EnableModUpdateCheckFix = false,
                EnableRefineryQueueTrim = false,
                EnableTimerTriggerLimit = false,
                EnableServerConversionRights = false
            };
        }

        private static string BackUpBrokenConfig(string configPath)
        {
            try
            {
                string copy = configPath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Copy(configPath, copy, overwrite: true);
                return copy;
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Could not copy the broken config file aside.");
                return null;
            }
        }

        private void TrySaveConfigFile(string failureMessage)
        {
            try
            {
                lock (_configLock)
                {
                    _config.Save();
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, failureMessage);
            }
        }

        /// <summary>
        /// Debug-only diagnostics never persist across restarts: verbose logging and both debug GPS
        /// marker draws are forced off on load, then written back so a stale config file cannot
        /// leave them running in normal play. Re-enabling at runtime lasts for that session only.
        /// </summary>
        private void ResetDebugOnlyDiagnostics()
        {
            PhysicsOptimizerConfig cfg = Config;
            if (cfg == null) return;

            if (!cfg.EnableDebugLogging && !cfg.EnableVoxelNormalArbitratorDebugDraw && !cfg.EnablePushApartDebugDraw) return;

            cfg.EnableDebugLogging = false;
            cfg.EnableVoxelNormalArbitratorDebugDraw = false;
            cfg.EnablePushApartDebugDraw = false;
            Log.Info(LogSource, "Debug-only diagnostics (verbose logging, push-apart and voxel-arbitrator debug GPS markers) reset to off.");

            try
            {
                lock (_configLock)
                {
                    _config.Save();
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, "Could not persist debug diagnostic defaults; runtime state is unaffected.");
            }
        }

        /// <summary>
        /// Hands the settings to every module on the game thread. Some act on the world at once (tree physics off, the
        /// voxel cutout switch), which the Torch UI's thread must never do: Save there raced Havok (audit H10).
        /// </summary>
        private void ApplyConfigToOptimizers()
        {
            if (GameThreadRouteHere() == GameThreadRoute.Inline)
            {
                ApplyConfigNow();
                return;
            }
            MySandboxGame.Static.Invoke(ApplyConfigNow, "PhysicsOptimizer.ApplyConfig");
        }

        /// <summary>Whether work from this thread must be queued for the game thread or can run here.</summary>
        public static GameThreadRoute GameThreadRouteHere()
        {
            var game = MySandboxGame.Static;
            return GameThreadRules.Route(
                gameExists: game?.UpdateThread != null,
                loopStopped: game != null && game.Exiting,
                onGameThread: game != null && Thread.CurrentThread == game.UpdateThread);
        }

        private void ApplyConfigNow()
        {
            IPhysicsOptimizer[] optimizers;
            lock (_optimizers)
            {
                if (_disposed) return;
                optimizers = _optimizers.ToArray();
            }
            foreach (var optimizer in optimizers)
            {
                if (_disposed) return;
                try
                {
                    optimizer.UpdateConfig(Config);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, LogSource, $"Could not apply settings to {optimizer.GetType().Name}.");
                }
            }
        }

        /// <summary>Saves the config file and applies it. Returns false if nothing was written (broken file or error).</summary>
        public bool SaveConfig()
        {
            if (ConfigFileBroken)
            {
                ApplyConfigToOptimizers();
                Log.Warn(LogSource, "Config file is broken: nothing is saved. Fix the file, then run !phys reload.");
                return false;
            }

            try
            {
                lock (_configLock)
                {
                    _config.Save();
                }

                ApplyConfigToOptimizers();

                Log.Info(LogSource, "Configuration saved successfully.");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Error saving configuration.");
                return false;
            }
        }

        public UserControl GetControl()
        {
            return _control ??= new PhysicsOptimizerControl(this);
        }
    }
}
