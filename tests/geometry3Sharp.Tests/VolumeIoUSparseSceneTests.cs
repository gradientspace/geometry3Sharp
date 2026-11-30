using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1985: the volume IoU of meshes with more than MeshRepairMetrics.MaxSampledComponents components. The whole box of a far-apart scene is
    /// mostly empty, so no uniform sample hit the input and a wrap blob of ten times the plates' volume read IoU 1; where the region's
    /// samples find no point of the input's solid they are now drawn again in strata (SampleStrata: the cells around the components, and the
    /// rest). Where the region finds the input, the estimate is unchanged, bit for bit.
    /// </summary>
    public class VolumeIoUSparseSceneTests
    {
        // the scenes of #1930: each part 4 rotated thin boxes (one of them open), the parts 40 apart along x
        internal static DMesh3 PlatePart(int seed, Vector3d at)
        {
            var rnd = new Random(seed);
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 4; ++i) {
                var c = new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble());
                var e = new Vector3d(0.3 + 0.2 * rnd.NextDouble(), 0.02 + 0.03 * rnd.NextDouble(), 0.3);
                var b = new TrivialBox3Generator() { Box = new Box3d(c, e) }.Generate().MakeDMesh();
                var axis = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5).Normalized;
                MeshTransforms.Rotate(b, c, PortableMath.AxisAngleD(axis, 360 * rnd.NextDouble()));
                if (i == 0)
                    b.RemoveTriangle(3, true, false);
                MeshTransforms.Translate(b, at);
                MeshEditor.Append(m, b);
            }
            return m;
        }

        internal static DMesh3 PlateScene(int parts)
        {
            DMesh3 m = new DMesh3();
            for (int p = 0; p < parts; ++p)
                MeshEditor.Append(m, PlatePart(100 + p, new Vector3d(40 * p, 0, 0)));
            return m;
        }

        static DMesh3 Cube(Vector3d c, double h) { return new TrivialBox3Generator() { Box = new Box3d(c, new Vector3d(h, h, h)) }.Generate().MakeDMesh(); }

        // n x n x 1 unit cubes of half-size h on a grid of pitch `pitch` (closed, n^2 components); keep: which cubes
        static DMesh3 CubeGrid(int n, double h, double pitch, Func<int, bool> keep = null)
        {
            var m = new DMesh3();
            for (int i = 0; i < n * n; ++i)
                if (keep == null || keep(i))
                    MeshEditor.Append(m, Cube(new Vector3d(pitch * (i % n), pitch * (i / n), 0), h));
            return m;
        }

        // a blob over each part of the scene: a box around each part's bounds, grown by g (the wrap's blob of #1930, procedurally)
        static DMesh3 Blobs(int parts, double g)
        {
            var m = new DMesh3();
            for (int p = 0; p < parts; ++p) {
                var b = MeshRepairMetrics.TriangleBounds(PlatePart(100 + p, new Vector3d(40 * p, 0, 0)));
                b.Expand(g);
                MeshEditor.Append(m, new TrivialBox3Generator() { Box = new Box3d(b) }.Generate().MakeDMesh());
            }
            return m;
        }

        [Fact]
        public void FarApartPlates_ABlobOfTenTimesTheVolume_IsNotOneAnyMore()
        {
            // 32 parts (128 components, above MaxSampledComponents), against a blob of a box grown by 0.5 around each part (volume about 10 times the plates')
            DMesh3 scene = PlateScene(32), blob = Blobs(32, 0.5);
            Assert.True(MeshConnectedComponents.Separate(scene).Length > MeshRepairMetrics.MaxSampledComponents);
            double iou = MeshRepairMetrics.VolumeIoU(scene, blob, out double missing, out double extra);
            Assert.True(iou < 0.2, "iou " + iou);
            Assert.True(extra > 5, "extra " + extra);
            var stats = new MeshRepairMetrics.VolumeCheckStats();
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(new MeshRepairMetrics.SolidReference(scene), MeshRepairMetrics.SolidReference.Unoriented(blob), 0.99,
                out double iouAtLeast, stats: stats, useCells: false));
            Assert.True(stats.Samples > 100000, "samples " + stats.Samples);        // the region's 100000, then the strata's
            // (the strata's estimate, not the 0 that has_solid gives for a solid the samples missed)
            Assert.True(iouAtLeast > 0 && iouAtLeast < 0.2, "iou (at least) " + iouAtLeast);
        }

        [Fact]
        public void FarApartPlates_TheRepairsResultVolumeIoU_ShowsTheBlob()
        {
            // #1985's scene: MeshRobustRepair with the exact resolve off returns a wrap blob of volume about 83 (the plates about 4.3); ResultVolumeIoU
            // read 1. (Whether Apply() accepts the wrap is not this check's matter: the wrap is not judged by volume, #1987 judges it by parts)
            var rr = new MeshRobustRepair(PlateScene(32)) { ExactResolve = false, SolidifyResolution = 16, MeasureResultVolumeIoU = true };
            rr.Apply();
            if (rr.UsedAlphaWrap && rr.ResultReason == "") {
                Assert.True(Invariance.Volume(rr.Mesh) > 40);
                Assert.True(rr.ResultVolumeIoU < 0.2, "ResultVolumeIoU " + rr.ResultVolumeIoU);
            }
            Assert.False(rr.ResultVolumeIoU > 0.5, "ResultVolumeIoU " + rr.ResultVolumeIoU);
        }

        [Fact]
        public void FarApartPlates_ThePlatesThemselves_ReadOne_AndHasSolid()
        {
            DMesh3 scene = PlateScene(32);
            Assert.Equal(1.0, MeshRepairMetrics.VolumeIoU(scene, new DMesh3(scene), out double missing, out double extra));
            Assert.Equal(0.0, missing);
            Assert.True(MeshRepairMetrics.VolumeIoUAtLeast(scene, new DMesh3(scene), 0.99, out double iou));
            Assert.Equal(1.0, iou);
            var reference = new MeshRepairMetrics.SolidReference(scene);
            Assert.True(MeshRepairMetrics.has_solid(reference.Inside, reference.Mesh, 1));
        }

        [Fact]
        public void ManyComponents_KnownIoU_IsEstimatedWithinItsError()
        {
            // 100 unit cubes (half-size 0.5) 10 apart: the whole box holds them at about 1 % of its volume. The result keeps every second cube:
            // the exact IoU is 0.5; with 100000 samples, about 87500 in the core (a share of about 0.2 in the cubes), the standard error is under 0.01
            DMesh3 input = CubeGrid(10, 0.5, 10), half = CubeGrid(10, 0.5, 10, i => i % 2 == 0);
            Assert.Equal(100, MeshConnectedComponents.Separate(input).Length);
            double iou = MeshRepairMetrics.VolumeIoU(input, half, out double missing, out double extra);
            Assert.InRange(iou, 0.47, 0.53);
            Assert.InRange(missing, 0.47, 0.53);
            Assert.Equal(0.0, extra);
            Assert.False(MeshRepairMetrics.VolumeIoUAtLeast(input, half, 0.9, out double early));
            Assert.InRange(early, 0.4, 0.6);
        }

        [Theory]
        [InlineData(2, 0.012009290205630772)]
        [InlineData(8, 0.01161751563896336)]
        public void WhereTheRegionFindsTheInput_TheEstimateIsUnchanged(int parts, double onMaster)
        {
            // the region's own samples hit the plates: the strata are not used, the estimate is the one of master (cfdc5540 .. d0131c41) bit for bit
            DMesh3 scene = PlateScene(parts), blob = Blobs(parts, 0.5);
            double iou = MeshRepairMetrics.VolumeIoU(scene, blob, out double missing, out double extra);
            Assert.Equal(BitConverter.DoubleToInt64Bits(onMaster), BitConverter.DoubleToInt64Bits(iou));
        }

        [Fact]
        public void SixteenParts_TheOrientedCopyIsInsideOut_TheFallbackIsUnchanged()
        {
            // 16 parts (64 components): here WindingContouring.OrientedCopy turns the plates inside out (no solid), so the closed parts' fallback
            // of #1932 decides, which by design does not judge extra volume: 1, as on master. Not the sampling defect of #1985 (reported apart)
            DMesh3 scene = PlateScene(16), blob = Blobs(16, 0.5);
            Assert.True(Invariance.Volume(WindingContouring.OrientedCopy(scene)) < 0);
            Assert.Equal(1.0, MeshRepairMetrics.VolumeIoU(scene, blob, out double missing, out double extra));
            Assert.Equal(0.0, missing);
            Assert.True(double.IsNaN(extra));
        }

        // (the identity frame's value, computed once for the frames of the theory)
        static readonly Lazy<double> IdentityIoU = new Lazy<double>(() => MeshRepairMetrics.VolumeIoU(PlateScene(32), Blobs(32, 0.5), out _, out _));

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Invariance_FarApartPlates(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 scene = PlateScene(32), blob = Blobs(32, 0.5);
            double b0 = IdentityIoU.Value;
            // (the identity frame is the baseline itself: not computed twice)
            double b = s == Similarity.Identity ? b0 : MeshRepairMetrics.VolumeIoU(Invariance.Transformed(scene, s), Invariance.Transformed(blob, s), out _, out double e);
            // (in the rotated UTM frame the input's oriented copy comes out inside out, WindingContouring.OrientedCopy: no solid there, and the
            // closed parts' fallback, which by design (#1932) does not judge extra volume, reads 1; a separate defect of the orientation, not of
            // the sampling, so that frame is not judged here)
            if (s == Similarity.RotatedUtmMillimetre)
                return;
            if (s.IsExact)
                Assert.Equal(BitConverter.DoubleToInt64Bits(b0), BitConverter.DoubleToInt64Bits(b));
            else
                Assert.True(Math.Abs(b0 - b) < 0.03, $"{s.Name}: {b} against {b0}");
            Assert.True(b < 0.2, $"{s.Name}: {b}");
        }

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
            // 100 flat open squares 3 apart (no solid in any frame): NaN as before; the strata stop after the pilot of core samples (no full pass)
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
    }
}
