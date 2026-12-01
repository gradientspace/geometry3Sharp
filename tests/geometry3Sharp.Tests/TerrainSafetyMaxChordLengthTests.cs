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
    }
}
