using System;
using System.Collections.Generic;
using System.Numerics;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The bounds of a window's hop (GEODESICS.md A.7, #1792) against exact arithmetic: the openings of the two ends (rule 2: each end
    /// by its own error, the crossing mirrored into the canonical frame), and the charge of an opening (rule 2 (e): the pivots, an
    /// uncertain end, the rounding margins, the gap of a snapped pivot at a flat vertex). These relax worst-case rounding bounds whose
    /// real errors are far smaller, so no run of the class sees a relaxation; here the bound is checked where it is tight. The
    /// reference is a fixed-point number of 2^-400 resolution (exact for the doubles of the inputs; the roots and quotients rounded there).
    /// </summary>
    public class PolyhedralGeodesicBoundTests
    {
        const double Eps = 1.1102230246251565E-16;

        // ---- the reference: a fixed-point number m 2^-K
        struct X
        {
            const int K = 400;
            public readonly BigInteger M;
            X(BigInteger m) { M = m; }
            public static X Of(double d)
            {
                if (d == 0) return new X(BigInteger.Zero);
                long bits = BitConverter.DoubleToInt64Bits(d);
                int exp = (int)((bits >> 52) & 0x7FF); long man = bits & 0xFFFFFFFFFFFFFL;
                if (exp == 0) exp = 1; else man |= 1L << 52;
                int e = exp - 1075 + K;          // d = man 2^(exp - 1075)
                BigInteger m = new BigInteger(man);
                m = e >= 0 ? m << e : m >> -e;
                return new X(d < 0 ? -m : m);
            }
            public static X operator +(X a, X b) => new X(a.M + b.M);
            public static X operator -(X a, X b) => new X(a.M - b.M);
            public static X operator *(X a, X b) => new X((a.M * b.M) >> K);
            public static X operator /(X a, X b) => new X((a.M << K) / b.M);
            public X Abs() => new X(BigInteger.Abs(M));
            public X Sqrt()
            {
                BigInteger n = M << K;
                if (n.Sign <= 0) return new X(BigInteger.Zero);
                BigInteger x = BigInteger.One << ((n.ToByteArray().Length * 8 + 1) / 2), y;      // (from above: the byte length bounds the bit length; net48 has no GetBitLength)
                while (true) { y = (x + n / x) >> 1; if (y >= x) return new X(x); x = y; }
            }
            public double ToDouble() => (double)(M >> (K - 200)) / Math.Pow(2, 200);
            public int CompareTo(X b) => M.CompareTo(b.M);
        }

        static X Hyp(X x, X y) => (x * x + y * y).Sqrt();
        static X Dist(X ax, X ay, X bx, X by) => Hyp(ax - bx, ay - by);

        // ---- one hop as MakeChild sets it up: the parent edge on the x axis, the origin S below it, the child's edge P -> Q above
        sealed class Hop
        {
            public double sx, sy, Px, Py, Qx, Qy, cEps; public bool aIsP;
            public double len, ex, ey, dx, dy, Ax, Ay, Bx, By, ux, uy, rx, ry, csx, csy, sgn, dHop;
            public Hop(double sx, double sy, double Px, double Py, double Qx, double Qy, bool aIsP, double extent)
            {
                this.sx = sx; this.sy = sy; this.Px = Px; this.Py = Py; this.Qx = Qx; this.Qy = Qy; this.aIsP = aIsP;
                cEps = 16 * Eps * extent;
                // (the same expressions as MakeChild)
                len = Math.Sqrt((Qx - Px) * (Qx - Px) + (Qy - Py) * (Qy - Py));
                ex = Qx - Px; ey = Qy - Py; dx = sx - Px; dy = sy - Py;
                Ax = aIsP ? Px : Qx; Ay = aIsP ? Py : Qy; Bx = aIsP ? Qx : Px; By = aIsP ? Qy : Py;
                ux = (Bx - Ax) / len; uy = (By - Ay) / len;
                rx = sx - Ax; ry = sy - Ay;
                csx = ux * rx + uy * ry; csy = -Math.Abs(ux * ry - uy * rx);
                sgn = (ux * ry - uy * rx) > 0 ? -1 : 1;
                dHop = PolyhedralGeodesicDistance.HopError(Ax, Ay, Bx, By, rx, ry, sx, sy, len, cEps);
            }
            public bool Crossing(double t, out double u) => PolyhedralGeodesicDistance.EndCrossing(sx, sy, t, dx, dy, ex, ey, len, out u, out _);

            // the exact parameter (from P, in lengths) where the ray from (ox, oy) through (t, 0) meets the line of P -> Q
            public X ExactCrossing(X ox, X oy, double t)
            {
                X px = X.Of(Px), py = X.Of(Py), qx = X.Of(Qx), qy = X.Of(Qy), tx = X.Of(t);
                X vx = tx - ox, vy = X.Of(0) - oy;
                X num = (ox - px) * vy - (oy - py) * vx, den = (qx - px) * vy - (qy - py) * vx;
                return num / den * X.Of(len);
            }

            // the exact point at the parameter u (from P) of the child's edge, and E = |S Xp| + |Xp x| - |S x| for the pivot (t, 0)
            public X ExactE(double t, X u)
            {
                X px = X.Of(Px), py = X.Of(Py), lam = u / X.Of(len);
                X x = px + lam * (X.Of(Qx) - px), y = py + lam * (X.Of(Qy) - py);
                X ox = X.Of(sx), oy = X.Of(sy), tx = X.Of(t), zero = X.Of(0);
                return Dist(ox, oy, tx, zero) + Dist(tx, zero, x, y) - Dist(ox, oy, x, y);
            }
        }

        // a face as MakeChild meets it: the parent edge from (0, 0) to (L, 0), the third vertex c = (cx, cy) above it, the origin S below; the
        // left child's edge runs from (0, 0) to c and its clip is [B0, xc], the right child's from c to (L, 0) with [xc, B1] (xc: where the ray
        // from S through c crosses the parent edge's line). Returns false when the ray through c misses the edge
        static bool Face(Random rnd, double scale, double sx, double sy, out double L, out double cx, out double cy, out double xc)
        {
            L = scale * (0.5 + rnd.NextDouble());
            cx = L * (rnd.NextDouble() * 1.4 - 0.2); cy = L * (0.05 + rnd.NextDouble());
            xc = sx + (cx - sx) * (-sy) / (cy - sy);
            return xc > 0 && xc < L;
        }

        static Hop Child(bool left, double L, double cx, double cy, double sx, double sy, bool aIsP, double extent) =>
            left ? new Hop(sx, sy, 0, 0, cx, cy, aIsP, extent) : new Hop(sx, sy, cx, cy, L, 0, aIsP, extent);

        // ---- the openings (rule 2): the true end ray through the clip end (t_k, 0), from the true origin within the hop error dHop of the
        // stored one, crosses the child's line within the opening eU_k of the computed crossing; errU (the Lipschitz bound of the charge) is
        // the larger. The worst displacement is perpendicular to the ray (it turns the ray about the clip end); a crossing far beyond the
        // clip end (R_c much larger than R) makes the bound tight
        // Guide claim: geodesics-and-uv#exact
        [Fact]
        public void EndOpenings_ContainTheTrueCrossing_ForTheWorstOriginDisplacement()
        {
            var rnd = new Random(1792);
            int checkedEnds = 0, tight = 0, mirrored = 0;
            for (int s = 0; s < 6000; ++s) {
                double scale = Math.Pow(10, rnd.Next(-3, 4));
                // the origin close below the edge (R small: the clip ends seen from close by) or far
                double R = scale * Math.Pow(10, -3 * rnd.NextDouble());
                double sx = scale * rnd.NextDouble(), sy = -R * (0.2 + rnd.NextDouble());
                if (!Face(rnd, scale, sx, sy, out double L, out double cx, out double cy, out double xc)) continue;
                bool left = rnd.Next(2) == 0, aIsP = rnd.Next(2) == 0;
                double lo = left ? 0 : xc, hi = left ? xc : L;
                double t0 = lo + (hi - lo) * rnd.NextDouble(), t1 = t0 + (hi - t0) * rnd.NextDouble();
                double extent = 4 * (L + Math.Abs(sx) + Math.Abs(sy));
                var h = Child(left, L, cx, cy, sx, sy, aIsP, extent);
                if (!h.Crossing(t0, out double us0) || !h.Crossing(t1, out double us1)) continue;
                if (!(us0 >= 0 && us0 <= h.len && us1 >= 0 && us1 <= h.len)) continue;
                double Rt0 = Math.Sqrt((t0 - sx) * (t0 - sx) + sy * sy), Rt1 = Math.Sqrt((t1 - sx) * (t1 - sx) + sy * sy);
                double Ec = 16 * Eps + h.dHop / Math.Max(Math.Min(Rt0, Rt1), 8 * h.cEps);       // MakeChild's angle term, no pins
                double errU = PolyhedralGeodesicDistance.EndOpenings(us0, us1, aIsP, h.csx, h.csy, h.len, Ec, h.cEps, out double eU0, out double eU1);
                double worst = 0;
                for (int k = 0; k < 2; ++k) {
                    double t = k == 0 ? t0 : t1, us = k == 0 ? us0 : us1, eU = k == 0 ? eU0 : eU1, Rk = k == 0 ? Rt0 : Rt1;
                    // the unit normal of the ray S -> (t, 0), and the true origins S -+ 0.999 dHop n
                    double nx = sy / Rk, ny = (t - sx) / Rk;
                    foreach (int sign in new[] { -1, 1 }) {
                        double ddx = sign * 0.999 * h.dHop * nx, ddy = sign * 0.999 * h.dHop * ny;
                        X ox = X.Of(sx) - X.Of(ddx), oy = X.Of(sy) - X.Of(ddy);
                        double dev = (h.ExactCrossing(ox, oy, t) - X.Of(us)).Abs().ToDouble();
                        Assert.True(dev <= eU, $"case {s} end {k} (aIsP {aIsP}): the true crossing is {dev:E3} from the computed one, beyond its opening {eU:E3}");
                        worst = Math.Max(worst, dev);
                        if (dev > 0.5 * eU) ++tight;
                    }
                    ++checkedEnds;
                }
                Assert.True(worst <= errU);
                if (!aIsP && Math.Abs(eU0 - eU1) > 0.5 * Math.Max(eU0, eU1)) ++mirrored;
            }
            Assert.True(checkedEnds > 1000, $"{checkedEnds} ends");
            Assert.True(tight > 100, $"{tight} displacements beyond half the opening: the cases are not tight enough to see a halved opening");
            Assert.True(mirrored > 30, $"{mirrored} mirrored cases with unequal ends");
        }

        // ---- the openings for a large inherited angle and grazing rays (#1936): the end ray turned by up to Ec about the origin crosses the
        // child's line within the opening of the computed crossing. The first-order Ec R^2 / h fell short by about eU^2 / R on the side away
        // from the foot (1 % for Ec = 1e-7 and |d| / h = 1e5), and the clamp of the crossing to the edge shortened R further. In the child's
        // frame: the origin (csx, csy), the computed crossing x (inside or outside the edge), the ray turned by atan(0.999 Ec) < Ec either way
        [Fact]
        public void EndOpenings_ContainTheCrossingOfTheTurnedRay_ForAnInheritedAngleAndGrazingRays()
        {
            var rnd = new Random(1936);
            int checkedEnds = 0, beyondFirstOrder = 0, outside = 0;
            int backOnTheEdge = 0, landed = 0, parallel = 0;
            for (int s = 0; s < 4000; ++s) {
                double len = Math.Pow(10, rnd.Next(-3, 3)) * (0.5 + rnd.NextDouble());
                double Ec = Math.Pow(10, -16 + 10 * rnd.NextDouble());                       // 1e-16 .. 1e-6: up to the sliver regime
                double h = len * Math.Pow(10, -6 * rnd.NextDouble());                          // grazing: |d| / h up to 1e6
                double csx = len * (rnd.NextDouble() * 1.4 - 0.2), csy = -h;
                double x = len * (rnd.NextDouble() * 1.6 - 0.3);                               // the crossing, also outside [0, len]
                if (s % 2 == 1) {
                    // a crossing beyond the far end whose turned ray comes back onto the edge: R0 = |x - csx| with Ec R0 / h in (0.3, 0.9) (close to
                    // grazing), x = len + delta with delta = 0.7 Ec R0^2 / h; the clamp to the edge shortened R there to R0 - delta. (With the exact
                    // shift the clamp is harmless: for k = Ec R0 / h, a turned ray reaches the edge only for delta <= k R0 / (1 + k), and there the
                    // away-side shift at the clamped R is exactly that; it hurt together with the first-order formula)
                    Ec = Math.Pow(10, -9 + 3 * rnd.NextDouble()); double R0 = len * (0.5 + rnd.NextDouble());
                    h = Ec * R0 / (0.3 + 0.6 * rnd.NextDouble()); csy = -h;
                    double delta = 0.7 * Ec * (R0 * R0 + h * h) / h;
                    x = len + delta; csx = x - R0;
                    ++backOnTheEdge;
                }
                double cEps = 16 * Eps * 4 * (len + Math.Abs(csx));
                // (x is in the canonical frame; the function takes the crossing from P, mirrored when P is B)
                bool aIsP = rnd.Next(2) == 0; double us = aIsP ? x : len - x;
                PolyhedralGeodesicDistance.EndOpenings(us, us, aIsP, csx, csy, len, Ec, cEps, out double eU, out _);
                if (Math.Abs(x - csx) * Ec >= h) {
                    // the ray may turn parallel to the line: the opened end must cover the whole edge, len plus the crossing's distance from it
                    Assert.True(eU >= len + Math.Max(0, Math.Max(-x, x - len)), $"case {s}: a ray that may turn parallel, the opening {eU:E3}");
                    ++parallel;
                    continue;
                }
                double d = x - csx, R = Math.Sqrt(d * d + h * h);
                foreach (int sign in new[] { -1, 1 }) {
                    // the direction S -> (x, 0) turned by atan(0.999 Ec): v + 0.999 Ec |v| n, n the unit normal; the exact crossing with y = 0
                    double nx = -h / R, ny = d / R;          // a unit normal of v = (d, h)
                    X vx = X.Of(d) + X.Of(sign * 0.999 * Ec * R * nx), vy = X.Of(h) + X.Of(sign * 0.999 * Ec * R * ny);
                    if (vy.CompareTo(X.Of(0)) <= 0) continue;
                    X xt = X.Of(csx) + X.Of(h) * vx / vy;
                    // (the child's interval is clamped to the edge: a turned ray that misses the edge needs nothing; one that meets it must meet it
                    // inside the opened range)
                    if (xt.CompareTo(X.Of(0)) < 0 || xt.CompareTo(X.Of(len)) > 0) continue;
                    double dev = (xt - X.Of(x)).Abs().ToDouble();
                    Assert.True(dev <= eU, $"case {s}: Ec {Ec:E2} h {h:E2} d {d:E2} x {x:E3} len {len:E3}: the turned ray crosses {dev:E6} away, the opening {eU:E6}");
                    if (s % 2 == 1) ++landed;
                    double xcl = Math.Min(Math.Max(x, 0), len), Rc = Math.Sqrt((xcl - csx) * (xcl - csx) + h * h);
                    double firstOrder = Math.Min(len, Ec * Rc * Rc / h + 4 * cEps);         // (the formula before #1936)
                    if (dev > firstOrder) ++beyondFirstOrder;
                    ++checkedEnds;
                }
                if (x < 0 || x > len) ++outside;
            }
            Assert.True(checkedEnds > 2000, $"{checkedEnds} ends");
            Assert.True(beyondFirstOrder > 100, $"{beyondFirstOrder} turned rays beyond the first-order opening: the cases do not reach the regime of #1936");
            for (int s = 0; s < 400; ++s) {
                // rays that may turn parallel to the line (h <= |d| Ec): constructed, the random cases above rarely reach them
                double len = 0.5 + rnd.NextDouble(), Ec = Math.Pow(10, -9 + 3 * rnd.NextDouble()), csx = len * rnd.NextDouble(), x = len * (rnd.NextDouble() * 1.6 - 0.3);
                double h = Math.Abs(x - csx) * Ec * (0.2 + 0.8 * rnd.NextDouble());
                if (!(h > 0)) continue;
                bool aIsP = rnd.Next(2) == 0;
                PolyhedralGeodesicDistance.EndOpenings(aIsP ? x : len - x, 0.5 * len, aIsP, csx, -h, len, Ec, 1e-15, out double eU, out _);
                Assert.True(eU >= len + Math.Max(0, Math.Max(-x, x - len)), $"parallel case {s}: the opening {eU:E3}");
                ++parallel;
            }
            Assert.True(outside > 1500 && landed > 100 && parallel > 100, $"{outside} crossings outside the edge, {landed} turned rays come back onto it (of {backOnTheEdge} constructed), {parallel} rays that may turn parallel");

            // an uncertain end (MakeChild's crossing +-double.MaxValue, on the side its ray may run to): no opening, so the child extends to the
            // edge's end on that side only, and errU infinite: no Lipschitz cap on the charge for points no real crossing bounds
            foreach (bool aIsP in new[] { true, false })
                foreach (double far in new[] { double.MaxValue, -double.MaxValue }) {
                    double errU = PolyhedralGeodesicDistance.EndOpenings(far, 0.3, aIsP, 0.4, -0.1, 1, 1e-7, 1e-15, out double e0, out double e1);
                    Assert.Equal(0, e0);
                    Assert.True(e1 > 0 && e1 < 1, $"{e1}");
                    Assert.True(double.IsPositiveInfinity(errU));
                }
        }

        // ---- EP (#1936): the window's own end ray, turned by up to E about the origin, crosses the edge's line within EndError of its point t
        // (the exact shift, not the first order E R^2 / h: grazing rays, E up to 1e-6); a ray that may turn parallel gets the cap
        [Fact]
        public void EndError_ContainsTheCrossingOfTheTurnedRay()
        {
            var rnd = new Random(1937);
            int checkedRays = 0, beyondFirstOrder = 0, parallel = 0;
            for (int s = 0; s < 3000; ++s) {
                double L = Math.Pow(10, rnd.Next(-2, 3)), E = Math.Pow(10, -16 + 10 * rnd.NextDouble());
                double sx = L * (rnd.NextDouble() * 1.4 - 0.2), h = L * Math.Pow(10, -6 * rnd.NextDouble()), t = L * rnd.NextDouble();
                double cEps = 16 * Eps * 4 * (L + Math.Abs(sx));
                double ep = PolyhedralGeodesicDistance.EndError(E, sx, -h, t, L, cEps);
                double d = t - sx, R = Math.Sqrt(d * d + h * h);
                if (Math.Abs(d) * E >= h) { Assert.Equal(L, ep); ++parallel; continue; }
                foreach (int sign in new[] { -1, 1 }) {
                    double nx = -h / R, ny = d / R;
                    X vx = X.Of(d) + X.Of(sign * 0.999 * E * R * nx), vy = X.Of(h) + X.Of(sign * 0.999 * E * R * ny);
                    if (vy.CompareTo(X.Of(0)) <= 0) continue;
                    X xt = X.Of(sx) + X.Of(h) * vx / vy;
                    double dev = (xt - X.Of(t)).Abs().ToDouble();
                    if (dev >= L) continue;                         // (beyond the cap: the end error is the edge)
                    Assert.True(dev <= ep, $"case {s}: E {E:E2} h {h:E2} d {d:E2}: the turned ray crosses {dev:E6} away, EP {ep:E6}");
                    if (dev > Math.Min(L, E * R * R / h + cEps)) ++beyondFirstOrder;
                    ++checkedRays;
                }
            }
            for (int s = 0; s < 200; ++s) {
                // rays that may turn parallel to the edge (h <= |d| E): the cap
                double L = 0.5 + rnd.NextDouble(), E = Math.Pow(10, -9 + 3 * rnd.NextDouble()), sx = L * rnd.NextDouble(), t = L * rnd.NextDouble();
                double h = Math.Abs(t - sx) * E * (0.2 + 0.8 * rnd.NextDouble());
                if (!(h > 1e-300)) continue;
                Assert.Equal(L, PolyhedralGeodesicDistance.EndError(E, sx, -h, t, L, 1e-17));
                ++parallel;
            }
            Assert.True(checkedRays > 3000 && beyondFirstOrder > 100 && parallel > 100, $"{checkedRays} rays, {beyondFirstOrder} beyond the first order, {parallel} parallel");
        }

        // ---- TurnShift next to its parallel threshold (bound review of #1943): m = 1 - |d| tau / h = 65 Eps as computed; the computed m carries
        // a few Eps, so the shift needs the margin on m. The reference: h (tan(phi + E) - tan(phi)) = h tan(E) (1 + t^2) / (1 - t tan(E)),
        // t = d / h, with tan(E) by its series, in the fixed-point reference (about 4.2821e21)
        [Fact]
        public void TurnShift_NextToTheParallelThreshold_BoundsTheExactShift()
        {
            double E = 8.48730023568592e-09, d = 30136024.567231417, h = 0.2557734884121017;
            X e = X.Of(E), e2 = e * e, tanE = e + e * e2 / X.Of(3) + X.Of(2) * e * e2 * e2 / X.Of(15) + X.Of(17) * e * e2 * e2 * e2 / X.Of(315);
            X t = X.Of(d) / X.Of(h), one = X.Of(1);
            double exact = (X.Of(h) * tanE * (one + t * t) / (one - t * tanE)).ToDouble();
            Assert.InRange(exact, 4.28e21, 4.29e21);
            double shift = PolyhedralGeodesicDistance.TurnShift(E, d, h, double.MaxValue);
            Assert.True(shift >= exact, $"{shift:E6} below the exact shift {exact:E6}");
            Assert.True(shift <= 1.5 * exact, $"{shift:E6}: too wide");
            // at and below the threshold m <= 64 Eps (computed) the end is unbounded: the cap, never a negative or infinite shift (with the
            // denominator m - 8 Eps the threshold carries the bound: m in (0, 8 Eps] would divide by a negative number or zero)
            foreach (double mt in new[] { 4.0, 8.0, 30.0, 60.0 }) {
                double hh = 1, tau = E * (1 + E * E), dd = (1 - mt * Eps) * hh / tau;
                double r = PolyhedralGeodesicDistance.TurnShift(E, dd, hh, 1e300);
                Assert.True(r == 1e300, $"m about {mt} Eps: {r:E3} instead of the cap");
            }
        }

        // ---- the pivot excess of a vertex recorded beyond the interval (#1936): |S P| + |P v| - |S v| against the reference, never below it
        [Fact]
        public void PivotExcess_BoundsTheExcessOfThePathThroughTheIntervalsEnd()
        {
            var rnd = new Random(1938);
            for (int s = 0; s < 3000; ++s) {
                double scale = Math.Pow(10, rnd.Next(-3, 4)), far = s % 3 == 0 ? Math.Pow(10, 3 + 3 * rnd.NextDouble()) : 1;
                double sx = scale * far * (rnd.NextDouble() - 0.5), sy = -scale * far * rnd.NextDouble(), px = scale * rnd.NextDouble();
                double vx = scale * rnd.NextDouble(), vy = s % 2 == 0 ? 0 : scale * rnd.NextDouble();
                // (the record's own length may use the clamped y of the origin, min(Sy, 0), the pivot's the stored one)
                // (a stored Sy above the line, up to the position error's scale and beyond, against the clamped 0 of the record)
                double syV = s % 5 == 0 ? 0 : sy, syP = s % 5 == 0 ? scale * Math.Pow(10, -9 + 8 * rnd.NextDouble()) : sy;
                double ex = PolyhedralGeodesicDistance.PivotExcess(sx, syP, syV, px, vx, vy);
                X zero = X.Of(0);
                X a = Dist(X.Of(sx), X.Of(syP), X.Of(px), zero), b = Dist(X.Of(px), zero, X.Of(vx), X.Of(vy)), c = Dist(X.Of(sx), X.Of(syV), X.Of(vx), X.Of(vy));
                double need = (a + b - c).ToDouble();
                Assert.True(need <= ex, $"case {s}: the path through the end is {need:E6} longer, the excess {ex:E6}");
            }
        }

        // ---- realisability of every record during a run (#1936, bound review of #1943): a vertex recorded beyond a window's interval (RecordEnds,
        // Propagate's third vertex, MakeChild's collapse onto an end vertex q) carries the excess of the real path through the interval's end.
        // A later, better window usually replaces such a record, so a finished run hides it: the runs are stopped at every window budget (the
        // records then stay as they are) and every tentative distance plus its xi must reach the certified oracle's lower bound
        [Fact]
        public void EveryRecordDuringARun_IsRealisableWithinItsXi()
        {
            var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var distF = typeof(PolyhedralGeodesicDistance).GetField("dist", bf); var xiF = typeof(PolyhedralGeodesicDistance).GetField("xiV", bf);
            var expF = typeof(PolyhedralGeodesicDistance).GetField("scaleExp", bf);
            int checkedRecords = 0;
            foreach (var (m, flat) in RecordMeshes()) {
                // the lower bound: the certified oracle, or on a flat strip (convex) the straight distance, which is exact there (the oracle
                // does not finish on strips this thin)
                double[] lower = new double[m.MaxVertexID];
                if (flat) { foreach (int v in m.VertexIndices()) lower[v] = m.GetVertex(v).Distance(m.GetVertex(0)); }
                else {
                    var orc = new ExactMeshGeodesicDistance(m);
                    Assert.Equal(ExactMeshGeodesicDistance.Result.Ok, orc.Compute(new[] { 0 }));
                    lower = orc.Lower;
                }
                var full = new PolyhedralGeodesicDistance(m); full.Compute(new[] { 0 });
                long W = full.Windows;
                double ext = m.CachedBounds.MaxDim;
                for (long b = 1; b <= W; b += Math.Max(1, W / 40)) {
                    var g = new PolyhedralGeodesicDistance(m) { MaxWindows = b };
                    g.Compute(new[] { 0 });
                    var dist = (double[])distF.GetValue(g); var xi = (double[])xiF.GetValue(g); double up = Math.Pow(2, (int)expF.GetValue(g));
                    foreach (int v in m.VertexIndices()) {
                        if (!(dist[v] < double.PositiveInfinity)) continue;
                        double d = dist[v] * up, x = xi[v] * up;
                        Assert.True(d + x >= lower[v] - 1e-12 * ext, $"budget {b}: vertex {v} recorded {d:R} with xi {x:E3}, below the lower bound {lower[v]:R}");
                        ++checkedRecords;
                    }
                }
            }
            Assert.True(checkedRecords > 3000, $"{checkedRecords} records");
        }

        // where the lowering records occur: a grid with two columns 1e-6 and 1e-7 apart on a terrain (PolyhedralGeodesicPathTests.ColumnGap). These
        // carry the check: on a convex flat domain (a thin strip) the straight unfolding is the geodesic, so no record there can undercut it
        static IEnumerable<(DMesh3, bool)> RecordMeshes()
        {
            Func<double, double, double> terrain = (x, y) => 3 * Math.Sin(x * 10 / 7 + 1) * Math.Sin(y * 10 / 5) + 0.8 * Math.Sin(x * 10 * 1.3) * Math.Cos(y * 10 * 1.1);
            foreach (double gap in new[] { 1e-6, 1e-7 }) {          // (the oracle does not finish at 1e-8)
                var xs = new List<double>(); for (int i = 0; i < 9; ++i) { xs.Add(i / 8.0); if (i == 4) xs.Add(i / 8.0 + gap); }
                int nx = xs.Count, ny = 9; var m = new DMesh3();
                for (int j = 0; j < ny; ++j) for (int i = 0; i < nx; ++i) m.AppendVertex(new Vector3d(xs[i], j / 8.0, terrain(xs[i], j / 8.0)));
                for (int j = 0; j < ny - 1; ++j) for (int i = 0; i < nx - 1; ++i) {
                    int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                    if (((i + j) & 1) == 0) { m.AppendTriangle(a, b, d); m.AppendTriangle(a, d, c); } else { m.AppendTriangle(a, b, c); m.AppendTriangle(b, d, c); }
                }
                yield return (m, false);
            }
        }

        // ---- the collapse's realisable range (#1936): a snapped clip end at a flat c (t0 = xc) may lie up to Es before the window's interval
        // [B0, B1]; the end vertex q at xq = xc is then beyond the realisable range, and its excess goes through B0 (not 0 against the clip)
        [Fact]
        public void CollapseExcess_MeasuresAgainstTheInterval_NotTheClip()
        {
            var rnd = new Random(1939);
            for (int s = 0; s < 500; ++s) {
                double L = 0.5 + rnd.NextDouble(), xc = L * (0.2 + 0.5 * rnd.NextDouble()), gap = L * 0.05 * Math.Pow(10, -6 * rnd.NextDouble());
                double B0 = xc + gap, B1 = L, sx = L * rnd.NextDouble(), sy = -(0.05 + rnd.NextDouble()), qx = xc + 0.3 * (rnd.NextDouble() - 0.5), qy = 0.2 + rnd.NextDouble();
                double ex = PolyhedralGeodesicDistance.CollapseExcess(sx, sy, sy, xc, xc, L, B0, B1, qx, qy);
                X zero = X.Of(0);
                double need = (Dist(X.Of(sx), X.Of(sy), X.Of(B0), zero) + Dist(X.Of(B0), zero, X.Of(qx), X.Of(qy)) - Dist(X.Of(sx), X.Of(sy), X.Of(qx), X.Of(qy))).ToDouble();
                Assert.True(need <= ex && ex > 0, $"case {s}: the path through B0 is {need:E6} longer, the excess {ex:E6}");
            }
            // inside the realisable range: no excess
            Assert.Equal(0, PolyhedralGeodesicDistance.CollapseExcess(0.3, -0.5, -0.5, 0.4, 0.1, 0.9, 0.2, 1.0, 0.4, 0.3));
        }

        // ---- both ends uncertain (#1936): the whole edge, and errU infinite (no Lipschitz cap on the charge)
        [Fact]
        public void OpenedRange_BothEndsUncertain_IsTheWholeEdgeWithoutALipschitzCap()
        {
            double errU = PolyhedralGeodesicDistance.OpenedRange(false, false, 0, 0, false, false, true, 0.4, -0.1, 1.5, 1e-7, 1e-15, out double lo, out double hi);
            Assert.Equal(0, lo); Assert.Equal(1.5, hi);
            Assert.True(double.IsPositiveInfinity(errU));
            // one uncertain end: that end extends the range to the edge's end on its side only, and errU is infinite too
            errU = PolyhedralGeodesicDistance.OpenedRange(false, true, double.MaxValue, 0.3, false, false, true, 0.4, -0.1, 1.5, 1e-7, 1e-15, out lo, out hi);
            Assert.True(lo > 0.2 && lo < 0.3 && hi >= 1.5, $"[{lo}, {hi}]");
            Assert.True(double.IsPositiveInfinity(errU));
        }

        // ---- the charge (rule 2 (e)): on each range of the child's interval outside both true crossings, one pivot's E is at most the charge
        // everywhere on it; E is V-shaped along the edge (zero at the pivot's crossing), so its largest value on a range that does not contain
        // the crossing is at an end of the range, and both ends are checked. The cases: ordinary ends, an end whose D is uncertain (a ray
        // within the rounding of parallel to the edge), far-translated frames (the rounding of the frame change), and a snapped pivot at a
        // flat vertex whose clip end lies a gap beyond the parent's interval (the real path turns at the interval's end)
        [Fact]
        public void OpeningCharge_BoundsTheExcessOfTheRealPathsOnBothRanges()
        {
            var rnd = new Random(1850);
            int uncertain = 0, parallel = 0, gaps = 0, translated = 0, cases = 0, tightCases = 0;
            for (int s = 0; s < 1800; ++s) {
                int kind = s % 6;     // 0 ordinary, 1 an uncertain end, 2 an origin far away (a long unfolding), 3 a snapped pivot with a gap, 4 tight ranges, 5 a parallel end
                double sx, sy;
                if (kind == 2) { double far = Math.Pow(10, 3 + 3 * rnd.NextDouble()); sx = far * (rnd.NextDouble() - 0.5); sy = -far * (0.1 + rnd.NextDouble()); }
                else { sx = rnd.NextDouble(); sy = -(0.05 + rnd.NextDouble()); }
                if (!Face(rnd, 1, sx, sy, out double L, out double cx, out double cy, out double xc)) continue;
                bool left = kind == 3 ? false : rnd.Next(2) == 0, aIsP = rnd.Next(2) == 0;
                double lo = left ? 0 : xc, hi = left ? xc : L;
                double t0 = kind == 3 ? xc : lo + (hi - lo) * 0.5 * rnd.NextDouble(), t1 = t0 + (hi - t0) * (0.2 + 0.8 * rnd.NextDouble());
                int un = 0;
                if (kind == 1) {
                    // an uncertain end: the origin almost on the line of the left child's edge (0, 0) -> c, below the parent edge, h a little
                    // above what rule 4 collapses; the clip is [0, xc] with xc just above 0, and the end ray through (0, 0) runs along the edge
                    left = true;
                    double cl = Math.Sqrt(cx * cx + cy * cy), lam = 0.2 + rnd.NextDouble(), off = cl * lam * Math.Pow(10, -15 + 3 * rnd.NextDouble());
                    sx = -lam * cx + off * cy / cl; sy = -lam * cy - off * cx / cl;
                    if (!(sy < 0)) continue;
                    xc = sx + (cx - sx) * (-sy) / (cy - sy);
                    if (!(xc > 0 && xc < L)) { sx = -lam * cx - off * cy / cl; sy = -lam * cy + off * cx / cl; xc = sx + (cx - sx) * (-sy) / (cy - sy); }
                    if (!(sy < 0 && xc > 0 && xc < L)) continue;
                    t0 = 0; t1 = xc;
                }
                if (kind == 5) {
                    // an end ray through (t_un, 0) parallel to the child's edge, up to the rounding of D: the case for which an uncertain end
                    // takes the larger E of both range ends (E may rise on either range when the ray does not cross the line ahead). The
                    // clip need not be one MakeChild builds (t_un may lie outside it), so this checks the monotonicity rule, not the margins'
                    // frame argument; whether a run of the class meets this case is not shown
                    un = rnd.Next(2);
                    double vx = left ? cx : L - cx, vy = left ? cy : -cy, f = (0.2 + rnd.NextDouble()) / Math.Abs(vy);
                    if (vy <= 0) { vx = -vx; vy = -vy; }
                    sx = (un == 0 ? t0 : t1) - f * vx * (1 + 8 * Eps * (rnd.NextDouble() - 0.5)); sy = -f * vy;
                }
                double extent = 4 * (L + Math.Abs(sx) + Math.Abs(sy));
                var h = Child(left, L, cx, cy, sx, sy, aIsP, extent);
                double Px = h.Px, Py = h.Py, Qx = h.Qx, Qy = h.Qy;
                bool ok0 = h.Crossing(t0, out double c0d), ok1 = h.Crossing(t1, out double c1d);
                // a right child snapped at c (t0 = xc) whose parent interval starts a gap beyond xc (a closed clip at a flat c): the real pivot is (B0, 0)
                bool snap0 = false; double B0 = t0;
                if (kind == 3) { snap0 = true; double gap = L * 5e-2 * Math.Pow(10, -(rnd.Next(2) == 0 ? 3 : 10) * rnd.NextDouble()); B0 = t0 + gap; }      // (half of them in the top three decades, where the gap term decides)     // (gaps up to 5 % of the edge: Es is EP at the flat c, which next to slivers opens whole edges)      // the real pivot is (B0, 0) (a closed clip at a flat c)
                if ((kind == 1 || kind == 5) && (un == 0 ? ok0 : ok1)) continue;
                if (kind == 1) ++uncertain; if (kind == 5) ++parallel; if (kind == 3) ++gaps; if (kind == 2) ++translated;
                // the child's interval: the whole edge, as after a wide opening; for kind 4 just beyond both crossings (openings of 1e-12 to
                // 1e-3 of the edge), where E is of the order of its rounding and the margins decide
                double u0 = 0, u1 = h.len;
                if (kind == 4) {
                    if (!ok0 || !ok1) continue;
                    double cl = Math.Min(c0d, c1d), ch = Math.Max(c0d, c1d);
                    u0 = Math.Max(0, cl - h.len * Math.Pow(10, -12 + 9 * rnd.NextDouble())); u1 = Math.Min(h.len, ch + h.len * Math.Pow(10, -12 + 9 * rnd.NextDouble()));
                    if (!(u1 > u0)) continue;
                    ++tightCases;
                }
                double charge = PolyhedralGeodesicDistance.OpeningCharge(double.MaxValue, u0, u1, t0, t1, h.Ax, h.Ay, h.ux, h.uy, h.sgn, h.csx, h.csy, h.len,
                    aIsP, h.dHop, snap0, kind == 1, ok0, ok1, B0, kind == 1 ? xc : double.NaN, xc);
                // the ranges outside both crossings (exact crossings; an uncertain end may cross anywhere or not at all: then the whole edge)
                X zeroX = X.Of(0), lenX = X.Of(h.len);
                X C0 = ok0 ? Clamp(h.ExactCrossing(X.Of(sx), X.Of(sy), kind == 3 ? B0 : t0), zeroX, lenX) : zeroX;
                X C1 = ok1 ? Clamp(h.ExactCrossing(X.Of(sx), X.Of(sy), t1), zeroX, lenX) : (ok0 ? C0 : zeroX);
                X lowHi = C0.CompareTo(C1) <= 0 ? C0 : C1, highLo = C0.CompareTo(C1) <= 0 ? C1 : C0;
                if (!ok0 || !ok1) { lowHi = lenX; highLo = zeroX; }          // (an uncertain end: either range may be the whole edge)
                double pivot0 = kind == 3 ? B0 : t0;
                X u0X = X.Of(u0), u1X = X.Of(u1);
                foreach (var range in new[] { (u0X, lowHi), (highLo, u1X) }) {
                    if (range.Item1.CompareTo(range.Item2) >= 0) continue;
                    X need0 = Max(h.ExactE(pivot0, range.Item1), h.ExactE(pivot0, range.Item2)), need1 = Max(h.ExactE(t1, range.Item1), h.ExactE(t1, range.Item2));
                    double need = Min(need0, need1).ToDouble();
                    Assert.True(need <= charge, $"case {s} (kind {kind}, aIsP {aIsP}, ok {ok0}/{ok1}): a real path is {need:E6} longer, the charge {charge:E6}; range [{range.Item1.ToDouble():R}, {range.Item2.ToDouble():R}] len {h.len:R} c {c0d:R}/{c1d:R} need0 {need0.ToDouble():E6} need1 {need1.ToDouble():E6} E0(0) {h.ExactE(t0, zeroX).ToDouble():E6} E0(len) {h.ExactE(t0, lenX).ToDouble():E6} E1(0) {h.ExactE(t1, zeroX).ToDouble():E6} E1(len) {h.ExactE(t1, lenX).ToDouble():E6} S=({sx:R},{sy:R}) t=({t0:R},{t1:R}) P=({Px:R},{Py:R}) Q=({Qx:R},{Qy:R})");
                }
                ++cases;
            }
            Assert.True(uncertain > 30 && gaps > 75 && translated > 75 && tightCases > 75 && parallel > 30 && cases > 350, $"cases {cases}, uncertain {uncertain}, parallel {parallel}, gaps {gaps}, translated {translated}, tight {tightCases}");
        }

        static X Clamp(X v, X lo, X hi) => v.CompareTo(lo) < 0 ? lo : (v.CompareTo(hi) > 0 ? hi : v);
        static X Max(X a, X b) => a.CompareTo(b) >= 0 ? a : b;
        static X Min(X a, X b) => a.CompareTo(b) <= 0 ? a : b;

        // ---- the 2^k scales: the openings, the charge and the hop error scale exactly (the frames are local to the hop, so rotations and
        // translations do not apply to these functions; their invariance is that of the whole run, PolyhedralGeodesicSliverTests)
        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Bounds_ScaleExactlyWith2k(string name)
        {
            Similarity sim = Similarity.ByName(name);
            if (!sim.IsExact || !(sim.Name == "identity" || sim.Name.StartsWith("scale 2^"))) return;     // (the scales only, see above)
            double k = sim.Scale;
            var rnd = new Random(7);
            for (int s = 0; s < 200; ++s) {
                double t0 = rnd.NextDouble() * 0.4, t1 = t0 + 0.1 + rnd.NextDouble() * 0.5, sx = t0 + (t1 - t0) * rnd.NextDouble(), sy = -0.05 - rnd.NextDouble();
                double Px = sx - 0.5 - rnd.NextDouble(), Py = 0.3 + rnd.NextDouble(), Qx = sx + 0.5 + rnd.NextDouble(), Qy = 0.3 + rnd.NextDouble();
                bool aIsP = rnd.Next(2) == 0;
                var a = new Hop(sx, sy, Px, Py, Qx, Qy, aIsP, 8); var b = new Hop(k * sx, k * sy, k * Px, k * Py, k * Qx, k * Qy, aIsP, 8 * k);
                Assert.Equal(k * a.dHop, b.dHop);
                // (the emission's and the collapse's bounds, #1965)
                Assert.Equal(k * PolyhedralGeodesicDistance.EmissionError(Qx, Qy, a.cEps), PolyhedralGeodesicDistance.EmissionError(k * Qx, k * Qy, b.cEps));
                PolyhedralGeodesicDistance.CollapseErrors(a.Ax, a.Ay, a.Bx, a.By, 3 * sx, 1e3 + sx, a.cEps, out double pa, out double xa);
                PolyhedralGeodesicDistance.CollapseErrors(b.Ax, b.Ay, b.Bx, b.By, k * (3 * sx), k * (1e3 + sx), b.cEps, out double pb, out double xb);
                Assert.Equal(k * pa, pb); Assert.Equal(k * xa, xb);
                if (!a.Crossing(t0, out double ua0) || !a.Crossing(t1, out double ua1)) continue;
                Assert.True(b.Crossing(k * t0, out double ub0));
                Assert.True(b.Crossing(k * t1, out double ub1));
                Assert.Equal(k * ua0, ub0); Assert.Equal(k * ua1, ub1);
                double ea = PolyhedralGeodesicDistance.EndOpenings(ua0, ua1, aIsP, a.csx, a.csy, a.len, 16 * Eps + a.dHop / 0.5, a.cEps, out _, out _);
                double eb = PolyhedralGeodesicDistance.EndOpenings(ub0, ub1, aIsP, b.csx, b.csy, b.len, 16 * Eps + b.dHop / (0.5 * k), b.cEps, out _, out _);
                Assert.Equal(k * ea, eb);
                double ca = PolyhedralGeodesicDistance.OpeningCharge(2 * ea, 0, a.len, t0, t1, a.Ax, a.Ay, a.ux, a.uy, a.sgn, a.csx, a.csy, a.len, aIsP, a.dHop, false, false, true, true, t0, t1, t0);
                double cb = PolyhedralGeodesicDistance.OpeningCharge(2 * eb, 0, b.len, k * t0, k * t1, b.Ax, b.Ay, b.ux, b.uy, b.sgn, b.csx, b.csy, b.len, aIsP, b.dHop, false, false, true, true, k * t0, k * t1, k * t0);
                Assert.Equal(k * ca, cb);
            }
        }

        // ---- the per-hop position model (GEODESICS.md A.10, #1965): Place, the hop, the emission and the collapse against exact arithmetic

        // the exact placement of c in the frame of the edge (a, b) from the doubles of the input (L* and c* = (x*, y*), y* >= 0)
        static (X L, X x, X y) ExactPlace(double[] a, double[] b, double[] c)
        {
            X ux = X.Of(b[0]) - X.Of(a[0]), uy = X.Of(b[1]) - X.Of(a[1]), uz = X.Of(b[2]) - X.Of(a[2]);
            X wx = X.Of(c[0]) - X.Of(a[0]), wy = X.Of(c[1]) - X.Of(a[1]), wz = X.Of(c[2]) - X.Of(a[2]);
            X L = (ux * ux + uy * uy + uz * uz).Sqrt();
            X dot = ux * wx + uy * wy + uz * wz;
            X cx = uy * wz - uz * wy, cy = uz * wx - ux * wz, cz = ux * wy - uy * wx;
            return (L, dot / L, (cx * cx + cy * cy + cz * cz).Sqrt() / L);
        }

        // the class's Len and Place in doubles
        static double Len(double[] a, double[] b) { double dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2]; return Math.Sqrt(dx * dx + dy * dy + dz * dz); }
        static void Place(double[] a, double[] b, double[] c, double L, out double x, out double y) =>
            PolyhedralGeodesicDistance.PlaceCoords(a[0], a[1], a[2], b[0], b[1], b[2], c[0], c[1], c[2], L, out x, out y);

        // faces: generic, slivers (c near the line of the edge), c near a and c near b, at scales 10^-3 .. 10^3 and far from the origin
        static IEnumerable<(double[] a, double[] b, double[] c)> Faces(int seed, int count)
        {
            var rnd = new Random(seed);
            for (int i = 0; i < count; ++i) {
                double sc = Math.Pow(10, rnd.Next(-3, 4)), off = rnd.Next(4) == 0 ? 1e6 * sc : 0;
                double[] a = { off + sc * (rnd.NextDouble() * 2 - 1), sc * (rnd.NextDouble() * 2 - 1), sc * (rnd.NextDouble() * 2 - 1) };
                double[] b = { a[0] + sc * (rnd.NextDouble() * 2 - 1), a[1] + sc * (rnd.NextDouble() * 2 - 1), a[2] + sc * (rnd.NextDouble() * 2 - 1) };
                double sl = sc * Math.Pow(10, -1 - 8 * rnd.NextDouble());
                double[] c = new double[3];
                int kind = i % 4;
                double t = kind == 1 ? rnd.NextDouble() * 1.4 - 0.2 : (kind == 2 ? 0 : 1);
                for (int j = 0; j < 3; ++j)
                    c[j] = kind == 0 ? a[j] + sc * (rnd.NextDouble() * 2 - 1) : a[j] + t * (b[j] - a[j]) + sl * (rnd.NextDouble() * 2 - 1);
                yield return (a, b, c);
            }
        }

        // A.10 (1): Place errs by at most 16 Eps (|x| + |y|) (13.87 Eps |c - a| to first order), and L by at most 3.5 Eps L; the emission's
        // position error EmissionError covers the first. The face found by an ulp walk errs by 4.05 Eps |c - a|: above the 4 Eps that A.7 (P)
        // assumed for a placed vertex (#1965), so that premise is false and the bound of the hop has to be derived from (1)
        [Fact]
        public void Place_ErrsByAtMostItsBound_AgainstExactArithmetic()
        {
            int n = 0; double worst = 0;
            foreach (var (a, b, c) in Faces(1965, 3000)) {
                double L = Len(a, b);
                Place(a, b, c, L, out double x, out double y);
                var (Lx, xx, yx) = ExactPlace(a, b, c);
                if (!(y > 0) || yx.ToDouble() <= 0) continue;
                ++n;
                double err = Dist(X.Of(x), X.Of(y), xx, yx).ToDouble();
                Assert.True(err <= 16 * Eps * (Math.Abs(x) + Math.Abs(y)), $"face {n}: Place errs by {err:R}");
                Assert.True(err <= PolyhedralGeodesicDistance.EmissionError(x, y, 0), $"face {n}: the emission's P");
                Assert.True((X.Of(L) - Lx).Abs().ToDouble() <= 3.5 * Eps * L * (1 + 1e-12), $"face {n}: L");
                double w = Math.Sqrt((c[0] - a[0]) * (c[0] - a[0]) + (c[1] - a[1]) * (c[1] - a[1]) + (c[2] - a[2]) * (c[2] - a[2]));
                worst = Math.Max(worst, err / (Eps * w));
            }
            Assert.True(n > 2500, "faces " + n);
            // the adversarial face (an ulp walk of the #1965 probe)
            double[] fa = { 0.15489033295107024, 0.10249952996610262, 0.3935283636946343 }, fb = { -0.6046468842895578, -0.4987652288650759, 0.07580468315387875 }, fc = { 0.338562155871978, -0.09736059977772647, 0.5073987870720658 };
            double fL = Len(fa, fb);
            Place(fa, fb, fc, fL, out double fx, out double fy);
            var (_, fxx, fyx) = ExactPlace(fa, fb, fc);
            double ferr = Dist(X.Of(fx), X.Of(fy), fxx, fyx).ToDouble();
            double fw = Math.Sqrt((fc[0] - fa[0]) * (fc[0] - fa[0]) + (fc[1] - fa[1]) * (fc[1] - fa[1]) + (fc[2] - fa[2]) * (fc[2] - fa[2]));
            Assert.True(ferr > 4 * Eps * fw, $"the adversarial face errs by {ferr / (Eps * fw):F3} Eps |c - a|");
            Assert.True(ferr <= 16 * Eps * (Math.Abs(fx) + Math.Abs(fy)));
        }

        // the child's coordinates of the origin S as MakeChild computes them (the frame of the canonical end A, direction to B)
        static void ChildCoords(double Ax, double Ay, double Bx, double By, double sx, double sy, out double csx, out double csy, out double len)
        {
            len = Math.Sqrt((Bx - Ax) * (Bx - Ax) + (By - Ay) * (By - Ay));
            double ux = (Bx - Ax) / len, uy = (By - Ay) / len, rx = sx - Ax, ry = sy - Ay;
            csx = ux * rx + uy * ry; csy = -Math.Abs(ux * ry - uy * rx);
        }

        // the true child coordinates of the true origin S* in the frame of the true ends A*, B*
        static (X x, X y) ExactChild(X Ax, X Ay, X Bx, X By, X sx, X sy)
        {
            X vx = Bx - Ax, vy = By - Ay, l = Hyp(vx, vy);
            X ux = vx / l, uy = vy / l, rx = sx - Ax, ry = sy - Ay;
            return (ux * rx + uy * ry, X.Of(0) - (ux * ry - uy * rx).Abs());
        }

        // A.10 (4) against the worst case the model allows: the child's ends A, B each displaced by 0.999 of their placement bound 16 Eps |.|_1,
        // against each other (perpendicular to the edge, the largest turn, or partly along it), and the true origin 0.999 Pin from the stored
        // one, both ways along the edge's normal; and the collapse's position (A.10 (6)) for the same ends. The bound of A.7 (P) (8 Eps |r| (|A| + |B|) / len, no Pin term) fails here for every short child edge
        // far from the frame origin: the turn of the placed ends alone is 32 Eps |r| (|A| + |B|) / len
        [Fact]
        public void HopError_CoversTheWorstPlacementTheModelAllows()
        {
            var rnd = new Random(1965);
            int n = 0, aboveOld = 0, degenerate = 0;
            for (int s = 0; s < 3000; ++s) {
                double L = 0.5 + rnd.NextDouble();
                // a short child edge: c near b (the right child c -> b) or near a (the left child a -> c), or a long one; every fourth short edge
                // as short as its placement error (1e-15 .. 1e-13 of L: DirectionError's unknown direction, an error of 2)
                int kind = s % 3;
                double sl = (s / 3) % 4 == 3 ? L * Math.Pow(10, -15 + 2 * rnd.NextDouble()) : Math.Pow(10, -2 - 7 * rnd.NextDouble());
                double cx = kind == 0 ? L - sl * rnd.NextDouble() : (kind == 1 ? sl * rnd.NextDouble() : L * rnd.NextDouble()), cy = kind == 2 ? 0.1 + rnd.NextDouble() : sl * (0.1 + rnd.NextDouble());
                bool right = kind == 0 || (kind == 2 && rnd.Next(2) == 0), aIsP = rnd.Next(2) == 0;
                double Px = right ? cx : 0, Py = right ? cy : 0, Qx = right ? L : cx, Qy = right ? 0 : cy;
                double Ax = aIsP ? Px : Qx, Ay = aIsP ? Py : Qy, Bx = aIsP ? Qx : Px, By = aIsP ? Qy : Py;
                double R = Math.Pow(10, -1 + 4 * rnd.NextDouble());
                double sx = R * (rnd.NextDouble() * 2 - 1), sy = -R * (0.01 + rnd.NextDouble());
                int pk = rnd.Next(3);       // the parent's position error: none, small, or comparable to |r| (its turn by the direction error matters)
                double pin = pk == 0 ? 0 : (pk == 1 ? R * Math.Pow(10, -14 + 6 * rnd.NextDouble()) : R * (0.1 + 3 * rnd.NextDouble()));
                ChildCoords(Ax, Ay, Bx, By, sx, sy, out double csx, out double csy, out double len);
                if (!(len > 0)) continue;
                double dHop = PolyhedralGeodesicDistance.HopError(Ax, Ay, Bx, By, sx - Ax, sy - Ay, sx, sy, len, 0);
                if (18 * Eps * (Math.Abs(Ax) + Math.Abs(Ay) + Math.Abs(Bx) + Math.Abs(By)) >= len) ++degenerate;
                // the worst placement: A and B displaced against each other, perpendicular to the edge (the largest turn) or partly along it towards
                // each other (it also shortens the edge: for a displacement near the length the direction turns by more than Delta / len)
                double nx = -(By - Ay) / len, ny = (Bx - Ax) / len, tx = (Bx - Ax) / len, ty = (By - Ay) / len;
                double dA = 0.999 * 16 * Eps * (Math.Abs(Ax) + Math.Abs(Ay)), dB = 0.999 * 16 * Eps * (Math.Abs(Bx) + Math.Abs(By));
                PolyhedralGeodesicDistance.CollapseErrors(Ax, Ay, Bx, By, 0, 0, 0, out double cpos, out _);
                foreach (double ang in new[] { 0.0, 0.5, 1.0, 1.3, 1.45 })
                foreach (int sg in new[] { -1, 1 })
                    foreach (int sp in new[] { -1, 1 }) {
                        // (direction of A's displacement: the normal turned by ang towards B; B's the opposite)
                        double mx = sg * Math.Cos(ang) * nx + Math.Sin(ang) * tx, my = sg * Math.Cos(ang) * ny + Math.Sin(ang) * ty;
                        X tAx = X.Of(Ax) + X.Of(dA * mx), tAy = X.Of(Ay) + X.Of(dA * my), tBx = X.Of(Bx) - X.Of(dB * mx), tBy = X.Of(By) - X.Of(dB * my);
                        // the collapse's position at q = B (A.10 (6)): the stored len against the true |B* - A*|
                        double lerr = (X.Of(len) - Dist(tAx, tAy, tBx, tBy)).Abs().ToDouble();
                        Assert.True(lerr <= cpos, $"case {s}: the collapse's position errs by {lerr:R}, P {cpos:R}");
                        X tsx = X.Of(sx) + X.Of(sp * 0.999 * pin * nx), tsy = X.Of(sy) + X.Of(sp * 0.999 * pin * ny);
                        var (ex, ey) = ExactChild(tAx, tAy, tBx, tBy, tsx, tsy);
                        double err = Dist(X.Of(csx), X.Of(csy), ex, ey).ToDouble();
                        Assert.True(err <= pin + dHop, $"case {s}: the hop errs by {err:R}, the bound {pin + dHop:R} (Pin {pin:R})");
                        double old = 8 * Eps * ((Math.Abs(sx - Ax) + Math.Abs(sy - Ay)) * (Math.Abs(Ax) + Math.Abs(Ay) + Math.Abs(Bx) + Math.Abs(By)) / len + Math.Abs(sx) + Math.Abs(sy) + Math.Abs(Ax) + Math.Abs(Ay) + Math.Abs(Bx) + Math.Abs(By));
                        if (err > pin + old) ++aboveOld;
                        ++n;
                    }
            }
            Assert.True(aboveOld > 1000, $"the old bound is exceeded in {aboveOld} of {n} cases");      // (the model's worst case is what the old bound missed)
            Assert.True(degenerate > 50, "degenerate edges " + degenerate);
        }

        // A.10 (4) on real faces: the placement by Place in doubles, the true one exact from the input doubles, at the scales 2^-20, 1 and 2^20
        // (the errors and the bound scale exactly). The origin is a double (Pin 0) or a double within Pin of the true one
        [Fact]
        public void HopError_BoundsTheTrueHop_OfRealFaces()
        {
            var rnd = new Random(19650);
            int n = 0; double worst = 0;
            foreach (var (a0, b0, c0) in Faces(4242, 1500))
                foreach (double k in new[] { Math.Pow(2, -20), 1, Math.Pow(2, 20) }) {
                    double[] a = { k * a0[0], k * a0[1], k * a0[2] }, b = { k * b0[0], k * b0[1], k * b0[2] }, c = { k * c0[0], k * c0[1], k * c0[2] };
                    double L = Len(a, b); if (!(L > 0)) continue;
                    Place(a, b, c, L, out double x, out double y);
                    var (Lx, xx, yx) = ExactPlace(a, b, c);
                    if (!(y > 0) || yx.ToDouble() <= 0) continue;
                    bool right = rnd.Next(2) == 0, aIsP = rnd.Next(2) == 0;
                    double Px = right ? x : 0, Py = right ? y : 0, Qx = right ? L : x, Qy = right ? 0 : y;
                    X tPx = right ? xx : X.Of(0), tPy = right ? yx : X.Of(0), tQx = right ? Lx : xx, tQy = right ? X.Of(0) : yx;
                    double Ax = aIsP ? Px : Qx, Ay = aIsP ? Py : Qy, Bx = aIsP ? Qx : Px, By = aIsP ? Qy : Py;
                    X tAx = aIsP ? tPx : tQx, tAy = aIsP ? tPy : tQy, tBx = aIsP ? tQx : tPx, tBy = aIsP ? tQy : tPy;
                    double R = L * Math.Pow(10, -1 + 4 * rnd.NextDouble());
                    double sx = R * (rnd.NextDouble() * 2 - 1), sy = -R * (0.01 + rnd.NextDouble());
                    double pin = rnd.Next(2) == 0 ? 0 : R * 1e-12;
                    ChildCoords(Ax, Ay, Bx, By, sx, sy, out double csx, out double csy, out double len);
                    if (!(len > 0)) continue;
                    double dHop = PolyhedralGeodesicDistance.HopError(Ax, Ay, Bx, By, sx - Ax, sy - Ay, sx, sy, len, 0);
                    double nx = -(By - Ay) / len, ny = (Bx - Ax) / len;
                    var (ex, ey) = ExactChild(tAx, tAy, tBx, tBy, X.Of(sx) + X.Of(0.999 * pin * nx), X.Of(sy) + X.Of(0.999 * pin * ny));
                    double err = Dist(X.Of(csx), X.Of(csy), ex, ey).ToDouble();
                    Assert.True(err <= pin + dHop, $"face {n}: the hop errs by {err:R}, the bound {pin + dHop:R}");
                    worst = Math.Max(worst, (err - 0.999 * pin) / dHop);
                    ++n;
                }
            Assert.True(n > 3000, "hops " + n);
        }

        // A.10 (6): the collapsed window at q. Its position (q = B: the stored len against the true |B* - A*|) and its value: sigma + |S q~|
        // computed (rounded twice) and Sx against the real path sigma + |S q*| + |q* x|. The value's rounding is relative to sigma and |S q|,
        // which an unfolding can make far larger than the mesh: the old charge 8 cEps fails for sigma = 10^6 extent
        [Fact]
        public void CollapseErrors_BoundThePositionAndTheValue_OfRealFaces()
        {
            var rnd = new Random(1966);
            int n = 0, aboveOld = 0;
            foreach (var (a, b, c) in Faces(77, 1500)) {
                double L = Len(a, b); if (!(L > 0)) continue;
                Place(a, b, c, L, out double x, out double y);
                var (Lx, xx, yx) = ExactPlace(a, b, c);
                if (!(y > 0) || yx.ToDouble() <= 0) continue;
                bool right = rnd.Next(2) == 0, aIsP = rnd.Next(2) == 0;
                double Px = right ? x : 0, Py = right ? y : 0, Qx = right ? L : x, Qy = right ? 0 : y;
                X tPx = right ? xx : X.Of(0), tPy = right ? yx : X.Of(0), tQx = right ? Lx : xx, tQy = right ? X.Of(0) : yx;
                double Ax = aIsP ? Px : Qx, Ay = aIsP ? Py : Qy, Bx = aIsP ? Qx : Px, By = aIsP ? Qy : Py;
                X tAx = aIsP ? tPx : tQx, tAy = aIsP ? tPy : tQy, tBx = aIsP ? tQx : tPx, tBy = aIsP ? tQy : tPy;
                double len = Math.Sqrt((Qx - Px) * (Qx - Px) + (Qy - Py) * (Qy - Py));
                double extent = 4 * L;
                double R = L * Math.Pow(10, -1 + 4 * rnd.NextDouble()), sigma = rnd.Next(2) == 0 ? 0 : extent * Math.Pow(10, 6 * rnd.NextDouble());
                double sx = R * (rnd.NextDouble() * 2 - 1), sy = -R * (0.01 + rnd.NextDouble());
                foreach (bool qIsA in new[] { true, false }) {
                    double qx = qIsA ? Ax : Bx, qy = qIsA ? Ay : By; X tqx = qIsA ? tAx : tBx, tqy = qIsA ? tAy : tBy;
                    double sq = Math.Sqrt((sx - qx) * (sx - qx) + (sy - qy) * (sy - qy)), sigq = sigma + sq;
                    PolyhedralGeodesicDistance.CollapseErrors(Ax, Ay, Bx, By, sq, sigq, 16 * Eps * extent, out double pos, out double xi);
                    double sxStored = qIsA ? 0 : len;
                    double posErr = qIsA ? 0 : (X.Of(len) - Dist(tAx, tAy, tBx, tBy)).Abs().ToDouble();
                    Assert.True(posErr <= pos, $"face {n}: the collapse's position errs by {posErr:R}, P {pos:R}");
                    // the value at x = the edge's other end (the largest |x - Sx| the window covers): computed sigq + |x - Sx| against the real
                    // sigma + |S q*| + |q* x*| through the stored origin (realisability, A.7). x is the point at the parameter t, t from A* on the
                    // true edge: from q = A that is t itself, from q = B (x = A*) the true length |B* - A*|
                    double t = qIsA ? len : 0;
                    X real = X.Of(sigma) + Dist(X.Of(sx), X.Of(sy), tqx, tqy) + (qIsA ? X.Of(len) : Dist(tAx, tAy, tBx, tBy));
                    double under = (real - (X.Of(sigq) + X.Of(Math.Abs(t - sxStored)))).ToDouble();
                    Assert.True(under <= xi, $"face {n}: the collapse undercuts the real path by {under:R}, its charge {xi:R}");
                    if (under > 8 * 16 * Eps * extent) ++aboveOld;
                    ++n;
                }
            }
            Assert.True(n > 2000, "collapses " + n);
            Assert.True(aboveOld > 100, $"the old charge 8 cEps is exceeded in {aboveOld} of {n} cases");
        }
    }
}
