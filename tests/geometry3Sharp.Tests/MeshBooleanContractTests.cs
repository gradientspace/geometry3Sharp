#pragma warning disable CS0618 // tests of the deprecated float MeshBoolean (documented behaviour stays pinned)
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1819: what the XML of MeshBoolean.Compute() says: true means the welded Result is closed, which is not a certified solid.</summary>
    public class MeshBooleanContractTests
    {
        static DMesh3 Box(Vector3d p, double half = 1)
        {
            var g = new TrivialBox3Generator { Box = new Box3d(p, new Vector3d(half, half, half)) };
            g.Generate();
            return g.MakeDMesh();
        }

        [Fact]
        public void Overlapping_ReturnsTrueExactlyWhenTheWeldedResultIsClosed()
        {
            var op = new MeshBoolean { Target = Box(Vector3d.Zero), Tool = Box(new Vector3d(0.5, 0.4, 0.3)) };
            bool ok = op.Compute();
            Assert.Equal(op.Result.IsClosed(), ok);
            Assert.True(ok);
            Assert.True(op.Result.CheckValidity(false, FailMode.ReturnOnly));
        }

        // the documented limit: coplanar input gives true with two coincident shells
        [Fact]
        public void CoincidentBoxes_TrueWithTwoCoincidentShells()
        {
            var op = new MeshBoolean { Target = Box(Vector3d.Zero), Tool = Box(Vector3d.Zero) };
            Assert.True(op.Compute());
            Assert.True(op.Result.IsClosed());
            Assert.Equal(24, op.Result.TriangleCount);
        }
    }
}
