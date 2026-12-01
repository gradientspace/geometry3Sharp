using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2001: MeshPostRepairCleanup's aspect-ratio rule takes the long, narrow faces of a real thin plate for needles, and a collapse moved a
    /// corner by the plate's whole thickness: a 12 x 0.002 x 6 plate through a 16 x 10 x 6 box lost two thirds of its volume above the box in
    /// MeshRobustRepair, with Apply() true and a clean result. The volume guard refuses an interior needle collapse that changes the
    /// component's mean thickness by more than the degenerate length (see the class comment). Only members of the base library are used here
    /// (the new-tests-on-base check runs them on the base); the guard's ratio and count are in NeedleVolumeGuardRatioTests.
    /// </summary>
    public class NeedleVolumeGuardTests
    {
        static DMesh3 Box(Vector3d c, Vector3d half) { return new TrivialBox3Generator() { Box = new Box3d(c, half) }.Generate().MakeDMesh(); }

        // the box_thin_plate reproducer (benchmarks/WrapAccuracyProbe): the plate x 2..14, y 4.990..4.992, z 5..11, 5 of its 6 above the box
        internal static DMesh3 BoxThinPlate()
        {
            DMesh3 m = Box(new Vector3d(8, 5, 3), new Vector3d(8, 5, 3));
            MeshEditor.Append(m, Box(new Vector3d(8, 4.991, 8), new Vector3d(6, 0.001, 3)));
            return m;
        }

        // the union: the box and the plate's part above it, 960 + 12 x 0.002 x 5
        const double BoxThinPlateUnion = 960.12;

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void BoxThinPlate_TheRepairKeepsThePlate_EveryFrame(string name)
        {
            // the union's volume within the frame's rounding (relative 1e-6: the rotated UTM frame rounds to 5e-8; on master 960.0444, the
            // plate flattened, 8e-5 below), closed and clean
            Similarity s = Similarity.ByName(name);
            var r = new MeshRobustRepair(Invariance.Transformed(BoxThinPlate(), s));
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            Assert.True(Math.Abs(Invariance.Volume(back) - BoxThinPlateUnion) < 1e-6 * BoxThinPlateUnion, $"{s.Name}: volume {Invariance.Volume(back)}");
            Assert.True(Math.Abs(back.CachedBounds.Max.z - 11) < 1e-6 * 11, $"{s.Name}: top {back.CachedBounds.Max.z}");
        }

        [Fact]
        public void BoxThinPlate_The2kFrames_AreBitIdentical()
        {
            var r0 = new MeshRobustRepair(BoxThinPlate());
            Assert.True(r0.Apply());
            foreach (Similarity s in new[] { Similarity.Pow2Small, Similarity.Pow2Large }) {
                var r = new MeshRobustRepair(Invariance.Transformed(BoxThinPlate(), s));
                Assert.True(r.Apply());
                Assert.Equal("", Invariance.GeometricDifference(r0.Mesh, Invariance.MappedBack(r.Mesh, s)));
            }
        }

        [Theory]
        // a 1 x 1 x 1e-4 slab (aspect ratio of its side faces 1e4) next to the unit box, and a 0.6 x 1e-4 x 1 plate through the box's top
        [InlineData(false)]
        [InlineData(true)]
        public void ThinSlab_TheCleanupAlone_KeepsItsVolume(bool through)
        {
            DMesh3 m = Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            DMesh3 slab = through ? Box(new Vector3d(0.5, 0.5, 1.2), new Vector3d(0.3, 0.5e-4, 0.5)) : Box(new Vector3d(2.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5e-4));
            double slabVolume = Invariance.Volume(slab);
            MeshEditor.Append(m, slab);
            var c = new MeshPostRepairCleanup(m);
            c.Apply();
            Assert.True(m.IsClosed());
            // (on master 1.0000333 for the slab: two thirds of its 1e-4 lost)
            Assert.Equal(1 + slabVolume, Invariance.Volume(m), 12);
        }
    }
}
