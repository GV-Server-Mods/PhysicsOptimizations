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
        /// <summary>The ship's own directions and the station's; its turned parts add more only up to here.</summary>
        private const int MaxWays = 12;
        private const int CountAll = 1000000;
        private const int PathSteps = 5;
        private const int LeaningSteps = 4;

        /// <summary>
        /// How many of the ship's sample points are inside station blocks after a move of so many metres. May stop
        /// counting at the limit. With <c>touching</c> the points sit just outside the hull, so blocks it only leans on count.
        /// </summary>
        public delegate int HitsAt((double X, double Y, double Z) way, double meters, bool touching, int limit);

        /// <summary>How far the pushes left, this one included, can move the ship. No attempt limit: the full reach.</summary>
        /// <param name="lengthOf">The push length for an attempt.</param>
        public static double ReachMeters(Func<int, double> lengthOf, int attempt, int maxAttempts)
        {
            if (maxAttempts <= 0) return MaxReachMeters;
            double sum = 0.0;
            for (int i = Math.Max(1, attempt); i <= maxAttempts && sum < MaxReachMeters; i++) sum += lengthOf(i);
            return Math.Min(sum, MaxReachMeters);
        }

        /// <summary>This push: up to just clear of the station, never past it.</summary>
        public static double StepMeters(PairExit exit, double pushMeters) => Math.Min(pushMeters, exit.Clearance + PairExitRules.LiftGap);

        /// <summary>
        /// Fills <paramref name="exits"/>: the ways that clear the station within reach, shortest first, never through a
        /// wall. None if the pushes left cannot free it. Never down, and up only when one short lift clears it.
        /// </summary>
        /// <param name="shortMeters">The fixed push length: the most for a lift and for a ship that only leans in.</param>
        /// <param name="nextWay">Called before each way is searched.</param>
        /// <returns>False if the ship is too shallow in for the sample points to see. It then only leans on the station
        /// and must not enter it anywhere; a way that just leaves it touching less has an endless clearance.</returns>
        public static bool Find(IReadOnlyList<(double X, double Y, double Z)> axes, (double X, double Y, double Z) up,
            HitsAt hits, double shortMeters, double reachMeters, List<PairExit> exits, Action nextWay = null)
        {
            exits.Clear();
            if (reachMeters <= 0.0) return false;
            bool gravity = PairExitRules.Dot(up, up) > 0.5;
            var ways = new List<(double X, double Y, double Z)>();
            foreach (var axis in axes)
            {
                if (!PairExitRules.TryLevel(axis, up, gravity, out var way)) continue;
                AddWay(ways, way);
                AddWay(ways, (-way.X, -way.Y, -way.Z));
            }

            int now = hits(up, 0.0, false, CountAll);
            if (now == 0) FindOffLeaning(ways, up, gravity, hits, shortMeters, exits, nextWay);
            else FindOutOf(now, ways, up, gravity, hits, shortMeters, reachMeters, exits, nextWay);
            return now > 0;
        }

        private static void FindOutOf(int now, List<(double X, double Y, double Z)> ways, (double X, double Y, double Z) up, bool gravity,
            HitsAt hits, double shortMeters, double reachMeters, List<PairExit> exits, Action nextWay)
        {
            var found = new List<PairExit>();
            foreach (var way in ways)
            {
                nextWay?.Invoke();
                foreach (double meters in Distances(reachMeters))
                {
                    if (hits(way, meters, false, 1) > 0) continue;
                    found.Add(new PairExit(way.X, way.Y, way.Z, meters, true, false));
                    break;
                }
            }
            nextWay?.Invoke();
            for (int i = 1; gravity && i * LiftStep + PairExitRules.LiftGap <= shortMeters + 1e-9; i++)
            {
                if (hits(up, i * LiftStep, false, 1) > 0) continue;
                found.Add(new PairExit(up.X, up.Y, up.Z, i * LiftStep, true, false));
                break;
            }

            // On the way through a wall ever more of the ship is in it; on the way out never much more than now
            int most = now + Math.Max(4, now / 2);
            foreach (PairExit exit in found.OrderBy(e => e.Clearance))
            {
                nextWay?.Invoke();
                if (NeverOver(most, (exit.X, exit.Y, exit.Z), exit.Clearance, PathSteps, PathSteps - 1, hits)) exits.Add(exit);
                if (exits.Count == PairExitRules.MaxExits) return;
            }
        }

        private static void FindOffLeaning(List<(double X, double Y, double Z)> ways, (double X, double Y, double Z) up, bool gravity,
            HitsAt hits, double shortMeters, List<PairExit> exits, Action nextWay)
        {
            int now = hits(up, 0.0, true, CountAll);
            if (now == 0) return;
            var clear = new List<PairExit>();
            var less = new List<(PairExit Exit, int Left)>();
            foreach (var way in gravity ? ways.Append(up) : ways)
            {
                nextWay?.Invoke();
                double free = 0.0;
                for (int i = 1; free == 0.0 && i * LiftStep + PairExitRules.LiftGap <= shortMeters + 1e-9; i++)
                {
                    if (hits(way, i * LiftStep, true, 1) == 0) free = i * LiftStep;
                }
                if (free > 0.0)
                {
                    if (NeverOver(0, way, free, LeaningSteps, LeaningSteps, hits)) clear.Add(new PairExit(way.X, way.Y, way.Z, free, true, false));
                    continue;
                }
                if (gravity && way == up) continue;
                int left = hits(way, shortMeters, true, now);
                if (left < now && NeverOver(0, way, shortMeters, LeaningSteps, LeaningSteps, hits)) less.Add((new PairExit(way.X, way.Y, way.Z, double.PositiveInfinity, true, false), left));
            }
            exits.AddRange(clear.OrderBy(e => e.Clearance).Concat(less.OrderBy(l => l.Left).Select(l => l.Exit)).Take(PairExitRules.MaxExits));
        }

        /// <summary>True if at most so many points are inside station blocks on the first steps of the way.</summary>
        private static bool NeverOver(int most, (double X, double Y, double Z) way, double meters, int steps, int tested, HitsAt hits)
        {
            for (int i = 1; i <= tested; i++)
            {
                if (hits(way, meters * i / steps, false, most + 1) > most) return false;
            }
            return true;
        }

        private static void AddWay(List<(double X, double Y, double Z)> ways, (double X, double Y, double Z) way)
        {
            if (ways.Count < MaxWays && !ways.Exists(w => PairExitRules.Dot(w, way) > 0.95)) ways.Add(way);
        }

        private static IEnumerable<double> Distances(double reach)
        {
            for (double d = 0.25; d <= reach + 1e-9; d += d < 4.0 ? 0.25 : d < 8.0 ? 0.5 : 1.0) yield return d;
        }
    }
}
