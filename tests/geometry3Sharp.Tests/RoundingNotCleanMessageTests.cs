using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using g3;
using Xunit;
using Xunit.Abstractions;
using Ops = g3.ExactMeshBoolean.Operations;
using Reasons = g3.MeshRoundingRepair.RemovalReasons;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1805: the text of a RoundingNotClean error names what blocked the rounding. Where nothing but removed components that their
    /// coordinates resolve (RemovedResolvable, #1216) remains, its head names the first of them (reason, triangles, thickness, the
    /// centre of its box) and RemainingDefectAt is that centre (before: the text ended with the count and said "eg at 0 0 0", the
    /// default). Where a defect remains, the text is as before; where no location is known, it claims none.
    /// </summary>
    public class RoundingNotCleanMessageTests
    {
        readonly ITestOutputHelper o;
        public RoundingNotCleanMessageTests(ITestOutputHelper output) { o = output; }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static DMesh3 Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var m = new DMesh3();
            var x = new[] { x0, x1 }; var y = new[] { y0, y1 }; var z = new[] { z0, z1 };
            for (int i = 0; i < 8; i++) m.AppendVertex(new Vector3d(x[i & 1], y[(i >> 1) & 1], z[(i >> 2) & 1]));
            int[] f = { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 };
            for (int i = 0; i < f.Length; i += 3) m.AppendTriangle(f[i], f[i + 1], f[i + 2]);
            return m;
        }

        // the audit's case of MeshRoundingRepairTestsThinSolids: the box [0,1024]^3 united with a cube of edge 2^-10 beside it; the
        // repair mangles the cube and removes it as VolumeChanged, a component that the coordinates resolve (not clean)
        static readonly double Edge = Math.Pow(2, -10);

        static DMesh3 Big() => Box(0, 0, 0, 1024, 1024, 1024);
        static DMesh3 Cube(double x, double y, double z) => Box(x, y, z, x + Edge, y + Edge, z + Edge);

        static ExactMeshBoolean Strict(DMesh3 a, DMesh3 b, Similarity sim = null)
        {
            if (sim != null) { a = Invariance.Transformed(a, sim); b = Invariance.Transformed(b, sim); }
            var op = new ExactMeshBoolean(new DMesh3(a), new DMesh3(b), Ops.Union) { StrictRounding = true };
            op.Compute();
            return op;
        }

        static MeshRoundingRepair.RemovedComponentInfo FirstResolvable(MeshRoundingRepair r) => r.RemovedComponentInfos.First(i => i.Resolvable);

        static string Head(MeshRoundingRepair.RemovedComponentInfo info)
        {
            Vector3d c = info.Bounds.Center;
            return string.Format(Inv, "({0}, {1} triangles, thickness {2:G3}) at {3:R} {4:R} {5:R}", info.Reason, info.Triangles, info.Thickness, c.x, c.y, c.z);
        }

        // the text that master printed for a defect left: the counts, the place, the rest
        static string OldText(MeshRoundingRepair r)
        {
            return string.Format(Inv,
                "rounding not clean within the bound {0:G3}: {1} intersecting pairs, {2} degenerate triangles, {7} contacts made by the rounding left, eg at {3:R} {4:R} {5:R}; the smallest edit rejected by the bound needed {6:G3}; {8} components kept that the bound took as thin (scale disparity); {10} components removed that their coordinates resolve (still defective, or changed by the repair){9}",
                new object[] { r.MaxLength, r.RemainingIntersections, r.RemainingDegenerate, r.RemainingDefectAt.x, r.RemainingDefectAt.y, r.RemainingDefectAt.z, r.SmallestRejectedDrift, r.RemainingFalseContacts, r.ScaleDisparity,
                    (r.ScaleNotFinite ? "; the scale is not finite (a diagonal overflows), every edit rejected" : "") + (r.OutsideRange ? "; the coordinates are outside the supported range (2^-200 .. 2^200), the rounding did not run" : "") + (r.EvaluationLimitReached ? "; the repair stopped at its effort limit: the smallest rejected edit is the smallest of those proposed before it" : ""), r.RemovedResolvable });
        }

        static void AssertNamesTheComponent(ExactMeshBoolean op, int resolvable)
        {
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, op.Status);
            MeshRoundingRepair r = op.Rounding;
            Assert.Equal(resolvable, r.RemovedResolvable);
            Assert.Equal(0, r.RemainingIntersections + r.RemainingDegenerate + r.RemainingFalseContacts + r.ScaleDisparity);
            var first = FirstResolvable(r);
            Vector3d centre = first.Bounds.Center;
            // the head names the first of them; the location is the centre of its box, which lies in it
            string head = resolvable == 1 ? "1 resolvable component removed " + Head(first) + ": 0 intersecting pairs"
                : resolvable + " resolvable components removed, the first " + Head(first) + ": 0 intersecting pairs";
            Assert.Contains("within the bound " + r.MaxLength.ToString("G3", Inv) + ": " + head, op.Error);
            Assert.True(first.Bounds.Contains(centre));
            Assert.NotEqual(Vector3d.Zero, centre);
            Assert.Equal(centre, r.RemainingDefectAt);
            Assert.True(r.RemainingDefectLocated);
            // (no information lost: the counts follow, with the place of the defect)
            Assert.Contains(string.Format(Inv, "contacts made by the rounding left, eg at {0:R} {1:R} {2:R}; the smallest edit", centre.x, centre.y, centre.z), op.Error);
            Assert.EndsWith(r.RemovedResolvable + " components removed that their coordinates resolve (still defective, or changed by the repair)", op.Error);
        }

        /// <summary>
        /// the audit's case: a cube of 2^-10 beside a box, removed as VolumeChanged and nothing else left. The head names it (before:
        /// "0 intersecting pairs, 0 degenerate triangles, 0 contacts made by the rounding left, eg at 0 0 0" and the cause last)
        /// </summary>
        [Fact]
        public void RemovedResolvable_IsNamedInTheHead_AndLocated()
        {
            ExactMeshBoolean op = Strict(Big(), Cube(1100, 0, 0));
            AssertNamesTheComponent(op, 1);
            MeshRoundingRepair.RemovedComponentInfo info = Assert.Single(op.Rounding.RemovedComponentInfos);
            Assert.Equal(Reasons.VolumeChanged, info.Reason);
            Assert.StartsWith("rounding not clean within the bound ", op.Error);
            Assert.Contains("1 resolvable component removed (VolumeChanged, " + info.Triangles + " triangles, thickness ", op.Error);
            Assert.DoesNotContain("eg at 0 0 0", op.Error);
            // the cube is the component: its box is near it
            Assert.InRange(op.Rounding.RemainingDefectAt.x, 1100 - 1, 1101);
            Assert.InRange(op.Rounding.RemainingDefectAt.y, -1, 1);
        }

        /// <summary> two such cubes: the first removed is named and located, not the last (the count says two) </summary>
        [Fact]
        public void TwoRemovedComponents_TheFirstIsNamed()
        {
            var op = new ExactMeshBoolean(new List<DMesh3> { Big(), Cube(1100, 0, 0), Cube(1200, 500, 500) }, Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            AssertNamesTheComponent(op, 2);
            var infos = op.Rounding.RemovedComponentInfos;
            Assert.Equal(2, infos.Count);
            Assert.NotEqual(infos[0].Bounds.Center, infos[1].Bounds.Center);
            Assert.Equal(infos[0].Bounds.Center, op.Rounding.RemainingDefectAt);
            Vector3d last = infos[1].Bounds.Center;
            Assert.DoesNotContain(string.Format(Inv, "at {0:R} {1:R} {2:R}", last.x, last.y, last.z), op.Error);
        }

        /// <summary>
        /// in every frame of Similarity.All() the verdict is the same and the head names the component (reason, triangles); the
        /// location is the centre of its box, and in the frames of a power of two it is the scaled location of the first, bit for bit
        /// </summary>
        [Fact]
        public void EveryFrame_NamesTheComponent_AndPowersOfTwoScaleTheLocation()
        {
            ExactMeshBoolean op0 = Strict(Big(), Cube(1100, 0, 0));
            AssertNamesTheComponent(op0, 1);
            Vector3d at0 = op0.Rounding.RemainingDefectAt;
            var info0 = FirstResolvable(op0.Rounding);
            int exact = 0;
            foreach (Similarity sim in Similarity.All()) {
                ExactMeshBoolean op = Strict(Big(), Cube(1100, 0, 0), sim);
                AssertNamesTheComponent(op, 1);
                var info = FirstResolvable(op.Rounding);
                Assert.Equal(info0.Reason, info.Reason);
                Assert.Equal(info0.Triangles, info.Triangles);
                if (sim.IsExact) {
                    exact++;
                    Assert.Equal(sim.Apply(at0), op.Rounding.RemainingDefectAt);
                    Assert.Equal(sim.Scale * info0.Thickness, info.Thickness);
                }
                else
                    Assert.True(sim.Inverse(op.Rounding.RemainingDefectAt).Distance(new Vector3d(1100, 0, 0)) < 0.1, sim.Name);   // (at the cube, as the repair edits differ by frame)
            }
            Assert.True(exact >= 3);
        }

        /// <summary> the same instance twice: the second run gives the same text and place </summary>
        [Fact]
        public void ReusedInstance_SameText()
        {
            var op = new ExactMeshBoolean(new List<DMesh3> { Big(), Cube(1100, 0, 0) }, Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            string first = op.Error;
            Vector3d at = op.Rounding.RemainingDefectAt;
            Assert.False(op.Compute());
            Assert.Equal(first, op.Error);
            Assert.Equal(at, op.Rounding.RemainingDefectAt);
        }

        /// <summary>
        /// a defect that remains (a UTM case that the bound cannot repair, SafeRoundingBoundTests): the text is the one of before, with
        /// the same place, and no head
        /// </summary>
        [Fact]
        public void RemainingDefect_TextIsAsBefore()
        {
            var (name, mesh) = SafeRoundingBoundTests.UtmCases().First(c => c.name == "Cluster k30 count 4 seed 0");
            var op = new ExactMeshBoolean(new DMesh3(mesh), new DMesh3(), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute(), name);
            MeshRoundingRepair r = op.Rounding;
            Assert.True(r.RemainingIntersections + r.RemainingDegenerate > 0, op.Error);
            Assert.Equal(0, r.RemovedResolvable);
            Assert.Equal(OldText(r), op.Error);
            Assert.DoesNotContain("resolvable component", op.Error);
            Assert.NotEqual(Vector3d.Zero, r.RemainingDefectAt);
        }

        // a sphere and a cube of edge 1e-3 with a needle (ExactBooleanScaleDisparityTests): with the bound at 1e-2 of the diagonal the cube
        // is thin by the bound but holds real volume for its area, so it is kept and counted as ScaleDisparity
        static DMesh3 NeedleCube(double x)
        {
            DMesh3 cube = new TrivialBox3Generator() { Box = new Box3d(new Vector3d(x, 0, 0), 0.5e-3 * Vector3d.One) }.Generate().MakeDMesh();
            int eid = cube.EdgeIndices().First();
            Index2i ev = cube.GetEdgeV(eid);
            Vector3d p = cube.GetVertex(ev.a), q = cube.GetVertex(ev.b);
            Assert.Equal(MeshResult.Ok, cube.SplitEdge(eid, out DMesh3.EdgeSplitInfo split));
            cube.SetVertex(split.vNew, p + 1e-12 * (q - p).Normalized);
            return cube;
        }

        static DMesh3 Sphere() => new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 10 }.Generate().MakeDMesh();

        /// <summary>
        /// the components kept as thin by the bound (ScaleDisparity) were located at 0 0 0 as well: the first of them gives the place (the
        /// centre of its box), as a removed one does. The text says "eg at 3 0 0" for the cube at x = 3 (before: "eg at 0 0 0")
        /// </summary>
        [Fact]
        public void ScaleDisparity_IsLocatedAtTheFirstKeptComponent()
        {
            var op = new ExactMeshBoolean(Sphere(), NeedleCube(3), Ops.Union) { StrictRounding = true, RoundingMaxDisplacement = 0.01 };
            Assert.False(op.Compute());
            MeshRoundingRepair r = op.Rounding;
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, op.Status);
            Assert.Equal(1, r.ScaleDisparity);
            Assert.Equal(0, r.RemovedResolvable + r.RemainingIntersections + r.RemainingDegenerate + r.RemainingFalseContacts);
            Assert.True(r.RemainingDefectLocated);
            Assert.InRange(r.RemainingDefectAt.x, 3 - 1e-3, 3 + 1e-3);
            Assert.InRange(r.RemainingDefectAt.y, -1e-3, 1e-3);
            Assert.InRange(r.RemainingDefectAt.z, -1e-3, 1e-3);
            Assert.Contains("1 components kept that the bound took as thin (scale disparity)", op.Error);
            Assert.Contains(string.Format(Inv, "left, eg at {0:R} {1:R} {2:R};", r.RemainingDefectAt.x, r.RemainingDefectAt.y, r.RemainingDefectAt.z), op.Error);
            // (the head is for the removed components only)
            Assert.DoesNotContain("resolvable component", op.Error);
            // and in the frames of a power of two the place scales exactly
            foreach (Similarity sim in Similarity.All().Where(x => x.IsExact)) {
                var m = new ExactMeshBoolean(Invariance.Transformed(Sphere(), sim), Invariance.Transformed(NeedleCube(3), sim), Ops.Union) { StrictRounding = true, RoundingMaxDisplacement = 0.01 };
                Assert.False(m.Compute());
                Assert.Equal(1, m.Rounding.ScaleDisparity);
                Assert.Equal(sim.Apply(r.RemainingDefectAt), m.Rounding.RemainingDefectAt);
            }
        }

        /// <summary>
        /// where nothing is located (coordinates outside the supported range: the rounding did not run), the text claims no place
        /// (before: "eg at 0 0 0")
        /// </summary>
        [Fact]
        public void NoLocation_ClaimsNone()
        {
            var op = new ExactMeshBoolean(Box(0, 0, 0, 1e80, 1e80, 1e80), Box(5e79, 5e79, 5e79, 2e80, 2e80, 2e80), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, op.Status);
            Assert.True(op.Rounding.OutsideRange);
            Assert.False(op.Rounding.RemainingDefectLocated);
            Assert.Equal(Vector3d.Zero, op.Rounding.RemainingDefectAt);
            Assert.DoesNotContain("eg at", op.Error);
            Assert.Contains("0 contacts made by the rounding left; the smallest edit", op.Error);
            Assert.DoesNotContain("resolvable component", op.Error);
        }

        /// <summary>
        /// the same where the whole result is a thin solid and nothing is removed (KeepWhenEmptied: every component stays, counted as
        /// ScaleDisparity): a slab with a needle, 1e-7 thick, united with nothing; the place is the centre of its box
        /// </summary>
        [Fact]
        public void KeptWhenEmptied_IsLocatedAtTheKeptComponent()
        {
            DMesh3 slab = Box(10, 20, 30, 11, 21, 30 + 1e-7);
            int eid = slab.EdgeIndices().First();
            Index2i ev = slab.GetEdgeV(eid);
            Vector3d p = slab.GetVertex(ev.a), q = slab.GetVertex(ev.b);
            Assert.Equal(MeshResult.Ok, slab.SplitEdge(eid, out DMesh3.EdgeSplitInfo split));
            slab.SetVertex(split.vNew, p + 1e-12 * (q - p).Normalized);
            var op = new ExactMeshBoolean(slab, new DMesh3(), Ops.Union) { StrictRounding = true };
            Assert.False(op.Compute());
            MeshRoundingRepair r = op.Rounding;
            Assert.Equal(1, r.KeptWhenEmptied);
            Assert.Equal(1, r.ScaleDisparity);
            Assert.True(r.RemainingDefectLocated);
            Assert.Equal(new Vector3d(10.5, 20.5, 30 + 0.5e-7), r.RemainingDefectAt);
            Assert.Contains("1 components kept that the bound took as thin (scale disparity)", op.Error);
            Assert.Contains("eg at 10.5 20.5 30.00000005;", op.Error);
        }
    }
}
