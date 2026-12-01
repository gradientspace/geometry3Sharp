using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// MeshOffset (stage A1 of docs/design/MESH_OFFSET.md): offset and inset of closed meshes by dual contouring of the
    /// distance field, with the band certificate. Oracles: the Steiner formula for the volume of the offset of a box (and
    /// the shrunken box for the inset), the signed distance of the result's vertices recomputed independently, the
    /// components of a hollow part and of two boxes across a gap, the sharp crease of an L-shape's offset; plus invariance
    /// over Similarity.All(), reuse, determinism and mutants of the certificate.
    /// </summary>
    public class MeshOffsetTests
    {
        static DMesh3 Box(Vector3d min, Vector3d max) => DegenerateFamilies.Box(min, max);

        static DMesh3 Hollow()
        {
            DMesh3 m = Box(new Vector3d(0, 0, 0), new Vector3d(4, 4, 4));
            DMesh3 inner = Box(new Vector3d(1, 1, 1), new Vector3d(3, 3, 3));
            inner.ReverseOrientation();
            new MeshEditor(m).AppendMesh(inner);
            return m;
        }

        // the L-shape of benchmarks/SharpFeatureProbe: 10 x 10 x 4 minus the quarter x >= 5, y >= 5 (re-entrant edge at x = y = 5)
        static DMesh3 LShape()
        {
            var poly = new List<Vector2d> { new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 5), new Vector2d(5, 5), new Vector2d(5, 10), new Vector2d(0, 10) };
            var m = new DMesh3();
            int n = poly.Count;
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 4));
            // bottom (facing -z) and top (+z): fans of the two rectangles of the L
            int[][] quads = { new[] { 0, 1, 2, 3 }, new[] { 0, 3, 4, 5 } };
            foreach (int[] q in quads) {
                m.AppendTriangle(q[0], q[2], q[1]); m.AppendTriangle(q[0], q[3], q[2]);
                m.AppendTriangle(n + q[0], n + q[1], n + q[2]); m.AppendTriangle(n + q[0], n + q[2], n + q[3]);
            }
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                m.AppendTriangle(i, j, n + j); m.AppendTriangle(i, n + j, n + i);
            }
            return m;
        }

        static double Volume(DMesh3 m) => MeshMeasurements.VolumeArea(m, m.TriangleIndices(), m.GetVertex).x;

        // Steiner: the volume of a box a x b x c grown by r
        static double BoxOffsetVolume(double a, double b, double c, double r) =>
            a * b * c + 2 * (a * b + b * c + c * a) * r + Math.PI * (a + b + c) * r * r + 4.0 / 3.0 * Math.PI * r * r * r;

        static MeshOffset Run(DMesh3 mesh, double d, Action<MeshOffset> configure = null)
        {
            var o = new MeshOffset(mesh, d);
            configure?.Invoke(o);
            o.Compute();
            return o;
        }

        // what a Success promises (the class comment): closed, manifold, finite, consistently oriented, free of self-intersections
        // (reported and re-checked exactly here), the band certified. Not promised in general: no degenerate triangles (a quad whose both splits are degenerate can
        // still give one; #800 removed the case of three collinear crease vertices).
        static void AssertGood(MeshOffset o)
        {
            Assert.Equal(MeshOffset.Status.Success, o.ResultStatus);
            DMesh3 r = o.Result;
            Assert.True(r.TriangleCount > 0 && r.IsClosed());
            Assert.DoesNotContain(r.VertexIndices(), v => r.IsBowtieVertex(v));
            Assert.All(r.VertexIndices(), v => { Vector3d p = r.GetVertex(v); Assert.True(MathUtil.IsFinite(p.x) && MathUtil.IsFinite(p.y) && MathUtil.IsFinite(p.z)); });
            Assert.Equal(0, MeshRepairMetrics.InconsistentlyOrientedEdges(r));
            Assert.True(o.SelfIntersectionFree);
            Assert.False(MeshRepairMetrics.HasSelfIntersections(r));
            Assert.True(o.BandCertified, $"band {o.BandDeviation}, uncertified {o.UncertifiedTriangles}");
            Assert.True(o.BandDeviation <= (o.BandTolerance > 0 ? o.BandTolerance : 0.5 * o.UsedCellSize));
        }

        // signed distance to a closed mesh by an independent path (the nearest triangle and the exact crossing parity)
        static double SignedDistance(DMeshAABBTree3 tree, Vector3d p)
        {
            int t = tree.FindNearestTriangle(p);
            double u = Math.Sqrt(MeshQueries.TriangleDistance(tree.Mesh, t, p).DistanceSquared);
            return tree.IsInside(p) ? -u : u;
        }

        static int Components(DMesh3 m) { var c = new MeshConnectedComponents(m); c.FindConnectedT(); return c.Count; }

        // Guide claim: contouring-and-offsets#mesh-offset
        [Theory]
        [InlineData(0.5)]
        [InlineData(0.3)]
        public void Offset_Box_VolumeOfTheSteinerFormula_WithinTheCertifiedBand(double d)
        {
            DMesh3 box = Box(Vector3d.Zero, new Vector3d(2, 3, 1.5));
            MeshOffset o = Run(box, d);
            AssertGood(o);
            double dev = o.BandDeviation;
            Assert.True(dev <= 0.5 * o.UsedCellSize + 1e-12, $"band {dev}");
            // the result lies in the band (proven), so with the box's topology (measured here) its volume is between those of the
            // box's offsets by d - dev and d + dev
            double v = Volume(o.Result);
            Assert.InRange(v, BoxOffsetVolume(2, 3, 1.5, d - dev), BoxOffsetVolume(2, 3, 1.5, d + dev));
            // and the measured deviation of the volume is far inside that (the chords of the round parts)
            Assert.True(Math.Abs(v - BoxOffsetVolume(2, 3, 1.5, d)) < 0.01 * BoxOffsetVolume(2, 3, 1.5, d), $"volume {v}");
        }

        [Fact]
        public void Inset_Box_IsTheShrunkenBox_WithSharpCreases()
        {
            DMesh3 box = Box(Vector3d.Zero, new Vector3d(2, 3, 1.5));
            double r = 0.25;
            MeshOffset o = Run(box, -r);
            AssertGood(o);
            double exact = (2 - 2 * r) * (3 - 2 * r) * (1.5 - 2 * r);
            Assert.True(Math.Abs(Volume(o.Result) - exact) < 1e-3 * exact, $"volume {Volume(o.Result)} vs {exact}");
            // the corners of the shrunken box are reproduced (QEF vertices at the corners, not chamfered)
            AxisAlignedBox3d b = o.Result.CachedBounds;
            Assert.True(b.Min.Distance(new Vector3d(r, r, r)) < 1e-6 && b.Max.Distance(new Vector3d(2 - r, 3 - r, 1.5 - r)) < 1e-6, b.ToString());
        }

        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void Offset_VerticesHaveTheSignedDistance_WithinTheProvenBound()
        {
            foreach (double d in new[] { 0.6, -0.6 }) {
                DMesh3 m = LShape();
                MeshOffset o = Run(m, d, x => x.RelativeCellSize = 0.5);
                AssertGood(o);
                var tree = new DMeshAABBTree3(m, true);
                foreach (int v in o.Result.VertexIndices())
                    Assert.True(Math.Abs(SignedDistance(tree, o.Result.GetVertex(v)) - d) <= o.BandDeviation, $"d {d}, vertex {v}");
            }
        }

        [Fact]
        public void Offset_LShape_ConcaveCreaseIsSharp()
        {
            // the offset sheets of the faces x = 5 and y = 5 meet in the line x = y = 5 + d: dual contouring puts vertices on it
            double d = 0.6;
            MeshOffset o = Run(LShape(), d);
            AssertGood(o);
            int onCrease = o.Result.VertexIndices().Count(v => {
                Vector3d p = o.Result.GetVertex(v);
                return p.z > 0.5 && p.z < 3.5 && new Vector2d(p.x - (5 + d), p.y - (5 + d)).Length < 0.02 * o.UsedCellSize;
            });
            Assert.True(onCrease >= 10, $"{onCrease} vertices on the crease");
        }

        // the chamfered block of benchmarks/SharpFeatureProbe (an octagon prism) inset at a cell of |d| / 8: the case of issue #800,
        // where three dual contouring vertices on the inset's crease were collinear and the quad split kept them in one triangle;
        // DualContouring now takes the other diagonal (DualContouringDegenerateSplitTests), so the result is clean
        [Fact]
        public void Inset_ChamferedBlock_FineCell_KeepsThePromisedProperties()
        {
            var poly = new List<Vector2d> { new Vector2d(1.5, 0), new Vector2d(8.5, 0), new Vector2d(10, 1.5), new Vector2d(10, 4.5),
                new Vector2d(8.5, 6), new Vector2d(1.5, 6), new Vector2d(0, 4.5), new Vector2d(0, 1.5) };
            var m = new DMesh3();
            int n = poly.Count;
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 4));
            for (int i = 1; i + 1 < n; ++i) { m.AppendTriangle(0, i + 1, i); m.AppendTriangle(n, n + i, n + i + 1); }
            for (int i = 0; i < n; ++i) { int j = (i + 1) % n; m.AppendTriangle(i, j, n + j); m.AppendTriangle(i, n + j, n + i); }
            double d = -0.05 * m.CachedBounds.Diagonal.Length;
            MeshOffset o = Run(m, d, x => x.RelativeCellSize = 0.125);
            AssertGood(o);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(o.Result));
            // the inset of a convex prism is the prism of the polygon shrunk by |d| (each edge moved inward), height 4 - 2 |d|
            double area = 0;
            var inner = new List<Vector2d>();
            for (int i = 0; i < n; ++i) {
                Vector2d a = poly[(i + n - 1) % n], b = poly[i], c = poly[(i + 1) % n];
                Vector2d n0 = -(b - a).Perp.Normalized, n1 = -(c - b).Perp.Normalized;   // inward normals of a ccw polygon (Perp is the right one)
                Vector2d bis = (n0 + n1).Normalized;
                inner.Add(b + Math.Abs(d) / bis.Dot(n0) * bis);
            }
            for (int i = 0; i < n; ++i) area += inner[i].x * inner[(i + 1) % n].y - inner[(i + 1) % n].x * inner[i].y;
            double exact = 0.5 * area * (4 - 2 * Math.Abs(d));
            Assert.True(Math.Abs(Volume(o.Result) - exact) < 2e-3 * exact, $"{Volume(o.Result)} vs {exact}");
        }

        [Fact]
        public void Offset_HollowPart_KeepsTheInnerShell_InsetKeepsTheWall()
        {
            MeshOffset o = Run(Hollow(), 0.25, x => x.RelativeCellSize = 0.5);
            AssertGood(o);
            Assert.Equal(2, Components(o.Result));
            // outer shell: the 4-cube grown by 0.25; the void: the 2-cube shrunk by 0.25 (sharp, it is an inset of the void)
            double expected = BoxOffsetVolume(4, 4, 4, 0.25) - 1.5 * 1.5 * 1.5;
            Assert.True(Math.Abs(Volume(o.Result) - expected) < 0.01 * expected, $"{Volume(o.Result)} vs {expected}");

            MeshOffset i = Run(Hollow(), -0.25, x => x.RelativeCellSize = 0.5);
            AssertGood(i);
            Assert.Equal(2, Components(i.Result));
            double inner = BoxOffsetVolume(2, 2, 2, 0.25);
            Assert.True(Math.Abs(Volume(i.Result) - (3.5 * 3.5 * 3.5 - inner)) < 0.01 * inner, $"{Volume(i.Result)}");
        }

        [Theory]
        [InlineData(0.15, 2)]
        [InlineData(0.3, 1)]
        public void Offset_TwoBoxesAcrossAGap_MergeOnlyAboveHalfTheGap(double d, int components)
        {
            DMesh3 m = Box(Vector3d.Zero, new Vector3d(1, 1, 1));
            new MeshEditor(m).AppendMesh(Box(new Vector3d(1.4, 0, 0), new Vector3d(2.4, 1, 1)));
            MeshOffset o = Run(m, d);
            AssertGood(o);
            Assert.Equal(components, Components(o.Result));
        }

        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void Offset_Similarities_Pow2BitIdentical_OthersWithinTheBand()
        {
            DMesh3 m = LShape();
            double d = 0.6;
            Action<MeshOffset> coarse = x => x.RelativeCellSize = 0.5;
            MeshOffset r0 = Run(new DMesh3(m), d, coarse);
            AssertGood(r0);
            double v0 = Volume(r0.Result);
            foreach (Similarity sim in Similarity.All()) {
                MeshOffset r = Run(Invariance.Transformed(m, sim), sim.ApplyLength(d), coarse);
                AssertGood(r);
                if (sim.IsExact) {
                    Assert.Equal("", Invariance.Difference(r0.Result, Invariance.MappedBack(r.Result, sim)));
                    Assert.Equal(r0.BandDeviation, r.BandDeviation / sim.Scale);
                } else {
                    // another grid: the same surface within the band (a volume within area x band)
                    double v = Volume(r.Result) / (sim.Scale * sim.Scale * sim.Scale);
                    double area = MeshMeasurements.AreaT(r0.Result, r0.Result.TriangleIndices());
                    Assert.True(Math.Abs(v - v0) <= area * (r0.BandDeviation + r.BandDeviation / sim.Scale), $"{sim}: {v} vs {v0}");
                }
            }
        }

        [Fact]
        public void Offset_ScaleShiftSweep_BitIdentical()
        {
            DMesh3 m = Hollow();
            Action<MeshOffset> coarse = x => x.RelativeCellSize = 0.5;
            MeshOffset r0 = Run(new DMesh3(m), -0.25, coarse);
            foreach (int shift in new[] { -300, -1, 37, 300 }) {
                var c = new DMesh3(m);
                double s = Math.Pow(2, shift);
                foreach (int v in c.VertexIndices()) c.SetVertex(v, s * c.GetVertex(v));
                MeshOffset r = Run(c, -0.25 * s, coarse);
                Assert.Equal(MeshOffset.Status.Success, r.ResultStatus);
                var back = new DMesh3(r.Result);
                foreach (int v in back.VertexIndices()) back.SetVertex(v, back.GetVertex(v) / s);
                Assert.Equal("", Invariance.Difference(r0.Result, back));
            }
        }

        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void Offset_Reuse_ComputeTwice_AndAfterChangingTheDistance()
        {
            DMesh3 m = LShape();
            var o = new MeshOffset(m, 0.6);
            Assert.True(o.Compute());
            DMesh3 first = o.Result;
            Assert.True(o.Compute());
            Assert.Equal("", Invariance.Difference(first, o.Result));
            o.Distance = -0.6;
            Assert.True(o.Compute());
            Assert.Equal("", Invariance.Difference(Run(m, -0.6).Result, o.Result));
            Assert.True(o.BandCertified);
        }

        [Fact]
        public void Offset_ParallelEqualsSerial_AndRepeats()
        {
            DMesh3 m = Hollow();
            MeshOffset serial = Run(m, 0.25, x => { x.UseParallel = false; x.RelativeCellSize = 0.5; });
            for (int rep = 0; rep < 2; ++rep) {
                MeshOffset par = Run(m, 0.25, x => x.RelativeCellSize = 0.5);
                Assert.Equal("", Invariance.Difference(serial.Result, par.Result));
                Assert.Equal(serial.BandDeviation, par.BandDeviation);
            }
        }

        [Fact]
        public void CertifyBand_RejectsAMovedVertex_AndAWrongDistance()
        {
            DMesh3 m = LShape();
            MeshOffset o = Run(m, 0.6);
            AssertGood(o);
            double tol = 0.5 * o.UsedCellSize, dev; int unc;
            Assert.True(MeshOffset.CertifyBand(m, o.Result, 0.6, tol, out dev, out unc));
            Assert.True(dev <= tol && unc == 0);
            // a vertex pushed outward by twice the tolerance
            DMesh3 moved = new DMesh3(o.Result);
            int v0 = moved.VertexIndices().First();
            Vector3d n = moved.GetVertex(v0) - new Vector3d(2.5, 2.5, 2);
            moved.SetVertex(v0, moved.GetVertex(v0) + 2 * tol * n.Normalized);
            Assert.False(MeshOffset.CertifyBand(m, moved, 0.6, tol, out dev, out unc));
            Assert.True(unc > 0 && dev > tol);
            // the same surface against another distance (or the other side: the inset sign)
            Assert.False(MeshOffset.CertifyBand(m, o.Result, 0.6 + 3 * tol, tol, out dev, out unc));
            Assert.False(MeshOffset.CertifyBand(m, o.Result, -0.6, tol, out dev, out unc));
        }

        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void CertifyBand_OfAnOtherSurface_TheSphereOfRadiusRPlusD()
        {
            // an analytic check of the certificate alone: a fine sphere mesh around a coarse closed sphere's offset is in the band
            DMesh3 input = Box(new Vector3d(-0.01, -0.01, -0.01), new Vector3d(0.01, 0.01, 0.01));
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 24 }.Generate().MakeDMesh();
            double dev; int unc;
            // the box is within 0.01 * sqrt 3 of its centre: sd on the unit sphere in [1 - 0.0174, 1]; chords add the sagitta
            Assert.True(MeshOffset.CertifyBand(input, sphere, 0.99, 0.04, out dev, out unc), $"{dev}");
            Assert.False(MeshOffset.CertifyBand(input, sphere, 0.9, 0.04, out dev, out unc));
        }

        [Fact]
        public void CertifyBand_RadiusCoversEveryCorner()
        {
            // one triangle whose first corner is near its centroid: the bound must see the far corners (sd = z above the box)
            DMesh3 input = Box(new Vector3d(-5, -5, -1), new Vector3d(5, 5, 0));
            var tri = new DMesh3();
            tri.AppendTriangle(tri.AppendVertex(new Vector3d(0, 0, 1)), tri.AppendVertex(new Vector3d(1, 0, 1.5)), tri.AppendVertex(new Vector3d(-1, 0.01, 0.5)));
            double dev; int unc;
            Assert.False(MeshOffset.CertifyBand(input, tri, 1, 0.3, out dev, out unc, maxDepth: 0));
            Assert.True(dev >= 0.5, $"{dev}");
            Assert.True(MeshOffset.CertifyBand(input, tri, 1, 0.6, out dev, out unc, maxDepth: 8), $"{dev}");
            Assert.InRange(dev, 0.5, 0.6);
        }

        [Fact]
        public void DistanceBounds_EncloseTheDistance_Tightly()
        {
            // the interval bounds of the certificate against the double distance, on random points and triangles
            var rnd = new Random(7);
            Func<Vector3d> r = () => new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1);
            for (int i = 0; i < 2000; ++i) {
                var m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(r()), m.AppendVertex(r()), m.AppendVertex(r()));
                Vector3d p = 3 * r();
                double dist = Math.Sqrt(MeshQueries.TriangleDistance(m, 0, p).DistanceSquared);
                double lo = MeshOffset.triangle_lower(m, 0, p), hi = MeshOffset.triangle_upper(m, 0, p);
                Assert.True(lo <= hi, $"{i}");
                Assert.True(Math.Abs(lo - dist) <= 1e-9 * (1 + dist) && Math.Abs(hi - dist) <= 1e-9 * (1 + dist), $"{i}: {lo} {dist} {hi}");
                AxisAlignedBox3d box = m.CachedBounds;
                double boxSq = MeshOffset.box_lower_sq(box, p);
                Assert.True(boxSq <= lo * lo * (1 + 1e-12), $"{i}");
                Assert.True(boxSq >= box.DistanceSquared(p) * (1 - 1e-9) - 1e-15, $"{i}");
            }
        }

        [Fact]
        public void IsolatedVertices_AreIgnored()
        {
            // a unit box plus an isolated vertex far away, or one that is not finite: the same result as the box alone
            DMesh3 box = Box(Vector3d.Zero, Vector3d.One);
            MeshOffset r0 = Run(box, 0.1);
            AssertGood(r0);
            foreach (Vector3d extra in new[] { new Vector3d(1000, 0, 0), new Vector3d(double.NaN, 0, 0) }) {
                var m = new DMesh3(box);
                m.AppendVertex(extra);
                MeshOffset r = Run(m, 0.1);
                Assert.Equal(MeshOffset.Status.Success, r.ResultStatus);
                Assert.Equal("", Invariance.Difference(r0.Result, r.Result));
                Assert.Equal(r0.BandDeviation, r.BandDeviation);
            }
        }

        [Fact]
        public void Reuse_AThrowingCall_LeavesNoSuccess()
        {
            DMesh3 box = Box(Vector3d.Zero, Vector3d.One);
            var o = new MeshOffset(box, 0.1);
            Assert.True(o.Compute());
            o.CancelF = () => throw new InvalidOperationException("cancel test");
            Assert.Throws<InvalidOperationException>(() => o.Compute());
            Assert.NotEqual(MeshOffset.Status.Success, o.ResultStatus);
            Assert.Null(o.Result);
        }

        [Fact]
        public void ExtentLimits_InsideBitIdentical_OutsideRefused()
        {
            // the supported extent is [2^-900, 2^900]: near both ends the result is the unit result scaled, bit for bit
            DMesh3 box = Box(Vector3d.Zero, new Vector3d(1, 1.5, 0.75));
            Action<MeshOffset> coarse = x => x.RelativeCellSize = 0.5;
            MeshOffset r0 = Run(new DMesh3(box), 0.25, coarse);
            AssertGood(r0);
            foreach (int shift in new[] { -899, 898 }) {
                var c = new DMesh3(box);
                double sc = Math.Pow(2, shift);
                foreach (int v in c.VertexIndices()) c.SetVertex(v, sc * c.GetVertex(v));
                MeshOffset r = Run(c, 0.25 * sc, coarse);
                Assert.Equal(MeshOffset.Status.Success, r.ResultStatus);
                var back = new DMesh3(r.Result);
                foreach (int v in back.VertexIndices()) back.SetVertex(v, back.GetVertex(v) / sc);
                Assert.Equal("", Invariance.Difference(r0.Result, back));
            }
            foreach (int shift in new[] { -902, 901 }) {
                var c = new DMesh3(box);
                double sc = Math.Pow(2, shift);
                foreach (int v in c.VertexIndices()) c.SetVertex(v, sc * c.GetVertex(v));
                Assert.Equal(MeshOffset.Status.InvalidInput, Run(c, 0.25 * sc, coarse).ResultStatus);
            }
        }

        // Guide claim: contouring-and-offsets#mesh-offset
        [Fact]
        public void InvalidInputs_AreRefused()
        {
            DMesh3 box = Box(Vector3d.Zero, Vector3d.One);
            Assert.Equal(MeshOffset.Status.InvalidInput, Run(new DMesh3(), 0.1).ResultStatus);
            Assert.Equal(MeshOffset.Status.InvalidParameters, Run(box, 0).ResultStatus);
            Assert.Equal(MeshOffset.Status.InvalidParameters, Run(box, double.NaN).ResultStatus);
            Assert.Equal(MeshOffset.Status.InvalidParameters, Run(box, 0.1, o => o.RelativeCellSize = 0.6).ResultStatus);
            Assert.Equal(MeshOffset.Status.InvalidParameters, Run(box, 0.1, o => o.CellSize = 0.06).ResultStatus);
            Assert.Equal(MeshOffset.Status.GridTooLarge, Run(box, 0.1, o => o.MaxGridNodes = 1000).ResultStatus);
            var open = new DMesh3(box);
            open.RemoveTriangle(open.TriangleIndices().First());
            Assert.Equal(MeshOffset.Status.NotClosed, Run(open, 0.1).ResultStatus);
            var flipped = new DMesh3(box);
            flipped.ReverseOrientation();
            Assert.Equal(MeshOffset.Status.InsideOut, Run(flipped, 0.1).ResultStatus);
            // an inset deeper than half the thickness leaves nothing
            MeshOffset empty = Run(box, -0.6);
            Assert.Equal(MeshOffset.Status.Empty, empty.ResultStatus);
            Assert.Null(empty.Result);
        }

        [Fact]
        public void CertifyBand_MO1_BoxLowerSq_SoundAndFastPath()
        {
            ExactDyadic D(double x) => ExactDyadic.Of(x);
            var rnd = new Random(1650);

            // MO-1 fast path taken: box [0,1]^3, point (-3, 5, 0) -> gap (3, 4, 0) with mag (3, 5, 1)
            {
                var box = new AxisAlignedBox3d(Vector3d.Zero, Vector3d.One);
                var p = new Vector3d(-3, 5, 0);
                double gx = 3.0 - 3e-15 * 3.0;
                double gy = 4.0 - 3e-15 * 5.0;
                double expected = (gx * gx + gy * gy) * (1.0 - 1e-15);
                double actual = MeshOffset.box_lower_sq(box, p);
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual));
                // Point inside box hits fast zero path
                Assert.Equal(0.0, MeshOffset.box_lower_sq(box, new Vector3d(0.5, 0.5, 0.5)));
                // Non-finite coordinates (Inf and NaN) fall back safely to 0
                Assert.Equal(0.0, MeshOffset.box_lower_sq(new AxisAlignedBox3d(new Vector3d(double.NegativeInfinity, 0, 0), Vector3d.One), new Vector3d(0, 5, 0)));
                Assert.Equal(0.0, MeshOffset.box_lower_sq(new AxisAlignedBox3d(new Vector3d(double.NaN, 0, 0), Vector3d.One), new Vector3d(0, 5, 0)));
                Assert.Equal(0.0, MeshOffset.box_lower_sq(box, new Vector3d(double.NaN, 5, 0)));
            }

            // MO-1 soundness against exact widened box distance across scales (including nonzero low fallback -490 and high fallback +490)
            foreach (int exp in new[] { -1050, -490, -20, 0, 20, 490, 520 }) {
                double sc = Math.Pow(2, exp);
                for (int i = 0; i < 40; ++i) {
                    double x0 = (rnd.NextDouble() * 2 - 1) * sc, x1 = (rnd.NextDouble() * 2 - 1) * sc;
                    double y0 = (rnd.NextDouble() * 2 - 1) * sc, y1 = (rnd.NextDouble() * 2 - 1) * sc;
                    double z0 = (rnd.NextDouble() * 2 - 1) * sc, z1 = (rnd.NextDouble() * 2 - 1) * sc;
                    var box = new AxisAlignedBox3d(
                        new Vector3d(Math.Min(x0, x1), Math.Min(y0, y1), Math.Min(z0, z1)),
                        new Vector3d(Math.Max(x0, x1), Math.Max(y0, y1), Math.Max(z0, z1)));
                    var p = new Vector3d((rnd.NextDouble() * 4 - 2) * sc, (rnd.NextDouble() * 4 - 2) * sc, (rnd.NextDouble() * 4 - 2) * sc);
                    double lb = MeshOffset.box_lower_sq(box, p);
                    Assert.True(lb >= 0 && !double.IsNaN(lb) && !double.IsInfinity(lb));
                    // Exact squared distance to box widened by 8 * ulp(mag) on each axis
                    ExactDyadic exactWidenedSq = D(0);
                    for (int a = 0; a < 3; ++a) {
                        double mag = Math.Max(Math.Abs(p[a]), Math.Max(Math.Abs(box.Min[a]), Math.Abs(box.Max[a])));
                        ExactDyadic slack = D(8) * (D(ExactInterval.Up(mag)) - D(mag));
                        ExactDyadic gap = D(0);
                        if (p[a] < box.Min[a]) gap = D(box.Min[a]) - D(p[a]);
                        else if (p[a] > box.Max[a]) gap = D(p[a]) - D(box.Max[a]);
                        ExactDyadic adj = gap - slack;
                        if (adj.Sign > 0) exactWidenedSq = exactWidenedSq + adj * adj;
                    }
                    Assert.True(ExactDyadic.Compare(D(lb), exactWidenedSq) <= 0, $"MO-1 exp={exp} i={i}: lb={lb:R} > exact widened box d^2");
                }
            }
        }

        [Fact]
        public void CertifyBand_MO2_TriangleLower_SoundAndFastPath()
        {
            var rnd = new Random(1651);

            // MO-2 fast path taken & exact-oracle soundness across normal, UTM, subnormal, overflow, NaN, and degenerate cases
            {
                var triMesh = new DMesh3();
                triMesh.AppendTriangle(
                    triMesh.AppendVertex(new Vector3d(0, 0, 0)),
                    triMesh.AppendVertex(new Vector3d(2, 0, 0)),
                    triMesh.AppendVertex(new Vector3d(0, 2, 0)));
                // c = (0.5, 0.5, 3): q = (0.5, 0.5, 0), w = (0, 0, 3), dot = 9, absDot = 9 -> lo = 9*(1-1e-15), d = lo/3*(1-1e-15)
                double loRef = 9.0 - 1e-15 * 9.0;
                double expected = (loRef / 3.0) * (1.0 - 1e-15);
                double actual = MeshOffset.triangle_lower(triMesh, 0, new Vector3d(0.5, 0.5, 3.0));
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual));
                // Point on triangle and NaN point -> 0
                Assert.Equal(0.0, MeshOffset.triangle_lower(triMesh, 0, new Vector3d(0.5, 0.5, 0.0)));
                Assert.Equal(0.0, MeshOffset.triangle_lower(triMesh, 0, new Vector3d(double.NaN, 0.5, 3.0)));
                // Subnormal / huge coordinates fall back cleanly without NaN or exceeding exact distance
                foreach (double sc in new[] { Math.Pow(2, -520), Math.Pow(2, 500) }) {
                    var sm = new DMesh3();
                    sm.AppendTriangle(sm.AppendVertex(Vector3d.Zero), sm.AppendVertex(new Vector3d(sc, 0, 0)), sm.AppendVertex(new Vector3d(0, sc, 0)));
                    double loS = MeshOffset.triangle_lower(sm, 0, new Vector3d(0.25 * sc, 0.25 * sc, sc));
                    Assert.True(loS >= 0 && loS <= sc, $"sc={sc:R}: lo={loS:R}");
                }
            }
            foreach (double off in new[] { 0.0, 5.7e6 }) {
                for (int i = 0; i < 150; ++i) {
                    var m = new DMesh3();
                    Vector3d a = new Vector3d(off + rnd.NextDouble(), off + rnd.NextDouble(), off + rnd.NextDouble());
                    Vector3d b = a + new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1);
                    Vector3d c = a + new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1);
                    Vector3d p = a + new Vector3d(rnd.NextDouble() * 4 - 2, rnd.NextDouble() * 4 - 2, rnd.NextDouble() * 4 - 2);
                    m.AppendTriangle(m.AppendVertex(a), m.AppendVertex(b), m.AppendVertex(c));
                    double lo = MeshOffset.triangle_lower(m, 0, p);
                    double hi = MeshOffset.triangle_upper(m, 0, p);
                    Assert.True(lo >= 0 && lo <= hi, $"MO-2 off={off} i={i}: lo={lo:R} > hi={hi:R}");
                    // Certified strictly against exact distance oracle (lo < exact <= hi whenever lo > 0)
                    Assert.True(CertifiedPointMeshDistance.AtLeastDistance(m, p, hi), $"CTB-2 off={off} i={i}: hi={hi:R} < exact");
                    if (lo > 0)
                        Assert.False(CertifiedPointMeshDistance.AtLeastDistance(m, p, lo), $"MO-2 off={off} i={i}: lo={lo:R} >= exact");
                }
            }
        }

        [Fact]
        public void CertifyBand_MO3_BaryRadiusUpper_SoundAndFastPath()
        {
            ExactDyadic D(double x) => ExactDyadic.Of(x);
            var rnd = new Random(1652);

            // MO-3 bary_radius_upper fast path taken, all 3 corner shortcuts, NaN/high-r2 fallback, and exact-dyadic soundness
            {
                Vector3d v0 = new Vector3d(1, 0, 0), v1 = new Vector3d(0, 1, 0), v2 = new Vector3d(0, 0, 1);
                Vector3d c = new Vector3d(0.25, 0.25, 0.25);
                // All 3 exact corners delegate to CTB-1 LengthUpper
                Assert.Equal(
                    BitConverter.DoubleToInt64Bits(CertifiedTriangleBounds.LengthUpper(c, v0)),
                    BitConverter.DoubleToInt64Bits(MeshOffset.bary_radius_upper(c, v0, v1, v2, new Vector3d(1, 0, 0))));
                Assert.Equal(
                    BitConverter.DoubleToInt64Bits(CertifiedTriangleBounds.LengthUpper(c, v1)),
                    BitConverter.DoubleToInt64Bits(MeshOffset.bary_radius_upper(c, v0, v1, v2, new Vector3d(0, 1, 0))));
                Assert.Equal(
                    BitConverter.DoubleToInt64Bits(CertifiedTriangleBounds.LengthUpper(c, v2)),
                    BitConverter.DoubleToInt64Bits(MeshOffset.bary_radius_upper(c, v0, v1, v2, new Vector3d(0, 0, 1))));
                // Interior dyadic barycentric point hits MO-3 fast path
                Vector3d l = new Vector3d(0.5, 0.25, 0.25);
                double r2 = (0.25 - 0.5) * (0.25 - 0.5);
                double e = 0.5 + 0.25 + 0.25;
                double expected = Math.Sqrt(r2) * (1.0 + 1e-15) + 5e-16 * e;
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(MeshOffset.bary_radius_upper(c, v0, v1, v2, l)));
                // Normal e (~1) with huge c (1e150 -> r2 = 1e300 >= NormalSqHi) triggers fallback cleanly
                double farR = MeshOffset.bary_radius_upper(new Vector3d(1e150, 0, 0), v0, v1, v2, l);
                Assert.True(farR >= 1e150 - 1.0 && !double.IsNaN(farR));
                // NaN input does not produce a finite bogus radius (box_of/box_radius fallback)
                double nanR = MeshOffset.bary_radius_upper(new Vector3d(double.NaN, 0, 0), v0, v1, v2, l);
                Assert.True(double.IsNaN(nanR) || double.IsPositiveInfinity(nanR));
            }
            foreach (int exp in new[] { -520, -20, 0, 20, 500 }) {
                double sc = Math.Pow(2, exp);
                for (int i = 0; i < 60; ++i) {
                    Vector3d v0 = new Vector3d((rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc);
                    Vector3d v1 = new Vector3d((rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc);
                    Vector3d v2 = new Vector3d((rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc);
                    int k0 = rnd.Next(1, 15), k1 = rnd.Next(1, 16 - k0), k2 = 16 - k0 - k1;
                    Vector3d l = new Vector3d(k0 / 16.0, k1 / 16.0, k2 / 16.0);
                    Vector3d c = new Vector3d((rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc, (rnd.NextDouble() * 2 - 1) * sc);
                    double r = MeshOffset.bary_radius_upper(c, v0, v1, v2, l);
                    Assert.True(r >= 0 && !double.IsNaN(r));
                    if (double.IsPositiveInfinity(r)) continue;
                    ExactDyadic qx = D(l.x) * D(v0.x) + D(l.y) * D(v1.x) + D(l.z) * D(v2.x);
                    ExactDyadic qy = D(l.x) * D(v0.y) + D(l.y) * D(v1.y) + D(l.z) * D(v2.y);
                    ExactDyadic qz = D(l.x) * D(v0.z) + D(l.y) * D(v1.z) + D(l.z) * D(v2.z);
                    ExactDyadic dx = D(c.x) - qx, dy = D(c.y) - qy, dz = D(c.z) - qz;
                    ExactDyadic exactSq = dx * dx + dy * dy + dz * dz;
                    Assert.True(ExactDyadic.Compare(D(r) * D(r), exactSq) >= 0, $"MO-3 exp={exp} i={i}: r={r:R} < exact |c - q*|");
                }
            }
        }

        [Fact]
        public void CertifyBand_MO4_TriAabbLowerSq_SoundAndFastPath()
        {
            ExactDyadic D(double x) => ExactDyadic.Of(x);
            var rnd = new Random(1653);

            // MO-4 tri_aabb_lower_sq fast path taken, NaN safety on individual axes, and exact-dyadic soundness
            Vector3d a = Vector3d.Zero, b = new Vector3d(1, 0, 0), c = new Vector3d(0, 1, 0);
            double expected = 25.0 * (1.0 - 1e-15);
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(expected),
                BitConverter.DoubleToInt64Bits(MeshOffset.tri_aabb_lower_sq(a, b, c, new Vector3d(-3, 5, 0))));
            // NaN on any axis must return 0 (never swallow NaN and return nonzero from remaining axes)
            Assert.Equal(0.0, MeshOffset.tri_aabb_lower_sq(new Vector3d(double.NaN, 0, 0), b, c, new Vector3d(0, 5, 0)));
            Assert.Equal(0.0, MeshOffset.tri_aabb_lower_sq(a, b, c, new Vector3d(double.NaN, 5, 0)));
            Assert.Equal(0.0, MeshOffset.tri_aabb_lower_sq(a, b, c, new Vector3d(0, 5, double.NaN)));
            // Out-of-range scales return 0
            Assert.Equal(0.0, MeshOffset.tri_aabb_lower_sq(Vector3d.Zero, Vector3d.Zero, Vector3d.Zero, new Vector3d(1e200, 0, 0)));
            // 1D opposite-sign non-Sterbenz exact-dyadic soundness (catches dropping (1 - 1e-15))
            for (int i = 0; i < 200; ++i) {
                double lo = 1.0 + rnd.NextDouble(), px = -(0.5 + rnd.NextDouble() * 0.5);
                double lb = MeshOffset.tri_aabb_lower_sq(new Vector3d(lo, 0, 0), new Vector3d(lo + 1, 1, 0), new Vector3d(lo + 1, 0, 1), new Vector3d(px, 0.25, 0.25));
                ExactDyadic g = D(lo) - D(px);
                Assert.True(ExactDyadic.Compare(D(lb), g * g) <= 0, $"MO-4 1D i={i}: lb={lb:R} > exact gap^2");
            }
        }

        [Fact]
        public void CertifyBand_SignedDistanceBounds_MatchesExactOracleAndSign()
        {
            // Direct oracle check of signed_distance_bounds (dynamic BVH ULoSq tightening + MO-4 triangle prefilter):
            // catches unsound box or triangle pruning on random points near a sphere and a box, at origin and UTM offsets.
            var rnd = new Random(1654);
            var utm = new Vector3d(632117.25, 5712043.5, 113.75);

            void CheckMesh(string label, DMesh3 mesh, int samples)
            {
                var tree = new DMeshAABBTree3(mesh, true);
                AxisAlignedBox3d bounds = mesh.CachedBounds;
                Vector3d center = bounds.Center;
                double extent = bounds.Extents.Max;
                for (int i = 0; i < samples; ++i) {
                    Vector3d p = center + new Vector3d(
                        (rnd.NextDouble() * 3.0 - 1.5) * extent,
                        (rnd.NextDouble() * 3.0 - 1.5) * extent,
                        (rnd.NextDouble() * 3.0 - 1.5) * extent);
                    MeshOffset.signed_distance_bounds(mesh, tree, p, out double sLo, out double sHi);
                    Assert.True(MathUtil.IsFinite(sLo) && MathUtil.IsFinite(sHi) && sLo <= sHi,
                        $"{label} i={i}: invalid bounds [{sLo:R}, {sHi:R}]");
                    double uHi = Math.Max(Math.Abs(sLo), Math.Abs(sHi));
                    Assert.True(CertifiedPointMeshDistance.AtLeastDistance(mesh, p, uHi),
                        $"{label} i={i}: uHi={uHi:R} < exact distance");
                    if (sLo > 0) {
                        Assert.False(tree.IsInside(p), $"{label} i={i}: sLo={sLo:R} > 0 but point is inside");
                        Assert.False(CertifiedPointMeshDistance.AtLeastDistance(mesh, p, ExactInterval.Down(sLo)),
                            $"{label} i={i}: sLo={sLo:R} > exact distance (unsound prune)");
                    } else if (sHi < 0) {
                        double uLo = -sHi;
                        Assert.True(tree.IsInside(p), $"{label} i={i}: sHi={sHi:R} < 0 but point is outside");
                        Assert.False(CertifiedPointMeshDistance.AtLeastDistance(mesh, p, ExactInterval.Down(uLo)),
                            $"{label} i={i}: |sHi|={uLo:R} > exact distance (unsound prune)");
                    } else {
                        Assert.Equal(-sHi, sLo);
                    }
                }
            }

            DMesh3 sphere = new Sphere3Generator_NormalizedCube { Radius = 1.0, EdgeVertices = 7 }.Generate().MakeDMesh();
            CheckMesh("sphere", sphere, 60);

            DMesh3 sphereUtm = new DMesh3(sphere);
            MeshTransforms.Translate(sphereUtm, utm);
            CheckMesh("sphere-utm", sphereUtm, 40);

            DMesh3 box = Box(Vector3d.Zero, Vector3d.One);
            CheckMesh("box", box, 60);

            DMesh3 boxUtm = new DMesh3(box);
            MeshTransforms.Translate(boxUtm, utm);
            CheckMesh("box-utm", boxUtm, 40);
        }

        [Fact]
        public void CertifyBand_SignReuseAndScaleInvariance()
        {
            // Ball-connected sign reuse MUST NOT misclassify a triangle crossing the mesh surface:
            // 1) large triangle straddling x = 1 face of unit box [0,1]^3 (one corner inside at x=0.5, two outside at x=1.5)
            {
                DMesh3 input = Box(Vector3d.Zero, Vector3d.One);
                var straddle = new DMesh3();
                straddle.AppendTriangle(
                    straddle.AppendVertex(new Vector3d(0.5, 0.5, 0.5)),
                    straddle.AppendVertex(new Vector3d(1.5, 0.2, 0.5)),
                    straddle.AppendVertex(new Vector3d(1.5, 0.8, 0.5)));
                // Centroid is at x = 1.167 (outside, uLo = 0.167 < r ~ 0.67), while corner (0.5,0.5,0.5) is inside (sd = -0.5).
                // For target d = 0.2, true max |sd - d| >= |-0.5 - 0.2| = 0.7 -> MUST NOT certify at tol = 0.4!
                Assert.False(MeshOffset.CertifyBand(input, straddle, 0.2, 0.4, out double dev, out int unc, maxDepth: 6, parallel: false));
                Assert.True(dev >= 0.7 - 1e-12 && unc == 1, $"straddle dev={dev:R} unc={unc}");
                // Parallel must match serial bit-for-bit
                Assert.False(MeshOffset.CertifyBand(input, straddle, 0.2, 0.4, out double devPar, out int uncPar, maxDepth: 6, parallel: true));
                Assert.Equal(BitConverter.DoubleToInt64Bits(dev), BitConverter.DoubleToInt64Bits(devPar));
                Assert.Equal(unc, uncPar);
            }

            // 2) Surface-node SignWitness inheritance: depth-0 centroid c0 = (1.5, 0.5, 0.5) is outside (uLo = 0.5, sign = +1);
            //    depth-1 child-0 centroid c1 = (1.0, 0.5, 0.5) lies directly on the x = 1 face (uLo = 0, signOut = 0);
            //    depth-2 sub-child centroid c2 = (0.75, 0.5, 0.5) is inside (sd = -0.25, |c2 - c1| = 0.25 < 0.5 = parentULo).
            //    Decoupling (c1, parentULo, +1) would falsely reuse +1 at c2..c4 and certify at d = 0.5, tol = 0.6.
            {
                DMesh3 input = Box(Vector3d.Zero, Vector3d.One);
                var surfaceChild = new DMesh3();
                surfaceChild.AppendTriangle(
                    surfaceChild.AppendVertex(new Vector3d(0.5, 0.5, 0.5)),
                    surfaceChild.AppendVertex(new Vector3d(2.0, 0.25, 0.5)),
                    surfaceChild.AppendVertex(new Vector3d(2.0, 0.75, 0.5)));
                Assert.False(MeshOffset.CertifyBand(input, surfaceChild, 0.5, 0.6, out double dev, out int unc, maxDepth: 4, parallel: false));
                Assert.True(dev >= 0.75 - 1e-12 && unc == 1, $"surfaceChild dev={dev:R} unc={unc}");
            }

            // 3) 2^k scale invariance of CertifyBand (serial == parallel, exact bit scaling)
            {
                DMesh3 input = Box(Vector3d.Zero, Vector3d.One);
                MeshOffset op = Run(input, 0.1, x => { x.RelativeCellSize = 0.5; x.UseParallel = false; });
                AssertGood(op);
                double tol = 0.5 * op.UsedCellSize;
                Assert.True(MeshOffset.CertifyBand(input, op.Result, 0.1, tol, out double dev0, out int unc0, 6, false));
                Assert.True(MeshOffset.CertifyBand(input, op.Result, 0.1, tol, out double dev0Par, out int unc0Par, 6, true));
                Assert.Equal(BitConverter.DoubleToInt64Bits(dev0), BitConverter.DoubleToInt64Bits(dev0Par));
                Assert.Equal(unc0, unc0Par);
                foreach (double sc in new[] { Math.Pow(2, -10), Math.Pow(2, 10) }) {
                    DMesh3 inS = new DMesh3(input), resS = new DMesh3(op.Result);
                    MeshTransforms.Scale(inS, sc);
                    MeshTransforms.Scale(resS, sc);
                    Assert.True(MeshOffset.CertifyBand(inS, resS, 0.1 * sc, tol * sc, out double devS, out int uncS, 6, false));
                    Assert.Equal(BitConverter.DoubleToInt64Bits(dev0 * sc), BitConverter.DoubleToInt64Bits(devS));
                    Assert.Equal(unc0, uncS);
                }
            }
        }
    }
}
