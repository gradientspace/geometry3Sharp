// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace g3
{
    /// <summary>
    /// A closed interval of doubles that contains an exact real value, for floating-point filters. Every operation
    /// rounds to nearest and then widens the result by one unit in the last place on both sides, so the exact result
    /// of the operation on any values in the operand intervals lies inside: round to nearest is off by at most half the
    /// spacing to the next double on the side of the exact value, and the widening moves by a whole spacing. This holds
    /// for subnormal results too (the spacing there is 2^-1074). A NaN (eg infinity minus infinity) gives the whole line.
    /// So a sign decided by Sign() is a proof, without a hand-derived error constant.
    /// Requires IEEE 754 binary64 round-to-nearest with a 53-bit significand (SSE2 / ARM64); directed rounding modes
    /// and 32-bit x87 with 64-bit extended precision are not supported.
    /// </summary>
    internal struct ExactInterval
    {
        public readonly double Lo, Hi;

        public ExactInterval(double lo, double hi) { Lo = lo; Hi = hi; }

        /// <summary> the exact value x (a double) </summary>
        public static ExactInterval Of(double x) { return new ExactInterval(x, x); }

        static readonly ExactInterval whole = new ExactInterval(double.NegativeInfinity, double.PositiveInfinity);

        // Rump, Zimmermann, Boldo & Melquiond (2009), "Computing predecessor and successor in rounding to nearest",
        // BIT Numerical Mathematics 49(2), 419-431, Theorem 3.1 (implemented from the paper):
        // in binary64 round-to-nearest (53-bit significand), with phi1 = 2^-53 + 2^-105, for every double x with
        // |x| >= 2^-969 and x != -infinity, fl(x + fl(|x| * phi1)) is bit-for-bit equal to the next double above x
        // (including +-MaxValue and +infinity). For |x| <= 2^-1022 (zero, subnormals, +-MinNormal) the upward spacing
        // is 2^-1074 = double.Epsilon (with Up(-double.Epsilon) = -0.0 to match IEEE nextUp / bit-exact Down(+Epsilon) = +0.0);
        // for 2^-1022 < |x| < 2^-969, exact power-of-two scaling by 2^54 enters the normal Rump range and 2^-54 scales back.
        const double Phi1 = 1.1102230246251568e-16;       // 2^-53 + 2^-105 (0x3CA0000000000001)
        const double RumpMin = 2.0041683600089728e-292;   // 2^-969         (0x0360000000000000)
        const double MinNormal = 2.2250738585072014e-308; // 2^-1022        (0x0010000000000000)
        const double TwoP54 = 18014398509481984.0;        // 2^54
        const double TwoM54 = 5.5511151231257827e-17;     // 2^-54

        /// <summary> the next double above x (x for +infinity and NaN) </summary>
        [MethodImpl(JitHints.Optimize)]
        public static double Up(double x)
        {
            double ax = Math.Abs(x);
            if (ax >= RumpMin && x != double.NegativeInfinity) {
                double e = ax * Phi1;
                return x + e;
            }
            return up_small(x);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static double up_small(double x)
        {
            if (x == double.NegativeInfinity)
                return -double.MaxValue;
            if (Math.Abs(x) <= MinNormal)
                return x == -double.Epsilon ? -0.0 : x + double.Epsilon;
            double s = x * TwoP54;
            double es = Math.Abs(s) * Phi1;
            return (s + es) * TwoM54;
        }

        /// <summary> the next double below x </summary>
        [MethodImpl(JitHints.Optimize)]
        public static double Down(double x) { return -Up(-x); }

        [MethodImpl(JitHints.Optimize)]
        static ExactInterval make(double lo, double hi)
        {
            if (double.IsNaN(lo) || double.IsNaN(hi))
                return whole;
            return new ExactInterval(Down(lo), Up(hi));
        }

        [MethodImpl(JitHints.Optimize)]
        public static ExactInterval operator +(ExactInterval a, ExactInterval b) { return make(a.Lo + b.Lo, a.Hi + b.Hi); }

        [MethodImpl(JitHints.Optimize)]
        public static ExactInterval operator -(ExactInterval a, ExactInterval b) { return make(a.Lo - b.Hi, a.Hi - b.Lo); }

        public static ExactInterval operator -(ExactInterval a) { return new ExactInterval(-a.Hi, -a.Lo); }

        [MethodImpl(JitHints.Optimize)]
        public static ExactInterval operator *(ExactInterval a, ExactInterval b)
        {
            double p1 = a.Lo * b.Lo, p2 = a.Lo * b.Hi, p3 = a.Hi * b.Lo, p4 = a.Hi * b.Hi;
            if (double.IsNaN(p1) || double.IsNaN(p2) || double.IsNaN(p3) || double.IsNaN(p4))
                return whole;
            return make(Math.Min(Math.Min(p1, p2), Math.Min(p3, p4)), Math.Max(Math.Max(p1, p2), Math.Max(p3, p4)));
        }

        /// <summary>
        /// a / b; the whole line if b contains 0. Division is correctly rounded in IEEE 754 binary64 on every supported
        /// target (net10.0, netstandard2.0, 64-bit net48 with SSE2, round-to-nearest with 53-bit significand), so a
        /// quotient is within half a spacing of the exact value and the one-spacing widening of make() encloses it, also
        /// for subnormal and overflowing quotients (an overflow to infinity widens to [MaxValue, infinity], and the exact
        /// quotient is at least MaxValue). 32-bit x87 with 64-bit extended precision is not supported (both division
        /// double-rounding and Rump's Up/Down require 53-bit binary64 round-to-nearest).
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        public static ExactInterval operator /(ExactInterval a, ExactInterval b)
        {
            if (!(b.Lo > 0 || b.Hi < 0))
                return whole;                   // b contains 0 (or is NaN)
            double q1 = a.Lo / b.Lo, q2 = a.Lo / b.Hi, q3 = a.Hi / b.Lo, q4 = a.Hi / b.Hi;
            // a NaN corner (infinity / infinity) propagates through Math.Min / Math.Max (on every target) into make(),
            // which returns the whole line
            return make(Math.Min(Math.Min(q1, q2), Math.Min(q3, q4)), Math.Max(Math.Max(q1, q2), Math.Max(q3, q4)));
        }

        /// <summary>
        /// the square root of the non-negative part of a (sqrt is monotone); the whole line if a is entirely negative or
        /// NaN. Math.Sqrt is correctly rounded in IEEE 754 on every target (the same argument as the division above),
        /// so the one-spacing widening encloses it; the lower end is clamped to 0.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        public static ExactInterval Sqrt(ExactInterval a)
        {
            if (!(a.Hi >= 0))
                return whole;
            ExactInterval r = make(Math.Sqrt(Math.Max(0, a.Lo)), Math.Sqrt(a.Hi));
            return new ExactInterval(Math.Max(0, r.Lo), r.Hi);
        }

        /// <summary> a * a, never negative </summary>
        [MethodImpl(JitHints.Optimize)]
        public static ExactInterval Square(ExactInterval a)
        {
            if (a.Lo >= 0)
                return make(a.Lo * a.Lo, a.Hi * a.Hi);
            if (a.Hi <= 0)
                return make(a.Hi * a.Hi, a.Lo * a.Lo);
            double m = Math.Max(-a.Lo, a.Hi);
            ExactInterval r = make(0, m * m);
            return new ExactInterval(0, r.Hi);
        }

        /// <summary> +1 or -1 if the sign of every value inside is that, 0 if the interval is exactly [0, 0], else 2 </summary>
        public int Sign()
        {
            if (Lo > 0) return 1;
            if (Hi < 0) return -1;
            if (Lo == 0 && Hi == 0) return 0;
            return 2;
        }

        /// <summary>
        /// Outward-rounded sum of two non-negative intervals <paramref name="a"/> and <paramref name="b"/>
        /// (<c>a.Lo &gt;= 0</c>, <c>b.Lo &gt;= 0</c>). Preserves exact <c>[0, 0]</c> identity without widening,
        /// and clamps the lower bound below by <c>max(a.Lo, b.Lo)</c> (hence <c>&gt;= 0</c>). If either operand
        /// has a negative or NaN lower bound, falls back soundly to <c>a + b</c>.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        public static ExactInterval AddNonNegative(ExactInterval a, ExactInterval b)
        {
            if (!(a.Lo >= 0.0 && b.Lo >= 0.0))
                return a + b;
            if (a.Lo == 0.0 && a.Hi == 0.0)
                return b;
            if (b.Lo == 0.0 && b.Hi == 0.0)
                return a;
            ExactInterval sum = a + b;
            double lo = sum.Lo;
            if (lo < a.Lo) lo = a.Lo;
            if (lo < b.Lo) lo = b.Lo;
            return new ExactInterval(lo, sum.Hi);
        }
    }


    /// <summary>
    /// An exact dyadic number M * 2^E (every finite double is one), with exact sum, difference and product, for
    /// the exact stage of the predicates.
    /// </summary>
    internal struct ExactDyadic
    {
        public readonly BigInteger M;
        public readonly int E;

        public ExactDyadic(BigInteger m, int e) { M = m; E = e; }

        public static readonly ExactDyadic Zero = new ExactDyadic(BigInteger.Zero, 0);

        /// <summary> the finite double x exactly </summary>
        [MethodImpl(JitHints.Optimize)]
        public static ExactDyadic Of(double x)
        {
            if (x == 0)
                return Zero;
            long bits = BitConverter.DoubleToInt64Bits(x);
            bool negative = bits < 0;
            int exp = (int)((bits >> 52) & 0x7FF);
            long frac = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0)
                exp = 1;            // subnormal
            else
                frac |= 1L << 52;
            return new ExactDyadic(negative ? -frac : frac, exp - 1075);
        }

        public int Sign { get { return M.Sign; } }

        [MethodImpl(JitHints.Optimize)]
        public static ExactDyadic operator +(ExactDyadic a, ExactDyadic b)
        {
            if (a.M.IsZero) return b;
            if (b.M.IsZero) return a;
            if (a.E == b.E) return new ExactDyadic(a.M + b.M, a.E);
            if (a.E < b.E) return new ExactDyadic(a.M + (b.M << (b.E - a.E)), a.E);
            return new ExactDyadic((a.M << (a.E - b.E)) + b.M, b.E);
        }

        public static ExactDyadic operator -(ExactDyadic a) { return new ExactDyadic(-a.M, a.E); }

        public static ExactDyadic operator -(ExactDyadic a, ExactDyadic b) { return a + (-b); }

        [MethodImpl(JitHints.Optimize)]
        public static ExactDyadic operator *(ExactDyadic a, ExactDyadic b)
        {
            if (a.M.IsZero || b.M.IsZero) return Zero;
            return new ExactDyadic(a.M * b.M, a.E + b.E);
        }

        /// <summary> sign of a - b </summary>
        public static int Compare(ExactDyadic a, ExactDyadic b) { return (a - b).Sign; }

        /// <summary> num / den rounded to the nearest double (ties to even), den != 0; overflow gives infinity </summary>
        [MethodImpl(JitHints.Optimize)]
        public static double Quotient(ExactDyadic num, ExactDyadic den)
        {
            if (den.M.IsZero)
                throw new DivideByZeroException();
            if (num.M.IsZero)
                return 0;
            bool negative = (num.M.Sign < 0) != (den.M.Sign < 0);
            BigInteger n = BigInteger.Abs(num.M), d = BigInteger.Abs(den.M);
            long e = (long)num.E - den.E;
            // q = floor(n 2^shift / d) with 56 or 57 significant bits, plus a sticky bit for the remainder
            long shift = 56 - (ExactPoint3.BitLength(n) - ExactPoint3.BitLength(d));
            BigInteger rem;
            BigInteger q = (shift >= 0) ? BigInteger.DivRem(n << (int)shift, d, out rem)
                                        : BigInteger.DivRem(n, d << (int)(-shift), out rem);
            e -= shift;
            long qb = ExactPoint3.BitLength(q);
            // value = (q + sticky) * 2^e with q < 2^qb, normalized: 2^(qb - 1) <= q
            long topExp = e + qb - 1;              // exponent of the leading bit
            long keep;                             // significant bits the double holds at this exponent
            if (topExp >= -1022) keep = 53;
            else keep = 53 - (-1022 - topExp);     // subnormal
            if (topExp > 1023)
                return negative ? double.NegativeInfinity : double.PositiveInfinity;
            if (keep < 0)
                return negative ? -0.0 : 0.0;      // below half the smallest subnormal (qb >= 55 bits, so keep < 0 is far below)
            long drop = qb - keep;                 // >= 3
            BigInteger mant = q >> (int)drop;
            BigInteger low = q - (mant << (int)drop);
            BigInteger half = BigInteger.One << (int)(drop - 1);
            int cmp = low.CompareTo(half);
            bool roundUp = cmp > 0 || (cmp == 0 && (rem.IsZero == false || mant.IsEven == false));
            if (roundUp)
                mant += 1;
            long me = e + drop;                    // value = mant * 2^me
            double m = (double)mant;               // exact: at most 54 bits, and 2^53 + 1 does not occur after rounding up
            double r = ExactPoint3.ScaleB(m, (int)me);
            return negative ? -r : r;
        }
    }
}
