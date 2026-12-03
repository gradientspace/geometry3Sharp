using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using g3;
using Meshing2Acceptance;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Regression, equivalence, invariance, and edge-case tests for the M1 performance optimizations in
    /// <see cref="DelaunayKernel2"/> and <see cref="DelaunayMesh2"/> (linear-time radix <c>InsertionOrder</c>,
    /// 4-bit Hilbert lookup table, deferred coordinate-validation error formatting, and <c>Locate</c>/<c>Cavity</c>/
    /// <c>CanonicalizeTies</c>/<c>Extract</c> hot-path improvements).
    /// </summary>
    public class DelaunayMesh2OptimizationTests
    {
        // Verbatim copy of master's reference InsertionOrder (Array.Sort + SortTies + bit-by-bit HilbertIndex)
        // so tests assert element-for-element identity on every required distribution and edge case.
        static int[] ReferenceInsertionOrder(double[] x, double[] y)
        {
            int n = x.Length;
            var order = new int[n];
            if (n == 0) return order;
            var gx = ReferenceGridRanks(x);
            var gy = ReferenceGridRanks(y);
            int levels = 0;
            while ((1 << levels) < n && levels < 30) ++levels;
            var keys = new long[n];
            for (int i = 0; i < n; ++i) {
                long hilbert = ReferenceHilbertIndex(gx[i], gy[i]);
                ulong h = ReferenceMix((ulong)i);
                int r = 0;
                while (r < levels && (h & 1) == 0) { h >>= 1; ++r; }
                keys[i] = ((long)(levels - r) << 32) | hilbert;
                order[i] = i;
            }
            Array.Sort(keys, order);
            ReferenceSortTies(keys, order);
            return order;
        }

        static int[] ReferenceGridRanks(double[] v)
        {
            int n = v.Length;
            var sorted = (double[])v.Clone();
            var index = new int[n];
            for (int i = 0; i < n; ++i) index[i] = i;
            Array.Sort(sorted, index);
            var grid = new int[n];
            int first = 0;
            for (int i = 0; i < n; ++i) {
                if (i > 0 && sorted[i] != sorted[i - 1]) first = i;
                grid[index[i]] = (int)((long)first * 65536 / n);
            }
            return grid;
        }

        static void ReferenceSortTies(long[] keys, int[] items)
        {
            int n = keys.Length;
            for (int i = 0; i < n; ) {
                int j = i + 1;
                while (j < n && keys[j] == keys[i]) ++j;
                if (j - i > 1) Array.Sort(items, i, j - i);
                i = j;
            }
        }

        static ulong ReferenceMix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        static long ReferenceHilbertIndex(int x, int y)
        {
            long d = 0;
            for (int s = 1 << 15; s > 0; s >>= 1) {
                int rx = (x & s) > 0 ? 1 : 0, ry = (y & s) > 0 ? 1 : 0;
                d += (long)s * s * ((3 * rx) ^ ry);
                if (ry == 0) {
                    if (rx == 1) { x = s - 1 - x; y = s - 1 - y; }
                    int t = x; x = y; y = t;
                }
            }
            return d;
        }

        static void AssertSameInsertionOrder(double[] x, double[] y, string label)
        {
            var expected = ReferenceInsertionOrder(x, y);
            var viaDispatch = DelaunayKernel2.InsertionOrder(x, y);
            var viaRadix = DelaunayKernel2.InsertionOrderRadix(x, y);
            var pts = new Vector2d[x.Length];
            for (int i = 0; i < x.Length; ++i) pts[i] = new Vector2d(x[i], y[i]);
            var viaVec = DelaunayKernel2.InsertionOrder(pts);

            Assert.True(expected.SequenceEqual(viaDispatch), label + ": InsertionOrder(x, y) differed from reference");
            Assert.True(expected.SequenceEqual(viaRadix), label + ": InsertionOrderRadix(x, y) differed from reference");
            Assert.True(expected.SequenceEqual(viaVec), label + ": InsertionOrder(Vector2d[]) differed from reference");
        }

        [Fact]
        public void InsertionOrder_TinySizes_ZeroOneTwoThree_MatchReferenceElementForElement()
        {
            AssertSameInsertionOrder(Array.Empty<double>(), Array.Empty<double>(), "n=0");
            AssertSameInsertionOrder(new[] { 3.5 }, new[] { -2.25 }, "n=1");
            AssertSameInsertionOrder(new[] { 1.0, 0.0 }, new[] { 2.0, 3.0 }, "n=2 distinct");
            AssertSameInsertionOrder(new[] { 1.0, 1.0 }, new[] { 2.0, 2.0 }, "n=2 equal");
            AssertSameInsertionOrder(new[] { -0.0, 0.0 }, new[] { 0.0, -0.0 }, "n=2 signed zeros");
            AssertSameInsertionOrder(new[] { 2.0, 0.0, 1.0 }, new[] { 5.0, 5.0, -1.0 }, "n=3 mixed");
            AssertSameInsertionOrder(new[] { 1.0, 1.0, 1.0 }, new[] { 1.0, 1.0, 1.0 }, "n=3 all equal");
            AssertSameInsertionOrder(new[] { -1e308, 0.0, 1e308 }, new[] { double.Epsilon, -0.0, -double.Epsilon }, "n=3 extremes");
        }

        [Fact]
        public void InsertionOrder_SignedZerosAdjacent_ShareRankAndMatchReference()
        {
            // Small case (directly exercises InsertionOrderSmall + InsertionOrderRadix)
            double[] sx = { -0.0, +0.0, -0.0, +0.0, -1e-300, +1e-300, -double.Epsilon, +double.Epsilon, -0.0, +0.0 };
            double[] sy = { +0.0, -0.0, +0.0, -0.0, +0.0, -0.0, -0.0, +0.0, 1.0, -1.0 };
            AssertSameInsertionOrder(sx, sy, "signed zeros small");

            // Large case above RadixThreshold with -0.0 interleaved next to +0.0 and tiny subnormals
            const int n = 512;
            var x = new double[n];
            var y = new double[n];
            for (int i = 0; i < n; ++i) {
                switch (i % 6) {
                    case 0: x[i] = -0.0; y[i] = +0.0; break;
                    case 1: x[i] = +0.0; y[i] = -0.0; break;
                    case 2: x[i] = -0.0; y[i] = -0.0; break;
                    case 3: x[i] = +0.0; y[i] = +0.0; break;
                    case 4: x[i] = -double.Epsilon; y[i] = double.Epsilon; break;
                    default: x[i] = double.Epsilon; y[i] = -double.Epsilon; break;
                }
            }
            AssertSameInsertionOrder(x, y, "signed zeros n=512");
        }

        [Fact]
        public void InsertionOrder_SubnormalsAndExtremeValuesNearMaxDouble_MatchReference()
        {
            double[] palette = {
                double.NegativeInfinity,
                -double.MaxValue,
                -1e308,
                -1e307,
                -1e100,
                -1.0,
                -2.2250738585072014e-308, // -MinNormal
                -2.225073858507201e-308,  // largest negative subnormal
                -1e-320,
                -double.Epsilon,
                -0.0,
                +0.0,
                +double.Epsilon,
                +1e-320,
                +2.225073858507201e-308,  // largest positive subnormal
                +2.2250738585072014e-308, // +MinNormal
                +1.0,
                +1e100,
                +1e307,
                +1e308,
                +double.MaxValue,
                double.PositiveInfinity
            };

            // Small direct palette (reversing y relative to x)
            var smallY = Enumerable.Reverse(palette).ToArray();
            AssertSameInsertionOrder(palette, smallY, "extreme palette small");

            // Large randomized sample above RadixThreshold mixing subnormals, +/-1e308, signed zeros, and +/-MaxValue
            const int n = 600;
            var rng = new Random(1337);
            var x = new double[n];
            var y = new double[n];
            for (int i = 0; i < n; ++i) {
                x[i] = palette[rng.Next(palette.Length)];
                y[i] = palette[rng.Next(palette.Length)];
            }
            AssertSameInsertionOrder(x, y, "extreme palette n=600");
        }

        [Theory]
        [InlineData(1, 0.0)]
        [InlineData(2, -0.0)]
        [InlineData(3, 42.5)]
        [InlineData(64, -1e308)]
        [InlineData(512, 1e-320)]
        [InlineData(512, -0.0)]
        public void InsertionOrder_SingleValueRepeatedNTimes_MatchesReference(int n, double value)
        {
            var x = Enumerable.Repeat(value, n).ToArray();
            var y = Enumerable.Repeat(value, n).ToArray();
            AssertSameInsertionOrder(x, y, $"single value {value} x {n}");
        }

        [Fact]
        public void InsertionOrder_RandomAndManyDuplicates_AcrossRadixThreshold_MatchReference()
        {
            int[] sizes = { 10, 64, 127, 128, 129, 257, 4096 };
            foreach (int n in sizes) {
                var rng = new Random(1000 + n);
                var rx = new double[n];
                var ry = new double[n];
                for (int i = 0; i < n; ++i) {
                    rx[i] = (rng.NextDouble() - 0.5) * 2e6;
                    ry[i] = (rng.NextDouble() - 0.5) * 2e6;
                }
                AssertSameInsertionOrder(rx, ry, "random n=" + n);

                // Heavy duplicates: only 5 x values and 7 y values -> huge equal-key runs exercising stable tie order
                var dx = new double[n];
                var dy = new double[n];
                for (int i = 0; i < n; ++i) {
                    dx[i] = (rng.Next(5) - 2) * 10.0;
                    dy[i] = (rng.Next(7) - 3) * 10.0;
                }
                AssertSameInsertionOrder(dx, dy, "many duplicates n=" + n);
            }
        }

        [Fact]
        public void InsertionOrder_OneMillionGrid_MatchesReferenceElementForElement()
        {
            const int side = 1000;
            const int n = side * side;
            var x = new double[n];
            var y = new double[n];
            for (int i = 0; i < n; ++i) {
                x[i] = i % side;
                y[i] = i / side;
            }
            var expected = ReferenceInsertionOrder(x, y);
            var actual = DelaunayKernel2.InsertionOrder(x, y);
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < n; ++i) {
                if (expected[i] != actual[i])
                    Assert.Fail($"1M grid insertion order mismatch at index {i}: expected {expected[i]}, got {actual[i]}");
            }
        }

        [Fact]
        public void InsertionOrder_SingleNaN_MapsBeforeNegativeInfinity_AndMatchesReference()
        {
            double[] sx = { double.PositiveInfinity, -1.0, double.NaN, double.NegativeInfinity, -0.0, 0.0, 1.0 };
            double[] sy = { 0.0, double.NaN, -double.MaxValue, 1e308, -double.Epsilon, double.Epsilon, double.NegativeInfinity };
            AssertSameInsertionOrder(sx, sy, "single NaN small");

            const int n = 256;
            var x = new double[n];
            var y = new double[n];
            for (int i = 0; i < n; ++i) {
                x[i] = i - 128;
                y[i] = 128 - i;
            }
            x[17] = double.NaN;
            y[203] = double.NaN;
            x[0] = double.NegativeInfinity;
            y[1] = double.PositiveInfinity;
            AssertSameInsertionOrder(x, y, "single NaN n=256");
        }

        [Theory]
        [InlineData(double.NaN, 0.0, "x")]
        [InlineData(0.0, double.NaN, "y")]
        [InlineData(double.NaN, double.PositiveInfinity, "x")]
        [InlineData(double.PositiveInfinity, 0.0, "x")]
        [InlineData(0.0, double.NegativeInfinity, "y")]
        [InlineData(1.0000000001e70, 0.0, "x")]
        [InlineData(0.0, -2e70, "y")]
        public void Compute_InvalidCoordinate_MatchesExactExceptionTypeAndMessage_OnArrayAndList(double badX, double badY, string axis)
        {
            var arr = new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(badX, badY), new Vector2d(0, 1) };
            var list = new List<Vector2d>(arr);
            double badVal = axis == "x" ? badX : badY;
            string expectedMessage = "points[2] has an invalid " + axis + " coordinate (" +
                badVal.ToString("R", CultureInfo.InvariantCulture) +
                "): it must be finite and at most 1e70 in absolute value.";

            var exArr = Assert.Throws<ArgumentException>(() => new DelaunayMesh2().Compute(arr));
            Assert.Equal(expectedMessage, exArr.Message);

            var exList = Assert.Throws<ArgumentException>(() => new DelaunayMesh2().Compute(list));
            Assert.Equal(expectedMessage, exList.Message);

            Assert.Throws<ArgumentNullException>(() => new DelaunayMesh2().Compute(null));
        }

        [Fact]
        public void Compute_ValidBoundaryCoordinatesAndSignedZero_OnArrayAndList_SucceedsAndNormalizesZero()
        {
            double lim = DelaunayMesh2.CoordinateLimit;
            var arr = new[] {
                new Vector2d(-lim, -lim),
                new Vector2d(lim, -lim),
                new Vector2d(lim, lim),
                new Vector2d(-lim, lim),
                new Vector2d(-0.0, -0.0)
            };
            var list = new List<Vector2d>(arr);
            var resArr = new DelaunayMesh2().Compute(arr);
            var resList = new DelaunayMesh2().Compute(list);
            Assert.Equal(Triangulation2Status.Success, resArr.Status);
            Assert.Equal(Triangulation2Status.Success, resList.Status);
            Assert.True(resArr.Mesh.IsValid(out string reasonArr), reasonArr);
            Assert.True(resList.Mesh.IsValid(out string reasonList), reasonList);
            Assert.Equal(resArr.Mesh.Triangles, resList.Mesh.Triangles);
            Assert.Equal(resArr.Mesh.Neighbours, resList.Mesh.Neighbours);
            Assert.All(resList.Mesh.Vertices, v => {
                Assert.NotEqual(long.MinValue, BitConverter.DoubleToInt64Bits(v.x));
                Assert.NotEqual(long.MinValue, BitConverter.DoubleToInt64Bits(v.y));
            });
        }

        static Mesh2Input ApplySimilarity(Similarity s, Mesh2Input input)
        {
            var e = s.Rotation * Vector3d.AxisX;
            double norm = Math.Sqrt(e.x * e.x + e.y * e.y), cos = e.x / norm, sin = e.y / norm;
            var result = new Mesh2Input { X = new double[input.Count], Y = new double[input.Count] };
            for (int i = 0; i < input.Count; ++i) {
                result.X[i] = s.Scale * (cos * input.X[i] - sin * input.Y[i]) + s.Translation.x;
                result.Y[i] = s.Scale * (sin * input.X[i] + cos * input.Y[i]) + s.Translation.y;
            }
            return result;
        }

        static string[] CanonicalTriangles(Mesh2Output o) => o.Triangles.Select(t => {
            int k = t[0] < t[1] && t[0] < t[2] ? 0 : t[1] < t[2] ? 1 : 2;
            return t[k] + " " + t[(k + 1) % 3] + " " + t[(k + 2) % 3];
        }).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        [Fact]
        public void SimilarityAll2D_AboveRadixThreshold_PreservesValidityAndExactTies()
        {
            // Grid 16x16 (n=256 >= RadixThreshold): every cell is a cocircular tie, exercising radix order + CanonicalizeTies + Fan.
            var gridX = new double[256];
            var gridY = new double[256];
            for (int i = 0; i < 256; ++i) { gridX[i] = i % 16; gridY[i] = i / 16; }
            var grid = new Mesh2Input { X = gridX, Y = gridY };

            // General-position integer set (n=200 >= RadixThreshold)
            var rng = new Random(42);
            var genX = new double[200];
            var genY = new double[200];
            for (int i = 0; i < 200; ++i) { genX[i] = rng.Next(1 << 20); genY[i] = rng.Next(1 << 20); }
            var general = new Mesh2Input { X = genX, Y = genY };

            var candidate = new DelaunayMesh2Candidate();
            var baseGrid = candidate.Run(grid);
            var baseGridTris = CanonicalTriangles(baseGrid);
            var baseGen = candidate.Run(general);
            var baseGenTris = CanonicalTriangles(baseGen);

            foreach (var s in Similarity.All2D()) {
                var tg = ApplySimilarity(s, grid);
                var og = candidate.Run(tg);
                var rg = Oracle.Check(tg, og, new OracleExpect { Milestone = Milestone.M1 });
                Assert.True(rg.Ok, "grid " + s.Name + ": " + rg);
                if (s.IsExact)
                    Assert.Equal(baseGridTris, CanonicalTriangles(og));

                var tn = ApplySimilarity(s, general);
                var on = candidate.Run(tn);
                var rn = Oracle.Check(tn, on, new OracleExpect { Milestone = Milestone.M1 });
                Assert.True(rn.Ok, "general " + s.Name + ": " + rn);
                Assert.Equal(baseGenTris, CanonicalTriangles(on));
            }
        }

        [Fact]
        public void RepeatedReuseAndParallelRuns_AboveRadixThreshold_AreBitIdenticalAndValid()
        {
            const int n = 2000;
            var rng = new Random(77);
            var pts = new Vector2d[n];
            for (int i = 0; i < n; ++i) {
                if (i % 10 == 0) pts[i] = new Vector2d(i % 20, (i / 20) % 20); // tied grid subset + duplicates
                else pts[i] = new Vector2d(rng.NextDouble() * 100.0, rng.NextDouble() * 100.0);
            }

            var mesher = new DelaunayMesh2();
            var first = mesher.Compute(pts);
            Assert.Equal(Triangulation2Status.Success, first.Status);
            Assert.True(first.Mesh.IsValid(out string reason), reason);
            Assert.True(first.Mesh.TriangleCount > 0);
            Assert.All(first.Mesh.Vertices, v => Assert.True(!double.IsNaN(v.x) && !double.IsInfinity(v.x) && !double.IsNaN(v.y) && !double.IsInfinity(v.y)));

            // Reuse same instance across a different list-backed input, then repeat
            var altList = new List<Vector2d> { new Vector2d(0, 0), new Vector2d(2, 0), new Vector2d(2, 2), new Vector2d(0, 2) };
            var altRes = mesher.Compute(altList);
            Assert.Equal(Triangulation2Status.Success, altRes.Status);
            Assert.Equal(2, altRes.Mesh.TriangleCount);

            var second = mesher.Compute(pts);
            Assert.Equal(first.Mesh.Triangles, second.Mesh.Triangles);
            Assert.Equal(first.Mesh.Neighbours, second.Mesh.Neighbours);
            Assert.Equal(first.Mesh.InputToVertex, second.Mesh.InputToVertex);

            // Parallel runs on the same shared instance
            var parallel = new Triangulation2Result[4];
            Parallel.For(0, 4, idx => parallel[idx] = mesher.Compute(pts));
            for (int idx = 0; idx < 4; ++idx) {
                Assert.Equal(Triangulation2Status.Success, parallel[idx].Status);
                Assert.Equal(first.Mesh.Triangles, parallel[idx].Mesh.Triangles);
                Assert.Equal(first.Mesh.Neighbours, parallel[idx].Mesh.Neighbours);
                Assert.Equal(first.Mesh.InputToVertex, parallel[idx].Mesh.InputToVertex);
            }
        }
    }
}
