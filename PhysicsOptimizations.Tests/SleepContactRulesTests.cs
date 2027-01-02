using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Quiet terrain sleep (GVK-Settings#977): resting contact may sleep, a ship stuck in terrain never does.</summary>
    public class SleepContactRulesTests
    {
        private const float Depth = SleepContactRules.DefaultMaxDepth;
        private const float Speed = SleepContactRules.DefaultMaxSpeed;
        private const float PushApartDepth = 0.20f;

        private static AwakeReason Verdict(float havokDistance, float separatingVelocity, bool clanging = false, bool pushed = false, bool quiet = true)
        {
            float deepMeters = SleepContactRules.DeepMeters(Depth, PushApartDepth);
            bool deep = SleepContactRules.IsDeep(havokDistance, deepMeters);
            bool moving = SleepContactRules.IsMoving(separatingVelocity, Speed);
            return SleepContactRules.TerrainVerdict(quiet, anyContact: true, deep, moving, clanging, pushed);
        }

        [Fact]
        public void A_wreck_resting_on_its_belly_may_sleep() => Assert.Equal(AwakeReason.None, Verdict(-0.01f, 0.02f));

        [Fact]
        public void Resting_in_the_gap_havok_keeps_may_sleep() => Assert.Equal(AwakeReason.None, Verdict(0.03f, 0f));

        [Fact]
        public void With_the_switch_off_any_touch_keeps_it_awake_as_before() =>
            Assert.Equal(AwakeReason.TerrainContact, Verdict(0.03f, 0f, quiet: false));

        [Fact]
        public void Not_touching_terrain_is_never_held_by_the_old_rule() =>
            Assert.Equal(AwakeReason.None, SleepContactRules.TerrainVerdict(false, false, false, false, false, false));

        [Fact]
        public void A_ship_wedged_in_terrain_stays_awake() => Assert.Equal(AwakeReason.DeepTerrainContact, Verdict(-0.25f, 0f));

        [Fact]
        public void A_ship_sunk_into_rock_stays_awake() => Assert.Equal(AwakeReason.DeepTerrainContact, Verdict(-2.0f, 0f));

        [Fact]
        public void Grinding_or_bouncing_on_terrain_stays_awake()
        {
            Assert.Equal(AwakeReason.MovingTerrainContact, Verdict(-0.01f, 0.4f));
            Assert.Equal(AwakeReason.MovingTerrainContact, Verdict(-0.01f, -0.4f));
        }

        [Fact]
        public void Clanging_or_being_pushed_apart_stays_awake()
        {
            Assert.Equal(AwakeReason.Clanging, Verdict(-0.01f, 0f, clanging: true));
            Assert.Equal(AwakeReason.BeingPushedApart, Verdict(-0.01f, 0f, pushed: true));
        }

        [Fact]
        public void Deep_contact_wins_over_everything_else() => Assert.Equal(AwakeReason.DeepTerrainContact, Verdict(-0.30f, 1f, true, true));

        [Theory]
        [InlineData(0.20f)]
        [InlineData(0.05f)]
        [InlineData(0.30f)]
        [InlineData(1.00f)]
        [InlineData(0f)]
        public void Every_depth_push_apart_acts_on_counts_as_deep(float pushApartDepth)
        {
            // Push-apart rescues a hull pressed in to its embedded depth (any penetration when it is 0),
            // and a hull with its centre in rock pressed in to 0.10 m. Whatever the quiet depth is set to,
            // each of those must count as deep.
            foreach (float configured in new[] { 0f, 0.01f, 0.05f, 0.10f, 0.5f, 5f })
            {
                float deep = SleepContactRules.DeepMeters(configured, pushApartDepth);
                float wedged = pushApartDepth > 0f ? pushApartDepth : 0.0011f;
                Assert.True(SleepContactRules.IsDeep(-wedged, deep), $"wedged at {wedged} with quiet depth {configured}");
                Assert.True(SleepContactRules.IsDeep(-PushApartRules.EmbeddedMinPenetrationMeters, deep), $"embedded with quiet depth {configured}");
            }
        }

        [Fact]
        public void The_quiet_depth_never_exceeds_push_apart_depths()
        {
            Assert.Equal(0.05f, SleepContactRules.DeepMeters(0.05f, 0.20f));
            Assert.Equal(PushApartRules.EmbeddedMinPenetrationMeters, SleepContactRules.DeepMeters(1f, 0.20f));
            Assert.Equal(0.03f, SleepContactRules.DeepMeters(0.05f, 0.03f));
            Assert.Equal(0.001f, SleepContactRules.DeepMeters(0.05f, 0f));
            Assert.Equal(0f, SleepContactRules.DeepMeters(-1f, 0.20f));
        }

        [Fact]
        public void A_gap_is_never_deep() => Assert.False(SleepContactRules.IsDeep(0.02f, 0f));

        [Fact]
        public void Hard_contact_is_remembered_across_a_whole_sleep_check()
        {
            // The sleep check runs every 60 frames: a stamp just after one check is still there at the next
            const ulong stamped = 1001;
            Assert.True(SleepContactRules.IsWithin(stamped, stamped + 59, SleepContactRules.HardContactFrames));
            Assert.True(SleepContactRules.IsWithin(stamped, stamped + 60, SleepContactRules.HardContactFrames));
            Assert.False(SleepContactRules.IsWithin(stamped, stamped + 61, SleepContactRules.HardContactFrames));
            Assert.False(SleepContactRules.IsWithin(stamped, stamped - 1, SleepContactRules.HardContactFrames));
        }

        /// <summary>The game tells the warm-up every frame from <paramref name="from"/> to <paramref name="to"/>.</summary>
        private static void Frames(QuietWarmUp warmUp, bool noting, ulong from, ulong to)
        {
            for (ulong frame = from; frame <= to; frame++) warmUp.Observe(noting, frame);
        }

        [Fact]
        public void Switched_on_the_quiet_rule_waits_a_whole_contact_window()
        {
            // No deep or moving contact is noted before the switch: a stuck ship has none yet when it goes on
            var warmUp = new QuietWarmUp();
            Frames(warmUp, false, 1000, 1059);
            Assert.False(warmUp.Ready(1060));
            Frames(warmUp, true, 1060, 1119);
            Assert.False(warmUp.Ready(1119));
            Frames(warmUp, true, 1120, 1120);
            Assert.True(warmUp.Ready(1120));
            Assert.True(warmUp.Ready(1121));
        }

        [Fact]
        public void Switched_off_and_on_again_the_quiet_rule_waits_again()
        {
            var warmUp = new QuietWarmUp();
            Frames(warmUp, true, 1000, 1100);
            Assert.True(warmUp.Ready(1100));
            Frames(warmUp, false, 1101, 1101);
            Assert.False(warmUp.Ready(1101));
            Frames(warmUp, true, 1102, 1150);
            Assert.False(warmUp.Ready(1150));
            Frames(warmUp, true, 1151, 1162);
            Assert.True(warmUp.Ready(1162));
        }

        [Fact]
        public void After_the_master_switch_was_off_the_quiet_rule_waits_again()
        {
            // The plugin's update does not run with the master switch off, and nothing is noted meanwhile
            var warmUp = new QuietWarmUp();
            Frames(warmUp, true, 1000, 1100);
            Assert.False(warmUp.Ready(1300));
            Frames(warmUp, true, 1300, 1359);
            Assert.False(warmUp.Ready(1359));
            Frames(warmUp, true, 1360, 1360);
            Assert.True(warmUp.Ready(1360));
        }

        [Fact]
        public void Sleep_checks_pausing_do_not_restart_the_wait()
        {
            // Noting goes on while every grid is moving and no sleep check asks
            var warmUp = new QuietWarmUp();
            Frames(warmUp, true, 1000, 1500);
            Assert.True(warmUp.Ready(1501));
        }

        [Fact]
        public void Only_terrain_reasons_count_as_terrain()
        {
            Assert.True(SleepContactRules.IsTerrainReason(AwakeReason.DeepTerrainContact));
            Assert.True(SleepContactRules.IsTerrainReason(AwakeReason.BeingPushedApart));
            Assert.False(SleepContactRules.IsTerrainReason(AwakeReason.Moving));
            Assert.False(SleepContactRules.IsTerrainReason(AwakeReason.None));
        }

        [Fact]
        public void Every_reason_and_kind_has_words()
        {
            foreach (AwakeReason reason in System.Enum.GetValues(typeof(AwakeReason)))
                Assert.NotEqual(reason.ToString(), SleepContactRules.Describe(reason));
            foreach (AwakeKind kind in System.Enum.GetValues(typeof(AwakeKind)))
                Assert.False(string.IsNullOrEmpty(SleepContactRules.Describe(kind)));
        }
    }

    public class AwakeTallyTests
    {
        private static AwakeTally Sample()
        {
            var tally = new AwakeTally { Clusters = 2 };
            tally.AddBody(AwakeKind.LargeShip);
            tally.AddGrid(1, "Hauler", 900, AwakeKind.LargeShip, AwakeReason.Piloted);
            tally.AddBody(AwakeKind.SmallShip);
            tally.AddGrid(2, "Wreck", 40, AwakeKind.SmallShip, AwakeReason.DeepTerrainContact);
            tally.AddBody(AwakeKind.SmallShip);
            tally.AddGrid(3, "Buggy", 120, AwakeKind.SmallShip, AwakeReason.DeepTerrainContact);
            tally.AddBody(AwakeKind.Character);
            tally.AddBody(AwakeKind.FloatingObject);
            return tally;
        }

        [Fact]
        public void A_grid_with_two_bodies_is_listed_once()
        {
            var tally = Sample();
            tally.AddBody(AwakeKind.LargeShip);
            Assert.False(tally.AddGrid(1, "Hauler", 900, AwakeKind.LargeShip, AwakeReason.Piloted));
            Assert.Equal(6, tally.Bodies);
            Assert.Equal(3, tally.Grids.Count);
        }

        [Fact]
        public void The_list_counts_bodies_by_kind_and_grids_by_reason()
        {
            var lines = Sample().Lines(10);
            Assert.Equal("5 awake bodies in 2 physics clusters: 3 vehicles and 0 stations, 3 grids in all", lines[0]);
            Assert.Contains(lines, l => l.Trim() == "2  small ship grids");
            Assert.Contains(lines, l => l.Trim() == "1  characters");
            int byReason = lines.FindIndex(l => l.StartsWith("Awake vehicles and stations by"));
            Assert.Equal("2  pressed deep into terrain", lines[byReason + 1].Trim());
        }

        [Fact]
        public void The_largest_grids_come_first_with_their_reason()
        {
            var lines = Sample().Lines(2);
            int at = lines.FindIndex(l => l.StartsWith("Largest 2"));
            Assert.Equal("900 blocks  Hauler (1), large ship grid: piloted or on autopilot", lines[at + 1].Trim());
            Assert.Contains("Buggy (3)", lines[at + 2]);
            Assert.Equal(at + 3, lines.Count);
        }

        [Fact]
        public void Grid_names_stay_on_one_line_of_the_report()
        {
            var tally = new AwakeTally();
            tally.AddGrid(1, "Ore\nHauler `2`", 900, AwakeKind.LargeShip, AwakeReason.Piloted);
            tally.AddGrid(2, null, 10, AwakeKind.SmallShip, AwakeReason.Moving);
            tally.AddGrid(3, "\uE001", 5, AwakeKind.SmallShip, AwakeReason.Moving);
            Assert.Equal("Ore Hauler 2", tally.Grids[0].Name);
            Assert.Equal("(no name)", tally.Grids[1].Name);
            Assert.Equal("(no name)", tally.Grids[2].Name);
        }

        [Fact]
        public void An_empty_world_says_so_in_one_line() =>
            Assert.Equal(new[] { "0 awake bodies in 0 physics clusters: 0 vehicles and 0 stations, 0 grids in all" }, new AwakeTally().Lines(20).ToArray());

        [Fact]
        public void Stations_have_their_own_kind_and_are_no_vehicles()
        {
            var tally = Sample();
            tally.AddBody(AwakeKind.Station);
            tally.AddGrid(9, "Base", 13762, AwakeKind.Station, AwakeReason.None, 9, AwakeMotion.Fixed);
            var lines = tally.Lines(1);
            Assert.StartsWith("6 awake bodies in 2 physics clusters: 3 vehicles and 1 stations", lines[0]);
            Assert.Contains(lines, l => l.Trim() == "1  station grids");
            int at = lines.FindIndex(l => l.StartsWith("Largest 1"));
            Assert.Equal("13,762 blocks  Base (9), station grid: station, fixed (the sleep check leaves stations alone)", lines[at + 1].Trim());
            Assert.DoesNotContain(lines, l => l.Contains("not checked yet"));
        }

        [Fact]
        public void Wheels_and_parts_count_with_their_vehicle()
        {
            var tally = new AwakeTally { Clusters = 1 };
            tally.AddGrid(1, "Truck", 590, AwakeKind.SmallShip, AwakeReason.Moving);
            for (int i = 0; i < 4; i++) tally.AddGrid(10 + i, "Wheel", 1, AwakeKind.Wheel, AwakeReason.Wheel, 1);
            tally.AddGrid(20, "Crane arm", 30, AwakeKind.Part, AwakeReason.Moving, 1);
            tally.AddGrid(30, "Lost wheel", 1, AwakeKind.Wheel, AwakeReason.Wheel, 99);
            var lines = tally.Lines(5);
            int byReason = lines.FindIndex(l => l.StartsWith("Awake vehicles and stations by"));
            Assert.Equal("1  moving", lines[byReason + 1].Trim());
            Assert.Equal("1  wheel, sleeps with its vehicle", lines[byReason + 2].Trim());
            Assert.Contains(lines, l => l.Trim() == "590 blocks  Truck (1), small ship grid, 4 wheels, 1 rotor, hinge or piston parts: moving");
        }

        [Fact]
        public void Other_bodies_are_named_by_type_and_block_with_how_havok_treats_them()
        {
            var tally = new AwakeTally { Clusters = 1 };
            tally.AddOther("MyEntitySubpart", "LargeBlockSlideDoor", "Hangar", AwakeMotion.Simulated);
            tally.AddOther("MyEntitySubpart", "LargeBlockSlideDoor", "Hangar", AwakeMotion.Keyframed);
            tally.AddOther("MyEntitySubpart", "LargeBlockSlideDoor", "Outpost", AwakeMotion.Simulated);
            tally.AddOther("MyMissile", null, null, AwakeMotion.Simulated);
            var lines = tally.Lines(5);
            Assert.Contains(lines, l => l.Trim() == "4  other");
            Assert.Contains(lines, l => l.Trim() == "3  LargeBlockSlideDoor (MyEntitySubpart): 2 simulated, 1 keyframed on Hangar, Outpost");
            Assert.Contains(lines, l => l.Trim() == "1  MyMissile: 1 simulated");
        }
    }
}
