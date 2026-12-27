using System;

namespace PhysicsOptimizer.Modules
{
    public readonly struct MissileRuleConfig
    {
        public readonly bool AllowMissileDamage;
        public readonly bool ExemptPiloted;
        public readonly float MinVelocity;
        public readonly int SmallMinBlocks;
        public readonly int SmallMaxBlocks;
        public readonly int LargeMinBlocks;
        public readonly int LargeMaxBlocks;

        public MissileRuleConfig(
            bool allowMissileDamage,
            bool exemptPiloted,
            float minVelocity,
            int smallMinBlocks,
            int smallMaxBlocks,
            int largeMinBlocks,
            int largeMaxBlocks)
        {
            AllowMissileDamage = allowMissileDamage;
            ExemptPiloted = exemptPiloted;
            MinVelocity = minVelocity;
            SmallMinBlocks = smallMinBlocks;
            SmallMaxBlocks = smallMaxBlocks;
            LargeMinBlocks = largeMinBlocks;
            LargeMaxBlocks = largeMaxBlocks;
        }
    }

    public readonly struct MissileGridSnapshot
    {
        public readonly bool IsStatic;
        public readonly bool IsLargeGrid;
        public readonly bool IsControlled;
        public readonly int BlocksCount;
        public readonly float SpeedSquared;

        public MissileGridSnapshot(bool isStatic, bool isLargeGrid, bool isControlled, int blocksCount, float speedSquared)
        {
            IsStatic = isStatic;
            IsLargeGrid = isLargeGrid;
            IsControlled = isControlled;
            BlocksCount = blocksCount;
            SpeedSquared = speedSquared;
        }
    }

    /// <summary>
    /// PMW missile classification rules for Grid Defender, kept free of game types for unit testing.
    /// </summary>
    public static class GridDefenderRules
    {
        public static bool IsInMissileSizeBand(bool isLargeGrid, int blocksCount, in MissileRuleConfig config)
        {
            return isLargeGrid
                ? (blocksCount >= config.LargeMinBlocks && blocksCount <= config.LargeMaxBlocks)
                : (blocksCount >= config.SmallMinBlocks && blocksCount <= config.SmallMaxBlocks);
        }

        public static bool IsMissile(
            in MissileGridSnapshot grid,
            float speed,
            in MissileRuleConfig config,
            out bool pilotedBuggySave)
        {
            pilotedBuggySave = false;
            if (grid.IsStatic || speed < config.MinVelocity) return false;

            bool inSizeBand = IsInMissileSizeBand(grid.IsLargeGrid, grid.BlocksCount, in config);
            if (config.ExemptPiloted && grid.IsControlled)
            {
                pilotedBuggySave = inSizeBand;
                return false;
            }
            return inSizeBand;
        }

        public static float ComputeImpactSpeed(float gridSpeedSq, float otherSpeedSq, float separatingVelocity)
        {
            float absSep = Math.Abs(separatingVelocity);
            float impactSpeedSq = Math.Max(absSep * absSep, Math.Max(gridSpeedSq, otherSpeedSq));
            return (float)Math.Sqrt(impactSpeedSq);
        }

        /// <summary>
        /// Evaluates missile qualification for both grids in a collision using each grid's own speed (GVK-Settings#799).
        /// </summary>
        public static void EvaluateCollisionMissiles(
            in MissileGridSnapshot grid,
            bool gridInMissile,
            in MissileGridSnapshot target,
            bool otherInMissile,
            float separatingVelocity,
            in MissileRuleConfig config,
            out bool gridQualifies,
            out bool otherQualifies,
            out bool gridPilotedSave,
            out bool otherPilotedSave)
        {
            gridPilotedSave = false;
            otherPilotedSave = false;
            _ = separatingVelocity;

            gridQualifies = gridInMissile ||
                (config.AllowMissileDamage && IsMissile(in grid, (float)Math.Sqrt(grid.SpeedSquared), in config, out gridPilotedSave));
            otherQualifies = otherInMissile ||
                (config.AllowMissileDamage && IsMissile(in target, (float)Math.Sqrt(target.SpeedSquared), in config, out otherPilotedSave));
        }

        /// <summary>Share of its full integrity an armor block must keep to shield the block behind it.</summary>
        public const float OccluderMinIntegrityRatio = 0.5f;

        /// <summary>
        /// Layered armor occlusion: an armor block shields only while it keeps at least half its integrity.
        /// Health alone: MySlimBlock.MaxDeformation is a cache a dedicated server never refreshes, and collision
        /// dents already cost integrity (MyGridPhysics.DeformBones).
        /// </summary>
        public static bool IsSoundOccluder(float integrity, float maxIntegrity)
        {
            return maxIntegrity > 0f && integrity >= maxIntegrity * OccluderMinIntegrityRatio;
        }

        /// <summary>
        /// Whether the neighbour block absorbs the hit. Strict mode: only blocks with no fat block (cube armor), at
        /// half health or more. Relaxed mode: any block whose fat block, if it has one, has its own physics; no health check.
        /// </summary>
        public static bool QualifiesAsOccluder(bool armorOnly, bool hasFatBlock, bool fatBlockHasPhysics, bool destroyed, float integrity, float maxIntegrity)
        {
            if (destroyed || (hasFatBlock && !fatBlockHasPhysics))
                return false;
            return !armorOnly || (!hasFatBlock && IsSoundOccluder(integrity, maxIntegrity));
        }
    }
}
