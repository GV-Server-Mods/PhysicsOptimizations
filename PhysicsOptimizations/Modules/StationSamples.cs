using System;
using System.Collections.Generic;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// The sample points of a ship's and a station's blocks, and how many lie in the other one's blocks after a move.
    /// Each part of either is one group. No game types, so the search and its limits can be tested.
    /// </summary>
    public sealed class StationSamples
    {
        /// <summary>Block lookups for one way out. Past it that way counts as blocked, the next one starts afresh.</summary>
        public const int MaxLookupsPerWay = 90000;
        /// <summary>For all ways together: keeps a big ship in a big station to about one tick of the game thread.</summary>
        public const int MaxLookups = 500000;
        /// <summary>Cells tested in all the groups that touch nothing yet, together.</summary>
        private const int MaxIdleCells = 500;

        public sealed class Group
        {
            /// <summary>True if the tested grid has a block in this cell. Only asked between Min and Max.</summary>
            public Func<int, int, int, bool> Has;
            /// <summary>A way in the world, per metre, in cells of the tested grid.</summary>
            public Func<(double X, double Y, double Z), (double X, double Y, double Z)> PerMeter;
            /// <summary>The centre and corners of one cell, just inside and just outside its edges.</summary>
            public (double X, double Y, double Z)[] Inside, Touching;
            public (int X, int Y, int Z) Min, Max;
            /// <summary>True if some of the cells are in the tested grid's blocks now.</summary>
            public bool Colliding;
            public readonly List<(double X, double Y, double Z)> Cells = new List<(double X, double Y, double Z)>();
            internal int LastHit;
        }

        private readonly List<Group> _groups = new List<Group>();
        private int _way, _total;

        public int Count => _groups.Count;

        public void Clear()
        {
            _groups.Clear();
            _way = _total = 0;
        }

        public void Add(Group group) => _groups.Add(group);

        /// <summary>Many parts near the station share their cells, so that one look at all of them stays cheap.</summary>
        public void ShareCells()
        {
            int most = Math.Max(20, MaxIdleCells / Math.Max(1, _groups.Count));
            foreach (Group group in _groups)
            {
                if (!group.Colliding) Thin(group.Cells, most);
            }
        }

        public static void Thin<T>(List<T> cells, int max)
        {
            int count = cells.Count;
            if (count <= max) return;
            for (int i = 0; i < max; i++) cells[i] = cells[(int)((long)i * count / max)];
            cells.RemoveRange(max, count - max);
        }

        public void NextWay()
        {
            _total += _way;
            _way = 0;
        }

        /// <summary>See <see cref="StationExitRules.HitsAt"/>.</summary>
        public int Hits((double X, double Y, double Z) way, double meters, bool touching, int limit)
        {
            int hits = 0;
            for (int g = 0; g < _groups.Count; g++)
            {
                Group group = _groups[g];
                (double x, double y, double z) = group.PerMeter(way);
                (double X, double Y, double Z) move = (x * meters, y * meters, z * meters);
                var points = touching ? group.Touching : group.Inside;
                int count = group.Cells.Count;
                for (int i = 0; i < count; i++)
                {
                    // What was in the way a step ago mostly still is: a blocked place is found out at once
                    int index = (group.LastHit + i) % count;
                    if (_way > MaxLookupsPerWay || _total + _way > MaxLookups) return limit;
                    int inCell = CountIn(group, group.Cells[index], move, points, limit - hits, ref _way);
                    if (inCell == 0) continue;
                    hits += inCell;
                    if (hits < limit) continue;
                    group.LastHit = index;
                    _groups.RemoveAt(g);
                    _groups.Insert(0, group);
                    return hits;
                }
            }
            return hits;
        }

        /// <summary>How many of a cell's points are in blocks of the tested grid. Points beside the whole grid cost no lookup.</summary>
        public static int CountIn(Group group, (double X, double Y, double Z) cell, (double X, double Y, double Z) move,
            (double X, double Y, double Z)[] points, int limit, ref int lookups)
        {
            int hits = 0;
            foreach (var point in points)
            {
                int x = (int)Math.Round(cell.X + move.X + point.X), y = (int)Math.Round(cell.Y + move.Y + point.Y), z = (int)Math.Round(cell.Z + move.Z + point.Z);
                if (x < group.Min.X || y < group.Min.Y || z < group.Min.Z || x > group.Max.X || y > group.Max.Y || z > group.Max.Z) continue;
                lookups++;
                if (group.Has(x, y, z) && ++hits >= limit) break;
            }
            return hits;
        }
    }
}
