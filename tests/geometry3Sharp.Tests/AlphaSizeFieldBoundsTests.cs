using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>The box lower bound, SafeDistance and the full-scan fallback of AlphaSizeField (tools/Z3Pilot/alpha_size_field.py has the derivation).</summary>
    public class AlphaSizeFieldBoundsTests
    {
        // the distance AlphaSizeField.At computes for a sample at diff = p - x (VisitOne): the plain sqrt of a normal d2, else SafeDistance
        static double SampleDistance(Vector3d p, Vector3d x)
        {
            Vector3d diff = p - x;
            double d2 = diff.LengthSquared;
            return d2 >= 2.2250738585072014e-308 && !double.IsInfinity(d2) ? Math.Sqrt(d2) : AlphaSizeField.SafeDistance(diff);
        }

        // value * 2^1074 exactly
        static BigInteger Scaled(double d)
        {
            long b = BitConverter.DoubleToInt64Bits(d);
            int ex = (int)((b >> 52) & 0x7FF);
            long m = b & 0xFFFFFFFFFFFFFL;
            if (ex == 0) ex = 1; else m |= 1L << 52;
            BigInteger r = new BigInteger(m) << (ex - 1);
            return b < 0 ? -r : r;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-300)]
        [InlineData(-520)]
        public void BoxDistanceLower_NeverExceedsTheExactDistanceToTheBox(int e)
        {
            // A rounded-down gap is below the true gap, but the square root of the rounded sum of squares can be above the true norm by a few units of
            // 2^-53: the (1 - 8 eps) factor covers it. Without it about 1 case in 150 here exceeds the exact box distance.
            var rnd = new Random(11 + e);
            int positive = 0;
            for (int i = 0; i < 100000; ++i) {
                Func<double> g = () => ExactPoint3.ScaleB(1.0 + rnd.NextDouble(), e - rnd.Next(3));
                Vector3d x = (i & 1) == 0 ? Vector3d.Zero : new Vector3d(ExactPoint3.ScaleB(rnd.NextDouble(), e), ExactPoint3.ScaleB(rnd.NextDouble(), e), ExactPoint3.ScaleB(rnd.NextDouble(), e));
                Vector3d lo = x + new Vector3d(g(), g(), g());
                Vector3d hi = lo + new Vector3d(ExactPoint3.ScaleB(rnd.NextDouble(), e), ExactPoint3.ScaleB(rnd.NextDouble(), e), ExactPoint3.ScaleB(rnd.NextDouble(), e));
                double bd = AlphaSizeField.BoxDistanceLower(x, lo, hi);
                BigInteger d2 = BigInteger.Zero;
                for (int a = 0; a < 3; ++a) {
                    BigInteger gap = BigInteger.Max(BigInteger.Zero, Scaled(lo[a]) - Scaled(x[a]));
                    d2 += gap * gap;
                }
                BigInteger b = Scaled(bd);
                if (bd > 0) positive++;
                Assert.True(b * b <= d2, $"e={e}: bound {bd:R} exceeds the exact box distance, x={x}, lo={lo}");
            }
            Assert.True(positive > 90000);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-300)]
        [InlineData(-520)]
        public void BoxDistanceLower_NeverExceedsTheComputedDistanceOfASampleInTheBox(int e)
        {
            // the pruned cell must not hold a sample whose computed distance is below the bound (in the scaled path the margin is needed here)
            var rnd = new Random(7 + e);
            int positive = 0;
            for (int i = 0; i < 100000; ++i) {
                Func<double> g = () => ExactPoint3.ScaleB(1.0 + rnd.NextDouble(), e - rnd.Next(3));
                Vector3d x = Vector3d.Zero;
                Vector3d p = new Vector3d(g(), g(), g());
                double bd = AlphaSizeField.BoxDistanceLower(x, p, p);
                double dc = SampleDistance(p, x);
                if (bd > 0) positive++;
                Assert.True(bd <= dc, $"e={e}: bound {bd:R} exceeds the sample distance {dc:R} at p={p}");
            }
            Assert.True(positive > 90000);
        }

        [Fact]
        public void BoxDistanceLower_IsZeroInsideAndBelowTheDistanceToTheBox()
        {
            var bmin = new Vector3d(0, 0, 0);
            var bmax = new Vector3d(1, 1, 1);
            Assert.Equal(0.0, AlphaSizeField.BoxDistanceLower(new Vector3d(0.5, 0.5, 0.5), bmin, bmax));
            double d = AlphaSizeField.BoxDistanceLower(new Vector3d(4, 5, 1), bmin, bmax);
            Assert.True(d <= 5.0 && d > 5.0 * (1 - 1e-14), $"{d:R}");
        }

        [Fact]
        public void SizeField_NormalRadius_TinySampleDistanceUsesSafeDistance()
        {
            // r2 is normal but the sample is 2^-537 away: d2 underflows to 0 with a plain sqrt, SafeDistance keeps the distance
            double d = ExactPoint3.ScaleB(0.85, -537);
            double aMin = ExactPoint3.ScaleB(1.0, -1000);
            var f = new AlphaSizeField(new[] { Vector3d.Zero }, new[] { aMin }, 1.0, aMin, 1.0);
            double v = f.At(new Vector3d(d, d, 0));
            double expected = aMin + d * Math.Sqrt(2.0);
            Assert.True(Math.Abs(v - expected) <= 1e-12 * expected, $"{v:R} vs {expected:R}");
        }

        [Fact]
        public void SizeField_WindowBeyondTheGrid_FallsBackToTheFullScanWithoutHanging()
        {
            // a query window of more than 2^53 cells per axis: the grid walk would not end in any useful time, the full scan must run
            double slope = ExactPoint3.ScaleB(1.0, -1023);
            var f = new AlphaSizeField(new[] { Vector3d.Zero }, new[] { 1.0 }, 2.5, 1.0, slope);
            Vector3d q = new Vector3d(-ExactPoint3.ScaleB(1.0, 1023), 0, 0);
            int visited = -1;
            double v = 0;
            Task t = Task.Run(() => { v = f.At(q, out visited); });
            Assert.True(t.Wait(TimeSpan.FromSeconds(20)), "At did not return: the full-scan fallback for wide query windows is missing");
            Assert.Equal(2.0, v, 12);
            Assert.Equal(1, visited);
        }
    }
}
