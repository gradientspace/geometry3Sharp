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
            Assert.True(t.Wait(TimeSpan.FromSeconds(5)), "At did not return: the full-scan fallback for wide query windows is missing");
            Assert.Equal(2.0, v, 12);
            Assert.Equal(1, visited);
        }

        static double BruteAt(Vector3d[] pos, double[] aj, double a0, double aMin, double slope, Vector3d q)
        {
            if (pos.Length == 0 || !(a0 > aMin && slope > 0) || double.IsNaN(q.x) || double.IsNaN(q.y) || double.IsNaN(q.z))
                return a0;
            double radius = (a0 - aMin) / slope;
            double r2 = radius * radius;
            bool normalR2 = r2 >= 2.2250738585072014e-308 && !double.IsInfinity(r2);
            double best = a0;
            for (int i = 0; i < pos.Length; ++i) {
                if (!(aj[i] < a0)) continue;
                Vector3d diff = pos[i] - q;
                double d;
                if (normalR2) {
                    double d2 = diff.LengthSquared;
                    if (!(d2 <= r2)) continue;
                    d = d2 >= 2.2250738585072014e-308 ? Math.Sqrt(d2) : AlphaSizeField.SafeDistance(diff);
                } else {
                    d = AlphaSizeField.SafeDistance(diff);
                    if (!(d <= radius)) continue;
                }
                double v = aj[i] + slope * d;
                if (v < best) best = v;
            }
            return best;
        }

        [Fact]
        public void SizeField_Bvh_MatchesBruteForceBitForBit_AcrossScalesAndThreads()
        {
            const double a0 = 1.0, aMin = 0.25, slope = 0.25;
            var rnd = new Random(1337);
            // Multi-cluster unthinned points (grid spacing 0.25 > h = 0.125 so FineSamples == n) covering leaf-only (<=8),
            // 1-split (9), medium (64), and deep multi-cluster BVH (600) — every size checked bit-for-bit against brute force.
            foreach (int n in new[] { 1, 8, 9, 64, 600 }) {
                var pos = new Vector3d[n];
                var aj = new double[n];
                for (int i = 0; i < n; ++i) {
                    int cluster = i % 4;
                    int local = i / 4;
                    Vector3d basePt = cluster == 0 ? Vector3d.Zero
                        : cluster == 1 ? new Vector3d(12, 0, 0)
                        : cluster == 2 ? new Vector3d(0, 15, 3)
                        : new Vector3d(6, 7, -8);
                    int gx = local % 6, gy = (local / 6) % 6, gz = local / 36;
                    pos[i] = basePt + new Vector3d(gx * 0.25, gy * 0.25, gz * 0.25);
                    aj[i] = aMin + (a0 - aMin) * 0.9 * rnd.NextDouble();
                }
                var f = new AlphaSizeField(pos, aj, a0, aMin, slope);
                Assert.Equal(n, f.FineSamples);

                var queries = new Vector3d[120];
                for (int q = 0; q < 100; ++q)
                    queries[q] = new Vector3d(rnd.NextDouble() * 24 - 4, rnd.NextDouble() * 24 - 4, rnd.NextDouble() * 20 - 10);
                for (int q = 100; q < 115; ++q)
                    queries[q] = pos[q % n]; // exact hits
                queries[115] = new Vector3d(1000, 1000, 1000);
                queries[116] = new Vector3d(double.PositiveInfinity, 0, 0);
                queries[117] = new Vector3d(double.NegativeInfinity, 0, 0);
                queries[118] = new Vector3d(double.NaN, 0, 0);
                queries[119] = new Vector3d(0, double.NaN, 0);

                var refBits = new long[queries.Length];
                var refVis = new int[queries.Length];
                for (int q = 0; q < queries.Length; ++q) {
                    double got = f.At(queries[q], out int vis);
                    refBits[q] = BitConverter.DoubleToInt64Bits(got);
                    refVis[q] = vis;
                    double brute = BruteAt(pos, aj, a0, aMin, slope, queries[q]);
                    Assert.Equal(BitConverter.DoubleToInt64Bits(brute), refBits[q]);
                }

                if (n == 600) {
                    // Exact 2^k scale invariance for both value bits and visited count
                    foreach (int exp in new[] { -20, 20 }) {
                        double s = ExactPoint3.ScaleB(1.0, exp);
                        var spos = new Vector3d[n];
                        var saj = new double[n];
                        for (int i = 0; i < n; ++i) { spos[i] = pos[i] * s; saj[i] = aj[i] * s; }
                        var fs = new AlphaSizeField(spos, saj, a0 * s, aMin * s, slope);
                        Assert.Equal(f.FineSamples, fs.FineSamples);
                        for (int q = 0; q < queries.Length; ++q) {
                            double gs = fs.At(queries[q] * s, out int visS);
                            double expected = BitConverter.Int64BitsToDouble(refBits[q]) * s;
                            Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(gs));
                            Assert.Equal(refVis[q], visS);
                        }
                    }

                    // Concurrent thread-safety and determinism across 4 workers
                    var errs = new System.Collections.Concurrent.ConcurrentBag<string>();
                    using (var team = new WorkerTeam(4)) {
                        team.For(4, w => {
                            for (int rep = 0; rep < 3; ++rep) {
                                for (int q = 0; q < queries.Length; ++q) {
                                    double g = f.At(queries[q], out int vis);
                                    if (BitConverter.DoubleToInt64Bits(g) != refBits[q] || vis != refVis[q]) {
                                        errs.Add($"w={w} q={q} bits={BitConverter.DoubleToInt64Bits(g)} vs {refBits[q]} vis={vis} vs {refVis[q]}");
                                        return;
                                    }
                                }
                            }
                        });
                    }
                    Assert.Empty(errs);
                }
            }
        }

        [Fact]
        public void SizeField_Bvh_PrunesFarAndSuboptimalSubtrees()
        {
            // 1000 fine samples across 10 widely separated clusters; queries near one cluster must prune the other 9 clusters
            const double a0 = 1.0, aMin = 0.25, slope = 0.25;
            var pos = new Vector3d[1000];
            var aj = new double[1000];
            for (int c = 0; c < 10; ++c) {
                for (int i = 0; i < 100; ++i) {
                    int idx = c * 100 + i;
                    pos[idx] = new Vector3d(c * 20.0 + (i % 10) * 0.25, (i / 10) * 0.25, 0);
                    aj[idx] = aMin + 0.001 * i;
                }
            }
            var f = new AlphaSizeField(pos, aj, a0, aMin, slope);
            Assert.Equal(1000, f.FineSamples);

            // Far query must prune at the root with 0 visited samples
            Assert.Equal(a0, f.At(new Vector3d(500, 500, 500), out int farVis));
            Assert.Equal(0, farVis);

            // Exact hit on cluster 0's finest sample (alpha = aMin) must prune all other subtrees tightly
            Assert.Equal(aMin, f.At(pos[0], out int hitVis));
            Assert.True(hitVis <= 32, $"expected BVH nearest-first pruning on exact hit (visited {hitVis} of {f.FineSamples})");

            // Queries inside cluster 5 must never scan the other 9 clusters
            double val = f.At(new Vector3d(100.5, 0.5, 0.1), out int nearVis);
            Assert.True(val < a0);
            Assert.True(nearVis <= 150, $"expected BVH pruning on cluster 5 (visited {nearVis} of {f.FineSamples})");

            // Far-outlier test (999 clustered samples + 1 outlier at x = 1e6): both regions must prune cleanly
            var outPos = new Vector3d[1000];
            var outAj = new double[1000];
            for (int i = 0; i < 999; ++i) {
                outPos[i] = new Vector3d((i % 32) * 0.25, (i / 32) * 0.25, 0);
                outAj[i] = aMin + 0.0005 * i;
            }
            outPos[999] = new Vector3d(1e6, 0, 0);
            outAj[999] = aMin;
            var fo = new AlphaSizeField(outPos, outAj, a0, aMin, slope);
            Assert.Equal(1000, fo.FineSamples);
            Assert.Equal(aMin, fo.At(outPos[999], out int outVis));
            Assert.True(outVis <= 16, $"outlier hit visited {outVis}");
            Assert.Equal(aMin, fo.At(outPos[0], out int clVis));
            Assert.True(clVis <= 32, $"cluster hit with far outlier visited {clVis}");
        }

        [Fact]
        public void SizeField_Bvh_HandlesCollinearNearOverflowMixedWideAndSubnormal()
        {
            // 1. Collinear / duplicate split-axis coordinates (x == 0, y == 0, 60 distinct z samples)
            const double a0 = 1.0, aMin = 0.25, slope = 0.25;
            var colPos = new Vector3d[60];
            var colAj = new double[60];
            for (int i = 0; i < 60; ++i) {
                colPos[i] = new Vector3d(0, 0, i * 0.25);
                colAj[i] = aMin + 0.01 * (i % 20);
            }
            var fc = new AlphaSizeField(colPos, colAj, a0, aMin, slope);
            Assert.Equal(60, fc.FineSamples);
            foreach (Vector3d q in new[] { new Vector3d(0, 0, 0), new Vector3d(0.1, 0.2, 7.3), new Vector3d(0, 0, 14.75), new Vector3d(10, 0, 5) })
                Assert.Equal(BitConverter.DoubleToInt64Bits(BruteAt(colPos, colAj, a0, aMin, slope, q)), BitConverter.DoubleToInt64Bits(fc.At(q)));

            // 2. Near-overflow half-span in BuildBvh: x in [-1e308, +1e308] (half-span 1e308) and y in {-1.5e308, +1.5e308} (half-span 1.5e308).
            // Raw bmax - bmin overflows both axes to +Inf and splits on X, so (-0.5e308, 0, 0) lies inside the left X-box (visiting 8 points);
            // 0.5*bmax - 0.5*bmin splits on Y and prunes both leaves (0 visits).
            var ovPos = new Vector3d[16];
            var ovAj = new double[16];
            for (int i = 0; i < 16; ++i) {
                double x = (-1.0 + 2.0 * (i % 8) / 7.0) * 1e308;
                double y = (i < 8 ? -1.5 : 1.5) * 1e308;
                ovPos[i] = new Vector3d(x, y, 0);
                ovAj[i] = 1e305;
            }
            var fov = new AlphaSizeField(ovPos, ovAj, 2e305, 1e305, 0.25);
            Assert.Equal(16, fov.FineSamples);
            Assert.Equal(1e305, fov.At(ovPos[0]));
            Assert.Equal(1e305, fov.At(ovPos[8]));
            Assert.Equal(2e305, fov.At(new Vector3d(-0.5e308, 0, 0), out int ovGapVis));
            Assert.Equal(0, ovGapVis);

            // 3. Mixed BVH + wideItems (normal finite BVH points + wide finite sample + NaN sample)
            double farX = ExactPoint3.ScaleB(1.0, 58);
            var mixPos = new Vector3d[20];
            var mixAj = new double[20];
            for (int i = 0; i < 18; ++i) {
                mixPos[i] = new Vector3d((i % 6) * 0.25, (i / 6) * 0.25, 0);
                mixAj[i] = 0.5;
            }
            mixPos[18] = new Vector3d(farX, 0, 0); mixAj[18] = 0.3;
            mixPos[19] = new Vector3d(double.NaN, 0, 0); mixAj[19] = 0.25;
            var fmix = new AlphaSizeField(mixPos, mixAj, a0, aMin, slope);
            Assert.Equal(20, fmix.FineSamples);
            Assert.Equal(0.5, fmix.At(mixPos[0]));
            Assert.Equal(0.3, fmix.At(mixPos[18]));
            Assert.Equal(a0, fmix.At(new Vector3d(50, 50, 50)));

            // 4. Tiny / subnormal-squared scale (2^-520) BVH parity against brute force
            double sc = ExactPoint3.ScaleB(1.0, -520);
            var tinyPos = new Vector3d[20];
            var tinyAj = new double[20];
            for (int i = 0; i < 20; ++i) {
                tinyPos[i] = new Vector3d((i % 5) * 0.25 * sc, (i / 5) * 0.25 * sc, 0);
                tinyAj[i] = (aMin + 0.02 * i) * sc;
            }
            var ft = new AlphaSizeField(tinyPos, tinyAj, a0 * sc, aMin * sc, slope);
            Assert.Equal(20, ft.FineSamples);
            foreach (Vector3d q in new[] { tinyPos[0], new Vector3d(0.4 * sc, 0.3 * sc, 0.1 * sc), new Vector3d(10 * sc, 0, 0) })
                Assert.Equal(BitConverter.DoubleToInt64Bits(BruteAt(tinyPos, tinyAj, a0 * sc, aMin * sc, slope, q)), BitConverter.DoubleToInt64Bits(ft.At(q)));
        }
    }
}
