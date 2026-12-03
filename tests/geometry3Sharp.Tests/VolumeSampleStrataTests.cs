using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using static geometry3Sharp.Tests.VolumeIoUSparseSceneTests;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1985: the strata themselves (SampleStrata) and the members added with them; the scenes are those of VolumeIoUSparseSceneTests.
    /// </summary>
    public class VolumeSampleStrataTests
    {

        [Fact]
        public void Deterministic_ParallelEqualsSerial_AndRepeated()
        {
            DMesh3 scene = PlateScene(32), blob = Blobs(32, 0.5);
            var reference = new MeshRepairMetrics.SolidReference(scene);
            var region = MeshRepairMetrics.sample_region(scene, blob);
            Assert.NotNull(region.Strata);
            Func<Vector3d, bool> inBlob = MeshRepairMetrics.SolidInside(blob);
            // (20000 samples: the region's find no plate, the strata's do)
            double par = MeshRepairMetrics.volume_iou(reference.Inside, region, inBlob, out double m1, out double x1, 20000, 1, false);
            double ser = MeshRepairMetrics.volume_iou(reference.Inside, region, inBlob, out double m2, out double x2, 20000, 1, true);
            Assert.True(par < 0.2, "iou " + par);
            Assert.Equal(BitConverter.DoubleToInt64Bits(par), BitConverter.DoubleToInt64Bits(ser));
            Assert.Equal(BitConverter.DoubleToInt64Bits(x1), BitConverter.DoubleToInt64Bits(x2));
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, blob, 0.99, out double a, 20000));
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(scene, blob, 0.99, out double b, 20000));
            Assert.Equal(BitConverter.DoubleToInt64Bits(a), BitConverter.DoubleToInt64Bits(b));
        }

        // #2005: 100 unit boxes 50 apart and a far open sheet: a box of 6000 x 120 x 120. The cells stay as small as the boxes (a sparse core, not a grid made
        // coarse until 2^21 cells fit: cell 8, 512 times a box's volume, the core hit 0.2 % of its samples), so the core holds the boxes and its samples hit
        // them about as often as the boxes fill their cells; the rest is drawn by rejection and never lies in the core
        [Fact]
        public void FarSheet_KeepsTheCellsAsSmallAsTheBoxes_SparseCore()
        {
            var boxes = new DMesh3();
            for (int i = 0; i < 100; ++i) MeshEditor.Append(boxes, Cube(new Vector3d(50.0 * i, 0, 0), 0.5));
            DMesh3 scene = new DMesh3(boxes);
            MeshEditor.Append(scene, VolumeCheckClosedReferenceTests.Sheet(6000, false));
            var region = MeshRepairMetrics.sample_region(scene, null);
            SampleStrata st = region.Strata;
            Assert.NotNull(st);
            var box = MeshRepairMetrics.TriangleBounds(scene);
            box.Expand(0.01 * box.DiagonalLength);
            Assert.Equal(box.Volume, st.CoreVolume + st.RestVolume, 3);
            // (cell 1 or 2: the core is a few hundred cubic units, not the 100 x 512 of the coarse grid)
            Assert.True(st.CoreVolume < 100 * 100, "core " + st.CoreVolume);
            var rnd = new Random(3);
            foreach (int v in scene.VertexIndices())
                Assert.True(st.InCore(scene.GetVertex(v)), "vertex " + scene.GetVertex(v) + " core " + st.CoreVolume + " rest " + st.RestVolume + " box " + box);
            for (int k = 0; k < 3000; ++k)
                Assert.False(st.InCore(st.NextRest(rnd)));
            for (int k = 0; k < 3000; ++k)
                Assert.True(st.InCore(st.NextCore(rnd)));
            // the core's samples hit the boxes (a share of them: the boxes fill their cells, at least a 1/8 of a cell of 2^3 volume)
            Func<Vector3d, bool> inside = new MeshRepairMetrics.SolidReference(boxes).Inside;
            int hits = 0;
            for (int k = 0; k < 4000; ++k)
                if (inside(st.NextCore(rnd))) hits++;
            Assert.True(hits > 4000 / 20, "hits " + hits);
            // deterministic: the same draws from the same seed
            var a = new Random(9); var b = new Random(9);
            for (int k = 0; k < 200; ++k) {
                Assert.Equal(st.NextRest(a), st.NextRest(b));
                Assert.Equal(st.NextCore(a), st.NextCore(b));
            }
        }

        // ---- the pilot rule: the strata take over only where they hit the reference's solid more often per sample than the region's first samples did ----

        // a region of one big box with the strata of one small part (a unit cube at (10, 0, 0) in a box of 40): the core is the cells at the cube, a few ten-thousandths of the box
        static (AxisAlignedBox3d box, SampleStrata strata) OnePartInABig()
        {
            var box = new AxisAlignedBox3d(new Vector3d(-20, -20, -20), new Vector3d(20, 20, 20));
            SampleStrata st = SampleStrata.Build(box, Cube(new Vector3d(10, 0, 0), 0.5), null);
            Assert.NotNull(st);
            Assert.True(st.CoreVolume < 0.001 * box.Volume);
            return (box, st);
        }

        // the reference's solid is everything outside the core: the region hits it at once (rate 1), the strata's pilot only with its rest samples (1/8): the region
        // keeps the estimate, bit for bit the one of the region without strata (master's)
        [Fact]
        public void PilotRule_RegionHitsMore_KeepsTheRegionsEstimate_BitForBit()
        {
            var (box, st) = OnePartInABig();
            Func<Vector3d, bool> reference = p => !st.InCore(p), result = p => p.x < 5;
            double plain = MeshRepairMetrics.volume_iou(reference, new MeshRepairMetrics.SampleRegion(box), result, out double m0, out double e0, 20000, 1, false);
            double got = MeshRepairMetrics.volume_iou(reference, new MeshRepairMetrics.SampleRegion(box) { StrataSource = () => st }, result, out double m1, out double e1, 20000, 1, false);
            Assert.Equal(BitConverter.DoubleToInt64Bits(plain), BitConverter.DoubleToInt64Bits(got));
            Assert.Equal(BitConverter.DoubleToInt64Bits(m0), BitConverter.DoubleToInt64Bits(m1));
            Assert.Equal(BitConverter.DoubleToInt64Bits(e0), BitConverter.DoubleToInt64Bits(e1));
            // (the same for the at-least rounds; minIoU at the true IoU, 25 / 40, so that no round decides early and all the region's samples are used)
            bool a0 = MeshRepairMetrics.volume_iou_at_least(reference, new MeshRepairMetrics.SampleRegion(box), null, result, 0.625, out double i0, 20000, 1, 4, null, false);
            bool a1 = MeshRepairMetrics.volume_iou_at_least(reference, new MeshRepairMetrics.SampleRegion(box) { StrataSource = () => st }, null, result, 0.625, out double i1, 20000, 1, 4, null, false);
            Assert.Equal(a0, a1);
            Assert.Equal(BitConverter.DoubleToInt64Bits(i0), BitConverter.DoubleToInt64Bits(i1));
        }

        // the reference's solid is the core plus a thin slab (1.25 % of the box): the region hits it at a rate of 0.0125, the strata's pilot at 7/8: the strata take over
        [Fact]
        public void PilotRule_StrataHitMore_TakeOver()
        {
            var (box, st) = OnePartInABig();
            Func<Vector3d, bool> reference = p => st.InCore(p) || p.x < -19.5, result = p => st.InCore(p);
            double plain = MeshRepairMetrics.volume_iou(reference, new MeshRepairMetrics.SampleRegion(box), result, out _, out _, 20000, 1, false);
            double got = MeshRepairMetrics.volume_iou(reference, new MeshRepairMetrics.SampleRegion(box) { StrataSource = () => st }, result, out double m1, out double e1, 20000, 1, false);
            double viaStrata = st.VolumeIoU(reference, result, out double m2, out double e2, 20000, 1, false);
            Assert.Equal(BitConverter.DoubleToInt64Bits(viaStrata), BitConverter.DoubleToInt64Bits(got));
            Assert.Equal(BitConverter.DoubleToInt64Bits(m2), BitConverter.DoubleToInt64Bits(m1));
            Assert.NotEqual(BitConverter.DoubleToInt64Bits(plain), BitConverter.DoubleToInt64Bits(got));
            // (at least: the region's samples all used, then the strata decide)
            var region = new MeshRepairMetrics.SampleRegion(box) { StrataSource = () => st };
            bool a1 = MeshRepairMetrics.volume_iou_at_least(reference, region, null, result, 0.0147, out double i1, 20000, 1, 4, null, false);
            bool aStrata = st.VolumeIoUAtLeast(reference, result, 0.0147, out double i2, 20000, 1, 4, null);
            bool aRegion = MeshRepairMetrics.volume_iou_at_least(reference, new MeshRepairMetrics.SampleRegion(box), null, result, 0.0147, out double i3, 20000, 1, 4, null, false);
            Assert.Equal(aStrata, a1);
            Assert.Equal(BitConverter.DoubleToInt64Bits(i2), BitConverter.DoubleToInt64Bits(i1));
            Assert.NotEqual(BitConverter.DoubleToInt64Bits(i3), BitConverter.DoubleToInt64Bits(i1));
        }

        // equal rates (the reference's solid is the whole box, both hit it at 1): the region keeps it (the strata take over only where strictly better)
        [Fact]
        public void PilotRule_EqualRates_KeepTheRegion()
        {
            var (box, st) = OnePartInABig();
            Func<Vector3d, bool> reference = p => true, result = p => p.x < 5;
            double plain = MeshRepairMetrics.volume_iou(reference, new MeshRepairMetrics.SampleRegion(box), result, out _, out _, 20000, 1, false);
            double got = MeshRepairMetrics.volume_iou(reference, new MeshRepairMetrics.SampleRegion(box) { StrataSource = () => st }, result, out _, out _, 20000, 1, false);
            Assert.Equal(BitConverter.DoubleToInt64Bits(plain), BitConverter.DoubleToInt64Bits(got));
        }

        [Fact]
        public void Strata_CoverTheBox_TheCoreHoldsTheComponents_TheRestIsSampled()
        {
            DMesh3 scene = PlateScene(32);
            var region = MeshRepairMetrics.sample_region(scene, null);
            SampleStrata st = region.Strata;
            Assert.NotNull(st);
            var box = MeshRepairMetrics.TriangleBounds(scene);
            box.Expand(0.01 * box.DiagonalLength);
            Assert.Equal(box.Volume, st.CoreVolume + st.RestVolume, 6);
            Assert.True(st.CoreVolume < 0.01 * box.Volume, "core " + st.CoreVolume);
            // every vertex of the scene lies in the core; no rest point does
            var rnd = new Random(3);
            foreach (int v in scene.VertexIndices())
                Assert.True(st.InCore(scene.GetVertex(v)));
            for (int k = 0; k < 2000; ++k)
                Assert.False(st.InCore(st.NextRest(rnd)));
            for (int k = 0; k < 2000; ++k)
                Assert.True(st.InCore(st.NextCore(rnd)));
            // a reference solid only in the rest (a ball of radius 10 between two parts, in no core cell): seen, because the rest is sampled
            // too (in the pilot and in the full pass)
            Vector3d c = new Vector3d(620, 2, 2);
            Assert.False(st.InCore(c));
            Func<Vector3d, bool> ball = p => p.Distance(c) < 10;
            double iou = st.VolumeIoU(ball, ball, out double missing, out double extra, 100000, 1, false);
            Assert.Equal(1.0, iou);
        }

        [Fact]
        public void Strata_KnownVolumesInBothStrata_AreWeightedByTheirStratum()
        {
            // 70 unit cubes (half-size 0.5) on a 10 x 7 grid of pitch 3 (z from -0.5 to 0.5, the box grown to z = -2 .. 8): the reference is cube 0
            // plus a ball of radius 2 in the empty space above the grid (in the rest), the result cube 0 alone. IoU = 1 / (1 + 32/3 pi) = 0.0290;
            // the core holds cube 0, the rest the ball, so the estimate needs both strata, each weighted by its own volume
            DMesh3 cubes = CubeGrid(10, 0.5, 3, i => i < 70);
            var box = MeshRepairMetrics.TriangleBounds(cubes);
            box.Contain(new Vector3d(box.Min.x, box.Min.y, 8));
            box.Contain(new Vector3d(box.Min.x, box.Min.y, -2));
            SampleStrata st = SampleStrata.Build(box, cubes, null);
            Vector3d c = new Vector3d(13.5, 9, 5);
            Assert.False(st.InCore(c + new Vector3d(0, 0, -2)) || st.InCore(c));
            Func<Vector3d, bool> cube0 = p => Math.Abs(p.x) <= 0.5 && Math.Abs(p.y) <= 0.5 && Math.Abs(p.z) <= 0.5;
            Func<Vector3d, bool> reference = p => cube0(p) || p.Distance(c) < 2;
            double exact = 1 / (1 + 32.0 / 3 * Math.PI);
            double iou = st.VolumeIoU(reference, cube0, out double missing, out double extra, 200000, 1, false);
            Assert.InRange(iou, exact - 0.006, exact + 0.006);
            Assert.InRange(missing, 1 - exact - 0.006, 1 - exact + 0.006);
            Assert.Equal(0.0, extra);
            // VolumeIoUAtLeast on the strata: refuses at 0.5, and its estimate agrees
            Assert.False(st.VolumeIoUAtLeast(reference, cube0, 0.5, out double early, 200000, 1, 4, null));
            Assert.InRange(early, 0.0, 0.1);
            // at a threshold far from the value the interval decides after the first rounds; at the exact value it never lies on one side, so
            // every sample is used
            var clear = new MeshRepairMetrics.VolumeCheckStats();
            st.VolumeIoUAtLeast(reference, cube0, 0.5, out _, 200000, 1, 4, clear);
            Assert.True(clear.Samples < 200000, "samples " + clear.Samples);
            var close = new MeshRepairMetrics.VolumeCheckStats();
            st.VolumeIoUAtLeast(reference, cube0, exact, out _, 200000, 1, 4, close);
            Assert.Equal(200000, close.Samples);
            Assert.True(close.IoULow <= exact && exact <= close.IoUHigh, $"[{close.IoULow}, {close.IoUHigh}] against {exact}");
        }

        [Fact]
        public void NoSolid_ManyOpenSheets_StaysNaN_ThePilotEndsIt()
        {
            // 100 flat open squares 3 apart (no solid in any frame): NaN as before; the strata stop after the pilot (core and rest samples; no full pass)
            var sheets = new DMesh3();
            for (int i = 0; i < 100; ++i) {
                var sq = new DMesh3();
                double x = 3 * (i % 10), y = 3 * (i / 10);
                int a = sq.AppendVertex(new Vector3d(x, y, 0)), b = sq.AppendVertex(new Vector3d(x + 1, y, 0)),
                    c = sq.AppendVertex(new Vector3d(x + 1, y + 1, 0)), d = sq.AppendVertex(new Vector3d(x, y + 1, 0));
                sq.AppendTriangle(a, b, c); sq.AppendTriangle(a, c, d);
                MeshEditor.Append(sheets, sq);
            }
            var stats = new MeshRepairMetrics.VolumeCheckStats();
            var reference = new MeshRepairMetrics.SolidReference(sheets);
            var result = MeshRepairMetrics.SolidReference.Unoriented(CubeGrid(10, 0.5, 3));
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(reference, result, 0.99, out double iou, stats: stats, useCells: false));
            Assert.True(double.IsNaN(iou));
            Assert.Equal(100000, stats.Samples);        // the region's samples only: no full stratified pass after the empty pilot
            Assert.True(double.IsNaN(MeshRepairMetrics.VolumeIoU(sheets, CubeGrid(10, 0.5, 3), out _, out _)));
        }

        [Fact]
        public void BonferroniZ_OfTwo_IsTheOldValue()
        {
            Assert.Equal(MeshRepairMetrics.BonferroniZ(4), MeshRepairMetrics.BonferroniZ(4, 2));
            Assert.True(MeshRepairMetrics.BonferroniZ(4, 4) > MeshRepairMetrics.BonferroniZ(4, 2));
        }
        [Fact]
        public void HasSolid_SharesTheStrataOfTheEstimate()
        {
            // 100 open squares (no solid): VolumeIoU's region is the whole-box fallback, its strata are built, the pilot finds nothing (NaN), and
            // has_solid looks again: it takes the estimate's strata instead of building those of the input alone (a second grid of up to 2^21 cells)
            var sheets = new DMesh3();
            for (int i = 0; i < 100; ++i) {
                var sq = new DMesh3();
                double x = 3 * (i % 10), y = 3 * (i / 10);
                int a = sq.AppendVertex(new Vector3d(x, y, 0)), b = sq.AppendVertex(new Vector3d(x + 1, y, 0)),
                    c = sq.AppendVertex(new Vector3d(x + 1, y + 1, 0)), d = sq.AppendVertex(new Vector3d(x, y + 1, 0));
                sq.AppendTriangle(a, b, c); sq.AppendTriangle(a, c, d);
                MeshEditor.Append(sheets, sq);
            }
            SampleStrata.BuildsOnThisThread = 0;
            Assert.True(double.IsNaN(MeshRepairMetrics.VolumeIoU(sheets, CubeGrid(10, 0.5, 3), out _, out _)));
            Assert.Equal(1, SampleStrata.BuildsOnThisThread);
            SampleStrata.BuildsOnThisThread = 0;
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(sheets, CubeGrid(10, 0.5, 3), 0.99, out double iou));
            Assert.True(double.IsNaN(iou));
            Assert.Equal(1, SampleStrata.BuildsOnThisThread);
        }

        // the strata of Strata_KnownVolumesInBothStrata: cube 0 (core) and a ball of radius 2 in the rest, against cube 0
        static SampleStrata KnownStrata(out Func<Vector3d, bool> reference, out Func<Vector3d, bool> cube0, out double exact)
        {
            DMesh3 cubes = CubeGrid(10, 0.5, 3, i => i < 70);
            var box = MeshRepairMetrics.TriangleBounds(cubes);
            box.Contain(new Vector3d(box.Min.x, box.Min.y, 8));
            box.Contain(new Vector3d(box.Min.x, box.Min.y, -2));
            Vector3d c = new Vector3d(13.5, 9, 5);
            Func<Vector3d, bool> inCube = p => Math.Abs(p.x) <= 0.5 && Math.Abs(p.y) <= 0.5 && Math.Abs(p.z) <= 0.5;
            cube0 = inCube;
            reference = p => inCube(p) || p.Distance(c) < 2;
            exact = 1 / (1 + 32.0 / 3 * Math.PI);
            return SampleStrata.Build(box, cubes, null);
        }

        [Fact]
        public void EarlyAnswer_AtTheTrueValue_IsRare_TheCoverageHolds()
        {
            // at a threshold equal to the true IoU any early answer is a miss of the interval. At z = 1 (one interval misses on one side with
            // probability 0.16) the four intervals at BonferroniZ(1, 4) and the 16 corners miss far less often: 1 of 400 seeds. Without the
            // Bonferroni correction (each interval at z) 64 of 400 (16 %)
            SampleStrata st = KnownStrata(out var reference, out var cube0, out double exact);
            int early = 0, n = 400;
            for (int seed = 1; seed <= n; ++seed) {
                var stats = new MeshRepairMetrics.VolumeCheckStats();
                st.VolumeIoUAtLeast(reference, cube0, exact, out _, 20000, seed, 1.0, stats);
                if (stats.Samples < 20000)
                    early++;
            }
            Assert.True(early <= 4, $"early answers {early} of {n}");
        }

        [Theory]
        // (n1, union1, onlyOne1, n2, union2, onlyOne2): q1 below q2, q1 above q2, few core samples, an empty stratum
        [InlineData(700, 300, 10, 100, 20, 19)]
        [InlineData(700, 300, 290, 100, 20, 1)]
        [InlineData(30, 12, 1, 200, 3, 3)]
        [InlineData(500, 200, 50, 0, 0, 0)]
        public void TheCornerBounds_AreTheExtremesOverTheWholeBox(int n1, int u1, int o1, int n2, int u2, int o2)
        {
            // p = (V1 a1 q1 + V2 a2 q2) / (V1 a1 + V2 a2) is monotone in each variable alone, so over the box of the four intervals its minimum and
            // maximum lie at corners: the 16 corners give exactly the extremes of a dense grid over the box (a dropped corner gives a narrower
            // interval)
            SampleStrata st = KnownStrata(out _, out _, out _);
            var c1 = new SampleStrata.Counts { N = n1, Both = u1 - o1, OnlyIn = o1, OnlyOut = 0 };
            var c2 = new SampleStrata.Counts { N = n2, Both = u2 - o2, OnlyIn = 0, OnlyOut = o2 };
            double zEach = MeshRepairMetrics.BonferroniZ(2, 4);
            st.interval(c1, c2, zEach, out double lo, out double hi);
            SampleStrata.stratum_intervals(c1, zEach, out double a1Lo, out double a1Hi, out double q1Lo, out double q1Hi);
            SampleStrata.stratum_intervals(c2, zEach, out double a2Lo, out double a2Hi, out double q2Lo, out double q2Hi);
            double gLo = double.MaxValue, gHi = double.MinValue;
            const int K = 12;
            for (int i = 0; i <= K; ++i)
                for (int j = 0; j <= K; ++j)
                    for (int k = 0; k <= K; ++k)
                        for (int l = 0; l <= K; ++l) {
                            double a1 = a1Lo + (a1Hi - a1Lo) * i / K, a2 = a2Lo + (a2Hi - a2Lo) * j / K;
                            double q1 = q1Lo + (q1Hi - q1Lo) * k / K, q2 = q2Lo + (q2Hi - q2Lo) * l / K;
                            double w1 = st.CoreVolume * a1, w2 = st.RestVolume * a2;
                            double p = w1 + w2 > 0 ? (w1 * q1 + w2 * q2) / (w1 + w2) : double.NaN;
                            if (double.IsNaN(p)) { gLo = Math.Min(gLo, 0); gHi = Math.Max(gHi, 1); continue; }
                            gLo = Math.Min(gLo, p); gHi = Math.Max(gHi, p);
                        }
            Assert.Equal(gLo, lo, 12);
            Assert.Equal(gHi, hi, 12);
            Assert.True(lo < hi);
        }
    }
}
