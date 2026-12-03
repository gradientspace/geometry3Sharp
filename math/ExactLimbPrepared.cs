// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace g3
{
    /// <summary>
    /// Four BigInteger operands of a plane side (the plane A, B, C, D of a triangle, or the point X, Y, Z, W of a piece
    /// centroid) loaded into sign-magnitude limbs once (#1047): ExactLimbSigns.PlaneSide loads its eight operands on every
    /// call (limbs_of and load, about two thirds of the call's time on nearly coincident layers), and the same plane meets many
    /// centroids and the same centroid many planes. The limbs are those that ExactLimbSigns.PlaneSide would load, each value
    /// at the same width (limbs_of), and PreparedLimbs.PlaneSide runs the same FixedArith operations in the same order on them,
    /// so the value is the same integer and the sign the same. Immutable once built, so one object is shared by all threads.
    /// </summary>
    internal sealed unsafe class PreparedLimbs
    {
        /// <summary> the operands as BigIntegers (when constructed from BigIntegers, and on netstandard2.0) </summary>
        internal readonly BigInteger V0, V1, V2, V3;
#if NET
        readonly bool hasBig;
        // the limbs of the four values, one after the other; nk: the limbs k takes in the stack total (limbs_of), lk: its used limbs
        readonly ulong[] limbs;
        readonly int n0, n1, n2, n3, l0, l1, l2, l3;
        readonly byte negative;

        /// <summary> the limbs the four operands take in the stack budget of ExactLimbSigns.MaxOperandLimbs </summary>
        internal int Total { get { return n0 + n1 + n2 + n3; } }

        // (#1047: direct limb-only construction from stack FixedInts, avoiding BigInteger allocations for piece centroids;
        // get_big reconstructs V0..V3 via FixedArith.ToBig if a paired plane ever exceeds MaxOperandLimbs)
        PreparedLimbs(FixedInt f0, FixedInt f1, FixedInt f2, FixedInt f3)
        {
            hasBig = false;
            n0 = l0 = f0.Len; n1 = l1 = f1.Len; n2 = l2 = f2.Len; n3 = l3 = f3.Len;
            negative = (byte)((f0.Neg ? 1 : 0) | (f1.Neg ? 2 : 0) | (f2.Neg ? 4 : 0) | (f3.Neg ? 8 : 0));
            int total = l0 + l1 + l2 + l3;
            ulong[] own = new ulong[total];
            limbs = own;
            fixed (ulong* p = own) {
                for (int k = 0; k < l0; ++k) p[k] = f0.P[k];
                ulong* p1 = p + n0;
                for (int k = 0; k < l1; ++k) p1[k] = f1.P[k];
                ulong* p2 = p1 + n1;
                for (int k = 0; k < l2; ++k) p2[k] = f2.P[k];
                ulong* p3 = p2 + n2;
                for (int k = 0; k < l3; ++k) p3[k] = f3.P[k];
            }
        }

        void get_big(out BigInteger a, out BigInteger b, out BigInteger c, out BigInteger d)
        {
            if (hasBig) {
                a = V0; b = V1; c = V2; d = V3;
                return;
            }
            ulong[] own = limbs;
            fixed (ulong* p = own) {
                a = FixedArith.ToBig(new FixedInt(p, l0, (negative & 1) != 0));
                b = FixedArith.ToBig(new FixedInt(p + n0, l1, (negative & 2) != 0));
                c = FixedArith.ToBig(new FixedInt(p + n0 + n1, l2, (negative & 4) != 0));
                d = FixedArith.ToBig(new FixedInt(p + n0 + n1 + n2, l3, (negative & 8) != 0));
            }
        }
#endif

        public PreparedLimbs(BigInteger a, BigInteger b, BigInteger c, BigInteger d)
        {
            V0 = a; V1 = b; V2 = c; V3 = d;
#if NET
            hasBig = true;
            n0 = ExactLimbSigns.limbs_of(a); n1 = ExactLimbSigns.limbs_of(b); n2 = ExactLimbSigns.limbs_of(c); n3 = ExactLimbSigns.limbs_of(d);
            // (no limbs for an operand set that the stack budget refuses: the side then takes the BigInteger expression)
            if (n0 + n1 + n2 + n3 > ExactLimbSigns.MaxOperandLimbs) {
                limbs = null;
                return;
            }
            ulong[] own = new ulong[n0 + n1 + n2 + n3];
            limbs = own;
            fixed (ulong* p = own) {
                FixedInt f0 = ExactLimbSigns.load(a, p, n0), f1 = ExactLimbSigns.load(b, p + n0, n1);
                FixedInt f2 = ExactLimbSigns.load(c, p + n0 + n1, n2), f3 = ExactLimbSigns.load(d, p + n0 + n1 + n2, n3);
                l0 = f0.Len; l1 = f1.Len; l2 = f2.Len; l3 = f3.Len;
                negative = (byte)((f0.Neg ? 1 : 0) | (f1.Neg ? 2 : 0) | (f2.Neg ? 4 : 0) | (f3.Neg ? 8 : 0));
            }
#endif
        }

        // Scratch for FromCentroid: wbc/wac/wab (<= 24) + 3 coords (3 * (3*12 + 13 + 14) = 189) + awbc (12) + 3*awbc (13) = 238; 256 with margin.
        const int CentroidScratch = 256;

        /// <summary>
        /// Exact unreduced centroid (a.X w_b w_c + b.X w_a w_c + c.X w_a w_b, ..., 3 w_a w_b w_c) of three fixed-width
        /// points (each with W &gt; 0) directly into PreparedLimbs on stack limbs (#1047): bit-identical integers to
        /// centroid_point(ot, false), allocating no BigIntegers on .NET. Returns null if any point has W &lt;= 0.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static PreparedLimbs FromCentroid(ref FixedPoint3 a, ref FixedPoint3 b, ref FixedPoint3 c)
        {
            ulong* v = stackalloc ulong[48];
            ulong* s = stackalloc ulong[CentroidScratch];
            var ar = new FixedArena(s, CentroidScratch);
            FixedInt aw = a.Get(3, v + 12), bw = b.Get(3, v + 28), cw = c.Get(3, v + 44);
            if (aw.Sign <= 0 || bw.Sign <= 0 || cw.Sign <= 0)
                return null;
            FixedInt ax = a.Get(0, v), ay = a.Get(1, v + 4), az = a.Get(2, v + 8);
            FixedInt bx = b.Get(0, v + 16), by = b.Get(1, v + 20), bz = b.Get(2, v + 24);
            FixedInt cx = c.Get(0, v + 32), cy = c.Get(1, v + 36), cz = c.Get(2, v + 40);
            FixedInt fx, fy, fz, fw;
            ulong three = 3;
            FixedInt f3 = new FixedInt(&three, 1, false);
            bool a1 = a.WIsOne, b1 = b.WIsOne, c1 = c.WIsOne;
            if (a1 && b1 && c1) {
                fx = FixedArith.Add(FixedArith.Add(ax, bx, ref ar), cx, ref ar);
                fy = FixedArith.Add(FixedArith.Add(ay, by, ref ar), cy, ref ar);
                fz = FixedArith.Add(FixedArith.Add(az, bz, ref ar), cz, ref ar);
                fw = f3;
            } else {
                FixedInt wbc = b1 ? cw : c1 ? bw : FixedArith.Mul(bw, cw, ref ar);
                FixedInt wac = a1 ? cw : c1 ? aw : FixedArith.Mul(aw, cw, ref ar);
                FixedInt wab = a1 ? bw : b1 ? aw : FixedArith.Mul(aw, bw, ref ar);
                bool bc1 = b1 && c1, ac1 = a1 && c1, ab1 = a1 && b1;
                fx = FixedArith.Add(
                    FixedArith.Add(bc1 ? ax : FixedArith.Mul(ax, wbc, ref ar), ac1 ? bx : FixedArith.Mul(bx, wac, ref ar), ref ar),
                    ab1 ? cx : FixedArith.Mul(cx, wab, ref ar), ref ar);
                fy = FixedArith.Add(
                    FixedArith.Add(bc1 ? ay : FixedArith.Mul(ay, wbc, ref ar), ac1 ? by : FixedArith.Mul(by, wac, ref ar), ref ar),
                    ab1 ? cy : FixedArith.Mul(cy, wab, ref ar), ref ar);
                fz = FixedArith.Add(
                    FixedArith.Add(bc1 ? az : FixedArith.Mul(az, wbc, ref ar), ac1 ? bz : FixedArith.Mul(bz, wac, ref ar), ref ar),
                    ab1 ? cz : FixedArith.Mul(cz, wab, ref ar), ref ar);
                FixedInt awbc = a1 ? wbc : FixedArith.Mul(aw, wbc, ref ar);
                fw = FixedArith.Mul(f3, awbc, ref ar);
            }
#if NET
            return new PreparedLimbs(fx, fy, fz, fw);
#else
            return new PreparedLimbs(FixedArith.ToBig(fx), FixedArith.ToBig(fy), FixedArith.ToBig(fz), FixedArith.ToBig(fw));
#endif
        }

        /// <summary>
        /// the sign of a x + b y + c z - d w for the plane (a, b, c, d) and the point (x, y, z, w): the value of
        /// ExactLimbSigns.PlaneSide on the same eight integers
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
#if NET
        [SkipLocalsInit]
#endif
        internal static int PlaneSide(PreparedLimbs plane, PreparedLimbs point)
        {
#if NET
            int total = plane.Total + point.Total;
            if (plane.limbs != null && point.limbs != null && total <= ExactLimbSigns.MaxOperandLimbs) {
                int scratch = ExactLimbSigns.SideScratch(total);
                ulong* sc = stackalloc ulong[scratch];
                var ar = new FixedArena(sc, scratch);
                ulong[] planeLimbs = plane.limbs, pointLimbs = point.limbs;
                fixed (ulong* pp = planeLimbs, qp = pointLimbs) {
                    FixedInt fa = new FixedInt(pp, plane.l0, (plane.negative & 1) != 0);
                    FixedInt fb = new FixedInt(pp + plane.n0, plane.l1, (plane.negative & 2) != 0);
                    FixedInt fc = new FixedInt(pp + plane.n0 + plane.n1, plane.l2, (plane.negative & 4) != 0);
                    FixedInt fd = new FixedInt(pp + plane.n0 + plane.n1 + plane.n2, plane.l3, (plane.negative & 8) != 0);
                    FixedInt fx = new FixedInt(qp, point.l0, (point.negative & 1) != 0);
                    FixedInt fy = new FixedInt(qp + point.n0, point.l1, (point.negative & 2) != 0);
                    FixedInt fz = new FixedInt(qp + point.n0 + point.n1, point.l2, (point.negative & 4) != 0);
                    FixedInt fw = new FixedInt(qp + point.n0 + point.n1 + point.n2, point.l3, (point.negative & 8) != 0);
                    FixedInt s = FixedArith.Add(FixedArith.Mul(fa, fx, ref ar), FixedArith.Mul(fb, fy, ref ar), ref ar);
                    s = FixedArith.Add(s, FixedArith.Mul(fc, fz, ref ar), ref ar);
                    return FixedArith.Sub(s, FixedArith.Mul(fd, fw, ref ar), ref ar).Sign;
                }
            }
            BigInteger a0, a1, a2, a3, b0, b1, b2, b3;
            plane.get_big(out a0, out a1, out a2, out a3);
            point.get_big(out b0, out b1, out b2, out b3);
            return ExactLimbSigns.PlaneSide(a0, a1, a2, a3, b0, b1, b2, b3);
#else
            return ExactLimbSigns.PlaneSide(plane.V0, plane.V1, plane.V2, plane.V3, point.V0, point.V1, point.V2, point.V3);
#endif
        }
    }
}
