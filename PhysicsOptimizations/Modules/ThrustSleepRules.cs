namespace PhysicsOptimizer.Modules
{
    /// <summary>What the sleep check knows about a grid before it asks the physics world what holds it up.</summary>
    public struct SleepFacts
    {
        public bool Piloted;
        /// <summary>Faster than the sleep limits.</summary>
        public bool Moving;
        public bool InGravity;
        /// <summary>Wheels and the handbrake on.</summary>
        public bool ParkedRover;
        public bool GearLocked;
        /// <summary>A locked landing gear holds another ship that is not a station.</summary>
        public bool GearOnShip;
        /// <summary>A working thruster has an override set above <see cref="ThrustSleepRules.DrivenOverride"/>.</summary>
        public bool Driven;
        /// <summary>Upward thrust over weight: 0 for idle thrusters, 1 or more for a craft its thrusters carry.</summary>
        public float LiftShare;
        /// <summary>Partly under Water Mod water.</summary>
        public bool Afloat;
    }

    /// <summary>
    /// Game-free rule for which grids in gravity may sleep while they have thrusters (GVK-Settings#990). Dampeners
    /// counter gravity even on a craft standing on its wheels, so the rule weighs how much of the craft the thrusters
    /// carry rather than whether they fire.
    /// </summary>
    public static class ThrustSleepRules
    {
        /// <summary>An override below this is no push. MES sets 0.0001 to keep dampeners off a thruster it steers with.</summary>
        public const float DrivenOverride = 0.01f;

        /// <summary>Thrusters carrying no more of the weight than this are idle. A forward and back thruster holding a
        /// truck on a slope lifts sin² of the slope: 3% at 10 degrees, 10% at 18.</summary>
        public const float IdleLiftShare = 0.10f;

        /// <summary>With the switch on, thrusters carrying this much of the weight or more hold the craft in the air:
        /// the ground must carry at least a tenth of it.</summary>
        public const float HeldUpMaxLiftShare = 0.9f;

        /// <summary>
        /// What keeps the grid awake, or None if it may sleep once the support check finds ground or a station under it.
        /// </summary>
        /// <param name="thrustSleep">The switch that lets a standing craft sleep while its thrusters fire.</param>
        public static AwakeReason Verdict(SleepFacts f, bool thrustSleep)
        {
            if (f.Piloted) return AwakeReason.Piloted;
            if (f.Moving) return AwakeReason.Moving;
            if (!f.InGravity || f.ParkedRover) return AwakeReason.None;
            if (f.GearLocked) return f.GearOnShip ? AwakeReason.LockedToShip : AwakeReason.None;
            if (f.Driven) return AwakeReason.ThrustOverride;
            if (!(f.LiftShare > IdleLiftShare)) return AwakeReason.None;
            if (!thrustSleep) return AwakeReason.ThrustInGravity;
            if (f.Afloat) return AwakeReason.AfloatWithThrust;
            return f.LiftShare >= HeldUpMaxLiftShare ? AwakeReason.ThrustInGravity : AwakeReason.None;
        }

        /// <summary>Only the switch lets thrusters fire on a sleeping craft: without it the support check is the old one.</summary>
        public static bool SleepsOnThrust(SleepFacts f, bool thrustSleep) =>
            thrustSleep && Verdict(f, true) == AwakeReason.None && f.InGravity && !f.ParkedRover && !f.GearLocked && f.LiftShare > IdleLiftShare;

        /// <summary>Upward thrust over weight. No weight (no mass or no gravity) counts as carried, which keeps the craft awake.</summary>
        public static float LiftShare(float upwardNewtons, float massKg, float gravity)
        {
            float weight = massKg * gravity;
            if (!(weight > 0f)) return upwardNewtons > 0f ? float.MaxValue : 0f;
            return upwardNewtons / weight;
        }
    }
}
