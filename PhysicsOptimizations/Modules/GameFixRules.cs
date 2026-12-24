using System;

namespace PhysicsOptimizer.Modules
{
    public enum QueueRemoval { Vanilla, ServerOnly, WholeEntry }

    /// <summary>
    /// Decisions behind the Keen fixes and the Trigger Now limit, kept free of game types so the
    /// test project compiles this file on its own.
    /// </summary>
    public static class GameFixRules
    {
        /// <summary>Colour slots in a player's palette. Keen's palette code assumes exactly this many.</summary>
        public const int PaletteSlotCount = 14;

        /// <summary>A palette change request is valid only with exactly 14 colours (null counts as invalid).</summary>
        public static bool IsValidPalette(int? colorCount) => colorCount == PaletteSlotCount;

        /// <summary>
        /// What to send clients when <paramref name="removeRaw"/> leaves a refinery queue entry of
        /// <paramref name="queuedRaw"/> (raw MyFixedPoint values; negative already means the whole entry).
        /// Clients never hear of partial removals, so their entry stays too large: the last one must drop it whole.
        /// </summary>
        public static QueueRemoval GetRefineryRemoval(long removeRaw, long queuedRaw)
        {
            if (removeRaw < 0) return QueueRemoval.Vanilla;
            return removeRaw < queuedRaw ? QueueRemoval.ServerOnly : QueueRemoval.WholeEntry;
        }

        /// <summary>
        /// True when the runtime copies a method into its callers whatever its content (16 bytes of IL or less), so
        /// a patch on it never runs. Virtual calls and NoInlining methods are safe.
        /// </summary>
        public static bool IsAlwaysInlined(int ilBytes, bool isVirtual, bool noInlining) =>
            ilBytes > 0 && ilBytes <= 16 && !isVirtual && !noInlining;

        /// <summary>A Workshop item is out of date when Steam's copy is newer than the installed one.</summary>
        public static bool IsWorkshopItemStale(DateTime timeUpdated, DateTime localTimeUpdated) => timeUpdated > localTimeUpdated;

        /// <summary>
        /// One Trigger Now per timer every <paramref name="minIntervalTicks"/> ticks. A frame counter that went
        /// backwards (new session) always allows.
        /// </summary>
        public static bool IsTriggerAllowed(ulong frame, ulong lastAcceptedFrame, bool hasAccepted, int minIntervalTicks)
        {
            if (!hasAccepted || frame < lastAcceptedFrame) return true;
            return frame - lastAcceptedFrame >= (ulong)Math.Max(1, minIntervalTicks);
        }
    }
}
