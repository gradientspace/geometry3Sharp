using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using g3;
using gs;
using Xunit;
using V = gs.SolidBooleanPipeline.VerificationModes;
using Status = gs.SolidBooleanPipeline.PipelineStatus;
using Comp = gs.SolidBooleanPipeline.TopologyComponent;
using Snapshot = gs.SolidBooleanPipeline.TopologySnapshot;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Second round of value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-5 in SolidBooleanPipeline: the ExactQuantities,
    /// TopologyPreservation, InputIntentGuard and SheetExtension parts of verify() (called on a pipeline whose report and private state are set to exact
    /// values, as in the first round), TopologyMatches and MeasureTopology on hand-made and procedural meshes, and RoundingVolumeThinChangeOf.
    /// Procedural inputs only; the name contains "SolidBooleanPipelineVerificationTests" so that the test-case-filter of the solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineVerificationTestsSurvivors2
    {
        const ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union;
        const double Inf = double.PositiveInfinity;
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
        const string Floor8 = "8E-06";

        static DMesh3 Box(Vector3d lo, Vector3d hi) => RoundingThinVolumeTests.Box(lo, hi);
        static DMesh3 Cube(double size) => Box(Vector3d.Zero, new Vector3d(size, size, size));
        static string R(double x) => x.ToString("R", CultureInfo.InvariantCulture);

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

        // a pipeline of two cubes (volumes 8 and 1000: the floor is 8e-6) whose result is a cube of 3 and that has the route list of a run
        static SolidBooleanPipeline Finished(V mode)
        {
            var p = new SolidBooleanPipeline(Cube(2), Box(new Vector3d(5, 5, 5), new Vector3d(15, 15, 15)), U) { Verification = mode };
            p.Result = Cube(3);
            p.Report.BooleanTriangles = 12;
            var route = new List<SolidBooleanRouteStep>();
            SetField(p, "route", route);
            p.Report.Route = route;
            // (Compute sets -1: the run is not a batched union, so the rounding of the run is the one that verify() reads; the field of a pipeline that did not run is 0)
            SetField(p, "batchRootRoundingRemoved", -1);
            return p;
        }

        static string Step(SolidBooleanPipeline p)
        {
            SolidBooleanRouteStep s = p.Report.Route.Last();
            Assert.Equal("Verification", s.Name);
            return s.Change;
        }

        // ---- ExactQuantities: not recorded ----

        [Fact]
        public void ExactQuantities_NotRecorded_IsAFailureForANonEmptyResult_AndTheShortTextForAnEmptyOne()
        {
            SolidBooleanPipeline p = Finished(V.ExactQuantities);
            Assert.False(Verify(p));
            Assert.Equal(Status.VerificationFailed, p.Status);
            Assert.Equal("ExactQuantities: exact boolean surface was not recorded for a non-empty result", p.Error);
            Assert.EndsWith("refused", Step(p));

            SolidBooleanPipeline e = Finished(V.ExactQuantities);
            e.Result = new DMesh3();
            Assert.True(Verify(e));
            Assert.Equal("ExactQuantities: no boolean surface, volume [0, 0], area [0, 0]; passed", Step(e));
            Assert.NotNull(e.Result);
        }

        [Fact]
        public void TheMeasuringTimes_AreAddedUp_ExactQuantitiesTakesTheRoundingTimeOnlyWhereRoundingVolumeDoesNot()
        {
            // an empty result passes; the times of the measurements (made earlier in the run) are added to what the report has
            const long exactMs = 1000000, roundMs = 20000000, topoMs = 300000000;
            SolidBooleanPipeline q = Finished(V.ExactQuantities);
            q.Result = new DMesh3();
            SetField(q, "exactQtyMeasureMs", exactMs); SetField(q, "roundingMeasureMs", roundMs);
            q.Report.VerificationMilliseconds = 5;
            Assert.True(Verify(q));
            Assert.InRange(q.Report.VerificationMilliseconds, 5 + exactMs + roundMs, 5 + exactMs + roundMs + 20000);

            // with RoundingVolume too: the rounding time once
            SolidBooleanPipeline b = Finished(V.ExactQuantities | V.RoundingVolume);
            b.Result = new DMesh3();
            SetField(b, "exactQtyMeasureMs", exactMs); SetField(b, "roundingMeasureMs", roundMs);
            b.Report.VerificationMilliseconds = 5;
            Assert.True(Verify(b));
            Assert.InRange(b.Report.VerificationMilliseconds, 5 + exactMs + roundMs, 5 + exactMs + roundMs + 20000);

            // RoundingVolume alone: its time, not the exact quantities'
            SolidBooleanPipeline r = Finished(V.RoundingVolume);
            r.Result = new DMesh3();
            SetField(r, "exactQtyMeasureMs", exactMs); SetField(r, "roundingMeasureMs", roundMs);
            r.Report.VerificationMilliseconds = 5;
            Assert.True(Verify(r));
            Assert.InRange(r.Report.VerificationMilliseconds, 5 + roundMs, 5 + roundMs + 20000);

            SolidBooleanPipeline t = Finished(V.TopologyPreservation);
            t.Result = new DMesh3();
            SetField(t, "topoMeasureMs", topoMs);
            t.Report.VerificationMilliseconds = 7;
            Assert.True(Verify(t));
            Assert.InRange(t.Report.VerificationMilliseconds, 7 + topoMs, 7 + topoMs + 20000);
        }

        // ---- ExactQuantities: the interval and the verdict ----

        static SolidBooleanPipeline Quant(double vLo, double vHi, double aLo, double aHi, double rounded, double explained, double limit)
        {
            SolidBooleanPipeline p = Finished(V.ExactQuantities);
            SetField(p, "exactQtyMeasured", true);
            p.Report.ExactVolumeMin = vLo; p.Report.ExactVolumeMax = vHi;
            p.Report.ExactAreaMin = aLo; p.Report.ExactAreaMax = aHi;
            SetField(p, "exactRoundedVolume", rounded);
            SetField(p, "roundingExplained", explained);
            p.MaxRoundingVolumeChange = limit;
            return p;
        }

        static string QText(double vLo, double vHi, double aLo, double aHi, double rounded, double dV, double limit) =>
            "ExactQuantities: exact volume [" + R(vLo) + ", " + R(vHi) + "], exact area [" + R(aLo) + ", " + R(aHi) + "], rounded volume " + R(rounded)
            + ", distance to interval " + R(dV) + " (limit " + R(limit) + ", floor " + Floor8 + ")";

        [Fact]
        public void ExactQuantities_InsideTheInterval_PassesWithTheExactText()
        {
            SolidBooleanPipeline p = Quant(7, 9, 23, 25, 8, 0, 0.125);
            Assert.True(Verify(p));
            Assert.Equal(QText(7, 9, 23, 25, 8, 0, 0.125) + "; passed", Step(p));
            Assert.NotNull(p.Result);
        }

        [Fact]
        public void ExactQuantities_TheDistanceIsToTheNearEndOfTheInterval_AndTheLimitIsOfTheLargerEnd()
        {
            // below the interval by 1: the limit 0.125 of the larger end 9 is 1.125 (of the smaller end 7: 0.875, which would refuse)
            SolidBooleanPipeline below = Quant(7, 9, 23, 25, 6, 0, 0.125);
            Assert.True(Verify(below));
            Assert.Equal(QText(7, 9, 23, 25, 6, 1, 0.125) + "; passed", Step(below));
            // above the interval by 1, with 0.5 of the volume explained by thin parts: adjusted 10, not 11
            SolidBooleanPipeline above = Quant(7, 9, 23, 25, 10.5, 0.5, 0.125);
            Assert.True(Verify(above));
            Assert.Equal(QText(7, 9, 23, 25, 10.5, 1, 0.125) + "; passed", Step(above));
            // a negative interval: the larger end by size is the one of the larger magnitude
            SolidBooleanPipeline neg = Quant(-9, -7, 23, 25, -6, 0, 0.125);
            Assert.True(Verify(neg));
            Assert.Equal(QText(-9, -7, 23, 25, -6, 1, 0.125) + "; passed", Step(neg));
        }

        [Fact]
        public void ExactQuantities_RefusalNamesTheNumbers_AndTheBoundariesPass()
        {
            SolidBooleanPipeline p = Quant(7, 9, 23, 25, 6, 0, 0.05);
            Assert.False(Verify(p));
            Assert.Equal("ExactQuantities: rounded volume 6 (adjusted 6) differs from exact volume interval [7, 9] by 1, more than MaxRoundingVolumeChange 0.05 and floor " + Floor8, p.Error);
            Assert.Equal(QText(7, 9, 23, 25, 6, 1, 0.05) + "; refused", Step(p));
            Assert.Null(p.Result);

            SolidBooleanPipeline x = Quant(7, 9, 23, 25, 10.75, 0.25, 0.01);
            Assert.False(Verify(x));
            Assert.Equal("ExactQuantities: rounded volume 10.75 (adjusted 10.5) differs from exact volume interval [7, 9] by 1.5, more than MaxRoundingVolumeChange 0.01 and floor " + Floor8, x.Error);

            // the distance is exactly the limit of the volume: passes
            SolidBooleanPipeline eq = Quant(4, 4, 24, 24, 5, 0, 0.25);
            Assert.True(Verify(eq));
            Assert.Equal(QText(4, 4, 24, 24, 5, 1, 0.25) + "; passed", Step(eq));
            // a volume of 0: any distance above the floor fails, one that is the floor passes
            SolidBooleanPipeline zero = Quant(0, 0, 0, 0, 1, 0, 0.5);
            Assert.False(Verify(zero));
            Assert.Equal("ExactQuantities: rounded volume 1 (adjusted 1) differs from exact volume interval [0, 0] by 1, more than MaxRoundingVolumeChange 0.5 and floor " + Floor8, zero.Error);
            SolidBooleanPipeline atFloor = Quant(0, 0, 0, 0, 8e-6, 0, 0.5);
            Assert.True(Verify(atFloor));
            Assert.Equal(QText(0, 0, 0, 0, 8e-6, 8e-6, 0.5) + "; passed", Step(atFloor));
            // no limit: nothing fails
            SolidBooleanPipeline free = Quant(7, 9, 23, 25, 1e6, 0, Inf);
            Assert.True(Verify(free));
            Assert.Equal(QText(7, 9, 23, 25, 1e6, 1e6 - 9, Inf) + "; passed", Step(free));
        }

        [Fact]
        public void ExactQuantities_ANonFiniteQuantity_IsRefusedWithItsOwnText_ForEachOfThem()
        {
            // (volume low, volume high, area low, area high, rounded, explained)
            var cases = new[] {
                new[] { double.NaN, 9, 23, 25, 8, 0 },
                new[] { 7, Inf, 23, 25, 8, 0 },
                new[] { 7, 9, double.NaN, 25, 8, 0 },
                new[] { 7, 9, 23, Inf, 8, 0 },
                new[] { 7, 9, 23, 25, double.NaN, 0 },
                new[] { 7, 9, 23, 25, 8, Inf },
                new[] { -1e308, -1e308, 23, 25, 1e308, 0 },         // only the distance (2e308) overflows
            };
            foreach (double[] c in cases) {
                SolidBooleanPipeline p = Quant(c[0], c[1], c[2], c[3], c[4], c[5], 0.5);
                Assert.False(Verify(p));
                Assert.Equal("ExactQuantities: exact or rounded quantity is not finite (volume [" + R(c[0]) + ", " + R(c[1]) + "], area [" + R(c[2]) + ", " + R(c[3]) + "], rounded " + R(c[4]) + ")", p.Error);
                Assert.EndsWith("; refused", Step(p));
            }
            // only the floor is not finite (the inputs' box is far too large for a cubed diagonal and no input is closed)
            var one = new DMesh3();
            one.AppendTriangle(one.AppendVertex(new Vector3d(-1e200, -1e200, -1e200)), one.AppendVertex(new Vector3d(1e200, -1e200, -1e200)), one.AppendVertex(new Vector3d(1e200, 1e200, 1e200)));
            var big = new SolidBooleanPipeline(new List<DMesh3> { one }, U) { Verification = V.ExactQuantities, MaxRoundingVolumeChange = 0.5 };
            big.Result = Cube(3);
            var route = new List<SolidBooleanRouteStep>();
            SetField(big, "route", route); big.Report.Route = route;
            SetField(big, "exactQtyMeasured", true);
            big.Report.ExactVolumeMin = 7; big.Report.ExactVolumeMax = 9; big.Report.ExactAreaMin = 23; big.Report.ExactAreaMax = 25;
            SetField(big, "exactRoundedVolume", 8.0);
            Assert.False(Verify(big));
            Assert.Equal("ExactQuantities: exact or rounded quantity is not finite (volume [7, 9], area [23, 25], rounded 8)", big.Error);
            Assert.StartsWith("ExactQuantities: exact volume [7, 9], exact area [23, 25], rounded volume 8, distance to interval 0 (limit 0.5, floor Infinity)", Step(big));
        }

        // ---- TopologyPreservation ----

        static Comp C(bool closed = true, int euler = 2, int sign = 1) => new Comp { Closed = closed, Euler = euler, VolumeSign = sign };

        static Snapshot Snap(params Comp[] parts) => new Snapshot { Components = parts.Length, Euler = parts.Sum(c => c.Euler), Parts = parts };

        static SolidBooleanPipeline Topo(Snapshot exact, Snapshot rounded, Snapshot pre, Snapshot reduced)
        {
            SolidBooleanPipeline p = Finished(V.TopologyPreservation);
            SetField(p, "topoMeasured", true);
            SetField(p, "exactTopo", exact); SetField(p, "roundedTopo", rounded); SetField(p, "preReduceTopo", pre); SetField(p, "reducedTopo", reduced);
            p.Report.ExactComponents = 1; p.Report.ExactEulerCharacteristic = 2;
            p.Report.RoundedComponents = 3; p.Report.RoundedEulerCharacteristic = 4;
            p.Report.ReducedComponents = 5; p.Report.ReducedEulerCharacteristic = 6;
            return p;
        }

        const string TopoText = "TopologyPreservation: exact (1 comp, Euler 2) -> rounded (3 comp, Euler 4) -> reduced (5 comp, Euler 6)";

        [Fact]
        public void TopologyPreservation_NotRecorded_IsAFailureForANonEmptyResult_AndTheShortTextForAnEmptyOne()
        {
            SolidBooleanPipeline p = Finished(V.TopologyPreservation);
            Assert.False(Verify(p));
            Assert.Equal("TopologyPreservation: exact boolean surface was not recorded for a non-empty result", p.Error);
            Assert.EndsWith("refused", Step(p));
            SolidBooleanPipeline e = Finished(V.TopologyPreservation);
            e.Result = new DMesh3();
            Assert.True(Verify(e));
            Assert.Equal("TopologyPreservation: no boolean surface (0 components, Euler 0); passed", Step(e));
        }

        [Fact]
        public void TopologyPreservation_Pass_HasTheExactText()
        {
            Snapshot s = Snap(C(), C(true, 0, 1));
            SolidBooleanPipeline p = Topo(s, s, s, s);
            Assert.True(Verify(p));
            Assert.Equal(TopoText + "; passed", Step(p));
        }

        [Fact]
        public void TopologyPreservation_TheStagesAreCompared_ExactToRounded_RoundedToPreReduction_AndPreReductionToReduced()
        {
            Snapshot two = Snap(C(), C()), one = Snap(C());
            // exact -> rounded: a component lost without a documented removal
            SolidBooleanPipeline a = Topo(two, one, one, one);
            Assert.False(Verify(a));
            Assert.Equal("TopologyPreservation (exact -> rounded): component count changed from 2 to 1", a.Error);
            Assert.Equal(TopoText + "; refused", Step(a));
            // ... with one documented removal of the rounding: fine
            SolidBooleanPipeline ok = Topo(two, one, one, one);
            ok.Report.RoundingRemoved.Add(new MeshRoundingRepair.RemovedComponentInfo());
            Assert.True(Verify(ok), ok.Error);
            // no thin solid removed: rounded -> pre-reduction is not compared (2 components against 1 would fail)
            SolidBooleanPipeline notCompared = Topo(two, two, one, one);
            Assert.True(Verify(notCompared), notCompared.Error);
            // a thin solid of 1 shell removed: compared with the removal allowed
            SolidBooleanPipeline removed = Topo(two, two, one, one);
            removed.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 1 });
            Assert.True(Verify(removed), removed.Error);
            // two solids of 1 and 2 shells: 3 components allowed to go
            SolidBooleanPipeline three = Topo(Snap(C(), C(), C()), Snap(C(), C(), C()), Snap(), Snap());
            three.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 1 });
            three.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 2 });
            Assert.True(Verify(three), three.Error);
            // the removal does not cover it: refused with its own stage
            SolidBooleanPipeline notEnough = Topo(two, two, Snap(), one);
            notEnough.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 1 });
            Assert.False(Verify(notEnough));
            Assert.Equal("TopologyPreservation (rounded -> post-MinThickness): component count changed from 2 to 0 (expected 1 after 1 documented removal(s))"
                + "; TopologyPreservation (pre-reduction -> reduced): component count changed from 0 to 1", notEnough.Error);
            // pre-reduction -> reduced
            SolidBooleanPipeline r = Topo(one, one, one, Snap(C(true, 0, 1)));
            Assert.False(Verify(r));
            Assert.Equal("TopologyPreservation (pre-reduction -> reduced): Euler characteristic changed from 2 to 0", r.Error);
        }

        [Fact]
        public void ABatchedUnion_ChecksTheRootMergesRounding_NotTheRunsOwn()
        {
            // the removed and explained volume of the root merge of a batched union replace those of the run (ExactQuantities and TopologyPreservation inspect the root merge)
            SolidBooleanPipeline q = Quant(7, 9, 23, 25, 10.75, 99, 0.25);          // the explained volume of the run (99) is not used
            SetField(q, "batchRootRoundingRemoved", 0);
            SetField(q, "batchRootRoundingExplained", 0.25);
            Assert.True(Verify(q), q.Error);
            Assert.Equal(QText(7, 9, 23, 25, 10.75, 1.5, 0.25) + "; passed", Step(q));
            Snapshot two = Snap(C(), C()), one = Snap(C());
            SolidBooleanPipeline t = Topo(two, one, one, one);                       // no removed component: 2 -> 1 fails
            Assert.False(Verify(t));
            SolidBooleanPipeline b = Topo(two, one, one, one);
            SetField(b, "batchRootRoundingRemoved", 1);                              // the root merge removed one: 2 -> 1 is allowed
            Assert.True(Verify(b), b.Error);
        }

        // ---- InputIntentGuard ----

        [Fact]
        public void InputIntentGuard_TextsAndFailures()
        {
            SolidBooleanPipeline ok = Finished(V.InputIntentGuard);
            Assert.True(Verify(ok));
            Assert.Equal("InputIntentGuard: ok; passed", Step(ok));

            SolidBooleanPipeline winding = Finished(V.InputIntentGuard);
            winding.Report.InputsWithWindingOutsideZeroOne.Add(1);
            winding.Report.InputsWithWindingOutsideZeroOne.Add(3);
            Assert.False(Verify(winding));
            Assert.Equal("InputIntentGuard: closed input(s) [1, 3] have winding number outside {0, 1} (outward cavity wall or self-overlapping input)", winding.Error);
            Assert.StartsWith("InputIntentGuard: refused", Step(winding));
            Assert.EndsWith("refused", Step(winding));

            SolidBooleanPipeline emptied = Finished(V.InputIntentGuard);
            emptied.Status = Status.Success;
            emptied.Result = new DMesh3();
            emptied.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 1 });
            Assert.False(Verify(emptied));
            Assert.Equal("InputIntentGuard: result is EmptyAfterRounding (non-empty exact boolean result was emptied by rounding, thin-solid removal, or ThinInputs.TreatAsEmpty)", emptied.Error);
            Assert.StartsWith("InputIntentGuard: refused", Step(emptied));
            Assert.EndsWith("refused", Step(emptied));

            // both, in this order
            SolidBooleanPipeline both = Finished(V.InputIntentGuard);
            both.Status = Status.Success;
            both.Result = new DMesh3();
            both.Report.RemovedThinSolids.Add(new SolidBooleanThinSolid { Shells = 1 });
            both.Report.InputsWithWindingOutsideZeroOne.Add(2);
            Assert.False(Verify(both));
            Assert.StartsWith("InputIntentGuard: closed input(s) [2] have winding number outside {0, 1}", both.Error);
            Assert.EndsWith("; InputIntentGuard: result is EmptyAfterRounding (non-empty exact boolean result was emptied by rounding, thin-solid removal, or ThinInputs.TreatAsEmpty)", both.Error);
        }

        // ---- the strip of an extended sheet as a reference surface ----

        [Fact]
        public void TheSheetExtensionText_NamesTheAreaOfTheStripsInTheResult_OnlyWithNoInventedSurface()
        {
            SolidBooleanPipeline p = Finished(V.NoInventedSurface);
            p.Report.SheetExtensions.Add(new SolidBooleanSheetExtension { InResult = true, AddedArea = 1.5 });
            p.Report.SheetExtensions.Add(new SolidBooleanSheetExtension { InResult = false, AddedArea = 100 });
            p.Report.SheetExtensions.Add(new SolidBooleanSheetExtension { InResult = true, AddedArea = 0.25 });
            Assert.True(Verify(p));
            Assert.EndsWith("; SheetExtension: the strip of the extended sheet(s) is a reference surface of NoInventedSurface; it adds 1.75 of area inside the workpiece (Report.SheetExtensions); passed", Step(p));

            // another mode: no such text
            SolidBooleanPipeline q = Finished(V.InputIntentGuard);
            q.Report.SheetExtensions.Add(new SolidBooleanSheetExtension { InResult = true, AddedArea = 1.5 });
            Assert.True(Verify(q));
            Assert.Equal("InputIntentGuard: ok; passed", Step(q));

            // an extension that is not in the result: none
            SolidBooleanPipeline n = Finished(V.NoInventedSurface);
            n.Report.SheetExtensions.Add(new SolidBooleanSheetExtension { InResult = false, AddedArea = 1.5 });
            Assert.True(Verify(n));
            Assert.DoesNotContain("SheetExtension", Step(n));
        }

        // ---- TopologyMatches: the reasons ----

        [Fact]
        public void TopologyMatches_ReasonsAreExact_AndEmptyWhereItMatches()
        {
            string why;
            Snapshot a = Snap(C(), C(true, 0, -1));
            Assert.True(SolidBooleanPipeline.TopologyMatches(a, a, 0, out why));
            Assert.Equal("", why);
            Assert.True(SolidBooleanPipeline.TopologyMatches(a, Snap(C(true, 0, -1)), 1, out why));
            Assert.Equal("", why);

            Assert.False(SolidBooleanPipeline.TopologyMatches(a, Snap(C()), 0, out why));
            Assert.Equal("component count changed from 2 to 1", why);
            Assert.False(SolidBooleanPipeline.TopologyMatches(Snap(C(), C(), C()), Snap(C()), 1, out why));
            Assert.Equal("component count changed from 3 to 1 (expected 2 after 1 documented removal(s))", why);
            Assert.False(SolidBooleanPipeline.TopologyMatches(a, Snap(C(), C(true, 2, -1)), 0, out why));
            Assert.Equal("Euler characteristic changed from 2 to 4", why);
            // the Euler characteristic is not compared where a removal is allowed: the parts are
            Assert.False(SolidBooleanPipeline.TopologyMatches(a, Snap(C(true, 8, 1)), 1, out why));
            Assert.Equal("surviving component (closed=True, Euler=8, volumeSign=1) does not match any pre-removal component", why);

            // equal Euler characteristic and count, other parts: the first sorted pair is named
            Assert.False(SolidBooleanPipeline.TopologyMatches(Snap(C(), C(true, 0, 1)), Snap(C(false, 2, 0), C(true, 0, 1)), 0, out why));
            Assert.Equal("component topology changed: expected (closed=True, Euler=0, volumeSign=1), got (closed=False, Euler=2, volumeSign=0)", why);
        }

        [Fact]
        public void TopologyMatches_ThePartsAreComparedSorted_AndTheFirstDifferenceIsNamed()
        {
            string why;
            Snapshot before = Snap(C(true, 2, 1), C(false, 2, 0));
            Snapshot after = Snap(C(true, 2, -1), C(true, 2, 1));
            Assert.False(SolidBooleanPipeline.TopologyMatches(before, after, 0, out why));
            Assert.Equal("component topology changed: expected (closed=False, Euler=2, volumeSign=0), got (closed=True, Euler=2, volumeSign=-1)", why);
            // the same parts in another order match
            Assert.True(SolidBooleanPipeline.TopologyMatches(Snap(C(true, 2, 1), C(false, 2, 0)), Snap(C(false, 2, 0), C(true, 2, 1)), 0, out why));
            Assert.Equal("", why);
            // a part that differs in its sign only
            Assert.False(SolidBooleanPipeline.TopologyMatches(Snap(C(true, 2, 1)), Snap(C(true, 2, -1)), 0, out why));
            Assert.Equal("component topology changed: expected (closed=True, Euler=2, volumeSign=1), got (closed=True, Euler=2, volumeSign=-1)", why);
        }

        [Fact]
        public void TopologyMatches_ASurvivingComponentThatMatchesNoneBefore_IsNamed_AndEachBeforeMatchesOnce()
        {
            string why;
            // the survivor is larger than every part before: the search for it reaches the end of the parts
            Assert.False(SolidBooleanPipeline.TopologyMatches(Snap(C(true, 0, 1), C(true, 0, -1)), Snap(C(true, 2, 1)), 1, out why));
            Assert.Equal("surviving component (closed=True, Euler=2, volumeSign=1) does not match any pre-removal component", why);
            // a part that is there once cannot be matched twice
            Assert.False(SolidBooleanPipeline.TopologyMatches(Snap(C(), C(true, 0, 1), C(true, 4, 1)), Snap(C(), C()), 1, out why));
            Assert.Equal("surviving component (closed=True, Euler=2, volumeSign=1) does not match any pre-removal component", why);
            // two of a kind and two before: matched one each
            Assert.True(SolidBooleanPipeline.TopologyMatches(Snap(C(), C(), C(true, 4, 1)), Snap(C(), C()), 1, out why));
            Assert.Equal("", why);
            // parts that are not given (null) count as none
            var nullParts = new Snapshot { Components = 1, Euler = 2, Parts = null };
            Assert.True(SolidBooleanPipeline.TopologyMatches(nullParts, nullParts, 0, out why));
            Assert.Equal("", why);
        }

        // ---- MeasureTopology ----

        [Fact]
        public void MeasureTopology_OfNothing_IsTheEmptySnapshot_WithAnEmptyListOfParts()
        {
            foreach (DMesh3 m in new DMesh3[] { null, new DMesh3() }) {
                Snapshot s = SolidBooleanPipeline.MeasureTopology(m);
                Assert.Equal(0, s.Components);
                Assert.Equal(0, s.Euler);
                Assert.NotNull(s.Parts);
                Assert.Empty(s.Parts);
            }
        }

        [Fact]
        public void MeasureTopology_ACubeIsOneClosedPositivePart_AnOpenBoxIsOpenWithoutASign_AndComponentsAreCounted()
        {
            Snapshot cube = SolidBooleanPipeline.MeasureTopology(Cube(2));
            Assert.Equal(1, cube.Components);
            Assert.Equal(2, cube.Euler);
            Assert.Single(cube.Parts);
            Assert.True(cube.Parts[0].Closed);
            Assert.Equal(1, cube.Parts[0].VolumeSign);
            Assert.Equal(8, cube.Parts[0].Vertices);
            Assert.Equal(18, cube.Parts[0].Edges);
            Assert.Equal(12, cube.Parts[0].Triangles);

            DMesh3 open = Cube(2);
            open.RemoveTriangle(open.TriangleIndices().First(), true);
            Snapshot s = SolidBooleanPipeline.MeasureTopology(open);
            Assert.Equal(1, s.Components);
            Assert.False(s.Parts[0].Closed);
            Assert.Equal(0, s.Parts[0].VolumeSign);

            // three cubes: three components, each counted from its own
            DMesh3 many = Cube(1);
            new MeshEditor(many).AppendMesh(Box(new Vector3d(3, 0, 0), new Vector3d(4, 1, 1)));
            new MeshEditor(many).AppendMesh(Box(new Vector3d(0, 5, 0), new Vector3d(1, 6, 1)));
            Snapshot m3 = SolidBooleanPipeline.MeasureTopology(many);
            Assert.Equal(3, m3.Components);
            Assert.Equal(6, m3.Euler);
            Assert.All(m3.Parts, p => { Assert.Equal(8, p.Vertices); Assert.Equal(12, p.Triangles); Assert.Equal(18, p.Edges); Assert.True(p.Closed); });

            // inside out: the sign is negative
            DMesh3 inside = Cube(2);
            inside.ReverseOrientation();
            Assert.Equal(-1, SolidBooleanPipeline.MeasureTopology(inside).Parts[0].VolumeSign);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void MeasureTopology_ACoordinateThatIsNotFinite_GivesNoSign_WhicheverCoordinateItIs(int axis)
        {
            DMesh3 m = Cube(2);
            Vector3d p = m.GetVertex(0);
            p[axis] = double.NaN;
            m.SetVertex(0, p);
            Snapshot s = SolidBooleanPipeline.MeasureTopology(m);
            Assert.Equal(1, s.Components);
            Assert.True(s.Parts[0].Closed);
            Assert.Equal(0, s.Parts[0].VolumeSign);
            // an infinite one too
            p[axis] = double.PositiveInfinity;
            m.SetVertex(0, p);
            Assert.Equal(0, SolidBooleanPipeline.MeasureTopology(m).Parts[0].VolumeSign);
        }
    }
}
