using System;
using System.Collections.Generic;
using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Push-apart moves a ship by a share of its width: far for a huge one, little for a small one (GVK-Settings#972).</summary>
    public partial class PairPushTests
    {
        private const double Percent = 10;

        private static double Sized(double width, int attempt, bool alone = false) =>
            PushApartRules.ShipPushMeters(Percent, width, PushApartRules.PairPushMeters(0.5, 2.0, attempt), attempt, alone);

        [Theory]
        [InlineData(1.5, 0.25, 0.3, 0.45)]   // small-grid bike: the shortest push that undoes a stuck contact
        [InlineData(3, 0.3, 0.6, 0.9)]
        [InlineData(5, 0.5, 1.0, 1.5)]       // the same as the fixed distances
        [InlineData(20, 2, 4, 6)]
        [InlineData(60, 6, 12, 18)]          // '[AKI] Babylon 2'
        [InlineData(150, 15, 20, 20)]
        public void A_push_is_a_tenth_of_the_width_then_two_then_three(double width, double first, double second, double third)
        {
            Assert.Equal(new[] { first, second, third, third }, new[] { 1, 2, 3, 10 }.Select(i => Math.Round(Sized(width, i), 6)));
        }

        [Fact]
        public void With_the_percentage_at_zero_every_ship_goes_the_fixed_distance()
        {
            Assert.Equal(1.5, PushApartRules.ShipPushMeters(0, 60, 1.5, 3, alone: false));
            Assert.Equal(1.5, PushApartRules.ShipPushMeters(0, 60, 1.5, 3, alone: true));
        }

        [Fact]
        public void A_small_ship_that_has_to_get_out_alone_still_goes_the_fixed_distance()
        {
            Assert.Equal(0.5, Sized(2, 1, alone: true));
            Assert.Equal(1.5, Sized(2, 3, alone: true));
            Assert.Equal(6.0, Sized(20, 3, alone: true), 6);
        }

        [Theory]
        [InlineData(135, 35, 60, 60)]
        [InlineData(60, 135, 35, 60)]
        [InlineData(5, 5, 100, 5)]
        [InlineData(30, 2.5, 30, 30)]
        public void The_width_is_the_middle_one_of_the_three_sides(double x, double y, double z, double width)
        {
            Assert.Equal(width, PushApartRules.WidthOf(x, y, z));
        }

        /// <summary>Two boxes, the first one's centre at the offset; returns the pushes needed, 0 if it is never enough.</summary>
        private static int PushesNeeded((double L, double H, double W) a, (double L, double H, double W) b, double dx, double dz, out double movedA, out double movedB)
        {
            movedA = movedB = 0;
            double x = dx, z = dz;
            for (int push = 1; push <= 3; push++)
            {
                double Half((double L, double H, double W) s, (double X, double Y, double Z) w) => (Math.Abs(w.X) * s.L + Math.Abs(w.Y) * s.H + Math.Abs(w.Z) * s.W) / 2;
                var exits = new List<PairExit>();
                PairExitRules.Find(Upright, (0.0, 1.0, 0.0), w =>
                {
                    double at = w.X * x + w.Z * z;
                    return new PairSpan(at - Half(a, w), at + Half(a, w), -Half(b, w), Half(b, w));
                }, PushApartRules.PairPushMeters(0.5, 2.0, push), exits);
                PairMove move = Choose(exits, Sized(PushApartRules.WidthOf(a.L, a.H, a.W), push), Sized(PushApartRules.WidthOf(b.L, b.H, b.W), push));
                movedA += move.First;
                movedB += move.Second;
                x += move.Exit.X * (move.First + move.Second);
                z += move.Exit.Z * (move.First + move.Second);
                if (Math.Abs(x) >= (a.L + b.L) / 2 || Math.Abs(z) >= (a.W + b.W) / 2) return push;
            }
            return 0;
        }

        [Theory]
        [InlineData(3, 2, 2)]        // small-grid buggies
        [InlineData(25, 7.5, 10)]    // large rovers
        [InlineData(135, 35, 60)]    // '[AKI] Babylon 2'
        [InlineData(250, 60, 100)]
        public void Two_equal_ships_are_apart_after_three_pushes_however_deep(double length, double height, double width)
        {
            var ship = (length, height, width);
            Assert.InRange(PushesNeeded(ship, ship, 0.2, 0, out double a, out double b), 1, 3);
            Assert.True(a + b <= width + 0.5 + 1e-6, "never further than just clear");
        }

        [Fact]
        public void A_small_ship_deep_in_a_huge_one_comes_free_and_the_huge_one_goes_further()
        {
            Assert.InRange(PushesNeeded((135, 35, 60), (5, 3, 3), 0, 0.5, out double huge, out double small), 1, 3);
            Assert.True(huge > 10 * small);
        }

        [Fact]
        public void Huge_ships_barely_in_each_other_only_go_just_clear()
        {
            PairMove move = Choose(new[] { new PairExit(0, 0, 1, 1.5, true, true) }, 6, 6);
            Assert.Equal((0.8, 0.8), (Math.Round(move.First, 6), Math.Round(move.Second, 6)));
            PairMove touching = Choose(new[] { new PairExit(0, 0, 1, 0, true, true) }, 6, 6);
            Assert.Equal((0.25, 0.25), (Math.Round(touching.First, 6), Math.Round(touching.Second, 6)));
        }

        [Fact]
        public void A_blocked_ship_goes_as_far_as_it_can_or_both_take_a_way_that_leaves_less()
        {
            PairExit side = new PairExit(0, 0, 1, 20, true, true), back = new PairExit(0, 0, -1, 24, true, true);
            // Something stands 1 m from the first ship on the short way
            PairMove move = PairExitRules.Choose(new[] { side, back }, 6, 6, (first, way, meters) => first && way.Z > 0 ? 1 : meters);
            Assert.Equal((-1.0, 6.0, 6.0), (move.Exit.Z, move.First, move.Second));
            move = PairExitRules.Choose(new[] { side }, 6, 6, (first, way, meters) => first ? 1 : meters);
            Assert.Equal((1.0, 6.0), (move.First, move.Second));
            move = PairExitRules.Choose(new[] { side, back }, 6, 6, (first, way, meters) => 0);
            Assert.Equal((0.0, 0.0), (move.First, move.Second));
        }

        [Fact]
        public void A_ship_that_must_stay_is_never_moved_and_a_lift_is_whole_or_not_at_all()
        {
            var side = new PairExit(0, 0, 1, 20, true, true);
            PairMove move = Choose(new[] { side }, 0, 6);
            Assert.Equal((0.0, 6.0), (move.First, move.Second));

            var lift = new PairExit(0, 1, 0, 1, true, false);
            move = PairExitRules.Choose(new[] { lift, side }, 6, 6, (first, way, meters) => way.Y > 0 ? 0.5 : meters);
            Assert.False(move.Exit.IsLift);
            Assert.Equal((6.0, 6.0), (move.First, move.Second));
            move = Choose(new[] { lift, side }, 0, 6); // the upper one's landing gear is locked
            Assert.Equal((0.0, 6.0), (move.First, move.Second));
        }

        [Theory]
        [InlineData(6.0, 0.5, 2.5)]
        [InlineData(20.0, 2.0, 2.5)]
        [InlineData(6.0, 4.0, 2.5)]  // a long fixed distance must not step over a wall either
        [InlineData(0.9, 0.5, 0.5)]
        [InlineData(0.3, 0.5, 2.5)]
        [InlineData(3.0, 0.0, 0.5)]
        public void The_way_is_checked_in_steps_no_longer_than_a_block(double meters, double first, double stride)
        {
            var stops = new List<double>();
            PushApartRules.FillStops(meters, first, stride, stops);
            Assert.Equal(meters, stops.Last());
            Assert.True(stops[0] <= (first > 0 ? Math.Min(first, stride) : stride) + 1e-9);
            for (int i = 1; i < stops.Count; i++) Assert.InRange(stops[i] - stops[i - 1], 1e-7, stride + 1e-6);
        }

        [Fact]
        public void No_push_has_no_stops()
        {
            var stops = new List<double> { 1 };
            PushApartRules.FillStops(0, 0.5, 2.5, stops);
            Assert.Empty(stops);
        }

        [Theory]
        [InlineData(3, 3.0)]     // small: the fixed distances, 0.5 + 1 + 1.5
        [InlineData(20, 12.0)]
        [InlineData(100, 32.0)]
        public void Out_of_a_station_a_ship_reaches_as_far_as_its_size_lets_it(double width, double reach)
        {
            Assert.Equal(reach, StationExitRules.ReachMeters(i => Sized(width, i, alone: true), 1, 3), 6);
        }

        [Fact]
        public void The_whole_way_is_checked_and_a_lift_stays_at_the_fixed_distance()
        {
            string world = Source("Modules", "StuckShipWorld.cs");
            Assert.Contains("PushApartRules.FillStops(meters, shortMeters, cell, _stops);", Method(world, "public double FreeMeters("));
            string defender = Source("Modules", "GridDefender.cs");
            Assert.Contains("FindExits(a, b, UpAt(a), shortMeters, _pairExits)", Method(defender, "private string PushShipsApart("));
            Assert.Contains("FindExits(ship, station, up, shortMeters, reach, _pairExits)", Method(defender, "private string PushOutOfStation("));
        }
    }
}
