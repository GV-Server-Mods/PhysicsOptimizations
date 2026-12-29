using System.Collections.Generic;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class ConcealedHoldTests
    {
        private static readonly HeldMotion Flying = new(120f, -3f, 0.5f, 0.01f, 0f, -0.2f);
        private static readonly object Group = new();

        [Fact]
        public void A_release_gives_back_the_speed_the_craft_had_when_held()
        {
            var ledger = new HoldLedger();
            Assert.True(ledger.TryHold(1, Flying, Group, 100));
            Assert.True(ledger.TryRelease(1, out HeldMotion back));
            Assert.Equal(Flying, back);
            Assert.False(ledger.Contains(1));
        }

        [Fact]
        public void Held_twice_keeps_the_first_speed_never_the_zero_it_was_held_at()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            Assert.False(ledger.TryHold(1, default, new object(), 200));
            ledger.TryRelease(1, out HeldMotion back);
            Assert.Equal(Flying, back);
        }

        [Fact]
        public void A_craft_is_released_once_only()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            Assert.True(ledger.TryRelease(1, out _));
            Assert.False(ledger.TryRelease(1, out HeldMotion again));
            Assert.Equal(default, again);
        }

        [Fact]
        public void Releasing_a_craft_that_was_never_held_does_nothing()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            Assert.False(ledger.TryRelease(2, out _));
            Assert.Equal(1, ledger.Count);
        }

        [Fact]
        public void Letting_all_go_lists_every_held_craft_and_leaves_none()
        {
            var ledger = new HoldLedger();
            for (long id = 1; id <= 5; id++) ledger.TryHold(id, Flying, Group, 100);
            var ids = new List<long> { 99 };
            ledger.CopyIds(ids);
            ids.Sort();
            Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, ids);
            foreach (long id in ids) Assert.True(ledger.TryRelease(id, out _));
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void A_craft_may_be_released_while_the_list_of_held_craft_is_walked()
        {
            var ledger = new HoldLedger();
            for (long id = 1; id <= 3; id++) ledger.TryHold(id, Flying, Group, 100);
            var ids = new List<long>();
            ledger.CopyIds(ids);
            foreach (long id in ids) ledger.TryRelease(id, out _);
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void Clear_forgets_every_craft()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            ledger.Clear();
            Assert.False(ledger.Contains(1));
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void A_woken_craft_is_held_again_only_while_awake()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            Assert.False(ledger.TakeRehold(1, awake: false, now: 1000));
            Assert.True(ledger.TakeRehold(1, awake: true, now: 1000));
        }

        [Fact]
        public void A_craft_is_held_again_at_most_once_a_second()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            Assert.False(ledger.TakeRehold(1, true, 100 + ConcealedHoldRules.ReholdTicks - 1));
            Assert.True(ledger.TakeRehold(1, true, 100 + ConcealedHoldRules.ReholdTicks));
            Assert.False(ledger.TakeRehold(1, true, 100 + ConcealedHoldRules.ReholdTicks + 1));
        }

        [Fact]
        public void A_craft_that_is_not_held_is_never_held_again() => Assert.False(new HoldLedger().TakeRehold(1, true, 1000));

        [Fact]
        public void A_reveal_after_a_hit_is_asked_for_a_limited_number_of_times()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            for (int i = 0; i < ConcealedHoldRules.RevealTries; i++) Assert.True(ledger.TakeRevealTry(1));
            Assert.False(ledger.TakeRevealTry(1));
            Assert.True(ledger.Contains(1));
        }

        [Fact]
        public void The_group_is_kept_for_the_reveal()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            Assert.True(ledger.TryGet(1, out HoldLedger.Entry entry));
            Assert.Same(Group, entry.Group);
        }

        [Theory]
        [InlineData(0, 3, GroupVerdict.Hold)]
        [InlineData(1, 3, GroupVerdict.LeaveToStation)]
        [InlineData(1, 0, GroupVerdict.LeaveToStation)]
        [InlineData(0, 0, GroupVerdict.NothingToHold)]
        public void A_group_joined_to_a_station_is_left_to_it(int stations, int withPhysics, GroupVerdict expected) =>
            Assert.Equal(expected, ConcealedHoldRules.Judge(stations, withPhysics));

        [Theory]
        [InlineData(true, true, true, true)]
        [InlineData(false, true, true, false)]
        [InlineData(true, false, true, false)]
        [InlineData(true, true, false, false)]
        public void Losing_the_switch_the_concealed_mark_or_Concealment_lets_go(bool switchOn, bool concealed, bool known, bool stays) =>
            Assert.Equal(stays, ConcealedHoldRules.MayStayHeld(switchOn, concealed, known));

        [Fact]
        public void The_status_line_counts_the_craft_held_now() =>
            Assert.StartsWith("Active. Craft held now: 3.", ConcealedHoldRules.Status(3, 7, 4, 1, 2, 0, 50));
    }
}
