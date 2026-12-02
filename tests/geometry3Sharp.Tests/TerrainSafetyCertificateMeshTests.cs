using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2068: the certificate of Guaranteed mode ran its graph on the refined terrain, slivers on steep terrain (3.0M triangles and 143 s at
    /// slope 100, 37 s in the first pass). It now runs on a well-shaped subdivision M of the same terrain triangles (build_certificate_mesh): the
    /// same surface, so the same distance is bounded; the lines, the refinement and the safe side are unchanged. The proof note is on #2068.
    /// </summary>
    public class TerrainSafetyCertificateMeshTests
    {
        static DMesh3 Ramp(int n, double k)
        {
            var m = new DMesh3();
            var id = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) id[i, j] = m.AppendVertex(new Vector3d(i, j, k * i));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        // a ramp of n x n m at slope k (20 by default), the crest from a quarter to three quarters across it (or a corner with corner = true),
        // SafetyDistance n / 8
        static TerrainSafetyLines Safety(Similarity s, double k, bool corner = false, double excessTolerance = 0.2, int n = 20)
        {
            double q = n / 20.0;
            var crest = corner
                ? new List<Vector3d> { new Vector3d(5 * q, 12 * q, 5 * q * k), new Vector3d(15 * q, 5 * q, 15 * q * k), new Vector3d(5 * q, 3 * q, 5 * q * k) }
                : new List<Vector3d> { new Vector3d(5 * q, 5 * q, 5 * q * k), new Vector3d(15 * q, 12.5 * q, 15 * q * k) };
            return new TerrainSafetyLines(Invariance.Transformed(Ramp(n, k), s), new[] { crest.Select(s.Apply).ToList() }, s.ApplyLength(2.5 * q)) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, Tolerance = s.ApplyLength(0.01), ExcessTolerance = s.ApplyLength(excessTolerance)
            };
        }

        static double SmallestAngle(DMesh3 m)
        {
            double min = 180;
            foreach (int t in m.TriangleIndices()) {
                Vector3d p = Vector3d.Zero, q = Vector3d.Zero, r = Vector3d.Zero;
                m.GetTriVertices(t, ref p, ref q, ref r);
                min = Math.Min(min, Math.Min(Vector3d.AngleD((q - p).Normalized, (r - p).Normalized),
                    Math.Min(Vector3d.AngleD((p - q).Normalized, (r - q).Normalized), Vector3d.AngleD((p - r).Normalized, (q - r).Normalized))));
            }
            return min;
        }

        static void AssertCertifiedOnTheSafeSide(TerrainSafetyLines x, string what)
        {
            Assert.True(x.Certified, what + ": not certified, MaxExcess " + x.MaxExcess);
            Assert.True(x.MaxExcess <= x.ExcessTolerance, what + ": MaxExcess " + x.MaxExcess);
            Assert.All(x.Excess.SelectMany(e => e), e => Assert.True(e <= x.ExcessTolerance));
            Assert.True(x.MinLineDistance >= x.SafetyDistance, what);
            Assert.Equal(0, x.UncertifiedSegments);
            Assert.NotSame(x.RefinedTerrain, x.CertificateMesh);
        }

        // MaxExcess <= ExcessTolerance follows from the certificate (Certified: every segment's bound within it), here on steep ramps and a steep
        // crest corner; the certificate mesh has far fewer triangles than the refined terrain
        [Theory]
        [InlineData(10.0, false, 20)]
        [InlineData(30.0, false, 20)]
        [InlineData(100.0, false, 4)]
        [InlineData(30.0, true, 8)]
        public void SteepRamps_AreCertified_WithinExcessTolerance(double k, bool corner, int n)
        {
            var x = Safety(Similarity.Identity, k, corner, 0.2, n);
            Assert.True(x.Compute(), x.Error);
            AssertCertifiedOnTheSafeSide(x, $"slope {k} corner {corner}");
            Assert.True(x.CertificateMesh.TriangleCount < x.RefinedTerrain.TriangleCount);
            // well-shaped: no angle of M below the smallest angle of the terrain's own triangles (the tips of the grid triangles, 0.57 degrees at
            // slope 100); the refined terrain goes far below it (kills the lattice without its margin from the edges)
            Assert.True(SmallestAngle(x.CertificateMesh) >= SmallestAngle(x.Terrain) - 1e-9, $"{SmallestAngle(x.CertificateMesh)} < {SmallestAngle(x.Terrain)}");
        }

        // the terrain triangles that M covers: every triangle within the certificate's cutoff, also one whose nearest point is beyond SafetyDistance.
        // A flat strip whose second column starts at SafetyDistance + Tolerance / 2 from a point source: the line (at SafetyDistance + Tolerance)
        // runs in that column, which must be in M (kills a radius of SafetyDistance: those line points would have no bound)
        [Fact]
        public void TrianglesBeyondSafetyDistance_WithinTheCutoff_AreCovered()
        {
            var m = new DMesh3();
            double[] xs = { 0, 5.005, 10 }, ys = { -10, 10 };
            var id = new int[3, 2];
            for (int i = 0; i < 3; ++i) for (int j = 0; j < 2; ++j) id[i, j] = m.AppendVertex(new Vector3d(xs[i], ys[j], 0));
            for (int i = 0; i < 2; ++i) { m.AppendTriangle(id[i, 0], id[i + 1, 0], id[i + 1, 1]); m.AppendTriangle(id[i, 0], id[i + 1, 1], id[i, 1]); }
            var x = new TerrainSafetyLines(m, new int[0], 5) { Mode = TerrainSafetyLines.Modes.Guaranteed };
            x.SourcePoints.Add(new Vector3d(0, 0, 0));
            Assert.True(x.Compute(), x.Error);
            Assert.True(x.Lines.SelectMany(l => l).Any(p => p.x > 5.005), "no line point in the second column");
            AssertCertifiedOnTheSafeSide(x, "strip");
        }

        // a line point that the certificate mesh does not cover gets no bound (+infinity, uncertified), not the straight distance from the nearest
        // triangle's nodes, which is no path on the surface: the strip above with the mesh cut to SafetyDistance (a test seam; the real radius
        // covers every line point) leaves the second column out, and no second run on the refined terrain (kills the check that a line point lies on
        // its triangle)
        [Fact]
        public void UncoveredLinePoints_GetNoBound()
        {
            var m = new DMesh3();
            double[] xs = { 0, 5.005, 10 }, ys = { -10, 10 };
            var id = new int[3, 2];
            for (int i = 0; i < 3; ++i) for (int j = 0; j < 2; ++j) id[i, j] = m.AppendVertex(new Vector3d(xs[i], ys[j], 0));
            for (int i = 0; i < 2; ++i) { m.AppendTriangle(id[i, 0], id[i + 1, 0], id[i + 1, 1]); m.AppendTriangle(id[i, 0], id[i + 1, 1], id[i, 1]); }
            var x = new TerrainSafetyLines(m, new int[0], 5) { Mode = TerrainSafetyLines.Modes.Guaranteed, CertificateMeshRadiusForTests = 5, SkipRefinedTerrainFallbackForTests = true };
            x.SourcePoints.Add(new Vector3d(0, 0, 0));
            Assert.True(x.Compute(), x.Error);
            Assert.False(x.Certified);
            Assert.True(double.IsPositiveInfinity(x.MaxExcess));
            for (int i = 0; i < x.Lines.Count; ++i)
                for (int k = 0; k < x.Lines[i].Count; ++k)
                    if (x.Lines[i][k].x > 5.005 + 1e-9) Assert.True(double.IsPositiveInfinity(x.Excess[i][k]));
        }

        // the two rounding cases of the proof note: a line point on an edge of the terrain (an edge of both meshes) and a line point inside a
        // triangle of M (on an edge of the refined terrain only); both kinds occur and every point has a finite bound within ExcessTolerance
        [Fact]
        public void LinePoints_OnATerrainEdge_AndInsideACertificateTriangle_AreBounded()
        {
            var x = Safety(Similarity.Identity, 10);
            Assert.True(x.Compute(), x.Error);
            AssertCertifiedOnTheSafeSide(x, "slope 10");
            DMesh3 T0 = x.Terrain, M = x.CertificateMesh;
            var tree = new DMeshAABBTree3(M, true);
            int onTerrainEdge = 0, insideM = 0;
            foreach (var line in x.Lines)
                foreach (Vector3d p in line) {
                    bool t0 = T0.EdgeIndices().Any(e => { Index2i ev = T0.GetEdgeV(e); return TerrainSafetyLines.OnEdgeUpToRounding(T0.GetVertex(ev.a), T0.GetVertex(ev.b), p); });
                    int tid = tree.FindNearestTriangle(p);
                    Index3i te = M.GetTriEdges(tid);
                    bool onM = Enumerable.Range(0, 3).Any(j => { Index2i ev = M.GetEdgeV(te[j]); return TerrainSafetyLines.OnEdgeUpToRounding(M.GetVertex(ev.a), M.GetVertex(ev.b), p); });
                    if (t0) onTerrainEdge++;
                    else if (!onM) insideM++;
                }
            Assert.True(onTerrainEdge > 0, "no line point on a terrain edge");
            Assert.True(insideM > 0, "no line point inside a certificate triangle");
        }

        // the lines and MinLineDistance do not depend on the certificate mesh: the same bits as with the certificate on the refined terrain
        [Fact]
        public void Lines_AreTheBitsOfTheRefinedTerrainPath()
        {
            var m = Safety(Similarity.Identity, 10);
            Assert.True(m.Compute());
            var r = Safety(Similarity.Identity, 10);
            r.CertifyOnRefinedTerrainForTests = true;
            Assert.True(r.Compute());
            Assert.Same(r.RefinedTerrain, r.CertificateMesh);
            Assert.Equal(BitConverter.DoubleToInt64Bits(r.MinLineDistance), BitConverter.DoubleToInt64Bits(m.MinLineDistance));
            Assert.Equal(r.Lines.Count, m.Lines.Count);
            for (int i = 0; i < r.Lines.Count; ++i) Assert.Equal(r.Lines[i], m.Lines[i]);
            Assert.Equal("", Invariance.Difference(r.RefinedTerrain, m.RefinedTerrain));
        }

        // every frame of the plane (All2D: the frames that keep a terrain a height field, z up; the tilted frames of All() do not): certified on
        // the safe side; at the 2^k scales the certificate mesh, the lines and every excess are the bits of
        // the unit frame, scaled
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void EveryFrame_Certified_PowerOfTwoScalesBitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            var x = Safety(s, 3);
            Assert.True(x.Compute(), x.Error);
            AssertCertifiedOnTheSafeSide(x, name);
            if (s == Similarity.Pow2Small || s == Similarity.Pow2Large) {
                var one = Safety(Similarity.Identity, 3);
                Assert.True(one.Compute());
                Assert.Equal(one.CertificateMesh.TriangleCount, x.CertificateMesh.TriangleCount);
                foreach (int v in one.CertificateMesh.VertexIndices())
                    Assert.Equal(s.Apply(one.CertificateMesh.GetVertex(v)), x.CertificateMesh.GetVertex(v));
                Assert.Equal(one.Lines.Count, x.Lines.Count);
                for (int i = 0; i < one.Lines.Count; ++i) Assert.Equal(one.Lines[i].Select(s.Apply), x.Lines[i]);
                Assert.Equal(one.UsedSteinerPoints, x.UsedSteinerPoints);
                Assert.Equal(s.ApplyLength(one.MaxExcess), x.MaxExcess);
                for (int i = 0; i < one.Excess.Count; ++i) Assert.Equal(one.Excess[i].Select(s.ApplyLength), x.Excess[i]);
            }
        }

        // determinism and reuse: Compute twice on one instance and on a fresh one give the same certificate mesh and certificate, bit for bit
        // (M is built serially; the CDT is deterministic)
        [Fact]
        public void RepeatedRuns_AndReuse_GiveTheSameBits()
        {
            var a = Safety(Similarity.Identity, 10);
            Assert.True(a.Compute());
            DMesh3 m1 = a.CertificateMesh;
            var ex = a.Excess.Select(e => e.ToList()).ToList();
            Assert.True(a.Compute());
            var b = Safety(Similarity.Identity, 10);
            Assert.True(b.Compute());
            foreach (var x in new[] { a, b }) {
                Assert.Equal("", Invariance.Difference(m1, x.CertificateMesh));
                Assert.Equal(ex.Count, x.Excess.Count);
                for (int i = 0; i < ex.Count; ++i) Assert.Equal(ex[i].Select(BitConverter.DoubleToInt64Bits), x.Excess[i].Select(BitConverter.DoubleToInt64Bits));
            }
        }

        // a degenerate terrain triangle within reach is left out of the certificate mesh (fewer paths, still a bound), not a reason to give up M
        [Fact]
        public void DegenerateTerrainTriangle_IsLeftOut()
        {
            DMesh3 t = Ramp(20, 3);
            int a = t.AppendVertex(new Vector3d(9, 8.5, 27)), b = t.AppendVertex(new Vector3d(10, 8.5, 30)), c = t.AppendVertex(new Vector3d(11, 8.5, 33));
            int dt = t.AppendTriangle(a, b, c);      // (collinear, inside the reach; not connected to the ramp)
            Assert.True(dt >= 0);
            var crest = new List<Vector3d> { new Vector3d(5, 5, 15), new Vector3d(15, 12.5, 45) };
            var x = new TerrainSafetyLines(t, new[] { crest }, 2.5) { Mode = TerrainSafetyLines.Modes.Guaranteed };
            Assert.True(x.Compute(), x.Error);
            AssertCertifiedOnTheSafeSide(x, "with a degenerate triangle");
        }

        // a terrain of a few large triangles: meshing them whole at the refinement length would give far more triangles than the refined terrain
        // (split near the source only), so the certificate runs on the refined terrain (two triangles of 1 km, SafetyDistance 5: 1723 refined,
        // about 4e6 for M)
        [Fact]
        public void LargeTerrainTriangles_TheCertificateRunsOnTheRefinedTerrain()
        {
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(1000, 0, 0)), c = m.AppendVertex(new Vector3d(1000, 1000, 0)), d = m.AppendVertex(new Vector3d(0, 1000, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            var x = new TerrainSafetyLines(m, new int[0], 5) { Mode = TerrainSafetyLines.Modes.Guaranteed };
            x.SourcePoints.Add(new Vector3d(500, 300, 0));
            Assert.True(x.Compute(), x.Error);
            Assert.Same(x.RefinedTerrain, x.CertificateMesh);
            Assert.True(x.Certified);
            Assert.True(x.MinLineDistance >= x.SafetyDistance);
        }

        // thin terrain triangles (strips 0.05 x 6 m, 0.5 degrees): the closest point of a line point in its triangle is computed with an error of
        // about eps size / sin^2, above 64 ulps of the coordinates at small coordinates; the tolerance of the location follows it, so genuine line
        // points are bounded (kills a tolerance of the coordinates alone, MaxExcess +infinity; ExcessTolerance 0.5: the zigzag of the graph in the
        // strips is not the subject).
        // On the certificate mesh (the default path; its triangles inside a strip narrower than h are thin too) and on the refined terrain (as in
        // the fallback: its triangles keep the thin terrain triangles' angles), at small coordinates and at a UTM offset (450 km E, 5700 km N)
        [Theory]
        [InlineData(false, 0.0, 0.0)]
        [InlineData(true, 0.0, 0.0)]
        [InlineData(false, 4.5e5, 5.7e6)]
        [InlineData(true, 4.5e5, 5.7e6)]
        public void ThinTerrainTriangles_LinePointsAreLocated(bool onRefined, double east, double north)
        {
            var m = new DMesh3();
            var id = new int[201, 2];
            for (int i = 0; i <= 200; ++i) for (int j = 0; j < 2; ++j) id[i, j] = m.AppendVertex(new Vector3d(east + 0.05 * i, north + (j == 0 ? -3 : 3), 0));
            for (int i = 0; i < 200; ++i) { m.AppendTriangle(id[i, 0], id[i + 1, 0], id[i + 1, 1]); m.AppendTriangle(id[i, 0], id[i + 1, 1], id[i, 1]); }
            var x = new TerrainSafetyLines(m, new int[0], 2) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 0.5, CertifyOnRefinedTerrainForTests = onRefined, SkipRefinedTerrainFallbackForTests = true
            };
            x.SourcePoints.Add(new Vector3d(east + 5, north, 0));
            Assert.True(x.Compute(), x.Error);
            Assert.Equal(onRefined, ReferenceEquals(x.CertificateMesh, x.RefinedTerrain));
            Assert.True(x.Certified, "MaxExcess " + x.MaxExcess);
            Assert.True(x.MaxExcess <= x.ExcessTolerance);
            Assert.Equal(0, x.UncertifiedSegments);
        }

        // the certificate mesh can certify less than the refined terrain at a tight ExcessTolerance (larger triangles near the sources: a coarser
        // graph at the same points per edge). Where it ends uncertified and the budget did not stop it, the certificate runs again on the refined
        // terrain, and that result is reported: certified in these three cases (M alone is not: SkipRefinedTerrainFallbackForTests). A ramp of
        // slope 0.1 (20 x 20 m, SafetyDistance 2) at ExcessTolerance 0.03 (R certifies at 12 points per edge) and at 0.05 with MaxSteinerPoints 6;
        // a flat 40 x 40 m grid, a diagonal crest, SafetyDistance 5, ExcessTolerance 0.05. Kills the removal of the second run
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void UncertifiedOnTheCertificateMesh_TheRefinedTerrainCertifies(int c)
        {
            Func<bool, TerrainSafetyLines> make = (skip) => {
                TerrainSafetyLines x;
                if (c < 2) {
                    var crest = new List<Vector3d> { new Vector3d(4, 10, 0.4), new Vector3d(16, 10, 1.6) };
                    x = new TerrainSafetyLines(Ramp(20, 0.1), new[] { crest }, 2) { Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = c == 0 ? 0.03 : 0.05 };
                    if (c == 1) x.MaxSteinerPoints = 6;
                } else {
                    var crest = new List<Vector3d> { new Vector3d(10, 10, 0), new Vector3d(30, 25, 0) };
                    x = new TerrainSafetyLines(Ramp(40, 0), new[] { crest }, 5) { Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 0.05 };
                }
                x.SkipRefinedTerrainFallbackForTests = skip;
                return x;
            };
            var mOnly = make(true);
            Assert.True(mOnly.Compute(), mOnly.Error);
            Assert.NotSame(mOnly.RefinedTerrain, mOnly.CertificateMesh);
            Assert.False(mOnly.Certified);
            Assert.False(mOnly.CertifyBudgetExhausted);

            var x1 = make(false);
            Assert.True(x1.Compute(), x1.Error);
            Assert.Same(x1.RefinedTerrain, x1.CertificateMesh);
            Assert.True(x1.Certified, "MaxExcess " + x1.MaxExcess);
            Assert.True(x1.MaxExcess <= x1.ExcessTolerance);
            Assert.All(x1.Excess.SelectMany(e => e), e => Assert.True(e <= x1.ExcessTolerance));
            Assert.Equal(0, x1.UncertifiedSegments);
            Assert.True(x1.MinLineDistance >= x1.SafetyDistance);
            // (the relaxations of both meshes count)
            Assert.True(x1.CertifyRelaxations > mOnly.CertifyRelaxations);
            // deterministic, and the same on reuse (on the two hill cases: the flat grid is the most expensive)
            if (c == 2) return;
            var ex = x1.Excess.Select(e => e.Select(BitConverter.DoubleToInt64Bits).ToList()).ToList();
            Assert.True(x1.Compute());
            var x2 = make(false);
            Assert.True(x2.Compute());
            foreach (var y in new[] { x1, x2 }) {
                Assert.Same(y.RefinedTerrain, y.CertificateMesh);
                Assert.Equal(ex.Count, y.Excess.Count);
                for (int i = 0; i < ex.Count; ++i) Assert.Equal(ex[i], y.Excess[i].Select(BitConverter.DoubleToInt64Bits));
            }
        }

        // the second run is under the same budget (the relaxations of both meshes count): where the refined terrain's first pass would exceed it,
        // the result of the certificate mesh stays (uncertified, its bounds kept, CertifyBudgetExhausted), not a result with nothing bounded.
        // The ramp of slope 0.1 at ExcessTolerance 0.05, MaxSteinerPoints 6: a budget that allows M's passes at 3 and 6 points but not R's first
        // pass. And at ExcessTolerance 0.03 (MaxSteinerPoints 12): a budget that allows R's first pass but not its doubling, whose result (3
        // points, about 210 segments uncertified) is worse than M's at 12 points (3 uncertified): M's result stays
        [Fact]
        public void SecondRun_OverTheBudget_KeepsTheCertificateMeshResult()
        {
            Func<bool, int, double, TerrainSafetyLines> make = (skip, maxS, budget) => {
                var crest = new List<Vector3d> { new Vector3d(4, 10, 0.4), new Vector3d(16, 10, 1.6) };
                return new TerrainSafetyLines(Ramp(20, 0.1), new[] { crest }, 2) {
                    Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 0.05, MaxSteinerPoints = maxS, MaxCertifyRelaxations = budget,
                    SkipRefinedTerrainFallbackForTests = skip
                };
            };
            var m3 = make(true, 3, double.PositiveInfinity);
            Assert.True(m3.Compute());
            var m6 = make(true, 6, double.PositiveInfinity);
            Assert.True(m6.Compute());
            Assert.False(m6.Certified);
            var r = make(false, 6, double.PositiveInfinity);
            Assert.True(r.Compute());
            Assert.Same(r.RefinedTerrain, r.CertificateMesh);
            double budget = m6.CertifyRelaxations + r.relaxation_bound(3) - 1;      // (R's first pass is not allowed)
            Assert.True(m3.CertifyRelaxations + m6.relaxation_bound(6) <= budget);    // (M's passes are)

            var x = make(false, 6, budget);
            Assert.True(x.Compute(), x.Error);
            Assert.True(x.CertifyBudgetExhausted);
            Assert.False(x.Certified);
            Assert.NotSame(x.RefinedTerrain, x.CertificateMesh);
            Assert.Equal(m6.UsedSteinerPoints, x.UsedSteinerPoints);
            Assert.Equal(m6.CertifyRelaxations, x.CertifyRelaxations);
            Assert.Equal(m6.ReachableTriangles, x.ReachableTriangles);
            Assert.Equal(BitConverter.DoubleToInt64Bits(m6.MaxExcess), BitConverter.DoubleToInt64Bits(x.MaxExcess));
            Assert.False(double.IsInfinity(x.MaxExcess) || double.IsNaN(x.MaxExcess));
            Assert.Equal(m6.UncertifiedSegments, x.UncertifiedSegments);
            Assert.True(x.MinLineDistance >= x.SafetyDistance);

            Func<bool, double, TerrainSafetyLines> tight = (skip, b) => {
                var crest = new List<Vector3d> { new Vector3d(4, 10, 0.4), new Vector3d(16, 10, 1.6) };
                return new TerrainSafetyLines(Ramp(20, 0.1), new[] { crest }, 2) {
                    Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 0.03, MaxCertifyRelaxations = b, SkipRefinedTerrainFallbackForTests = skip
                };
            };
            var m12 = tight(true, double.PositiveInfinity);
            Assert.True(m12.Compute());
            Assert.False(m12.Certified);
            Assert.Equal(12, m12.UsedSteinerPoints);
            var r12 = tight(false, double.PositiveInfinity);
            Assert.True(r12.Compute());
            Assert.Same(r12.RefinedTerrain, r12.CertificateMesh);
            var y = tight(false, m12.CertifyRelaxations + r12.relaxation_bound(3) + 1);
            Assert.True(y.Compute(), y.Error);
            Assert.True(y.CertifyBudgetExhausted);
            Assert.True(y.CertifyRelaxations > m12.CertifyRelaxations);      // (R's first pass was made)
            Assert.False(y.Certified);
            Assert.NotSame(y.RefinedTerrain, y.CertificateMesh);
            Assert.Equal(12, y.UsedSteinerPoints);
            Assert.Equal(m12.UncertifiedSegments, y.UncertifiedSegments);
            Assert.Equal(BitConverter.DoubleToInt64Bits(m12.MaxExcess), BitConverter.DoubleToInt64Bits(y.MaxExcess));
            for (int i = 0; i < m12.Excess.Count; ++i) Assert.Equal(m12.Excess[i].Select(BitConverter.DoubleToInt64Bits), y.Excess[i].Select(BitConverter.DoubleToInt64Bits));
            y.RequireCertified = true;
            Assert.False(y.Compute());
            Assert.Contains("stopped its second run", y.Error);
        }

        // a fan of needles (flat, 0.4 m wide at the base, apex at (apex, apex)): each lattice row is clipped to the needle's width at its height,
        // so the build tests about as many lattice points as the mesh has vertices (21716 for 4945 here); the scan of the bounding box tested
        // 270501. A longer fan has more boundary points than the refined terrain has triangles: the size estimate counts them (ceil(len / h) per
        // edge), and the certificate runs on the refined terrain without building M
        static TerrainSafetyLines NeedleFan(double apex)
        {
            var m = new DMesh3();
            var q = new int[101];
            for (int k = 0; k <= 100; ++k) q[k] = m.AppendVertex(new Vector3d(0.4 * k, 0, 0));
            int c = m.AppendVertex(new Vector3d(apex, apex, 0));
            for (int k = 0; k < 100; ++k) m.AppendTriangle(q[k], q[k + 1], c);
            var crest = new List<Vector3d> { new Vector3d(16, 3, 0), new Vector3d(24, 3, 0) };
            return new TerrainSafetyLines(m, new[] { crest }, 2) { Mode = TerrainSafetyLines.Modes.Guaranteed };
        }

        [Fact]
        public void Needles_TheLatticeRowsAreClipped_AndTheBoundaryPointsCounted()
        {
            var x = NeedleFan(40);
            Assert.True(x.Compute(), x.Error);
            Assert.NotSame(x.RefinedTerrain, x.CertificateMesh);
            Assert.True(x.Certified, "MaxExcess " + x.MaxExcess);
            Assert.True(x.MinLineDistance >= x.SafetyDistance);
            Assert.True(x.CertificateLatticeCandidates <= 6L * x.CertificateMesh.VertexCount,
                x.CertificateLatticeCandidates + " lattice candidates for " + x.CertificateMesh.VertexCount + " vertices");

            var longer = NeedleFan(80);
            longer.MaxSteinerPoints = 3;      // (only where the certificate runs matters here: one pass)
            Assert.True(longer.Compute(), longer.Error);
            Assert.Same(longer.RefinedTerrain, longer.CertificateMesh);
            Assert.Equal(0, longer.CertificateLatticeCandidates);
            Assert.True(longer.MinLineDistance >= longer.SafetyDistance);
        }
    }
}
