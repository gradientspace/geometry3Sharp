using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// TriangleBoxTree orders the boxes along a Morton curve of their centres and splits every range in the middle. The
    /// order only decides which boxes share a node: a query must find exactly the boxes whose closed box overlaps it,
    /// and the self join exactly the overlapping pairs, for any input, including touching and empty boxes, equal
    /// centres, coordinates far apart in magnitude and coordinates that are not finite (the quantization of the curve
    /// must not depend on them). The Boolean results stay the same (ExactBoolean*Tests, the cohort hashes).
    /// </summary>
    public class BoxTreeMortonTests
    {
        static bool closed_overlap(AxisAlignedBox3d a, AxisAlignedBox3d b)
        {
            return !(a.Max.x < b.Min.x || a.Min.x > b.Max.x || a.Max.y < b.Min.y || a.Min.y > b.Max.y || a.Max.z < b.Min.z || a.Min.z > b.Max.z);
        }

        static List<AxisAlignedBox3d> Boxes(int n, int seed, string kind)
        {
            var rand = new Random(seed);
            var boxes = new List<AxisAlignedBox3d>();
            for (int i = 0; i < n; ++i) {
                Vector3d lo, size;
                switch (kind) {
                    case "grid":        // integer boxes: many touch, many share a centre, some are points
                        lo = new Vector3d(rand.Next(0, 12), rand.Next(0, 12), rand.Next(0, 12));
                        size = new Vector3d(rand.Next(0, 3), rand.Next(0, 3), rand.Next(0, 3));
                        break;
                    case "slivers":     // long thin boxes across the scene, and tiny ones
                        lo = new Vector3d(rand.NextDouble(), rand.NextDouble(), rand.NextDouble());
                        size = (i % 3 == 0) ? new Vector3d(rand.NextDouble(), 1e-9, 1e-9) : new Vector3d(1e-7, 1e-7, 1e-7);
                        break;
                    default:            // magnitudes from 1e-300 to 1e300
                        double m = Math.Pow(10, rand.Next(-300, 301));
                        lo = m * new Vector3d(rand.NextDouble() - 0.5, rand.NextDouble() - 0.5, rand.NextDouble() - 0.5);
                        size = m * new Vector3d(rand.NextDouble(), rand.NextDouble(), rand.NextDouble());
                        break;
                }
                boxes.Add(new AxisAlignedBox3d(lo, lo + size));
            }
            return boxes;
        }

        static void AssertExact(List<AxisAlignedBox3d> boxes, int seed)
        {
            var tree = new TriangleBoxTree(boxes);
            var rand = new Random(seed);
            // queries: the boxes themselves (touching included) and random boxes
            var queries = new List<AxisAlignedBox3d>(boxes.Take(200));
            for (int q = 0; q < 50 && boxes.Count > 0; ++q) {
                AxisAlignedBox3d a = boxes[rand.Next(boxes.Count)], b = boxes[rand.Next(boxes.Count)];
                var box = new AxisAlignedBox3d(a.Min, a.Min);
                box.Contain(b.Max);
                queries.Add(box);
            }
            foreach (AxisAlignedBox3d query in queries) {
                var got = new List<int>();
                tree.Query(query, got);
                var expected = Enumerable.Range(0, boxes.Count).Where(i => closed_overlap(boxes[i], query)).ToList();
                Assert.Equal(expected, got.OrderBy(x => x).ToList());
            }
            var pairs = new List<(int, int)>();
            foreach (Index2i t in tree.SelfPairTasks(8)) {
                var list = new List<Index2i>();
                tree.SelfPairs(t, list);
                pairs.AddRange(list.Select(p => (Math.Min(p.a, p.b), Math.Max(p.a, p.b))));
            }
            var expectedPairs = new List<(int, int)>();
            for (int i = 0; i < boxes.Count; ++i)
                for (int j = i + 1; j < boxes.Count; ++j)
                    if (closed_overlap(boxes[i], boxes[j]))
                        expectedPairs.Add((i, j));
            Assert.Equal(expectedPairs, pairs.OrderBy(x => x).ToList());
        }

        [Theory]
        [InlineData("grid", 0)]
        [InlineData("grid", 9)]
        [InlineData("grid", 64)]
        [InlineData("grid", 1500)]
        [InlineData("slivers", 1500)]
        [InlineData("magnitudes", 1500)]
        [InlineData("grid", 6000)]
        [InlineData("slivers", 6000)]
        [InlineData("magnitudes", 6000)]
        public void QueriesAndPairs_AsAScan(string kind, int n)
        {
            for (int seed = 1; seed <= 3; ++seed)
                AssertExact(Boxes(n, seed, kind), seed);
        }

        // groups of 16 boxes, each a point cluster of 8 and 8 points at x offsets 2^-1 .. 2^-8 from it: along the Morton
        // curve every highest-bit split of a group peels one point off, unless each side must hold some (the min-side rule)
        static List<AxisAlignedBox3d> Peeling(int groups)
        {
            var boxes = new List<AxisAlignedBox3d>();
            int side = (int)Math.Ceiling(Math.Pow(groups, 1.0 / 3));
            for (int g = 0; g < groups; ++g) {
                var o = new Vector3d(g % side, (g / side) % side, g / (side * side));
                for (int k = 0; k < 8; ++k)
                    boxes.Add(new AxisAlignedBox3d(o, o));
                for (int j = 1; j <= 8; ++j) {
                    Vector3d p = o + new Vector3d(Math.Pow(2, -j), 0, 0);
                    boxes.Add(new AxisAlignedBox3d(p, p));
                }
            }
            return boxes;
        }

        [Theory]
        [InlineData(400)]
        [InlineData(12500)]
        public void SkewedInput_NodesAndDepthWithinTheBounds(int groups)
        {
            // the nodes fit the capacity (at most n / 2 - 1) and the depth stays below log(n / 4) / log(8 / 7) + 1, the
            // bound the query stack (256) is sized for; and the queries are a scan's
            List<AxisAlignedBox3d> boxes = Peeling(groups);
            int n = boxes.Count;
            var tree = new TriangleBoxTree(boxes);
            Assert.True(tree.NodeCount <= n / 2 - 1 && tree.NodeCount <= tree.NodeCapacity, $"{tree.NodeCount} nodes for {n} boxes");
            double bound = Math.Log(n / 4.0) / Math.Log(8.0 / 7) + 1;
            Assert.True(tree.Depth() <= bound, $"depth {tree.Depth()}, bound {bound:F1}");
            var rand = new Random(3);
            for (int q = 0; q < 50; ++q) {
                AxisAlignedBox3d query = boxes[rand.Next(n)];
                query.Expand(0.3);
                var got = new List<int>();
                tree.Query(query, got);
                var expected = Enumerable.Range(0, n).Where(i => closed_overlap(boxes[i], query)).ToList();
                Assert.Equal(expected, got.OrderBy(x => x).ToList());
            }
        }

        [Fact]
        public void NotFiniteCoordinates_NoEffectOnTheOthers()
        {
            // boxes with infinite coordinates: their centres are not finite (or NaN); the order still is a permutation and
            // every query of finite boxes finds what a scan finds
            List<AxisAlignedBox3d> boxes = Boxes(300, 5, "grid");
            boxes.Add(new AxisAlignedBox3d(new Vector3d(double.NegativeInfinity, 0, 0), new Vector3d(double.PositiveInfinity, 1, 1)));
            boxes.Add(new AxisAlignedBox3d(new Vector3d(0, 0, 0), new Vector3d(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity)));
            boxes.Add(new AxisAlignedBox3d(new Vector3d(-1e308, -1e308, -1e308), new Vector3d(1e308, 1e308, 1e308)));
            var tree = new TriangleBoxTree(boxes);
            for (int i = 0; i < 300; ++i) {
                var got = new List<int>();
                tree.Query(boxes[i], got);
                var expected = Enumerable.Range(0, boxes.Count).Where(k => closed_overlap(boxes[k], boxes[i])).ToList();
                Assert.Equal(expected, got.OrderBy(x => x).ToList());
            }
        }

        [Fact]
        public void SameInput_SameOrderOfResults()
        {
            // deterministic: two trees of one input answer a query in the same order
            List<AxisAlignedBox3d> boxes = Boxes(2000, 7, "grid");
            var t1 = new TriangleBoxTree(boxes);
            var t2 = new TriangleBoxTree(new List<AxisAlignedBox3d>(boxes));
            foreach (AxisAlignedBox3d q in boxes.Take(100)) {
                var a = new List<int>();
                var b = new List<int>();
                t1.Query(q, a);
                t2.Query(q, b);
                Assert.Equal(a, b);
            }
        }

        // ---- #2125: isotropic Morton quantization & equal-code spatial fallback ----

        static List<AxisAlignedBox3d> UniformAnisotropicBoxes(int n, double ex, double ey, double ez, double d, int seed)
        {
            var rand = new Random(seed);
            var boxes = new List<AxisAlignedBox3d>(n);
            double h = 0.5 * d;
            for (int i = 0; i < n; ++i) {
                double x = rand.NextDouble() * ex;
                double y = rand.NextDouble() * ey;
                double z = rand.NextDouble() * ez;
                double hx = Math.Min(h, 0.5 * ex + 1e-15);
                double hy = Math.Min(h, 0.5 * ey + 1e-15);
                double hz = Math.Min(h, Math.Max(0.5 * ez, 1e-15));
                boxes.Add(new AxisAlignedBox3d(x - hx, y - hy, z - hz, x + hx, y + hy, z + hz));
            }
            return boxes;
        }

        // 70% dense cluster in [0,10]^3 + 30% wide spread in [0,1e8]^3 -> distinct >= 0.25*n bypasses ranks() (#2125 Defect B).
        static List<AxisAlignedBox3d> PartialCollapseBoxes(int n, int seed)
        {
            var rand = new Random(seed);
            var boxes = new List<AxisAlignedBox3d>(n);
            int dense = (n * 7) / 10;
            for (int i = 0; i < n; ++i) {
                if (i < dense) {
                    double x = rand.NextDouble() * 10.0;
                    double y = rand.NextDouble() * 10.0;
                    double z = rand.NextDouble() * 10.0;
                    boxes.Add(new AxisAlignedBox3d(x - 0.15, y - 0.15, z - 0.15, x + 0.15, y + 0.15, z + 0.15));
                } else {
                    double x = rand.NextDouble() * 1e8;
                    double y = rand.NextDouble() * 1e8;
                    double z = rand.NextDouble() * 1e8;
                    boxes.Add(new AxisAlignedBox3d(x - 10, y - 10, z - 10, x + 10, y + 10, z + 10));
                }
            }
            return boxes;
        }

        [Theory]
        [InlineData("flat_plate", 65.0)]
        [InlineData("planar_noise", 60.0)]
        [InlineData("thin_rod", 260.0)]
        [InlineData("partial_collapse", 250.0)]
        public void AnisotropicAndPartialCollapse_VisitedNodesStayLocal(string kind, double maxAvgVisits)
        {
            const int n = 20000;
            List<AxisAlignedBox3d> boxes;
            if (kind == "flat_plate") boxes = UniformAnisotropicBoxes(n, 122, 122, 0.5, 1.5, 2);
            else if (kind == "planar_noise") boxes = UniformAnisotropicBoxes(n, 100, 100, 1e-12, 1.0, 3);
            else if (kind == "thin_rod") boxes = UniformAnisotropicBoxes(n, 170, 1, 1, 1.5, 4);
            else boxes = PartialCollapseBoxes(n, 5);

            var tree = new TriangleBoxTree(boxes);
            Assert.True(tree.NodeCount <= n / 2 - 1 && tree.NodeCount <= tree.NodeCapacity);

            int qCount = 400;
            int span = kind == "partial_collapse" ? (n * 7) / 10 : n;
            int step = span / qCount;
            long totalVisits = 0;
            var got = new List<int>(64);
            for (int q = 0; q < qCount; ++q) {
                AxisAlignedBox3d query = boxes[q * step];
                totalVisits += tree.VisitedNodes(query);
                if (q < 20) {
                    got.Clear();
                    tree.Query(query, got);
                    var expected = Enumerable.Range(0, n).Where(i => closed_overlap(boxes[i], query)).ToList();
                    Assert.Equal(expected, got.OrderBy(x => x).ToList());
                }
            }
            double avgVisits = totalVisits / (double)qCount;
            Assert.True(avgVisits <= maxAvgVisits, $"{kind}: avg visited nodes {avgVisits:F1} exceeded {maxAvgVisits:F1}");
        }

        [Fact]
        public void EqualCodeSpatialFallback_SplitsLongestAxisAtExactMedian_AndHandlesNaNAndZeroSpan()
        {
            // 1. Structural check on a collapsed Morton cell spanning [0,100] x [0,1] x [0,1]:
            // 4096 dense boxes collapse to Morton code 0 while 2000 spread boxes keep distinct >= n/4 (bypassing ranks()).
            // The collapsed subrange must split along its longest centre axis (X) at exact median count/2 with maxLeft <= minRight.
            const int nDense = 4096, nSpread = 2000;
            var rand = new Random(17);
            var boxes = new List<AxisAlignedBox3d>(nDense + nSpread);
            for (int i = 0; i < nDense; ++i) {
                double x = rand.NextDouble() * 100.0;
                double y = rand.NextDouble() * 1.0;
                double z = rand.NextDouble() * 1.0;
                boxes.Add(new AxisAlignedBox3d(x - 0.1, y - 0.05, z - 0.05, x + 0.1, y + 0.05, z + 0.05));
            }
            for (int i = 0; i < nSpread; ++i) {
                double x = 0.6e9 + rand.NextDouble() * 0.4e9;
                double y = 0.6e9 + rand.NextDouble() * 0.4e9;
                double z = 0.6e9 + rand.NextDouble() * 0.4e9;
                boxes.Add(new AxisAlignedBox3d(x - 10, y - 10, z - 10, x + 10, y + 10, z + 10));
            }
            var tree = new TriangleBoxTree(boxes);
            int[] ord = tree.OrderCopy();
            int collapsedNode = -1;
            for (int ni = 0; ni < tree.NodeCount; ++ni) {
                tree.GetNode(ni, out int st, out int sz, out int l, out int r);
                if (sz == nDense && l >= 0 && r >= 0) {
                    bool allDense = true;
                    for (int k = st; k < st + sz; ++k) {
                        if (ord[k] >= nDense) { allDense = false; break; }
                    }
                    if (allDense) { collapsedNode = ni; break; }
                }
            }
            Assert.True(collapsedNode >= 0, "expected an internal node covering the 4096 collapsed boxes");
            tree.GetNode(collapsedNode, out _, out _, out int leftNode, out int rightNode);
            tree.GetNode(leftNode, out int lStart, out int lSize, out _, out _);
            tree.GetNode(rightNode, out int rStart, out int rSize, out _, out _);
            Assert.Equal(nDense / 2, lSize);
            Assert.Equal(nDense - nDense / 2, rSize);
            double maxLeftX = double.NegativeInfinity, minRightX = double.PositiveInfinity;
            for (int k = lStart; k < lStart + lSize; ++k) {
                AxisAlignedBox3d b = boxes[ord[k]];
                double cx = 0.5 * (b.Min.x + b.Max.x);
                if (cx > maxLeftX) maxLeftX = cx;
            }
            for (int k = rStart; k < rStart + rSize; ++k) {
                AxisAlignedBox3d b = boxes[ord[k]];
                double cx = 0.5 * (b.Min.x + b.Max.x);
                if (cx < minRightX) minRightX = cx;
            }
            Assert.True(maxLeftX <= minRightX, $"expected exact median partition on longest axis X: maxLeftX={maxLeftX}, minRightX={minRightX}");

            // 2. Collapsed cell containing NaN / infinite centres (exercises NaN -> -inf key mapping in split_equal_codes).
            var nanBoxes = new List<AxisAlignedBox3d>(7000 + 3000 + 6);
            for (int i = 0; i < 7000; ++i) {
                double x = rand.NextDouble() * 10.0;
                double y = rand.NextDouble() * 10.0;
                double z = rand.NextDouble() * 10.0;
                nanBoxes.Add(new AxisAlignedBox3d(x - 0.1, y - 0.1, z - 0.1, x + 0.1, y + 0.1, z + 0.1));
            }
            for (int i = 0; i < 3000; ++i) {
                double x = 1e6 + rand.NextDouble() * 1e9;
                double y = 1e6 + rand.NextDouble() * 1e9;
                double z = 1e6 + rand.NextDouble() * 1e9;
                nanBoxes.Add(new AxisAlignedBox3d(x - 10, y - 10, z - 10, x + 10, y + 10, z + 10));
            }
            nanBoxes.Add(new AxisAlignedBox3d(new Vector3d(double.NaN, 0, 0), new Vector3d(1, 1, 1)));
            nanBoxes.Add(new AxisAlignedBox3d(new Vector3d(0, double.NaN, 0), new Vector3d(1, 1, 1)));
            nanBoxes.Add(new AxisAlignedBox3d(new Vector3d(0, 0, double.NaN), new Vector3d(1, 1, 1)));
            nanBoxes.Add(new AxisAlignedBox3d(new Vector3d(double.NegativeInfinity, 0, 0), new Vector3d(double.PositiveInfinity, 1, 1)));
            nanBoxes.Add(new AxisAlignedBox3d(new Vector3d(0, double.NegativeInfinity, 0), new Vector3d(1, double.PositiveInfinity, 1)));
            nanBoxes.Add(new AxisAlignedBox3d(new Vector3d(0, 0, double.NegativeInfinity), new Vector3d(1, 1, double.PositiveInfinity)));
            var nanTree = new TriangleBoxTree(nanBoxes);
            Assert.True(nanTree.NodeCount <= nanBoxes.Count / 2 - 1 && nanTree.NodeCount <= nanTree.NodeCapacity);
            for (int q = 0; q < 20; ++q) {
                AxisAlignedBox3d query = nanBoxes[q * 300];
                var got = new List<int>();
                nanTree.Query(query, got);
                var expected = Enumerable.Range(0, nanBoxes.Count).Where(i => closed_overlap(nanBoxes[i], query)).ToList();
                Assert.Equal(expected, got.OrderBy(x => x).ToList());
            }

            // 3. Collapsed cell with all identical centres (span == 0 -> exercises !(span > 0) guard in split_equal_codes).
            var zeroSpan = new List<AxisAlignedBox3d>(7000 + 3000);
            for (int i = 0; i < 7000; ++i)
                zeroSpan.Add(new AxisAlignedBox3d(-1, -1, -1, 1, 1, 1));
            for (int i = 0; i < 3000; ++i) {
                double x = 1e6 + rand.NextDouble() * 1e9;
                double y = 1e6 + rand.NextDouble() * 1e9;
                double z = 1e6 + rand.NextDouble() * 1e9;
                zeroSpan.Add(new AxisAlignedBox3d(x - 10, y - 10, z - 10, x + 10, y + 10, z + 10));
            }
            var zeroTree = new TriangleBoxTree(zeroSpan);
            Assert.True(zeroTree.NodeCount <= zeroSpan.Count / 2 - 1 && zeroTree.NodeCount <= zeroTree.NodeCapacity);
            Assert.True(zeroTree.Depth() <= 32, $"unexpected depth {zeroTree.Depth()} on identical-centre cluster");
            var gotZero = new List<int>();
            zeroTree.Query(new AxisAlignedBox3d(-0.5, -0.5, -0.5, 0.5, 0.5, 0.5), gotZero);
            Assert.Equal(Enumerable.Range(0, 7000).ToList(), gotZero.OrderBy(x => x).ToList());
        }

        [Fact]
        public void AnisotropicAndPartialCollapse_ParallelMatchesSerialAndSimilarityInvariance()
        {
            List<AxisAlignedBox3d> flat = UniformAnisotropicBoxes(10000, 122, 122, 0.5, 1.5, 7);
            List<AxisAlignedBox3d> collapsed = PartialCollapseBoxes(10000, 8);

            // Serial == Parallel node-for-node on both regimes (including equal-code fallback at depth < TopDepth).
            int saved = TriangleBoxTree.ParallelBuildFrom;
            try {
                foreach (var boxes in new[] { flat, collapsed }) {
                    TriangleBoxTree.ParallelBuildFrom = int.MaxValue;
                    var serial = new TriangleBoxTree(boxes);
                    TriangleBoxTree.ParallelBuildFrom = 8192;
                    var parallel = new TriangleBoxTree(boxes);
                    Assert.True(serial.SameAs(parallel));
                }
            } finally {
                TriangleBoxTree.ParallelBuildFrom = saved;
            }

            // Similarity.All(): exact query hits in every frame, and bit-identical tree topology/order under exact 2^k scaling.
            var baseTree = new TriangleBoxTree(collapsed);
            foreach (Similarity s in Similarity.All()) {
                var xf = new List<AxisAlignedBox3d>(collapsed.Count);
                for (int i = 0; i < collapsed.Count; ++i) {
                    AxisAlignedBox3d b = collapsed[i];
                    var tb = AxisAlignedBox3d.Empty;
                    for (int c = 0; c < 8; ++c) {
                        var corner = new Vector3d((c & 1) == 0 ? b.Min.x : b.Max.x, (c & 2) == 0 ? b.Min.y : b.Max.y, (c & 4) == 0 ? b.Min.z : b.Max.z);
                        tb.Contain(s.Apply(corner));
                    }
                    xf.Add(tb);
                }
                var tree = new TriangleBoxTree(xf);
                if (s.IsExact) {
                    Assert.True(baseTree.SameTopologyAndOrder(tree), $"{s.Name}: exact 2^k scale changed topology or leaf order");
                    Assert.Equal(baseTree.Depth(), tree.Depth());
                }
                for (int q = 0; q < 20; ++q) {
                    int idx = q * 100;
                    var got = new List<int>();
                    tree.Query(xf[idx], got);
                    var expected = Enumerable.Range(0, xf.Count).Where(i => closed_overlap(xf[i], xf[idx])).ToList();
                    Assert.Equal(expected, got.OrderBy(x => x).ToList());
                    if (s.IsExact) {
                        var baseGot = new List<int>();
                        baseTree.Query(collapsed[idx], baseGot);
                        Assert.Equal(baseGot, got);
                        Assert.Equal(baseTree.VisitedNodes(collapsed[idx]), tree.VisitedNodes(xf[idx]));
                    }
                }
            }
        }
    }
}
