using System.Collections.Generic;
using PhysicsOptimizer.Modules;
using PhysicsOptimizer.Utils;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>
    /// Audit C3: stamps and deadlines come from the game's frame counter, which runs from server start and keeps
    /// running while the plugin is off. The plugin's own tick count starts at 0 and pauses, so it is far behind.
    /// </summary>
    public class SimClockTests
    {
        // Two hours into a session; the plugin was off for a while, so its own count is far lower
        private const ulong SimNow = 432_000;
        private const ulong PluginTick = 1_200;

        [Fact]
        public void Rescue_warmup_counts_down_five_seconds_then_fires()
        {
            ulong finish = SimNow + 5 * SimClockRules.FramesPerSecond;

            Assert.Equal(5, SimClockRules.SecondsLeft(finish, SimNow));
            Assert.Equal(5, SimClockRules.SecondsLeft(finish, SimNow + 1));
            Assert.Equal(4, SimClockRules.SecondsLeft(finish, SimNow + 60));
            Assert.Equal(1, SimClockRules.SecondsLeft(finish, finish - 1));
            Assert.Equal(0, SimClockRules.SecondsLeft(finish, finish));
            Assert.Equal(0, SimClockRules.SecondsLeft(finish, finish + 500));
        }

        [Fact]
        public void Rescue_warmup_read_against_the_plugin_count_would_wait_for_hours()
        {
            // The old bug: a deadline stamped on the game clock, checked against the plugin's lower count
            ulong finish = SimNow + 5 * SimClockRules.FramesPerSecond;

            Assert.True(SimClockRules.SecondsLeft(finish, PluginTick) > 7000);
        }

        [Fact]
        public void Stood_down_ship_is_released_once_the_stand_down_time_passes()
        {
            ulong release = PushApartRules.StandDownReleaseFrames(25);
            ulong stoodDownAt = SimNow;

            Assert.False(SimClockRules.IsOlderThan(stoodDownAt, stoodDownAt + release, release));
            Assert.True(SimClockRules.IsOlderThan(stoodDownAt, stoodDownAt + release + 1, release));
            // Read against the plugin's own count it never ages, so the ship was never released
            Assert.False(SimClockRules.IsOlderThan(stoodDownAt, PluginTick, release));
        }

        [Fact]
        public void Stamp_newer_than_the_sweep_frame_is_kept()
        {
            Assert.False(SimClockRules.IsOlderThan(SimNow + 10, SimNow, 0));
            Assert.False(SimClockRules.IsOlderThan(SimNow, SimNow, 0));
        }

        [Fact]
        public void Toast_cooldown_is_pruned_after_two_minutes()
        {
            const ulong toastTtl = 7200;

            Assert.False(SimClockRules.IsOlderThan(SimNow, SimNow + toastTtl, toastTtl));
            Assert.True(SimClockRules.IsOlderThan(SimNow, SimNow + toastTtl + 1, toastTtl));
        }

        [Fact]
        public void Ceiling_cache_entry_on_the_game_clock_stays_valid_for_its_window()
        {
            Assert.True(PushApartRules.CeilingCacheValid(SimNow, SimNow + PushApartRules.CeilingCacheFrames - 1));
            Assert.False(PushApartRules.CeilingCacheValid(SimNow, SimNow + PushApartRules.CeilingCacheFrames));
            // Checked against the plugin's lower count, a fresh entry was thrown away
            Assert.False(PushApartRules.CeilingCacheValid(SimNow, PluginTick));
        }
    }

    /// <summary>Where Torch UI and settings work runs (audit C2, H10; PR #7 second check).</summary>
    public class GameThreadRouteTests
    {
        [Fact]
        public void Running_server_queues_UI_work_for_the_game_thread()
        {
            Assert.Equal(GameThreadRoute.Queue, GameThreadRules.Route(gameExists: true, loopStopped: false, onGameThread: false));
        }

        [Fact]
        public void Work_already_on_the_game_thread_runs_at_once()
        {
            Assert.Equal(GameThreadRoute.Inline, GameThreadRules.Route(gameExists: true, loopStopped: false, onGameThread: true));
        }

        [Fact]
        public void Stopped_server_runs_work_here_because_a_queue_would_never_run()
        {
            // Torch keeps the game object after Stop: Clear Wall of Clang and Save must still take effect
            Assert.Equal(GameThreadRoute.Inline, GameThreadRules.Route(gameExists: true, loopStopped: true, onGameThread: false));
        }

        [Fact]
        public void No_game_yet_runs_work_here()
        {
            Assert.Equal(GameThreadRoute.Inline, GameThreadRules.Route(gameExists: false, loopStopped: false, onGameThread: false));
        }
    }

    /// <summary>Audit C2: the Torch UI reads a copy built on the game thread, never the live lists.</summary>
    public class GameThreadSnapshotTests
    {
        [Fact]
        public void Starts_empty_and_shows_the_last_copy_handed_over()
        {
            var empty = new List<int>();
            var snapshot = new GameThreadSnapshot<List<int>>(empty);
            Assert.Same(empty, snapshot.Latest);

            var first = new List<int> { 1 };
            snapshot.Publish(first);
            Assert.Same(first, snapshot.Latest);
        }

        [Fact]
        public void A_copy_the_UI_holds_does_not_change_when_a_new_one_arrives()
        {
            var snapshot = new GameThreadSnapshot<List<int>>(new List<int>());
            snapshot.Publish(new List<int> { 1, 2 });
            List<int> held = snapshot.Latest;

            snapshot.Publish(new List<int> { 3 });

            Assert.Equal(new[] { 1, 2 }, held);
            Assert.Equal(new[] { 3 }, snapshot.Latest);
        }

        [Fact]
        public void Null_and_clear_fall_back_to_empty()
        {
            var empty = new List<int>();
            var snapshot = new GameThreadSnapshot<List<int>>(empty);

            snapshot.Publish(null);
            Assert.Same(empty, snapshot.Latest);

            snapshot.Publish(new List<int> { 1 });
            snapshot.Clear();
            Assert.Same(empty, snapshot.Latest);
        }
    }
}
