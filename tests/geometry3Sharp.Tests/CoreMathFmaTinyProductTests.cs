// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
// The software fused multiply-add (CoreMath.SoftwareFusedMultiplyAdd, used on .NET Framework / netstandard2.0) for products with
// |round(x*y)| < 2^-969. There the Dekker error term of the product is inexact (partial products of the split are subnormal), and a
// tie that depends on the sign of the true error term can round the wrong way, 1 ulp off, when the fast path accepts the product.
// Every case is checked against the exact BigInteger reference (CoreMathReference.Fma) and, on .NET Core, the hardware instruction.
using System;
using System.Text;
using g3.CoreMathPort;
using Xunit;

namespace g3.Tests
{
    public class CoreMathFmaTinyProductTests
    {
        static double D(ulong bits) { return BitConverter.Int64BitsToDouble((long)bits); }
        static string Hex(double d) { return BitConverter.DoubleToInt64Bits(d).ToString("X16"); }

        // a double with the unbiased exponent e (below -1022: subnormal) and a random mantissa
        static double Make(Random r, int e, bool neg)
        {
            ulong mant = ((ulong)r.Next() << 31 ^ (ulong)r.Next()) & ((1UL << 52) - 1);
            ulong bits;
            if (e >= -1022) bits = ((ulong)(e + 1023) << 52) | mant;
            else { int sh = -1022 - e; bits = sh >= 53 ? 0UL : (((1UL << 52) | mant) >> sh); }
            if (neg) bits |= 1UL << 63;
            return D(bits);
        }

        // x * y rounds to xh = an odd multiple of half an ulp of the sum sh = xh + z, and z is a multiple of that ulp: the sum is a tie
        // of sh, decided by the sign of the error term of x * y alone. exp(xh) in [eLo, eHi], exp(x) in [exLo, exHi].
        static double[] TieTriple(Random r, int eLo, int eHi, int exLo, int exHi)
        {
            int e = r.Next(eLo, eHi + 1);
            int t = r.Next(2) == 0 ? r.Next(0, 6) : r.Next(0, 53);
            int ex = Math.Max(-1074, Math.Min(1023, r.Next(exLo, exHi + 1)));
            ulong m = (1UL << 52) | ((ulong)r.Next() << 31 ^ (ulong)r.Next()) & ((1UL << 52) - 1);
            m = (m >> (t + 1) << (t + 1)) | (1UL << t);
            double target = D(((ulong)(e + 1023) << 52) | (m & ((1UL << 52) - 1)));
            double x = Make(r, ex, false);
            double y = target / x;
            for (int k = -2; k <= 2; k++)
            {
                double yy = D((ulong)((long)BitConverter.DoubleToInt64Bits(y) + k));
                if (x * yy == target) { y = yy; if (r.Next(2) == 0) break; }
            }
            if (r.Next(2) == 0) x = -x;
            double xh = x * y;
            int u = e - 52 + t + 1;                                   // the exponent of an ulp of the sum
            double U = u < -1000 ? D(1UL << Math.Max(0, u + 1074)) : Math.Pow(2, u);
            ulong kk = (1UL << 52) + ((ulong)r.Next() << 20 ^ (ulong)r.Next()) % (1UL << 51);
            double z = (r.Next(2) == 0 ? 1 : -1) * (double)kk * U;
            if (r.Next(4) == 0) z = -xh;
            return new[] { x, y, z };
        }

        static void Check(double x, double y, double z, StringBuilder bad, ref int mismatches)
        {
            double want = CoreMathReference.Fma(x, y, z);
            double soft = CoreMath.SoftwareFusedMultiplyAdd(x, y, z);
            bool ok = BitConverter.DoubleToInt64Bits(soft) == BitConverter.DoubleToInt64Bits(want);
            string line = "fma(" + Hex(x) + ", " + Hex(y) + ", " + Hex(z) + ") expected " + Hex(want) + ", software " + Hex(soft);
#if NETCOREAPP3_0_OR_GREATER
            double hw = Math.FusedMultiplyAdd(x, y, z);
            if (BitConverter.DoubleToInt64Bits(hw) != BitConverter.DoubleToInt64Bits(want)) { ok = false; line += ", hardware " + Hex(hw); }
#endif
            if (!ok) { ++mismatches; if (mismatches <= 5) bad.AppendLine(line); }
        }

        static void Campaign(int n, int seed, int eLo, int eHi, int exLo, int exHi)
        {
            var r = new Random(seed);
            var bad = new StringBuilder();
            int mismatches = 0;
            for (int i = 0; i < n; ++i)
            {
                double[] c = TieTriple(r, eLo, eHi, exLo, exHi);
                Check(c[0], c[1], c[2], bad, ref mismatches);
            }
            Assert.True(mismatches == 0, mismatches + " of " + n + "\n" + bad);
        }

        [Theory]
        [InlineData(0xA2CCF7C78C081758UL, 0x1D684D827BF525A4UL, 0x8362AB4B314B746DUL, 0x8362AB4B314B7473UL)]
        [InlineData(0xA139BD5451AFC6D1UL, 0x1EC3E43CDF728920UL, 0x03600E373176A2B0UL, 0x03600E373176A2AFUL)]
        [InlineData(0x35D29613E729DFC7UL, 0x0A44A912DFCE8316UL, 0x036556D3EC3D966AUL, 0x036556D3EC3D966BUL)]
        public void TinyProductTie_IsRoundedCorrectly(ulong xb, ulong yb, ulong zb, ulong expected)
        {
            double x = D(xb), y = D(yb), z = D(zb);
            Assert.Equal(expected, (ulong)BitConverter.DoubleToInt64Bits(CoreMathReference.Fma(x, y, z)));      // the reference agrees with the pinned bits
            Assert.Equal(Hex(D(expected)), Hex(CoreMath.SoftwareFusedMultiplyAdd(x, y, z)));
            Assert.Equal(Hex(D(expected)), Hex(CoreMath.FusedMultiplyAdd(x, y, z)));
        }

        [Fact]
        public void TinyProductTies_BandBelow2Pow969_EqualTheReference()
        {
            // exp(x*y) in [-1022, -969]: the defect band (about 1 in 15000 of these tie cases failed before the guard)
            Campaign(300000, 20261130, -1022, -969, -500, 500);
        }

        [Fact]
        public void TinyProductTies_SubnormalFactor_EqualTheReference()
        {
            // x subnormal, y large: the product is in the guarded band although x is not normal
            Campaign(100000, 7, -1022, -969, -1074, -1000);
        }

        [Fact]
        public void TinyProductTies_JustAboveTheGuard_EqualTheReference()
        {
            // exp(x*y) in [-969, -940]: the fast path is taken and the error term is exact
            Campaign(50000, 11, -969, -940, -500, 500);
        }

        [Fact]
        public void TinyProductTies_AtTheGuardEdge_EqualTheReference()
        {
            // the two binades on either side of 2^-969
            Campaign(200000, 13, -971, -968, -500, 500);
        }

        [Fact]
        public void HugeFactorTies_EqualTheReference()
        {
            // |x| >= 2^990: the Dekker split overflows (NaN error term), the product itself is moderate
            Campaign(50000, 17, -60, 60, 990, 1023);
        }
    }
}
