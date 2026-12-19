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

        public static ThrusterFlameAction GetFlameDamageAction(ConstructLink link, bool optimizedMode)
        {
            if (link == ConstructLink.Own)
                return optimizedMode ? ThrusterFlameAction.Vaporize : ThrusterFlameAction.VanillaRate;
            return (!optimizedMode || link == ConstructLink.GearLockedForeign)
                ? ThrusterFlameAction.VanillaRate
                : ThrusterFlameAction.None;
        }
    }
}
