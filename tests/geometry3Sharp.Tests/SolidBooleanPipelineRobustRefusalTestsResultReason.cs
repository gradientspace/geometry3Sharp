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
        }

        [Fact]
        public void Reuse_ComputeTwice_SameEntries()
        {
            var p = MeshRobustRepairTests.WithUnrepairedContour(() => {
                var q = Pipe(OpenPlates(), UncleanSetup);
                q.Compute();
                return q;
            });
            string first = Key(p);
            MeshRobustRepairTests.WithUnrepairedContour(() => p.Compute());
            Assert.Equal(first, Key(p));
            Assert.Single(Entries(p));
            Assert.Equal("self-intersections", Entries(p)[0].ResultReason);
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        // the clean robust case (an open bowl, cheap settings) in every frame: Method and ResultReason do not depend on the frame
        [Theory]
        [MemberData(nameof(Frames))]
        public void CleanRobustRepair_Invariance(string frame)
        {
            Similarity s = Similarity.ByName(frame);
            DMesh3 bowl = Invariance.Transformed(RobustRepairHollowWrapTests.Bowl(8, 0.1), s);
            DMesh3 other = Invariance.Transformed(Box(new Vector3d(0.2, 0, -0.3), 0.3), s);
            var p = new SolidBooleanPipeline(bowl, other, U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepairThenRobust, SkipAutoRepairForTests = true,
                RobustRepairSetupForTests = r => { r.SolidifyResolution = 80; r.SimplifyAlphaWrap = false; r.WrapRelativeAlpha = 50; r.WrapRelativeOffset = 500; } };
            Assert.True(p.Compute(), p.Error);
            Assert.Single(Entries(p));
            Assert.Equal("MeshRobustRepair", Entries(p)[0].Method);
            Assert.Equal("", Entries(p)[0].ResultReason);
        }
    }
}
