using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class ThrustSleepRulesTests
    {
        // A small-grid truck of about 25 t in 1 g, one small atmospheric thruster (96 kN) each way
        private const float TruckMass = 25000f;
        private const float G = 9.81f;
        private const float SmallAtmo = 96000f;

        private static SleepFacts Standing(float liftShare) => new SleepFacts { InGravity = true, LiftShare = liftShare };

        [Fact]
        public void Idle_thrusters_do_not_keep_a_craft_awake()
        {
            Assert.Equal(AwakeReason.None, ThrustSleepRules.Verdict(Standing(0f), false));
            Assert.False(ThrustSleepRules.SleepsOnThrust(Standing(0f), true));
        }

        /// <summary>Dampeners push up the slope with m g sin(slope), capped at the thruster's force; that lifts sin(slope) of it.</summary>
        private static float SlopeLift(double degrees)
        {
            double slope = degrees * System.Math.PI / 180;
            double push = System.Math.Min(SmallAtmo, TruckMass * G * System.Math.Sin(slope));
            return ThrustSleepRules.LiftShare((float)(push * System.Math.Sin(slope)), TruckMass, G);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(10)]
        [InlineData(15)]
        public void A_forward_and_back_thruster_holding_a_truck_on_a_slope_is_idle(double degrees)
        {
            Assert.True(SlopeLift(degrees) < ThrustSleepRules.IdleLiftShare);
            Assert.Equal(AwakeReason.None, ThrustSleepRules.Verdict(Standing(SlopeLift(degrees)), false));
        }

        [Fact]
        public void On_a_steep_slope_a_forward_and_back_truck_needs_the_switch()
        {
            Assert.Equal(AwakeReason.ThrustInGravity, ThrustSleepRules.Verdict(Standing(SlopeLift(20)), false));
            Assert.Equal(AwakeReason.None, ThrustSleepRules.Verdict(Standing(SlopeLift(20)), true));
        }

        [Fact]
        public void Firing_but_standing_needs_the_switch()
        {
            // Dampeners run the up thruster flat out against gravity while the wheels carry the rest
            float lift = ThrustSleepRules.LiftShare(SmallAtmo, TruckMass, G);
            Assert.InRange(lift, 0.3f, 0.5f);
            Assert.Equal(AwakeReason.ThrustInGravity, ThrustSleepRules.Verdict(Standing(lift), false));
            Assert.Equal(AwakeReason.None, ThrustSleepRules.Verdict(Standing(lift), true));
            Assert.True(ThrustSleepRules.SleepsOnThrust(Standing(lift), true));
            Assert.False(ThrustSleepRules.SleepsOnThrust(Standing(lift), false));
        }

        [Fact]
        public void Hovering_stays_awake()
        {
            float lift = ThrustSleepRules.LiftShare(TruckMass * G, TruckMass, G);
            Assert.Equal(AwakeReason.ThrustInGravity, ThrustSleepRules.Verdict(Standing(lift), true));
            Assert.Equal(AwakeReason.ThrustInGravity, ThrustSleepRules.Verdict(Standing(ThrustSleepRules.HeldUpMaxLiftShare), true));
        }

        [Fact]
        public void Climbing_stays_awake()
        {
            var climbing = new SleepFacts { InGravity = true, Moving = true, LiftShare = 1.3f };
            Assert.Equal(AwakeReason.Moving, ThrustSleepRules.Verdict(climbing, true));
            // Pushing up harder than its weight but not yet moving
            Assert.Equal(AwakeReason.ThrustInGravity, ThrustSleepRules.Verdict(Standing(1.3f), true));
        }

        [Fact]
        public void Afloat_with_thrusters_stays_awake()
        {
            var boat = new SleepFacts { InGravity = true, LiftShare = 0.4f, Afloat = true };
            Assert.Equal(AwakeReason.AfloatWithThrust, ThrustSleepRules.Verdict(boat, true));
            Assert.False(ThrustSleepRules.SleepsOnThrust(boat, true));
        }

        [Fact]
        public void Gear_on_a_moving_ship_stays_awake()
        {
            var docked = new SleepFacts { InGravity = true, GearLocked = true, GearOnShip = true, LiftShare = 0.4f };
            Assert.Equal(AwakeReason.LockedToShip, ThrustSleepRules.Verdict(docked, false));
            Assert.Equal(AwakeReason.LockedToShip, ThrustSleepRules.Verdict(docked, true));
        }

        [Fact]
        public void Gear_on_a_station_may_sleep()
        {
            var parked = new SleepFacts { InGravity = true, GearLocked = true, LiftShare = 0.4f };
            Assert.Equal(AwakeReason.None, ThrustSleepRules.Verdict(parked, false));
            Assert.False(ThrustSleepRules.SleepsOnThrust(parked, true));
        }

        [Fact]
        public void A_thrust_override_keeps_it_awake()
        {
            var driven = new SleepFacts { InGravity = true, Driven = true };
            Assert.Equal(AwakeReason.ThrustOverride, ThrustSleepRules.Verdict(driven, true));
            Assert.Equal(AwakeReason.ThrustOverride, ThrustSleepRules.Verdict(driven, false));
        }

        [Fact]
        public void Moving_is_told_before_thrust()
        {
            var underWay = new SleepFacts { InGravity = true, Moving = true, Driven = true, LiftShare = 0.4f };
            Assert.Equal(AwakeReason.Moving, ThrustSleepRules.Verdict(underWay, false));
            var piloted = new SleepFacts { Piloted = true, Moving = true, InGravity = true };
            Assert.Equal(AwakeReason.Piloted, ThrustSleepRules.Verdict(piloted, false));
        }

        [Fact]
        public void Without_gravity_or_with_the_handbrake_thrust_does_not_matter()
        {
            Assert.Equal(AwakeReason.None, ThrustSleepRules.Verdict(new SleepFacts { LiftShare = 2f, Driven = true }, false));
            Assert.Equal(AwakeReason.None, ThrustSleepRules.Verdict(new SleepFacts { InGravity = true, ParkedRover = true, LiftShare = 0.4f }, false));
        }

        [Fact]
        public void No_weight_counts_as_carried()
        {
            Assert.Equal(float.MaxValue, ThrustSleepRules.LiftShare(10f, 0f, G));
            Assert.Equal(0f, ThrustSleepRules.LiftShare(0f, 0f, G));
            Assert.True(ThrustSleepRules.LiftShare(-500f, TruckMass, G) < 0f);
        }

        [Fact]
        public void Every_new_reason_has_words()
        {
            foreach (var reason in new[] { AwakeReason.ThrustInGravity, AwakeReason.LockedToShip, AwakeReason.ThrustOverride, AwakeReason.AfloatWithThrust })
            {
                Assert.NotEqual(reason.ToString(), SleepContactRules.Describe(reason));
            }
        }
    }
}
