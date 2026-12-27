using System.Collections.Generic;
using System.Linq;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class SleepSupportRulesTests
    {
        private const int Max = 8;

        private static bool HeldUp(long ship, long[] grounded, params (long A, long B)[] contacts) =>
            SleepSupportRules.ReachesGround(ship, (id, touching) =>
            {
                if (grounded.Contains(id)) return true;
                foreach (var (a, b) in contacts)
                {
                    if (a == id) touching.Add(b);
                    if (b == id) touching.Add(a);
                }
                return false;
            }, Max);

        [Fact]
        public void Nothing_under_the_ship_is_not_held_up() => Assert.False(HeldUp(1, new long[0]));

        [Fact]
        public void Standing_on_the_ground_is_held_up() => Assert.True(HeldUp(1, new long[] { 1 }));

        [Fact]
        public void Parked_on_the_deck_of_a_landed_ship_is_held_up() => Assert.True(HeldUp(1, new long[] { 2 }, (1, 2)));

        [Fact]
        public void Two_ships_stuck_together_in_the_air_do_not_hold_each_other_up()
        {
            Assert.False(HeldUp(1, new long[0], (1, 2)));
            Assert.False(HeldUp(2, new long[0], (1, 2)));
        }

        [Fact]
        public void A_ring_of_falling_ships_ends() => Assert.False(HeldUp(1, new long[0], (1, 2), (2, 3), (3, 1)));

        [Fact]
        public void A_stack_counts_up_to_the_limit()
        {
            var stack = Enumerable.Range(1, Max).Select(i => ((long)i, (long)i + 1)).ToArray();
            Assert.True(HeldUp(1, new long[] { Max }, stack));
            Assert.False(HeldUp(1, new long[] { Max + 1 }, stack));
        }

        [Fact]
        public void Each_ship_is_looked_at_once()
        {
            var looked = new List<long>();
            SleepSupportRules.ReachesGround(1, (id, touching) =>
            {
                looked.Add(id);
                touching.AddRange(new long[] { 1, 2, 2, 3 });
                return false;
            }, Max);
            Assert.Equal(new long[] { 1, 2, 3 }, looked);
        }
    }
}
