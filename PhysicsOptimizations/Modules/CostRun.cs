using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Havok;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using VRage;
using VRage.Game;
using VRage.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>Everything one server cost measurement collects. Game thread only.</summary>
    internal sealed class CostRun
    {
        /// <summary>Applying the hooks stalls a tick and new code compiles on first use, so the first second is thrown away.</summary>
        private const int WarmUpTicks = 60;
        private const double SlowTickMs = 1000.0 / 60.0;
        private const string Game = "Space Engineers";

        public readonly CostData Data = new() { ClockPerMs = Stopwatch.Frequency / 1000.0 };
        public readonly CostTally Tally = new();
        public readonly int GameThread = Thread.CurrentThread.ManagedThreadId;

        /// <summary>The physics part of the run, or null when it could not be hooked.</summary>
        public PhysicsRun Physics;

        private readonly Dictionary<Type, CostRow> _sessionRows = new();
        private readonly Dictionary<Type, CostRow> _logicRows = new();
        private readonly Dictionary<Assembly, string> _mods = new();
        private readonly Dictionary<string, GameTimer> _timers = new();
        private readonly int[] _collectionsBefore = new int[3];
        private readonly long _slowTick = (long)(SlowTickMs * Stopwatch.Frequency / 1000.0);

        private long _tickStart;
        private long _lastTickEnd;
        private long _longestGap;
        private int _warmUpLeft = WarmUpTicks;
        private bool _tickRan;
        private int _logicOffThread;
        private string _waterSwitches;

        /// <summary>Stopwatch time the measured part began, or 0 during the warm-up.</summary>
        public long MeasuringSince { get; private set; }

        public IEnumerable<Assembly> ModAssemblies => _mods.Keys;

        public CostRun()
        {
            MyScriptManager scripts = MyScriptManager.Static;
            if (scripts == null) return;
            foreach (KeyValuePair<MyModContext, HashSet<MyStringId>> mod in scripts.ScriptsPerMod)
            {
                string label = CostReport.ModLabel(mod.Key.ModName ?? mod.Key.ModId, mod.Key.ModItem.PublishedFileId, mod.Key.ModServiceName);
                if (mod.Key.ModName != null) Data.ModLabels[mod.Key.ModName] = label;
                foreach (MyStringId id in mod.Value)
                {
                    if (scripts.Scripts.TryGetValue(id, out Assembly assembly) && assembly != null) _mods[assembly] = label;
                }
            }
        }

        public string LabelOf(Assembly assembly)
        {
            if (_mods.TryGetValue(assembly, out string label)) return label;
            string name = assembly.GetName().Name;
            bool keen = name.StartsWith("Sandbox.", StringComparison.Ordinal) || name.StartsWith("SpaceEngineers", StringComparison.Ordinal) || name.StartsWith("VRage", StringComparison.Ordinal);
            return keen ? Game : "Torch plugin " + CostReport.Clean(name);
        }

        public CostRow SessionRow(Type type) => Row(_sessionRows, Data.Session, type);

        public CostRow LogicRow(Type type) => Row(_logicRows, Data.Logic, type);

        private CostRow Row(Dictionary<Type, CostRow> byType, List<CostRow> list, Type type)
        {
            if (byType.TryGetValue(type, out CostRow row)) return row;
            row = Tally.AddRow(LabelOf(type.Assembly), type.FullName);
            byType[type] = row;
            list.Add(row);
            return row;
        }

        /// <summary>Safe from any thread.</summary>
        public void CountLogicOffThread() => Interlocked.Increment(ref _logicOffThread);

        public void WorldUpdateStarts() => _tickStart = Stopwatch.GetTimestamp();

        public void WorldUpdateEnds()
        {
            if (_tickStart == 0) return;
            long now = Stopwatch.GetTimestamp();
            long took = now - _tickStart;
            _tickStart = 0;
            _tickRan = true;
            Tally.EndTick();
            Data.Water?.EndTick();

            if (_warmUpLeft > 0)
            {
                if (--_warmUpLeft == 0) StartMeasuring(now);
                return;
            }

            Data.Ticks++;
            Data.WorldUpdate += took;
            if (took > Data.WorstWorldUpdate) Data.WorstWorldUpdate = took;
            if (took > _slowTick) Data.SlowTicks++;
            _longestGap = Math.Max(_longestGap, now - _lastTickEnd);
            _lastTickEnd = now;
        }

        private void StartMeasuring(long now)
        {
            Tally.Clear();
            Data.Water?.Clear();
            _waterSwitches = WaterTrim.Describe();
            _timers.Clear();
            _logicOffThread = 0;
            Physics?.StartMeasuring();
            for (int i = 0; i < _collectionsBefore.Length; i++) _collectionsBefore[i] = GC.CollectionCount(i);
            MeasuringSince = _lastTickEnd = now;
        }

        /// <summary>
        /// Reads the game's own timers just before it commits and zeroes them, once a frame after the world update.
        /// Frames without a world update (a paused server) are left out.
        /// </summary>
        public void ReadGameTimers(Dictionary<string, MySimpleProfiler.MySimpleProfilingBlock> blocks, Func<object, int> tickTime)
        {
            if (!_tickRan) return;
            _tickRan = false;
            foreach (MySimpleProfiler.MySimpleProfilingBlock block in blocks.Values)
            {
                bool isMod = block.Type == MySimpleProfiler.ProfilingBlockType.MOD;
                if (!isMod && block.Type != MySimpleProfiler.ProfilingBlockType.BLOCK && block.Type != MySimpleProfiler.ProfilingBlockType.OTHER
                    && block.Type != MySimpleProfiler.ProfilingBlockType.INTERNAL) continue;

                int time = tickTime(block);
                if (time <= 0) continue;
                if (!_timers.TryGetValue(block.Name, out GameTimer timer)) _timers[block.Name] = timer = new GameTimer { Name = block.Name, IsMod = isMod };
                timer.Microseconds += time;
                if (time > timer.WorstMicroseconds) timer.WorstMicroseconds = time;
            }
        }

        /// <summary>Completes <see cref="Data"/>. Call once, after the hooks are gone.</summary>
        public void Finish(bool gameTimersRead)
        {
            Data.Finished = DateTime.Now;
            if (Data.Water != null)
            {
                string switches = WaterTrim.Describe();
                Data.WaterSwitches = switches == _waterSwitches ? switches : switches + " This changed during the run, so the Water Mod numbers are mixed.";
            }
            if (MeasuringSince == 0) Data.Ticks = 0;
            Data.Seconds = MeasuringSince == 0 ? 0 : (_lastTickEnd - MeasuringSince) / (double)Stopwatch.Frequency;
            if (Data.Ticks == 0) return;
            if (_timers.Count > 0) Data.GameTimers = _timers.Values.ToList();
            else if (gameTimersRead) Data.Notes.Add("The game's own timers recorded nothing, so there is no total per mod.");

            for (int i = 0; i < _collectionsBefore.Length; i++) Data.GarbageCollections[i] = GC.CollectionCount(i) - _collectionsBefore[i];
            Data.NanosecondsPerTiming = TimeTheTiming();
            if (_logicOffThread > 0)
                Data.Notes.Add(string.Format(CultureInfo.InvariantCulture, "{0:N0} block logic updates ran on worker threads and are not in these numbers.", _logicOffThread));
            double gap = _longestGap / (double)Stopwatch.Frequency;
            if (gap > 1)
                Data.Notes.Add(string.Format(CultureInfo.InvariantCulture, "The world stood still for {0:F1} s once, for example for a save or a pause. That lowers the sim speed above.", gap));
            DescribeWorld();
            Physics?.Finish(Data);
        }

        /// <summary>What one start and stop costs on this machine, so the report can state its own overhead.</summary>
        private static double TimeTheTiming()
        {
            const int rounds = 2000;
            var tally = new CostTally();
            var rows = new Dictionary<Type, CostRow> { [typeof(CostRun)] = tally.AddRow("", "") };
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < rounds; i++)
            {
                tally.Open(rows[typeof(CostRun)], rows, Stopwatch.GetTimestamp());
                tally.Close(rows, Stopwatch.GetTimestamp());
            }
            return (Stopwatch.GetTimestamp() - start) * 1e9 / Stopwatch.Frequency / rounds;
        }

        private void DescribeWorld()
        {
            try
            {
                int stations = 0, largeShips = 0, smallGrids = 0, characters = 0, floating = 0;
                long blocks = 0;
                foreach (var entity in MyEntities.GetEntities())
                {
                    if (entity is MyCubeGrid grid)
                    {
                        blocks += grid.BlocksCount;
                        WaterGridKind kind = WaterCheckRules.KindOf(grid.IsStatic, grid.GridSizeEnum == MyCubeSize.Large);
                        if (kind == WaterGridKind.Station) stations++;
                        else if (kind == WaterGridKind.LargeShip) largeShips++;
                        else smallGrids++;
                    }
                    else if (entity is MyCharacter) characters++;
                    else if (entity is MyFloatingObject) floating++;
                }
                World("{0:N0} grids: {1:N0} stations, {2:N0} large ships, {3:N0} small grids; {4:N0} blocks", stations + largeShips + smallGrids, stations, largeShips, smallGrids, blocks);
                World("{0:N0} characters, {1:N0} floating objects, {2:N0} players online, {3:N0} mods", characters, floating,
                    MySession.Static?.Players?.GetOnlinePlayerCount() ?? 0, MySession.Static?.Mods?.Count ?? 0);

                int clusters = 0, awake = 0;
                foreach (object world in MyPhysics.Clusters.GetList())
                {
                    if (world is not HkWorld havok) continue;
                    clusters++;
                    awake += havok.ActiveRigidBodies.Count;
                }
                World("{0:N0} physics clusters, {1:N0} moving bodies", clusters, awake);
                Data.Awake.AddRange(AwakeList.Take(PhysicsOptimizerPlugin.Instance?.RigidBodySleep).Lines(AwakeList.ListedGrids));
            }
            catch (Exception ex)
            {
                Data.Notes.Add("The world counts are incomplete: " + CostReport.Clean(ex.Message));
            }
        }

        private void World(string format, params object[] args) => Data.World.Add(string.Format(CultureInfo.InvariantCulture, format, args));

        /// <summary>Compiled read of a field that may be private. Reflection would be too slow for every grid on every tick.</summary>
        public static Func<object, T> Getter<T>(FieldInfo field)
        {
            if (typeof(T) != typeof(object) && field.FieldType != typeof(T)) throw new MissingFieldException($"{field.Name} is now a {field.FieldType.Name}");
            var read = new DynamicMethod("Read" + field.Name, typeof(T), new[] { typeof(object) }, typeof(CostRun).Module, true);
            ILGenerator il = read.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, field.DeclaringType);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            return (Func<object, T>)read.CreateDelegate(typeof(Func<object, T>));
        }
    }
}
