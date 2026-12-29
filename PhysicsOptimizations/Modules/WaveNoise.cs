// The 3D gradient noise of FastNoiseLite (https://github.com/Auburn/FastNoise), cut down to one function.
//
// MIT License
//
// Copyright(c) 2020 Jordan Peck (jordan.me2@gmail.com)
// Copyright(c) 2020 Contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files(the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and / or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions :
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System.Runtime.CompilerServices;

namespace PhysicsOptimizer.Modules
{
    /// <summary>The noise Water Mod shapes its waves with, which is FastNoiseLite's.</summary>
    internal static class WaveNoise
    {
        private const double Frequency = 0.01;
        private const double Scale = 0.964921414852142333984375f;
        private const int PrimeX = 501125321;
        private const int PrimeY = 1136930381;
        private const int PrimeZ = 1720413743;

        private static readonly double[] Gradients =
        {
            0, 1, 1, 0,  0,-1, 1, 0,  0, 1,-1, 0,  0,-1,-1, 0,
            1, 0, 1, 0, -1, 0, 1, 0,  1, 0,-1, 0, -1, 0,-1, 0,
            1, 1, 0, 0, -1, 1, 0, 0,  1,-1, 0, 0, -1,-1, 0, 0,
            0, 1, 1, 0,  0,-1, 1, 0,  0, 1,-1, 0,  0,-1,-1, 0,
            1, 0, 1, 0, -1, 0, 1, 0,  1, 0,-1, 0, -1, 0,-1, 0,
            1, 1, 0, 0, -1, 1, 0, 0,  1,-1, 0, 0, -1,-1, 0, 0,
            0, 1, 1, 0,  0,-1, 1, 0,  0, 1,-1, 0,  0,-1,-1, 0,
            1, 0, 1, 0, -1, 0, 1, 0,  1, 0,-1, 0, -1, 0,-1, 0,
            1, 1, 0, 0, -1, 1, 0, 0,  1,-1, 0, 0, -1,-1, 0, 0,
            0, 1, 1, 0,  0,-1, 1, 0,  0, 1,-1, 0,  0,-1,-1, 0,
            1, 0, 1, 0, -1, 0, 1, 0,  1, 0,-1, 0, -1, 0,-1, 0,
            1, 1, 0, 0, -1, 1, 0, 0,  1,-1, 0, 0, -1,-1, 0, 0,
            0, 1, 1, 0,  0,-1, 1, 0,  0, 1,-1, 0,  0,-1,-1, 0,
            1, 0, 1, 0, -1, 0, 1, 0,  1, 0,-1, 0, -1, 0,-1, 0,
            1, 1, 0, 0, -1, 1, 0, 0,  1,-1, 0, 0, -1,-1, 0, 0,
            1, 1, 0, 0,  0,-1, 1, 0, -1, 1, 0, 0,  0,-1,-1, 0
        };

        /// <summary>Noise between -1 and 1.</summary>
        public static double At(double x, double y, double z)
        {
            x *= Frequency;
            y *= Frequency;
            z *= Frequency;
            int cellX = Floor(x);
            int cellY = Floor(y);
            int cellZ = Floor(z);
            double x0 = x - cellX;
            double y0 = y - cellY;
            double z0 = z - cellZ;
            double x1 = x0 - 1;
            double y1 = y0 - 1;
            double z1 = z0 - 1;
            double blendX = Quintic(x0);
            double blendY = Quintic(y0);
            double blendZ = Quintic(z0);

            unchecked
            {
                int hashX0 = cellX * PrimeX;
                int hashY0 = cellY * PrimeY;
                int hashZ0 = cellZ * PrimeZ;
                int hashX1 = hashX0 + PrimeX;
                int hashY1 = hashY0 + PrimeY;
                int hashZ1 = hashZ0 + PrimeZ;

                double lower = Lerp(
                    Lerp(Corner(hashX0 ^ hashY0 ^ hashZ0, x0, y0, z0), Corner(hashX1 ^ hashY0 ^ hashZ0, x1, y0, z0), blendX),
                    Lerp(Corner(hashX0 ^ hashY1 ^ hashZ0, x0, y1, z0), Corner(hashX1 ^ hashY1 ^ hashZ0, x1, y1, z0), blendX), blendY);
                double upper = Lerp(
                    Lerp(Corner(hashX0 ^ hashY0 ^ hashZ1, x0, y0, z1), Corner(hashX1 ^ hashY0 ^ hashZ1, x1, y0, z1), blendX),
                    Lerp(Corner(hashX0 ^ hashY1 ^ hashZ1, x0, y1, z1), Corner(hashX1 ^ hashY1 ^ hashZ1, x1, y1, z1), blendX), blendY);
                return Lerp(lower, upper, blendZ) * Scale;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Floor(double value) => value >= 0 ? (int)value : (int)value - 1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Quintic(double t) => t * t * t * (t * (t * 6 - 15) + 10);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Corner(int hash, double x, double y, double z)
        {
            hash = unchecked(hash * 0x27d4eb2d);
            hash ^= hash >> 15;
            hash &= 63 << 2;
            return x * Gradients[hash] + y * Gradients[hash | 1] + z * Gradients[hash | 2];
        }
    }
}
