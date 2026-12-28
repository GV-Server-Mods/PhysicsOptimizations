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
        /// <summary>A few milliseconds of the game thread at most, shared out evenly between the grid pairs. Cells past it are not looked at.</summary>
        private const int MaxCellsRead = 40000;
        /// <summary>The same for the search itself. Past it every way counts as blocked.</summary>
        private const int MaxLookups = 150000;

        private sealed class GridPair
        {
            public MyCubeGrid Tested;
            /// <summary>Centres of the finer grid's cells, in cells of the tested grid.</summary>
            public readonly List<Vector3D> Cells = new List<Vector3D>();
            public Vector3D[] Inside;
            public Vector3D[] Touching;
            public MatrixD ToTested;
            /// <summary>+1 if the ship's cells are walked, -1 if the station's are: they then go the other way.</summary>
            public int Sign;
        }

        private readonly List<GridPair> _pairs = new List<GridPair>();
        private readonly List<MyCubeGrid> _ship = new List<MyCubeGrid>();
        private readonly List<MyCubeGrid> _station = new List<MyCubeGrid>();
        private readonly List<(MyCubeGrid Walked, MyCubeGrid Tested, int Sign)> _near = new List<(MyCubeGrid, MyCubeGrid, int)>();
        private readonly List<Vector3D> _touching = new List<Vector3D>();
        private readonly List<Vector3D> _others = new List<Vector3D>();
        private int _lookups;

        public void FindExits(MyCubeGrid ship, MyCubeGrid station, Vector3D up, double pushMeters, double reachMeters, List<PairExit> exits)
        {
            exits.Clear();
            GridUtils.GetMechanicalGroupMembers(ship, _ship);
            GridUtils.GetMechanicalGroupMembers(station, _station);
            _pairs.Clear();
            _near.Clear();
            _lookups = 0;
            try
            {
                var axes = new List<(double, double, double)>();
                AddAxes(axes, ship.WorldMatrix);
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
                foreach (var (walked, tested, sign) in _near) AddPair(walked, tested, sign, reachMeters, MaxCellsRead / _near.Count);
                if (_pairs.Count == 0) return;
                StationExitRules.Find(axes, (up.X, up.Y, up.Z), Hits, pushMeters, reachMeters, exits);
            }
            finally
            {
                _pairs.Clear();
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

        private void AddPair(MyCubeGrid walked, MyCubeGrid tested, int sign, double reach, int maxCellsRead)
        {
            MatrixD toTested = tested.PositionComp.WorldMatrixNormalizedInv * MatrixD.CreateScale(1.0 / tested.GridSize);
            var pair = new GridPair
            {
                Tested = tested,
                ToTested = toTested,
                Sign = sign,
                Inside = Corners(walked, toTested, walked.GridSize * 0.5 - Margin),
                Touching = Corners(walked, toTested, walked.GridSize * 0.5 + Margin)
            };

            BoundingBoxD area = tested.PositionComp.WorldAABB;
            area.Inflate(reach + walked.GridSize);
            BoundingBoxD local = area.TransformFast(walked.PositionComp.WorldMatrixNormalizedInv);
            Vector3I low = Vector3I.Floor(local.Min / walked.GridSize);
            Vector3I high = Vector3I.Ceiling(local.Max / walked.GridSize);
            _touching.Clear();
            _others.Clear();
            int read = 0;
            foreach (MySlimBlock block in walked.GetBlocks())
            {
                Vector3I min = Vector3I.Max(block.Min, low);
                Vector3I max = Vector3I.Min(block.Max, high);
                for (int x = min.X; x <= max.X; x++)
                for (int y = min.Y; y <= max.Y; y++)
                for (int z = min.Z; z <= max.Z; z++)
                {
                    if (++read > maxCellsRead) goto read;
                    Vector3D cell = Vector3D.Transform(walked.GridIntegerToWorld(new Vector3I(x, y, z)), toTested);
                    if (Count(tested, cell, pair.Inside, 1) > 0) pair.Cells.Add(cell);
                    else if (Count(tested, cell, pair.Touching, 1) > 0) _touching.Add(cell);
                    else _others.Add(cell);
                }
            }
            read:
            Thin(pair.Cells, MaxCells);
            // Some room is kept for the rest, which may run into another part of the station on the way out
            AddSome(pair.Cells, _touching, MaxCells * 3 / 4);
            AddSome(pair.Cells, _others, MaxCells);
            if (pair.Cells.Count > 0) _pairs.Add(pair);
        }

        private static void Thin(List<Vector3D> cells, int max)
        {
            int count = cells.Count;
            if (count <= max) return;
            for (int i = 0; i < max; i++) cells[i] = cells[(int)((long)i * count / max)];
            cells.RemoveRange(max, count - max);
        }

        private static void AddSome(List<Vector3D> cells, List<Vector3D> more, int max)
        {
            Thin(more, Math.Max(0, max - cells.Count));
            cells.AddRange(more);
        }

        /// <summary>The centre and the eight corners of a cell, as offsets in cells of the tested grid.</summary>
        private static Vector3D[] Corners(MyCubeGrid walked, MatrixD toTested, double half)
        {
            MatrixD m = walked.WorldMatrix;
            Vector3D x = Vector3D.TransformNormal(m.Right * half, toTested);
            Vector3D y = Vector3D.TransformNormal(m.Up * half, toTested);
            Vector3D z = Vector3D.TransformNormal(m.Backward * half, toTested);
            var points = new Vector3D[9];
            for (int i = 0; i < 8; i++) points[i + 1] = ((i & 1) == 0 ? x : -x) + ((i & 2) == 0 ? y : -y) + ((i & 4) == 0 ? z : -z);
            return points;
        }

        private int Hits((double X, double Y, double Z) way, double meters, bool touching, int limit)
        {
            int hits = 0;
            foreach (GridPair pair in _pairs)
            {
                Vector3D move = Vector3D.TransformNormal(new Vector3D(way.X, way.Y, way.Z) * (meters * pair.Sign), pair.ToTested);
                Vector3D[] points = touching ? pair.Touching : pair.Inside;
                foreach (Vector3D cell in pair.Cells)
                {
                    if ((_lookups += points.Length) > MaxLookups) return limit;
                    hits += Count(pair.Tested, cell + move, points, limit - hits);
                    if (hits >= limit) return hits;
                }
            }
            return hits;
        }

        private static int Count(MyCubeGrid tested, Vector3D cell, Vector3D[] points, int limit)
        {
            int hits = 0;
            foreach (Vector3D point in points)
            {
                if (tested.CubeExists(Vector3I.Round(cell + point)) && ++hits >= limit) break;
            }
            return hits;
        }
    }
}
