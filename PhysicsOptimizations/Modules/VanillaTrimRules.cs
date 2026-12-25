namespace PhysicsOptimizer.Modules
{
    /// <summary>Vanilla Trim decisions, kept free of game types for unit testing (GVK-Settings#916).</summary>
    public static class VanillaTrimRules
    {
        /// <summary>The turret trim only runs where WeaponCore does the turrets' work; without it vanilla turrets keep theirs.</summary>
        public static bool WcTurretTrimActive(bool master, bool vanillaTrim, bool turretTrim, bool weaponCoreLoaded) =>
            master && vanillaTrim && turretTrim && weaponCoreLoaded;

        /// <summary>
        /// Encounter density the procedural generator ran with: 0 whenever the trim forced it off this session.
        /// </summary>
        public static float EffectiveEncounterDensity(float worldSetting, bool forcedOffThisSession) =>
            forcedOffThisSession ? 0f : worldSetting;

        /// <summary>
        /// Encounter density written into a checkpoint. The trim keeps the live value at 0 for the session; a save gets
        /// the world's own value back so the file keeps it, a joining player's world request keeps 0.
        /// </summary>
        public static float CheckpointEncounterDensity(bool isClientRequest, float checkpointValue, float forcedFrom) =>
            !isClientRequest && checkpointValue == 0f && forcedFrom > 0f ? forcedFrom : checkpointValue;

        /// <summary>With no module able to produce anything, the generator need not track entities.</summary>
        public static bool GeneratorHasNothingToDo(bool economy, float asteroidDensity, float effectiveEncounterDensity) =>
            !economy && asteroidDensity == 0f && effectiveEncounterDensity == 0f;
    }
}
