using Havok;
using PhysicsOptimizer.Utils;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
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
                    IMyEntity entity = body.GetBody()?.Entity;
                    if (entity is MyCubeGrid grid)
                    {
                        AwakeKind kind = KindOf(grid);
                        tally.AddBody(kind);
                        AwakeReason reason = sleep != null ? sleep.ReasonFor(grid) : AwakeReason.SleepOff;
                        tally.AddGrid(grid.EntityId, grid.DisplayName, grid.BlocksCount, kind, reason);
                    }
                    else if (entity is MyCharacter) tally.AddBody(AwakeKind.Character);
                    else if (entity is MyFloatingObject) tally.AddBody(AwakeKind.FloatingObject);
                    else if (entity is MyDebrisBase) tally.AddBody(AwakeKind.Debris);
                    else tally.AddBody(AwakeKind.Other);
                }
            }
            return tally;
        }

        private static AwakeKind KindOf(MyCubeGrid grid)
        {
            if (GridDefender.IsWheelSubgrid(grid, out _)) return AwakeKind.Wheel;
            if ((GridUtils.GetMainGrid(grid) ?? grid) != grid) return AwakeKind.Part;
            return grid.GridSizeEnum == MyCubeSize.Large ? AwakeKind.LargeShip : AwakeKind.SmallShip;
        }
    }
}
