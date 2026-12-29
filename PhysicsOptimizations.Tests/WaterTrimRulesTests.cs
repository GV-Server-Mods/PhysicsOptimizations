using System;
using System.Collections.Generic;
using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>When a station gets its Water Mod block check, and which grids no water can reach.</summary>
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
