using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1813: the bounds of the internal far-part test of the WrapTooCoarse guard (several_parts, far_apart_parts). A file of its own: these helpers
    /// are new, so this file does not compile against a library without them, while the behaviour tests in MeshRobustRepairCoarseWrapGuardTests do
    /// (CI runs the new tests against the base library and needs them to compile there).
    /// </summary>
    public class MeshRobustRepairCoarseWrapGuardBoundTests
    {
        [Fact]
        public void SeveralParts_BoundsAreTwoAndSixtyFour()
        {
            Func<int, DMesh3> parts = n => {
                DMesh3 m = new DMesh3();
                for (int i = 0; i < n; ++i)
                    new MeshEditor(m).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(3 * i, 0, 0), 0.5));
                return m;
            };
            Assert.False(MeshRobustRepair.several_parts(parts(1)));
            Assert.True(MeshRobustRepair.several_parts(parts(2)));
            Assert.True(MeshRobustRepair.several_parts(parts(64)));
            Assert.False(MeshRobustRepair.several_parts(parts(65)));
        }

        [Fact]
        public void FarApartParts_BoundIsStrictlyAbove13()
        {
            // the comparison is ratio > 13: a hair below 13 is not far apart, a hair above is
            Assert.False(MeshRobustRepair.far_apart_parts(MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5)));      // one part
            // 65 parts (a soup of pieces, not parts) far apart: not guarded; 64 are
            Func<int, DMesh3> row = n => {
                DMesh3 m = new DMesh3();
                for (int i = 0; i < n; ++i)
                    new MeshEditor(m).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(100 * i, 0, 0), 0.5));
                return m;
            };
            Assert.True(MeshRobustRepair.far_apart_parts(row(64)));
            Assert.False(MeshRobustRepair.far_apart_parts(row(65)));
            Assert.True(MeshRobustRepair.far_apart_parts(MeshRobustRepairCoarseWrapGuardTests.SphereAndCube(13.1)));
            Assert.False(MeshRobustRepair.far_apart_parts(MeshRobustRepairCoarseWrapGuardTests.SphereAndCube(12.9)));
            Assert.True(MeshRobustRepair.far_apart_parts(MeshRobustRepairCoarseWrapGuardTests.SphereAndCube(13.000001)));
            Assert.False(MeshRobustRepair.far_apart_parts(MeshRobustRepairCoarseWrapGuardTests.SphereAndCube(12.999999)));
        }
    }
}
