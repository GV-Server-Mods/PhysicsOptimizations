using System;
using System.Collections.Generic;
using System.Linq;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Which way a ship leaves the station it is stuck in (GVK-Settings#964). Only the ship moves. The boxes around both say
    /// nothing here, since a station is often far bigger than the wall the ship is in, so the blocks themselves are asked.
    /// </summary>
    public static class StationExitRules
    {
        /// <summary>No way out is looked for past this many metres.</summary>
        public const double MaxReachMeters = 32.0;
        private const double LiftStep = 0.1;

        /// <summary>
        /// How many of the ship's sample points are inside station blocks after a move of so many metres. May stop
        /// counting at the limit. With <c>touching</c> the points sit just outside the hull, so blocks it only leans on count.
        /// </summary>
        public delegate int HitsAt((double X, double Y, double Z) way, double meters, bool touching, int limit);

        /// <summary>How far the pushes left, this one included, can move the ship. No attempt limit: the full reach.</summary>
        public static double ReachMeters(double baseMeters, double maxMeters, int attempt, int maxAttempts)
        {
            if (maxAttempts <= 0) return MaxReachMeters;
            double sum = 0.0;
            for (int i = Math.Max(1, attempt); i <= maxAttempts && sum < MaxReachMeters; i++) sum += PushApartRules.PairPushMeters(baseMeters, maxMeters, i);
            return Math.Min(sum, MaxReachMeters);
        }

        /// <summary>This push: up to just clear of the station, never past it.</summary>
        public static double StepMeters(PairExit exit, double pushMeters) => Math.Min(pushMeters, exit.Clearance + PairExitRules.LiftGap);

        /// <summary>
        /// Fills <paramref name="exits"/>: the ways that clear the station within reach, shortest first. None if the pushes
        /// left cannot free it. A ship too shallow in for the sample points to see goes the level ways that leave it
        /// touching less, with an endless clearance. Never down, and up only when this one push clears it.
        /// </summary>
        public static void Find(IReadOnlyList<(double X, double Y, double Z)> axes, (double X, double Y, double Z) up,
            HitsAt hits, double pushMeters, double reachMeters, List<PairExit> exits)
        {
            exits.Clear();
            if (pushMeters <= 0.0) return;
            bool gravity = PairExitRules.Dot(up, up) > 0.5;
            var ways = new List<(double X, double Y, double Z)>();
            foreach (var axis in axes)
            {
                if (!PairExitRules.TryLevel(axis, up, gravity, out var way)) continue;
                AddWay(ways, way);
                AddWay(ways, (-way.X, -way.Y, -way.Z));
            }

            bool inside = hits(up, 0.0, false, 1) > 0;
            var found = new List<PairExit>();
            if (inside)
            {
                foreach (var way in ways)
                {
                    foreach (double meters in Distances(reachMeters))
                    {
                        if (hits(way, meters, false, 1) > 0) continue;
                        found.Add(new PairExit(way.X, way.Y, way.Z, meters, true, false));
                        break;
                    }
                }
                for (int i = 1; gravity && i * LiftStep + PairExitRules.LiftGap <= pushMeters + 1e-9; i++)
                {
                    if (hits(up, i * LiftStep, false, 1) > 0) continue;
                    found.Add(new PairExit(up.X, up.Y, up.Z, i * LiftStep, true, false));
                    break;
                }
            }

            if (!inside)
            {
                int now = hits(up, 0.0, true, int.MaxValue);
                found = ways.Select(w => (Way: w, Left: hits(w, pushMeters, true, now)))
                    .Where(w => w.Left < now).OrderBy(w => w.Left)
                    .Select(w => new PairExit(w.Way.X, w.Way.Y, w.Way.Z, double.PositiveInfinity, true, false)).ToList();
                exits.AddRange(found.Take(PairExitRules.MaxExits));
                return;
            }
            exits.AddRange(found.OrderBy(e => e.Clearance).Take(PairExitRules.MaxExits));
        }

        private static void AddWay(List<(double X, double Y, double Z)> ways, (double X, double Y, double Z) way)
        {
            if (!ways.Exists(w => PairExitRules.Dot(w, way) > 0.95)) ways.Add(way);
        }

        private static IEnumerable<double> Distances(double reach)
        {
            for (double d = 0.25; d <= reach + 1e-9; d += d < 4.0 ? 0.25 : d < 8.0 ? 0.5 : 1.0) yield return d;
        }
    }
}
