using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The triangle quality pass on a simplified alpha wrap (MeshRobustRepair.AlphaWrapQualityPass,
    /// AlphaWrapQualityPass): fewer slivers, every changed triangle within the tolerance of the unsimplified wrap,
    /// no self-intersections, the topology kept; deterministic and scale invariant.
    /// </summary>
    public class AlphaWrapQualityPassTests
    {
        // an alpha wrap of a box (flat faces: the simplification leaves slivers) and its simplification
        static void BoxWrap(Box3d b, out DMesh3 wrap, out DMesh3 simplified, out double tol)
        {
            // (the wrap and its simplification of the default box are computed once for the class and handed out as copies:
            // 15 tests start from them, each used to spend 0.3 - 1 s on the same wrap)
            if (b.Equals(DefaultBox)) {
                var c = DefaultBoxWrap.Value;
                wrap = new DMesh3(c.Item1);
                simplified = new DMesh3(c.Item2);
                tol = c.Item3;
                return;
            }
            BoxWrapUncached(b, out wrap, out simplified, out tol);
        }

        static readonly Lazy<Tuple<DMesh3, DMesh3, double>> DefaultBoxWrap = new Lazy<Tuple<DMesh3, DMesh3, double>>(() => {
            BoxWrapUncached(DefaultBox, out DMesh3 w, out DMesh3 s, out double t);
            return Tuple.Create(w, s, t);
        });

        static void BoxWrapUncached(Box3d b, out DMesh3 wrap, out DMesh3 simplified, out double tol)
        {
            DMesh3 box = new TrivialBox3Generator() { Box = b, NoSharedVertices = false }.Generate().MakeDMesh();
            var w = new MeshAlphaWrap(box) { RelativeAlpha = 60, RelativeOffset = 600 };
            Assert.True(w.Compute());
            wrap = w.Result;
            tol = 0.5 * w.UsedOffset;
            // (with the earlier guard of the simplification, which leaves the slivers and caps the pass is made for; the
            // guard of SimplifyWithin now avoids most of them, WrapSimplifyQualityTests)
            simplified = MeshRobustRepair.SimplifyWithin(wrap, tol, tol, true, () => false, out int subdivisions, 0.05, false);
            Assert.NotNull(simplified);
        }

        static Box3d DefaultBox => new Box3d(Vector3d.Zero, new Vector3d(1, 0.6, 0.3));

        static double MinAngle(DMesh3 m, int t)
        {
            Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
            m.GetTriVertices(t, ref a, ref b, ref c);
            double A = Vector3d.AngleD((b - a).Normalized, (c - a).Normalized), B = Vector3d.AngleD((a - b).Normalized, (c - b).Normalized);
            return Math.Min(A, Math.Min(B, 180 - A - B));
        }

        // the 1 %-worst minimum angle
        static double P01(DMesh3 m)
        {
            var a = m.TriangleIndices().Select(t => MinAngle(m, t)).OrderBy(x => x).ToArray();
            return a[a.Length / 100];
        }

        static double HausdorffUpper(DMesh3 from, DMesh3 to, double tol)
        {
            var hd = new MeshHausdorffDistance(from, to) { Symmetric = false, Tolerance = 0.01 * tol };
            Assert.True(hd.Compute() && hd.Converged);
            return hd.UpperBound;
        }

        // the vertices (bits of the coordinates) and triangles of a mesh, in id order, hashed
        static string MeshHash(DMesh3 m)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create()) {
                var bytes = new List<byte>();
                foreach (int v in m.VertexIndices()) {
                    Vector3d p = m.GetVertex(v);
                    bytes.AddRange(BitConverter.GetBytes(v));
                    bytes.AddRange(BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(p.x)));
                    bytes.AddRange(BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(p.y)));
                    bytes.AddRange(BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(p.z)));
                }
                foreach (int t in m.TriangleIndices()) {
                    Index3i tv = m.GetTriangle(t);
                    bytes.AddRange(BitConverter.GetBytes(t)); bytes.AddRange(BitConverter.GetBytes(tv.a));
                    bytes.AddRange(BitConverter.GetBytes(tv.b)); bytes.AddRange(BitConverter.GetBytes(tv.c));
                }
                return BitConverter.ToString(sha.ComputeHash(bytes.ToArray())).Replace("-", "").Substring(0, 16);
            }
        }

        /// <summary>
        /// a pin of the pass's output on the default box wrap (vertices and triangles bit for bit): the pass's helpers are
        /// shared with RemeshQualityPass, and its output must not change with that (or any other refactoring)
        /// </summary>
        [Fact]
        public void ImproveWrapQuality_OutputPinned()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 q = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false);
            Assert.Equal("69845F1028FA3DCE", MeshHash(q));
        }

        [Fact]
        public void ImproveWrapQuality_FewerSlivers_WithinTolerance_Clean_SameTopology()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 copy = new DMesh3(simp);
            DMesh3 q = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false);
            Assert.NotNull(q);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(q, true));
            // flips and moves only: the same vertices, triangles and genus
            Assert.Equal(simp.VertexCount, q.VertexCount);
            Assert.Equal(simp.TriangleCount, q.TriangleCount);
            Assert.Equal(MeshTopologySummary.Compute(simp).Genus, MeshTopologySummary.Compute(q).Genus);
            // better: the 1 %-worst and the worst minimum angle
            double before = P01(simp), after = P01(q);
            Assert.True(after > before + 2, $"1 %-worst min angle {before} -> {after}");
            Assert.True(q.TriangleIndices().Min(t => MinAngle(q, t)) >= simp.TriangleIndices().Min(t => MinAngle(simp, t)));
            // within the tolerance of the unsimplified wrap (certified by the bounds without the patch bound)
            Assert.True(HausdorffUpper(q, wrap, tol) <= tol);
            // the input is not changed
            Assert.Equal("", Invariance.Difference(copy, simp));
        }

        // ImproveWrapQuality returns its result without a second Hausdorff check: certified by construction (every new
        // triangle by IsWithin, the others by the simplification's certificate). Checked here with the bounds without the
        // patch bound, over inputs and every kind of operation (default, collapses, splits of more caps, moves only)
        // one row per input (#698: 5.2-6.9 s alone in one test, up to 17 s in a full run); a row checks the 4 variants on its input
        [Trait("Category", "Slow")]
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void ImproveWrapQuality_CertifiedByConstruction(int inputIndex)
        {
            var inputs = new List<DMesh3> {
                new TrivialBox3Generator() { Box = DefaultBox, NoSharedVertices = false }.Generate().MakeDMesh(),
                new CappedCylinderGenerator() { BaseRadius = 0.5f, TopRadius = 0.5f, Height = 1.5f, Slices = 24, NoSharedVertices = false }.Generate().MakeDMesh(),
                AlphaWrapTests.Ellipsoid(5, 0.3, 0.45), AlphaWrapTests.RandomSoup(42), AlphaWrapTests.RandomSoup(173)
            };
            var variants = new List<Action<AlphaWrapQualityPass>> {
                MeshRobustRepair.DefaultWrapQuality,
                p => { MeshRobustRepair.DefaultWrapQuality(p); p.EnableCollapses = true; },
                p => { MeshRobustRepair.DefaultWrapQuality(p); p.SplitCapsAboveDegrees = 120; p.MaxTriangleGrowth = 0.2; },
                p => { p.EnableFlips = false; },
            };
            int checkedResults = 0;
            {
                DMesh3 input = inputs[inputIndex];
                var w = new MeshAlphaWrap(input) { RelativeAlpha = 60, RelativeOffset = 600 };
                Assert.True(w.Compute(), w.Error);
                double tol = 0.5 * w.UsedOffset;
                DMesh3 simp = MeshRobustRepair.SimplifyWithin(w.Result, tol, tol, true, () => false);
                Assert.NotNull(simp);
                foreach (var configure in variants) {
                    bool hausdorffChecked;
                    DMesh3 q = MeshRobustRepair.ImproveWrapQuality(simp, w.Result, tol, true, () => false, configure, out hausdorffChecked);
                    Assert.False(hausdorffChecked);      // certified by construction: no second check
                    if (q == null) continue;
                    checkedResults++;
                    Assert.True(HausdorffUpper(q, w.Result, tol) <= tol, $"{checkedResults}: not within {tol}");
                }
            }
            Assert.True(checkedResults >= 4, $"{checkedResults} results");
        }

        [Fact]
        public void Pass_KeepsEveryTriangleWithinItsTolerance_AndCountsOperations()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            // a tolerance below the simplification's own deviation: the pass may only make changes that stay within it
            foreach (double t in new[] { tol, 0.3 * tol }) {
                var pass = new AlphaWrapQualityPass(new DMesh3(simp), wrap, t);
                Assert.True(pass.Compute());
                Assert.True(pass.Flips + pass.Moves > 0);
                Assert.True(pass.RejectedByDeviation > 0, "the tolerance must reject some operations");
                // every triangle that changed is within t; the unchanged ones keep the simplification's deviation
                var tree = new DMeshAABBTree3(wrap, true);
                var bounds = new TriangleDeviationBounds(wrap);
                var before = new HashSet<string>(simp.TriangleIndices().Select(k => key(simp, k)));
                int changed = 0;
                foreach (int k in pass.Mesh.TriangleIndices()) {
                    if (before.Contains(key(pass.Mesh, k))) continue;
                    changed++;
                    Index3i tv = pass.Mesh.GetTriangle(k);
                    Assert.True(bounds.IsWithin(tree, pass.Mesh.GetVertex(tv.a), pass.Mesh.GetVertex(tv.b), pass.Mesh.GetVertex(tv.c), t * 1.000001, 12),
                        $"tolerance {t}: changed triangle {k} not within it");
                }
                Assert.True(changed > 0);
            }
        }

        // a triangle by its corner positions (independent of ids)
        static string key(DMesh3 m, int t)
        {
            Index3i tv = m.GetTriangle(t);
            var p = new[] { m.GetVertex(tv.a), m.GetVertex(tv.b), m.GetVertex(tv.c) }.Select(v => $"{v.x:R},{v.y:R},{v.z:R}").OrderBy(x => x);
            return string.Join(";", p);
        }

        [Fact]
        public void Accept_RejectsIntersectingAndFarTriangles()
        {
            // two parallel grids 0.01 apart; reference = the mesh itself
            DMesh3 m = new DMesh3();
            Func<double, int[,]> grid = (z) => {
                var ids = new int[6, 6];
                for (int j = 0; j < 6; ++j) for (int i = 0; i < 6; ++i) ids[i, j] = m.AppendVertex(new Vector3d(i * 0.2, j * 0.2, z));
                for (int j = 0; j < 5; ++j) for (int i = 0; i < 5; ++i) {
                    m.AppendTriangle(ids[i, j], ids[i + 1, j], ids[i + 1, j + 1]);
                    m.AppendTriangle(ids[i, j], ids[i + 1, j + 1], ids[i, j + 1]);
                }
                return ids;
            };
            grid(0); grid(0.01);
            var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 0.05);
            pass.Prepare();
            // a new triangle through the other sheet: rejected by the intersection check (it is within the tolerance)
            var through = new Triangle3d(new Vector3d(0.3, 0.3, -0.004), new Vector3d(0.5, 0.3, 0.014), new Vector3d(0.4, 0.5, 0.005));
            Assert.False(pass.accept(new List<Index3i> { new Index3i(1000, 1001, 1002) }, new List<Triangle3d> { through }, new HashSet<int>()));
            Assert.Equal(1, pass.RejectedByIntersection);
            // between the sheets, touching neither: accepted
            var between = new Triangle3d(new Vector3d(0.3, 0.3, 0.005), new Vector3d(0.5, 0.3, 0.005), new Vector3d(0.4, 0.5, 0.005));
            Assert.True(pass.accept(new List<Index3i> { new Index3i(1000, 1001, 1002) }, new List<Triangle3d> { between }, new HashSet<int>()));
            // far above: rejected by the tolerance
            var far = new Triangle3d(new Vector3d(0.3, 0.3, 0.2), new Vector3d(0.5, 0.3, 0.2), new Vector3d(0.4, 0.5, 0.2));
            Assert.False(pass.accept(new List<Index3i> { new Index3i(1000, 1001, 1002) }, new List<Triangle3d> { far }, new HashSet<int>()));
            Assert.Equal(1, pass.RejectedByDeviation);
            // two new triangles that cross each other
            var a = new Triangle3d(new Vector3d(0.3, 0.3, 0.003), new Vector3d(0.5, 0.3, 0.003), new Vector3d(0.4, 0.5, 0.003));
            var b = new Triangle3d(new Vector3d(0.4, 0.25, 0.001), new Vector3d(0.4, 0.45, 0.001), new Vector3d(0.42, 0.35, 0.007));
            Assert.False(pass.accept(new List<Index3i> { new Index3i(1000, 1001, 1002), new Index3i(1003, 1004, 1005) },
                new List<Triangle3d> { a, b }, new HashSet<int>()));
            Assert.Equal(2, pass.RejectedByIntersection);
        }

        [Fact]
        public void NormalGuard_NoFlipAcrossASharpEdge()
        {
            // two slivers folded over their shared edge ab at 90 degrees: the flip to cd would give fatter triangles,
            // but they turn by about 45 degrees; the tolerance allows it, only the normal guard rejects it
            Func<double, AlphaWrapQualityPass> run = (turn) => {
                var m = new DMesh3();
                int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(1, 0, 0)),
                    c = m.AppendVertex(new Vector3d(0.5, 0.06, -0.06)), d = m.AppendVertex(new Vector3d(0.5, -0.06, -0.06));
                m.AppendTriangle(a, b, c); m.AppendTriangle(b, a, d);
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 100) { EnableMoves = false, MaxNormalTurnDegrees = turn };
                Assert.True(pass.Compute());
                return pass;
            };
            Assert.Equal(0, run(30).Flips);
            Assert.Equal(1, run(180).Flips);      // without the guard the flip is made
            // the crease switch alone also keeps it (the two triangles meet at 90 degrees)
            var m2 = new DMesh3();
            int a2 = m2.AppendVertex(new Vector3d(0, 0, 0)), b2 = m2.AppendVertex(new Vector3d(1, 0, 0)),
                c2 = m2.AppendVertex(new Vector3d(0.5, 0.06, -0.06)), d2 = m2.AppendVertex(new Vector3d(0.5, -0.06, -0.06));
            m2.AppendTriangle(a2, b2, c2); m2.AppendTriangle(b2, a2, d2);
            var crease = new AlphaWrapQualityPass(m2, new DMesh3(m2), 100) { EnableMoves = false, MaxNormalTurnDegrees = 180, MaxFlipDihedralDegrees = 20 };
            Assert.True(crease.Compute());
            Assert.Equal(0, crease.Flips);
        }

        [Fact]
        public void FollowReference_MovesKeepTheirOffsetFromACurvedReference()
        {
            // a sphere as the reference, the mesh its copy pushed out by 0.01 with jittered vertices: with
            // FollowReference a moved vertex keeps its distance to the reference (to the curvature's second order),
            // without it a tangential move leaves the offset surface
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 16 }.Generate().MakeDMesh();
            var tree = new DMeshAABBTree3(sphere, true);
            Func<Vector3d, double> dist = (p) => Math.Sqrt(MeshQueries.TriDistanceSqr(sphere, tree.FindNearestTriangle(p), p));
            var rand = new Random(2);
            DMesh3 start = new DMesh3(sphere);
            foreach (int v in start.VertexIndices()) {
                Vector3d p = start.GetVertex(v);
                Vector3d t = new Vector3d(rand.NextDouble() - 0.5, rand.NextDouble() - 0.5, rand.NextDouble() - 0.5) * 0.04;
                start.SetVertex(v, (p + t).Normalized * 1.01);
            }
            Func<bool, double> worst = (follow) => {
                var pass = new AlphaWrapQualityPass(new DMesh3(start), sphere, 0.05) { EnableFlips = false, FollowReference = follow, MaxPasses = 1, TargetAngleDegrees = 60 };
                Assert.True(pass.Compute());
                Assert.True(pass.Moves > 0);
                // the largest change of a vertex's distance to the reference
                return pass.Mesh.VertexIndices().Max(v => Math.Abs(dist(pass.Mesh.GetVertex(v)) - dist(start.GetVertex(v))));
            };
            double with = worst(true), without = worst(false);
            Assert.True(with < 0.5 * without, $"offset error with {with}, without {without}");
        }

        [Fact]
        public void NormalGuard_NoMoveThatTiltsASteepFan()
        {
            // a low pyramid with its apex far off the centre of its base: moving the apex over the centroid would tilt faces by more than
            // 30 degrees
            Func<double, AlphaWrapQualityPass> run = (turn) => {
                var m = new DMesh3();
                int apex = m.AppendVertex(new Vector3d(0.2, 0.2, 0.4));
                var b = new[] { new Vector3d(0, 0, 0), new Vector3d(1.6, 0, 0), new Vector3d(1.6, 1.2, 0), new Vector3d(0, 1.2, 0) }
                    .Select(p => m.AppendVertex(p)).ToArray();
                for (int k = 0; k < 4; ++k) m.AppendTriangle(apex, b[k], b[(k + 1) % 4]);
                // (the base vertices are boundary vertices and stay; the apex is interior)
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 100) { EnableFlips = false, MaxNormalTurnDegrees = turn, TargetAngleDegrees = 60 };
                Assert.True(pass.Compute());
                return pass;
            };
            Assert.Equal(0, run(30).Moves);
            Assert.True(run(180).Moves > 0);
        }

        [Fact]
        public void Moves_NeverLowerTheWorstAngle_OnAJitteredGrid()
        {
            // a planar grid with jittered vertices and the boundary fixed: every kept move raises the smallest angle
            // of its one ring (and every flip that of its two triangles), so the worst angle of the mesh cannot drop
            var rand = new Random(5);
            int n = 12;
            var m = new DMesh3();
            var ids = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) {
                    bool inner = i > 0 && j > 0 && i < n && j < n;
                    ids[i, j] = m.AppendVertex(new Vector3d(i + (inner ? 0.45 * (rand.NextDouble() - 0.5) : 0), j + (inner ? 0.45 * (rand.NextDouble() - 0.5) : 0), 0));
                }
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    m.AppendTriangle(ids[i, j], ids[i + 1, j], ids[i + 1, j + 1]);
                    m.AppendTriangle(ids[i, j], ids[i + 1, j + 1], ids[i, j + 1]);
                }
            DMesh3 before = new DMesh3(m);
            var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 0.01) { MaxPasses = 1, EnableFlips = false };
            Assert.True(pass.Compute());
            Assert.True(pass.Moves > 0);
            Assert.True(pass.Mesh.TriangleIndices().Min(t => MinAngle(pass.Mesh, t)) >= before.TriangleIndices().Min(t => MinAngle(before, t)) - 1e-9);
        }

        [Fact]
        public void NoMoveWithoutGain()
        {
            // a planar fan whose centroid lies close to an edge of its ring: moving the vertex there lowers the
            // smallest angle (6.2 -> 2.8 degrees), so it is not moved
            var ring = new[] { new Vector2d(0.11, 1.44), new Vector2d(-0.04, 1.23), new Vector2d(-1.24, 0.35), new Vector2d(-1.18, -0.11),
                new Vector2d(-0.81, -0.46), new Vector2d(0.78, -0.11) };
            var m = new DMesh3();
            int v = m.AppendVertex(Vector3d.Zero);
            int[] r = ring.Select(p => m.AppendVertex(new Vector3d(p.x, p.y, 0))).ToArray();
            for (int k = 0; k < r.Length; ++k) Assert.True(m.AppendTriangle(v, r[k], r[(k + 1) % r.Length]) >= 0);
            var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 1) { EnableFlips = false };
            Assert.True(pass.Compute());
            Assert.Equal(0, pass.Moves);
            Assert.Equal(Vector3d.Zero, pass.Mesh.GetVertex(v));
        }

        [Fact]
        public void Regrid_TheIntersectionCheckSeesMovedTriangles()
        {
            // two parallel grids; a vertex of the lower one is moved up through the space of the upper one's
            // neighbour region: after regrid, a new triangle at the moved position is found intersecting
            DMesh3 m = new DMesh3();
            var lower = new int[6, 6];
            for (int j = 0; j < 6; ++j) for (int i = 0; i < 6; ++i) lower[i, j] = m.AppendVertex(new Vector3d(i * 0.2, j * 0.2, 0));
            for (int j = 0; j < 5; ++j) for (int i = 0; i < 5; ++i) {
                m.AppendTriangle(lower[i, j], lower[i + 1, j], lower[i + 1, j + 1]);
                m.AppendTriangle(lower[i, j], lower[i + 1, j + 1], lower[i, j + 1]);
            }
            var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 10);
            pass.Prepare();
            // move vertex (2, 2) far up; the grid still has its triangles' old (flat) boxes
            int v = lower[2, 2];
            var ring = m.VtxTrianglesItr(v).ToList();
            m.SetVertex(v, new Vector3d(0.4, 0.4, 3));
            pass.regrid(ring, ring);
            // a triangle near the moved vertex, high above the plane: it crosses the moved triangles
            var probe = new Triangle3d(new Vector3d(0.25, 0.4, 2.0), new Vector3d(0.55, 0.4, 2.0), new Vector3d(0.4, 0.6, 2.2));
            Assert.False(pass.accept(new List<Index3i> { new Index3i(1000, 1001, 1002) }, new List<Triangle3d> { probe }, new HashSet<int>()));
            Assert.Equal(1, pass.RejectedByIntersection);
        }

        [Fact]
        public void WorstFirst_OtherOrder_StillWithinAndClean_Deterministic()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            Func<bool, DMesh3> run = (worst) => MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, (p) => p.WorstFirst = worst);
            DMesh3 byId = run(false), a = run(true), b = run(true);
            Assert.NotNull(a);
            Assert.Equal("", Invariance.Difference(a, b));          // deterministic
            Assert.NotEqual("", Invariance.Difference(byId, a));    // another order, another result
            Assert.Equal("", MeshRobustRepair.NotCleanReason(a, true));
            Assert.True(HausdorffUpper(a, wrap, tol) <= tol);
            Assert.True(P01(a) > P01(simp) + 2);
        }

        // area-weighted mean angle between m's normals and the wrap's (at the wrap triangle nearest each centroid)
        static double NormalDeviation(DMesh3 m, DMesh3 wrap)
        {
            var tree = new DMeshAABBTree3(wrap, true);
            double s = 0, a = 0;
            foreach (int t in m.TriangleIndices()) {
                double ar = m.GetTriArea(t);
                s += ar * Vector3d.AngleD(m.GetTriNormal(t), wrap.GetTriNormal(tree.FindNearestTriangle(m.GetTriCentroid(t))));
                a += ar;
            }
            return s / a;
        }

        [Fact]
        public void KeepNormalDeviation_NormalsStayAsCloseToTheWrap()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 free = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false);
            DMesh3 kept = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, (p) => p.KeepNormalDeviation = true);
            DMesh3 slack = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false,
                (p) => { p.KeepNormalDeviation = true; p.NormalDeviationSlackDegrees = 0.5; });
            Assert.NotNull(free); Assert.NotNull(kept); Assert.NotNull(slack);
            double d0 = NormalDeviation(simp, wrap), dFree = NormalDeviation(free, wrap), dKept = NormalDeviation(kept, wrap), dSlack = NormalDeviation(slack, wrap);
            // (every operation keeps the mean of its own triangles; the measure here samples each triangle once, so
            // it may differ a little from the per-operation means)
            Assert.True(dKept <= d0 * 1.05, $"kept {dKept} vs simplified {d0}");
            Assert.True(dFree > dKept, $"free {dFree} vs kept {dKept}");
            Assert.True(dSlack >= dKept && dSlack <= dFree * 1.0001, $"slack {dSlack} between {dKept} and {dFree}");
            // still better angles than the simplification
            Assert.True(P01(kept) > P01(simp), $"{P01(simp)} -> {P01(kept)}");
        }

        // share of triangles with a largest angle above deg
        static double CapShare(DMesh3 m, double deg)
        {
            int n = 0;
            foreach (int t in m.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                m.GetTriVertices(t, ref a, ref b, ref c);
                double A = Vector3d.AngleD((b - a).Normalized, (c - a).Normalized), B = Vector3d.AngleD((a - b).Normalized, (c - b).Normalized);
                if (Math.Max(A, Math.Max(B, 180 - A - B)) > deg) n++;
            }
            return (double)n / m.TriangleCount;
        }

        [Trait("Category", "Slow")]
        [Fact]
        public void SplitCaps_FewerCaps_WithinTheBudget_SameSurface()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 q = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, (p) => { p.SplitCapsAboveDegrees = 150; p.EnableFlips = p.EnableMoves = false; });
            Assert.NotNull(q);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(q, true));
            Assert.True(q.TriangleCount > simp.TriangleCount && q.TriangleCount <= Math.Floor(simp.TriangleCount * 1.05), $"{simp.TriangleCount} -> {q.TriangleCount}");
            Assert.True(CapShare(q, 150) < CapShare(simp, 150), $"caps {CapShare(simp, 150)} -> {CapShare(q, 150)}");
            // no new extremes: the smallest angle does not drop, the largest does not grow
            Assert.True(q.TriangleIndices().Min(t => MinAngle(q, t)) >= simp.TriangleIndices().Min(t => MinAngle(simp, t)) - 1e-9);
            Assert.True(CapShare(q, 175) <= CapShare(simp, 175) * simp.TriangleCount / q.TriangleCount + 1e-12);
            // splits only: the surface is the same (every new vertex lies on an old edge), so it is as close to the wrap
            Assert.True(HausdorffUpper(q, wrap, tol) <= HausdorffUpper(simp, wrap, tol) + 0.01 * tol);
            Assert.Equal(MeshTopologySummary.Compute(simp).Genus, MeshTopologySummary.Compute(q).Genus);
            // no budget: no split
            Assert.Null(MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false,
                (p) => { p.SplitCapsAboveDegrees = 150; p.MaxTriangleGrowth = 0; p.EnableFlips = p.EnableMoves = false; }));
        }

        [Fact]
        public void CapFlips_FewerCapsUnderTheNormalGuard()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            Action<AlphaWrapQualityPass> d = (p) => { p.KeepNormalDeviation = true; p.NormalDeviationSlackDegrees = 0.1; };
            DMesh3 without = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, d);
            DMesh3 with = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, (p) => { d(p); p.CapAngleDegrees = 150; });
            Assert.NotNull(without); Assert.NotNull(with);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(with, true));
            Assert.True(HausdorffUpper(with, wrap, tol) <= tol);
            Assert.True(CapShare(with, 150) < CapShare(without, 150), $"caps {CapShare(without, 150)} -> {CapShare(with, 150)}");
            Assert.Equal(simp.TriangleCount, with.TriangleCount);       // flips and moves only
            // the two parts: the exemption from the normal guard on nearly flat pairs (none: CapFlipMaxDihedralDegrees 0) ...
            DMesh3 noExemption = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false,
                (p) => { d(p); p.CapAngleDegrees = 150; p.CapFlipMaxDihedralDegrees = 0; });
            Assert.True(CapShare(with, 150) < CapShare(noExemption, 150), $"exemption: {CapShare(noExemption, 150)} -> {CapShare(with, 150)}");
            // ... and the flips without a minimum-angle gain (no normal guard here)
            DMesh3 plain = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false);
            DMesh3 plainCaps = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, (p) => p.CapAngleDegrees = 150);
            Assert.NotEqual("", Invariance.Difference(plain, plainCaps));
            Assert.True(CapShare(plainCaps, 150) <= CapShare(plain, 150), $"no gain needed: {CapShare(plain, 150)} -> {CapShare(plainCaps, 150)}");
        }

        [Fact]
        public void NormalSamples_SevenPoints_AnotherResult_StillClean()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            Func<int, DMesh3> run = (n) => MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false,
                (p) => { p.KeepNormalDeviation = true; p.NormalDeviationSlackDegrees = 0.1; p.NormalSamples = n; });
            DMesh3 one = run(1), seven = run(7);
            Assert.NotNull(seven);
            Assert.NotEqual("", Invariance.Difference(one, seven));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(seven, true));
            Assert.True(HausdorffUpper(seven, wrap, tol) <= tol);
            Assert.True(P01(seven) > P01(simp));
        }

        [Fact]
        public void PinCreaseVertices_CreaseVerticesStay()
        {
            // the box wrap's rounded edges are creases between its faces at its resolution: with a pin angle of 20
            // degrees no vertex on an edge sharper than that moves; without, some do
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            Func<double, int> movedCreaseVertices = (pin) => {
                var pass = new AlphaWrapQualityPass(new DMesh3(simp), wrap, 0.95 * tol) { EnableFlips = false, PinCreaseVerticesDegrees = pin };
                Assert.True(pass.Compute());
                int n = 0;
                foreach (int v in simp.VertexIndices()) {
                    bool crease = simp.VtxEdgesItr(v).Any(e => {
                        Index2i et = simp.GetEdgeT(e);
                        return et.b >= 0 && simp.GetTriNormal(et.a).Dot(simp.GetTriNormal(et.b)) < Math.Cos(20 * MathUtil.Deg2Rad);
                    });
                    if (crease && pass.Mesh.GetVertex(v) != simp.GetVertex(v)) n++;
                }
                return n;
            };
            Assert.Equal(0, movedCreaseVertices(20));
            Assert.True(movedCreaseVertices(180) > 0);
        }

        [Fact]
        public void ProtectedEdges_NoOperationNearThem()
        {
            // a flat pair of slivers whose flip is a clear gain: made, unless a protected segment passes within the
            // distance of the two triangles
            Func<Segment3d?, AlphaWrapQualityPass> run = (seg) => {
                var m = new DMesh3();
                int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(1, 0, 0)),
                    c = m.AppendVertex(new Vector3d(0.5, 0.05, 0)), d = m.AppendVertex(new Vector3d(0.5, -0.05, 0));
                m.AppendTriangle(a, b, c); m.AppendTriangle(b, a, d);
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 1) { EnableMoves = false, ProtectedDistance = 0.1 };
                if (seg.HasValue) pass.ProtectedEdges.Add(seg.Value);
                Assert.True(pass.Compute());
                return pass;
            };
            Assert.Equal(1, run(null).Flips);
            var near = run(new Segment3d(new Vector3d(0.5, 0, 0.05), new Vector3d(0.6, 0, 0.05)));
            Assert.Equal(0, near.Flips);
            Assert.True(near.RejectedByProtection > 0);
            Assert.Equal(1, run(new Segment3d(new Vector3d(0.5, 0, 0.5), new Vector3d(0.6, 0, 0.5))).Flips);
        }

        [Fact]
        public void ProtectFlipsOnly_MovesNearProtectedEdgesStayAllowed()
        {
            // the low pyramid whose apex move gains (normal guard off): with a protected segment at the apex the move
            // is refused, unless only flips are protected; a gainful flip near it stays refused
            Func<bool, AlphaWrapQualityPass> fan = (flipsOnly) => {
                var m = new DMesh3();
                int apex = m.AppendVertex(new Vector3d(0.2, 0.2, 0.4));
                var b = new[] { new Vector3d(0, 0, 0), new Vector3d(1.6, 0, 0), new Vector3d(1.6, 1.2, 0), new Vector3d(0, 1.2, 0) }
                    .Select(p => m.AppendVertex(p)).ToArray();
                for (int k = 0; k < 4; ++k) m.AppendTriangle(apex, b[k], b[(k + 1) % 4]);
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 100) { EnableFlips = false, MaxNormalTurnDegrees = 180, TargetAngleDegrees = 60,
                    ProtectedDistance = 0.1, ProtectFlipsOnly = flipsOnly };
                pass.ProtectedEdges.Add(new Segment3d(new Vector3d(0.2, 0.2, 0.45), new Vector3d(0.3, 0.2, 0.45)));
                Assert.True(pass.Compute());
                return pass;
            };
            Assert.Equal(0, fan(false).Moves);
            Assert.True(fan(true).Moves > 0);
            var m2 = new DMesh3();
            int a2 = m2.AppendVertex(new Vector3d(0, 0, 0)), b2 = m2.AppendVertex(new Vector3d(1, 0, 0)),
                c2 = m2.AppendVertex(new Vector3d(0.5, 0.05, 0)), d2 = m2.AppendVertex(new Vector3d(0.5, -0.05, 0));
            m2.AppendTriangle(a2, b2, c2); m2.AppendTriangle(b2, a2, d2);
            var kite = new AlphaWrapQualityPass(m2, new DMesh3(m2), 1) { EnableMoves = false, ProtectedDistance = 0.1, ProtectFlipsOnly = true };
            kite.ProtectedEdges.Add(new Segment3d(new Vector3d(0.5, 0, 0.05), new Vector3d(0.6, 0, 0.05)));
            Assert.True(kite.Compute());
            Assert.Equal(0, kite.Flips);
        }

        // a planar grid whose inner vertex (3, 3) is moved next to (4, 3): needles around the short edge between them
        static DMesh3 NeedleGrid(out int moved, out int target)
        {
            int n = 6;
            var m = new DMesh3();
            var ids = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i)
                    ids[i, j] = m.AppendVertex(new Vector3d(i == 3 && j == 3 ? 3.9 : i, j, 0));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    m.AppendTriangle(ids[i, j], ids[i + 1, j], ids[i + 1, j + 1]);
                    m.AppendTriangle(ids[i, j], ids[i + 1, j + 1], ids[i, j + 1]);
                }
            moved = ids[3, 3]; target = ids[4, 3];
            return m;
        }

        [Fact]
        public void Collapses_RemoveANeedleEdge_RaiseTheWorstAngle_OnlyWithGain()
        {
            int moved, target;
            DMesh3 m = NeedleGrid(out moved, out target);
            double worst = m.TriangleIndices().Min(t => MinAngle(m, t));
            var pass = new AlphaWrapQualityPass(new DMesh3(m), new DMesh3(m), 0.01) { EnableFlips = false, EnableMoves = false, EnableCollapses = true };
            Assert.True(pass.Compute());
            Assert.True(pass.Collapses > 0);
            Assert.Equal(m.TriangleCount - 2 * pass.Collapses, pass.Mesh.TriangleCount);
            Assert.True(pass.Mesh.CheckValidity(eFailMode: FailMode.ReturnOnly));
            Assert.True(pass.Mesh.TriangleIndices().Min(t => MinAngle(pass.Mesh, t)) > worst + 5);
            // the short edge is gone: its two vertices are one
            Assert.False(pass.Mesh.IsVertex(moved) && pass.Mesh.IsVertex(target));
            Assert.True(pass.GridMatchesMesh());
            // the kept position is the best of the three candidates (midpoint, either end) for the smallest angle
            // (the first collapse alone, worst first: the needles at the short edge; stopped by the cancel callback after it)
            var first = new AlphaWrapQualityPass(new DMesh3(m), new DMesh3(m), 0.01) { EnableFlips = false, EnableMoves = false, EnableCollapses = true, WorstFirst = true };
            first.CancelF = () => first.Collapses >= 1;
            Assert.False(first.Compute());
            Assert.Equal(1, first.Collapses);
            Assert.False(first.Mesh.IsVertex(moved) && first.Mesh.IsVertex(target));
            int kept = first.Mesh.IsVertex(moved) ? moved : target;
            Func<int, int, Vector3d, double> worstAfter = (keep, remove, q) => {
                var c = new DMesh3(m);
                DMesh3.EdgeCollapseInfo info;
                Assert.Equal(MeshResult.Ok, c.CollapseEdge(keep, remove, out info));
                c.SetVertex(keep, q);
                return c.TriangleIndices().Min(t => MinAngle(c, t));
            };
            Vector3d pm = m.GetVertex(moved), pt = m.GetVertex(target);
            double best = new[] { 0.5 * (pm + pt), pm, pt }.Max(q => worstAfter(kept, kept == moved ? target : moved, q));
            Assert.Equal(best, first.Mesh.TriangleIndices().Min(t => MinAngle(first.Mesh, t)), 9);
            // a protected segment at the needles: no collapse, unless the protection holds for flips only
            Func<bool, AlphaWrapQualityPass> prot = (flipsOnly) => {
                var p = new AlphaWrapQualityPass(new DMesh3(m), new DMesh3(m), 0.01) {
                    EnableFlips = false, EnableMoves = false, EnableCollapses = true, ProtectedDistance = 0.2, ProtectFlipsOnly = flipsOnly };
                p.ProtectedEdges.Add(new Segment3d(new Vector3d(3.9, 3, 0.05), new Vector3d(4, 3, 0.05)));
                Assert.True(p.Compute());
                return p;
            };
            Assert.Equal(0, prot(false).Collapses);
            Assert.True(prot(false).RejectedByProtection > 0);
            Assert.True(prot(true).Collapses > 0);
            // no gain large enough: no collapse
            var none = new AlphaWrapQualityPass(new DMesh3(m), new DMesh3(m), 0.01) { EnableFlips = false, EnableMoves = false, EnableCollapses = true, MinGainDegrees = 90 };
            Assert.True(none.Compute());
            Assert.Equal(0, none.Collapses);
            // off by default
            var off = new AlphaWrapQualityPass(new DMesh3(m), new DMesh3(m), 0.01) { EnableFlips = false, EnableMoves = false };
            Assert.True(off.Compute());
            Assert.Equal(0, off.Collapses);
        }

        [Fact]
        public void Collapses_OnTheBoxWrap_FewerNeedles_WithinTolerance_Clean()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            var pass = new AlphaWrapQualityPass(new DMesh3(simp), wrap, 0.95 * tol) { EnableFlips = false, EnableMoves = false, EnableCollapses = true, WorstFirst = true };
            Assert.True(pass.Compute());
            DMesh3 q = pass.Mesh;
            Assert.True(pass.Collapses > 0);
            Assert.True(pass.Passes > 1, "a pass with collapses is followed by another");
            Assert.True(pass.GridMatchesMesh(), "the self-intersection grid follows the collapses");
            Assert.Equal(simp.TriangleCount - 2 * pass.Collapses, q.TriangleCount);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(q, true));
            Assert.Equal(MeshTopologySummary.Compute(simp).Genus, MeshTopologySummary.Compute(q).Genus);
            Assert.True(HausdorffUpper(q, wrap, tol) <= tol);
            Func<DMesh3, int> needles = (x) => x.TriangleIndices().Count(t => MinAngle(x, t) < 10);
            Assert.True(needles(q) < needles(simp), $"needles {needles(simp)} -> {needles(q)}");
            Assert.True(q.TriangleIndices().Min(t => MinAngle(q, t)) >= simp.TriangleIndices().Min(t => MinAngle(simp, t)) - 1e-9);
            // the visiting order matters (worst first, or by id)
            var byId = new AlphaWrapQualityPass(new DMesh3(simp), wrap, 0.95 * tol) { EnableFlips = false, EnableMoves = false, EnableCollapses = true };
            Assert.True(byId.Compute());
            Assert.NotEqual("", Invariance.Difference(byId.Mesh, q));
            // through ImproveWrapQuality: a result (collapses count as changes)
            Assert.NotNull(MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false,
                (p) => { p.EnableFlips = p.EnableMoves = false; p.EnableCollapses = true; }));
        }

        [Fact]
        public void Collapses_PinnedCreaseVerticesKeepTheirPositions_NormalGuardHolds()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            var creasePositions = new List<Vector3d>();
            foreach (int v in simp.VertexIndices())
                if (simp.VtxEdgesItr(v).Any(e => {
                    Index2i et = simp.GetEdgeT(e);
                    return et.b >= 0 && simp.GetTriNormal(et.a).Dot(simp.GetTriNormal(et.b)) < Math.Cos(20 * MathUtil.Deg2Rad);
                })) creasePositions.Add(simp.GetVertex(v));
            Func<double, double, bool, AlphaWrapQualityPass> run = (pin, turn, si) => {
                var pass = new AlphaWrapQualityPass(new DMesh3(simp), wrap, si ? 0.95 * tol : 20 * tol) {
                    EnableFlips = false, EnableMoves = false, EnableCollapses = true, PinCreaseVerticesDegrees = pin, MaxNormalTurnDegrees = turn, CheckSelfIntersections = si };
                Assert.True(pass.Compute());
                return pass;
            };
            Func<AlphaWrapQualityPass, int> lost = (p) => {
                var have = new HashSet<Vector3d>(p.Mesh.VertexIndices().Select(v => p.Mesh.GetVertex(v)));
                return creasePositions.Count(x => !have.Contains(x));
            };
            Assert.True(creasePositions.Count > 0);
            AlphaWrapQualityPass pinned = run(20, 30, true), free = run(180, 30, true);
            Assert.True(pinned.Collapses > 0);
            Assert.Equal(0, lost(pinned));
            Assert.True(lost(free) > 0);
            // the normal guard: a large tolerance would allow collapses that fold the rounded box edges
            Assert.True(run(180, 30, false).Collapses < run(180, 180, false).Collapses);
        }

        [Fact]
        public void InvariantUnderSimilarities()
        {
            Invariant(null);
        }

        [Fact]
        public void InvariantUnderSimilarities_WithCollapsesAndSplits()
        {
            Invariant((p) => { p.EnableFlips = false; p.WorstFirst = p.FollowReference = true; p.SplitCapsAboveDegrees = 160; p.PinCreaseVerticesDegrees = 20; p.EnableCollapses = true; });
        }

        [Fact]
        public void InvariantUnderSimilarities_DefaultSettings()
        {
            Invariant(MeshRobustRepair.DefaultWrapQuality);
        }

        [Fact]
        public void Deterministic_DefaultSettings()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 a = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, MeshRobustRepair.DefaultWrapQuality);
            DMesh3 b = MeshRobustRepair.ImproveWrapQuality(new DMesh3(simp), new DMesh3(wrap), tol, true, () => false, MeshRobustRepair.DefaultWrapQuality);
            Assert.NotNull(a);
            Assert.Equal("", Invariance.Difference(a, b));
        }

        [Fact]
        public void ImproveWrapQuality_RejectsAResultBeyondMaxDistance()
        {
            // the pass run at 4 times the distance: its result is clean but not within maxDistance, so the final
            // certification rejects it (null; a tolerance above 0.95 maxDistance has no certificate by construction, so the
            // Hausdorff check runs); with maxDistance 4 times as large the same pass is accepted
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 wide = MeshRobustRepair.ImproveWrapQuality(simp, wrap, 4 * tol, true, () => false);
            Assert.NotNull(wide);
            var hd = new MeshHausdorffDistance(wide, wrap) { Symmetric = false, Tolerance = 0.01 * tol };
            Assert.True(hd.Compute() && hd.Converged);
            Assert.True(hd.LowerBound > tol, $"the wide pass must leave the tolerance for this test: {hd.LowerBound / tol}");
            bool hausdorffChecked;
            Assert.Null(MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, (p) => p.Tolerance = 0.95 * 4 * tol, out hausdorffChecked));
            Assert.True(hausdorffChecked);
        }

        [Fact]
        public void MemoizedRejections_SameResultAsEvaluatingAgain()
        {
            // a rejection by the normals, the tolerance or the protection is remembered until a vertex of its triangles
            // changes: the result is the same, bit for bit, as evaluating every operation in every pass
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            var configs = new Action<AlphaWrapQualityPass>[] {
                MeshRobustRepair.DefaultWrapQuality,
                (p) => { p.EnableFlips = false; p.WorstFirst = p.FollowReference = true; p.SplitCapsAboveDegrees = 160; p.PinCreaseVerticesDegrees = 20; },
                (p) => { p.KeepNormalDeviation = true; p.MaxPasses = 3; }
            };
            foreach (double t in new[] { 0.95 * tol, 0.3 * tol })
                foreach (var cfg in configs) {
                    var memo = new AlphaWrapQualityPass(new DMesh3(simp), wrap, t);
                    var plain = new AlphaWrapQualityPass(new DMesh3(simp), wrap, t) { MemoizeRejections = false };
                    cfg(memo); cfg(plain);
                    Assert.True(memo.Compute() && plain.Compute());
                    Assert.True(memo.SkippedRejections > 0);
                    Assert.Equal(0, plain.SkippedRejections);
                    Assert.Equal("", Invariance.Difference(plain.Mesh, memo.Mesh));
                    Assert.Equal(plain.Flips + plain.Moves + plain.Splits, memo.Flips + memo.Moves + memo.Splits);
                    // reuse: a second Compute on the memoizing instance starts with an empty memo, as the plain one
                    Assert.True(memo.Compute() && plain.Compute());
                    Assert.Equal("", Invariance.Difference(plain.Mesh, memo.Mesh));
                }
        }

        [Fact]
        public void MemoizedRejections_NotForIntersections()
        {
            // an intersection depends on triangles outside the operation: rejected while a moved vertex of the grid
            // pokes through the probe, accepted again once it is back, although none of the operation's own triangles changed
            DMesh3 m = new DMesh3();
            var g = new int[6, 6];
            for (int j = 0; j < 6; ++j) for (int i = 0; i < 6; ++i) g[i, j] = m.AppendVertex(new Vector3d(i * 0.2, j * 0.2, 0));
            for (int j = 0; j < 5; ++j) for (int i = 0; i < 5; ++i) {
                m.AppendTriangle(g[i, j], g[i + 1, j], g[i + 1, j + 1]);
                m.AppendTriangle(g[i, j], g[i + 1, j + 1], g[i, j + 1]);
            }
            var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 10);
            pass.Prepare();
            int v = g[2, 2];
            var ring = m.VtxTrianglesItr(v).ToList();
            var probe = new List<Triangle3d> { new Triangle3d(new Vector3d(0.25, 0.4, 2.0), new Vector3d(0.55, 0.4, 2.0), new Vector3d(0.4, 0.6, 2.2)) };
            var ids = new List<Index3i> { new Index3i(1000, 1001, 1002) };
            var removed = new HashSet<int> { m.FindTriangle(g[4, 4], g[5, 4], g[5, 5]) };   // (away from the moved vertex)
            m.SetVertex(v, new Vector3d(0.4, 0.4, 3));
            pass.regrid(ring, ring);
            Assert.False(pass.accept(AlphaWrapQualityPass.FlipOp, 7, ids, probe, removed));
            Assert.Equal(1, pass.RejectedByIntersection);
            m.SetVertex(v, new Vector3d(0.4, 0.4, 0));
            pass.regrid(ring, ring);
            Assert.True(pass.accept(AlphaWrapQualityPass.FlipOp, 7, ids, probe, removed));
            Assert.Equal(0, pass.SkippedRejections);
            // a rejection by the tolerance (a probe far from the reference) is remembered while its triangles stay
            var far = new List<Triangle3d> { new Triangle3d(new Vector3d(0, 0, 50), new Vector3d(1, 0, 50), new Vector3d(0, 1, 50)) };
            Assert.False(pass.accept(AlphaWrapQualityPass.FlipOp, 8, ids, far, removed));
            Assert.False(pass.accept(AlphaWrapQualityPass.FlipOp, 8, ids, far, removed));
            Assert.Equal(1, pass.SkippedRejections);
        }

        static void Invariant(Action<AlphaWrapQualityPass> cfg)
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 q0 = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false, cfg);
            Assert.NotNull(q0);
            double p0 = P01(q0);
            foreach (Similarity s in Similarity.All()) {
                DMesh3 w = new DMesh3(wrap), m = new DMesh3(simp);
                MeshTransforms.PerVertexTransform(w, s.Apply);
                MeshTransforms.PerVertexTransform(m, s.Apply);
                DMesh3 q = MeshRobustRepair.ImproveWrapQuality(m, w, s.ApplyLength(tol), true, () => false, cfg);
                Assert.True(q != null, s.Name);
                Assert.Equal("", MeshRobustRepair.NotCleanReason(q, true));
                if (s.IsExact) {
                    // the same operations: the same mesh, scaled
                    Assert.Equal(q0.TriangleCount, q.TriangleCount);
                    Assert.True(q0.VertexIndices().All(v => q.GetVertex(v) == s.Apply(q0.GetVertex(v))), s.Name);
                    Assert.True(q0.TriangleIndices().All(t => q.GetTriangle(t) == q0.GetTriangle(t)), s.Name);
                } else {
                    Assert.True(Math.Abs(P01(q) - p0) < 3, $"{s.Name}: 1 %-worst min angle {P01(q)} vs {p0}");
                }
            }
        }

        [Fact]
        public void Deterministic_AndComputeTwiceOnOneInstance()
        {
            DMesh3 wrap, simp; double tol;
            BoxWrap(DefaultBox, out wrap, out simp, out tol);
            DMesh3 a = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false);
            DMesh3 b = MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => false);
            Assert.Equal("", Invariance.Difference(a, b));
            // a second Compute on the same instance continues from its result: counters reset, still within the tolerance
            // (0.95 of the tolerance, as ImproveWrapQuality: the final check resolves to 1 % of it)
            var pass = new AlphaWrapQualityPass(new DMesh3(simp), wrap, 0.95 * tol);
            Assert.True(pass.Compute());
            int first = pass.Flips + pass.Moves;
            Assert.True(first > 0);
            Assert.True(pass.Compute());
            Assert.True(pass.Flips + pass.Moves < first, $"{pass.Flips + pass.Moves} after {first}");
            Assert.Equal("", MeshRobustRepair.NotCleanReason(new DMesh3(pass.Mesh, true), true));
            Assert.True(HausdorffUpper(pass.Mesh, wrap, tol) <= tol);
            // cancelled: null
            Assert.Null(MeshRobustRepair.ImproveWrapQuality(simp, wrap, tol, true, () => true));
        }

        [Trait("Category", "Slow")]
        [Fact]
        public void RobustRepair_QualityPass_OffByDefault_ImprovesTheWrapWhenOn()
        {
            Func<bool, MeshRobustRepair> run = (on) => {
                var r = new MeshRobustRepair(MeshRobustRepairTests.ThinPlates(6)) {
                    RepairF = (m) => new DMesh3(m), ExactResolve = false, SolidifyResolution = 32, WrapRelativeAlpha = 40, WrapRelativeOffset = 400, AlphaWrapQualityPass = on
                };
                // (a not-clean solidify, so the wrap is used: MeshRobustRepairTests.WithUnrepairedContour)
                Assert.True(MeshRobustRepairTests.WithUnrepairedContour(() => r.Apply()));
                Assert.True(r.UsedAlphaWrap && r.AlphaWrapSimplified);
                return r;
            };
            // (off by default since Alpha Wrap 2.0: the simplification's quality guard leaves it little to do)
            Assert.False(new MeshRobustRepair(new DMesh3()).AlphaWrapQualityPass);
            var off = run(false);
            Assert.False(off.AlphaWrapQualityImproved);
            Assert.False(off.PhaseMilliseconds.ContainsKey("wrap.quality"));
            var on = run(true);
            Assert.True(on.AlphaWrapQualityImproved);
            Assert.True(on.PhaseMilliseconds.ContainsKey("wrap.quality"));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(on.Mesh, true));
            Assert.Equal("", on.ResultReason);
            Assert.True(P01(on.Mesh) > P01(off.Mesh), $"{P01(off.Mesh)} -> {P01(on.Mesh)}");
            Assert.True(HausdorffUpper(on.Mesh, on.AlphaWrap.Result, on.AlphaWrap.UsedOffset) <= 0.5 * on.AlphaWrap.UsedOffset);
            // the simplification is the same with and without the pass; the default settings split caps (at most 5 % more triangles)
            Assert.Equal(off.AlphaWrapTriangles, on.AlphaWrapTriangles);
            Assert.True(on.Mesh.TriangleCount >= off.Mesh.TriangleCount && on.Mesh.TriangleCount <= Math.Floor(off.Mesh.TriangleCount * 1.05),
                $"{off.Mesh.TriangleCount} -> {on.Mesh.TriangleCount}");
            // the angle diagnostics match an independent computation (law of cosines), with and without the pass
            foreach (var r in new[] { off, on }) {
                double mn = double.MaxValue, mx = 0; int above = 0, aboveLo = 0;
                foreach (int t in r.Mesh.TriangleIndices()) {
                    Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                    r.Mesh.GetTriVertices(t, ref a, ref b, ref c);
                    double la = b.Distance(c), lb = a.Distance(c), lc = a.Distance(b);
                    Func<double, double, double, double> ang = (x, y, z) => Math.Acos(MathUtil.Clamp((y * y + z * z - x * x) / (2 * y * z), -1, 1)) * MathUtil.Rad2Deg;
                    double A = ang(la, lb, lc), B = ang(lb, la, lc), C = ang(lc, la, lb);
                    mn = Math.Min(mn, Math.Min(A, Math.Min(B, C)));
                    double m3 = Math.Max(A, Math.Max(B, C));
                    mx = Math.Max(mx, m3);
                    if (m3 > 170 + 1e-6) above++;
                    if (m3 > 170 - 1e-6) aboveLo++;
                }
                int n = r.Mesh.TriangleCount;
                Assert.True(Math.Abs(r.AlphaWrapMinAngleDegrees - mn) < 1e-6, $"{r.AlphaWrapMinAngleDegrees} vs {mn}");
                Assert.True(Math.Abs(r.AlphaWrapMaxAngleDegrees - mx) < 1e-6, $"{r.AlphaWrapMaxAngleDegrees} vs {mx}");
                Assert.InRange(r.AlphaWrapShareAbove170 * n, above - 1e-9, aboveLo + 1e-9);
            }
            Assert.True(on.AlphaWrapMinAngleDegrees >= off.AlphaWrapMinAngleDegrees);
            // the same values, bit for bit, under the exact similarities (2^k scales)
            foreach (Similarity sim in Similarity.All().Where(x => x.IsExact)) {
                DMesh3 t = new DMesh3(on.Mesh);
                MeshTransforms.PerVertexTransform(t, sim.Apply);
                double a0, a1, a2;
                MeshRobustRepair.angle_stats(t, out a0, out a1, out a2);
                Assert.True(a0 == on.AlphaWrapMinAngleDegrees && a1 == on.AlphaWrapMaxAngleDegrees && a2 == on.AlphaWrapShareAbove170, sim.Name);
            }
            // no wrap: no diagnostics
            var plain = new MeshRobustRepair(new Sphere3Generator_NormalizedCube() { EdgeVertices = 8 }.Generate().MakeDMesh());
            Assert.True(plain.Apply());
            Assert.False(plain.UsedAlphaWrap);
            Assert.True(double.IsNaN(plain.AlphaWrapMinAngleDegrees) && double.IsNaN(plain.AlphaWrapMaxAngleDegrees) && double.IsNaN(plain.AlphaWrapShareAbove170));
            // the default settings: as the pass with DefaultWrapQuality, on the simplified wrap (and, as in Apply, no new triangle touches the input)
            DMesh3 direct = MeshRobustRepair.ImproveWrapQuality(off.Mesh, off.AlphaWrap.Result, 0.5 * off.AlphaWrap.UsedOffset, true, () => false,
                (p) => { MeshRobustRepair.DefaultWrapQuality(p); p.KeepClearOf = new DMeshAABBTree3(MeshRobustRepairTests.ThinPlates(6), true); });
            Assert.Equal("", Invariance.Difference(direct, on.Mesh));
        }

        [Fact]
        public void UnitNormalAndAngle_ExtremeScales_AvoidOverflowAndUnderflow()
        {
            MethodInfo unitNormalMi = typeof(AlphaWrapQualityPass).GetMethod("unit_normal", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo angleMi = typeof(AlphaWrapQualityPass).GetMethod("angle", BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo minAngleMi = typeof(AlphaWrapQualityPass).GetMethod("min_angle", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(Vector3d), typeof(Vector3d), typeof(Vector3d) }, null);
            MethodInfo maxAngleMi = typeof(AlphaWrapQualityPass).GetMethod("max_angle", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(unitNormalMi);
            Assert.NotNull(angleMi);
            Assert.NotNull(minAngleMi);
            Assert.NotNull(maxAngleMi);

            double[] scales = { 1.0, ExactPoint3.ScaleB(1.0, 600), ExactPoint3.ScaleB(1.0, -600) };
            var refArgs = new object[] { Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0, 1, 0), Vector3d.Zero };
            Assert.True((bool)unitNormalMi.Invoke(null, refArgs));
            Vector3d refNormal = (Vector3d)refArgs[3];
            double refAngle = (double)angleMi.Invoke(null, new object[] { new Vector3d(1, 0, 0), new Vector3d(1, 1, 0) });

            foreach (double s in scales) {
                var args = new object[] { Vector3d.Zero, new Vector3d(s, 0, 0), new Vector3d(0, s, 0), Vector3d.Zero };
                Assert.True((bool)unitNormalMi.Invoke(null, args), $"scale {s}: unit_normal failed");
                Assert.Equal(refNormal, (Vector3d)args[3]);

                double ang = (double)angleMi.Invoke(null, new object[] { new Vector3d(s, 0, 0), new Vector3d(s, s, 0) });
                Assert.Equal(refAngle, ang);
            }

            double mixed = (double)angleMi.Invoke(null, new object[] {
                new Vector3d(ExactPoint3.ScaleB(1.0, 600), 0, 0),
                new Vector3d(0, ExactPoint3.ScaleB(1.0, -600), 0)
            });
            Assert.True(Math.Abs(mixed - 90.0) <= 1e-12, $"mixed-scale angle {mixed}");

            // opposite-sign coordinates near double.MaxValue whose raw edge differences overflow
            Vector3d h0 = new Vector3d(-1e308, -1e308, 0), h1 = new Vector3d(1e308, -1e308, 0), h2 = new Vector3d(0, 1e308, 0);
            Assert.InRange((double)minAngleMi.Invoke(null, new object[] { h0, h1, h2 }), 53.0, 53.3);
            Assert.InRange((double)maxAngleMi.Invoke(null, new object[] { h0, h1, h2 }), 63.3, 63.6);
        }

        // the default path of SegmentTriangleWithin (r and the shifted extents within 2^-40 .. 2^100) is the distance formula of before the range
        // hardening, bit for bit. The exact SegmentIntersectsTriangle check sits only in the rescaled path, after the scaled squared distance
        // fell below 4 * 2^-1022, and the rescaled path runs only outside that range (also for r below 2^-40 at ordinary extents, where the two
        // differ in a few of 4000 random cases of r = 0: both are decided by rounding there, the PR's rescaled path being the one that is
        // invariant under the frame). Includes touching and crossing configurations (integer grids)
        [Theory]
        [InlineData(0)]
        [InlineData(20)]
        [InlineData(-30)]
        [InlineData(60)]
        public void SegmentTriangleWithin_DefaultPath_IsTheDistanceFormula(int exp)
        {
            MethodInfo mi = typeof(AlphaWrapQualityPass).GetMethod("SegmentTriangleWithin", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(mi);
            var rnd = new Random(31 + exp);
            Vector3d P() => new Vector3d(rnd.Next(-4, 5), rnd.Next(-4, 5), rnd.Next(-4, 5)) * ExactPoint3.ScaleB(1.0, exp);
            int within = 0, apart = 0;
            for (int k = 0; k < 3000; ++k) {
                var sg = new Segment3d(P(), P());
                var t = new Triangle3d(P(), P(), P());
                double r = rnd.Next(1, 40) * 0.05 * ExactPoint3.ScaleB(1.0, exp);
                bool got = (bool)mi.Invoke(null, new object[] { sg, t, r });
                bool before = r >= 0 && new DistSegment3Triangle3(sg, t).GetSquared() <= r * r;
                Assert.Equal(before, got);
                if (got) ++within; else ++apart;
            }
            Assert.True(within > 300 && apart > 300, $"{within} within, {apart} apart");
        }

        // a segment parallel to a unit triangle at distance 2^-560: the squared distance 2^-1120 is below 4 * 2^-1022, so the rescaled path
        // decides by the linear distance (the exact intersection test is false, the segment does not touch the triangle)
        [Theory]
        [InlineData(-550, true)]    // r above the distance: within
        [InlineData(-570, false)]   // r below the distance: apart
        public void SegmentTriangleWithin_NearButDisjoint_DecidedByTheLinearDistance(int rExp, bool expected)
        {
            MethodInfo mi = typeof(AlphaWrapQualityPass).GetMethod("SegmentTriangleWithin", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(mi);
            double z = ExactPoint3.ScaleB(1.0, -560);
            var t = new Triangle3d(new Vector3d(0, 0, 0), new Vector3d(1, 0, 0), new Vector3d(0, 1, 0));
            var sg = new Segment3d(new Vector3d(0.25, 0.25, z), new Vector3d(0.5, 0.25, z));
            Assert.Equal(expected, (bool)mi.Invoke(null, new object[] { sg, t, ExactPoint3.ScaleB(1.0, rExp) }));
        }

        [Fact]
        public void ProtectedEdges_ExtremeScales_DoesNotFalseLockOrFalseUnlock()
        {
            MethodInfo buildProtectedMi = typeof(AlphaWrapQualityPass).GetMethod("build_protected", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo isProtectedMi = typeof(AlphaWrapQualityPass).GetMethod("is_protected", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(buildProtectedMi);
            Assert.NotNull(isProtectedMi);

            // Triangle occupies [-s, 0] x [-s, 0] x {0} shifted by o; a segment starting at o + (k*r, k*r, k*r)
            // with k = 0.8 lies strictly inside the triangle's r-expanded AABB (forcing the cell query to test it),
            // yet its Euclidean distance to the nearest corner o is sqrt(3) * 0.8 * r ~ 1.386 * r > r.
            Func<double, double, double, bool> checkDiag = (scale, k, originShift) => {
                Vector3d o = new Vector3d(originShift, 0, 0);
                var m = new DMesh3();
                m.AppendTriangle(
                    m.AppendVertex(o),
                    m.AppendVertex(o + new Vector3d(-scale, 0, 0)),
                    m.AppendVertex(o + new Vector3d(0, -scale, 0)));
                double r = 0.25 * scale;
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), r) { ProtectedDistance = r };
                double d = k * r;
                pass.ProtectedEdges.Add(new Segment3d(o + new Vector3d(d + 0.25 * scale, d, d), Vector3d.AxisX, 0.25 * scale));
                buildProtectedMi.Invoke(pass, null);
                return (bool)isProtectedMi.Invoke(pass, new object[] { 0 });
            };

            // Extreme scales: 2^600 (r^2 = +Inf on base), 2^-60 (Segment3d.Normalize epsilon dead zone), 2^-538 (r^2 = 0 on base)
            foreach (int exp in new[] { 600, -60, -538 }) {
                double s = ExactPoint3.ScaleB(1.0, exp);
                Assert.True(checkDiag(s, 0.3, 0.0), $"exp {exp}: segment at 0.52*r must protect triangle");
                Assert.False(checkDiag(s, 0.8, 0.0), $"exp {exp}: segment at 1.39*r inside expanded AABB must not falsely lock triangle");
            }

            // Small-scale edge proximity at 2^-60 (segment parallel to y, 0.05*s past V1 = (s,0,0), r = 0.25*s)
            {
                double s = ExactPoint3.ScaleB(1.0, -60);
                var m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(Vector3d.Zero), m.AppendVertex(new Vector3d(s, 0, 0)), m.AppendVertex(new Vector3d(0, s, 0)));
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 0.25 * s) { ProtectedDistance = 0.25 * s };
                pass.ProtectedEdges.Add(new Segment3d(new Vector3d(1.05 * s, 0, 0), Vector3d.AxisY, 0.5 * s));
                buildProtectedMi.Invoke(pass, null);
                Assert.True((bool)isProtectedMi.Invoke(pass, new object[] { 0 }), "2^-60 near edge must not false-unlock");
            }

            // Large coordinate offset near double.MaxValue (where raw Segment3d(p0,p1) Center = 0.5*(p0+p1) overflows)
            {
                Vector3d o = new Vector3d(1e308, 0, 0);
                var m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(o), m.AppendVertex(o + new Vector3d(0, 1, 0)), m.AppendVertex(o + new Vector3d(0, 0, 1)));
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), 0.5) { ProtectedDistance = 0.5 };
                pass.ProtectedEdges.Add(new Segment3d(o + new Vector3d(0, 0.25, 0.25), Vector3d.AxisY, 0.25));
                buildProtectedMi.Invoke(pass, null);
                Assert.True((bool)isProtectedMi.Invoke(pass, new object[] { 0 }), "1e308 offset on-triangle segment must protect");
            }

            // Mixed exponents: unit triangle with segment at z = 2^-550 and r = 2^-560 (d^2 underflows to 0, linear distance 2^-550 > r)
            {
                var m = new DMesh3();
                m.AppendTriangle(m.AppendVertex(Vector3d.Zero), m.AppendVertex(new Vector3d(1, 0, 0)), m.AppendVertex(new Vector3d(0, 1, 0)));
                double r = ExactPoint3.ScaleB(1.0, -560);
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), r) { ProtectedDistance = r };
                pass.ProtectedEdges.Add(new Segment3d(new Vector3d(0.25, 0.25, ExactPoint3.ScaleB(1.0, -550)), Vector3d.AxisX, 0.25));
                buildProtectedMi.Invoke(pass, null);
                Assert.False((bool)isProtectedMi.Invoke(pass, new object[] { 0 }), "mixed-exponent d2 underflow must not false-lock");
            }

            // Piercing segment with tiny r (2^-560 < 1e-16): exact intersection must protect despite LineClosest/TriangleClosest rounding mismatch
            {
                var m = new DMesh3();
                m.AppendTriangle(
                    m.AppendVertex(Vector3d.Zero),
                    m.AppendVertex(new Vector3d(1, 0.3, 0.1)),
                    m.AppendVertex(new Vector3d(0.2, 1, 0.4)));
                double r = ExactPoint3.ScaleB(1.0, -560);
                var pass = new AlphaWrapQualityPass(m, new DMesh3(m), r) { ProtectedDistance = r };
                pass.ProtectedEdges.Add(new Segment3d(new Vector3d(0.1, 0.2, -0.3), new Vector3d(0.4, 0.5, 0.7)));
                buildProtectedMi.Invoke(pass, null);
                Assert.True((bool)isProtectedMi.Invoke(pass, new object[] { 0 }), "piercing segment with tiny r must protect");
            }

            // Large UTM-like coordinate offset
            Assert.True(checkDiag(1.0, 0.3, 1e7));
            Assert.False(checkDiag(1.0, 0.8, 1e7));
        }
    }
}
