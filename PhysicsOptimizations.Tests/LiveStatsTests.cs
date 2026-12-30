using System.Linq;
using PhysicsOptimizer.Modules;
using PhysicsOptimizer.Services;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class LiveStatsTests
    {
        private static LiveStatGroup Group(LiveStatsBoard board, string title) =>
            board.Column1.Concat(board.Column2).Concat(board.Column3).Single(g => g.Title.EndsWith(title));

        private static string Value(LiveStatsBoard board, string group, string label) =>
            Group(board, group).Rows.Single(r => r.Label == label).Value;

        private static LiveStatsBoard Board(LiveStatsSnapshot snapshot)
        {
            var board = new LiveStatsBoard();
            board.Apply(snapshot);
            return board;
        }

        [Theory]
        [InlineData("Active. Craft held now: 3.", "Active")]
        [InlineData("Active.", "Active")]
        [InlineData("Off.", "Off")]
        [InlineData("Waiting for a world.", "Waiting for a world")]
        [InlineData("Not running.", "Waiting for a world")]
        [InlineData("Concealment is not installed, so nothing is held.", "Not running")]
        [InlineData("Stopped after an error, Water Mod runs as normal: boom", "Not running")]
        public void A_status_line_shortens_to_its_state(string status, string state) =>
            Assert.Equal(state, LiveStatsBoard.ShortState(status));

        [Fact]
        public void A_running_hold_shows_each_number_by_itself()
        {
            var board = Board(new LiveStatsSnapshot
            {
                HoldStatus = "Active. ...",
                Hold = new HoldCounts { Held = 3, FromSave = 1, HeldEver = 1234, Released = 4, PushesBlocked = 9, Water = WaterHold.UpdateSkipped }
            });
            Assert.Equal("Active", Value(board, "Concealed Craft Hold", "State"));
            Assert.Equal("3", Value(board, "Concealed Craft Hold", "Craft held now"));
            Assert.Equal("1,234", Value(board, "Concealed Craft Hold", "Held since the world loaded"));
            Assert.Equal("9", Value(board, "Concealed Craft Hold", "Pushes on held craft blocked"));
            Assert.Equal("Update skipped", Value(board, "Concealed Craft Hold", "Water Mod on held craft"));
            Assert.False(Group(board, "Concealed Craft Hold").HasProblem);
        }

        [Fact]
        public void A_hold_that_cannot_run_says_why_and_shows_no_old_numbers()
        {
            const string why = "Concealment is not installed, so nothing is held.";
            var board = Board(new LiveStatsSnapshot { HoldStatus = why, Hold = new HoldCounts { Held = 3 } });
            Assert.Equal(why, Group(board, "Concealed Craft Hold").Problem);
            Assert.Equal(LiveStatRow.Unknown, Value(board, "Concealed Craft Hold", "Craft held now"));
        }

        [Fact]
        public void A_switched_off_feature_reads_disabled()
        {
            var board = Board(new LiveStatsSnapshot());
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Concealed Craft Hold", "Craft held now"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Water Mod", "Grid updates Water Mod wanted per tick"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Rigid Body Sleep", "Asleep on terrain now"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Grid Defender Detail", "Rammings blocked"));
        }

        [Fact]
        public void Water_shows_only_the_numbers_of_switches_that_are_on()
        {
            var board = Board(new LiveStatsSnapshot
            {
                WaterStatus = "Active. ...", WaterStationOn = true, WaterShipLimitOn = true,
                WaterWantedPerTick = 41.6, WaterSkippedPerTick = 30, WaterHeldLastSecond = 2, WaterHeldTotal = 5000, WaterLargeShips = 3
            });
            Assert.Equal("42", Value(board, "Water Mod", "Grid updates Water Mod wanted per tick"));
            Assert.Equal("5,000", Value(board, "Water Mod", "Early ship checks put off, total"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Water Mod", "Large ships in or near water"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Water Mod", "Faster block check"));
        }

        [Fact]
        public void Water_not_yet_measured_or_not_patched_reads_as_unknown()
        {
            var fresh = Board(new LiveStatsSnapshot { WaterStatus = "Active.", WaterStationOn = true });
            Assert.Equal(LiveStatRow.Unknown, Value(fresh, "Water Mod", "Of those, skipped per tick"));

            const string why = "Water Mod is not in this world, so nothing runs.";
            var absent = Board(new LiveStatsSnapshot { WaterStatus = why, WaterStationOn = true, WaterFastOn = true, WaterWantedPerTick = 5 });
            Assert.Equal(why, Group(absent, "Water Mod").Problem);
            Assert.Equal(LiveStatRow.Unknown, Value(absent, "Water Mod", "Grid updates Water Mod wanted per tick"));
            Assert.Equal(LiveStatRow.Unknown, Value(absent, "Water Mod", "Faster block check"));
        }

        [Fact]
        public void A_faster_check_that_switched_itself_off_says_why()
        {
            const string why = "Switched itself off, Water Mod does its own checks: results differed";
            var board = Board(new LiveStatsSnapshot { WaterStatus = "Active. ...", WaterFastOn = true, FastStatus = why, FastChecks = 7 });
            Assert.Equal("Switched itself off", Value(board, "Water Mod", "Faster block check"));
            Assert.Equal(why, Group(board, "Water Mod").Problem);
            Assert.Equal(LiveStatRow.Unknown, Value(board, "Water Mod", "Checks done, last second"));
        }

        [Fact]
        public void Quiet_terrain_sleep_off_says_what_still_sleeps()
        {
            var board = Board(new LiveStatsSnapshot { SleepOn = true, ActiveBodies = 12, AsleepOnTerrain = 4 });
            Assert.Equal("Off: the plugin never sleeps a grid touching terrain (Havok still sleeps a truly still one)", Value(board, "Rigid Body Sleep", "Quiet terrain sleep"));
            Assert.Equal("12", Value(board, "Rigid Body Sleep", "Active rigid bodies"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Rigid Body Sleep", "Asleep on terrain now"));
        }

        [Fact]
        public void Skipped_components_read_by_their_checkbox_names()
        {
            var board = Board(new LiveStatsSnapshot { TrimSkipped = "MyPlanetaryEncountersGenerator, MyContractRiskSessionComponent" });
            Assert.Equal("Planetary encounters\nContract risk", Value(board, "Vanilla Trim", "Components skipped at last world load"));
        }

        [Fact]
        public void An_update_changes_the_same_rows()
        {
            var board = Board(new LiveStatsSnapshot { OreOn = true, FloatingObjects = 1 });
            LiveStatRow row = Group(board, "Ore Merge").Rows.Single();
            int changes = 0;
            row.PropertyChanged += (_, _) => changes++;
            board.Apply(new LiveStatsSnapshot { OreOn = true, FloatingObjects = 1 });
            board.Apply(new LiveStatsSnapshot { OreOn = true, FloatingObjects = 2 });
            Assert.Equal("2", row.Value);
            Assert.Equal(1, changes);
        }
    }
}
