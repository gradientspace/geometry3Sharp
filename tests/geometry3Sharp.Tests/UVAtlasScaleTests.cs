using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// UVAtlasGenerator at extreme input scales (#2084): a sphere scaled by 1e155 to 1e300 gave Success with every UV at x = 1/3, and
    /// one scaled by 1e-150 Success with every UV at one point. The generator now runs on the input scaled by a power of two to edges
    /// of unit size, so every power-of-two scale of an input gives the same UVs bit for bit; the atlas mesh keeps the input positions,
    /// and SeamLength and the distortions' AreaScale are scaled back. Each success path checks the result: finite UVs in the unit
    /// square, no overlapping or inverted UV triangles, a positive UV area per chart, the input positions.
    /// </summary>
    public class UVAtlasScaleTests
    {
        static DMesh3 Scaled(DMesh3 m, double s)
        {
            var c = new DMesh3(m);
            foreach (int v in c.VertexIndices().ToList()) c.SetVertex(v, c.GetVertex(v) * s);
            return c;
        }

        static UVAtlasGenerator AssertValidAtlas(DMesh3 input, string step, double padding = 0.005)
        {
            DMesh3 before = new DMesh3(input);
            var g = new UVAtlasGenerator(input) { Padding = padding };
            Assert.True(g.Compute(), $"{step}: {g.Status} {g.Error}");
            Assert.Equal(UVAtlasStatus.Success, g.Status);
            Assert.Null(g.Error);
            Assert.Equal("", Invariance.Difference(before, input));
            DMesh3 m = g.AtlasMesh;
            Assert.Equal(input.TriangleCount, m.TriangleCount);
            var chartArea = new double[g.ChartCount];
            foreach (int t in m.TriangleIndices()) {
                Index3i tri = m.GetTriangle(t);
                chartArea[g.TriangleChart[t]] += 0.5 * (g.UV[tri.b] - g.UV[tri.a]).Cross(g.UV[tri.c] - g.UV[tri.a]);
            }
            for (int c = 0; c < g.ChartCount; ++c)
                Assert.True(chartArea[c] > 1e-4, $"{step}: chart {c} UV area {chartArea[c]}");
            foreach (int v in m.VertexIndices()) {
                Vector2d uv = g.UV[v];
                Assert.True(MathUtil.IsFinite(uv.x) && MathUtil.IsFinite(uv.y), $"{step}: vertex {v} {uv}");
                Assert.InRange(uv.x, 0, 1);
                Assert.InRange(uv.y, 0, 1);
                Assert.Equal((Vector2f)uv, m.GetVertexUV(v));
                // the atlas mesh has the input's positions, bit for bit
                Assert.Equal(input.GetVertex(g.AtlasToInputVertex[v]), m.GetVertex(v));
            }
            UVOverlap ov = UVOverlap.Compute(m, g.UV);
            Assert.Equal(0, ov.OverlappingPairs);
            Assert.Equal(0, ov.InvertedTriangles);
            Assert.Equal(0, g.CollapsedTriangleCount);
            return g;
        }

        // fails on the old code: Success with collapsed UVs (all at x = 1/3, or all at one point)
        [Theory]
        [InlineData(1e-150, 0.005)]
        [InlineData(1e-150, 0.0)]
        [InlineData(1e155, 0.005)]
        [InlineData(1e200, 0.005)]
        [InlineData(1e300, 0.005)]
        [InlineData(1e-313, 0.005)]     // subnormal coordinates: 2^1040 is beyond the double range, the unit scale is exact (ScaleB)
        public void ExtremeScale_GivesAValidAtlas(double scale, double padding)
        {
            AssertValidAtlas(Scaled(UVAtlasTests.Sphere(8), scale), "scale " + scale, padding);
        }

        // a power-of-two scale, also near the ends of the double range, gives the same UVs bit for bit, the seam length scaled exactly
        [Theory]
        [InlineData(1000)]
        [InlineData(-1000)]
        [InlineData(500)]
        [InlineData(-500)]
        public void Pow2Scale_SameUVs_BitForBit(int k)
        {
            DMesh3 sphere = UVAtlasTests.Sphere(8);
            UVAtlasGenerator a = AssertValidAtlas(sphere, "identity");
            UVAtlasGenerator b = AssertValidAtlas(Scaled(sphere, Math.Pow(2, k)), "2^" + k);
            Assert.Equal(a.UV, b.UV);
            Assert.Equal(a.AtlasToInputVertex, b.AtlasToInputVertex);
            Assert.Equal(a.ChartCount, b.ChartCount);
            Assert.Equal(a.SeamLength * Math.Pow(2, k), b.SeamLength);
            Assert.Equal(a.Distortion.MeanAreaDistortion, b.Distortion.MeanAreaDistortion);
            Assert.Equal(a.Distortion.MeanConformal, b.Distortion.MeanConformal);
            if (Math.Abs(k) <= 500) {
                Assert.Equal(a.Distortion.AreaScale * Math.Pow(2, -2 * k), b.Distortion.AreaScale);
                for (int c = 0; c < a.ChartCount; ++c)
                    Assert.Equal(a.Charts[c].Distortion.AreaScale * Math.Pow(2, -2 * k), b.Charts[c].Distortion.AreaScale);
            }
        }

        // every frame: a valid atlas; the 2^k frames give the same UVs bit for bit
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Atlas_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 sphere = UVAtlasTests.Sphere(8);
            UVAtlasGenerator g = AssertValidAtlas(Invariance.Transformed(sphere, s), s.Name);
            if (s.IsExact)
                Assert.Equal(AssertValidAtlas(sphere, "identity").UV, g.UV);
        }

        // a second Compute on one instance gives the same bits
        [Fact]
        public void ExtremeScale_Reuse_ComputeTwice()
        {
            DMesh3 input = Scaled(UVAtlasTests.Sphere(8), 1e300);
            var g = new UVAtlasGenerator(input);
            Assert.True(g.Compute(), g.Status + " " + g.Error);
            Vector2d[] first = g.UV.ToArray();
            double seam = g.SeamLength;
            Assert.True(g.Compute(), g.Status + " " + g.Error);
            Assert.Equal(first, g.UV);
            Assert.Equal(seam, g.SeamLength);
            Assert.Equal(input.GetVertex(g.AtlasToInputVertex[0]), g.AtlasMesh.GetVertex(0));
        }
    }
}
