using System;
using System.Collections.Generic;
using Havok;
using PhysicsOptimizer.Utils;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using VRage.Game.Entity;
using VRageMath;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Asks the physics world whether something holds a ship up, right before it is put to sleep. Game thread only.
    /// </summary>
    internal sealed class SleepSupport
    {
        private const string LogSource = "RigidBodySleep";
        /// <summary>Covers the small gap Havok keeps between resting bodies, and a wheel riding high on its suspension.</summary>
        private const float ContactMargin = 0.25f;
        private const int MaxShips = 8;

        private readonly List<MyCubeGrid> _members = new List<MyCubeGrid>();
        private readonly List<HkBodyCollision> _hits = new List<HkBodyCollision>();

        /// <summary>True without gravity, or if the ship rests on terrain or a station, directly or through other ships.</summary>
        public bool IsHeldUp(MyCubeGrid grid)
        {
            try
            {
                if (MyGravityProviderSystem.CalculateNaturalGravityInPoint(grid.PositionComp.WorldAABB.Center).LengthSquared() < 0.1f) return true;
                return SleepSupportRules.ReachesGround(ShipId(grid), Look, MaxShips);
            }
            catch (Exception ex)
            {
                Log.Warn(ex, LogSource, $"Support check failed on '{grid.DisplayName}'; leaving it awake.");
                return false;
            }
            finally
            {
                _members.Clear();
                _hits.Clear();
            }
        }

        private bool Look(long shipId, List<long> touching)
        {
            if (!MyEntities.TryGetEntityById(shipId, out MyEntity entity) || entity is not MyCubeGrid ship) return false;
            if (GridUtils.HasStaticMember(ship)) return true;

            GridUtils.GetPhysicalGroupMembers(ship, _members);
            // Wheels before the hull: they usually answer at once, and a big hull box is the costly query
            _members.Sort((a, b) => a.BlocksCount.CompareTo(b.BlocksCount));
            foreach (MyCubeGrid member in _members)
            {
                if (member.Physics == null) continue;
                MatrixD world = member.WorldMatrix;
                BoundingBox box = member.PositionComp.LocalAABB;
                Vector3 half = box.HalfExtents + ContactMargin;
                Vector3D center = Vector3D.Transform((Vector3D)box.Center, world);
                Quaternion rotation = Quaternion.CreateFromRotationMatrix(world.GetOrientation());
                _hits.Clear();
                MyPhysics.GetPenetrationsBox(ref half, ref center, ref rotation, _hits, MyPhysics.CollisionLayers.DefaultCollisionLayer);
                foreach (HkBodyCollision hit in _hits)
                {
                    VRage.ModAPI.IMyEntity other = hit.GetCollisionEntity()?.GetTopMostParent();
                    if (other is MyVoxelBase) return true;
                    if (other is not MyCubeGrid grid || _members.Contains(grid)) continue;
                    if (GridUtils.HasStaticMember(grid)) return true;
                    touching.Add(ShipId(grid));
                }
            }
            return false;
        }

        /// <summary>One id for everything joined together, so a ship docked to another cannot count as its support.</summary>
        private static long ShipId(MyCubeGrid grid)
        {
            long id = grid.EntityId;
            var group = MyCubeGridGroups.Static?.Physical?.GetGroup(grid);
            if (group?.Nodes == null) return id;
            foreach (var node in group.Nodes)
            {
                if (node?.NodeData != null && node.NodeData.EntityId < id) id = node.NodeData.EntityId;
            }
            return id;
        }
    }
}
