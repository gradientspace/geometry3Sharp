using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1831: the test that needs only the API of the base branch (so it fails there; the tests with the EmptyResult constant do not compile there).</summary>
    public class MeshWindingNumberThinInputBaseTests
    {
        [Fact]
        public void ThinFoil_AtTheDefaultResolution_IsNotASuccessWithAnEmptyResult()
        {
            var g = new TrivialBox3Generator { Box = new Box3d(new Vector3d(50, 50, 0.25), new Vector3d(50, 50, 0.25)) };
            g.Generate();
            var solid = new MeshWindingNumberSolidify(g.MakeDMesh());
            bool ok = solid.Compute();
            // the foil is thinner than a cell: not a success with nothing in it
            Assert.False(ok && (solid.Result == null || solid.Result.TriangleCount == 0), "true with an empty Result");
            Assert.False(ok);
            Assert.NotEqual("", solid.ResultReason);
            Assert.Null(solid.Result);
        }
    }
}
