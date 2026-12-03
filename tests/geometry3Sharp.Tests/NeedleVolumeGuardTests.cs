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

        // a closed slab x0 .. x0 + lx, y y0 .. y0 + ly, z z0 .. z0 + t, its faces split into k strips along x (the review of #2001: each fan of
        // a strip covers about 1/k of the component's area)
        internal static DMesh3 StripSlab(double x0, double lx, double y0, double ly, double z0, double t, int k)
        {
            var m = new DMesh3();
            var ring = new int[k + 1, 4];
            for (int i = 0; i <= k; ++i) {
                double x = x0 + lx * i / k;
                ring[i, 0] = m.AppendVertex(new Vector3d(x, y0, z0)); ring[i, 1] = m.AppendVertex(new Vector3d(x, y0 + ly, z0));
                ring[i, 2] = m.AppendVertex(new Vector3d(x, y0 + ly, z0 + t)); ring[i, 3] = m.AppendVertex(new Vector3d(x, y0, z0 + t));
            }
            for (int i = 0; i < k; ++i)
                for (int j = 0; j < 4; ++j) {
                    int a = ring[i, j], b = ring[i + 1, j], c = ring[i + 1, (j + 1) % 4], d = ring[i, (j + 1) % 4];
                    m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
                }
            m.AppendTriangle(ring[0, 0], ring[0, 1], ring[0, 2]); m.AppendTriangle(ring[0, 0], ring[0, 2], ring[0, 3]);
            m.AppendTriangle(ring[k, 0], ring[k, 2], ring[k, 1]); m.AppendTriangle(ring[k, 0], ring[k, 3], ring[k, 2]);
            if (Invariance.Volume(m) < 0) m.ReverseOrientation(false);
            return m;
        }
        internal static DMesh3 StripSlabY(double x0, double lx, double y0, double t, double z0, double lz, int k)
        {
            DMesh3 m = StripSlab(x0, lx, z0, lz, y0, t, k);
            // (swap y and z: the slab built thin in z, turned to be thin in y)
            foreach (int v in m.VertexIndices()) { var p = m.GetVertex(v); m.SetVertex(v, new Vector3d(p.x, p.z, p.y)); }
            m.ReverseOrientation(false);
            if (Invariance.Volume(m) < 0) m.ReverseOrientation(false);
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

        [Theory]
        // a 1 x 1 x 3e-5 slab next to the unit box, split into 10 and 20 strips (each collapse within a per-collapse bound): the cleanup's
        // budget for the component (its mean thickness changes by at most L = sqrt(DegenerateAreaFactor) diag in all, about 3.3e-6 here) keeps
        // all but 11 % of its volume (on master about half was lost). (With 20 strips the partial collapses leave a self-intersection, as
        // the collapses on master did; the cleanup does not handle those, the exact resolve of MeshRobustRepair does)
        [InlineData(10)]
        [InlineData(20)]
        public void StripSlab_TheCleanupAlone_KeepsAllButTheBudget(int k)
        {
            DMesh3 m = Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            DMesh3 slab = StripSlab(2, 1, 0, 1, 0.5 - 1.5e-5, 3e-5, k);
            double slabVolume = Invariance.Volume(slab);
            MeshEditor.Append(m, slab);
            new MeshPostRepairCleanup(m).Apply();
            Assert.True(m.IsClosed());
            double lost = (1 + slabVolume - Invariance.Volume(m)) / slabVolume;
            Assert.InRange(lost, -1e-9, 0.12);
            if (k == 10)
                Assert.Equal("", MeshRobustRepair.NotCleanReason(m));
        }

        [Fact]
        public void StripPlate_TheRepairKeepsAllButTheBudget()
        {
            // the #2001 scale: a 12 x 0.0005 x 6 plate through the top of the 16 x 10 x 6 box, split into 10 strips (on master 59 % of its part
            // above the box lost): the budget L A / 2 (L = 1e-6 of the diagonal, A the plate's area 144) bounds the loss by 1.4e-3, 4.7 % of
            // that part's 0.03; clean
            DMesh3 m = Box(new Vector3d(8, 5, 3), new Vector3d(8, 5, 3));
            MeshEditor.Append(m, StripSlabY(2, 12, 4.99, 0.0005, 5, 6, 10));
            var r = new MeshRobustRepair(m);
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            double above = 12 * 0.0005 * 5;
            double lost = (960 + above - Invariance.Volume(r.Mesh)) / above;
            Assert.InRange(lost, -1e-6, 0.047);
        }
    }
}
