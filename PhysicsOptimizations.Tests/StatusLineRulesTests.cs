using System;
using PhysicsOptimizer.Services;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>
    /// The status line at the top of the Torch screen. It may only say what the plugin knows: how fast the server runs,
    /// whether a ship is clanging and whether the world is paused. It does not know why a server is slow.
    /// </summary>
    public class StatusLineRulesTests
    {
        private const string Clanger = "'Rover' (25/s at Surface)";

        private static StatusLine Line(float simSpeed, double contacts = 0, SimRunState state = SimRunState.Running, int clangRate = 0, string clanger = null) =>
            StatusLineRules.Evaluate(state, simSpeed, contacts, clangRate, clanger);

        private static void Says(string words, StatusLine line) =>
            Assert.True(line.Text.IndexOf(words, StringComparison.OrdinalIgnoreCase) >= 0, $"'{line.Text}' does not say '{words}'");

        private static void DoesNotSay(string words, StatusLine line) =>
            Assert.True(line.Text.IndexOf(words, StringComparison.OrdinalIgnoreCase) < 0, $"'{line.Text}' says '{words}'");

        [Theory]
        [InlineData(0.55f)]
        [InlineData(0.79f)]
        public void Low_sim_speed_says_the_cause_is_unknown_and_blames_no_solver(float simSpeed)
        {
            StatusLine line = Line(simSpeed, contacts: 40_000);

            Assert.Equal(AlertLevel.Critical, line.Level);
            Says("low sim speed", line);
            Says("cause unknown", line);
            DoesNotSay("solver", line);
        }

        [Theory]
        [InlineData(0.90f, 1_000)]
        [InlineData(0.90f, 60_000)]
        [InlineData(1.00f, 60_000)]
        public void Warnings_blame_no_solver(float simSpeed, double contacts)
        {
            StatusLine line = Line(simSpeed, contacts);

            Assert.Equal(AlertLevel.Warning, line.Level);
            DoesNotSay("solver", line);
        }

        [Fact]
        public void A_small_dip_with_few_contacts_does_not_claim_high_contacts()
        {
            StatusLine line = Line(0.90f, contacts: 1_000);

            Says("cause unknown", line);
            DoesNotSay("contact", line);
        }

        [Theory]
        [InlineData(3_000)]
        [InlineData(30_000)]
        [InlineData(50_000)]
        public void A_busy_server_at_full_speed_stays_green(double contacts)
        {
            Assert.Equal(AlertLevel.Ok, Line(1.00f, contacts).Level);
        }

        [Fact]
        public void Contacts_past_the_limit_turn_it_yellow()
        {
            StatusLine line = Line(1.00f, contacts: 50_001);

            Assert.Equal(AlertLevel.Warning, line.Level);
            Says("high contact load", line);
        }

        [Theory]
        [InlineData(0.55f, 0, null)]
        [InlineData(0.55f, 25, Clanger)]
        [InlineData(1.00f, 0, null)]
        public void A_paused_world_shows_paused_whatever_the_old_numbers_say(float simSpeed, int clangRate, string clanger)
        {
            StatusLine line = Line(simSpeed, state: SimRunState.Paused, clangRate: clangRate, clanger: clanger);

            Assert.Equal(AlertLevel.Paused, line.Level);
            Says("paused", line);
            DoesNotSay("lag", line);
            DoesNotSay("low sim speed", line);
        }

        [Fact]
        public void Just_after_a_pause_the_sim_speed_is_not_judged()
        {
            Assert.Equal(AlertLevel.Resuming, Line(0.02f, state: SimRunState.Resuming).Level);
        }

        [Fact]
        public void A_clanging_ship_is_still_named()
        {
            StatusLine line = Line(0.60f, clangRate: 25, clanger: Clanger);

            Assert.Equal(AlertLevel.Critical, line.Level);
            Says(Clanger, line);
            Assert.Equal(AlertLevel.Warning, Line(1.00f, clangRate: 8, clanger: Clanger).Level);
        }

        // The pause tracker is fed the game's gameplay frame once per plugin tick. That counter only moves when the
        // world is stepped, and an empty paused server does not step it while the plugin keeps ticking.

        private static int Run(SimPauseTracker tracker, int frame, int ticks)
        {
            for (int i = 0; i < ticks; i++) tracker.Observe(++frame);
            return frame;
        }

        private static void Freeze(SimPauseTracker tracker, int frame, int ticks)
        {
            for (int i = 0; i < ticks; i++) tracker.Observe(frame);
        }

        [Fact]
        public void A_world_that_stops_stepping_is_paused()
        {
            var tracker = new SimPauseTracker();
            int frame = Run(tracker, 0, 600);
            Assert.Equal(SimRunState.Running, tracker.State);

            Freeze(tracker, frame, 60);

            Assert.Equal(SimRunState.Paused, tracker.State);
        }

        [Fact]
        public void One_skipped_step_is_not_a_pause()
        {
            var tracker = new SimPauseTracker();
            int frame = Run(tracker, 0, 600);

            Freeze(tracker, frame, 1);

            Assert.Equal(SimRunState.Running, tracker.State);
        }

        [Fact]
        public void After_a_pause_it_settles_before_the_sim_speed_counts_again()
        {
            var tracker = new SimPauseTracker();
            int frame = Run(tracker, 0, 600);
            Freeze(tracker, frame, 600);

            frame = Run(tracker, frame, 1);
            Assert.Equal(SimRunState.Resuming, tracker.State);

            Run(tracker, frame, 180);
            Assert.Equal(SimRunState.Running, tracker.State);
        }

        [Fact]
        public void A_new_world_starts_clean()
        {
            var tracker = new SimPauseTracker();
            Freeze(tracker, 500, 600);

            tracker.Reset();
            tracker.Observe(500);

            Assert.Equal(SimRunState.Running, tracker.State);
        }
    }
}
