using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> #1882: the reasons of the per-part guard of the solidify and the wrap, and the bounds of MeshRobustRepairSolidifyGuard </summary>
    public class MeshRobustRepairFarPartSolidifyReasonTests
    {
        [Fact]
        public void D150_Reasons()
        {
            var rr = MeshRobustRepairFarPartSolidifyTests.Rr(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150), 128);
            Assert.False(rr.Apply());
            Assert.Equal(MeshRobustRepair.SolidifyTooCoarse, rr.SolidifyReason);
            Assert.Equal(MeshRobustRepair.SolidifyTooCoarse, rr.ResultReason);
            Assert.Equal(MeshRobustRepair.WrapTooCoarse, rr.WrapReason);
            Assert.Equal(MeshRobustRepair.ResultPaths.Solidify, rr.ResultPath);
        }

        [Fact]
        public void D30_SolidifyRefused_WrapTaken()
        {
            var rr = MeshRobustRepairFarPartSolidifyTests.Rr(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(30), 16);
            Assert.True(rr.Apply());
            Assert.Equal(MeshRobustRepair.SolidifyTooCoarse, rr.SolidifyReason);
            Assert.Equal("", rr.WrapReason);
        }

        [Fact]
        public void PlateScene17_WrapPartNotKept()
        {
            var rr = new MeshRobustRepair(MeshRobustRepairFarPartSolidifyTests.PlateScene(17)) { ExactResolve = false, SolidifyResolution = 16 };
            Assert.False(rr.Apply());
            Assert.Equal(MeshRobustRepair.WrapPartNotKept, rr.WrapReason);
        }

        [Fact]
        public void StoppedSolidify_IsJudgedAgainAfterItsPostProcess()
        {
            // the solidify stops on self-intersections (a contour left unrepaired by the test seam of DualContouring), the wrap at alpha =
            // diagonal / 10 is refused (WrapPartNotKept), so the solidify is finished after all: its finished result is judged again, the
            // 12 plates (diagonal about 2) next to a sphere of radius 1 at x = 5 span fewer than 16 cells at resolution 16
            DMesh3 m = MeshRobustRepairTests.ThinPlates(6);
            DMesh3 s = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            MeshTransforms.Translate(s, new Vector3d(5, 0, 0));
            MeshEditor.Append(m, s);
            var rr = new MeshRobustRepair(m) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 16, WrapRelativeAlpha = 10, WrapRelativeOffset = 100 };
            bool ok = MeshRobustRepairTests.WithUnrepairedContour(() => rr.Apply());
            Assert.True(rr.PhaseMilliseconds.ContainsKey("solidify.finish"));
            Assert.Equal(MeshRobustRepair.WrapPartNotKept, rr.WrapReason);
            Assert.False(ok);
            Assert.Equal(MeshRobustRepair.SolidifyTooCoarse + "; self-intersections", rr.ResultReason);
            Assert.True(rr.UsedSolidify);
        }

        [Fact]
        public void MinVolumeIoUZero_TurnsTheGuardOff()
        {
            // the guard is one of the checks against the input: off with them (the blob of master)
            var rr = MeshRobustRepairFarPartSolidifyTests.Rr(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150), 128);
            rr.MinVolumeIoU = 0;
            Assert.True(rr.Apply());
            Assert.Equal("", rr.SolidifyReason);
            Assert.Equal(30, rr.Mesh.TriangleCount);
        }

        // two unit cubes (volume 1 each) 100 apart; the result: the same with the second scaled about its centre by f
        static DMesh3 Cubes(double f, double second = 100)
        {
            DMesh3 m = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            new MeshEditor(m).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(second, 0, 0), 0.5 * f));
            return m;
        }

        [Fact]
        public void Parts_TwoSeparableParts_VolumesAndDiagonals()
        {
            var parts = MeshRobustRepairSolidifyGuard.Parts(Cubes(1));
            Assert.Equal(2, parts.Count);
            foreach (var p in parts) {
                Assert.Equal(1.0, p.Volume, 12);
                Assert.Equal(Math.Sqrt(3), p.Diagonal, 12);
                Assert.Equal(12, p.Triangles);
            }
            // one component, or touching boxes: one part, nothing to judge
            Assert.Null(MeshRobustRepairSolidifyGuard.Parts(MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5)));
            Assert.Null(MeshRobustRepairSolidifyGuard.Parts(Cubes(1, 1.0)));
        }

        [Theory]
        // the volume bound, 25 %: f^3 = 1.2 and 0.8 kept, 1.3 and 0.7 refused
        [InlineData(1.2, false)]
        [InlineData(0.8, false)]
        [InlineData(1.3, true)]
        [InlineData(0.7, true)]
        public void TooCoarse_VolumeBound(double volumeFactor, bool refused)
        {
            var parts = MeshRobustRepairSolidifyGuard.Parts(Cubes(1));
            DMesh3 result = Cubes(Math.Pow(volumeFactor, 1.0 / 3));
            // a cell of 1: the cubes (diagonal 1.73) span fewer than 16 cells, both judged
            Assert.Equal(refused, MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, 1));
        }

        [Fact]
        public void TooCoarse_ResolvedPartsAreNotJudged()
        {
            var parts = MeshRobustRepairSolidifyGuard.Parts(Cubes(1));
            DMesh3 result = Cubes(Math.Pow(2, 1.0 / 3));
            // diagonal 1.73 against 16 cells: judged at a cell of 0.11, not at 0.1
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, 0.11));
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, 0.1));
        }

        [Fact]
        public void TooCoarse_MergedParts_Refused()
        {
            var parts = MeshRobustRepairSolidifyGuard.Parts(Cubes(1));
            // one box over both cubes: one component meets both parts
            DMesh3 blob = MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(50, 0, 0), 50.5);
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, blob, 1));
        }

        [Fact]
        public void TooCoarse_LostPartIsLeftToTheLostPartCheck_AndBadCellsAreNotJudged()
        {
            var parts = MeshRobustRepairSolidifyGuard.Parts(Cubes(1));
            DMesh3 onlyFirst = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, onlyFirst, 1));
            DMesh3 result = Cubes(2);
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, double.NaN));
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, 0));
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, double.PositiveInfinity));
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(null, result, 1));
        }

        [Fact]
        public void TooCoarse_SameDecisionAt2PowKScales()
        {
            foreach (int k in new[] { -40, -10, 10, 40 }) {
                double s = Math.Pow(2, k);
                Func<DMesh3, DMesh3> sc = m => { var c = new DMesh3(m); MeshTransforms.Scale(c, s); return c; };
                var parts = MeshRobustRepairSolidifyGuard.Parts(sc(Cubes(1)));
                Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, sc(Cubes(Math.Pow(1.3, 1.0 / 3))), s));
                Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, sc(Cubes(Math.Pow(1.2, 1.0 / 3))), s));
            }
        }
    }
}
