using System;
using System.Collections.Generic;
using PhysicsOptimizer.Utils;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;
using VRage.Game.ObjectBuilders.Components;
using VRageMath;

namespace PhysicsOptimizer.Modules
{
    /// <summary>Game-side answers for <see cref="ShipPairTracker"/>, and the free-space check before a push. Game thread only.</summary>
    internal sealed class StuckShipWorld : IShipPairWorld
    {
        private const int MaxRockSamples = 128;
        /// <summary>A few milliseconds of the game thread at most. Past it there counts as no room.</summary>
        private const int MaxCellTests = 20000;
        private const double MinRockStride = 2.5;

        private readonly List<MyCubeGrid> _members = new List<MyCubeGrid>();
        private readonly List<MyEntity> _nearby = new List<MyEntity>();
        /// <summary>Metres along the way where the build is checked, the end last.</summary>
        private readonly List<double> _stops = new List<double>();
        private readonly List<int> _rockStops = new List<int>();
        private readonly List<(Vector3D From, bool InRock)> _rockSamples = new List<(Vector3D, bool)>();

        private int _cellTests;

        public static MyCubeGrid Find(long gridId) =>
            MyEntities.TryGetEntityById(gridId, out MyEntity entity) && entity is MyCubeGrid grid && !grid.MarkedForClose && !grid.Closed ? grid : null;

        public long BuildOf(long gridId)
        {
            MyCubeGrid grid = Find(gridId);
            if (grid == null) return 0;
            MyCubeGrid station = GridUtils.GetMainStaticGrid(grid);
            // Wheels count as part of their ship here: the wheel switch is about driving on terrain
            return (station ?? GridUtils.GetMainDynamicGrid(grid))?.EntityId ?? 0;
        }

        public bool IsStation(long buildId) => Find(buildId)?.IsStatic == true;

        public PairHold HoldFor(ShipPair pair)
        {
            MyCubeGrid a = Find(pair.Low);
            MyCubeGrid b = Find(pair.High);
            if (a == null || b == null || GridUtils.AreHeldTogether(a, b)) return PairHold.Joined;
            if (a.IsStatic || b.IsStatic) return HoldForShipInStation(a.IsStatic ? b : a);
            if (GridUtils.HasStaticMember(a) || GridUtils.HasStaticMember(b)) return PairHold.Station;
            return GridUtils.IsHeldByAnotherShip(a) || GridUtils.IsHeldByAnotherShip(b) ? PairHold.Docked : PairHold.None;
        }

        /// <summary>What is docked to the station makes no difference, only what holds the ship.</summary>
        private static PairHold HoldForShipInStation(MyCubeGrid ship)
        {
            if (GridUtils.HasStaticMember(ship)) return PairHold.Station;
            if (GridUtils.IsHeldByAnotherShip(ship)) return PairHold.Docked;
            return GridUtils.HasLockedLandingGear(ship) ? PairHold.GearLocked : PairHold.None;
        }

        public bool DamageReaches(ShipPair pair) => TakesDamage(Find(pair.Low)) || TakesDamage(Find(pair.High));

        /// <summary>The checks of MyGridPhysics.BreakLogicHandler: without them the game never reports a clang to the damage hook.</summary>
        private static bool TakesDamage(MyCubeGrid grid) =>
            grid != null && grid.BlocksDestructionEnabled && MySessionComponentSafeZones.IsActionAllowed(grid, MySafeZoneAction.Damage);

        public bool IsToolArm(long gridId)
        {
            MyCubeGrid grid = Find(gridId);
            return GridUtils.IsToolMovingPart(grid, GridUtils.GetMainStaticGrid(grid));
        }

        public void NoteContactClangs(ShipPair pair, int count, int rate)
        {
            ClangCause cause = IsStation(pair.Low) || IsStation(pair.High) ? ClangCause.Station : ClangCause.Ship;
            GridDefender.NoteContactClangs(pair.Low, count, rate, cause);
            GridDefender.NoteContactClangs(pair.High, count, rate, cause);
        }

        /// <summary>The ways apart for two builds, shortest first, from the boxes around all their grids.</summary>
        public static void FindExits(MyCubeGrid a, MyCubeGrid b, Vector3D up, double liftMeters, List<PairExit> exits)
        {
            var first = new List<MyCubeGrid>();
            var second = new List<MyCubeGrid>();
            GridUtils.GetMechanicalGroupMembers(a, first);
            GridUtils.GetMechanicalGroupMembers(b, second);
            Vector3D origin = a.PositionComp.WorldVolume.Center;
            var axes = new List<(double, double, double)>(6);
            foreach (MatrixD m in new[] { a.WorldMatrix, b.WorldMatrix })
            {
                foreach (Vector3D axis in new[] { m.Right, m.Up, m.Backward }) axes.Add((axis.X, axis.Y, axis.Z));
            }
            PairExitRules.Find(axes, (up.X, up.Y, up.Z), way =>
            {
                var line = new Vector3D(way.X, way.Y, way.Z);
                Reach(first, origin, line, out double firstMin, out double firstMax);
                Reach(second, origin, line, out double secondMin, out double secondMax);
                return new PairSpan(firstMin, firstMax, secondMin, secondMax);
            }, liftMeters, exits);
        }

        private static void Reach(List<MyCubeGrid> build, Vector3D origin, Vector3D line, out double min, out double max)
        {
            min = double.MaxValue;
            max = double.MinValue;
            foreach (MyCubeGrid grid in build)
            {
                MatrixD m = grid.WorldMatrix;
                BoundingBox box = grid.PositionComp.LocalAABB;
                Vector3 half = box.HalfExtents;
                double centre = Vector3D.Dot(Vector3D.Transform((Vector3D)box.Center, m) - origin, line);
                double reach = Math.Abs(Vector3D.Dot(m.Right, line)) * half.X + Math.Abs(Vector3D.Dot(m.Up, line)) * half.Y + Math.Abs(Vector3D.Dot(m.Backward, line)) * half.Z;
                min = Math.Min(min, centre - reach);
                max = Math.Max(max, centre + reach);
            }
        }

        /// <summary>The build's width with everything on its joints (<see cref="PushApartRules.WidthOf"/>).</summary>
        public static double WidthOf(MyCubeGrid build)
        {
            var members = new List<MyCubeGrid>();
            GridUtils.GetMechanicalGroupMembers(build, members);
            MatrixD m = build.WorldMatrix;
            double Along(Vector3D axis)
            {
                Reach(members, m.Translation, axis, out double min, out double max);
                return max - min;
            }
            return PushApartRules.WidthOf(Along(m.Right), Along(m.Up), Along(m.Backward));
        }

        /// <summary>
        /// How far the whole build can go this way, up to <paramref name="meters"/>, before a block enters a station, a
        /// third ship or rock it is not in already. The way there is checked too, so it cannot jump through a wall.
        /// <paramref name="partner"/> is what it is stuck in, or null.
        /// </summary>
        /// <param name="shortMeters">The fixed push length, checked by itself if the whole way takes too long to check.</param>
        public double FreeMeters(MyCubeGrid build, MyCubeGrid partner, Vector3D direction, double meters, double shortMeters)
        {
            GridUtils.GetMechanicalGroupMembers(build, _members);
            try
            {
                double cell = build.GridSize;
                foreach (MyCubeGrid member in _members) cell = Math.Min(cell, member.GridSize);
                PushApartRules.FillStops(meters, shortMeters, cell, _stops);
                if (_stops.Count == 0) return 0.0;
                int free = FreeStops(build, partner, direction);
                if (_cellTests > MaxCellTests && _stops.Count > 1)
                {
                    _stops.RemoveRange(1, _stops.Count - 1);
                    free = FreeStops(build, partner, direction);
                }
                return free > 0 ? _stops[free - 1] : 0.0;
            }
            finally
            {
                _members.Clear();
                _nearby.Clear();
            }
        }

        /// <summary>How many of the stops the build can reach. None once the cell tests run out.</summary>
        private int FreeStops(MyCubeGrid build, MyCubeGrid partner, Vector3D direction)
        {
            _cellTests = 0;
            int free = _stops.Count;
            foreach (bool rock in new[] { false, true })
            {
                if (rock) PickRockStops(free);
                foreach (MyCubeGrid member in _members)
                {
                    BoundingBoxD start = member.PositionComp.WorldAABB;
                    Vector3D near = direction * _stops[0], far = direction * _stops[free - 1];
                    var way = new BoundingBoxD(start.Min + near, start.Max + near);
                    way.Include(new BoundingBoxD(start.Min + far, start.Max + far));
                    _nearby.Clear();
                    MyGamePruningStructure.GetTopMostEntitiesInBox(ref way, _nearby);
                    foreach (MyEntity entity in _nearby)
                    {
                        if (entity == null || entity.MarkedForClose || entity.Closed) continue;
                        if (!rock && entity is MyCubeGrid other)
                        {
                            if (other.Physics == null || GridUtils.AreInSameMechanicalGroup(other, build) || GridUtils.AreInSameMechanicalGroup(other, partner)) continue;
                            free = StopsBeforeGrid(member, other, direction, free);
                        }
                        else if (rock && entity is MyVoxelBase voxel && (voxel.RootVoxel ?? voxel) == voxel)
                        {
                            free = StopsBeforeRock(member, voxel, direction, free);
                        }
                        if (free == 0) return 0;
                    }
                }
            }
            return free;
        }

        /// <summary>Tests the leading side of every cell of the finer grid against the cells of the other one, at the start and at every stop.</summary>
        private int StopsBeforeGrid(MyCubeGrid mover, MyCubeGrid other, Vector3D direction, int free)
        {
            bool walkMover = mover.GridSize < other.GridSize || (mover.GridSize == other.GridSize && mover.BlocksCount <= other.BlocksCount);
            MyCubeGrid walked = walkMover ? mover : other;
            MyCubeGrid tested = walkMover ? other : mover;
            Vector3D way = walkMover ? direction : -direction;
            Vector3D lead = way * (walked.GridSize * 0.45);
            BoundingBoxD reach = tested.PositionComp.WorldAABB;
            reach.Inflate(walked.GridSize);

            // Only the cells that pass the other grid, picked in whole grid cells: most of a big ship is skipped here
            Vector3D near = way * _stops[0], far = way * _stops[free - 1];
            var start = new BoundingBoxD(reach.Min - near, reach.Max - near);
            start.Include(new BoundingBoxD(reach.Min - far, reach.Max - far));
            BoundingBoxD local = start.TransformFast(walked.PositionComp.WorldMatrixNormalizedInv);
            Vector3I low = Vector3I.Floor(local.Min / walked.GridSize);
            Vector3I high = Vector3I.Ceiling(local.Max / walked.GridSize);

            foreach (MySlimBlock block in walked.GetBlocks())
            {
                Vector3I min = Vector3I.Max(block.Min, low);
                Vector3I max = Vector3I.Min(block.Max, high);
                for (int x = min.X; x <= max.X; x++)
                for (int y = min.Y; y <= max.Y; y++)
                for (int z = min.Z; z <= max.Z; z++)
                {
                    if (++_cellTests > MaxCellTests) return 0;
                    Vector3D from = walked.GridIntegerToWorld(new Vector3I(x, y, z)) + lead;
                    for (int stop = 0; stop < free; stop++)
                    {
                        if (++_cellTests > MaxCellTests) return 0;
                        Vector3D to = from + way * _stops[stop];
                        if (reach.Contains(to) == ContainmentType.Disjoint || !tested.CubeExists(tested.WorldToGridInteger(to))) continue;
                        if (!tested.CubeExists(tested.WorldToGridInteger(from))) free = stop;
                        break;
                    }
                    if (free == 0) return 0;
                }
            }
            return free;
        }

        /// <summary>Reading rock is slow, so on a long way it is read in about five places only, the first and the end among them.</summary>
        private void PickRockStops(int free)
        {
            double gap = Math.Max(MinRockStride, _stops[free - 1] / 4);
            _rockStops.Clear();
            for (int stop = 0; stop < free; stop++)
            {
                if (stop == 0 || stop == free - 1 || _stops[stop] >= _stops[_rockStops[_rockStops.Count - 1]] + gap) _rockStops.Add(stop);
            }
        }

        private int StopsBeforeRock(MyCubeGrid mover, MyVoxelBase voxel, Vector3D direction, int free)
        {
            Vector3D lead = direction * (mover.GridSize * 0.45);
            int stride = Math.Max(1, mover.BlocksCount / MaxRockSamples);
            int index = 0;
            _rockSamples.Clear();
            foreach (MySlimBlock block in mover.GetBlocks())
            {
                if (index++ % stride != 0) continue;
                Vector3D from = mover.GridIntegerToWorld(block.Position) + lead;
                _rockSamples.Add((from, GridDefender.IsPointInRock(voxel, from)));
            }

            int clear = 0;
            foreach (int stop in _rockStops)
            {
                if (stop >= free) break;
                int entering = 0, leaving = 0;
                foreach (var (from, startInRock) in _rockSamples)
                {
                    bool endInRock = GridDefender.IsPointInRock(voxel, from + direction * _stops[stop]);
                    if (endInRock && !startInRock) entering++;
                    else if (startInRock && !endInRock) leaving++;
                }
                if (!PushApartRules.MayMoveInRock(_rockSamples.Count, entering, leaving)) break;
                clear = stop + 1;
            }
            return clear;
        }
    }
}
