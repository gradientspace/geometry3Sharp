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
