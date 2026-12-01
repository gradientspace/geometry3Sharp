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
            // UV area / surface area scales with 2^-2k: at 2^+-1000 that is out of the double range
            if (Math.Abs(k) <= 500)
                Assert.Equal(a.Distortion.AreaScale * Math.Pow(2, -2 * k), b.Distortion.AreaScale);
            // each chart's distortion compares its UVs (flattened to its surface area) with its surface: the same at every scale
            for (int c = 0; c < a.ChartCount; ++c) {
                Assert.Equal(a.Charts[c].Distortion.AreaScale, b.Charts[c].Distortion.AreaScale);
                Assert.Equal(a.Charts[c].Distortion.MeanConformal, b.Charts[c].Distortion.MeanConformal);
                Assert.Equal(a.Charts[c].Distortion.SymmetricDirichlet, b.Charts[c].Distortion.SymmetricDirichlet);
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

        // without Pack the UVs are in surface lengths: a 2^k scale of the input scales them by 2^k exactly, the distortion is the same
        [Theory]
        [InlineData(3)]
        [InlineData(-7)]
        public void Unpacked_UVs_InSurfaceLengths(int k)
        {
            DMesh3 sphere = UVAtlasTests.Sphere(8);
            var a = new UVAtlasGenerator(sphere) { Pack = false };
            var b = new UVAtlasGenerator(Scaled(sphere, Math.Pow(2, k))) { Pack = false };
            Assert.True(a.Compute(), a.Status + " " + a.Error);
            Assert.True(b.Compute(), b.Status + " " + b.Error);
            Assert.Equal(a.UV.Select(u => u * Math.Pow(2, k)).ToArray(), b.UV);
            foreach (int v in b.AtlasMesh.VertexIndices())
                Assert.Equal((Vector2f)b.UV[v], b.AtlasMesh.GetVertexUV(v));
            Assert.Equal(a.Distortion.AreaScale, b.Distortion.AreaScale);
            Assert.Equal(a.Distortion.SymmetricDirichlet, b.Distortion.SymmetricDirichlet);
            Assert.Equal(a.Distortion.MeanConformal, b.Distortion.MeanConformal);
            Assert.Equal(0, b.Overlap.OverlappingPairs);
            Assert.Equal(0, b.Overlap.InvertedTriangles);
            // the UV area of each chart is about its surface area
            Assert.InRange(b.Distortion.AreaScale, 0.5, 2);
        }

        // the failure paths also give the input's positions and scale: DistortionLimitExceeded (one chart of a sphere) and a packer
        // refusal (Padding 0, one collinear triangle: its chart's UVs are at one point, the same at every scale)
        [Fact]
        public void FailurePaths_AtScale_KeepTheInputScale()
        {
            DMesh3 sphere = Scaled(UVAtlasTests.Sphere(8), Math.Pow(2, 40));
            var single = new UVAtlasGenerator(sphere) { Method = UVAtlasGenerator.Methods.SingleChart };
            Assert.False(single.Compute());
            Assert.Equal(UVAtlasStatus.DistortionLimitExceeded, single.Status);
            foreach (int v in single.AtlasMesh.VertexIndices())
                Assert.Equal(sphere.GetVertex(single.AtlasToInputVertex[v]), single.AtlasMesh.GetVertex(v));

            DMesh3 Line(double s)
            {
                var m = new DMesh3();
                m.AppendVertex(Vector3d.Zero); m.AppendVertex(new Vector3d(s, 0, 0)); m.AppendVertex(new Vector3d(2 * s, 0, 0));
                m.AppendTriangle(0, 1, 2);
                return m;
            }
            // the longest edge of Line(0.5) is 1: unit scale already, so a's UVs are the unit-scale ones
            var a = new UVAtlasGenerator(Line(0.5)) { Padding = 0 };
            var b = new UVAtlasGenerator(Line(Math.Pow(2, 39))) { Padding = 0 };
            Assert.False(a.Compute());
            Assert.False(b.Compute());
            Assert.Equal(UVAtlasStatus.Failed, b.Status);
            Assert.StartsWith("packing failed", b.Error);
            Assert.Equal(a.UV.Select(u => u * Math.Pow(2, 40)).ToArray(), b.UV);
            Assert.Equal(a.Distortion.AreaScale, b.Distortion.AreaScale);
            foreach (int v in b.AtlasMesh.VertexIndices())
                Assert.Equal(Line(Math.Pow(2, 39)).GetVertex(b.AtlasToInputVertex[v]), b.AtlasMesh.GetVertex(v));
        }

        // a triangle collapsed to a point far beyond the edges (EdgeExponent does not see it): no coordinate overflows at unit scale,
        // the atlas is valid
        [Fact]
        public void FarCollapsedTriangle_NoOverflow()
        {
            DMesh3 m = Scaled(UVAtlasTests.Sphere(8), 1e-10);
            int a = m.AppendVertex(new Vector3d(1e300, 0, 0)), b = m.AppendVertex(new Vector3d(1e300, 0, 0)), c = m.AppendVertex(new Vector3d(1e300, 0, 0));
            m.AppendTriangle(a, b, c);
            var g = new UVAtlasGenerator(m);
            // (with the unit scale of the edges alone the far point overflowed to infinity: Failed, "vertex 0 is not finite")
            Assert.True(g.Compute(), g.Status + " " + g.Error);
            Assert.Equal(2, g.ChartCount);
            foreach (int v in g.AtlasMesh.VertexIndices()) {
                Assert.True(MathUtil.IsFinite(g.UV[v].x) && MathUtil.IsFinite(g.UV[v].y), "vertex " + v);
                Assert.InRange(g.UV[v].x, 0, 1);
                Assert.InRange(g.UV[v].y, 0, 1);
                Assert.Equal(m.GetVertex(g.AtlasToInputVertex[v]), g.AtlasMesh.GetVertex(v));
            }
            UVOverlap ov = UVOverlap.Compute(g.AtlasMesh, g.UV);
            Assert.Equal(0, ov.OverlappingPairs);
            Assert.Equal(0, ov.InvertedTriangles);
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
