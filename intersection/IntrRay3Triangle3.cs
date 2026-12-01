using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace g3
{
    /// <summary>
    /// Ray-triangle intersection. Whether the ray hits is decided exactly and watertight (ExactRayTriangle): the ray
    /// is the half line Origin + t Direction, t &gt;= 0, exactly (ExactRayTriangle.LineDirection, #1672), the triangle is closed (a ray onto an edge or a vertex hits every triangle there, so it never
    /// misses all triangles of a shared edge or vertex), a ray in the plane of the triangle never hits it (as
    /// upstream), and a ray that starts on the triangle hits it at t = 0. No tolerance: upstream rejected rays within
    /// about 1e-8 of the plane as parallel and rounded edge tests on and near edges either way. RayParameter and TriangleBaryCoords are computed in doubles (the barycentrics clamped into the triangle),
    /// as upstream (with the direction and the edges scaled by powers of two into [1, 2), which leaves them the same doubles where no product
    /// underflows or overflows, and the same for every 2^k scaling of the input); where that D . N has no reliable relative accuracy (a ray within
    /// about 1e-8 of the triangle's plane, where D . N cancels (#1705), a sliver, |D . N| below 2^-900, where the products can be subnormal and
    /// 1 / (D . N) can overflow), a scaled component is in the subnormal range, or a quotient is not finite, they are the exact quotients, each
    /// rounded once (#1686). Where the numerator of t or of a barycentric cancels likewise (an origin near the plane), that value is
    /// the exact quotient too. On the double route the hit point lies within 2^-23 (|Origin - V0| + t |Direction|) (max norms) of the
    /// exact one along the ray (plus 2^-1075 |Direction| where t itself is subnormal), and the point of the barycentrics within 2^-21
    /// (|V1 - V0| + |V2 - V0| + |Origin - V0|) of it (#1705).
    /// </summary>
    public class IntrRay3Triangle3
    {
        Ray3d ray;
        public Ray3d Ray
        {
            get { return ray; }
            set { ray = value; Result = IntersectionResult.NotComputed; }
        }

        Triangle3d triangle;
        public Triangle3d Triangle
        {
            get { return triangle; }
            set { triangle = value; Result = IntersectionResult.NotComputed; }
        }

		public int Quantity = 0;
		public IntersectionResult Result = IntersectionResult.NotComputed;
		public IntersectionType Type = IntersectionType.Empty;

        public bool IsSimpleIntersection {
            get { return Result == IntersectionResult.Intersects && Type == IntersectionType.Point; }
        }


        public double RayParameter;
        public Vector3d TriangleBaryCoords;


		public IntrRay3Triangle3(Ray3d r, Triangle3d t)
		{
			ray = r; triangle = t;
		}


        public IntrRay3Triangle3 Compute()
        {
            Find();
            return this;
        }


        public bool Find()
        {
            if (Result != IntersectionResult.NotComputed)
                return (Result != g3.IntersectionResult.NoIntersection);
            Type = IntersectionType.Empty;
            Quantity = 0;

            double t, b1, b2;
            Vector3d d = ExactRayTriangle.LineDirection(ray.Origin, ray.Direction);
            if (hit(ref ray, ref d, ref triangle.V0, ref triangle.V1, ref triangle.V2, true, out t, out b1, out b2) == false) {
                Result = IntersectionResult.NoIntersection;
                return false;
            }
            RayParameter = t;
            TriangleBaryCoords = new Vector3d(Math.Max(0, 1 - b1 - b2), b1, b2);      // (clamped: b1 + b2 can round past 1 by an ulp)
            Type = IntersectionType.Point;
            Quantity = 1;
            Result = IntersectionResult.Intersects;
            return true;
        }



        /// <summary>
        /// minimal intersection test, computes ray-t. The same decision as Find(): see the class remarks below.
        /// </summary>
        public static bool Intersects(ref Ray3d ray, ref Vector3d V0, ref Vector3d V1, ref Vector3d V2, out double rayT)
        {
            Vector3d d = ExactRayTriangle.LineDirection(ray.Origin, ray.Direction);
            return Intersects(ref ray, ref d, ref V0, ref V1, ref V2, out rayT);
        }

        /// <summary> Intersects with the ray's exact line direction (ExactRayTriangle.LineDirection) computed once per ray </summary>
        internal static bool Intersects(ref Ray3d ray, ref Vector3d lineDirection, ref Vector3d V0, ref Vector3d V1, ref Vector3d V2, out double rayT)
        {
            double b1, b2;
            // Stryker disable once Boolean: the barycentrics are not used here; computing them changes neither t nor the result
            return hit(ref ray, ref lineDirection, ref V0, ref V1, ref V2, false, out rayT, out b1, out b2);
        }

        // Whether the ray hits is decided exactly (ExactRayTriangle.RayHitClosedDirection: the line of the origin and
        // the exact direction, lineDirection a positive power-of-two multiple of ray.Direction or ray.Direction itself, against the closed triangle, so that a ray onto a shared edge or vertex hits every triangle
        // there and never misses all of them, at any scale). The ray parameter and the barycentrics are computed in
        // doubles as before (identical to upstream for every ray that both hit; near-parallel rays within upstream's
        // tolerance now hit too, and a ray within rounding of the edge of a lone or boundary triangle can change
        // between hit and miss, as the exact decision says).
        static bool hit(ref Ray3d ray, ref Vector3d lineDirection, ref Vector3d V0, ref Vector3d V1, ref Vector3d V2, bool bary,
            out double rayT, out double b1, out double b2)
        {
            rayT = double.MaxValue;
            b1 = b2 = 0;
            int h = ExactRayTriangle.RayHitClosedDirection(ray.Origin, lineDirection, V0, V1, V2);
            if (h == ExactRayTriangle.Miss)
                return false;

            // Solve Q + t*D = b1*E1 + b2*E2 (Q = kDiff, D = ray direction,
            // E1 = kEdge1, E2 = kEdge2, N = Cross(E1,E2)) by
            //   |Dot(D,N)|*b1 = sign(Dot(D,N))*Dot(D,Cross(Q,E2))
            //   |Dot(D,N)|*b2 = sign(Dot(D,N))*Dot(D,Cross(E1,Q))
            //   |Dot(D,N)|*t = -sign(Dot(D,N))*Dot(Q,N)
            Vector3d diff = ray.Origin - V0;
            Vector3d edge1 = V1 - V0;
            Vector3d edge2 = V2 - V0;
            // (the products below are cubes of the coordinates: they underflow to 0 below about 1e-103 and overflow above
            // about 1e102, which made t 0 or infinite for a triangle of that size. Scaled by a power of two the rounding
            // is the same, and t is scaled back: t' = s t, as the numerator is cubic and the denominator quadratic in s)
            int scaleExp = ScaleExponent(ref edge1, ref edge1, ref edge2);   // (by the edges into [1, 2): a far origin against a small triangle keeps its range; a diff that overflows then gives a quotient that is not finite: the exact route)
            if (scaleExp != 0) {
                diff = ScaledBy(diff, scaleExp);
                edge1 = ScaledBy(edge1, scaleExp);
                edge2 = ScaledBy(edge2, scaleExp);
            }
            Vector3d normal = edge1.Cross(ref edge2);
            // (the direction likewise, by its own power of two 2^dirExp into [1, 2): a subnormal direction made 1 / |D . N|
            // infinite and t NaN, #1672. t is scaled back by 2^dirExp, the barycentrics are ratios of terms linear in D. The
            // scaling is exact unless a component falls into the subnormal range or to 0 (a direction whose components
            // span more than about 1000 binades, eg (2^150, 2^-930, 0)): then that component is rounded, which changes t
            // and the barycentrics by its rounding only, as any double computation of them; the hit decision does not
            // use it)
            Vector3d dir = ray.Direction;
            int dirExp = ScaleExponent(ref dir, ref dir, ref dir);
            if (dirExp != 0)
                dir = new Vector3d(ExactPoint3.ScaleB(dir.x, dirExp), ExactPoint3.ScaleB(dir.y, dirExp), ExactPoint3.ScaleB(dir.z, dirExp));
            // the hit is exact for the ray itself (the line of ray.Origin and ray.Direction, #1672), so the true t, b1,
            // b2 are >= 0 and a negative rounded value is tiny: their magnitudes (the same doubles as upstream's
            // sign-corrected values wherever upstream hit; a rounded D . N of the wrong sign, near parallel, cannot
            // make them negative)
            double DdN = Math.Abs(dir.Dot(ref normal));
            double inv = (1) / DdN;
            // The exact quotients instead of the double ones (#1686; the hit implies D . N != 0 exactly, so they exist):
            // - a shallow ray or a sliver (#1705): D . N cancels. With E1, E2 the rounded differences and N their rounded cross
            //   product, |fl(D . N) - D . N| <= gamma_7 S + (underflow) <= 8 u S, S = sum |d_i| (|e1_j e2_k| + |e1_k e2_j|) of
            //   the scaled doubles, u = 2^-53 (Higham 2002, 2.2 and 3.1: two roundings of each edge, the product, the difference,
            //   the product with d_i and two sums). Where |D . N| < 2^-26 S its relative error can exceed 2^-24: a ray within
            //   about 1e-8 of the plane, about the rays upstream rejected as parallel;
            // - |D . N| below 2^-900: the products can be subnormal, without relative accuracy, and 1 / DdN can overflow;
            // - a scaled component in the subnormal range (an input whose components span more than about 1000 binades:
            //   the scaling rounded it);
            // - t's numerator Q . N cancels too where the origin is near the plane (below), and a double quotient that is not finite.
            // Everything is computed from the scaled doubles, the same for every 2^k scaling of the input, so is the route.
            double S = Math.Abs(dir.x) * (Math.Abs(edge1.y * edge2.z) + Math.Abs(edge1.z * edge2.y))
                + Math.Abs(dir.y) * (Math.Abs(edge1.z * edge2.x) + Math.Abs(edge1.x * edge2.z))
                + Math.Abs(dir.z) * (Math.Abs(edge1.x * edge2.y) + Math.Abs(edge1.y * edge2.x));
            // Stryker disable once Equality: >= and > differ only where DdN equals 2^-900 or 2^-26 S exactly; there the double route's bound
            // holds with equality (the relative error 2^-24 of D . N) and the exact route is exact, both within the documented bounds
            if (!(DdN >= ReliableDdN) || !(DdN >= ShallowRatio * S) || has_subnormal(ref dir) || has_subnormal(ref edge1)
                || has_subnormal(ref edge2) || has_subnormal(ref diff)) {
                exact_parameters(ref ray, ref V0, ref V1, ref V2, h == ExactRayTriangle.AtOrigin, bary, out rayT, out b1, out b2);
                return true;
            }
            if (h == ExactRayTriangle.AtOrigin) {
                rayT = 0;
            } else {
                // t = |Q . N| / |D . N|. |fl(Q . N) - Q . N| <= 9 u SQ + 2^-1070 (as for D . N, with one more rounding of Q =
                // Origin - V0; the underflow of N's products, at most 2^-1074 each, enters times |q_i|, so it is at most about
                // 3 2^-1074 (|Q| + 1); the 2^-1070 covers the underflow of the three products q_i N_i, and the rest is absorbed because
                // it is at most 2^-147 of the right-hand side 2^-24 |Q| DdN >= 2^-924 |Q| below), SQ = sum |q_i| (|e1_j e2_k| + |e1_k e2_j|); with D . N's
                // relative error of at most 2^-24 (the filter above), |t - t*| <= (9 u SQ + 2^-1070) / DdN + 2^-24 (1 + 2^-22) t* +
                // 2 u t*. Where (9 u SQ + 2^-1070) |D| <= 2^-24 |Q| DdN (max norms) the hit point therefore lies within
                // 2^-23 (|Q| + t* |D|) of the exact one along the ray: the double route. Otherwise Q . N cancels to its rounding
                // against |Q| (an origin near the plane, along a direction whose terms in S are small: a ray along an axis in a
                // plane through that axis), and the exact quotients
                double SQ = Math.Abs(diff.x) * (Math.Abs(edge1.y * edge2.z) + Math.Abs(edge1.z * edge2.y))
                    + Math.Abs(diff.y) * (Math.Abs(edge1.z * edge2.x) + Math.Abs(edge1.x * edge2.z))
                    + Math.Abs(diff.z) * (Math.Abs(edge1.x * edge2.y) + Math.Abs(edge1.y * edge2.x));
                if (!within(NumeratorError * SQ, UnderflowError, MaxAbs(ref dir), RelativeError * MaxAbs(ref diff) * DdN)) {
                    exact_parameters(ref ray, ref V0, ref V1, ref V2, false, bary, out rayT, out b1, out b2);
                    return true;
                }
                rayT = Math.Abs(diff.Dot(ref normal)) * inv;
                // Stryker disable all: a guard. Past the gates t' |D| is within 2^-23 of |Q . N| / |N| <= |Q| + 2 |E| (the hit lies on the
                // triangle) with |D| >= 1 and Q . N, SQ finite, so a non-finite t' needs |Q| within an ulp of double.MaxValue after the scaling
                if (double.IsNaN(rayT) || double.IsInfinity(rayT)) {
                    exact_parameters(ref ray, ref V0, ref V1, ref V2, false, bary, out rayT, out b1, out b2);
                    return true;
                }
                // Stryker restore all
                if (scaleExp != 0 || dirExp != 0) {
                    rayT = ExactPoint3.ScaleB(rayT, dirExp - scaleExp);      // (one rounding, also for a subnormal t)
                    if (double.IsInfinity(rayT))
                        rayT = double.MaxValue;      // (farther than the doubles reach)
                }
            }
            if (bary) {
                Vector3d cross = diff.Cross(ref edge2);
                double DdQxE2 = Math.Abs(dir.Dot(ref cross));
                cross = edge1.Cross(ref diff);
                double DdE1xQ = Math.Abs(dir.Dot(ref cross));
                bool third = DdQxE2 + DdE1xQ > DdN;
                if (third) {
                    // (rounded past the third edge, where upstream rejected: onto it)
                    double sum = DdQxE2 + DdE1xQ;
                    b1 = DdQxE2 / sum;
                    b2 = DdE1xQ / sum;
                } else {
                    b1 = DdQxE2 * inv;
                    b2 = DdE1xQ * inv;
                }
                // |fl(D . (Q x E2)) - D . (Q x E2)| <= 9 u SB1 + 2^-1070, SB1 = sum |d_i| (|q_j e2_k| + |q_k e2_j|), and so for b2
                // (E1 x Q, SB2). Where (9 u SB1 + 2^-1070) |E1| <= 2^-24 (|E| + |Q|) DdN (max norms, |E| = max(|E1|, |E2|)), and so
                // for b2 with |E2|, |b1 - b1*| |E1| <= 2^-24 (|E| + |Q|) + (2^-24 (1 + 2^-22) + 2 u) b1* |E1| <= 2^-22 (|E| + |Q|):
                // the point of the barycentrics lies within 2^-21 (|E| + |Q|) of the exact hit. Onto the third edge (the sum above
                // DdN), b1 = n1 / (n1 + n2) moves with n2's error too: |b1 - b1*| <= (e1 + b1* (e1 + e2 + 8 u S)) / DdN, e_i the
                // numerators' bounds, so there both are gated together, (e1 + e2) |E| <= 2^-24 (|E| + |Q|) DdN, and the same
                // 2^-22 (|E| + |Q|) holds (a needle near its long edge: n2's error moved b1 by 540 times that, review of #1704/#1705).
                // Measured along each edge, not in the barycentric itself, so that a needle at a moderate angle stays on the double
                // route (its short edge's barycentric has the error of the long edge's scale, as before). Otherwise the exact
                // barycentrics; t stays
                double SB1 = Math.Abs(dir.x) * (Math.Abs(diff.y * edge2.z) + Math.Abs(diff.z * edge2.y))
                    + Math.Abs(dir.y) * (Math.Abs(diff.z * edge2.x) + Math.Abs(diff.x * edge2.z))
                    + Math.Abs(dir.z) * (Math.Abs(diff.x * edge2.y) + Math.Abs(diff.y * edge2.x));
                double SB2 = Math.Abs(dir.x) * (Math.Abs(edge1.y * diff.z) + Math.Abs(edge1.z * diff.y))
                    + Math.Abs(dir.y) * (Math.Abs(edge1.z * diff.x) + Math.Abs(edge1.x * diff.z))
                    + Math.Abs(dir.z) * (Math.Abs(edge1.x * diff.y) + Math.Abs(edge1.y * diff.x));
                double e1m = MaxAbs(ref edge1), e2m = MaxAbs(ref edge2), scale = (Math.Max(e1m, e2m) + MaxAbs(ref diff)) * DdN;
                if (!within(NumeratorError * SB1, UnderflowError, e1m, RelativeError * scale)
                    || !within(NumeratorError * SB2, UnderflowError, e2m, RelativeError * scale)
                    || (third && !within(NumeratorError * (SB1 + SB2), 2 * UnderflowError, Math.Max(e1m, e2m), RelativeError * scale))
                    || double.IsNaN(b1) || double.IsInfinity(b1) || double.IsNaN(b2) || double.IsInfinity(b2)) {
                    double t;
                    // Stryker disable once Boolean: false computes t as well and discards it, the barycentrics are the same
                    exact_parameters(ref ray, ref V0, ref V1, ref V2, true, true, out t, out b1, out b2);      // (true: the barycentrics only)
                }
            }
            return true;
        }

        // 2^-900: a |D . N| (direction and edges in [1, 2)) at or above it is a normal double whose partial products lose at
        // most 2^-1075 each (a relative 2^-175), and 1 / DdN is finite
        const double ReliableDdN = 1.1830521861667747e-271;      // 2^-900
        // 2^-26 (#1705): |D . N| at least this fraction of S = sum |d_i| (|e1_j e2_k| + |e1_k e2_j|) (the scaled doubles). Derivation, in the
        // standard model fl(a op b) = (a op b)(1 + delta), |delta| <= u = 2^-53 (Higham 2002, 2.2), gamma_n = n u / (1 - n u) (3.1): each edge
        // component is rounded once (V1 - V0), each product of two of them is the exact product times (1 + theta_3), the difference N_i one more
        // rounding: |fl(N_i) - N_i| <= gamma_4 (|e1_j e2_k| + |e1_k e2_j|); the dot product with D adds a product and two sums, gamma_3 on each
        // term; so |fl(D . N) - D . N| <= gamma_7 (1 + gamma_4) S < 8 u S (the scaling by powers of two is exact: no component is subnormal
        // there, and an underflowing product loses at most 2^-1075, below 2^-175 of a DdN >= 2^-900). With DdN >= 2^-26 S the relative error of
        // D . N is below 8 u 2^26 = 2^-24. Measured (3000 random tilted triangles per angle 2^-k, against the exact quotients): the double
        // route's t error is about 2^k u, 1.5e-8 at k = 24 and 0.24 at k = 48; with this filter at most 1.5e-8 at every k
        const double ShallowRatio = 1.4901161193847656e-08;      // 2^-26
        // the bound of a rounded numerator (Q . N, D . (Q x E2), D . (E1 x Q)): 9 u times its sum of absolute terms, plus 2^-1070 for
        // the underflow of its products; the double route where that is at most 2^-24 of the denominator (in the units of the bounds above)
        const double NumeratorError = 9.9920072216264089e-16;    // 9 u = 9 * 2^-53
        const double UnderflowError = 7.9050503334599447e-323;   // 2^-1070 (16 subnormal units)
        const double RelativeError = 5.9604644775390625e-08;     // 2^-24
        const double MinNormal = 2.2250738585072014e-308;        // 2^-1022

        // a gate of the double route: (terms + underflow) m <= rhs, the numerator's rounding bound (9 u times its sum of absolute terms, plus
        // the underflow of its products) against its share of the denominator
        static bool within(double terms, double underflow, double m, double rhs)
        {
            // Stryker disable once Arithmetic,Equality: the underflow term (2^-1070 or twice that) is below the last bit of a nonzero terms
            // (the scaled values are normal: a subnormal one takes the exact route first), and where terms is 0 the numerator is exact
            // and both signs decide alike; <= and < differ only where the bound equals its limit exactly, which the bound allows
            return (terms + underflow) * m <= rhs;
        }

        static bool has_subnormal(ref Vector3d v)
        {
            return (v.x != 0 && Math.Abs(v.x) < MinNormal) || (v.y != 0 && Math.Abs(v.y) < MinNormal) || (v.z != 0 && Math.Abs(v.z) < MinNormal);
        }

        /// <summary>
        /// t, b1, b2 of the hit as the exact quotients, each rounded once (ExactPoint3.ToDouble): with Q = O - V0,
        /// E1 = V1 - V0, E2 = V2 - V0, N = E1 x E2 in integers (all coordinates at their common lowest exponent, which
        /// cancels in the quotients), t = -(Q . N) / (D . N), b1 = D . (Q x E2) / (D . N), b2 = D . (E1 x Q) / (D . N).
        /// D . N != 0 for every hit (a line with D . N = 0 is parallel to the plane or in it, and meets no closed triangle
        /// as ExactRayTriangle decides). t at the origin is 0; a t beyond the doubles is double.MaxValue.
        /// </summary>
        static void exact_parameters(ref Ray3d ray, ref Vector3d V0, ref Vector3d V1, ref Vector3d V2, bool atOrigin, bool bary,
            out double rayT, out double b1, out double b2)
        {
            var I = to_integers(ray.Origin, ray.Direction, V0, V1, V2);
            System.Numerics.BigInteger[] O = I[0], D = I[1], A = I[2], B = I[3], C = I[4];
            var Q = sub(O, A); var E1 = sub(B, A); var E2 = sub(C, A);
            var N = cross(E1, E2);
            var DN = dot(D, N);
            rayT = 0;
            b1 = b2 = 0;
            // Stryker disable once all: not reached (a hit has D . N != 0: a line parallel to the plane or in it meets no closed triangle)
            if (DN.IsZero) {
                // (not a hit; not reached)
                b1 = b2 = 1.0 / 3.0;
                return;
            }
            if (atOrigin == false) {
                rayT = Math.Max(0, ExactPoint3.ToDouble(-dot(Q, N), DN, 0));
                if (double.IsInfinity(rayT))
                    rayT = double.MaxValue;      // (farther than the doubles reach)
            }
            if (bary) {
                b1 = Math.Max(0, ExactPoint3.ToDouble(dot(D, cross(Q, E2)), DN, 0));
                b2 = Math.Max(0, ExactPoint3.ToDouble(dot(D, cross(E1, Q)), DN, 0));
                // (b1 + b2 <= 1 also rounded: each is within 2^-54 of the exact value, so their sum within the half ulp
                // above 1 of an exact sum <= 1; x = 1 - b1 - b2 can still be an ulp below 0: clamped in Find)
            }
        }

        static System.Numerics.BigInteger[] sub(System.Numerics.BigInteger[] a, System.Numerics.BigInteger[] b)
        {
            return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        }

        static System.Numerics.BigInteger[] cross(System.Numerics.BigInteger[] a, System.Numerics.BigInteger[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        static System.Numerics.BigInteger dot(System.Numerics.BigInteger[] a, System.Numerics.BigInteger[] b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        // the coordinates as integers at their common lowest exponent (finite values: the hit decision refused others)
        static System.Numerics.BigInteger[][] to_integers(params Vector3d[] pts)
        {
            int n = pts.Length * 3;
            var mant = new long[n];
            var exp = new int[n];
            int emin = int.MaxValue;
            for (int i = 0; i < n; ++i) {
                long bits = BitConverter.DoubleToInt64Bits(pts[i / 3][i % 3]);
                // Stryker disable once Bitwise: the sign bits an arithmetic shift brings in are masked off by 0x7FF
                int e = (int)((bits >> 52) & 0x7FF);
                long frac = bits & 0xFFFFFFFFFFFFFL;
                // Stryker disable once Assignment: bit 52 of frac is clear, so | and ^ set it alike
                if (e == 0) exp[i] = -1074; else { frac |= 1L << 52; exp[i] = e - 1075; }
                // Stryker disable once Equality: bits == 0 is +0, whose sign is not read; and the sign flipped for every coordinate reflects the
                // ray and the triangle through the origin, which leaves t = -(Q . N) / (D . N) and the barycentric quotients unchanged
                mant[i] = bits < 0 ? -frac : frac;
                if (mant[i] != 0) emin = Math.Min(emin, exp[i]);
            }
            var r = new System.Numerics.BigInteger[pts.Length][];
            for (int i = 0; i < pts.Length; ++i) {
                r[i] = new System.Numerics.BigInteger[3];
                for (int j = 0; j < 3; ++j) {
                    int k = 3 * i + j;
                    // Stryker disable once Conditional: 0 shifted is 0
                    r[i][j] = mant[k] == 0 ? System.Numerics.BigInteger.Zero : new System.Numerics.BigInteger(mant[k]) << (exp[k] - emin);
                }
            }
            return r;
        }


        // the power of two 2^-e that brings the largest component of the three vectors to [1, 2) (0 if all zero or not
        // finite). Always, since #1686 (before: only outside [2^-100, 2^100]): the computation below then sees the same
        // doubles for every 2^k scaling of the input, so its route (the double quotients or the exact ones) and its
        // result are the same bit for bit; for an input whose products neither underflow nor overflow the power-of-two
        // scaling and its undoing are exact, so t and the barycentrics are the doubles they were
        static int ScaleExponent(ref Vector3d a, ref Vector3d b, ref Vector3d c)
        {
            double m = Math.Max(MaxAbs(ref a), Math.Max(MaxAbs(ref b), MaxAbs(ref c)));
            // Stryker disable once Equality,Logical: only m = 0 (a degenerate triangle or a zero direction: no hit reaches the scaling) and
            // m = double.MaxValue exactly differ
            if (!(m > 0) || !(m <= double.MaxValue))
                return 0;
            // Stryker disable all: the exponent's bit arithmetic. Any power of two that keeps the scaled values normal and their products in range
            // gives the same doubles (the scaling is exact, and t and the barycentrics are ratios in which it cancels); the mutants change it by
            // at most 2^64 or 2^128 (a shift that reads no exponent field takes the subnormal path, which gives the same e below 2^960, and
            // 2^-960 above it), far from both ends of the range that the gates leave to the double route
            int e = (int)((BitConverter.DoubleToInt64Bits(m) >> 52) & 0x7FF);
            if (e == 0)
                e = (int)((BitConverter.DoubleToInt64Bits(m * 18446744073709551616.0) >> 52) & 0x7FF) - 64;      // subnormal
            // Stryker restore all
            return -(e - 1023);
        }

        // 2^e exactly, e in [-1022, 1023] (not Math.Pow: its exactness is the platform's)
        static double Pow2(int e)
        {
            return BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);
        }

        static double MaxAbs(ref Vector3d v)
        {
            return Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)));
        }

        // x * 2^e, exactly unless the result is subnormal or overflows (in two steps: 2^e itself is out of range beyond +-1023)
        static double ScaledBy(double x, int e)
        {
            int half = e / 2;
            return x * Pow2(half) * Pow2(e - half);
        }

        static Vector3d ScaledBy(Vector3d v, int e)
        {
            return new Vector3d(ScaledBy(v.x, e), ScaledBy(v.y, e), ScaledBy(v.z, e));
        }
    }
}
