using Havok;
using PhysicsOptimizer.Utils;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Debris;
using VRage.Game;
using VRage.ModAPI;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// The awake list (GVK-Settings#977): every body Havok is simulating, what it is, and for grids what keeps them awake.
    /// Runs only when asked (the end of a Server Costs run, or !phys awake). Game thread.
    /// </summary>
    internal static class AwakeList
    {
        public const int ListedGrids = 20;

        public static AwakeTally Take(RigidBodySleep sleep)
        {
            var tally = new AwakeTally();
            // No physics while a world loads or unloads
            var clusters = MyPhysics.Clusters?.GetList();
            if (clusters == null) return tally;
            foreach (object world in clusters)
            {
                if (world is not HkWorld havok) continue;
                tally.Clusters++;
                foreach (HkRigidBody body in havok.ActiveRigidBodies)
                {
                    MyPhysicsBody physics = body.GetBody();
                    IMyEntity entity = physics?.Entity;
                    AwakeMotion motion = MotionOf(body, physics);
                    if (entity is MyCubeGrid grid)
                    {
                        AwakeKind kind = KindOf(grid);
                        tally.AddBody(kind);
                        // The sleep check skips stations, so it has no reason of its own for them
                        AwakeReason reason = kind == AwakeKind.Station ? AwakeReason.None : sleep != null ? sleep.ReasonFor(grid) : AwakeReason.SleepOff;
                        MyCubeGrid vehicle = GridUtils.GetMainGrid(grid) ?? grid;
                        tally.AddGrid(grid.EntityId, grid.DisplayName, grid.BlocksCount, kind, reason, vehicle.EntityId, motion);
                    }
                    else if (entity is MyCharacter) tally.AddBody(AwakeKind.Character);
                    else if (entity is MyFloatingObject) tally.AddBody(AwakeKind.FloatingObject);
                    else if (entity is MyDebrisBase) tally.AddBody(AwakeKind.Debris);
                    else
                    {
                        // A block's own body (door leaves, subparts) names the block and its grid
                        MyCubeBlock block = entity as MyCubeBlock ?? BlockOf(entity);
                        tally.AddOther(entity?.GetType().Name ?? "no entity", block?.BlockDefinition?.Id.SubtypeName ?? (block != null ? block.GetType().Name : null),
                            block?.CubeGrid?.DisplayName, motion);
                    }
                }
            }
            return tally;
        }

        private static AwakeMotion MotionOf(HkRigidBody body, MyPhysicsBody physics)
        {
            if (physics != null && physics.IsPhantom) return AwakeMotion.Phantom;
            HkMotionType type = body.GetMotionType();
            return type == HkMotionType.Fixed ? AwakeMotion.Fixed : type == HkMotionType.Keyframed ? AwakeMotion.Keyframed : AwakeMotion.Simulated;
        }

        private static MyCubeBlock BlockOf(IMyEntity entity)
        {
            for (IMyEntity at = entity?.Parent; at != null; at = at.Parent)
            {
                if (at is MyCubeBlock block) return block;
            }
            return null;
        }

        private static AwakeKind KindOf(MyCubeGrid grid)
        {
            if (grid.IsStatic) return AwakeKind.Station;
            if (GridDefender.IsWheelSubgrid(grid, out _)) return AwakeKind.Wheel;
            if ((GridUtils.GetMainGrid(grid) ?? grid) != grid) return AwakeKind.Part;
            return grid.GridSizeEnum == MyCubeSize.Large ? AwakeKind.LargeShip : AwakeKind.SmallShip;
        }
    }
}
