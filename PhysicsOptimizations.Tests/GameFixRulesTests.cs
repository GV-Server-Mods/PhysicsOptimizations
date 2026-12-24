using System;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class PaletteGuardTests
    {
        [Fact]
        public void Fourteen_colours_pass() => Assert.True(GameFixRules.IsValidPalette(14));

        [Theory]
        [InlineData(0)]
        [InlineData(13)]
        [InlineData(15)]
        [InlineData(100000)]
        public void Any_other_count_is_refused(int count) => Assert.False(GameFixRules.IsValidPalette(count));

        [Fact]
        public void A_missing_list_is_refused() => Assert.False(GameFixRules.IsValidPalette(null));
    }

    public class RefineryQueueTrimTests
    {
        [Theory]
        [InlineData(0, 1000)]
        [InlineData(400, 1000)]
        [InlineData(999, 1000)]
        public void Removal_that_leaves_the_entry_stays_on_the_server(long remove, long queued) =>
            Assert.Equal(QueueRemoval.ServerOnly, GameFixRules.GetRefineryRemoval(remove, queued));

        [Theory]
        [InlineData(1000, 1000)]
        [InlineData(5000, 1000)]
        public void Removal_that_empties_the_entry_drops_it_whole_on_clients(long remove, long queued) =>
            Assert.Equal(QueueRemoval.WholeEntry, GameFixRules.GetRefineryRemoval(remove, queued));

        [Fact]
        public void Removal_of_the_whole_entry_is_left_alone() =>
            Assert.Equal(QueueRemoval.Vanilla, GameFixRules.GetRefineryRemoval(-1, 1000));
    }

    public class InlinedPatchTargetTests
    {
        [Theory]
        [InlineData(10, false, false, true)]    // MyProductionBlock.RemoveFirstQueueItemAnnounce on 1.211
        [InlineData(60, false, false, false)]   // MyProductionBlock.OnRemoveQueueItemRequest
        [InlineData(13, true, false, false)]    // MyDamageSystem.LoadData, called virtually
        [InlineData(10, false, true, false)]
        [InlineData(0, false, false, false)]    // no body
        public void Tiny_direct_calls_are_flagged(int ilBytes, bool isVirtual, bool noInlining, bool expected) =>
            Assert.Equal(expected, GameFixRules.IsAlwaysInlined(ilBytes, isVirtual, noInlining));
    }

    public class ModUpdateCheckTests
    {
        private static readonly DateTime Installed = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Newer_workshop_copy_is_stale() =>
            Assert.True(GameFixRules.IsWorkshopItemStale(Installed.AddMinutes(1), Installed));

        [Fact]
        public void Same_time_is_up_to_date() =>
            Assert.False(GameFixRules.IsWorkshopItemStale(Installed, Installed));

        [Fact]
        public void Older_workshop_copy_is_up_to_date() =>
            Assert.False(GameFixRules.IsWorkshopItemStale(Installed.AddDays(-1), Installed));
    }

    public class TriggerLimitTests
    {
        private const int Window = 10;

        /// <summary>Per-timer state as the plugin keeps it.</summary>
        private sealed class Timer
        {
            public ulong Last;
            public bool Has;
            public int Fired;

            public bool Trigger(ulong frame)
            {
                if (!GameFixRules.IsTriggerAllowed(frame, Last, Has, Window)) return false;
                Last = frame;
                Has = true;
                Fired++;
                return true;
            }
        }

        [Fact]
        public void First_trigger_is_accepted() => Assert.True(GameFixRules.IsTriggerAllowed(500, 0, false, Window));

        [Theory]
        [InlineData(1)]
        [InlineData(9)]
        public void Trigger_inside_the_window_is_dropped(int ticksLater) =>
            Assert.False(GameFixRules.IsTriggerAllowed(100UL + (ulong)ticksLater, 100, true, Window));

        [Fact]
        public void Trigger_at_the_window_edge_is_accepted() => Assert.True(GameFixRules.IsTriggerAllowed(110, 100, true, Window));

        [Fact]
        public void A_frame_counter_that_went_back_allows() => Assert.True(GameFixRules.IsTriggerAllowed(5, 100, true, Window));

        [Fact]
        public void A_window_below_one_tick_acts_as_one() => Assert.False(GameFixRules.IsTriggerAllowed(100, 100, true, 0));

        [Fact]
        public void A_source_triggering_every_tick_fires_six_times_a_second()
        {
            var timer = new Timer();
            for (ulong frame = 0; frame < 60; frame++) timer.Trigger(frame);
            Assert.Equal(6, timer.Fired);
        }

        [Fact]
        public void A_button_pressed_twice_a_second_always_fires()
        {
            var timer = new Timer();
            for (ulong frame = 0; frame < 600; frame += 30) Assert.True(timer.Trigger(frame));
        }

        /// <summary>
        /// Two timers that Trigger Now each other: each fires one tick after the other is triggered, so the
        /// second trigger of A lands inside its window and is dropped. Dropping (not delaying) ends the loop.
        /// </summary>
        [Fact]
        public void A_two_timer_loop_stops_after_one_round()
        {
            var a = new Timer();
            var b = new Timer();
            bool aPending = a.Trigger(0), bPending = false;
            for (ulong frame = 1; frame < 600; frame++)
            {
                bool fireA = aPending, fireB = bPending;
                aPending = bPending = false;
                if (fireA) bPending = b.Trigger(frame);
                if (fireB) aPending = a.Trigger(frame);
            }
            Assert.Equal(1, a.Fired);
            Assert.Equal(1, b.Fired);
        }
    }
}
