using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Torch;
using Torch.Managers.PatchManager;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRageMath;
using PhysicsOptimizer.Config;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Cuts what Water Mod (Workshop 2200451495) spends on grids its physics cannot move (stations, and grids no water can
    /// reach), and how often it goes through a ship's blocks. One prefix decides, per grid and tick, whether the mod's own
    /// update runs and whether that update may check the blocks. Doing the check itself is <see cref="WaterFastCheck"/>'s part.
    /// The patch exists only while a switch is on in a world with a Water Mod version it knows, and Water Mod's fields are
    /// always left as the mod itself could have set them, so taking the patch off restores it within 15 ticks.
    /// Game thread only: the mod updates its grids from its session component.
    /// </summary>
    public class WaterTrim : IPhysicsOptimizer
    {
        private const string LogSource = "WaterTrim";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static PatchManager _patches;
        private static PatchContext _ctx;
        private static bool _stations;
        private static bool _dryLand;
        private static bool _shipLimit;
        private static bool _halfRate;
        private static StationSchedule _schedule;
        private static Type _gridClass;
        private static readonly Dictionary<MyCubeGrid, StationPace> Paces = new();
        private static readonly Dictionary<MyCubeGrid, ShipPace> ShipPaces = new();
        private static readonly WaterLevel Level = new();
        private static Func<object, float> _weatherMultiplier;
        private static string _failure;

        // From the prefix to the suffix of one update
        private static int _ownInterval = -1;

        // Since the patch went on, and over the last second
        private static long _updates;
        private static long _skipped;
        private static long _requestsHeld;
        private static long _checksHalved;
        private long _updatesBefore;
        private long _skippedBefore;
        private long _requestsHeldBefore;
        private long _checksHalvedBefore;
        private int _sampleTicks;

        private PhysicsOptimizerPlugin _plugin;
        private bool _looked;
        private volatile string _status = "Not running.";
        private volatile string _shipLimitStatus = "Not running.";
        private volatile string _halfRateStatus = "Not running.";
        private volatile string _fastCheckStatus = "Not running.";

        public string Name => "Water Mod";
        public bool IsEnabled => AnyWanted(_plugin?.Config);
        public string StatusText => _status;
        public string ShipLimitStatusText => _shipLimitStatus;
        public string HalfRateStatusText => _halfRateStatus;
        public string FastCheckStatusText => _fastCheckStatus;

        /// <summary>The numbers in the status lines, for the Live Telemetry tab, taken once a second. -1 until the first.</summary>
        internal static double WantedPerTick { get; private set; } = -1;
        internal static double SkippedPerTick { get; private set; } = -1;
        internal static long HeldLastSecond { get; private set; } = -1;
        internal static long HeldTotal { get; private set; } = -1;
        internal static long HalvedLastSecond { get; private set; } = -1;
        internal static int LargeShips { get; private set; } = -1;

        /// <summary>For the cost report: the update that just ended was skipped.</summary>
        internal static bool LastSkipped { get; private set; }

        /// <summary>For the cost report: the update that just ended was given its station's scheduled check.</summary>
        internal static bool LastCheckDue { get; private set; }

        /// <summary>For the cost report: the update that just ended ran, but its block check was put off.</summary>
        internal static bool LastCheckHeld { get; private set; }

        private static bool Master(PhysicsOptimizerConfig cfg) => cfg != null && cfg.Enabled && cfg.EnablePhysicsOptimizations;
        private static bool StationsWanted(PhysicsOptimizerConfig cfg) => Master(cfg) && cfg.EnableWaterStationLimit;
        private static bool DryLandWanted(PhysicsOptimizerConfig cfg) => Master(cfg) && cfg.EnableWaterDryLandSkip;
        private static bool ShipLimitWanted(PhysicsOptimizerConfig cfg) => Master(cfg) && cfg.EnableWaterShipDamageLimit;
        private static bool HalfRateWanted(PhysicsOptimizerConfig cfg) => Master(cfg) && cfg.EnableWaterHalfRateShips;
        private static bool FastCheckWanted(PhysicsOptimizerConfig cfg) => Master(cfg) && cfg.EnableWaterFastCheck;
        private static bool AnyWanted(PhysicsOptimizerConfig cfg) => StationsWanted(cfg) || DryLandWanted(cfg) || ShipLimitWanted(cfg) || HalfRateWanted(cfg) || FastCheckWanted(cfg);

        /// <summary>What was in force, for the cost report.</summary>
        internal static string Describe()
        {
            if (_ctx == null) return "Physics Optimizer changes nothing here: its Water Mod switches are off or inactive.";
            return string.Format(CultureInfo.InvariantCulture, "Physics Optimizer: station block checks {0}, dry land skip {1}, ship damage check limit {2}, large ships at {3} rate, faster block check {4}.",
                _stations ? $"every {_schedule.IntervalTicks / StationSchedule.LightTicks} s" : "as Water Mod does them", _dryLand ? "on" : "off", _shipLimit ? "on" : "off", _halfRate ? "half" : "full", WaterFastCheck.IsOn ? "on" : "off");
        }

        public void Init(PhysicsOptimizerPlugin plugin) => _plugin = plugin;

        public static void Init(PatchManager patches) => _patches = patches;

        public void UpdateConfig(PhysicsOptimizerConfig config)
        {
        }

        public void OnEntityAdded(MyEntity entity)
        {
        }

        public void OnEntityRemoved(MyEntity entity)
        {
            if (entity is not MyCubeGrid grid) return;
            Paces.Remove(grid);
            ShipPaces.Remove(grid);
            WaterFastCheck.Forget(grid);
        }

        /// <summary>Every tick, between world updates, whatever the switches say.</summary>
        public void Update(ulong frameCounter)
        {
            PhysicsOptimizerConfig cfg = _plugin?.Config;
            Drive(cfg);
            _shipLimitStatus = SwitchStatus(ShipLimitWanted(cfg), _shipLimitStatus);
            _halfRateStatus = SwitchStatus(HalfRateWanted(cfg), _halfRateStatus);
            _fastCheckStatus = SwitchStatus(FastCheckWanted(cfg), WaterFastCheck.StatusText);
        }

        /// <summary>Keeps the numbers of the last second while the switch works.</summary>
        private static string SwitchStatus(bool wanted, string latest)
        {
            if (!wanted) return "Off.";
            if (_ctx == null) return "On, but Water Mod is not patched now: see the line above.";
            return latest.StartsWith("Active", StringComparison.Ordinal) || latest.StartsWith("Switched itself off", StringComparison.Ordinal) ? latest : "Active.";
        }

        private void Drive(PhysicsOptimizerConfig cfg)
        {
            bool wanted = AnyWanted(cfg);
            if (!wanted || MySession.Static?.Ready != true)
            {
                Release();
                _looked = false;
                _status = wanted ? "Waiting for a world." : "Off.";
                return;
            }

            if (!_looked)
            {
                _looked = true;
                Apply();
            }
            if (_ctx == null) return;
            if (_failure != null)
            {
                Release();
                _status = "Stopped after an error, Water Mod runs as normal: " + _failure;
                return;
            }

            if (_schedule?.IntervalTicks != cfg.WaterStationCheckSeconds * StationSchedule.LightTicks)
            {
                Paces.Clear();
                _schedule = new StationSchedule(cfg.WaterStationCheckSeconds);
            }
            _stations = StationsWanted(cfg);
            _dryLand = DryLandWanted(cfg);
            _shipLimit = ShipLimitWanted(cfg);
            _halfRate = HalfRateWanted(cfg);
            if (!_halfRate && ShipPaces.Count > 0) ShipPaces.Clear();
            WaterFastCheck.Drive(FastCheckWanted(cfg), _patches, _gridClass);
            Sample();
        }

        private void Sample()
        {
            if (++_sampleTicks < 60) return;
            WantedPerTick = (_updates - _updatesBefore) / (double)_sampleTicks;
            SkippedPerTick = (_skipped - _skippedBefore) / (double)_sampleTicks;
            HeldLastSecond = _requestsHeld - _requestsHeldBefore;
            HeldTotal = _requestsHeld;
            HalvedLastSecond = _checksHalved - _checksHalvedBefore;
            LargeShips = ShipPaces.Count;
            _status = string.Format(CultureInfo.InvariantCulture, "Active. Water Mod wanted {0:N0} grid updates per tick, {1:N0} of them were skipped.", WantedPerTick, SkippedPerTick);
            if (_shipLimit) _shipLimitStatus = string.Format(CultureInfo.InvariantCulture, "Active. Early checks put off: {0:N0} in the last second, {1:N0} in total.", HeldLastSecond, HeldTotal);
            if (_halfRate) _halfRateStatus = string.Format(CultureInfo.InvariantCulture, "Active. Large ships in or near water: {0:N0}. Scheduled checks skipped in the last second: {1:N0}.", LargeShips, HalvedLastSecond);
            _updatesBefore = _updates;
            _skippedBefore = _skipped;
            _requestsHeldBefore = _requestsHeld;
            _checksHalvedBefore = _checksHalved;
            _sampleTicks = 0;
        }

        /// <summary>The world is going away, and Water Mod's compiled code with it.</summary>
        public void OnWorldUnloading()
        {
            Release();
            _looked = false;
            _status = "Waiting for a world.";
        }

        public void Dispose()
        {
            Release();
            _plugin = null;
        }

        private void Apply()
        {
            Type type = null;
            PatchContext ctx = null;
            try
            {
                type = WaterModCode.FindGridClass(MyScriptManager.Static.Scripts.Values);
                if (type == null)
                {
                    _status = "Water Mod is not in this world, so nothing runs.";
                    return;
                }
                if (_patches == null) throw new InvalidOperationException("Torch's patch manager was not found");
                string found = WaterModCode.Fingerprint(type.Assembly);
                if (found != WaterModCode.KnownFingerprint)
                {
                    _status = $"Water Mod's code has changed (fingerprint {found}), so it is left alone. It needs a new Physics Optimizer version.";
                    Log.Warn(LogSource, _status);
                    return;
                }

                _weatherMultiplier = NestedGetter(type, "WaveModifier", "HeightMultiplier");
                Level.Bind(type.Assembly);
                ctx = _patches.AcquireContext();
                MethodInfo update = type.GetMethod("UpdateAfter1", Any | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                MethodRewritePattern pattern = CostHooks.Pattern(ctx, update, "Water Mod's UpdateAfter1");
                pattern.Prefixes.Add(typeof(WaterTrim).GetMethod(nameof(GridUpdateStarts), Any));
                pattern.Suffixes.Add(typeof(WaterTrim).GetMethod(nameof(GridUpdateEnds), Any));
                _patches.Commit();
                _ctx = ctx;
                _gridClass = type;
                _failure = null;
                _updates = _skipped = _updatesBefore = _skippedBefore = 0;
                _requestsHeld = _checksHalved = _requestsHeldBefore = _checksHalvedBefore = 0;
                _sampleTicks = 0;
                WantedPerTick = SkippedPerTick = -1;
                HeldLastSecond = HeldTotal = HalvedLastSecond = LargeShips = -1;
                _status = "Active.";
                Log.Info(LogSource, "Water Mod found and patched.");
            }
            catch (Exception ex)
            {
                _status = "Could not start, Water Mod runs as normal: " + ex.GetBaseException().Message;
                Log.Error(ex, LogSource, "Could not patch Water Mod; it runs as normal.");
                if (ctx != null) Free(ctx);
            }
        }

        private static void Release()
        {
            _stations = _dryLand = _shipLimit = _halfRate = false;
            _schedule = null;
            Paces.Clear();
            ShipPaces.Clear();
            Level.Forget();
            WaterFastCheck.Release();
            _gridClass = null;
            LastSkipped = LastCheckDue = LastCheckHeld = false;
            if (_ctx == null) return;
            Free(_ctx);
            _ctx = null;
            Log.Info(LogSource, "Water Mod patch taken off.");
        }

        private static void Free(PatchContext ctx)
        {
            try
            {
                _patches.FreeContext(ctx);
                _patches.Commit();
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not take the Water Mod patch off. It does nothing now, and a restart removes it.");
            }
        }

        /// <summary>
        /// Before WaterPhysicsComponentGrid.UpdateAfter1. False skips it. The __field_ parameters are the component's own
        /// fields: NeedsRecalculateBuoyancy asks for a block check, _nextRecalculate counts down to one, and
        /// _recalculateFrequency is what the countdown restarts from (15 for a station). FluidDepth is from the last update.
        /// </summary>
        private static bool GridUpdateStarts(MyGameLogicComponent __instance, MyCubeGrid __field_Grid, object __field_ClosestWater, double __field_FluidDepth, int __field__blocksUnderwater,
            ICollection __field__newBlockStates, ref bool __field_NeedsRecalculateBuoyancy, ref int __field__nextRecalculate, ref int __field__recalculateFrequency)
        {
            WaterModHooks.GridStart(__instance);
            LastSkipped = LastCheckDue = LastCheckHeld = false;
            _ownInterval = -1;
            // The concealed craft hold skips this update: leave its schedule and pending checks as they are
            if (__field_Grid != null && ConcealedHold.IsHeld(__field_Grid.EntityId))
            {
                LastSkipped = true;
                return true;
            }
            if (!_stations && !_dryLand && !_shipLimit && !_halfRate) return true;
            try
            {
                MyCubeGrid grid = __field_Grid;
                // Without physics (projections) Water Mod stops at once by itself
                if (grid == null || grid.Physics == null || grid.MarkedForClose || grid.Closed) return true;
                _updates++;
                long now = MySession.Static.GameplayFrameCounter;
                if (_stations && grid.IsStatic)
                {
                    if (!Paces.TryGetValue(grid, out StationPace pace)) Paces.Add(grid, pace = _schedule.Add(now));
                    // Blocks waiting to be switched on or off are only handled by a check
                    StationStep step = pace.Next(now, __field_NeedsRecalculateBuoyancy || __field__newBlockStates?.Count > 0);
                    if (step == StationStep.Skip) return Skip();
                    if (step == StationStep.Check)
                    {
                        LastCheckDue = !__field_NeedsRecalculateBuoyancy;
                        // Crush damage is dealt per check, times this interval plus one
                        _ownInterval = __field__recalculateFrequency;
                        __field__recalculateFrequency = pace.TicksCovered - 1;
                        __field__nextRecalculate = 1;
                    }
                    // Water Mod counts down before it looks, so a light update makes no block check
                    else if (__field__nextRecalculate < 2) __field__nextRecalculate = 2;
                    return true;
                }

                // A station that became a ship needs its lift on this very tick
                if (Paces.Count > 0 && Paces.Remove(grid))
                {
                    __field_NeedsRecalculateBuoyancy = true;
                    return true;
                }

                if (_dryLand && IsDry(__instance, grid, __field_ClosestWater, __field__blocksUnderwater, now) && !DryLandRules.IsRefresh(now, grid.EntityId)) return Skip();
                if (grid.IsStatic || !_shipLimit && !_halfRate) return true;

                // Water Mod counts down only while the grid's sphere reaches the water, and a request made in the air stands
                bool near = __field_ClosestWater != null && __field_FluidDepth < grid.PositionComp.WorldVolume.Radius;
                if (_halfRate && grid.GridSizeEnum == MyCubeSize.Large && grid.BlocksCount >= ShipRules.HalfRateBlocks)
                {
                    if (!near)
                    {
                        ShipPaces.Remove(grid);
                        return true;
                    }
                    if (!ShipPaces.TryGetValue(grid, out ShipPace ship)) ShipPaces.Add(grid, ship = new ShipPace());
                    switch (ship.Next(__field_NeedsRecalculateBuoyancy, __field__nextRecalculate, _shipLimit))
                    {
                        case ShipStep.HoldRequest:
                            HoldRequest(ref __field_NeedsRecalculateBuoyancy);
                            break;
                        case ShipStep.Wait:
                            _checksHalved++;
                            LastCheckHeld = true;
                            // Counted down once in this update, so the second interval is as long as the first
                            __field__nextRecalculate = __field__recalculateFrequency + 1;
                            break;
                        case ShipStep.LateCheck:
                            // As much crush damage as the two checks it stands for
                            _ownInterval = __field__recalculateFrequency;
                            __field__recalculateFrequency = 2 * _ownInterval + 1;
                            break;
                    }
                }
                else if (_shipLimit && near && ShipRules.IsEarly(__field_NeedsRecalculateBuoyancy, __field__nextRecalculate)) HoldRequest(ref __field_NeedsRecalculateBuoyancy);
            }
            catch (Exception ex)
            {
                _stations = _dryLand = _shipLimit = _halfRate = false;
                _failure = ex.Message;
                Log.Error(ex, LogSource, "The Water Mod patch failed and is taken off.");
            }
            return true;
        }

        /// <summary>Water Mod marks its block list as changed on its own, so the scheduled check still sees every loss.</summary>
        private static void HoldRequest(ref bool needsRecalculateBuoyancy)
        {
            needsRecalculateBuoyancy = false;
            _requestsHeld++;
            LastCheckHeld = true;
        }

        private static bool Skip()
        {
            _skipped++;
            LastSkipped = true;
            return false;
        }

        /// <summary>After WaterPhysicsComponentGrid.UpdateAfter1: puts the grid's own interval back when a check stood for more ticks.</summary>
        private static void GridUpdateEnds(MyGameLogicComponent __instance, ref int __field__nextRecalculate, ref int __field__recalculateFrequency)
        {
            WaterFastCheck.UpdateEnds(__instance);
            if (_ownInterval < 0) return;
            __field__recalculateFrequency = _ownInterval;
            if (__field__nextRecalculate > _ownInterval) __field__nextRecalculate = _ownInterval;
            _ownInterval = -1;
        }

        /// <summary>
        /// Read afresh every tick, so a grid that drives, falls or jumps to the sea gets its updates back on the tick it
        /// comes within reach of the highest wave.
        /// </summary>
        private static bool IsDry(MyGameLogicComponent component, MyCubeGrid grid, object water, int blocksUnderwater, long now)
        {
            if (water == null || !Level.Read(water, now)) return false;
            double highest = Level.Highest(_weatherMultiplier(component));

            BoundingSphereD volume = grid.PositionComp.WorldVolume;
            Vector3D up = volume.Center - Level.Centre;
            double height = up.Length();
            // Water Mod makes no block check here either
            if (DryLandRules.IsAbove(height, volume.Radius, highest)) return true;

            // Closer, it does. The last one must have seen every block dry, or blocks it switched off would stay off.
            if (blocksUnderwater != 0 || !DryLandRules.IsAbove(height, 0, highest)) return false;
            up /= height;
            Vector3 half = grid.PositionComp.LocalAABB.HalfExtents;
            ref readonly MatrixD matrix = ref grid.PositionComp.WorldMatrixRef;
            double reach = Math.Abs(up.Dot(matrix.Right)) * half.X + Math.Abs(up.Dot(matrix.Up)) * half.Y + Math.Abs(up.Dot(matrix.Backward)) * half.Z;
            return DryLandRules.IsAbove(height, reach, highest);
        }

        private static FieldInfo Field(Type type, string name) =>
            type.GetField(name, Any) ?? throw new MissingFieldException($"this version has no {type.Name}.{name}");

        /// <summary>Compiled read of a float inside a struct field.</summary>
        private static Func<object, float> NestedGetter(Type type, string outer, string inner)
        {
            FieldInfo first = Field(type, outer);
            FieldInfo second = Field(first.FieldType, inner);
            if (second.FieldType != typeof(float)) throw new MissingFieldException($"{inner} is now a {second.FieldType.Name}");
            var read = new DynamicMethod("Read" + inner, typeof(float), new[] { typeof(object) }, typeof(WaterTrim).Module, true);
            ILGenerator il = read.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, type);
            il.Emit(OpCodes.Ldflda, first);
            il.Emit(OpCodes.Ldfld, second);
            il.Emit(OpCodes.Ret);
            return (Func<object, float>)read.CreateDelegate(typeof(Func<object, float>));
        }

        /// <summary>One planet's water, read once per tick. An admin can change its settings at any time.</summary>
        private sealed class WaterLevel
        {
            private Func<object, double> _radius;
            private Func<object, MatrixD> _matrix;
            private Func<object, object> _settings;
            private Func<object, object> _volumetrics;
            private Func<object, float> _waveHeight;
            private Func<object, float> _tideHeight;

            private object _water;
            private long _tick;
            private bool _usable;
            private double _radiusNow;
            private double _waveNow;
            private double _tideNow;

            public Vector3D Centre { get; private set; }

            public void Bind(Assembly mod)
            {
                Type water = mod.GetType("Jakaria.Components.WaterComponent", true);
                Type settings = mod.GetType("Jakaria.WaterSettings", true);
                _radius = CostRun.Getter<double>(Field(water, "Radius"));
                _matrix = CostRun.Getter<MatrixD>(Field(water, "WorldMatrix"));
                _settings = CostRun.Getter<object>(Field(water, "Settings"));
                _volumetrics = CostRun.Getter<object>(Field(water, "Volumetrics"));
                _waveHeight = CostRun.Getter<float>(Field(settings, "WaveHeight"));
                _tideHeight = CostRun.Getter<float>(Field(settings, "TideHeight"));
            }

            /// <summary>False when the water has no fixed level: Water Mod's flowing water, unused as of 3.25.</summary>
            public bool Read(object water, long tick)
            {
                if (ReferenceEquals(water, _water) && tick == _tick) return _usable;
                _water = water;
                _tick = tick;
                object settings = _settings(water);
                _usable = settings != null && _volumetrics(water) == null;
                if (!_usable) return false;
                _radiusNow = _radius(water);
                _waveNow = _waveHeight(settings);
                _tideNow = _tideHeight(settings);
                Centre = _matrix(water).Translation;
                return true;
            }

            public double Highest(float weatherMultiplier) => DryLandRules.HighestWater(_radiusNow, _waveNow, weatherMultiplier, _tideNow);

            public void Forget() => _water = null;
        }
    }
}
