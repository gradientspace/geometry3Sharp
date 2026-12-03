using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;
using Ops = g3.ExactMeshBoolean.Operations;
using H = geometry3Sharp.Tests.MetamorphicGapHelpers;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Metamorphic and differential gap suite (Brief A, R1 &amp; R2):
    ///   - R1: 3-solid associativity ((A u B) u C = A u (B u C), (A n B) n C = A n (B n C)),
    ///         double difference A \ (A \ B) = A n B, partition (A \ B) u (A n B) = A,
    ///         and De Morgan in a bounding box, on ExactMeshBoolean (+ BooleanCertificate) and SolidBooleanPipeline.
    ///   - R2: SolidBooleanPipeline vs ExactMeshBoolean (same solid + certificate) on non-convex, touching,
    ///         coplanar, rotated and far-offset inputs; n-ary BatchUnion (Off/Auto/ForceBatched) vs sequential chain.
    /// PR-tier smoke tests stay under 5 s per case; Nightly sweeps rotate seeds daily via MetamorphicGapHelpers.
    /// </summary>
    public class MetamorphicGapBooleanTests
    {
        readonly ITestOutputHelper output;
        public MetamorphicGapBooleanTests(ITestOutputHelper output) { this.output = output; }

        static DMesh3 RunExact(DMesh3 a, DMesh3 b, Ops op, string tag, bool verifyCert, bool allowRemovedParts, bool requireClean, List<string> failures)
        {
            var sw = Stopwatch.StartNew();
            ExactMeshBoolean eb;
            BooleanCertificate cert = null;
            if (verifyCert) {
                cert = BooleanCertificate.Run(new DMesh3(a), new DMesh3(b), op, out eb,
                    x => { if (op == Ops.Intersection) x.CullOutsideA = false; });
            } else {
                eb = new ExactMeshBoolean(new DMesh3(a), new DMesh3(b), op);
                eb.Compute();
            }
            if (sw.Elapsed.TotalSeconds > H.SingleOpLimitSeconds)
                failures.Add($"{tag}: ExactMeshBoolean took {sw.Elapsed.TotalSeconds:F2}s (> {H.SingleOpLimitSeconds}s)");
            if (eb.Status != ExactMeshBoolean.BooleanStatus.Success || eb.Result == null) {
                failures.Add($"{tag}: ExactMeshBoolean failed: {eb.Status} {eb.Error}");
                return null;
            }
            if (cert != null) {
                string cr = cert.Check();
                if (cr != "" && !(allowRemovedParts && cr.StartsWith(BooleanFuzzCheck.RemovedPartsVerdict, StringComparison.Ordinal)))
                    failures.Add($"{tag}: certificate failed: {cr}");
                if (cert.Uncovered != 0)
                    failures.Add($"{tag}: certificate has {cert.Uncovered} uncovered triangles");
            }
            if (!H.AllFinite(eb.Result))
                failures.Add($"{tag}: ExactMeshBoolean result has non-finite vertex");
            else if (eb.Result.TriangleCount > 0 && (!eb.Result.IsClosed() || !eb.Result.CheckValidity(false, FailMode.ReturnOnly)))
                failures.Add($"{tag}: ExactMeshBoolean result not closed/valid");
            if (eb.RoundingClean) {
                string cl = H.CheckSolidMesh(eb.Result, allowEmpty: true, allowDegenerate: false, allowContacts: true);
                if (cl != "") failures.Add($"{tag}: ExactMeshBoolean RoundingClean=true but {cl}");
            } else if (requireClean) {
                failures.Add($"{tag}: ExactMeshBoolean reported RoundingClean=false on clean input");
            }
            return eb.Result;
        }

        static DMesh3 RunPipe(DMesh3 a, DMesh3 b, Ops op, string tag, bool allowDocumentedRefusal, List<string> failures)
        {
            var sw = Stopwatch.StartNew();
            var p = new SolidBooleanPipeline(new DMesh3(a), new DMesh3(b), op);
            bool ok = p.Compute();
            if (sw.Elapsed.TotalSeconds > H.SingleOpLimitSeconds)
                failures.Add($"{tag}: SolidBooleanPipeline took {sw.Elapsed.TotalSeconds:F2}s (> {H.SingleOpLimitSeconds}s)");
            if (!ok || p.Status != SolidBooleanPipeline.PipelineStatus.Success) {
                if (!allowDocumentedRefusal || !BooleanFuzzCheck.PipelineRefusalIsDocumented(p.Status, p.BooleanStatus))
                    failures.Add($"{tag}: SolidBooleanPipeline failure: {p.Status}/{p.BooleanStatus} {p.Error}");
                return null;
            }
            if (p.Result.TriangleCount > 0 && !p.Report.Clean && !p.Report.OnlyContacts)
                failures.Add($"{tag}: pipeline Success with broken result: {p.Report.ResultKind} '{p.Report.NotCleanReason}'");
            string cl = H.CheckSolidMesh(p.Result, allowEmpty: true, allowDegenerate: false, allowContacts: true);
            if (cl != "") failures.Add($"{tag}: pipeline result check failed: {cl}");
            return p.Result;
        }

        static (DMesh3 A, DMesh3 B, DMesh3 C, bool isSliver) BuildTriple(string name)
        {
            switch (name) {
                case "coplanar-rot":
                    return (
                        QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2),
                        QuadBooleanScenarioShapes.Box(new Vector3d(0.5, 0.5, 0), new Vector3d(1.5, 1.5, 1), 2),
                        H.Rotated(QuadBooleanScenarioShapes.Box(new Vector3d(0.2, 0.2, 0.2), new Vector3d(1.2, 1.2, 1.2), 2), new Vector3d(1, 1, 1), 27, new Vector3d(0.7, 0.7, 0.7)),
                        false);
                case "touching-2e-20":
                    return (
                        QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2),
                        QuadBooleanScenarioShapes.Box(new Vector3d(1.0 - Math.Pow(2, -20), 0, 0), new Vector3d(2, 1, 1), 2),
                        H.Shifted(H.LShape(1.1, 1.1, 0.8), new Vector3d(0.4, 0.2, 0.1)),
                        false);
                case "cyl-torus-profile":
                    return (
                        QuadBooleanScenarioShapes.Cylinder(new Vector3d(0, 0, -0.6), new Vector3d(0, 0, 0.6), 0.45, 8, 1),
                        CurvedSolids.Torus(0.65, 0.22, new Vector3d(0.2, 0.1, 0), 8, 6),
                        H.Shifted(ProfileInput.Build(6, 1), new Vector3d(-0.3, -0.3, -0.3)),
                        false);
                case "far-offset-hollow":
                    return (
                        H.Shifted(H.HollowBox(1.0, 0.5), H.FarOffset),
                        H.Shifted(H.Rotated(H.LShape(1.0, 1.0, 0.7), new Vector3d(1, 2, 3), 23, Vector3d.Zero), H.FarOffset),
                        H.Shifted(QuadBooleanScenarioShapes.Cylinder(new Vector3d(0.2, 0.2, -1.1), new Vector3d(0.2, 0.2, 1.1), 0.35, 10, 1), H.FarOffset),
                        false);
                case "sliver-L-rot":
                    return (
                        BooleanOracle.SliverSplit(QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2), 2, 18, 3),
                        H.Shifted(H.LShape(1.0, 1.0, 0.8), new Vector3d(0.3, 0.3, 0.1)),
                        H.Rotated(QuadBooleanScenarioShapes.Box(new Vector3d(0.1, 0.1, 0.1), new Vector3d(1.1, 1.1, 1.1), 2), new Vector3d(0, 1, 2), 19, new Vector3d(0.5, 0.5, 0.5)),
                        true);
                default:
                    throw new ArgumentException(name);
            }
        }

        static List<string> CheckUnionAssociativity(string name, DMesh3 A, DMesh3 B, DMesh3 C, bool usePipe, bool verifyCert, bool isSliver, bool allowRefusal, int seed, out int checkedCount)
        {
            var failures = new List<string>();
            checkedCount = 0;
            string eng = usePipe ? "Pipe" : "Exact";
            Func<DMesh3, DMesh3, Ops, string, DMesh3> Op = (x, y, op, t) =>
                (x == null || y == null) ? null : (usePipe ? RunPipe(x, y, op, t, allowRefusal, failures) : RunExact(x, y, op, t, verifyCert, isSliver, requireClean: !isSliver && !allowRefusal, failures));

            DMesh3 abU = Op(A, B, Ops.Union, $"{eng}/{name}/AuB");
            DMesh3 lhsU = Op(abU, C, Ops.Union, $"{eng}/{name}/(AuB)uC");
            DMesh3 bcU = Op(B, C, Ops.Union, $"{eng}/{name}/BuC");
            DMesh3 rhsU = Op(A, bcU, Ops.Union, $"{eng}/{name}/Au(BuC)");
            if (lhsU != null && rhsU != null) {
                checkedCount++;
                string d = H.CheckSameSolid(lhsU, rhsU, H.RoundingPosTol(lhsU, rhsU) * 3, seed, $"{eng}/{name}/UnionAssoc", checkSurface: false);
                if (d != "") failures.Add(d);
            }
            return failures;
        }

        static List<string> CheckIntersectionAssociativity(string name, DMesh3 A, DMesh3 B, DMesh3 C, bool usePipe, bool verifyCert, bool isSliver, bool allowRefusal, int seed, out int checkedCount)
        {
            var failures = new List<string>();
            checkedCount = 0;
            string eng = usePipe ? "Pipe" : "Exact";
            Func<DMesh3, DMesh3, Ops, string, DMesh3> Op = (x, y, op, t) =>
                (x == null || y == null) ? null : (usePipe ? RunPipe(x, y, op, t, allowRefusal, failures) : RunExact(x, y, op, t, verifyCert, isSliver, requireClean: !isSliver && !allowRefusal, failures));

            DMesh3 abI = Op(A, B, Ops.Intersection, $"{eng}/{name}/AnB");
            DMesh3 lhsI = Op(abI, C, Ops.Intersection, $"{eng}/{name}/(AnB)nC");
            DMesh3 bcI = Op(B, C, Ops.Intersection, $"{eng}/{name}/BnC");
            DMesh3 rhsI = Op(A, bcI, Ops.Intersection, $"{eng}/{name}/An(BnC)");
            if (lhsI != null && rhsI != null) {
                checkedCount++;
                // Axis-aligned dyadic touching-2e-20 produces an exact ~4.2e-7-volume slab; use a tight tolerance
                // (volTol ~1e-9 << 4.2e-7) and probe the slab interior directly so the check is non-vacuous.
                bool tightSlab = name == "touching-2e-20";
                double tol = tightSlab ? 1e-10 : H.RoundingPosTol(lhsI, rhsI) * 3;
                string d = H.CheckSameSolid(lhsI, rhsI, tol, seed + 100, $"{eng}/{name}/InterAssoc", checkSurface: tightSlab);
                if (d != "") failures.Add(d);
                if (tightSlab) {
                    var pSlab = new Vector3d(1.0 - Math.Pow(2, -21), 0.45, 0.45);
                    if (!(new DMeshAABBTree3(lhsI, true).WindingNumber(pSlab) > 0.5))
                        failures.Add($"{eng}/{name}/InterAssoc: lhsI missing slab interior midpoint");
                    if (!(new DMeshAABBTree3(rhsI, true).WindingNumber(pSlab) > 0.5))
                        failures.Add($"{eng}/{name}/InterAssoc: rhsI missing slab interior midpoint");
                }
            }
            return failures;
        }

        static List<string> CheckPairIdentities(string name, DMesh3 A, DMesh3 B, bool usePipe, bool verifyCert, bool isSliver, bool allowRefusal, int seed, out int checkedCount)
        {
            var failures = new List<string>();
            checkedCount = 0;
            string eng = usePipe ? "Pipe" : "Exact";
            Func<DMesh3, DMesh3, Ops, string, DMesh3> Op = (x, y, op, t) =>
                (x == null || y == null) ? null : (usePipe ? RunPipe(x, y, op, t, allowRefusal, failures) : RunExact(x, y, op, t, verifyCert, isSliver, requireClean: !isSliver && !allowRefusal, failures));

            DMesh3 abU = Op(A, B, Ops.Union, $"{eng}/{name}/AuB");
            DMesh3 abI = Op(A, B, Ops.Intersection, $"{eng}/{name}/AnB");
            DMesh3 aMinusB = Op(A, B, Ops.Difference, $"{eng}/{name}/A-B");

            // 3) Double difference A \ (A \ B) == A n B and partition (A \ B) u (A n B) == A
            DMesh3 doubleDiff = Op(A, aMinusB, Ops.Difference, $"{eng}/{name}/A-(A-B)");
            if (doubleDiff != null && abI != null) {
                checkedCount++;
                bool tightSlab = name == "touching-2e-20";
                double tol = tightSlab ? 1e-10 : H.RoundingPosTol(doubleDiff, abI) * 3;
                string d = H.CheckSameSolid(doubleDiff, abI, tol, seed + 200, $"{eng}/{name}/DoubleDiff", checkSurface: tightSlab);
                if (d != "") failures.Add(d);
                if (tightSlab) {
                    var pSlab = new Vector3d(1.0 - Math.Pow(2, -21), 0.5, 0.5);
                    if (!(new DMeshAABBTree3(doubleDiff, true).WindingNumber(pSlab) > 0.5))
                        failures.Add($"{eng}/{name}/DoubleDiff: doubleDiff missing slab interior midpoint");
                    if (!(new DMeshAABBTree3(abI, true).WindingNumber(pSlab) > 0.5))
                        failures.Add($"{eng}/{name}/DoubleDiff: abI missing slab interior midpoint");
                }
            }
            DMesh3 part = Op(aMinusB, abI, Ops.Union, $"{eng}/{name}/(A-B)u(AnB)");
            if (part != null) {
                checkedCount++;
                string d = H.CheckSameSolid(part, A, H.RoundingPosTol(part, A) * 3, seed + 300, $"{eng}/{name}/Partition", checkSurface: false);
                if (d != "") failures.Add(d);
            }

            // 4) De Morgan in bounding box U: U \ (A u B) == (U \ A) n (U \ B)
            AxisAlignedBox3d bb = H.TriBounds(A); bb.Contain(H.TriBounds(B));
            Vector3d pad = bb.Diagonal * 0.25 + Vector3d.One * (0.1 * bb.MaxDim);
            DMesh3 U = QuadBooleanScenarioShapes.Box(bb.Min - pad, bb.Max + pad, 2);
            DMesh3 lhsDM = Op(U, abU, Ops.Difference, $"{eng}/{name}/U-(AuB)");
            DMesh3 ua = Op(U, A, Ops.Difference, $"{eng}/{name}/U-A");
            DMesh3 ub = Op(U, B, Ops.Difference, $"{eng}/{name}/U-B");
            DMesh3 rhsDM = Op(ua, ub, Ops.Intersection, $"{eng}/{name}/(U-A)n(U-B)");
            if (lhsDM != null && rhsDM != null) {
                checkedCount++;
                string d = H.CheckSameSolid(lhsDM, rhsDM, H.RoundingPosTol(lhsDM, rhsDM) * 3, seed + 400, $"{eng}/{name}/DeMorganUnion", checkSurface: false);
                if (d != "") failures.Add(d);
            }
            return failures;
        }

        // ------------------------------------------------------------------ PR-tier smoke tests (R1 & R2)

        [Theory]
        [InlineData("coplanar-rot", false)]
        [InlineData("coplanar-rot", true)]
        [InlineData("touching-2e-20", false)]
        [InlineData("touching-2e-20", true)]
        [InlineData("cyl-torus-profile", false)]
        [InlineData("far-offset-hollow", true)]
        [InlineData("sliver-L-rot", false)]
        public void R1_BooleanAlgebra_UnionAssociativity(string name, bool usePipe)
        {
            var (A, B, C, isSliver) = BuildTriple(name);
            List<string> failures = CheckUnionAssociativity(name, A, B, C, usePipe, verifyCert: !isSliver, isSliver: isSliver, allowRefusal: false, seed: name.Length * 17 + (usePipe ? 1 : 0), out int checkedCount);
            Assert.True(failures.Count == 0, string.Join("\n", failures));
            Assert.Equal(1, checkedCount);
        }

        [Theory]
        [InlineData("coplanar-rot", false)]
        [InlineData("coplanar-rot", true)]
        [InlineData("touching-2e-20", false)]
        [InlineData("touching-2e-20", true)]
        [InlineData("cyl-torus-profile", false)]
        [InlineData("far-offset-hollow", true)]
        [InlineData("sliver-L-rot", false)]
        public void R1_BooleanAlgebra_IntersectionAssociativity(string name, bool usePipe)
        {
            var (A, B, C, isSliver) = BuildTriple(name);
            List<string> failures = CheckIntersectionAssociativity(name, A, B, C, usePipe, verifyCert: !isSliver, isSliver: isSliver, allowRefusal: false, seed: name.Length * 17 + (usePipe ? 1 : 0), out int checkedCount);
            Assert.True(failures.Count == 0, string.Join("\n", failures));
            Assert.Equal(1, checkedCount);
        }

        [Theory]
        [InlineData("coplanar-rot", false)]
        [InlineData("coplanar-rot", true)]
        [InlineData("touching-2e-20", false)]
        [InlineData("touching-2e-20", true)]
        [InlineData("cyl-torus-profile", false)]
        [InlineData("far-offset-hollow", true)]
        [InlineData("sliver-L-rot", false)]
        public void R1_BooleanAlgebra_DoubleDiff_Partition_DeMorgan(string name, bool usePipe)
        {
            var (A, B, _, isSliver) = BuildTriple(name);
            List<string> failures = CheckPairIdentities(name, A, B, usePipe, verifyCert: !isSliver, isSliver: isSliver, allowRefusal: false, seed: name.Length * 17 + (usePipe ? 1 : 0), out int checkedCount);
            Assert.True(failures.Count == 0, string.Join("\n", failures));
            Assert.Equal(3, checkedCount);
        }

        [Theory]
        [InlineData("nonconvex-L-torus")]
        [InlineData("coplanar-L-box")]
        [InlineData("touching-2e-15")]
        [InlineData("far-offset-box-cyl")]
        [InlineData("profile-cyl-coplanar")]
        [InlineData("tpms-box")]
        public void R2_PipelineVsExact_SameSolid_AndCertificate(string name)
        {
            DMesh3 A, B;
            switch (name) {
                case "nonconvex-L-torus":
                    A = H.LShape(1.2, 1.2, 0.8);
                    B = CurvedSolids.Torus(0.6, 0.22, new Vector3d(0.6, 0.6, 0.4), 10, 8);
                    break;
                case "coplanar-L-box":
                    A = H.LShape(1.0, 1.0, 0.6);
                    B = QuadBooleanScenarioShapes.Box(new Vector3d(0.3, 0.3, 0), new Vector3d(1.2, 1.2, 0.6), 2);
                    break;
                case "touching-2e-15":
                    A = QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2);
                    B = QuadBooleanScenarioShapes.Box(new Vector3d(1.0 - Math.Pow(2, -15), 0.1, 0), new Vector3d(2, 1.1, 1), 2);
                    break;
                case "far-offset-box-cyl": {
                    var hole = new ExactMeshBoolean(
                        QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2),
                        QuadBooleanScenarioShapes.Cylinder(new Vector3d(0.5, 0.5, -0.2), new Vector3d(0.5, 0.5, 1.2), 0.25, 12, 1),
                        Ops.Difference);
                    Assert.True(hole.Compute());
                    A = H.Shifted(hole.Result, H.FarOffset);
                    B = H.Shifted(H.Rotated(H.LShape(1, 1, 0.6), new Vector3d(1, 1, 0), 33, Vector3d.Zero), H.FarOffset);
                    break;
                }
                case "profile-cyl-coplanar":
                    A = ProfileInput.Build(8, 2);
                    B = QuadBooleanScenarioShapes.Cylinder(Vector3d.Zero, new Vector3d(0, 0, 1.0), 0.35, 12, 1);
                    break;
                default:
                    A = H.TpmsBox(TpmsType.SchwarzP, 6);
                    B = QuadBooleanScenarioShapes.Box(new Vector3d(0.2, 0.2, 0.2), new Vector3d(0.8, 0.8, 0.8), 2);
                    break;
            }

            var failures = new List<string>();
            int compared = 0;
            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                string tag = $"{name}/{op}";
                DMesh3 ex = RunExact(A, B, op, tag, verifyCert: name != "tpms-box", allowRemovedParts: false, requireClean: true, failures);
                DMesh3 pi = RunPipe(A, B, op, tag, allowDocumentedRefusal: false, failures);
                if (ex != null && pi != null) {
                    compared++;
                    string same = H.CheckSameSolid(ex, pi, H.RoundingPosTol(ex, pi), name.Length + (int)op, tag, checkSurface: true);
                    if (same != "") failures.Add(same);
                }
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures));
            Assert.Equal(3, compared);
        }

        [Theory]
        [InlineData("coplanar-L-chain")]
        [InlineData("touching-boxes")]
        [InlineData("far-rotated-mix")]
        [InlineData("dense-24-auto")]
        public void R2_BatchUnion_AutoAndForceBatched_MatchesSequential(string name)
        {
            List<DMesh3> meshes;
            switch (name) {
                case "coplanar-L-chain":
                    meshes = Enumerable.Range(0, 6).Select(i => H.Shifted(H.LShape(1.0, 1.0, 0.6), new Vector3d(i * 0.65, (i % 2) * 0.3, 0))).ToList();
                    break;
                case "touching-boxes":
                    meshes = Enumerable.Range(0, 6).Select(i => QuadBooleanScenarioShapes.Box(new Vector3d(i * 1.0, (i % 2) * 0.25, 0), new Vector3d(i * 1.0 + 1.0, (i % 2) * 0.25 + 1.0, 1.0), 2)).ToList();
                    break;
                case "far-rotated-mix":
                    meshes = Enumerable.Range(0, 5).Select(i => {
                        DMesh3 m = i % 2 == 0
                            ? QuadBooleanScenarioShapes.Cylinder(new Vector3d(0, 0, -0.5), new Vector3d(0, 0, 0.5), 0.4, 10, 1)
                            : H.LShape(0.9, 0.9, 0.6);
                        m = H.Rotated(m, new Vector3d(1, i + 1, 2), 25 * i, Vector3d.Zero);
                        return H.Shifted(m, H.FarOffset + new Vector3d(i * 0.5, (i % 3) * 0.3, 0));
                    }).ToList();
                    break;
                default:
                    meshes = Enumerable.Range(0, 24).Select(i => {
                        var rng = new Random(900 + i);
                        Vector3d c = new Vector3d((i % 4) * 0.45, ((i / 4) % 3) * 0.45, (i / 12) * 0.45);
                        DMesh3 b = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.4, 0.4, 0.4)) }.Generate().MakeDMesh();
                        b = H.Rotated(b, new Vector3d(rng.NextDouble() + 0.1, rng.NextDouble() + 0.1, rng.NextDouble() + 0.1), rng.NextDouble() * 90, Vector3d.Zero);
                        return H.Shifted(b, c);
                    }).ToList();
                    break;
            }

            DMesh3 seq = new DMesh3(meshes[0]);
            for (int i = 1; i < meshes.Count; ++i) {
                var step = new SolidBooleanPipeline(seq, new DMesh3(meshes[i]), Ops.Union);
                Assert.True(step.Compute() && step.Status == SolidBooleanPipeline.PipelineStatus.Success, $"{name} seq step {i}: {step.Status} {step.Error}");
                seq = step.Result;
            }
            Assert.Equal("", H.CheckSolidMesh(seq, allowEmpty: false, allowContacts: true));

            foreach (var mode in new[] { SolidBooleanPipeline.BatchUnionModes.Off, SolidBooleanPipeline.BatchUnionModes.Auto, SolidBooleanPipeline.BatchUnionModes.ForceBatched }) {
                var p = new SolidBooleanPipeline(meshes.Select(m => new DMesh3(m)).ToList(), Ops.Union) {
                    BatchUnion = mode,
                    Verification = SolidBooleanPipeline.VerificationModes.Standard
                };
                Assert.True(p.Compute() && p.Status == SolidBooleanPipeline.PipelineStatus.Success, $"{name}/{mode}: {p.Status} {p.Error}");
                bool tookBatch = p.Report.Route.Any(s => s.Name == "BatchUnion" && s.Change != null && s.Change.IndexOf("Morton-ordered", StringComparison.Ordinal) >= 0);
                if (mode == SolidBooleanPipeline.BatchUnionModes.Off)
                    Assert.False(tookBatch, $"{name}/Off unexpectedly took BatchUnion route");
                else if (mode == SolidBooleanPipeline.BatchUnionModes.ForceBatched || name == "dense-24-auto")
                    Assert.True(tookBatch, $"{name}/{mode} did not take batched union route (route: {string.Join("; ", p.Report.Route.Select(s => s.Name + ":" + s.Change))})");
                Assert.Equal("", H.CheckSolidMesh(p.Result, allowEmpty: false, allowContacts: true));
                Assert.Equal("", H.CheckSameSolid(seq, p.Result, H.RoundingPosTol(seq, p.Result) * meshes.Count, name.Length + (int)mode, $"{name}/{mode}", checkSurface: false));
            }
        }

        // ------------------------------------------------------------------ Nightly rotating-seed sweep

        /// <summary>
        /// Nightly (Category=Nightly: multi-seed metamorphic &amp; differential sweep of R1, R2, R4, R7, and R8 over
        /// random procedural triples, rotated/touching/coplanar/far-offset placements, multi-body BatchUnion, winding
        /// grids/octrees, geodesics, and QualityMesh2; runs ~25-35 s (&gt; 10 s Nightly threshold, well within the
        /// 90-minute nightly job budget).
        /// Seeds rotate daily via MetamorphicGapHelpers.ResolveNightlyBase (override with G3_METAMORPHIC_NIGHTLY_BASE).
        /// </summary>
        [Fact, Trait("Category", "Nightly")]
        public void Nightly_R1R2_BooleanAlgebraAndDifferential_SeedsOfTheDay()
        {
            int baseSeed = H.ResolveNightlyBase(
                DateTime.UtcNow,
                Environment.GetEnvironmentVariable(H.NightlyOverrideVariable),
                Environment.GetEnvironmentVariable(NightlySeeds.OverrideVariable));
            string header = $"R1/R2/R4/R7/R8 nightly base seed {baseSeed} (repeat with {H.NightlyOverrideVariable}={baseSeed})";
            output.WriteLine(header);

            var failures = new List<string>();
            var wall = Stopwatch.StartNew();
            int ran = 0, completedAlgebra = 0, completedDiff = 0, completedBatch = 0;
            for (int i = 0; i < 40 && wall.Elapsed.TotalMinutes < 3.0; ++i, ++ran) {
                int seed = baseSeed + i;
                var rng = new Random(seed * 4099 + 7);
                bool far = (i % 4 == 3);
                bool isSliver = (i % 5 == 0);
                Vector3d shift = far ? H.FarOffset : Vector3d.Zero;

                DMesh3 a = H.SeededSolid(seed * 3 + 0, allowSlivers: isSliver);
                DMesh3 b = H.SeededSolid(seed * 3 + 1, allowSlivers: false);
                DMesh3 c = H.SeededSolid(seed * 3 + 2, allowSlivers: false);
                Vector3d ca = H.TriBounds(a).Center;
                double kShift = (i % 3 == 0) ? Math.Pow(2, -(10 + rng.Next(25))) : (0.15 + 0.35 * rng.NextDouble());
                b = H.Shifted(b, ca - H.TriBounds(b).Center + new Vector3d(kShift, 0.1 * rng.NextDouble(), 0));
                c = H.Shifted(c, ca - H.TriBounds(c).Center + new Vector3d(0, 0.25 * rng.NextDouble(), 0.2 * rng.NextDouble()));
                if (far) { a = H.Shifted(a, shift); b = H.Shifted(b, shift); c = H.Shifted(c, shift); }

                bool usePipe = (i % 2 == 1);
                List<string> f = CheckUnionAssociativity("seed-" + seed, a, b, c, usePipe, verifyCert: false, isSliver: isSliver, allowRefusal: true, seed, out int cU);
                f.AddRange(CheckIntersectionAssociativity("seed-" + seed, a, b, c, usePipe, verifyCert: false, isSliver: isSliver, allowRefusal: true, seed, out int cI));
                f.AddRange(CheckPairIdentities("seed-" + seed, a, b, usePipe, verifyCert: false, isSliver: isSliver, allowRefusal: true, seed, out int cPair));
                completedAlgebra += cU + cI + cPair;
                if (f.Count > 0) failures.Add($"seed {seed}: " + string.Join("; ", f));

                // Differential: pipeline vs exact on (A, B) for one operation
                Ops op = (Ops)(i % 3);
                var df = new List<string>();
                DMesh3 ex = RunExact(a, b, op, $"diff-{seed}/{op}", verifyCert: false, allowRemovedParts: isSliver, requireClean: false, df);
                DMesh3 pi = RunPipe(a, b, op, $"diff-{seed}/{op}", allowDocumentedRefusal: true, df);
                if (ex != null && pi != null) {
                    completedDiff++;
                    string same = H.CheckSameSolid(ex, pi, H.RoundingPosTol(ex, pi), seed, $"diff-{seed}/{op}", checkSurface: false);
                    if (same != "") df.Add(same);
                }
                if (df.Count > 0) failures.Add($"seed {seed} diff: " + string.Join("; ", df));

                // Multi-body BatchUnion (ForceBatched vs sequential) every 5th seed
                if (i % 5 == 0) {
                    var parts = new List<DMesh3> { new DMesh3(a), new DMesh3(b), new DMesh3(c), H.Shifted(new DMesh3(b), new Vector3d(0.2, -0.2, 0.15)) };
                    DMesh3 seq = new DMesh3(parts[0]);
                    bool seqOk = true;
                    for (int k = 1; k < parts.Count && seqOk; ++k) {
                        var step = new SolidBooleanPipeline(seq, new DMesh3(parts[k]), Ops.Union);
                        if (!step.Compute() || step.Status != SolidBooleanPipeline.PipelineStatus.Success) {
                            if (!BooleanFuzzCheck.PipelineRefusalIsDocumented(step.Status, step.BooleanStatus))
                                failures.Add($"seed {seed} batch seq step {k}: {step.Status}/{step.BooleanStatus}");
                            seqOk = false;
                        } else {
                            seq = step.Result;
                        }
                    }
                    if (seqOk) {
                        var bp = new SolidBooleanPipeline(parts.Select(m => new DMesh3(m)).ToList(), Ops.Union) {
                            BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched
                        };
                        if (bp.Compute() && bp.Status == SolidBooleanPipeline.PipelineStatus.Success) {
                            completedBatch++;
                            string cl = H.CheckSolidMesh(bp.Result, allowEmpty: false, allowContacts: true);
                            if (cl != "") failures.Add($"seed {seed} batch unclean: {cl}");
                            string same = H.CheckSameSolid(seq, bp.Result, H.RoundingPosTol(seq, bp.Result) * parts.Count, seed, $"seed {seed} batch", checkSurface: false);
                            if (same != "") failures.Add(same);
                        } else if (!BooleanFuzzCheck.PipelineRefusalIsDocumented(bp.Status, bp.BooleanStatus)) {
                            failures.Add($"seed {seed} batch failed: {bp.Status}/{bp.BooleanStatus} {bp.Error}");
                        }
                    }
                }

                // Rotating-seed R4/R7/R8 differential checks folded here so every Nightly test exceeds 10 s
                if (i % 2 == 0)
                    MetamorphicGapDifferentialTests.CheckSeedR4R7R8(seed + 200, far, i % 4 == 0, failures);
            }
            output.WriteLine($"Ran {ran} R1/R2/R4/R7/R8 seeds in {wall.Elapsed} (algebra={completedAlgebra}, diff={completedDiff}, batch={completedBatch})");
            Assert.True(failures.Count == 0, header + ":\n" + string.Join("\n", failures.Take(10)));
            Assert.True(ran >= 10, header + ": too few seeds ran (" + ran + ")");
            Assert.True(completedAlgebra >= ran * 3, header + ": too many skipped algebraic checks (" + completedAlgebra + ")");
            Assert.True(completedDiff >= ran / 2, header + ": too many skipped pipeline-vs-exact checks (" + completedDiff + ")");
            Assert.True(completedBatch >= 1, header + ": no nightly BatchUnion check completed");
        }
    }
}
