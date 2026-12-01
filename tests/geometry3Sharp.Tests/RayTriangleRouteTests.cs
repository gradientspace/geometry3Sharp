using System;
using System.Collections.Generic;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The route of IntrRay3Triangle3's parameters as its class remarks document it (#1705): t and the barycentrics are the double
    /// quotients of the power-of-two-scaled values, or the exact quotients (each rounded once) where D . N cancels (|D . N| &lt; 2^-26 S),
    /// is below 2^-900, a scaled component is subnormal, t's numerator cancels against its bound (9 u SQ + 2^-1070) |D| > 2^-24 |Q| DdN,
    /// or (for the barycentrics only) a barycentric numerator does, per edge or jointly onto the third edge. The accuracy tests
    /// (RayTriangleTiltedShallowTests) check the bounds, but the real rounding is far below the worst case, so a gate that is too loose or
    /// too tight by a term passes them; this test pins the route itself, bit for bit, on inputs spread around every gate's threshold: where
    /// the documented route is exact, the result is the exact quotient; where it is the double one, the result is that double. The
    /// double route here is the documented formula (the same operations in the same order, written out from the remarks).
    /// </summary>
    public class RayTriangleRouteTests
    {
        const double U = 1.1102230246251565e-16;
        const double ShallowRatio = 1.4901161193847656e-08, NumeratorError = 9 * U, UnderflowError = 7.9050503334599447e-323,
            RelativeError = 5.9604644775390625e-08, ReliableDdN = 1.1830521861667747e-271, MinNormal = 2.2250738585072014e-308;

        static double MaxAbs(Vector3d v) => Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)));

        // the power of two 2^-e that brings the largest component into [1, 2), as an exponent (0 for none or a non-finite one)
        static int Exponent(double m)
        {
            if (!(m > 0) || !(m <= double.MaxValue)) return 0;
            // (the binary exponent of m, also for a subnormal m; net48 has no Math.ILogB)
            int e = (int)((BitConverter.DoubleToInt64Bits(m) >> 52) & 0x7FF);
            if (e == 0) return -((int)((BitConverter.DoubleToInt64Bits(m * Pow2(64)) >> 52) & 0x7FF) - 64 - 1023);
            return -(e - 1023);
        }

        // x 2^e in two exact steps (as the class: 2^e itself can be out of range)
        static double Pow2(int e) => BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);      // (exactly, e in [-1022, 1023])
        static double ScaleB(double x, int e) => ExactPoint3.ScaleB(x, e);
        static double Scaled(double x, int e) { int h = e / 2; return x * Pow2(h) * Pow2(e - h); }
        static Vector3d Scaled(Vector3d v, int e) => new Vector3d(Scaled(v.x, e), Scaled(v.y, e), Scaled(v.z, e));

        static bool Subnormal(Vector3d v) =>
            (v.x != 0 && Math.Abs(v.x) < MinNormal) || (v.y != 0 && Math.Abs(v.y) < MinNormal) || (v.z != 0 && Math.Abs(v.z) < MinNormal);

        static double Terms(Vector3d a, Vector3d b, Vector3d c) =>
            Math.Abs(a.x) * (Math.Abs(b.y * c.z) + Math.Abs(b.z * c.y)) + Math.Abs(a.y) * (Math.Abs(b.z * c.x) + Math.Abs(b.x * c.z))
            + Math.Abs(a.z) * (Math.Abs(b.x * c.y) + Math.Abs(b.y * c.x));

        // the documented t and barycentrics of a hit (false for a miss), from the oracle's decision and exact quotients
        static bool Documented(Vector3d o, Vector3d d, Vector3d a, Vector3d b, Vector3d c, out double t, out double b1, out double b2)
        {
            t = b1 = b2 = 0;
            int h = ExactRayTriangleDirectionTests.Oracle(o, d, a, b, c);
            if (h == ExactRayTriangle.Miss) return false;
            bool atOrigin = h == ExactRayTriangle.AtOrigin;
            ExactRayTriangleDirectionTests.ExactParameters(o, d, a, b, c, out double te, out double b1e, out double b2e);
            te = Math.Max(0, te); if (double.IsInfinity(te)) te = double.MaxValue;
            b1e = Math.Max(0, b1e); b2e = Math.Max(0, b2e);
            Vector3d diff = o - a, edge1 = b - a, edge2 = c - a;
            int se = Exponent(Math.Max(MaxAbs(edge1), MaxAbs(edge2)));
            if (se != 0) { diff = Scaled(diff, se); edge1 = Scaled(edge1, se); edge2 = Scaled(edge2, se); }
            Vector3d normal = edge1.Cross(edge2);
            Vector3d dir = d;
            int de = Exponent(MaxAbs(dir));
            if (de != 0) dir = new Vector3d(ScaleB(dir.x, de), ScaleB(dir.y, de), ScaleB(dir.z, de));
            double DdN = Math.Abs(dir.Dot(normal)), inv = 1 / DdN;
            double S = Terms(dir, edge1, edge2);
            if (!(DdN >= ReliableDdN) || !(DdN >= ShallowRatio * S) || Subnormal(dir) || Subnormal(edge1) || Subnormal(edge2) || Subnormal(diff)) {
                t = atOrigin ? 0 : te; b1 = b1e; b2 = b2e;
                return true;
            }
            if (!atOrigin) {
                double SQ = Terms(diff, edge1, edge2);
                if (!((NumeratorError * SQ + UnderflowError) * MaxAbs(dir) <= RelativeError * MaxAbs(diff) * DdN)) {
                    t = te; b1 = b1e; b2 = b2e;
                    return true;
                }
                t = Math.Abs(diff.Dot(normal)) * inv;
                if (double.IsNaN(t) || double.IsInfinity(t)) {
                    // (the guard: a far origin against a small triangle overflows the scaled diff, SQ is infinite and passes the t gate)
                    t = te; b1 = b1e; b2 = b2e;
                    return true;
                }
                if (de != 0 || se != 0) { t = ScaleB(t, de - se); if (double.IsInfinity(t)) t = double.MaxValue; }
            }
            Vector3d cr = diff.Cross(edge2);
            double n1 = Math.Abs(dir.Dot(cr));
            cr = edge1.Cross(diff);
            double n2 = Math.Abs(dir.Dot(cr));
            bool third = n1 + n2 > DdN;
            if (third) { double sum = n1 + n2; b1 = n1 / sum; b2 = n2 / sum; }
            else { b1 = n1 * inv; b2 = n2 * inv; }
            double SB1 = Terms(dir, diff, edge2), SB2 = Terms(dir, edge1, diff);
            double e1m = MaxAbs(edge1), e2m = MaxAbs(edge2), scale = (Math.Max(e1m, e2m) + MaxAbs(diff)) * DdN;
            if (!((NumeratorError * SB1 + UnderflowError) * e1m <= RelativeError * scale)
                || !((NumeratorError * SB2 + UnderflowError) * e2m <= RelativeError * scale)
                || (third && !((NumeratorError * (SB1 + SB2) + 2 * UnderflowError) * Math.Max(e1m, e2m) <= RelativeError * scale))) {
                b1 = b1e; b2 = b2e;
            }
            return true;
        }

        static double Mag(Random r, int lo, int hi) => ScaleB(r.NextDouble() + 0.5, -r.Next(lo, hi)) * (r.Next(2) == 0 ? 1 : -1);

        // inputs around the gates: tilted planes at 2^-16 .. 2^-34 (the D . N filter), rays along an axis in a plane through it (the t
        // gate), an origin along an edge with small terms (the filter against the t gate), needles hit near their long edge (the
        // third-edge gate), far origins (the barycentric gates), components of random magnitudes 2^0 .. 2^-45 (any single term
        // dominating), and components spanning more than 1000 binades (a scaled subnormal component)
        static IEnumerable<Vector3d[]> Inputs(int seed, int count)
        {
            var r = new Random(seed);
            for (int it = 0; it < count; ++it) {
                Func<Vector3d> p = () => new Vector3d(r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2);
                Vector3d a, b, c, x;
                int kind = it % 7;
                if (kind == 2) {
                    int ax = r.Next(3);
                    a = p(); b = a + new Vector3d(1 + r.NextDouble(), Mag(r, 10, 40), Mag(r, 10, 40));
                    c = a + new Vector3d(r.NextDouble() * 2 - 1, 0.5 + r.NextDouble(), r.NextDouble() * 2 - 1);
                    Func<Vector3d, Vector3d> perm = v => ax == 0 ? v : ax == 1 ? new Vector3d(v.z, v.x, v.y) : new Vector3d(v.y, v.z, v.x);
                    a = perm(a); b = perm(b); c = perm(c);
                } else if (kind == 3) {
                    a = p(); b = p(); c = a + ScaleB(1, -r.Next(10, 40)) * p().Normalized;
                } else if (kind == 5) {
                    a = new Vector3d(Mag(r, 0, 45), Mag(r, 0, 45), Mag(r, 0, 45));
                    b = a + new Vector3d(Mag(r, 0, 45), Mag(r, 0, 45), Mag(r, 0, 45));
                    c = a + new Vector3d(Mag(r, 0, 45), Mag(r, 0, 45), Mag(r, 0, 45));
                } else if (kind == 6) {
                    // (one component of an edge or of the direction about 2^-1000 against the others)
                    a = p(); b = p(); c = p();
                    double tiny = ScaleB(r.NextDouble() + 0.5, -r.Next(1000, 1060));
                    switch (r.Next(3)) { case 0: b.x = a.x + tiny; break; case 1: c.y = a.y + tiny; break; default: c.z = a.z + tiny; break; }
                } else {
                    a = p(); b = p(); c = p();
                }
                Vector3d n = (b - a).Cross(c - a);
                if (!(n.Length > 0)) continue;
                n = n.Normalized;
                double s = 0.05 + 0.6 * r.NextDouble(), t = 0.05 + 0.9 * r.NextDouble() * (1 - s);
                if (kind == 3) t = 0.99 * (1 - s) + 0.01 * r.NextDouble() * (1 - s);      // (near the long edge b - c)
                x = a + s * (b - a) + t * (c - a);
                Vector3d inPlane = (r.NextDouble() - 0.5) * (b - a) + (r.NextDouble() - 0.5) * (c - a);
                if (kind == 1) { int ax = r.Next(3); inPlane = ax == 0 ? Vector3d.AxisX : ax == 1 ? Vector3d.AxisY : Vector3d.AxisZ; inPlane -= inPlane.Dot(n) * n; }
                if (!(inPlane.Length > 0)) continue;
                inPlane = inPlane.Normalized;
                Vector3d d = inPlane + ScaleB(r.NextDouble() + 0.5, -r.Next(kind == 0 || kind == 1 ? 14 : 0, 36)) * (r.Next(2) == 0 ? 1 : -1) * n;
                if (kind == 6 && r.Next(2) == 0) d.z = ScaleB(r.NextDouble() + 0.5, -r.Next(1000, 1060));
                double back = kind == 4 ? ScaleB(1, r.Next(10, 40)) : 0.5 + r.NextDouble();
                Vector3d o = x - d * back;
                yield return new[] { o, d, a, b, c };
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void ParametersFollowTheDocumentedRoute_BitForBit(int seed)
        {
            int hits = 0;
            foreach (var v in Inputs(1990 + seed, 5000)) {
                Vector3d o = v[0], d = v[1], a = v[2], b = v[3], c = v[4];
                bool doc = Documented(o, d, a, b, c, out double t, out double b1, out double b2);
                var q = new IntrRay3Triangle3(new Ray3d(o, d, true), new Triangle3d(a, b, c));
                string at = "o " + o.ToString("R") + " d " + d.ToString("R") + " tri " + a.ToString("R") + " " + b.ToString("R") + " " + c.ToString("R");
                Assert.True(doc == q.Find(), at);
                if (!doc) continue;
                hits++;
                Assert.True(t == q.RayParameter, at + ": t " + q.RayParameter.ToString("R") + ", documented " + t.ToString("R"));
                Assert.True(b1 == q.TriangleBaryCoords.y && b2 == q.TriangleBaryCoords.z && Math.Max(0, 1 - b1 - b2) == q.TriangleBaryCoords.x,
                    at + ": barycentrics " + q.TriangleBaryCoords.ToString("R") + ", documented " + b1.ToString("R") + ", " + b2.ToString("R"));
                // the static form takes the same route for t
                Ray3d ray = new Ray3d(o, d, true);
                Assert.True(IntrRay3Triangle3.Intersects(ref ray, ref a, ref b, ref c, out double ts));
                Assert.True(t == ts, at + ": static t " + ts.ToString("R"));
            }
            Assert.True(hits > 3000, hits + " hits");
        }

        // inputs at the ranges of the scaling and of the subnormal check: triangles with coordinates near 2^990 (the largest component
        // times 2^64 overflows) and in the subnormal range (all coordinates below 2^-1022, the scaling's subnormal path), edges whose
        // components span about 600 binades, needles whose edges differ by 2^520 .. 2^890, a direction or an origin offset with a component of exactly 2^-1022 (the least normal)
        // or of a scaled subnormal in any position, and hits exactly on the third edge at rational positions (b1 + b2 = 1 exactly, where
        // the normalisation onto the edge and the plain quotient can differ in the last bit)
        static IEnumerable<Vector3d[]> RangeInputs(int seed)
        {
            var r = new Random(seed);
            // (review of #1997) a far origin against a small triangle: the scaled diff overflows, only the guard of a non-finite t routes it
            // to the exact t = 2^1000
            yield return new[] { new Vector3d(Math.Pow(2, -102), Math.Pow(2, -102), Math.Pow(2, 1000)), new Vector3d(0, 0, -1),
                Vector3d.Zero, new Vector3d(Math.Pow(2, -100), 0, 0), new Vector3d(0, Math.Pow(2, -100), 0) };
            Func<Vector3d> p = () => new Vector3d(r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2, r.NextDouble() * 4 - 2);
            Func<int, Vector3d, Vector3d> perm = (k, v) => k == 0 ? v : k == 1 ? new Vector3d(v.z, v.x, v.y) : new Vector3d(v.y, v.z, v.x);
            for (int it = 0; it < 800; ++it) {
                int kind = it % 8;
                if (kind == 6) {
                    // (an origin within 2^-1018 of V0, a shallow ray into the triangle: |Q| is so small that the gates' underflow term
                    // 2^-1070 is of the size of 9 u SQ and moves the t gate's threshold by about a factor 2)
                    Vector3d a6 = Vector3d.Zero, b6 = p(), c6 = p();
                    Vector3d n6 = b6.Cross(c6);
                    if (!(n6.Length > 0.1)) continue;
                    n6 = n6.Normalized;
                    Func<double> sg = () => r.Next(2) == 0 ? 1 : -1;
                    Vector3d o6 = Math.Pow(2, -1018) * new Vector3d((1 + r.NextDouble()) * sg(), (1 + r.NextDouble()) * sg(), (1 + r.NextDouble()) * sg());
                    double h6 = o6.Dot(n6);
                    Vector3d in6 = (b6.Normalized + c6.Normalized).Normalized;
                    Vector3d d6 = in6 - Math.Sign(h6) * ExactPoint3.ScaleB(r.NextDouble() + 0.5, -r.Next(22, 29)) * n6;
                    yield return new[] { o6, d6, a6, b6, c6 };
                    continue;
                }
                if (kind == 7) {
                    // (a huge triangle, largest component about 2^970 .. 2^1000, one edge component 2^-1030 .. 2^-1060 of it: subnormal after
                    // the scaling by the largest one (the exact route), normal after a scaling by 2^-960 only)
                    double big = ExactPoint3.ScaleB(1, r.Next(970, 1001));
                    Vector3d a7 = p() * big;
                    a7.y = 0;      // (so that the tiny component of the edge is exact: added to a coordinate of size big it would round away)
                    Vector3d b7 = a7 + new Vector3d((1 + r.NextDouble()) * big, ExactPoint3.ScaleB(r.NextDouble() + 0.5, -r.Next(1030, 1060)) * big, r.NextDouble() * big);
                    Vector3d c7 = a7 + p() * big;
                    Vector3d n7 = ((b7 - a7) / big).Cross((c7 - a7) / big);      // (in units of big: the products themselves would overflow)
                    if (!(n7.Length > 0)) continue;
                    Vector3d x7 = a7 + 0.3 * (b7 - a7) + 0.3 * (c7 - a7), d7 = (p() + 0.5 * n7.Normalized).Normalized;
                    yield return new[] { x7 - d7 * big, d7, a7, b7, c7 };
                    continue;
                }
                Vector3d a, b, c, x, d;
                double scale = 1;
                if (kind == 0) scale = ScaleB(1, r.Next(960, 1000));
                if (kind == 1) scale = ScaleB(1, -r.Next(1062, 1068));
                a = p() * scale; b = p() * scale; c = p() * scale;
                if (kind == 1) { a = new Vector3d(0, 0, 0); b = new Vector3d(r.Next(60, 120), r.Next(-20, 20), r.Next(-20, 20)) * scale; c = new Vector3d(r.Next(-20, 20), r.Next(60, 120), r.Next(-20, 20)) * scale; }
                if (kind == 2) { int k = r.Next(3); b = a + perm(k, new Vector3d(1 + r.NextDouble(), ScaleB(r.NextDouble() + 0.5, -r.Next(590, 610)), r.NextDouble())); }
                if (kind == 2 && it % 12 == 8) {
                    // (a needle whose short edge is 2^-520 .. 2^-890 of its long one: scaled by the long edge its products stay in range;
                    // the scaling by the short one would overflow them)
                    // (too thin for a rounded ray: the ray hits the long edge exactly, at x = L / 4, from an origin within a factor 2 of x in
                    // every coordinate, so that d = x - o and o + d = x are exact; t = 1, the barycentric of the long edge 1/4)
                    Vector3d L = new Vector3d(1 + r.NextDouble(), 1 + r.NextDouble(), 1 + r.NextDouble()) * 2, sh = ScaleB(1, -r.Next(520, 890)) * p();
                    a = new Vector3d(0, 0, 0);
                    bool first = r.Next(2) == 0;      // (the short edge first or second: the scaling takes the larger)
                    b = first ? sh : L; c = first ? L : sh;
                    Vector3d xe = L * 0.25;
                    Vector3d oe = new Vector3d(xe.x * (0.6 + 0.8 * r.NextDouble()), xe.y * (0.6 + 0.8 * r.NextDouble()), xe.z * (0.6 + 0.8 * r.NextDouble()));
                    yield return new[] { oe, xe - oe, a, b, c };
                    continue;
                }
                Vector3d n = (b - a).Cross(c - a);
                if (kind != 1 && !(n.Length > 0)) continue;
                double s = 0.05 + 0.6 * r.NextDouble(), t = 0.05 + 0.9 * r.NextDouble() * (1 - s);
                if (kind == 5) {
                    // (on the third edge: a triangle of small integers, the point i/m of the way from b to c, a vertical ray)
                    int m = r.Next(3, 40), i = r.Next(1, m);
                    a = new Vector3d(0, 0, 0); b = new Vector3d(m, 0, r.Next(-3, 4)); c = new Vector3d(0, m, r.Next(-3, 4));
                    x = b + (c - b) * ((double)i / m);
                    d = new Vector3d(r.Next(-3, 4) * 0.125, r.Next(-3, 4) * 0.125, -1);
                    yield return new[] { x - d * 2, d, a, b, c };
                    continue;
                }
                x = a + s * (b - a) + t * (c - a);
                d = kind == 1 ? new Vector3d(r.NextDouble() - 0.5, r.NextDouble() - 0.5, -1) : (p() + 0.3 * n.Normalized).Normalized;
                if (kind == 3) {
                    // (the largest component of the direction in [1, 2), so its scaling is 1 and the least normal 2^-1022 stays exactly that)
                    d = d / MaxAbs(d) * 1.5;
                    int k = r.Next(3); if (k == 0) d.x = 2.2250738585072014e-308; else if (k == 1) d.y = 2.2250738585072014e-308; else d.z = 2.2250738585072014e-308;
                    if (MaxAbs(d) < 1) continue;
                }
                if (kind == 4) {
                    // (one component of the direction below 2^-1000 of the others, at a random position: a scaled subnormal in dir)
                    double tiny = ScaleB(r.NextDouble() + 0.5, -r.Next(1023, 1070));
                    int k = r.Next(3); if (k == 0) d.x = tiny; else if (k == 1) d.y = tiny; else d.z = tiny;
                }
                Vector3d o = x - d * (kind == 1 ? scale * 50 : 0.5 + r.NextDouble());
                yield return new[] { o, d, a, b, c };
            }
        }

        [Fact]
        public void ParametersFollowTheDocumentedRoute_AtTheRangesOfTheScaling()
        {
            int hits = 0;
            foreach (var v in RangeInputs(7)) {
                Vector3d o = v[0], d = v[1], a = v[2], b = v[3], c = v[4];
                bool doc = Documented(o, d, a, b, c, out double t, out double b1, out double b2);
                var q = new IntrRay3Triangle3(new Ray3d(o, d, true), new Triangle3d(a, b, c));
                string at = "o " + o.ToString("R") + " d " + d.ToString("R") + " tri " + a.ToString("R") + " " + b.ToString("R") + " " + c.ToString("R");
                Assert.True(doc == q.Find(), at);
                if (!doc) continue;
                hits++;
                Assert.True(t == q.RayParameter, at + ": t " + q.RayParameter.ToString("R") + ", documented " + t.ToString("R"));
                Assert.True(b1 == q.TriangleBaryCoords.y && b2 == q.TriangleBaryCoords.z,
                    at + ": barycentrics " + q.TriangleBaryCoords.ToString("R") + ", documented " + b1.ToString("R") + ", " + b2.ToString("R"));
            }
            Assert.True(hits > 300, hits + " hits");
        }

        // inputs exactly at a gate's threshold, where the gate's comparison (>= or <=) decides the route: a ray along x through a sliver
        // whose normal's x component cancels to exactly 2^-25 = 2^-26 S (S = 2: edge products 1 + 2^-26 and 1 - 2^-26), the same at
        // |D . N| = 2^-900 exactly (edge products 2^-880 (1 + 2^-20) and 2^-880), and an origin whose t gate is met with equality,
        // (9 u SQ + 2^-1070) |D| = 2^-24 |Q| DdN (found by bisection on the origin's x). The double route rounds N and Q . N, so its t
        // differs in the last bits from the exact quotient there: a gate that excludes its threshold takes the other route
        static IEnumerable<object[]> ThresholdInputs()
        {
            double eps = ScaleB(1, -26), y = ScaleB(1, -440), k = ScaleB(1, -20);
            // (D . N = 2^-26 S: the D . N filter's ratio)
            yield return new object[] { "ratio", new Vector3d(-0.07714979264562377, 0.28125 * (1 + eps) + 0.125, 0.28125 * (1 - eps) + 0.125),
                new Vector3d(0.0057384400402113265, 1 + eps, 1 - eps), new Vector3d(-0.016056709599412473, 1, 1) };
            // (D . N = 2^-900: the reliable D . N)
            yield return new object[] { "reliable", new Vector3d(-0.7261394885852903, (0.25 * (1 + k) + 0.46875) * y, 0.71875 * y),
                new Vector3d(1.2682407416493282, y * (1 + k), y), new Vector3d(-1.3710329683679703, y, y) };
            // (the t gate with equality)
            yield return new object[] { "t gate", new Vector3d(-0.48171135220981104, 0.375 * (1 + eps) + 0.25, 0.375 * (1 - eps) + 0.25),
                new Vector3d(-0.07069110740497664, 1 + eps, 1 - eps), new Vector3d(0.04745962589550048, 1, 1) };
        }

        [Fact]
        public void GatesMetWithEquality_TakeTheDoubleRoute_WithinTheBound()
        {
            var a = Vector3d.Zero;
            var d = Vector3d.AxisX;
            foreach (var v in ThresholdInputs()) {
                string name = (string)v[0];
                Vector3d o = (Vector3d)v[1], b = (Vector3d)v[2], c = (Vector3d)v[3];
                // (the input meets its gate with equality; no scaling: edges and direction in [1, 2))
                Vector3d n = b.Cross(c);
                double DdN = Math.Abs(d.Dot(n)), S = Terms(d, b, c), SQ = Terms(o, b, c);
                Assert.True(Exponent(Math.Max(MaxAbs(b), MaxAbs(c))) == 0, name);
                if (name == "ratio") Assert.True(DdN == ShallowRatio * S, name);
                if (name == "reliable") Assert.True(DdN == ReliableDdN && DdN > ShallowRatio * S, name);
                if (name == "t gate") Assert.True((NumeratorError * SQ + UnderflowError) * MaxAbs(d) == RelativeError * MaxAbs(o) * DdN, name);
                Assert.True(Documented(o, d, a, b, c, out double t, out _, out _), name);
                ExactRayTriangleDirectionTests.ExactParameters(o, d, a, b, c, out double te, out _, out _);
                // (the routes differ: the exact quotient is another double)
                Assert.True(t != te, name + ": " + t.ToString("R"));
                var q = new IntrRay3Triangle3(new Ray3d(o, d, true), new Triangle3d(a, b, c));
                Assert.True(q.Find(), name);
                Assert.True(q.RayParameter == t, name + ": t " + q.RayParameter.ToString("R") + ", double route " + t.ToString("R") + ", exact " + te.ToString("R"));
                Ray3d ray = new Ray3d(o, d, true);
                Assert.True(IntrRay3Triangle3.Intersects(ref ray, ref a, ref b, ref c, out double ts) && ts == t, name);
                // the double t within the documented bound: (9 u SQ + 2^-1070) / DdN + 2^-24 (1 + 2^-22) t* + 2 u t*
                double bound = (NumeratorError * SQ + UnderflowError) / DdN + RelativeError * (1 + ScaleB(1, -22)) * te + 2 * U * te;
                Assert.True(Math.Abs(t - te) <= bound, name + ": " + Math.Abs(t - te).ToString("R") + " > " + bound.ToString("R"));
            }
        }

        [Fact]
        public void Properties_RayAndTriangleResetTheQuery()
        {
            var tri = new Triangle3d(new Vector3d(0, 0, 0), new Vector3d(1, 0, 0), new Vector3d(0, 1, 0));
            var q = new IntrRay3Triangle3(new Ray3d(new Vector3d(0.2, 0.2, 1), new Vector3d(0, 0, -1)), tri);
            Assert.True(q.Find());
            Assert.True(q.IsSimpleIntersection);
            Assert.Equal(new Vector3d(0.2, 0.2, 1), q.Ray.Origin);
            Assert.Equal(tri.V1, q.Triangle.V1);
            // a new triangle resets the result: computed again, the ray now misses
            q.Triangle = new Triangle3d(new Vector3d(5, 5, 0), new Vector3d(6, 5, 0), new Vector3d(5, 6, 0));
            Assert.Equal(IntersectionResult.NotComputed, q.Result);
            Assert.False(q.IsSimpleIntersection);
            Assert.False(q.Find());
            Assert.False(q.IsSimpleIntersection);
        }
    }
}
