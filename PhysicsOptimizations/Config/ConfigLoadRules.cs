namespace PhysicsOptimizer.Config
{
    public enum ConfigLoadOutcome
    {
        /// <summary>The file read cleanly: use it.</summary>
        UseFile,
        /// <summary>No file yet: write the defaults.</summary>
        CreateDefaults,
        /// <summary>A reload found a broken file: keep the settings already running.</summary>
        KeepCurrent,
        /// <summary>Startup found a broken file: run with every feature off until it is fixed.</summary>
        AllOff
    }

    /// <summary>
    /// What to do with PhysicsOptimizer.cfg on load, kept free of game types for unit testing (GVK-Settings#916).
    /// A broken file never falls back to the defaults, which would silently turn features back on.
    /// </summary>
    public static class ConfigLoadRules
    {
        public static ConfigLoadOutcome Decide(bool fileExists, bool fileParsed, bool hasRunningConfig)
        {
            if (!fileExists) return ConfigLoadOutcome.CreateDefaults;
            if (fileParsed) return ConfigLoadOutcome.UseFile;
            return hasRunningConfig ? ConfigLoadOutcome.KeepCurrent : ConfigLoadOutcome.AllOff;
        }

        /// <summary>
        /// A broken file, at startup or on a reload, is locked: no toggle, settings screen or shutdown save writes it
        /// until a reload reads it cleanly. The copy set aside is then the only other record of the owner's settings.
        /// </summary>
        public static bool LocksFile(ConfigLoadOutcome outcome) =>
            outcome == ConfigLoadOutcome.KeepCurrent || outcome == ConfigLoadOutcome.AllOff;
    }
}
