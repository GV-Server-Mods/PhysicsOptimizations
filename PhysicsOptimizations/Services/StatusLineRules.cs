namespace PhysicsOptimizer.Services
{
    public enum SimRunState
    {
        /// <summary>The world is being stepped, so the sim speed number is current.</summary>
        Running,
        /// <summary>The world is not being stepped (an empty paused server). Sim speed keeps its last value.</summary>
        Paused,
        /// <summary>Just stepping again; the sim speed number is not yet worth judging.</summary>
        Resuming,
    }

    public enum AlertLevel { Ok, Warning, Critical, Paused, Resuming }

    /// <summary>
    /// Tells a paused world from a slow one. A dedicated server with nobody on it skips the whole world step
    /// (MySandboxGame.Update, PauseGameWhenEmpty) while plugins keep ticking, so the game's gameplay frame stops
    /// moving. Sim speed is the count of physics steps in the last second and is only recounted on a step, so it
    /// keeps its last value through the pause and reads far too low for the first second afterwards.
    /// </summary>
    public sealed class SimPauseTracker
    {
        /// <summary>Plugin ticks without a world step before it counts as paused (half a second).</summary>
        public const int StillTicksToPause = 30;

        /// <summary>World steps after a pause before sim speed is judged again (the game counts over one second).</summary>
        public const int SettleTicks = 120;

        private volatile SimRunState _state = SimRunState.Running;
        private int _lastFrame = -1;
        private int _stillTicks;
        private int _settleLeft;

        /// <summary>Written by the game thread, read by the Torch UI thread.</summary>
        public SimRunState State => _state;

        /// <summary>Call once per plugin tick with the game's gameplay frame counter.</summary>
        public void Observe(int gameplayFrame)
        {
            bool stepped = gameplayFrame != _lastFrame;
            _lastFrame = gameplayFrame;

            if (!stepped)
            {
                if (_stillTicks < StillTicksToPause) _stillTicks++;
                if (_stillTicks >= StillTicksToPause) _state = SimRunState.Paused;
                return;
            }

            _stillTicks = 0;
            if (_state == SimRunState.Paused)
            {
                _state = SimRunState.Resuming;
                _settleLeft = SettleTicks;
            }
            else if (_state == SimRunState.Resuming && --_settleLeft <= 0)
            {
                _state = SimRunState.Running;
            }
        }

        public void Reset()
        {
            _state = SimRunState.Running;
            _lastFrame = -1;
            _stillTicks = 0;
            _settleLeft = 0;
        }
    }

    public struct StatusLine
    {
        public StatusLine(AlertLevel level, string text)
        {
            Level = level;
            Text = text;
        }

        public AlertLevel Level { get; }
        public string Text { get; }
    }

    /// <summary>
    /// The status line at the top of the Torch screen and the colour and icon that go with it. It states only what the
    /// plugin measures. It does not measure why a server is slow, so it never names a cause beyond a clanging ship.
    /// </summary>
    public static class StatusLineRules
    {
        public const float CriticalSimSpeed = 0.80f;
        public const float ClangCriticalSimSpeed = 0.90f;
        public const float DipSimSpeed = 0.95f;
        public const int RunawayClangRate = 20;

        /// <summary>
        /// Havok contact callbacks per second (per 60 world steps) above which the line turns yellow at full speed.
        /// A busy server with many grids touching the ground runs at tens of thousands while keeping full sim speed,
        /// so the earlier 2,500 (about 40 a step) left such a server yellow for good.
        /// </summary>
        public const double HighContactsPerSecond = 50000;

        /// <param name="clanger">The worst actively clanging ship, ready to print, or null when none is.</param>
        public static StatusLine Evaluate(SimRunState state, float simSpeed, double contactsPerSecond, int clangerRate, string clanger)
        {
            if (state == SimRunState.Paused)
                return new StatusLine(AlertLevel.Paused, "PAUSED — The world is paused (empty server); sim speed is not measured");

            if (state == SimRunState.Resuming)
                return new StatusLine(AlertLevel.Resuming, "RESUMING — Sim speed is not measured yet");

            if (clanger != null && (simSpeed < ClangCriticalSimSpeed || clangerRate >= RunawayClangRate))
                return new StatusLine(AlertLevel.Critical, $"CRITICAL CLANG ({simSpeed:F2} TPS) — Culprit: {clanger}");

            if (simSpeed < CriticalSimSpeed)
                return new StatusLine(AlertLevel.Critical, $"LOW SIM SPEED ({simSpeed:F2} TPS) — Cause unknown");

            if (clanger != null)
                return new StatusLine(AlertLevel.Warning, $"CLANG ADVISORY ({simSpeed:F2} TPS) — Construct {clanger}");

            bool highContacts = contactsPerSecond > HighContactsPerSecond;
            if (simSpeed < DipSimSpeed)
            {
                string also = highContacts ? $"; contact load is also high ({contactsPerSecond:F0}/s)" : "";
                return new StatusLine(AlertLevel.Warning, $"SIM SPEED DIP ({simSpeed:F2} TPS) — Cause unknown{also}");
            }

            if (highContacts)
                return new StatusLine(AlertLevel.Warning, $"HIGH CONTACT LOAD ({simSpeed:F2} TPS) — {contactsPerSecond:F0} contacts/s");

            return new StatusLine(AlertLevel.Ok, $"OPTIMAL ({simSpeed:F2} TPS) — Physics normal, no active clangers");
        }
    }
}
