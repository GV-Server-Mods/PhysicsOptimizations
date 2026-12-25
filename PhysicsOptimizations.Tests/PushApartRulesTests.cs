using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    /// <summary>Push-apart terrain rules (GVK-Settings#916): the heightmap ignores digging.</summary>
    public class PushApartBurialTests
    {
        [Fact]
        public void Ship_in_a_tunnel_is_in_dug_space_not_buried()
        {
            // Centre 30m under the original surface, in open air.
            var burial = PushApartRules.Classify(hasPlanet: true, centerAltDiff: -30.0, centerInRock: false, airAboveCenter: false);

            Assert.Equal(TerrainBurial.InDugSpace, burial);
            Assert.False(PushApartRules.IsEmbedded(burial));
            Assert.False(PushApartRules.AllowsSurfaceLift(burial));
            Assert.False(PushApartRules.UsesHeightmapNormal(burial));
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -30.0));
        }

        [Fact]
        public void Base_dug_into_a_pit_is_in_dug_space()
        {
            var burial = PushApartRules.Classify(true, -4.0, centerInRock: false, airAboveCenter: false);

            Assert.Equal(TerrainBurial.InDugSpace, burial);
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -4.0));
        }

        [Fact]
        public void Grid_clipped_into_undug_terrain_is_buried_and_lifted_to_the_surface()
        {
            var burial = PushApartRules.Classify(true, -3.0, centerInRock: true, airAboveCenter: false);

            Assert.Equal(TerrainBurial.Buried, burial);
            Assert.True(PushApartRules.IsEmbedded(burial));
            Assert.True(PushApartRules.AllowsSurfaceLift(burial));
            Assert.True(PushApartRules.UsesHeightmapNormal(burial));
        }

        [Fact]
        public void Grid_clipped_into_a_mine_wall_is_freed_but_never_lifted_through_the_rock()
        {
            var burial = PushApartRules.Classify(true, -40.0, centerInRock: true, airAboveCenter: true);

            Assert.Equal(TerrainBurial.BuriedUnderDigging, burial);
            Assert.True(PushApartRules.IsEmbedded(burial));
            Assert.False(PushApartRules.AllowsSurfaceLift(burial));
            Assert.False(PushApartRules.UsesHeightmapNormal(burial));
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -40.0));
        }

        [Theory]
        [InlineData(5.0)]
        [InlineData(0.0)]
        [InlineData(-0.5)] // within voxel smoothing of the surface
        public void Grid_at_or_above_the_surface_in_air_keeps_surface_rules(double altDiff)
        {
            var burial = PushApartRules.Classify(true, altDiff, centerInRock: false, airAboveCenter: false);

            Assert.Equal(TerrainBurial.AboveSurface, burial);
            Assert.False(PushApartRules.IsEmbedded(burial));
            Assert.True(PushApartRules.UsesHeightmapNormal(burial));
            Assert.Equal(altDiff >= 0.0, PushApartRules.AllowsStationOnGiveUp(burial, altDiff));
        }

        [Fact]
        public void Arch_ship_resting_over_a_rock_hump_is_not_embedded()
        {
            // Centre point inside the hump, hull only resting on it.
            var burial = PushApartRules.Classify(true, -2.0, centerInRock: true, airAboveCenter: false);
            Assert.False(PushApartRules.IsEmbeddedInRock(burial, recordedPenetration: 0.02f));
        }

        [Fact]
        public void Grid_with_centre_in_rock_and_hull_pressed_in_is_embedded()
        {
            var burial = PushApartRules.Classify(true, -2.0, centerInRock: true, airAboveCenter: false);
            Assert.True(PushApartRules.IsEmbeddedInRock(burial, recordedPenetration: PushApartRules.EmbeddedMinPenetrationMeters));
            Assert.False(PushApartRules.IsEmbeddedInRock(TerrainBurial.InDugSpace, recordedPenetration: 1.0f));
        }

        [Fact]
        public void Shallow_pit_still_pushes_like_the_surface_but_is_never_stationed()
        {
            var burial = PushApartRules.Classify(true, -0.6, centerInRock: false, airAboveCenter: false);
            Assert.Equal(TerrainBurial.AboveSurface, burial);
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -0.6));
            Assert.True(PushApartRules.AllowsStationOnGiveUp(TerrainBurial.Buried, -3.0));
        }

        [Fact]
        public void No_planet_is_never_buried()
        {
            Assert.Equal(TerrainBurial.AboveSurface, PushApartRules.Classify(false, -100.0, true, false));
        }
    }

    public class PushApartConstructTests
    {
        [Fact]
        public void Station_drill_rig_is_never_pushed_even_when_the_rig_is_the_bigger_grid()
        {
            // The piston rig head is dynamic, the base is static: the construct has a static member.
            Assert.False(PushApartRules.MayPushConstruct(anyMemberStatic: true, isPlayerRescue: false));
        }

        [Fact]
        public void Ship_or_rover_with_no_static_member_may_be_pushed()
        {
            Assert.True(PushApartRules.MayPushConstruct(anyMemberStatic: false, isPlayerRescue: false));
        }

        [Fact]
        public void Drill_arm_on_a_rover_working_in_rock_never_moves_or_stations_the_rover()
        {
            // No station anywhere, but the grid in the rock is the moving side of a piston or rotor.
            Assert.False(PushApartRules.MayPushForTerrainContact(anyMemberStatic: false, contactGridIsMovingPart: true));
        }

        [Fact]
        public void Rig_docked_to_a_station_by_connector_is_never_pushed()
        {
            // The connector puts the station in the rig's physical group, so it has a static member.
            Assert.False(PushApartRules.MayPushForTerrainContact(anyMemberStatic: true, contactGridIsMovingPart: false));
        }

        [Fact]
        public void Vehicle_body_in_the_rock_may_still_be_freed()
        {
            Assert.True(PushApartRules.MayPushForTerrainContact(anyMemberStatic: false, contactGridIsMovingPart: false));
        }

        [Fact]
        public void Player_rescue_keeps_its_own_station_rules()
        {
            Assert.True(PushApartRules.MayPushConstruct(anyMemberStatic: true, isPlayerRescue: true));
        }
    }

    public class TerrainContactFixTests
    {
        [Fact]
        public void Ceiling_contact_in_a_tunnel_is_left_alone_whenever_it_was_dug()
        {
            // Rock 1 m above the contact point: a ceiling, even for a big ship outside with only its nose in an old tunnel.
            Assert.False(PushApartRules.ContactFixMayRedirect(rockAboveContact: true));
        }

        [Fact]
        public void Open_terrain_contact_may_be_turned_outward()
        {
            Assert.True(PushApartRules.ContactFixMayRedirect(rockAboveContact: false));
        }

        [Fact]
        public void Only_a_centre_in_undug_rock_counts_as_sunk()
        {
            Assert.True(PushApartRules.IsSubmergedForContactFix(TerrainBurial.Buried));
            Assert.False(PushApartRules.IsSubmergedForContactFix(TerrainBurial.InDugSpace));
            Assert.False(PushApartRules.IsSubmergedForContactFix(TerrainBurial.BuriedUnderDigging));
            Assert.False(PushApartRules.IsSubmergedForContactFix(TerrainBurial.AboveSurface));
        }
    }

    public class FeatureGateTests
    {
        [Fact]
        public void Master_switch_off_stops_push_apart_contact_fix_and_armor()
        {
            Assert.False(FeatureGates.PushApart(master: false, defender: true, pushApart: true));
            Assert.False(FeatureGates.TerrainContactFix(false, true, true));
            Assert.False(FeatureGates.ArmorShielding(false, true, true));
        }

        [Fact]
        public void Grid_defender_off_stops_push_apart_contact_fix_and_armor()
        {
            Assert.False(FeatureGates.PushApart(master: true, defender: false, pushApart: true));
            Assert.False(FeatureGates.TerrainContactFix(true, false, true));
            Assert.False(FeatureGates.ArmorShielding(true, false, true));
        }

        [Fact]
        public void Each_feature_runs_only_with_all_its_switches_on()
        {
            Assert.True(FeatureGates.PushApart(true, true, true));
            Assert.True(FeatureGates.TerrainContactFix(true, true, true));
            Assert.True(FeatureGates.ArmorShielding(true, true, true));
            Assert.False(FeatureGates.PushApart(true, true, false));
            Assert.False(FeatureGates.TerrainContactFix(true, true, false));
            Assert.False(FeatureGates.ArmorShielding(true, true, false));
        }

        [Fact]
        public void Crater_suppression_follows_its_own_switch_and_the_master_switch()
        {
            Assert.True(FeatureGates.CutoutSuppression(master: true, suppress: true));
            Assert.False(FeatureGates.CutoutSuppression(true, false));
            Assert.False(FeatureGates.CutoutSuppression(false, true));
        }
    }

    public class PushApartGiveUpTests
    {
        [Fact]
        public void Nudge_that_would_end_in_rock_is_skipped()
        {
            Assert.False(PushApartRules.MayNudgeTo(liftToSurface: false, endPointInRock: true));
            Assert.True(PushApartRules.MayNudgeTo(liftToSurface: false, endPointInRock: false));
        }

        [Fact]
        public void Lift_to_the_surface_is_not_blocked_by_rock_on_the_way()
        {
            Assert.True(PushApartRules.MayNudgeTo(liftToSurface: true, endPointInRock: true));
        }

        [Theory]
        [InlineData(25, 600UL)]
        [InlineData(180, 720UL)]
        [InlineData(0, 600UL)]
        public void Stood_down_grid_is_released_only_after_it_stops_asking_for_a_while(int threshold, ulong expected)
        {
            // Requests come every threshold frames while it is stuck, so release must be longer than that.
            Assert.Equal(expected, PushApartRules.StandDownReleaseFrames(threshold));
            Assert.True(PushApartRules.StandDownReleaseFrames(threshold) > (ulong)threshold);
        }
    }

    public class ContactPenetrationTests
    {
        // One frame: three contact points arrive one callback at a time, the deepest in the middle
        [Fact]
        public void Deepest_contact_of_a_frame_is_kept_whatever_the_order()
        {
            float stored = PushApartRules.DeepestThisFrame(sameFrame: false, storedDistance: 0f, contactDistance: -0.02f);
            stored = PushApartRules.DeepestThisFrame(true, stored, -0.35f);
            stored = PushApartRules.DeepestThisFrame(true, stored, -0.01f);
            Assert.Equal(-0.35f, stored);
            Assert.True(PushApartRules.IsEmbeddedInRock(TerrainBurial.Buried, -stored));
        }

        [Fact]
        public void A_new_frame_starts_over()
        {
            float stored = PushApartRules.DeepestThisFrame(false, -0.35f, -0.02f);
            Assert.Equal(-0.02f, stored);
            Assert.False(PushApartRules.IsEmbeddedInRock(TerrainBurial.Buried, -stored));
        }
    }
}
