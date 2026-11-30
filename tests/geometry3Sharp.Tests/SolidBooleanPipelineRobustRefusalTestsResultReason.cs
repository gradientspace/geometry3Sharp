using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// SolidBooleanInputRepair.ResultReason: the MeshRobustRepair.ResultReason of the repair that was used. An unclean solidify result
    /// (Apply() true, eg "self-intersections") is used by the pipeline; the entry names the reason, the final check reports the defects.
    /// The unclean case is reachable only through test hooks (no alpha wrap, the contour's repair skipped).
    /// </summary>
    public class SolidBooleanPipelineRobustRefusalTestsResultReason
    {
        readonly ITestOutputHelper o;
        public SolidBooleanPipelineRobustRefusalTestsResultReason(ITestOutputHelper output) { o = output; }

        const ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union;

        static DMesh3 Box(Vector3d c, double h)
        {
            var g = new TrivialBox3Generator { Box = new Box3d(c, new Vector3d(h, h, h)), NoSharedVertices = false };
            g.Generate();
            return g.MakeDMesh();
        }

        static DMesh3 OpenPlates()
        {
            DMesh3 plates = MeshRobustRepairTests.ThinPlates(6);
            plates.RemoveTriangle(3, true, false);
            return plates;
        }

        static void PlatesSetup(MeshRobustRepair x) { x.RepairF = m => new DMesh3(m); x.ExactResolve = false; x.SolidifyResolution = 16; }
        static void UncleanSetup(MeshRobustRepair x) { PlatesSetup(x); x.AlphaWrapFallback = false; }
        static void WrapFailsSetup(MeshRobustRepair x) { PlatesSetup(x); x.WrapRelativeAlpha = 0; }

        static SolidBooleanPipeline Pipe(DMesh3 input, Action<MeshRobustRepair> setup, bool skipAuto = true)
        {
            return new SolidBooleanPipeline(new DMesh3(input), Box(new Vector3d(0.5, 0.5, 0.5), 0.2), U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepairThenRobust, SkipAutoRepairForTests = skipAuto, RobustRepairSetupForTests = setup };
        }

        static List<SolidBooleanInputRepair> Entries(SolidBooleanPipeline p) => p.Report.RepairedInputs;

        static string Key(SolidBooleanPipeline p) =>
            string.Join(";", Entries(p).Select(r => r.Index + ":" + r.Method + ":" + r.TrianglesBefore + ":" + r.TrianglesAfter + ":" + r.ResultReason));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UncleanSolidify_EntryNamesTheReason_AndTheResultReportsTheDefect(bool wrapFails)
        {
            var p = MeshRobustRepairTests.WithUnrepairedContour(() => {
                var q = Pipe(OpenPlates(), wrapFails ? (Action<MeshRobustRepair>)WrapFailsSetup : UncleanSetup);
                q.Compute();
                return q;
            });
            o.WriteLine($"wrapFails={wrapFails} Status={p.Status} Kind={p.Report.ResultKind} Clean={p.Report.Clean} NotClean='{p.Report.NotCleanReason}' vol={ResultChecks.Volume(p.Result):R} {Key(p)}");
            Assert.Single(Entries(p));
            Assert.Equal("MeshRobustRepair", Entries(p)[0].Method);
            Assert.Equal("self-intersections", Entries(p)[0].ResultReason);
            Assert.Equal(SolidBooleanResultKind.SolidWithContacts, p.Report.ResultKind);
            Assert.False(p.Report.Clean);
            Assert.Equal("self-intersections", p.Report.NotCleanReason);
            Assert.Equal(0.3865972357, ResultChecks.Volume(p.Result), 6);
        }

        [Fact]
        public void CleanRobustRepair_ResultReasonIsEmpty()
        {
            var p = Pipe(OpenPlates(), PlatesSetup);
            Assert.True(p.Compute(), p.Error);
            Assert.Single(Entries(p));
            Assert.Equal("MeshRobustRepair", Entries(p)[0].Method);
            Assert.Equal("", Entries(p)[0].ResultReason);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
        }

        [Fact]
        public void MeshAutoRepair_ResultReasonIsEmpty()
        {
            DMesh3 box = Box(Vector3d.Zero, 0.5);
            box.RemoveTriangle(0, true, false);
            var p = new SolidBooleanPipeline(box, Box(new Vector3d(0.6, 0.1, 0.1), 0.3), U) { InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepair };
            Assert.True(p.Compute(), p.Error);
            Assert.Single(Entries(p));
            Assert.Equal("MeshAutoRepair", Entries(p)[0].Method);
            Assert.Equal("", Entries(p)[0].ResultReason);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
        }

        // ThickenOpenSheet: the entry of the MeshMiteredOffset path has no ResultReason
        [Fact]
        public void MeshMiteredOffset_ResultReasonIsEmpty()
        {
            var sheet = new DMesh3();
            int a = sheet.AppendVertex(new Vector3d(-0.5, -0.5, 0)), b = sheet.AppendVertex(new Vector3d(0.5, -0.5, 0));
            int c = sheet.AppendVertex(new Vector3d(0.5, 0.5, 0)), d = sheet.AppendVertex(new Vector3d(-0.5, 0.5, 0));
            sheet.AppendTriangle(a, b, c);
            sheet.AppendTriangle(a, c, d);
            var p = new SolidBooleanPipeline(Box(new Vector3d(0.3, 0, 0), 0.2), sheet, U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet, OpenSheetHalfThickness = 0.05 };
            Assert.True(p.Compute(), p.Error);
            SolidBooleanInputRepair e = Assert.Single(Entries(p));
            Assert.Equal("MeshMiteredOffset", e.Method);
            Assert.Equal("", e.ResultReason);
        }

        // one instance: the unclean setup, then (the setup changed) the clean one; the entry follows the repair of the last run
        [Fact]
        public void Reuse_ComputeTwice_FollowsTheRepairOfTheRun()
        {
            var p = Pipe(OpenPlates(), UncleanSetup);
            MeshRobustRepairTests.WithUnrepairedContour(() => p.Compute());
            string first = Key(p);
            Assert.Equal("self-intersections", Entries(p)[0].ResultReason);
            MeshRobustRepairTests.WithUnrepairedContour(() => p.Compute());
            Assert.Equal(first, Key(p));
            Assert.Single(Entries(p));
            p.RobustRepairSetupForTests = PlatesSetup;
            Assert.True(p.Compute(), p.Error);
            Assert.Single(Entries(p));
            Assert.Equal("MeshRobustRepair", Entries(p)[0].Method);
            Assert.Equal("", Entries(p)[0].ResultReason);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        static SolidBooleanPipeline InFrame(Similarity s, Action<MeshRobustRepair> setup)
        {
            var p = new SolidBooleanPipeline(Invariance.Transformed(OpenPlates(), s), Invariance.Transformed(Box(new Vector3d(0.5, 0.5, 0.5), 0.2), s), U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepairThenRobust, SkipAutoRepairForTests = true, RobustRepairSetupForTests = setup };
            return p;
        }

        // the unclean case in every frame: the entry names the reason and the final check reports the defect; in the 2^k frames the entry and
        // the volume (divided by the scale cubed) are the same bit for bit as in the identity frame
        [Theory]
        [MemberData(nameof(Frames))]
        public void UncleanSolidify_Invariance(string frame)
        {
            Similarity s = Similarity.ByName(frame);
            SolidBooleanPipeline p = MeshRobustRepairTests.WithUnrepairedContour(() => { var q = InFrame(s, UncleanSetup); q.Compute(); return q; });
            Assert.Single(Entries(p));
            Assert.Equal("MeshRobustRepair", Entries(p)[0].Method);
            Assert.Equal("self-intersections", Entries(p)[0].ResultReason);
            Assert.False(p.Report.Clean);
            Assert.Equal("self-intersections", p.Report.NotCleanReason);
            if (s.IsExact) {
                SolidBooleanPipeline r = MeshRobustRepairTests.WithUnrepairedContour(() => { var q = InFrame(Similarity.Identity, UncleanSetup); q.Compute(); return q; });
                Assert.Equal(Key(r), Key(p));
                Assert.Equal(BitConverter.DoubleToInt64Bits(ResultChecks.Volume(r.Result)),
                    BitConverter.DoubleToInt64Bits(ResultChecks.Volume(p.Result) / (s.Scale * s.Scale * s.Scale)));
            }
        }

        // the clean case in every frame (the same plates, the contour repaired): ResultReason "", Clean; the 2^k frames as above
        [Theory]
        [MemberData(nameof(Frames))]
        public void CleanRobustRepair_Invariance(string frame)
        {
            Similarity s = Similarity.ByName(frame);
            SolidBooleanPipeline p = InFrame(s, PlatesSetup);
            Assert.True(p.Compute(), p.Error);
            Assert.Single(Entries(p));
            Assert.Equal("MeshRobustRepair", Entries(p)[0].Method);
            Assert.Equal("", Entries(p)[0].ResultReason);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
            if (s.IsExact) {
                SolidBooleanPipeline r = InFrame(Similarity.Identity, PlatesSetup);
                Assert.True(r.Compute(), r.Error);
                Assert.Equal(Key(r), Key(p));
                Assert.Equal(BitConverter.DoubleToInt64Bits(ResultChecks.Volume(r.Result)),
                    BitConverter.DoubleToInt64Bits(ResultChecks.Volume(p.Result) / (s.Scale * s.Scale * s.Scale)));
            }
        }
    }
}
