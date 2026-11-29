// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Certified restricted Delaunay refinement, stage 1b (mesh_ops/ExactRestrictedVoronoi.cs, mesh_ops/RestrictedDelaunayRefinement.cs;
    /// docs/design/CERTIFIED_REMESHING.md sections 8, 14.8 and 14.9). Procedural inputs only.
    /// </summary>
    public class RestrictedDelaunayRefinementTests
    {
        // net48 has no Dictionary.GetValueOrDefault
        static TV Get<TK, TV>(Dictionary<TK, TV> d, TK k) => d.TryGetValue(k, out TV v) ? v : default;

        // ---- inputs ----

        // sin and cos without the platform libm (CI: the pinned outputs must be the same bits on Linux, Windows and arm64):
        // a Taylor polynomial after reduction to [-pi, pi], only + - * (correctly rounded everywhere; no FMA in tests)
        internal static double Sin(double x)
        {
            const double twoPi = 2 * Math.PI;
            while (x > Math.PI) x -= twoPi;
            while (x < -Math.PI) x += twoPi;
            double x2 = x * x, term = x, sum = x;
            for (int k = 1; k <= 20; ++k) { term *= -x2 / ((2 * k) * (2 * k + 1)); sum += term; }
            return sum;
        }

        internal static double Cos(double x) => Sin(x + Math.PI / 2);

        internal static DMesh3 Sphere(int n, Func<Vector3d, Vector3d> f)
        {
            var m = new Sphere3Generator_NormalizedCube() { EdgeVertices = n, Radius = 1 }.Generate().MakeDMesh();
            foreach (int v in m.VertexIndices()) m.SetVertex(v, f(m.GetVertex(v).Normalized));
            return m;
        }

        internal static DMesh3 Torus(double R, double r, int nu, int nv)
        {
            var m = new DMesh3();
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    double u = 2 * Math.PI * i / nu, v = 2 * Math.PI * j / nv;
                    m.AppendVertex(new Vector3d((R + r * Cos(v)) * Cos(u), (R + r * Cos(v)) * Sin(u), r * Sin(v)));
                }
            for (int i = 0; i < nu; ++i)
                for (int j = 0; j < nv; ++j) {
                    int a = i * nv + j, b = ((i + 1) % nu) * nv + j, c = ((i + 1) % nu) * nv + (j + 1) % nv, d = i * nv + (j + 1) % nv;
                    m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
                }
            return m;
        }

        // two spherical caps glued at their rim: the interior crease angle is psi
        internal static DMesh3 Lens(double psiDeg, int nu, int nphi)
        {
            double theta = psiDeg * Math.PI / 360;
            var m = new DMesh3();
            int top = m.AppendVertex(new Vector3d(0, 0, 1 - Cos(theta)));
            var rings = new List<int[]>();
            for (int k = 1; k <= 2 * nphi - 1; ++k) {
                double phi = theta * (k <= nphi ? k : 2 * nphi - k) / nphi;
                double z = (Cos(phi) - Cos(theta)) * (k <= nphi ? 1 : -1);
                var ring = new int[nu];
                for (int i = 0; i < nu; ++i) {
                    double u = 2 * Math.PI * (i + 0.5 * (k % 2)) / nu;
                    ring[i] = m.AppendVertex(new Vector3d(Sin(phi) * Cos(u), Sin(phi) * Sin(u), z));
                }
                rings.Add(ring);
            }
            int bottom = m.AppendVertex(new Vector3d(0, 0, -(1 - Cos(theta))));
            for (int i = 0; i < nu; ++i) m.AppendTriangle(top, rings[0][i], rings[0][(i + 1) % nu]);
            for (int k = 0; k + 1 < rings.Count; ++k) {
                int[] r0 = rings[k], r1 = rings[k + 1];
                bool odd = (k + 1) % 2 == 1;
                for (int i = 0; i < nu; ++i) {
                    int i1 = (i + 1) % nu;
                    if (!odd) { m.AppendTriangle(r0[i], r1[i], r0[i1]); m.AppendTriangle(r0[i1], r1[i], r1[i1]); }
                    else { m.AppendTriangle(r0[i], r1[(i + nu - 1) % nu], r1[i]); m.AppendTriangle(r0[i], r1[i], r0[i1]); }
                }
            }
            int[] last = rings[rings.Count - 1];
            for (int i = 0; i < nu; ++i) m.AppendTriangle(bottom, last[(i + 1) % nu], last[i]);
            return m;
        }

        internal static DMesh3 Cube(int n)
        {
            var m = new GridBox3Generator() { EdgeVertices = n, Box = new Box3d(Vector3d.Zero, Vector3d.One) }.Generate().MakeDMesh();
            MeshEditor.RemoveFinTriangles(m);
            return m;
        }

        internal static DMesh3 Rotated(DMesh3 m)
        {
            // a rotation by 23.7 degrees about (0.3, 0.7, 0.2): the unit quaternion (w, q), v' = v + 2w (q x v) + 2 q x (q x v)
            double half = 23.7 * Math.PI / 360;
            Vector3d q = new Vector3d(0.3, 0.7, 0.2).Normalized * Sin(half);
            double w = Cos(half);
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v), t = 2 * q.Cross(p);
                m.SetVertex(v, p + w * t + q.Cross(t));
            }
            return m;
        }

        internal static DMesh3 Make(string name)
        {
            switch (name) {
                case "sphere": return Rotated(Sphere(12, p => p));
                case "ellipsoid": return Rotated(Sphere(12, p => new Vector3d(p.x, 0.6 * p.y, 0.4 * p.z)));
                case "bumpy": return Rotated(Sphere(16, p => p * (1 + 0.12 * Sin(6 * p.x) * Sin(6 * p.y) * Sin(6 * p.z + 0.3))));
                case "torus": return Rotated(Torus(1, 0.3, 48, 16));
                case "lens90": return Rotated(Lens(90, 64, 10));
                case "lens270": return Rotated(Lens(270, 64, 10));
                case "lens15": return Rotated(Lens(15, 64, 10));
                case "cube": return Rotated(Cube(6));
                default: throw new ArgumentException(name);
            }
        }

        static RestrictedDelaunayRefinement Run(DMesh3 input, double rmaxOverDiag, bool check = false)
        {
            var rdr = new RestrictedDelaunayRefinement { RMax = rmaxOverDiag * input.CachedBounds.Diagonal.Length, CheckEachInsertion = check };
            rdr.Compute(input);
            return rdr;
        }

        internal static int Genus(DMesh3 m) => (2 - (m.VertexCount - m.EdgeCount + m.TriangleCount)) / 2;
        static int Components(DMesh3 m) { var c = new MeshConnectedComponents(m); c.FindConnectedT(); return c.Count; }

        internal static double MinAngleDeg(DMesh3 m)
        {
            double best = 180;
            foreach (int t in m.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                m.GetTriVertices(t, ref a, ref b, ref c);
                double A = Vector3d.AngleD((b - a).Normalized, (c - a).Normalized), B = Vector3d.AngleD((a - b).Normalized, (c - b).Normalized);
                best = Math.Min(best, Math.Min(A, Math.Min(B, 180 - A - B)));
            }
            return best;
        }

        /// <summary> the success-path checks of section 8: closed, manifold, clean, homeomorphic, the band both ways, the angles </summary>
        static void AssertCertifiedResult(DMesh3 input, RestrictedDelaunayRefinement rdr)
        {
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, rdr.Status);
            DMesh3 D = rdr.Output;
            Assert.True(D.TriangleCount > 0);
            Assert.True(D.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(D) ?? "");
            Assert.Equal(Components(input), Components(D));
            Assert.Equal(Genus(input), Genus(D));
            Assert.True(D.VertexIndices().All(v => D.GetVertex(v).IsFinite));
            var hd = new MeshHausdorffDistance(input, D) { Tolerance = 0.01 * rdr.RMax };
            hd.Compute();
            Assert.True(hd.UpperBound <= rdr.RMax, $"Hausdorff {hd.UpperBound} > r_max {rdr.RMax}");
            Assert.Equal(0, rdr.ExemptFacets);
            Assert.True(MinAngleDeg(D) >= 30 - 1e-9, $"min angle {MinAngleDeg(D)}");
            Assert.True(rdr.Diagram.Side2Calls > 0 && rdr.Diagram.Side3Calls > 0);
            Assert.Equal(rdr.RestrictedFacets, D.TriangleCount);
            Assert.Equal(rdr.Diagram.SiteCount - 8, rdr.Inserted);
            AssertCountsMatch(rdr);
        }

        // ---- the success paths ----

        [Theory]
        [InlineData("sphere")]
        [InlineData("ellipsoid")]
        [InlineData("bumpy")]
        [InlineData("torus")]
        public void SmoothSet_IsCertified_AndTheResultChecksHold(string name)
        {
            DMesh3 input = Make(name);
            AssertCertifiedResult(input, Run(input, 1.0 / 20));
        }

        [Theory]
        [InlineData("lens90")]
        [InlineData("lens270")]
        [InlineData("cube")]
        public void CreasesAtLeast60Degrees_AreCertified_AndTheResultChecksHold(string name)
        {
            DMesh3 input = Make(name);
            AssertCertifiedResult(input, Run(input, 1.0 / 12));
        }

        [Fact]
        public void SharpLens_IsNotCertified()
        {
            // a 15 degree crease: the points pile up at it until h_min refuses them (no feature protection in stage 1)
            DMesh3 input = Make("lens15");
            var rdr = Run(input, 1.0 / 12);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Uncertified, rdr.Status);
            // every clause is violated somewhere at the end
            Assert.True(rdr.BadEdges > 0 && rdr.BadArcs > 0 && rdr.BadCells > 0, $"E' {rdr.BadEdges}, F' {rdr.BadArcs}, C' {rdr.BadCells}");
            Assert.True(rdr.Refused > 0);
        }

        // ---- the incremental cells (14.9 Lemma U) ----

        [Theory]
        [InlineData("sphere")]
        [InlineData("torus")]
        [InlineData("cube")]
        public void IncrementalCells_EqualAFullRecompute(string name)
        {
            // after every insertion: the cells kept by the cut update equal the cells computed from scratch (same pieces, same
            // symbolic points and labels, same (E') counts)
            DMesh3 input = Make(name);
            var rdr = Run(input, name == "cube" ? 1.0 / 6 : 1.0 / 8, check: true);
            Assert.True(rdr.CheckedInsertions > 20, rdr.CheckedInsertions.ToString());
            Assert.Equal(0, rdr.CheckMismatches);
        }

        [Theory]
        [InlineData("sphere")]
        [InlineData("cube")]
        public void Pieces_PartitionTheSurface(string name)
        {
            // every triangle is covered once by the pieces of its cells (no piece lost or doubled by the skip radius or the cut),
            // and every kind-3 point appears in the cells of all three of its sites (14.9 Lemma F)
            DMesh3 input = Make(name);
            var rdr = Run(input, 1.0 / 10);
            var rvd = rdr.Diagram;
            var area = new Dictionary<int, double>();
            var keys = new Dictionary<(int, int, int, int), int>();
            for (int i = 0; i < rvd.SiteCount; ++i)
                foreach (var pc in rvd.Cell(i)) {
                    double a = 0;
                    for (int k = 1; k + 1 < pc.V.Length; ++k) a += 0.5 * (pc.V[k].P - pc.V[0].P).Cross(pc.V[k + 1].P - pc.V[0].P).Length;
                    area[pc.T] = Get(area, pc.T) + a;   // (in the frame of the scaled surface, rvd.Surface)
                    foreach (var q in pc.V)
                        if (q.Kind == 3) {
                            int[] s = new[] { i, q.A, q.B }.OrderBy(x => x).ToArray();
                            var key = (pc.T, s[0], s[1], s[2]);
                            keys[key] = Get(keys, key) + 1;
                        }
                }
            for (int i = 0; i < rvd.SiteCount; ++i) Assert.All(rvd.Cell(i), pc => Assert.True(pc.V.Length >= 3));
            DMesh3 S = rvd.Surface;
            foreach (int t in S.TriangleIndices())
                Assert.True(Math.Abs(Get(area, t) - S.GetTriArea(t)) <= 1e-9 * S.GetTriArea(t) + 1e-15, $"triangle {t}: {Get(area, t)} of {S.GetTriArea(t)}");
            Assert.NotEmpty(keys);
            Assert.All(keys.Values, n => Assert.Equal(3, n));
        }

        // ---- the TBP counterexamples, one clause each (Lemma 1 and 14.9 Lemma K) ----

        static ExactRestrictedVoronoi Diagram(DMesh3 S, params Vector3d[] sites)
        {
            var box = S.CachedBounds; box.Expand(box.Diagonal.Length);
            foreach (var p in sites) box.Contain(p);
            var dt = new Delaunay3(box) { SymbolicPerturbation = true, RefinementSupport = true };
            foreach (var p in sites) Assert.Equal(Delaunay3.InsertResult.Inserted, dt.Insert(p, -1, 0, out _));
            var rvd = new ExactRestrictedVoronoi(S, dt, 100);
            rvd.ComputeAll();
            return rvd;
        }

        [Fact]
        public void EdgeClause_AVoronoiEdgeCrossingAThinSlabTwice_IsCounted()
        {
            // the Voronoi edge of three sites in the plane z = 0 is the z axis; it crosses the slab's top and bottom faces
            var slab = new GridBox3Generator() { EdgeVertices = 4, Box = new Box3d(Vector3d.Zero, new Vector3d(2, 2, 0.05)) }.Generate().MakeDMesh();
            MeshEditor.RemoveFinTriangles(slab);
            var rvd = Diagram(slab, new Vector3d(1, 0.1, 0), new Vector3d(-1, 0.2, 0), new Vector3d(0.1, 1, 0), new Vector3d(0, -1.1, 0.01));
            int worst = 0;
            for (int a = 8; a < rvd.SiteCount; ++a)
                for (int b = a + 1; b < rvd.SiteCount; ++b)
                    for (int c = b + 1; c < rvd.SiteCount; ++c) worst = Math.Max(worst, rvd.FacetPointCount(a, b, c));
            Assert.Equal(2, worst);
        }

        [Fact]
        public void ArcClause_AFacetMeetingTheSurfaceInACircle_IsRefused()
        {
            // two sites at the poles of a sphere: each cell is a hemisphere (a disk), their facet meets the sphere in the equator
            DMesh3 S = Rotated(Sphere(8, p => p));
            var rvd = Diagram(S, new Vector3d(0, 0, 0.5), new Vector3d(0, 0, -0.5));
            var s8 = rvd.Summary(8); var s9 = rvd.Summary(9);
            Assert.True(s8.Disk && s9.Disk);
            Assert.False(rvd.IsArc(8, 9));
            Assert.Equal(1, s8.BadArcs);
            Assert.Equal(1, s9.BadArcs);
        }

        [Fact]
        public void ArcClause_OneArc_IsAccepted()
        {
            // the same sphere with a third site: the facets of the three cells meet the sphere in arcs
            DMesh3 S = Rotated(Sphere(8, p => p));
            var rvd = Diagram(S, new Vector3d(0, 0, 0.5), new Vector3d(0.45, 0, -0.25), new Vector3d(-0.4, 0.2, -0.25));
            for (int i = 8; i < 11; ++i) {
                var s = rvd.Summary(i);
                Assert.True(s.Disk, $"site {i}: chi {s.Chi}, components {s.Components}");
                Assert.Equal(0, s.BadArcs);
                for (int j = 8; j < 11; ++j) if (j != i) Assert.True(rvd.IsArc(i, j));
            }
        }

        [Fact]
        public void CellClause_ACellHoldingTwoComponents_IsRefused()
        {
            // two spheres, one site between them: its cell holds both (two components, chi 4); the far site's cell is empty
            DMesh3 S = Sphere(8, p => p + new Vector3d(-2, 0, 0));
            new MeshEditor(S).AppendMesh(Sphere(8, p => p + new Vector3d(2, 0, 0)));
            var rvd = Diagram(S, Vector3d.Zero, new Vector3d(0, 6, 0));
            var s = rvd.Summary(8);
            Assert.Equal(2, s.Components);
            Assert.Equal(4, s.Chi);
            Assert.False(s.Disk);
            Assert.Empty(rvd.Cell(9));
        }

        [Fact]
        public void CellClause_ADiskAndAnAnnulus_IsRefused()
        {
            // a sphere and a torus in the plane z = 0; two sites above and below the sphere's centre: the upper cell holds the
            // upper hemisphere (a disk, chi 1) and the upper half of the torus (an annulus, chi 0): chi 1, but two components
            DMesh3 S = Sphere(8, p => p + new Vector3d(-3, 0, 0));
            DMesh3 T = Torus(1, 0.3, 36, 12);
            MeshTransforms.Translate(T, new Vector3d(3, 0, 0));
            new MeshEditor(S).AppendMesh(T);
            var rvd = Diagram(S, new Vector3d(-3, 0.01, 0.5), new Vector3d(-3, -0.01, -0.5));
            foreach (int i in new[] { 8, 9 }) {
                var s = rvd.Summary(i);
                Assert.Equal(1, s.Chi);
                Assert.Equal(2, s.Components);
                Assert.False(s.Disk);
            }
        }

        [Fact]
        public void FacetRules_LeaveNoEdgeClauseViolation()
        {
            // the facet rules alone ((E'), R2 of the balls, R3) already remove every Voronoi edge that meets S twice
            // (on a sphere: its initial sample already has restricted facets; a torus's first cells can be bands without any)
            DMesh3 input = Make("sphere");
            var rdr = new RestrictedDelaunayRefinement { RMax = input.CachedBounds.Diagonal.Length / 12, FacetRulesOnly = true };
            rdr.Compute(input);
            Assert.True(rdr.RestrictedFacets > 0);
            Assert.Equal(0, rdr.BadEdges);
            Assert.Equal(0, rdr.FarBalls);
            Assert.Equal(0, rdr.ExemptFacets);
        }

        [Fact]
        public void RadiusEdgeRule_GivesTheAngleBound_WhenTheSizeRuleDoesNot()
        {
            // a thin ellipsoid at a coarse r_max: the farthest-point rules leave a facet below 30 degrees that R3 fixes (without it,
            // rho huge, 29.0 degrees; mostly R2's farthest points already give the angles, so R3 rarely acts)
            DMesh3 input = Rotated(Sphere(12, p => new Vector3d(p.x, 0.3 * p.y, 0.15 * p.z)));
            double rmax = input.CachedBounds.Diagonal.Length / 4;
            var good = new RestrictedDelaunayRefinement { RMax = rmax };
            good.Compute(input);
            var loose = new RestrictedDelaunayRefinement { RMax = rmax, Rho = 1e6 };
            loose.Compute(input);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, good.Status);
            Assert.Equal(0, good.ExemptFacets);
            Assert.True(MinAngleDeg(good.Output) >= 30 - 1e-9, MinAngleDeg(good.Output).ToString());
            Assert.True(MinAngleDeg(loose.Output) < 30, MinAngleDeg(loose.Output).ToString());
        }

        [Fact]
        public void CellClause_AnAnnulus_IsRefused()
        {
            // a torus with three sites on its centre circle: each cell is a tube sector (one component, chi 0)
            DMesh3 S = Torus(1, 0.3, 36, 12);
            var rvd = Diagram(S, Enumerable.Range(0, 3).Select(k => new Vector3d(Cos(2 * Math.PI * k / 3 + 0.1), Sin(2 * Math.PI * k / 3 + 0.1), 0)).ToArray());
            for (int i = 8; i < 11; ++i) {
                var s = rvd.Summary(i);
                Assert.Equal(1, s.Components);
                Assert.Equal(0, s.Chi);
                Assert.False(s.Disk);
            }
        }

        [Fact]
        public void CornerClause_ACornerCellMeetingTheSurface_IsCounted()
        {
            // no sample yet: the box corners' cells cover the surface (R0); one sample at the centre takes it all
            DMesh3 S = Rotated(Sphere(6, p => p));
            var rvd = Diagram(S);
            Assert.Equal(8, Enumerable.Range(0, 8).Count(c => rvd.Cell(c).Count > 0));
            var one = Diagram(S, new Vector3d(0.01, 0.02, 0.03));
            Assert.Equal(0, Enumerable.Range(0, 8).Count(c => one.Cell(c).Count > 0));
            Assert.True(one.Summary(8).Chi == 2 && one.Summary(8).Components == 1);
        }

        [Fact]
        public void FarClause_PointsBeyondRMax_AreFlagged()
        {
            DMesh3 S = Rotated(Sphere(6, p => p));
            var box = S.CachedBounds; box.Expand(box.Diagonal.Length);
            var dt = new Delaunay3(box) { SymbolicPerturbation = true, RefinementSupport = true };
            dt.Insert(new Vector3d(0, 0, 0.9), -1, 0, out _);
            dt.Insert(new Vector3d(0, 0, -0.9), -1, 0, out _);
            foreach (double rmax in new[] { 0.5, 3.0 }) {
                var rvd = new ExactRestrictedVoronoi(S, dt, rmax);
                rvd.ComputeAll();
                Assert.Equal(rmax < 1, rvd.Summary(8).AnyFar);
            }
        }

        // ---- the parts of the diagram on their own ----

        [Fact]
        public void SkipRadius_SkipsOnlyWhatTheBoundProves()
        {
            Vector3d t0 = new Vector3d(1, 0, 0), t1 = new Vector3d(0, 1, 0), t2 = new Vector3d(0, 0, 0.5), pi = Vector3d.Zero;
            // R = 1 (the farthest vertex); the bisector cuts nothing only beyond |pj - pi| = 2 R, with the margin 2^-40
            Assert.True(ExactRestrictedVoronoi.SkipRadius(t0, t1, t2, pi, new Vector3d(2.001, 0, 0)));
            Assert.True(ExactRestrictedVoronoi.SkipRadius(t0, t1, t2, pi, new Vector3d(0, 0, -3)));
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0, t1, t2, pi, new Vector3d(2, 0, 0)));             // exactly 2 R: may touch
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0, t1, t2, pi, new Vector3d(2 * (1 + 1e-13), 0, 0)));  // inside the margin
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0, t1, t2, pi, new Vector3d(1.5, 0, 0)));
            // the bound needs the normal range: an underflowing radius or an overflowing distance never skips
            double tiny = 1e-160;
            Assert.False(ExactRestrictedVoronoi.SkipRadius(tiny * t0, tiny * t1, tiny * t2, pi, new Vector3d(1, 0, 0)));
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0, t1, t2, pi, new Vector3d(1e300, 0, 0)));
            // review finding: a NaN squared distance of the second or third vertex was ignored by the maximum (a too small R)
            var nan = new Vector3d(double.NaN, 0, 0);
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0, nan, t2, pi, new Vector3d(2.5, 0, 0)));
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0, t1, nan, pi, new Vector3d(2.5, 0, 0)));
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0, new Vector3d(1e300, 0, 0), t2, pi, new Vector3d(2.5, 0, 0)));
            // the 2^k scales give the same answers
            foreach (double k in new[] { 1.0 / 1024, 1024.0 })
                Assert.True(ExactRestrictedVoronoi.SkipRadius(k * t0, k * t1, k * t2, pi, new Vector3d(2.001 * k, 0, 0)));
        }

        [Fact]
        public void TripleKey_RoundTrips_AndRejectsTooManySites()
        {
            int big = (1 << 21) - 1;
            long key = ExactRestrictedVoronoi.TripleKey(5, 1000, big);
            ExactRestrictedVoronoi.TripleOf(key, out int a, out int b, out int c);
            Assert.Equal((5, 1000, big), (a, b, c));
            Assert.Throws<InvalidOperationException>(() => ExactRestrictedVoronoi.TripleKey(1, 2, 1 << 21));
        }

        [Fact]
        public void Constructor_NeedsBothTriangulationModes()
        {
            DMesh3 S = Rotated(Sphere(4, p => p));
            Assert.Throws<ArgumentException>(() => new ExactRestrictedVoronoi(S, new Delaunay3(S.CachedBounds) { SymbolicPerturbation = true }, 1));
            Assert.Throws<ArgumentException>(() => new ExactRestrictedVoronoi(S, new Delaunay3(S.CachedBounds) { RefinementSupport = true }, 1));
        }

        [Fact]
        public void FarFlag_IsStrictlyAboveRMax()
        {
            // an octahedron with its vertices at distance exactly 1 from the one site: not above r_max = 1, above 0.999
            var m = new DMesh3();
            var V = new[] { new Vector3d(1, 0, 0), new Vector3d(-1, 0, 0), new Vector3d(0, 1, 0), new Vector3d(0, -1, 0), new Vector3d(0, 0, 1), new Vector3d(0, 0, -1) };
            foreach (var v in V) m.AppendVertex(v);
            int[,] T = { { 0, 2, 4 }, { 2, 1, 4 }, { 1, 3, 4 }, { 3, 0, 4 }, { 2, 0, 5 }, { 1, 2, 5 }, { 3, 1, 5 }, { 0, 3, 5 } };
            for (int k = 0; k < 8; ++k) m.AppendTriangle(T[k, 0], T[k, 1], T[k, 2]);
            var box = m.CachedBounds; box.Expand(4);
            var dt = new Delaunay3(box) { SymbolicPerturbation = true, RefinementSupport = true };
            dt.Insert(Vector3d.Zero, -1, 0, out _);
            foreach (double rmax in new[] { 1.0, 0.999 }) {
                var rvd = new ExactRestrictedVoronoi(m, dt, rmax);
                rvd.ComputeAll();
                Assert.Equal(8, rvd.Cell(8).Count);
                Assert.Equal(rmax < 1, rvd.Summary(8).AnyFar);
            }
        }

        [Fact]
        public void ComputeAll_Twice_AndDifferences()
        {
            DMesh3 S = Rotated(Sphere(8, p => p));
            var sites = new[] { new Vector3d(0, 0, 0.5), new Vector3d(0.45, 0, -0.25), new Vector3d(-0.4, 0.2, -0.25), new Vector3d(0, -0.6, 0.1) };
            var a = Diagram(S, sites);
            var b = Diagram(S, sites);
            Assert.Equal(0, ExactRestrictedVoronoi.Differences(a, b));
            a.ComputeAll();      // again on the same instance: nothing doubled, the (E') counts recounted
            Assert.Equal(0, ExactRestrictedVoronoi.Differences(a, b));
            Assert.Equal(0, ExactRestrictedVoronoi.Differences(b, a));
            // one site fewer: different cells; another r_max: only the R2 flags differ
            Assert.True(ExactRestrictedVoronoi.Differences(a, Diagram(S, sites.Take(3).ToArray())) > 0);
            Assert.True(ExactRestrictedVoronoi.Differences(Diagram(S, sites.Take(3).ToArray()), a) > 0);
            var far = new ExactRestrictedVoronoi(S, a.Triangulation, 0.3);
            far.ComputeAll();
            Assert.True(ExactRestrictedVoronoi.Differences(a, far) > 0);
            // dirty sites: every site with a cell once, then nothing until a change
            var dirty = new List<int>();
            b.TakeDirtySites(dirty);
            Assert.Equal(Enumerable.Range(8, 4).ToList(), dirty.OrderBy(x => x).ToList());
            dirty.Clear(); b.TakeDirtySites(dirty);
            Assert.Empty(dirty);
        }

        [Fact]
        public void Update_MarksExactlyTheChangedCells()
        {
            DMesh3 S = Rotated(Sphere(8, p => p));
            var rvd = Diagram(S, new Vector3d(0, 0, 0.5), new Vector3d(0.45, 0, -0.25), new Vector3d(-0.4, 0.2, -0.25), new Vector3d(0, -0.6, 0.1));
            rvd.TakeDirtySites(new List<int>());
            var dt = rvd.Triangulation;
            var added = new List<int>();
            Assert.Equal(Delaunay3.InsertResult.Inserted, dt.Insert(new Vector3d(0.6, 0.6, 0.3), -1, 0, out int p, new List<int>(), added));
            var before = Diagram(S, new Vector3d(0, 0, 0.5), new Vector3d(0.45, 0, -0.25), new Vector3d(-0.4, 0.2, -0.25), new Vector3d(0, -0.6, 0.1));
            rvd.Update(p, added);
            var full = new ExactRestrictedVoronoi(S, dt, 100);
            full.ComputeAll();
            Assert.Equal(0, ExactRestrictedVoronoi.Differences(rvd, full));
            var dirty = new List<int>();
            rvd.TakeDirtySites(dirty);
            Assert.Equal(dirty.OrderBy(x => x), rvd.LastChanged.OrderBy(x => x));
            Assert.Contains(p, dirty);
            // a site is listed iff its cell changed
            for (int i = 8; i < p; ++i) {
                bool same = ExactRestrictedVoronoi.Differences(Single(before, i), Single(full, i)) == 0;
                Assert.Equal(!same, dirty.Contains(i));
            }
        }

        // a diagram copy of one site's cell only, for comparing cells site by site
        static ExactRestrictedVoronoi Single(ExactRestrictedVoronoi d, int i) => d.OnlySite(i);

        [Fact]
        public void ArcClause_TwoArcs_AreRefused()
        {
            // the equator of a sphere between two polar sites, broken by two sites on it: the facet of the polar sites meets
            // the sphere in two arcs (two components)
            DMesh3 S = Rotated(Sphere(10, p => p));
            var rvd = Diagram(S, new Vector3d(0, 0, 0.5), new Vector3d(0, 0, -0.5), new Vector3d(0.9, 0, 0), new Vector3d(-0.9, 0.05, 0));
            Assert.False(rvd.IsArc(8, 9));
            Assert.False(rvd.IsArc(9, 8));
            Assert.True(rvd.IsArc(8, 10));
            Assert.True(rvd.IsArc(10, 8));
        }

        [Fact]
        public void CellRules_AreNeeded_OnATorus()
        {
            // the torus's first cells are bands without restricted facets: only the cell rules ((C'), (F')) start the refinement
            DMesh3 input = Make("torus");
            double rmax = input.CachedBounds.Diagonal.Length / 8;
            var facetOnly = new RestrictedDelaunayRefinement { RMax = rmax, FacetRulesOnly = true };
            facetOnly.Compute(input);
            Assert.NotEqual(RestrictedDelaunayRefinement.ResultStatus.Certified, facetOnly.Status);
            AssertCertifiedResult(input, Run(input, 1.0 / 8));
        }

        // ---- invariance, reuse, determinism ----

        internal static (Vector3d[] v, Index3i[] t) Bits(DMesh3 m) =>
            (m.VertexIndices().Select(m.GetVertex).ToArray(), m.TriangleIndices().Select(m.GetTriangle).ToArray());

        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Invariance_OverSimilarities(string name)
        {
            Similarity sim = Similarity.ByName(name);
            DMesh3 input = Make("torus");
            var baseRun = Run(input, 1.0 / 10);
            DMesh3 moved = new DMesh3(input);
            foreach (int v in moved.VertexIndices()) moved.SetVertex(v, sim.Apply(moved.GetVertex(v)));
            var rdr = new RestrictedDelaunayRefinement { RMax = sim.ApplyLength(baseRun.RMax) };
            rdr.Compute(moved);
            Assert.Equal(baseRun.Status, rdr.Status);
            Assert.Equal(Genus(baseRun.Output), Genus(rdr.Output));
            if (sim.IsExact) {
                // the 2^k scales: every decision is an exact homogeneous sign, every construction scales exactly
                var (bv, bt) = Bits(baseRun.Output);
                var (mv, mt) = Bits(rdr.Output);
                Assert.Equal(bt, mt);
                Assert.Equal(bv.Select(sim.Apply).ToArray(), mv);
            } else {
                Assert.InRange(rdr.Output.VertexCount, 0.8 * baseRun.Output.VertexCount, 1.25 * baseRun.Output.VertexCount);
            }
        }

        [Fact]
        public void Reuse_ComputeTwice_SameBits()
        {
            DMesh3 input = Make("sphere");
            var rdr = new RestrictedDelaunayRefinement { RMax = input.CachedBounds.Diagonal.Length / 10 };
            rdr.Compute(input);
            var first = Bits(rdr.Output);
            int inserted = rdr.Inserted;
            rdr.Compute(input);
            var second = Bits(rdr.Output);
            Assert.Equal(first.v, second.v);
            Assert.Equal(first.t, second.t);
            Assert.Equal(inserted, rdr.Inserted);
        }

        [Fact]
        public void RepeatedRuns_BitIdentical()
        {
            DMesh3 input = Make("bumpy");
            var a = Bits(Run(input, 1.0 / 12).Output);
            for (int k = 0; k < 2; ++k) {
                var b = Bits(Run(input, 1.0 / 12).Output);
                Assert.Equal(a.v, b.v);
                Assert.Equal(a.t, b.t);
            }
        }

        // ---- the exact output, pinned (every decision is exact and every float operation is specified: the same bits on
        //      every runtime; a change of the insertion order changes them) ----

        static string Fingerprint(RestrictedDelaunayRefinement r)
        {
            ulong h = 14695981039346656037UL;
            void mix(long x) { for (int k = 0; k < 8; ++k) { h ^= (ulong)((x >> (8 * k)) & 0xff); h *= 1099511628211UL; } }
            foreach (int v in r.Output.VertexIndices()) { var p = r.Output.GetVertex(v); mix(BitConverter.DoubleToInt64Bits(p.x)); mix(BitConverter.DoubleToInt64Bits(p.y)); mix(BitConverter.DoubleToInt64Bits(p.z)); }
            foreach (int t in r.Output.TriangleIndices()) { var tv = r.Output.GetTriangle(t); mix(tv.a); mix(tv.b); mix(tv.c); }
            return $"{r.Status} V{r.Output.VertexCount} T{r.Output.TriangleCount} I{r.Inserted} R{r.Refused} {h:x16}";
        }

        [Theory]
        [InlineData("bumpy", 12, 0.0, "Certified V93 T182 I93 R0 52282a84a4bc8600")]
        [InlineData("torus", 10, 0.0, "Certified V44 T88 I44 R0 bd419c4796dbda52")]
        [InlineData("ellipsoid", 10, 1.5, "Uncertified V24 T44 I24 R64 a1452c9294596e91")]
        public void Output_IsPinned(string name, int rmaxDivisor, double hminOverRmax, string expected)
        {
            DMesh3 input = Make(name);
            double rmax = input.CachedBounds.Diagonal.Length / rmaxDivisor;
            var rdr = new RestrictedDelaunayRefinement { RMax = rmax, HMin = hminOverRmax * rmax };
            rdr.Compute(input);
            Assert.Equal(expected, Fingerprint(rdr));
        }

        [Fact]
        public void RefusedInsertions_LeaveTheViolationsCounted()
        {
            // h_min above r_max: almost every insertion is refused, so R2 and R3 stay violated; the status follows the counts
            DMesh3 input = Make("sphere");
            double rmax = input.CachedBounds.Diagonal.Length / 20;
            var rdr = new RestrictedDelaunayRefinement { RMax = rmax, HMin = 3 * rmax };
            rdr.Compute(input);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Uncertified, rdr.Status);
            Assert.True(rdr.Refused > 0);
            Assert.True(rdr.FarCells > 0 && rdr.FarBalls > 0, $"far cells {rdr.FarCells}, far balls {rdr.FarBalls}");
            Assert.Equal(rdr.Diagram.SiteCount - 8, rdr.Inserted);
            AssertCountsMatch(rdr);
        }

        // the counts of the certificate against the diagram, recounted here; the status is Certified iff all are 0
        static void AssertCountsMatch(RestrictedDelaunayRefinement rdr)
        {
            var rvd = rdr.Diagram;
            var triples = new HashSet<(int, int, int)>();
            int farBalls = 0, badEdges = 0, badArcs = 0, badCells = 0, farCells = 0, corner = 0;
            for (int i = 0; i < rvd.SiteCount; ++i) {
                var cell = rvd.Cell(i);
                if (cell.Count == 0) continue;
                if (i < 8) { corner++; continue; }
                var s = rvd.Summary(i);
                if (!s.Disk) badCells++;
                if (s.AnyFar) farCells++;
                // each pair once: from its smaller site, and from i for a box corner (whose cell is not summarised)
                var labels = cell.SelectMany(pc => pc.V).Where(q => q.Label > i || (q.Label >= 0 && q.Label < 8)).Select(q => q.Label).Distinct();
                badArcs += labels.Count(q => !rvd.IsArc(i, q));
                foreach (var pc in cell)
                    foreach (var q in pc.V)
                        if (q.Kind == 3 && q.A > i && triples.Add((i, q.A, q.B))) {
                            if (rvd.FacetPointCount(i, q.A, q.B) > 1) badEdges++;
                            if (q.Far) farBalls++;
                        }
            }
            Assert.Equal(triples.Count, rdr.RestrictedFacets);
            Assert.Equal((badEdges, badArcs, badCells, farCells, farBalls, corner), (rdr.BadEdges, rdr.BadArcs, rdr.BadCells, rdr.FarCells, rdr.FarBalls, rdr.CornerCells));
            bool clean = badEdges + badArcs + badCells + farCells + farBalls + corner == 0;
            Assert.Equal(clean, rdr.Status == RestrictedDelaunayRefinement.ResultStatus.Certified);
        }

        [Fact]
        public void Counts_MatchTheDiagram_OnTheSharpLens()
        {
            var rdr = Run(Make("lens15"), 1.0 / 12);
            AssertCountsMatch(rdr);
            // the exempt facets (above rho, left because of h_min) are restricted facets: counted among them
            Assert.InRange(rdr.ExemptFacets, 0, rdr.RestrictedFacets);
        }

        // ---- input checks ----

        [Fact]
        public void InvalidInputs_AreRefused()
        {
            DMesh3 open = Rotated(Sphere(6, p => p));
            open.RemoveTriangle(open.TriangleIndices().First());
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, Run(open, 0.1).Status);
            DMesh3 good = Rotated(Sphere(6, p => p));
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, new RestrictedDelaunayRefinement { RMax = 0 }.Let(r => { r.Compute(good); return r.Status; }));
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, new RestrictedDelaunayRefinement { RMax = 0.1, Rho = -1 }.Let(r => { r.Compute(good); return r.Status; }));
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, new RestrictedDelaunayRefinement { RMax = 0.1, Rho = 0 }.Let(r => { r.Compute(good); return r.Status; }));
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, new RestrictedDelaunayRefinement { RMax = 0.1 }.Let(r => { r.Compute(new DMesh3()); return r.Status; }));
            // two closed tetrahedra sharing a vertex: closed, but the shared vertex is a bowtie
            var bow = new DMesh3();
            var P = new[] { Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0, 1, 0), new Vector3d(0, 0, 1), new Vector3d(-1, 0, 0), new Vector3d(0, -1, 0), new Vector3d(0, 0, -1) };
            foreach (var q in P) bow.AppendVertex(q);
            foreach (var (a, b, c) in new[] { (0, 2, 1), (0, 1, 3), (0, 3, 2), (1, 2, 3), (0, 5, 4), (0, 4, 6), (0, 6, 5), (4, 5, 6) }) bow.AppendTriangle(a, b, c);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, new RestrictedDelaunayRefinement { RMax = 0.1 }.Let(r => { r.Compute(bow); return r.Status; }));
            Assert.Throws<ArgumentException>(() => new ExactRestrictedVoronoi(good, new Delaunay3(good.CachedBounds), 1));
        }

        [Fact]
        public void SampleLimit_IsReported()
        {
            DMesh3 input = Make("sphere");
            var rdr = new RestrictedDelaunayRefinement { RMax = input.CachedBounds.Diagonal.Length / 20, MaxSamples = 40 };
            rdr.Compute(input);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.LimitReached, rdr.Status);
        }
        static RestrictedDelaunayRefinement.ResultStatus StatusOf(DMesh3 m, double rmax = 0.2)
        {
            var r = new RestrictedDelaunayRefinement { RMax = rmax };
            r.Compute(m);
            Assert.Null(r.Output);
            return r.Status;
        }

        [Fact]
        public void UncleanInputs_AreRefused_NotCertified()
        {
            // review finding: closed and manifold, but one triangle flipped / all flipped / one degenerate: each was certified
            const RestrictedDelaunayRefinement.ResultStatus invalid = RestrictedDelaunayRefinement.ResultStatus.InvalidInput;
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, Run(Rotated(Sphere(6, p => p)), 0.1).Status);
            DMesh3 one = Rotated(Sphere(6, p => p));
            int t0 = one.TriangleIndices().First();
            Index3i tv = one.GetTriangle(t0);
            one.SetTriangle(t0, new Index3i(tv.a, tv.c, tv.b));
            Assert.Equal(invalid, StatusOf(one));
            DMesh3 all = Rotated(Sphere(6, p => p));
            all.ReverseOrientation();
            Assert.Equal(invalid, StatusOf(all));
            DMesh3 flat = Rotated(Sphere(6, p => p));
            Index3i ft = flat.GetTriangle(flat.TriangleIndices().First());
            flat.SetVertex(ft.c, 0.5 * (flat.GetVertex(ft.a) + flat.GetVertex(ft.b)));
            Assert.Equal(invalid, StatusOf(flat));
            // self-intersecting: two overlapping spheres as one mesh
            DMesh3 two = Rotated(Sphere(6, p => p));
            new MeshEditor(two).AppendMesh(Rotated(Sphere(6, p => p + new Vector3d(0.5, 0, 0))));
            Assert.Equal(invalid, StatusOf(two));
        }

        [Fact]
        public void NonFiniteAndHugeInputs_AreRefused_WithoutAnException()
        {
            const RestrictedDelaunayRefinement.ResultStatus invalid = RestrictedDelaunayRefinement.ResultStatus.InvalidInput;
            DMesh3 nan = Rotated(Sphere(6, p => p));
            nan.SetVertex(nan.VertexIndices().First(), new Vector3d(double.NaN, 0, 0));
            Assert.Equal(invalid, StatusOf(nan));
            DMesh3 inf = Rotated(Sphere(6, p => p));
            inf.SetVertex(inf.VertexIndices().First(), new Vector3d(double.PositiveInfinity, 0, 0));
            Assert.Equal(invalid, StatusOf(inf));
            // the largest coordinate at 2^1020 and above: the scaled-back sites could overflow
            double big = Math.Pow(2, 1021);
            Assert.Equal(invalid, StatusOf(Rotated(Sphere(6, p => p * big)), 0.2 * big));
            DMesh3 good = Rotated(Sphere(6, p => p));
            foreach (var bad in new[] {
                new RestrictedDelaunayRefinement { RMax = double.PositiveInfinity },
                new RestrictedDelaunayRefinement { RMax = double.NaN },
                new RestrictedDelaunayRefinement { RMax = 0.2, Rho = double.PositiveInfinity },
                new RestrictedDelaunayRefinement { RMax = 0.2, HMin = -1 },
                new RestrictedDelaunayRefinement { RMax = 0.2, HMin = double.NaN },
                new RestrictedDelaunayRefinement { RMax = 0.2, HMin = Math.Pow(2, 1020) },  // 8 h_min overflows (scaled by 2: the largest coordinate is in [0.5, 1))
                new RestrictedDelaunayRefinement { RMax = 1e160 },                  // 16 r_max^2 overflows
                new RestrictedDelaunayRefinement { RMax = 0.2, HMin = Math.Pow(2, -103) },  // below 2^-100 of the extent (the largest coordinate is in [0.5, 1))
                new RestrictedDelaunayRefinement { RMax = Math.Pow(2, -99) },       // h_min = r_max / 16 below 2^-100
                new RestrictedDelaunayRefinement { RMax = 0.2, Rho = 1e200 },       // rho^2 overflows (review: it threw)
                new RestrictedDelaunayRefinement { RMax = 0.2, Rho = 1e-200 },      // rho^2 underflows
                new RestrictedDelaunayRefinement { RMax = 0.2, MaxSamples = 8 } }) {
                bad.Compute(good);
                Assert.Equal(invalid, bad.Status);
            }
        }

        [Fact]
        public void IsolatedVertices_AreNotOnS_AndIgnored()
        {
            // review finding: a vertex without triangles crashed the initial sample
            DMesh3 a = Rotated(Sphere(6, p => p));
            DMesh3 b = Rotated(Sphere(6, p => p));
            b.AppendVertex(new Vector3d(0.25, 0.5, 0.125));
            var ra = Run(a, 0.1);
            var rb = new RestrictedDelaunayRefinement { RMax = ra.RMax };
            rb.Compute(b);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, rb.Status);
            Assert.Equal(Fingerprint(ra), Fingerprint(rb));
            // gate review: the scale exponent comes from the vertices on S only (a far isolated vertex made e huge and the
            // input invalid by the h_min floor)
            DMesh3 far = Rotated(Sphere(6, p => p));
            far.AppendVertex(new Vector3d(1e300, -1e300, 0));
            var rf = new RestrictedDelaunayRefinement { RMax = ra.RMax };
            rf.Compute(far);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, rf.Status);
            Assert.Equal(ra.ScaleExponent, rf.ScaleExponent);
            Assert.Equal(Fingerprint(ra), Fingerprint(rf));
        }

        [Theory]
        [InlineData(-900)]
        [InlineData(-300)]
        [InlineData(250)]
        [InlineData(1000)]
        [InlineData(1020)]   // the largest exponent accepted: e = 1019
        public void ExtremePowerOfTwoScales_GiveTheSameBits(int k)
        {
            // review finding: the float construction of the kind-3 points overflowed above about 2^204 and underflowed below
            // 2^-204, so the insertion order changed with the scale; the input is now scaled exactly by a power of two
            DMesh3 input = Make("sphere");
            var baseRun = Run(input, 1.0 / 10);
            double s = Math.Pow(2, k);
            DMesh3 moved = new DMesh3(input);
            foreach (int v in moved.VertexIndices()) moved.SetVertex(v, moved.GetVertex(v) * s);
            var rdr = new RestrictedDelaunayRefinement { RMax = baseRun.RMax * s };
            rdr.Compute(moved);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, rdr.Status);
            var (bv, bt) = Bits(baseRun.Output);
            var (mv, mt) = Bits(rdr.Output);
            Assert.Equal(bt, mt);
            Assert.Equal(bv.Select(p => p * s).ToArray(), mv);
            Assert.Equal(baseRun.ScaleExponent + k, rdr.ScaleExponent);
        }

        [Theory]
        [InlineData(-1015)]   // exact scale-back, but nonzero coordinates below 2^-970 (gate review)
        [InlineData(-1018)]
        [InlineData(-1020)]   // the scale-back rounds (review)
        [InlineData(-1040)]
        public void ResultsBelowTheNormalRange_AreNotCertified(int k)
        {
            // review finding: the scale-back of the sites rounds in the subnormal range, so the output was not the certified
            // sites; such an output vertex is an OutputError (Uncertified, every clause count 0)
            DMesh3 input = Make("sphere");
            double rmax = input.CachedBounds.Diagonal.Length / 10, s = Math.Pow(2, k);
            DMesh3 moved = new DMesh3(input);
            foreach (int v in moved.VertexIndices()) moved.SetVertex(v, moved.GetVertex(v) * s);
            var rdr = new RestrictedDelaunayRefinement { RMax = rmax * s };
            rdr.Compute(moved);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Uncertified, rdr.Status);
            Assert.True(rdr.OutputErrors > 0);
            Assert.Equal(0, rdr.BadEdges + rdr.BadArcs + rdr.BadCells + rdr.CornerCells + rdr.FarBalls + rdr.FarCells);
            // at 2^-900 every nonzero coordinate is above 2^-970
            DMesh3 ok = new DMesh3(input);
            foreach (int v in ok.VertexIndices()) ok.SetVertex(v, ok.GetVertex(v) * Math.Pow(2, -900));
            var r2 = new RestrictedDelaunayRefinement { RMax = rmax * Math.Pow(2, -900) };
            r2.Compute(ok);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, r2.Status);
            Assert.Equal(0, r2.OutputErrors);
            // an exact zero coordinate is not below 2^-970: an unrotated sphere (its axis points are input vertices and
            // initial samples) stays Certified
            DMesh3 axis = Sphere(7, p => p);
            var r3 = new RestrictedDelaunayRefinement { RMax = 0.15 };
            r3.Compute(axis);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, r3.Status);
            Assert.Contains(r3.Output.VertexIndices(), v => { Vector3d p = r3.Output.GetVertex(v); return p.x == 0 || p.y == 0 || p.z == 0; });
        }

        [Fact]
        public void CornerCells_CannotMeetS_AtTheEnd_EvenWhenTheInitialSampleIsRefused()
        {
            // gate review (mutant E): CornerCells is always 0 at the end (CERTIFIED_REMESHING.md 14.9, Lemma B): the corners
            // are at least margin * sqrt(3) > diag from S, so one site on S takes S from them. Here r_max is so large that
            // Insert's separation 4 r_max refuses every initial sample: the corners cover S, the cell rule (R0) inserts a
            // point of S (the corners are farther than h_min), and none is left
            DMesh3 input = Make("sphere");
            double diag = input.CachedBounds.Diagonal.Length;
            var rdr = new RestrictedDelaunayRefinement { RMax = 10 * diag };
            rdr.Compute(input);
            Assert.True(rdr.Inserted >= 1);
            Assert.Equal(0, rdr.CornerCells);
            Assert.Equal(0, Enumerable.Range(0, 8).Count(c => rdr.Diagram.Cell(c).Count > 0));
            AssertCountsMatch(rdr);
            // without any site the corners do cover S (the diagram on its own)
            var none = Diagram(Rotated(Sphere(6, p => p)));
            Assert.Equal(8, Enumerable.Range(0, 8).Count(c => none.Cell(c).Count > 0));
        }

        [Fact]
        public void SampleLimit_HoldsInTheInitialSample()
        {
            // review finding: the initial sample was not checked against MaxSamples (nor the 2^21 range of the triple keys)
            DMesh3 input = Make("bumpy");
            var rdr = new RestrictedDelaunayRefinement { RMax = input.CachedBounds.Diagonal.Length / 400, MaxSamples = 30 };
            rdr.Compute(input);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.LimitReached, rdr.Status);
            Assert.Equal(30, rdr.Diagram.SiteCount);
            Assert.Equal(22, rdr.Inserted);
            // a limit beyond 2^21 is clamped to it, not an exception later (the run itself ends long before)
            var big = new RestrictedDelaunayRefinement { RMax = input.CachedBounds.Diagonal.Length / 10, MaxSamples = int.MaxValue };
            big.Compute(input);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, big.Status);
            Assert.Equal(1 << 21, big.SampleLimit);
            Assert.Equal(1 << 21, new RestrictedDelaunayRefinement { MaxSamples = 1 << 21 }.SampleLimit);
            Assert.Equal((1 << 21) - 1, new RestrictedDelaunayRefinement { MaxSamples = (1 << 21) - 1 }.SampleLimit);
            Assert.Throws<InvalidOperationException>(() => ExactRestrictedVoronoi.TripleKey(0, 1, 1 << 21));
            Assert.Equal(((long)((1 << 21) - 1)) << 42, ExactRestrictedVoronoi.TripleKey(0, 0, (1 << 21) - 1));
        }

        [Fact]
        public void BadArcs_WithABoxCorner_AreCountedOnce()
        {
            // review finding: BadArcs /= 2 rounded a pair (i, corner) away, seen only from i. BadArcsOnce counts each pair
            // once: from its smaller site, and from i for a corner (whose cell is not summarised)
            DMesh3 S = Rotated(Sphere(6, p => p));
            int odd = 0;
            foreach (var sites in new[] {
                new[] { new Vector3d(0.9, 0, 0), new Vector3d(-0.9, 0, 0) },
                // (a site near a box corner: its cell meets the other corners' cells in an odd number of bad arcs)
                new[] { new Vector3d(-3.8451463951939466, -3.8204776718376565, -2.948968007671166) },
                new[] { new Vector3d(-3.723310906311176, 3.952029895015075, -3.2164513502346592) } }) {
                var rvd = Diagram(S, sites);
                int once = 0, oracle = 0, corner = 0, summaries = 0;
                for (int i = 8; i < rvd.SiteCount; ++i) {
                    once += rvd.BadArcsOnce(i);
                    summaries += rvd.Summary(i).BadArcs;
                    var labels = rvd.Cell(i).SelectMany(pc => pc.V).Select(q => q.Label).Where(q => q >= 0).Distinct().ToList();
                    oracle += labels.Count(q => (q > i || q < 8) && !rvd.IsArc(i, q));
                    corner += labels.Count(q => q < 8 && !rvd.IsArc(i, q));
                }
                Assert.Equal(oracle, once);
                if (corner % 2 == 1) { odd++; Assert.NotEqual(once, summaries / 2); }
            }
            Assert.True(odd > 0, "no configuration with an odd number of bad corner arcs");
        }
        // ---- the gaps of the incremental mutation run (gate review) ----

        [Fact]
        public void Cell_BeyondTheSites_IsEmpty()
        {
            var rdr = Run(Rotated(Sphere(6, p => p)), 0.1);
            var rvd = rdr.Diagram;
            for (int i = rvd.SiteCount; i < 4 * rvd.SiteCount + 64; ++i) Assert.Empty(rvd.Cell(i));
            Assert.NotSame(rvd.Cell(rvd.SiteCount + 1), rvd.Cell(rvd.SiteCount + 2));   // no shared list
        }

        [Fact]
        public void SkipRadius_AtTheFloor_Skips()
        {
            // R^2 exactly 2^-960 (the smallest radius the bound covers): d^2 = 9 R^2 skips
            double h = Math.Pow(2, -480);
            Vector3d t0 = new Vector3d(h, 0, 0), t1 = new Vector3d(0, h, 0), t2 = new Vector3d(0, 0, h / 2);
            Assert.True(ExactRestrictedVoronoi.SkipRadius(t0, t1, t2, Vector3d.Zero, new Vector3d(3 * h, 0, 0)));
            Assert.False(ExactRestrictedVoronoi.SkipRadius(t0 / 2, t1 / 2, t2 / 2, Vector3d.Zero, new Vector3d(3 * h, 0, 0)));
        }

        [Fact]
        public void Differences_CountsCellsAndTriples_OfBothDiagrams()
        {
            // x: the cell of one site only, without (E') counts; y: the full diagram. Differences counts the cells that differ,
            // the kind-3 points of x's cells and of y's cells whose counts differ, and a different number of counted triples
            var rdr = Run(Rotated(Sphere(6, p => p)), 0.1);
            ExactRestrictedVoronoi y = rdr.Diagram;
            int i = 8;
            ExactRestrictedVoronoi x = y.OnlySite(i);
            Assert.Equal(0, x.CountedTriples);
            Assert.True(y.CountedTriples > 0);
            int cells = Enumerable.Range(0, y.SiteCount).Count(j => j != i && y.Cell(j).Count > 0);
            int ofX = x.Cell(i).SelectMany(pc => pc.V).Count(q => q.Kind == 3 && q.A > i && y.FacetPointCount(i, q.A, q.B) != 0);
            int ofY = Enumerable.Range(0, y.SiteCount).Sum(k => y.Cell(k).SelectMany(pc => pc.V).Count(q => q.Kind == 3 && q.A > k && y.FacetPointCount(k, q.A, q.B) != 0));
            Assert.True(ofY > ofX && ofX > 0);
            Assert.Equal(cells + ofX + ofY + 1, ExactRestrictedVoronoi.Differences(x, y));
            Assert.Equal(0, ExactRestrictedVoronoi.Differences(y, y));
        }

        [Fact]
        public void Reuse_AfterLimitReached_SameBitsAsAFreshRun()
        {
            DMesh3 input = Make("sphere");
            double rmax = input.CachedBounds.Diagonal.Length / 20;
            var rdr = new RestrictedDelaunayRefinement { RMax = rmax, MaxSamples = 40 };
            rdr.Compute(input);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.LimitReached, rdr.Status);
            rdr.MaxSamples = 1 << 20;
            rdr.Compute(input);
            var fresh = new RestrictedDelaunayRefinement { RMax = rmax };
            fresh.Compute(input);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, rdr.Status);
            Assert.Equal(Fingerprint(fresh), Fingerprint(rdr));
        }

        [Fact]
        public void ScaledCopy_KeepsTheIds_AndIgnoresVerticesOffS()
        {
            // an id gap (vertex 0 removed): the scaled copy keeps the ids, so the vertices on S are found by their ids
            DMesh3 sphere = Rotated(Sphere(6, p => p));
            var gap = new DMesh3();
            gap.AppendVertex(new Vector3d(5, 5, 5));
            foreach (int v in sphere.VertexIndices()) gap.AppendVertex(sphere.GetVertex(v));
            foreach (int t in sphere.TriangleIndices()) { Index3i tv = sphere.GetTriangle(t); gap.AppendTriangle(tv.a + 1, tv.b + 1, tv.c + 1); }
            gap.RemoveVertex(0);
            var a = Run(sphere, 0.1);
            var b = new RestrictedDelaunayRefinement { RMax = a.RMax };
            b.Compute(gap);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, b.Status);
            Assert.Equal(Fingerprint(a), Fingerprint(b));
            // a vertex off S is not scaled (here its scale-down would lose bits)
            double big = Math.Pow(2, 600);
            DMesh3 bigSphere = Rotated(Sphere(6, p => p * big));
            bigSphere.AppendVertex(new Vector3d(1e-310, 0, 0));
            var c = new RestrictedDelaunayRefinement { RMax = 0.1 * big * 3.4 };
            c.Compute(bigSphere);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.Certified, c.Status);
            // a vertex on S with one coordinate that the scaling loses: InvalidInput (each coordinate is checked)
            DMesh3 axis = Sphere(7, p => p * big);
            int w = axis.VertexIndices().First(v => axis.GetVertex(v).z == 0 && axis.GetVertex(v).y != 0);
            Vector3d pw = axis.GetVertex(w);
            axis.SetVertex(w, new Vector3d(pw.x, pw.y, Math.Pow(2, -500)));
            Assert.Equal("", MeshRobustRepair.NotCleanReason(axis));
            var d = new RestrictedDelaunayRefinement { RMax = 0.1 * big * 3.4 };
            d.Compute(axis);
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, d.Status);
        }

        [Fact]
        public void RhoSquared_AtTheSmallestNormal_IsAccepted()
        {
            var r = new RestrictedDelaunayRefinement { RMax = 0.2, Rho = Math.Pow(2, -511), MaxSamples = 200 };
            r.Compute(Rotated(Sphere(6, p => p)));
            Assert.NotEqual(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, r.Status);
            var u = new RestrictedDelaunayRefinement { RMax = 0.2, Rho = Math.Pow(2, -512), MaxSamples = 200 };
            u.Compute(Rotated(Sphere(6, p => p)));
            Assert.Equal(RestrictedDelaunayRefinement.ResultStatus.InvalidInput, u.Status);
        }
    }
}
