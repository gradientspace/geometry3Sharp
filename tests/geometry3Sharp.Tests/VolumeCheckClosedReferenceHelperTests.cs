using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> Tests of the internal helper of #1932 (MeshRepairMetrics.ClosedReference); apart from the other class, which compiles against master </summary>
    public class VolumeCheckClosedReferenceHelperTests
    {
        static DMesh3 Sphere(double r, bool inverted)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { EdgeVertices = 12, Radius = r }.Generate().MakeDMesh();
            if (inverted) m.ReverseOrientation(false);
            return m;
        }

        static DMesh3 Sphere(double r, bool inverted, Vector3d center)
        {
            DMesh3 m = Sphere(r, inverted);
            MeshTransforms.Translate(m, center);
            return m;
        }

        static DMesh3 Join(params DMesh3[] parts)
        {
            var m = new DMesh3();
            foreach (DMesh3 p in parts) MeshEditor.Append(m, p);
            return m;
        }

        static DMesh3 OpenSphere(double r)
        {
            DMesh3 m = Sphere(r, false);
            m.RemoveTriangle(0);
            m.RemoveTriangle(1);
            return m;
        }

        [Fact]
        public void ClosedPartsEnclosedByAnOpenBody_AreLeftOut()
        {
            // a closed box inside a nearly closed open shell, and the cavity of one: nothing is left
            DMesh3 box = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.3);
            Assert.Null(MeshRepairMetrics.ClosedReference(Join(OpenSphere(1), box)));
            Assert.Null(MeshRepairMetrics.ClosedReference(Join(OpenSphere(1), Sphere(0.9, true))));
            // a far box is kept, the one inside is not
            DMesh3 far = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(10, 0, 0), 0.3);
            DMesh3 kept = MeshRepairMetrics.ClosedReference(Join(OpenSphere(1), box, far));
            Assert.NotNull(kept);
            Assert.Equal(far.TriangleCount, kept.TriangleCount);
        }

        // the exclusion needs |winding number| above 0.5 at most samples of the part (not the 0.75 of FindInvertedComponents)
        [Fact]
        public void ClosedPartsInAnOpenBody_AreLeftOutAboveHalf_AndKeptBelow()
        {
            DMesh3 above = Join(VolumeCheckClosedReferenceTests.LShape(), Sphere(0.1, true, new Vector3d(2, 1.5, 0.5)));      // |w| 0.56 at the cavity
            DMesh3 below = Join(VolumeCheckClosedReferenceTests.LShape(), Sphere(0.1, true, new Vector3d(2, 3, 0.5)));        // |w| 0.45
            Assert.Null(MeshRepairMetrics.ClosedReference(above));
            // (below it a cavity is read as a solid, the documented edge)
            Assert.NotNull(MeshRepairMetrics.ClosedReference(below));
        }

        [Fact]
        public void ClosedReference_LeavesOutAZeroVolumeClosedPart()
        {
            // a closed pillow of two triangles, volume exactly 0
            var pillow = new DMesh3();
            int a = pillow.AppendVertex(new Vector3d(0, 0, 0)), b = pillow.AppendVertex(new Vector3d(1, 0, 0)), c = pillow.AppendVertex(new Vector3d(0, 1, 0));
            pillow.AppendTriangle(a, b, c);
            pillow.AppendTriangle(a, c, b);
            Assert.Null(MeshRepairMetrics.ClosedReference(pillow));
            DMesh3 box = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(10, 0, 0), 0.5);
            DMesh3 kept = MeshRepairMetrics.ClosedReference(Join(pillow, box));
            Assert.NotNull(kept);
            Assert.Equal(box.TriangleCount, kept.TriangleCount);
        }

        [Fact]
        public void ClosedReference_AnOutwardBoxJustInsideANearlyClosedBox_IsEnclosed()
        {
            // the samples of an outward part lie just inside it (the real sign is passed to Encloses): with the box 1e-7 from the wall, samples just outside
            // it would lie beyond the wall and the box would not count as enclosed
            DMesh3 outer = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 1);
            outer.RemoveTriangle(0);
            DMesh3 inner = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 1 - 1e-7);
            Assert.Null(MeshRepairMetrics.ClosedReference(Join(outer, inner)));
        }

        [Fact]
        public void ClosedReference_OrientsEachClosedPartOutward_AndKeepsCavities()
        {
            DMesh3 reversedBox = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(5, 0, 0), 0.5);
            reversedBox.ReverseOrientation(false);
            DMesh3 hollow = Join(Sphere(1, false), Sphere(0.5, true));
            DMesh3 reference = MeshRepairMetrics.ClosedReference(Join(hollow, reversedBox, new DMesh3()));
            Assert.NotNull(reference);
            Assert.True(MeshMeasurements.VolumeArea(reference, reference.TriangleIndices(), reference.GetVertex).x > 0);
            var tree = new DMeshAABBTree3(reference, true);
            Assert.InRange(tree.WindingNumber(new Vector3d(5, 0, 0)), 0.9, 1.1);        // the inverted box is a solid
            Assert.InRange(tree.WindingNumber(new Vector3d(0.75, 0, 0)), 0.9, 1.1);     // the wall
            Assert.InRange(tree.WindingNumber(Vector3d.Zero), -0.1, 0.1);               // the cavity stays
        }
    }
}
