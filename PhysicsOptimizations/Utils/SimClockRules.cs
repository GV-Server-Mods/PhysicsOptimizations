namespace PhysicsOptimizer.Utils
{
    /// <summary>
    /// One clock for every stored frame stamp and deadline: the game's simulation frame counter (audit C3). The plugin's
    /// own tick count starts at 0 at load and pauses while the master switch is off, so it only paces work ("every 600
    /// ticks") and is never compared with a stamp.
    /// </summary>
    public static class SimClockRules
    {
        public const ulong FramesPerSecond = 60;

        /// <summary>True once more than <paramref name="maxAge"/> frames have passed since the stamp. A stamp ahead of now never expires.</summary>
        public static bool IsOlderThan(ulong stamp, ulong now, ulong maxAge) => now > stamp && now - stamp > maxAge;

        /// <summary>Whole seconds left until the deadline, rounded up; 0 once it is reached.</summary>
        public static int SecondsLeft(ulong deadline, ulong now) =>
            now >= deadline ? 0 : (int)((deadline - now + FramesPerSecond - 1) / FramesPerSecond);
    }

    /// <summary>Where work that touches the world runs (audit C2, H10).</summary>
    public enum GameThreadRoute
    {
        /// <summary>Run it here and now: no world loop is running, or this already is the game thread.</summary>
        Inline,
        /// <summary>Queue it for the game thread's next tick.</summary>
        Queue,
    }

    public static class GameThreadRules
    {
        /// <summary>
        /// Torch keeps the game object after a server stop, but its loop never runs queued work again, so a stopped
        /// loop counts as none: work queued there would silently never happen.
        /// </summary>
        public static GameThreadRoute Route(bool gameExists, bool loopStopped, bool onGameThread) =>
            !gameExists || loopStopped || onGameThread ? GameThreadRoute.Inline : GameThreadRoute.Queue;
    }

    /// <summary>
    /// What the Torch UI shows, built on the game thread and handed over whole (audit C2). The UI thread only reads the
    /// last copy handed over, never the live game collections behind it; the game thread never changes a copy once given.
    /// </summary>
    public sealed class GameThreadSnapshot<T> where T : class
    {
        private readonly T _empty;
        private volatile T _latest;

        public GameThreadSnapshot(T empty)
        {
            _empty = empty;
            _latest = empty;
        }

        public T Latest => _latest;

        public void Publish(T value) => _latest = value ?? _empty;

        public void Clear() => _latest = _empty;
    }
}
