using System;
using System.Collections.Generic;

namespace PhysicsOptimizer.Modules
{
    /// <summary>How far two ships reach along a line, in metres from a point both share.</summary>
    public readonly struct PairSpan
    {
        public readonly double FirstMin, FirstMax, SecondMin, SecondMax;

        public PairSpan(double firstMin, double firstMax, double secondMin, double secondMax)
        {
            FirstMin = firstMin;
            FirstMax = firstMax;
            SecondMin = secondMin;
            SecondMax = secondMax;
        }
    }

    /// <summary>One way apart: the first ship goes along the direction, the second one the opposite way.</summary>
    public readonly struct PairExit
    {
        public readonly double X, Y, Z;
        /// <summary>Metres between them needed to clear, both moves added up.</summary>
        public readonly double Clearance;
        public readonly bool MovesFirst, MovesSecond;

        public PairExit(double x, double y, double z, double clearance, bool movesFirst, bool movesSecond)
        {
            X = x;
            Y = y;
            Z = z;
            Clearance = clearance;
            MovesFirst = movesFirst;
            MovesSecond = movesSecond;
        }

        public bool IsLift => !(MovesFirst && MovesSecond);
        /// <summary>A lift goes just clear, so the ship does not drop far; other ways use the whole push.</summary>
        public double PushMeters(double meters) => IsLift ? Clearance + PairExitRules.LiftGap : meters;
    }

    /// <summary>Which way two ships stuck in each other leave each other: the shortest first.</summary>
    public static class PairExitRules
    {
        public const double LiftGap = 0.1;
        /// <summary>Each way tried costs a free-space check for both ships.</summary>
        public const int MaxExits = 3;
        private const double FollowsSlope = 0.35;

        /// <summary>
        /// Fills <paramref name="exits"/>, shortest first. Up counts only when this push clears it at once: gravity
        /// takes a ship back down between smaller ones. No gravity: <paramref name="up"/> is zero.
        /// </summary>
        /// <param name="axes">The directions of both hulls, unit length.</param>
        public static void Find(IReadOnlyList<(double X, double Y, double Z)> axes, (double X, double Y, double Z) up,
            Func<(double X, double Y, double Z), PairSpan> spanAlong, double pushMeters, List<PairExit> exits)
        {
            exits.Clear();
            if (pushMeters <= 0.0) return;
            bool gravity = Dot(up, up) > 0.5;
            var all = new List<PairExit>();
            foreach (var axis in axes)
            {
                if (!TryLevel(axis, up, gravity, out var way)) continue;
                PairSpan span = spanAlong(way);
                double forward = span.SecondMax - span.FirstMin, back = span.FirstMax - span.SecondMin;
                all.Add(new PairExit(way.X, way.Y, way.Z, forward, true, true));
                all.Add(new PairExit(-way.X, -way.Y, -way.Z, back, true, true));
            }

            if (gravity)
            {
                PairSpan span = spanAlong(up);
                double first = span.SecondMax - span.FirstMin, second = span.FirstMax - span.SecondMin;
                bool liftFirst = first <= second;
                double lift = Math.Min(first, second);
                int sign = liftFirst ? 1 : -1;
                if (lift + LiftGap <= pushMeters) all.Add(new PairExit(sign * up.X, sign * up.Y, sign * up.Z, lift, liftFirst, !liftFirst));
            }

            // Insertion order breaks ties, so an exact overlap keeps its way from one push to the next
            foreach (PairExit exit in System.Linq.Enumerable.OrderBy(all, e => e.Clearance))
            {
                if (exits.Count == MaxExits) return;
                if (!exits.Exists(e => e.IsLift == exit.IsLift && e.X * exit.X + e.Y * exit.Y + e.Z * exit.Z > 0.95)) exits.Add(exit);
            }
        }

        /// <summary>Hull directions near level stay as they are, along the slope the ship stands on; tilted ones are made level, upright ones dropped.</summary>
        internal static bool TryLevel((double X, double Y, double Z) axis, (double X, double Y, double Z) up, bool gravity, out (double X, double Y, double Z) way)
        {
            way = axis;
            if (!gravity) return true;
            double rise = Dot(axis, up);
            if (Math.Abs(rise) <= FollowsSlope) return true;
            way = (axis.X - up.X * rise, axis.Y - up.Y * rise, axis.Z - up.Z * rise);
            double level = Math.Sqrt(Dot(way, way));
            if (level <= FollowsSlope) return false;
            way = (way.X / level, way.Y / level, way.Z / level);
            return true;
        }

        internal static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    }
}
