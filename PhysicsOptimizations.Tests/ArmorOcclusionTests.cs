using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Layered armor occlusion reads the armor's current damage and dents, not its definition (audit H5).</summary>
    public class ArmorOcclusionTests
    {
        private const float LargeGrid = 2.5f;
        private const float SmallGrid = 0.5f;

        [Fact]
        public void Intact_large_light_armor_shields()
        {
            // Large light armor has the definition's default DeformationRatio 1.0, which the old check always refused.
            Assert.True(GridDefenderRules.IsSoundOccluder(integrity: 1000f, maxIntegrity: 1000f, maxDeformation: 0f, gridSize: LargeGrid));
        }

        [Fact]
        public void Intact_small_heavy_armor_shields()
        {
            Assert.True(GridDefenderRules.IsSoundOccluder(500f, 500f, 0f, SmallGrid));
        }

        [Fact]
        public void Armor_shot_below_half_integrity_stops_shielding()
        {
            Assert.True(GridDefenderRules.IsSoundOccluder(500f, 1000f, 0f, LargeGrid));
            Assert.False(GridDefenderRules.IsSoundOccluder(499f, 1000f, 0f, LargeGrid));
        }

        [Fact]
        public void Armor_crushed_past_a_quarter_cell_stops_shielding()
        {
            Assert.True(GridDefenderRules.IsSoundOccluder(1000f, 1000f, 0.6f, LargeGrid));
            Assert.False(GridDefenderRules.IsSoundOccluder(1000f, 1000f, 0.625f, LargeGrid));
            Assert.False(GridDefenderRules.IsSoundOccluder(500f, 500f, 0.2f, SmallGrid));
        }

        [Fact]
        public void Block_with_no_integrity_never_shields()
        {
            Assert.False(GridDefenderRules.IsSoundOccluder(0f, 0f, 0f, LargeGrid));
        }
    }
}
