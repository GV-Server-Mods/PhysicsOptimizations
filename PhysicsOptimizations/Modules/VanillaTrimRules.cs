namespace PhysicsOptimizer.Modules
{
    /// <summary>Vanilla Trim decisions, kept free of game types for unit testing (GVK-Settings#916).</summary>
    public static class VanillaTrimRules
    {
        /// <summary>The turret trim only runs where WeaponCore does the turrets' work; without it vanilla turrets keep theirs.</summary>
        public static bool WcTurretTrimActive(bool master, bool vanillaTrim, bool turretTrim, bool weaponCoreLoaded) =>
            master && vanillaTrim && turretTrim && weaponCoreLoaded;

        /// <summary>
        /// Encounter density the procedural generator ran with. The trim zeroes it only while the generator loads and
        /// puts the world's value back, so the save keeps it; for the rest of the session the generator runs as if 0.
        /// </summary>
        public static float EffectiveEncounterDensity(float worldSetting, bool forcedOffThisSession) =>
            forcedOffThisSession ? 0f : worldSetting;

        /// <summary>With no module able to produce anything, the generator need not track entities.</summary>
        public static bool GeneratorHasNothingToDo(bool economy, float asteroidDensity, float effectiveEncounterDensity) =>
            !economy && asteroidDensity == 0f && effectiveEncounterDensity == 0f;
    }
}
