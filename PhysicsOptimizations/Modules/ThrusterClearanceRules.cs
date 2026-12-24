namespace PhysicsOptimizer.Modules
{
    public enum ConstructLink { External, GearLockedForeign, Own }

    public enum ThrusterFlameAction { None, VanillaRate, Vaporize }

    /// <summary>
    /// Construct-link and flame-damage decisions for Thruster Clearance, kept free of game types for unit testing.
    /// </summary>
    public static class ThrusterClearanceRules
    {
        public static ConstructLink ClassifyConstructLink(
            bool sameGrid,
            bool samePhysicalGroup,
            bool sameMechanicalGroup,
            bool sameLogicalGroup,
            bool sharesOwner)
        {
            if (sameGrid) return ConstructLink.Own;
            if (!samePhysicalGroup) return ConstructLink.External;
            if (sameMechanicalGroup || sameLogicalGroup) return ConstructLink.Own;
            return sharesOwner ? ConstructLink.Own : ConstructLink.GearLockedForeign;
        }

        public static bool IsSameOwnerOrFaction(
            long thrusterOwnerId,
            long thrusterFactionId,
            long otherOwnerId,
            long otherFactionId)
        {
            if (thrusterOwnerId == 0) return false;
            if (otherOwnerId == thrusterOwnerId) return true;
            return thrusterFactionId != 0 && otherOwnerId != 0 && otherFactionId == thrusterFactionId;
        }

        public static ThrusterFlameAction GetFlameDamageAction(ConstructLink link, bool optimizedMode, bool inVaporizeZone)
        {
            if (link == ConstructLink.Own)
                return optimizedMode && inVaporizeZone ? ThrusterFlameAction.Vaporize : ThrusterFlameAction.VanillaRate;
            return (!optimizedMode || link == ConstructLink.GearLockedForeign)
                ? ThrusterFlameAction.VanillaRate
                : ThrusterFlameAction.None;
        }

        /// <summary>
        /// How far past its dummy a flame burns: the far end of the capsule in MyThrust.GetDamageCapsuleLine.
        /// thrustLength is MyThrust.ThrustLengthRand (0 when idle, which leaves only the capsule's radius).
        /// </summary>
        public static float GetFlameReach(float thrustLength, float radius, float damageLengthScale)
        {
            if (radius <= 0f || damageLengthScale <= 0f) return 0f;
            float half = thrustLength * radius * 0.5f * damageLengthScale;
            float line = half > radius ? 2f * half - radius : half;
            return line + radius * damageLengthScale;
        }

        /// <summary>The part of the flame nearest the nozzle, where Optimized mode vaporizes the ship's own blocks.</summary>
        public static float GetVaporizeReach(float radius, float damageLengthScale, float flameReach)
        {
            float reach = radius * damageLengthScale * 2.5f;
            return reach < flameReach ? reach : flameReach;
        }

        /// <summary>
        /// Rays start half a cell inside the thruster. Many flame dummies sit up to 0.1 m past the block, inside
        /// whatever touches the nozzle, and a Havok ray never hits a shape it starts in.
        /// </summary>
        public static float GetRayBackoff(float gridSize) => gridSize * 0.5f;

        /// <summary>Vanilla: small-grid thrusters cannot burn blocks with a deformation ratio of 0.25 or less.</summary>
        public static bool CanBurn(bool largeGridThruster, float blockDeformationRatio) =>
            largeGridThruster || blockDeformationRatio > 0.25f;
    }
}
