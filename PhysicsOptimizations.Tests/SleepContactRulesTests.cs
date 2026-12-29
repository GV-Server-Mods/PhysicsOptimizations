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
        public void Every_contact_push_apart_would_act_on_keeps_the_ship_awake(float pushApartDepth)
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
        public void Hard_contact_is_remembered_across_a_whole_sleep_check() =>
            Assert.True(SleepContactRules.HardContactFrames >= 60, "the sleep check runs every 60 frames");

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
            Assert.Equal("5 awake bodies in 2 physics clusters, 3 of them grids", lines[0]);
            Assert.Contains(lines, l => l.Trim() == "2  small ship grids");
            Assert.Contains(lines, l => l.Trim() == "1  characters");
            int byReason = lines.FindIndex(l => l.StartsWith("Awake grids by"));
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
        public void An_empty_world_says_so_in_one_line() =>
            Assert.Equal(new[] { "0 awake bodies in 0 physics clusters, 0 of them grids" }, new AwakeTally().Lines(20).ToArray());
    }
}
