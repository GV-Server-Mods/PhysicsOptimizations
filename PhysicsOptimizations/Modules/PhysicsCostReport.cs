using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PhysicsOptimizer.Modules
{
    /// <summary>The physics part of the server cost report: kinds of work, clusters, ships, players and factions. Game-free.</summary>
    public static class PhysicsReport
    {
        public const string PhysicsClass = "Sandbox.Engine.Physics.MyPhysics";
        private const int TopClusters = 10;
        private const int TopShips = 20;
        private const int TopOwners = 15;
        private const int ChatShips = 3;

        public static void Write(StringBuilder sb, CostData d)
        {
            PhysicsCosts p = d.Physics;
            sb.AppendLine().AppendLine("PHYSICS (MyPhysics): what kind of work, where, whose");
            if (p == null)
            {
                sb.AppendLine("  " + (string.IsNullOrEmpty(d.PhysicsStatus) ? "Not measured, see NOTES." : d.PhysicsStatus));
                return;
            }
            if (p.PlainTicks == 0)
            {
                sb.AppendLine("  The physics did not step during the run.");
                return;
            }
            Kinds(sb, d, p);
            Clusters(sb, d, p);
            Ships(sb, d, p);
            Owners(sb, d, p, "PHYSICS BY PLAYER (the main grid's owner)", s => OwnerLabel(s));
            Owners(sb, d, p, "PHYSICS BY FACTION", s => FactionLabel(s));
            Measuring(sb, d, p);
        }

        /// <summary>The costliest ships in a few chat lines, when physics is the biggest cost.</summary>
        public static void Summary(StringBuilder sb, CostData d, CostRow biggest)
        {
            PhysicsCosts p = d.Physics;
            if (p == null || biggest == null || biggest.Name != PhysicsClass || p.Ships.Count == 0) return;
            PhysicsShip[] top = p.Ships.OrderByDescending(s => p.TotalMs(s, d.ClockPerMs)).Take(ChatShips).Where(s => p.TotalMs(s, d.ClockPerMs) > 0).ToArray();
            if (top.Length == 0) return;
            sb.AppendLine("Costliest ships in physics (ms/tick, partly estimated):");
            foreach (PhysicsShip s in top)
                Line(sb, "{0,9:F3}  {1} ({2}): {3}", p.TotalMs(s, d.ClockPerMs), Clean(s.Name), OwnerLabel(s), PhysicsShare.Drivers(s.Share));
        }

        private static void Kinds(StringBuilder sb, CostData d, PhysicsCosts p)
        {
            double Ms(PhysicsPart part) => p.PlainMs(part, d.ClockPerMs);
            double whole = Ms(PhysicsPart.Whole);
            Line(sb, "  Measured on {0:N0} normal ticks. {1}", p.PlainTicks, p.Parallel
                ? string.Format(CultureInfo.InvariantCulture, "On {0:N0} more ticks (one in {1}) one cluster was stepped on its own first to time it; those are left out here.", p.SampledTicks, p.SampleEvery)
                : "This server steps its clusters one by one, so each is timed on every tick.");
            sb.AppendLine("  ms/tick, measured");
            Line(sb, "{0,9:F3}  all of MyPhysics", whole);
            Line(sb, "{0,9:F3}    queued forces (thrust, gyros, mods) and collision filter changes", Ms(PhysicsPart.Forces) + Ms(PhysicsPart.Filters));
            Line(sb, "{0,9:F3}    ray casts queued by blocks and mods", Ms(PhysicsPart.RayCasts));
            double step = Ms(PhysicsPart.Step);
            Line(sb, "{0,9:F3}    the Havok step", step);
            if (p.Parallel)
            {
                double jobs = Ms(PhysicsPart.Jobs), start = Ms(PhysicsPart.StartClusters), finish = Ms(PhysicsPart.FinishClusters);
                Line(sb, "{0,9:F3}      all clusters together on Havok's threads: broadphase, contacts, solver", jobs);
                Line(sb, "{0,9:F3}      starting each cluster's step", start);
                Line(sb, "{0,9:F3}      finishing each cluster on the game thread: fast-mover checks, queued events", finish);
                Line(sb, "{0,9:F3}      the rest of the step", Math.Max(0, step - jobs - start - finish));
            }
            else
            {
                Line(sb, "{0,9:F3}      the clusters, each stepped on its own", Ms(PhysicsPart.Alone));
            }
            double parts = Ms(PhysicsPart.Forces) + Ms(PhysicsPart.Filters) + Ms(PhysicsPart.RayCasts) + step + Ms(PhysicsPart.Actions) + Ms(PhysicsPart.Moving)
                + Ms(PhysicsPart.Characters) + Ms(PhysicsPart.Upkeep);
            Line(sb, "{0,9:F3}    physics actions scheduled during the step", Ms(PhysicsPart.Actions));
            Line(sb, "{0,9:F3}    moving grids and other bodies after the step", Ms(PhysicsPart.Moving));
            Line(sb, "{0,9:F3}    characters", Ms(PhysicsPart.Characters));
            Line(sb, "{0,9:F3}    cluster upkeep", Ms(PhysicsPart.Upkeep));
            Line(sb, "{0,9:F3}    the rest", Math.Max(0, whole - parts));

            if (p.ContactTicks > 0 || p.Contacts > 0)
            {
                int ticks = Math.Max(1, p.Ticks);
                sb.AppendLine("  Inside the step, CPU time on all of Havok's threads (overlaps the step above, so it is not added):");
                Line(sb, "{0,9:F3}    game code for contact points, {1:N0} a tick", p.ContactTicks / d.ClockPerMs / ticks, (double)p.Contacts / ticks);
                Line(sb, "{0,9:F3}      of it Physics Optimizer's Grid Defender", p.DefenderTicks / d.ClockPerMs / ticks);
            }
        }

        private static void Clusters(StringBuilder sb, CostData d, PhysicsCosts p)
        {
            sb.AppendLine().AppendLine("PHYSICS CLUSTERS (Havok steps each cluster as a whole; they run side by side on its threads)");
            if (p.ClusterShares.Count == 0)
            {
                sb.AppendLine("  No cluster could be timed.");
                return;
            }
            double scale = p.StepScale(d.ClockPerMs);
            double aloneSum = p.ClusterShares.Values.Sum(c => c.AloneMs);
            Line(sb, "  Stepped one at a time the timed clusters take {0:F3} ms a tick; together the normal step takes {1:F3} ms.", aloneSum, p.PlainMs(PhysicsPart.Step, d.ClockPerMs));
            sb.AppendLine("  alone = measured, its step on its own; share = estimated, its part of the normal step; finish = measured, normal ticks.");
            sb.AppendLine("    alone    share   finish  timed  awake  ships  costliest ships | GPS");
            var byCluster = p.Ships.Where(s => s.Share != null).GroupBy(s => s.Cluster).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.Share.AloneMs).ToList());
            foreach (KeyValuePair<int, ClusterShare> c in p.ClusterShares.OrderByDescending(c => c.Value.AloneMs).Take(TopClusters))
            {
                p.Clusters.TryGetValue(c.Key, out PhysicsCluster cluster);
                double finish = cluster == null ? 0 : cluster.FinishTicks / d.ClockPerMs / p.PlainTicks;
                string names = byCluster.TryGetValue(c.Key, out List<PhysicsShip> ships) ? string.Join(", ", ships.Take(3).Select(s => Clean(s.Name))) : "no ships";
                if (ships != null && ships.Count > 3) names += $" and {ships.Count - 3} more";
                Line(sb, "{0,9:F3} {1,8:F3} {2,8:F3} {3,6} {4,6:F0} {5,6}  {6} | {7}", c.Value.AloneMs, c.Value.AloneMs * scale, finish, c.Value.Samples, c.Value.Bodies,
                    ships?.Count ?? 0, names, cluster?.Gps ?? "");
            }
            if (p.ClusterShares.Count > TopClusters) Line(sb, "  and {0} more clusters", p.ClusterShares.Count - TopClusters);
        }

        private static void Ships(StringBuilder sb, CostData d, PhysicsCosts p)
        {
            sb.AppendLine().AppendLine("PHYSICS BY SHIP (a ship is its grids joined by rotors, pistons, hinges and wheels; docked ships count on their own)");
            if (p.Ships.Count == 0)
            {
                sb.AppendLine("  No ship was awake.");
                return;
            }
            PhysicsWeights w = p.Weights;
            if (w != null) Line(sb, "  Weights: {0}. They miss the measured cluster times by {1:P0}.", w.Source, w.Error);
            sb.AppendLine("  step = estimated: its cluster's measured time shared out by what each ship makes Havok do (exact when it is the only ship there);");
            sb.AppendLine("  moving = measured: moving its grids after the step; contacts = measured CPU of its contact points on Havok's threads, inside the step.");
            sb.AppendLine("    total     step   moving  contacts  cluster  drives the cost | ship | owner | faction | GPS");
            double clock = d.ClockPerMs;
            int ticks = Math.Max(1, p.Ticks);
            foreach (PhysicsShip s in p.Ships.OrderByDescending(s => p.TotalMs(s, clock)).Take(TopShips))
            {
                if (p.TotalMs(s, clock) < 0.0005) break;
                string where = s.Share == null ? "-" : s.Share.Shared ? "shared" : "alone";
                string name = Clean(s.Name) + Describe(s);
                Line(sb, "{0,9:F3} {1,8:F3} {2,8:F3} {3,9:F3}  {4,-7}  {5} | {6} | {7} | {8} | {9}", p.TotalMs(s, clock), p.StepMs(s, clock), p.MoveMs(s, clock),
                    s.ContactTicks / clock / ticks, where, PhysicsShare.Drivers(s.Share), name, OwnerLabel(s), FactionLabel(s), s.Gps);
            }
            if (p.Ships.Count > TopShips) Line(sb, "  and {0} more ships", p.Ships.Count - TopShips);

            double whole = p.PlainMs(PhysicsPart.Whole, clock);
            double onShips = p.Ships.Sum(s => p.TotalMs(s, clock));
            Line(sb, "{0,9:F3}  not put on any ship: each cluster's own upkeep, characters, loose items, and the parts of MyPhysics no ship causes",
                Math.Max(0, whole - onShips));
        }

        private static string Describe(PhysicsShip s)
        {
            var parts = new List<string> { (s.Small ? "small" : "large") + (s.Station ? " station" : "") + (s.Grids > 1 ? $", {s.Grids} grids" : "") };
            if (s.Wheels > 0) parts.Add($"{s.Wheels} wheels");
            int joints = s.Joints - s.Wheels;
            if (joints > 0) parts.Add($"{joints} rotors/pistons/hinges");
            if (!string.IsNullOrEmpty(s.DockedTo)) parts.Add("docked to " + Clean(s.DockedTo));
            return " (" + string.Join(", ", parts) + ")";
        }

        public static string OwnerLabel(PhysicsShip s) => s.OwnerKind switch
        {
            PhysicsOwnerKind.Unowned => "unowned",
            PhysicsOwnerKind.Npc => "NPC " + Clean(s.Owner),
            _ => Clean(s.Owner)
        };

        public static string FactionLabel(PhysicsShip s)
        {
            if (string.IsNullOrEmpty(s.Faction)) return s.OwnerKind == PhysicsOwnerKind.Unowned ? "unowned" : "no faction";
            return (s.NpcFaction ? "NPC " : "") + Clean(s.Faction);
        }

        private static void Owners(StringBuilder sb, CostData d, PhysicsCosts p, string title, Func<PhysicsShip, string> key)
        {
            sb.AppendLine().AppendLine(title);
            var groups = p.Ships.GroupBy(key).Select(g => new { Name = g.Key, Ms = g.Sum(s => p.TotalMs(s, d.ClockPerMs)), Ships = g.Count() })
                .Where(g => g.Ms >= 0.0005).OrderByDescending(g => g.Ms).ToArray();
            if (groups.Length == 0)
            {
                sb.AppendLine("  None.");
                return;
            }
            sb.AppendLine("    total  ships");
            foreach (var g in groups.Take(TopOwners)) Line(sb, "{0,9:F3} {1,6}  {2}", g.Ms, g.Ships, g.Name);
            if (groups.Length > TopOwners) Line(sb, "  and {0} more", groups.Length - TopOwners);
        }

        private static void Measuring(StringBuilder sb, CostData d, PhysicsCosts p)
        {
            sb.AppendLine().AppendLine("  What measuring physics cost:");
            if (p.Parallel && p.SampledTicks > 0)
            {
                double extra = p.SampledMs(PhysicsPart.Whole, d.ClockPerMs) - p.PlainMs(PhysicsPart.Whole, d.ClockPerMs);
                Line(sb, "    a tick with a cluster stepped on its own took {0:F3} ms more physics; at one in {1} that is {2:F3} ms a tick on average",
                    extra, p.SampleEvery, extra * p.SampledTicks / Math.Max(1, p.Ticks));
            }
            int ticks = Math.Max(1, p.Ticks);
            Line(sb, "    clock reads on the game thread: about {0:F3} ms a tick ({1:N0} a tick)", p.Timings * d.NanosecondsPerTiming / 2e6 / ticks, (double)p.Timings / ticks);
            Line(sb, "    counting contact points: {0:F3} ms a tick of CPU on Havok's threads", p.CountingTicks / d.ClockPerMs / ticks);
            foreach (string note in p.Notes) sb.AppendLine("  " + note);
        }

        /// <summary>Every timing of a cluster with each ship's work, for fitting the weights again elsewhere.</summary>
        public static string Csv(PhysicsCosts p, IDictionary<long, string> names)
        {
            var sb = new StringBuilder();
            sb.AppendLine("sample,cluster,ms,ship,name," + string.Join(",", PhysicsWork.CsvNames));
            for (int i = 0; i < p.Samples.Count; i++)
            {
                ClusterSample s = p.Samples[i];
                CsvRow(sb, i, s, 0, "(no ship)", s.Other);
                foreach (ShipSample ship in s.Ships)
                    CsvRow(sb, i, s, ship.Ship, names != null && names.TryGetValue(ship.Ship, out string name) ? name : "", ship.Work);
            }
            return sb.ToString();
        }

        private static void CsvRow(StringBuilder sb, int index, ClusterSample s, long ship, string name, double[] work)
        {
            sb.Append(index.ToString(CultureInfo.InvariantCulture)).Append(',').Append(s.Cluster.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(s.Ms.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(ship.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Clean(name).Replace(',', ' ').Replace('"', ' '));
            foreach (double v in work) sb.Append(',').Append(v.ToString("R", CultureInfo.InvariantCulture));
            sb.AppendLine();
        }

        private static string Clean(string text) => CostReport.Clean(text);

        private static void Line(StringBuilder sb, string format, params object[] args) =>
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, format, args));
    }
}
