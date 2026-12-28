using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class AdaptiveCollisionRulesTests
    {
        [Fact]
        public void A_grid_the_game_set_back_is_no_longer_counted_as_demoted()
        {
            Assert.False(AdaptiveCollisionRules.StillDiscrete(markedDiscrete: true, bodyIsDiscrete: false));
            Assert.True(AdaptiveCollisionRules.StillDiscrete(markedDiscrete: true, bodyIsDiscrete: true));
            // Discrete by someone else's hand stays theirs to undo
            Assert.False(AdaptiveCollisionRules.StillDiscrete(markedDiscrete: false, bodyIsDiscrete: true));
        }

        [Fact]
        public void A_sleeping_grid_is_asleep_whatever_its_setting()
        {
            var tally = new CollisionTally();
            tally.Add(isActive: false, bodyIsDiscrete: false);
            tally.Add(isActive: false, bodyIsDiscrete: true);

            Assert.Equal(2, tally.Asleep);
            Assert.Equal(0, tally.Discrete);
            Assert.Equal(0, tally.Continuous);
            Assert.Equal(0.0, tally.AwakePercent);
        }

        [Fact]
        public void The_bar_shows_discrete_then_continuous_and_leaves_the_rest_for_asleep()
        {
            var tally = new CollisionTally();
            tally.Add(true, true);
            tally.Add(true, false);
            tally.Add(true, false);
            tally.Add(false, false);

            Assert.Equal(1, tally.Discrete);
            Assert.Equal(2, tally.Continuous);
            Assert.Equal(1, tally.Asleep);
            Assert.Equal(25.0, tally.DiscretePercent);
            Assert.Equal(75.0, tally.AwakePercent);
        }

        [Fact]
        public void No_grids_gives_an_empty_bar()
        {
            var tally = new CollisionTally();

            Assert.Equal(0.0, tally.DiscretePercent);
            Assert.Equal(0.0, tally.AwakePercent);
        }
    }
}
