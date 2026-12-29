using System;
using System.Collections.Generic;

namespace PhysicsOptimizer.Modules
{
    /// <summary>One timed thing in the server cost report. Times are Stopwatch ticks.</summary>
    public sealed class CostRow
    {
        internal long ThisTick;

        public CostRow(string mod, string name)
        {
            Mod = mod;
            Name = name;
        }

        /// <summary>Who it belongs to: mod name and Workshop ID, "Space Engineers", or a plugin.</summary>
        public string Mod { get; }

        /// <summary>Full class name.</summary>
        public string Name { get; }

        public long Total { get; internal set; }

        /// <summary>Total without the time of other timed things that ran inside it.</summary>
        public long Own { get; internal set; }

        /// <summary>The most it took in a single tick.</summary>
        public long Worst { get; internal set; }

        public long Calls { get; internal set; }
    }

    /// <summary>
    /// Adds up nested timings on the game thread. Game-free, and the clock is passed in, so it is unit tested.
    /// It never throws on a missing start or end: a mod that swallows an exception skips the end of whatever it called.
    /// </summary>
    public sealed class CostTally
    {
        private struct Frame
        {
            public CostRow Row;
            public object Owner;
            public long Start;
            public long Inner;
        }

        private readonly Frame[] _open;
        private readonly List<CostRow> _rows = new();
        private int _depth;

        public CostTally(int maxDepth = 64)
        {
            _open = new Frame[maxDepth];
        }

        public CostRow AddRow(string mod, string name)
        {
            var row = new CostRow(mod, name);
            _rows.Add(row);
            return row;
        }

        /// <summary>Starts timing. <paramref name="owner"/> is the object being updated, and is what ends it.</summary>
        public void Open(CostRow row, object owner, long now)
        {
            if (_depth == _open.Length) return;
            _open[_depth++] = new Frame { Row = row, Owner = owner, Start = now };
        }

        /// <summary>Ends the innermost timing of this owner. Returns how long it took, or -1 if none was running.</summary>
        public long Close(object owner, long now)
        {
            int at = _depth - 1;
            while (at >= 0 && !ReferenceEquals(_open[at].Owner, owner)) at--;
            if (at < 0) return -1;

            Frame frame = _open[at];
            // Anything still open above it never got its end: drop it
            DropAbove(at);
            long took = Math.Max(0, now - frame.Start);
            frame.Row.ThisTick += took;
            frame.Row.Own += Math.Max(0, took - frame.Inner);
            frame.Row.Calls++;
            if (at > 0) _open[at - 1].Inner += took;
            return took;
        }

        /// <summary>Call between ticks, when nothing can be running.</summary>
        public void EndTick()
        {
            DropAbove(0);
            foreach (CostRow row in _rows)
            {
                if (row.ThisTick == 0) continue;
                row.Total += row.ThisTick;
                if (row.ThisTick > row.Worst) row.Worst = row.ThisTick;
                row.ThisTick = 0;
            }
        }

        /// <summary>Zeroes every row, for the end of the warm-up.</summary>
        public void Clear()
        {
            DropAbove(0);
            foreach (CostRow row in _rows)
            {
                row.ThisTick = row.Total = row.Own = row.Worst = row.Calls = 0;
            }
        }

        private void DropAbove(int depth)
        {
            while (_depth > depth) _open[--_depth] = default;
        }
    }
}
