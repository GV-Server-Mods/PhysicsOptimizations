using System.Linq;
using System.Threading.Tasks;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Where damage is off the game reports contacts but no clangs (GVK-Settings#949).</summary>
    public partial class PairPushTests
    {
        private static Sim DamageOff()
        {
            var sim = new Sim();
            sim.World.Damage = false;
            sim.Tick();
            return sim;
        }

        [Fact]
        public void With_damage_off_a_stuck_pair_is_listed_pushed_and_anchored()
        {
            Sim sim = DamageOff();
            sim.Touch(600, depth: 0.6f, speed: 0.8f);
            Assert.Equal(new[] { PairAction.Push, PairAction.Push, PairAction.Push, PairAction.Anchor }, sim.All.Take(4).Select(d => d.Action));
            Assert.True(sim.World.Listed > 0);
            Assert.True(sim.Tracker.IsStuckInShip(ShipA, sim.Now));
        }

        [Theory]
        [InlineData(0.00f, 0.0f)]  // parked touching, a ship on a carrier deck
        [InlineData(0.05f, 0.3f)]  // the same, heavy and rocking, or pushed along by thrusters
        [InlineData(0.09f, 5.0f)]  // scraping along a hull
        [InlineData(0.60f, 0.0f)]  // in each other but at rest: nothing clangs
        [InlineData(0.60f, 0.05f)]
        public void Ships_that_only_touch_or_lie_still_are_never_acted_on(float depth, float speed)
        {
            Sim sim = DamageOff();
            sim.Touch(36000, depth, speed);
            Assert.Empty(sim.All);
            Assert.Equal(0, sim.World.Listed);
        }

        [Fact]
        public void Landing_docking_and_bumping_are_too_short()
        {
            Sim sim = DamageOff();
            for (int i = 0; i < 200; i++)
            {
                sim.Touch(10, depth: 0.4f, speed: 6f);    // the hit
                sim.Touch(60, depth: 0.02f, speed: 0.2f); // settling
            }
            Assert.Empty(sim.All);
        }

        [Fact]
        public void One_long_hard_crash_fills_one_check_only()
        {
            Sim sim = DamageOff();
            for (int i = 0; i < 20; i++)
            {
                sim.Touch(20, depth: 0.5f, speed: 20f);
                sim.Touch(60, depth: 0f, speed: 0f);
            }
            Assert.Empty(sim.All);
        }

        [Theory]
        [InlineData(25)]  // the default
        [InlineData(180)] // the live server's value
        public void One_hard_landing_across_two_checks_is_not_stuck(int contactFrames)
        {
            Sim sim = DamageOff();
            sim.Settings.ContactFrames = contactFrames;
            for (int start = 0; start < 100; start++)
            {
                sim.Touch(50, depth: 0.4f, speed: 6f); // most of a second, at any point of the check
                sim.Touch(2000 + start, depth: 0.02f, speed: 0.1f);
            }
            Assert.Empty(sim.All);
        }

        [Fact]
        public void A_ship_at_rest_that_trembles_now_and_then_is_not_moving()
        {
            Sim sim = DamageOff();
            for (int i = 0; i < 1000; i++)
            {
                sim.Touch(9, depth: 0.12f, speed: 0f);
                sim.Touch(1, depth: 0.12f, speed: 0.15f);
            }
            Assert.Empty(sim.All);
        }

        [Theory]
        [InlineData(10, 7)]
        [InlineData(25, 4)]
        [InlineData(60, 2)]
        [InlineData(180, 2)]
        public void Short_checks_need_more_of_them_in_a_row(int contactFrames, int checks)
        {
            Assert.Equal(checks, PushApartRules.ContactChecks(contactFrames));
        }

        [Theory]
        [InlineData(1175, 1000, 175, false)] // the check itself made the record, 175 frames ago
        [InlineData(1175, 1001, 175, true)]
        [InlineData(1175, 1175, 175, true)]
        public void Contacts_add_to_the_total_unless_the_damage_hook_counted(ulong now, ulong lastClang, ulong window, bool counted)
        {
            Assert.Equal(counted, PushApartRules.HookCounted(now, lastClang, window));
        }

        /// <summary>Two ships that flew back into each other after each push were never anchored (seen in the engine, 2026-12-27).</summary>
        [Fact]
        public void A_stuck_pair_that_bounces_between_pushes_is_still_anchored()
        {
            Sim sim = DamageOff();
            sim.Settings.ContactFrames = 180;
            sim.Settings.MaxAttempts = 10;
            sim.Touch(800, depth: 0.6f, speed: 8f);
            Assert.Equal(2, sim.Count(PairAction.Push));
            for (int i = 0; i < 1200 && sim.Count(PairAction.Anchor) == 0; i++)
            {
                sim.Touch(4 + i % 2, depth: 0.6f, speed: 8f); // 45% of the frames
                sim.Touch(6 - i % 2, depth: 0f, speed: 8f);
            }
            Assert.Equal(10, sim.Count(PairAction.Push));
            Assert.Equal(1, sim.Count(PairAction.Anchor));
        }

        [Fact]
        public void Ships_that_only_bounce_are_never_acted_on_in_the_first_place()
        {
            Sim sim = DamageOff();
            for (int i = 0; i < 3000; i++)
            {
                sim.Touch(4, depth: 0.6f, speed: 8f);
                sim.Touch(6, depth: 0f, speed: 8f);
            }
            Assert.Empty(sim.All);
        }

        [Fact]
        public void A_world_loaded_again_starts_over()
        {
            Sim sim = DamageOff();
            sim.Touch(3000, depth: 0f, speed: 0f);
            sim.Now = 0; // the frame counter starts at zero with the new world
            sim.Touch(1, depth: 0.6f, speed: 6f);
            Assert.Equal(0, sim.World.Listed);
            sim.Touch(200, depth: 0.6f, speed: 6f);
            Assert.NotEmpty(sim.All);
        }

        [Fact]
        public void Tires_sinking_into_a_deck_do_not_count()
        {
            Sim sim = DamageOff();
            sim.Touch(3600, depth: 0.2f, speed: 1f, singleBlock: true);
            Assert.Empty(sim.All);
            sim.Touch(200, depth: 0.3f, speed: 1f, singleBlock: true);
            Assert.NotEmpty(sim.All);
        }

        [Fact]
        public void A_tool_arm_pressing_into_a_ship_does_not_count()
        {
            Sim sim = DamageOff();
            sim.World.Builds[11] = ShipA;
            sim.World.ToolArms.Add(11);
            sim.Touch(3600, depth: 0.5f, speed: 1f, a: 11);
            Assert.Empty(sim.All);
        }

        [Fact]
        public void Where_damage_is_on_only_the_clangs_decide()
        {
            var sim = new Sim();
            sim.Touch(3600, depth: 0.6f, speed: 0.8f);
            Assert.Empty(sim.All);
            Assert.Equal(0, sim.World.Listed);

            // Both reported at once: one decision per check, at the rate of the clangs alone
            var both = new Sim();
            var clangsOnly = new Sim();
            for (int i = 0; i < 300; i++)
            {
                for (int c = 0; c < 10; c++) both.Tracker.RecordPressed(ShipA, ShipB, both.Now + 1, true);
                both.Run(1, 100);
                clangsOnly.Run(1, 100);
            }
            Assert.NotEmpty(both.All);
            Assert.Equal(clangsOnly.All, both.All);
            Assert.Equal(0, both.World.Listed);
        }

        [Fact]
        public void Touching_parts_in_a_safe_zone_count_though_their_ships_stand_outside()
        {
            var sim = new Sim();
            sim.World.Builds[11] = ShipA;
            sim.World.Builds[21] = ShipB;
            sim.World.NoDamage.Add(new ShipPair(11, 21));
            sim.Touch(600, depth: 0.6f, speed: 0.8f, a: 11, b: 21);
            Assert.NotEmpty(sim.All);
            Assert.All(sim.All, d => Assert.Equal(new ShipPair(ShipA, ShipB), d.Pair));
        }

        [Fact]
        public void The_clang_limit_at_zero_switches_off_only_the_clang_count()
        {
            var clangs = new Sim();
            clangs.Settings.ClangsPerSecond = 0;
            clangs.Run(3600, 100);
            Assert.Empty(clangs.All);

            Sim contacts = DamageOff();
            contacts.Settings.ClangsPerSecond = 0;
            contacts.Touch(600, depth: 0.6f, speed: 0.8f);
            Assert.NotEmpty(contacts.All);
        }

        [Fact]
        public void Docked_ships_with_damage_off_are_left_alone()
        {
            Sim sim = DamageOff();
            sim.World.Hold = PairHold.Docked;
            sim.Touch(3600, depth: 0.6f, speed: 0.8f);
            Assert.NotEmpty(sim.All);
            Assert.All(sim.All, d => Assert.Equal(PairAction.Hold, d.Action));
        }

        [Fact]
        public void A_long_window_leaves_no_gap_for_the_terrain_rule()
        {
            Sim sim = DamageOff();
            sim.Settings.ContactFrames = 180; // the live server's value
            sim.Touch(400, depth: 0.6f, speed: 0.8f);
            for (int i = 0; i < 600; i++)
            {
                sim.Touch(1, depth: 0.6f, speed: 0.8f);
                Assert.True(sim.Tracker.IsStuckInShip(ShipA, sim.Now));
            }
        }

        [Fact]
        public void Many_physics_threads_count_a_pressed_frame_once()
        {
            Sim sim = DamageOff();
            for (int i = 0; i < 26; i++)
            {
                sim.Now++;
                // 9 of 25 frames, however many contacts each has
                if (i < 9) Parallel.For(0, 240, _ => sim.Tracker.RecordPressed(ShipA, ShipB, sim.Now, true));
                sim.Tick();
            }
            Assert.Equal(0, sim.World.Listed);
        }

        /// <summary>The hook runs on physics threads: it may count, and nothing else.</summary>
        [Fact]
        public void The_contact_hook_only_counts_and_leaves_docked_ships_out()
        {
            string source = Source("Modules", "GridDefender.cs");
            Assert.Contains("CountPressedContact(", Method(source, "public static bool Prefix_RigidBody_ContactPointCallbackImpl("));
            string count = Method(source, "private void CountPressedContact(");
            Assert.Contains("NormalAndDistance.W", count);
            Assert.Contains("AreHeldTogether", count);
            foreach (string onlyOnTheGameThread in new[] { "RecordIncident", "Log.", "_pushQueue", "IsActionAllowed", "new " })
            {
                Assert.DoesNotContain(onlyOnTheGameThread, count);
            }
            string damage = Source("Modules", "StuckShipWorld.cs");
            Assert.Contains("BlocksDestructionEnabled", damage);
            Assert.Contains("MySafeZoneAction.Damage", damage);
        }
    }
}
