using System;
using System.Collections.Generic;
using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>When a station gets its Water Mod block check, and how a ship's checks are spaced, and which grids no water can reach.</summary>
    public class WaterTrimRulesTests
    {
        private static List<(long Tick, StationStep Step, int Covered)> Run(StationPace pace, long from, long to, Func<long, bool> asked = null)
        {
            var steps = new List<(long, StationStep, int)>();
            for (long now = from; now < to; now++)
            {
                StationStep step = pace.Next(now, asked?.Invoke(now) == true);
                if (step != StationStep.Skip) steps.Add((now, step, pace.TicksCovered));
            }
            return steps;
        }

        [Theory]
        [InlineData(1)]
        [InlineData(7)]
        [InlineData(10)]
        [InlineData(60)]
        public void Stations_that_load_on_one_tick_are_checked_on_different_ticks(int seconds)
        {
            var schedule = new StationSchedule(seconds);
            var checks = new Dictionary<long, int>();
            foreach (StationPace pace in Enumerable.Range(0, schedule.IntervalTicks).Select(_ => schedule.Add(1000)).ToList())
            {
                long tick = Assert.Single(Run(pace, 1001, 1001 + schedule.IntervalTicks), s => s.Step == StationStep.Check).Tick;
                checks[tick] = checks.TryGetValue(tick, out int n) ? n + 1 : 1;
            }
            Assert.Equal(schedule.IntervalTicks, checks.Count);
            Assert.All(checks.Values, n => Assert.Equal(1, n));
        }

        [Fact]
        public void A_few_stations_are_spread_over_the_whole_interval()
        {
            var schedule = new StationSchedule(10);
            long[] ticks = Enumerable.Range(0, 10).Select(_ => schedule.Add(0)).Select(p => Run(p, 1, 601).Single(s => s.Step == StationStep.Check).Tick).OrderBy(t => t).ToArray();
            Assert.True(ticks.Zip(ticks.Skip(1), (a, b) => b - a).Min() >= 20);
        }

        [Fact]
        public void A_station_is_checked_once_per_interval_and_updated_lightly_once_per_second()
        {
            var schedule = new StationSchedule(10);
            schedule.Add(0);
            List<(long Tick, StationStep Step, int Covered)> steps = Run(schedule.Add(0), 1, 6001);
            Assert.Equal(100, steps.Count);
            Assert.Equal(10, steps.Count(s => s.Step == StationStep.Check));
            Assert.All(steps.Zip(steps.Skip(1), (a, b) => b.Tick - a.Tick), gap => Assert.Equal(60, gap));
        }

        [Fact]
        public void Lost_or_added_blocks_get_a_check_within_a_second()
        {
            StationPace pace = new StationSchedule(10).Add(0);
            Run(pace, 1, 700);
            long at = Run(pace, 700, 800, _ => true).First(s => s.Step == StationStep.Check).Tick;
            Assert.InRange(at - 700, 0, 59);
        }

        [Fact]
        public void A_station_under_fire_is_checked_once_a_second_at_most() =>
            Assert.Equal(10, Run(new StationSchedule(10).Add(0), 1, 601, _ => true).Count(s => s.Step == StationStep.Check));

        [Fact]
        public void Checks_stand_for_every_tick_once_so_crush_damage_keeps_its_rate()
        {
            var checks = Run(new StationSchedule(10).Add(0), 1, 6001, now => now is > 1500 and < 1700 or 3333).Where(s => s.Step == StationStep.Check).ToList();
            Assert.Equal(checks.Last().Tick, checks.Sum(c => (long)c.Covered));
            Assert.All(checks, c => Assert.InRange(c.Covered, 1, 600));
        }

        /// <summary>
        /// Plays Water Mod's own countdown for a ship in the water, with the steps applied as WaterTrim does. Returns the
        /// ticks of its block checks and the intervals of crush damage each one deals.
        /// </summary>
        private static List<(long Tick, int Intervals)> Sail(int ticks, int interval, bool halfRate, bool limit, Func<long, bool> hit)
        {
            var checks = new List<(long, int)>();
            var pace = new ShipPace();
            bool asked = true;
            int countdown = 0;
            for (long now = 0; now < ticks; now++)
            {
                if (hit(now)) asked = true;
                ShipStep step = ShipStep.AsIs;
                if (halfRate) step = pace.Next(asked, countdown, limit);
                else if (limit && ShipRules.IsEarly(asked, countdown)) step = ShipStep.HoldRequest;
                if (step == ShipStep.HoldRequest) asked = false;
                if (step == ShipStep.Wait) countdown = interval + 1;

                countdown--;
                if (!asked && countdown > 0) continue;
                countdown = interval;
                asked = false;
                checks.Add((now, step == ShipStep.LateCheck ? 2 : 1));
            }
            return checks;
        }

        private static long[] Gaps(List<(long Tick, int Intervals)> checks) => checks.Zip(checks.Skip(1), (a, b) => b.Tick - a.Tick).ToArray();

        [Theory]
        [InlineData(1)]
        [InlineData(4)]
        [InlineData(14)]
        public void A_ship_in_peace_keeps_its_pace_with_the_damage_limit(int interval) =>
            Assert.Equal(Sail(500, interval, false, false, _ => false), Sail(500, interval, false, true, _ => false));

        [Theory]
        [InlineData(1)]
        [InlineData(4)]
        [InlineData(14)]
        public void A_ship_hit_on_every_tick_is_checked_at_its_own_pace(int interval)
        {
            Assert.Equal(500, Sail(500, interval, false, false, _ => true).Count);
            Assert.All(Gaps(Sail(500, interval, false, true, _ => true)), gap => Assert.Equal(interval, gap));
        }

        [Theory]
        [InlineData(4, false)]
        [InlineData(4, true)]
        [InlineData(14, false)]
        [InlineData(14, true)]
        public void Every_hit_is_seen_less_than_one_interval_late(int interval, bool halfRate)
        {
            for (long hit = 1; hit < 200; hit++)
            {
                long seen = Sail(300, interval, halfRate, true, now => now == hit).First(c => c.Tick >= hit).Tick;
                Assert.InRange(seen - hit, 0, interval - 1);
            }
        }

        [Fact]
        public void The_first_check_of_a_ship_is_never_put_off()
        {
            foreach (bool halfRate in new[] { false, true }) Assert.Equal(0, Sail(10, 4, halfRate, true, _ => false)[0].Tick);
        }

        [Theory]
        [InlineData(4)]
        [InlineData(14)]
        public void Half_rate_doubles_the_time_between_checks_and_keeps_the_crush_damage(int interval)
        {
            List<(long Tick, int Intervals)> checks = Sail(1000, interval, true, true, _ => false);
            Assert.All(Gaps(checks), gap => Assert.Equal(2 * interval, gap));
            Assert.All(checks.Skip(1), c => Assert.Equal(2, c.Intervals));
        }

        [Fact]
        public void Half_rate_under_fire_goes_back_to_the_ships_own_pace() =>
            Assert.All(Gaps(Sail(500, 6, true, true, _ => true)), gap => Assert.Equal(6, gap));

        [Fact]
        public void Half_rate_alone_checks_a_hit_at_once()
        {
            for (long hit = 1; hit < 100; hit++) Assert.Contains(Sail(200, 6, true, false, now => now == hit), c => c.Tick == hit);
        }

        [Fact]
        public void Highest_water_counts_waves_weather_and_tide() => Assert.Equal(1000 + 2 * 3 * 1.25 + 4 + 1, DryLandRules.HighestWater(1000, 2, 3, 4), 6);

        [Fact]
        public void Negative_settings_raise_the_limit_too() => Assert.Equal(DryLandRules.HighestWater(1000, 2, 3, 4), DryLandRules.HighestWater(1000, -2, 3, -4), 6);

        [Theory]
        [InlineData(1100, 50, true)]
        [InlineData(1100, 100, false)]
        [InlineData(900, 0, false)]
        [InlineData(double.NaN, 0, false)]
        [InlineData(1100, double.NaN, false)]
        public void A_grid_is_dry_only_when_its_lowest_point_is_above_the_water(double centre, double reach, bool dry) => Assert.Equal(dry, DryLandRules.IsAbove(centre, reach, 1000));

        [Fact]
        public void Water_without_a_level_leaves_no_grid_dry() => Assert.False(DryLandRules.IsAbove(1100, 1, double.NaN));

        [Theory]
        [InlineData(0L)]
        [InlineData(-5L)]
        [InlineData(long.MaxValue)]
        [InlineData(141234567890123456L)]
        public void A_dry_grid_is_refreshed_every_tenth_tick(long id)
        {
            long[] ticks = Enumerable.Range(0, 100).Select(i => (long)i).Where(now => DryLandRules.IsRefresh(now, id)).ToArray();
            Assert.Equal(10, ticks.Length);
            Assert.All(ticks.Zip(ticks.Skip(1), (a, b) => b - a), gap => Assert.Equal(10, gap));
        }
    }
}
