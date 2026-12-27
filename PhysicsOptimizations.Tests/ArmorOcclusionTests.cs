using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Layered armor occlusion reads the armor's current health, not its definition (audit H5).</summary>
    public class ArmorOcclusionTests
    {
        [Fact]
        public void Intact_large_light_armor_shields()
        {
            // Large light armor has the definition's default DeformationRatio 1.0, which the old check always refused.
            Assert.True(GridDefenderRules.IsSoundOccluder(integrity: 1000f, maxIntegrity: 1000f));
        }

        [Fact]
        public void Intact_small_heavy_armor_shields()
        {
            Assert.True(GridDefenderRules.IsSoundOccluder(500f, 500f));
        }

        [Fact]
        public void Armor_shot_or_crushed_below_half_integrity_stops_shielding()
        {
            Assert.True(GridDefenderRules.IsSoundOccluder(500f, 1000f));
            Assert.False(GridDefenderRules.IsSoundOccluder(499f, 1000f));
        }

        [Fact]
        public void Armor_welded_back_shields_again()
        {
            Assert.False(GridDefenderRules.IsSoundOccluder(100f, 1000f));
            Assert.True(GridDefenderRules.IsSoundOccluder(1000f, 1000f));
        }

        [Fact]
        public void Block_with_no_integrity_never_shields()
        {
            Assert.False(GridDefenderRules.IsSoundOccluder(0f, 0f));
        }

        [Fact]
        public void Strict_mode_cube_armor_shields_only_at_half_health()
        {
            Assert.True(GridDefenderRules.QualifiesAsOccluder(armorOnly: true, hasFatBlock: false, fatBlockHasPhysics: false, destroyed: false, 800f, 1000f));
            Assert.False(GridDefenderRules.QualifiesAsOccluder(true, false, false, false, 400f, 1000f));
        }

        [Fact]
        public void Strict_mode_armor_panels_blast_doors_and_model_armor_never_shield()
        {
            // These blocks have a fat block (a model), even at full health.
            Assert.False(GridDefenderRules.QualifiesAsOccluder(armorOnly: true, hasFatBlock: true, fatBlockHasPhysics: true, destroyed: false, 1000f, 1000f));
            Assert.False(GridDefenderRules.QualifiesAsOccluder(true, true, false, false, 1000f, 1000f));
        }

        [Fact]
        public void Relaxed_mode_has_no_health_check()
        {
            Assert.True(GridDefenderRules.QualifiesAsOccluder(armorOnly: false, hasFatBlock: false, fatBlockHasPhysics: false, destroyed: false, 10f, 1000f));
            Assert.True(GridDefenderRules.QualifiesAsOccluder(false, true, true, false, 10f, 1000f));
            Assert.False(GridDefenderRules.QualifiesAsOccluder(false, true, fatBlockHasPhysics: false, destroyed: false, 1000f, 1000f));
        }

        [Fact]
        public void Destroyed_block_never_shields()
        {
            Assert.False(GridDefenderRules.QualifiesAsOccluder(false, false, false, destroyed: true, 1000f, 1000f));
            Assert.False(GridDefenderRules.QualifiesAsOccluder(true, false, false, destroyed: true, 1000f, 1000f));
        }
    }
}
