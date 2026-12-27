using System;
using System.Collections.Generic;
using PhysicsOptimizer.Config;
using PhysicsOptimizer.Utils;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;
using VRageMath;

namespace PhysicsOptimizer.Modules
{
    /// <summary>Game-side answers for <see cref="ShipPairTracker"/>, and the free-space check before a push. Game thread only.</summary>
    internal sealed class StuckShipWorld : IShipPairWorld
    {
        private const int MaxRockSamples = 128;

        private readonly List<MyCubeGrid> _members = new List<MyCubeGrid>();
        private readonly List<MyEntity> _nearby = new List<MyEntity>();

        public PhysicsOptimizerConfig Config { get; set; }

        public static MyCubeGrid Find(long gridId) =>
            MyEntities.TryGetEntityById(gridId, out MyEntity entity) && entity is MyCubeGrid grid && !grid.MarkedForClose && !grid.Closed ? grid : null;

        public long BuildOf(long gridId)
        {
            MyCubeGrid grid = Find(gridId);
            if (grid == null || grid.IsStatic) return 0;
            if (Config?.ExcludeWheelSubgridsFromPushApart != false && GridDefender.IsWheelSubgrid(grid, out _)) return 0;
            return GridUtils.GetMainDynamicGrid(grid)?.EntityId ?? 0;
        }

        public PairHold HoldFor(ShipPair pair)
        {
            MyCubeGrid a = Find(pair.Low);
            MyCubeGrid b = Find(pair.High);
            if (a == null || b == null || GridUtils.AreHeldTogether(a, b)) return PairHold.Joined;
            if (GridUtils.HasStaticMember(a) || GridUtils.HasStaticMember(b)) return PairHold.Station;
            if (GridUtils.IsHeldByAnotherShip(a) || GridUtils.IsHeldByAnotherShip(b)) return PairHold.Docked;
            if (GridUtils.HasLockedLandingGear(a) || GridUtils.HasLockedLandingGear(b)) return PairHold.LandingGear;
            return GridUtils.HasPlayerAboard(a) || GridUtils.HasPlayerAboard(b) ? PairHold.Crewed : PairHold.None;
        }

        public bool MayAnchor(ShipPair pair)
        {
            MyCubeGrid a = Find(pair.Low);
            MyCubeGrid b = Find(pair.High);
            return a != null && b != null && PushApartRules.MayAnchorPair(GridUtils.PlayerOwnerOf(a), GridUtils.PlayerOwnerOf(b));
        }

        /// <summary>
        /// True if the whole build can move this far without a block entering a station, a third ship or rock it is not
        /// in already. <paramref name="partner"/> is the ship it is stuck in.
        /// </summary>
        public bool HasRoom(MyCubeGrid build, MyCubeGrid partner, Vector3D move)
        {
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
        private static bool EntersGrid(MyCubeGrid mover, MyCubeGrid other, Vector3D move, BoundingBoxD moverEnd)
        {
            bool walkMover = mover.GridSize < other.GridSize || (mover.GridSize == other.GridSize && mover.BlocksCount <= other.BlocksCount);
            MyCubeGrid walked = walkMover ? mover : other;
            MyCubeGrid tested = walkMover ? other : mover;
            Vector3D shift = walkMover ? move : -move;
            Vector3D lead = Vector3D.Normalize(shift) * (walked.GridSize * 0.45);
            BoundingBoxD reach = walkMover ? other.PositionComp.WorldAABB : moverEnd;
            reach.Inflate(walked.GridSize);

            foreach (MySlimBlock block in walked.GetBlocks())
            {
                Vector3I min = block.Min;
                Vector3I max = block.Max;
                for (int x = min.X; x <= max.X; x++)
                for (int y = min.Y; y <= max.Y; y++)
                for (int z = min.Z; z <= max.Z; z++)
                {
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
