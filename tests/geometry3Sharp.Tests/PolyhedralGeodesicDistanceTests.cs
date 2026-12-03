using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// PolyhedralGeodesicDistance (docs/design/GEODESICS.md 6e, A.7): plain-double window propagation. Not certified: checked
    /// against the certified oracle (ExactMeshGeodesicDistance: the result must lie within the tolerance of its enclosure),
    /// against closed forms, and for the properties of a distance, invariance, reuse, determinism, statuses and the memory bound.
    /// </summary>
    public class PolyhedralGeodesicDistanceTests
    {
        // The tolerances the class docs quote (the tests enforce exactly these): relative to the distance d plus a fraction of the
        // mesh extent. TolOracle also covers the oracle's own width (its enclosure is up to about 2e-8 relative on terrains).
        const double TolRel = 5e-15, TolExt = 5e-16;
        static double Tol(double d, double extent) => TolRel * d + TolExt * extent;

        // ------------------------------------------------------------------ meshes

        static DMesh3 Grid(double x0, double y0, double x1, double y1, int nx, int ny, Func<double, double, double> h)
        {
            var m = new DMesh3();
            for (int j = 0; j < ny; ++j)
                for (int i = 0; i < nx; ++i) {
                    double x = x0 + (x1 - x0) * i / (nx - 1), y = y0 + (y1 - y0) * j / (ny - 1);
                    m.AppendVertex(new Vector3d(x, y, h(x, y)));
                }
            for (int j = 0; j < ny - 1; ++j)
                for (int i = 0; i < nx - 1; ++i) {
                    int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                    if (((i + j) & 1) == 0) { m.AppendTriangle(a, b, d); m.AppendTriangle(a, d, c); }
                    else { m.AppendTriangle(a, b, c); m.AppendTriangle(b, d, c); }
                }
            return m;
        }
        static DMesh3 Grid(double half, int n, Func<double, double, double> h) => Grid(-half, -half, half, half, n, n, h);
        static double Terrain(double x, double y) => 3 * Math.Sin(x / 7 + 1) * Math.Sin(y / 5) + 0.8 * Math.Sin(x * 1.3) * Math.Cos(y * 1.1);
        static readonly double RidgeSlope = Math.Tan(75 * Math.PI / 180);

        static double Extent(DMesh3 m) { var b = m.CachedBounds; return Math.Max(b.Max.x - b.Min.x, Math.Max(b.Max.y - b.Min.y, b.Max.z - b.Min.z)); }

        static PolyhedralGeodesicDistance Run(DMesh3 m, params int[] sources)
        {
            var g = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(sources));
            return g;
        }

        // Distance within Tol of the oracle's enclosure [Lower, Upper], and never below the straight 3D distance (a surface path
        // is never shorter than the line: this catches a window that is not realised, A.7)
        static void AssertAgreesWithOracle(DMesh3 m, PolyhedralGeodesicDistance g, params int[] sources)
        {
            var orc = new ExactMeshGeodesicDistance(m);
            Assert.Equal(ExactMeshGeodesicDistance.Result.Ok, orc.Compute(sources));
            double ext = Extent(m);
            foreach (int v in m.VertexIndices()) {
                double d = g.Distance[v];
                Assert.False(double.IsNaN(d), $"vertex {v} is NaN");
                double tol = Tol(orc.Upper[v], ext);
                Assert.True(d >= orc.Lower[v] - tol, $"vertex {v}: {d:R} below the oracle's Lower {orc.Lower[v]:R}");
                Assert.True(d <= orc.Upper[v] + tol, $"vertex {v}: {d:R} above the oracle's Upper {orc.Upper[v]:R}");
            }
            AssertAboveStraight(m, g, sources);
        }

        static void AssertAboveStraight(DMesh3 m, PolyhedralGeodesicDistance g, params int[] sources)
        {
            double ext = Extent(m);
            foreach (int v in m.VertexIndices()) {
                double straight = sources.Min(s => m.GetVertex(v).Distance(m.GetVertex(s)));
                Assert.True(g.Distance[v] >= straight - Tol(straight, ext), $"vertex {v}: {g.Distance[v]:R} below the straight distance {straight:R}");
            }
        }

        static void AssertClosedForm(DMesh3 m, PolyhedralGeodesicDistance g, Func<int, double> exact, double tolRel = TolRel)
        {
            double ext = Extent(m);
            foreach (int v in m.VertexIndices()) {
                double d = exact(v);
                Assert.True(Math.Abs(g.Distance[v] - d) <= tolRel * d + TolExt * ext, $"vertex {v}: {g.Distance[v]:R} against {d:R}");
            }
        }

        // ------------------------------------------------------------------ against the oracle

        public static IEnumerable<object[]> Families()
        {
            foreach (string f in new[] { "plane centre", "plane corner", "plane edge", "terrain", "saddle", "dome 1e-6", "dome 0.3", "ridge 75", "ridge 4", "valley 3/4", "L-shape", "two sources" })
                yield return new object[] { f };
        }

        static (DMesh3 m, int[] src) Family(string f, int n)
        {
            int c = (n / 2) * n + n / 2;
            switch (f) {
                case "plane centre": return (Grid(1, n, (x, y) => 0), new[] { c });
                case "plane corner": return (Grid(1, n, (x, y) => 0), new[] { 0 });
                case "plane edge": return (Grid(1, n, (x, y) => 0), new[] { n / 2 });
                case "terrain": return (Grid(n / 2, n, Terrain), new[] { c });
                case "saddle": return (Grid(1, n, (x, y) => 0.3 * (x * x - y * y)), new[] { c });
                case "dome 1e-6": return (Grid(1, n, (x, y) => -1e-6 * (x * x + y * y)), new[] { c });
                case "dome 0.3": return (Grid(1, n, (x, y) => -0.3 * (x * x + y * y)), new[] { c });
                case "ridge 75": { double h = (n - 1) * 0.25 / 2; return (Grid(h, n, (x, y) => RidgeSlope * Math.Max(0, 2.5 - Math.Abs(x))), new[] { (n / 2) * n + 3 }); }
                case "ridge 4": { double h = (n - 1) * 0.25 / 2; return (Grid(h, n, (x, y) => 4 * Math.Max(0, 2.5 - Math.Abs(x))), new[] { (n / 2) * n + 3 }); }
                case "valley 3/4": return (Grid(-1, -1, 1, 1, n, n, (x, y) => 0.75 * Math.Abs(x)), new[] { (n / 2) * n + 2 });
                case "L-shape": {
                    var full = Grid(0, 0, 8, 8, n, n, (x, y) => 0); var m = new DMesh3(full);
                    foreach (int t in full.TriangleIndices()) { Vector3d ct = full.GetTriCentroid(t); if (ct.x > 4 && ct.y > 4) m.RemoveTriangle(t); }
                    return (m, new[] { 1 * n + n - 3 });
                }
                case "two sources": return (Grid(1, n, (x, y) => 0), new[] { 0, n * n - 1 });
            }
            throw new ArgumentException(f);
        }

        // Guide claim: geodesics-and-uv#distances
        [Theory]
        [MemberData(nameof(Families))]
        public void Family_AgreesWithTheCertifiedOracle(string f)
        {
            var (m, src) = Family(f, f == "L-shape" ? 17 : 31);
            AssertAgreesWithOracle(m, Run(m, src), src);
        }

        [Fact]
        public void Plane_AndFlatFolds_MatchTheirClosedForms()
        {
            int n = 41, c = (n / 2) * n + n / 2;
            var plane = Grid(1, n, (x, y) => 0);
            AssertClosedForm(plane, Run(plane, c), v => plane.GetVertex(v).Distance(plane.GetVertex(c)));
            // the exactly flat slope-4 ridge (z depends on x only: its unfolding is the profile's arc length)
            double half = (n - 1) * 0.25 / 2; double k = Math.Sqrt(1 + 16);
            var ridge = Grid(half, n, (x, y) => 4 * Math.Max(0, 2.5 - Math.Abs(x)));
            int rs = (n / 2) * n + 3; Vector3d s = ridge.GetVertex(rs);
            Func<double, double> u = x => Math.Sign(x) * (Math.Min(Math.Abs(x), 2.5) * k + Math.Max(0, Math.Abs(x) - 2.5));
            AssertClosedForm(ridge, Run(ridge, rs), v => { Vector3d p = ridge.GetVertex(v); return Math.Sqrt(Math.Pow(u(p.x) - u(s.x), 2) + Math.Pow(p.y - s.y, 2)); });
            // the 3/4 valley: unfolding factor 5/4
            var valley = Grid(-1, -1, 1, 1, n, n, (x, y) => 0.75 * Math.Abs(x));
            int vs = (n / 2) * n + 3; Vector3d vsp = valley.GetVertex(vs);
            AssertClosedForm(valley, Run(valley, vs), v => { Vector3d p = valley.GetVertex(v); return Math.Sqrt(Math.Pow(1.25 * (p.x - vsp.x), 2) + Math.Pow(p.y - vsp.y, 2)); });
        }

        [Theory]
        [InlineData(0.3)]
        [InlineData(2.0)]
        public void ConePyramid_SharpConvexApex_MatchesTheUnfolding(double height)
        {
            // an open pyramid: apex 0, base vertices 1..n at radius r; a face's apex angle is omega; between two base vertices the
            // path is the chord of the unfolded sector if the sector angle is below pi, otherwise through the apex (2 R)
            int n = 24; double r = 1, R = Math.Sqrt(r * r + height * height), b = 2 * r * Math.Sin(Math.PI / n), omega = 2 * Math.Asin(b / (2 * R));
            var m = new DMesh3(); m.AppendVertex(new Vector3d(0, 0, height));
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(r * Math.Cos(2 * Math.PI * i / n), r * Math.Sin(2 * Math.PI * i / n), 0));
            for (int i = 0; i < n; ++i) m.AppendTriangle(0, 1 + i, 1 + (i + 1) % n);
            int src = 1 + 5; var g = Run(m, src);
            Func<double, double> arc = a => a < Math.PI ? 2 * R * Math.Sin(a / 2) : 2 * R;
            AssertClosedForm(m, g, v => {
                if (v == 0) return R;
                int di = Math.Abs(v - 1 - 5); double a1 = di * omega, a2 = (n - di) * omega;
                return di == 0 ? 0 : Math.Min(arc(a1), arc(a2));
            });
            AssertAgreesWithOracle(m, g, src);
        }

        [Fact]
        public void SquareTube_TwoImagesOfTheSourceAroundTheTube_ExactLattice()
        {
            // a developable tube of integer coordinates (its fold lines are straight folds): the source reaches a vertex both ways round
            int w = 6, h = 8, n = 4 * w; var m = new DMesh3();
            Func<int, Vector3d> ring = i => { int s = i / w, t = i % w; switch (s) { case 0: return new Vector3d(t, 0, 0); case 1: return new Vector3d(w, t, 0); case 2: return new Vector3d(w - t, w, 0); default: return new Vector3d(0, w - t, 0); } };
            for (int j = 0; j <= h; ++j) for (int i = 0; i < n; ++i) { Vector3d p = ring(i); m.AppendVertex(new Vector3d(p.x, p.y, j)); }
            for (int j = 0; j < h; ++j) for (int i = 0; i < n; ++i) {
                int a = j * n + i, b = j * n + (i + 1) % n, c = a + n, d = b + n;
                if (((i + j) & 1) == 0) { m.AppendTriangle(a, b, d); m.AppendTriangle(a, d, c); } else { m.AppendTriangle(a, b, c); m.AppendTriangle(b, d, c); }
            }
            int src = 3 * n + 2; var g = Run(m, src);
            AssertClosedForm(m, g, v => { int i = v % n, j = v / n; int di = Math.Abs(i - 2); di = Math.Min(di, n - di); return Math.Sqrt(di * di + (j - 3) * (j - 3)); });
            AssertAgreesWithOracle(m, g, src);
        }

        [Fact]
        public void ThinSlivers_MatchTheStraightDistance()
        {
            // a planar strip of thin obtuse triangles (height 1e-7 .. 1e-12): the geodesic distance is the straight one
            foreach (double h in new[] { 1e-7, 1e-10, 1e-12 }) {
                var m = new DMesh3(); int n = 12;
                for (int i = 0; i < n; ++i) { m.AppendVertex(new Vector3d(i, 0, 0)); m.AppendVertex(new Vector3d(i + 0.5, h, 0)); }
                for (int i = 0; i + 2 < 2 * n; i += 2) { m.AppendTriangle(i, i + 2, i + 1); m.AppendTriangle(i + 1, i + 2, i + 3); }
                var g = Run(m, 0);
                AssertClosedForm(m, g, v => m.GetVertex(v).Distance(m.GetVertex(0)), 1e-8);
            }
        }

        // ------------------------------------------------------------------ properties

        [Fact]
        public void Terrain_Properties_NeverBelowTheStraightLine_AboveNoEdgePath_Symmetric()
        {
            int n = 41; var m = Grid(n / 2, n, Terrain); int a = 3 * n + 4, b = 30 * n + 25;
            var ga = Run(m, a); var gb = Run(m, b);
            Assert.True(Math.Abs(ga.Distance[b] - gb.Distance[a]) <= 1e-8 * ga.Distance[b]);
            AssertAboveStraight(m, ga, a);
            // never above the shortest edge path (a real path)
            var dj = new double[m.MaxVertexID]; for (int i = 0; i < dj.Length; ++i) dj[i] = double.PositiveInfinity; dj[a] = 0;
            var q = new SortedSet<(double, int)> { (0, a) };
            while (q.Count > 0) { var (k, v) = q.Min; q.Remove(q.Min); if (k > dj[v]) continue; foreach (int u in m.VtxVerticesItr(v)) { double nd = dj[v] + m.GetVertex(v).Distance(m.GetVertex(u)); if (nd < dj[u]) { dj[u] = nd; q.Add((nd, u)); } } }
            foreach (int v in m.VertexIndices()) Assert.True(ga.Distance[v] <= dj[v] * (1 + 1e-12) + 1e-12);
        }

        [Fact]
        public void NearestSource_IsTheNearerSource_AndTheLowestIdAtATie()
        {
            int n = 21; var m = Grid(1, n, (x, y) => 0); int s1 = 10 * n + 4, s2 = 10 * n + 16;
            var g = Run(m, s2, s1);
            foreach (int v in m.VertexIndices()) {
                double d1 = m.GetVertex(v).Distance(m.GetVertex(s1)), d2 = m.GetVertex(v).Distance(m.GetVertex(s2));
                if (Math.Abs(d1 - d2) > 1e-6) Assert.Equal(d1 < d2 ? s1 : s2, g.NearestSource[v]);
                else Assert.True(g.NearestSource[v] == s1 || g.NearestSource[v] == s2);       // at a tie either source, the lowest id only at an exact tie
            }
        }

        // ------------------------------------------------------------------ statuses, limits, memory

        [Fact]
        public void Statuses_AndTheNaNArrays()
        {
            var m = Grid(1, 9, (x, y) => 0);
            var g = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.NotComputed, g.Status);
            Assert.Equal(PolyhedralGeodesicStatus.NoSource, g.Compute(new int[0]));
            Assert.Equal(PolyhedralGeodesicStatus.NoSource, g.Compute(new[] { -1, 1000 }));
            Assert.True(g.Distance.All(double.IsNaN) && g.NearestSource.All(x => x == -1));
            Assert.Throws<ArgumentNullException>(() => new PolyhedralGeodesicDistance(null));
            // a bowtie vertex
            var bow = new DMesh3(); int c = bow.AppendVertex(new Vector3d(0, 0, 0));
            int[] r = new[] { bow.AppendVertex(new Vector3d(1, 0, 0)), bow.AppendVertex(new Vector3d(0, 1, 0)), bow.AppendVertex(new Vector3d(-1, 0, 0)), bow.AppendVertex(new Vector3d(0, -1, 0)) };
            bow.AppendTriangle(c, r[0], r[1]); bow.AppendTriangle(c, r[2], r[3]);
            Assert.Equal(PolyhedralGeodesicStatus.NonManifoldInput, new PolyhedralGeodesicDistance(bow).Compute(new[] { c }));
            // a degenerate triangle
            var deg = new DMesh3(); deg.AppendVertex(new Vector3d(0, 0, 0)); deg.AppendVertex(new Vector3d(1, 0, 0)); deg.AppendVertex(new Vector3d(2, 0, 0)); deg.AppendTriangle(0, 1, 2);
            Assert.Equal(PolyhedralGeodesicStatus.DegenerateTriangles, new PolyhedralGeodesicDistance(deg).Compute(new[] { 0 }));
            // unused vertex ids stay NaN while the rest is computed
            var holes = new DMesh3(m); int extra = holes.AppendVertex(new Vector3d(5, 5, 0));
            var gh = new PolyhedralGeodesicDistance(holes); Assert.Equal(PolyhedralGeodesicStatus.Ok, gh.Compute(new[] { 0 }));
            Assert.True(double.IsNaN(gh.Distance[extra]) && gh.NearestSource[extra] == -1 && !double.IsNaN(gh.Distance[8]));
        }

        [Fact]
        public void MaxDistance_CutsOff_AndRejectsNaNAndNegative()
        {
            int n = 31; var m = Grid(1, n, (x, y) => 0); int c = (n / 2) * n + n / 2;
            var full = Run(m, c);
            var g = new PolyhedralGeodesicDistance(m) { MaxDistance = 0.5 };
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(new[] { c }));
            int inside = 0;
            foreach (int v in m.VertexIndices()) {
                if (full.Distance[v] <= 0.5 - 1e-9) { Assert.Equal(full.Distance[v], g.Distance[v], 9); ++inside; }
                else if (full.Distance[v] > 0.5 + 1e-9) Assert.True(double.IsNaN(g.Distance[v]) || g.Distance[v] <= 0.5);
            }
            Assert.True(inside > 10);
            Assert.True(g.Windows < full.Windows);
            var zero = new PolyhedralGeodesicDistance(m) { MaxDistance = 0 }; Assert.Equal(PolyhedralGeodesicStatus.Ok, zero.Compute(new[] { c }));
            Assert.Equal(0, zero.Distance[c]); Assert.Equal(1, zero.Distance.Count(d => !double.IsNaN(d)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PolyhedralGeodesicDistance(m) { MaxDistance = double.NaN }.Compute(new[] { c }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PolyhedralGeodesicDistance(m) { MaxDistance = -1 }.Compute(new[] { c }));
        }

        [Fact]
        public void CancelRequested_EndsWithCancelled_AndNaNArrays()
        {
            int n = 41; var m = Grid(1, n, (x, y) => 0); int polls = 0;
            var g = new PolyhedralGeodesicDistance(m) { CancelRequested = () => ++polls > 0 };
            Assert.Equal(PolyhedralGeodesicStatus.Cancelled, g.Compute(new[] { (n / 2) * n + n / 2 }));
            Assert.True(g.Distance.All(double.IsNaN) && g.NearestSource.All(x => x == -1));
            Assert.True(polls >= 1);
        }

        [Fact]
        public void WindowLimit_EndsBeforeMemoryGrowsPastTheBound()
        {
            // the bound of the class docs: at most 128 bytes x (MaxWindows + 2 x the largest valence) + 89 bytes per vertex (+ result arrays + 80 transient bytes/edge for precomputed side frames, released on return)
            int n = 41; var m = Grid(1, n, (x, y) => 0); int c = (n / 2) * n + n / 2;
            long limit = 2000; var g = new PolyhedralGeodesicDistance(m) { MaxWindows = limit };
            int valence = m.VertexIndices().Max(v => m.GetVtxEdgeCount(v));
            Run(m, c); GC.Collect();                                    // warm up (JIT, statics)
            long before = GC.GetAllocatedBytesForCurrentThread();
            var st = g.Compute(new[] { c });
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(PolyhedralGeodesicStatus.WindowLimit, st);
            Assert.True(g.Distance.All(double.IsNaN) && g.NearestSource.All(x => x == -1));
            Assert.True(g.Windows <= limit + 2 * valence, $"windows {g.Windows}");
            long bound = 128L * (limit + 2 * valence) + 89L * m.MaxVertexID + 40L * m.MaxVertexID + 96L * m.MaxEdgeID + (4L << 20);
            Assert.True(used <= bound, $"allocated {used} bytes, bound {bound}");
        }

        [Fact]
        public void DefaultWindowBudget_64PerVertex_IsEnoughForTheTargetFamilies()
        {
            foreach (string f in new[] { "plane centre", "plane corner", "terrain", "ridge 4", "ridge 75" }) {      // the saddle (not a target family) needs about 42 per vertex at 41 x 41 and more on larger grids
                var (m, src) = Family(f, 41);
                var g = Run(m, src);
                Assert.True(g.Windows < 32L * m.VertexCount, $"{f}: {g.Windows} windows");
            }
        }

        // ------------------------------------------------------------------ reuse, determinism, invariance

        [Fact]
        public void TinyWindowLimits_EndWithWindowLimitOrOk_NeverThrow()
        {
            var plane = Grid(1, 9, (x, y) => 0); var terrain = Grid(4, 9, Terrain);
            foreach (var m in new[] { plane, terrain })
                for (long limit = 1; limit <= 80; ++limit) {
                    var g = new PolyhedralGeodesicDistance(m) { MaxWindows = limit };
                    var st = g.Compute(new[] { 40 });
                    Assert.True(st == PolyhedralGeodesicStatus.Ok || st == PolyhedralGeodesicStatus.WindowLimit, $"limit {limit}: {st}");
                }
        }

        [Fact]
        public void SlantedIntegerPlane_ExactlyFlatNotAxisAligned_MatchesTheStraightDistance()
        {
            var m = Grid(0, 0, 20, 20, 21, 21, (x, y) => 2 * x + 3 * y); int c = 10 * 21 + 10;
            AssertClosedForm(m, Run(m, c), v => m.GetVertex(v).Distance(m.GetVertex(c)));
        }

        [Fact]
        public void ThinStripWithFiveRows_IsNeverAWrongOk()
        {
            // the documented limit (class remarks, limit 2): beyond an aspect ratio of about 1e5 the run ends with WindowLimit (since #1792: the
            // windows nearly parallel to the strip neither merge nor prune; before, an unsound collapse lost coverage and gave PartiallyReached,
            // coordinator decision 2026-11-29, #1825); an Ok is exact (the flat strip: the straight distance). No strip of aspect 1e5 to 1e9 ends
            // with PartiallyReached any more (PolyhedralGeodesicSliverTests.ThinStrips_AreExactOrWindowLimit_NeverAWrongAnswer)
            var m = Grid(-1, -1e-8, 1, 1e-8, 21, 5, (x, y) => 0);
            int limited = 0;
            foreach (int src in new[] { 10, 0 }) {
                var g = new PolyhedralGeodesicDistance(m); var st = g.Compute(new[] { src });
                Assert.True(st == PolyhedralGeodesicStatus.Ok || st == PolyhedralGeodesicStatus.WindowLimit, st.ToString());
                if (st != PolyhedralGeodesicStatus.Ok) ++limited;
                int nan = m.VertexIndices().Count(v => double.IsNaN(g.Distance[v]));
                if (st == PolyhedralGeodesicStatus.Ok) Assert.Equal(0, nan);
                if (st == PolyhedralGeodesicStatus.WindowLimit) Assert.Equal(m.VertexCount, nan);
                foreach (int v in m.VertexIndices()) if (!double.IsNaN(g.Distance[v])) Assert.True(Math.Abs(g.Distance[v] - m.GetVertex(v).Distance(m.GetVertex(src))) <= 1e-12 * 2);
            }
            Assert.True(limited >= 1, "the strip no longer shows the limit: update the test and the class remarks (limit 2)");
        }

        [Fact]
        public void TwoComponents_AreOk_TheOtherComponentStaysNaN()
        {
            var m = Grid(1, 5, (x, y) => 0); var other = Grid(1, 5, (x, y) => 0); int off = m.MaxVertexID;
            foreach (int v in other.VertexIndices()) m.AppendVertex(other.GetVertex(v) + new Vector3d(10, 0, 0));
            foreach (int t in other.TriangleIndices()) { var tr = other.GetTriangle(t); m.AppendTriangle(tr.a + off, tr.b + off, tr.c + off); }
            var g = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(new[] { 12 }));
            Assert.Equal(0, g.UnreachedVertices); Assert.True(double.IsNaN(g.Distance[off + 12]));
        }

        [Fact]
        public void Reuse_OneInstance_SameBits_AndAnotherSource()
        {
            int n = 31; var m = Grid(n / 2, n, Terrain); var g = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(new[] { 100 }));
            var d1 = (double[])g.Distance.Clone(); var s1 = (int[])g.NearestSource.Clone(); long w1 = g.Windows;
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(new[] { 100 }));
            Assert.Equal(w1, g.Windows); Assert.Equal(d1, g.Distance); Assert.Equal(s1, g.NearestSource);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(new[] { 500 }));
            Assert.Equal(0, g.Distance[500]); Assert.Equal(PolyhedralGeodesicStatus.Ok, new PolyhedralGeodesicDistance(m).Compute(new[] { 500 }));
        }

        [Fact]
        public void Deterministic_RepeatedRunsAndFreshInstances_SameBits()
        {
            var (m, src) = Family("ridge 75", 31);
            var a = Run(m, src); var b = Run(m, src); var c2 = new PolyhedralGeodesicDistance(new DMesh3(m)); c2.Compute(src);
            Assert.Equal(a.Distance, b.Distance); Assert.Equal(a.Distance, c2.Distance); Assert.Equal(a.Windows, b.Windows);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Plane_UnderSimilarities_ExactScalesGiveTheSameBits(string name)
        {
            // rotated and shifted copies lose exact flatness (their fans are coplanar only up to rounding) and the run differs by rounding
            Similarity sim = Similarity.ByName(name);
            DMesh3 m0 = Grid(4, 15, (x, y) => 0); int src = 7 * 15 + 7;
            var g0 = Run(m0, src); var g = Run(Invariance.Transformed(m0, sim), src);
            foreach (int v in m0.VertexIndices()) {
                if (sim.IsExact) Assert.Equal(g0.Distance[v] * sim.Scale, g.Distance[v]);
                else Assert.True(Math.Abs(g.Distance[v] / sim.Scale - g0.Distance[v]) <= 1e-8 * (1 + g0.Distance[v]) + sim.Resolution(8) * 1e3, $"{name}: vertex {v}");
            }
            if (sim.IsExact) Assert.Equal(g0.Windows, g.Windows);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Terrain_UnderSimilarities_Agrees(string name)
        {
            Similarity sim = Similarity.ByName(name);
            DMesh3 m0 = Grid(10, 21, Terrain); int src = 10 * 21 + 10;
            var g0 = Run(m0, src); var g = Run(Invariance.Transformed(m0, sim), src);
            foreach (int v in m0.VertexIndices()) {
                if (sim.IsExact) Assert.Equal(g0.Distance[v] * sim.Scale, g.Distance[v]);
                else Assert.True(Math.Abs(g.Distance[v] / sim.Scale - g0.Distance[v]) <= 1e-8 * (1 + g0.Distance[v]) + sim.Resolution(8) * 1e3, $"{name}: vertex {v}");
            }
        }

        // ------------------------------------------------------------------ the pruning decisions, pinned

        // A mutation of a margin of the pruning (the dominance margin, the vertex test, the merge guards, the snapping, the flat
        // flags) changes which windows survive, not the distances beyond about 1e-15 (every pruning decision is conservative by a
        // margin of a few cEps), so the distance checks above cannot see it. The window and merge counts of a run can: the meshes
        // below are built from rational arithmetic (no sin or cos: the same bits on every platform), thin slivers and rotated or
        // jittered grids (the rounding noise puts near ties on both sides of a margin). The numbers are what the code gave when it was
        // written; a deliberate change of the pruning moves them, and the new values go here together with a look at the
        // accuracy tests (docs/design/GEODESICS.md A.7, "hand mutants").

        // rotation by the angle of the 3-4-5 triangle (the cosine 0.6 and the sine 0.8 are doubles): rounding noise in every coordinate
        static DMesh3 Rotated(DMesh3 m, double scale)
        {
            var r = new DMesh3(m);
            foreach (int v in r.VertexIndices()) { Vector3d p = r.GetVertex(v); r.SetVertex(v, new Vector3d((0.6 * p.x - 0.8 * p.y) * scale + 0.3, (0.8 * p.x + 0.6 * p.y) * scale - 0.7, p.z * scale + 1.1)); }
            return r;
        }
        static DMesh3 Jittered(DMesh3 m, double amp, int seed)
        {
            var rnd = new Random(seed); var r = new DMesh3(m);
            foreach (int v in r.VertexIndices()) { Vector3d p = r.GetVertex(v); r.SetVertex(v, new Vector3d(p.x + amp * (rnd.NextDouble() - 0.5), p.y + amp * (rnd.NextDouble() - 0.5), p.z + amp * (rnd.NextDouble() - 0.5))); }
            return r;
        }

        static (DMesh3 m, int[] src) PinMesh(string name)
        {
            switch (name) {
                case "sliver 1e-6": return (Grid(-1, -1e-6, 1, 1e-6, 21, 5, (x, y) => 0), new[] { 10 });
                case "sliver 1e-4 rotated": return (Rotated(Grid(-1, -1e-4, 1, 1e-4, 21, 5, (x, y) => 0), 1.0), new[] { 10, 20 });
                case "pyramid rotated": return (Rotated(Grid(1, 15, (x, y) => 1 - Math.Max(Math.Abs(x), Math.Abs(y))), 1.37), new[] { 0 });
                case "plane corner": return (Grid(1, 21, (x, y) => 0), new[] { 0 });
                case "plane two sources rotated": return (Rotated(Grid(1, 15, (x, y) => 0), 1.37), new[] { 0, 15 * 15 - 1 });
                case "valley rotated": return (Rotated(Grid(-1, -1, 1, 1, 15, 15, (x, y) => 0.75 * Math.Abs(x)), 1.37), new[] { (15 / 2) * 15 + 2 });
                case "jittered plane rotated": return (Rotated(Jittered(Grid(1, 21, (x, y) => 0), 0.01, 22), 1.0), new[] { 220, 5 });
            }
            throw new ArgumentException(name);
        }

        public static IEnumerable<object[]> Pins()
        {
            yield return new object[] { "sliver 1e-6", 2753L, 332L };      // #1965: was 2753 / 331 (the hop error derived in GEODESICS.md A.10: the parent's P turned by the direction error, the placement 16 Eps |A|: one more merge). #1792: was 1661 / 57 (P includes the hop error of the strip's short edges: more windows; xi below xiCap: more merges); 3084 / 291 before each end opened by its own error (#1850), 2934 / 305 before the review of 2026-11-29 (the margin 8 dHop: 2969 / 306; the opening's R in the canonical frame: 2753 / 331)
            yield return new object[] { "sliver 1e-4 rotated", 551L, 54L };   // #1792: was 1591 / 110 (xi no longer grows at the ring: more pruning)
            yield return new object[] { "pyramid rotated", 3340L, 265L };     // #1792: was 3387 (smaller xi: more pruning)
            yield return new object[] { "plane corner", 2927L, 637L };
            yield return new object[] { "plane two sources rotated", 1588L, 212L };
            yield return new object[] { "valley rotated", 2895L, 354L };
            yield return new object[] { "jittered plane rotated", 4922L, 85L };
        }

        [Theory]
        [MemberData(nameof(Pins))]
        public void Pruning_WindowAndMergeCounts_ArePinned(string name, long windows, long merges)
        {
            var (m, src) = PinMesh(name);
            var g = Run(m, src);
            Assert.Equal((windows, merges), (g.Windows, g.Merges));
            AssertAboveStraight(m, g, src);
        }

        [Theory]
        [InlineData("jittered plane rotated")]
        [InlineData("pyramid rotated")]
        public void PinnedMeshes_AgreeWithTheCertifiedOracle(string name)
        {
            var (m, src) = PinMesh(name);
            AssertAgreesWithOracle(m, Run(m, src), src);
        }

        // ------------------------------------------------------------------ the exact trim (GEODESICS.md A.7, "Exact trimming")

        // The saddle 0.3 (x^2 - y^2) has a pseudo-source at every vertex: windows per vertex grow with the grid width. Before the exact trim the
        // default budget of 64 per vertex ended the 71 x 71 grid in WindowLimit (75.5 per vertex, 380603 windows on master); the trim needs 57.7.
        [Fact]
        public void Saddle71_FinishesUnderTheDefaultBudget_WhereTheDepthSixBisectionRanOutOfIt()
        {
            int n = 71; var (m, src) = Family("saddle", n);
            var g = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(src));
            Assert.True(g.Windows < 64L * m.VertexCount, $"{g.Windows} windows");
            Assert.True(g.Windows < 380603 * 0.8, $"{g.Windows} windows against 380603 before the trim");
            AssertAboveStraight(m, g, src);
            Assert.Equal(0, g.Distance[src[0]]);
            AssertNotAboveEdgePath(m, g, src[0]);
            // the mesh is symmetric about the source up to the diagonals: the distances to the four corners agree to the diagonals' effect
            double ext = Extent(m); int c0 = 0, c1 = n - 1, c2 = (n - 1) * n, c3 = n * n - 1;
            Assert.True(Math.Abs(g.Distance[c0] - g.Distance[c3]) <= 1e-9 * g.Distance[c0] && Math.Abs(g.Distance[c1] - g.Distance[c2]) <= 1e-9 * g.Distance[c1] + ext * 1e-12);
        }

        static void AssertNotAboveEdgePath(DMesh3 m, PolyhedralGeodesicDistance g, int a)
        {
            var dj = new double[m.MaxVertexID]; for (int i = 0; i < dj.Length; ++i) dj[i] = double.PositiveInfinity; dj[a] = 0;
            var q = new SortedSet<(double, int)> { (0, a) };
            while (q.Count > 0) { var (k, v) = q.Min; q.Remove(q.Min); if (k > dj[v]) continue; foreach (int u in m.VtxVerticesItr(v)) { double nd = dj[v] + m.GetVertex(v).Distance(m.GetVertex(u)); if (nd < dj[u]) { dj[u] = nd; q.Add((nd, u)); } } }
            foreach (int v in m.VertexIndices()) Assert.True(g.Distance[v] <= dj[v] * (1 + 1e-12) + 1e-12, $"vertex {v}");
        }

        [Fact]
        public void Saddle41_TrimmedWindowCount_IsPinned_AndBelowTheBisectionRun()
        {
            var (m, src) = Family("saddle", 41); var g = Run(m, src);
            Assert.Equal(53887L, g.Windows);
            Assert.True(g.Windows < 63310L, "63310 windows before the trim");
            AssertAgreesWithOracle(m, g, src);
        }

        [Theory]
        [InlineData("saddle", 21)]
        [InlineData("saddle", 31)]
        public void Saddle_AgreesWithTheCertifiedOracle_AndReuseGivesTheSameBits(string f, int n)
        {
            var (m, src) = Family(f, n); var g = new PolyhedralGeodesicDistance(m);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(src));
            AssertAgreesWithOracle(m, g, src);
            var d1 = (double[])g.Distance.Clone(); long w1 = g.Windows;
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(new[] { 0 }));
            Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(src));
            Assert.Equal(d1, g.Distance); Assert.Equal(w1, g.Windows);
        }

        // the strip of height 1e-6 is where the derived hop error (GEODESICS.md A.10, #1965) passes its floor: short child edges far from the
        // frame's origin. Its bounds are homogeneous, so the exact similarities (the 2^k scales, the exact shifts) run the same bits: the same
        // distances, windows and merges. The inexact ones round the strip out of its exact flatness, and a strip of aspect 2e6 that is not
        // flat ends in WindowLimit (or DegenerateTriangles when rounding collapses a row), on master as well: the documented limit of the
        // class (GEODESICS.md A.7 "Limits", #1825), not a property of the hop's bound
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void SliverStrip_UnderSimilarities_ExactScalesGiveTheSameBits(string name)
        {
            Similarity sim = Similarity.ByName(name);
            if (!sim.IsExact) return;       // (see above)
            var (m0, src) = PinMesh("sliver 1e-6");
            var g0 = Run(m0, src); var g = Run(Invariance.Transformed(m0, sim), src);
            foreach (int v in m0.VertexIndices()) Assert.Equal(g0.Distance[v] * sim.Scale, g.Distance[v]);
            Assert.Equal(g0.Windows, g.Windows); Assert.Equal(g0.Merges, g.Merges);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Saddle_UnderSimilarities_ExactScalesGiveTheSameBits(string name)
        {
            Similarity sim = Similarity.ByName(name);
            var (m0, src) = Family("saddle", 21);
            var g0 = Run(m0, src); var g = Run(Invariance.Transformed(m0, sim), src);
            foreach (int v in m0.VertexIndices()) {
                if (sim.IsExact) Assert.Equal(g0.Distance[v] * sim.Scale, g.Distance[v]);
                else Assert.True(Math.Abs(g.Distance[v] / sim.Scale - g0.Distance[v]) <= 1e-8 * (1 + g0.Distance[v]) + sim.Resolution(2) * 1e3, $"{name}: vertex {v}");
            }
            if (sim.IsExact) Assert.Equal(g0.Windows, g.Windows);
        }

        static bool InPieces(List<(double l, double r)> p, double x) => p.Any(t => x >= t.l && x <= t.r);

        // The trimmed set against a dense sampling of the defining inequality: every point of a piece satisfies it (soundness: the piece is never
        // larger than the truth), and a sample that satisfies it by more than the resolution of the bisection lies in a piece (completeness).
        // The cases: the two functions cross once (a prefix or a suffix), the difference has its maximum inside (the set is a middle piece: the
        // critical point splits the interval), its minimum inside (two outer pieces), the origins at one height (no critical point), a margin.
        public static IEnumerable<object[]> TrimCases()
        {
            yield return new object[] { 0.3, -1.0, 0.0, 2.0, -1.5, 0.0, 0.0, 4.0, 0.0 };       // crossing once
            yield return new object[] { 1.0, -0.2, 0.0, 3.0, -2.0, 0.0, -3.0, 6.0, 0.05 };     // difference peaks inside (a is close, b far: a is not worse in the middle)
            yield return new object[] { 1.0, -2.0, 1.0, 1.4, -0.1, 0.0, -2.0, 4.0, 0.0 };      // a far and high sigma, b near: a worse in the middle, maybe not at the ends
            yield return new object[] { 0.0, -1.0, 0.5, 1.0, -1.0, 0.0, -2.0, 3.0, 0.0 };      // equal heights
            yield return new object[] { 0.0, -1.0, 0.2, 0.1, -1.1, 0.0, -2.0, 3.0, 1e-3 };     // nearly equal, with a margin
            yield return new object[] { 0.5, -0.5, 0.0, 1.5, -3.0, 2.0, -1.0, 3.0, 0.0 };      // b with a large sigma
            yield return new object[] { 0.5, 0.0, 0.0, 1.5, -1.0, 0.0, -1.0, 3.0, 0.0 };       // a on the line of the edge (the kink of |x - sa| is at its origin)
            yield return new object[] { 0.5, -1.0, 0.0, 1.5, 0.0, 0.3, -1.0, 3.0, 0.01 };      // b on the line of the edge
            yield return new object[] { 0.0, -1.0, 0.4, 2.0, -1.0, 0.0, -1.0, 4.0, 0.01 };     // equal heights, a margin (no critical point)
            yield return new object[] { 0.0, -0.5, 0.0, 0.0, -0.5, 0.0, -1.0, 1.0, 0.0 };      // the same function twice: nothing is worse
        }

        [Theory]
        [MemberData(nameof(TrimCases))]
        public void ExactTrim_MatchesTheDefiningInequality_OnASampling(double ax, double ay, double sa, double bx, double by, double sb, double l, double r, double m)
        {
            var p = PolyhedralGeodesicDistance.DominatedPieces(ax, ay, sa, bx, by, sb, l, r, m);
            double Fa(double x) => sa + Math.Sqrt((x - ax) * (x - ax) + ay * ay);
            double Fb(double x) => sb + Math.Sqrt((x - bx) * (x - bx) + by * by);
            foreach (var t in p) Assert.True(t.r > t.l && t.l >= l && t.r <= r);
            for (int i = 1; i < p.Count; ++i) Assert.True(p[i].l > p[i - 1].r);
            int inside = 0;
            for (int k = 0; k <= 20000; ++k) {
                double x = l + (r - l) * k / 20000; double gap = Fa(x) - Fb(x) - m;
                if (InPieces(p, x)) { ++inside; Assert.True(gap > -1e-12, $"x = {x}: inside a piece, gap {gap}"); }
                else Assert.True(gap < 1e-9, $"x = {x}: outside every piece, gap {gap}");
            }
            if (p.Count == 0) Assert.True(inside == 0);
        }

        [Fact]
        public void ExactTrim_EmptyOrReversedInterval_GivesNothing()
        {
            Assert.Empty(PolyhedralGeodesicDistance.DominatedPieces(0, -1, 100, 0, -1, 0, 2, 2, 0));
            Assert.Empty(PolyhedralGeodesicDistance.DominatedPieces(0, -1, 100, 0, -1, 0, 3, 2, 0));
        }

        [Fact]
        public void CutEnds_RemovesThePiecesAtTheEnds_ALeftPieceInTheMiddleStays()
        {
            void Check(double[] rem, double b0, double b1, double elo, double ehi)
            {
                var l = new List<(double l, double r)>(); for (int i = 0; i < rem.Length; i += 2) l.Add((rem[i], rem[i + 1]));
                PolyhedralGeodesicDistance.CutEnds(l, b0, b1, out double lo, out double hi);
                Assert.Equal((elo, ehi), (lo, hi));
            }
            Check(new[] { 0.0, 0.4 }, 0, 1, 0.4, 1);                        // the low end
            Check(new[] { 0.7, 1.0 }, 0, 1, 0, 0.7);                        // the high end
            Check(new[] { 0.0, 0.2, 0.9, 1.0 }, 0, 1, 0.2, 0.9);            // both
            Check(new[] { 0.3, 0.5 }, 0, 1, 0, 1);                          // the middle: b stays whole (a split makes more windows)
            Check(new[] { -1.0, 0.5, 0.6, 2.0 }, 0, 1, 0.5, 0.6);           // pieces reaching beyond the window's own interval
            var all = new List<(double l, double r)> { (0, 1) };
            PolyhedralGeodesicDistance.CutEnds(all, 0, 1, out double l0, out double h0);
            Assert.True(!(h0 > l0), "a window covered completely is dead");
            Check(new[] { 0.0, 0.3, 0.3, 1.0 }, 0, 1, 1, 0);                // two touching pieces cover it: dead (hi <= lo)
        }

        [Fact]
        public void ExactTrim_TheCriticalPointSplitsTheInterval_AMiddlePieceAndTwoOuterPieces()
        {
            // g = |x - sa| - |x - sb| has its extremum where x, sa and sb are collinear, of size |sa - sb| (the triangle inequality), and tends to
            // the difference of the x coordinates at both ends. a above b on one vertical line: g is largest at x = 0 and 0 at both ends
            var peak = PolyhedralGeodesicDistance.DominatedPieces(0.0, -3.0, 0.0, 0.0, -0.1, 0.0, -10, 10, 0.5);
            Assert.True(peak.Count == 1 && peak[0].l > -10 && peak[0].r < 10 && peak[0].l < 0 && peak[0].r > 0, $"a middle piece: {string.Join(",", peak)}");
            Assert.True(Math.Abs(peak[0].l + peak[0].r) < 1e-9, "symmetric about the critical point");
            // a near, b far, sigma_a larger: g is smallest at x = 0, and the set {g > c} with c below that minimum misses a middle piece only
            var two = PolyhedralGeodesicDistance.DominatedPieces(0.0, -0.1, 3.0, 0.0, -3.0, 0.0, -10, 10, 0.5);
            Assert.True(two.Count == 2 && two[0].l == -10 && two[1].r == 10 && two[0].r < 0 && two[1].l > 0, $"two outer pieces: {string.Join(",", two)}");
            // the whole interval and nothing
            Assert.Single(PolyhedralGeodesicDistance.DominatedPieces(0.0, -0.1, 100.0, 0.0, -0.1, 0.0, -1, 1, 0.0));
            Assert.Empty(PolyhedralGeodesicDistance.DominatedPieces(0.0, -0.1, 0.0, 0.0, -0.1, 0.0, -1, 1, 0.0));
        }

        // ------------------------------------------------------------------ the 10^4-vertex comparisons (the oracle's run is the check)

        [Theory]
        [Trait("Category", "Nightly")]
        [InlineData("plane centre")]
        [InlineData("terrain")]
        [InlineData("ridge 4")]
        [InlineData("saddle")]
        public void TenThousandVertices_AgreeWithTheCertifiedOracle(string f)
        {
            // Nightly: the oracle needs 3-14 s at 101 x 101 vertices, more than the 5 s of a PR test, and its run is the check
            var (m, src) = Family(f, 101);
            // the saddle needs about 120 windows per vertex at 101 x 101 (the count grows with the grid width): above the default budget of 64
            var g = new PolyhedralGeodesicDistance(m) { MaxWindows = 3_000_000 }; Assert.Equal(PolyhedralGeodesicStatus.Ok, g.Compute(src));
            var orc = new ExactMeshGeodesicDistance(m) { MaxWindows = 3_000_000 };
            Assert.Equal(ExactMeshGeodesicDistance.Result.Ok, orc.Compute(src));
            double ext = Extent(m);
            foreach (int v in m.VertexIndices()) {
                double tol = Tol(orc.Upper[v], ext);
                Assert.True(g.Distance[v] >= orc.Lower[v] - tol && g.Distance[v] <= orc.Upper[v] + tol, $"{f} vertex {v}");
            }
        }

        // ------------------------------------------------------------------ PGD-1 fast angle-sum classification & precomputed side frames

        [Fact]
        public void FastCornerAngle_PGD1_GuardsAndExactOracle()
        {
            // 1) Length-squared range guards (AngleLenSqLo = 1e-100, AngleLenSqHi = 1e100)
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(1e-55, 0, 0, 0, 1, 0, out _));
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(1, 0, 0, 0, 1e-55, 0, out _));
            Assert.True(PolyhedralGeodesicDistance.TryFastCornerAngle(1e-49, 0, 0, 0, 1e-49, 0, out double aSmall));
            Assert.True(Math.Abs(aSmall - 0.5 * Math.PI) < 1e-14);

            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(1e55, 0, 0, 0, 1, 0, out _));
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(1, 0, 0, 0, 1e55, 0, out _));
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(1e200, 0, 0, 0, 1e200, 0, out _));
            Assert.True(PolyhedralGeodesicDistance.TryFastCornerAngle(1e49, 0, 0, 0, 1e49, 0, out double aBig));
            Assert.True(Math.Abs(aBig - 0.5 * Math.PI) < 1e-14);

            // 2) Sliver, collinear, zero, NaN, and Inf guards (AngleSliverRelSq = 1e-20)
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(1, 0, 0, 1, 1e-11, 0, out _));
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(1, 0, 0, -1, 1e-11, 0, out _));
            Assert.True(PolyhedralGeodesicDistance.TryFastCornerAngle(1, 0, 0, 1, 1e-9, 0, out double aThin));
            Assert.True(Math.Abs(aThin - 1e-9) < 1e-14);
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(0, 0, 0, 1, 0, 0, out _));
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(double.NaN, 1, 0, 0, 1, 0, out _));
            Assert.False(PolyhedralGeodesicDistance.TryFastCornerAngle(double.PositiveInfinity, 1, 0, 0, 1, 0, out _));

            // 3) Randomized oracle against ExactMeshGeodesicDistance.CornerAngle across 1,000 non-sliver corners and scales
            var rnd = new Random(1663);
            double[] scales = { 1e-30, 1e-10, 1.0, 1e10, 1e30 };
            int tested = 0;
            for (int i = 0; i < 1000; ++i) {
                double sc = scales[i % scales.Length];
                Vector3d u = new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1) * sc;
                Vector3d w = new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1) * sc;
                if (!PolyhedralGeodesicDistance.TryFastCornerAngle(u.x, u.y, u.z, w.x, w.y, w.z, out double ang))
                    continue;
                ++tested;
                ExactInterval iv = ExactMeshGeodesicDistance.CornerAngle(Vector3d.Zero, u, w);
                Assert.True(ang >= iv.Lo - 1e-14 && ang <= iv.Hi + 1e-14,
                    $"i={i} sc={sc}: ang={ang:R} outside [{iv.Lo:R}, {iv.Hi:R}]");
            }
            Assert.True(tested > 990, $"expected >990 non-sliver corners tested, got {tested}");
        }

        static DMesh3 StarFan(int k, double centerZ, double wobbleZ = 0.0, bool flipFirst = false)
        {
            var m = new DMesh3();
            m.AppendVertex(new Vector3d(0, 0, centerZ));
            for (int i = 0; i < k; ++i) {
                double th = 2.0 * Math.PI * i / k;
                double z = (i & 1) == 0 ? wobbleZ : -wobbleZ;
                m.AppendVertex(new Vector3d(Math.Cos(th), Math.Sin(th), z));
            }
            for (int i = 0; i < k; ++i) {
                int a = 1 + i, b = 1 + (i + 1) % k;
                if (flipFirst && i == 0) m.AppendTriangle(0, b, a);
                else m.AppendTriangle(0, a, b);
            }
            return m;
        }

        [Fact]
        public void FastVertexClassification_MatchesOracleAcrossCurvaturesSliversAndScales()
        {
            // 1) Near-2*pi boundary: inside AngleBand (1e-6) must fall back to oracle; outside takes fast path and agrees with oracle.
            //    For a regular 6-gon cone of radius 1 and apex height h, angle sum = 2*pi - 2*sqrt(3)*h^2 + O(h^4).
            //    h = 4e-4 => defect ~ 5.54e-7 (< 1e-6: fallback); h = 3e-3 => defect ~ 3.12e-5 (> 1e-6: fast convex, kind 0).
            {
                DMesh3 nearConvex = StarFan(6, 4e-4);
                var gNear = Run(nearConvex, 1);
                Assert.Equal(0, gNear.FastClassifiedCount);
                AssertAgreesWithOracle(nearConvex, gNear, 1);

                DMesh3 clearConvex = StarFan(6, 3e-3);
                var gClear = Run(clearConvex, 1);
                Assert.Equal(1, gClear.FastClassifiedCount);
                Assert.True(gClear.TryFastAngleSumKind(0, 6, out byte kConv));
                Assert.Equal((byte)0, kConv);
                AssertAgreesWithOracle(clearConvex, gClear, 1);

                // Saddle fan: alternating rim heights +-w => angle sum = 2*pi + 6*sqrt(3)*w^2 + O(w^4) > 2*pi.
                // w = 2e-4 => excess ~ 4.16e-7 (< 1e-6: fallback); w = 3e-3 => excess ~ 9.35e-5 (> 1e-6: fast saddle, kind 1).
                DMesh3 nearSaddle = StarFan(6, 0.0, 2e-4);
                var gNearS = Run(nearSaddle, 1);
                Assert.Equal(0, gNearS.FastClassifiedCount);
                AssertAgreesWithOracle(nearSaddle, gNearS, 1);

                DMesh3 clearSaddle = StarFan(6, 0.0, 3e-3);
                var gClearS = Run(clearSaddle, 1);
                Assert.Equal(1, gClearS.FastClassifiedCount);
                Assert.True(gClearS.TryFastAngleSumKind(0, 6, out byte kSad));
                Assert.Equal((byte)1, kSad);
                AssertAgreesWithOracle(clearSaddle, gClearS, 1);

                // Inconsistently wound interior fan: TryFastAngleSumKind is symmetric in triangle orientation
                DMesh3 nonOrient = StarFan(6, 0.3, 0.0, flipFirst: true);
                var gNo = Run(nonOrient, 1);
                Assert.Equal(1, gNo.FastClassifiedCount);
                Assert.True(gNo.TryFastAngleSumKind(0, 6, out byte kNo));
                Assert.Equal((byte)0, kNo);
                AssertAgreesWithOracle(nonOrient, gNo, 1);
            }

            // 2) Interior sliver fallback: one incident triangle has cross^2 <= 1e-20 * u^2 * w^2 => must fall back to oracle
            {
                var sliverFan = new DMesh3();
                sliverFan.AppendVertex(new Vector3d(0, 0, 0.3));
                sliverFan.AppendVertex(new Vector3d(1, 0, 0));
                sliverFan.AppendVertex(new Vector3d(1, 1e-11, 0));   // tiny angle ~ 1e-11 rad -> c2 / (u2*w2) ~ 1e-22 <= 1e-20
                sliverFan.AppendVertex(new Vector3d(0, 1, 0));
                sliverFan.AppendVertex(new Vector3d(-1, 0, 0));
                sliverFan.AppendVertex(new Vector3d(0, -1, 0));
                for (int i = 0; i < 5; ++i)
                    sliverFan.AppendTriangle(0, 1 + i, 1 + (i + 1) % 5);
                var gSliv = Run(sliverFan, 1);
                Assert.Equal(0, gSliv.FastClassifiedCount);
                AssertAgreesWithOracle(sliverFan, gSliv, 1);
            }

            // 3) High-valence boundary: tc == AngleMaxValence (1024) takes fast path; tc == 1025 falls back (kills > vs >=)
            {
                DMesh3 atCap = StarFan(1024, 0.5);
                var gAt = Run(atCap, 1);
                Assert.Equal(1, gAt.FastClassifiedCount);
                Assert.Equal(PolyhedralGeodesicStatus.Ok, gAt.Status);

                DMesh3 aboveCap = StarFan(1025, 0.5);
                var gHv = Run(aboveCap, 1);
                Assert.Equal(0, gHv.FastClassifiedCount);
                Assert.Equal(PolyhedralGeodesicStatus.Ok, gHv.Status);
                AssertAboveStraight(aboveCap, gHv, 1);
            }

            // 4) Curved vs flat meshes (including ridge 4 straight-fold flat-first fallback) & reuse after failure/WindowLimit
            {
                var (terrain, tSrc) = Family("terrain", 21);
                var gT = Run(terrain, tSrc);
                Assert.True(gT.FastClassifiedCount > 300, $"expected fast path on terrain interior, got {gT.FastClassifiedCount}");
                AssertAgreesWithOracle(terrain, gT, tSrc);

                var (plane, pSrc) = Family("plane centre", 21);
                var gP = Run(plane, pSrc);
                Assert.Equal(0, gP.FastClassifiedCount);
                AssertAgreesWithOracle(plane, gP, pSrc);

                var (ridge, rSrc) = Family("ridge 4", 21);
                var gR = Run(ridge, rSrc);
                Assert.Equal(0, gR.FastClassifiedCount);
                AssertAgreesWithOracle(ridge, gR, rSrc);

                // Reuse across Ok, NoSource, WindowLimit, and back to Ok resets FastClassifiedCount and matches fresh instance bit-for-bit
                var gReuse = new PolyhedralGeodesicDistance(terrain);
                Assert.Equal(PolyhedralGeodesicStatus.Ok, gReuse.Compute(tSrc));
                int fc1 = gReuse.FastClassifiedCount;
                double[] d1 = (double[])gReuse.Distance.Clone();
                Assert.Equal(PolyhedralGeodesicStatus.NoSource, gReuse.Compute(Array.Empty<int>()));
                Assert.Equal(0, gReuse.FastClassifiedCount);
                gReuse.MaxWindows = 50;
                Assert.Equal(PolyhedralGeodesicStatus.WindowLimit, gReuse.Compute(tSrc));
                gReuse.MaxWindows = 0;
                Assert.Equal(PolyhedralGeodesicStatus.Ok, gReuse.Compute(tSrc));
                Assert.Equal(fc1, gReuse.FastClassifiedCount);
                Assert.Equal(d1, gReuse.Distance);
                Assert.Equal(gT.Distance, gReuse.Distance);
                Assert.Equal(gT.Windows, gReuse.Windows);
            }

            // 5) UTM shift & extreme 2^k scaling: bit-identical across 2^-60 and 2^60, agrees with oracle at UTM coordinates
            {
                var (dome, src) = Family("dome 0.3", 15);
                var g0 = Run(dome, src);
                foreach (double sc in new[] { Math.Pow(2, -60), Math.Pow(2, 60) }) {
                    DMesh3 scaled = new DMesh3(dome);
                    MeshTransforms.Scale(scaled, sc);
                    var gs = Run(scaled, src);
                    Assert.Equal(g0.FastClassifiedCount, gs.FastClassifiedCount);
                    Assert.Equal(g0.Windows, gs.Windows);
                    foreach (int v in dome.VertexIndices())
                        Assert.Equal(g0.Distance[v] * sc, gs.Distance[v]);
                }

                DMesh3 utm = new DMesh3(dome);
                MeshTransforms.Translate(utm, new Vector3d(632117.25, 5712043.5, 113.75));
                var gUtm = Run(utm, src);
                Assert.True(gUtm.FastClassifiedCount > 100);
                AssertAgreesWithOracle(utm, gUtm, src);
            }
        }
    }
}
