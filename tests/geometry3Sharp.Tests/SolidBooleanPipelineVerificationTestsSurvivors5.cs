using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Fifth part of the value tests for the survivors of the mutation shard stryker-mesh-solid-pipeline-4 in SolidBooleanPipeline: the checks that the batched
    /// union applies to the result of each leaf and merge boolean (the statuses it forwards, the inside-out count of a raw input and of a leaf, the thin
    /// parts of a rounding, ExactQuantities and TopologyPreservation of a node that is not the root), driven with real computed booleans, and the
    /// report of a batched run. Procedural inputs only; the name contains "SolidBooleanPipelineVerificationTests" so that the test-case-filter of the
    /// solid-pipeline shards selects it.
    /// </summary>
    public class SolidBooleanPipelineVerificationTestsSurvivors5
    {
        const ExactMeshBoolean.Operations U = ExactMeshBoolean.Operations.Union;
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
        static readonly Type AccType = Found(typeof(SolidBooleanPipeline).GetNestedType("BatchUnionAccumulator", BindingFlags.NonPublic), "SolidBooleanPipeline.BatchUnionAccumulator");

        // a private member that the test reaches by reflection: a rename fails here, by name, not with a NullReferenceException
        static T Found<T>(T member, string name) where T : class
        {
            Assert.True(member != null, "the private member " + name + " of SolidBooleanPipeline is gone or renamed: update this test");
            return member;
        }

        static readonly string[] ConsumeParameters = { "op", "opActive", "checkInsideOut", "singleRawRightIndex", "isRoot", "nodeLabel", "needThinChange",
            "batchExactFloor", "acc", "clock", "total", "levelMaxBound", "resultMesh", "thinOnly", "thinExplained" };

        static Vector3d P(double x, double y, double z) => new Vector3d(x, y, z);
        static DMesh3 Box(Vector3d lo, Vector3d hi) => RoundingThinVolumeTests.Box(lo, hi);
        static DMesh3 Cube(double x, double y, double z, double s = 1) => Box(P(x, y, z), P(x + s, y + s, z + s));

        // a closed mesh turned inside out: its winding number is -1 inside
        static DMesh3 Reversed(DMesh3 m)
        {
            var c = new DMesh3(m);
            c.ReverseOrientation();
            return c;
        }

        static ExactMeshBoolean Run(List<DMesh3> meshes, Action<ExactMeshBoolean> configure = null, bool record = false)
        {
            var op = new ExactMeshBoolean(meshes, U) { CountInsideOutCells = true, StrictRounding = true, AllowOpenMeshes = false };
            if (configure != null)
                configure(op);
            MeshRoundingRepair.RecordComponentsOfNewRepairs = record;
            try { op.Compute(); } finally { MeshRoundingRepair.RecordComponentsOfNewRepairs = false; }
            return op;
        }

        sealed class Consumed
        {
            public SolidBooleanPipeline Pipeline;
            public object Acc;
            public bool Ok, ThinOnly;
            public DMesh3 Mesh;
            public double ThinExplained, Level;
            public Stopwatch Clock;
            public T Get<T>(string field) => (T)Found(AccType.GetField(field), "BatchUnionAccumulator." + field).GetValue(Acc);
        }

        static Consumed Consume(SolidBooleanPipeline p, ExactMeshBoolean op, List<int> opActive, int raw, bool isRoot, bool needThin = false, double floor = 0,
            string label = "batch merge 3", double level = 0, bool? check = null)
        {
            var c = new Consumed { Pipeline = p, Acc = Activator.CreateInstance(AccType, true), Clock = Stopwatch.StartNew() };
            var total = Stopwatch.StartNew();
            MethodInfo method = Found(typeof(SolidBooleanPipeline).GetMethod("consumeBatchOpResult", NP), "consumeBatchOpResult");
            // (neighbouring parameters share types: a reordering in the library must fail here, not run with swapped inputs)
            Assert.Equal(ConsumeParameters, method.GetParameters().Select(x => x.Name).ToArray());
            object[] args = { op, opActive, check ?? (opActive != null || raw >= 0), raw, isRoot, label, needThin, floor, c.Acc, c.Clock, total, level, null, false, 0.0 };
            Func<string, int> at = name => Array.IndexOf(ConsumeParameters, name);
            c.Ok = (bool)method.Invoke(p, args);
            c.Level = (double)args[at("levelMaxBound")];
            c.Mesh = (DMesh3)args[at("resultMesh")];
            c.ThinOnly = (bool)args[at("thinOnly")];
            c.ThinExplained = (double)args[at("thinExplained")];
            return c;
        }

        // two overlapping rotated 1 x 1 x 1e-11 plates: their union is thinner than the length of its own rounding
        static List<DMesh3> RotatedThinPlates()
        {
            Quaterniond q = Quaterniond.AxisAngleD(new Vector3d(0.3, 0.5, 0.81).Normalized, 23);
            DMesh3 plateA = new GridBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.5, 5e-12)), EdgeVertices = 2 }.Generate().MakeDMesh();
            DMesh3 plateB = new GridBox3Generator { Box = new Box3d(new Vector3d(0.1, 0.1, 2e-12), new Vector3d(0.5, 0.5, 5e-12)), EdgeVertices = 2 }.Generate().MakeDMesh();
            MeshTransforms.Rotate(plateA, Vector3d.Zero, q);
            MeshTransforms.Rotate(plateB, Vector3d.Zero, q);
            return new List<DMesh3> { plateA, plateB };
        }

        static SolidBooleanPipeline Pipe(params DMesh3[] inputs) => new SolidBooleanPipeline(inputs.ToList(), U);

        // ---- the statuses of the boolean that the pipeline forwards ----

        [Fact]
        public void ACancelledBoolean_StopsTheRunAsCancelled()
        {
            var cts = new CancellationTokenSource();
            cts.Cancel();
            ExactMeshBoolean op = Run(new List<DMesh3> { Cube(0, 0, 0), Cube(0.5, 0, 0) }, o => o.Cancellation = cts.Token);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Cancelled, op.Status);
            SolidBooleanPipeline p = Pipe(Cube(0, 0, 0), Cube(0.5, 0, 0));
            Consumed c = Consume(p, op, new List<int> { 0, 1 }, -1, false);
            Assert.False(c.Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Cancelled, p.Status);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Cancelled, p.BooleanStatus);
            Assert.Null(p.Result);
            Assert.Null(c.Mesh);
        }

        [Fact]
        public void ARefusedInput_IsForwardedWithTheTextOfTheBoolean()
        {
            // a non-finite coordinate: InvalidInput
            DMesh3 bad = Cube(0, 0, 0);
            bad.SetVertex(0, P(double.NaN, 0, 0));
            ExactMeshBoolean invalid = Run(new List<DMesh3> { bad, Cube(0.5, 0, 0) });
            Assert.Equal(ExactMeshBoolean.BooleanStatus.InvalidInput, invalid.Status);
            SolidBooleanPipeline p = Pipe(bad, Cube(0.5, 0, 0));
            Assert.False(Consume(p, invalid, new List<int> { 0, 1 }, -1, false).Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, p.Status);
            Assert.Equal(invalid.Error, p.Error);

            // a mesh that is closed only after some triangles are flipped, with Orientation = Refuse
            DMesh3 flipped = Cube(0, 0, 0);
            int t = flipped.TriangleIndices().First();
            Index3i tri = flipped.GetTriangle(t);
            flipped.SetTriangle(t, new Index3i(tri.a, tri.c, tri.b), true);
            ExactMeshBoolean inconsistent = Run(new List<DMesh3> { flipped, Cube(0.5, 0, 0) }, o => o.Orientation = ExactMeshBoolean.OrientationModes.Refuse);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.InconsistentOrientation, inconsistent.Status);
            p = Pipe(flipped, Cube(0.5, 0, 0));
            Assert.False(Consume(p, inconsistent, new List<int> { 0, 1 }, -1, false).Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InconsistentOrientation, p.Status);
            Assert.Equal(inconsistent.Error, p.Error);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.InconsistentOrientation, p.BooleanStatus);
        }

        [Fact]
        public void AnOpenInput_AndAnOtherFailure_AreToldApart_AndTheRemovedComponentsAreReported()
        {
            DMesh3 open = Cube(0, 0, 0);
            open.RemoveTriangle(open.TriangleIndices().First());
            ExactMeshBoolean openOp = Run(new List<DMesh3> { open, Cube(0.5, 0, 0) });
            Assert.Equal(ExactMeshBoolean.BooleanStatus.OpenInput, openOp.Status);
            SolidBooleanPipeline p = Pipe(open, Cube(0.5, 0, 0));
            Consumed c = Consume(p, openOp, new List<int> { 0, 1 }, -1, false);
            Assert.False(c.Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, p.Status);
            Assert.Contains(openOp.Error, p.Error);
            Assert.Same(c.Get<List<MeshRoundingRepair.RemovedComponentInfo>>("AllRemoved"), p.Report.RoundingRemoved);

            ExactMeshBoolean budget = Run(new List<DMesh3> { Cube(0, 0, 0), Cube(0.5, 0.25, 0.125) }, o => o.MaxPieces = 1);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.BudgetExceeded, budget.Status);
            p = Pipe(Cube(0, 0, 0), Cube(0.5, 0.25, 0.125));
            Assert.False(Consume(p, budget, new List<int> { 0, 1 }, -1, false).Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, p.Status);
            Assert.Contains(budget.Error, p.Error);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.BudgetExceeded, p.BooleanStatus);
        }

        // ---- the rounding of a node: the removed components, the net change of the volume, the bound, the thin parts ----

        [Fact]
        public void ARoundedNode_AddsItsRepairToTheAccumulator_AndAThinOnlyRefusalIsKept()
        {
            List<DMesh3> layers = SolidBooleanPipelineThinSolidTests.Layers();
            ExactMeshBoolean op = Run(layers, null, true);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, op.Status);
            Assert.True(SolidBooleanPipeline.OnlyThinComponents(op.Rounding));
            SolidBooleanPipeline p = Pipe(layers.ToArray());
            Consumed c = Consume(p, op, new List<int> { 0, 1 }, -1, false, needThin: true, level: 0);
            Assert.True(c.Ok, p.Error);
            // (the thin parts are what the rounding left of the result: the mesh of the repair)
            Assert.True(c.ThinOnly);
            Assert.Same(op.Rounding.Mesh, c.Mesh);
            Assert.Equal(op.Rounding.RemovedComponentInfos.Count, c.Get<List<MeshRoundingRepair.RemovedComponentInfo>>("AllRemoved").Count);
            Assert.True(c.Get<bool>("AnyRoundingRan"));
            Assert.Equal(op.Rounding.VolumeAfter - op.Rounding.VolumeBefore, c.Get<double>("NetRoundingDelta"));
            Assert.Equal(op.Rounding.MaxLength, c.Level);
            Assert.True(op.Rounding.ScaleDisparity > 0);
            Assert.Equal(op.Rounding.ScaleDisparity, c.Get<int>("TotalThinComponentsKept"));
            // the volume change of the thin parts and their number are summed up (and the node is not the root: no exact quantities were asked)
            int parts;
            double explained = SolidBooleanPipeline.RoundingVolumeThinChangeOf(op.Rounding, c.Mesh, out parts);
            Assert.Equal(explained, c.ThinExplained);
            Assert.Equal(explained, c.Get<double>("TotalThinExplained"));
            Assert.Equal(parts, c.Get<int>("TotalThinParts"));
            Assert.True(parts > 0);
            Assert.True(c.Clock.IsRunning);
            // a bound of the level above the node's own stays; one below is raised to it
            Assert.Equal(op.Rounding.MaxLength + 1, Consume(Pipe(layers.ToArray()), op, new List<int> { 0, 1 }, -1, false, level: op.Rounding.MaxLength + 1).Level);
            // without the request for the thin change nothing is measured
            Consumed none = Consume(Pipe(layers.ToArray()), op, new List<int> { 0, 1 }, -1, false, needThin: false);
            Assert.Equal(0.0, none.ThinExplained);
            Assert.Equal(0, none.Get<int>("TotalThinParts"));
            Assert.Equal(0.0, none.Get<double>("TotalThinExplained"));
        }

        [Fact]
        public void ANodeThatIsRefusedByItsRounding_IsNotThinOnlyWhenTheStatusIsAnother()
        {
            // a boolean that succeeded is never thin-only, with or without a rounding repair
            List<DMesh3> plates = RoundingThinVolumeTests.ThinPlates(RoundingThinVolumeTests.TA, RoundingThinVolumeTests.E, RoundingThinVolumeTests.Dz);
            ExactMeshBoolean ok = Run(plates, null, true);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, ok.Status);
            Assert.NotNull(ok.Rounding);
            Consumed c = Consume(Pipe(plates.ToArray()), ok, new List<int> { 0, 1 }, -1, false);
            Assert.True(c.Ok);
            Assert.False(c.ThinOnly);
            Assert.Same(ok.Result, c.Mesh);
            Assert.Equal(ok.Rounding.VolumeAfter - ok.Rounding.VolumeBefore, c.Get<double>("NetRoundingDelta"));
            Assert.Equal(ok.Rounding.RemovedComponentInfos.Count, c.Get<List<MeshRoundingRepair.RemovedComponentInfo>>("AllRemoved").Count);
            Assert.Equal(0, c.Get<int>("TotalThinComponentsKept"));
        }

        // ---- the inside-out check of a node ----

        [Fact]
        public void TheInsideOutCountOfALeaf_IsTheCountOfTheBoolean_AndRefusesWithTheCellsReported()
        {
            DMesh3 normal = Cube(0, 0, 0), inside = Reversed(Cube(5, 0, 0));
            ExactMeshBoolean op = Run(new List<DMesh3> { normal, inside });
            Assert.True(op.Status == ExactMeshBoolean.BooleanStatus.Success, op.Error);
            Assert.Equal(1, op.InsideOutCells);
            SolidBooleanPipeline p = Pipe(normal, inside);
            Consumed c = Consume(p, op, new List<int> { 3, 4 }, -1, false);
            Assert.False(c.Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, p.Status);
            Assert.Equal(1, p.Report.InsideOutCells);
            Assert.Equal(1, c.Get<int>("TotalInsideOut"));
            Assert.Equal(0, p.Report.InsideOutUndecided);
            // allowed: the count is kept, the node is used as it is
            var allowed = Pipe(normal, inside);
            allowed.AllowInsideOutInputs = true;
            Consumed ok = Consume(allowed, op, new List<int> { 3, 4 }, -1, false);
            Assert.True(ok.Ok);
            Assert.Equal(1, ok.Get<int>("TotalInsideOut"));
            Assert.Same(op.Result, ok.Mesh);
            // a node that is not checked (checkInsideOut false) is not refused and adds nothing
            Consumed unchecked_ = Consume(Pipe(normal, inside), op, new List<int> { 3, 4 }, -1, false, check: false);
            Assert.True(unchecked_.Ok);
            Assert.Equal(0, unchecked_.Get<int>("TotalInsideOut"));
        }

        [Fact]
        public void TheInsideOutCountOfAMerge_IsThatOfTheRawRightOperandOnly()
        {
            DMesh3 normal = Cube(0, 0, 0), inside = Reversed(Cube(5, 0, 0));
            // the raw operand (slot 1) is the inside-out one: refused, and named by its pipeline index
            ExactMeshBoolean rawInside = Run(new List<DMesh3> { normal, inside });
            SolidBooleanPipeline p = Pipe(normal, inside);
            Consumed c = Consume(p, rawInside, null, 7, false);
            Assert.False(c.Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, p.Status);
            Assert.Equal(1, p.Report.InsideOutCells);
            // the subtree (slot 0) is the inside-out one: it was checked before, it is not blamed on the raw operand
            ExactMeshBoolean subtreeInside = Run(new List<DMesh3> { Reversed(Cube(5, 0, 0)), normal });
            Assert.Equal(1, subtreeInside.InsideOutCells);
            p = Pipe(normal, inside);
            c = Consume(p, subtreeInside, null, 7, false);
            Assert.True(c.Ok, p.Error);
            Assert.Equal(0, c.Get<int>("TotalInsideOut"));
            // a boolean over the inputs of the list (a leaf) reads the count of the boolean
            p = Pipe(normal, inside);
            c = Consume(p, subtreeInside, new List<int> { 2, 3 }, -1, false);
            Assert.False(c.Ok);
            Assert.Equal(1, p.Report.InsideOutCells);
        }

        [Fact]
        public void ARawOperandThatIsInsideOutAndSelfIntersects_IsNamedByItsPipelineIndexInTheAdvice()
        {
            List<DMesh3> parts = InsideOutAdviceTests.Parts(InsideOutAdviceTests.DentedThroughBox());
            ExactMeshBoolean op = Run(parts, o => o.Orientation = ExactMeshBoolean.OrientationModes.ByNesting);
            Assert.Equal(0, op.InsideOutCellsOfInput[0]);
            Assert.True(op.InsideOutCellsOfInput[1] > 0);
            Assert.True(op.NestingSelfIntersectingPairsOfInput[1] > 0);
            var p = new SolidBooleanPipeline(parts, U) { Orientation = ExactMeshBoolean.OrientationModes.ByNesting };
            Consumed c = Consume(p, op, null, 9, false);
            Assert.False(c.Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, p.Status);
            Assert.Contains("input 9 self-intersects", p.Error);
            Assert.DoesNotContain("input 0", p.Error);
            Assert.DoesNotContain("input 1", p.Error);
            // the per-input count that the leaf names its inputs by is that of the boolean's operands: active maps them
            p = new SolidBooleanPipeline(parts, U) { Orientation = ExactMeshBoolean.OrientationModes.ByNesting };
            c = Consume(p, op, new List<int> { 4, 6 }, -1, false);
            Assert.False(c.Ok);
            Assert.Contains("input 6 self-intersects", p.Error);
            Assert.DoesNotContain("input 4", p.Error);
        }

        [Fact]
        public void TheInputsWithWindingOutsideZeroOne_AreCollectedByTheirPipelineIndex()
        {
            DMesh3 a = Cube(0, 0, 0), b = Cube(5, 0, 0);
            ExactMeshBoolean op = Run(new List<DMesh3> { a, b });
            Assert.True(op.Status == ExactMeshBoolean.BooleanStatus.Success, op.Error);
            op.WindingOutsideZeroOneOfInput = new[] { true, false };
            Consumed c = Consume(Pipe(a, b), op, new List<int> { 7, 8 }, -1, false);
            Assert.True(c.Ok);
            Assert.Equal(new[] { 7 }, c.Get<SortedSet<int>>("OutsideZeroOneSet").ToArray());
            op.WindingOutsideZeroOneOfInput = new[] { false, true };
            c = Consume(Pipe(a, b), op, new List<int> { 7, 8 }, -1, false);
            Assert.Equal(new[] { 8 }, c.Get<SortedSet<int>>("OutsideZeroOneSet").ToArray());
            // the flags beyond the operands of the list are not read
            op.WindingOutsideZeroOneOfInput = new[] { false, false, true };
            c = Consume(Pipe(a, b), op, new List<int> { 7, 8 }, -1, false);
            Assert.Empty(c.Get<SortedSet<int>>("OutsideZeroOneSet"));
            op.WindingOutsideZeroOneOfInput = new[] { true, false };
            c = Consume(Pipe(a, b), op, new List<int> { 7 }, -1, false);
            Assert.Equal(new[] { 7 }, c.Get<SortedSet<int>>("OutsideZeroOneSet").ToArray());
            // a merge with a raw operand: the flag of slot 1 counts, as the raw operand's index; that of slot 0 does not
            op.WindingOutsideZeroOneOfInput = new[] { true, false };
            Assert.Empty(Consume(Pipe(a, b), op, null, 5, false).Get<SortedSet<int>>("OutsideZeroOneSet"));
            op.WindingOutsideZeroOneOfInput = new[] { false, true };
            Assert.Equal(new[] { 5 }, Consume(Pipe(a, b), op, null, 5, false).Get<SortedSet<int>>("OutsideZeroOneSet").ToArray());
            op.WindingOutsideZeroOneOfInput = new[] { true };
            Assert.Empty(Consume(Pipe(a, b), op, null, 5, false).Get<SortedSet<int>>("OutsideZeroOneSet"));
        }

        [Fact]
        public void ComponentsThatCouldNotBeTested_RefuseTheNode_UnlessInsideOutInputsAreAllowed()
        {
            DMesh3 a = Cube(0, 0, 0), b = Cube(5, 0, 0);
            ExactMeshBoolean op = Run(new List<DMesh3> { a, b });
            op.InsideOutUndecided = 2;
            op.WindingOutsideZeroOneOfInput = new[] { false, true };
            var p = Pipe(a, b);
            Consumed c = Consume(p, op, new List<int> { 3, 4 }, -1, false);
            Assert.False(c.Ok);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, p.Status);
            Assert.Equal(2, p.Report.InsideOutUndecided);
            Assert.Equal(new[] { 4 }, p.Report.InputsWithWindingOutsideZeroOne.ToArray());
            Assert.Equal(0, p.Report.InsideOutCells);
            // allowed: it goes on, the number is added up
            var allowed = Pipe(a, b);
            allowed.AllowInsideOutInputs = true;
            c = Consume(allowed, op, new List<int> { 3, 4 }, -1, false);
            Assert.True(c.Ok);
            Assert.Equal(2, c.Get<int>("TotalInsideOutUndecided"));
            // none undecided: nothing refuses
            op.InsideOutUndecided = 0;
            Assert.True(Consume(Pipe(a, b), op, new List<int> { 3, 4 }, -1, false).Ok);
        }

        // ---- ExactQuantities and TopologyPreservation of a node that is not the root ----

        const SolidBooleanPipeline.VerificationModes EQ = SolidBooleanPipeline.VerificationModes.ExactQuantities;
        const SolidBooleanPipeline.VerificationModes TP = SolidBooleanPipeline.VerificationModes.TopologyPreservation;

        static SolidBooleanPipeline PipeWith(SolidBooleanPipeline.VerificationModes modes, params DMesh3[] inputs)
        {
            return new SolidBooleanPipeline(inputs.ToList(), U) { Verification = modes };
        }

        static List<string> Failures(Consumed c) => c.Get<List<string>>("VerificationFailures");

        static DMesh3 Scaled(DMesh3 m, double s)
        {
            var c = new DMesh3(m);
            foreach (int v in c.VertexIndices())
                c.SetVertex(v, c.GetVertex(v) * s);
            return c;
        }

        [Fact]
        public void ANodeWithoutTheExactSurface_IsReported_ByTheCheckThatAskedForIt_AndOnlyForANonEmptyResultOfANonRootNode()
        {
            DMesh3 a = Cube(0, 0, 0), b = Cube(5, 0, 0);
            ExactMeshBoolean noCertificate = Run(new List<DMesh3> { a, b });
            Assert.NotEmpty(noCertificate.Result.TriangleIndices());
            Assert.Null(noCertificate.CertificateAssembled);
            // ExactQuantities: one failure, naming the node
            Consumed c = Consume(PipeWith(EQ, a, b), noCertificate, new List<int> { 0, 1 }, -1, false, label: "batch leaf 2");
            Assert.True(c.Ok);
            Assert.Single(Failures(c));
            Assert.StartsWith("ExactQuantities (batch leaf 2)", Failures(c)[0]);
            Assert.True(c.Clock.IsRunning);
            // TopologyPreservation: the same, with its own name
            c = Consume(PipeWith(TP, a, b), noCertificate, new List<int> { 0, 1 }, -1, false, label: "batch merge 4");
            Assert.Single(Failures(c));
            Assert.StartsWith("TopologyPreservation (batch merge 4)", Failures(c)[0]);
            Assert.True(c.Clock.IsRunning);
            // both asked: both reported
            c = Consume(PipeWith(EQ | TP, a, b), noCertificate, new List<int> { 0, 1 }, -1, false);
            Assert.Equal(2, Failures(c).Count);
            Assert.Equal(1, Failures(c).Count(f => f.StartsWith("ExactQuantities (")));
            Assert.Equal(1, Failures(c).Count(f => f.StartsWith("TopologyPreservation (")));
            // not asked, or the root (it is checked on its own at the end of the run): nothing
            Assert.Empty(Failures(Consume(PipeWith(SolidBooleanPipeline.VerificationModes.None, a, b), noCertificate, new List<int> { 0, 1 }, -1, false)));
            Assert.Empty(Failures(Consume(PipeWith(SolidBooleanPipeline.VerificationModes.NoInventedSurface, a, b), noCertificate, new List<int> { 0, 1 }, -1, false)));
            Assert.Empty(Failures(Consume(PipeWith(EQ | TP, a, b), noCertificate, new List<int> { 0, 1 }, -1, true)));
            // an empty result has no surface to record: nothing is reported
            var intersection = new ExactMeshBoolean(new List<DMesh3> { a, b }, ExactMeshBoolean.Operations.Intersection) { StrictRounding = true };
            Assert.True(intersection.Compute(), intersection.Error);
            Assert.Equal(0, intersection.Result.TriangleCount);
            Assert.Empty(Failures(Consume(PipeWith(EQ | TP, a, b), intersection, new List<int> { 0, 1 }, -1, false)));
        }

        [Fact]
        public void AMeasuredNode_IsReportedByExactQuantities_WhenItsVolumeIsFartherFromTheExactOneThanTheLimitAndTheFloor()
        {
            DMesh3 a = Cube(0, 0, 0), b = Cube(5, 0, 0);
            ExactMeshBoolean op = Run(new List<DMesh3> { a, b }, o => o.RecordCertificate = true);
            double vLo, vHi, aLo, aHi;
            Assert.True(SolidBooleanPipeline.ComputeExactQuantities(op, out vLo, out vHi, out aLo, out aHi));
            Assert.Equal(2.0, vLo, 9);
            Assert.Equal(2.0, vHi, 9);
            DMesh3 exact = op.Result;
            // the result as the boolean made it: the volume is the exact one, nothing is reported
            Consumed c = Consume(PipeWith(EQ, a, b), op, new List<int> { 0, 1 }, -1, false, floor: 0);
            Assert.Empty(Failures(c));
            Assert.True(c.Clock.IsRunning);
            // a result that is 1 % larger (the volume 3.03 % larger), and one that is 1 % smaller (2.97 % smaller): the drift is the volume change
            foreach (double s in new[] { 1.01, 0.99 }) {
                op.Result = Scaled(exact, s);
                double rounded = SolidBooleanPipeline.ComponentShiftedVolume(op.Result);
                double dV = Math.Abs(rounded - 2.0);
                Assert.InRange(dV / 2.0, 0.029, 0.031);
                SolidBooleanPipeline p = PipeWith(EQ, a, b);
                p.MaxRoundingVolumeChange = 0.5 * dV / 2.0;
                Consumed over = Consume(p, op, new List<int> { 0, 1 }, -1, false, floor: 0, label: "batch leaf 5");
                Assert.Single(Failures(over));
                Assert.StartsWith("ExactQuantities (batch leaf 5)", Failures(over)[0]);
                p = PipeWith(EQ, a, b);
                p.MaxRoundingVolumeChange = 2.0 * dV / 2.0;
                Assert.Empty(Failures(Consume(p, op, new List<int> { 0, 1 }, -1, false, floor: 0)));
                // the floor: a change below it is not reported, whatever the limit
                p = PipeWith(EQ, a, b);
                p.MaxRoundingVolumeChange = 0.5 * dV / 2.0;
                Assert.Empty(Failures(Consume(p, op, new List<int> { 0, 1 }, -1, false, floor: 2.0 * dV)));
                Assert.Single(Failures(Consume(p, op, new List<int> { 0, 1 }, -1, false, floor: 0.5 * dV)));
                // no limit: nothing is reported for a change; a floor that is not a number cannot be compared and is reported
                p = PipeWith(EQ, a, b);
                p.MaxRoundingVolumeChange = double.PositiveInfinity;
                Assert.Empty(Failures(Consume(p, op, new List<int> { 0, 1 }, -1, false, floor: 0)));
                Consumed nan = Consume(p, op, new List<int> { 0, 1 }, -1, false, floor: double.NaN, label: "batch leaf 7");
                Assert.Single(Failures(nan));
                Assert.StartsWith("ExactQuantities (batch leaf 7)", Failures(nan)[0]);
            }
        }

        [Fact]
        public void ANodeWhoseThinPartsMovedTheVolume_IsReportedByExactQuantities_OnlyWithoutTheThinChange()
        {
            // two overlapping rotated 1 x 1 x 1e-11 plates: the union is thinner than the length of its own rounding, whose change of the volume is
            // that of the thin parts
            List<DMesh3> plates = RotatedThinPlates();
            DMesh3 plateA = plates[0], plateB = plates[1];
            ExactMeshBoolean op = Run(plates, o => o.RecordCertificate = true, true);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, op.Status);
            Assert.True(SolidBooleanPipeline.OnlyThinComponents(op.Rounding));
            // (the default limit of 0.1 %: the rounding moved 0.7 %)
            Consumed plain = Consume(PipeWith(EQ, plates.ToArray()), op, new List<int> { 0, 1 }, -1, false, needThin: false, floor: 0);
            Assert.Single(Failures(plain));
            Consumed explained = Consume(PipeWith(EQ, plates.ToArray()), op, new List<int> { 0, 1 }, -1, false, needThin: true, floor: 0);
            Assert.Empty(Failures(explained));
            Assert.NotEqual(0.0, explained.ThinExplained);
        }

        [Fact]
        public void ANodeWhoseTopologyChanged_IsReportedByTopologyPreservation_UnlessTheRoundingRemovedComponents()
        {
            DMesh3 a = Cube(0, 0, 0), b = Cube(5, 0, 0);
            ExactMeshBoolean op = Run(new List<DMesh3> { a, b }, o => o.RecordCertificate = true);
            Assert.NotNull(op.CertificateAssembled);
            Assert.Empty(Failures(Consume(PipeWith(TP, a, b), op, new List<int> { 0, 1 }, -1, false)));
            // no rounding repair ran, so nothing was removed (ARoundingThatRemovedAComponent_... covers the other case)
            Assert.True(op.Rounding == null || op.Rounding.RemovedComponentInfos.Count == 0);
            // a result of one component less than the exact surface is reported, with the name of the node
            op.Result = Cube(0, 0, 0);
            Consumed c = Consume(PipeWith(TP, a, b), op, new List<int> { 0, 1 }, -1, false, label: "batch leaf 9");
            Assert.Single(Failures(c));
            Assert.StartsWith("TopologyPreservation (batch leaf 9", Failures(c)[0]);
            Assert.True(c.Clock.IsRunning);
        }

        static DMesh3 Rotated(DMesh3 m, Vector3d about, Vector3d axis, double degrees)
        {
            var c = new DMesh3(m);
            MeshTransforms.Rotate(c, about, Quaterniond.AxisAngleD(axis.Normalized, degrees));
            return c;
        }

        [Fact]
        public void ARoundingThatRemovedAComponent_IsAllowedForByTopologyPreservation()
        {
            // a large rotated box with a rotated micro box (1e-8) beside it and another rotated box: the rounding of the union removes the micro box
            DMesh3 big = Rotated(Box(P(-10, -10, -10), P(10, 10, 10)), Vector3d.Zero, P(0.3, 0.5, 0.81), 23);
            DMesh3 micro = Rotated(Box(P(12 - 1e-8, -1e-8, -1e-8), P(12 + 1e-8, 1e-8, 1e-8)), P(12, 0, 0), P(0.3, 0.5, 0.81), 23);
            var first = new DMesh3(big);
            MeshEditor.Append(first, micro);
            DMesh3 second = Rotated(Box(P(-6.5, -7.8, -8.3), P(9.5, 8.2, 7.7)), Vector3d.Zero, P(-0.6, 0.4, 0.7), 31);
            ExactMeshBoolean op = Run(new List<DMesh3> { first, second }, o => o.RecordCertificate = true, true);
            Assert.NotNull(op.Rounding);
            Assert.True(op.Rounding.RemovedComponentInfos.Count > 0, "the fixture should lose its micro component");
            Consumed c = Consume(PipeWith(TP, first, second), op, new List<int> { 0, 1 }, -1, false);
            Assert.True(c.Ok);
            Assert.Empty(Failures(c));
            // without the removals counted the difference of the topology would be reported: the snapshots differ by the removed component
            TopologySnapshotProbe(op);
        }

        static void TopologySnapshotProbe(ExactMeshBoolean op)
        {
            var eT = SolidBooleanPipeline.MeasureTopology(op.CertificateAssembled);
            var rT = SolidBooleanPipeline.MeasureTopology(op.Result);
            string why;
            Assert.False(SolidBooleanPipeline.TopologyMatches(eT, rT, 0, out why));
            Assert.True(SolidBooleanPipeline.TopologyMatches(eT, rT, op.Rounding.RemovedComponentInfos.Count, out why), why);
        }

        // ---- the tree of a batched union ----

        static double VolumeOf(DMesh3 m)
        {
            double v = 0;
            foreach (int t in m.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                m.GetTriVertices(t, ref a, ref b, ref c);
                v += a.Dot(b.Cross(c)) / 6;
            }
            return v;
        }

        // n unit cubes in a row, each shifted by 0.5 against the one before: the union has the volume 0.5 * (n - 1) + 1
        static List<DMesh3> Chain(int n, bool reversedOrder = false)
        {
            var list = new List<DMesh3>();
            for (int i = 0; i < n; ++i)
                list.Add(Cube(0.5 * (reversedOrder ? n - 1 - i : i), 0, 0));
            return list;
        }

        [Theory]
        [InlineData(3, new[] { 2 }, 1)]
        [InlineData(4, new[] { 2, 2 }, 1)]
        [InlineData(5, new[] { 3, 2 }, 1)]
        [InlineData(16, new[] { 8, 8 }, 1)]
        [InlineData(17, new[] { 15, 2 }, 1)]
        [InlineData(33, new[] { 16, 15, 2 }, 2)]
        [InlineData(65, new[] { 16, 16, 16, 15, 2 }, 4)]
        public void ForceBatched_BuildsTheLeavesAndTheMergesOfTheTree(int n, int[] leafSizes, int merges)
        {
            var leaves = new List<int>();
            int mergeCount = 0;
            var p = new SolidBooleanPipeline(Chain(n, true), U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                BatchOpObserverForTests = (op, label) => {
                    if (label.StartsWith("batch leaf")) leaves.Add(op.Meshes.Count);
                    else { ++mergeCount; Assert.Equal(2, op.Meshes.Count); }
                }
            };
            Assert.True(p.Compute(), p.Status + ": " + p.Error);
            Assert.Equal(leafSizes, leaves.ToArray());
            Assert.Equal(merges, mergeCount);
            Assert.True(p.Result.IsClosed());
            Assert.Equal(0.5 * (n - 1) + 1, VolumeOf(p.Result), 9);
            Assert.True(p.Report.Clean, p.Report.NotCleanReason);
        }

        // ---- the group offsets of the inputs, as a leaf and a merge pass them on ----

        static DMesh3 Tagged(DMesh3 m, int tag)
        {
            m.EnableTriangleGroups(tag);
            foreach (int t in m.TriangleIndices())
                m.SetTriangleGroup(t, tag);
            return m;
        }

        static HashSet<int> GroupsOf(DMesh3 m) => new HashSet<int>(m.TriangleIndices().Select(t => m.GetTriangleGroup(t)));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheGroupOffsets_OfTheRawOperandOfAMerge_AreAppliedAlsoToTheFirstInputAndAShortArray(bool shortArray)
        {
            // the first input is the last in Morton order: it is the raw right operand of the merge (its pipeline index is 0)
            Func<int[], SolidBooleanPipeline> make = offsets => new SolidBooleanPipeline(new List<DMesh3> {
                    Tagged(Cube(1.0, 0, 0), 1), Tagged(Cube(0.5, 0, 0), 2), Tagged(Cube(0, 0, 0), 3) }, U) {
                PreserveTriangleGroups = true, GroupOffsets = offsets, BatchUnion = SolidBooleanPipeline.BatchUnionModes.Off };
            int[] given = shortArray ? new[] { 10, 20 } : new[] { 10, 20, 30 };
            SolidBooleanPipeline single = make(given);
            Assert.True(single.Compute(), single.Error);
            HashSet<int> expected = GroupsOf(single.Result);
            Assert.Equal(shortArray ? new HashSet<int> { 11, 22, 3 } : new HashSet<int> { 11, 22, 33 }, expected);
            SolidBooleanPipeline batched = make(given);
            batched.BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched;
            var labels = new List<string>();
            batched.BatchOpObserverForTests = (op, label) => labels.Add(label);
            Assert.True(batched.Compute(), batched.Error);
            Assert.Equal(new[] { "batch leaf 1", "batch merge 1" }, labels.ToArray());
            Assert.Equal(expected, GroupsOf(batched.Result));
        }

        // ---- the report of a batched run ----

        [Fact]
        public void TheRoundingVolumes_OfABatchedRun_AreTheRootsAndTheSumOfTheChangesOfAllNodes()
        {
            List<DMesh3> plates = RotatedThinPlates();
            DMesh3 plateA = plates[0], plateB = plates[1];
            var ops = new List<ExactMeshBoolean>();
            var p = new SolidBooleanPipeline(new List<DMesh3> { plateA, plateB, Cube(200, 0, 0, 2), Cube(201, 0, 0, 2) }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.RoundingVolume,
                MaxRoundingVolumeChange = double.PositiveInfinity,
                BatchOpObserverForTests = (op, label) => ops.Add(op)
            };
            Assert.True(p.Compute(), p.Status + ": " + p.Error);
            Assert.Equal(3, ops.Count);
            double net = 0;
            foreach (ExactMeshBoolean op in ops)
                if (op.Rounding != null)
                    net += op.Rounding.VolumeAfter - op.Rounding.VolumeBefore;
            Assert.NotEqual(0.0, net);
            ExactMeshBoolean root = ops[ops.Count - 1];
            double after = root.Rounding != null ? root.Rounding.VolumeAfter : SolidBooleanPipeline.ComponentShiftedVolume(p.Result);
            Assert.Equal(after, p.Report.RoundingVolumeAfter);
            Assert.Equal(after - net, p.Report.RoundingVolumeBefore, 12);
        }

        [Fact]
        public void AnInsideOutInput_OfABatchedRun_IsCountedInTheReport_OrRefused()
        {
            Func<SolidBooleanPipeline> make = () => new SolidBooleanPipeline(new List<DMesh3> {
                    Cube(0, 0, 0), Cube(0.5, 0, 0), Reversed(Cube(1.0, 0, 0)), Cube(1.5, 0, 0), Cube(2.0, 0, 0) }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched };
            SolidBooleanPipeline refused = make();
            Assert.False(refused.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, refused.Status);
            Assert.Equal(1, refused.Report.InsideOutCells);
            SolidBooleanPipeline allowed = make();
            allowed.AllowInsideOutInputs = true;
            Assert.True(allowed.Compute(), allowed.Error);
            Assert.Equal(1, allowed.Report.InsideOutCells);
            Assert.Equal(0, allowed.Report.InsideOutUndecided);
        }

        // ---- when the union is batched ----

        static bool HasBatchStep(SolidBooleanPipeline p) => p.Report.Route.Any(r => r.Name == "BatchUnion");
        static bool Batched(SolidBooleanPipeline p) => p.Report.Route.Any(r => r.Name == "BatchUnion" && r.Change.Contains("Morton-ordered"));

        [Fact]
        public void TrackFaceProvenance_KeepsTheUnionSinglePass_AndSaysSoWhereBatchingWasAskedOrLikely()
        {
            Func<int, SolidBooleanPipeline.BatchUnionModes, SolidBooleanPipeline> run = (n, mode) => {
                var p = new SolidBooleanPipeline(Chain(n), U) { BatchUnion = mode, TrackFaceProvenance = true };
                Assert.True(p.Compute(), p.Error);
                return p;
            };
            // forced, or from the number of inputs on that Auto would look at (24): the step names the refusal; fewer inputs: no step
            SolidBooleanPipeline forced = run(4, SolidBooleanPipeline.BatchUnionModes.ForceBatched);
            Assert.True(HasBatchStep(forced));
            Assert.False(Batched(forced));
            Assert.True(HasBatchStep(run(SolidBooleanPipeline.BatchUnionMinInputs, SolidBooleanPipeline.BatchUnionModes.Auto)));
            Assert.True(HasBatchStep(run(SolidBooleanPipeline.BatchUnionMinInputs + 1, SolidBooleanPipeline.BatchUnionModes.Auto)));
            Assert.False(HasBatchStep(run(SolidBooleanPipeline.BatchUnionMinInputs - 1, SolidBooleanPipeline.BatchUnionModes.Auto)));
            Assert.False(HasBatchStep(run(4, SolidBooleanPipeline.BatchUnionModes.Auto)));
            // the result is the single arrangement's: provenance is there
            Assert.NotNull(forced.ResultProvenance);
        }

        [Fact]
        public void Auto_BatchesFromAMeanDegreeOfEleven_AndNotBelow()
        {
            // two groups of 12 cubes that all overlap each other (shifted by a little), far apart: every input meets 11 others, the mean degree is 11 exactly
            Func<int, List<DMesh3>> groups = perGroup => {
                var list = new List<DMesh3>();
                for (int g = 0; g < 2; ++g)
                    for (int i = 0; i < perGroup; ++i)
                        list.Add(Cube(100 * g + 0.01 * i, 0.003 * i, 0.002 * i));
                return list;
            };
            List<DMesh3> eleven = groups(12);
            Assert.Equal(SolidBooleanPipeline.BatchUnionMinMeanDegree, SolidBooleanPipeline.ComputeBatchUnionMeanDegree(eleven));
            var p = new SolidBooleanPipeline(eleven, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto };
            Assert.True(p.Compute(), p.Status + ": " + p.Error);
            Assert.True(Batched(p), "mean degree 11 is batched");
            // 11 per group (mean degree 10) with the same number of inputs: 22 are too few for Auto; 12 + 12 with one group member apart: below 11
            List<DMesh3> below = groups(12);
            below[0] = Cube(-50, 0, 0);
            Assert.True(SolidBooleanPipeline.ComputeBatchUnionMeanDegree(below) < SolidBooleanPipeline.BatchUnionMinMeanDegree);
            var q = new SolidBooleanPipeline(below, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.Auto };
            Assert.True(q.Compute(), q.Status + ": " + q.Error);
            Assert.False(Batched(q));
            Assert.True(HasBatchStep(q));
        }

        [Fact]
        public void TheFirstInput_AsTheRawRightOperandOfAMerge_IsCheckedForBeingInsideOut()
        {
            // input 0 is the last in Morton order (the largest x): it is the raw right operand of the merge, with the pipeline index 0
            Func<SolidBooleanPipeline> make = () => new SolidBooleanPipeline(new List<DMesh3> {
                    Reversed(Cube(1.0, 0, 0)), Cube(0.5, 0, 0), Cube(0, 0, 0) }, U) { BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched };
            SolidBooleanPipeline p = make();
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, p.Status);
            Assert.Equal(1, p.Report.InsideOutCells);
        }
    }
}
