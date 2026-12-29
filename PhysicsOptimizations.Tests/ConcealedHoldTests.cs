using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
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
        [InlineData(true, true, true)]
        [InlineData(false, true, false)]
        [InlineData(true, false, false)]
        public void Losing_the_switch_or_the_concealed_mark_lets_go(bool switchOn, bool concealed, bool stays) =>
            Assert.Equal(stays, ConcealedHoldRules.MayStayHeld(switchOn, concealed));

        [Fact]
        public void The_count_never_waits_on_the_ledger_locks()
        {
            // Count is read on every contact and every Water Mod update, switch on or off. ConcurrentDictionary.Count
            // takes every one of its locks, so a write on another thread would stall the reader.
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            object firstLock = DictionaryLocks(ledger)[0];
            using var locked = new ManualResetEventSlim();
            using var done = new ManualResetEventSlim();
            var writer = new Thread(() =>
            {
                lock (firstLock)
                {
                    locked.Set();
                    done.Wait(5000);
                }
            });
            writer.Start();
            try
            {
                Assert.True(locked.Wait(5000));
                Task<int> read = Task.Run(() => ledger.Count);
                Assert.True(read.Wait(1000), "Count waited on a lock another thread holds");
                Assert.Equal(1, read.Result);
            }
            finally
            {
                done.Set();
                writer.Join();
            }
        }

        [Fact]
        public void The_count_follows_holds_and_releases()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            ledger.TryHold(1, Flying, Group, 100);
            ledger.TryHold(2, Flying, Group, 100);
            Assert.Equal(2, ledger.Count);
            ledger.TryRelease(1, out _);
            ledger.TryRelease(1, out _);
            Assert.Equal(1, ledger.Count);
            ledger.Clear();
            Assert.Equal(0, ledger.Count);
            ledger.TryHold(3, Flying, Group, 100);
            Assert.Equal(1, ledger.Count);
        }

        [Fact]
        public void A_hit_asks_for_a_reveal_at_once_then_once_a_second()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            Assert.Equal(RevealAsk.Ask, ledger.TakeRevealTry(1, 200));
            Assert.Equal(RevealAsk.Wait, ledger.TakeRevealTry(1, 200 + ConcealedHoldRules.RevealRetryTicks - 1));
            Assert.Equal(RevealAsk.Ask, ledger.TakeRevealTry(1, 200 + ConcealedHoldRules.RevealRetryTicks));
        }

        [Fact]
        public void A_reveal_is_asked_for_a_limited_number_of_times_then_the_craft_stays_held()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            long now = 200;
            for (int i = 0; i < ConcealedHoldRules.RevealTries; i++, now += ConcealedHoldRules.RevealRetryTicks)
                Assert.Equal(RevealAsk.Ask, ledger.TakeRevealTry(1, now));
            Assert.Equal(RevealAsk.GiveUp, ledger.TakeRevealTry(1, now));
            Assert.True(ledger.Contains(1));
        }

        [Fact]
        public void A_hit_long_after_the_last_request_asks_again()
        {
            var ledger = new HoldLedger();
            ledger.TryHold(1, Flying, Group, 100);
            long now = 200;
            for (int i = 0; i < ConcealedHoldRules.RevealTries; i++, now += ConcealedHoldRules.RevealRetryTicks) ledger.TakeRevealTry(1, now);
            long last = now - ConcealedHoldRules.RevealRetryTicks;

            ledger.NoteHit(1, last + ConcealedHoldRules.RevealRestTicks - 1);
            Assert.Equal(RevealAsk.GiveUp, ledger.TakeRevealTry(1, last + ConcealedHoldRules.RevealRestTicks - 1));
            ledger.NoteHit(1, last + ConcealedHoldRules.RevealRestTicks);
            Assert.Equal(RevealAsk.Ask, ledger.TakeRevealTry(1, last + ConcealedHoldRules.RevealRestTicks));
        }

        [Fact]
        public void A_craft_no_longer_held_is_not_asked_for() => Assert.Equal(RevealAsk.GiveUp, new HoldLedger().TakeRevealTry(1, 200));

        [Theory]
        [InlineData(false, false, ReleaseKind.Full)]
        [InlineData(true, false, ReleaseKind.GravityOnly)]
        [InlineData(true, true, ReleaseKind.GravityOnly)]
        [InlineData(false, true, ReleaseKind.Still)]
        public void A_craft_turned_into_a_station_gets_gravity_back_and_its_group_is_let_go_at_rest(bool isStatic, bool groupHasStation, ReleaseKind expected) =>
            Assert.Equal(expected, ConcealedHoldRules.Kind(isStatic, groupHasStation));

        private static object[] DictionaryLocks(HoldLedger ledger)
        {
            object dictionary = typeof(HoldLedger).GetField("_held", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ledger);
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            foreach (FieldInfo field in dictionary.GetType().GetFields(fields))
            {
                object tables = field.GetValue(dictionary);
                if (tables == null) continue;
                foreach (FieldInfo inner in tables.GetType().GetFields(fields))
                {
                    if (inner.FieldType == typeof(object[])) return (object[])inner.GetValue(tables);
                }
            }
            throw new InvalidOperationException("ConcurrentDictionary keeps its locks elsewhere now");
        }

        [Fact]
        public void The_status_line_counts_the_craft_held_now() =>
            Assert.StartsWith("Active. Craft held now: 3.", ConcealedHoldRules.Status(3, 7, 4, 1, 2, 0, 50));
    }
}
