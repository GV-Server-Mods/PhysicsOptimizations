using System.Collections.Generic;
using System.Linq;
using PhysicsOptimizer.Modules;
using PhysicsOptimizer.Services;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class LiveStatsTests
    {
        private static IEnumerable<LiveStatGroup> Boxes(LiveStatsBoard board) =>
            board.Physics.Groups.Concat(board.Collisions.Groups).Concat(board.Features.Groups);

        private static LiveStatGroup Group(LiveStatsBoard board, string title) =>
            Boxes(board).Single(g => g.Title.EndsWith(title));

        private static LiveStatTile Tile(LiveStatsBoard board, string caption) => board.Tiles.Single(t => t.Caption == caption);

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
        [InlineData("Waiting for a world.", "No world yet")]
        [InlineData("Not running.", "No world yet")]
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
            Assert.Equal("1,234", Value(board, "Concealed Craft Hold", "Held since load"));
            Assert.Equal("9", Value(board, "Concealed Craft Hold", "Pushes blocked"));
            Assert.Equal("Update skipped", Value(board, "Concealed Craft Hold", "Water Mod on held"));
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
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Water Mod", "Updates wanted / tick"));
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
            Assert.Equal("42", Value(board, "Water Mod", "Updates wanted / tick"));
            Assert.Equal("5,000", Value(board, "Water Mod", "Put off in total"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Water Mod", "Large ships in water"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Water Mod", "Faster block check"));
        }

        [Fact]
        public void Water_not_yet_measured_or_not_patched_reads_as_unknown()
        {
            var fresh = Board(new LiveStatsSnapshot { WaterStatus = "Active.", WaterStationOn = true });
            Assert.Equal(LiveStatRow.Unknown, Value(fresh, "Water Mod", "Updates skipped / tick"));

            const string why = "Water Mod is not in this world, so nothing runs.";
            var absent = Board(new LiveStatsSnapshot { WaterStatus = why, WaterStationOn = true, WaterFastOn = true, WaterWantedPerTick = 5 });
            Assert.Equal(why, Group(absent, "Water Mod").Problem);
            Assert.Equal(LiveStatRow.Unknown, Value(absent, "Water Mod", "Updates wanted / tick"));
            Assert.Equal(LiveStatRow.Unknown, Value(absent, "Water Mod", "Faster block check"));
        }

        [Fact]
        public void A_faster_check_that_switched_itself_off_says_why()
        {
            const string why = "Switched itself off, Water Mod does its own checks: results differed";
            var board = Board(new LiveStatsSnapshot { WaterStatus = "Active. ...", WaterFastOn = true, FastStatus = why, FastChecks = 7 });
            Assert.Equal("Stopped itself", Value(board, "Water Mod", "Faster block check"));
            Assert.Equal(why, Group(board, "Water Mod").Problem);
            Assert.Equal(LiveStatRow.Unknown, Value(board, "Water Mod", "Block checks / s"));
        }

        [Fact]
        public void Quiet_terrain_sleep_off_says_what_still_sleeps()
        {
            var board = Board(new LiveStatsSnapshot { SleepOn = true, ActiveBodies = 12, AsleepOnTerrain = 4 });
            Assert.Equal("Off", Value(board, "Rigid Body Sleep", "Quiet terrain sleep"));
            Assert.Contains("Havok still sleeps a truly still one", Group(board, "Rigid Body Sleep").Rows.Single(r => r.Label == "Quiet terrain sleep").Tip);
            Assert.Equal("12", Value(board, "Rigid Body Sleep", "Active rigid bodies"));
            Assert.Equal(LiveStatRow.Disabled, Value(board, "Rigid Body Sleep", "Asleep on terrain now"));
        }

        [Fact]
        public void Each_trimmed_component_has_its_own_row()
        {
            var board = Board(new LiveStatsSnapshot { TrimSkipped = "MyPlanetaryEncountersGenerator, MyContractRiskSessionComponent" });
            Assert.Equal("Skipped", Value(board, "Vanilla Trim", "Planetary encounters"));
            Assert.Equal("Not skipped", Value(board, "Vanilla Trim", "Item contracts"));
            Assert.Equal("Skipped", Value(board, "Vanilla Trim", "Contract risk"));
        }

        [Fact]
        public void An_update_changes_the_same_rows()
        {
            var board = Board(new LiveStatsSnapshot { OreOn = true, FloatingObjects = 1 });
            LiveStatRow row = Group(board, "Havok Health & Sleep").Rows.Single(r => r.Label == "Floating objects now");
            int changes = 0;
            row.PropertyChanged += (_, _) => changes++;
            board.Apply(new LiveStatsSnapshot { OreOn = true, FloatingObjects = 1 });
            board.Apply(new LiveStatsSnapshot { OreOn = true, FloatingObjects = 2 });
            Assert.Equal("2", row.Value);
            Assert.Equal(1, changes);
        }

        [Fact]
        public void Every_value_is_one_short_line_however_large_the_numbers_are()
        {
            var board = Board(new LiveStatsSnapshot
            {
                DefenderOn = true, Evaluated = 9_999_999_999, Blocked = 9_999_999_999, OreOn = true, FloatingObjects = 9_999_999_999,
                HoldStatus = "Could not start, concealed craft are not held: a very long reason", FastStatus = "Switched itself off",
                SleepOn = true, WaterStatus = "Active.", WaterFastOn = true, DensityForcedFrom = 0.35f
            });
            foreach (LiveStatRow row in Boxes(board).SelectMany(g => g.Rows))
            {
                Assert.DoesNotContain("\n", row.Value);
                Assert.True(row.Value.Length <= 14, row.Label + ": " + row.Value);
                Assert.True(row.Label.Length <= 22, row.Label);
            }
            Assert.Equal("100.0%", Value(board, "Collision & Armor Defense", "Share blocked"));
        }

        [Fact]
        public void Three_boxes_to_a_section_and_five_tiles()
        {
            var board = new LiveStatsBoard();
            Assert.All(new[] { board.Physics, board.Collisions, board.Features }, fold => Assert.Equal(3, fold.Groups.Count));
            Assert.Equal(5, board.Tiles.Count);
        }

        [Fact]
        public void Tiles_and_section_headers_sum_up_the_boxes()
        {
            var board = Board(new LiveStatsSnapshot
            {
                SimSpeed = "0.86 TPS", SimSpeedLow = 0.81f,
                GridCountsOn = true, DynamicGrids = 276, SleepingGrids = 212,
                ClangingShips = 2, TopClanger = "Gaalsien Raider", TopClangerRate = 18,
                OreOn = true, FloatingObjects = 57, OreRemoved = 1840,
                DefenderOn = true, VoxelCrashesBlocked = 1877, LastIncidentTime = "13:00:02"
            });
            Assert.Equal("0.86", Tile(board, "Sim speed").Value);
            Assert.Equal("60 s low: 0.81", Tile(board, "Sim speed").Under);
            Assert.Equal("2", Tile(board, "Clanging ships").Value);
            Assert.Equal("Gaalsien Raider, 18/s", Tile(board, "Clanging ships").Under);
            Assert.Equal("64", Tile(board, "Awake grids").Value);
            Assert.Equal("212 asleep", Tile(board, "Awake grids").Under);
            Assert.Equal("57", Tile(board, "Floating objects").Value);
            Assert.Equal("1,840 merged", Tile(board, "Floating objects").Under);
            Assert.Equal("0", Tile(board, "Needs attention").Value);
            Assert.Equal("212 asleep, 64 awake", board.Physics.State);
            Assert.Equal("1,877 terrain crashes blocked", board.Collisions.State);
            Assert.Equal("No problems", board.Features.State);
            Assert.Equal("Last: 13:00:02", board.History.State);
            Assert.Equal("Debug logging off", board.Diagnostics.State);
        }

        [Fact]
        public void Tiles_say_when_there_is_no_world_or_a_feature_is_off()
        {
            var board = Board(new LiveStatsSnapshot());
            Assert.Equal(LiveStatRow.Unknown, Tile(board, "Clanging ships").Value);
            Assert.Equal("60 s low: " + LiveStatRow.Unknown, Tile(board, "Sim speed").Under);
            Assert.Equal("Off", Tile(board, "Awake grids").Value);
            Assert.Equal("Off", Tile(board, "Floating objects").Value);
            Assert.Equal("Rigid body sleep off", board.Physics.State);
            Assert.Equal("Grid Defender off", board.Collisions.State);
            Assert.Equal("No incidents yet", board.History.State);

            var stopped = Board(new LiveStatsSnapshot { GridCountsOn = true, OreOn = true });
            Assert.Equal(LiveStatRow.Unknown, Tile(stopped, "Awake grids").Value);
            Assert.Equal(LiveStatRow.Unknown, Tile(stopped, "Floating objects").Value);
            Assert.Equal("No world yet", stopped.Physics.State);
        }

        [Fact]
        public void Features_that_stopped_are_counted_and_named()
        {
            const string water = "Water Mod is not in this world, so nothing runs.";
            const string hold = "Concealment is not installed, so nothing is held.";
            var board = Board(new LiveStatsSnapshot { WaterStatus = water, HoldStatus = hold });
            LiveStatTile tile = Tile(board, "Needs attention");
            Assert.Equal("2", tile.Value);
            Assert.Equal("Concealment +1 more", tile.Under);
            Assert.Equal(hold + "\n" + water, tile.Tip);
            Assert.Equal("Concealed hold not running +1 more", board.Features.State);
            Assert.Equal(LiveStatFold.Warn, board.Features.Color);

            board.Apply(new LiveStatsSnapshot { WaterStatus = "Active.", WaterFastOn = true, FastStatus = "Switched itself off: boom", ConfigBroken = true });
            Assert.Equal("Config file +1 more", tile.Under);
            Assert.Equal("Faster block check stopped", board.Features.State);
        }

        [Theory]
        [InlineData(500, "Past 30s")]
        [InlineData(100, "Past 6s")]
        [InlineData(1000, "Past 60s")]
        [InlineData(5000, "Past 300s")]
        public void The_graph_says_how_long_its_readings_cover(int intervalMs, string label) =>
            Assert.Equal(label, LiveStatsBoard.GraphSpan(60, intervalMs));

        [Fact]
        public void The_sim_speed_low_forgets_readings_older_than_a_minute()
        {
            var low = new RecentLow();
            Assert.Equal(-1f, low.Lowest(0));
            low.Add(0, 0.5f);
            low.Add(30, 0.9f);
            Assert.Equal(0.5f, low.Lowest(30));
            Assert.Equal(0.9f, low.Lowest(61));
            Assert.Equal(-1f, low.Lowest(200));
        }
    }
}
