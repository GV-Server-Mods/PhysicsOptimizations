using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Reading Water Mod's block checks from its two timer fields.</summary>
    public class WaterCheckRulesTests
    {
        private const int Interval = 20;

        private static WaterCheck After(bool asked, int countdown, bool near = true, int before = 100, int now = 100) =>
            WaterCheckRules.Classify(new WaterTimer(asked, countdown), new WaterTimer(false, Interval), Interval, near, before, now);

        [Theory]
        [InlineData(1)]
        [InlineData(0)]
        public void A_countdown_that_runs_out_is_a_scheduled_check(int countdown) => Assert.Equal(WaterCheck.Scheduled, After(false, countdown));

        [Fact]
        public void Losing_blocks_forces_a_check() => Assert.Equal(WaterCheck.BlocksLost, After(true, 15, now: 99));

        [Fact]
        public void Gaining_blocks_forces_a_check() => Assert.Equal(WaterCheck.BlocksAdded, After(true, 15, now: 101));

        [Fact]
        public void A_forced_check_without_a_block_change_has_another_reason() => Assert.Equal(WaterCheck.OtherForced, After(true, 15));

        [Fact]
        public void A_grid_not_seen_before_is_not_counted_as_block_loss() => Assert.Equal(WaterCheck.OtherForced, After(true, 15, before: -1));

        [Fact]
        public void A_check_that_was_due_anyway_is_not_blamed_on_block_loss() => Assert.Equal(WaterCheck.Scheduled, After(true, 1, now: 99));

        [Fact]
        public void A_grid_far_above_the_water_is_never_checked() => Assert.Equal(WaterCheck.None, After(true, 0, near: false));

        [Fact]
        public void Counting_down_is_no_check() =>
            Assert.Equal(WaterCheck.None, WaterCheckRules.Classify(new WaterTimer(false, 15), new WaterTimer(false, 14), Interval, true, 100, 100));

        [Fact]
        public void A_request_left_standing_was_not_served() =>
            Assert.Equal(WaterCheck.None, WaterCheckRules.Classify(new WaterTimer(true, 15), new WaterTimer(true, 15), Interval, true, 100, 99));

        [Fact]
        public void An_interval_of_zero_checks_every_tick() =>
            Assert.Equal(WaterCheck.Scheduled, WaterCheckRules.Classify(new WaterTimer(false, 0), new WaterTimer(false, 0), 0, true, 100, 100));

        [Fact]
        public void Stations_checked_together_are_counted_per_tick()
        {
            var costs = new WaterCosts();
            var a = new WaterGridCounts { EntityId = 1, Kind = WaterGridKind.Station };
            var b = new WaterGridCounts { EntityId = 2, Kind = WaterGridKind.Station };
            costs.Add(a, WaterCheck.Scheduled, 5, 10);
            costs.Add(b, WaterCheck.BlocksLost, 7, 20);
            costs.EndTick();
            costs.Add(a, WaterCheck.None, 1, 0);
            costs.EndTick();

            Assert.Equal(2, costs.MostStationChecksInOneTick);
            WaterCounts stations = costs.Kind(WaterGridKind.Station);
            Assert.Equal((3L, 13L, 2L, 12L, 30L, 1L, 7L), (stations.Updates, stations.Time, stations.Checks, stations.CheckTime, stations.BlocksChecked, stations.LostChecks, stations.LostCheckTime));
            Assert.Equal(0, costs.Kind(WaterGridKind.LargeShip).Updates);
        }

        [Fact]
        public void A_skipped_update_is_wanted_and_timed_but_no_check()
        {
            var costs = new WaterCosts();
            var a = new WaterGridCounts { EntityId = 1, Kind = WaterGridKind.Station };
            costs.AddSkipped(a, 2);
            costs.Add(a, WaterCheck.Scheduled, 5, 10);
            WaterCounts stations = costs.Kind(WaterGridKind.Station);
            Assert.Equal((2L, 1L, 7L, 1L), (stations.Updates, stations.Skipped, stations.Time, stations.Checks));
            Assert.Equal(1, a.Skipped);
        }

        [Fact]
        public void A_check_put_off_is_an_update_without_a_check()
        {
            var costs = new WaterCosts();
            var a = new WaterGridCounts { EntityId = 1, Kind = WaterGridKind.LargeShip };
            costs.AddHeld(a, 2);
            costs.Add(a, WaterCheck.BlocksLost, 5, 10);
            WaterCounts ships = costs.Kind(WaterGridKind.LargeShip);
            Assert.Equal((2L, 1L, 7L, 1L), (ships.Updates, ships.Held, ships.Time, ships.Checks));
            costs.Clear();
            Assert.Equal(0, ships.Held);
        }
    }
}
