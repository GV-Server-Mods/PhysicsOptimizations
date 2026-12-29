using System;
using PhysicsOptimizer.Modules;
using Xunit;

namespace PhysicsOptimizer.Tests
{
    public class WaterSeaTests
    {
        private static WaterSea Sea(float wave = 1, float tide = 2) => new()
        {
            Radius = 60000,
            WaveHeight = wave,
            WaveScale = 3,
            WeatherMultiplier = 1,
            WaveTimer = 123.4,
            TideHeight = tide,
            TideX = 1
        };

        /// <summary>The expected values come from Water Mod 3.25's own compiled noise.</summary>
        [Theory]
        [InlineData(12.5, -40.25, 733, 0.24530502669099305)]
        [InlineData(-150000.5, 98765.4, -3.3, -0.37014349246795708)]
        [InlineData(1, 2, 3, 0.047898242018146915)]
        [InlineData(-1234.5, -987.6, 55555.5, 0.11926908750384024)]
        public void Noise_is_the_one_water_mod_uses(double x, double y, double z, double expected)
        {
            Assert.Equal(expected, WaveNoise.At(x, y, z));
        }

        [Fact]
        public void Noise_stays_within_its_limit()
        {
            var random = new Random(3);
            for (int i = 0; i < 200000; i++)
                Assert.InRange(WaveNoise.At(random.NextDouble() * 1e5 - 5e4, random.NextDouble() * 1e5, random.NextDouble() * 1e5), -1.0, 1.0);
        }

        [Fact]
        public void Calm_sea_is_a_sphere()
        {
            WaterSea sea = Sea(0, 0);
            Assert.Equal(-10, sea.Depth(0, 59990, 0), 9);
            Assert.Equal(25, sea.Depth(60025, 0, 0), 9);
            Assert.Equal(59990.0 * 59990 - 60000.0 * 60000, sea.DepthSquared(0, 0, 59990), 3);
        }

        [Fact]
        public void Tide_rises_on_one_side_and_falls_on_the_other()
        {
            WaterSea sea = Sea(0, 2);
            Assert.Equal(-2, sea.Depth(60000, 0, 0), 9);
            Assert.Equal(2, sea.Depth(-60000, 0, 0), 9);
        }

        [Fact]
        public void Blocks_outside_the_limits_never_need_the_waves()
        {
            var random = new Random(7);
            int above = 0, below = 0;
            for (int grid = 0; grid < 2000; grid++)
            {
                WaterSea sea = Sea((float)random.NextDouble() * 5, (float)random.NextDouble() * 5);
                sea.WeatherMultiplier = (float)random.NextDouble() * 3;
                sea.WaveTimer = random.NextDouble() * 1000;
                double angle = random.NextDouble() * 6.28;
                sea.TideX = Math.Cos(angle);
                sea.TideZ = Math.Sin(angle);
                double nx = random.NextDouble() - 0.5, ny = random.NextDouble() - 0.5, nz = random.NextDouble() - 0.5;
                double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                double height = (sea.Radius + random.NextDouble() * 40 - 20) / length;
                const double Reach = 150;
                Assert.True(sea.TryLimits(nx * height, ny * height, nz * height, Reach, out double highest, out double lowest));

                for (int block = 0; block < 50; block++)
                {
                    double side = Reach / Math.Sqrt(3);
                    double x = nx * height + (random.NextDouble() * 2 - 1) * side, y = ny * height + (random.NextDouble() * 2 - 1) * side, z = nz * height + (random.NextDouble() * 2 - 1) * side;
                    double distance = Math.Sqrt(x * x + y * y + z * z);
                    double depth = sea.Depth(x, y, z);
                    if (distance >= highest)
                    {
                        above++;
                        Assert.True(depth > 0);
                    }
                    if (distance <= lowest - 2.5)
                    {
                        below++;
                        Assert.True(depth <= -2.5);
                    }
                }
            }
            Assert.True(above > 1000 && below > 1000);
        }

        [Fact]
        public void Limits_are_close_to_the_surface()
        {
            Assert.True(Sea().TryLimits(0, 60000, 0, 150, out double highest, out double lowest));
            // Waves of 1 m, and a tide that is the same all over the ship
            Assert.InRange(highest - lowest, 2, 2.6);
        }

        [Theory]
        [InlineData(500, 60000)]
        [InlineData(double.NaN, 60000)]
        [InlineData(double.PositiveInfinity, 60000)]
        [InlineData(60000, 0)]
        [InlineData(60000, 100)]
        [InlineData(60000, double.NaN)]
        public void Odd_seas_and_places_are_left_to_water_mod(double radius, double y)
        {
            WaterSea sea = Sea();
            sea.Radius = radius;
            Assert.False(sea.TryLimits(0, y, 0, 150, out _, out _));
        }
    }
}
