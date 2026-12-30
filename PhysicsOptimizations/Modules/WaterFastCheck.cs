using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using Torch.Managers.PatchManager;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRageMath;
using IMyFunctionalBlock = Sandbox.ModAPI.IMyFunctionalBlock;
using IMyGasTank = Sandbox.ModAPI.IMyGasTank;
using PhysicsOptimizer.Utils;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Does Water Mod's block check in its place, with the same results in less time. Water Mod works out the waves at every
    /// block; here only the blocks near the waterline get that, since the rest are above every wave or below every trough.
    ///
    /// Water Mod's grid update first runs its base update (position, gravity, depth), then counts down to a check. The patch
    /// sits at the end of the base update: when a check is due it does it, writes the results into Water Mod's fields and
    /// moves the countdown on, so Water Mod goes straight to applying the forces. <see cref="WaterTrim"/> decides earlier in
    /// the same update when a check is due.
    ///
    /// Water Mod's own check stays the reference. It still does the first check of every grid and one more every
    /// <see cref="CompareEveryTicks"/> ticks, and any difference switches this off. All results are worked out before the
    /// first one is written, so an error on the way leaves the check to Water Mod. Game thread only.
    /// </summary>
    internal static class WaterFastCheck
    {
        private const string LogSource = "WaterFastCheck";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const int CompareEveryTicks = 600;
        private const int SeaPoints = 400;

        // Water Mod's own numbers, part of the fingerprint
        private const float RoomLiftLarge = 0.35f;
        private const float RoomLiftSmall = 1f;
        private const int ImpactSpeed = 35;
        private const int ImpactDamage = 50;

#pragma warning disable CS0649 // FieldMap fills these by name
        /// <summary>Water Mod's fields of one grid.</summary>
        private sealed class Component
        {
            public MyCubeGrid Grid;
            public object Water;
            public object Render;
            public object Damage;
            public bool Simulates;
            public bool Asked;
            public bool RoomsOutdated;
            public bool UsesRooms;
            public bool ListOutdated;
            public int Interval;
            public object[] List;
            public IDictionary Blocks;
            public IList Switches;
            public List<Vector3I> RoomCells;
            public double Depth;
            public float Pressure;
            public float DensityRatio;
            public float WeatherMultiplier;
            public Vector3 FluidVelocity;
            public Vector3 Gravity;
            public Vector3 GravityDirection;

            // Only read to compare
            public int Under;
            public double Displacement;
            public Vector3 CentreLocal;
            public Vector3 Force;
            public Vector3 Min;
            public Vector3 Max;
            public float Share;
            public float Drag;
        }

        /// <summary>Water Mod's fields of one planet's water.</summary>
        private sealed class Water
        {
            public object Settings;
            public object Volumetrics;
            public MatrixD ToLocal;
            public float Density;
            public float Buoyancy;
            public float CrushDamage;
        }

        /// <summary>What a check leaves in Water Mod's fields.</summary>
        private sealed class Outcome
        {
            public object[] List;
            public bool ListOutdated;
            public bool Asked;
            public int Countdown;
            public int Under;
            public double Displacement;
            public Vector3D Centre;
            public Vector3 CentreLocal;
            public Vector3 Force;
            public Vector3 Min;
            public Vector3 Max;
            public float Share;
            public float Drag;
        }

        /// <summary>The part of Water Mod's record of a block that changes, and what decides it.</summary>
        private sealed class BlockState
        {
            public bool Now;
            public bool Before;
            public bool? Correct;
            public bool WorksUnder;
            public bool WorksAbove;
            public float WorksToPressure;
        }

        private sealed class BlockFacts
        {
            public IMySlimBlock Block;
            public double Volume;
            public float MaxPressure;
            public bool Pressurized;
            public bool Now;
            public bool Before;
        }

        private sealed class Queued
        {
            public IMyFunctionalBlock Block;
            public bool Enabled;
        }

        private sealed class QueuedDamage
        {
            public IMySlimBlock Block;
            public float Damage;
        }

#pragma warning restore CS0649

        /// <summary>One block, with all a check needs side by side in memory.</summary>
        private struct Entry
        {
            public Vector3 Cell;
            public bool Under;
            public bool Pressurized;
            public float MaxPressure;
            public Vector3D Middle;
            public double Volume;
            public MySlimBlock Block;
            public IMyGasTank Tank;
        }

        /// <summary>One grid's blocks, kept until the grid gains or loses one.</summary>
        private sealed class GridBlocks
        {
            public object[] List;
            public Entry[] Entries = Array.Empty<Entry>();
            public int Count;
            public Vector3 Min;
            public Vector3 Max;
            public float LeastPressure;

            /// <summary>Blocks whose "under water" Water Mod guessed when they were placed.</summary>
            public readonly List<int> Guessed = new();

            /// <summary>Water Mod did a check that was not followed here.</summary>
            public bool Stale = true;
            public bool Compared;

            public List<Vector3I> RoomList;
            public int RoomVersion = -1;
            public Vector3 RoomMin;
            public Vector3 RoomMax;
            public HashSet<Vector3I> RoomCells;
        }

        private struct Change
        {
            public int Index;
            public bool Under;
            public bool? Correct;
        }

        private static PatchManager _patches;
        private static PatchContext _ctx;
        private static Type _gridClass;
        private static bool _on;
        private static bool _tried;
        private static string _failure;

        private static Action<object, Component> _read;
        private static Action<Outcome, object> _write;
        private static Action<Outcome, object> _ask;
        private static Action<object, Water> _readWater;
        private static Action<object, WaterSea> _readSea;
        private static Action<object, BlockFacts> _readFacts;
        private static Action<object, BlockState> _readState;
        private static Action<BlockState, object> _writeState;
        private static Action<object, Queued> _readQueued;
        private static Action<object, QueuedDamage> _readDamage;
        private static Func<object, int> _listVersion;
        private static FieldInfo _damageQueue;
        private static MethodInfo _doDamage;
        private static FieldInfo _waveModifier;
        private static object _damageTarget;
        private static Action<IMySlimBlock, float> _damage;

        private static readonly Dictionary<MyCubeGrid, GridBlocks> Grids = new();
        private static readonly HashSet<object> KnownSeas = new();
        private static readonly Component Now = new();
        private static readonly Water Liquid = new();
        private static readonly WaterSea Sea = new();
        private static readonly Outcome Result = new();
        private static readonly BlockState State = new();
        private static readonly BlockFacts Facts = new();
        private static readonly List<Change> Changes = new();
        private static readonly List<KeyValuePair<IMyFunctionalBlock, bool>> Switches = new();
        private static readonly List<KeyValuePair<IMySlimBlock, float>> Damages = new();

        // From the base update to the end of the grid's update, when Water Mod does the check itself
        private static GridBlocks _pending;
        private static int _damagesBefore;
        private static long _lastCompared;

        private static long _checks;
        private static long _blocks;
        private static long _compared;
        private static long _left;
        private static long _leftBefore;
        private static long _checksBefore;
        private static long _blocksBefore;
        private static int _sampleTicks;

        public static string StatusText { get; private set; } = "Not running.";

        public static bool IsOn => _on;

        /// <summary>The numbers in the status line, for the Live Telemetry tab, taken once a second. -1 until the first.</summary>
        internal static long ChecksLastSecond { get; private set; } = -1;
        internal static long BlocksLastSecond { get; private set; } = -1;
        internal static long LeftLastSecond { get; private set; } = -1;
        internal static long Compared => _compared;

        /// <summary>Every tick, while Water Mod is patched.</summary>
        public static void Drive(bool wanted, PatchManager patches, Type gridClass)
        {
            if (!wanted)
            {
                Release();
                return;
            }
            if (!_tried)
            {
                _tried = true;
                Apply(patches, gridClass);
            }
            if (_failure != null)
            {
                TakeOff();
                StatusText = "Switched itself off, Water Mod does its own checks: " + _failure;
                return;
            }
            if (++_sampleTicks < 60) return;
            _sampleTicks = 0;
            ChecksLastSecond = _checks - _checksBefore;
            BlocksLastSecond = _blocks - _blocksBefore;
            LeftLastSecond = _left - _leftBefore;
            StatusText = string.Format(CultureInfo.InvariantCulture, "Active. Checks done in the last second: {0:N0} ({1:N0} blocks). Compared with Water Mod's own: {2:N0}, all the same.{3}",
                ChecksLastSecond, BlocksLastSecond, _compared, LeftLastSecond == 0 ? "" : $" Left to Water Mod: {LeftLastSecond}.");
            _leftBefore = _left;
            _checksBefore = _checks;
            _blocksBefore = _blocks;
        }

        public static void Release()
        {
            TakeOff();
            _tried = false;
            _failure = null;
            StatusText = "Off.";
        }

        public static void Forget(MyCubeGrid grid) => Grids.Remove(grid);

        private static void Apply(PatchManager patches, Type gridClass)
        {
            PatchContext ctx = null;
            try
            {
                string found = WaterModCode.FastCheckFingerprint(gridClass.Assembly);
                if (found != WaterModCode.KnownFastCheckFingerprint) throw new InvalidOperationException($"Water Mod's block check has changed (fingerprint {found}). It needs a new Physics Optimizer version");
                Bind(gridClass);
                ctx = patches.AcquireContext();
                MethodInfo update = gridClass.BaseType?.GetMethod("UpdateAfter1", Any | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                CostHooks.Pattern(ctx, update, "Water Mod's base update").Suffixes.Add(typeof(WaterFastCheck).GetMethod(nameof(BaseUpdateEnds), Any));
                patches.Commit();
                _patches = patches;
                _ctx = ctx;
                _checks = _blocks = _compared = _checksBefore = _blocksBefore = _lastCompared = _left = _leftBefore = 0;
                ChecksLastSecond = BlocksLastSecond = LeftLastSecond = -1;
                _sampleTicks = 0;
                _on = true;
                StatusText = "Active.";
                Log.Info(LogSource, "Faster block check on.");
            }
            catch (Exception ex)
            {
                _failure = ex.GetBaseException().Message;
                Log.Error(ex, LogSource, "The faster block check could not start; Water Mod does its own.");
                if (ctx != null) Free(patches, ctx);
            }
        }

        private static void TakeOff()
        {
            _on = false;
            _pending = null;
            _damageTarget = null;
            _damage = null;
            Grids.Clear();
            KnownSeas.Clear();
            Clear();
            if (_ctx == null) return;
            Free(_patches, _ctx);
            _ctx = null;
            Log.Info(LogSource, "Faster block check off.");
        }

        private static void Free(PatchManager patches, PatchContext ctx)
        {
            try
            {
                patches.FreeContext(ctx);
                patches.Commit();
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Could not take the patch off. It does nothing now, and a restart removes it.");
            }
        }

        private static void Stop(string why)
        {
            _on = false;
            _failure = why;
            _pending = null;
            Log.Error(LogSource, "The faster block check switched itself off, Water Mod does its own: " + why);
        }

        /// <summary>Ties the fields here to Water Mod's. Throws when one is missing or has another type.</summary>
        internal static void Bind(Type gridClass)
        {
            Type component = gridClass;
            Type water = FieldMap.Field(component, "ClosestWater").FieldType;
            Type data = FieldMap.Field(component, "_blockVolumes").FieldType.GetElementType();
            Type damage = FieldMap.Field(component, "_damageComponent").FieldType;
            _gridClass = gridClass;
            _read = FieldMap.Reader<Component>(component, "Grid", "Water=ClosestWater", "Render=_renderComponent", "Damage=_damageComponent", "Simulates=SimulatePhysics",
                "Asked=NeedsRecalculateBuoyancy", "RoomsOutdated=_needsRecalculateAirtightness", "UsesRooms=_useAirtightness", "ListOutdated=_rebuildVolumesArray",
                "Interval=_recalculateFrequency", "List=_blockVolumes", "Blocks=_blockVolumesRaw", "Switches=_newBlockStates", "RoomCells=_airtightBlocks", "Depth=FluidDepth",
                "Pressure=FluidPressure", "DensityRatio=_waterDensityMultiplier", "WeatherMultiplier=WaveModifier.HeightMultiplier", "FluidVelocity", "Gravity=_gravity",
                "GravityDirection=_gravityDirection", "Under=_blocksUnderwater", "Displacement=_displacement", "CentreLocal=CenterOfBuoyancyLocal", "Force=BuoyancyForce",
                "Min=_minExtent", "Max=_maxExtent", "Share=PercentUnderwater", "Drag=_dragOptimizer");
            _write = FieldMap.Writer<Outcome>(component, "List=_blockVolumes", "ListOutdated=_rebuildVolumesArray", "Asked=NeedsRecalculateBuoyancy", "Countdown=_nextRecalculate",
                "Under=_blocksUnderwater", "Displacement=_displacement", "Centre=CenterOfBuoyancy", "CentreLocal=CenterOfBuoyancyLocal", "Force=BuoyancyForce", "Min=_minExtent",
                "Max=_maxExtent", "Share=PercentUnderwater", "Drag=_dragOptimizer");
            _ask = FieldMap.Writer<Outcome>(component, "Asked=NeedsRecalculateBuoyancy");
            _readWater = FieldMap.Reader<Water>(water, "Settings", "Volumetrics", "ToLocal=WorldMatrixInv", "Density=Settings.Material.Density", "Buoyancy=Settings.Buoyancy", "CrushDamage=Settings.CrushDamage");
            _readSea = FieldMap.Reader<WaterSea>(water, "Radius", "WaveTimer", "WaveHeight=Settings.WaveHeight", "WaveScale=Settings.WaveScale", "TideHeight=Settings.TideHeight",
                "TideX=TideDirection.X", "TideY=TideDirection.Y", "TideZ=TideDirection.Z");
            _readFacts = FieldMap.Reader<BlockFacts>(data, "Block", "Volume", "MaxPressure=Config.MaximumPressure", "Pressurized=Config.IsPressurized", "Now=CurrentlyUnderwater", "Before=PreviousUnderwater");
            _readState = FieldMap.Reader<BlockState>(data, "Now=CurrentlyUnderwater", "Before=PreviousUnderwater", "Correct=CorrectState", "WorksUnder=Config.FunctionalUnderWater",
                "WorksAbove=Config.FunctionalAboveWater", "WorksToPressure=Config.MaxFunctionalPressure");
            _writeState = FieldMap.Writer<BlockState>(data, "Now=CurrentlyUnderwater", "Before=PreviousUnderwater", "Correct=CorrectState");
            _readQueued = FieldMap.Reader<Queued>(FieldMap.Field(component, "_newBlockStates").FieldType.GetGenericArguments()[0], "Block", "Enabled");
            _damageQueue = FieldMap.Field(damage, "_damageQueue");
            _readDamage = FieldMap.Reader<QueuedDamage>(_damageQueue.FieldType.GetGenericArguments()[0], "Block", "Damage");
            _doDamage = damage.GetMethod("DoDamage", new[] { typeof(IMySlimBlock), typeof(float) }) ?? throw new MissingMethodException("this version has no DoDamage");
            _waveModifier = FieldMap.Field(component, "WaveModifier");
            _listVersion = CostRun.Getter<int>(FieldMap.Field(typeof(List<Vector3I>), "_version"));
        }

        /// <summary>
        /// After WaterPhysicsComponentBase.UpdateAfter1, which characters and loose items run as well. The conditions are
        /// the ones Water Mod checks next. Whatever this can't do is left to Water Mod.
        /// </summary>
        private static void BaseUpdateEnds(MyGameLogicComponent __instance, bool __field_NeedsRecalculateBuoyancy, int __field__nextRecalculate)
        {
            if (!_on || !__field_NeedsRecalculateBuoyancy && __field__nextRecalculate > 1 || __instance.GetType() != _gridClass) return;
            _pending = null;
            GridBlocks blocks = null;
            try
            {
                _read(__instance, Now);
                MyCubeGrid grid = Now.Grid;
                if (grid?.Physics == null || Now.Water == null || !grid.InScene || grid.MarkedForClose || !(Now.Depth < grid.PositionComp.WorldVolume.Radius)) return;

                if (!Grids.TryGetValue(grid, out blocks)) Grids.Add(grid, blocks = new GridBlocks());
                if (!TryCount(__instance, blocks))
                {
                    blocks.Stale = true;
                    _left++;
                    return;
                }

                long now = MySession.Static.GameplayFrameCounter;
                if (!blocks.Compared || now - _lastCompared >= CompareEveryTicks)
                {
                    _lastCompared = now;
                    _damagesBefore = Now.Damage == null ? 0 : ((IList)_damageQueue.GetValue(Now.Damage)).Count;
                    _pending = blocks;
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "The faster block check failed before it changed anything.");
                Stop(ex.Message);
                return;
            }
            Commit(__instance, blocks);
        }

        private static bool TryCount(object component, GridBlocks blocks)
        {
            if (!CanCheck() || !TestSea(component)) return false;
            Prepare(blocks);
            return Count(blocks);
        }

        /// <summary>The cases of a running server. A client's effects, flowing water and grids without lift stay with Water Mod.</summary>
        private static bool CanCheck()
        {
            if (Now.Render != null || !Now.Simulates || Now.RoomsOutdated || Now.Interval < 1 || Now.List == null && !Now.ListOutdated || Now.Blocks == null || Now.Switches == null) return false;
            _readWater(Now.Water, Liquid);
            if (Liquid.Volumetrics != null) return false;
            _readSea(Now.Water, Sea);
            Sea.WeatherMultiplier = Now.WeatherMultiplier;
            return true;
        }

        /// <summary>On the first check in a planet's sea: is the water as deep here as Water Mod says, at points around the surface?</summary>
        private static bool TestSea(object component)
        {
            if (KnownSeas.Contains(Now.Water)) return true;
            object wave = _waveModifier.GetValue(component);
            Type type = Now.Water.GetType();
            MethodInfo depth = type.GetMethod("GetDepthGlobal", Any) ?? throw new MissingMethodException("this version has no GetDepthGlobal");
            MethodInfo squared = type.GetMethod("GetDepthSquaredGlobal", Any) ?? throw new MissingMethodException("this version has no GetDepthSquaredGlobal");
            MatrixD toWorld = MatrixD.Invert(Liquid.ToLocal);
            Vector3D here = Vector3D.Transform(Now.Grid.PositionComp.WorldVolume.Center, ref Liquid.ToLocal);
            var random = new Random(1);
            for (int i = 0; i < SeaPoints; i++)
            {
                var direction = new Vector3D(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5);
                if (i % 2 == 0) direction = here + direction * 1000;
                Vector3D local = Vector3D.Normalize(direction) * (Sea.Radius + (random.NextDouble() * 2 - 1) * (Math.Abs(Sea.WaveHeight * Sea.WeatherMultiplier) + Math.Abs(Sea.TideHeight) + 3));
                Vector3D world = Vector3D.Transform(local, ref toWorld);
                Vector3D point = Vector3D.Transform(world, ref Liquid.ToLocal);
                double theirs = (double)depth.Invoke(Now.Water, new[] { world, wave });
                double ours = Sea.Depth(point.X, point.Y, point.Z);
                double theirSquare = (double)squared.Invoke(Now.Water, new[] { world, wave });
                double ourSquare = Sea.DepthSquared(point.X, point.Y, point.Z);
                if (Math.Abs(theirs - ours) <= 1e-6 && Math.Abs(theirSquare - ourSquare) <= 1e-6 * Sea.Radius) continue;
                Stop(string.Format(CultureInfo.InvariantCulture, "the sea is {0} m deep at a test point where Water Mod says {1} m", -ours, -theirs));
                return false;
            }
            KnownSeas.Add(Now.Water);
            return true;
        }

        /// <summary>Brings the grid's block list up to date. Changes nothing in Water Mod.</summary>
        private static void Prepare(GridBlocks blocks)
        {
            object[] list = Now.List;
            if (Now.ListOutdated)
            {
                ICollection values = Now.Blocks.Values;
                list = (object[])Array.CreateInstance(FieldMap.Field(_gridClass, "_blockVolumes").FieldType.GetElementType(), values.Count);
                values.CopyTo(list, 0);
            }
            else if (!blocks.Stale && ReferenceEquals(list, blocks.List)) return;

            object[] oldList = blocks.List;
            int oldCount = blocks.Stale ? 0 : blocks.Count;
            Entry[] old = blocks.Entries;
            Entry[] entries = old.Length >= list.Length && old.Length <= list.Length * 2 + 16 ? old : new Entry[list.Length];
            blocks.Guessed.Clear();
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            float leastPressure = float.MaxValue;
            // Lost blocks leave the others in order, so what is known moves up. Copying within one array is safe while the read place is ahead.
            int from = 0;
            for (int i = 0; i < list.Length; i++)
            {
                int same = from < i && ReferenceEquals(entries, old) ? -1 : Find(list[i], oldList, from, oldCount);
                if (same >= 0)
                {
                    entries[i] = old[same];
                    from = same + 1;
                }
                else entries[i] = Describe(list[i], i, blocks.Guessed);

                ref readonly Entry entry = ref entries[i];
                min = Vector3.Min(min, entry.Cell);
                max = Vector3.Max(max, entry.Cell);
                if (entry.MaxPressure < leastPressure) leastPressure = entry.MaxPressure;
            }
            // Blocks that are gone must not be kept in memory
            if (entries.Length > list.Length) Array.Clear(entries, list.Length, entries.Length - list.Length);
            blocks.List = list;
            blocks.Entries = entries;
            blocks.Count = list.Length;
            blocks.Min = min;
            blocks.Max = max;
            blocks.LeastPressure = leastPressure;
            blocks.Stale = false;
        }

        /// <summary>Looks a few places ahead: between two checks a grid seldom loses many neighbours in the list at once.</summary>
        private static int Find(object data, object[] list, int from, int count)
        {
            int end = Math.Min(count, from + 32);
            for (int i = from; i < end; i++)
                if (ReferenceEquals(list[i], data)) return i;
            return -1;
        }

        private static Entry Describe(object data, int index, List<int> guessed)
        {
            _readFacts(data, Facts);
            var block = (MySlimBlock)Facts.Block;
            if (Facts.Now != Facts.Before) guessed.Add(index);
            return new Entry
            {
                Block = block,
                Cell = block.Position,
                Middle = (Vector3D)(block.Min + block.Max) / 2.0,
                Volume = Facts.Volume,
                MaxPressure = Facts.MaxPressure,
                Pressurized = Facts.Pressurized,
                Under = Facts.Before,
                Tank = block.FatBlock as IMyGasTank
            };
        }

        private static void Clear()
        {
            Changes.Clear();
            Switches.Clear();
            Damages.Clear();
        }

        /// <summary>Works out the whole check into <see cref="Result"/> and the lists, and writes nothing. False when it is not for here.</summary>
        private static bool Count(GridBlocks blocks)
        {
            Clear();
            MyCubeGrid grid = Now.Grid;
            float size = grid.GridSize;
            MatrixD world = grid.PositionComp.WorldMatrixRef;
            if (blocks.Count == 0 || !TryLimits(blocks.Min, blocks.Max, size, ref world, out double dry, out double lowest)) return false;
            double deep = lowest - size;
            double dryFrom = dry * dry;
            double fullTo = deep * deep;

            Vector3D origin = ToSea(Vector3.Zero, size, ref world, out _);
            Vector3D stepX = ToSea(Vector3.Right, size, ref world, out _) - origin;
            Vector3D stepY = ToSea(Vector3.Up, size, ref world, out _) - origin;
            Vector3D stepZ = ToSea(Vector3.Backward, size, ref world, out _) - origin;

            // Rarely true: solid blocks hold until hundreds of metres
            bool canCrush = Now.Damage != null && Now.Pressure >= blocks.LeastPressure;
            bool hasRooms = Now.UsesRooms && Now.RoomCells != null && Now.RoomCells.Count > 0;
            if (hasRooms || canCrush) ReadRooms(blocks);
            float crushDamage = Liquid.CrushDamage * (Now.Interval + 1);

            int under = 0;
            double displacement = 0;
            Vector3D centre = Vector3D.Zero;
            Vector3 min = Vector3.MaxValue;
            Vector3 max = Vector3.MinValue;
            Entry[] entries = blocks.Entries;
            for (int i = 0; i < blocks.Count; i++)
            {
                ref Entry entry = ref entries[i];
                double cx = entry.Cell.X, cy = entry.Cell.Y, cz = entry.Cell.Z;
                double x = origin.X + cx * stepX.X + cy * stepY.X + cz * stepZ.X;
                double y = origin.Y + cx * stepX.Y + cy * stepY.Y + cz * stepZ.Y;
                double z = origin.Z + cx * stepX.Z + cy * stepY.Z + cz * stepZ.Z;
                double distance = x * x + y * y + z * z;
                if (distance >= dryFrom)
                {
                    if (entry.Under) Crossed(blocks, i, false, size, ref world);
                    continue;
                }

                double fill = 1;
                if (!(distance <= fullTo))
                {
                    Vector3D point = ToSea(entry.Cell, size, ref world, out _);
                    double depth = Sea.Depth(point.X, point.Y, point.Z);
                    if (!(depth < 0))
                    {
                        if (entry.Under) Crossed(blocks, i, false, size, ref world);
                        continue;
                    }
                    fill = MathHelper.Clamp(-depth / size, 0, 1);
                }

                if (canCrush && Now.Pressure >= entry.MaxPressure && IsExposed(grid, blocks, in entry)) Damages.Add(new KeyValuePair<IMySlimBlock, float>(entry.Block, crushDamage));

                min = Vector3.Min(min, entry.Cell);
                max = Vector3.Max(max, entry.Cell);
                double lift = entry.Volume * fill * entry.Block.BuildLevelRatio;
                if (entry.Tank != null && !entry.Tank.MarkedForClose) lift *= 1f - entry.Tank.FilledRatio;
                under++;
                displacement += lift;
                centre.X += entry.Middle.X * lift;
                centre.Y += entry.Middle.Y * lift;
                centre.Z += entry.Middle.Z * lift;

                if (!entry.Under) Crossed(blocks, i, true, size, ref world);
            }

            if (hasRooms && !CountRooms(blocks, size, ref world, ref displacement, ref centre)) return false;
            Finish(blocks, under, displacement, centre, min, max);
            return true;
        }

        /// <summary>A block went into or out of the water: what does Water Mod switch on or off, and what breaks?</summary>
        private static void Crossed(GridBlocks blocks, int index, bool under, float size, ref MatrixD world)
        {
            ref Entry entry = ref blocks.Entries[index];
            _readState(blocks.List[index], State);
            bool? correct = State.Correct;
            if (entry.Block.FatBlock is IMyFunctionalBlock functional)
            {
                bool works = under ? State.WorksUnder && !(Now.Pressure > State.WorksToPressure) : State.WorksAbove;
                if (!works)
                {
                    if (functional.Enabled)
                    {
                        correct = true;
                        Switches.Add(new KeyValuePair<IMyFunctionalBlock, bool>(functional, false));
                    }
                }
                else if (correct != null)
                {
                    Switches.Add(new KeyValuePair<IMyFunctionalBlock, bool>(functional, correct.Value));
                    correct = null;
                }
            }
            Changes.Add(new Change { Index = index, Under = under, Correct = correct });

            if (!under || Now.Damage == null || !Now.Grid.BlocksDestructionEnabled || Now.Grid.GridGeneralDamageModifier.Value == 0) return;
            ToSea(entry.Cell, size, ref world, out Vector3D position);
            Now.Grid.Physics.GetVelocityAtPointLocal(ref position, out Vector3 velocity);
            velocity += Now.FluidVelocity;
            Vector3 vertical = Vector3.ProjectOnVector(ref velocity, ref Now.GravityDirection);
            float speed = vertical.Length();
            if (vertical.IsValid() && speed > ImpactSpeed / Now.DensityRatio) Damages.Add(new KeyValuePair<IMySlimBlock, float>(entry.Block, ImpactDamage * speed * Now.DensityRatio));
        }

        /// <summary>
        /// Can pressure crush this block? It needs open space on one side and sealed air on another. Water Mod goes round the
        /// six sides once: the side where it first meets the air is not looked at for open space, and does not end the round.
        /// </summary>
        private static bool IsExposed(MyCubeGrid grid, GridBlocks blocks, in Entry entry)
        {
            bool air = entry.Pressurized;
            bool open = false;
            Vector3I cell = entry.Block.Position;
            foreach (Vector3I side in Base6Directions.IntDirections)
            {
                Vector3I next = cell + side;
                if (!air && blocks.RoomCells != null && blocks.RoomCells.Contains(next))
                {
                    air = true;
                    continue;
                }
                open = open || !grid.CubeExists(next);
                if (air && open) return true;
            }
            return false;
        }

        /// <summary>Follows Water Mod's list of sealed cells, which it refills in place.</summary>
        private static void ReadRooms(GridBlocks blocks)
        {
            List<Vector3I> cells = Now.RoomCells;
            int version = cells == null ? -1 : _listVersion(cells);
            if (ReferenceEquals(cells, blocks.RoomList) && version == blocks.RoomVersion) return;
            blocks.RoomList = cells;
            blocks.RoomVersion = version;
            blocks.RoomCells = cells == null || cells.Count == 0 ? null : new HashSet<Vector3I>(cells, Vector3I.Comparer);
            blocks.RoomMin = new Vector3(float.MaxValue);
            blocks.RoomMax = new Vector3(float.MinValue);
            if (cells == null) return;
            foreach (Vector3I cell in cells)
            {
                blocks.RoomMin = Vector3.Min(blocks.RoomMin, cell);
                blocks.RoomMax = Vector3.Max(blocks.RoomMax, cell);
            }
        }

        private static bool CountRooms(GridBlocks blocks, float size, ref MatrixD world, ref double displacement, ref Vector3D centre)
        {
            if (!TryLimits(blocks.RoomMin, blocks.RoomMax, size, ref world, out double dry, out double lowest)) return false;
            MyCubeGrid grid = Now.Grid;
            float volume = size * size * size * (grid.GridSizeEnum == MyCubeSize.Large ? RoomLiftLarge : RoomLiftSmall);
            float half = grid.GridSizeHalf * grid.GridSizeHalf;
            double dryFrom = dry * dry;
            double fullTo = lowest * lowest;
            // Water Mod takes the difference of squares for a depth here, so a cell is full a hair below the surface
            foreach (Vector3I cell in Now.RoomCells)
            {
                Vector3D point = ToSea(cell, size, ref world, out _);
                double distance = point.LengthSquared();
                if (distance >= dryFrom) continue;
                double lift = volume;
                if (!(distance <= fullTo))
                {
                    double depth = Sea.DepthSquared(point.X, point.Y, point.Z);
                    if (!(depth < 0)) continue;
                    lift = volume * Math.Min(-depth / half, 1);
                }
                displacement += lift;
                centre += (Vector3D)cell * lift;
            }
            return true;
        }

        private static void Finish(GridBlocks blocks, int under, double displacement, Vector3D centre, Vector3 min, Vector3 max)
        {
            MyCubeGrid grid = Now.Grid;
            Result.List = blocks.List;
            // Water Mod counts down once more in this update
            Result.Countdown = Now.Interval + 1;
            Result.Displacement = displacement;
            if (displacement > 0)
            {
                Vector3D middle = centre / displacement;
                Result.Under = under;
                Result.Share = (float)under / blocks.Count;
                Result.CentreLocal = middle;
                Result.Centre = grid.GridIntegerToWorld(middle);
                Result.Force = -Now.Gravity * Liquid.Density * (float)displacement * Liquid.Buoyancy;
                Result.Min = min * grid.GridSize - grid.GridSizeHalfVector;
                Result.Max = max * grid.GridSize + grid.GridSizeHalfVector;
                Result.Drag = Liquid.Density * MyEngineConstants.PHYSICS_STEP_SIZE_IN_SECONDS;
                return;
            }
            Result.Under = 0;
            Result.Share = 0;
            Result.CentreLocal = Vector3.Zero;
            Result.Centre = Vector3D.Zero;
            Result.Force = Vector3.Zero;
            Result.Min = min;
            Result.Max = max;
            Result.Drag = 0;
        }

        /// <summary>A cell's place in the planet's space, by the same two steps as Water Mod.</summary>
        private static Vector3D ToSea(Vector3 cell, float size, ref MatrixD world, out Vector3D position)
        {
            Vector3D local = (Vector3D)cell * (double)size;
            Vector3D.Transform(ref local, ref world, out position);
            Vector3D.Transform(ref position, ref Liquid.ToLocal, out Vector3D result);
            return result;
        }

        private static bool TryLimits(Vector3 min, Vector3 max, float size, ref MatrixD world, out double highest, out double lowest)
        {
            Vector3D middle = ToSea((min + max) / 2, size, ref world, out _);
            return Sea.TryLimits(middle.X, middle.Y, middle.Z, (max - min).Length() / 2 * size + size, out highest, out lowest);
        }

        /// <summary>Writes the results, in Water Mod's order.</summary>
        private static void Commit(object component, GridBlocks blocks)
        {
            try
            {
                _write(Result, component);
                Follow(blocks);
                foreach (Change change in Changes)
                {
                    State.Now = State.Before = change.Under;
                    State.Correct = change.Correct;
                    _writeState(State, blocks.List[change.Index]);
                }
                foreach (int index in blocks.Guessed)
                {
                    _readState(blocks.List[index], State);
                    State.Now = State.Before;
                    _writeState(State, blocks.List[index]);
                }
                blocks.Guessed.Clear();

                if (Damages.Count > 0)
                {
                    if (!ReferenceEquals(_damageTarget, Now.Damage))
                    {
                        _damage = (Action<IMySlimBlock, float>)Delegate.CreateDelegate(typeof(Action<IMySlimBlock, float>), Now.Damage, _doDamage);
                        _damageTarget = Now.Damage;
                    }
                    foreach (KeyValuePair<IMySlimBlock, float> damage in Damages) _damage(damage.Key, damage.Value);
                }
                if (Switches.Count > 0 || Now.Switches.Count > 0) Switch(component);
                _checks++;
                _blocks += blocks.Count;
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "The faster block check failed while it wrote its results. Water Mod checks this grid again on the next tick.");
                AskForCheck(component);
                Stop(ex.Message);
            }
        }

        private static void Follow(GridBlocks blocks)
        {
            foreach (Change change in Changes) blocks.Entries[change.Index].Under = change.Under;
        }

        private static void AskForCheck(object component)
        {
            Result.Asked = true;
            _ask(Result, component);
            Result.Asked = false;
        }

        /// <summary>First the blocks Water Mod queued since the last check, then this check's.</summary>
        private static void Switch(object component)
        {
            IList queue = Now.Switches;
            var queued = new List<KeyValuePair<IMyFunctionalBlock, bool>>(queue.Count + Switches.Count);
            var entry = new Queued();
            foreach (object item in queue)
            {
                _readQueued(item, entry);
                queued.Add(new KeyValuePair<IMyFunctionalBlock, bool>(entry.Block, entry.Enabled));
            }
            queue.Clear();
            queued.AddRange(Switches);

            Exception failed = null;
            foreach (KeyValuePair<IMyFunctionalBlock, bool> item in queued)
            {
                if (item.Key.Closed || item.Key.MarkedForClose) continue;
                try
                {
                    item.Key.Enabled = item.Value;
                }
                catch (Exception ex)
                {
                    // Another mod's or plugin's reaction to the switch
                    failed ??= ex;
                }
            }
            // A block that came on because of this one waits in the queue. Water Mod checks again on the next tick then too.
            if (queue.Count > 0) AskForCheck(component);
            if (failed != null) throw failed;
        }

        /// <summary>At the end of the grid's update: when Water Mod did the check, is its answer the one worked out here?</summary>
        public static void UpdateEnds(object component)
        {
            GridBlocks blocks = _pending;
            if (blocks == null) return;
            _pending = null;
            try
            {
                MyCubeGrid grid = Now.Grid;
                _read(component, Now);
                // Water Mod's own check failed, and it repeats it on the next tick
                if (Now.Asked || !ReferenceEquals(grid, Now.Grid))
                {
                    blocks.Stale = true;
                    return;
                }
                string difference = Difference(blocks);
                if (difference != null)
                {
                    Stop($"its answer for grid '{grid.DisplayName}' was not Water Mod's: {difference}");
                    return;
                }
                blocks.List = Now.List;
                blocks.Guessed.Clear();
                Follow(blocks);
                blocks.Compared = true;
                _compared++;
            }
            catch (Exception ex)
            {
                Log.Error(ex, LogSource, "Comparing with Water Mod's block check failed.");
                Stop(ex.Message);
            }
        }

        private static string Difference(GridBlocks blocks)
        {
            if (Now.Under != Result.Under) return Say("blocks under water", Result.Under, Now.Under);
            // Water Mod adds the blocks up on several threads, so its last digits vary
            if (!Near(Now.Displacement, Result.Displacement, 1e-9)) return Say("displacement", Result.Displacement, Now.Displacement);
            if (!Near(Now.CentreLocal, Result.CentreLocal)) return Say("centre of lift", Result.CentreLocal, Now.CentreLocal);
            if (!Near(Now.Force, Result.Force)) return Say("lift", Result.Force, Now.Force);
            if (Now.Under > 0 && (!Near(Now.Min, Result.Min) || !Near(Now.Max, Result.Max))) return Say("part under water", Result.Max - Result.Min, Now.Max - Now.Min);
            if (!Near(Now.Share, Result.Share, 1e-6)) return Say("share under water", Result.Share, Now.Share);
            if (!Near(Now.Drag, Result.Drag, 1e-6)) return Say("drag", Result.Drag, Now.Drag);

            if (Now.List == null || Now.List.Length != blocks.Count) return Say("block count", blocks.Count, Now.List?.Length);
            int next = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (!ReferenceEquals(Now.List[i], blocks.List[i])) return "the block list has another order";
                bool under = blocks.Entries[i].Under;
                bool crossed = next < Changes.Count && Changes[next].Index == i;
                if (crossed) under = Changes[next].Under;
                _readState(Now.List[i], State);
                if (State.Now != under || State.Before != under) return Say("under water, " + blocks.Entries[i].Block.BlockDefinition.Id, under, State.Now);
                if (!crossed) continue;
                if (State.Correct != Changes[next].Correct) return Say("switching of " + blocks.Entries[i].Block.BlockDefinition.Id, Changes[next].Correct, State.Correct);
                next++;
            }
            return DamageDifference();
        }

        private static string DamageDifference()
        {
            if (Now.Damage == null) return null;
            var queue = (IList)_damageQueue.GetValue(Now.Damage);
            if (queue.Count - _damagesBefore != Damages.Count) return Say("damaged blocks", Damages.Count, queue.Count - _damagesBefore);
            if (Damages.Count == 0) return null;
            var total = new Dictionary<IMySlimBlock, double>();
            foreach (KeyValuePair<IMySlimBlock, float> damage in Damages)
            {
                total.TryGetValue(damage.Key, out double sum);
                total[damage.Key] = sum + damage.Value;
            }
            var entry = new QueuedDamage();
            for (int i = _damagesBefore; i < queue.Count; i++)
            {
                _readDamage(queue[i], entry);
                if (!total.TryGetValue(entry.Block, out double sum)) return "damage to another block";
                total[entry.Block] = sum - entry.Damage;
            }
            foreach (double left in total.Values)
                if (!(Math.Abs(left) <= 1e-3)) return Say("damage left over", left, 0);
            return null;
        }

        private static bool Near(double a, double b, double part) => a.Equals(b) || Math.Abs(a - b) <= Math.Max(Math.Abs(a), Math.Abs(b)) * part;

        private static bool Near(Vector3 a, Vector3 b) => a.Equals(b) || (a - b).Length() <= Math.Max(a.Length(), b.Length()) * 1e-5f + 1e-5f;

        private static string Say(string what, object ours, object theirs) => string.Format(CultureInfo.InvariantCulture, "{0} {1}, Water Mod {2}", what, ours ?? "none", theirs ?? "none");
    }
}
