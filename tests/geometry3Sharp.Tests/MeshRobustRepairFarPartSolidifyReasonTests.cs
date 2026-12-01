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
            // (the repair of the behaviour test, computed once)
            var (ok, rr) = MeshRobustRepairFarPartSolidifyTests.Plate17.Value;
            Assert.False(ok);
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
            var rr = new MeshRobustRepair(m) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = 16, WrapRelativeAlpha = 10, WrapRelativeOffset = 100, NoClusterRepair = true };
            bool ok = MeshRobustRepairTests.WithUnrepairedContour(() => rr.Apply());
            Assert.True(rr.PhaseMilliseconds.ContainsKey("solidify.finish"));
            Assert.Equal(MeshRobustRepair.WrapPartNotKept, rr.WrapReason);
            Assert.False(ok);
            Assert.Equal(MeshRobustRepair.SolidifyTooCoarse + "; self-intersections", rr.ResultReason);
            Assert.True(rr.UsedSolidify);
        }

        [Fact]
        public void GuardCell_IsTheCoarseCell_WithLocalRefinement()
        {
            // with local refinement only the cells around thin walls and gaps have UsedCellSize; a far part lies in unrefined cells, RefineFactor times
            // larger (a solidify that refines, eg ThinPlates(6) at resolution 48 or 64 with RefineFactor 4, costs 3 to 7 s: the fields are set here)
            var s = new MeshWindingNumberSolidify(new DMesh3()) { UsedCellSize = 0.25, RefineFactor = 4 };
            Assert.Equal(1.0, MeshRobustRepair.guard_cell(s));
            s.RefineFactor = 1;
            Assert.Equal(0.25, MeshRobustRepair.guard_cell(s));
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

        static MeshRobustRepairSolidifyGuard.Input P(DMesh3 m) { string skipped; return MeshRobustRepairSolidifyGuard.Parts(m, out skipped); }

        [Fact]
        public void Parts_TwoSeparableParts_VolumesAndDiagonals()
        {
            var parts = P(Cubes(1)).Parts;
            Assert.Equal(2, parts.Count);
            foreach (var p in parts) {
                Assert.Equal(0.0, p.Spread);
                Assert.Equal(1.0, p.Volume, 12);
                Assert.Equal(Math.Sqrt(3), p.Diagonal, 12);
                Assert.Equal(12, p.Triangles);
            }
            // one component, or touching boxes: one part, nothing to judge
            Assert.Null(P(MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5)));
            Assert.Null(P(Cubes(1, 1.0)));
        }

        [Theory]
        // the volume bound, 25 %: f^3 = 1.2 and 0.8 kept, 1.3 and 0.7 refused
        [InlineData(1.2, false)]
        [InlineData(0.8, false)]
        [InlineData(1.3, true)]
        [InlineData(0.7, true)]
        public void TooCoarse_VolumeBound(double volumeFactor, bool refused)
        {
            var parts = P(Cubes(1));
            DMesh3 result = Cubes(Math.Pow(volumeFactor, 1.0 / 3));
            // a cell of 1: the cubes (diagonal 1.73) span fewer than 16 cells, both judged
            Assert.Equal(refused, MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, 1));
        }

        [Fact]
        public void Parts_OpenPartVolume_ToleranceWidenedByTheSpreadOfItsClosure()
        {
            // a sphere without one triangle: the cone closure moves the volume by little; a hemisphere bowl: by more than its volume; a closed cube: 0
            var sphere = P(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(10)).Parts;
            var bowl = P(MeshRobustRepairFarPartSolidifyTests.BowlAndCube()).Parts;
            Assert.InRange(sphere[0].Spread, 1e-6, 0.02 * sphere[0].Volume);
            Assert.True(bowl[0].Spread > bowl[0].Volume);
            Assert.Equal(0.0, sphere[1].Spread);
            Assert.Equal(0.0, bowl[1].Spread);
            // the bowl's solidified half ball (2.09 against its cone-closed 1.59) is within the widened tolerance, a blob of twice that is not
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(P(MeshRobustRepairFarPartSolidifyTests.BowlAndCube()), HalfBallAndCube(1), 1));
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(P(MeshRobustRepairFarPartSolidifyTests.BowlAndCube()), HalfBallAndCube(1.6), 1));
        }

        [Fact]
        public void OpenPart_ToleranceFactorAndSpread_Pinned()
        {
            // the bowl (cone-closed volume own, spread S) against closed half balls of radius r: the tolerance is 0.25 own + S. Each r is chosen so
            // that |v - own| lies between this tolerance and the one of a mutated factor or spread (asserted first)
            var parts = P(MeshRobustRepairFarPartSolidifyTests.BowlAndCube());
            double own = parts.Parts[0].Volume, S = parts.Parts[0].Spread;
            Func<double, double> diff = r => Math.Abs(ResultChecks.Volume(HalfBall(r)) - own);
            // r = 1.22: kept with S, refused with S / 2
            Assert.InRange(diff(1.22), 0.25 * own + 0.5 * S + 0.1, 0.25 * own + S - 0.1);
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, HalfBallAndCube(1.22), 1));
            // r = 1.38: refused with S, kept with 2 S
            Assert.InRange(diff(1.38), 0.25 * own + S + 0.1, 0.25 * own + 2 * S - 0.1);
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, HalfBallAndCube(1.38), 1));
            // the factor: a closed unit cube against cubes of 1.4 and 1.15 times its volume (S = 0): refused with 25 % (and 10 %), kept with 50 %;
            // kept with 25 %, refused with 10 %
            var cubes = P(Cubes(1));
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(cubes, Cubes(Math.Pow(1.4, 1.0 / 3)), 1));
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(cubes, Cubes(Math.Pow(1.15, 1.0 / 3)), 1));
        }

        // a closed half ball of radius r (the bowl closed by its disc) and the unit cube at x = 10
        static double SixVolumeAbout(DMesh3 m, Vector3d o)
        {
            double v = 0;
            foreach (int t in m.TriangleIndices()) {
                Index3i tv = m.GetTriangle(t);
                Vector3d a = m.GetVertex(tv.a) - o, b = m.GetVertex(tv.b) - o, c = m.GetVertex(tv.c) - o;
                v += a.Dot(b.Cross(c));
            }
            return v;
        }

        static DMesh3 HalfBall(double r)
        {
            DMesh3 m = HalfBallAndCube(r);
            MeshEditor.RemoveTriangles(m, m.TriangleIndices().Where(t => m.GetTriCentroid(t).x > 5).ToList());
            return m;
        }

        static DMesh3 HalfBallAndCube(double r)
        {
            DMesh3 m = MeshRobustRepairFarPartSolidifyTests.BowlAndCube();
            MeshEditor.RemoveTriangles(m, m.TriangleIndices().Where(t => m.GetTriCentroid(t).x > 5).ToList());
            new MeshEditor(m).AddTriangleFan_OrderedVertexLoop(m.AppendVertex(Vector3d.Zero), new MeshBoundaryLoops(m).Loops[0].Vertices);
            MeshTransforms.Scale(m, r);
            Assert.True(m.IsClosed());
            // consistently oriented outward: the same volume about two points, close to (2/3) pi r^3
            Assert.Equal(SixVolumeAbout(m, Vector3d.Zero), SixVolumeAbout(m, new Vector3d(0.3, -0.2, 0.7)), 9);
            Assert.InRange(SixVolumeAbout(m, Vector3d.Zero) / 6, 0.95 * 2 * Math.PI / 3 * r * r * r, 2 * Math.PI / 3 * r * r * r);
            new MeshEditor(m).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(10, 0, 0), 0.5));
            return m;
        }

        [Fact]
        public void Parts_AboveMaxComponents_Skipped()
        {
            DMesh3 m = new DMesh3();
            for (int i = 0; i <= MeshRobustRepairSolidifyGuard.MaxComponents; ++i)
                MeshEditor.Append(m, new TrivialBox3Generator { Box = new Box3d(new Vector3d(3 * i, 0, 0), new Vector3d(0.5, 0.5, 0.5)), NoSharedVertices = false }.Generate().MakeDMesh());
            string skipped;
            Assert.Null(MeshRobustRepairSolidifyGuard.Parts(m, out skipped));
            Assert.Equal("too many components", skipped);
            Assert.NotNull(MeshRobustRepairSolidifyGuard.Parts(Cubes(1), out skipped));
            Assert.Equal("", skipped);
        }

        [Fact]
        public void PartGuardSkipped_Reported()
        {
            var rr = MeshRobustRepairFarPartSolidifyTests.Rr(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150), 128);
            rr.Apply();
            Assert.Equal("", rr.PartGuardSkipped);
            rr = MeshRobustRepairFarPartSolidifyTests.Rr(MeshRobustRepairFarPartSolidifyTests.SphereAndCube(150), 128);
            rr.MinVolumeIoU = 0;
            rr.Apply();
            Assert.Equal("no volume checks", rr.PartGuardSkipped);
        }

        [Fact]
        public void TooCoarse_ResolvedPartsAreNotJudged()
        {
            var parts = P(Cubes(1));
            DMesh3 result = Cubes(Math.Pow(1.5, 1.0 / 3));
            // diagonal 1.73 against 16 cells: judged at a cell of 0.11, not at 0.1 (the second cube 1.5 times its volume, its corners within 2 cells)
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, 0.11));
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, result, 0.1));
        }

        [Fact]
        public void TooCoarse_MergedParts_Refused()
        {
            var parts = P(Cubes(1));
            // one bar from the first cube to the second: one component with surface at both parts
            DMesh3 blob = new TrivialBox3Generator { Box = new Box3d(new Vector3d(50, 0, 0), new Vector3d(50.5, 0.5, 0.5)), NoSharedVertices = false }.Generate().MakeDMesh();
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, blob, 1));
            // the same bar 3 cells away from both (y + 4): its vertices are within reach of no part, so it is no merge (nor a part's result)
            MeshTransforms.Translate(blob, new Vector3d(0, 4, 0));
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, blob, 1));
            blob = new TrivialBox3Generator { Box = new Box3d(new Vector3d(50, 0, 0), new Vector3d(50.5, 0.5, 0.5)), NoSharedVertices = false }.Generate().MakeDMesh();
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, blob, 1));
        }

        [Fact]
        public void TooCoarse_MergedParts_RefusedAlsoWhereTheVolumeIsKept()
        {
            // a unit cube and a small cube (half size 0.23) at x = 2; the result one slab from the first to the second (volume 1.13, within 25 % of
            // the first, which most of its vertices tie to): only the merge rule refuses it
            DMesh3 m = MeshRobustRepairCoarseWrapGuardTests.Box(Vector3d.Zero, 0.5);
            new MeshEditor(m).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(2, 0, 0), 0.23));
            var parts = P(m);
            DMesh3 slab = new TrivialBox3Generator { Box = new Box3d(new Vector3d(0.875, 0, 0), new Vector3d(1.375, 0.32, 0.32)), NoSharedVertices = false }.Generate().MakeDMesh();
            Assert.InRange(ResultChecks.Volume(slab), 1.0, 1.25);
            Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, slab, 1));
            // the two cubes as they are: kept
            Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, new DMesh3(m), 1));
        }

        [Fact]
        public void TooCoarse_LostPartIsLeftToTheLostPartCheck_AndBadCellsAreNotJudged()
        {
            var parts = P(Cubes(1));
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
                var parts = P(sc(Cubes(1)));
                Assert.True(MeshRobustRepairSolidifyGuard.TooCoarse(parts, sc(Cubes(Math.Pow(1.3, 1.0 / 3))), s));
                Assert.False(MeshRobustRepairSolidifyGuard.TooCoarse(parts, sc(Cubes(Math.Pow(1.2, 1.0 / 3))), s));
            }
        }
    }
}
