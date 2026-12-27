using System;
using System.Collections.Generic;

namespace PhysicsOptimizer.Modules
{
    /// <summary>Game-free rule for what counts as held up: a ship may lean on other ships, but the chain must end on terrain or a station.</summary>
    internal static class SleepSupportRules
    {
        /// <summary>
        /// <paramref name="look"/> returns true if that ship stands on terrain or a station, else it adds the ships touching it.
        /// Past <paramref name="maxShips"/> the answer is no: a ship left awake is safe, one frozen in the air is not.
        /// </summary>
        public static bool ReachesGround(long ship, Func<long, List<long>, bool> look, int maxShips)
        {
            var chain = new List<long> { ship };
            var seen = new HashSet<long> { ship };
            var touching = new List<long>();
            for (int i = 0; i < chain.Count && i < maxShips; i++)
            {
                touching.Clear();
                if (look(chain[i], touching)) return true;
                foreach (long other in touching)
                {
                    if (seen.Add(other)) chain.Add(other);
                }
            }
            return false;
        }
    }
}
