using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (API pass): WindingNumberOctree threw for every invalid cell size but +infinity, which built a grid with a NaN Origin and
    /// no surface cells; a negative PaddingCells put the mesh's min side outside the grid; BuildOnGrid checked only the depth. Uses
    /// only members that exist before the fix.
    /// </summary>
    public class WindingNumberOctreeArgumentTests
    {
        static WindingNumberOctree Octree()
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 6 }.Generate().MakeDMesh();
            return new WindingNumberOctree(m, new DMeshAABBTree3(m, true));
        }

        [Fact]
        public void InfiniteTargetCell_Throws()
        {
            WindingNumberOctree o = Octree();
            o.TargetLeafCellSize = double.PositiveInfinity;
            Assert.Throws<ArgumentException>(() => o.Build());
            Assert.Equal(int.MaxValue, WindingNumberOctree.RequiredDepth(new AxisAlignedBox3d(Vector3d.Zero, 1), double.PositiveInfinity));
        }

        [Fact]
        public void NegativePadding_Throws()
        {
            WindingNumberOctree o = Octree();
            o.PaddingCells = -1;
            Assert.Throws<ArgumentException>(() => o.Build());
            o = Octree();
            o.PaddingCells = -1; o.TargetLeafCellSize = 0.1;
            Assert.Throws<ArgumentException>(() => o.Build());
            // 2 * PaddingCells overflowed int
            o = Octree();
            o.PaddingCells = int.MaxValue; o.TargetLeafCellSize = 0.1;
            Assert.Throws<ArgumentException>(() => o.Build());
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(0.0)]
        [InlineData(-0.1)]
        [InlineData(double.PositiveInfinity)]
        public void BuildOnGrid_InvalidCell_Throws(double cell)
        {
            WindingNumberOctree o = Octree();
            Assert.Throws<ArgumentException>(() => o.BuildOnGrid(new Vector3d(-1.5, -1.5, -1.5), cell, 4));
        }

        [Fact]
        public void BuildOnGrid_NonFiniteOrigin_Throws()
        {
            WindingNumberOctree o = Octree();
            Assert.Throws<ArgumentException>(() => o.BuildOnGrid(new Vector3d(double.NaN, 0, 0), 0.25, 4));
            Assert.Throws<ArgumentException>(() => o.BuildOnGrid(new Vector3d(0, double.NegativeInfinity, 0), 0.25, 4));
        }

        // the valid calls are unchanged: Build, then BuildOnGrid on its own grid gives the same cells
        [Fact]
        public void ValidCalls_Unchanged()
        {
            WindingNumberOctree o = Octree();
            o.TargetLeafCellSize = 0.2;
            o.Build();
            Assert.NotEmpty(o.SurfaceCells);
            int n = o.SurfaceCells.Count;
            o.BuildOnGrid(o.Origin, o.LeafCellSize, o.MaxDepth);
            Assert.Equal(n, o.SurfaceCells.Count);
            WindingNumberOctree p = Octree();
            p.PaddingCells = 0;
            p.Build();
            Assert.NotEmpty(p.SurfaceCells);
        }
    }
}
