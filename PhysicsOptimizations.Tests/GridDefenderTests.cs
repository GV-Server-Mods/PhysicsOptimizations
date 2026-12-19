using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class GridDefenderMissileTests
    {
        private static readonly MissileRuleConfig Defaults = new MissileRuleConfig(
            allowMissileDamage: true,
            exemptPiloted: true,
            minVelocity: 20.0f,
            smallMinBlocks: 4,
            smallMaxBlocks: 150,
            largeMinBlocks: 3,
            largeMaxBlocks: 50);

        [Fact]
        public void Parked_unpiloted_rover_rammed_at_30_ms_is_not_a_missile()
        {
            var pilotedShip = new MissileGridSnapshot(isStatic: false, isLargeGrid: true, isControlled: true, blocksCount: 200, speedSquared: 30f * 30f);
            var parkedRover = new MissileGridSnapshot(isStatic: false, isLargeGrid: false, isControlled: false, blocksCount: 20, speedSquared: 0f);

            GridDefenderRules.EvaluateCollisionMissiles(
                in pilotedShip, gridInMissile: false,
                in parkedRover, otherInMissile: false,
                separatingVelocity: 30f, in Defaults,
                out bool shipQualifies, out bool roverQualifies,
                out _, out _);

            Assert.False(shipQualifies);
            Assert.False(roverQualifies);
        }

        [Fact]
        public void Unpiloted_torpedo_at_30_ms_into_parked_ship_is_a_missile()
        {
            var torpedo = new MissileGridSnapshot(isStatic: false, isLargeGrid: false, isControlled: false, blocksCount: 20, speedSquared: 30f * 30f);
            var parkedShip = new MissileGridSnapshot(isStatic: false, isLargeGrid: true, isControlled: false, blocksCount: 200, speedSquared: 0f);

            GridDefenderRules.EvaluateCollisionMissiles(
                in torpedo, gridInMissile: false,
                in parkedShip, otherInMissile: false,
                separatingVelocity: 30f, in Defaults,
                out bool torpedoQualifies, out bool shipQualifies,
                out _, out _);

            Assert.True(torpedoQualifies);
            Assert.False(shipQualifies);
            Assert.Equal(30f, GridDefenderRules.ComputeImpactSpeed(torpedo.SpeedSquared, parkedShip.SpeedSquared, 30f));
        }

        [Fact]
        public void Slow_torpedo_at_15_ms_into_oncoming_ship_at_30_ms_is_not_a_missile()
        {
            var slowTorpedo = new MissileGridSnapshot(isStatic: false, isLargeGrid: false, isControlled: false, blocksCount: 20, speedSquared: 15f * 15f);
            var oncomingShip = new MissileGridSnapshot(isStatic: false, isLargeGrid: true, isControlled: true, blocksCount: 200, speedSquared: 30f * 30f);

            GridDefenderRules.EvaluateCollisionMissiles(
                in slowTorpedo, gridInMissile: false,
                in oncomingShip, otherInMissile: false,
                separatingVelocity: 45f, in Defaults,
                out bool torpedoQualifies, out bool shipQualifies,
                out _, out _);

            Assert.False(torpedoQualifies);
            Assert.False(shipQualifies);
        }

        [Fact]
        public void Piloted_small_grid_at_30_ms_is_exempt_and_records_buggy_save()
        {
            var pilotedBuggy = new MissileGridSnapshot(isStatic: false, isLargeGrid: false, isControlled: true, blocksCount: 20, speedSquared: 30f * 30f);
            var parkedShip = new MissileGridSnapshot(isStatic: false, isLargeGrid: true, isControlled: false, blocksCount: 200, speedSquared: 0f);

            GridDefenderRules.EvaluateCollisionMissiles(
                in pilotedBuggy, gridInMissile: false,
                in parkedShip, otherInMissile: false,
                separatingVelocity: 30f, in Defaults,
                out bool buggyQualifies, out bool shipQualifies,
                out bool buggySave, out bool shipSave);

            Assert.False(buggyQualifies);
            Assert.False(shipQualifies);
            Assert.True(buggySave);
            Assert.False(shipSave);
        }

        [Fact]
        public void Active_missile_engagement_stays_qualified_after_slowing_down()
        {
            var slowedTorpedo = new MissileGridSnapshot(isStatic: false, isLargeGrid: false, isControlled: false, blocksCount: 20, speedSquared: 5f * 5f);
            var target = new MissileGridSnapshot(isStatic: false, isLargeGrid: true, isControlled: false, blocksCount: 200, speedSquared: 0f);

            GridDefenderRules.EvaluateCollisionMissiles(
                in slowedTorpedo, gridInMissile: true,
                in target, otherInMissile: false,
                separatingVelocity: 5f, in Defaults,
                out bool torpedoQualifies, out bool targetQualifies,
                out _, out _);

            Assert.True(torpedoQualifies);
            Assert.False(targetQualifies);
        }

        [Theory]
        [InlineData(false, 3, false)]
        [InlineData(false, 4, true)]
        [InlineData(false, 150, true)]
        [InlineData(false, 151, false)]
        [InlineData(true, 2, false)]
        [InlineData(true, 3, true)]
        [InlineData(true, 50, true)]
        [InlineData(true, 51, false)]
        public void Missile_size_band_boundaries(bool isLargeGrid, int blocks, bool expected)
        {
            var grid = new MissileGridSnapshot(isStatic: false, isLargeGrid: isLargeGrid, isControlled: false, blocksCount: blocks, speedSquared: 25f * 25f);
            Assert.Equal(expected, GridDefenderRules.IsMissile(in grid, 25f, in Defaults, out _));
        }

        [Fact]
        public void Static_grid_never_qualifies_as_missile()
        {
            var staticGrid = new MissileGridSnapshot(isStatic: true, isLargeGrid: true, isControlled: false, blocksCount: 10, speedSquared: 30f * 30f);
            Assert.False(GridDefenderRules.IsMissile(in staticGrid, 30f, in Defaults, out _));
        }
    }
}
