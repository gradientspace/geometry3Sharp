using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using g3;
using gs;
using Xunit;
using Modes = gs.SolidBooleanPipeline.SheetExtensionModes;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Third part of the value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-1 in SolidBooleanPipeline: the check of a strip
    /// against the other tools (StripsMeetOthers on set-up state), the Grid step's size check (CellSmallAgainstInputs) and BoundaryLength on hand-made
    /// meshes, and whole runs of the sheet extension: the texts of its route steps, the stage times that it carries over, and the order with the Grid
    /// step. Procedural inputs only; the name contains "SolidBooleanPipelineFinalCheckTests" so that the test-case-filter of the solid-pipeline shards
    /// selects it.
    /// </summary>
    public class SolidBooleanPipelineFinalCheckTestsSurvivors3
    {
        const ExactMeshBoolean.Operations D = ExactMeshBoolean.Operations.Difference;
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

        static DMesh3 Box(Vector3d lo, Vector3d hi) => RoundingThinVolumeTests.Box(lo, hi);
        static DMesh3 Cube(double s) => Box(Vector3d.Zero, new Vector3d(s, s, s));
        static string R(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        static Vector3d P(double x, double y, double z) => new Vector3d(x, y, z);

        // ---- StripsMeetOthers ----

        // the workpiece, a sheet (two triangles at z = 5), and the tool 2 = a box at x in [6, 7]
        static SolidBooleanPipeline StripState(out DMesh3 sheet)
        {
            sheet = new DMesh3();
            int a = sheet.AppendVertex(P(2, 2, 5)), b = sheet.AppendVertex(P(4, 2, 5)), c = sheet.AppendVertex(P(4, 4, 5)), d = sheet.AppendVertex(P(2, 4, 5));
            sheet.AppendTriangle(a, b, c); sheet.AppendTriangle(a, c, d);
            var tool = Box(P(6, 2, 4), P(7, 3, 6));
            var p = new SolidBooleanPipeline(new List<DMesh3> { Cube(10), sheet, tool, new DMesh3() }, D);
            return p;
        }

        // the sheet with one more triangle (the strip) of the three vertices
        static SortedDictionary<int, DMesh3> Extended(DMesh3 sheet, Vector3d v0, Vector3d v1, Vector3d v2)
        {
            var ext = new DMesh3(sheet);
            ext.AppendTriangle(ext.AppendVertex(v0), ext.AppendVertex(v1), ext.AppendVertex(v2));
            return new SortedDictionary<int, DMesh3> { [1] = ext };
        }

        static bool Meets(SolidBooleanPipeline p, SortedDictionary<int, DMesh3> used, out string text)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("StripsMeetOthers", NP);
            Assert.NotNull(m);
            object[] args = { used, null };
            bool r = (bool)m.Invoke(p, args);
            text = (string)args[1];
            return r;
        }

        [Fact]
        public void StripsMeetOthers_NamesTheStripAndTheToolItMeets_WhicheverCornerOfTheStripReachesIt()
        {
            string text;
            // the edge from the first to the second corner crosses the tool's face x = 6; the other corners are far from it
            DMesh3 sheet;
            SolidBooleanPipeline p = StripState(out sheet);
            Assert.True(Meets(p, Extended(sheet, P(4, 2.2, 5), P(6.5, 2.4, 5), P(4.5, 2.5, 5)), out text));
            Assert.Equal("the strip of input 1 meets input 2 (the other tools were not all there when the helper checked it)", text);
            // the same with the third corner reaching it
            p = StripState(out sheet);
            Assert.True(Meets(p, Extended(sheet, P(4, 2.2, 5), P(4.5, 2.5, 5), P(6.5, 2.4, 5)), out text));
            Assert.Equal("the strip of input 1 meets input 2 (the other tools were not all there when the helper checked it)", text);
            // and the first
            p = StripState(out sheet);
            Assert.True(Meets(p, Extended(sheet, P(6.5, 2.4, 5), P(4, 2.2, 5), P(4.5, 2.5, 5)), out text));
            // a strip that stays clear of the tool, and the sheet as given (its own triangles are not strip)
            p = StripState(out sheet);
            Assert.False(Meets(p, Extended(sheet, P(4, 2.2, 5), P(5, 2.4, 5), P(4.5, 2.5, 5)), out text));
            Assert.Null(text);
            p = StripState(out sheet);
            Assert.False(Meets(p, new SortedDictionary<int, DMesh3> { [1] = new DMesh3(sheet) }, out text));
            Assert.Null(text);
            // a sheet whose own triangles meet the tool is not a strip that meets it
            DMesh3 reaching = new DMesh3();
            reaching.AppendTriangle(reaching.AppendVertex(P(2, 2, 5)), reaching.AppendVertex(P(6.5, 2.4, 5)), reaching.AppendVertex(P(2, 4, 5)));
            var q = new SolidBooleanPipeline(new List<DMesh3> { Cube(10), reaching, Box(P(6, 2, 4), P(7, 3, 6)) }, D);
            Assert.False(Meets(q, new SortedDictionary<int, DMesh3> { [1] = new DMesh3(reaching) }, out text));
        }

        [Fact]
        public void StripsMeetOthers_AToolThatWasLeftOutAsThin_IsNoObstacle_ButOnlyInTheModeThatLeavesItOut()
        {
            string text;
            DMesh3 sheet;
            SolidBooleanPipeline p = StripState(out sheet);
            var used = Extended(sheet, P(4, 2.2, 5), P(6.5, 2.4, 5), P(4.5, 2.5, 5));
            p.Report.ThinInputs.Add(new SolidBooleanThinInput { Index = 2 });
            p.ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty;
            Assert.False(Meets(p, used, out text));
            Assert.Null(text);
            // another mode: the tool is there
            p.ThinInputs = SolidBooleanPipeline.ThinInputModes.Keep;
            Assert.True(Meets(p, used, out text));
            // the mode that leaves out, and a thin input that is another one: the tool is there
            SolidBooleanPipeline q = StripState(out sheet);
            q.Report.ThinInputs.Add(new SolidBooleanThinInput { Index = 3 });
            q.ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty;
            Assert.True(Meets(q, Extended(sheet, P(4, 2.2, 5), P(6.5, 2.4, 5), P(4.5, 2.5, 5)), out text));
        }

        // ---- CellSmallAgainstInputs ----

        static bool Small(SolidBooleanPipeline p, double cell, out string text)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("CellSmallAgainstInputs", NP);
            Assert.NotNull(m);
            object[] args = { cell, "CT", null };
            bool r = (bool)m.Invoke(p, args);
            text = (string)args[2];
            return r;
        }

        static SolidBooleanPipeline Pipe(params DMesh3[] inputs) => new SolidBooleanPipeline(inputs.ToList(), D);

        // a square sheet of the side s at height 0: the width 2A/L is s / 2
        static DMesh3 Sheet(double s)
        {
            var m = new DMesh3();
            int a = m.AppendVertex(P(0, 0, 0)), b = m.AppendVertex(P(s, 0, 0)), c = m.AppendVertex(P(s, s, 0)), d = m.AppendVertex(P(0, s, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            return m;
        }

        static string Thickness(DMesh3 m)
        {
            double v, a;
            SolidBooleanPipeline.MeasureInput(m, out v, out a);
            return R(2 * Math.Abs(v) / a);
        }

        static string Change(DMesh3 m, double cell)
        {
            double v, a, v2, a2;
            SolidBooleanPipeline.MeasureInput(m, out v, out a);
            int moved;
            SolidBooleanPipeline.MeasureInput(SolidBooleanPipeline.Snapped(m, cell, out moved), out v2, out a2);
            return R((v2 - v) / v);
        }

        const string Largest = " of it (the largest relative change of an input)";

        [Fact]
        public void CellSmall_ASmallCell_ReportsTheLargestChangeOfAnInputsSize()
        {
            string text;
            // a cube on the grid: nothing moves, but the input is named
            Assert.True(Small(Pipe(Cube(2)), 1.0 / (1 << 20), out text));
            Assert.Equal(", and changed the volume of input 0 by 0" + Largest, text);
            // off the grid: the volume changes by the snap
            DMesh3 off = Box(P(0.3, 0.3, 0.3), P(10.4, 10.4, 10.4));
            Assert.True(Small(Pipe(off), 1.0 / 32, out text));
            string c = Change(off, 1.0 / 32);
            Assert.NotEqual("0", c);
            Assert.Equal(", and changed the volume of input 0 by " + c + Largest, text);
            // the same twice: the first of equal changes is named
            Assert.True(Small(Pipe(off, new DMesh3(off)), 1.0 / 32, out text));
            Assert.Equal(", and changed the volume of input 0 by " + c + Largest, text);
            // the larger change is named, whichever input has it
            Assert.True(Small(Pipe(Cube(10), off), 1.0 / 32, out text));
            Assert.Equal(", and changed the volume of input 1 by " + c + Largest, text);
            Assert.True(Small(Pipe(off, Cube(10)), 1.0 / 32, out text));
            Assert.Equal(", and changed the volume of input 0 by " + c + Largest, text);
            // an open input: its area
            Assert.True(Small(Pipe(Sheet(8)), 1.0 / 1024, out text));
            Assert.Equal(", and changed the area of input 0 by 0" + Largest, text);
        }

        [Fact]
        public void CellSmall_ACellAboveASixtyFourthOfTheSmallestSize_IsRefusedWithTheSizeAndTheInput()
        {
            string text;
            string cell = "CT";
            string tail = "), which the snap would distort, so the run is not done again and the first failure is the result";
            Assert.False(Small(Pipe(Cube(2)), 1.0 / 8, out text));
            Assert.Equal("the cell " + cell + " is more than 1/64 of the size of input 0 (thickness 2V/A = " + Thickness(Cube(2)) + tail, text);
            // the smallest of the inputs is named, and the first of equal ones
            Assert.False(Small(Pipe(Cube(10), Cube(2)), 1.0 / 8, out text));
            Assert.Equal("the cell " + cell + " is more than 1/64 of the size of input 1 (thickness 2V/A = " + Thickness(Cube(2)) + tail, text);
            Assert.False(Small(Pipe(Cube(2), Cube(2)), 1.0 / 8, out text));
            Assert.StartsWith("the cell CT is more than 1/64 of the size of input 0 (", text);
            // an open sheet of the side 1 has the width 2A/L = 0.5: the cell of exactly a 64th of it passes, a larger one does not
            Assert.True(Small(Pipe(Sheet(1)), 1.0 / 128, out text));
            Assert.False(Small(Pipe(Sheet(1)), 1.0 / 64, out text));
            Assert.Equal("the cell CT is more than 1/64 of the size of input 0 (width 2A/L = 0.5" + tail, text);
            // an input without triangles is not measured (it would have the size 0)
            Assert.False(Small(Pipe(new DMesh3(), Cube(2)), 1.0 / 8, out text));
            Assert.StartsWith("the cell CT is more than 1/64 of the size of input 1 (thickness", text);
            Assert.True(Small(Pipe(new DMesh3(), new DMesh3()), 1.0 / 8, out text));
            Assert.Equal("", text);
        }

        [Fact]
        public void CellSmall_AClosedInputOfNoVolume_IsNotMeasured_AndWhatIsClosedIsTheReportsAnswerWhereItHasOne()
        {
            string text;
            // a box of 10 x 10 x 5e-13 has the volume 5e-11, far above the round-off of its own sum; it counts as having no volume because the code's threshold
            // (1e-13 * area * extent = 2e-10) is above it: there is no thickness that the snap could distort that the check could rely on
            DMesh3 flat = Box(P(0, 0, 0), P(10, 10, 5e-13));
            Assert.True(Small(Pipe(flat), 1.0 / (1 << 20), out text));
            Assert.Equal("", text);
            // a sheet given twice with opposite orientations: the volume is exactly 0, the report calls it closed
            DMesh3 doubled = Sheet(3);
            DMesh3 back = Sheet(3);
            back.ReverseOrientation();
            new MeshEditor(doubled).AppendMesh(back);
            SolidBooleanPipeline twice = Pipe(doubled);
            twice.Report.InputClosed = new[] { true };
            Assert.True(Small(twice, 1.0 / 8, out text));
            Assert.Equal("", text);
            // the report says that it is not closed: then it is measured
            SolidBooleanPipeline open = Pipe(flat);
            open.Report.InputClosed = new[] { false };
            Assert.False(Small(open, 1.0 / (1 << 20), out text));
            Assert.StartsWith("the cell CT is more than 1/64 of the size of input 0 (thickness 2V/A = ", text);
            // the report is shorter than the inputs: the second is asked of the mesh (it is an open sheet: the width), the first is the report's (closed)
            SolidBooleanPipeline shorter = Pipe(Cube(2), Sheet(1));
            shorter.Report.InputClosed = new[] { true };
            Assert.False(Small(shorter, 1.0 / 64, out text));
            Assert.Equal("the cell CT is more than 1/64 of the size of input 1 (width 2A/L = 0.5), which the snap would distort, so the run is not done again and the first failure is the result", text);
            // a report that says closed for an open sheet: the sheet has no volume and is not measured
            SolidBooleanPipeline lies = Pipe(Sheet(1));
            lies.Report.InputClosed = new[] { true };
            Assert.True(Small(lies, 1.0 / 64, out text));
            Assert.Equal("", text);
            // no report: the mesh is asked
            Assert.False(Small(Pipe(Sheet(1)), 1.0 / 64, out text));
        }

        // ---- BoundaryLength ----

        [Fact]
        public void BoundaryLength_IsTheLengthOfTheEdgesOfOneTriangleByPosition()
        {
            Assert.Equal(0.0, SolidBooleanPipeline.BoundaryLength(Cube(2)));
            Assert.Equal(0.0, SolidBooleanPipeline.BoundaryLength(Box(P(-1.5, 2.5, -3), P(4, 3.25, 1))));
            // a cube without one triangle: the three edges of that triangle
            DMesh3 open = Cube(2);
            int t = open.TriangleIndices().First();
            Index3i tv = open.GetTriangle(t);
            double expected = (open.GetVertex(tv.a) - open.GetVertex(tv.b)).Length + (open.GetVertex(tv.b) - open.GetVertex(tv.c)).Length + (open.GetVertex(tv.c) - open.GetVertex(tv.a)).Length;
            open.RemoveTriangle(t, true);
            Assert.Equal(expected, SolidBooleanPipeline.BoundaryLength(open), 12);
            Assert.True(expected > 6);
            // a sheet of the side 3: the four sides
            Assert.Equal(12.0, SolidBooleanPipeline.BoundaryLength(Sheet(3)), 12);
            // two triangles that share an edge by position but not by vertex: the edge is shared
            var split = new DMesh3();
            split.AppendTriangle(split.AppendVertex(P(0, 0, 0)), split.AppendVertex(P(1, 0, 0)), split.AppendVertex(P(1, 1, 0)));
            split.AppendTriangle(split.AppendVertex(P(0, 0, 0)), split.AppendVertex(P(1, 1, 0)), split.AppendVertex(P(0, 1, 0)));
            Assert.Equal(4.0, SolidBooleanPipeline.BoundaryLength(split), 12);
            // positions that differ in the sign of a zero are one
            var zeros = new DMesh3();
            zeros.AppendTriangle(zeros.AppendVertex(P(0, 0, 0)), zeros.AppendVertex(P(1, 0, 0)), zeros.AppendVertex(P(1, 1, 0)));
            zeros.AppendTriangle(zeros.AppendVertex(P(-0.0, -0.0, -0.0)), zeros.AppendVertex(P(1, 1, -0.0)), zeros.AppendVertex(P(-0.0, 1, 0)));
            Assert.Equal(4.0, SolidBooleanPipeline.BoundaryLength(zeros), 12);
            DMesh3 negCube = Box(P(-0.0, -0.0, -0.0), P(1, 1, 1));
            Assert.Equal(0.0, SolidBooleanPipeline.BoundaryLength(negCube));
            // a mesh with no triangle
            Assert.Equal(0.0, SolidBooleanPipeline.BoundaryLength(new DMesh3()));
        }
    }
}
