using System;

namespace PhysicsOptimizer.Modules
{
    /// <summary>
    /// How deep a point lies in one planet's Water Mod sea, at one moment. The sea is a sphere with waves (noise) and a
    /// tide. Positions are in the planet's own space, metres from its centre. The arithmetic runs in the same order as
    /// Water Mod's, so the results are equal to the last bit.
    /// </summary>
    internal sealed class WaterSea
    {
        /// <summary>Room for rounding, in metres. World positions are exact to far less than a millimetre.</summary>
        private const double Margin = 0.01;

#pragma warning disable CS0649 // Filled by name from Water Mod's fields, see WaterFastCheck
        public double Radius;
        public float WaveHeight;
        public float WaveScale;
        public float WeatherMultiplier;
        public double WaveTimer;
        public float TideHeight;
        public double TideX;
        public double TideY;
        public double TideZ;
#pragma warning restore CS0649

        /// <summary>Metres above the surface, negative below it.</summary>
        public double Depth(double x, double y, double z)
        {
            double surface = Surface(x, y, z, out double nx, out double ny, out double nz);
            nx *= surface;
            ny *= surface;
            nz *= surface;
            return Math.Sqrt(x * x + y * y + z * z) - Math.Sqrt(nx * nx + ny * ny + nz * nz);
        }

        /// <summary>The difference of the squared distances, which Water Mod uses for the air in sealed rooms.</summary>
        public double DepthSquared(double x, double y, double z)
        {
            double surface = Surface(x, y, z, out double nx, out double ny, out double nz);
            nx *= surface;
            ny *= surface;
            nz *= surface;
            return x * x + y * y + z * z - (nx * nx + ny * ny + nz * nz);
        }

        private double Surface(double x, double y, double z, out double nx, out double ny, out double nz)
        {
            double inverse = 1.0 / Math.Sqrt(x * x + y * y + z * z);
            nx = x * inverse;
            ny = y * inverse;
            nz = z * inverse;
            double height = Radius;
            if (WaveHeight != 0)
            {
                double scale = WaveScale;
                height += WaveNoise.At((nx * Radius + WaveTimer) * scale, (ny * Radius + WaveTimer) * scale, (nz * Radius + WaveTimer) * scale) * (WaveHeight * WeatherMultiplier);
            }
            if (TideHeight != 0) height += (nx * TideX + ny * TideY + nz * TideZ) * TideHeight;
            return height;
        }

        /// <summary>
        /// The two distances from the planet's centre between which a point needs the full calculation: no wave in reach of
        /// the grid goes above the first, none goes below the second. False when the sea or the grid's place in it is
        /// nothing this was made for.
        /// </summary>
        /// <param name="x">Centre of the grid's cells, as are <paramref name="y"/> and <paramref name="z"/>.</param>
        /// <param name="reach">How far the outermost cell is from there.</param>
        public bool TryLimits(double x, double y, double z, double reach, out double highest, out double lowest)
        {
            double distance = Math.Sqrt(x * x + y * y + z * z);
            // The directions to two of the grid's cells differ by this at most
            double turn = 2 * reach / distance;
            double tideLength = Math.Sqrt(TideX * TideX + TideY * TideY + TideZ * TideZ);
            double tide = (x * TideX + y * TideY + z * TideZ) / distance * TideHeight;
            double spread = Math.Abs(WaveHeight * WeatherMultiplier) * DryLandRules.NoiseLimit + Math.Abs(TideHeight) * tideLength * turn + Margin;
            highest = Radius + tide + spread;
            lowest = Radius + tide - spread;
            // Comparing something that is not a number gives false, so that ends here too
            return Radius > 1000 && lowest > Radius / 2 && distance - reach > Radius / 2 && highest < 1e9;
        }
    }
}
