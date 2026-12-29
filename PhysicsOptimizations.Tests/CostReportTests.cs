using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>The report an admin pastes to someone else. One clock tick is one microsecond here.</summary>
    public class CostReportTests
    {
        private const string Water = "Water Mod (Workshop 2200451495)";

        private static CostRow Row(string mod, string name, long total, long own, long calls)
        {
            var tally = new CostTally();
            CostRow row = tally.AddRow(mod, name);
            row.Total = total;
            row.Own = own;
            row.Calls = calls;
            return row;
        }

        private static CostData Data()
        {
            var data = new CostData { Seconds = 2, Ticks = 100, ClockPerMs = 1000, WorldUpdate = 1_500_000 };
            data.ModLabels["Water Mod"] = Water;
            data.ModLabels["Another"] = "Another (Workshop 5)";
            data.Session.Add(Row("Space Engineers", "Sandbox.Game.World.MySector", 700_000, 600_000, 100));
            data.Session.Add(Row(Water, "Jakaria.Session", 750_000, 50_000, 100));
            data.Session.Add(Row("Another (Workshop 5)", "Other.Session", 60_000, 60_000, 100));
            data.Logic.Add(Row("Another (Workshop 5)", "Other.BlockLogic", 100_000, 100_000, 300));
            return data;
        }

        private static string[] Lines(string report) => report.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        [Fact]
        public void Two_components_called_session_can_be_told_apart()
        {
            string report = CostReport.Build(Data());
            Assert.Contains(Water + " | Jakaria.Session", report);
            Assert.Contains("Another (Workshop 5) | Other.Session", report);
        }

        [Fact]
        public void Times_are_per_tick()
        {
            string line = Lines(CostReport.Build(Data())).Last(l => l.EndsWith("Jakaria.Session"));
            Assert.StartsWith("    7.500", line);
        }

        [Fact]
        public void Biggest_costs_are_ranked_by_own_time()
        {
            string[] lines = Lines(CostReport.Build(Data()));
            int at = System.Array.FindIndex(lines, l => l.StartsWith("BIGGEST COSTS"));
            Assert.Contains("MySector", lines[at + 1]);
            Assert.Contains("Other.BlockLogic", lines[at + 2]);
        }

        [Fact]
        public void A_mod_total_adds_what_only_the_games_timer_saw()
        {
            CostData data = Data();
            data.GameTimers = new() { new GameTimer { Name = "Another", IsMod = true, Microseconds = 200_000 } };
            string line = Lines(CostReport.Build(data)).First(l => l.EndsWith("  Another (Workshop 5)"));
            Assert.Equal(new[] { "2.000", "0.600", "1.000", "0.400" }, line.Split(' ').Where(s => s.Length > 0).Take(4).ToArray());
        }

        [Fact]
        public void Block_loss_and_stations_show_in_the_water_part()
        {
            CostData data = Data();
            data.WaterLabel = Water;
            data.Water = new WaterCosts();
            var dock = new WaterGridCounts { EntityId = 42, Name = "Dock\nYard", Kind = WaterGridKind.Station, Blocks = 5000 };
            data.Water.Grids[42] = dock;
            data.Water.Add(dock, WaterCheck.BlocksLost, 400_000, 5000);
            data.Water.EndTick();
            string report = CostReport.Build(data);

            Assert.Contains("4.000 ms/tick for 1 checks after losing blocks, of 1 checks in all", report);
            Assert.Contains("1 of 1 stations", report);
            Assert.Contains("Dock Yard (station, 42)", report);
            Assert.Contains("    3.500  the rest of it", report);
        }

        [Fact]
        public void Skipped_water_updates_show_with_the_switches_that_were_on()
        {
            CostData data = Data();
            data.WaterLabel = Water;
            data.Water = new WaterCosts();
            data.WaterSwitches = "Physics Optimizer: station block checks every 10 s, dry land skip off.";
            var dock = new WaterGridCounts { EntityId = 42, Name = "Dock", Kind = WaterGridKind.Station, Blocks = 5000 };
            data.Water.Grids[42] = dock;
            for (int i = 0; i < data.Ticks; i++) data.Water.AddSkipped(dock, 1);
            string report = CostReport.Build(data);

            Assert.Contains("  " + data.WaterSwitches, report);
            Assert.Contains("Updates skipped per tick: 1.0 of 1.0 for ", report);
        }

        [Fact]
        public void Ship_checks_put_off_show_per_second()
        {
            CostData data = Data();
            data.WaterLabel = Water;
            data.Water = new WaterCosts();
            Assert.DoesNotContain("put off", CostReport.Build(data));
            var ship = new WaterGridCounts { EntityId = 7, Name = "Golo", Kind = WaterGridKind.LargeShip };
            for (int i = 0; i < 3 * data.Seconds; i++) data.Water.AddHeld(ship, 1);
            Assert.Contains("Ship checks put off per second: 3.0 for large ships, 0.0 for small grids", CostReport.Build(data));
        }

        [Fact]
        public void A_server_without_water_mod_says_so()
        {
            CostData data = Data();
            data.WaterStatus = "Not loaded in this world.";
            Assert.Contains("WATER MOD\r\n  Not loaded in this world.", CostReport.Build(data));
        }

        [Fact]
        public void A_world_that_never_ran_gives_a_reason_and_no_table()
        {
            string report = CostReport.Build(new CostData { EndedEarly = "the world barely ran" });
            Assert.Contains("Pause game when empty", report);
            Assert.DoesNotContain("SESSION COMPONENTS", report);
        }

        [Fact]
        public void A_part_that_could_not_be_timed_is_not_shown_as_free()
        {
            CostData data = Data();
            data.Session.Clear();
            data.SessionMeasured = false;
            string report = CostReport.Build(data);
            Assert.Contains("Not measured, see NOTES.", report);
            Assert.Contains("Incomplete", CostReport.Summary(data));
        }

        [Theory]
        [InlineData("Water Mod", 2200451495UL, "Steam", "Water Mod (Workshop 2200451495)")]
        [InlineData("Water Mod", 7UL, "mod.io", "Water Mod (mod.io 7)")]
        [InlineData("", 7UL, null, "Workshop 7")]
        [InlineData("Test", 0UL, null, "Test (local mod)")]
        [InlineData("A\tB\u0007  C", 0UL, null, "A B C (local mod)")]
        public void Mod_labels(string name, ulong id, string service, string label) => Assert.Equal(label, CostReport.ModLabel(name, id, service));

        [Fact]
        public void The_summary_fits_in_one_discord_message() => Assert.InRange(CostReport.Summary(Data()).Length, 1, 2000);

        [Fact]
        public void The_awake_list_follows_the_world_counts()
        {
            CostData data = Data();
            data.World.Add("3 grids");
            data.Awake.Add("5 awake bodies in 2 physics clusters, 3 of them grids");
            string[] lines = Lines(CostReport.Build(data));
            int world = System.Array.FindIndex(lines, l => l.StartsWith("WORLD AT THE END"));
            int awake = System.Array.FindIndex(lines, l => l.StartsWith("AWAKE AT THE END"));
            Assert.True(awake > world && world >= 0);
            Assert.Equal("  5 awake bodies in 2 physics clusters, 3 of them grids", lines[awake + 1]);
        }

        [Fact]
        public void No_awake_list_means_no_awake_section() => Assert.DoesNotContain("AWAKE AT THE END", CostReport.Build(Data()));
    }
}
