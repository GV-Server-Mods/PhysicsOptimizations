namespace PhysicsOptimizer.Modules
{
    /// <summary>Vanilla Trim decisions, kept free of game types for unit testing (GVK-Settings#916).</summary>
    public static class VanillaTrimRules
    {
        /// <summary>The turret trim only runs where WeaponCore does the turrets' work; without it vanilla turrets keep theirs.</summary>
        public static bool WcTurretTrimActive(bool master, bool vanillaTrim, bool turretTrim, bool weaponCoreLoaded) =>
            master && vanillaTrim && turretTrim && weaponCoreLoaded;
    }
}
