using System;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> Issue #2028: the edge length the Horizontal safety lines refine to near the sources </summary>
    public class TerrainSafetyMaxChordLengthTests
    {
        // the edge length: the chord whose sagitta is the Tolerance (to the rounding), at most D, and D from tol = D on (+infinity too)
        [Theory]
        [InlineData(1e-12)]
        [InlineData(1e-6)]
        [InlineData(0.01 / 8)]
        [InlineData(0.125)]
        [InlineData(0.128)]
        [InlineData(0.13)]
        [InlineData(0.134)]
        public void MaxChordLength_HasTheToleranceAsItsSagitta(double tolOverD)
        {
            foreach (double d in new[] { 8.0, 1.0 / 1024, 5e6 }) {
                double tol = tolOverD * d, l = TerrainSafetyLines.MaxChordLength(d, tol);
                Assert.True(l <= d);
                // the sagitta, written as (l/2)^2 / (d + sqrt(d^2 - (l/2)^2)): no cancellation for a short chord
                double h = 0.5 * l, sagitta = h * h / (d + Math.Sqrt(d * d - h * h));
                if (l < d) Assert.True(Math.Abs(sagitta - tol) <= 1e-12 * tol, $"{tolOverD}: sagitta {sagitta / tol} Tolerances");
                else Assert.True(sagitta <= tol, $"{tolOverD}: sagitta {sagitta / tol} Tolerances at the cap");
            }
            Assert.Equal(8.0, TerrainSafetyLines.MaxChordLength(8, 8));
            Assert.Equal(8.0, TerrainSafetyLines.MaxChordLength(8, 100));
            Assert.Equal(8.0, TerrainSafetyLines.MaxChordLength(8, double.PositiveInfinity));
        }

        // extreme scales (the Tolerance a normal number): no underflow or overflow of the product (at D = 3e-161 with Tolerance D / 500 the chord had a sagitta of 1.37
        // Tolerances, at D = 1e200 with D / 10 the product overflowed to the cap, 1.34), and the length scales exactly with 2^k
        [Theory]
        [InlineData(3e-161)]
        [InlineData(1e-300)]
        [InlineData(1e200)]
        [InlineData(1e300)]
        public void MaxChordLength_AtExtremeScales_HasTheToleranceAsItsSagitta(double d)
        {
            foreach (double tolOverD in new[] { 1.0 / 500, 0.1, 1e-8 }) {
                double tol = tolOverD * d, l = TerrainSafetyLines.MaxChordLength(d, tol);
                // (the sagitta in units of d)
                double h = 0.5 * (l / d), sagitta = h * h / (1 + Math.Sqrt(1 - h * h));
                Assert.True(Math.Abs(sagitta - tolOverD) <= 1e-12 * tolOverD, $"{d} {tolOverD}: sagitta {sagitta / tolOverD} Tolerances");
                foreach (double k in new[] { 1.0 / 1024, 1024.0 })
                    if (d * k < 1e307 && Math.Min(tol, k * tol) >= 2.2250738585072014E-308)      // (normal numbers: a subnormal Tolerance is not exact under the scaling)
                        Assert.Equal(k * l, TerrainSafetyLines.MaxChordLength(k * d, k * tol));
            }
        }
    }
}
