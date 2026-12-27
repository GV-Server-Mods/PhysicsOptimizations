using System;
using System.IO;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>
    /// Two ships stuck in each other (reported 2026-12-27): the plugin counted about 7,000 clangs/s on both for 70 minutes
    /// and never pushed or anchored either.
    /// </summary>
    public class PairPushTests
    {
        private const int Threshold = 25;
        private const int MaxAttempts = 3;

        [Fact]
        public void Both_ships_of_a_contact_see_the_other_one()
        {
            var lower = new object();
            var upper = new object();

            // Havok lists the bodies in the same order when it reports the contact to each ship.
            Assert.Same(upper, PushApartRules.OtherBody(lower, bodyA: lower, bodyB: upper));
            Assert.Same(lower, PushApartRules.OtherBody(upper, bodyA: lower, bodyB: upper));
        }

        /// <summary>Runs one ship in unbroken contact and returns the frame it was anchored on, or -1.</summary>
        private static int RunStuckShip(int frames, bool anchorOnGiveUp, bool piloted, int maxAttempts, int airFramesAfterPush, out int pushes)
        {
            int count = 0, attempts = 0;
            ulong lastContact = 0, lastStep = 0;
            bool tracked = false;
            int airUntil = 0;
            pushes = 0;
            for (int f = 1; f <= frames; f++)
            {
                if (f < airUntil) continue;
                count = PushApartRules.NextContactCount(tracked, lastContact, count, (ulong)f);
                tracked = true;
                lastContact = (ulong)f;
                if (count < Threshold) continue;

                PairPushStep step = PushApartRules.NextPairStep((ulong)f, lastStep, ref attempts, Threshold, maxAttempts, anchorOnGiveUp, piloted);
                count = 0;
                if (step == PairPushStep.Wait) continue;
                lastStep = (ulong)f;
                if (step == PairPushStep.Anchor) return f;
                if (step == PairPushStep.Push)
                {
                    pushes++;
                    airUntil = f + airFramesAfterPush;
                }
            }
            return -1;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(40)] // falls back after a 2 m push
        public void Ships_that_stay_stuck_are_pushed_three_times_then_anchored(int airFrames)
        {
            int anchoredAt = RunStuckShip(3600, anchorOnGiveUp: true, piloted: false, MaxAttempts, airFrames, out int pushes);

            Assert.Equal(MaxAttempts, pushes);
            Assert.InRange(anchoredAt, 4 * Threshold, 600); // within ten seconds, not hours
        }

        [Fact]
        public void A_ship_somebody_is_flying_is_never_anchored()
        {
            Assert.Equal(-1, RunStuckShip(36000, true, piloted: true, MaxAttempts, 0, out int pushes));
            Assert.Equal(MaxAttempts, pushes);
        }

        [Fact]
        public void With_anchoring_off_the_pushes_stop_at_the_limit()
        {
            Assert.Equal(-1, RunStuckShip(36000, anchorOnGiveUp: false, piloted: false, MaxAttempts, 0, out int pushes));
            Assert.Equal(MaxAttempts, pushes);
        }

        [Fact]
        public void Limit_zero_never_gives_up()
        {
            Assert.Equal(-1, RunStuckShip(3600, true, false, maxAttempts: 0, 0, out int pushes));
            Assert.True(pushes > 100);
        }

        [Fact]
        public void Attempts_start_over_after_ten_quiet_seconds()
        {
            int attempts = MaxAttempts;
            Assert.Equal(PairPushStep.Push, PushApartRules.NextPairStep(1600, 1000, ref attempts, Threshold, MaxAttempts, true, false));
            Assert.Equal(1, attempts);
        }

        [Fact]
        public void Many_contact_points_in_one_frame_count_once_and_a_gap_starts_over()
        {
            Assert.Equal(1, PushApartRules.NextContactCount(false, 0, 0, 100));
            Assert.Equal(7, PushApartRules.NextContactCount(true, 100, 7, 100));
            Assert.Equal(8, PushApartRules.NextContactCount(true, 100, 7, 101));
            Assert.Equal(1, PushApartRules.NextContactCount(true, 100, 7, 102));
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
            Assert.Equal("switched off", PushApartRules.DescribeVerdict(false, "pushed", 100, 100));
            Assert.Equal("pushed", PushApartRules.DescribeVerdict(true, "pushed", 100, 100 + PushApartRules.VerdictFrames));
            const string silent = "no steady contact with another ship or terrain seen";
            Assert.Equal(silent, PushApartRules.DescribeVerdict(true, null, 0, 100));
            Assert.Equal(silent, PushApartRules.DescribeVerdict(true, "pushed", 100, 101 + PushApartRules.VerdictFrames));
        }

        private static string GridDefenderSource()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "PhysicsOptimizations", "Modules"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(dir.FullName, "PhysicsOptimizations", "Modules", "GridDefender.cs"));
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
        public void The_hook_that_counts_clangs_also_feeds_push_apart()
        {
            Assert.Contains("RecordGridContactFrame(", Method(GridDefenderSource(), "public bool ShouldAllowDeformation("));
        }

        [Fact]
        public void The_contact_hook_asks_for_the_other_body()
        {
            Assert.Contains("PushApartRules.OtherBody", Method(GridDefenderSource(), "public static bool Prefix_RigidBody_ContactPointCallbackImpl("));
        }

        [Fact]
        public void A_failed_ship_push_can_anchor()
        {
            string source = GridDefenderSource();
            Assert.Contains("PushOrAnchorPair(", Method(source, "private void TryPushApart("));
            Assert.Equal(2, Method(source, "private void PushOrAnchorPair(").Split(new[] { "ConvertToStatic = true" }, StringSplitOptions.None).Length - 1);
        }
    }
}
