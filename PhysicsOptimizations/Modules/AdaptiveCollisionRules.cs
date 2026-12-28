namespace PhysicsOptimizer.Modules
{
    public static class AdaptiveCollisionRules
    {
        // The game resets the body on undock or wheel detach, so our mark alone proves nothing.
        public static bool StillDiscrete(bool markedDiscrete, bool bodyIsDiscrete) => markedDiscrete && bodyIsDiscrete;
    }

    /// <summary>Dynamic grids by the collision setting on their body right now.</summary>
    public struct CollisionTally
    {
        public int Discrete { get; private set; }
        public int Continuous { get; private set; }
        public int Asleep { get; private set; }

        private int Total => Discrete + Continuous + Asleep;

        // The panel draws the awake share with the Discrete share on top of it; what is left over is asleep.
        public double DiscretePercent => Total > 0 ? 100.0 * Discrete / Total : 0.0;
        public double AwakePercent => Total > 0 ? 100.0 * (Discrete + Continuous) / Total : 0.0;

        // A body at rest runs no collision checks, so its setting does not count until it wakes.
        public void Add(bool isActive, bool bodyIsDiscrete)
        {
            if (!isActive) Asleep++;
            else if (bodyIsDiscrete) Discrete++;
            else Continuous++;
        }
    }
}
