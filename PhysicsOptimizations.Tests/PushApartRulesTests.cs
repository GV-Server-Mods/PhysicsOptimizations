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
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -30.0, asteroidDugSpace: false));
        }

        [Fact]
        public void Base_dug_into_a_pit_is_in_dug_space()
        {
            var burial = PushApartRules.Classify(true, -4.0, centerInRock: false, airAboveCenter: false);

            Assert.Equal(TerrainBurial.InDugSpace, burial);
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -4.0, asteroidDugSpace: false));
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
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -40.0, asteroidDugSpace: false));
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
            Assert.Equal(altDiff >= 0.0, PushApartRules.AllowsStationOnGiveUp(burial, altDiff, asteroidDugSpace: false));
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
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -0.6, asteroidDugSpace: false));
            Assert.True(PushApartRules.AllowsStationOnGiveUp(TerrainBurial.Buried, -3.0, asteroidDugSpace: false));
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
            // No station anywhere, but the grid in the rock is the moving side of a piston carrying a drill.
            Assert.True(PushApartRules.IsToolMovingPart(isMovingPart: true, isMainGrid: false, toolInBranch: true));
            Assert.False(PushApartRules.MayPushForTerrainContact(anyMemberStatic: false, contactGridIsToolMovingPart: true));
        }

        [Fact]
        public void Rig_docked_to_a_station_by_connector_is_never_pushed()
        {
            // The connector puts the station in the rig's physical group, so it has a static member.
            Assert.False(PushApartRules.MayPushForTerrainContact(anyMemberStatic: true, contactGridIsToolMovingPart: false));
        }

        [Fact]
        public void Vehicle_body_in_the_rock_may_still_be_freed()
        {
            Assert.True(PushApartRules.MayPushForTerrainContact(anyMemberStatic: false, contactGridIsToolMovingPart: false));
        }

        [Fact]
        public void Trailer_on_a_hinge_or_a_mech_leg_is_rescued_again()
        {
            // Moving side of a hinge with no tool on it or further out
            bool exempt = PushApartRules.IsToolMovingPart(isMovingPart: true, isMainGrid: false, toolInBranch: false);
            Assert.False(exempt);
            Assert.True(PushApartRules.MayPushForTerrainContact(anyMemberStatic: false, contactGridIsToolMovingPart: exempt));
        }

        [Fact]
        public void Piston_segment_whose_drill_is_further_out_is_exempt()
        {
            // Piston, then hinge, then drill head: the bare piston segment in the rock still belongs to the drill arm
            Assert.True(PushApartRules.IsToolMovingPart(isMovingPart: true, isMainGrid: false, toolInBranch: true));
        }

        [Fact]
        public void Drill_head_on_a_reversed_joint_is_exempt()
        {
            // The drill grid carries the hinge base, the hinge head sits on the arm: still one drill arm
            Assert.True(PushApartRules.IsToolMovingPart(isMovingPart: true, isMainGrid: false, toolInBranch: true));
        }

        [Fact]
        public void Bare_arm_segment_behind_a_reversed_middle_joint_still_belongs_to_the_drill_arm()
        {
            // main - piston - segment A - (hinge mounted head-first) - segment B with the drill: A in rock is exempt
            Assert.True(PushApartRules.IsToolMovingPart(isMovingPart: true, isMainGrid: false, toolInBranch: true));
            Assert.False(PushApartRules.MayPushForTerrainContact(anyMemberStatic: false, contactGridIsToolMovingPart: true));
        }

        [Fact]
        public void Chassis_on_an_upside_down_rotor_is_the_vehicle_not_a_moving_part()
        {
            // Rotor base on a small grid, rotor head on the chassis: the chassis holds a head block but is the main grid
            bool exempt = PushApartRules.IsToolMovingPart(isMovingPart: true, isMainGrid: true, toolInBranch: true);
            Assert.False(exempt);
            Assert.True(PushApartRules.MayPushForTerrainContact(false, exempt));
        }

        [Fact]
        public void Grid_with_no_joint_head_is_not_a_moving_part()
        {
            Assert.False(PushApartRules.IsToolMovingPart(isMovingPart: false, isMainGrid: false, toolInBranch: true));
        }

        [Theory]
        [InlineData("LargeBlockDrill", true)]
        [InlineData("GVK_SmallShipGrinder", true)]
        [InlineData("GVK_LargeShipWelderReskin", true)]
        [InlineData("LaserMultitool_Beam", true)]
        [InlineData("GVK_LargeSalvageBeamTurret", true)]
        [InlineData("LargeHingeHead", false)]
        [InlineData("LargeBlockArmorBlock", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Tool_blocks_are_known_by_name_too(string subtype, bool isTool)
        {
            // ToolCore tools are conveyor sorters, so the vanilla tool type alone would miss them
            Assert.Equal(isTool, PushApartRules.IsToolSubtype(subtype));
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
            // Contact 6 m under the original surface: dug ground from any session, and rock 1 m above it is a ceiling
            bool checks = PushApartRules.ContactFixChecksCeiling(regionDugThisSession: false, contactAltDiff: -6.0);
            Assert.True(checks);
            Assert.False(PushApartRules.ContactFixMayRedirect(checks, rockAboveContact: true));
        }

        [Fact]
        public void Fresh_overhang_dug_this_session_is_checked_even_near_the_surface()
        {
            bool checks = PushApartRules.ContactFixChecksCeiling(regionDugThisSession: true, contactAltDiff: -0.2);
            Assert.True(checks);
            Assert.False(PushApartRules.ContactFixMayRedirect(checks, rockAboveContact: true));
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-0.5)]   // hull half a metre into a hillside
        [InlineData(2.0)]
        public void Untouched_hillside_is_never_checked_and_turns_as_on_master(double contactAltDiff)
        {
            // On a steep slope the point 1 m above the contact can be inside the hill: never read there
            bool checks = PushApartRules.ContactFixChecksCeiling(regionDugThisSession: false, contactAltDiff);
            Assert.False(checks);
            Assert.True(PushApartRules.ContactFixMayRedirect(checks, rockAboveContact: true));
        }

        [Theory]
        [InlineData(100UL, 100UL, true)]
        [InlineData(100UL, 129UL, true)]
        [InlineData(100UL, 130UL, false)]   // half a second later the cell is read again (a ceiling dug meanwhile counts)
        [InlineData(200UL, 100UL, false)]   // frame counter reset with a new session
        public void Ceiling_answer_is_reused_for_half_a_second_per_contact_cell(ulong entryFrame, ulong now, bool reused)
        {
            Assert.Equal(reused, PushApartRules.CeilingCacheValid(entryFrame, now));
        }

        [Fact]
        public void Open_dug_terrain_contact_may_be_turned_outward()
        {
            Assert.True(PushApartRules.ContactFixMayRedirect(checksCeiling: true, rockAboveContact: false));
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
        public void Master_switch_off_stops_the_detach_refresh_on_a_server_that_never_masked_a_subgrid()
        {
            // Broken config at startup or !phys toggle all before any mask: detaches stay vanilla
            Assert.False(FeatureGates.SubgridDetachRefresh(master: false, physics: true, stabilizer: true, stabilization: true, mask: true, anyMaskApplied: false));
            Assert.False(FeatureGates.SubgridDetachRefresh(true, physics: false, true, true, true, false));
            Assert.True(FeatureGates.SubgridDetachRefresh(true, true, true, true, true, false));
        }

        [Fact]
        public void Masked_subgrids_still_get_their_groups_cleared_after_the_switch_goes_off()
        {
            // Masks stay on the grids, so a detached part would keep passing through its old grid
            Assert.True(FeatureGates.SubgridDetachRefresh(master: false, physics: false, stabilizer: false, stabilization: false, mask: false, anyMaskApplied: true));
        }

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
        public void Nudge_from_open_air_that_would_end_in_rock_is_skipped()
        {
            Assert.False(PushApartRules.MayNudgeTo(liftToSurface: false, startInRock: false, endInRock: true, endBuried: false));
            Assert.True(PushApartRules.MayNudgeTo(liftToSurface: false, startInRock: false, endInRock: false, endBuried: false));
        }

        [Fact]
        public void Nudge_from_rock_may_end_in_rock_but_never_buried_under_undug_rock()
        {
            Assert.True(PushApartRules.MayNudgeTo(liftToSurface: false, startInRock: true, endInRock: true, endBuried: false));
            Assert.False(PushApartRules.MayNudgeTo(liftToSurface: false, startInRock: true, endInRock: true, endBuried: true));
        }

        [Fact]
        public void Lift_to_the_surface_is_not_blocked_by_rock_on_the_way()
        {
            Assert.True(PushApartRules.MayNudgeTo(liftToSurface: true, startInRock: true, endInRock: true, endBuried: true));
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

    public class BurialColumnTests
    {
        [Theory]
        [InlineData(1.5, 2)]    // shallow trench: reads 0.5 and 1.0 m above the centre (was none)
        [InlineData(2.0, 3)]    // 0.5, 1.0, 1.5
        [InlineData(1.0, 1)]
        [InlineData(0.9, 0)]    // within a metre of the surface: no reads
        [InlineData(4.5, 8)]    // 0.5 .. 4.0
        [InlineData(10.5, 11)]  // then 6, 8, 10
        public void Shallow_columns_are_read_every_half_metre(double length, int expected)
        {
            int count = PushApartRules.ColumnSampleCount(length);
            Assert.Equal(expected, count);
            for (int i = 0; i < count; i++)
                Assert.True(PushApartRules.ColumnSampleDistance(i) <= length - 0.5 + 1e-9);
        }

        [Fact]
        public void Grid_clipped_into_a_1_5m_trench_floor_is_not_buried()
        {
            // A read above the centre finds the trench's open air: rock with air above it, never lifted
            Assert.True(PushApartRules.ColumnSampleCount(1.5) > 0);
            var burial = PushApartRules.Classify(true, -1.5, centerInRock: true, airAboveCenter: true);
            Assert.False(PushApartRules.AllowsSurfaceLift(burial));
            Assert.False(PushApartRules.AllowsStationOnGiveUp(burial, -1.5, asteroidDugSpace: false));
        }

        [Fact]
        public void Columns_deeper_than_128m_are_not_read()
        {
            Assert.True(PushApartRules.ColumnTooDeepToCheck(130.0));
            Assert.False(PushApartRules.ColumnTooDeepToCheck(128.0));
            Assert.Equal(69, PushApartRules.ColumnSampleCount(128.0));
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
        public void Escape_normal_comes_from_the_deepest_contact_not_the_last()
        {
            // Wedged 0.30 m into a wall (normal sideways), then resting on the floor (0.00 m, normal up) later in the frame
            float stored = PushApartRules.DeepestThisFrame(false, 0f, -0.30f);
            Assert.True(PushApartRules.IsDeepestContact(stored, -0.30f));       // wall normal kept
            stored = PushApartRules.DeepestThisFrame(true, stored, 0f);
            Assert.False(PushApartRules.IsDeepestContact(stored, 0f));          // floor normal ignored
        }

        [Fact]
        public void A_new_frame_starts_over()
        {
            float stored = PushApartRules.DeepestThisFrame(false, -0.35f, -0.02f);
            Assert.Equal(-0.02f, stored);
            Assert.False(PushApartRules.IsEmbeddedInRock(TerrainBurial.Buried, -stored));
        }
    }

    /// <summary>
    /// Whole push-apart rounds for one grid, combining the rules in the order GridDefender.TryPushApart applies them
    /// to a terrain contact: attempt cap (station or stand down), resting guard, then where the nudge may end.
    /// Depths are metres of the grid centre into rock along the escape direction (negative is open air).
    /// </summary>
    public class PushApartScenarioTests
    {
        private enum Outcome { Resting, Nudged, Lifted, SkippedEndInRock, Stationed, StoodDown }

        // Default nudge steps: PushApartDistance 0.5 m, escalated per attempt, capped at PushApartMaxNudgeDistance 2 m
        private static readonly double[] DefaultSteps = { 0.5, 1.0, 1.5 };
        private const int MaxAttempts = 3;
        private const float EmbeddedDepth = 0.20f;

        private static Outcome Round(int attempts, TerrainBurial burial, double altDiff, float penetration,
            bool startInRock, bool endInRock, bool endBuried, bool stationOnGiveUp = true, bool asteroidDugSpace = false)
        {
            if (attempts >= MaxAttempts)
                return stationOnGiveUp && PushApartRules.AllowsStationOnGiveUp(burial, altDiff, asteroidDugSpace) ? Outcome.Stationed : Outcome.StoodDown;

            bool embedded = PushApartRules.IsEmbeddedInRock(burial, penetration);
            bool lift = PushApartRules.AllowsSurfaceLift(burial);
            if (penetration < EmbeddedDepth && !embedded) return Outcome.Resting;
            if (!PushApartRules.MayNudgeTo(lift, startInRock, !lift && endInRock, endBuried)) return Outcome.SkippedEndInRock;
            return lift ? Outcome.Lifted : Outcome.Nudged;
        }

        /// <summary>Runs rounds until freed (centre in open air) or given up; terrain is classified afresh each round.</summary>
        private static System.Collections.Generic.List<Outcome> Run(double depth, bool hasPlanet, double altDiff,
            bool airAbove, float penetration, System.Func<double, bool> buriedAt)
        {
            var log = new System.Collections.Generic.List<Outcome>();
            for (int attempts = 0; attempts <= MaxAttempts; attempts++)
            {
                bool inRock = depth > 0;
                var burial = PushApartRules.Classify(hasPlanet, altDiff, inRock, airAbove);
                double end = attempts < DefaultSteps.Length ? depth - DefaultSteps[attempts] : depth;
                var outcome = Round(attempts, burial, altDiff, inRock ? penetration : 0f, inRock, end > 0, end > 0 && buriedAt(end));
                log.Add(outcome);
                if (outcome == Outcome.Nudged || outcome == Outcome.Lifted) depth = end;
                if (depth <= 0 || outcome == Outcome.Stationed || outcome == Outcome.StoodDown || outcome == Outcome.Resting) break;
            }
            return log;
        }

        [Fact]
        public void Grid_clipped_3m_into_a_mine_wall_is_walked_out_and_never_lifted()
        {
            // Tunnel 40 m under the original surface; air above the centre the whole way out
            var log = Run(depth: 2.5, hasPlanet: true, altDiff: -40.0, airAbove: true, penetration: 0.4f, buriedAt: _ => false);
            Assert.Equal(new[] { Outcome.Nudged, Outcome.Nudged, Outcome.Nudged }, log);
            Assert.DoesNotContain(Outcome.Lifted, log);
        }

        [Fact]
        public void Mine_wall_nudge_that_would_end_buried_under_undug_rock_is_skipped_then_stands_down()
        {
            var log = Run(depth: 2.5, hasPlanet: true, altDiff: -40.0, airAbove: true, penetration: 0.4f, buriedAt: _ => true);
            Assert.Equal(new[] { Outcome.SkippedEndInRock, Outcome.SkippedEndInRock, Outcome.SkippedEndInRock, Outcome.StoodDown }, log);
        }

        [Fact]
        public void Grid_2_5m_into_an_asteroid_is_nudged_free_not_stationed_where_it_sits()
        {
            // Asteroids have no planet: the grid counts as at the surface and needs real penetration to be pushed
            var log = Run(depth: 2.5, hasPlanet: false, altDiff: 0.0, airAbove: false, penetration: 0.4f, buriedAt: _ => false);
            Assert.Equal(new[] { Outcome.Nudged, Outcome.Nudged, Outcome.Nudged }, log);
        }

        [Fact]
        public void Grid_too_deep_in_an_asteroid_is_stationed_after_three_nudges_as_before()
        {
            var log = Run(depth: 6.0, hasPlanet: false, altDiff: 0.0, airAbove: false, penetration: 0.4f, buriedAt: _ => false);
            Assert.Equal(new[] { Outcome.Nudged, Outcome.Nudged, Outcome.Nudged, Outcome.Stationed }, log);
        }

        [Fact]
        public void Ship_wedged_in_a_dug_asteroid_tunnel_is_stood_down_not_stationed()
        {
            // No planet: counts as surface. Centre in open air, rock on four sides (walls, floor, ceiling), open both ends
            var burial = PushApartRules.Classify(hasPlanet: false, 0.0, centerInRock: false, airAboveCenter: false);
            bool dugSpace = PushApartRules.IsAsteroidDugSpace(centerInRock: false, directionsWithRock: 4);
            Assert.True(dugSpace);
            for (int attempts = 0; attempts < MaxAttempts; attempts++)
                Assert.Equal(Outcome.SkippedEndInRock, Round(attempts, burial, 0.0, 0.3f, startInRock: false, endInRock: true, endBuried: false, asteroidDugSpace: dugSpace));
            Assert.Equal(Outcome.StoodDown, Round(MaxAttempts, burial, 0.0, 0.3f, false, true, false, asteroidDugSpace: dugSpace));
        }

        [Fact]
        public void Ship_stuck_on_the_outside_of_an_asteroid_is_still_stationed_as_before()
        {
            // Rock only below it: not a cave
            bool dugSpace = PushApartRules.IsAsteroidDugSpace(centerInRock: false, directionsWithRock: 1);
            Assert.False(dugSpace);
            Assert.Equal(Outcome.Stationed, Round(MaxAttempts, TerrainBurial.AboveSurface, 0.0, 0.3f, false, true, false, asteroidDugSpace: dugSpace));
        }

        [Fact]
        public void Grid_clipped_into_an_asteroid_is_not_a_cave_even_with_rock_all_round()
        {
            Assert.False(PushApartRules.IsAsteroidDugSpace(centerInRock: true, directionsWithRock: 6));
        }

        [Theory]
        [InlineData(5.0, 17.5)]
        [InlineData(0.0, 10.0)]
        [InlineData(200.0, 100.0)]
        public void Cave_check_looks_past_the_hull_and_stops_at_100m(double radius, double reach)
        {
            Assert.Equal(reach, PushApartRules.EnclosureReachMeters(radius), 3);
        }

        [Fact]
        public void Ship_in_a_tunnel_never_pushed_into_the_wall_and_never_stationed()
        {
            // Centre in open air 20 m under the surface, pressed against the wall: every nudge would end in rock
            var burial = PushApartRules.Classify(true, -20.0, centerInRock: false, airAboveCenter: false);
            Assert.Equal(TerrainBurial.InDugSpace, burial);
            for (int attempts = 0; attempts < MaxAttempts; attempts++)
                Assert.Equal(Outcome.SkippedEndInRock, Round(attempts, burial, -20.0, 0.3f, startInRock: false, endInRock: true, endBuried: false));
            Assert.Equal(Outcome.StoodDown, Round(MaxAttempts, burial, -20.0, 0.3f, false, true, false));
        }

        [Fact]
        public void Grid_buried_in_undug_rock_is_lifted_and_rock_on_the_way_does_not_stop_it()
        {
            var log = Run(depth: 8.0, hasPlanet: true, altDiff: -8.0, airAbove: false, penetration: 0.15f, buriedAt: _ => true);
            Assert.Equal(Outcome.Lifted, log[0]);
        }

        [Fact]
        public void Arch_over_a_rock_hump_with_no_real_contact_rests()
        {
            var log = Run(depth: 0.5, hasPlanet: true, altDiff: -3.0, airAbove: true, penetration: 0.02f, buriedAt: _ => false);
            Assert.Equal(new[] { Outcome.Resting }, log);
        }
    }
}
