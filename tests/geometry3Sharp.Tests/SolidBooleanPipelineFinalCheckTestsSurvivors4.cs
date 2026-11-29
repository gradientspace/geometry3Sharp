using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using g3;
using gs;
using geometry3Sharp.Tests.SheetExt;
using Xunit;
using Roles = System.Collections.Generic.List<g3.ExactMeshBoolean.InputRole>;
using Modes = gs.SolidBooleanPipeline.SheetExtensionModes;
using Status = gs.SolidBooleanPipeline.PipelineStatus;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Fourth part of the value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-1 in SolidBooleanPipeline: whole runs of the
    /// sheet extension: the texts of its route steps, the stage times that it carries over from the runs that are not the result (a pause in
    /// ConfigureBoolean, which the boolean's clock includes, makes the time of a run known), the number of runs, and the order with the Grid step.
    /// The workpiece is the cube [0,10]^3 and the sheets are those of SolidBooleanPipelineSheetExtensionTests. Procedural inputs only; the name contains
    /// "SolidBooleanPipelineFinalCheckTests" so that the test-case-filter of the solid-pipeline shards selects it.
    /// Contract that the stage-time tests rely on: ConfigureBoolean runs inside the clock of the boolean (Report.BooleanMilliseconds of a run), so a
    /// pause in it is time of that run (ConfigureBooleanRunsInsideTheBooleansClock checks it); the tests only assert lower bounds.
    /// </summary>
    public class SolidBooleanPipelineFinalCheckTestsSurvivors4
    {
        const ExactMeshBoolean.Operations D = ExactMeshBoolean.Operations.Difference;
        const double Pause = 80;
        static readonly double[] Ys = { -2.3, -0.5, 1.3, 3.1, 4.9, 6.7, 8.5, 10.3, 12.1 };
        static readonly ExactMeshBoolean.InputRole S = ExactMeshBoolean.InputRole.Sheet, Sol = ExactMeshBoolean.InputRole.Solid;

        static string R(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        static DMesh3 Cube() => SheetGeometry.Box(0, 0, 0, 10, 10, 10);

        static DMesh3 Bent(double xe, double z0, bool up) =>
            SheetGeometry.Grid(new[] { -2.3, 1.1, 5.0, (5.0 + xe) / 2, xe }, Ys, (x, y) => z0 + 0.3 * Math.Max(0, x - 5), up);

        // the sheet whose rim ends `share` of its own diagonal short of x = 10
        static DMesh3 Short(double share, double z0 = 5, bool up = true)
        {
            double xe = 10 - share * 18;
            for (int i = 0; i < 8; ++i)
                xe = 10 - share * Bent(xe, z0, up).GetBounds().Diagonal.Length;
            return Bent(xe, z0, up);
        }

        static SolidBooleanPipeline Make(IList<DMesh3> inputs, Modes mode, bool stated, Action<SolidBooleanPipeline> more = null)
        {
            var p = new SolidBooleanPipeline(inputs.ToList(), D) { SheetExtension = mode };
            if (stated) p.InputRoles = new Roles(inputs.Select((m, i) => i == 0 ? Sol : S));
            more?.Invoke(p);
            return p;
        }

        // ConfigureBoolean that pauses in the n-th boolean (1-based) of the run, and counts them
        static Action<SolidBooleanPipeline> PauseIn(int n, int[] counter) => q => {
            q.AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.None;
            q.ConfigureBoolean = op => { if (++counter[0] == n) Thread.Sleep((int)Pause); };
        };

        static string Names(SolidBooleanPipeline p) => string.Join(",", p.Report.Route.Select(s => s.Name));

        [Fact]
        public void ConfigureBooleanRunsInsideTheBooleansClock()
        {
            var count = new[] { 0 };
            var p = new SolidBooleanPipeline(new List<DMesh3> { Cube(), SheetGeometry.Box(2, 2, 2, 4, 4, 4) }, D);
            PauseIn(1, count)(p);
            Assert.True(p.Compute(), p.Error);
            Assert.True(p.Report.BooleanMilliseconds >= Pause - 5, p.Report.BooleanMilliseconds.ToString());
        }

        // ---- the texts of the steps ----

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheExtensionStep_SaysWhichSheetAndWhatWasDone_InExactWords(bool stated)
        {
            var p = Make(new[] { Cube(), Short(0.005) }, Modes.AlsoAutoRoutedTools, stated);
            Assert.True(p.Compute(), p.Status + " " + p.Error);
            SolidBooleanRouteStep step = p.Report.Route.Single(s => s.Name == "SheetExtension");
            SolidBooleanSheetExtension e = p.Report.SheetExtensions.Single();
            string which = stated ? "input 1, a sheet stated in InputRoles," : "input 1, an open tool that the pipeline routed to the sheet role,";
            Assert.Equal(which + " is refused by the sheet role with RimInsideWorkpiece (a free edge of the sheet lies inside the workpiece)", step.Reason);
            string depthPercent = (100 * e.DepthRelative).ToString("0.###", CultureInfo.InvariantCulture);
            Assert.Equal("the rim is continued up to the workpiece's surface by a strip of " + e.AddedTriangles + " triangles (the rim is at most " + R(e.Depth) + " inside, "
                + depthPercent + " % of the sheet's diagonal; the strip adds " + R(e.AddedArea) + " of area inside the workpiece), and the run is done again with the extended sheet", step.Change);
            Assert.Equal(1, step.Input);
            Assert.InRange(100 * e.DepthRelative, 0.4, 0.6);
        }

        [Fact]
        public void ARefusedExtension_SaysSoWithTheHelpersStatusAndReason()
        {
            var p = Make(new[] { Cube(), Short(0.08) }, Modes.StatedSheets, true);
            Assert.False(p.Compute());
            SolidBooleanRouteStep step = p.Report.Route.Single(s => s.Name == "SheetExtension");
            SolidBooleanSheetExtension e = p.Report.SheetExtensions.Single();
            Assert.Equal("the extension is refused: DepthAboveLimit: " + e.Reason + "; the run goes on without it", step.Change);
            Assert.NotEqual("", e.Reason);
        }

        [Fact]
        public void TheStripCheckThatRefuses_IsAStepWithItsOwnWords_AndItsTimeStaysInTheFirstRunsReport()
        {
            // the wall at x = 9.95 is short too: each strip meets the other sheet, the helper accepts both, the check of the whole refuses
            var wall = new DMesh3();
            int a = wall.AppendVertex(new Vector3d(9.95, -2, -2)), b = wall.AppendVertex(new Vector3d(9.95, 12, -2)), c = wall.AppendVertex(new Vector3d(9.95, 12, 9.95)), d = wall.AppendVertex(new Vector3d(9.95, -2, 9.95));
            wall.AppendTriangle(a, b, c);
            wall.AppendTriangle(a, c, d);
            var count = new[] { 0 };
            var p = Make(new[] { Cube(), Short(0.005), wall }, Modes.StatedSheets, true, PauseIn(2, count));
            Assert.False(p.Compute());
            SolidBooleanRouteStep step = p.Report.Route.Last();
            Assert.Equal("SheetExtension", step.Name);
            Assert.Equal("the extended sheets of the run are checked against each other and the other tools", step.Reason);
            Assert.Equal(ExactMeshBoolean.SheetRefusal.RimInsideWorkpiece, step.SheetReason);
            Assert.StartsWith("refused: the strip of input ", step.Change);
            Assert.EndsWith(" (the other tools were not all there when the helper checked it); the run goes on without the extension", step.Change);
            // the run with the extended sheets (the second boolean) took the pause: its time is in the report of the failure
            Assert.True(count[0] >= 2);
            Assert.True(p.Report.BooleanMilliseconds >= Pause - 5, p.Report.BooleanMilliseconds.ToString());
        }

        // ---- the stage times of the runs that are not the result ----

        [Fact]
        public void TheTimeOfTheFirstFailedRun_IsInTheReportOfTheRunThatIsTheResult()
        {
            var count = new[] { 0 };
            var p = Make(new[] { Cube(), Short(0.005) }, Modes.StatedSheets, true, PauseIn(1, count));
            Assert.True(p.Compute(), p.Error);
            Assert.Equal(2, count[0]);
            Assert.True(p.Report.SheetExtensions.Single().InResult);
            Assert.True(p.Report.BooleanMilliseconds >= Pause - 5, p.Report.BooleanMilliseconds.ToString());
        }

        [Fact]
        public void TheTimeOfARunThatFailedBetween_IsInTheReportOfTheRunThatIsTheResult()
        {
            // two short sheets: the first run names sheet 1, the second (with it extended) names sheet 2, the third cuts
            var count = new[] { 0 };
            var p = Make(new[] { Cube(), Short(0.005, 3, true), Short(0.005, 7, false) }, Modes.StatedSheets, true, PauseIn(2, count));
            Assert.True(p.Compute(), p.Status + " " + p.Error);
            Assert.Equal(3, count[0]);
            Assert.True(p.Report.BooleanMilliseconds >= Pause - 5, p.Report.BooleanMilliseconds.ToString());
        }

        [Fact]
        public void TheTimeOfAFailedRunWithAnExtendedSheet_IsInTheReportOfTheFirstFailureThatIsTheResultAgain()
        {
            // sheet 1 is extended and its run names sheet 2, which is too deep: the whole extension is given up
            var count = new[] { 0 };
            var p = Make(new[] { Cube(), Short(0.005, 3, true), Short(0.08, 7, false) }, Modes.StatedSheets, true, PauseIn(2, count));
            Assert.False(p.Compute());
            Assert.Equal(2, count[0]);
            Assert.True(p.Report.BooleanMilliseconds >= Pause - 5, p.Report.BooleanMilliseconds.ToString());
        }

        [Fact]
        public void TheTimeOfTheRefusedSheetRun_IsBooleanTimeOfTheRunThatFollowsIt()
        {
            // an open tool without a role, refused as a sheet (too deep to extend), goes on as a solid: the first run took the pause
            var count = new[] { 0 };
            var p = Make(new[] { Cube(), Short(0.08) }, Modes.Off, false, PauseIn(1, count));
            Assert.False(p.Compute());
            Assert.Equal(Status.OpenInput, p.Status);
            Assert.True(p.Report.BooleanMilliseconds >= Pause - 5, p.Report.BooleanMilliseconds.ToString());
        }

        // ---- the number of runs ----

        [Fact]
        public void ARefusedExtension_IsNotFollowedByARunWithoutIt_BeforeTheFirstFailureIsTheResult()
        {
            var count = new[] { 0 };
            var p = Make(new[] { Cube(), Short(0.08) }, Modes.StatedSheets, true, PauseIn(0, count));
            Assert.False(p.Compute());
            Assert.Equal(1, count[0]);
            Assert.Equal(Status.BooleanFailed, p.Status);
            Assert.Equal(ExactMeshBoolean.SheetRefusal.RimInsideWorkpiece, p.SheetReason);
        }

        // ---- the Grid step answers first, and the extension is not tried after it succeeded ----

        const double T = 1.2e6;

        static DMesh3 FlushBlock() => SheetGeometry.Box(T, T, T, T + 10, T + 10, T + 5);

        static DMesh3 FlushCutter()
        {
            var m = new DMesh3();
            Vector2d[] poly = { new Vector2d(3, 3), new Vector2d(7, 3), new Vector2d(7, 7), new Vector2d(3, 7) };
            var low = new int[4]; var rim = new int[4];
            for (int i = 0; i < 4; ++i) {
                low[i] = m.AppendVertex(new Vector3d(T + poly[i].x, T + poly[i].y, T + 2));
                double top = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(T + 5) - (1 + i % 3));
                rim[i] = m.AppendVertex(new Vector3d(T + poly[i].x, T + poly[i].y, top));
            }
            for (int i = 0; i < 4; ++i) {
                int j = (i + 1) % 4;
                m.AppendTriangle(low[i], low[j], rim[j]);
                m.AppendTriangle(low[i], rim[j], rim[i]);
            }
            m.AppendTriangle(low[0], low[2], low[1]);
            m.AppendTriangle(low[0], low[3], low[2]);
            return m;
        }

        [Fact]
        public void AStatedFlushRim_IsCuredByTheGridRetry_AndTheExtensionIsNotTried()
        {
            var stated = new SolidBooleanPipeline(new List<DMesh3> { FlushBlock(), FlushCutter() }, D) { SheetExtension = Modes.StatedSheets, InputRoles = new Roles { Sol, S }, AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.Grid };
            var without = new SolidBooleanPipeline(new List<DMesh3> { FlushBlock(), FlushCutter() }, D) { InputRoles = new Roles { Sol, S }, AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.Grid };
            Assert.True(stated.Compute(), stated.Status + " " + stated.Error);
            Assert.True(without.Compute(), without.Error);
            Assert.Equal(Names(without), Names(stated));
            Assert.Contains("Grid", Names(stated));
            Assert.Empty(stated.Report.SheetExtensions);
            Assert.Equal(0, stated.Report.SheetExtensionMilliseconds);
            Assert.Equal("", Invariance.Difference(without.Result, stated.Result));
        }

        [Fact]
        public void TheGridStep_SaysTheCellTheMovedVerticesAndTheChangeOfSize_InExactWords()
        {
            var p = new SolidBooleanPipeline(new List<DMesh3> { FlushBlock(), FlushCutter() }, D) { InputRoles = new Roles { Sol, S }, AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.Grid };
            Assert.True(p.Compute(), p.Error);
            SolidBooleanRouteStep g = p.Report.Route.Single(s => s.Name == "Grid");
            double cell = SolidBooleanPipeline.DataGrid(new[] { FlushBlock(), FlushCutter() });
            Assert.Equal(g.Grid, cell);
            string cellText = "2^" + SolidBooleanPipeline.CellExponent(cell) + " (" + R(cell) + ")";
            Assert.StartsWith("the inputs are snapped to the cell " + cellText + ", which moved " + p.Report.InputSnappedVertices + " vertices, and changed the ", g.Change);
            Assert.EndsWith(" of it (the largest relative change of an input), and the run is done again", g.Change);
            Assert.True(p.Report.InputSnappedVertices > 0);
        }
    }
}
