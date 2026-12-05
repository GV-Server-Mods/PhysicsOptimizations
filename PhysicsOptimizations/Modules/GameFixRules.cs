using System;

namespace PhysicsOptimizer.Modules
{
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
        /// True when removing <paramref name="removeRaw"/> from a queue entry of <paramref name="queuedRaw"/>
        /// leaves the entry in the queue (raw MyFixedPoint values). Only then can clients skip the update.
        /// </summary>
        public static bool IsPartialRemoval(long removeRaw, long queuedRaw) => removeRaw >= 0 && removeRaw < queuedRaw;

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
