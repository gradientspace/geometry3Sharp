using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2075 with only the API of the old code (so New tests on base can run it there, where it fails): an invalid Padding made
    /// Compute return true with Success, the UVs left unpacked outside the unit square. Now Compute returns false with an Error
    /// naming Padding and no result (the status: UVAtlasPaddingTests).
    /// </summary>
    public class UVAtlasPaddingRegressionTests
    {
        [Theory]
        [InlineData(0.3)]
        [InlineData(double.NaN)]
        public void InvalidPadding_FailsWithoutResult(double padding)
        {
            var g = new UVAtlasGenerator(UVAtlasTests.Sphere(8)) { Padding = padding };
            Assert.False(g.Compute());
            Assert.False(g.Status == UVAtlasStatus.Success);
            Assert.Contains("Padding", g.Error);
            Assert.Null(g.AtlasMesh);
            Assert.Null(g.UV);
        }
    }
}
