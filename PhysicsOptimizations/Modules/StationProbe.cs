using System;
using System.Collections.Generic;
using PhysicsOptimizer.Utils;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace PhysicsOptimizer.Modules
{
    /// <summary>Asks a station's blocks where a ship stuck in it would be clear of them (<see cref="StationExitRules"/>). Game thread only.</summary>
    internal sealed class StationProbe
    {
        /// <summary>Points this far inside or outside a block's edge: a ship resting on a floor sinks in less.</summary>
        private const double Margin = 0.1;
        /// <summary>Cells tested at every distance, for each two grids. The ones in the station now come first.</summary>
        private const int MaxCells = 500;
        /// <summary>Limits the time on the game thread, shared out evenly between the grid pairs. Cells past either are not looked at.</summary>
        private const int MaxCellsRead = 40000;
        private const int MaxReadLookups = 200000;

        private readonly StationSamples _samples = new StationSamples();
        private readonly List<MyCubeGrid> _ship = new List<MyCubeGrid>();
        private readonly List<MyCubeGrid> _station = new List<MyCubeGrid>();
        private readonly List<(MyCubeGrid Walked, MyCubeGrid Tested, int Sign)> _near = new List<(MyCubeGrid, MyCubeGrid, int)>();
        private readonly List<(double, double, double)> _touching = new List<(double, double, double)>();
        private readonly List<(double, double, double)> _others = new List<(double, double, double)>();

        /// <returns>False if the ship only leans on the station: it must then not enter it anywhere.</returns>
        public bool FindExits(MyCubeGrid ship, MyCubeGrid station, Vector3D up, double shortMeters, double reachMeters, List<PairExit> exits)
        {
            exits.Clear();
            GridUtils.GetMechanicalGroupMembers(ship, _ship);
            GridUtils.GetMechanicalGroupMembers(station, _station);
            _samples.Clear();
            _near.Clear();
            try
            {
                var axes = new List<(double, double, double)>();
                AddAxes(axes, ship.WorldMatrix);
                AddAxes(axes, station.WorldMatrix);
                foreach (MyCubeGrid part in _station)
                {
                    if (part.PositionComp == null) continue;
                    BoundingBoxD near = part.PositionComp.WorldAABB;
                    near.Inflate(reachMeters);
                    bool used = false;
                    foreach (MyCubeGrid member in _ship)
                    {
                        if (member.PositionComp != null && near.Intersects(member.PositionComp.WorldAABB)) { AddNear(member, part); used = true; }
                    }
                    if (used) AddAxes(axes, part.WorldMatrix);
                }
                foreach (var (walked, tested, sign) in _near) AddPair(walked, tested, sign, reachMeters, _near.Count);
                if (_samples.Count == 0) return false;
                _samples.ShareCells();
                return StationExitRules.Find(axes, (up.X, up.Y, up.Z), _samples.Hits, shortMeters, reachMeters, exits, _samples.NextWay);
            }
            finally
            {
                _samples.Clear();
                _ship.Clear();
                _station.Clear();
                _near.Clear();
                _touching.Clear();
                _others.Clear();
            }
        }

        private static void AddAxes(List<(double, double, double)> axes, MatrixD m)
        {
            foreach (Vector3D axis in new[] { m.Right, m.Up, m.Backward }) axes.Add((axis.X, axis.Y, axis.Z));
        }

        /// <summary>The finer grid's cells are walked. At one size both are: a station corner can poke in between the points of a ship's cell.</summary>
        private void AddNear(MyCubeGrid member, MyCubeGrid part)
        {
            if (member.GridSize <= part.GridSize) _near.Add((member, part, 1));
            if (part.GridSize <= member.GridSize) _near.Add((part, member, -1));
        }

        /// <param name="sign">+1 if the ship's cells are walked, -1 if the station's are: they then go the other way.</param>
        private void AddPair(MyCubeGrid walked, MyCubeGrid tested, int sign, double reach, int pairs)
        {
            MatrixD toTested = tested.PositionComp.WorldMatrixNormalizedInv * MatrixD.CreateScale(1.0 / tested.GridSize);
            var group = new StationSamples.Group
            {
                Has = (x, y, z) => tested.CubeExists(new Vector3I(x, y, z)),
                PerMeter = way => Tuple(Vector3D.TransformNormal(new Vector3D(way.X, way.Y, way.Z) * sign, toTested)),
                Inside = Corners(walked, toTested, walked.GridSize * 0.5 - Margin),
                Touching = Corners(walked, toTested, walked.GridSize * 0.5 + Margin),
                Min = (tested.Min.X, tested.Min.Y, tested.Min.Z),
                Max = (tested.Max.X, tested.Max.Y, tested.Max.Z)
            };

            BoundingBoxD area = tested.PositionComp.WorldAABB;
            area.Inflate(reach + walked.GridSize);
            BoundingBoxD local = area.TransformFast(walked.PositionComp.WorldMatrixNormalizedInv);
            Vector3I low = Vector3I.Floor(local.Min / walked.GridSize);
            Vector3I high = Vector3I.Ceiling(local.Max / walked.GridSize);
            _touching.Clear();
            _others.Clear();
            int read = 0, lookups = 0;
            foreach (MySlimBlock block in walked.GetBlocks())
            {
                Vector3I min = Vector3I.Max(block.Min, low);
                Vector3I max = Vector3I.Min(block.Max, high);
                for (int x = min.X; x <= max.X; x++)
                for (int y = min.Y; y <= max.Y; y++)
                for (int z = min.Z; z <= max.Z; z++)
                {
                    if (++read > MaxCellsRead / pairs || lookups > MaxReadLookups / pairs) goto read;
                    var cell = Tuple(Vector3D.Transform(walked.GridIntegerToWorld(new Vector3I(x, y, z)), toTested));
                    if (StationSamples.CountIn(group, cell, default, group.Inside, 1, ref lookups) > 0) group.Cells.Add(cell);
                    else if (StationSamples.CountIn(group, cell, default, group.Touching, 1, ref lookups) > 0) _touching.Add(cell);
                    else _others.Add(cell);
                }
            }
            read:
            group.Colliding = group.Cells.Count > 0;
            StationSamples.Thin(group.Cells, MaxCells);
            // Some room is kept for the rest, which may run into another part of the station on the way out
            AddSome(group.Cells, _touching, MaxCells * 3 / 4);
            AddSome(group.Cells, _others, MaxCells);
            if (group.Cells.Count > 0) _samples.Add(group);
        }

        private static void AddSome(List<(double, double, double)> cells, List<(double, double, double)> more, int max)
        {
            StationSamples.Thin(more, Math.Max(0, max - cells.Count));
            cells.AddRange(more);
        }

        private static (double X, double Y, double Z) Tuple(Vector3D v) => (v.X, v.Y, v.Z);

        /// <summary>The centre and the eight corners of a cell, as offsets in cells of the tested grid.</summary>
        private static (double X, double Y, double Z)[] Corners(MyCubeGrid walked, MatrixD toTested, double half)
        {
            MatrixD m = walked.WorldMatrix;
            Vector3D x = Vector3D.TransformNormal(m.Right * half, toTested);
            Vector3D y = Vector3D.TransformNormal(m.Up * half, toTested);
            Vector3D z = Vector3D.TransformNormal(m.Backward * half, toTested);
            var points = new (double X, double Y, double Z)[9];
            for (int i = 0; i < 8; i++) points[i + 1] = Tuple(((i & 1) == 0 ? x : -x) + ((i & 2) == 0 ? y : -y) + ((i & 4) == 0 ? z : -z));
            return points;
        }
    }
}
