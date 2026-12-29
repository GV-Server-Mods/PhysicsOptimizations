using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>
    /// Two ships stuck in each other (reported 2026-12-27): the plugin counted about 7,000 clangs/s on both for 70 minutes
    /// and never pushed or anchored either.
    /// </summary>
    public partial class PairPushTests
    {
        private const long ShipA = 10, ShipB = 20, ShipC = 30;
        private static readonly PairSettings Defaults = new PairSettings { ContactFrames = 25, ClangsPerSecond = 500, MaxAttempts = 3, AnchorOnGiveUp = true };

        private sealed class FakeWorld : IShipPairWorld
        {
            public readonly Dictionary<long, long> Builds = new Dictionary<long, long>();
            public readonly HashSet<long> Stations = new HashSet<long>();
            public readonly HashSet<long> ToolArms = new HashSet<long>();
            public PairHold Hold;
            public bool Damage = true;
            public int Listed;

            public long BuildOf(long gridId) => Builds.TryGetValue(gridId, out long build) ? build : gridId;
            public bool IsStation(long buildId) => Stations.Contains(buildId);
            public PairHold HoldFor(ShipPair pair) => Hold;
            public readonly HashSet<ShipPair> NoDamage = new HashSet<ShipPair>();
            public bool DamageReaches(ShipPair grids) => Damage && !NoDamage.Contains(grids);
            public bool IsToolArm(long gridId) => ToolArms.Contains(gridId);
            public void NoteContactClangs(ShipPair pair, int count, int rate) => Listed++;
        }

        private sealed class Sim
        {
            public readonly ShipPairTracker Tracker = new ShipPairTracker();
            public readonly FakeWorld World = new FakeWorld();
            public readonly List<PairDecision> All = new List<PairDecision>();
            public PairSettings Settings = Defaults;
            public ulong Now = 1000;
            private readonly List<PairDecision> _buffer = new List<PairDecision>();

            public int Count(PairAction action) => All.Count(d => d.Action == action);

            /// <summary>Runs frames; every frame both ships of the pair get this many clangs from each other.</summary>
            public void Run(int frames, int clangsPerFrame, long a = ShipA, long b = ShipB)
            {
                for (int i = 0; i < frames; i++)
                {
                    Now++;
                    for (int c = 0; c < clangsPerFrame; c++)
                    {
                        Tracker.RecordClang(a, b, Now);
                        Tracker.RecordClang(b, a, Now);
                    }
                    Tick();
                }
            }

            /// <summary>
            /// Runs frames in which the game reports contacts, 10 per ship at most: the hook's own rules decide which
            /// ones count. Depth in metres into the other ship, speed along the contact in m/s.
            /// </summary>
            public void Touch(int frames, float depth, float speed, bool singleBlock = false, long a = ShipA, long b = ShipB)
            {
                for (int i = 0; i < frames; i++)
                {
                    Now++;
                    for (int c = 0; c < 10 && PushApartRules.IsPressedIn(-depth, singleBlock); c++)
                    {
                        Tracker.RecordPressed(a, b, Now, PushApartRules.IsClangingSpeed(speed));
                        Tracker.RecordPressed(b, a, Now, PushApartRules.IsClangingSpeed(speed));
                    }
                    Tick();
                }
            }

            public void Tick()
            {
                Tracker.Update(Now, Settings, World, _buffer);
                All.AddRange(_buffer);
            }
        }

        [Fact]
        public void Both_ships_of_a_contact_see_the_other_one()
        {
            var lower = new object();
            var upper = new object();

            // Havok lists the bodies in the same order when it reports the contact to each ship.
            Assert.Same(upper, PushApartRules.OtherBody(lower, bodyA: lower, bodyB: upper));
            Assert.Same(lower, PushApartRules.OtherBody(upper, bodyA: lower, bodyB: upper));
        }

        [Fact]
        public void Ships_that_stay_stuck_are_pushed_three_times_then_anchored_within_ten_seconds()
        {
            var sim = new Sim();
            sim.Run(600, 100);

            Assert.Equal(new[] { PairAction.Push, PairAction.Push, PairAction.Push, PairAction.Anchor }, sim.All.Take(4).Select(d => d.Action));
            Assert.Equal(new[] { 1, 2, 3 }, sim.All.Take(3).Select(d => d.Attempt));
            Assert.All(sim.All, d => Assert.Equal(new ShipPair(ShipA, ShipB), d.Pair));
        }

        [Fact]
        public void A_push_that_frees_them_is_the_last_one()
        {
            var sim = new Sim();
            while (sim.All.Count == 0) sim.Run(1, 100);
            sim.Run(3600, 0);
            Assert.Single(sim.All);
        }

        [Theory]
        [InlineData(5)]  // 300 clangs/s: a dock or a parked ship rubbing
        [InlineData(8)]  // 480 clangs/s
        public void Ships_under_the_clang_limit_are_never_touched(int clangsPerFrame)
        {
            var sim = new Sim();
            sim.Run(3600, clangsPerFrame);
            Assert.Empty(sim.All);
            Assert.False(sim.Tracker.IsStuckInShip(ShipA, sim.Now));
        }

        [Fact]
        public void Clangs_with_something_else_do_not_count_against_the_ship_it_rests_on()
        {
            // The tracker only hears about ship-to-ship clangs. Ship A rattles hard against C and merely rests on B.
            var sim = new Sim();
            for (int i = 0; i < 600; i++)
            {
                sim.Tracker.RecordClang(ShipA, ShipB, sim.Now + 1);
                sim.Run(1, 100, ShipA, ShipC);
            }
            Assert.NotEmpty(sim.All);
            Assert.All(sim.All, d => Assert.Equal(new ShipPair(ShipA, ShipC), d.Pair));
            Assert.False(sim.Tracker.IsStuckInShip(ShipB, sim.Now));
        }

        [Fact]
        public void One_hard_crash_is_not_being_stuck()
        {
            var sim = new Sim();
            sim.Run(100, 0);
            for (int i = 0; i < 20; i++)
            {
                sim.Run(20, 400);
                sim.Run(60, 0);
            }
            Assert.Empty(sim.All);
        }

        [Theory]
        [InlineData(PairHold.Joined)]
        [InlineData(PairHold.Station)]
        [InlineData(PairHold.Docked)]
        public void Docked_ships_are_left_alone_and_the_log_says_why(PairHold hold)
        {
            var sim = new Sim();
            sim.World.Hold = hold;
            sim.Run(36000, 100);

            Assert.All(sim.All, d => Assert.Equal(PairAction.Hold, d.Action));
            Assert.Single(sim.All, d => d.IsNew);
            Assert.NotEqual("", PushApartRules.DescribeHold(hold));
        }

        [Fact]
        public void Undocking_gives_a_stuck_pair_its_pushes()
        {
            var sim = new Sim();
            sim.World.Hold = PairHold.Docked;
            sim.Run(300, 100);
            sim.World.Hold = PairHold.None;
            sim.Run(300, 100);
            Assert.Equal(3, sim.Count(PairAction.Push));
            Assert.Equal(PairAction.Anchor, sim.All.Last().Action);
        }

        /// <summary>Owner, 2026-12-27: a player in a seat must not stop the push or the anchor.</summary>
        [Fact]
        public void Players_aboard_do_not_stop_a_push_or_an_anchor()
        {
            Assert.Equal(new[] { "None", "Joined", "Station", "Docked", "GearLocked" }, Enum.GetNames(typeof(PairHold)));
            foreach (string file in new[] { "StuckShipWorld.cs", "ShipPairTracker.cs" })
            {
                string source = Source("Modules", file);
                Assert.DoesNotContain("Crew", source);
                Assert.DoesNotContain("Aboard", source);
            }
        }

        [Fact]
        public void Only_the_ship_with_locked_landing_gear_stays_put()
        {
            string source = Source("Modules", "GridDefender.cs");
            Assert.Contains("HasLockedLandingGear(grid)", source.Substring(source.IndexOf("private bool MustStay(", StringComparison.Ordinal), 200));
            Assert.Contains("stayA ? 0.0 : LengthOf(a, stayB), stayB ? 0.0 : LengthOf(b, stayA)", Method(source, "private string PushShipsApart("));
            Assert.DoesNotContain("LandingGear", Method(Source("Modules", "StuckShipWorld.cs"), "public PairHold HoldFor("));
        }

        /// <summary>
        /// Owner, 2026-12-27: ownership never keeps a stuck pair clanging. No file on the way to a push or an anchor may
        /// read an owner or faction, so two players, one player and nobody, two factions, NPCs and a tie all end alike.
        /// </summary>
        [Theory]
        [InlineData("Modules", "GridDefender.cs")]
        [InlineData("Modules", "PairExitRules.cs")]
        [InlineData("Modules", "PushApartRules.cs")]
        [InlineData("Modules", "ShipPairTracker.cs")]
        [InlineData("Modules", "StuckShipWorld.cs")]
        [InlineData("Modules", "StationExitRules.cs")]
        [InlineData("Modules", "StationProbe.cs")]
        [InlineData("Utils", "GridUtils.cs")]
        public void No_owner_or_faction_is_read_on_the_way_to_a_push_or_an_anchor(string folder, string file)
        {
            string source = Source(folder, file);
            foreach (string lookup in new[] { "BigOwners", "SmallOwners", "OwnerId", "IdentityIsNpc", "GetRelationTo", "TryGetPlayerFaction", "AnchorOwner" })
            {
                Assert.DoesNotContain(lookup, source);
            }
        }

        [Fact]
        public void Wheels_count_as_part_of_their_ship()
        {
            string build = Method(Source("Modules", "StuckShipWorld.cs"), "public long BuildOf(");
            Assert.DoesNotContain("IsWheelSubgrid", build);
            Assert.Contains("GetMainDynamicGrid(grid)", build);
        }

        [Fact]
        public void The_free_space_check_has_a_limit_and_then_finds_no_room()
        {
            string source = Source("Modules", "StuckShipWorld.cs");
            Assert.Contains("_cellTests = 0;", Method(source, "private int FreeStops("));
            Assert.Contains("if (++_cellTests > MaxCellTests) return 0;", Method(source, "private int StopsBeforeGrid("));
        }

        [Fact]
        public void With_anchoring_off_the_pushes_stop_at_the_limit()
        {
            var sim = new Sim { Settings = new PairSettings { ContactFrames = 25, ClangsPerSecond = 500, MaxAttempts = 3 } };
            sim.Run(36000, 100);
            Assert.Equal(3, sim.Count(PairAction.Push));
            Assert.Equal(0, sim.Count(PairAction.Anchor));
            Assert.Single(sim.All, d => d.Action == PairAction.GiveUp && d.IsNew);
        }

        [Fact]
        public void Limit_zero_never_gives_up()
        {
            var sim = new Sim { Settings = new PairSettings { ContactFrames = 25, ClangsPerSecond = 500, AnchorOnGiveUp = true } };
            sim.Run(3600, 100);
            Assert.True(sim.Count(PairAction.Push) > 50);
            Assert.Equal(sim.All.Count, sim.Count(PairAction.Push));
        }

        [Fact]
        public void Attempts_start_over_after_ten_quiet_seconds()
        {
            var sim = new Sim();
            while (sim.Count(PairAction.Push) < 3) sim.Run(1, 100);
            sim.Run(700, 0);
            while (sim.All.Count < 4) sim.Run(1, 100);
            Assert.Equal(PairAction.Push, sim.All.Last().Action);
            Assert.Equal(1, sim.All.Last().Attempt);
        }

        [Fact]
        public void Parts_of_one_ship_count_together_and_never_against_each_other()
        {
            var sim = new Sim();
            sim.World.Builds[11] = ShipA; // a subgrid of ship A
            sim.Run(600, 100, ShipA, 11);
            Assert.Empty(sim.All);

            // 300/s on each of two parts is 600/s on the ship
            for (int i = 0; i < 100; i++)
            {
                for (int c = 0; c < 5; c++) sim.Tracker.RecordClang(11, ShipB, sim.Now + 1);
                for (int c = 0; c < 5; c++) sim.Tracker.RecordClang(ShipA, ShipB, sim.Now + 1);
                sim.Run(1, 0);
            }
            Assert.NotEmpty(sim.All);
            Assert.Equal(new ShipPair(ShipA, ShipB), sim.All[0].Pair);
        }

        [Fact]
        public void Grids_that_do_not_count_are_ignored()
        {
            var sim = new Sim();
            sim.World.Builds[ShipB] = 0; // gone
            sim.Run(600, 100);
            Assert.Empty(sim.All);
        }

        [Fact]
        public void Counts_from_before_a_pause_are_dropped()
        {
            var sim = new Sim();
            sim.Run(30, 0);
            for (int i = 0; i < 2000; i++) sim.Tracker.RecordClang(ShipA, ShipB, sim.Now + 1 + (ulong)(i % 20));
            sim.Now += 5000; // push-apart switched off and on again
            sim.Tick();
            Assert.False(sim.Tracker.IsStuckInShip(ShipA, sim.Now));
            sim.Run(200, 0);
            Assert.Empty(sim.All);
        }

        [Fact]
        public void Terrain_leaves_a_ship_to_the_ship_rule_only_while_it_is_stuck()
        {
            var sim = new Sim();
            sim.Run(100, 100);
            Assert.True(sim.Tracker.IsStuckInShip(ShipA, sim.Now));
            Assert.True(sim.Tracker.IsStuckInShip(ShipB, sim.Now));
            sim.Run(200, 0);
            Assert.False(sim.Tracker.IsStuckInShip(ShipA, sim.Now));
        }

        [Fact]
        public void Many_physics_threads_lose_no_clang_and_count_a_frame_once()
        {
            var sim = new Sim();
            sim.Settings.MaxAttempts = 0;
            sim.Run(30, 0);
            int perFrame = 0;
            for (int i = 0; i < 50; i++)
            {
                sim.Now++;
                Parallel.For(0, 240, _ => sim.Tracker.RecordClang(ShipA, ShipB, sim.Now));
                perFrame += 240;
                sim.Tick();
            }
            Assert.NotEmpty(sim.All);
            Assert.Equal(240 * 60, sim.All.Last().ClangRate);
        }

        private static readonly (double X, double Y, double Z)[] Upright = { (1, 0, 0), (0, 1, 0), (0, 0, 1) };

        /// <summary>Two level boxes of one size; the first one's centre is at the offset from the second's.</summary>
        private static List<PairExit> Exits(double length, double height, double width, double dx, double dy, double dz, double lift, bool gravity = true)
        {
            var exits = new List<PairExit>();
            PairExitRules.Find(Upright.Concat(Upright).ToList(), gravity ? (0.0, 1.0, 0.0) : (0.0, 0.0, 0.0), w =>
            {
                double half = (Math.Abs(w.X) * length + Math.Abs(w.Y) * height + Math.Abs(w.Z) * width) / 2;
                double at = w.X * dx + w.Y * dy + w.Z * dz;
                return new PairSpan(at - half, at + half, -half, half);
            }, lift, exits);
            return exits;
        }

        private static PairMove Choose(IReadOnlyList<PairExit> exits, double first, double second) =>
            PairExitRules.Choose(exits, first, second, (_, way, meters) => meters);

        [Fact]
        public void Long_rovers_nose_to_tail_go_sideways_not_forward()
        {
            // '[AKI] Babylon 2', 135 x 35 x 60 m, seen in game 2026-12-27: pushed 52 m lengthwise and still stuck
            PairExit best = Exits(135, 35, 60, dx: 0.5, dy: 0, dz: 0, lift: 4)[0];
            Assert.Equal(60, best.Clearance, 6);
            Assert.Equal(1.0, Math.Abs(best.Z), 6);
            Assert.True(best.MovesFirst && best.MovesSecond);
            PairMove move = Choose(new[] { best }, 4, 4);
            Assert.Equal((4.0, 4.0), (move.First, move.Second));
        }

        [Fact]
        public void Each_push_goes_on_the_way_the_last_one_went()
        {
            double z = 0;
            for (int push = 1; push <= 10; push++)
            {
                double meters = PushApartRules.PairPushMeters(0.5, 4, push);
                PairExit best = Exits(135, 35, 60, 0, 0, z, meters)[0];
                Assert.Equal(z > 0 ? 1.0 : Math.Abs(best.Z), best.Z > 0 ? best.Z : -best.Z, 6);
                double before = Math.Abs(z);
                z += 2 * meters * best.Z;
                Assert.Equal(before + 2 * meters, Math.Abs(z), 6);
            }
            Assert.Equal(52, Math.Abs(z), 6);
        }

        [Fact]
        public void Up_counts_only_when_one_push_clears_it_and_moves_the_upper_ship_alone()
        {
            PairExit lift = Exits(40, 10, 20, 0, dy: 9, 0, lift: 1.5)[0];
            Assert.True(lift.IsLift && lift.MovesFirst && lift.Y > 0);
            PairMove move = Choose(new[] { lift }, 1.5, 1.5);
            Assert.Equal((1.1, 0.0), (Math.Round(move.First, 6), move.Second));

            PairExit secondIsUpper = Exits(40, 10, 20, 0, dy: -9, 0, lift: 1.5)[0];
            Assert.True(secondIsUpper.IsLift && secondIsUpper.MovesSecond && !secondIsUpper.MovesFirst);
            Assert.Equal(-1.0, secondIsUpper.Y, 6); // the second goes the opposite way: up

            Assert.DoesNotContain(Exits(40, 10, 20, 0, 9, 0, lift: 1.0), e => e.IsLift);
            Assert.DoesNotContain(Exits(40, 10, 20, 0, 9, 0, lift: 1.0), e => Math.Abs(e.Y) > 0.35);
        }

        [Fact]
        public void In_space_any_side_will_do_and_both_ships_move()
        {
            PairExit best = Exits(40, 10, 20, 1, 0, 0, lift: 0.5, gravity: false)[0];
            Assert.Equal(1.0, Math.Abs(best.Y), 6);
            Assert.True(best.MovesFirst && best.MovesSecond);
        }

        [Fact]
        public void Blocked_ways_leave_a_few_others_to_try_shortest_first()
        {
            List<PairExit> exits = Exits(40, 10, 20, 3, 0, 2, lift: 0.5);
            Assert.Equal(PairExitRules.MaxExits, exits.Count);
            Assert.Equal(new[] { 18.0, 22.0, 37.0 }, exits.Select(e => Math.Round(e.Clearance, 6)));
        }

        [Theory]
        [InlineData(10, 1)] // standing on a slope: along it
        [InlineData(45, 2)] // tipped over: level
        public void Ships_on_a_slope_go_along_it(double degrees, int kind)
        {
            double c = Math.Cos(degrees * Math.PI / 180), s = Math.Sin(degrees * Math.PI / 180);
            var exits = new List<PairExit>();
            PairExitRules.Find(new[] { (c, s, 0.0) }, (0.0, 1.0, 0.0), w => new PairSpan(-5, 5, -5, 5), 0.5, exits);
            Assert.Equal(kind == 1 ? s : 0.0, Math.Abs(exits[0].Y), 6);
            Assert.Equal(1.0, exits[0].X * exits[0].X + exits[0].Y * exits[0].Y, 6);
        }

        [Fact]
        public void A_push_is_counted_and_listed_once()
        {
            string source = Source("Modules", "GridDefender.cs");
            string queue = Method(source, "private void EnqueuePush(");
            Assert.DoesNotContain("IncrementGridsSeparated", queue);
            Assert.DoesNotContain("RecordIncident", queue);
            Assert.DoesNotContain("GPS:GPS:", Source("Services", "DefenseStatistics.cs"));
        }

        [Fact]
        public void A_push_may_slide_over_the_ground_but_not_dig_in()
        {
            Assert.True(PushApartRules.MayMoveInRock(samples: 128, entering: 5, leaving: 5));
            Assert.True(PushApartRules.MayMoveInRock(128, 2, 0));
            Assert.False(PushApartRules.MayMoveInRock(128, 3, 0));
            Assert.False(PushApartRules.MayMoveInRock(20, 1, 0));
        }

        [Fact]
        public void Pushes_get_longer_up_to_the_cap()
        {
            Assert.Equal(0.5, PushApartRules.PairPushMeters(0.5, 2.0, 1));
            Assert.Equal(1.5, PushApartRules.PairPushMeters(0.5, 2.0, 3));
            Assert.Equal(2.0, PushApartRules.PairPushMeters(0.5, 2.0, 9));
            Assert.Equal(4.5, PushApartRules.PairPushMeters(0.5, 0.0, 9));
        }

        [Fact]
        public void The_heartbeat_always_says_what_push_apart_did()
        {
            Assert.Equal("switched off", PushApartRules.DescribeVerdict(false, "pushed", 100, 100, ClangCause.Ship));
            Assert.Equal("pushed", PushApartRules.DescribeVerdict(true, "pushed", 100, 100 + PushApartRules.VerdictFrames, ClangCause.Ship));
            string station = PushApartRules.DescribeVerdict(true, null, 0, 100, ClangCause.Station);
            Assert.Contains("a station", station);
            Assert.Equal(station, PushApartRules.DescribeVerdict(true, "pushed", 100, 101 + PushApartRules.VerdictFrames, ClangCause.Station));
        }

        private static string Source(string folder, string file)
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "PhysicsOptimizations", "Modules"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(dir.FullName, "PhysicsOptimizations", folder, file));
        }

        private static string Method(string source, string signature)
        {
            int start = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0, signature);
            int end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
            return source.Substring(start, end - start);
        }

        /// <summary>The game hooks cannot run here, so these read the source: each rule above must stay wired in.</summary>
        [Fact]
        public void The_hooks_only_count_and_the_game_thread_decides()
        {
            string source = Source("Modules", "GridDefender.cs");
            Assert.Contains("_shipPairs.RecordClang(", Method(source, "private bool BlockShipClang("));
            Assert.Contains("BlockShipClang(", Method(source, "public bool ShouldAllowDeformation("));
            Assert.Contains("PushApartRules.OtherBody", Method(source, "public static bool Prefix_RigidBody_ContactPointCallbackImpl("));
            Assert.DoesNotContain("TryPushApart(", Method(source, "public void RecordGridContactFrame("));

            string sweep = Method(source, "public void SweepCaches(");
            Assert.True(sweep.IndexOf("UpdateStuckShips(", StringComparison.Ordinal) < sweep.IndexOf("ProcessPushQueue(", StringComparison.Ordinal));
            Assert.Equal(2, Method(source, "private void ApplyPairDecision(").Split(new[] { "ConvertToStatic = true" }, StringSplitOptions.None).Length - 1);
        }

        [Fact]
        public void Every_ship_push_checks_for_free_space_and_every_hold_reason_is_asked_for()
        {
            string push = Method(Source("Modules", "GridDefender.cs"), "private string PushShipsApart(");
            Assert.Contains("_stuckShipWorld.FreeMeters(first ? a : b, first ? b : a,", push);
            Assert.Contains("move.First, stayA", push);
            Assert.Contains("move.Second, stayB", push);
            string holds = Method(Source("Modules", "StuckShipWorld.cs"), "public PairHold HoldFor(");
            foreach (string check in new[] { "AreHeldTogether", "HasStaticMember", "IsHeldByAnotherShip" })
            {
                Assert.Contains(check, holds);
            }
            // Landing gear and trading connectors link physically only
            Assert.Contains("Physical?.HasSameGroup", Method(Source("Utils", "GridUtils.cs"), "public static bool AreHeldTogether("));
        }
    }
}
