using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PhysicsOptimizer.Modules
{
    /// <summary>How Havok treats an awake body: only a simulated one is moved by the solver.</summary>
    public enum AwakeMotion : byte
    {
        Simulated,
        Fixed,
        Keyframed,
        Phantom,
    }

    /// <summary>One awake grid in the awake list.</summary>
    public sealed class AwakeGrid
    {
        public string Name;
        public long Id;
        public int Blocks;
        public AwakeKind Kind;
        public AwakeReason Reason;
        /// <summary>The vehicle's main grid: the grid itself, or the grid its wheel or rotor part hangs on.</summary>
        public long Vehicle;
        public AwakeMotion Motion;
    }

    /// <summary>An awake body that is no grid, character, floating object or debris: a block's own body, a missile, a meteor.</summary>
    public sealed class AwakeOther
    {
        /// <summary>The entity's class.</summary>
        public string Type;
        /// <summary>For a block's body: the block's type, and the grid it sits on.</summary>
        public string Block;
        public string Grid;
        public AwakeMotion Motion;
    }

    /// <summary>Counts awake bodies by kind and awake vehicles by reason, and writes the awake list. Game-free.</summary>
    public sealed class AwakeTally
    {
        private const int ListedOtherTypes = 10;
        private const int MaxOthers = 20_000;

        private readonly int[] _bodies = new int[Enum.GetValues(typeof(AwakeKind)).Length];
        private readonly HashSet<long> _seen = new HashSet<long>();

        public int Bodies { get; private set; }
        public int Clusters;
        public readonly List<AwakeGrid> Grids = new List<AwakeGrid>();
        public readonly List<AwakeOther> Others = new List<AwakeOther>();

        public int BodiesOf(AwakeKind kind) => _bodies[(int)kind];

        public void AddBody(AwakeKind kind)
        {
            Bodies++;
            _bodies[(int)kind]++;
        }

        /// <summary>A grid with two awake bodies is listed once. Returns false if it was already listed.</summary>
        public bool AddGrid(long id, string name, int blocks, AwakeKind kind, AwakeReason reason, long vehicle = 0, AwakeMotion motion = AwakeMotion.Simulated)
        {
            if (!_seen.Add(id)) return false;
            Grids.Add(new AwakeGrid { Id = id, Name = Name(name), Blocks = blocks, Kind = kind, Reason = reason, Vehicle = vehicle == 0 ? id : vehicle, Motion = motion });
            return true;
        }

        /// <summary>Counts the body as Other too.</summary>
        public void AddOther(string type, string block, string grid, AwakeMotion motion)
        {
            AddBody(AwakeKind.Other);
            if (Others.Count >= MaxOthers) return;
            Others.Add(new AwakeOther { Type = CostReport.Clean(type), Block = CostReport.Clean(block), Grid = block == null ? null : Name(grid), Motion = motion });
        }

        // Player names go into the Server Costs report and chat: the report's cleaning keeps them on one line
        private static string Name(string name)
        {
            string clean = CostReport.Clean(name);
            return clean.Length > 0 ? clean : "(no name)";
        }

        public static string Describe(AwakeMotion motion) => motion switch
        {
            AwakeMotion.Fixed => "fixed",
            AwakeMotion.Keyframed => "keyframed",
            AwakeMotion.Phantom => "phantom",
            _ => "simulated"
        };

        private sealed class Vehicle
        {
            public AwakeGrid Main;
            public int Wheels, Parts;
        }

        /// <summary>The vehicles: a main grid with the wheels and parts awake with it. A wheel whose vehicle sleeps stands alone.</summary>
        private List<Vehicle> Vehicles()
        {
            var byId = new Dictionary<long, Vehicle>();
            foreach (AwakeGrid grid in Grids.Where(g => g.Vehicle == g.Id)) byId[grid.Id] = new Vehicle { Main = grid };
            var loose = new List<Vehicle>();
            foreach (AwakeGrid grid in Grids.Where(g => g.Vehicle != g.Id))
            {
                if (!byId.TryGetValue(grid.Vehicle, out Vehicle vehicle))
                {
                    loose.Add(new Vehicle { Main = grid });
                    continue;
                }
                if (grid.Kind == AwakeKind.Wheel) vehicle.Wheels++;
                else vehicle.Parts++;
            }
            return byId.Values.Concat(loose).ToList();
        }

        private static string ReasonOf(AwakeGrid grid) => grid.Kind == AwakeKind.Station
            ? "station, " + Describe(grid.Motion) + " (the sleep check leaves stations alone)"
            : SleepContactRules.Describe(grid.Reason);

        /// <summary>The list: totals, bodies by kind and what the other bodies are, vehicles by reason, then the largest vehicles.</summary>
        public List<string> Lines(int maxGrids)
        {
            var lines = new List<string>();
            List<Vehicle> vehicles = Vehicles();
            int stations = vehicles.Count(v => v.Main.Kind == AwakeKind.Station);
            lines.Add(string.Format(CultureInfo.InvariantCulture, "{0:N0} awake bodies in {1:N0} physics clusters: {2:N0} vehicles and {3:N0} stations, {4:N0} grids in all",
                Bodies, Clusters, vehicles.Count - stations, stations, Grids.Count));
            foreach (AwakeKind kind in Enum.GetValues(typeof(AwakeKind)))
            {
                if (_bodies[(int)kind] > 0) lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,6:N0}  {1}", _bodies[(int)kind], SleepContactRules.Describe(kind)));
            }
            OtherLines(lines);
            if (Grids.Count == 0) return lines;

            lines.Add("Awake vehicles and stations by what keeps them awake (wheels and parts count with their vehicle):");
            foreach (var group in vehicles.GroupBy(v => ReasonOf(v.Main)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,6:N0}  {1}", group.Count(), group.Key));
            }

            int shown = Math.Min(Math.Max(0, maxGrids), vehicles.Count);
            if (shown == 0) return lines;
            lines.Add(string.Format(CultureInfo.InvariantCulture, "Largest {0} awake vehicles and stations:", shown));
            foreach (Vehicle v in vehicles.OrderByDescending(v => v.Main.Blocks).ThenBy(v => v.Main.Id).Take(shown))
            {
                string with = (v.Wheels > 0 ? string.Format(CultureInfo.InvariantCulture, ", {0} wheels", v.Wheels) : "")
                    + (v.Parts > 0 ? string.Format(CultureInfo.InvariantCulture, ", {0} rotor, hinge or piston parts", v.Parts) : "");
                lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,6:N0} blocks  {1} ({2}), {3}{4}: {5}", v.Main.Blocks, v.Main.Name, v.Main.Id,
                    SleepContactRules.Describe(v.Main.Kind).TrimEnd('s'), with, ReasonOf(v.Main)));
            }
            return lines;
        }

        /// <summary>The other bodies by entity type, and for blocks by block type, with how Havok treats them.</summary>
        private void OtherLines(List<string> lines)
        {
            if (Others.Count == 0) return;
            lines.Add("  The other bodies: simulated ones Havok moves; fixed, keyframed and phantom ones it does not solve");
            var groups = Others.GroupBy(o => (o.Type, o.Block)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Type, StringComparer.Ordinal).ToList();
            foreach (var g in groups.Take(ListedOtherTypes))
            {
                string motions = string.Join(", ", g.GroupBy(o => o.Motion).OrderBy(m => m.Key).Select(m => string.Format(CultureInfo.InvariantCulture, "{0} {1}", m.Count(), Describe(m.Key))));
                string what = string.IsNullOrEmpty(g.Key.Block) ? g.Key.Type : g.Key.Block + " (" + g.Key.Type + ")";
                string[] grids = g.Where(o => o.Grid != null).GroupBy(o => o.Grid).OrderByDescending(x => x.Count()).Select(x => x.Key).ToArray();
                string on = grids.Length == 0 ? "" : " on " + string.Join(", ", grids.Take(2)) + (grids.Length > 2 ? string.Format(CultureInfo.InvariantCulture, " and {0} more grids", grids.Length - 2) : "");
                lines.Add(string.Format(CultureInfo.InvariantCulture, "    {0,6:N0}  {1}: {2}{3}", g.Count(), what, motions, on));
            }
            if (groups.Count > ListedOtherTypes) lines.Add(string.Format(CultureInfo.InvariantCulture, "            and {0} more types", groups.Count - ListedOtherTypes));
        }
    }
}
