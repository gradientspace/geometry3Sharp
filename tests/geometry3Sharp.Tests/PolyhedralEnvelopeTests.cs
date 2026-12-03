using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// PolyhedralEnvelope (docs/design/ENVELOPE.md section 4.4): the bounds of the construction checked a posteriori
    /// in exact and high-precision arithmetic, and the queries against independent exact oracles (an exact determinant
    /// for points, the covering of the parameter interval by the polyhedra's open intervals for segments).
    /// </summary>
    public class PolyhedralEnvelopeTests
    {
        const double U = 1.1102230246251565e-16;

        // ------------------------------------------------------------ exact arithmetic for the oracles

        // a dyadic rational M 2^E
        struct Dy
        {
            public BigInteger M; public int E;
            public static Dy Of(double x)
            {
                if (x == 0) return new Dy() { M = 0, E = 0 };
                long bits = BitConverter.DoubleToInt64Bits(x);
                int be = (int)((bits >> 52) & 0x7FF);
                long m = bits & 0xFFFFFFFFFFFFFL;
                int e;
                if (be == 0) e = -1074; else { m |= 1L << 52; e = be - 1075; }
                return new Dy() { M = x < 0 ? -m : m, E = e };
            }
            public static Dy operator *(Dy a, Dy b) => new Dy() { M = a.M * b.M, E = a.E + b.E };
            public static Dy operator -(Dy a) => new Dy() { M = -a.M, E = a.E };
            public static Dy operator +(Dy a, Dy b)
            {
                if (a.M.IsZero) return b;
                if (b.M.IsZero) return a;
                int e = Math.Min(a.E, b.E);
                return new Dy() { M = (a.M << (a.E - e)) + (b.M << (b.E - e)), E = e };
            }
            public static Dy operator -(Dy a, Dy b) => a + (-b);
            public int Sign => M.Sign;
            public static int Compare(Dy a, Dy b) => (a - b).Sign;
        }

        static Dy[] D(Vector3d v) => new[] { Dy.Of(v.x), Dy.Of(v.y), Dy.Of(v.z) };
        static Dy[] Sub(Dy[] a, Dy[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        static Dy Dot(Dy[] a, Dy[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        static Dy[] Cross(Dy[] a, Dy[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };

        // exact det(q1 - q0, q2 - q0, x - q0): the sign of ExactPredicates.Orient3d(q0, q1, q2, x)
        static Dy Det(Vector3d q0, Vector3d q1, Vector3d q2, Vector3d x)
        {
            Dy[] o = D(q0);
            return Dot(Cross(Sub(D(q1), o), Sub(D(q2), o)), Sub(D(x), o));
        }

        // ------------------------------------------------------------ high-precision unit vectors (fixed point 2^-P)

        const int P = 400;

        static BigInteger ISqrt(BigInteger n)
        {
            if (n.Sign <= 0) return 0;
            BigInteger x = BigInteger.One << (int)((n.ToByteArray().Length * 8) / 2 + 1);
            while (true) {
                BigInteger y = (x + n / x) >> 1;
                if (y >= x) return x;
                x = y;
            }
        }

        // the integers of exact vector components at one exponent
        static BigInteger[] Ints(Dy[] v)
        {
            int e = v.Where(d => d.M.IsZero == false).Select(d => d.E).DefaultIfEmpty(0).Min();
            return v.Select(d => d.M.IsZero ? BigInteger.Zero : d.M << (d.E - e)).ToArray();
        }

        // v / |v| in fixed point (times 2^P), error a few units of 2^-P
        static BigInteger[] Normalize(BigInteger[] X)
        {
            BigInteger n2 = X[0] * X[0] + X[1] * X[1] + X[2] * X[2];
            BigInteger r = ISqrt(n2 << (2 * P));       // |X| 2^P
            return X.Select(x => (x << (2 * P)) / r).ToArray();
        }

        static BigInteger[] Fixed(Vector3d v) => D(v).Select(d => d.E + P >= 0 ? d.M << (d.E + P) : d.M >> -(d.E + P)).ToArray();

        // |m~ - m*| <= bound, m* in fixed point
        static bool Within(Vector3d m, BigInteger[] mstar, double bound)
        {
            BigInteger[] f = Fixed(m);
            BigInteger s = 0;
            for (int i = 0; i < 3; ++i) { BigInteger d = f[i] - mstar[i]; s += d * d; }
            // compare |d|^2 2^(2P) with bound^2 2^(2P), bound^2 as a dyadic
            Dy b2 = Dy.Of(bound) * Dy.Of(bound);
            BigInteger rhs = b2.E + 2 * P >= 0 ? b2.M << (b2.E + 2 * P) : b2.M >> -(b2.E + 2 * P);
            return s + 16 <= rhs;
        }

        static BigInteger[] CrossFixed(BigInteger[] a, BigInteger[] b) => new[] {
            a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };

        // the ideal directions of the polyhedron of (v0, v1, v2), in the order of the builder (ENVELOPE.md 4.4), with
        // the derived theta (without the builder's slack of one u)
        static List<(BigInteger[] m, double theta)> IdealDirections(Vector3d v0, Vector3d v1, Vector3d v2)
        {
            var r = new List<(BigInteger[], double)>();
            Vector3d[] v = { v0, v1, v2 };
            Dy[] a0 = D(v0), a1 = D(v1), a2 = D(v2);
            Dy[] N = Cross(Sub(a1, a0), Sub(a2, a0));
            BigInteger[] Ni = Ints(N);
            if (Ni.Any(x => x.IsZero == false)) {
                BigInteger[] n = Normalize(Ni);
                r.Add((n, 8 * U));
                r.Add((n.Select(x => -x).ToArray(), 8 * U));
                Dy[][] e = { Sub(a1, a0), Sub(a2, a1), Sub(a0, a2) };
                for (int k = 0; k < 3; ++k) {
                    BigInteger[] ek = Ints(e[k]);
                    r.Add((Normalize(CrossFixed(ek, n)), 28 * U));
                }
                for (int i = 0; i < 3; ++i) {
                    Vector3d a = v[(i + 1) % 3] - v[i], b = v[(i + 2) % 3] - v[i];
                    double sc = Math.Max(a.MaxAbs, b.MaxAbs);
                    a /= sc; b /= sc;       // (only for the decision, as the builder's power-of-two scaling)
                    if (!(a.Dot(b) >= -(a.LengthSquared + b.LengthSquared) / 4)) continue;
                    // -(a + b) = 2 v_i - v_{i+1} - v_{i+2}
                    Dy[] m = { Dy.Of(2) * D(v[i])[0] - D(v[(i + 1) % 3])[0] - D(v[(i + 2) % 3])[0],
                               Dy.Of(2) * D(v[i])[1] - D(v[(i + 1) % 3])[1] - D(v[(i + 2) % 3])[1],
                               Dy.Of(2) * D(v[i])[2] - D(v[(i + 1) % 3])[2] - D(v[(i + 2) % 3])[2] };
                    r.Add((Normalize(Ints(m)), 10 * U));
                }
            } else {
                Vector3d[] ed = { v1 - v0, v2 - v1, v0 - v2 };
                Dy[][] e = { Sub(a1, a0), Sub(a2, a1), Sub(a0, a2) };
                int L = 0;
                for (int k = 1; k < 3; ++k) if (PolyhedralEnvelope.length(ed[k]) > PolyhedralEnvelope.length(ed[L])) L = k;
                BigInteger[] eL = Ints(e[L]);
                if (eL.Any(x => x.IsZero == false)) {
                    BigInteger[] d = Normalize(eL);
                    Vector3d dd; PolyhedralEnvelope.unit(ed[L], out dd);
                    Vector3d axis = Math.Abs(dd.x) <= Math.Abs(dd.y) && Math.Abs(dd.x) <= Math.Abs(dd.z) ? Vector3d.AxisX
                        : Math.Abs(dd.y) <= Math.Abs(dd.z) ? Vector3d.AxisY : Vector3d.AxisZ;
                    BigInteger[] ax = Fixed(axis);
                    BigInteger[] p1 = Normalize(CrossFixed(d, ax));
                    BigInteger[] p2 = Normalize(CrossFixed(d, p1));
                    r.Add((d, 6 * U)); r.Add((d.Select(x => -x).ToArray(), 6 * U));
                    r.Add((p1, 19 * U)); r.Add((p1.Select(x => -x).ToArray(), 19 * U));
                    r.Add((p2, 60 * U)); r.Add((p2.Select(x => -x).ToArray(), 60 * U));
                } else {
                    foreach (Vector3d ax in new[] { Vector3d.AxisX, Vector3d.AxisY, Vector3d.AxisZ }) {
                        r.Add((Fixed(ax), 0)); r.Add((Fixed(-ax), 0));
                    }
                }
            }
            return r;
        }

        // ------------------------------------------------------------ test triangles

        static IEnumerable<Vector3d[]> TestTriangles(int seed)
        {
            var rand = new Random(seed);
            Func<double> g = () => rand.NextDouble() * 2 - 1;
            Func<Vector3d> pt = () => new Vector3d(g(), g(), g());
            for (int i = 0; i < 40; ++i) yield return new[] { pt(), pt(), pt() };
            // right angles (a cap is required there), nearly right, obtuse, equilateral
            yield return new[] { Vector3d.Zero, Vector3d.AxisX, Vector3d.AxisY };
            yield return new[] { Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(1e-17, 1, 0) };
            yield return new[] { Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(-1e-17, 1, 0) };
            yield return new[] { Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(-0.9, 0.1, 0) };
            yield return new[] { Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0.5, Math.Sqrt(0.75), 0) };
            // slivers: nearly collinear, a tiny edge
            for (int i = 0; i < 10; ++i) {
                Vector3d a = pt(), b = pt();
                double t = rand.NextDouble();
                Vector3d c = a + t * (b - a) + Math.Pow(10, -3 - 2 * i) * pt();
                yield return new[] { a, b, c };
                yield return new[] { a, a + Math.Pow(10, -3 - 2 * i) * pt(), b };
            }
            // degenerate: exactly collinear (dyadic), two equal vertices, a point
            yield return new[] { Vector3d.Zero, new Vector3d(1, 2, 3), new Vector3d(0.5, 1, 1.5) };
            yield return new[] { new Vector3d(0.25, -1, 3), new Vector3d(0.25, -1, 3), new Vector3d(2, 0.5, 1) };
            yield return new[] { new Vector3d(0.25, -1, 3), new Vector3d(0.25, -1, 3), new Vector3d(0.25, -1, 3) };
            yield return new[] { new Vector3d(1, 1, 1), new Vector3d(3, 3, 3), new Vector3d(2, 2, 2) };
        }

        static IEnumerable<(Vector3d[] t, double eps)> TestCases()
        {
            int seed = 0;
            // (2^-560, 2^-900: edges whose squares underflow)
            foreach (double scale in new[] { 1.0, 1.0 / 1024, 1e-150, 1e150, Math.Pow(2, -560), Math.Pow(2, -900) })
                foreach (Vector3d off in new[] { Vector3d.Zero, new Vector3d(632117.25, 5712043.5, 113.75) })
                    foreach (double eps in new[] { 1e-3, 0.3, 50 }) {
                        if (off != Vector3d.Zero && scale != 1) continue;
                        foreach (Vector3d[] t in TestTriangles(seed++))
                            yield return (t.Select(p => scale * p + off).ToArray(), eps * scale);
                    }
        }

        static PolyhedralEnvelope.Builder Build(Vector3d[] t, double eps, out Vector3d[] pts, out int nf, out EnvelopeStatus st)
        {
            var b = new PolyhedralEnvelope.Builder(eps, t[0], t[1], t[2]);
            b.Log = new List<PolyhedralEnvelope.Builder.Facet>();
            pts = new Vector3d[PolyhedralEnvelope.MaxFacets * 3];
            st = b.Build(pts, 0, out nf);
            return b;
        }

        /// <summary>
        /// Every quantity of the proof (ENVELOPE.md 4.4) checked a posteriori: delta &lt;= eps / sqrt 3, rho and R are
        /// upper bounds, each direction within its derived theta of the exact ideal direction (high precision), the
        /// logged mu a true bound of the points' plane residuals (exact), Lambda over the ball, and the final offset
        /// inequality s &lt;= h_T(m) + delta - theta (R + rho) - Lambda mu exactly. The triangle strictly inside.
        /// </summary>
        [Fact]
        public void Polyhedron_BoundsHold_APosteriori()
        {
            int ready = 0, cases = 0;
            foreach ((Vector3d[] t, double eps) in TestCases()) {
                cases++;
                var b = Build(t, eps, out Vector3d[] pts, out int nf, out EnvelopeStatus st);
                if (st != EnvelopeStatus.Ready) {
                    // only for an epsilon tiny against the coordinates (far from the origin)
                    Assert.True(eps < 1e-6 * t.Max(p => p.MaxAbs), $"{st} for eps {eps}, {t[0]} {t[1]} {t[2]}");
                    continue;
                }
                ready++;
                // delta <= eps / sqrt 3, rho >= |v_k - v0|, R >= rho + 2 eps
                Assert.True(Dy.Compare(Dy.Of(3) * Dy.Of(b.delta) * Dy.Of(b.delta), Dy.Of(eps) * Dy.Of(eps)) <= 0);
                foreach (Vector3d q in t) {
                    Dy[] d = Sub(D(q), D(t[0]));
                    Assert.True(Dy.Compare(Dot(d, d), Dy.Of(b.rho) * Dy.Of(b.rho)) <= 0);
                }
                Assert.True(Dy.Compare(Dy.Of(b.rho) + Dy.Of(2) * Dy.Of(eps), Dy.Of(b.R)) <= 0);

                var ideal = IdealDirections(t[0], t[1], t[2]);
                Assert.Equal(ideal.Count, nf);
                Assert.Equal(nf, b.Log.Count);
                for (int f = 0; f < nf; ++f) {
                    var log = b.Log[f];
                    Assert.True(Within(log.M, ideal[f].m, ideal[f].theta + 1e-30), $"facet {f}: direction beyond theta {ideal[f].theta / U} u");
                    Vector3d q0 = pts[3 * f], q1 = pts[3 * f + 1], q2 = pts[3 * f + 2];
                    Dy[] m = D(log.M);
                    Dy s = Dy.Of(log.S);
                    // mu: a true bound of |m . q_k - s|
                    Dy mu = Dy.Of(0);
                    foreach (Vector3d q in new[] { q0, q1, q2 }) {
                        Dy r = Dot(m, D(q)) - s;
                        if (r.Sign < 0) r = -r;
                        if (Dy.Compare(r, mu) > 0) mu = r;
                    }
                    Assert.True(Dy.Compare(mu, Dy.Of(log.Mu)) <= 0, $"facet {f}: mu bound");
                    // the offset inequality, exactly, with the true mu
                    Dy h = t.Select(q => Dot(m, D(q))).Aggregate((x, y) => Dy.Compare(x, y) >= 0 ? x : y);
                    Dy rhs = h + Dy.Of(b.delta) - Dy.Of(log.Theta) * (Dy.Of(b.R) + Dy.Of(b.rho)) - Dy.Of(2) * mu;
                    Assert.True(Dy.Compare(s, rhs) <= 0, $"facet {f}: offset inequality");
                    // Lambda over the ball B(v0, R): sum |lambda_k| on the projected triangle
                    Assert.True(LambdaMax(log.M, q0, q1, q2, t[0], b.R) <= 1.8, $"facet {f}: Lambda");
                    // the facet keeps at least 0.9 delta
                    Assert.True(log.Margin <= b.delta / 10);
                    // the triangle strictly inside
                    foreach (Vector3d q in t) Assert.True(Det(q0, q1, q2, q).Sign < 0);
                }
            }
            Assert.True(ready > 0.9 * cases, $"{ready} of {cases} ready");
        }

        // max over the ball B(c, R) of sum_k |lambda_k(x)|, lambda the barycentric coordinates of the projection of x
        // along m onto the plane of q0, q1, q2 (double; the value is far from the bound 2)
        static double LambdaMax(Vector3d m, Vector3d q0, Vector3d q1, Vector3d q2, Vector3d c, double R)
        {
            // (scale free: relative to q0, in units of R)
            q1 = (q1 - q0) / R; q2 = (q2 - q0) / R; c = (c - q0) / R; q0 = Vector3d.Zero; R = 1;
            Vector3d mu = m.Normalized;
            Vector3d a = (q1 - q0); a -= a.Dot(mu) * mu; a.Normalize();
            Vector3d b = mu.Cross(a);
            Func<Vector3d, Vector2d> pr = x => new Vector2d((x - q0).Dot(a), (x - q0).Dot(b));
            Vector2d p1 = pr(q1), p2 = pr(q2), pc = pr(c);
            double det = p1.x * p2.y - p1.y * p2.x;
            // lambda1 = (x p2.y - y p2.x) / det, lambda2 = (p1.x y - p1.y x) / det, lambda0 = 1 - lambda1 - lambda2
            Vector2d g1 = new Vector2d(p2.y, -p2.x) / det, g2 = new Vector2d(-p1.y, p1.x) / det, g0 = -(g1 + g2);
            double max = 0;
            const int K = 3600;
            for (int k = 0; k < K; ++k) {
                double phi = 2 * Math.PI * k / K;
                Vector2d x = pc + R * new Vector2d(Math.Cos(phi), Math.Sin(phi));
                double l1 = g1.Dot(x), l2 = g2.Dot(x), l0 = 1 - l1 - l2;
                max = Math.Max(max, Math.Abs(l0) + Math.Abs(l1) + Math.Abs(l2));
            }
            // between samples the value grows by at most R (2 pi / K) times the gradients' lengths
            return max + R * (2 * Math.PI / K) * (g0.Length + g1.Length + g2.Length);
        }

        /// <summary>
        /// The vertices of each polyhedron (triple intersections of its planes in double that satisfy all of them) are
        /// within epsilon of the triangle (the guarantee, up to the double rounding of the check), and the polyhedron is
        /// not much smaller than the paper's (some vertex beyond 0.85 epsilon for a non-degenerate triangle).
        /// </summary>
        [Fact]
        public void Polyhedron_VerticesWithinEpsilon()
        {
            int tested = 0;
            foreach ((Vector3d[] t, double eps) in TestCases()) {
                // in units of eps relative to v0 (any scale); the double check needs coordinates within 1e6 eps
                if (t.Max(p => p.MaxAbs) > 1e6 * eps) continue;
                Build(t, eps, out Vector3d[] pts, out int nf, out EnvelopeStatus st);
                Assert.Equal(EnvelopeStatus.Ready, st);
                tested++;
                Func<Vector3d, Vector3d> rel = x => (x - t[0]) / eps;
                var planes = new List<(Vector3d n, double d)>();
                for (int f = 0; f < nf; ++f) {
                    Vector3d q0 = rel(pts[3 * f]), q1 = rel(pts[3 * f + 1]), q2 = rel(pts[3 * f + 2]);
                    Vector3d n = (q1 - q0).Cross(q2 - q0).Normalized;
                    planes.Add((n, n.Dot(q0)));
                }
                double maxd = 0;
                var tri = new Triangle3d(rel(t[0]), rel(t[1]), rel(t[2]));
                for (int i = 0; i < nf; ++i) for (int j = i + 1; j < nf; ++j) for (int k = j + 1; k < nf; ++k) {
                    var M = new Matrix3d(planes[i].n, planes[j].n, planes[k].n, true);
                    if (Math.Abs(M.Determinant) < 1e-9) continue;
                    Vector3d x = M.Inverse() * new Vector3d(planes[i].d, planes[j].d, planes[k].d);
                    if (planes.All(p => p.n.Dot(x) - p.d <= 1e-7)) {
                        double d = Math.Sqrt(new DistPoint3Triangle3(x, tri).GetSquared());
                        Assert.True(d <= 1 + 1e-6, $"vertex at {d} eps, {t[0]} {t[1]} {t[2]}");
                        maxd = Math.Max(maxd, d);
                    }
                }
                Assert.True(maxd >= 0.85, $"largest vertex distance {maxd} eps, {t[0]} {t[1]} {t[2]}");
            }
            Assert.True(tested > 500, $"{tested} cases");
        }

        [Fact]
        public void Status_Cases()
        {
            DMesh3 m = Soup(new[] { new[] { Vector3d.Zero, Vector3d.AxisX, Vector3d.AxisY } });
            Assert.Equal(EnvelopeStatus.InvalidEpsilon, new PolyhedralEnvelope(m, 0).Status);
            Assert.Equal(EnvelopeStatus.InvalidEpsilon, new PolyhedralEnvelope(m, double.NaN).Status);
            Assert.Equal(EnvelopeStatus.InvalidEpsilon, new PolyhedralEnvelope(m, double.PositiveInfinity).Status);
            Assert.Equal(EnvelopeStatus.Empty, new PolyhedralEnvelope(new DMesh3(), 1).Status);
            Assert.Equal(EnvelopeStatus.TooThin, new PolyhedralEnvelope(m, 1e-290).Status);
            Assert.Equal(EnvelopeStatus.TooThin, new PolyhedralEnvelope(m, 1e-15).Status);
            Assert.Equal(EnvelopeStatus.Ready, new PolyhedralEnvelope(m, 1e-11).Status);
            Assert.Equal(EnvelopeStatus.OutOfRange, new PolyhedralEnvelope(Soup(new[] { new[] {
                new Vector3d(-1e308, 0, 0), new Vector3d(1e308, 0, 0), Vector3d.AxisY } }), 1).Status);
            var env = new PolyhedralEnvelope(m, 1e-15);
            Assert.False(env.Contains(Vector3d.Zero));
            Assert.False(env.ContainsSegment(Vector3d.Zero, Vector3d.AxisX));
        }

        // ------------------------------------------------------------ queries against oracles

        static DMesh3 Soup(IEnumerable<Vector3d[]> tris)
        {
            var m = new DMesh3();
            foreach (Vector3d[] t in tris) {
                int a = m.AppendVertex(t[0]), b = m.AppendVertex(t[1]), c = m.AppendVertex(t[2]);
                m.AppendTriangle(a, b, c);
            }
            return m;
        }

        static DMesh3 Sphere(int n) => new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = n }.Generate().MakeDMesh();

        static bool OracleInside(PolyhedralEnvelope env, int p, Vector3d x)
        {
            for (int f = 0; f < env.FacetCount(p); ++f) {
                env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                if (Det(q0, q1, q2, x).Sign >= 0) return false;
            }
            return true;
        }

        static bool OracleContains(PolyhedralEnvelope env, Vector3d x)
        {
            for (int p = 0; p < env.PolyhedronCount; ++p) if (OracleInside(env, p, x)) return true;
            return false;
        }

        // a rational n / d, d > 0
        struct Q
        {
            public BigInteger N, D;
            public static int Cmp(Q a, Q b) => (a.N * b.D).CompareTo(b.N * a.D);
            public static readonly Q Zero = new Q() { N = 0, D = 1 }, One = new Q() { N = 1, D = 1 };
        }

        static BigInteger[] AlignPair(Dy a, Dy b)
        {
            int e = Math.Min(a.M.IsZero ? int.MaxValue : a.E, b.M.IsZero ? int.MaxValue : b.E);
            if (e == int.MaxValue) e = 0;
            return new[] { a.M.IsZero ? 0 : a.M << (a.E - e), b.M.IsZero ? 0 : b.M << (b.E - e) };
        }

        // the open interval (relative to [0, 1]) of t with every facet function f0 + t (f1 - f0) < 0, or null
        static (Q lo, bool loOpen, Q hi, bool hiOpen)? IntervalOf(IEnumerable<(BigInteger f0, BigInteger f1)> fs)
        {
            Q lo = Q.Zero, hi = Q.One;
            bool loOpen = false, hiOpen = false;
            foreach ((BigInteger f0, BigInteger f1) in fs) {
                if (f0.Sign < 0 && f1.Sign < 0) continue;
                if (f0.Sign >= 0 && f1.Sign >= 0) return null;
                var tau = new Q() { N = f0, D = f0 - f1 };
                if (tau.D.Sign < 0) { tau.N = -tau.N; tau.D = -tau.D; }
                if (f0.Sign < 0) {      // t < tau
                    int c = Q.Cmp(tau, hi);
                    if (c < 0 || (c == 0 && hiOpen == false)) { hi = tau; hiOpen = true; }
                } else {                // t > tau
                    int c = Q.Cmp(tau, lo);
                    if (c > 0 || (c == 0 && loOpen == false)) { lo = tau; loOpen = true; }
                }
            }
            int k = Q.Cmp(lo, hi);
            if (k > 0 || (k == 0 && (loOpen || hiOpen))) return null;
            return (lo, loOpen, hi, hiOpen);
        }

        // the interval of polyhedron p on the segment a + t (b - a): the determinant is affine along it
        static (Q lo, bool loOpen, Q hi, bool hiOpen)? Interval(PolyhedralEnvelope env, int p, Vector3d a, Vector3d b)
        {
            var fs = new List<(BigInteger, BigInteger)>();
            for (int f = 0; f < env.FacetCount(p); ++f) {
                env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                BigInteger[] F = AlignPair(Det(q0, q1, q2, a), Det(q0, q1, q2, b));
                fs.Add((F[0], F[1]));
            }
            return IntervalOf(fs);
        }

        // is [0, 1] covered by the intervals? (they are relatively open in [0, 1]: a sweep)
        static bool Covers(List<(Q lo, bool loOpen, Q hi, bool hiOpen)> iv)
        {
            Q cur = Q.Zero;
            while (true) {
                bool found = false;
                Q best = cur; bool bestOpen = true;
                foreach (var i in iv) {
                    int cl = Q.Cmp(i.lo, cur), ch = Q.Cmp(cur, i.hi);
                    bool containsCur = (cl < 0 || (cl == 0 && i.loOpen == false)) && (ch < 0 || (ch == 0 && i.hiOpen == false));
                    if (containsCur == false) continue;
                    int c = Q.Cmp(i.hi, best);
                    if (found == false || c > 0 || (c == 0 && i.hiOpen == false)) { best = i.hi; bestOpen = i.hiOpen; found = true; }
                }
                if (found == false) return false;
                if (bestOpen == false) return true;     // closed at 1
                cur = best;
            }
        }

        static bool OracleSegment(PolyhedralEnvelope env, Vector3d a, Vector3d b, bool preFilter = true)
        {
            var iv = new List<(Q lo, bool loOpen, Q hi, bool hiOpen)>();
            foreach (int p in NearPolyhedra(env, preFilter, a, b)) {
                var i = Interval(env, p, a, b);
                if (i != null) iv.Add(i.Value);
            }
            return Covers(iv);
        }

        // ---- the triangle oracle: in the parameters x = a + u (b - a) + v (c - a), each facet is an affine function
        // A u + B v + C (exact integers), the polyhedron's part of the triangle the open polygon where all are < 0. The
        // triangle is covered iff (1) clipping by area leaves nothing (MeshEnvelope's method on these polygons) and
        // (2) every trace segment of a facet line in the triangle and every edge is covered (1D sweeps): an uncovered
        // point off all trace lines would lie in an uncovered open cell, of positive area.

        static BigInteger[] Align3(Dy a, Dy b, Dy c)
        {
            var v = new[] { a, b, c };
            int e = v.Where(d => d.M.IsZero == false).Select(d => d.E).DefaultIfEmpty(0).Min();
            return v.Select(d => d.M.IsZero ? BigInteger.Zero : d.M << (d.E - e)).ToArray();
        }

        // per polyhedron its facet functions (A, B, C): f(u, v) = A u + B v + C, the sign of the determinant
        // The oracles work on the polyhedra whose box meets the box of the query only. Polyhedron p belongs to the p-th triangle of the
        // mesh and every point of it is within epsilon of that triangle (the library's proven bound, ENVELOPE.md 4.4, tested in
        // Polyhedron_VerticesWithinEpsilon): it lies in the triangle's box grown by 1.01 epsilon. A polyhedron whose box is disjoint
        // from the query's cannot meet the query, so its open part of the query is empty and it adds nothing to the covering. (The
        // oracle looped over all polyhedra for every query, quadratic in the triangle count and 217 s on the 300-triangle sphere.
        // QueryOracle_PreFilterChangesNoVerdict compares with the unfiltered oracle and checks which triangle each polyhedron is
        // the polyhedron of.)
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PolyhedralEnvelope, Vector3d[][]> PolyhedronBoxes =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PolyhedralEnvelope, Vector3d[][]>();

        static Vector3d[][] BoxesOf(PolyhedralEnvelope env) => PolyhedronBoxes.GetValue(env, e => {
            var boxes = new Vector3d[e.PolyhedronCount][];
            int p = 0;
            foreach (int t in e.Mesh.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                e.Mesh.GetTriVertices(t, ref a, ref b, ref c);
                double g = 1.01 * e.Epsilon;
                var lo = new Vector3d(Math.Min(a.x, Math.Min(b.x, c.x)) - g, Math.Min(a.y, Math.Min(b.y, c.y)) - g, Math.Min(a.z, Math.Min(b.z, c.z)) - g);
                var hi = new Vector3d(Math.Max(a.x, Math.Max(b.x, c.x)) + g, Math.Max(a.y, Math.Max(b.y, c.y)) + g, Math.Max(a.z, Math.Max(b.z, c.z)) + g);
                boxes[p++] = new[] { lo, hi };
            }
            return boxes;
        });

        static IEnumerable<int> NearPolyhedra(PolyhedralEnvelope env, bool preFilter, params Vector3d[] query)
        {
            var boxes = BoxesOf(env);
            for (int p = 0; p < env.PolyhedronCount; ++p) {
                bool meets = true;
                if (preFilter)
                    for (int k = 0; k < 3 && meets; ++k)
                        meets = query.Max(q => q[k]) >= boxes[p][0][k] && query.Min(q => q[k]) <= boxes[p][1][k];
                if (meets) yield return p;
            }
        }

        static List<List<BigInteger[]>> FacetFunctions(PolyhedralEnvelope env, Vector3d a, Vector3d b, Vector3d c, bool preFilter = true)
        {
            var r = new List<List<BigInteger[]>>();
            foreach (int p in NearPolyhedra(env, preFilter, a, b, c)) {
                var fs = new List<BigInteger[]>();
                for (int f = 0; f < env.FacetCount(p); ++f) {
                    env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                    Dy fa = Det(q0, q1, q2, a), fb = Det(q0, q1, q2, b), fc = Det(q0, q1, q2, c);
                    BigInteger[] F = Align3(fb - fa, fc - fa, fa);
                    fs.Add(F);
                }
                r.Add(fs);
            }
            return r;
        }

        static void Meet(BigInteger[] l1, BigInteger[] l2, out BigInteger X, out BigInteger Y, out BigInteger W)
        {
            // lines A u + B v <= C as (A, B, C): the intersection (X / W, Y / W), W >= 0
            W = l1[0] * l2[1] - l2[0] * l1[1];
            X = l1[2] * l2[1] - l2[2] * l1[1];
            Y = l1[0] * l2[2] - l2[0] * l1[2];
            if (W.Sign < 0) { W = -W; X = -X; Y = -Y; }
        }

        // MeshEnvelope's clip: the part of a convex polygon (CCW lines A u + B v <= C) with h; null if of zero area
        static List<BigInteger[]> Clip(List<BigInteger[]> poly, BigInteger[] h)
        {
            int n = poly.Count;
            var F = new int[n];
            bool anyNeg = false, anyPos = false;
            for (int i = 0; i < n; ++i) {
                Meet(poly[(i + n - 1) % n], poly[i], out BigInteger X, out BigInteger Y, out BigInteger W);
                F[i] = (h[0] * X + h[1] * Y - h[2] * W).Sign;
                if (F[i] < 0) anyNeg = true;
                if (F[i] > 0) anyPos = true;
            }
            if (anyPos == false) return poly;
            if (anyNeg == false) return null;
            int start = 0;
            while (F[start] >= 0) start++;
            var res = new List<BigInteger[]>(n + 1);
            bool pending = false, inserted = false;
            for (int k = 0; k < n; ++k) {
                int i = (start + k) % n;
                bool kept = F[i] < 0 || F[(i + 1) % n] < 0;
                if (kept) {
                    if (pending && inserted == false) { res.Add(h); inserted = true; }
                    res.Add(poly[i]);
                }
                if (F[(i + 1) % n] > 0) pending = true;
            }
            if (pending && inserted == false) res.Add(h);
            return res;
        }

        static bool AreaCovered(List<List<BigInteger[]>> polys)
        {
            var tri = new List<BigInteger[]> { new BigInteger[] { 0, -1, 0 }, new BigInteger[] { 1, 1, 1 }, new BigInteger[] { -1, 0, 0 } };
            var pieces = new List<List<BigInteger[]>> { tri };
            foreach (var fs in polys) {
                // f < 0: A u + B v < -C
                var lines = new List<BigInteger[]>();
                bool empty = false;
                foreach (BigInteger[] F in fs) {
                    if (F[0].IsZero && F[1].IsZero) { if (F[2].Sign >= 0) empty = true; continue; }
                    lines.Add(new[] { F[0], F[1], -F[2] });
                }
                if (empty) continue;
                var next = new List<List<BigInteger[]>>();
                foreach (var piece in pieces) {
                    // a piece the polygon does not reach stays whole (no vertex strictly inside one of its lines)
                    if (lines.Any(h => Enumerable.Range(0, piece.Count).All(i => {
                            Meet(piece[(i + piece.Count - 1) % piece.Count], piece[i], out BigInteger X, out BigInteger Y, out BigInteger W);
                            return (h[0] * X + h[1] * Y - h[2] * W).Sign >= 0; }))) { next.Add(piece); continue; }
                    List<BigInteger[]> cur = piece;
                    foreach (BigInteger[] h in lines) {
                        var outside = Clip(cur, new[] { -h[0], -h[1], -h[2] });
                        if (outside != null) next.Add(outside);
                        cur = Clip(cur, h);
                        if (cur == null) break;
                    }
                }
                pieces = next;
                if (pieces.Count == 0) return true;
            }
            return false;
        }

        // the segment between two homogeneous points of the plane (X, Y, W), W > 0, covered by the open polygons?
        static bool SegmentCovered(List<List<BigInteger[]>> polys, (BigInteger X, BigInteger Y, BigInteger W) P0, (BigInteger X, BigInteger Y, BigInteger W) P1)
        {
            var iv = new List<(Q lo, bool loOpen, Q hi, bool hiOpen)>();
            foreach (var fs in polys) {
                // f along the segment, times W0 W1 > 0: g(t) = (1 - t) f(P0) W0 W1 + t f(P1) W0 W1
                var i = IntervalOf(fs.Select(F => ((F[0] * P0.X + F[1] * P0.Y + F[2] * P0.W) * P1.W, (F[0] * P1.X + F[1] * P1.Y + F[2] * P1.W) * P0.W)));
                if (i != null) iv.Add(i.Value);
            }
            return Covers(iv);
        }

        static bool OracleTriangle(PolyhedralEnvelope env, Vector3d a, Vector3d b, Vector3d c, bool preFilter = true)
        {
            Dy[] N = Cross(Sub(D(b), D(a)), Sub(D(c), D(a)));
            if (N.All(d => d.M.IsZero)) return OracleSegment(env, a, b, preFilter) && OracleSegment(env, b, c, preFilter) && OracleSegment(env, c, a, preFilter);
            var polys = FacetFunctions(env, a, b, c, preFilter);
            if (AreaCovered(polys) == false) return false;
            var corners = new[] { (BigInteger.Zero, BigInteger.Zero, BigInteger.One), (BigInteger.One, BigInteger.Zero, BigInteger.One), (BigInteger.Zero, BigInteger.One, BigInteger.One) };
            for (int k = 0; k < 3; ++k) if (SegmentCovered(polys, corners[k], corners[(k + 1) % 3]) == false) return false;
            // the trace of every facet line in the triangle: its points on the closed triangle's edges, the extreme two
            var edges = new[] { new BigInteger[] { 1, 0, 0 }, new BigInteger[] { 0, 1, 0 }, new BigInteger[] { 1, 1, 1 } };    // u = 0, v = 0, u + v = 1
            foreach (var fs in polys)
                foreach (BigInteger[] F in fs) {
                    if (F[0].IsZero && F[1].IsZero) continue;
                    var line = new[] { F[0], F[1], -F[2] };     // A u + B v = -C
                    var pts = new List<(BigInteger X, BigInteger Y, BigInteger W)>();
                    foreach (var e in edges) {
                        Meet(line, e, out BigInteger X, out BigInteger Y, out BigInteger W);
                        if (W.IsZero) continue;
                        if (X.Sign >= 0 && Y.Sign >= 0 && X + Y <= W) pts.Add((X, Y, W));
                    }
                    if (pts.Count < 2) continue;    // misses the triangle or touches a corner (covered by the edges)
                    // extremes along the line's direction (B, -A)
                    Func<(BigInteger X, BigInteger Y, BigInteger W), (BigInteger X, BigInteger Y, BigInteger W), int> cmp =
                        (p, q) => ((F[1] * p.X - F[0] * p.Y) * q.W).CompareTo((F[1] * q.X - F[0] * q.Y) * p.W);
                    var lo = pts[0]; var hi = pts[0];
                    foreach (var q in pts) { if (cmp(q, lo) < 0) lo = q; if (cmp(q, hi) > 0) hi = q; }
                    if (cmp(lo, hi) == 0) continue;
                    if (SegmentCovered(polys, lo, hi) == false) return false;
                }
            return true;
        }

        static IEnumerable<(DMesh3 mesh, double eps)> QueryMeshes()
        {
            yield return (Sphere(4), 0.05);
            yield return (Sphere(6), 0.02);
            var rand = new Random(7);
            Func<double> g = () => rand.NextDouble() * 2 - 1;
            var tris = new List<Vector3d[]>();
            for (int i = 0; i < 12; ++i) {
                var c = new Vector3d(g(), g(), g()) * 0.5;
                tris.Add(new[] { c, c + 0.4 * new Vector3d(g(), g(), g()), c + 0.4 * new Vector3d(g(), g(), g()) });
            }
            // a degenerate segment and a point triangle in the soup
            tris.Add(new[] { new Vector3d(0.1, 0.2, 0.3), new Vector3d(0.5, 0.2, 0.3), new Vector3d(0.3, 0.2, 0.3) });
            tris.Add(new[] { new Vector3d(-0.5, 0.25, 0), new Vector3d(-0.5, 0.25, 0), new Vector3d(-0.5, 0.25, 0) });
            yield return (Soup(tris), 0.04);
        }

        static IEnumerable<Vector3d> QueryPoints(PolyhedralEnvelope env, Random rand)
        {
            DMesh3 m = env.Mesh;
            Func<double> g = () => rand.NextDouble() * 2 - 1;
            double eps = env.Epsilon;
            foreach (int v in m.VertexIndices()) yield return m.GetVertex(v);
            foreach (int t in m.TriangleIndices()) {
                Vector3d c = m.GetTriCentroid(t);
                yield return c;
                for (int k = 0; k < 3; ++k) yield return c + eps * new Vector3d(g(), g(), g());
            }
            // the facets' own points and points near facets (on the boundary or across it)
            for (int p = 0; p < env.PolyhedronCount; p += 3)
                for (int f = 0; f < env.FacetCount(p); ++f) {
                    env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                    yield return q0;
                    yield return q0 + 1e-14 * new Vector3d(g(), g(), g());
                }
        }

        [Trait("Category", "Slow")]
        [Fact]
        public void Contains_MatchesOracle()
        {
            var rand = new Random(3);
            foreach ((DMesh3 mesh, double eps) in QueryMeshes()) {
                var env = new PolyhedralEnvelope(mesh, eps);
                Assert.Equal(EnvelopeStatus.Ready, env.Status);
                int inside = 0, n = 0;
                foreach (Vector3d x in QueryPoints(env, rand)) {
                    bool r = env.Contains(x);
                    Assert.Equal(OracleContains(env, x), r);
                    if (r) inside++;
                    n++;
                }
                Assert.True(inside > n / 4 && inside < n, $"{inside} of {n} inside");
                foreach (int v in mesh.VertexIndices()) Assert.True(env.Contains(mesh.GetVertex(v)));
            }
        }

        static IEnumerable<(Vector3d a, Vector3d b)> QuerySegments(PolyhedralEnvelope env, Random rand)
        {
            DMesh3 m = env.Mesh;
            Func<double> g = () => rand.NextDouble() * 2 - 1;
            double eps = env.Epsilon;
            var tids = m.TriangleIndices().ToList();
            foreach (int t in tids) {
                Index3i tv = m.GetTriangle(t);
                Vector3d a = m.GetVertex(tv.a), b = m.GetVertex(tv.b), c = m.GetVertex(tv.c);
                yield return (a, b);                                    // mesh edges
                yield return ((a + b) / 2, c);
                yield return (a + eps * new Vector3d(g(), g(), g()), c + eps * new Vector3d(g(), g(), g()));
            }
            for (int i = 0; i < 60; ++i) {                              // across several triangles
                int t0 = tids[rand.Next(tids.Count)], t1 = tids[rand.Next(tids.Count)];
                Vector3d a = m.GetTriCentroid(t0), b = m.GetTriCentroid(t1);
                if ((a - b).Length < 0.8) yield return (a, b);
                yield return (a, a + 0.1 * new Vector3d(g(), g(), g()));
            }
            // segments in a facet plane and from a facet point (exact boundary cases)
            for (int p = 0; p < env.PolyhedronCount; p += 5)
                for (int f = 0; f < env.FacetCount(p); f += 2) {
                    env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                    Vector3d c = env.Mesh.GetTriCentroid(tids[p]);
                    yield return (q0, c);
                    yield return (q0, q0 + (q1 - q0) * 1e-3);
                }
            // a point segment
            yield return (m.GetTriCentroid(tids[0]), m.GetTriCentroid(tids[0]));
        }

        // The oracle tests below run one query mesh per test class (they are the longest of the suite, the meshes are independent, and
        // xUnit runs the classes in parallel but the tests of one class one after another). The
        // queries of all meshes come from one Random: a test generates the queries of the meshes before its own without judging them, so
        // that each mesh sees exactly the queries it saw in the loop over all of them (QueryMeshes_AreCoveredByTheOracleTests).
        /// <summary> the pre-filter of the oracles drops polyhedra whose box misses the query: the verdicts are those of the unfiltered oracle </summary>
        // Slow: the unfiltered exact oracle on the sphere: 2.0 s alone, 5.8 s in the loaded full run; every 12th query already (#1928)
        [Trait("Category", "Slow")]
        [Fact]
        public void QueryOracle_PreFilterChangesNoVerdict()
        {
            (DMesh3 mesh, double eps) = QueryMeshes().First();            // Sphere(4): the unfiltered oracle takes seconds here
            var env = new PolyhedralEnvelope(mesh, eps);
            // polyhedron p is the polyhedron of the p-th triangle: its vertices are strictly inside it (checked exactly at build)
            int pi = 0;
            foreach (int t in mesh.TriangleIndices()) {
                Index3i tv = mesh.GetTriangle(t);
                foreach (int v in new[] { tv.a, tv.b, tv.c }) Assert.True(OracleInside(env, pi, mesh.GetVertex(v)), $"polyhedron {pi}");
                pi++;
            }
            Assert.Equal(env.PolyhedronCount, pi);
            // every 12th query (every 6th before: the unfiltered oracle is most of the 3 s, #1773)
            int n = 0, yes = 0;
            foreach (var (a, b, c) in QueryTriangles(env, new Random(13)).Where((q, i) => i % 12 == 0)) {
                bool r = OracleTriangle(env, a, b, c, true);
                Assert.True(r == OracleTriangle(env, a, b, c, false), $"triangle {a} {b} {c}");
                if (r) yes++;
                n++;
            }
            Assert.True(yes > n / 5 && yes < n, $"{yes} of {n}");
            foreach (var (a, b) in QuerySegments(env, new Random(5)).Where((q, i) => i % 12 == 0))
                Assert.True(OracleSegment(env, a, b, true) == OracleSegment(env, a, b, false), $"segment {a} {b}");
        }

        [Fact]
        public void QueryMeshes_AreCoveredByTheOracleTests()
        {
            Assert.Equal(3, QueryMeshes().Count());      // the per-mesh classes below
        }

        public class ContainsSegmentMesh0 { [Fact] public void ContainsSegment_MatchesIntervalOracle() => SegmentOracle(0); }

        public class ContainsSegmentMesh1 { [Fact] public void ContainsSegment_MatchesIntervalOracle() => SegmentOracle(1); }

        public class ContainsSegmentMesh2 { [Fact] public void ContainsSegment_MatchesIntervalOracle() => SegmentOracle(2); }

        static void SegmentOracle(int meshIndex)
        {
            var rand = new Random(5);
            int k = 0;
            foreach ((DMesh3 mesh, double eps) in QueryMeshes()) {
                var env = new PolyhedralEnvelope(mesh, eps);
                if (k++ != meshIndex) { foreach (var skipped in QuerySegments(env, rand)) { } continue; }
                int yes = 0, n = 0;
                foreach ((Vector3d a, Vector3d b) in QuerySegments(env, rand)) {
                    bool r = env.ContainsSegment(a, b);
                    Assert.True(OracleSegment(env, a, b) == r, $"segment {a} - {b}: {r}");
                    if (r) { yes++; Assert.True(env.Contains(a) && env.Contains(b)); }
                    n++;
                }
                Assert.True(yes > n / 4 && yes < n, $"{yes} of {n} contained");
                foreach (int t in mesh.TriangleIndices()) {
                    Index3i tv = mesh.GetTriangle(t);
                    Assert.True(env.ContainsSegment(mesh.GetVertex(tv.a), mesh.GetVertex(tv.b)));
                }
            }
        }

        /// <summary>
        /// The guarantee on the queries: every sample point of every accepted segment is within epsilon of the mesh (up
        /// to the double rounding of the distance), at scales 1, 2^-10, 1e-150, 1e150 and at UTM coordinates.
        /// </summary>
        [Trait("Category", "Slow")]
        [Fact]
        public void Guarantee_AcceptedSegmentsWithinEpsilon()
        {
            var sims = new[] { (1.0, Vector3d.Zero), (1.0 / 1024, Vector3d.Zero), (1e-150, Vector3d.Zero), (1e150, Vector3d.Zero),
                               (1.0, new Vector3d(632117.25, 5712043.5, 113.75)) };
            foreach ((DMesh3 mesh0, double eps0) in QueryMeshes())
                foreach ((double sc, Vector3d off) in sims) {
                    DMesh3 mesh = new DMesh3(mesh0);
                    foreach (int v in mesh.VertexIndices()) mesh.SetVertex(v, sc * mesh.GetVertex(v) + off);
                    double eps = sc * eps0;
                    var env = new PolyhedralEnvelope(mesh, eps);
                    Assert.Equal(EnvelopeStatus.Ready, env.Status);
                    double tol = 1e-9 * eps + 16 * U * off.MaxAbs;
                    int accepted = 0;
                    foreach ((Vector3d a, Vector3d b) in QuerySegments(env, new Random(9))) {
                        if (env.ContainsSegment(a, b) == false) continue;
                        accepted++;
                        for (int k = 0; k <= 16; ++k) {
                            Vector3d x = Vector3d.Lerp(a, b, k / 16.0);
                            // the distance to the nearest triangle by brute force, relative to each triangle's first
                            // vertex and in units of eps (no squares of huge or tiny values)
                            double d = double.MaxValue;
                            foreach (int t in mesh.TriangleIndices()) {
                                Triangle3d tri = new Triangle3d();
                                mesh.GetTriVertices(t, ref tri.V0, ref tri.V1, ref tri.V2);
                                Vector3d o = tri.V0;
                                var rt = new Triangle3d((tri.V0 - o) / eps, (tri.V1 - o) / eps, (tri.V2 - o) / eps);
                                d = Math.Min(d, Math.Sqrt(new DistPoint3Triangle3((x - o) / eps, rt).GetSquared()) * eps);
                            }
                            Assert.True(d <= eps + tol, $"scale {sc}: a point of an accepted segment at {d / eps} eps");
                        }
                    }
                    Assert.True(accepted > 20);
                }
        }

        /// <summary>
        /// Segments exactly in a facet plane (the axis-parallel facets of a flat triangle in z = 0, a degenerate segment
        /// and a point triangle; their facet points share the plane coordinate exactly), decided as the oracle does, with
        /// both answers occurring.
        /// </summary>
        [Fact]
        public void ContainsSegment_CoplanarWithFacets()
        {
            var tris = new List<Vector3d[]> {
                new[] { new Vector3d(0, 0, 0), new Vector3d(1, 0, 0), new Vector3d(0, 1, 0) },
                new[] { new Vector3d(0, 0, 0.015625), new Vector3d(1, 0, 0.015625), new Vector3d(0, 1, 0.015625) },
                new[] { new Vector3d(1.25, 0.5, 0), new Vector3d(2, 0.5, 0), new Vector3d(1.5, 0.5, 0) },
                new[] { new Vector3d(-0.5, 0.25, 0), new Vector3d(-0.5, 0.25, 0), new Vector3d(-0.5, 0.25, 0) },
            };
            var env = new PolyhedralEnvelope(Soup(tris), 0.03);
            Assert.Equal(EnvelopeStatus.Ready, env.Status);
            int coplanar = 0, yes = 0, no = 0;
            var rand = new Random(4);
            for (int p = 0; p < env.PolyhedronCount; ++p)
                for (int f = 0; f < env.FacetCount(p); ++f) {
                    env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                    // the axis of the facet's normal, if the three points share one coordinate exactly
                    int ax = -1;
                    for (int k = 0; k < 3; ++k) if (q0[k] == q1[k] && q0[k] == q2[k]) ax = k;
                    if (ax < 0) continue;
                    for (int i = 0; i < 12; ++i) {
                        Vector3d a = env.Mesh.GetTriCentroid(p) + 0.6 * new Vector3d(rand.NextDouble() - 0.5, rand.NextDouble() - 0.5, rand.NextDouble() - 0.5);
                        Vector3d b = a + 0.3 * new Vector3d(rand.NextDouble() - 0.5, rand.NextDouble() - 0.5, rand.NextDouble() - 0.5);
                        a[ax] = q0[ax]; b[ax] = q0[ax];
                        Assert.Equal(0, Det(q0, q1, q2, a).Sign);
                        Assert.Equal(0, Det(q0, q1, q2, b).Sign);
                        bool r = env.ContainsSegment(a, b);
                        Assert.Equal(OracleSegment(env, a, b), r);
                        coplanar++;
                        if (r) yes++; else no++;
                    }
                }
            Assert.True(coplanar >= 100 && yes > 5 && no > 5, $"{coplanar} coplanar, {yes} contained, {no} not");
        }

        /// <summary>
        /// (review) a degenerate triangle (a, a, b) whose edges' squares underflow: the box around the edge, not the axis
        /// cube around the slanted segment (whose corners were 8e6 eps away)
        /// </summary>
        [Fact]
        public void Degenerate_UnderflowingEdges_KeepTheGuarantee()
        {
            Vector3d b = new Vector3d(1e-163, 1e-163, 1e-163);
            var env = new PolyhedralEnvelope(Soup(new[] { new[] { Vector3d.Zero, Vector3d.Zero, b } }), 1e-170);
            Assert.Equal(EnvelopeStatus.Ready, env.Status);
            Assert.False(env.Contains(new Vector3d(1e-163, 0, 0)));
            Assert.True(env.Contains(b / 2));
            Assert.True(env.ContainsSegment(Vector3d.Zero, b));
            Assert.Equal(6, env.FacetCount(0));
        }

        static IEnumerable<(Vector3d a, Vector3d b, Vector3d c)> QueryTriangles(PolyhedralEnvelope env, Random rand)
        {
            DMesh3 m = env.Mesh;
            Func<double> g = () => rand.NextDouble() * 2 - 1;
            double eps = env.Epsilon, delta = eps / Math.Sqrt(3);
            var tids = m.TriangleIndices().ToList();
            foreach (int t in tids) {
                Index3i tv = m.GetTriangle(t);
                Vector3d a = m.GetVertex(tv.a), b = m.GetVertex(tv.b), c = m.GetVertex(tv.c), n = m.GetTriNormal(t);
                yield return (a, b, c);                                                     // the mesh's own
                Vector3d ce = (a + b + c) / 3;
                yield return (ce + 1.6 * (a - ce), ce + 1.6 * (b - ce), ce + 1.6 * (c - ce));      // across neighbours
                double h = (t % 3 == 0 ? 0.5 : t % 3 == 1 ? 0.95 : 1.3) * delta;
                yield return (a + h * n, b + h * n, c + h * n);                             // lifted
                yield return (a + eps * new Vector3d(g(), g(), g()), b + eps * new Vector3d(g(), g(), g()), c);
            }
            for (int i = 0; i < 40; ++i) {                                                  // over several triangles
                Vector3d a = m.GetTriCentroid(tids[rand.Next(tids.Count)]);
                yield return (a, a + 0.25 * new Vector3d(g(), g(), g()), a + 0.25 * new Vector3d(g(), g(), g()));
            }
            // degenerate queries: collinear and a point
            Vector3d p0 = m.GetTriCentroid(tids[0]), p1 = m.GetTriCentroid(tids[1 % tids.Count]);
            yield return (p0, p1, 0.5 * (p0 + p1));
            yield return (p0, p0, p0);
            // in a facet plane: corners from the facet's own points (axis-parallel facets give exact coplanar triangles)
            for (int p = 0; p < env.PolyhedronCount; p += 7)
                for (int f = 0; f < env.FacetCount(p); f += 3) {
                    env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                    yield return (q0, q0 + (q1 - q0) * 0.01, q0 + (q2 - q0) * 0.01);
                }
        }

        // (two shards, as Mesh1's four: 3.0 s alone in one test, #1928)
        public class ContainsTriangleMesh0 {
            [Theory] [InlineData(0)] [InlineData(1)]
            public void ContainsTriangle_MatchesOracle(int shard) => TriangleOracle(0, shard, 2);
        }

        // ~1200 exact BigInteger oracle verdicts on the 300-triangle sphere (7 s in one test; 110 s before the box pre-filter of the oracle):
        // four shards, each takes a quarter of the query triangles and of the mesh triangles
        public class ContainsTriangleMesh1 {
            [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
            public void ContainsTriangle_MatchesOracle(int shard) => TriangleOracle(1, shard, 4);
        }

        public class ContainsTriangleMesh2 { [Fact] public void ContainsTriangle_MatchesOracle() => TriangleOracle(2); }

        // a hash of the index (the query triangles come in periodic groups: every fourth one is a different kind)
        static int ShardOf(int i, int shards) => (int)((((uint)i * 2654435761u) >> 16) % (uint)shards);

        static void TriangleOracle(int meshIndex, int shard = 0, int shards = 1)
        {
            var rand = new Random(13);
            int k = 0;
            foreach ((DMesh3 mesh, double eps) in QueryMeshes()) {
                var env = new PolyhedralEnvelope(mesh, eps);
                if (k++ != meshIndex) { foreach (var skipped in QueryTriangles(env, rand)) { } continue; }
                int yes = 0, n = 0, edgesOnly = 0, qi = 0;
                foreach ((Vector3d a, Vector3d b, Vector3d c) in QueryTriangles(env, rand)) {
                    if (ShardOf(qi++, shards) != shard) continue;
                    bool r = env.ContainsTriangle(a, b, c);
                    Assert.True(OracleTriangle(env, a, b, c) == r, $"triangle {a} {b} {c}: {r}");
                    if (r) yes++;
                    else if (env.ContainsSegment(a, b) && env.ContainsSegment(b, c) && env.ContainsSegment(c, a)) edgesOnly++;
                    n++;
                }
                Assert.True(yes > n / 5 && yes < n, $"{yes} of {n} contained");
                foreach (int t in mesh.TriangleIndices()) {
                    if (ShardOf(t, shards) != shard) continue;
                    Index3i tv = mesh.GetTriangle(t);
                    Assert.True(env.ContainsTriangle(mesh.GetVertex(tv.a), mesh.GetVertex(tv.b), mesh.GetVertex(tv.c)));
                }
            }
        }

        /// <summary>
        /// A hole that only C3 finds: a flat grid with the two triangles of one inner square removed, and query
        /// triangles over the hole whose vertices and edges lie in the covered ring around it.
        /// </summary>
        [Fact]
        public void ContainsTriangle_HoleInsideTheTriangle()
        {
            var tris = new List<Vector3d[]>();
            for (int i = 0; i < 6; ++i)
                for (int j = 0; j < 6; ++j) {
                    if (i == 2 && j == 2) continue;
                    Vector3d p = new Vector3d(i, j, 0);
                    tris.Add(new[] { p, p + Vector3d.AxisX, p + Vector3d.AxisX + Vector3d.AxisY });
                    tris.Add(new[] { p, p + Vector3d.AxisX + Vector3d.AxisY, p + Vector3d.AxisY });
                }
            var env = new PolyhedralEnvelope(Soup(tris), 0.1);
            Assert.Equal(EnvelopeStatus.Ready, env.Status);
            // around the hole [2, 3]^2: vertices and edges in the ring, the hole inside
            var (a, b, c) = (new Vector3d(1.5, 1.5, 0), new Vector3d(4.5, 1.5, 0), new Vector3d(1.5, 4.5, 0));
            Assert.True(env.ContainsSegment(a, b) && env.ContainsSegment(b, c) && env.ContainsSegment(c, a));
            Assert.False(env.ContainsTriangle(a, b, c));
            Assert.False(OracleTriangle(env, a, b, c));
            // lifted by 0.02 and tilted: the same
            Assert.False(env.ContainsTriangle(a + 0.02 * Vector3d.AxisZ, b, c - 0.02 * Vector3d.AxisZ));
            // beside the hole: contained
            Assert.True(env.ContainsTriangle(new Vector3d(3.5, 0.5, 0), new Vector3d(5.5, 0.5, 0), new Vector3d(3.5, 2.5, 0.01)));
            // the hole's own square, slightly smaller: not contained; the whole grid minus the hole row: contained
            Assert.False(env.ContainsTriangle(new Vector3d(2.2, 2.2, 0), new Vector3d(2.8, 2.2, 0), new Vector3d(2.2, 2.8, 0)));
            Assert.True(env.ContainsTriangle(new Vector3d(0.1, 0.1, 0), new Vector3d(5.9, 0.1, 0), new Vector3d(0.1, 1.9, 0)));
        }

        [Fact]
        public void ContainsTriangle_Guarantee_Invariance_Determinism()
        {
            DMesh3 mesh = Sphere(5);
            double eps = 0.03;
            var env = new PolyhedralEnvelope(mesh, eps);
            var tq = QueryTriangles(env, new Random(17)).ToList();
            bool[] r = tq.Select(t => env.ContainsTriangle(t.a, t.b, t.c)).ToArray();
            // the guarantee: sample points of accepted triangles within eps of the mesh
            var spatial = new DMeshAABBTree3(mesh, true);
            for (int i = 0; i < tq.Count; ++i) {
                if (r[i] == false) continue;
                for (int s = 0; s <= 6; ++s)
                    for (int t = 0; s + t <= 6; ++t) {
                        Vector3d x = tq[i].a + (s / 6.0) * (tq[i].b - tq[i].a) + (t / 6.0) * (tq[i].c - tq[i].a);
                        double d = Math.Sqrt(MeshQueries.TriDistanceSqr(mesh, spatial.FindNearestTriangle(x), x));
                        Assert.True(d <= eps * (1 + 1e-9), $"a point of an accepted triangle at {d / eps} eps");
                    }
            }
            // 2^k scales: the same answers. The other similarities: triangles well inside (corners within delta / 4 of
            // the mesh, small against delta: the triangle lies in its corner's polyhedra... checked by a sampled
            // distance bound) are contained, triangles with a corner beyond 1.01 eps are not
            double delta = eps / Math.Sqrt(3);
            var rand = new Random(23);
            var inside = new List<(Vector3d a, Vector3d b, Vector3d c)>();
            foreach (int t in mesh.TriangleIndices()) {
                Index3i tv = mesh.GetTriangle(t);
                Vector3d n = mesh.GetTriNormal(t);
                Vector3d a = mesh.GetVertex(tv.a), b = mesh.GetVertex(tv.b), c = mesh.GetVertex(tv.c);
                double s = 0.25 * delta * (2 * rand.NextDouble() - 1);
                inside.Add((a + s * n, b + s * n, c + s * n));      // the mesh triangle moved along its normal by < delta / 4
            }
            var outside = tq.Where(t => new[] { t.a, t.b, t.c }.Any(x => Math.Sqrt(MeshQueries.TriDistanceSqr(mesh, spatial.FindNearestTriangle(x), x)) > 1.01 * eps)).ToList();
            Assert.True(outside.Count > 10);
            foreach (var t in inside) Assert.True(env.ContainsTriangle(t.a, t.b, t.c));
            foreach (Similarity sim in Similarity.All()) {
                DMesh3 m2 = new DMesh3(mesh);
                foreach (int v in m2.VertexIndices()) m2.SetVertex(v, sim.Apply(m2.GetVertex(v)));
                var e2 = new PolyhedralEnvelope(m2, sim.ApplyLength(eps));
                Assert.Equal(EnvelopeStatus.Ready, e2.Status);
                if (sim.IsExact) {
                    for (int i = 0; i < tq.Count; ++i)
                        Assert.Equal(r[i], e2.ContainsTriangle(sim.Apply(tq[i].a), sim.Apply(tq[i].b), sim.Apply(tq[i].c)));
                } else {
                    foreach (var t in inside) Assert.True(e2.ContainsTriangle(sim.Apply(t.a), sim.Apply(t.b), sim.Apply(t.c)), $"{sim}: inside");
                    foreach (var t in outside) Assert.False(e2.ContainsTriangle(sim.Apply(t.a), sim.Apply(t.b), sim.Apply(t.c)), $"{sim}: outside");
                }
            }
            // parallel equals serial, repeated
            for (int round = 0; round < 2; ++round) {
                var par = new bool[tq.Count];
                Parallel.For(0, tq.Count, i => par[i] = env.ContainsTriangle(tq[i].a, tq[i].b, tq[i].c));
                Assert.Equal(r, par);
            }
        }

        /// <summary> the triangle oracle at scales 1e-150, 1e150 and at UTM coordinates (no exceptions, same answers) </summary>
        // (one row per scale: the three in one test took 2.4 s alone, 3.1 before #2012's runs, #1773)
        [Theory]
        [InlineData(0)] [InlineData(1)] [InlineData(2)]
        public void ContainsTriangle_MatchesOracle_ExtremeScales(int row)
        {
            foreach ((double sc, Vector3d off) in new[] { (1e-150, Vector3d.Zero), (1e150, Vector3d.Zero), (1.0, new Vector3d(632117.25, 5712043.5, 113.75)) }.Skip(row).Take(1)) {
                DMesh3 mesh = Sphere(4);
                foreach (int v in mesh.VertexIndices()) mesh.SetVertex(v, sc * mesh.GetVertex(v) + off);
                var env = new PolyhedralEnvelope(mesh, sc * 0.05);
                Assert.Equal(EnvelopeStatus.Ready, env.Status);
                int yes = 0, n = 0;
                foreach (var t in QueryTriangles(env, new Random(13)).Take(150)) {
                    bool r = env.ContainsTriangle(t.a, t.b, t.c);
                    Assert.True(OracleTriangle(env, t.a, t.b, t.c) == r, $"scale {sc}, offset {off}: {t.a} {t.b} {t.c}");
                    if (r) yes++;
                    n++;
                }
                Assert.True(yes > 10 && yes < n, $"scale {sc}: {yes} of {n}");
            }
        }

        // the next double up / down (Math.BitIncrement is missing on net48)
        static double Up(double x) { return x == 0 ? double.Epsilon : BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + (x > 0 ? 1 : -1)); }
        static double Down(double x) { return -Up(-x); }

        // the coordinate of the axis-parallel facet on side sgn of a point triangle's cube
        static double CubeFace(Vector3d c, double eps, int axis, int sgn)
        {
            var env = new PolyhedralEnvelope(Soup(new[] { new[] { c, c, c } }), eps);
            for (int f = 0; f < env.FacetCount(0); ++f) {
                env.GetFacet(0, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                if (q0[axis] == q1[axis] && q0[axis] == q2[axis] && Math.Sign(q0[axis] - c[axis]) == sgn) return q0[axis];
            }
            throw new InvalidOperationException("no face");
        }

        // a cube centre with its face on side sgn at target moved by ulps units in the last place (0: exactly on it)
        static Vector3d PlaceCube(Vector3d c, double eps, int axis, int sgn, double target, int ulps)
        {
            double want = target;
            for (int i = 0; i < Math.Abs(ulps); ++i) want = ulps > 0 ? Up(want) : Down(want);
            for (int attempt = 0; attempt < 60; ++attempt) {
                double x = c[axis];
                for (int it = 0; it < 30; ++it) { c[axis] = x; double f = CubeFace(c, eps, axis, sgn); if (f == want) return c; x += want - f; }
                for (int it = 0; it < 64; ++it) {
                    c[axis] = x;
                    double f = CubeFace(c, eps, axis, sgn);
                    if (f == want) return c;
                    x = f < want ? Up(x) : Down(x);
                }
                c.z += (attempt % 2 == 0 ? 1 : -1) * 1e-5 * (attempt + 1);
            }
            throw new InvalidOperationException("no placement");
        }

        /// <summary>
        /// (review) Four cubes of point triangles whose faces meet exactly at x = X0 and y = Y0, touching, one ulp apart
        /// or one ulp overlapping; query triangles from coordinates at the faces and one ulp beside them: triangles in
        /// facet planes, through the point where four facets meet, with vertices on facet planes, shared traces and
        /// dependent pairs. ContainsTriangle equals the oracle; the triangle around the meeting point is contained iff
        /// an overlap closes the cross
        /// </summary>
        [Trait("Category", "Slow")]
        [Fact]
        public void ContainsTriangle_FourCubesMeetingAtAPoint()
        {
            double eps = 0.1, delta = eps / Math.Sqrt(3);
            var rand = new Random(100);
            foreach (int gapX in new[] { 0, 1, -1 })
                foreach (int gapY in new[] { 0, 1, -1 }) {
                    Vector3d cA = new Vector3d(-0.5 * delta, 0.03125 * delta, 0.2), cB = Vector3d.Zero;
                    double X0 = 0;
                    for (int tr = 0; ; ++tr) {
                        X0 = CubeFace(cA, eps, 0, 1);
                        try { cB = PlaceCube(new Vector3d(X0 + delta, -0.0625 * delta, 0.201), eps, 0, -1, X0, gapX); break; }
                        catch (InvalidOperationException) { cA.x = Up(cA.x); if (tr > 50) throw; }
                    }
                    Vector3d cC = new Vector3d(0.0078125 * delta, 0.5 * delta, 0.198), cD = Vector3d.Zero;
                    double Y0 = 0;
                    for (int tr = 0; ; ++tr) {
                        Y0 = CubeFace(cC, eps, 1, -1);
                        try { cD = PlaceCube(new Vector3d(-0.015625 * delta, Y0 - delta, 0.2005), eps, 1, 1, Y0, -gapY); break; }
                        catch (InvalidOperationException) { cC.y = Up(cC.y); if (tr > 50) throw; }
                    }
                    var env = new PolyhedralEnvelope(Soup(new[] { cA, cB, cC, cD }.Select(c => new[] { c, c, c })), eps);
                    Assert.Equal(EnvelopeStatus.Ready, env.Status);
                    var xs = new List<double> { X0, X0 - 0.3 * delta, X0 + 0.3 * delta, X0 - 0.05 * delta, X0 + 0.07 * delta };
                    var ys = new List<double> { Y0, Y0 - 0.3 * delta, Y0 + 0.3 * delta, Y0 - 0.04 * delta, Y0 + 0.06 * delta };
                    var zs = new List<double> { 0.2, 0.2 + 0.1 * delta, 0.2 - 0.2 * delta };
                    for (int p = 0; p < env.PolyhedronCount; ++p)
                        for (int f = 0; f < env.FacetCount(p); ++f) {
                            env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                            for (int k = 0; k < 3; ++k) if (q0[k] == q1[k] && q0[k] == q2[k]) (k == 0 ? xs : k == 1 ? ys : zs).Add(q0[k]);
                        }
                    Func<List<double>, List<double>> around = v => v.SelectMany(x => new[] { x, Up(x), Down(x) }).Distinct().ToList();
                    xs = around(xs); ys = around(ys); zs = around(zs);
                    Func<Vector3d> pick = () => new Vector3d(xs[rand.Next(xs.Count)], ys[rand.Next(ys.Count)], zs[rand.Next(zs.Count)]);
                    int yes = 0, no = 0;
                    for (int i = 0; i < 250; ++i) {
                        Vector3d a = pick(), b = pick(), c = pick();
                        if (rand.Next(3) == 0) { b.z = a.z; c.z = a.z; } else if (rand.Next(3) == 0) { b.x = a.x; c.x = a.x; }
                        bool want = OracleTriangle(env, a, b, c);
                        // the six vertex orders: each edge takes each role in the three C2 checks
                        foreach ((Vector3d x, Vector3d y, Vector3d z) in new[] { (a, b, c), (b, c, a), (c, a, b), (a, c, b), (c, b, a), (b, a, c) })
                            Assert.True(want == env.ContainsTriangle(x, y, z), $"gaps {gapX} {gapY}: ({x.x:R},{x.y:R},{x.z:R}) ({y.x:R},{y.y:R},{y.z:R}) ({z.x:R},{z.y:R},{z.z:R})");
                        if (want) yes++; else no++;
                    }
                    Assert.True(yes > 10 && no > 10, $"gaps {gapX} {gapY}: {yes} contained, {no} not");
                    // an edge through the meeting point (the point of the edge that the cubes leave uncovered is on that edge only, a vertex
                    // of the arrangement strictly inside the triangle would be found by C3): a and b are symmetric about it
                    int through = 0, throughNo = 0;
                    foreach (double sx in new[] { 0.3, 0.2, 0.15 })
                        foreach (double sy in new[] { 0.3, -0.3, 0.2, -0.2, 0.0 }) {
                            Vector3d a = new Vector3d(X0 - sx * delta, Y0 - sy * delta, 0.2), b = new Vector3d(X0 + sx * delta, Y0 + sy * delta, 0.2);
                            for (int k = 0; k < 12; ++k) {
                                Vector3d c = pick();
                                bool want = OracleTriangle(env, a, b, c);
                                foreach ((Vector3d x, Vector3d y, Vector3d z) in new[] { (a, b, c), (b, c, a), (c, a, b), (a, c, b), (c, b, a), (b, a, c) })
                                    Assert.True(want == env.ContainsTriangle(x, y, z), $"through, gaps {gapX} {gapY}: ({x.x:R},{x.y:R},{x.z:R}) ({y.x:R},{y.y:R},{y.z:R}) ({z.x:R},{z.y:R},{z.z:R})");
                                if (want) through++; else throughNo++;
                            }
                        }
                    Assert.True(through + throughNo == 180);
                    Vector3d ta = new Vector3d(X0 - 0.3 * delta, Y0 - 0.3 * delta, 0.2), tb = new Vector3d(X0 + 0.3 * delta, Y0 - 0.2 * delta, 0.2), tc = new Vector3d(X0, Y0 + 0.3 * delta, 0.2);
                    Assert.Equal(gapX < 0 || gapY < 0, env.ContainsTriangle(ta, tb, tc));
                    Assert.Equal(gapX < 0 || gapY < 0, OracleTriangle(env, ta, tb, tc));
                }
        }

        /// <summary>
        /// 2^k scales give the same answers and the same facet points, scaled, bit for bit; the other similarities give
        /// the same answers on queries well inside (half delta from the mesh) or well outside (beyond epsilon).
        /// </summary>
        [Fact]
        public void Invariance_AllSimilarities()
        {
            DMesh3 mesh = Sphere(5);
            double eps = 0.03;
            var env = new PolyhedralEnvelope(mesh, eps);
            var rand = new Random(11);
            var pts = QueryPoints(env, rand).ToList();
            var segs = QuerySegments(env, new Random(12)).ToList();
            bool[] rp = pts.Select(env.Contains).ToArray();
            bool[] rs = segs.Select(s => env.ContainsSegment(s.a, s.b)).ToArray();
            var spatial = new DMeshAABBTree3(mesh, true);
            foreach (Similarity sim in Similarity.All()) {
                DMesh3 m2 = new DMesh3(mesh);
                foreach (int v in m2.VertexIndices()) m2.SetVertex(v, sim.Apply(m2.GetVertex(v)));
                var e2 = new PolyhedralEnvelope(m2, sim.ApplyLength(eps));
                Assert.Equal(EnvelopeStatus.Ready, e2.Status);
                if (sim.IsExact) {
                    for (int p = 0; p < env.PolyhedronCount; ++p) {
                        Assert.Equal(env.FacetCount(p), e2.FacetCount(p));
                        for (int f = 0; f < env.FacetCount(p); ++f) {
                            env.GetFacet(p, f, out Vector3d a0, out Vector3d a1, out Vector3d a2);
                            e2.GetFacet(p, f, out Vector3d b0, out Vector3d b1, out Vector3d b2);
                            Assert.Equal(sim.Apply(a0), b0); Assert.Equal(sim.Apply(a1), b1); Assert.Equal(sim.Apply(a2), b2);
                        }
                    }
                    for (int i = 0; i < pts.Count; ++i) Assert.Equal(rp[i], e2.Contains(sim.Apply(pts[i])));
                    for (int i = 0; i < segs.Count; ++i) Assert.Equal(rs[i], e2.ContainsSegment(sim.Apply(segs[i].a), sim.Apply(segs[i].b)));
                } else {
                    double delta = eps / Math.Sqrt(3);
                    int checkedCount = 0;
                    for (int i = 0; i < pts.Count; ++i) {
                        double d = Math.Sqrt(MeshQueries.TriDistanceSqr(mesh, spatial.FindNearestTriangle(pts[i]), pts[i]));
                        if (d < 0.5 * delta) { Assert.True(e2.Contains(sim.Apply(pts[i]))); checkedCount++; }
                        else if (d > 1.01 * eps) { Assert.False(e2.Contains(sim.Apply(pts[i]))); checkedCount++; }
                    }
                    Assert.True(checkedCount > pts.Count / 3);
                    // segments between two points within delta / 2 of one triangle: inside its polyhedron (convex)
                    int segChecked = 0;
                    foreach (int t in mesh.TriangleIndices()) {
                        Vector3d c = mesh.GetTriCentroid(t), n = mesh.GetTriNormal(t);
                        Index3i tv = mesh.GetTriangle(t);
                        Vector3d x = c + 0.4 * delta * n, y = 0.8 * mesh.GetVertex(tv.a) + 0.2 * c - 0.4 * delta * n;
                        Assert.True(e2.ContainsSegment(sim.Apply(x), sim.Apply(y)));
                        segChecked++;
                    }
                    Assert.True(segChecked > 50);
                }
            }
        }

        /// <summary> parallel queries equal serial ones, and repeated queries on one instance give the same answers </summary>
        [Fact]
        public void Determinism_ParallelEqualsSerial()
        {
            DMesh3 mesh = Sphere(6);
            var env = new PolyhedralEnvelope(mesh, 0.02);
            var segs = QuerySegments(env, new Random(21)).ToList();
            bool[] serial = segs.Select(s => env.ContainsSegment(s.a, s.b)).ToArray();
            for (int round = 0; round < 3; ++round) {
                var par = new bool[segs.Count];
                Parallel.For(0, segs.Count, i => par[i] = env.ContainsSegment(segs[i].a, segs[i].b));
                Assert.Equal(serial, par);
            }
            Assert.Equal(serial, segs.Select(s => env.ContainsSegment(s.a, s.b)).ToArray());
        }

        // ------------------------------------------------------------ exact_normal and the end point checks (gate 3.0 shard envelope-3)

        static double MaxAbs(Vector3d v) => Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)));

        /// <summary>
        /// exact_normal keeps the top 62 bits of the exact normal (in the integer units of the coordinates' common power of
        /// two): the largest component lies in [2^61, 2^62] after the shift (2^62 by the final rounding; whenever the exact normal
        /// has more than 62 bits, as for every random triangle here), whatever its sign,
        /// and the direction is the exact one within the documented 1.02 u. A longer bit length (two's complement bytes of a
        /// component not negated first) would shift too far and drop bits.
        /// </summary>
        [Fact]
        public void ExactNormal_KeepsTheTop62Bits_ForEitherSign()
        {
            var rand = new Random(17);
            int neg = 0, pos = 0;
            for (int i = 0; i < 400; ++i) {
                Vector3d R() => new Vector3d(2 * rand.NextDouble() - 1, 2 * rand.NextDouble() - 1, 2 * rand.NextDouble() - 1) * Math.Pow(2, rand.Next(-40, 40));
                Vector3d a = R(), b = R(), c = R();
                Assert.True(PolyhedralEnvelope.exact_normal(a, b, c, out Vector3d N));
                double M = MaxAbs(N);
                Assert.True(M >= Math.Pow(2, 61) && M <= Math.Pow(2, 62), $"case {i}: largest component {M:R}");
                // the direction against the exact cross product N (dyadic): the signs, and the ratios to the largest component
                Dy[] Nx = Cross(Sub(D(b), D(a)), Sub(D(c), D(a)));
                int big = Math.Abs(N.x) == M ? 0 : Math.Abs(N.y) == M ? 1 : 2;
                if (Nx[big].Sign < 0) neg++; else pos++;
                for (int k = 0; k < 3; ++k) {
                    Assert.Equal(Nx[k].Sign, Math.Sign(N[k]) == 0 ? Nx[k].Sign : Math.Sign(N[k]));
                    // N~_k / N~_big against N_k / N_big, exactly as dyadics: |N~_k N_big - N_k N~_big| <= 2.04 u |N_big N~_big|
                    Dy lhs = Dy.Of(N[k]) * Nx[big] - Nx[k] * Dy.Of(N[big]);
                    Dy rhs = Dy.Of(2.04 * U) * Nx[big] * Dy.Of(N[big]);
                    Dy al = lhs.Sign < 0 ? -lhs : lhs, ar = rhs.Sign < 0 ? -rhs : rhs;
                    Assert.True(Dy.Compare(al, ar) <= 0, $"case {i}, component {k}");
                }
            }
            Assert.True(neg > 50 && pos > 50, $"{neg} negative, {pos} positive largest components");
        }

        /// <summary>
        /// exact_normal is exact when the normal fits in 62 bits: one unit spacing apart around 1, with zero coordinates
        /// (which carry no exponent: counting them would scale the integers by 2^1022 and the normal up to 2^61), and with
        /// subnormal coordinates next to normal ones (the subnormal exponent -1074, the normal ones be - 1075)
        /// </summary>
        [Fact]
        public void ExactNormal_ExactForSmallNormals_ZeroAndSubnormalCoordinates()
        {
            double e = Math.Pow(2, -52);
            Assert.True(PolyhedralEnvelope.exact_normal(new Vector3d(1, 1, 0), new Vector3d(1 + e, 1, 0), new Vector3d(1, 1 + e, 0), out Vector3d N));
            Assert.Equal(new Vector3d(0, 0, 1), N);
            Assert.True(PolyhedralEnvelope.exact_normal(new Vector3d(0, 1, 1), new Vector3d(0, 1 + e, 1), new Vector3d(0, 1, 1 + e), out N));
            Assert.Equal(new Vector3d(1, 0, 0), N);
            // p the smallest normal double, s = p / 2 subnormal: N = (s p, -p p, 0), the direction (1, -2, 0) exactly
            double p = Math.Pow(2, -1022), sub = Math.Pow(2, -1023);
            Assert.True(sub > 0 && sub < p);
            Assert.True(PolyhedralEnvelope.exact_normal(Vector3d.Zero, new Vector3d(p, sub, 0), new Vector3d(0, 0, p), out N));
            Assert.Equal(0, N.z);
            Assert.Equal(-2.0, N.y / N.x);
        }

        /// <summary>
        /// C1 of ContainsSegment: an end point on a facet plane, in the closure but not strictly inside, makes the segment
        /// not contained, from either end. Each facet's first point lies on its own plane; where it lies strictly inside the
        /// other facets, no facet plane separates it from the triangle's centroid, so only the end point check rejects.
        /// </summary>
        [Fact]
        public void ContainsSegment_EndOnTheBoundary_IsNotContained_FromEitherEnd()
        {
            int tested = 0;
            foreach (Vector3d[] t in new[] {
                new[] { Vector3d.Zero, Vector3d.AxisX, Vector3d.AxisY },
                new[] { new Vector3d(0.3, -0.2, 1.1), new Vector3d(1.7, 0.4, 0.9), new Vector3d(0.6, 1.3, 1.4) } }) {
                var env = new PolyhedralEnvelope(Soup(new[] { t }), 0.1);
                Assert.Equal(EnvelopeStatus.Ready, env.Status);
                Vector3d c = (t[0] + t[1] + t[2]) / 3;
                Assert.True(env.Contains(c) && env.ContainsSegment(c, t[0]));
                for (int f = 0; f < env.FacetCount(0); ++f) {
                    env.GetFacet(0, f, out Vector3d q, out _, out _);
                    bool interior = true;
                    for (int g = 0; g < env.FacetCount(0); ++g) {
                        if (g == f) continue;
                        env.GetFacet(0, g, out Vector3d r0, out Vector3d r1, out Vector3d r2);
                        if (Det(r0, r1, r2, q).Sign >= 0) interior = false;
                    }
                    if (interior == false) continue;
                    tested++;
                    Assert.False(env.Contains(q));
                    Assert.False(env.ContainsSegment(c, q), $"facet {f}: centroid to the boundary point");
                    Assert.False(env.ContainsSegment(q, c), $"facet {f}: the boundary point to the centroid");
                    Assert.False(OracleSegment(env, c, q));
                }
            }
            Assert.True(tested >= 2, $"{tested} boundary points");
        }

        /// <summary>
        /// Segment boundary cases targeting single-pass facet classification and closure-restricted LPI:
        /// a coplanar third cube (sa == 0, sb == 0), a boundary-touching outside cube (sa == 0, sb &gt; 0),
        /// a boundary-touching covering cube (sa == 0, sb &lt; 0), and an uncovered crossing on a two-facet ridge
        /// of a cube (Orient3dLPI == 0 on the sibling facet in in_closure_lpi).
        /// </summary>
        [Fact]
        public void ContainsSegment_BoundaryTouchingAndCoplanar_MatchesOracle()
        {
            double eps = 0.1, delta = eps / Math.Sqrt(3);
            Vector3d cA = new Vector3d(0, 0, 0);
            double xA = CubeFace(cA, eps, 0, 1);
            // 1-ulp gap between cA (+x face at xA) and cB (-x face at Up(xA))
            Vector3d cB = PlaceCube(new Vector3d(xA + delta, 0, 0), eps, 0, -1, xA, 1);
            // cC covers the gap in x and y, with its -z face at zC strictly inside cA and cB's z-range
            Vector3d cC = new Vector3d(xA, 0, 0.5 * delta);
            double zC = CubeFace(cC, eps, 2, -1);
            var env = new PolyhedralEnvelope(Soup(new[] { cA, cB, cC }.Select(c => new[] { c, c, c })), eps);
            Assert.Equal(EnvelopeStatus.Ready, env.Status);

            double ax = xA - 0.3 * delta, bx = xA + 0.3 * delta;
            // (1) segment lies in cC's -z facet plane (sa == 0, sb == 0): cC must be dropped as disjoint
            Vector3d a0 = new Vector3d(ax, 0, zC), b0 = new Vector3d(bx, 0, zC);
            Assert.False(env.ContainsSegment(a0, b0));
            Assert.False(env.ContainsSegment(b0, a0));
            Assert.False(OracleSegment(env, a0, b0));

            // (2) one endpoint on cC's -z facet plane and the other strictly outside (sa == 0, sb > 0 and reversed)
            Vector3d bOut = new Vector3d(bx, 0, zC - 0.1 * delta);
            Assert.False(env.ContainsSegment(a0, bOut));
            Assert.False(env.ContainsSegment(bOut, a0));
            Assert.False(OracleSegment(env, a0, bOut));

            // (3) one endpoint on cC's -z facet plane and the other strictly inside cC (sa == 0, sb < 0):
            // cC strictly covers the open segment (a, b) with crossMask == 0
            Vector3d bIn = new Vector3d(bx, 0, zC + 0.1 * delta);
            Assert.True(env.ContainsSegment(a0, bIn));
            Assert.True(env.ContainsSegment(bIn, a0));
            Assert.True(OracleSegment(env, a0, bIn));

            // (4) uncovered crossing directly on a two-facet ridge (x = xA, y = yA) of cA:
            // Orient3dLPI is 0 on the sibling facet, so in_closure_lpi must keep (not reject) zero values
            double yA = CubeFace(cA, eps, 1, 1);
            Vector3d cR = PlaceCube(new Vector3d(xA + delta, yA, 0), eps, 0, -1, xA, 1);
            var envRidge = new PolyhedralEnvelope(Soup(new[] { cA, cR }.Select(c => new[] { c, c, c })), eps);
            Assert.Equal(EnvelopeStatus.Ready, envRidge.Status);
            Vector3d ra = new Vector3d(xA - 0.3 * delta, yA - 0.3 * delta, 0);
            Vector3d rb = new Vector3d(xA + 0.3 * delta, yA + 0.3 * delta, 0);
            Assert.True(envRidge.Contains(ra) && envRidge.Contains(rb));
            Assert.False(envRidge.ContainsSegment(ra, rb));
            Assert.False(envRidge.ContainsSegment(rb, ra));
            Assert.False(OracleSegment(envRidge, ra, rb));

            // (5) point segments and non-finite inputs
            Assert.True(env.ContainsSegment(cA, cA));
            Assert.False(env.ContainsSegment(new Vector3d(xA, 0, zC), new Vector3d(xA, 0, zC)));
            Assert.False(env.ContainsSegment(new Vector3d(double.NaN, 0, 0), cA));
            Assert.False(env.ContainsSegment(cA, new Vector3d(double.PositiveInfinity, 0, 0)));
        }

        /// <summary>
        /// Triangle cases targeting exact normal-sign box-extrema pruning across all 8 normal-sign octants,
        /// exact coplanar/touching plane boundaries, and delayed exact_normal on degenerate triangles.
        /// </summary>
        [Fact]
        public void ContainsTriangle_AllNormalOctantsTouchingAndDegenerate_MatchesOracle()
        {
            // (1) tilted 4x4 grid with hole [1, 2]^2 reflected into all 8 normal-sign octants (+/-, +/-, +/-)
            foreach (double sx in new[] { -1.0, 1.0 })
                foreach (double sy in new[] { -1.0, 1.0 })
                    foreach (double sz in new[] { -1.0, 1.0 }) {
                        Func<double, double, Vector3d> pt = (u, v) => new Vector3d(sx * u, sy * v, sz * (0.3 * u + 0.5 * v));
                        var tris = new List<Vector3d[]>();
                        for (int i = 0; i < 4; ++i)
                            for (int j = 0; j < 4; ++j) {
                                if (i == 1 && j == 1) continue;
                                tris.Add(new[] { pt(i, j), pt(i + 1, j), pt(i + 1, j + 1) });
                                tris.Add(new[] { pt(i, j), pt(i + 1, j + 1), pt(i, j + 1) });
                            }
                        var env = new PolyhedralEnvelope(Soup(tris), 0.1);
                        Assert.Equal(EnvelopeStatus.Ready, env.Status);
                        // triangle whose vertices and edges lie in the ring around the hole [1, 2]^2
                        Vector3d ha = pt(0.5, 0.5), hb = pt(3.5, 0.5), hc = pt(0.5, 3.5);
                        Assert.True(env.ContainsSegment(ha, hb) && env.ContainsSegment(hb, hc) && env.ContainsSegment(hc, ha));
                        Assert.False(env.ContainsTriangle(ha, hb, hc), $"octant ({sx},{sy},{sz}) hole");
                        Assert.False(env.ContainsTriangle(ha, hc, hb), $"octant ({sx},{sy},{sz}) hole flipped");
                        Assert.False(OracleTriangle(env, ha, hb, hc));
                        // covered multi-triangle region beside the hole
                        Vector3d ca = pt(2.2, 0.2), cb = pt(3.8, 0.2), cc = pt(2.2, 3.8);
                        Assert.True(env.ContainsTriangle(ca, cb, cc), $"octant ({sx},{sy},{sz}) covered");
                        Assert.True(env.ContainsTriangle(ca, cc, cb), $"octant ({sx},{sy},{sz}) covered flipped");
                        Assert.True(OracleTriangle(env, ca, cb, cc));
                    }

            // (2) flat z = 0 grid with hole [1, 2]^2 plus a coplanar cube whose -z facet lies exactly on z = 0
            // (sa == sb == sc == 0 on -z, < 0 on all other facets)
            {
                double eps = 0.1, delta = eps / Math.Sqrt(3);
                var tris = new List<Vector3d[]>();
                for (int i = 0; i < 4; ++i)
                    for (int j = 0; j < 4; ++j) {
                        if (i == 1 && j == 1) continue;
                        var p = new Vector3d(i, j, 0);
                        tris.Add(new[] { p, p + Vector3d.AxisX, p + Vector3d.AxisX + Vector3d.AxisY });
                        tris.Add(new[] { p, p + Vector3d.AxisX + Vector3d.AxisY, p + Vector3d.AxisY });
                    }
                Vector3d cCopl = PlaceCube(new Vector3d(1.5, 1.5, delta), eps, 2, -1, 0.0, 0);
                tris.Add(new[] { cCopl, cCopl, cCopl });
                var env = new PolyhedralEnvelope(Soup(tris), eps);
                Assert.Equal(EnvelopeStatus.Ready, env.Status);
                Vector3d a = new Vector3d(0.5, 0.5, 0), b = new Vector3d(3.5, 0.5, 0), c = new Vector3d(0.5, 3.5, 0);
                Assert.True(env.ContainsSegment(a, b) && env.ContainsSegment(b, c) && env.ContainsSegment(c, a));
                Assert.False(env.ContainsTriangle(a, b, c));
                Assert.False(OracleTriangle(env, a, b, c));
                // (3) degenerate triangles (delayed exact_normal): collinear covered, collinear C1-pass/C2-fail, point, non-finite
                Assert.True(env.ContainsTriangle(a, b, 0.5 * (a + b)));
                Assert.True(OracleTriangle(env, a, b, 0.5 * (a + b)));
                Vector3d d0 = new Vector3d(0.5, 1.5, 0), d1 = new Vector3d(3.5, 1.5, 0);
                Assert.True(env.Contains(d0) && env.Contains(d1));
                Assert.False(env.ContainsTriangle(d0, d1, d0));
                Assert.False(OracleTriangle(env, d0, d1, d0));
                Assert.True(env.ContainsTriangle(a, a, a));
                Assert.False(env.ContainsTriangle(new Vector3d(1.5, 1.5, 0), new Vector3d(1.5, 1.5, 0), new Vector3d(1.5, 1.5, 0)));
                Assert.False(env.ContainsTriangle(new Vector3d(double.NaN, 0, 0), b, c));
            }
        }

        // a cube whose face lies on the target plane, as closely as the rounding of the face allows: exactly, else 1 ulp off
        static Vector3d PlaceNear(Vector3d c, double eps, int axis, int sgn, double target, params int[] ulpsToTry)
        {
            foreach (int u in ulpsToTry)
                try { return PlaceCube(c, eps, axis, sgn, target, u); } catch (InvalidOperationException) { }
            throw new InvalidOperationException("no placement");
        }

        // aligned cubes (shared face planes to the last bit) for the corner/plane query tests below
        static IEnumerable<(string name, PolyhedralEnvelope env)> AlignedCubeScenes()
        {
            double eps = 0.1, delta = eps / Math.Sqrt(3);
            Vector3d c0 = new Vector3d(0, 0, 0);
            double xA = CubeFace(c0, eps, 0, 1), yA = CubeFace(c0, eps, 1, 1), zA = CubeFace(c0, eps, 2, 1);
            Vector3d cx = PlaceNear(new Vector3d(xA + delta, 0, 0), eps, 0, -1, xA, 0, 1, -1);       // beside c0 in x
            Vector3d cy = PlaceNear(new Vector3d(0, yA + delta, 0), eps, 1, -1, yA, 0, -1, 1);       // beside c0 in y
            double xB = CubeFace(cx, eps, 0, 1);
            Vector3d cx2 = PlaceNear(new Vector3d(xB + delta, 0, 0), eps, 0, -1, xB, 0, -1, 1);      // beside cx in x
            double yB = CubeFace(cx, eps, 1, 1);
            Vector3d cxy = PlaceNear(new Vector3d(xA + delta, yB + delta, 0), eps, 1, -1, yB, 0, 1, -1);   // above cx in y, shifted in x
            Vector3d cz = PlaceNear(new Vector3d(0, 0, zA + delta), eps, 2, -1, zA, 0, -1, 1);       // on top of c0
            Vector3d cxz = PlaceNear(new Vector3d(xA + delta, 0, zA + delta), eps, 2, -1, zA, 0, -1, 1);
            Vector3d half = new Vector3d(xA, 0, 0.5 * (zA - delta));       // straddles the c0 / cx seam, lower than both tops
            var scenes = new (string, Vector3d[])[] {
                ("L", new[] { c0, cx, cy }),
                ("square", new[] { c0, cx, cx2, cy, cxy }),
                ("stack", new[] { c0, cx, cz, cxz }),
                ("seam", new[] { c0, cx, half }),
                ("diagonal", new[] { c0, cx2 }),
            };
            foreach ((string name, Vector3d[] cs) in scenes) {
                var env = new PolyhedralEnvelope(Soup(cs.Select(c => new[] { c, c, c })), eps);
                if (env.Status == EnvelopeStatus.Ready) yield return (name, env);
            }
        }

        // points of the union's box, each coordinate either on a facet plane of some polyhedron (zero orientation against it) or
        // random: many are inside the polyhedra, many on shared planes, edges and corners
        static List<Vector3d> PlanePoints(PolyhedralEnvelope env, Random rand, int count)
        {
            var coords = new List<double>[] { new List<double>(), new List<double>(), new List<double>() };
            for (int p = 0; p < env.PolyhedronCount; ++p)
                for (int f = 0; f < env.FacetCount(p); ++f) {
                    env.GetFacet(p, f, out Vector3d q0, out _, out _);
                    for (int k = 0; k < 3; ++k) coords[k].Add(q0[k]);
                }
            var lo = new double[3]; var hi = new double[3];
            for (int k = 0; k < 3; ++k) { lo[k] = coords[k].Min(); hi[k] = coords[k].Max(); coords[k] = coords[k].Distinct().ToList(); }
            var res = new List<Vector3d>();
            for (int i = 0; i < count; ++i) {
                var v = new Vector3d();
                for (int k = 0; k < 3; ++k)
                    v[k] = rand.Next(3) != 0 ? coords[k][rand.Next(coords[k].Count)] : lo[k] + rand.NextDouble() * (hi[k] - lo[k]);
                res.Add(v);
            }
            return res;
        }

        // triangles with corners on shared facet planes, edges and corners of aligned cubes, in all six vertex orders, against the exact oracle
        [Fact]
        public void ContainsTriangle_CornersOnSharedPlanes_MatchTheOracle()
        {
            var rand = new Random(11);
            int tris = 0, accepted = 0;
            foreach ((string name, PolyhedralEnvelope env) in AlignedCubeScenes()) {
                List<Vector3d> pts = PlanePoints(env, rand, 60);
                for (int k = 0; k < 120; ++k) {
                    Vector3d a = pts[rand.Next(pts.Count)], b = pts[rand.Next(pts.Count)], c = pts[rand.Next(pts.Count)];
                    // the verdict does not depend on the order of the vertices: the six orders move every edge into every role
                    // (the single-pass classification of the three edges, C2 and C3)
                    bool want = OracleTriangle(env, a, b, c);
                    foreach ((Vector3d x, Vector3d y, Vector3d z) in new[] { (a, b, c), (b, c, a), (c, a, b), (a, c, b), (c, b, a), (b, a, c) })
                        Assert.True(want == env.ContainsTriangle(x, y, z), $"{name}: triangle {x} {y} {z}, oracle {want}");
                    tris++; if (want) accepted++;
                }
            }
            // both verdicts occur
            Assert.True(accepted > 10 && accepted < tris - 10, $"{accepted} of {tris} triangles accepted");
        }

        // segments between points on shared planes of aligned cubes (a direct test of the closure mask of the exit crossings,
        // the triangle test above reaches it only through the edges)
        [Fact]
        public void ContainsSegment_EndsOnSharedPlanes_MatchTheOracle()
        {
            var rand = new Random(12);
            int segs = 0, accepted = 0;
            foreach ((string name, PolyhedralEnvelope env) in AlignedCubeScenes()) {
                List<Vector3d> pts = PlanePoints(env, rand, 80);
                for (int k = 0; k < 400; ++k) {
                    Vector3d a = pts[rand.Next(pts.Count)], b = pts[rand.Next(pts.Count)];
                    bool want = OracleSegment(env, a, b);
                    Assert.True(want == env.ContainsSegment(a, b) && want == env.ContainsSegment(b, a), $"{name}: segment {a} {b}, oracle {want}");
                    segs++; if (want) accepted++;
                }
            }
            Assert.True(accepted > 10 && accepted < segs - 10, $"{accepted} of {segs} segments accepted");
        }

        // The exit crossing of a facet plane of p that lies outside the closure of p (it violates another facet of p) is
        // not an exit of p: the closure mask drops it. Without the mask it would need a covering polyhedron whose box meets
        // the box of p, and the only one covering it (r) is far from p: the segment would be refused.
        [Fact]
        public void ContainsSegment_PlaneCrossingOutsideTheClosure_IsNotAnExit()
        {
            double eps = 1.0, u = eps / Math.Sqrt(3);
            Func<double, double, Vector3d> at = (x, y) => new Vector3d(x * u, y * u, 0);
            Vector3d[] centres = { at(0, 0), at(1.5, 0.5), at(3.0, 0.5), at(4.5, 0.5) };     // p, q, s, r (cubes of side 2u, each overlapping the next)
            var env = new PolyhedralEnvelope(Soup(centres.Select(c => new[] { c, c, c })), eps);
            Assert.Equal(EnvelopeStatus.Ready, env.Status);
            Vector3d a = at(-0.3, 0.2), b = at(5.3, 1.096);
            // the line meets the top plane of p (y = u) at x = 4.7 u, inside r only (s ends at x = 4 u): its box is far from p's
            Assert.True(env.Contains(a) && env.Contains(b));
            Assert.True(OracleSegment(env, a, b));
            Assert.True(env.ContainsSegment(a, b));
            Assert.True(env.ContainsSegment(b, a));
            // and a variant that does leave the union: lifted so that it passes above r at the far end
            Vector3d b2 = at(5.3, 1.6);
            Assert.False(env.Contains(b2));
            Assert.False(env.ContainsSegment(a, b2));
        }

        // The single-pass classification of ContainsTriangle against the exact signs, facet by facet (so that a wrong mask is seen even
        // where the other two edges, C2 or C3 would hide it in the verdict): every one of the nine sign pairs of every edge occurs.
        [Fact]
        public void ClassifyTriangleFacets_MatchesTheExactSigns_OnSharedPlanes()
        {
            var rand = new Random(21);
            var seen = new HashSet<(int edge, int sa, int sb)>();
            int disjointCount = 0, classified = 0;
            foreach ((string name, PolyhedralEnvelope env) in AlignedCubeScenes()) {
                List<Vector3d> pts = PlanePoints(env, rand, 120);
                for (int p = 0; p < env.PolyhedronCount; ++p) {
                    int nf = env.FacetCount(p);
                    var fac = new Vector3d[nf * 3];
                    for (int f = 0; f < nf; ++f) env.GetFacet(p, f, out fac[3 * f], out fac[3 * f + 1], out fac[3 * f + 2]);
                    for (int k = 0; k < 300; ++k) {
                        Vector3d[] v = { pts[rand.Next(pts.Count)], pts[rand.Next(pts.Count)], pts[rand.Next(pts.Count)] };
                        // the signs with the oracle's exact determinant (> 0: outside)
                        var sg = new int[nf, 3];
                        for (int f = 0; f < nf; ++f)
                            for (int i = 0; i < 3; ++i) sg[f, i] = Det(fac[3 * f], fac[3 * f + 1], fac[3 * f + 2], v[i]).Sign;
                        bool wantDisjoint = false;
                        for (int f = 0; f < nf; ++f) if (sg[f, 0] >= 0 && sg[f, 1] >= 0 && sg[f, 2] >= 0) wantDisjoint = true;
                        bool disjoint = PolyhedralEnvelope.classify_triangle_facets(fac, 0, nf, v[0], v[1], v[2],
                            out byte tm, out byte cAB, out byte eAB, out byte cBC, out byte eBC, out byte cCA, out byte eCA,
                            out bool dAB, out bool dBC, out bool dCA);
                        Assert.Equal(wantDisjoint, disjoint);
                        if (disjoint) { disjointCount++; continue; }
                        classified++;
                        int wTm = 0;
                        var wc = new int[3]; var we = new int[3]; var wd = new bool[3];
                        for (int f = 0; f < nf; ++f) {
                            if (sg[f, 0] > 0 || sg[f, 1] > 0 || sg[f, 2] > 0) wTm |= 1 << f;
                            for (int e = 0; e < 3; ++e) {
                                int s0 = sg[f, e], s1 = sg[f, (e + 1) % 3];
                                seen.Add((e, s0, s1));
                                if (s0 >= 0 && s1 >= 0) wd[e] = true;
                                if (s0 > 0 && s1 < 0 || s0 < 0 && s1 > 0) wc[e] |= 1 << f;
                                if (s0 < 0 && s1 > 0) we[e] |= 1 << f;
                            }
                        }
                        Assert.Equal(wTm, tm);
                        Assert.Equal(new[] { wc[0], wc[1], wc[2] }, new int[] { cAB, cBC, cCA });
                        Assert.Equal(new[] { we[0], we[1], we[2] }, new int[] { eAB, eBC, eCA });
                        Assert.Equal(new[] { wd[0], wd[1], wd[2] }, new[] { dAB, dBC, dCA });
                    }
                }
            }
            // all 3 x 9 sign pairs were classified, and both outcomes of the early exit
            Assert.Equal(27, seen.Count);
            Assert.True(disjointCount > 100 && classified > 100, $"{disjointCount} disjoint, {classified} classified");
        }

        // sign of Orient3d(g, P) for the rational point P = N / det, exactly: sign(n_g . N - (n_g . g0) det) sign(det)
        static int SideOfRational(Dy[] N, Dy det, Vector3d g0, Vector3d g1, Vector3d g2)
        {
            Dy[] ng = Cross(Sub(D(g1), D(g0)), Sub(D(g2), D(g0)));
            Dy v = Dot(ng, N) - Dot(ng, D(g0)) * det;
            return v.Sign * det.Sign;
        }

        static Dy[] Scale(Dy k, Dy[] v) => new[] { k * v[0], k * v[1], k * v[2] };
        static Dy[] Add(Dy[] u, Dy[] v) => new[] { u[0] + v[0], u[1] + v[1], u[2] + v[2] };

        // The closure and the strict-inside tests of a prepared point (the meeting of two facet planes with the triangle's plane, or of the
        // line of an edge with a facet plane) over a mask of facets, against the exact rational point: facets outside the mask are ignored,
        // a facet the point lies on (value 0) is inside the closure and not strictly inside.
        [Fact]
        public void ClosureAndInsideTests_OfPreparedPoints_MatchTheExactRationalPoint()
        {
            var rand = new Random(31);
            var zeroSeen = new HashSet<string>(); int checks = 0;
            foreach ((string name, PolyhedralEnvelope env) in AlignedCubeScenes()) {
                List<Vector3d> pts = PlanePoints(env, rand, 100);
                int np = env.PolyhedronCount;
                for (int k = 0; k < 250; ++k) {
                    Vector3d a = pts[rand.Next(pts.Count)], b = pts[rand.Next(pts.Count)], c = pts[rand.Next(pts.Count)];
                    int pa = rand.Next(np), pb = rand.Next(np);
                    int fa = rand.Next(env.FacetCount(pa)), fb = rand.Next(env.FacetCount(pb));
                    env.GetFacet(pa, fa, out Vector3d r1, out Vector3d s1, out Vector3d t1);
                    env.GetFacet(pb, fb, out Vector3d r2, out Vector3d s2, out Vector3d t2);
                    // (1) the point of two facet planes and the plane of the triangle (a, b, c)
                    Dy[] nT = Cross(Sub(D(b), D(a)), Sub(D(c), D(a))), n1 = Cross(Sub(D(s1), D(r1)), Sub(D(t1), D(r1))), n2 = Cross(Sub(D(s2), D(r2)), Sub(D(t2), D(r2)));
                    Dy detT = Dot(nT, Cross(n1, n2));
                    if (detT.Sign != 0) {
                        Dy[] N = Add(Add(Scale(Dot(nT, D(a)), Cross(n1, n2)), Scale(Dot(n1, D(r1)), Cross(n2, nT))), Scale(Dot(n2, D(r2)), Cross(nT, n1)));
                        IndirectPredicates.Orient3dTPIPrepared tpi;
                        IndirectPredicates.Orient3dTPIPrepare(a, b, c, r1, s1, t1, r2, s2, t2, out tpi);
                        for (int p = 0; p < np; ++p) {
                            int nf = env.FacetCount(p);
                            var side = new int[nf];
                            for (int f = 0; f < nf; ++f) {
                                env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                                side[f] = SideOfRational(N, detT, q0, q1, q2);
                                if (side[f] == 0) zeroSeen.Add("tpi");
                            }
                            foreach (int mask in new[] { 0, (1 << nf) - 1, rand.Next(1 << nf), rand.Next(1 << nf) }) {
                                bool wantClosure = true, wantInside = true;
                                for (int f = 0; f < nf; ++f) if ((mask >> f & 1) != 0) { if (side[f] > 0) wantClosure = false; if (side[f] >= 0) wantInside = false; }
                                Assert.True(wantClosure == env.in_closure_tpi(p, mask, ref tpi), $"{name}: in_closure_tpi p={p} mask={mask}");
                                Assert.True(wantInside == env.inside_tpi(p, mask, ref tpi), $"{name}: inside_tpi p={p} mask={mask}");
                                checks++;
                            }
                        }
                    }
                    // (2) the point of the line (a, b) and a facet plane
                    Dy den = Dot(n1, Sub(D(b), D(a)));
                    if (den.Sign != 0) {
                        Dy num = Dot(n1, Sub(D(r1), D(a)));
                        Dy[] N = Add(Scale(den, D(a)), Scale(num, Sub(D(b), D(a))));
                        IndirectPredicates.Orient3dLPIPrepared lpi;
                        IndirectPredicates.Orient3dLPIPrepare(a, b, r1, s1, t1, out lpi);
                        for (int p = 0; p < np; ++p) {
                            int nf = env.FacetCount(p);
                            var side = new int[nf];
                            for (int f = 0; f < nf; ++f) {
                                env.GetFacet(p, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                                side[f] = SideOfRational(N, den, q0, q1, q2);
                                if (side[f] == 0) zeroSeen.Add("lpi");
                            }
                            foreach (int mask in new[] { 0, (1 << nf) - 1, rand.Next(1 << nf), rand.Next(1 << nf) }) {
                                bool wantClosure = true, wantInside = true;
                                for (int f = 0; f < nf; ++f) if ((mask >> f & 1) != 0) { if (side[f] > 0) wantClosure = false; if (side[f] >= 0) wantInside = false; }
                                Assert.True(wantClosure == env.in_closure_lpi(p, mask, ref lpi), $"{name}: in_closure_lpi p={p} mask={mask}");
                                Assert.True(wantInside == env.inside_lpi(p, mask, ref lpi), $"{name}: inside_lpi p={p} mask={mask}");
                                checks++;
                            }
                        }
                    }
                }
            }
            Assert.True(zeroSeen.Contains("tpi") && zeroSeen.Contains("lpi"), "points on facet planes occur");
            Assert.True(checks > 2000, $"{checks} checks");
        }

        // apex: a point strictly off the triangle's plane (any one gives the same side tests); no normal, no such point
        [Fact]
        public void Apex_IsOffThePlane_AndThrowsWhereNoPointCanBeFound()
        {
            Vector3d a = new Vector3d(1, 2, 3), b = new Vector3d(4, 2, 3.5), c = new Vector3d(1.5, 6, -1);
            Vector3d N = (b - a).Cross(c - a);
            Vector3d top = PolyhedralEnvelope.apex(a, b, c, N);
            Assert.NotEqual(0, ExactPredicates.Orient3d(a, b, c, top));
            // a flat triangle far from the origin: the offset L n is below the spacing of the coordinates for k = 1, 2, 4 (the loop has to double)
            Vector3d fa = new Vector3d(0, 0, 1e17), fb = new Vector3d(1, 0, 1e17), fc = new Vector3d(0, 1, 1e17);
            Vector3d ftop = PolyhedralEnvelope.apex(fa, fb, fc, new Vector3d(0, 0, 1));
            Assert.NotEqual(0, ExactPredicates.Orient3d(fa, fb, fc, ftop));
            Assert.True(ftop.z != 1e17);
            // a zero normal: the offset is zero for every k, the loop ends in the exception after about a thousand doublings
            var ex = Assert.Throws<InvalidOperationException>(() => PolyhedralEnvelope.apex(a, b, c, Vector3d.Zero));
            Assert.Contains("no point off the triangle's plane", ex.Message);
        }

        // A chain of overlapping cubes (the union is covered) with distractor cubes whose boxes meet the triangles' boxes but
        // which the triangle misses (all three vertices beyond one of their facets): such a polyhedron must be dropped, its
        // partial facet masks would put points outside its closure into the exit tests of the edges.
        [Fact]
        public void ContainsTriangle_DistractorCubesTheTriangleMisses_AreDropped()
        {
            double eps = 1.0, u = eps / Math.Sqrt(3);
            var rand = new Random(41);
            int accepted = 0, total = 0;
            for (int scene = 0; scene < 40; ++scene) {
                var centres = new List<Vector3d> { new Vector3d(0, 0, 0), new Vector3d(1.5 * u, 0.5 * u, 0), new Vector3d(3 * u, 0.5 * u, 0), new Vector3d(4.5 * u, 0.5 * u, 0) };
                int chain = centres.Count;
                for (int d = 0; d < 3; ++d)
                    centres.Add(new Vector3d((rand.NextDouble() * 7 - 1) * u, (rand.NextDouble() * 7 - 3) * u, (rand.NextDouble() * 6 - 3) * u));
                var env = new PolyhedralEnvelope(Soup(centres.Select(c => new[] { c, c, c })), eps);
                if (env.Status != EnvelopeStatus.Ready) continue;
                Func<Vector3d> inChain = () => { Vector3d c = centres[rand.Next(chain)]; return c + u * new Vector3d(rand.NextDouble() * 1.8 - 0.9, rand.NextDouble() * 1.8 - 0.9, rand.NextDouble() * 1.8 - 0.9); };
                for (int k = 0; k < 30; ++k) {
                    Vector3d a = inChain(), b = inChain(), c = inChain();
                    bool want = OracleTriangle(env, a, b, c);
                    Assert.True(want == env.ContainsTriangle(a, b, c), $"scene {scene}: ({a.x:R},{a.y:R},{a.z:R}) ({b.x:R},{b.y:R},{b.z:R}) ({c.x:R},{c.y:R},{c.z:R}), oracle {want}");
                    total++; if (want) accepted++;
                }
            }
            Assert.True(accepted > total / 10 && accepted < total, $"{accepted} of {total} accepted");
        }

        [Fact]
        public void Envelope4Helpers_ExactSignBoxExtremaPlaneAndFacetFilters()
        {
            // 1. normal_signs across all 8 octants and zero-component boundaries (strictly > 0 vs == 0 vs < 0).
            for (int bits = 0; bits < 8; ++bits) {
                double nx = (bits & 1) != 0 ? 2.0 : -2.0;
                double ny = (bits & 2) != 0 ? 3.0 : -3.0;
                double nz = (bits & 4) != 0 ? 5.0 : -5.0;
                Vector3d n = new Vector3d(nx, ny, nz);
                Vector3d u = Math.Abs(nx) < Math.Abs(ny) ? Vector3d.AxisX : Vector3d.AxisY;
                Vector3d e1 = n.Cross(u);
                Vector3d e2 = n.Cross(e1);
                // (e1) x (e2) = |e1|^2 * n, so its component signs match n exactly.
                Assert.Equal((byte)bits, PolyhedralEnvelope.normal_signs(Vector3d.Zero, e1, e2));
            }
            // Zero-component boundaries: axis-aligned planes have two zero components and one +/- component.
            Assert.Equal((byte)4, PolyhedralEnvelope.normal_signs(Vector3d.Zero, Vector3d.AxisX, Vector3d.AxisY)); // (0,0,+1)
            Assert.Equal((byte)0, PolyhedralEnvelope.normal_signs(Vector3d.Zero, Vector3d.AxisY, Vector3d.AxisX)); // (0,0,-1)
            Assert.Equal((byte)1, PolyhedralEnvelope.normal_signs(Vector3d.Zero, Vector3d.AxisY, Vector3d.AxisZ)); // (+1,0,0)
            Assert.Equal((byte)0, PolyhedralEnvelope.normal_signs(Vector3d.Zero, Vector3d.AxisZ, Vector3d.AxisY)); // (-1,0,0)
            Assert.Equal((byte)2, PolyhedralEnvelope.normal_signs(Vector3d.Zero, Vector3d.AxisZ, Vector3d.AxisX)); // (0,+1,0)
            Assert.Equal((byte)0, PolyhedralEnvelope.normal_signs(Vector3d.Zero, Vector3d.AxisX, Vector3d.AxisZ)); // (0,-1,0)

            // 2. box_extrema across all 8 sign masks.
            for (byte bits = 0; bits < 8; ++bits) {
                PolyhedralEnvelope.box_extrema(bits, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, out Vector3d cmin, out Vector3d cmax);
                Assert.Equal((bits & 1) != 0 ? 1.0 : 4.0, cmin.x);
                Assert.Equal((bits & 1) != 0 ? 4.0 : 1.0, cmax.x);
                Assert.Equal((bits & 2) != 0 ? 2.0 : 5.0, cmin.y);
                Assert.Equal((bits & 2) != 0 ? 5.0 : 2.0, cmax.y);
                Assert.Equal((bits & 4) != 0 ? 3.0 : 6.0, cmin.z);
                Assert.Equal((bits & 4) != 0 ? 6.0 : 3.0, cmax.z);
            }

            // 3. plane_misses_box: strictly +, strictly -, touching cmin == 0, touching cmax == 0, straddling.
            // Plane x + y + z = 0: a=(0,0,0), b=(1,-1,0), c=(0,1,-1) => (b-a)x(c-a) = (+1,+1,+1) => signs = 7.
            Vector3d pa = Vector3d.Zero, pb = new Vector3d(1, -1, 0), pc = new Vector3d(0, 1, -1);
            byte pSigns = PolyhedralEnvelope.normal_signs(pa, pb, pc);
            Assert.Equal((byte)7, pSigns);
            Assert.True(PolyhedralEnvelope.plane_misses_box(pa, pb, pc, pSigns, 0.1, 0.1, 0.1, 1.0, 1.0, 1.0));   // cmin > 0
            Assert.True(PolyhedralEnvelope.plane_misses_box(pa, pb, pc, pSigns, -2.0, -2.0, -2.0, -0.1, -0.1, -0.1)); // cmax < 0
            Assert.False(PolyhedralEnvelope.plane_misses_box(pa, pb, pc, pSigns, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0));  // cmin == 0
            Assert.False(PolyhedralEnvelope.plane_misses_box(pa, pb, pc, pSigns, -1.0, -1.0, -1.0, 0.0, 0.0, 0.0)); // cmax == 0
            Assert.False(PolyhedralEnvelope.plane_misses_box(pa, pb, pc, pSigns, -1.0, -1.0, -1.0, 1.0, 1.0, 1.0)); // straddles

            // 4. pair_box_meets_plane: disjoint X/Y/Z, touching X/Y/Z, plane miss, and exact intersection coordinates.
            var unit = new AxisAlignedBox3d(new Vector3d(-1, -1, -1), new Vector3d(1, 1, 1));
            Assert.False(PolyhedralEnvelope.pair_box_meets_plane(unit, new AxisAlignedBox3d(new Vector3d(2, -1, -1), new Vector3d(3, 1, 1)), unit, pa, pb, pc, pSigns, out _, out _, out _, out _, out _, out _));
            Assert.False(PolyhedralEnvelope.pair_box_meets_plane(unit, unit, new AxisAlignedBox3d(new Vector3d(-1, 2, -1), new Vector3d(1, 3, 1)), pa, pb, pc, pSigns, out _, out _, out _, out _, out _, out _));
            Assert.False(PolyhedralEnvelope.pair_box_meets_plane(unit, new AxisAlignedBox3d(new Vector3d(-1, -1, 2), new Vector3d(1, 1, 3)), unit, pa, pb, pc, pSigns, out _, out _, out _, out _, out _, out _));
            // Plane miss on non-empty intersection [0.2, 0.8]^3
            var posBox = new AxisAlignedBox3d(new Vector3d(0.2, 0.2, 0.2), new Vector3d(0.8, 0.8, 0.8));
            Assert.False(PolyhedralEnvelope.pair_box_meets_plane(unit, posBox, posBox, pa, pb, pc, pSigns, out _, out _, out _, out _, out _, out _));
            // Non-empty intersection where each of tbox, b1, b2 supplies distinct active min/max bounds
            var tb = new AxisAlignedBox3d(new Vector3d(-0.5, -2.0, -3.0), new Vector3d(3.0, 0.6, 4.0));
            var b1 = new AxisAlignedBox3d(new Vector3d(-2.0, -0.4, -2.0), new Vector3d(4.0, 2.0, 0.7));
            var b2 = new AxisAlignedBox3d(new Vector3d(-3.0, -3.0, -0.3), new Vector3d(0.5, 3.0, 3.0));
            Assert.True(PolyhedralEnvelope.pair_box_meets_plane(tb, b1, b2, pa, pb, pc, pSigns,
                out double ix0, out double iy0, out double iz0, out double ix1, out double iy1, out double iz1));
            Assert.Equal(-0.5, ix0); Assert.Equal(-0.4, iy0); Assert.Equal(-0.3, iz0);
            Assert.Equal(0.5, ix1); Assert.Equal(0.6, iy1); Assert.Equal(0.7, iz1);
            // Touching single-point intersection (0,0,0) on the plane: x0 == x1, y0 == y1, z0 == z1
            Assert.True(PolyhedralEnvelope.pair_box_meets_plane(
                new AxisAlignedBox3d(new Vector3d(-1, -1, -1), Vector3d.Zero),
                new AxisAlignedBox3d(Vector3d.Zero, new Vector3d(1, 1, 1)),
                unit, pa, pb, pc, pSigns, out ix0, out iy0, out iz0, out ix1, out iy1, out iz1));
            Assert.Equal(0.0, ix0); Assert.Equal(0.0, ix1);

            // 5. boxes_meet: all 6 separating faces + all 6 touching-boundary equalities (two opposite corners).
            Assert.True(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(1, 1, 1), new Vector3d(2, 2, 2))));
            Assert.True(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(-2, -2, -2), new Vector3d(-1, -1, -1))));
            Assert.False(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(1.1, -1, -1), new Vector3d(2, 1, 1))));
            Assert.False(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(-2, -1, -1), new Vector3d(-1.1, 1, 1))));
            Assert.False(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(-1, 1.1, -1), new Vector3d(1, 2, 1))));
            Assert.False(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(-1, -2, -1), new Vector3d(1, -1.1, 1))));
            Assert.False(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(-1, -1, 1.1), new Vector3d(1, 1, 2))));
            Assert.False(PolyhedralEnvelope.boxes_meet(unit, new AxisAlignedBox3d(new Vector3d(-1, -1, -2), new Vector3d(1, 1, -1.1))));

            // 6. filter_pair_facets on a 2-cube polyhedron envelope (p = 0 at origin, p = 1 at x = 2).
            double eps = 0.2;
            var cubeEnv = new PolyhedralEnvelope(Soup(new[] {
                new[] { Vector3d.Zero, Vector3d.Zero, Vector3d.Zero },
                new[] { new Vector3d(2, 0, 0), new Vector3d(2, 0, 0), new Vector3d(2, 0, 0) }
            }), eps);
            Assert.Equal(EnvelopeStatus.Ready, cubeEnv.Status);
            int nf = cubeEnv.FacetCount(0);
            Assert.Equal(6, nf);
            int signBase = 8; // non-zero signBase tests signBase + f indexing
            var fSigns = new byte[signBase + nf];
            int plusXBit = 0, plusYBit = 0;
            double xFace = 0, yFace = 0;
            for (int f = 0; f < nf; ++f) {
                cubeEnv.GetFacet(0, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                byte sg = PolyhedralEnvelope.normal_signs(q0, q1, q2);
                fSigns[signBase + f] = sg;
                if (sg == 1 && q0.x > 0) { plusXBit = 1 << f; xFace = q0.x; }
                if (sg == 2 && q0.y > 0) { plusYBit = 1 << f; yFace = q0.y; }
            }
            Assert.True(plusXBit != 0 && plusYBit != 0);
            int bothMask = plusXBit | plusYBit;
            // Box strictly outside +x facet -> returns 0 immediately (closure(p) n B empty)
            Assert.Equal(0, cubeEnv.filter_pair_facets(0, bothMask, fSigns, signBase, xFace + 0.01, -0.01, -0.01, xFace + 0.05, 0.01, 0.01));
            // Box straddling +x facet (sets kept = plusXBit) while strictly outside +y facet (cmin > 0) -> must still return 0
            Assert.Equal(0, cubeEnv.filter_pair_facets(0, bothMask, fSigns, signBase, xFace - 0.01, yFace + 0.01, -0.01, xFace + 0.01, yFace + 0.05, 0.01));
            // Box strictly inside +x and +y facets -> returns 0 (neither plane touches B)
            Assert.Equal(0, cubeEnv.filter_pair_facets(0, bothMask, fSigns, signBase, -0.01, -0.01, -0.01, 0.01, 0.01, 0.01));
            // Box straddling +x facet but strictly inside +y facet -> keeps ONLY plusXBit
            Assert.Equal(plusXBit, cubeEnv.filter_pair_facets(0, bothMask, fSigns, signBase, xFace - 0.01, -0.01, -0.01, xFace + 0.01, 0.01, 0.01));
            // Box touching +x facet from outside (cmin == 0) and touching +y facet from inside (cmax == 0) -> keeps both bits
            Assert.Equal(bothMask, cubeEnv.filter_pair_facets(0, bothMask, fSigns, signBase, xFace, yFace - 0.02, -0.01, xFace + 0.02, yFace, 0.01));
            // Polyhedron p = 1 (centered at x = 2) tests non-zero p * MaxFacets indexing
            var fSigns1 = new byte[signBase + nf];
            int plusXBit1 = 0;
            double xFace1 = 0;
            for (int f = 0; f < nf; ++f) {
                cubeEnv.GetFacet(1, f, out Vector3d q0, out Vector3d q1, out Vector3d q2);
                byte sg = PolyhedralEnvelope.normal_signs(q0, q1, q2);
                fSigns1[signBase + f] = sg;
                if (sg == 1 && q0.x > 2.0) { plusXBit1 = 1 << f; xFace1 = q0.x; }
            }
            Assert.True(plusXBit1 != 0);
            Assert.Equal(plusXBit1, cubeEnv.filter_pair_facets(1, plusXBit1, fSigns1, signBase, xFace1 - 0.01, -0.01, -0.01, xFace1 + 0.01, 0.01, 0.01));
            Assert.Equal(0, cubeEnv.filter_pair_facets(1, plusXBit1, fSigns1, signBase, xFace - 0.01, -0.01, -0.01, xFace + 0.01, 0.01, 0.01));
        }
    }
}
