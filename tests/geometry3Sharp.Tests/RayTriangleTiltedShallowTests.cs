using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1705: a ray nearly parallel to a tilted triangle's plane. IntrRay3Triangle3 decides the hit exactly, but computed t and the
    /// barycentrics as double quotients over D . N, which cancels there (its rounding is up to 8 u S, S = sum |d_i| (|e1_j e2_k| +
    /// |e1_k e2_j|)): for a ray within about 2^-50 of the plane the rounded D . N was noise, t and the barycentrics wrong, PointAt(t)
    /// off the triangle. Now, where |D . N| &lt; 2^-26 S or a numerator cancels against its bound, they are the exact quotients, each
    /// rounded once; elsewhere they are the doubles they were. Bounds (the class remarks): |t - t*| |D| &lt;= 2^-23 (|Q| + t* |D|) in max
    /// norms, Q = Origin - V0, so 2^-22 in Euclidean ones, and |b_i - b_i*| |E_i| &lt;= 2^-22 (max(|E1|, |E2|) + |Q|). The oracle is
    /// ExactRayTriangleDirectionTests' (BigInteger, Cramer's rule), sharing no code with the class.
    /// </summary>
    public class RayTriangleTiltedShallowTests
    {
        const double U = 1.1102230246251565e-16;          // 2^-53
        const double TBound = 2.384185791015625e-07;      // 2^-22 (the class bound 2^-23 in max norms, times sqrt 3)
        const double BBound = 2.384185791015625e-07;      // 2^-22: |b_i - b_i*| |E_i| <= 2^-22 (max(|E1|, |E2|) + |Q|), max norms

        static readonly Triangle3d ReproTri = new Triangle3d(new Vector3d(0.1, 0.2, 0.3), new Vector3d(1.3, 0.7, 0.9), new Vector3d(0.4, 1.6, 1.1));
        static readonly Vector3d ReproO = new Vector3d(0.5555242140606036, 0.9701310428816298, 0.8236162533557757);
        static readonly Vector3d ReproD = new Vector3d(-0.2153209081718545, -0.38334886138368773, -0.2573551055391454);

        [Fact]
        public void ReproRay_OnATiltedPlane_ParameterAndBarycentricsAreTheExactOnes()
        {
            // the issue's ray: the rounded D . N is 1.1e-16 against a sum |d_i n_i| of 0.79; master gave t = 3 and barycentrics
            // (0.75, 0.25, 0) for the exact hit at t = 0.0043038, (0.28054, 0.26529, 0.45417)
            var q = new IntrRay3Triangle3(new Ray3d(ReproO, ReproD, true), ReproTri);
            Assert.True(q.Find());
            CheckAgainstOracle(ReproO, ReproD, ReproTri, q.RayParameter, q.TriangleBaryCoords, "repro");
            Assert.True(Math.Abs(q.RayParameter - 0.0043038) < 1e-6, q.RayParameter.ToString("R"));
            // the static form gives the same t
            Vector3d a = ReproTri.V0, b = ReproTri.V1, c = ReproTri.V2;
            var ray = new Ray3d(ReproO, ReproD, true);
            Assert.True(IntrRay3Triangle3.Intersects(ref ray, ref a, ref b, ref c, out double t));
            Assert.Equal(q.RayParameter, t);
            // reuse: computing again on the same instance after a reset gives the same bits
            double t0 = q.RayParameter; Vector3d w0 = q.TriangleBaryCoords;
            q.Ray = ray;
            Assert.True(q.Compute().Find());
            Assert.Equal(t0, q.RayParameter);
            Assert.Equal(w0, q.TriangleBaryCoords);
        }

        [Fact]
        public void ShallowRaysOnTiltedPlanes_EveryAngle_PointAtTIsOnTheTriangleWithinTheBound()
        {
            // rays at 2^-k to random tilted planes, k = 0 .. 64 (master: t off by up to 50 |Q| from k = 52, barycentrics by 1)
            int hits = 0, shallow = 0;
            foreach (var c in TiltedCases(1705, 4000, 0, 65)) {
                var q = new IntrRay3Triangle3(new Ray3d(c.O, c.D, true), c.Tri);
                Assert.Equal(ExactRayTriangleDirectionTests.Oracle(c.O, c.D, c.Tri.V0, c.Tri.V1, c.Tri.V2) != ExactRayTriangle.Miss, q.Find());
                if (q.Result != IntersectionResult.Intersects) continue;
                CheckAgainstOracle(c.O, c.D, c.Tri, q.RayParameter, q.TriangleBaryCoords, "k " + c.K);
                hits++;
                if (c.K >= 30) shallow++;
            }
            Assert.True(hits > 3000 && shallow > 1500, hits + " hits, " + shallow + " shallow");
        }

        [Fact]
        public void RaysAlongAnAxis_InPlanesThroughThatAxis_WithinTheBound()
        {
            // a plane that contains a coordinate axis (normal (cos f, sin f, 0) for z, cycled for x and y) and a ray along that axis tilted
            // by 2^-k toward the normal: D . N is d_z N_z + ..., with N_z = e1x e2y - e1y e2x cancelling to 0 out of terms of the size of
            // the edges, so the filter's sum S must hold every term (|e1x e2y| + |e1y e2x| here), not |N_z| or less
            var r = new Random(1706);
            int hits = 0;
            for (int it = 0; it < 1500; ++it) {
                int ax = it % 3, k = r.Next(20, 65);
                Func<Vector3d, Vector3d> perm = v => ax == 2 ? v : ax == 0 ? new Vector3d(v.z, v.x, v.y) : new Vector3d(v.y, v.z, v.x);
                double f = r.NextDouble() * Math.PI;
                Vector3d n = new Vector3d(Math.Cos(f), Math.Sin(f), 0);
                Func<Vector3d> p = () => { var q = new Vector3d(r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2); return q - q.Dot(n) * n; };
                Vector3d a = p(), b = p(), c = p();
                if (!((b - a).Cross(c - a).Length > 1e-2)) continue;
                double s = 0.1 + 0.6 * r.NextDouble(), t = 0.1 + 0.8 * r.NextDouble() * (1 - s);
                Vector3d x = a + s * (b - a) + t * (c - a);
                Vector3d d = new Vector3d(0, 0, r.Next(2) == 0 ? 1 : -1) + ExactPoint3.ScaleB(r.NextDouble() + 0.5, -k) * (r.Next(2) == 0 ? 1 : -1) * n;
                Vector3d o = x - d * (0.5 + r.NextDouble());
                o = perm(o); d = perm(d);
                var tri = new Triangle3d(perm(a), perm(b), perm(c));
                var q2 = new IntrRay3Triangle3(new Ray3d(o, d, true), tri);
                Assert.Equal(ExactRayTriangleDirectionTests.Oracle(o, d, tri.V0, tri.V1, tri.V2) != ExactRayTriangle.Miss, q2.Find());
                if (q2.Result != IntersectionResult.Intersects) continue;
                CheckAgainstOracle(o, d, tri, q2.RayParameter, q2.TriangleBaryCoords, "axis " + ax + " k " + k);
                hits++;
            }
            Assert.True(hits > 500, hits + " hits");
        }

        [Fact]
        public void ShallowRays_OriginAlongAnEdgeWithSmallTerms_DdotNFilterNeeded()
        {
            // E1 = (A, e, e') with e, e' of 2^-20 .. 2^-40 (cycled over the axes), the origin near the line of E1, so Q = Origin - V0 is
            // nearly along x, whose terms in Q . N (|e1y e2z| + |e1z e2y|) are small: t's numerator is accurate, but D . N (D in the plane,
            // along E2's y and z, tilted by 2^-30 .. 2^-50) cancels: only the filter |D . N| >= 2^-26 S keeps t within its bound
            var r = new Random(1707);
            int hits = 0;
            for (int it = 0; it < 1500; ++it) {
                int ax = it % 3, k = r.Next(30, 51);
                Func<Vector3d, Vector3d> perm = v => ax == 0 ? v : ax == 1 ? new Vector3d(v.z, v.x, v.y) : new Vector3d(v.y, v.z, v.x);
                Func<double> sm = () => ExactPoint3.ScaleB(r.NextDouble() + 0.5, -r.Next(20, 41)) * (r.Next(2) == 0 ? 1 : -1);
                Vector3d a = new Vector3d(r.NextDouble() * 2 - 1, r.NextDouble() * 2 - 1, r.NextDouble() * 2 - 1);
                Vector3d b = a + new Vector3d(1 + r.NextDouble(), sm(), sm());
                Vector3d c = a + new Vector3d(r.NextDouble() * 2 - 1, 0.5 + r.NextDouble(), r.NextDouble() * 2 - 1);
                Vector3d n = (b - a).Cross(c - a).Normalized;
                Vector3d o0 = a + (0.2 + 0.6 * r.NextDouble()) * (b - a);
                Vector3d x = a + (0.1 + 0.4 * r.NextDouble()) * (b - a) + (0.1 + 0.4 * r.NextDouble()) * (c - a);
                Vector3d d = (x - o0).Normalized + ExactPoint3.ScaleB(r.NextDouble() + 0.5, -k) * (r.Next(2) == 0 ? 1 : -1) * n;
                Vector3d o = perm(x - d * (x - o0).Length);
                d = perm(d);
                var tri = new Triangle3d(perm(a), perm(b), perm(c));
                var q = new IntrRay3Triangle3(new Ray3d(o, d, true), tri);
                Assert.Equal(ExactRayTriangleDirectionTests.Oracle(o, d, tri.V0, tri.V1, tri.V2) != ExactRayTriangle.Miss, q.Find());
                if (q.Result != IntersectionResult.Intersects) continue;
                CheckAgainstOracle(o, d, tri, q.RayParameter, q.TriangleBaryCoords, "axis " + ax + " k " + k);
                hits++;
            }
            Assert.True(hits > 500, hits + " hits");
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void ShallowRaysOnTiltedPlanes_AllSimilarities(string name)
        {
            // every frame: a hit's t and barycentrics are within the bound of its own exact ones (the transformed ray is another ray:
            // the oracle decides on it); under 2^k they are the identity frame's bit for bit (origin and direction scale together)
            Similarity sim = Similarity.ByName(name);
            int hits = 0;
            foreach (var c in TiltedCases(31, 600, 20, 65)) {
                var q0 = new IntrRay3Triangle3(new Ray3d(c.O, c.D, true), c.Tri);
                bool h0 = q0.Find();
                Vector3d o = sim.Apply(c.O), d = sim.Scale * sim.ApplyDirection(c.D);
                var tri = new Triangle3d(sim.Apply(c.Tri.V0), sim.Apply(c.Tri.V1), sim.Apply(c.Tri.V2));
                var q = new IntrRay3Triangle3(new Ray3d(o, d, true), tri);
                bool h = q.Find();
                Assert.Equal(ExactRayTriangleDirectionTests.Oracle(o, d, tri.V0, tri.V1, tri.V2) != ExactRayTriangle.Miss, h);
                if (sim.IsExact) {
                    Assert.Equal(h0, h);
                    if (h) {
                        Assert.Equal(q0.RayParameter, q.RayParameter);
                        Assert.Equal(q0.TriangleBaryCoords, q.TriangleBaryCoords);
                    }
                }
                if (!h) continue;
                CheckAgainstOracle(o, d, tri, q.RayParameter, q.TriangleBaryCoords, name + " k " + c.K);
                hits++;
            }
            Assert.True(hits > 100, hits + " hits");      // (a far translation rounds many of these rays off their triangle)
        }

        [Fact]
        public void Needle_HitNearItsLongEdge_BarycentricsWithinTheBound()
        {
            // review: a needle (|E2| = 2^-40 |E1|) hit near its long edge, where the barycentrics are normalized onto the third edge: b2's
            // numerator error moved b1 by 540 times the bound (0.78270 for the exact 0.78307)
            var o = new Vector3d(1.4763751995704828, 1.2189223211894924, -0.10675665246877242);
            var d = new Vector3d(-0.7874338719503385, -0.5708150180193434, -0.4662615961997374);
            var tri = new Triangle3d(new Vector3d(0.10850837865813873, 0.20130489028074477, -0.2961456954102816),
                new Vector3d(0.8497390595939366, 0.7718852774592208, -0.6497204391444942), new Vector3d(0.10850837865901689, 0.2013048902807048, -0.2961456954100484));
            var q = new IntrRay3Triangle3(new Ray3d(o, d, true), tri);
            Assert.Equal(ExactRayTriangleDirectionTests.Oracle(o, d, tri.V0, tri.V1, tri.V2) != ExactRayTriangle.Miss, q.Find());
            if (q.Result == IntersectionResult.Intersects)
                CheckAgainstOracle(o, d, tri, q.RayParameter, q.TriangleBaryCoords, "needle");
            // and seeded needles near their long edge
            var r = new Random(1708);
            int hits = 0;
            for (int it = 0; it < 2000; ++it) {
                Func<Vector3d> p = () => new Vector3d(r.NextDouble() * 2 - 1, r.NextDouble() * 2 - 1, r.NextDouble() * 2 - 1);
                Vector3d a = p(), b = p(), w = p().Normalized;
                Vector3d c = a + ExactPoint3.ScaleB(1, -r.Next(20, 45)) * w;
                Vector3d x = a + (0.1 + 0.8 * r.NextDouble()) * (b - a) + (0.5 + 0.5 * r.NextDouble()) * (c - a) * (1 - 1e-6);
                Vector3d dd = p();
                Vector3d oo = x - dd * (0.5 + r.NextDouble());
                var t3 = new Triangle3d(a, b, c);
                var qq = new IntrRay3Triangle3(new Ray3d(oo, dd, true), t3);
                Assert.Equal(ExactRayTriangleDirectionTests.Oracle(oo, dd, a, b, c) != ExactRayTriangle.Miss, qq.Find());
                if (qq.Result != IntersectionResult.Intersects) continue;
                CheckAgainstOracle(oo, dd, t3, qq.RayParameter, qq.TriangleBaryCoords, "needle " + it);
                hits++;
            }
            Assert.True(hits > 200, hits + " hits");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void OnlyOneBarycentricNumeratorCancels_ThatGateRoutesItExactly(int which)
        {
            // (review of #1981) found by a search over structured random inputs: D . N and Q . N pass their gates, but the numerator of b1
            // (which 1) or of b2 (which 2) alone exceeds its per-edge bound; the double barycentric was 12.7 (b1) and 41 (b2) times the bound.
            // Both lie onto the third edge, where the joint gate routes them too: in 4M structured samples, the inputs where only the
            // per-edge gate of b1 or b2 fires off the third edge had a double error of at most 0.05 of the bound (the gate is the proof's)
            Vector3d[] v = which == 1
                ? new[] { new Vector3d(-38.322701199180365, -21.52129168789257, 10.92826792374887), new Vector3d(0.15221167398000998, 0.08674996649589578, -0.03890975856670087),
                    new Vector3d(0.6476709757222193, 0.6866997637258376, 0.9665624783218664), new Vector3d(0.6367358332881929, 0.6866997637184367, 0.9686724575194242),
                    new Vector3d(0.6476710643195143, 0.6866996083424065, 0.9665624783142158) }
                : new[] { new Vector3d(-0.3194812405416517, 682.3773275015204, -36.94667911009497), new Vector3d(1.1498635010816788E-06, -0.0006503949549514737, 3.601340807692789E-05),
                    new Vector3d(0.8862380412808797, 0.34054756180408763, 0.8161161345504765), new Vector3d(0.886238051668041, 0.3405475629650204, 0.816116459934078),
                    new Vector3d(0.8862379984563264, 0.4706535701561503, 0.8161161345505556) };
            var tri = new Triangle3d(v[2], v[3], v[4]);
            var q = new IntrRay3Triangle3(new Ray3d(v[0], v[1], true), tri);
            Assert.True(ExactRayTriangleDirectionTests.Oracle(v[0], v[1], tri.V0, tri.V1, tri.V2) != ExactRayTriangle.Miss);
            Assert.True(q.Find());
            CheckAgainstOracle(v[0], v[1], tri, q.RayParameter, q.TriangleBaryCoords, "b" + which);
        }

        [Fact]
        public void FindNearestHitTriangle_ShallowHitBeforeASteepOne_PicksTheShallowTriangle()
        {
            // the repro triangle, hit at t = 0.0043 by the shallow ray, and a triangle across the ray at t = 1: master took t = 3 for
            // the shallow hit and returned the far triangle
            Vector3d d = ReproD.Normalized;
            var ray = new Ray3d(ReproO, d, true);
            Assert.True(new IntrRay3Triangle3(ray, ReproTri).Find());
            Vector3d x = ray.PointAt(1), u = d.Cross(Vector3d.AxisZ).Normalized, v = d.Cross(u);
            var mesh = new DMesh3();
            mesh.AppendVertex(ReproTri.V0); mesh.AppendVertex(ReproTri.V1); mesh.AppendVertex(ReproTri.V2);
            mesh.AppendVertex(x - u - v); mesh.AppendVertex(x + u - v); mesh.AppendVertex(x + 2 * v);
            int near = mesh.AppendTriangle(0, 1, 2);
            mesh.AppendTriangle(3, 4, 5);
            var tree = new DMeshAABBTree3(mesh, true);
            Assert.Equal(near, tree.FindNearestHitTriangle(ray));
            // (the normalized direction is another ray within 1e-16 of the plane: its own exact hit, at t = 0.0020060)
            var hit = MeshQueries.TriangleIntersection(mesh, near, ray);
            CheckAgainstOracle(ray.Origin, ray.Direction, ReproTri, hit.RayParameter, hit.TriangleBaryCoords, "normalized");
            Assert.True(hit.RayParameter < 0.01, hit.RayParameter.ToString("R"));
        }

        [Fact]
        public void OrdinaryRays_TheSameDoublesAsBefore()
        {
            // rays at 2^-0 .. 2^-16 to the plane (|D . N| far above 2^-26 S): t and the barycentrics are the doubles of the double route
            // before #1705, bit for bit (the hash of master's values over the same seeded rays)
            ulong h = 14695981039346656037UL;
            int hits = 0;
            foreach (var c in TiltedCases(4242, 20000, 0, 17)) {
                var q = new IntrRay3Triangle3(new Ray3d(c.O, c.D, true), c.Tri);
                if (!q.Find()) continue;
                hits++;
                foreach (double v in new[] { q.RayParameter, q.TriangleBaryCoords.x, q.TriangleBaryCoords.y, q.TriangleBaryCoords.z })
                    h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(v)) * 1099511628211UL;
            }
            Assert.Equal(19561, hits);
            Assert.Equal(14676016392788264092UL, h);
        }

        // ---- helpers

        internal struct Case { public Vector3d O, D; public Triangle3d Tri; public int K; }

        // a random tilted triangle in [-2, 2]^3, a target inside it, a direction in its plane tilted by 2^-k (k in [kMin, kMax)) toward
        // the normal, the origin 0.5 .. 1.5 directions back
        internal static IEnumerable<Case> TiltedCases(int seed, int count, int kMin, int kMax)
        {
            var r = new Random(seed);
            for (int it = 0; it < count; ++it) {
                Func<Vector3d> p = () => new Vector3d(r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2);
                Vector3d a = p(), b = p(), c = p();
                Vector3d n = (b - a).Cross(c - a);
                int k = r.Next(kMin, kMax);
                if (!(n.Length > 1e-2)) continue;
                n = n.Normalized;
                double s = 0.1 + 0.6 * r.NextDouble(), t = 0.1 + 0.8 * r.NextDouble() * (1 - s);
                Vector3d x = a + s * (b - a) + t * (c - a);
                Vector3d inPlane = ((r.NextDouble() - 0.5) * (b - a) + (r.NextDouble() - 0.5) * (c - a)).Normalized;
                Vector3d d = inPlane + ExactPoint3.ScaleB(r.NextDouble() + 0.5, -k) * (r.Next(2) == 0 ? 1 : -1) * n;
                Vector3d o = x - d * (0.5 + r.NextDouble());
                yield return new Case { O = o, D = d, Tri = new Triangle3d(a, b, c), K = k };
            }
        }

        // t within 2^-22 (|Q| + t* |D|) / |D| of the exact t*, b1 and b2 within 2^-22 (|E| + |Q|) / |E_i| of the exact ones (max norms),
        // and PointAt(t) on the triangle: within the t bound plus the rounding of the two points (16 u of their coordinates' size) of
        // the exact hit point V0 + b1* E1 + b2* E2
        static void CheckAgainstOracle(Vector3d o, Vector3d d, Triangle3d tri, double t, Vector3d w, string label)
        {
            ExactRayTriangleDirectionTests.ExactParameters(o, d, tri.V0, tri.V1, tri.V2, out double te, out double b1, out double b2);
            double q = (o - tri.V0).Length, dl = d.Length;
            string at = label + ": o " + o.ToString("R") + " d " + d.ToString("R") + " tri " + tri.V0.ToString("R") + " " + tri.V1.ToString("R") + " " + tri.V2.ToString("R");
            Assert.True(Math.Abs(t - te) * dl <= TBound * (q + Math.Abs(te) * dl), at + ": t " + t.ToString("R") + ", exact " + te.ToString("R"));
            double e1m = (tri.V1 - tri.V0).MaxAbs, e2m = (tri.V2 - tri.V0).MaxAbs, bb = BBound * (Math.Max(e1m, e2m) + (o - tri.V0).MaxAbs);
            Assert.True(Math.Abs(w.y - b1) * e1m <= bb && Math.Abs(w.z - b2) * e2m <= bb, at + ": barycentrics " + w + ", exact " + b1.ToString("R") + ", " + b2.ToString("R"));
            Assert.True(w.x >= 0 && w.y >= 0 && w.z >= 0 && w.IsFinite, at + ": " + w);
            Vector3d pt = new Ray3d(o, d, true).PointAt(t);
            Vector3d onTri = tri.V0 + b1 * (tri.V1 - tri.V0) + b2 * (tri.V2 - tri.V0);
            double size = Math.Max(o.MaxAbs + Math.Abs(t) * d.MaxAbs, Math.Max(tri.V0.MaxAbs, Math.Max(tri.V1.MaxAbs, tri.V2.MaxAbs)));
            Assert.True((pt - onTri).Length <= TBound * (q + Math.Abs(te) * dl) + 8 * U * size * 2, at + ": PointAt(t) " + (pt - onTri).Length.ToString("R") + " off the triangle");
        }
    }
}
