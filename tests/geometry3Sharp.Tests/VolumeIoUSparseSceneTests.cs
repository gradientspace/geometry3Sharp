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
    /// rest). Where the region finds the input, the estimate is unchanged, bit for bit. The tests here use only members that exist before
    /// #1985 (new-tests-on-base runs them against the base library); those of the strata themselves are in VolumeSampleStrataTests.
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

        internal static DMesh3 Cube(Vector3d c, double h) { return new TrivialBox3Generator() { Box = new Box3d(c, new Vector3d(h, h, h)) }.Generate().MakeDMesh(); }

        // n x n x 1 unit cubes of half-size h on a grid of pitch `pitch` (closed, n^2 components); keep: which cubes
        internal static DMesh3 CubeGrid(int n, double h, double pitch, Func<int, bool> keep = null)
        {
            var m = new DMesh3();
            for (int i = 0; i < n * n; ++i)
                if (keep == null || keep(i))
                    MeshEditor.Append(m, Cube(new Vector3d(pitch * (i % n), pitch * (i / n), 0), h));
            return m;
        }

        // a blob over each part of the scene: a box around each part's bounds, grown by g (the wrap's blob of #1930, procedurally)
        internal static DMesh3 Blobs(int parts, double g)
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
        public void FarApartPlates_TheRepairDoesNotAcceptTheBlob()
        {
            // #1985's scene: MeshRobustRepair with the exact resolve off returned a wrap blob of volume about 83 (the plates about 4.3) with
            // Apply() true, and ResultVolumeIoU read 1. Since #1987 the wrap is judged by parts and refused (WrapPartNotKept): Apply() is false,
            // no wrap is returned, and no blob is accepted. (The volume IoU of such a blob against the plates, which ResultVolumeIoU would read,
            // is FarApartPlates_ABlobOfTenTimesTheVolume_IsNotOneAnyMore: below 0.2.)
            var rr = new MeshRobustRepair(PlateScene(32)) { ExactResolve = false, SolidifyResolution = 16, MeasureResultVolumeIoU = true };
            Assert.False(rr.Apply());
            Assert.Equal(MeshRobustRepair.WrapPartNotKept, rr.WrapReason);
            Assert.False(rr.UsedAlphaWrap);
            Assert.True(Invariance.Volume(rr.Mesh) < 40, "volume " + Invariance.Volume(rr.Mesh));
            // (no result taken: not measured; a blob taken would read below 0.2, never 1)
            Assert.True(double.IsNaN(rr.ResultVolumeIoU), "ResultVolumeIoU " + rr.ResultVolumeIoU);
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
        [InlineData(2, 0.01036)]
        [InlineData(8, 0.00981)]
        public void WhereTheRegionFindsTheInput_TheEstimateIsTheTrueIoU(int parts, double trueIoU)
        {
            // the plates over their blob. The true IoU (the plates' volume over the blob's: 400000 samples in the box of each part, summed over the parts, which is
            // exact up to 0.5 %): 0.01036 for 2 parts, 0.00981 for 8. Master's region estimate (some hundred hits in a region 1e5 times larger than the plates) read
            // 0.01201 / 0.01162, 16 to 18 % high; since #1994 / #2005 the strata decide where their pilot hits the solid more often per sample, which here it does
            // (0.0090 / 0.0094 before the pilot of the region's first samples, within 9 %). The rule's two halves are pinned in VolumeSampleStrataTests.PilotRule_*
            DMesh3 scene = PlateScene(parts), blob = Blobs(parts, 0.5);
            double iou = MeshRepairMetrics.VolumeIoU(scene, blob, out double missing, out double extra);
            Assert.InRange(iou, 0.85 * trueIoU, 1.15 * trueIoU);
        }

        [Fact]
        public void SixteenParts_TheOrientedCopyIsOutward_TheBlobIsRefused()
        {
            // 16 parts (64 components): WindingContouring.OrientedCopy turned the plates inside out here (no solid), so the closed parts' fallback of #1932
            // decided, which does not judge extra volume: 1, as on master (#1994, the orientation by the flux through the holes). Now the copy is
            // outward and the blob, which has ten times the volume of the plates, reads as such
            DMesh3 scene = PlateScene(16), blob = Blobs(16, 0.5);
            Assert.True(Invariance.Volume(WindingContouring.OrientedCopy(scene)) > 0);
            double iou = MeshRepairMetrics.VolumeIoU(scene, blob, out double missing, out double extra);
            Assert.InRange(iou, 0.0, 0.2);
            Assert.Equal(0.0, missing);
            Assert.False(double.IsNaN(extra));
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
            // (every frame is judged: the oriented copy came out inside out in the rotated UTM frame before #1994, and the closed parts' fallback read 1)
            if (s.IsExact)
                Assert.Equal(BitConverter.DoubleToInt64Bits(b0), BitConverter.DoubleToInt64Bits(b));
            else
                Assert.True(Math.Abs(b0 - b) < 0.03, $"{s.Name}: {b} against {b0}");
            Assert.True(b < 0.2, $"{s.Name}: {b}");
        }
        [Fact]
        public void ManyCubesInAHugeBox_TheGridDoesNotOverflow()
        {
            // 70 unit cubes at random in a cube of side 3e6: the cell (the median part, 1) gives 3e6 cells per axis, each capped at 2^21; their
            // product, 2^63, wrapped in a long, so the cap was never applied and the grid's allocation threw. A finite value or NaN, no throw
            var rnd = new Random(5);
            var m = new DMesh3();
            for (int i = 0; i < 70; ++i)
                MeshEditor.Append(m, Cube(new Vector3d(3e6 * rnd.NextDouble(), 3e6 * rnd.NextDouble(), 3e6 * rnd.NextDouble()), 0.5));
            double iou = MeshRepairMetrics.VolumeIoU(m, new DMesh3(m), out double missing, out double extra);
            Assert.True(double.IsNaN(iou) || (iou >= 0 && iou <= 1), "iou " + iou);
            MeshRepairMetrics.VolumeIoUAtLeast(m, new DMesh3(m), 0.99, out double atLeast);
            Assert.True(double.IsNaN(atLeast) || (atLeast >= 0 && atLeast <= 1), "iou (at least) " + atLeast);
        }

        // VolumeCheckClosedReferenceTests.CavityInAnOpenBodyBelowNearlyClosed_AndAFarSheet (an inward shell, the cavity, in an open L-shaped body, and a
        // far sheet that turns the oriented copy inside out: its only solid is the cavity's ball), with and without 70 small open squares far away
        // (73 components, above MaxSampledComponents: the whole-box region and the strata; 3: the boxes around the components). The strata sample
        // the cells at the components, no finer than the boxes around them below 64 components, so they hit the ball no more often than the
        // region there: the same decision on both sides, the small cavity accepted (NaN: the closed parts' fallback of #1932 decides), the larger
        // ones refused with 0 as they were below 64 components
        [Theory]
        // (#1994: the far sheet no longer turns the whole inside out, so the cavity of the L-shaped body, which is not nearly closed, is read as a solid
        // ball, the documented limit of the nesting reading, and all three repairs, which keep it a void, are refused with a small IoU, with and without the
        // squares. Before, the small one was accepted (NaN) and the others read 0.)
        [InlineData(0.1, 2, 1.5, 0.5)]
        [InlineData(0.6, 2, 2, 1.5)]
        [InlineData(1.0, 2.2, 2.2, 2.2)]
        public void CavityInAnOpenBody_AboveMaxSampledComponents_DecidesAsBelow(double r, double x, double y, double z)
        {
            DMesh3 cavity = VolumeCheckClosedReferenceTests.Sphere(r, new Vector3d(x, y, z), true);
            DMesh3 repaired = VolumeCheckClosedReferenceTests.Join(new TrivialBox3Generator() { Box = new Box3d(new Vector3d(2, 2, 2), new Vector3d(3, 3, 3)) }.Generate().MakeDMesh(), cavity);
            foreach (int n in new[] { 0, 70 }) {
                var squares = new DMesh3();
                for (int i = 0; i < n; ++i) {
                    var sq = new DMesh3();
                    double sx = -100 + 3 * i;
                    int a = sq.AppendVertex(new Vector3d(sx, 200, 0)), b = sq.AppendVertex(new Vector3d(sx + 0.2, 200, 0)),
                        c = sq.AppendVertex(new Vector3d(sx + 0.2, 200.2, 0)), d = sq.AppendVertex(new Vector3d(sx, 200.2, 0));
                    sq.AppendTriangle(a, b, c); sq.AppendTriangle(a, c, d);
                    MeshEditor.Append(squares, sq);
                }
                DMesh3 scene = VolumeCheckClosedReferenceTests.Join(VolumeCheckClosedReferenceTests.LShape(), cavity, VolumeCheckClosedReferenceTests.Sheet(-60, false), squares);
                Assert.Equal(n == 0, MeshConnectedComponents.Separate(scene).Length <= MeshRepairMetrics.MaxSampledComponents);
                bool ok = MeshRepairMetrics.VolumeIoUAtLeast(scene, repaired, 0.99, out double iou, samples: 20000);
                double v = MeshRepairMetrics.VolumeIoU(scene, repaired, out _, out _);
                // (the ball of the smallest cavity is 0.004 of volume: 20000 samples of the strata with the squares do not hit it, NaN, accepted, while the 100000
                // of VolumeIoU do, 0.02; with fewer components its box is sampled tightly enough)
                bool tooSmallToHit = r == 0.1 && n == 70;
                if (tooSmallToHit)
                    Assert.True(double.IsNaN(iou) ? ok : !ok);
                else {
                    Assert.False(ok);
                    Assert.InRange(iou, 0.0, 0.1);
                }
                Assert.InRange(v, 0.0, 0.1);
            }
        }
    }
}
