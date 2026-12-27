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
        /// Deepest bone dent, as a share of the grid size, an armor block may carry and still shield.
        /// A skeleton bone can travel about half a grid cell (MyGridSkeleton.FixBone), so a quarter cell is half crushed.
        /// </summary>
        public const float OccluderMaxDeformationRatio = 0.25f;

        /// <summary>
        /// Layered armor occlusion: an armor block shields only while it is at least half intact and less than half crushed.
        /// Reads the block's current state (MySlimBlock.Integrity, MaxIntegrity, MaxDeformation), never its definition.
        /// </summary>
        public static bool IsSoundOccluder(float integrity, float maxIntegrity, float maxDeformation, float gridSize)
        {
            if (maxIntegrity <= 0f || gridSize <= 0f)
                return false;

            return integrity >= maxIntegrity * OccluderMinIntegrityRatio
                && maxDeformation < gridSize * OccluderMaxDeformationRatio;
        }
    }
}
