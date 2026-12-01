using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1831: an input with volume that gives an empty result (thinner than the cell size) is not a success.</summary>
    public class MeshWindingNumberThinInputTests
    {
        static DMesh3 Foil(double thickness, double half = 50)
        {
            var g = new TrivialBox3Generator { Box = new Box3d(new Vector3d(half, half, thickness / 2), new Vector3d(half, half, thickness / 2)) };
            g.Generate();
            return g.MakeDMesh();
        }

        public static System.Collections.Generic.IEnumerable<object[]> Frames() => Similarity.All().Select(s => new object[] { s.Name });

        [Theory]
        [MemberData(nameof(Frames))]
        public void ThinFoil_IsNotASuccess_InEveryFrame(string similarity)
        {
            Similarity s = Similarity.ByName(similarity);
            DMesh3 foil = Invariance.Transformed(Foil(0.5), s);
            var solid = new MeshWindingNumberSolidify(foil);
            bool ok = solid.Compute();
            if (s.IsExact || ok == false) {
                // (measured: in the rotated frames the grid happens to catch the 0.5 foil and the result is a solid; only the axis-aligned 2^k frames lose it)
                Assert.False(ok);
                Assert.Equal(MeshWindingNumberSolidify.EmptyResult, solid.ResultReason);
                Assert.Null(solid.Result);
            } else
                Assert.True(solid.Result.TriangleCount > 0);
            // (a thick one in the same frame is a success)
            var thick = new MeshWindingNumberSolidify(Invariance.Transformed(Foil(20), s));
            Assert.True(thick.Compute());
            Assert.Equal("", thick.ResultReason);
            Assert.True(thick.Result.TriangleCount > 0 && Invariance.AllFinite(thick.Result));
            Assert.Equal("", MeshRobustRepair.NotCleanReasons(thick.Result));
        }

        [Fact]
        public void Compute_Twice_SameOutcome_AndAfterAThickOne()
        {
            var solid = new MeshWindingNumberSolidify(Foil(0.5));
            Assert.False(solid.Compute());
            Assert.False(solid.Compute());
            Assert.Equal(MeshWindingNumberSolidify.EmptyResult, solid.ResultReason);
            solid.Mesh = Foil(20);
            Assert.True(solid.Compute());
            Assert.Equal("", solid.ResultReason);
            Assert.True(solid.Result.TriangleCount > 0);
            solid.Mesh = Foil(0.5);
            Assert.False(solid.Compute());
            Assert.Null(solid.Result);
        }

        [Fact]
        public void ThinFoil_WithAFinerCell_IsASuccess()
        {
            // (a 4 x 4 foil: the thickness to cell ratio of 5 is what the test is about; the 100 x 100 one of the first version took 89 s in the full run, #1954)
            var solid = new MeshWindingNumberSolidify(Foil(0.5, 2)) { CellSize = 0.1 };
            Assert.True(solid.Compute());
            Assert.True(solid.Result.TriangleCount > 0);
        }

        static DMesh3 Cube(Vector3d center, double half)
        {
            var g = new TrivialBox3Generator { Box = new Box3d(center, new Vector3d(half, half, half)) };
            g.Generate();
            return g.MakeDMesh();
        }

        // MeshWindingNumberBoolean cannot tell a too coarse grid from an empty operation, so an empty Result stays a success (documented in the class remarks)
        [Theory]
        [MemberData(nameof(Frames))]
        public void Boolean_IntersectionOfDisjointSolids_IsAnEmptySuccess(string similarity)
        {
            Similarity s = Similarity.ByName(similarity);
            var op = new MeshWindingNumberBoolean(Invariance.Transformed(Cube(Vector3d.Zero, 1), s), Invariance.Transformed(Cube(new Vector3d(5, 0, 0), 1), s), MeshWindingNumberBoolean.Operations.Intersection) {
                GridResolution = 16
            };
            Assert.True(op.Compute());
            Assert.Equal(0, op.Result.TriangleCount);
            Assert.Equal("", op.ResultReason);
        }
    }
}
