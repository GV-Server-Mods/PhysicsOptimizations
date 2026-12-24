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
        [InlineData(true, true, false, false, false, ConstructLink.Own)]            // same grid
        [InlineData(false, true, true, true, false, ConstructLink.Own)]             // rotor, piston or hinge part
        [InlineData(false, true, false, true, false, ConstructLink.OwnAttached)]    // docked by connector
        [InlineData(false, true, false, false, true, ConstructLink.OwnAttached)]    // own grid held by landing gear
        public void Own_parts_subgrids_connectors_and_owned_landing_pads_vaporize_in_optimized_mode(
            bool sameGrid,
            bool samePhysical,
            bool sameMechanical,
            bool sameLogical,
            bool sharesOwner,
            ConstructLink expected)
        {
            var link = ThrusterClearanceRules.ClassifyConstructLink(
                sameGrid, samePhysical, sameMechanical, sameLogical, sharesOwner);

            Assert.Equal(expected, link);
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

        // The four vanilla hydrogen thrusters at full thrust: radius, damage scale, length scale, how far past the block the
        // flame starts, cell size, then how many blocks in a line behind the nozzle vaporize.
        [Theory]
        [InlineData(0.805f, 0.6f, 1.15f, 0.10f, 2.5f, 3)]
        [InlineData(2.567f, 0.6f, 1.15f, 0f, 2.5f, 7)]
        [InlineData(0.174f, 0.34f, 1.5f, 0f, 0.5f, 2)]
        [InlineData(0.563f, 0.6f, 1.15f, 0.05f, 0.5f, 8)]
        public void Full_thrust_vaporizes_a_fixed_number_of_blocks(float radius, float scale, float lengthScale, float flamePastBlock, float cell, int blocks)
        {
            float longest = ThrusterClearanceRules.GetLongestThrustLength(1f, lengthScale);
            float end = flamePastBlock + ThrusterClearanceRules.GetFlameReach(longest, radius, scale);
            Assert.Equal(blocks, (int)System.Math.Ceiling(end / cell));

            // Every length the flame can flicker to stays inside the vaporize reach
            for (float flicker = 0.6f; flicker <= 1f; flicker += 0.05f)
                Assert.True(flamePastBlock + ThrusterClearanceRules.GetFlameReach(longest * flicker, radius, scale) <= end);
        }

        // Large-grid small hydrogen thruster (radius 0.805): 0.483 m idle, 5.232 m at the longest full-thrust flame.
        // Half thrust with a flicker roll of 0.8: 1.899 m, longest 2.455 m.
        [Theory]
        [InlineData(0f, 0f, ConstructLink.Own, true, 5.232f)]
        [InlineData(0f, 0f, ConstructLink.OwnAttached, true, 0.483f)]
        [InlineData(0f, 0f, ConstructLink.GearLockedForeign, true, 0.483f)]
        [InlineData(0f, 0f, ConstructLink.External, true, 0.483f)]
        [InlineData(0f, 0f, ConstructLink.Own, false, 0.483f)]
        [InlineData(4.6f, 0.5f, ConstructLink.Own, true, 5.232f)]
        [InlineData(4.6f, 0.5f, ConstructLink.OwnAttached, true, 2.455f)]
        [InlineData(4.6f, 0.5f, ConstructLink.GearLockedForeign, true, 1.899f)]
        [InlineData(4.6f, 0.5f, ConstructLink.Own, false, 1.899f)]
        public void Only_the_ship_itself_is_reached_by_the_full_thrust_flame(float thrustLengthRand, float strength, ConstructLink link, bool optimized, float expected)
        {
            var reaches = new FlameReaches(thrustLengthRand, strength, 1.15f, 0.805f, 0.6f);
            Assert.InRange(reaches.For(link, optimized), expected - 0.005f, expected + 0.005f);
            Assert.True(reaches.RayLength(optimized) >= reaches.For(link, optimized));
        }

        [Fact]
        public void Characters_and_vanilla_like_mode_keep_the_vanilla_flame()
        {
            var idle = new FlameReaches(0f, 0f, 1.15f, 0.805f, 0.6f);
            Assert.Equal(0.483f, idle.Burn, 3);
            Assert.Equal(idle.Burn, idle.RayLength(optimizedMode: false));
        }

        [Fact]
        public void A_damage_scale_of_zero_turns_every_reach_off()
        {
            Assert.Equal(0f, new FlameReaches(10f, 1f, 1.15f, 0.805f, 0f).RayLength(optimizedMode: true));
        }

        // Radius, damage scale, how far past the block the flame starts, cell size: the four vanilla hydrogen thrusters.
        [Theory]
        [InlineData(0.805f, 0.6f, 0.10f, 2.5f)]
        [InlineData(2.567f, 0.6f, 0.01f, 2.5f)]
        [InlineData(0.174f, 0.34f, 0.01f, 0.5f)]
        [InlineData(0.563f, 0.6f, 0.05f, 0.5f)]
        public void Idle_flame_reaches_a_touching_block_but_not_one_an_empty_cell_back(float radius, float scale, float flamePastBlock, float cell)
        {
            float end = flamePastBlock + ThrusterClearanceRules.GetFlameReach(0f, radius, scale);
            Assert.InRange(end, 0.001f, cell);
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
