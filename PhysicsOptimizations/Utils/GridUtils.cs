using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using VRage.Game;
using VRage.Game.ModAPI;
using VRageMath;

namespace PhysicsOptimizer.Utils
{
    /// <summary>
    /// Utility methods for grid queries, grouping checks, and speed evaluation.
    /// </summary>
    public static class GridUtils
    {
        /// <summary>
        /// Returns true if the grid is a large grid.
        /// </summary>
        public static bool IsLargeGrid(this IMyCubeGrid grid)
        {
            return grid != null && grid.GridSizeEnum == MyCubeSize.Large;
        }

        /// <summary>
        /// Returns true if the grid is a small grid.
        /// </summary>
        public static bool IsSmallGrid(this IMyCubeGrid grid)
        {
            return grid != null && grid.GridSizeEnum == MyCubeSize.Small;
        }

        /// <summary>
        /// Gets the current linear speed of the grid in m/s without heap allocations.
        /// </summary>
        public static float GetSpeed(this IMyCubeGrid grid)
        {
            if (grid?.Physics == null) return 0f;
            return grid.Physics.LinearVelocity.Length();
        }

        /// <summary>
        /// Gets the current squared linear speed of the grid without square root calculation.
        /// </summary>
        public static float GetSpeedSquared(this IMyCubeGrid grid)
        {
            if (grid?.Physics == null) return 0f;
            return grid.Physics.LinearVelocity.LengthSquared();
        }

        /// <summary>
        /// Checks if two grids belong to the same mechanical group (e.g. connected via rotors, pistons, hinges, or suspension wheel attachments).
        /// </summary>
        public static bool AreInSameMechanicalGroup(IMyCubeGrid gridA, IMyCubeGrid gridB)
        {
            if (gridA == null || gridB == null) return false;
            if (ReferenceEquals(gridA, gridB)) return true;
            if (gridA is MyCubeGrid concreteA && gridB is MyCubeGrid concreteB)
            {
                return MyCubeGridGroups.Static?.Mechanical?.HasSameGroup(concreteA, concreteB) ?? false;
            }
            return false;
        }

        /// <summary>
        /// Checks if two grids belong to the same logical group (e.g. connected via connectors or landing gear).
        /// </summary>
        public static bool AreInSameLogicalGroup(IMyCubeGrid gridA, IMyCubeGrid gridB)
        {
            if (gridA == null || gridB == null) return false;
            if (ReferenceEquals(gridA, gridB)) return true;
            if (gridA is MyCubeGrid concreteA && gridB is MyCubeGrid concreteB)
            {
                return MyCubeGridGroups.Static?.Logical?.HasSameGroup(concreteA, concreteB) ?? false;
            }
            return false;
        }

        /// <summary>
        /// Fills results with every grid in the grid's mechanical group (wheels, rotor subgrids),
        /// including the grid itself. Reuses the caller's list to avoid cold-path allocations.
        /// </summary>
        public static void GetMechanicalGroupMembers(MyCubeGrid grid, List<MyCubeGrid> results)
        {
            results.Clear();
            if (grid == null || grid.MarkedForClose || grid.Closed) return;

            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
            if (group?.Nodes == null)
            {
                results.Add(grid);
                return;
            }

            foreach (var node in group.Nodes)
            {
                var g = node?.NodeData;
                if (g != null && !g.MarkedForClose && !g.Closed)
                {
                    results.Add(g);
                }
            }
        }

        /// <summary>
        /// True if the grid or any grid physically joined to it is static: a station, a drill rig on one (pistons, rotors,
        /// hinges, wheels), or a ship or rig docked to one by connector. Allocation-free walk of the physical group,
        /// which holds the mechanical links too.
        /// </summary>
        public static bool HasStaticMember(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return false;
            if (grid.IsStatic) return true;

            var group = MyCubeGridGroups.Static?.Physical?.GetGroup(grid);
            if (group?.Nodes == null) return false;

            foreach (var node in group.Nodes)
            {
                var g = node?.NodeData;
                if (g != null && !g.MarkedForClose && !g.Closed && g.IsStatic) return true;
            }
            return false;
        }

        /// <summary>
        /// True if the grid is the moving side of a piston, rotor or hinge (it carries the head block of a joint whose
        /// base sits on another grid): a drill arm or other moving part. Suspension wheels are not counted.
        /// </summary>
        public static bool IsMovingPart(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return false;

            foreach (MyCubeBlock block in grid.GetFatBlocks())
            {
                if (block is MyAttachableTopBlockBase top && !(block is MyWheel))
                {
                    var stator = top.Stator;
                    if (stator != null && stator.CubeGrid != null && stator.CubeGrid != grid) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Gets the primary grid in a mechanical group (typically the main chassis or grid with the most blocks).
        /// Falls back to the provided grid if grouping is unavailable.
        /// </summary>
        public static MyCubeGrid GetMainGrid(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return grid;
            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
            if (group?.Nodes == null || group.Nodes.Count <= 1) return grid;

            MyCubeGrid main = grid;
            int maxBlocks = -1;
            foreach (var node in group.Nodes)
            {
                var g = node?.NodeData;
                if (g != null && !g.MarkedForClose && !g.Closed)
                {
                    int count = g.BlocksCount;
                    if (count > maxBlocks)
                    {
                        maxBlocks = count;
                        main = g;
                    }
                }
            }
            return main;
        }

        /// <summary>
        /// Gets the primary dynamic grid in a mechanical group (typically the main mobile chassis).
        /// Never returns a static station if dynamic members exist. Falls back to GetMainGrid if all are static.
        /// </summary>
        public static MyCubeGrid GetMainDynamicGrid(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return grid;
            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
            if (group?.Nodes == null || group.Nodes.Count <= 1) return grid;

            MyCubeGrid mainDynamic = null;
            int maxBlocks = -1;
            foreach (var node in group.Nodes)
            {
                var g = node?.NodeData;
                if (g != null && !g.MarkedForClose && !g.Closed && !g.IsStatic)
                {
                    int count = g.BlocksCount;
                    if (count > maxBlocks)
                    {
                        maxBlocks = count;
                        mainDynamic = g;
                    }
                }
            }
            return mainDynamic ?? GetMainGrid(grid);
        }

        [ThreadStatic]
        private static List<MyCubeGrid> _vehicleCheckBuffer;

        /// <summary>
        /// Determines whether the grid construct is a mobile vehicle (rover, aircraft, lander, or small-grid vehicle)
        /// using fast O(1) subsystem queries without block allocations or iteration.
        /// Genuine static stations, asteroid bases, and bunkers return false.
        /// </summary>
        public static bool IsRoverOrAircraftOrVehicle(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return false;

            _vehicleCheckBuffer ??= new List<MyCubeGrid>();
            _vehicleCheckBuffer.Clear();
            try
            {
                GetMechanicalGroupMembers(grid, _vehicleCheckBuffer);
                foreach (var member in _vehicleCheckBuffer)
                {
                    if (member == null || member.MarkedForClose || member.Closed) continue;

                    // 1. Rover suspensions
                    if (member.GridSystems?.WheelSystem != null && member.GridSystems.WheelSystem.WheelCount > 0)
                    {
                        return true;
                    }

                    // 2. Landing gear (aircraft, shuttles, landers)
                    if (member.GridSystems?.LandingSystem != null && member.GridSystems.LandingSystem.TotalGearCount > 0)
                    {
                        return true;
                    }

                    // 3. Thrusters (aircraft, flyers)
                    if (member.Components?.Get<Sandbox.Game.GameSystems.MyEntityThrustComponent>()?.ThrustCount > 0)
                    {
                        return true;
                    }

                    // 4. Small-grid vehicle with cockpit/controller
                    if (member.GridSizeEnum == MyCubeSize.Small && member.GridSystems?.ControlSystem?.GetControllers()?.Count > 0)
                    {
                        return true;
                    }
                }
            }
            finally
            {
                _vehicleCheckBuffer.Clear();
            }

            return false;
        }
    }
}

