using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;
using static geometry3Sharp.Tests.IntrinsicGeodesicsTests;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Intrinsic Delaunay refinement (vertex insertion, Sharp, Soliman and Crane 2019) and the common
    /// subdivision of the intrinsic and the input triangulation.
    /// </summary>
    public class IntrinsicRefinementTests
    {
        readonly ITestOutputHelper output;
        public IntrinsicRefinementTests(ITestOutputHelper output) { this.output = output; }

        static void AssertConsistent(IntrinsicTriangulation T)
        {
            string err;
            Assert.True(T.CheckConsistency(out err), err);
        }

        static double TotalArea(IntrinsicTriangulation T)
        {
            return Enumerable.Range(0, T.TriangleCount).Sum(t => T.TriangleArea(t));
        }

        static int NegativeWeights(IntrinsicTriangulation T, bool boundaryOnly)
        {
            int n = 0;
            for (int h = 0; h < T.HalfedgeCount; ++h) {
                if (T.Twin(h) >= 0 && (boundaryOnly || T.Twin(h) < h)) continue;
                if (T.CotanWeight(h) < -1e-9) n++;
            }
            return n;
        }

        // in the plane every intrinsic edge is the straight segment between the positions of its vertices
        static double PlanarLengthError(IntrinsicTriangulation T)
        {
            double e = 0;
            for (int h = 0; h < T.HalfedgeCount; ++h)
                e = Math.Max(e, Math.Abs(T.Length(h) - T.VertexPosition(T.Tail(h)).Distance(T.VertexPosition(T.Head(h)))));
            return e;
        }

        static double TraceEndError(IntrinsicTriangulation T)
        {
            double e = 0;
            for (int h = 0; h < T.HalfedgeCount; ++h) {
                var path = T.TraceEdge(h);
                e = Math.Max(e, path[path.Count - 1].Distance(T.VertexPosition(T.Head(h))));
            }
            return e;
        }

        static double MinAngleDeg(IntrinsicTriangulation T, int t)
        {
            return Math.Min(T.CornerAngle(3 * t), Math.Min(T.CornerAngle(3 * t + 1), T.CornerAngle(3 * t + 2))) * 180 / Math.PI;
        }

        // ---------------------------------------------------------------- refinement

        // Guide claim: geodesics-and-uv#refinement
        [Fact]
        public void Refine_ObtuseBoundary_AllCotanWeightsNonNegative()
        {
            // the bottom and top rows have boundary edges opposite 169 degree angles: flips cannot fix them
            DMesh3 mesh = ObtusePlane(10, 100, 1.0, 0.05);
            var flipped = new IntrinsicTriangulation(mesh);
            flipped.FlipToDelaunay();
            int negBefore = NegativeWeights(flipped, true);
            Assert.True(negBefore >= 10, $"{negBefore} negative boundary weights after flips");

            var T = new IntrinsicTriangulation(mesh);
            double area0 = TotalArea(T);
            var r = T.DelaunayRefine(0);
            output.WriteLine(r.ToString());
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            Assert.True(r.BoundarySplits > 0 && r.CircumcenterInsertions == 0);
            Assert.Equal(r.InsertedVertices, T.VertexCount - T.InputVertexCount);
            Assert.Equal(0, r.NegativeWeights);
            Assert.Equal(0, NegativeWeights(T, false));
            Assert.True(r.MinCotanWeight > -1e-9);
            Assert.True(T.IsDelaunay());
            AssertConsistent(T);
            Assert.Equal(area0, TotalArea(T), 9);
            Assert.True(PlanarLengthError(T) < 1e-9, $"{PlanarLengthError(T)}");
            // the inserted vertices lie on the boundary of the plane (the bottom and top rows, and the zigzag sides,
            // where the concentric shells around the 11 degree corners can put a split)
            var boundary = mesh.BoundaryEdgeIndices().Select(e => new Segment3d(mesh.GetVertex(mesh.GetEdgeV(e).a), mesh.GetVertex(mesh.GetEdgeV(e).b))).ToList();
            for (int i = T.InputVertexCount; i < T.VertexCount; ++i) {
                Assert.True(T.IsBoundaryVertex(i));
                Assert.Equal(-1, T.VertexID(i));
                Vector3d p = T.VertexPosition(i);
                Assert.True(boundary.Min(seg => seg.DistanceSquared(p)) < 1e-24, $"{p}");
            }
            // the cotan Laplacian has no positive off-diagonal entries (a maximum principle)
            foreach (var kv in T.CotanLaplacian().NonZeros())
                if (kv.Key.a != kv.Key.b) Assert.True(kv.Value <= 1e-9, $"positive off-diagonal {kv.Value}");
        }

        [Fact]
        public void Refine_Sphere_MinimumAngleBound()
        {
            DMesh3 mesh = RingSphere(1, 60, 12);
            var flipped = new IntrinsicTriangulation(mesh);
            flipped.FlipToDelaunay();
            Assert.True(new IntrinsicTriangulation(mesh).MinAngle() * 180 / Math.PI < 12);
            Assert.True(flipped.MinAngle() * 180 / Math.PI < 28, $"{flipped.MinAngle() * 180 / Math.PI}");

            var T = new IntrinsicTriangulation(mesh);
            double area0 = TotalArea(T);
            var r = T.DelaunayRefine(30);
            output.WriteLine(r.ToString());
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            Assert.True(r.CircumcenterInsertions > 0);
            Assert.Equal(0, r.SkippedTriangles);
            Assert.True(T.MinAngle() * 180 / Math.PI >= 30 - 1e-9, $"min angle {T.MinAngle() * 180 / Math.PI}");
            Assert.True(r.MinAngle >= 30 - 1e-9);
            Assert.True(T.IsDelaunay());
            AssertConsistent(T);
            Assert.Equal(area0, TotalArea(T), 9);
            // the inserted vertices lie on the input surface, and the traced edges end at their heads
            var spatial = new DMeshAABBTree3(mesh, true);
            for (int i = T.InputVertexCount; i < T.VertexCount; ++i) {
                Vector3d p = T.VertexPosition(i);
                int tid = spatial.FindNearestTriangle(p);
                double dist = Math.Sqrt(MeshQueries.TriangleDistance(mesh, tid, p).DistanceSquared);
                Assert.True(dist < 1e-8, $"{dist}");
            }
            Assert.True(TraceEndError(T) < 1e-9, $"{TraceEndError(T)}");
        }

        [Fact]
        public void Refine_ObtusePlane_AngleBoundExceptAtSmallInputAngles()
        {
            // the left and right sides zigzag with 11 degree corners: those triangles cannot be improved
            DMesh3 mesh = ObtusePlane(10, 100, 1.0, 0.05);
            var T = new IntrinsicTriangulation(mesh);
            var r = T.DelaunayRefine(25);
            output.WriteLine(r.ToString());
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            Assert.True(r.SkippedTriangles > 0);
            Assert.Equal(0, r.RemainingBadTriangles);
            Assert.Equal(0, NegativeWeights(T, false));
            AssertConsistent(T);
            Assert.True(PlanarLengthError(T) < 1e-9, $"{PlanarLengthError(T)}");
            int bad = 0;
            for (int t = 0; t < T.TriangleCount; ++t) {
                if (MinAngleDeg(T, t) >= 25 - 1e-9) continue;
                bad++;
                Index3i tv = T.GetTriangleIndices(t);
                double xmin = Math.Min(T.VertexPosition(tv.a).x, Math.Min(T.VertexPosition(tv.b).x, T.VertexPosition(tv.c).x));
                double xmax = Math.Max(T.VertexPosition(tv.a).x, Math.Max(T.VertexPosition(tv.b).x, T.VertexPosition(tv.c).x));
                Assert.True(xmin <= 0.5 + 1e-9 || xmax >= 9.5 - 1e-9, $"bad triangle away from the zigzag sides: {xmin}..{xmax}");
            }
            Assert.Equal(r.SkippedTriangles, bad);
        }

        // Guide claim: geodesics-and-uv#refinement
        [Fact]
        public void Refine_InsertionLimit_ReportsStatus()
        {
            DMesh3 mesh = RingSphere(1, 60, 12);
            var T = new IntrinsicTriangulation(mesh);
            var r = T.DelaunayRefine(28, 5);
            Assert.Equal(IntrinsicRefinementStatus.InsertionLimitReached, r.Status);
            Assert.Equal(5, r.InsertedVertices);
            Assert.True(r.RemainingBadTriangles > 0);
            Assert.True(T.IsDelaunay());
            AssertConsistent(T);
            // continuing reaches the bound
            r = T.DelaunayRefine(28);
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            Assert.True(T.MinAngle() * 180 / Math.PI >= 28 - 1e-9);
        }

        // Guide claim: geodesics-and-uv#intrinsic
        [Fact]
        public void InsertVertex_SplitEdge_KeepGeometryAndSignposts()
        {
            DMesh3 mesh = Grid(4, 5, (x, y) => 0);
            var T = new IntrinsicTriangulation(mesh);
            double area0 = TotalArea(T);
            Vector2d q0, q1, q2;
            T.GetTriangleLayout(3, out q0, out q1, out q2);
            Assert.Equal(-1, T.InsertVertex(3, 2 * q1));                  // outside
            int v = T.InsertVertex(3, (q0 + q1 + q2) / 3);
            Assert.Equal(T.InputVertexCount, v);
            Assert.True(T.IsInserted(v) && T.IsBoundaryVertex(v) == false);
            AssertConsistent(T);
            // an interior and a boundary edge
            int hi = Enumerable.Range(0, T.HalfedgeCount).First(h => T.Twin(h) >= 0 && T.IsInserted(T.Tail(h)) == false && T.IsInserted(T.Head(h)) == false);
            int hb = Enumerable.Range(0, T.HalfedgeCount).First(h => T.Twin(h) < 0);
            Vector3d a = T.VertexPosition(T.Tail(hi)), b = T.VertexPosition(T.Head(hi));
            int m = T.SplitEdge(hi, 0.3);
            Assert.True(m > v);
            Assert.True(T.VertexPosition(m).Distance(a + 0.3 * (b - a)) < 1e-12);
            Vector3d c = T.VertexPosition(T.Tail(hb)), d = T.VertexPosition(T.Head(hb));
            int mb = T.SplitEdge(hb, 0.5);
            Assert.True(T.IsBoundaryVertex(mb));
            Assert.True(T.VertexPosition(mb).Distance(0.5 * (c + d)) < 1e-12);
            Assert.Equal(-1, T.SplitEdge(hb, 1.0));
            AssertConsistent(T);
            Assert.Equal(area0, TotalArea(T), 12);
            Assert.True(PlanarLengthError(T) < 1e-12);
            // insertions keep working after flips
            T.FlipToDelaunay();
            T.DelaunayRefine(30);
            AssertConsistent(T);
            Assert.True(PlanarLengthError(T) < 1e-9);
            Assert.True(TraceEndError(T) < 1e-9);
        }

        [Fact]
        public void BuildDelaunay_RefinedLaplacianHasNoNegativeWeights()
        {
            DMesh3 mesh = ObtusePlane(6, 20, 1.0, 0.05);
            IntrinsicRefinementResult r;
            var T0 = IntrinsicTriangulation.BuildDelaunay(mesh, false, out r);
            Assert.Null(r);
            Assert.True(T0.CotanLaplacian().NonZeros().Any(kv => kv.Key.a != kv.Key.b && kv.Value > 1e-9));
            var T = IntrinsicTriangulation.BuildDelaunay(mesh, true, out r, 0);
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            var L = T.CotanLaplacian();
            Assert.Equal(T.VertexCount, L.Size.a);
            Assert.False(L.NonZeros().Any(kv => kv.Key.a != kv.Key.b && kv.Value > 1e-9));
            // linear precision: L x = 0 at interior vertices for the coordinate functions (x, y)
            double[] x = new double[T.VertexCount], y = new double[T.VertexCount];
            for (int i = 0; i < T.VertexCount; ++i) { x[i] = T.VertexPosition(i).x; y[i] = T.VertexPosition(i).y; }
            double[] Lx = new double[T.VertexCount], Ly = new double[T.VertexCount];
            L.Multiply(x, Lx); L.Multiply(y, Ly);
            for (int i = 0; i < T.VertexCount; ++i)
                if (T.IsBoundaryVertex(i) == false) Assert.True(Math.Abs(Lx[i]) + Math.Abs(Ly[i]) < 1e-8, $"{Lx[i]} {Ly[i]}");
            Assert.Equal(TotalArea(T), T.VertexAreas().Sum(), 9);
        }

        /// <summary>
        /// Planar wedge with a corner of the given angle at the origin: rays of length L, a polar grid of
        /// rings and spokes.
        /// </summary>
        static DMesh3 Wedge(double angleDeg, double L, int rings, int spokes)
        {
            DMesh3 mesh = new DMesh3();
            double a = angleDeg * Math.PI / 180;
            int apex = mesh.AppendVertex(Vector3d.Zero);
            var ring = new List<int[]>();
            for (int r = 1; r <= rings; ++r) {
                int[] row = new int[spokes + 1];
                double rad = L * r / rings;
                for (int s = 0; s <= spokes; ++s) {
                    double t = a * s / spokes;
                    row[s] = mesh.AppendVertex(new Vector3d(rad * Math.Cos(t), rad * Math.Sin(t), 0));
                }
                ring.Add(row);
            }
            for (int s = 0; s < spokes; ++s) mesh.AppendTriangle(apex, ring[0][s], ring[0][s + 1]);
            for (int r = 0; r + 1 < rings; ++r)
                for (int s = 0; s < spokes; ++s) {
                    mesh.AppendTriangle(ring[r][s], ring[r + 1][s], ring[r + 1][s + 1]);
                    mesh.AppendTriangle(ring[r][s], ring[r + 1][s + 1], ring[r][s + 1]);
                }
            return mesh;
        }

        [Fact]
        public void Refine_Wedges_AllSucceed()
        {
            // corners from 5 to 55 degrees (all small input angles); 45 degrees, 3 rings, 1 spoke needs a bad
            // triangle to be looked at again after its circumcenter split a boundary edge instead
            foreach (double ang in new[] { 5.0, 10, 20, 30, 45, 55 })
                foreach (int rings in new[] { 3, 10 })
                    foreach (int sp in new[] { 1, 3 }) {
                        var T = new IntrinsicTriangulation(Wedge(ang, 10, rings, sp));
                        var r = T.DelaunayRefine(30, 3000);
                        Assert.True(r.Status == IntrinsicRefinementStatus.Success, $"{ang} {rings} {sp}: {r}");
                        Assert.Equal(0, r.RemainingBadTriangles);
                        Assert.Equal(0, r.NegativeWeights);
                        AssertConsistent(T);
                        Assert.True(PlanarLengthError(T) < 1e-9);
                    }
        }

        [Fact]
        public void Refine_SmallInputAngle_Terminates()
        {
            // a 15 degree corner: near it no triangulation meets a 25 degree bound; the triangles there are
            // skipped (their shortest edge joins the two sides of the corner) and the refinement terminates
            DMesh3 mesh = Wedge(15, 10, 10, 3);
            var T = new IntrinsicTriangulation(mesh);
            var r = T.DelaunayRefine(25, 5000);
            output.WriteLine(r.ToString());
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            Assert.True(r.SkippedTriangles > 0);
            Assert.True(r.InsertedVertices < 1000, $"{r.InsertedVertices}");
            Assert.Equal(0, r.NegativeWeights);
            AssertConsistent(T);
            Assert.True(PlanarLengthError(T) < 1e-9);
            for (int t = 0; t < T.TriangleCount; ++t) {
                if (MinAngleDeg(T, t) >= 25 - 1e-9) continue;
                Index3i tv = T.GetTriangleIndices(t);
                double rmin = Math.Min(T.VertexPosition(tv.a).Length, Math.Min(T.VertexPosition(tv.b).Length, T.VertexPosition(tv.c).Length));
                Assert.True(rmin < 2.6, $"bad triangle away from the corner at distance {rmin}");
            }
        }

        [Fact]
        public void InsertVertex_SplitEdge_CurvedSurface()
        {
            // at curved vertices signpost angles are scaled (angle sums below 2 pi): the new signposts must be too
            DMesh3 mesh = RingSphere(1, 20, 8);
            var T = new IntrinsicTriangulation(mesh);
            T.FlipToDelaunay();
            double area0 = TotalArea(T);
            var rnd = new Random(3);
            for (int k = 0; k < 40; ++k) {
                int t = rnd.Next(T.TriangleCount);
                Vector2d q0, q1, q2;
                T.GetTriangleLayout(t, out q0, out q1, out q2);
                if (k % 2 == 0) Assert.True(T.InsertVertex(t, (q0 + q1 + q2) / 3) >= 0);
                else Assert.True(T.SplitEdge(3 * t + rnd.Next(3), 0.25 + 0.5 * rnd.NextDouble()) >= 0);
                AssertConsistent(T);
            }
            Assert.Equal(area0, TotalArea(T), 9);
            Assert.True(TraceEndError(T) < 1e-9, $"{TraceEndError(T)}");
            var spatial = new DMeshAABBTree3(mesh, true);
            for (int i = T.InputVertexCount; i < T.VertexCount; ++i) {
                Vector3d p = T.VertexPosition(i);
                Assert.True(Math.Sqrt(MeshQueries.TriangleDistance(mesh, spatial.FindNearestTriangle(p), p).DistanceSquared) < 1e-8);
            }
            T.FlipToDelaunay();
            AssertConsistent(T);
            CheckSubdivision(mesh, T, output);
        }

        [Fact]
        public void Flips_AtBoundaryVertexWithLargeAngleSum_KeepSignposts()
        {
            // a pleated fan around a boundary vertex: angle sum above 2 pi, so its signposts must not wrap
            DMesh3 mesh = new DMesh3();
            int c = mesh.AppendVertex(Vector3d.Zero);
            int n = 24;
            var ring = new int[n + 1];
            for (int k = 0; k <= n; ++k) {
                double a = Math.PI * k / n;
                double rad = (k % 2 == 0) ? 1 : 0.3;
                ring[k] = mesh.AppendVertex(new Vector3d(rad * Math.Cos(a), rad * Math.Sin(a), (k % 2 == 0) ? 0.6 : -0.2));
            }
            for (int k = 0; k < n; ++k) mesh.AppendTriangle(c, ring[k], ring[k + 1]);
            var T = new IntrinsicTriangulation(mesh);
            Assert.True(T.AngleSum(T.VertexIndex(c)) > 2.5 * Math.PI, $"{T.AngleSum(T.VertexIndex(c))}");
            Assert.True(T.FlipToDelaunay() > 0);
            AssertConsistent(T);
            var r = T.DelaunayRefine(25);
            output.WriteLine(r.ToString());
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            AssertConsistent(T);
            Assert.True(TraceEndError(T) < 1e-9, $"{TraceEndError(T)}");
            CheckSubdivision(mesh, T, output);
        }

        [Fact]
        public void TraceEdge_JitteredGrid_BoundaryEdgesReachTheirHead()
        {
            // along a boundary edge the rounded cross product can point slightly outwards: the walk must
            // slide along the edge, not stop at its start
            DMesh3 mesh = Grid(4, 8, (x, y) => 0);
            var rnd = new Random(2);
            foreach (int v in mesh.VertexIndices().ToList())
                if (mesh.IsBoundaryVertex(v) == false) {
                    Vector3d p = mesh.GetVertex(v);
                    double dx = 0.9 * (rnd.NextDouble() - 0.5) * 4 / 8, dy = 0.9 * (rnd.NextDouble() - 0.5) * 4 / 8;
                    mesh.SetVertex(v, p + new Vector3d(dx, dy, 0));
                }
            var T = new IntrinsicTriangulation(mesh);
            Assert.True(TraceEndError(T) < 1e-9, $"input {TraceEndError(T)}");
            T.FlipToDelaunay();
            Assert.True(TraceEndError(T) < 1e-9, $"flipped {TraceEndError(T)}");
            T.DelaunayRefine(25);
            Assert.True(TraceEndError(T) < 1e-9, $"refined {TraceEndError(T)}");
            CheckSubdivision(mesh, T, output);
        }

        [Fact]
        public void Refine_LongWedgeSides_SkipsOnlyTrianglesSpanningTheCorner()
        {
            // a 15 degree wedge whose sides are single input edges of length 10: a bad triangle may only be
            // skipped if its small angle is at the corner or its shortest edge joins the two sides
            double a = 15 * Math.PI / 180;
            DMesh3 mesh = new DMesh3();
            int o = mesh.AppendVertex(Vector3d.Zero);
            int va = mesh.AppendVertex(new Vector3d(10, 0, 0));
            int vb = mesh.AppendVertex(new Vector3d(10 * Math.Cos(a), 10 * Math.Sin(a), 0));
            int vc = mesh.AppendVertex(new Vector3d(9.2, 1.0, 0));       // inside, near the far side
            mesh.AppendTriangle(o, va, vc);
            mesh.AppendTriangle(o, vc, vb);
            mesh.AppendTriangle(va, vb, vc);
            var T = new IntrinsicTriangulation(mesh);
            // two close points on the side O-A, far from the corner: a short boundary edge on one side only
            int hOA = Enumerable.Range(0, T.HalfedgeCount).First(h => T.Twin(h) < 0 && T.VertexID(T.Tail(h)) == o && T.VertexID(T.Head(h)) == va);
            Assert.True(T.SplitEdge(hOA, 0.8) >= 0);
            Assert.True(T.SplitEdge(hOA, 0.99) >= 0);       // hOA now runs from O to the first point
            var r = T.DelaunayRefine(25, 5000);
            output.WriteLine(r.ToString());
            Assert.Equal(IntrinsicRefinementStatus.Success, r.Status);
            Func<Vector3d, int> side = (p) => p.Length < 1e-9 ? 0 : Math.Abs(p.y) < 1e-9 ? 1 : Math.Abs(p.y - Math.Tan(a) * p.x) < 1e-9 ? 2 : -1;
            int skipped = 0;
            for (int t = 0; t < T.TriangleCount; ++t) {
                if (MinAngleDeg(T, t) >= 25 - 1e-9) continue;
                skipped++;
                int hm = 3 * t;
                for (int k = 1; k < 3; ++k) if (T.CornerAngle(3 * t + k) < T.CornerAngle(hm)) hm = 3 * t + k;
                if (side(T.VertexPosition(T.Tail(hm))) == 0) continue;            // small angle at the corner
                int e = IntrinsicTriangulation.Next(hm);                          // shortest edge
                int sa = side(T.VertexPosition(T.Tail(e))), sb = side(T.VertexPosition(T.Head(e)));
                Assert.True(sa > 0 && sb > 0 && sa != sb, $"skipped triangle {t} (min angle {MinAngleDeg(T, t)}) whose shortest edge does not join the two sides ({sa}, {sb})");
            }
            Assert.Equal(r.SkippedTriangles, skipped);
        }

        [Fact]
        public void CommonSubdivision_TraceRecordedOnTheLaterInputTriangle()
        {
            // a split interior input edge: the piece from the far end is traced from the triangle on the other
            // side of the input edge, which can come later in the input order than the near triangle
            // a triangle split into four with the center triangle last: all three of its edges are traced
            // from the neighbours, which come earlier in the input order
            DMesh3 four = new DMesh3();
            int c0 = four.AppendVertex(new Vector3d(0, 0, 0)), c1 = four.AppendVertex(new Vector3d(2, 0, 0)), c2 = four.AppendVertex(new Vector3d(1, 1.7, 0));
            int m01 = four.AppendVertex(new Vector3d(1, 0, 0)), m12 = four.AppendVertex(new Vector3d(1.5, 0.85, 0)), m20 = four.AppendVertex(new Vector3d(0.5, 0.85, 0));
            four.AppendTriangle(c0, m01, m20);
            four.AppendTriangle(m01, c1, m12);
            four.AppendTriangle(m20, m12, c2);
            four.AppendTriangle(m01, m12, m20);
            CheckSubdivision(four, new IntrinsicTriangulation(four), output);

            // the same refined meshes with their triangles in reverse order
            foreach (DMesh3 m0 in new[] { ObtusePlane(6, 40, 1.0, 0.05), RingSphere(1, 30, 10), Grid(4, 9, (x, y) => 0.5 * Math.Exp(-(x * x + y * y))) }) {
                DMesh3 rev = new DMesh3();
                foreach (int v in m0.VertexIndices()) rev.AppendVertex(m0.GetVertex(v));
                foreach (int t in m0.TriangleIndices().Reverse()) rev.AppendTriangle(m0.GetTriangle(t));
                foreach (DMesh3 m in new[] { m0, rev }) {
                    var Tr = new IntrinsicTriangulation(m);
                    Tr.DelaunayRefine(25);
                    CheckSubdivision(m, Tr, output);
                }
            }

            DMesh3 mesh = Grid(4, 4, (x, y) => 0);
            int count = new IntrinsicTriangulation(mesh).HalfedgeCount;
            for (int hs = 0; hs < count; ++hs) {
                var T = new IntrinsicTriangulation(mesh);
                if (T.Twin(hs) < 0) continue;
                Assert.True(T.SplitEdge(hs, 0.5) >= 0);
                var cs = T.ExtractCommonSubdivision();
                Assert.True(cs.Status == CommonSubdivisionStatus.Success, $"split {hs}: {cs.Error}");
            }
        }

        [Fact]
        public void Walks_ArriveForEveryEdge()
        {
            // every intrinsic edge, traced over the input, must arrive (not stop at the boundary or the step
            // limit): also edges ending exactly at a vertex, where a rounding remainder used to spin around it
            var meshes = new List<DMesh3>() { Grid(4, 5, (x, y) => 0.2 * x * y), RingSphere(1, 30, 10), ObtusePlane(6, 30, 1.0, 0.05) };
            foreach (DMesh3 mesh in meshes)
                for (int pass = 0; pass < 2; ++pass) {
                    var T = new IntrinsicTriangulation(mesh);
                    if (pass == 1) T.DelaunayRefine(25);
                    for (int h = 0; h < T.HalfedgeCount; ++h) {
                        int t; Vector2d p, d;
                        T.start_walk(T.Tail(h), T.Signpost(h), out t, out p, out d);
                        Assert.True(T.walk_input(ref t, ref p, ref d, T.Length(h), null), $"halfedge {h} (pass {pass}) does not arrive");
                    }
                }
        }

        [Fact]
        public void WalkIntrinsic_StopsAtTheBoundaryAndReportsTheStepLimit()
        {
            DMesh3 mesh = Grid(4, 5, (x, y) => 0);
            var T = new IntrinsicTriangulation(mesh);
            int hb = Enumerable.Range(0, T.HalfedgeCount).First(h => T.Twin(h) < 0);
            int f = hb / 3, k = hb % 3;
            Vector2d[] q = new Vector2d[3];
            T.GetTriangleLayout(f, out q[0], out q[1], out q[2]);
            Vector2d a = q[k], b = q[(k + 1) % 3];
            // from the middle of the boundary edge, pointing slightly out of the surface: stops right there,
            // through that edge (the walk over the input slides along the boundary instead)
            int ff = f, hit;
            Vector2d m = 0.5 * (a + b), e = (b - a).Normalized;
            Vector2d p = m, d = (e + 1e-6 * new Vector2d(e.y, -e.x)).Normalized;
            Assert.Equal(IntrinsicTriangulation.WalkEnd.Boundary, T.walk_intrinsic(ref ff, ref p, ref d, 10, 100, out hit));
            Assert.Equal(hb, hit);
            Assert.True(p.Distance(m) < 1e-12, $"{p} vs {m}");
            // across the whole grid with a single step allowed
            ff = f; Vector2d c = (q[0] + q[1] + q[2]) / 3;
            p = c; d = (c - 0.5 * (a + b)).Normalized;
            Assert.Equal(IntrinsicTriangulation.WalkEnd.OutOfSteps, T.walk_intrinsic(ref ff, ref p, ref d, 3, 1, out hit));
            // a short walk inside the triangle arrives
            ff = f; p = c;
            Assert.Equal(IntrinsicTriangulation.WalkEnd.Reached, T.walk_intrinsic(ref ff, ref p, ref d, 1e-3, 100, out hit));
            Assert.Equal(f, ff);
        }

        [Fact]
        public void CommonSubdivision_TraceThroughAnotherVertex_IsReported()
        {
            // a square of two input triangles, its diagonal flipped: the new edge crosses the input diagonal at its
            // midpoint. An inserted vertex moved there (an inconsistent triangulation) must be reported as a
            // vertex the trace passes through, not as a crossing point that coincides with it
            DMesh3 mesh = Grid(2, 2, (x, y) => 0);
            var T = new IntrinsicTriangulation(mesh);
            int diag = Enumerable.Range(0, T.HalfedgeCount).First(h => T.Twin(h) >= 0);
            Assert.True(T.FlipEdge(diag));
            // (w goes into triangle 1, so the flipped edge, whose lower halfedge is in triangle 0, is traced first)
            Vector2d q0, q1, q2;
            T.GetTriangleLayout(1, out q0, out q1, out q2);
            int w = T.InsertVertex(1, (q0 + q1 + q2) / 3);
            Assert.True(w >= 0);
            Assert.Equal(CommonSubdivisionStatus.Success, T.ExtractCommonSubdivision().Status);
            T.place_inserted_vertex(w, diag, 0.5);       // (diag is the input halfedge of the diagonal)
            var cs = T.ExtractCommonSubdivision();
            Assert.Equal(CommonSubdivisionStatus.Inconsistent, cs.Status);
            Assert.Contains("passes through vertex " + w, cs.Error);
        }

        // Guide claim: geodesics-and-uv#refinement
        [Fact]
        public void VectorHeat_BowtieMesh_Throws()
        {
            // documented: IntrinsicTriangulation and VectorHeatMethod need manifold vertices (MeshGeodesicDistance splits bowties)
            DMesh3 mesh = new DMesh3();
            int a = mesh.AppendVertex(new Vector3d(0, 0, 0));
            int b = mesh.AppendVertex(new Vector3d(1, 0, 0)), c = mesh.AppendVertex(new Vector3d(0, 1, 0));
            int d = mesh.AppendVertex(new Vector3d(-1, 0, 0)), e = mesh.AppendVertex(new Vector3d(0, -1, 0));
            mesh.AppendTriangle(a, b, c);
            mesh.AppendTriangle(a, d, e);
            var vhm = new VectorHeatMethod(mesh) { IntrinsicRefine = true };
            Assert.Throws<ArgumentException>(() => vhm.Refinement);
        }

        [Fact]
        public void HeatDistance_UnusedRefineOptions_DoNotRebuild()
        {
            DMesh3 mesh = Grid(4, 9, (x, y) => 0);
            var geo = new MeshGeodesicDistance(mesh) { SplitObtuseBoundaryEdges = false };
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(1, geo.PrecomputeCount);
            geo.RefineMinAngle = 20; geo.RefineMaxInsertions = 50;      // refinement is off: no effect
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(1, geo.PrecomputeCount);
            geo.IntrinsicRefine = true;
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(2, geo.PrecomputeCount);
            geo.RefineMinAngle = 25;
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(3, geo.PrecomputeCount);
        }

        [Fact]
        public void HeatDistance_DefaultBoundarySplit_RebuildsOnlyForItsOptions()
        {
            DMesh3 mesh = Grid(4, 9, (x, y) => 0);
            var geo = new MeshGeodesicDistance(mesh);
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(1, geo.PrecomputeCount);
            geo.RefineMinAngle = 20;                    // not used by the boundary split
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(1, geo.PrecomputeCount);
            geo.RefineMaxInsertions = 50;               // used
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(2, geo.PrecomputeCount);
            geo.SplitObtuseBoundaryEdges = false;
            Assert.True(geo.Compute(new[] { 0 }));
            Assert.Equal(3, geo.PrecomputeCount);
            Assert.Null(geo.Refinement);
        }

        // ---------------------------------------------------------------- common subdivision

        static void CheckSubdivision(DMesh3 mesh, IntrinsicTriangulation T, ITestOutputHelper output)
        {
            var cs = T.ExtractCommonSubdivision();
            output.WriteLine($"{cs.Status} {cs.Error}: {cs.Faces.Count} faces, input area error {cs.MaxInputAreaError}, intrinsic {cs.MaxIntrinsicAreaError}");
            Assert.Equal(CommonSubdivisionStatus.Success, cs.Status);
            Assert.True(cs.Faces.Count >= Math.Max(mesh.TriangleCount, T.TriangleCount));
            // the faces tile every input triangle and every intrinsic triangle
            var inputSum = new Dictionary<int, double>();
            double[] intrinsicSum = new double[T.TriangleCount];
            foreach (var f in cs.Faces) {
                Assert.True(f.Area > 0);
                double cur;
                inputSum.TryGetValue(f.InputTriangle, out cur);
                inputSum[f.InputTriangle] = cur + f.Area;
                intrinsicSum[f.IntrinsicTriangle] += f.Area;
                foreach (Vector3d b in f.Barycentric)
                    Assert.True(b.x > -1e-9 && b.y > -1e-9 && b.z > -1e-9 && Math.Abs(b.x + b.y + b.z - 1) < 1e-9);
            }
            Assert.Equal(mesh.TriangleCount, inputSum.Count);
            foreach (int tid in mesh.TriangleIndices()) {
                double a = mesh.GetTriArea(tid);
                Assert.True(Math.Abs(inputSum[tid] - a) < 1e-9 * a, $"input triangle {tid}: {inputSum[tid]} vs {a}");
            }
            for (int t = 0; t < T.TriangleCount; ++t)
                Assert.True(Math.Abs(intrinsicSum[t] - T.TriangleArea(t)) < 1e-6 * T.TriangleArea(t), $"intrinsic triangle {t}");
            // as a mesh: same area, points on the input
            DMesh3 sub = cs.ToMesh();
            Assert.Equal(MeshMeasurements.AreaT(mesh, mesh.TriangleIndices()), MeshMeasurements.AreaT(sub, sub.TriangleIndices()), 8);
        }

        [Fact]
        public void CommonSubdivision_TilesInputAndIntrinsicTriangles()
        {
            // input itself: one face per triangle
            DMesh3 grid = Grid(4, 5, (x, y) => 0.2 * x * y);
            var T = new IntrinsicTriangulation(grid);
            var cs = T.ExtractCommonSubdivision();
            Assert.Equal(CommonSubdivisionStatus.Success, cs.Status);
            Assert.Equal(grid.TriangleCount, cs.Faces.Count);

            // flipped (obtuse sphere), refined (sphere, plane with inserted vertices on input edges), curved grid
            DMesh3 sphere = RingSphere(1, 60, 12);
            T = new IntrinsicTriangulation(sphere);
            T.FlipToDelaunay();
            CheckSubdivision(sphere, T, output);
            Assert.True(T.DelaunayRefine(30).InsertedVertices > 50);
            CheckSubdivision(sphere, T, output);

            DMesh3 plane = ObtusePlane(6, 40, 1.0, 0.05);
            T = new IntrinsicTriangulation(plane);
            T.DelaunayRefine(25);
            Assert.True(T.VertexCount > T.InputVertexCount + 100);
            CheckSubdivision(plane, T, output);

            DMesh3 bump = Grid(4, 9, (x, y) => 0.5 * Math.Exp(-(x * x + y * y)));
            T = new IntrinsicTriangulation(bump);
            T.DelaunayRefine(30);
            CheckSubdivision(bump, T, output);
        }

        // ---------------------------------------------------------------- integration

        [Fact]
        public void HeatDistance_ObtusePlane_RefinementMoreAccurate()
        {
            DMesh3 mesh = ObtusePlane(10, 200, 1.0, 0.05);
            int src = NearestVertex(mesh, new Vector3d(5, 5, 0));
            Vector3d ps = mesh.GetVertex(src);
            Func<int, double> exact = v => mesh.GetVertex(v).Distance(ps);
            Func<int, bool> inner = v => mesh.GetVertex(v).x >= 1 && mesh.GetVertex(v).x <= 9;

            var flip = new MeshGeodesicDistance(mesh) { SplitObtuseBoundaryEdges = false };
            Assert.True(flip.Compute(new[] { src }));
            Assert.Null(flip.Refinement);
            double fmean, fmax;
            Errors(mesh, flip.Distance, exact, inner, out fmean, out fmax);

            var refined = new MeshGeodesicDistance(mesh) { IntrinsicRefine = true };
            Assert.True(refined.Compute(new[] { src }));
            output.WriteLine(refined.Refinement.ToString());
            Assert.Equal(IntrinsicRefinementStatus.Success, refined.Refinement.Status);
            double mean, max;
            Errors(mesh, refined.Distance, exact, inner, out mean, out max);
            output.WriteLine($"flips: mean {fmean} max {fmax}; refined: mean {mean} max {max}");
            Assert.True(mean < 0.5 * fmean, $"refined {mean} vs flips {fmean}");
            Assert.True(max < fmax, $"refined max {max} vs flips {fmax}");
            // distances only at mesh vertices
            Assert.Equal(mesh.MaxVertexID, refined.Distance.Length);
            Assert.Equal(0, refined.Distance[src]);

            // changing the options after a Compute rebuilds the triangulation
            flip.IntrinsicRefine = true;
            Assert.True(flip.Compute(new[] { src }));
            Assert.NotNull(flip.Refinement);
            Assert.Equal(refined.Refinement.InsertedVertices, flip.Refinement.InsertedVertices);
            flip.RefineMinAngle = 0;
            Assert.True(flip.Compute(new[] { src }));
            Assert.Equal(0, flip.Refinement.CircumcenterInsertions);
            flip.IntrinsicRefine = false;
            Assert.True(flip.Compute(new[] { src }));
            Assert.Null(flip.Refinement);
        }

        [Fact]
        public void VectorHeat_Refined_TransportAndLogMap()
        {
            DMesh3 mesh = ObtusePlane(10, 200, 1.0, 0.05);
            int src = NearestVertex(mesh, new Vector3d(5, 5, 0));
            Vector3d ps = mesh.GetVertex(src);
            var flip = new VectorHeatMethod(mesh);
            var refined = new VectorHeatMethod(mesh) { IntrinsicRefine = true };
            Assert.Null(flip.Refinement);
            Assert.Equal(IntrinsicRefinementStatus.Success, refined.Refinement.Status);
            Assert.True(refined.Triangulation.VertexCount > refined.Triangulation.InputVertexCount);

            // transport of a constant vector in the plane stays constant
            Vector2d v0 = refined.Triangulation.FromWorld(src, new Vector3d(1, 0, 0));
            Vector2d[] tr = refined.TransportVector(src, v0);
            double maxAng = 0;
            foreach (int v in mesh.VertexIndices()) {
                Vector3d w = refined.Triangulation.ToWorld(v, tr[v]);
                maxAng = Math.Max(maxAng, Math.Atan2(Math.Abs(w.y), w.x));
            }
            output.WriteLine($"transport max angle {maxAng}");
            Assert.True(maxAng < 0.05, $"{maxAng}");

            // log map against the true offset
            Func<VectorHeatMethod, double> logError = (vhm) => {
                Vector2d[] log = vhm.ComputeLogMap(src);
                double sum = 0; int n = 0;
                foreach (int v in mesh.VertexIndices()) {
                    Vector3d p = mesh.GetVertex(v);
                    if (p.x < 1 || p.x > 9 || p.y < 1 || p.y > 9) continue;
                    Vector3d w = vhm.Triangulation.ToWorld(src, log[v]);
                    sum += (w - (p - ps)).Length; n++;
                }
                return sum / n;
            };
            double ef = logError(flip), er = logError(refined);
            output.WriteLine($"log map mean error: flips {ef}, refined {er}");
            Assert.True(er < ef, $"refined {er} vs flips {ef}");
        }

        [Fact]
        public void HeatDistance_Refined_DegenerateTriangles()
        {
            // zero-area triangles (a vertex moved onto its neighbour): the refined path uses the mollified
            // triangulation (the unrefined one drops them); the distances stay accurate
            DMesh3 mesh = Grid(10, 21, (x, y) => 0);
            int v = NearestVertex(mesh, new Vector3d(1, 1, 0));
            mesh.SetVertex(v, mesh.GetVertex(mesh.VtxVerticesItr(v).First()));
            int src = NearestVertex(mesh, new Vector3d(-3, -3, 0));
            Vector3d ps = mesh.GetVertex(src);
            var geo = new MeshGeodesicDistance(mesh) { IntrinsicRefine = true };
            Assert.True(geo.Compute(new[] { src }));
            output.WriteLine(geo.Refinement.ToString());
            Assert.NotEqual(IntrinsicRefinementStatus.NonManifoldInput, geo.Refinement.Status);
            Assert.Equal(0, geo.Refinement.NegativeWeights);
            foreach (int u in mesh.VertexIndices()) {
                Vector3d p = mesh.GetVertex(u);
                double exact = p.Distance(ps);
                Assert.True(Math.Abs(geo.Distance[u] - exact) < 0.03 * exact + 0.5, $"{p}: {geo.Distance[u]} vs {exact}");
            }
        }

        // Guide claim: geodesics-and-uv#refinement
        [Fact]
        public void Refinement_BowtieMesh_SplitAndRefined()
        {
            // two triangles sharing only a vertex (bowtie): MeshGeodesicDistance splits it into its fans for the
            // triangulation, so it is refined as well, and joins them again (the path b - a - d remains)
            DMesh3 mesh = new DMesh3();
            int a = mesh.AppendVertex(new Vector3d(0, 0, 0));
            int b = mesh.AppendVertex(new Vector3d(1, 0, 0));
            int c = mesh.AppendVertex(new Vector3d(0, 1, 0));
            int d = mesh.AppendVertex(new Vector3d(-1, 0, 0));
            int e = mesh.AppendVertex(new Vector3d(0, -1, 0));
            mesh.AppendTriangle(a, b, c);
            mesh.AppendTriangle(a, d, e);
            var geo = new MeshGeodesicDistance(mesh) { IntrinsicRefine = true };
            Assert.True(geo.Compute(new[] { b }));
            Assert.Equal(IntrinsicRefinementStatus.Success, geo.Refinement.Status);
            Assert.True(geo.Distance[c] > 1 && geo.Distance[c] < 2);
            Assert.True(geo.Distance[d] > 1.5 && geo.Distance[d] < 2.5, $"{geo.Distance[d]}");
        }
    }
}
