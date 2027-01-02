using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PhysicsOptimizer.Modules
{
    /// <summary>One of the game's own timers (MySimpleProfiler): a mod, or a part of the game.</summary>
    public sealed class GameTimer
    {
        public string Name;
        public bool IsMod;
        public long Microseconds;
        public long WorstMicroseconds;
    }

    /// <summary>What one measurement collected, with no game types, so the report can be unit tested.</summary>
    public sealed class CostData
    {
        public DateTime Finished;
        /// <summary>Set when the run ended before its time.</summary>
        public string EndedEarly;
        public double Seconds;
        public int Ticks;
        /// <summary>Stopwatch ticks in a millisecond.</summary>
        public double ClockPerMs = 1;

        public long WorldUpdate;
        public long WorstWorldUpdate;
        public int SlowTicks;

        public List<CostRow> Session = new();
        public List<CostRow> Logic = new();

        /// <summary>False when that part could not be hooked; the reason is in <see cref="Notes"/>.</summary>
        public bool SessionMeasured = true;
        public bool LogicMeasured = true;

        /// <summary>The game's own timers, or null when they are off.</summary>
        public List<GameTimer> GameTimers;

        /// <summary>Report label by the bare mod name the game's timers use.</summary>
        public Dictionary<string, string> ModLabels = new();

        /// <summary>Null without Water Mod, or when its grid component could not be read.</summary>
        public WaterCosts Water;
        public string WaterLabel;
        public string WaterStatus = "";
        /// <summary>What Physics Optimizer itself did to Water Mod during the run.</summary>
        public string WaterSwitches = "";

        /// <summary>Null when the physics could not be split; the reason is in <see cref="PhysicsStatus"/>.</summary>
        public PhysicsCosts Physics;
        public string PhysicsStatus = "";
        /// <summary>Every cluster timing with each ship's work, saved beside the report.</summary>
        public string PhysicsCsv = "";

        /// <summary>Entity counts and the like, one per line.</summary>
        public List<string> World = new();
        /// <summary>The awake list, taken at the end of the run.</summary>
        public List<string> Awake = new();
        public List<string> Notes = new();
        public double NanosecondsPerTiming;
        public int[] GarbageCollections = new int[3];
    }

    /// <summary>Turns a measurement into plain text an admin can paste. Numbers stand left, so long names never break the columns.</summary>
    public static class CostReport
    {
        private const double TickBudgetMs = 1000.0 / 60.0;
        private const double SmallestShownMs = 0.005;
        private const int TopCosts = 10;
        private const int TopGrids = 15;

        public static string ModLabel(string name, ulong workshopId, string service)
        {
            name = Clean(name);
            if (workshopId == 0) return (name.Length == 0 ? "Unnamed mod" : name) + " (local mod)";
            string site = string.IsNullOrEmpty(service) || service.Equals("Steam", StringComparison.OrdinalIgnoreCase) ? "Workshop" : Clean(service);
            string id = workshopId.ToString(CultureInfo.InvariantCulture);
            return name.Length == 0 ? $"{site} {id}" : $"{name} ({site} {id})";
        }

        /// <summary>Names come from mods and players: keep them on one line, without control or icon characters.</summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                bool drop = char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.PrivateUse || c == '`';
                char kept = drop ? ' ' : c;
                if (kept == ' ' && (sb.Length == 0 || sb[sb.Length - 1] == ' ')) continue;
                sb.Append(kept);
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>The whole report.</summary>
        public static string Build(CostData data)
        {
            var sb = new StringBuilder();
            Heading(sb, data);
            if (data.Ticks == 0)
            {
                sb.AppendLine().AppendLine("Nothing was measured: the world did not run. An empty server with \"Pause game when empty\" on stands still.");
                Notes(sb, data);
                return sb.ToString();
            }

            Biggest(sb, data);
            WhereTheTickGoes(sb, data);
            PhysicsReport.Write(sb, data);
            ByMod(sb, data);
            Rows(sb, data, "SESSION COMPONENTS (one per line, a mod can have several)", data.Session, data.SessionMeasured);
            Rows(sb, data, "MOD LOGIC ON BLOCKS AND ENTITIES (runs inside MySector)", data.Logic, data.LogicMeasured);
            Water(sb, data);
            GameAreas(sb, data);
            WorldAndNotes(sb, data);
            Next(sb);
            return sb.ToString();
        }

        /// <summary>The few lines that fit in chat.</summary>
        public static string Summary(CostData data)
        {
            var sb = new StringBuilder();
            Heading(sb, data);
            if (data.Ticks == 0) sb.AppendLine("Nothing was measured: the world did not run.");
            else
            {
                Biggest(sb, data);
                PhysicsReport.Summary(sb, data, Costliest(data).FirstOrDefault());
            }
            return sb.ToString().TrimEnd();
        }

        private static void Heading(StringBuilder sb, CostData d)
        {
            sb.AppendLine("PHYSICS OPTIMIZER SERVER COSTS");
            double simSpeed = d.Seconds > 0 ? d.Ticks / d.Seconds / 60.0 : 0;
            Line(sb, "{0:yyyy-MM-dd HH:mm}, measured {1:F0} s, {2:N0} ticks, sim speed {3:F2}", d.Finished, d.Seconds, d.Ticks, simSpeed);
            if (d.EndedEarly != null) sb.AppendLine("Ended early: " + d.EndedEarly);
            Line(sb, "Times are game thread milliseconds per tick. At full sim speed a tick has {0:F1} ms.", TickBudgetMs);
        }

        private static IEnumerable<CostRow> WaterRow(CostData d)
        {
            if (d.Water == null) yield break;
            var row = new CostRow(d.WaterLabel, "its grids, block checks included (see WATER MOD)");
            foreach (WaterGridKind kind in AllKinds) row.Own += d.Water.Kind(kind).Time;
            yield return row;
        }

        private static IEnumerable<CostRow> Costliest(CostData d) => d.Session.Concat(d.Logic).Concat(WaterRow(d)).OrderByDescending(r => r.Own);

        private static void Biggest(StringBuilder sb, CostData d)
        {
            sb.AppendLine().AppendLine("BIGGEST COSTS (each without what is listed separately inside it)");
            if (!d.SessionMeasured || !d.LogicMeasured) sb.AppendLine("  Incomplete: part of the timing could not start, see NOTES.");
            var top = Costliest(d).Take(TopCosts);
            foreach (CostRow row in top)
            {
                double ms = PerTick(d, row.Own);
                if (ms < SmallestShownMs) break;
                Line(sb, "{0,9:F3} {1,5:F1}%  {2} | {3}", ms, Share(d, row.Own), row.Mod, row.Name);
            }
        }

        private static void WhereTheTickGoes(StringBuilder sb, CostData d)
        {
            sb.AppendLine().AppendLine("WHERE A TICK GOES");
            double real = d.Seconds * 1000.0 / d.Ticks;
            double world = PerTick(d, d.WorldUpdate);
            Line(sb, "{0,9:F3}  real time from one tick to the next", real);
            Line(sb, "{0,9:F3}  world update (worst {1:F1} ms, {2:F1}% of ticks over {3:F1} ms)", world, d.WorstWorldUpdate / d.ClockPerMs, 100.0 * d.SlowTicks / d.Ticks, TickBudgetMs);
            if (d.SessionMeasured)
            {
                double session = PerTick(d, d.Session.Sum(r => r.Total));
                Line(sb, "{0,9:F3}    session components, game and mods", session);
                Line(sb, "{0,9:F3}    the rest: player sync, finished background jobs, saving", Math.Max(0, world - session));
            }
            GameTimer frame = d.GameTimers?.FirstOrDefault(t => !t.IsMod && t.Name == "UpdateFrame");
            if (frame != null)
            {
                double busy = frame.Microseconds / 1000.0 / d.Ticks;
                Line(sb, "{0,9:F3}  outside the world update: Torch plugins and the game loop", Math.Max(0, busy - world));
                Line(sb, "{0,9:F3}  between ticks: network intake, and waiting when the server keeps up", Math.Max(0, real - busy));
            }
            else
            {
                Line(sb, "{0,9:F3}  outside it: network intake, Torch plugins, waiting when the server keeps up", Math.Max(0, real - world));
            }
            sb.AppendLine($"           garbage collections in the run: {d.GarbageCollections[0]} small, {d.GarbageCollections[1]} medium, {d.GarbageCollections[2]} large");
        }

        private sealed class ModCost
        {
            public double Whole;
            public double Session;
            public double Logic;
            public double Largest => Math.Max(Whole, Session + Logic);
            public double Elsewhere => Math.Max(0, Whole - Session - Logic);
        }

        private static void ByMod(StringBuilder sb, CostData d)
        {
            var mods = new Dictionary<string, ModCost>();
            ModCost Of(string label) => mods.TryGetValue(label, out ModCost cost) ? cost : mods[label] = new ModCost();

            // The game itself has a session row for nearly everything, so only mods belong here
            var known = new HashSet<string>(d.ModLabels.Values);
            foreach (CostRow row in d.Session.Where(r => known.Contains(r.Mod))) Of(row.Mod).Session += PerTick(d, row.Total);
            foreach (CostRow row in d.Logic.Where(r => known.Contains(r.Mod))) Of(row.Mod).Logic += PerTick(d, row.Total);
            foreach (GameTimer timer in (d.GameTimers ?? new()).Where(t => t.IsMod))
            {
                string label = timer.Name != null && d.ModLabels.TryGetValue(timer.Name, out string found) ? found : Clean(timer.Name);
                Of(label).Whole += timer.Microseconds / 1000.0 / d.Ticks;
            }

            sb.AppendLine().AppendLine("BY MOD");
            if (d.GameTimers == null)
            {
                sb.AppendLine("  Without the game's own timers (see NOTES), work mods do in event handlers is not shown.");
                sb.AppendLine("    total   session  on blocks");
            }
            else
            {
                sb.AppendLine("    total   session  on blocks  elsewhere (event handlers, messages, finished jobs)");
            }

            int hidden = 0;
            foreach (KeyValuePair<string, ModCost> mod in mods.OrderByDescending(m => m.Value.Largest))
            {
                ModCost c = mod.Value;
                if (c.Largest < SmallestShownMs) { hidden++; continue; }
                if (d.GameTimers == null) Line(sb, "{0,9:F3} {1,9:F3}  {2,9:F3}  {3}", c.Largest, c.Session, c.Logic, mod.Key);
                else Line(sb, "{0,9:F3} {1,9:F3}  {2,9:F3}  {3,9:F3}  {4}", c.Largest, c.Session, c.Logic, c.Elsewhere, mod.Key);
            }
            if (mods.Count == 0) sb.AppendLine("  No mod code was seen.");
            if (hidden > 0) Line(sb, "  and {0} more under {1} ms", hidden, SmallestShownMs);
        }

        private static void Rows(StringBuilder sb, CostData d, string title, List<CostRow> rows, bool measured)
        {
            sb.AppendLine().AppendLine(title);
            if (!measured)
            {
                sb.AppendLine("  Not measured, see NOTES.");
                return;
            }

            sb.AppendLine("  ms/tick     worst  share    calls/tick  mod | class");
            int hidden = 0;
            long hiddenTime = 0;
            foreach (CostRow row in rows.OrderByDescending(r => r.Total))
            {
                double ms = PerTick(d, row.Total);
                if (ms < SmallestShownMs)
                {
                    if (row.Calls > 0) hidden++;
                    hiddenTime += row.Total;
                    continue;
                }
                Line(sb, "{0,9:F3} {1,9:F2} {2,5:F1}%  {3,12:F1}  {4} | {5}", ms, row.Worst / d.ClockPerMs, Share(d, row.Total), (double)row.Calls / d.Ticks, row.Mod, row.Name);
            }
            if (hidden > 0) Line(sb, "  and {0} more under {1} ms, together {2:F3} ms", hidden, SmallestShownMs, PerTick(d, hiddenTime));
            else if (rows.Count == 0) sb.AppendLine("  None ran.");
        }

        private static readonly WaterGridKind[] AllKinds = { WaterGridKind.Station, WaterGridKind.LargeShip, WaterGridKind.SmallGrid };

        private static string KindName(WaterGridKind kind) => kind switch
        {
            WaterGridKind.Station => "stations",
            WaterGridKind.LargeShip => "large ships",
            _ => "small grids"
        };

        private static void Water(StringBuilder sb, CostData d)
        {
            sb.AppendLine().AppendLine("WATER MOD");
            if (!string.IsNullOrEmpty(d.WaterStatus)) sb.AppendLine("  " + d.WaterStatus);
            if (d.Water == null) return;

            WaterCosts w = d.Water;
            long all = AllKinds.Sum(k => w.Kind(k).Time);
            Line(sb, "{0,9:F3}  all its grids together", PerTick(d, all));
            CostRow[] ownSession = d.Session.Where(r => r.Mod == d.WaterLabel).ToArray();
            if (ownSession.Length > 0) Line(sb, "{0,9:F3}  the rest of it: characters, loose items, waves", PerTick(d, Math.Max(0, ownSession.Sum(r => r.Total) - all)));

            sb.AppendLine().AppendLine("  Block checks: it goes through every block of a grid in or near the water.");
            sb.AppendLine("  ms/tick  checks/s  blocks/tick  ns/block  no-check ms/tick  grids checked");
            foreach (WaterGridKind kind in AllKinds)
            {
                WaterCounts c = w.Kind(kind);
                WaterGridCounts[] grids = w.Grids.Values.Where(g => g.Kind == kind && g.Updates > 0).ToArray();
                double nsPerBlock = c.BlocksChecked == 0 ? 0 : c.CheckTime / d.ClockPerMs * 1e6 / c.BlocksChecked;
                Line(sb, "{0,9:F3} {1,9:F1} {2,12:N1} {3,9:F0}  {4,16:F3}  {5} of {6} {7}", PerTick(d, c.CheckTime), c.Checks / d.Seconds,
                    (double)c.BlocksChecked / d.Ticks, nsPerBlock, PerTick(d, c.Time - c.CheckTime), grids.Count(g => g.Checks > 0), grids.Length, KindName(kind));
            }
            Line(sb, "  Most stations checked in one tick: {0}", w.MostStationChecksInOneTick);

            if (d.WaterSwitches.Length > 0) sb.AppendLine().AppendLine("  " + d.WaterSwitches);
            if (AllKinds.Any(k => w.Kind(k).Skipped > 0))
            {
                sb.AppendLine("  Updates skipped per tick: " + string.Join(", ", AllKinds.Select(k => string.Format(CultureInfo.InvariantCulture, "{0:N1} of {1:N1} for {2}",
                    (double)w.Kind(k).Skipped / d.Ticks, (double)w.Kind(k).Updates / d.Ticks, KindName(k)))));
            }

            if (AllKinds.Any(k => w.Kind(k).Held > 0))
                sb.AppendLine("  Ship checks put off per second: " + string.Join(", ", AllKinds.Skip(1).Select(k => string.Format(CultureInfo.InvariantCulture, "{0:N1} for {1}", w.Kind(k).Held / d.Seconds, KindName(k)))));

            long lost = AllKinds.Sum(k => w.Kind(k).LostChecks);
            long total = AllKinds.Sum(k => w.Kind(k).Checks);
            sb.AppendLine().AppendLine("  Extra checks, ahead of a grid's own interval:");
            Line(sb, "{0,9:F3} ms/tick for {1:N0} checks after losing blocks, of {2:N0} checks in all", PerTick(d, AllKinds.Sum(k => w.Kind(k).LostCheckTime)), lost, total);
            Line(sb, "            {0:N0} checks after gaining blocks, {1:N0} for other reasons (grids that just appeared)", AllKinds.Sum(k => w.Kind(k).AddedChecks), AllKinds.Sum(k => w.Kind(k).OtherForcedChecks));

            WaterGridCounts[] costly = w.Grids.Values.Where(g => g.Updates > 0).OrderByDescending(g => g.Time).Take(TopGrids).ToArray();
            if (costly.Length == 0) return;
            sb.AppendLine().AppendLine("  Costliest grids:");
            sb.AppendLine("  ms/tick  ms/check  checks/s  after loss    blocks  grid");
            foreach (WaterGridCounts g in costly)
            {
                double perCheck = g.Checks == 0 ? 0 : g.CheckTime / d.ClockPerMs / g.Checks;
                Line(sb, "{0,9:F3} {1,9:F3} {2,9:F1} {3,11:N0} {4,9:N0}  {5} ({6}, {7})", PerTick(d, g.Time), perCheck, g.Checks / d.Seconds, g.LostChecks, g.Blocks,
                    Clean(g.Name), KindName(g.Kind).TrimEnd('s'), g.EntityId);
            }
        }

        private static void GameAreas(StringBuilder sb, CostData d)
        {
            if (d.GameTimers == null) return;
            var areas = d.GameTimers.Where(t => !t.IsMod && t.Name != "UpdateFrame" && t.Microseconds > 0).OrderByDescending(t => t.Microseconds).ToArray();
            if (areas.Length == 0) return;
            sb.AppendLine().AppendLine("PARTS OF THE GAME, by its own timers (they overlap: Blocks holds most of the others)");
            sb.AppendLine("  ms/tick     worst");
            foreach (GameTimer t in areas) Line(sb, "{0,9:F3} {1,9:F2}  {2}", t.Microseconds / 1000.0 / d.Ticks, t.WorstMicroseconds / 1000.0, Clean(t.Name));
        }

        private static void WorldAndNotes(StringBuilder sb, CostData d)
        {
            if (d.World.Count > 0)
            {
                sb.AppendLine().AppendLine("WORLD AT THE END");
                foreach (string line in d.World) sb.AppendLine("  " + line);
            }
            if (d.Awake.Count > 0)
            {
                sb.AppendLine().AppendLine("AWAKE AT THE END (what Havok is simulating, and what keeps each grid awake)");
                foreach (string line in d.Awake) sb.AppendLine("  " + line);
            }
            Notes(sb, d);
        }

        private static void Notes(StringBuilder sb, CostData d)
        {
            sb.AppendLine().AppendLine("NOTES");
            if (d.Ticks > 0)
            {
                long timings = d.Session.Concat(d.Logic).Sum(r => r.Calls);
                if (d.Water != null) timings += AllKinds.Sum(k => d.Water.Kind(k).Updates);
                Line(sb, "  Timing itself cost about {0:F3} ms/tick ({1:N0} timings).", timings * d.NanosecondsPerTiming / 1e6 / d.Ticks, timings);
                if (d.GameTimers != null) sb.AppendLine("  \"Elsewhere\" is a lower limit: the game's mod timers drop up to a microsecond per call.");
            }
            foreach (string note in d.Notes) sb.AppendLine("  " + note);
        }

        private static void Next(StringBuilder sb)
        {
            sb.AppendLine().AppendLine("RUN NEXT, with the Profiler plugin, one at a time after this:");
            sb.AppendLine("  !profile physics             a second opinion on the PHYSICS CLUSTERS above (slows the server while it runs)");
            sb.AppendLine("  !profile grids --secs=30     if MySector is high: time per grid");
            sb.AppendLine("  !profile blocktypes --secs=30  the same time by block type");
            sb.AppendLine("  !profile scripts --secs=30   programmable blocks");
            sb.AppendLine("  !profile frames --secs=30    if \"the rest\" of the world update is high: player sync and network");
        }

        private static double PerTick(CostData d, long clock) => clock / d.ClockPerMs / d.Ticks;

        private static double Share(CostData d, long clock) => d.WorldUpdate == 0 ? 0 : 100.0 * clock / d.WorldUpdate;

        private static void Line(StringBuilder sb, string format, params object[] args) =>
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, format, args));
    }
}
