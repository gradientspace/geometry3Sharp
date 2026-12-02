using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// UVAtlasGenerator.AchievedPadding and PaddingLowered (#2085, #2099): when the packer cannot fit Padding in the unit square
    /// (for N positive-area charts, Padding >= 1 / (ceil(sqrt(N)) + 1)), it lowers the gap and reports AchievedPadding and
    /// PaddingLowered; whenever a layout with Padding exists (eg 4 or 9 charts at 0.249, 30 charts at 0.1), the packer solves
    /// the fixed point and keeps the requested Padding. The reported gap is checked against the placed charts: their bounding
    /// rectangles are at least that far apart and from the border. Over Similarity.All() (2^k scales: the same bits) and with
    /// reuse on one instance.
    /// </summary>
    public class UVAtlasAchievedPaddingTests
    {
        // n spheres side by side: n components, a chart each at least
        static DMesh3 Spheres(int n) => UVAtlasTests.Append(Enumerable.Range(0, n).Select(i => {
            DMesh3 s = UVAtlasTests.Sphere(4);
            MeshTransforms.Translate(s, new Vector3d(3 * i, 0, 0));
            return s;
        }).ToArray());

        static DMesh3 EqualSquares(int count)
        {
            var m = new DMesh3();
            m.EnableVertexUVs(Vector2f.Zero);
            for (int k = 0; k < count; ++k) {
                int v0 = m.AppendVertex(new Vector3d(3 * k, 0, 0));
                int v1 = m.AppendVertex(new Vector3d(3 * k + 1, 0, 0));
                int v2 = m.AppendVertex(new Vector3d(3 * k + 1, 1, 0));
                int v3 = m.AppendVertex(new Vector3d(3 * k, 1, 0));
                m.SetVertexUV(v0, new Vector2f(0, 0));
                m.SetVertexUV(v1, new Vector2f(1, 0));
                m.SetVertexUV(v2, new Vector2f(1, 1));
                m.SetVertexUV(v3, new Vector2f(0, 1));
                m.AppendTriangle(v0, v1, v2);
                m.AppendTriangle(v0, v2, v3);
            }
            return m;
        }

        static DMesh3 RectCharts((double w, double h)[] rects)
        {
            var m = new DMesh3();
            m.EnableVertexUVs(Vector2f.Zero);
            double xoff = 0;
            foreach (var (w, h) in rects) {
                int v0 = m.AppendVertex(new Vector3d(xoff, 0, 0));
                int v1 = m.AppendVertex(new Vector3d(xoff + w, 0, 0));
                int v2 = m.AppendVertex(new Vector3d(xoff + w, h, 0));
                int v3 = m.AppendVertex(new Vector3d(xoff, h, 0));
                m.SetVertexUV(v0, new Vector2f(0, 0));
                m.SetVertexUV(v1, new Vector2f((float)w, 0));
                m.SetVertexUV(v2, new Vector2f((float)w, (float)h));
                m.SetVertexUV(v3, new Vector2f(0, (float)h));
                m.AppendTriangle(v0, v1, v2);
                m.AppendTriangle(v0, v2, v3);
                xoff += w + 2;
            }
            return m;
        }

        static double MeasuredGap(IList<AxisAlignedBox2d> boxes)
        {
            double gap = double.MaxValue;
            foreach (AxisAlignedBox2d b in boxes)
                gap = Math.Min(gap, Math.Min(Math.Min(b.Min.x, b.Min.y), Math.Min(1 - b.Max.x, 1 - b.Max.y)));
            for (int i = 0; i < boxes.Count; ++i)
                for (int j = i + 1; j < boxes.Count; ++j) {
                    AxisAlignedBox2d a = boxes[i], b = boxes[j];
                    double dx = Math.Max(b.Min.x - a.Max.x, a.Min.x - b.Max.x), dy = Math.Max(b.Min.y - a.Max.y, a.Min.y - b.Max.y);
                    gap = Math.Min(gap, Math.Max(dx, dy));
                }
            return gap;
        }

        // the smallest gap between the charts' bounding rectangles and to the border of the unit square, from the placed UVs
        static double MeasuredGap(UVAtlasGenerator g)
        {
            var boxes = Enumerable.Range(0, g.ChartCount).Select(_ => AxisAlignedBox2d.Empty).ToArray();
            foreach (int t in g.AtlasMesh.TriangleIndices()) {
                Index3i tri = g.AtlasMesh.GetTriangle(t);
                for (int j = 0; j < 3; ++j) boxes[g.TriangleChart[t]].Contain(g.UV[tri[j]]);
            }
            return MeasuredGap(boxes);
        }

        static void AssertPackerValid(DMesh3 mesh, UVPacker packer, ParameterizationResult r, double padding, bool expectConverged, string step)
        {
            Assert.True(r.Succeeded, $"{step}: {r.Error}");
            Assert.Equal(expectConverged, r.Converged);
            foreach (int v in mesh.VertexIndices()) {
                Assert.True(MathUtil.IsFinite(r.UV[v].x) && MathUtil.IsFinite(r.UV[v].y), step);
                Assert.InRange(r.UV[v].x, 0, 1);
                Assert.InRange(r.UV[v].y, 0, 1);
            }
            UVOverlap ov = UVOverlap.Compute(mesh, r.UV);
            Assert.Equal(0, ov.OverlappingPairs);
            Assert.Equal(0, ov.InvertedTriangles);
            if (expectConverged) {
                Assert.True(packer.AchievedPadding >= padding * (1 - 1e-9), $"{step}: achieved {packer.AchievedPadding:R} < {padding:R}");
                Assert.True(packer.AchievedPadding <= padding * 1.005, $"{step}: bloated achieved {packer.AchievedPadding:R} vs {padding:R}");
            } else {
                Assert.True(packer.AchievedPadding > 0 && packer.AchievedPadding < padding, $"{step}: achieved {packer.AchievedPadding:R}");
            }
            // compute chart bounding boxes independently from r.UV (not relying on packer.ChartBounds)
            var boxes = Enumerable.Range(0, packer.ChartCount).Select(_ => AxisAlignedBox2d.Empty).ToArray();
            foreach (int t in mesh.TriangleIndices()) {
                Index3i tri = mesh.GetTriangle(t);
                for (int j = 0; j < 3; ++j) boxes[packer.TriangleChart[t]].Contain(r.UV[tri[j]]);
            }
            double gap = MeasuredGap(boxes);
            Assert.True(gap >= packer.AchievedPadding * (1 - 1e-9) - 1e-15, $"{step}: measured {gap:R} reported {packer.AchievedPadding:R}");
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

        // infeasible paddings (Padding >= 1 / (ceil(sqrt(N)) + 1): 10 or 30 charts at 0.249) are lowered and reported;
        // feasible ones (4 or 9 charts at 0.249, 30 charts at 0.1, #2099) keep the requested Padding
        [Theory]
        [InlineData(10, 0.249, true)]
        [InlineData(30, 0.249, true)]
        [InlineData(9, 0.249, false)]
        [InlineData(30, 0.1, false)]
        [InlineData(4, 0.249, false)]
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

        // regression #2099: feasible layouts near the 1 / (ceil(sqrt(N)) + 1) ceiling must keep the requested padding
        [Theory]
        [InlineData(4, 0.249)]
        [InlineData(8, 0.249)]
        [InlineData(9, 0.249)]
        [InlineData(30, 0.1)]
        [InlineData(30, 0.142)]
        [InlineData(100, 0.09)]
        [InlineData(624, 0.0384)]   // grid = 25 (1/26 = 0.03846): previously skipped by the 24-step width sweep
        public void FeasiblePaddingNearLimit_UVPacker_KeepsRequestedPadding(int n, double padding)
        {
            DMesh3 m = EqualSquares(n);
            var packer = new UVPacker(m) { Padding = padding };
            ParameterizationResult r = packer.Compute();
            AssertPackerValid(m, packer, r, padding, true, $"Squares({n}) pad={padding}");
        }

        // regression #2099: heterogeneous and elongated charts with layout transitions keep the requested padding
        [Fact]
        public void FeasiblePaddingNearLimit_HeterogeneousAndElongated_KeepsRequestedPadding()
        {
            var hetero = new (double, double)[9];
            hetero[0] = (100, 100);
            for (int i = 1; i < 9; ++i) hetero[i] = (0.01, 0.01);
            DMesh3 mh = RectCharts(hetero);
            foreach (bool rot in new[] { true, false }) {
                var p = new UVPacker(mh) { Padding = 0.249, AllowRotation = rot };
                AssertPackerValid(mh, p, p.Compute(), 0.249, true, $"hetero9 rot={rot}");
            }

            // N = 576 (grid = 24, 1/25 = 0.04) heterogeneous: 1 large + 575 small charts
            var hetero576 = new (double, double)[576];
            hetero576[0] = (100, 100);
            for (int i = 1; i < 576; ++i) hetero576[i] = (0.01, 0.01);
            DMesh3 mh576 = RectCharts(hetero576);
            var p576 = new UVPacker(mh576) { Padding = 0.0399 };
            AssertPackerValid(mh576, p576, p576.Compute(), 0.0399, true, "hetero576 pad=0.0399");

            DMesh3 me = RectCharts(Enumerable.Range(0, 30).Select(_ => (20.0, 1.0)).ToArray());
            foreach (double pad in new[] { 0.1, 0.14 })
                foreach (bool rot in new[] { true, false }) {
                    var p = new UVPacker(me) { Padding = pad, AllowRotation = rot };
                    AssertPackerValid(me, p, p.Compute(), pad, true, $"elong30 pad={pad} rot={rot}");
                }
        }

        // regression #2099 invariance over Similarity.All(): 4 charts at 0.249 keep requested padding in every frame
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void FeasiblePaddingNearLimit_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            UVAtlasGenerator g = AssertPacked(Invariance.Transformed(Spheres(4), s), 0.249, s.Name);
            Assert.False(g.PaddingLowered, s.Name);
            Assert.True(g.AchievedPadding >= 0.249 * (1 - 1e-9), s.Name + " achieved " + g.AchievedPadding);
            if (s.IsExact) {
                UVAtlasGenerator id = AssertPacked(Spheres(4), 0.249, "identity");
                Assert.Equal(id.AchievedPadding, g.AchievedPadding);
                Assert.Equal(id.UV, g.UV);
            }
        }

        // regression #2099 reuse, determinism, extreme 2^k UV scales without surface-area scaling, and zero-size refusal
        [Fact]
        public void FeasiblePaddingNearLimit_UVPacker_ReuseAndDeterminism()
        {
            DMesh3 sq4 = EqualSquares(4), sq10 = EqualSquares(10), sq30 = EqualSquares(30);
            var p = new UVPacker(sq4) { Padding = 0.249 };
            ParameterizationResult r1 = p.Compute();
            AssertPackerValid(sq4, p, r1, 0.249, true, "call 1: sq4 0.249");
            double ach1 = p.AchievedPadding;
            Vector2d[] uv1 = (Vector2d[])r1.UV.Clone();

            p.Mesh = sq10;
            p.Padding = 0.249;
            AssertPackerValid(sq10, p, p.Compute(), 0.249, false, "call 2: sq10 0.249");

            p.Mesh = sq30;
            p.Padding = 0.1;
            AssertPackerValid(sq30, p, p.Compute(), 0.1, true, "call 3: sq30 0.1");

            p.Mesh = sq4;
            p.Padding = 0.249;
            ParameterizationResult r4 = p.Compute();
            AssertPackerValid(sq4, p, r4, 0.249, true, "call 4: sq4 0.249");
            Assert.Equal(ach1, p.AchievedPadding);
            Assert.Equal(uv1, r4.UV);

            // exact 2^k UV scale invariance with ScaleChartsToSurfaceArea = false at 2^-100 and 2^100
            var baseUv = new Vector2d[sq4.MaxVertexID];
            foreach (int v in sq4.VertexIndices()) baseUv[v] = (Vector2d)sq4.GetVertexUV(v);
            var pBase = new UVPacker(sq4) { UV = baseUv, Padding = 0.249, ScaleChartsToSurfaceArea = false };
            ParameterizationResult rBase = pBase.Compute();
            AssertPackerValid(sq4, pBase, rBase, 0.249, true, "raw scale 1");
            foreach (int exp in new[] { -100, 100 }) {
                double f = Math.Pow(2, exp);
                Vector2d[] scaledUv = baseUv.Select(q => q * f).ToArray();
                var ps = new UVPacker(sq4) { UV = scaledUv, Padding = 0.249, ScaleChartsToSurfaceArea = false };
                ParameterizationResult rs = ps.Compute();
                AssertPackerValid(sq4, ps, rs, 0.249, true, $"raw scale 2^{exp}");
                Assert.Equal(pBase.AchievedPadding, ps.AchievedPadding);
                Assert.Equal(rBase.UV, rs.UV);
            }

            // >= 2 zero-size charts at Padding = 0 must refuse as InvalidMesh (not silently succeed with scale = 0)
            var twoZero = new DMesh3();
            for (int k = 0; k < 2; ++k) {
                int v0 = twoZero.AppendVertex(new Vector3d(k, 0, 0));
                int v1 = twoZero.AppendVertex(new Vector3d(k + 1, 0, 0));
                int v2 = twoZero.AppendVertex(new Vector3d(k, 1, 0));
                twoZero.AppendTriangle(v0, v1, v2);
            }
            var zeroPacker = new UVPacker(twoZero) { UV = Enumerable.Repeat(Vector2d.Zero, twoZero.MaxVertexID).ToArray(), Padding = 0 };
            ParameterizationResult rZero = zeroPacker.Compute();
            Assert.False(rZero.Succeeded);
            Assert.Equal(ParameterizationStatus.InvalidMesh, rZero.Status);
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

        // every frame: genuinely infeasible padding (10 charts at 0.249 > 1/5) is lowered and reported the same way; 2^k frames bit-identical
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Lowered_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            UVAtlasGenerator g = AssertPacked(Invariance.Transformed(Spheres(10), s), 0.249, s.Name);
            Assert.True(g.PaddingLowered, s.Name);
            Assert.True(g.AchievedPadding > 0 && g.AchievedPadding < 0.249, s.Name + " achieved " + g.AchievedPadding);
            if (s.IsExact) {
                UVAtlasGenerator id = AssertPacked(Spheres(10), 0.249, "identity");
                Assert.Equal(id.AchievedPadding, g.AchievedPadding);
                Assert.Equal(id.UV, g.UV);
            }
        }

        // a second Compute on one instance: a lowered gap (10 charts at 0.249), then one that fits, then invalid, then lowered again
        [Fact]
        public void Reuse_ResetsTheReport()
        {
            var g = new UVAtlasGenerator(Spheres(10)) { Padding = 0.249 };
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
