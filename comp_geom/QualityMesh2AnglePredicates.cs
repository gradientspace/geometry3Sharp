// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Numerics;
using g3.CoreMathPort;

namespace g3
{
    /// <summary>
    /// An upper bound on the triangle angles (QualityMesh2.MaxAngle, spec Q3 / O4), as an exact algebraic test: no acos, no atan2.
    /// For the corner A of a triangle with edge vectors u = B - A and v = C - A, the angle alpha at A exceeds theta exactly when
    /// cos(alpha) &lt; c = cos(theta), and cos(alpha) = (u.v) / (|u| |v|), so with d = u.v, lu = |u|^2, lv = |v|^2:
    /// <list type="bullet">
    /// <item>theta = 90: alpha &gt; theta iff d &lt; 0;</item>
    /// <item>theta &gt; 90 (c &lt; 0): iff d &lt; 0 and d^2 &gt; c^2 lu lv;</item>
    /// <item>theta &lt; 90 (c &gt; 0): iff d &lt;= 0 or d^2 &lt; c^2 lu lv.</item>
    /// </list>
    /// c^2 is a dyadic rational num / 2^shift: exact for 90, 120, 135 and 150 degrees (c^2 = 0, 1/4, 1/2, 3/4), and otherwise
    /// the square of the correctly rounded CoreMath.Cos (the same on every runtime) of the angle in radians, as a double.
    /// The decision is a floating-point filter with a proved error bound and an exact BigInteger fallback (the bound is
    /// written out in docs/design/Q3_MAX_ANGLE.md, section 2).
    /// </summary>
    internal readonly struct MaxAngleBound
    {
        /// <summary> 0: no bound; 1: 90 degrees (d &lt; 0); 2: above 90; 3: below 90 </summary>
        internal readonly int Kind;
        /// <summary> c^2 = Num / 2^Shift, exact </summary>
        internal readonly BigInteger Num;
        internal readonly int Shift;
        /// <summary> c^2 as a double (the nearest, at most one rounding) </summary>
        internal readonly double C2;

        const double U = 1.0 / 9007199254740992.0;   // 2^-53

        MaxAngleBound(int kind, BigInteger num, int shift)
        {
            Kind = kind; Num = num; Shift = shift;
            C2 = num.IsZero ? 0 : ExactPoint3.ScaleB((double)num, -shift);
        }

        /// <summary> no bound (null MaxAngle, or 180 degrees) </summary>
        internal static MaxAngleBound None => default;

        internal bool Active => Kind != 0;

        /// <summary>
        /// The bound for reporting (ConstrainedMesh2.BadTriangles): the nominal c^2. degrees in (60, 180]; 180 gives no bound
        /// </summary>
        internal static MaxAngleBound ForReport(double degrees) => Make(degrees, 0);

        /// <summary>
        /// The bound refinement splits against: c^2 moved by 2^-45 towards more triangles being bad (down above 90 degrees, up
        /// below), so that a triangle refinement accepts lies clear of the nominal bound by more than the rounding of the radians
        /// and of the cosine (a few 2^-53) and of the oracle's 2^-30 band is not needed to excuse a point of the margin
        /// </summary>
        internal static MaxAngleBound ForRefine(double degrees) => Make(degrees, 1);

        static MaxAngleBound Make(double degrees, int margin)
        {
            if (double.IsNaN(degrees) || degrees <= 60 || degrees > 180) throw new ArgumentOutOfRangeException(nameof(degrees));
            if (degrees >= 180) return default;
            if (degrees == 90) return new MaxAngleBound(1, BigInteger.Zero, 0);
            if (degrees == 120) return new MaxAngleBound(2, 1, 2);
            if (degrees == 135) return new MaxAngleBound(2, 1, 1);
            if (degrees == 150) return new MaxAngleBound(2, 3, 2);
            double c = CoreMath.Cos(degrees * (Math.PI / 180.0));
            double c2 = c * c;
            ExactPoint3.Decompose(c2, out var m, out int e);
            // c2 = m 2^e exactly; as num / 2^shift with shift >= 0
            BigInteger num = m; int shift = -e;
            if (shift < 0) { num <<= -shift; shift = 0; }
            if (margin != 0) {
                // 2^-45 = 2^(shift - 45) / 2^shift: the shift is raised to at least 45 so that the margin is an integer
                if (shift < 45) { num <<= 45 - shift; shift = 45; }
                BigInteger one = BigInteger.One << (shift - 45);
                num = degrees > 90 ? num - one : num + one;
                if (num.Sign < 0) num = BigInteger.Zero;
            }
            return new MaxAngleBound(degrees > 90 ? 2 : 3, num, shift);
        }

        /// <summary> the angle at some corner of abc (counterclockwise, positive area) is above the bound </summary>
        internal bool AnyCornerAbove(Vector2d a, Vector2d b, Vector2d c) =>
            Kind != 0 && (CornerAbove(a, b, c) || CornerAbove(b, c, a) || CornerAbove(c, a, b));

        /// <summary> the angle at corner a, between the edges to b and to c, is above the bound </summary>
        internal bool CornerAbove(Vector2d a, Vector2d b, Vector2d c)
        {
            if (Kind == 0) return false;
            double ux = b.x - a.x, uy = b.y - a.y, vx = c.x - a.x, vy = c.y - a.y;
            double mu = Math.Max(Math.Abs(ux), Math.Abs(uy)), mv = Math.Max(Math.Abs(vx), Math.Abs(vy));
            if (mu > 0 && mv > 0 && !double.IsInfinity(mu) && !double.IsInfinity(mv)) {
                int eu = Exponent(mu), ev = Exponent(mv);
                double tux = ExactPoint3.ScaleB(ux, -eu), tuy = ExactPoint3.ScaleB(uy, -eu);
                double tvx = ExactPoint3.ScaleB(vx, -ev), tvy = ExactPoint3.ScaleB(vy, -ev);
                double px = tux * tvx, py = tuy * tvy;
                double d = px + py, s = Math.Abs(px) + Math.Abs(py);
                // filter 1 (the sign of d): the computed d is within 4.03 u s + 12 eta of the exact scaled dot product (u = 2^-53,
                // eta = 2^-1074; subtraction B - A, the scaling, the products and the sum all counted), the test keeps 16 u s
                // + 2^-1000, a margin of 3.9 (docs/design/Q3_MAX_ANGLE.md, section 2)
                if (Math.Abs(d) > 16 * U * s + 9.332636185032189e-302) {
                    if (d > 0 && Kind != 3) return false;
                    if (d < 0 && (Kind == 1 || Kind == 3)) return true;
                    if (Kind != 1) {
                        // filter 2 (d^2 against c^2 lu lv): the computed difference is within 24 u P of the exact one, P = lu lv in
                        // [1, 64]; decided when it exceeds 2^-46 P = 128 u P, a margin of 5
                        double lu = tux * tux + tuy * tuy, lv = tvx * tvx + tvy * tvy;
                        double p = lu * lv, diff = d * d - C2 * p;
                        if (Math.Abs(diff) > 128 * U * p) return Kind == 2 ? diff > 0 : diff < 0;
                    }
                }
            }
            return Exact(a, b, c);
        }

        /// <summary> the exact decision, in integers </summary>
        internal bool Exact(Vector2d a, Vector2d b, Vector2d c)
        {
            double[] v = { a.x, a.y, b.x, b.y, c.x, c.y };
            var m = new BigInteger[6];
            var ex = new int[6];
            int emin = int.MaxValue;
            for (int i = 0; i < 6; ++i) { ExactPoint3.Decompose(v[i], out m[i], out ex[i]); if (!m[i].IsZero) emin = Math.Min(emin, ex[i]); }
            if (emin == int.MaxValue) return false;
            var q = new BigInteger[6];
            for (int i = 0; i < 6; ++i) q[i] = m[i].IsZero ? BigInteger.Zero : m[i] << (ex[i] - emin);
            BigInteger ux = q[2] - q[0], uy = q[3] - q[1], vx = q[4] - q[0], vy = q[5] - q[1];
            BigInteger d = ux * vx + uy * vy;
            if (Kind == 1) return d.Sign < 0;
            BigInteger lu = ux * ux + uy * uy, lv = vx * vx + vy * vy;
            BigInteger lhs = (d * d) << Shift, rhs = Num * lu * lv;
            if (Kind == 2) return d.Sign < 0 && lhs > rhs;
            return d.Sign <= 0 || lhs < rhs;
        }

        /// <summary>
        /// The smallest signed squared cosine over the corners of abc, sign(d) d^2 / (lu lv), in doubles: the order key of the largest
        /// angle (smaller is a larger angle). Approximate (a priority, never a decision)
        /// </summary>
        internal static double MinSignedCos2(Vector2d a, Vector2d b, Vector2d c)
        {
            double best = double.MaxValue;
            for (int j = 0; j < 3; ++j) {
                var p = j == 0 ? a : j == 1 ? b : c; var q = j == 0 ? b : j == 1 ? c : a; var r = j == 0 ? c : j == 1 ? a : b;
                double ux = q.x - p.x, uy = q.y - p.y, vx = r.x - p.x, vy = r.y - p.y;
                double mu = Math.Max(Math.Abs(ux), Math.Abs(uy)), mv = Math.Max(Math.Abs(vx), Math.Abs(vy));
                if (!(mu > 0) || !(mv > 0) || double.IsInfinity(mu) || double.IsInfinity(mv)) continue;
                int eu = Exponent(mu), ev = Exponent(mv);
                double tux = ExactPoint3.ScaleB(ux, -eu), tuy = ExactPoint3.ScaleB(uy, -eu);
                double tvx = ExactPoint3.ScaleB(vx, -ev), tvy = ExactPoint3.ScaleB(vy, -ev);
                double d = tux * tvx + tuy * tvy;
                double s = d * d / ((tux * tux + tuy * tuy) * (tvx * tvx + tvy * tvy));
                if (d < 0) s = -s;
                if (s < best) best = s;
            }
            return best;
        }

        /// <summary> the signed squared cosine of the bound itself, for the order key's cut-off </summary>
        internal double SignedC2 => Kind == 2 ? -C2 : Kind == 3 ? C2 : 0;

        static int Exponent(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(Math.Abs(x));
            int e = (int)((bits >> 52) & 0x7FF);
            if (e != 0) return e - 1023;
            bits = BitConverter.DoubleToInt64Bits(Math.Abs(x) * 18446744073709551616.0);   // subnormal: times 2^64 (exact)
            return (int)((bits >> 52) & 0x7FF) - 1023 - 64;
        }
    }
}
