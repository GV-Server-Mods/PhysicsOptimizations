namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// Own is the thruster's grid and its rotor, piston and hinge parts. OwnAttached is a connector-docked grid, or a
    /// grid of the same owner or faction held by landing gear.
    /// </summary>
    public enum ConstructLink { External, GearLockedForeign, OwnAttached, Own }

    public enum ThrusterFlameAction { None, VanillaRate, Vaporize }

    /// <summary>How far past its dummy one flame acts, per kind of target.</summary>
    public readonly struct FlameReaches(float thrustLengthRand, float currentStrength, float flameLengthScale, float radius, float damageLengthScale)
    {
        /// <summary>The vanilla flame, random flicker included: burning and characters.</summary>
        public readonly float Burn = ThrusterClearanceRules.GetFlameReach(thrustLengthRand, radius, damageLengthScale);

        /// <summary>The longest flame at the current thrust: vaporizing attached grids.</summary>
        public readonly float Attached = ThrusterClearanceRules.GetFlameReach(
            ThrusterClearanceRules.GetLongestThrustLength(currentStrength, flameLengthScale), radius, damageLengthScale);

        /// <summary>The longest flame at full thrust, whatever the thrust is now: vaporizing the ship itself.</summary>
        public readonly float OwnShip = ThrusterClearanceRules.GetFlameReach(
            ThrusterClearanceRules.GetLongestThrustLength(currentStrength > 1f ? currentStrength : 1f, flameLengthScale), radius, damageLengthScale);

        public float For(ConstructLink link, bool optimizedMode)
        {
            if (!optimizedMode) return Burn;
            return link switch
            {
                ConstructLink.Own => OwnShip,
                ConstructLink.OwnAttached => Attached,
                _ => Burn
            };
        }

        public float RayLength(bool optimizedMode) => optimizedMode && OwnShip > Burn ? OwnShip : Burn;
    }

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
            if (sameMechanicalGroup) return ConstructLink.Own;
            return sameLogicalGroup || sharesOwner ? ConstructLink.OwnAttached : ConstructLink.GearLockedForeign;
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

        public static ThrusterFlameAction GetFlameDamageAction(ConstructLink link, bool optimizedMode)
        {
            if (link == ConstructLink.Own || link == ConstructLink.OwnAttached)
                return optimizedMode ? ThrusterFlameAction.Vaporize : ThrusterFlameAction.VanillaRate;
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

        /// <summary>
        /// The longest MyThrust.ThrustLengthRand can be at this thrust: MyThrust.UpdateThrusterLenght without its
        /// random 0.6 to 1 flicker.
        /// </summary>
        public static float GetLongestThrustLength(float currentStrength, float flameLengthScale) =>
            currentStrength * 10f * flameLengthScale;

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
