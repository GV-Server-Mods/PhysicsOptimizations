using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using PhysicsOptimizer.Modules;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Groups;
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
        public static void GetMechanicalGroupMembers(MyCubeGrid grid, List<MyCubeGrid> results) =>
            GetMembers(MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid), grid, results);

        /// <summary>As above for the physical group, which adds grids held by a connector or landing gear.</summary>
        public static void GetPhysicalGroupMembers(MyCubeGrid grid, List<MyCubeGrid> results) =>
            GetMembers(MyCubeGridGroups.Static?.Physical?.GetGroup(grid), grid, results);

        private static void GetMembers<TData>(MyGroups<MyCubeGrid, TData>.Group group, MyCubeGrid grid, List<MyCubeGrid> results)
            where TData : IGroupData<MyCubeGrid>, new()
        {
            results.Clear();
            if (grid == null || grid.MarkedForClose || grid.Closed) return;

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
        /// True if anything holds the two grids together. Landing gear and trading connectors make a physical link only
        /// (MyLandingGear, MyShipConnector.WeldInternal), so the logical group alone misses them.
        /// </summary>
        public static bool AreHeldTogether(MyCubeGrid gridA, MyCubeGrid gridB)
        {
            return AreInSameLogicalGroup(gridA, gridB) || AreInSameMechanicalGroup(gridA, gridB) ||
                   (MyCubeGridGroups.Static?.Physical?.HasSameGroup(gridA, gridB) ?? false);
        }

        /// <summary>True if a connector or landing gear holds this build to another ship.</summary>
        public static bool IsHeldByAnotherShip(MyCubeGrid grid)
        {
            var group = MyCubeGridGroups.Static?.Physical?.GetGroup(grid);
            if (group?.Nodes == null) return false;
            foreach (var node in group.Nodes)
            {
                var g = node?.NodeData;
                if (g != null && !g.MarkedForClose && !g.Closed && !AreInSameMechanicalGroup(grid, g)) return true;
            }
            return false;
        }

        /// <summary>True if any landing gear of this build is locked, to the ground included.</summary>
        public static bool HasLockedLandingGear(MyCubeGrid grid) =>
            AnyMember(grid, g => g.GridSystems?.LandingSystem?.Locked is VRage.MyMultipleEnabledEnum.AllEnabled or VRage.MyMultipleEnabledEnum.Mixed);

        private static bool AnyMember(MyCubeGrid grid, Func<MyCubeGrid, bool> test)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return false;
            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
            if (group?.Nodes == null) return test(grid);
            foreach (var node in group.Nodes)
            {
                var g = node?.NodeData;
                if (g != null && !g.MarkedForClose && !g.Closed && test(g)) return true;
            }
            return false;
        }

        /// <summary>
        /// True if the grid is a moving part that works with a tool: a grid joined by a piston, rotor or hinge (either
        /// end of the joint: reversed joints count) whose branch carries a drill, grinder or welder. The branch is every
        /// grid reached through joints without passing through the build's main grid, so a drill head two joints out,
        /// or mounted on a joint's base, belongs to the whole arm. The main grid never counts, so a chassis hung on an
        /// upside-down rotor is still the vehicle. Suspension wheels are not joints here. Trailers on hinges, mech legs
        /// and rotor wheels carry no tool and do not count (GVK-Settings#916).
        /// </summary>
        /// <param name="body">The build's body, if not its biggest grid: an arm can outgrow the station it stands on.</param>
        public static bool IsToolMovingPart(MyCubeGrid grid, MyCubeGrid body = null)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return false;
            MyCubeGrid main = body ?? GetMainGrid(grid);
            bool isMain = main == null || main == grid;
            if (isMain) return false;

            _outwardQueue ??= new Queue<MyCubeGrid>();
            _outwardSeen ??= new HashSet<long>();
            _outwardQueue.Clear();
            _outwardSeen.Clear();
            try
            {
                bool hasJoint = false;
                bool toolInBranch = false;
                _outwardQueue.Enqueue(grid);
                _outwardSeen.Add(grid.EntityId);
                _outwardSeen.Add(main.EntityId);
                while (_outwardQueue.Count > 0 && !toolInBranch)
                {
                    MyCubeGrid part = _outwardQueue.Dequeue();
                    foreach (MyCubeBlock block in part.GetFatBlocks())
                    {
                        if (IsShipTool(block))
                        {
                            toolInBranch = true;
                            break;
                        }

                        MyCubeGrid other = JointNeighbour(block);
                        if (other == null || other == part) continue;
                        if (part == grid) hasJoint = true;
                        if (_outwardSeen.Count < MaxOutwardParts && !other.MarkedForClose && !other.Closed && _outwardSeen.Add(other.EntityId))
                        {
                            _outwardQueue.Enqueue(other);
                        }
                    }
                }
                // A tool found before the joint scan finished still means a joint: the grid is in a mechanical group
                // with a different main grid, which only a joint (or a wheel, never a tool carrier here) can make
                return PushApartRules.IsToolMovingPart(isMovingPart: hasJoint || toolInBranch, isMainGrid: false, toolInBranch);
            }
            finally
            {
                _outwardQueue.Clear();
                _outwardSeen.Clear();
            }
        }

        /// <summary>The grid on the other end of a piston, rotor or hinge block (base or head), or null; wheels are skipped.</summary>
        private static MyCubeGrid JointNeighbour(MyCubeBlock block)
        {
            if (block is MyMechanicalConnectionBlockBase joint)
            {
                return joint is Sandbox.Game.Entities.Cube.MyMotorSuspension ? null : joint.TopBlock?.CubeGrid;
            }
            if (block is MyAttachableTopBlockBase top)
            {
                return top is MyWheel ? null : top.Stator?.CubeGrid;
            }
            return null;
        }

        private const int MaxOutwardParts = 32;
        [ThreadStatic] private static Queue<MyCubeGrid> _outwardQueue;
        [ThreadStatic] private static HashSet<long> _outwardSeen;
        private static readonly ConcurrentDictionary<MyDefinitionId, bool> _shipToolDefinitions = new();

        /// <summary>A vanilla drill, grinder or welder, or a modded tool block (ToolCore tools are conveyor sorters) named as one.</summary>
        private static bool IsShipTool(MyCubeBlock block)
        {
            if (block?.BlockDefinition == null) return false;
            if (block is Sandbox.ModAPI.IMyShipToolBase) return true;
            MyDefinitionId id = block.BlockDefinition.Id;
            return _shipToolDefinitions.GetOrAdd(id, d => PushApartRules.IsToolSubtype(d.SubtypeName));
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

        /// <summary>The biggest static grid joined to this one by pistons, rotors, hinges or wheels, itself included, or null.</summary>
        public static MyCubeGrid GetMainStaticGrid(MyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose || grid.Closed) return null;
            MyCubeGrid main = grid.IsStatic ? grid : null;
            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
            if (group?.Nodes == null) return main;
            foreach (var node in group.Nodes)
            {
                var g = node?.NodeData;
                if (g == null || !g.IsStatic || g.MarkedForClose || g.Closed) continue;
                // Same size: the lower id, so every part of a station gives the same answer
                if (main == null || g.BlocksCount > main.BlocksCount || (g.BlocksCount == main.BlocksCount && g.EntityId < main.EntityId)) main = g;
            }
            return main;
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

