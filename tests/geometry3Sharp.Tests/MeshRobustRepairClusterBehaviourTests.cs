using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1930, the behaviour only (no member that is new with the per-cluster repair, so these run against the base library in CI; the reporting
    /// is tested in MeshRobustRepairClusterRepairTests): scenes of parts far apart that the repair as a whole refuses are repaired part by part.
    /// </summary>
    public class MeshRobustRepairClusterBehaviourTests
    {
        static void AssertClean(DMesh3 mesh)
        {
            ResultChecks.AssertClosed(mesh);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(mesh));
            Assert.All(MeshConnectedComponents.Separate(mesh), c => Assert.True(ResultChecks.Volume(c) > 0));
        }

        [Fact]
        public void PlateScene_2Parts_Repaired_AsThePartsAlone()
        {
            // master: refused, WrapTooCoarse (the solidify of the whole scene fails, its wrap is too coarse)
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.PlateScene(2)) { ExactResolve = false, SolidifyResolution = 16 };
            Assert.True(rr.Apply());
            Assert.Equal("", rr.ResultReason);
            AssertClean(rr.Mesh);
            var alone = new DMesh3();
            for (int p = 0; p < 2; ++p) {
                var a = new MeshRobustRepair(new DMesh3(MeshRobustRepairFarPartSolidifyTests.PlatePart(100 + p, new Vector3d(40 * p, 0, 0)), true)) { ExactResolve = false, SolidifyResolution = 16 };
                Assert.True(a.Apply());
                MeshEditor.Append(alone, a.Mesh);
            }
            Assert.Equal("", Invariance.GeometricDifference(alone, rr.Mesh));
        }

        [Fact]
        public void SphereAndFarCube_D150_Repaired()
        {
            // #1882's scene: master a blob (Apply() true, the sphere 6.35 against 4.15), #1987 refused it; now each part at its own resolution
            // (resolution 32: cheaper; the whole scene's solidify is a blob at any resolution here, each part's is the part)
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150)) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 32 };
            Assert.True(rr.Apply());
            Assert.Equal("", rr.ResultReason);
            AssertClean(rr.Mesh);
            double[] vols = MeshConnectedComponents.Separate(rr.Mesh).Select(ResultChecks.Volume).OrderBy(v => v).ToArray();
            Assert.Equal(2, vols.Length);
            Assert.Equal(1.0, vols[0], 9);
            Assert.InRange(vols[1], 0.95 * 4.1515, 1.05 * 4.1515);
        }
    }
}
