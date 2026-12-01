using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2001: the volume guard of MeshPostRepairCleanup's needle collapse (the members added with it: the ratio 2 |dV| / (L A), the count of
    /// refused collapses, the comparison). The repair-level cases with members of the base are in NeedleVolumeGuardTests.
    /// </summary>
    public class NeedleVolumeGuardRatioTests
    {
        static DMesh3 Box(Vector3d c, Vector3d half) { return new TrivialBox3Generator() { Box = new Box3d(c, half) }.Generate().MakeDMesh(); }

        // a closed slab of thickness t (in z), 1 x 1, next to the unit box (its side faces are needles by the aspect-ratio rule below t = 1e-3)
        static DMesh3 BoxAndSlab(double t)
        {
            DMesh3 m = Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            MeshEditor.Append(m, Box(new Vector3d(2.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5 * t)));
            return m;
        }

        static MeshPostRepairCleanup Clean(DMesh3 m)
        {
            var c = new MeshPostRepairCleanup(m) { VolumeGuardRatios = new List<double>() };
            c.Apply();
            return c;
        }

        [Theory]
        // the ratio of a slab's side-face collapse is linear in its thickness: 0.5025 at 1e-5, so 1 at 1.99e-5. Just below (1.9e-5: 0.955) the
        // collapses run (and change the slab's volume by two thirds, as before the guard); just above (2.1e-5: 1.055) all are refused and the
        // volume is kept
        [InlineData(1.9e-5, 0.955, false)]
        [InlineData(2.1e-5, 1.055, true)]
        public void TheGuard_DecidesAtRatioOne(double t, double ratio, bool refused)
        {
            DMesh3 m = BoxAndSlab(t);
            double before = Invariance.Volume(m);
            var c = Clean(m);
            Assert.NotEmpty(c.VolumeGuardRatios);
            // (the end that keeps the volume best; a refusal ends the attempt, the other end, which reads twice that, is not tried)
            Assert.All(c.VolumeGuardRatios, x => Assert.InRange(x, 0.99 * ratio, 1.01 * ratio));
            Assert.Equal(refused, c.RefusedVolumeCollapses > 0);
            if (refused)
                Assert.Equal(before, Invariance.Volume(m), 14);
            else
                Assert.Equal(before - 2.0 / 3 * t, Invariance.Volume(m), 9);
            Assert.True(m.IsClosed());
        }

        [Fact]
        public void BoxThinPlate_TheRatioIsFifteen_TheCollapsesAreRefused()
        {
            // the plate's collapses: about 15 times the threshold (the largest legitimate collapse of the repair suites reads 0.19)
            DMesh3 m = NeedleVolumeGuardTests.BoxThinPlate();
            double before = Invariance.Volume(m);
            var c = Clean(m);
            Assert.True(c.RefusedVolumeCollapses > 0);
            Assert.InRange(c.VolumeGuardRatios.Max(), 10, 40);
            Assert.Equal(before, Invariance.Volume(m), 9);
        }

        [Fact]
        public void ANeedleBumpOnASphere_StillCollapses()
        {
            // #1363's needle bump on a sphere (MeshPostRepairCleanupNeedleDefaultTests): its collapse reads 2e-5 of the threshold and runs
            DMesh3 m = NeedleMeshes.SphereWithBump(1e-4, 1e-7, out _, out _);
            var c = Clean(m);
            Assert.Equal(0, c.RefusedVolumeCollapses);
            Assert.NotEmpty(c.VolumeGuardRatios);
            Assert.All(c.VolumeGuardRatios, x => Assert.True(x < 1e-3, "ratio " + x));
        }

        [Fact]
        public void TheComparison_AtTheBoundary_AndNotFinite()
        {
            // 6 |dV| > 3 sqrt(areaEps) A: areaEps 4 (L = 2), A 1: the threshold of 6 |dV| is 6
            Assert.False(MeshPostRepairCleanup.VolumeGuardRefuses(5.99, 4, 1));
            Assert.False(MeshPostRepairCleanup.VolumeGuardRefuses(6, 4, 1));
            Assert.True(MeshPostRepairCleanup.VolumeGuardRefuses(6.01, 4, 1));
            Assert.True(MeshPostRepairCleanup.VolumeGuardRefuses(-6.01, 4, 1));
            Assert.False(MeshPostRepairCleanup.VolumeGuardRefuses(-5.99, 4, 1));
            // a reference diagonal that is not finite: nothing refused, as before the guard
            Assert.False(MeshPostRepairCleanup.VolumeGuardRefuses(1e300, double.PositiveInfinity, 1));
            Assert.False(MeshPostRepairCleanup.VolumeGuardRefuses(1e300, double.NaN, 1));
            Assert.False(MeshPostRepairCleanup.VolumeGuardRefuses(1e300, 4, double.NaN));
            Assert.False(MeshPostRepairCleanup.VolumeGuardRefuses(double.NaN, 4, 1));
        }

        [Fact]
        public void Reuse_AnotherMesh_TheComponentAreasAreItsOwn()
        {
            // one instance, first on the 1.9e-5 slab (24 triangles: the guard computes its component areas, the collapses run), then on a mesh
            // of 36 triangles whose plate has the triangle ids 24 to 35: the guard reads that mesh's areas (refused, the volume kept), as a new
            // instance does
            var c = new MeshPostRepairCleanup(BoxAndSlab(1.9e-5));
            c.Apply();
            Assert.Equal(0, c.RefusedVolumeCollapses);
            DMesh3 second = Box(new Vector3d(8, 5, 3), new Vector3d(8, 5, 3));
            MeshEditor.Append(second, Box(new Vector3d(30, 5, 3), new Vector3d(2, 2, 2)));
            MeshEditor.Append(second, Box(new Vector3d(8, 4.991, 8), new Vector3d(6, 0.001, 3)));
            double before = Invariance.Volume(second);
            c.Mesh = second;
            c.Apply();
            Assert.True(c.RefusedVolumeCollapses > 0);
            Assert.Equal(before, Invariance.Volume(second), 9);
        }

        [Fact]
        public void Reuse_TheCountIsReset()
        {
            var c = new MeshPostRepairCleanup(NeedleVolumeGuardTests.BoxThinPlate());
            c.Apply();
            Assert.True(c.RefusedVolumeCollapses > 0);
            c.Mesh = Box(Vector3d.Zero, Vector3d.One);
            c.Apply();
            Assert.Equal(0, c.RefusedVolumeCollapses);
        }
    }
}
