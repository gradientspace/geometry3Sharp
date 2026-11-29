using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using g3;
using gs;
using Xunit;
using V = gs.SolidBooleanPipeline.VerificationModes;
using Status = gs.SolidBooleanPipeline.PipelineStatus;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-5 in SolidBooleanPipeline: the text and the verdict of verify()
    /// (the opt-in Verification, called on a pipeline whose report and private state are set to exact values), RoundingVolumeThinChangeOf with
    /// hand-made component records, RoundingVolumeFloorOf, and repairSelfIntersections. Procedural inputs only; the name contains
    /// "SolidBooleanPipelineVerificationTests" so that the test-case-filter of the five solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineVerificationTestsSurvivors
    {
        const ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union;
        const double Inf = double.PositiveInfinity;
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

        static DMesh3 Box(Vector3d lo, Vector3d hi) => RoundingThinVolumeTests.Box(lo, hi);
        static DMesh3 Cube(double size) => Box(Vector3d.Zero, new Vector3d(size, size, size));
        static string R(double x) => x.ToString("R", CultureInfo.InvariantCulture);

        // ---- verify(): called on a pipeline with the state of a finished run ----

        static void SetField(SolidBooleanPipeline p, string name, object value)
        {
            FieldInfo f = typeof(SolidBooleanPipeline).GetField(name, NP);
            Assert.NotNull(f);
            f.SetValue(p, value);
        }

        static bool Verify(SolidBooleanPipeline p)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("verify", NP);
            Assert.NotNull(m);
            return (bool)m.Invoke(p, new object[] { Stopwatch.StartNew() });
        }

        // a pipeline of two cubes (volumes 8 and 1000: the floor of RoundingVolume is 1e-6 * 8) whose result is a cube
        static SolidBooleanPipeline Finished(V mode)
        {
            var p = new SolidBooleanPipeline(Cube(2), Box(new Vector3d(5, 5, 5), new Vector3d(15, 15, 15)), U) { Verification = mode };
            p.Result = Cube(3);
            p.Report.BooleanTriangles = 12;
            Prepare(p);
            return p;
        }

        // (the route list that Compute() makes before the steps)
        static void Prepare(SolidBooleanPipeline p)
        {
            var route = new List<SolidBooleanRouteStep>();
            SetField(p, "route", route);
            p.Report.Route = route;
        }

        const string Floor8 = "8E-06";

        static string Step(SolidBooleanPipeline p)
        {
            SolidBooleanRouteStep s = p.Report.Route.Last();
            Assert.Equal("Verification", s.Name);
            Assert.Equal(-1, s.Input);
            return s.Change;
        }

        [Fact]
        public void TheFloorOfTheTwoCubes_Is8e6()
        {
            Assert.Equal(Floor8, R(SolidBooleanPipeline.RoundingVolumeFloorOf(Finished(V.None).Inputs, i => true)));
        }

        [Fact]
        public void NoInventedSurface_PassText_IsExact()
        {
            SolidBooleanPipeline p = Finished(V.NoInventedSurface);
            p.MaxInventedSurfaceShare = 0.5;
            p.Report.InventedSurfaceShare = 0.25; p.Report.InventedTriangles = 3; p.Report.InventedSurfaceArea = 1.5;
            p.Report.InventedSurfaceMaxDistance = 0.125; p.Report.InventedSurfaceTolerance = 0.0625;
            Assert.True(Verify(p));
            Assert.Equal("Verification = NoInventedSurface", p.Report.Route.Last().Reason);
            Assert.Equal("NoInventedSurface: invented share 0.25 of the area (3 triangles, area 1.5; limit 0.5), largest distance of a sample to an input 0.125, tolerance 0.0625; passed", Step(p));
            Assert.NotNull(p.Result);
            Assert.Equal(1, p.Report.Route.Count);

            // numbers of 16 and 17 digits are written round-trip ("R"): the default format of .NET Framework keeps 15 (the same text on .NET Core 3.0 and later)
            SolidBooleanPipeline q = Finished(V.NoInventedSurface);
            q.MaxInventedSurfaceShare = 1;
            q.Report.InventedSurfaceShare = 1.0 / 30; q.Report.InventedSurfaceArea = 0.1 + 0.2; q.Report.InventedSurfaceTolerance = 1e-5 / 3;
            Assert.True(Verify(q));
            Assert.Equal("NoInventedSurface: invented share " + R(1.0 / 30) + " of the area (0 triangles, area " + R(0.1 + 0.2) + "; limit 1), largest distance of a sample to an input 0, tolerance "
                + R(1e-5 / 3) + "; passed", Step(q));
            Assert.True(R(0.1 + 0.2).Length >= 18);
        }

        [Fact]
        public void NoInventedSurface_ASurfaceOfNoTriangles_IsTheShortText_WhicheverCountIsZero()
        {
            const string text = "NoInventedSurface: the result has no surface, share 0; passed";
            // the result is empty although the boolean made triangles (the rounding removed everything): the short text
            SolidBooleanPipeline empty = Finished(V.NoInventedSurface);
            empty.Result = new DMesh3();
            empty.Report.BooleanTriangles = 12;
            Assert.True(Verify(empty));
            Assert.Equal(text, Step(empty));
            // the boolean made no triangles, the result has some (a hand-made state): the same
            SolidBooleanPipeline none = Finished(V.NoInventedSurface);
            none.Report.BooleanTriangles = 0;
            Assert.True(Verify(none));
            Assert.Equal(text, Step(none));
            // both non-zero: the numbers
            SolidBooleanPipeline some = Finished(V.NoInventedSurface);
            Assert.True(Verify(some));
            Assert.StartsWith("NoInventedSurface: invented share 0 of the area (0 triangles", Step(some));
        }

        [Fact]
        public void NoInventedSurface_RefusalNamesTheRepairsThatRan_OrThatNoneRan()
        {
            SolidBooleanPipeline p = Finished(V.NoInventedSurface);
            p.MaxInventedSurfaceShare = 0.5;
            p.Report.InventedSurfaceShare = 0.75; p.Report.InventedTriangles = 3; p.Report.InventedSurfaceArea = 1.5;
            p.Report.InventedSurfaceMaxDistance = 0.125; p.Report.InventedSurfaceTolerance = 0.0625;
            Assert.False(Verify(p));
            Assert.Equal(Status.VerificationFailed, p.Status);
            Assert.Null(p.Result);
            Assert.Equal("NoInventedSurface: 0.75 of the result's area (3 triangles, area 1.5) lies farther than 0.0625 from every input as passed (the largest distance of a sample is 0.125), "
                + "more than MaxInventedSurfaceShare 0.5: the result contains surface that is on no input (no input repair ran)", p.Error);
            Assert.Equal("NoInventedSurface: invented share 0.75 of the area (3 triangles, area 1.5; limit 0.5), largest distance of a sample to an input 0.125, tolerance 0.0625; refused", Step(p));

            SolidBooleanPipeline q = Finished(V.NoInventedSurface);
            q.MaxInventedSurfaceShare = 0.5;
            q.Report.InventedSurfaceShare = 0.75; q.Report.InventedTriangles = 3; q.Report.InventedSurfaceArea = 1.5;
            q.Report.InventedSurfaceMaxDistance = 0.125; q.Report.InventedSurfaceTolerance = 0.0625;
            q.Report.RepairedInputs.Add(new SolidBooleanInputRepair { Index = 1, Method = "MeshAutoRepair" });
            q.Report.RepairedInputs.Add(new SolidBooleanInputRepair { Index = 0, Method = "MeshRobustRepair" });
            Assert.False(Verify(q));
            Assert.EndsWith("the result contains surface that is on no input (input repair ran: input 1 by MeshAutoRepair, input 0 by MeshRobustRepair)", q.Error);
        }

        [Fact]
        public void NoInventedSurface_ANonFiniteTolerance_IsRefusedWithItsOwnText()
        {
            foreach (double tol in new[] { double.NaN, Inf }) {
                SolidBooleanPipeline p = Finished(V.NoInventedSurface);
                p.MaxInventedSurfaceShare = 0.5;
                p.Report.InventedSurfaceTolerance = tol;
                Assert.False(Verify(p));
                Assert.Equal("NoInventedSurface: the tolerance is not finite (" + R(tol) + "), so the result cannot be compared with the inputs (non-finite coordinates, or a rounding bound that overflowed)", p.Error);
                Assert.EndsWith("; refused", Step(p));
            }
        }

        [Fact]
        public void TheModesAreRead_EachAlone_AndTheTextsAndFailuresAreJoinedWithSemicolons()
        {
            // RoundingVolume alone: nothing of the invented-surface check, although its fields are set to fail
            SolidBooleanPipeline rv = Finished(V.RoundingVolume);
            rv.Report.InventedSurfaceShare = 1; rv.Report.InventedSurfaceTolerance = double.NaN;
            Assert.True(Verify(rv));
            Assert.Equal("RoundingVolume: no rounding, change 0; passed", Step(rv));
            // NoInventedSurface alone: nothing of the rounding check
            SolidBooleanPipeline ni = Finished(V.NoInventedSurface);
            SetField(ni, "roundingRan", true);
            ni.Report.RoundingVolumeBefore = 8; ni.Report.RoundingVolumeAfter = 1;
            Assert.True(Verify(ni));
            Assert.DoesNotContain("RoundingVolume", Step(ni));
            // both, both failing: the texts and the failures in order, separated by "; "
            SolidBooleanPipeline both = Finished(V.NoInventedSurface | V.RoundingVolume);
            both.MaxInventedSurfaceShare = 0; both.MaxRoundingVolumeChange = 0.1;
            both.Report.InventedSurfaceShare = 1; both.Report.InventedTriangles = 1; both.Report.InventedSurfaceArea = 2; both.Report.InventedSurfaceMaxDistance = 3; both.Report.InventedSurfaceTolerance = 4;
            SetField(both, "roundingRan", true);
            both.Report.RoundingVolumeBefore = 8; both.Report.RoundingVolumeAfter = 6;
            Assert.False(Verify(both));
            string inv = "NoInventedSurface: 1 of the result's area (1 triangles, area 2) lies farther than 4 from every input as passed (the largest distance of a sample is 3), "
                + "more than MaxInventedSurfaceShare 0: the result contains surface that is on no input (no input repair ran)";
            string rnd = "RoundingVolume: the rounding repair moved 2 of the volume 8 (relative change 0.25; the parts that are not thin moved 2), more than MaxRoundingVolumeChange 0.1 and the floor " + Floor8;
            Assert.Equal(inv + "; " + rnd, both.Error);
            Assert.Equal("NoInventedSurface: invented share 1 of the area (1 triangles, area 2; limit 0), largest distance of a sample to an input 3, tolerance 4"
                + "; RoundingVolume: the rounding moved 2 of the volume 8, relative change 0.25 (limit 0.1, floor " + Floor8 + " of the inputs; 0 parts thinner than their rounding length changed by 0, the rest by 2); refused", Step(both));
            Assert.Equal("Verification = " + (V.NoInventedSurface | V.RoundingVolume), both.Report.Route.Last().Reason);
        }

        [Fact]
        public void RoundingVolume_TextsAreExact_ForPassAndRefusal()
        {
            // change 0.25 of the volume 8 (dV 2), 2 thin parts that changed by -1.5: the rest by 0.5, within the limit 0.5
            SolidBooleanPipeline p = Finished(V.RoundingVolume);
            p.MaxRoundingVolumeChange = 0.5;
            SetField(p, "roundingRan", true); SetField(p, "roundingExplained", -1.5); SetField(p, "roundingThinParts", 2);
            p.Report.RoundingVolumeBefore = 8; p.Report.RoundingVolumeAfter = 6;
            Assert.True(Verify(p));
            Assert.Equal("RoundingVolume: the rounding moved 2 of the volume 8, relative change 0.25 (limit 0.5, floor " + Floor8 + " of the inputs; 2 parts thinner than their rounding length changed by -1.5, the rest by 0.5); passed", Step(p));
            Assert.Equal(0.25, p.Report.RoundingVolumeChange);

            // the same with a limit below the rest: refused, the parts that are not thin moved 0.5
            SolidBooleanPipeline q = Finished(V.RoundingVolume);
            q.MaxRoundingVolumeChange = 0.03125;
            SetField(q, "roundingRan", true); SetField(q, "roundingExplained", -1.5); SetField(q, "roundingThinParts", 2);
            q.Report.RoundingVolumeBefore = 8; q.Report.RoundingVolumeAfter = 6;
            Assert.False(Verify(q));
            Assert.Equal("RoundingVolume: the rounding repair moved 2 of the volume 8 (relative change 0.25; the parts that are not thin moved 0.5), more than MaxRoundingVolumeChange 0.03125 and the floor " + Floor8, q.Error);
            Assert.EndsWith("; refused", Step(q));
        }

        [Fact]
        public void RoundingVolume_ABeforeOfZero_IsNamed_AndTheChangeIsRead()
        {
            SolidBooleanPipeline p = Finished(V.RoundingVolume);
            p.MaxRoundingVolumeChange = 0.5;
            SetField(p, "roundingRan", true);
            Assert.True(Verify(p));      // (before 0, after 0)
            Assert.Equal("RoundingVolume: the rounding moved 0 of the volume 0, Before = 0, relative change 0 (limit 0.5, floor " + Floor8 + " of the inputs; 0 parts thinner than their rounding length changed by 0, the rest by 0); passed", Step(p));
            // before 0, after 1: the change is infinite and fails above the floor
            SolidBooleanPipeline q = Finished(V.RoundingVolume);
            q.MaxRoundingVolumeChange = 0.5;
            SetField(q, "roundingRan", true);
            q.Report.RoundingVolumeAfter = 1;
            Assert.False(Verify(q));
            Assert.Equal("RoundingVolume: the rounding repair moved 1 of the volume 0 (Before = 0, relative change Infinity; the parts that are not thin moved 1), more than MaxRoundingVolumeChange 0.5 and the floor " + Floor8, q.Error);
        }

        [Fact]
        public void RoundingVolume_ANoRoundingRun_ResetsTheChange()
        {
            SolidBooleanPipeline p = Finished(V.RoundingVolume);
            p.Report.RoundingVolumeChange = 5;
            Assert.True(Verify(p));
            Assert.Equal(0.0, p.Report.RoundingVolumeChange);
            Assert.Equal("RoundingVolume: no rounding, change 0; passed", Step(p));
            Assert.Equal(0.0, p.Report.TotalMilliseconds, 0);
        }

        [Fact]
        public void RoundingVolume_ANonFiniteVolume_IsRefusedWithItsOwnText_ForEachWayToBeNonFinite()
        {
            // before NaN
            SolidBooleanPipeline a = Finished(V.RoundingVolume);
            SetField(a, "roundingRan", true);
            a.Report.RoundingVolumeBefore = double.NaN; a.Report.RoundingVolumeAfter = 6;
            Assert.False(Verify(a));
            Assert.Equal("RoundingVolume: the volume is not finite (before NaN, after 6, floor " + Floor8 + "), so the change cannot be compared with MaxRoundingVolumeChange (coordinates whose volume overflows)", a.Error);
            // only the floor is not finite: the inputs' box is far too large (a cubed diagonal that overflows), and no input is closed
            var one = new DMesh3();
            one.AppendTriangle(one.AppendVertex(new Vector3d(-1e200, -1e200, -1e200)), one.AppendVertex(new Vector3d(1e200, -1e200, -1e200)), one.AppendVertex(new Vector3d(1e200, 1e200, 1e200)));
            var big = new SolidBooleanPipeline(new List<DMesh3> { one }, U) { Verification = V.RoundingVolume };
            big.Result = Cube(3);
            Prepare(big);
            SetField(big, "roundingRan", true);
            big.Report.RoundingVolumeBefore = 8; big.Report.RoundingVolumeAfter = 8;
            Assert.False(Verify(big));
            Assert.Equal("RoundingVolume: the volume is not finite (before 8, after 8, floor Infinity), so the change cannot be compared with MaxRoundingVolumeChange (coordinates whose volume overflows)", big.Error);
            // only the rest overflows (dV 1e308 and the explained part -1e308 make it 2e308), the volumes and dV are finite
            SolidBooleanPipeline c = Finished(V.RoundingVolume);
            SetField(c, "roundingRan", true); SetField(c, "roundingExplained", -1e308);
            c.Report.RoundingVolumeBefore = -1e308; c.Report.RoundingVolumeAfter = 0;
            Assert.False(Verify(c));
            Assert.StartsWith("RoundingVolume: the volume is not finite (before -1E+308, after 0, floor", c.Error);
            // and a finite refusal with these numbers is the other text
            SolidBooleanPipeline d = Finished(V.RoundingVolume);
            SetField(d, "roundingRan", true);
            d.Report.RoundingVolumeBefore = 8; d.Report.RoundingVolumeAfter = 1;
            Assert.False(Verify(d));
            Assert.StartsWith("RoundingVolume: the rounding repair moved 7 of the volume 8", d.Error);
        }

        [Fact]
        public void TheVerificationTimes_AreAddedUp_NotSubtracted()
        {
            // the time of the measurement of the thin parts (made earlier) and of verify itself are added to what the report has: a sphere of
            // 100k triangles as an input makes the floor (a winding test of every input) take milliseconds
            var sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 60 }.Generate().MakeDMesh();
            var p = new SolidBooleanPipeline(new List<DMesh3> { sphere, Cube(2) }, U) { Verification = V.RoundingVolume };
            p.Result = Cube(3);
            Prepare(p);
            SetField(p, "roundingRan", true); SetField(p, "roundingMeasureMs", 100000L);
            p.Report.VerificationMilliseconds = 7;
            Assert.True(Verify(p));
            Assert.True(p.Report.VerificationMilliseconds >= 100007L, p.Report.VerificationMilliseconds.ToString());
        }

        [Fact]
        public void TheVerificationTime_OfTheOwnWork_IsNotNegative()
        {
            var sphere = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 60 }.Generate().MakeDMesh();
            var p = new SolidBooleanPipeline(new List<DMesh3> { sphere, Cube(2) }, U) { Verification = V.RoundingVolume };
            p.Result = Cube(3);
            Prepare(p);
            SetField(p, "roundingRan", true);
            Assert.True(Verify(p));
            Assert.True(p.Report.VerificationMilliseconds >= 0, p.Report.VerificationMilliseconds.ToString());
        }

        // ---- RoundingVolumeThinChangeOf with hand-made component records ----

        // the repair of `mesh` with the records as given: every vertex of the mesh is of component 0
        static MeshRoundingRepair Records(DMesh3 mesh, double maxDisplacement, params MeshRoundingRepair.ComponentRecord[] records)
        {
            var r = new MeshRoundingRepair(mesh) { MaxDisplacement = maxDisplacement };
            r.ComponentsBefore = records.ToList();
            r.ComponentOfVertexBefore = new int[mesh.MaxVertexID];
            return r;
        }

        static MeshRoundingRepair.ComponentRecord Rec(double volume, double area, double diagonal = 2, double largest = 1, bool closed = true) =>
            new MeshRoundingRepair.ComponentRecord { Closed = closed, Volume = volume, Area = area, Diagonal = diagonal, Largest = largest };

        static double ThinChange(DMesh3 mesh, double md, out int parts, params MeshRoundingRepair.ComponentRecord[] records)
        {
            MeshRoundingRepair r = Records(mesh, md, records);
            return SolidBooleanPipeline.RoundingVolumeThinChangeOf(r, mesh, out parts);
        }

        [Fact]
        public void ThinChange_TheBeforeIsThinUpToItsLength()
        {
            int parts;
            // 2 V = ell A: thin (the length 1: MaxDisplacement 0.5 of the diagonal 2)
            Assert.Equal(0.0, ThinChange(Cube(1), 0.5, out parts, Rec(1, 2)));
            Assert.Equal(1, parts);
            // 2 V above ell A: not thin, nothing taken out
            Assert.Equal(0.0, ThinChange(Cube(1), 0.5, out parts, Rec(1.0625, 2)));
            Assert.Equal(0, parts);
        }

        [Fact]
        public void ThinChange_TheAfterIsThinUpToItsLength_OnTheBoundary_AndAroundIt()
        {
            int parts;
            Assert.Equal(26.0, ThinChange(Cube(3), 0.5, out parts, Rec(1, 6)));       // (2 * 27 = 1 * 54: equal is thin)
            Assert.Equal(1, parts);
            double s = 2.9;
            Assert.Equal(s * s * s - 1, ThinChange(Cube(s), 0.5, out parts, Rec(1, 6)), 12);
            Assert.Equal(1, parts);
            // just above the boundary (2 V = 55.6 against ell A = 55.1): the area of each triangle counts once
            Assert.Equal(0.0, ThinChange(Cube(3.03), 0.5, out parts, Rec(1, 6)));
            Assert.Equal(0, parts);
            Assert.Equal(0.0, ThinChange(Cube(3.3), 0.5, out parts, Rec(1, 6)));
            Assert.Equal(0, parts);
            Assert.Equal(0.0, ThinChange(Cube(4), 0.5, out parts, Rec(1, 6)));
            Assert.Equal(0, parts);
        }

        [Fact]
        public void ThinChange_APartThatIsNotRecordedAsThinAndClosedWithAnArea_IsSkipped()
        {
            int parts;
            // open before
            Assert.Equal(0.0, ThinChange(Cube(1), 0.5, out parts, Rec(0, 6, closed: false)));
            Assert.Equal(0, parts);
            // area 0 (volume 0): skipped though it would be thin
            Assert.Equal(0.0, ThinChange(Cube(1), 0.5, out parts, Rec(0, 0)));
            Assert.Equal(0, parts);
            // the length 0 (no displacement, the largest coordinate 0): skipped, whatever the volumes
            DMesh3 flat = Box(Vector3d.Zero, new Vector3d(1, 1, 0));
            Assert.Equal(0.0, ThinChange(flat, 0, out parts, Rec(0, 6, largest: 0)));
            Assert.Equal(0, parts);
            // the length infinite: skipped
            Assert.Equal(0.0, ThinChange(Cube(1), Inf, out parts, Rec(1, 6)));
            Assert.Equal(0, parts);
            // the same part with a length: counted
            Assert.Equal(0.0, ThinChange(Cube(1), 0.5, out parts, Rec(1, 6)));
            Assert.Equal(1, parts);
        }

        [Fact]
        public void ThinChange_APartThatIsTwiceInTheRecords_IsSummedPerRecord()
        {
            // two cubes, the records of both (thin before): the sum of the changes, in the order of the records
            DMesh3 mesh = Cube(1);
            new MeshEditor(mesh).AppendMesh(Box(new Vector3d(5, 5, 5), new Vector3d(7, 7, 7)));
            MeshRoundingRepair r = Records(mesh, 0.5, Rec(1, 6), Rec(8, 24));
            foreach (int v in mesh.VertexIndices())
                r.ComponentOfVertexBefore[v] = mesh.GetVertex(v).x < 2 ? 0 : 1;
            int parts;
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(r, mesh, out parts));
            Assert.Equal(2, parts);
            foreach (int v in mesh.VertexIndices()) {
                Vector3d p = mesh.GetVertex(v);
                mesh.SetVertex(v, p.x < 2 ? p * 0.5 : new Vector3d(5 + (p.x - 5) * 0.75, 5 + (p.y - 5) * 0.75, 5 + (p.z - 5) * 0.75));
            }
            Assert.Equal(0.125 - 1 + 3.375 - 8, SolidBooleanPipeline.RoundingVolumeThinChangeOf(r, mesh, out parts), 12);
            Assert.Equal(2, parts);
        }

        [Fact]
        public void ThinChange_APartAfterThatIsOpen_OrNamesNoPart_OrNamesTwo_IsNothing()
        {
            int parts;
            // open after: one triangle removed from the cube
            DMesh3 open = Cube(1);
            MeshRoundingRepair ro = Records(open, 0.5, Rec(1, 6));
            open.RemoveTriangle(open.TriangleIndices().First(), true);
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(ro, open, out parts));
            Assert.Equal(0, parts);
            // all vertices on two parts (-2): no part
            DMesh3 touching = Cube(1);
            MeshRoundingRepair rt = Records(touching, 0.5, Rec(1, 6));
            for (int i = 0; i < rt.ComponentOfVertexBefore.Length; ++i)
                rt.ComponentOfVertexBefore[i] = -2;
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(rt, touching, out parts));
            Assert.Equal(0, parts);
            // some vertices of the part and some of none (-1)
            DMesh3 half = Cube(1);
            MeshRoundingRepair rh = Records(half, 0.5, Rec(1, 6));
            rh.ComponentOfVertexBefore[0] = -1;
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(rh, half, out parts));
            Assert.Equal(0, parts);
            // the part's own vertices (0) and a vertex of another part (1)
            DMesh3 mixed = Cube(1);
            MeshRoundingRepair rm = Records(mixed, 0.5, Rec(1, 6), Rec(1, 6));
            rm.ComponentOfVertexBefore[0] = 1;
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(rm, mixed, out parts));
            Assert.Equal(0, parts);
            // a triangle of vertices that the repair did not know (appended to the same mesh)
            DMesh3 added = Cube(1);
            MeshRoundingRepair ra = Records(added, 0.5, Rec(1, 6));
            added.AppendTriangle(added.AppendVertex(new Vector3d(7, 7, 7)), added.AppendVertex(new Vector3d(8, 7, 7)), added.AppendVertex(new Vector3d(7, 8, 7)));
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(ra, added, out parts));
            Assert.Equal(0, parts);
        }

        [Fact]
        public void ThinChange_ARepairWithOnlyOneOfTheTwoRecords_IsNothing()
        {
            int parts;
            DMesh3 mesh = Cube(1);
            MeshRoundingRepair noMap = Records(mesh, 0.5, Rec(1, 6));
            noMap.ComponentOfVertexBefore = null;
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(noMap, mesh, out parts));
            MeshRoundingRepair noRecords = Records(mesh, 0.5, Rec(1, 6));
            noRecords.ComponentsBefore = null;
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(noRecords, mesh, out parts));
            // the records of both and the right mesh: the part is counted
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeThinChangeOf(Records(mesh, 0.5, Rec(1, 6)), mesh, out parts));
            Assert.Equal(1, parts);
        }

        // ---- RoundingVolumeFloorOf ----

        [Fact]
        public void Floor_ASkippedInput_IsOneWhoseVolumeIsBelowTheRoundOffOfItsAreaAndSize()
        {
            // a flat box 1 x 1 x 5e-13 at 100: its volume is above 1e-13 * area * size (2e-13) and counts: the share of 5e-13
            DMesh3 flat = Box(new Vector3d(100, 100, 100), new Vector3d(101, 101, 100 + 5e-13));
            double counted = SolidBooleanPipeline.RoundingVolumeFloorOf(new List<DMesh3> { flat }, i => true);
            Assert.InRange(counted, 4e-19, 6e-19);
            // 10 x 10 x 1e-12: its volume (1e-10) is below 1e-13 * area (200) * size (10) = 2e-10 and is skipped: the box's diagonal decides
            DMesh3 big = Box(Vector3d.Zero, new Vector3d(10, 10, 1e-12));
            double skipped = SolidBooleanPipeline.RoundingVolumeFloorOf(new List<DMesh3> { big }, i => true);
            double diag = Math.Sqrt(200 + 1e-24);
            Assert.Equal(1e-9 * diag * diag * diag, skipped, 15);
        }

        [Fact]
        public void Floor_AClosedInputOfNoArea_IsSkippedNotCountedAsVolume0()
        {
            // a triangle of three vertices at one point: area 0, volume 0 (skipped); the cube of 1 gives the share
            var point = new DMesh3();
            Vector3d at = new Vector3d(2, 2, 2);
            point.AppendTriangle(point.AppendVertex(at), point.AppendVertex(at), point.AppendVertex(at));
            Assert.Equal(1e-6, SolidBooleanPipeline.RoundingVolumeFloorOf(new List<DMesh3> { point, Cube(1) }, i => true), 15);
        }

        [Fact]
        public void Floor_WithoutTriangles_IsZero_AndAFlatBoxStillHasItsDiagonal()
        {
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeFloorOf(new List<DMesh3> { new DMesh3(), new DMesh3() }, i => true));
            Assert.Equal(0.0, SolidBooleanPipeline.RoundingVolumeFloorOf(new List<DMesh3>(), i => true));
            // a sheet in a plane x = 0 (the box has no extent in x, the diagonal 5): not closed, so the diagonal rule
            var sheet = new DMesh3();
            sheet.AppendTriangle(sheet.AppendVertex(new Vector3d(0, 0, 0)), sheet.AppendVertex(new Vector3d(0, 3, 0)), sheet.AppendVertex(new Vector3d(0, 0, 4)));
            Assert.Equal(1e-9 * 125, SolidBooleanPipeline.RoundingVolumeFloorOf(new List<DMesh3> { sheet }, i => false), 15);
        }

        // ---- repairSelfIntersections ----

        static int RepairSelfIntersections(SolidBooleanPipeline p, DMesh3 input, DMesh3 repaired)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("repairSelfIntersections", NP);
            Assert.NotNull(m);
            return (int)m.Invoke(p, new object[] { input, repaired });
        }

        static int PairsOf(SolidBooleanPipeline p, DMesh3 mesh)
        {
            MethodInfo m = typeof(SolidBooleanPipeline).GetMethod("selfIntersectingPairs", NP);
            return (int)m.Invoke(p, new object[] { mesh });
        }

        // two boxes in one mesh that cross
        static DMesh3 Crossing()
        {
            DMesh3 m = Cube(2);
            new MeshEditor(m).AppendMesh(Box(new Vector3d(1, 1, 1), new Vector3d(3, 3, 3)));
            return m;
        }

        [Fact]
        public void RepairSelfIntersections_IsTheCopysCount_OnlyWhereTheInputHasNone()
        {
            var p = new SolidBooleanPipeline(Cube(1), Cube(2), U);
            int crossing = PairsOf(p, Crossing());
            Assert.True(crossing > 0);
            Assert.Equal(0, PairsOf(p, Cube(2)));
            var calls = new List<int>();
            p.RepairCheckObserverForTests = n => calls.Add(n);
            // the copy crosses, the input does not: the copy's count
            Assert.Equal(crossing, RepairSelfIntersections(p, Cube(2), Crossing()));
            Assert.Equal(2, calls.Count);
            // both cross: the input is used as before, 0
            Assert.Equal(0, RepairSelfIntersections(p, Crossing(), Crossing()));
            // the copy does not cross: 0, and the input is not looked at
            calls.Clear();
            Assert.Equal(0, RepairSelfIntersections(p, Crossing(), Cube(2)));
            Assert.Single(calls);
        }

        [Fact]
        public void RepairSelfIntersections_CancelledInTheInputsCheck_IsMinusOne()
        {
            var cts = new CancellationTokenSource();
            var p = new SolidBooleanPipeline(Cube(1), Cube(2), U) { Cancellation = cts.Token };
            int n = 0;
            p.RepairCheckObserverForTests = _ => { if (++n == 2) cts.Cancel(); };
            Assert.Equal(-1, RepairSelfIntersections(p, Cube(2), Crossing()));
            Assert.Equal(2, n);
            // cancelled from the start: the copy's check is cancelled
            var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var q = new SolidBooleanPipeline(Cube(1), Cube(2), U) { Cancellation = cancelled.Token };
            Assert.Equal(-1, RepairSelfIntersections(q, Cube(2), Crossing()));
        }
    }
}
