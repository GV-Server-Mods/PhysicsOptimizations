using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class ThrusterClearanceTests
    {
        [Fact]
        public void Foreign_grid_held_only_by_landing_gear_is_gear_locked_foreign()
        {
            var link = ThrusterClearanceRules.ClassifyConstructLink(
                sameGrid: false,
                samePhysicalGroup: true,
                sameMechanicalGroup: false,
                sameLogicalGroup: false,
                sharesOwner: false);

            Assert.Equal(ConstructLink.GearLockedForeign, link);
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: true));
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: false));
        }

        [Theory]
        [InlineData(true, true, false, false, false)]
        [InlineData(false, true, true, false, false)]
        [InlineData(false, true, false, true, false)]
        [InlineData(false, true, false, false, true)]
        public void Own_parts_subgrids_connectors_and_owned_landing_pads_vaporize_in_optimized_mode(
            bool sameGrid,
            bool samePhysical,
            bool sameMechanical,
            bool sameLogical,
            bool sharesOwner)
        {
            var link = ThrusterClearanceRules.ClassifyConstructLink(
                sameGrid, samePhysical, sameMechanical, sameLogical, sharesOwner);

            Assert.Equal(ConstructLink.Own, link);
            Assert.Equal(ThrusterFlameAction.Vaporize, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: true));
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: false));
        }

        [Fact]
        public void Unconnected_external_grid_is_immune_in_optimized_and_vanilla_rate_in_vanilla_like()
        {
            var link = ThrusterClearanceRules.ClassifyConstructLink(
                sameGrid: false,
                samePhysicalGroup: false,
                sameMechanicalGroup: false,
                sameLogicalGroup: false,
                sharesOwner: true);

            Assert.Equal(ConstructLink.External, link);
            Assert.Equal(ThrusterFlameAction.None, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: true));
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: false));
        }

        [Theory]
        [InlineData(100, 0, 100, 0, true)]
        [InlineData(100, 500, 200, 500, true)]
        [InlineData(100, 500, 200, 600, false)]
        [InlineData(100, 0, 200, 0, false)]
        [InlineData(0, 0, 0, 0, false)]
        [InlineData(100, 500, 0, 500, false)]
        public void Owner_and_faction_match_rules(
            long thrusterOwner,
            long thrusterFaction,
            long otherOwner,
            long otherFaction,
            bool expected)
        {
            Assert.Equal(
                expected,
                ThrusterClearanceRules.IsSameOwnerOrFaction(thrusterOwner, thrusterFaction, otherOwner, otherFaction));
        }
    }
}
