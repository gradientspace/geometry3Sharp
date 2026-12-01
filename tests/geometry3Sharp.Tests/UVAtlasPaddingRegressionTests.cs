using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2075 with only the API of the old code (so New tests on base can run it there, where it fails): an invalid Padding made
    /// Compute return true with Success, the UVs left unpacked outside the unit square. Now Compute returns false with an Error
    /// naming Padding and no result (the status: UVAtlasPaddingTests). And Error is null on Success: a chart attempt that failed and
    /// was replaced left its message there.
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

        // a chart whose disc cut fails is split into charts that succeed; the failed attempt's message was left in Error on Success
        [Fact]
        public void Success_HasNoError()
        {
            DMesh3 sphere = UVAtlasTests.Sphere(8);
            foreach (int v in System.Linq.Enumerable.ToList(sphere.VertexIndices()))
                sphere.SetVertex(v, sphere.GetVertex(v) * 1e160);
            var g = new UVAtlasGenerator(sphere);
            Assert.True(g.Compute(), g.Status + " " + g.Error);
            Assert.Equal(UVAtlasStatus.Success, g.Status);
            Assert.Null(g.Error);
            Assert.Equal(0, g.Overlap.OverlappingPairs);
            Assert.Equal(0, g.Overlap.InvertedTriangles);
            foreach (int v in g.AtlasMesh.VertexIndices()) {
                Assert.InRange(g.UV[v].x, 0, 1);
                Assert.InRange(g.UV[v].y, 0, 1);
            }
        }
    }
}
