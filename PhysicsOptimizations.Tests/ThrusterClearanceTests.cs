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
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: true, inVaporizeZone: true));
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: false, inVaporizeZone: true));
        }

        [Theory]
        [InlineData(true, true, false, false, false)]
        [InlineData(false, true, true, false, false)]
        [InlineData(false, true, false, true, false)]
        [InlineData(false, true, false, false, true)]
        public void Own_parts_subgrids_connectors_and_owned_landing_pads_vaporize_next_to_the_nozzle_in_optimized_mode(
            bool sameGrid,
            bool samePhysical,
            bool sameMechanical,
            bool sameLogical,
            bool sharesOwner)
        {
            var link = ThrusterClearanceRules.ClassifyConstructLink(
                sameGrid, samePhysical, sameMechanical, sameLogical, sharesOwner);

            Assert.Equal(ConstructLink.Own, link);
            Assert.Equal(ThrusterFlameAction.Vaporize, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: true, inVaporizeZone: true));
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: false, inVaporizeZone: true));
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
            Assert.Equal(ThrusterFlameAction.None, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: true, inVaporizeZone: true));
            Assert.Equal(ThrusterFlameAction.VanillaRate, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode: false, inVaporizeZone: true));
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

        [Theory]
        [InlineData(ConstructLink.Own, true, ThrusterFlameAction.VanillaRate)]
        [InlineData(ConstructLink.Own, false, ThrusterFlameAction.VanillaRate)]
        [InlineData(ConstructLink.GearLockedForeign, true, ThrusterFlameAction.VanillaRate)]
        [InlineData(ConstructLink.External, true, ThrusterFlameAction.None)]
        [InlineData(ConstructLink.External, false, ThrusterFlameAction.VanillaRate)]
        public void Past_the_vaporize_zone_nothing_vaporizes(ConstructLink link, bool optimizedMode, ThrusterFlameAction expected)
        {
            Assert.Equal(expected, ThrusterClearanceRules.GetFlameDamageAction(link, optimizedMode, inVaporizeZone: false));
        }

        // Radius, distance from the block's centre to its back face, and flame dummy position, read from the 1.211 hydrogen
        // thruster models. Lowest full-thrust length: 10 * 0.6 * FlameLengthScale (MyThrust.UpdateThrusterLenght).
        // A block starts at the back face plus the empty cells; the ray must start before it and end after it.
        [Theory]
        [InlineData(2.5f, 0.805f, 1.25f, 1.35f, 0.6f, 6.9f, 0)]     // large grid, small
        [InlineData(2.5f, 0.805f, 1.25f, 1.35f, 0.6f, 6.9f, 1)]
        [InlineData(2.5f, 2.567f, 3.75f, 3.75f, 0.6f, 6.9f, 0)]     // large grid, large
        [InlineData(2.5f, 2.567f, 3.75f, 3.75f, 0.6f, 6.9f, 3)]
        [InlineData(0.5f, 0.174f, 0.25f, 0.25f, 0.34f, 9f, 0)]      // small grid, small
        [InlineData(0.5f, 0.563f, 0.75f, 0.80f, 0.6f, 6.9f, 0)]     // small grid, large
        [InlineData(0.5f, 0.563f, 0.75f, 0.80f, 0.6f, 6.9f, 2)]
        public void Full_thrust_ray_crosses_the_face_of_a_block_in_the_flame(
            float gridSize, float radius, float backFace, float flamePos, float scale, float thrustLength, int emptyCells)
        {
            float target = backFace + emptyCells * gridSize;
            float reach = ThrusterClearanceRules.GetFlameReach(thrustLength, radius, scale);

            Assert.True(flamePos - ThrusterClearanceRules.GetRayBackoff(gridSize) < target);
            Assert.True(flamePos + reach > target);
        }

        [Theory]
        [InlineData(0f, 0.8f, 0.6f, 0.48f)]     // idle: only the capsule's radius
        [InlineData(2f, 0.8f, 0.6f, 0.96f)]     // half length 0.48, not above the radius
        [InlineData(10f, 0.8f, 0.6f, 4.48f)]    // half length 2.4: 2 * 2.4 - 0.8, plus the radius
        [InlineData(10f, 0.8f, 0f, 0f)]         // a scale of 0 turns flame damage off
        public void Flame_reach_matches_the_vanilla_capsule(float thrustLength, float radius, float scale, float expected)
        {
            Assert.Equal(expected, ThrusterClearanceRules.GetFlameReach(thrustLength, radius, scale), 3);
        }

        [Fact]
        public void Vaporize_zone_covers_a_touching_block_but_never_outruns_the_flame()
        {
            Assert.Equal(1.2f, ThrusterClearanceRules.GetVaporizeReach(0.8f, 0.6f, 4.48f), 3);
            Assert.Equal(0.48f, ThrusterClearanceRules.GetVaporizeReach(0.8f, 0.6f, 0.48f), 3);
        }

        [Theory]
        [InlineData(true, 0.1f, true)]
        [InlineData(false, 0.25f, false)]
        [InlineData(false, 0.3f, true)]
        public void Small_grid_thrusters_cannot_burn_sturdy_blocks(bool largeGrid, float deformationRatio, bool expected)
        {
            Assert.Equal(expected, ThrusterClearanceRules.CanBurn(largeGrid, deformationRatio));
        }
    }
}
