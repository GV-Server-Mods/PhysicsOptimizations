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
        private const int MaxCellTests = 10000;

        private readonly List<MyCubeGrid> _members = new List<MyCubeGrid>();
        private readonly List<MyEntity> _nearby = new List<MyEntity>();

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
        public static void FindExits(MyCubeGrid a, MyCubeGrid b, Vector3D up, double meters, List<PairExit> exits)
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
            }, meters, exits);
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

        /// <summary>
        /// True if the whole build can move this far without a block entering a station, a third ship or rock it is not
        /// in already. <paramref name="partner"/> is what it is stuck in, or null.
        /// </summary>
        public bool HasRoom(MyCubeGrid build, MyCubeGrid partner, Vector3D move)
        {
            _cellTests = 0;
            GridUtils.GetMechanicalGroupMembers(build, _members);
            try
            {
                foreach (MyCubeGrid member in _members)
                {
                    BoundingBoxD start = member.PositionComp.WorldAABB;
                    BoundingBoxD end = new BoundingBoxD(start.Min + move, start.Max + move);
                    _nearby.Clear();
                    MyGamePruningStructure.GetTopMostEntitiesInBox(ref end, _nearby);
                    foreach (MyEntity entity in _nearby)
                    {
                        if (entity == null || entity.MarkedForClose || entity.Closed) continue;
                        if (entity is MyCubeGrid other)
                        {
                            if (other.Physics == null || GridUtils.AreInSameMechanicalGroup(other, build) || GridUtils.AreInSameMechanicalGroup(other, partner)) continue;
                            if (EntersGrid(member, other, move, end)) return false;
                        }
                        else if (entity is MyVoxelBase voxel && (voxel.RootVoxel ?? voxel) == voxel && EntersRock(member, voxel, move))
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
            finally
            {
                _members.Clear();
                _nearby.Clear();
            }
        }

        /// <summary>Tests the leading side of every cell of the finer grid against the cells of the other one, before and after the move.</summary>
        private bool EntersGrid(MyCubeGrid mover, MyCubeGrid other, Vector3D move, BoundingBoxD moverEnd)
        {
            bool walkMover = mover.GridSize < other.GridSize || (mover.GridSize == other.GridSize && mover.BlocksCount <= other.BlocksCount);
            MyCubeGrid walked = walkMover ? mover : other;
            MyCubeGrid tested = walkMover ? other : mover;
            Vector3D shift = walkMover ? move : -move;
            Vector3D lead = Vector3D.Normalize(shift) * (walked.GridSize * 0.45);
            BoundingBoxD reach = walkMover ? other.PositionComp.WorldAABB : moverEnd;
            reach.Inflate(walked.GridSize);

            // Only the cells near the other grid, picked in whole grid cells: most of a big ship is skipped here
            BoundingBoxD start = walkMover ? new BoundingBoxD(reach.Min - shift, reach.Max - shift) : reach;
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
                    if (++_cellTests > MaxCellTests) return true;
                    Vector3D from = walked.GridIntegerToWorld(new Vector3I(x, y, z)) + lead;
                    Vector3D to = from + shift;
                    if (reach.Contains(walkMover ? to : from) == ContainmentType.Disjoint) continue;
                    if (tested.CubeExists(tested.WorldToGridInteger(to)) && !tested.CubeExists(tested.WorldToGridInteger(from))) return true;
                }
            }
            return false;
        }

        private static bool EntersRock(MyCubeGrid mover, MyVoxelBase voxel, Vector3D move)
        {
            Vector3D lead = Vector3D.Normalize(move) * (mover.GridSize * 0.45);
            int stride = Math.Max(1, mover.BlocksCount / MaxRockSamples);
            int index = 0, samples = 0, entering = 0, leaving = 0;
            foreach (MySlimBlock block in mover.GetBlocks())
            {
                if (index++ % stride != 0) continue;
                Vector3D from = mover.GridIntegerToWorld(block.Position) + lead;
                bool startInRock = GridDefender.IsPointInRock(voxel, from);
                bool endInRock = GridDefender.IsPointInRock(voxel, from + move);
                samples++;
                if (endInRock && !startInRock) entering++;
                else if (startInRock && !endInRock) leaving++;
            }
            return !PushApartRules.MayMoveInRock(samples, entering, leaving);
        }
    }
}
