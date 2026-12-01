using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// UVAtlasGenerator.AchievedPadding and PaddingLowered (#2085): when the packer finds no layout with Padding within its iteration
    /// limit (many charts, or a Padding near the bound; a 2 x 2 grid of 4 charts at 0.249 exists, but the packer stops first), it lowers
    /// the gap and the layout stays valid; the generator now reports the gap kept and that it was lowered (it used to say nothing). The
    /// reported gap is checked against the placed charts: their bounding rectangles are at least that far apart and from the border.
    /// Over Similarity.All() (2^k scales: the same bits) and with a second Compute on one instance.
    /// </summary>
    public class UVAtlasAchievedPaddingTests
    {
        // n spheres side by side: n components, a chart each at least
        static DMesh3 Spheres(int n) => UVAtlasTests.Append(Enumerable.Range(0, n).Select(i => {
            DMesh3 s = UVAtlasTests.Sphere(4);
            MeshTransforms.Translate(s, new Vector3d(3 * i, 0, 0));
            return s;
        }).ToArray());

        // the smallest gap between the charts' bounding rectangles and to the border of the unit square, from the placed UVs
        static double MeasuredGap(UVAtlasGenerator g)
        {
            var boxes = Enumerable.Range(0, g.ChartCount).Select(_ => AxisAlignedBox2d.Empty).ToArray();
            foreach (int t in g.AtlasMesh.TriangleIndices()) {
                Index3i tri = g.AtlasMesh.GetTriangle(t);
                for (int j = 0; j < 3; ++j) boxes[g.TriangleChart[t]].Contain(g.UV[tri[j]]);
            }
            double gap = double.MaxValue;
            foreach (AxisAlignedBox2d b in boxes)
                gap = Math.Min(gap, Math.Min(Math.Min(b.Min.x, b.Min.y), Math.Min(1 - b.Max.x, 1 - b.Max.y)));
            for (int i = 0; i < boxes.Length; ++i)
                for (int j = i + 1; j < boxes.Length; ++j) {
                    AxisAlignedBox2d a = boxes[i], b = boxes[j];
                    double dx = Math.Max(b.Min.x - a.Max.x, a.Min.x - b.Max.x), dy = Math.Max(b.Min.y - a.Max.y, a.Min.y - b.Max.y);
                    gap = Math.Min(gap, Math.Max(dx, dy));
                }
            return gap;
        }

        static UVAtlasGenerator AssertPacked(DMesh3 input, double padding, string step)
        {
            var g = new UVAtlasGenerator(input) { Padding = padding };
            Assert.True(g.Compute(), $"{step}: {g.Status} {g.Error}");
            foreach (int v in g.AtlasMesh.VertexIndices()) {
                Assert.True(MathUtil.IsFinite(g.UV[v].x) && MathUtil.IsFinite(g.UV[v].y), step);
                Assert.InRange(g.UV[v].x, 0, 1);
                Assert.InRange(g.UV[v].y, 0, 1);
            }
            UVOverlap ov = UVOverlap.Compute(g.AtlasMesh, g.UV);
            Assert.Equal(0, ov.OverlappingPairs);
            Assert.Equal(0, ov.InvertedTriangles);
            // the reported gap is kept by the placed charts (up to the rounding of placing them)
            Assert.True(MeasuredGap(g) >= g.AchievedPadding * (1 - 1e-9) - 1e-15, $"{step}: measured {MeasuredGap(g):R} reported {g.AchievedPadding:R}");
            return g;
        }

        // fails on the old code (PaddingLowered and AchievedPadding did not exist: does not compile there); a Padding the packer lowers
        // is reported below Padding; one it keeps is at least Padding (the cases pin what the packer does today)
        [Theory]
        [InlineData(9, 0.249, true)]
        [InlineData(30, 0.1, true)]
        [InlineData(30, 0.249, true)]
        [InlineData(4, 0.249, true)]
        [InlineData(1, 0.249, false)]
        [InlineData(9, 0.05, false)]
        [InlineData(30, 0.005, false)]
        public void Padding_Lowered_IsReported(int n, double padding, bool lowered)
        {
            UVAtlasGenerator g = AssertPacked(Spheres(n), padding, $"{n} charts at {padding}");
            Assert.True(g.ChartCount >= n);
            Assert.Equal(lowered, g.PaddingLowered);
            if (lowered)
                Assert.True(g.AchievedPadding > 0 && g.AchievedPadding < padding, "achieved " + g.AchievedPadding);
            else
                Assert.True(g.AchievedPadding >= padding * (1 - 1e-9), "achieved " + g.AchievedPadding);
        }

        // no gap: 0 kept, not lowered; no packing, or a packer refusal: 0, not lowered
        [Fact]
        public void NoPadding_NoPacking_PackerRefusal_ReportZero()
        {
            UVAtlasGenerator zero = AssertPacked(Spheres(4), 0, "padding 0");
            Assert.Equal(0, zero.AchievedPadding);
            Assert.False(zero.PaddingLowered);

            var unpacked = new UVAtlasGenerator(Spheres(4)) { Pack = false, Padding = 0.249 };
            Assert.True(unpacked.Compute());
            Assert.Equal(0, unpacked.AchievedPadding);
            Assert.False(unpacked.PaddingLowered);

            var line = new DMesh3();
            line.AppendVertex(Vector3d.Zero); line.AppendVertex(new Vector3d(1, 0, 0)); line.AppendVertex(new Vector3d(2, 0, 0));
            line.AppendTriangle(0, 1, 2);
            var refused = new UVAtlasGenerator(line) { Padding = 0 };
            Assert.False(refused.Compute());
            Assert.Equal(UVAtlasStatus.Failed, refused.Status);
            Assert.Equal(0, refused.AchievedPadding);
            Assert.False(refused.PaddingLowered);
        }

        // every frame: lowered and reported the same way; the 2^k frames give the same bits
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Lowered_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            UVAtlasGenerator g = AssertPacked(Invariance.Transformed(Spheres(9), s), 0.249, s.Name);
            Assert.True(g.PaddingLowered, s.Name);
            Assert.True(g.AchievedPadding > 0 && g.AchievedPadding < 0.249, s.Name + " achieved " + g.AchievedPadding);
            if (s.IsExact) {
                UVAtlasGenerator id = AssertPacked(Spheres(9), 0.249, "identity");
                Assert.Equal(id.AchievedPadding, g.AchievedPadding);
                Assert.Equal(id.UV, g.UV);
            }
        }

        // a second Compute on one instance: a lowered gap, then one that fits, then the lowered one again
        [Fact]
        public void Reuse_ResetsTheReport()
        {
            var g = new UVAtlasGenerator(Spheres(9)) { Padding = 0.249 };
            Assert.True(g.Compute());
            Assert.True(g.PaddingLowered);
            double lowered = g.AchievedPadding;
            g.Padding = 0.05;
            Assert.True(g.Compute());
            Assert.False(g.PaddingLowered);
            Assert.True(g.AchievedPadding >= 0.05 * (1 - 1e-9));
            g.Padding = 0.3;
            Assert.False(g.Compute());
            Assert.Equal(0, g.AchievedPadding);
            Assert.False(g.PaddingLowered);
            g.Padding = 0.249;
            Assert.True(g.Compute());
            Assert.True(g.PaddingLowered);
            Assert.Equal(lowered, g.AchievedPadding);
        }
    }
}
