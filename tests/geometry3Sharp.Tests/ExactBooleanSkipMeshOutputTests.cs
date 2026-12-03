using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using g3;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;
using Fx = geometry3Sharp.Tests.ExactBooleanGradientTests;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// ExactMeshBoolean.SkipMeshOutput: classification equivalence against the full path,
    /// BooleanVolumeGradient bit-identity, Similarity.All() invariance, reuse, parallel vs serial determinism,
    /// precondition enforcement, open-input diagnostics, and default-off bit-identity.
    /// </summary>
    public class ExactBooleanSkipMeshOutputTests
    {
        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        static void AssertValidClosedMesh(DMesh3 mesh, bool allowEmpty = false)
        {
            Assert.NotNull(mesh);
            if (!allowEmpty)
                Assert.True(mesh.TriangleCount > 0);
            if (mesh.TriangleCount > 0)
                Assert.True(mesh.IsClosed());
            Assert.True(mesh.CheckValidity(true, FailMode.ReturnOnly));
            foreach (Vector3d p in mesh.Vertices())
                Assert.True(p.IsFinite);
        }

        static string MeshBits(DMesh3 mesh)
        {
            var sb = new StringBuilder();
            sb.Append(mesh.VertexCount).Append(':').Append(mesh.TriangleCount).Append('|');
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d p = mesh.GetVertex(vid);
                sb.Append(vid).Append(':')
                  .Append(BitConverter.DoubleToInt64Bits(p.x)).Append(',')
                  .Append(BitConverter.DoubleToInt64Bits(p.y)).Append(',')
                  .Append(BitConverter.DoubleToInt64Bits(p.z)).Append(';');
            }
            sb.Append('|');
            foreach (int tid in mesh.TriangleIndices()) {
                Index3i t = mesh.GetTriangle(tid);
                sb.Append(tid).Append(':').Append(t.a).Append(',').Append(t.b).Append(',').Append(t.c).Append(';');
            }
            return sb.ToString();
        }

        static void AppendExactPoint(StringBuilder sb, ExactPoint3 p)
        {
            System.Numerics.BigInteger x = p.X, y = p.Y, z = p.Z, w = p.W;
            if (w.Sign < 0) { x = -x; y = -y; z = -z; w = -w; }
            var g = System.Numerics.BigInteger.GreatestCommonDivisor(
                System.Numerics.BigInteger.GreatestCommonDivisor(System.Numerics.BigInteger.Abs(x), System.Numerics.BigInteger.Abs(y)),
                System.Numerics.BigInteger.GreatestCommonDivisor(System.Numerics.BigInteger.Abs(z), w));
            if (g > 1) { x /= g; y /= g; z /= g; w /= g; }
            sb.Append(x).Append('/').Append(y).Append('/').Append(z).Append('/').Append(w);
        }

        static string ClassificationBits(ExactMeshBoolean b)
        {
            var sb = new StringBuilder();
            var arr = b.Arrangement;
            var output = arr.Output;
            sb.Append(output.Count).Append('|');
            for (int i = 0; i < output.Count; ++i) {
                var ot = output[i];
                AppendExactPoint(sb, arr.Exact(ot.A)); sb.Append(',');
                AppendExactPoint(sb, arr.Exact(ot.B)); sb.Append(',');
                AppendExactPoint(sb, arr.Exact(ot.C)); sb.Append(',');
                sb.Append(ot.Source).Append(';');
            }
            sb.Append('|');
            for (int i = 0; i < b.CertificateKeep.Length; ++i)
                sb.Append(b.CertificateKeep[i] ? '1' : '0').Append(b.CertificateFlip[i] ? '1' : '0');
            sb.Append('|');
            for (int i = 0; i < b.CertificateFront.Length; ++i) {
                int[] f = b.CertificateFront[i];
                if (f == null) { sb.Append("n;"); continue; }
                for (int k = 0; k < f.Length; ++k) sb.Append(f[k]).Append(',');
                sb.Append(';');
            }
            sb.Append('|');
            if (b.StacksPerPiece != null) {
                for (int i = 0; i < b.StacksPerPiece.Length; ++i) {
                    List<int> st = b.StacksPerPiece[i];
                    if (st == null) { sb.Append("n;"); continue; }
                    for (int k = 0; k < st.Count; ++k) sb.Append(st[k]).Append(',');
                    sb.Append(';');
                }
            }
            return sb.ToString();
        }

        static string GradientBits(BooleanVolumeGradient g)
        {
            var sb = new StringBuilder();
            void A(double x) => sb.Append(BitConverter.DoubleToInt64Bits(x)).Append(',');
            void AV(Vector3d v) { A(v.x); A(v.y); A(v.z); }
            A(g.Volume); A(g.VolumeBound);
            for (int m = 0; m < g.Gradient.Length; ++m)
                for (int v = 0; v < g.Gradient[m].Length; ++v) {
                    AV(g.Gradient[m][v]);
                    AV(g.GradientBound[m][v]);
                }
            sb.Append('|').Append(g.Contacts.Count).Append('|');
            foreach (var c in g.Contacts) {
                A(c.Area);
                sb.Append(c.Sheets).Append(':');
                foreach (int m in c.Meshes) sb.Append(m).Append(',');
                sb.Append(':').Append(c.Alternatives.Length).Append(';');
                foreach (var alt in c.Alternatives) {
                    foreach (var t in alt) {
                        sb.Append(t.Mesh).Append('/').Append(t.Vertex).Append('/');
                        AV(t.Value); AV(t.Bound);
                    }
                    sb.Append('|');
                }
            }
            return sb.ToString();
        }

        static void AssertClassificationEqual(ExactMeshBoolean full, ExactMeshBoolean skipped)
        {
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, full.Status);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, skipped.Status);
            Assert.Null(skipped.Error);
            Assert.Null(skipped.Result);
            Assert.Null(skipped.Rounding);
            Assert.False(skipped.RoundingClean);
            Assert.Null(skipped.ResultExactVertices);
            Assert.Null(skipped.ResultProvenance);
            Assert.Null(skipped.RoundingProvenance);
            Assert.Null(skipped.CertificateAssembled);
            Assert.Equal(0, skipped.Contacts);
            Assert.Equal(0, skipped.RemovedVertices);
            Assert.True(skipped.PhaseMilliseconds.ContainsKey("classification"));
            Assert.False(skipped.PhaseMilliseconds.ContainsKey("assembly"));
            Assert.False(skipped.PhaseMilliseconds.ContainsKey("rounding"));
            Assert.True(full.PhaseMilliseconds.ContainsKey("assembly"));

            Assert.Equal(full.ExactWinding, skipped.ExactWinding);
            Assert.Equal(full.ExactWindingA, skipped.ExactWindingA);
            Assert.Equal(full.ExactWindingB, skipped.ExactWindingB);
            Assert.Equal(full.InsideOutCells, skipped.InsideOutCells);
            Assert.Equal(full.InsideOutUndecided, skipped.InsideOutUndecided);
            Assert.Equal(ClassificationBits(full), ClassificationBits(skipped));

            var gFull = new BooleanVolumeGradient(full);
            var gSkip = new BooleanVolumeGradient(skipped);
            Assert.True(gFull.Compute(), gFull.Error);
            Assert.True(gSkip.Compute(), gSkip.Error);
            Assert.Equal(GradientBits(gFull), GradientBits(gSkip));
        }

        static DMesh3 Sphere(int edgeVertices, Vector3d scale, Vector3d shift)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { EdgeVertices = edgeVertices, Radius = 1 }.Generate().MakeDMesh();
            foreach (int v in m.VertexIndices()) {
                Vector3d p = m.GetVertex(v);
                m.SetVertex(v, new Vector3d(p.x * scale.x, p.y * scale.y, p.z * scale.z) + shift);
            }
            return m;
        }

        static DMesh3 OpenSquarePatch()
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(-0.5, -0.5, 0.5));
            int v1 = m.AppendVertex(new Vector3d(1.5, -0.5, 0.5));
            int v2 = m.AppendVertex(new Vector3d(1.5, 1.5, 0.5));
            int v3 = m.AppendVertex(new Vector3d(-0.5, 1.5, 0.5));
            m.AppendTriangle(v0, v1, v2);
            m.AppendTriangle(v0, v2, v3);
            return m;
        }

        [Fact]
        public void Classification_WithSkipMeshOutput_EqualsClassificationWithout()
        {
            // 1. Pairwise booleans across rotated boxes, flush contacts, and disjoint empty intersection
            var pairs = new (string name, DMesh3 a, DMesh3 b, Ops op)[] {
                ("rotated_union", Fx.Unit(), Fx.RotatedBox(), Ops.Union),
                ("rotated_inter", Fx.Unit(), Fx.RotatedBox(), Ops.Intersection),
                ("rotated_diff", Fx.Unit(), Fx.RotatedBox(), Ops.Difference),
                ("flush_union", Fx.Unit(), BooleanFuzzShapes.Box(0.5, 0.25, 0.5, 1.5, 0.75, 1), Ops.Union),
                ("flush_diff", Fx.Unit(), BooleanFuzzShapes.Box(0.5, 0.25, 0.5, 1.5, 0.75, 1), Ops.Difference),
                ("empty_inter", Fx.Unit(), BooleanFuzzShapes.Box(5, 5, 5, 6, 6, 6), Ops.Intersection),
            };
            foreach (var (name, a, b, op) in pairs) {
                var full = new ExactMeshBoolean(a, b, op) {
                    RetainClassification = true,
                    CountInsideOutCells = true,
                };
                var skip = new ExactMeshBoolean(a, b, op) {
                    RetainClassification = true,
                    SkipMeshOutput = true,
                    CountInsideOutCells = true,
                };
                Assert.True(full.Compute(), full.Error);
                Assert.True(skip.Compute(), skip.Error);
                bool isEmpty = name == "empty_inter";
                AssertValidClosedMesh(full.Result, allowEmpty: isEmpty);
                if (isEmpty)
                    Assert.Equal(0, full.Result.TriangleCount);
                AssertClassificationEqual(full, skip);
            }

            // 2. N-ary AtLeast(2) over 3 meshes (including flush contact)
            var meshes = new[] {
                Fx.Unit(),
                Fx.RotatedBox(),
                BooleanFuzzShapes.Box(0.5, 0.25, 0.5, 1.5, 0.75, 1),
            };
            var fullN = new ExactMeshBoolean(meshes, ExactMeshBoolean.AtLeast(2)) { RetainClassification = true };
            var skipN = new ExactMeshBoolean(meshes, ExactMeshBoolean.AtLeast(2)) { RetainClassification = true, SkipMeshOutput = true };
            Assert.True(fullN.Compute(), fullN.Error);
            Assert.True(skipN.Compute(), skipN.Error);
            AssertValidClosedMesh(fullN.Result);
            AssertClassificationEqual(fullN, skipN);

            // 3. Inverted box exercises nonzero InsideOutCells == 1 with SkipMeshOutput = true
            DMesh3 inverted = new DMesh3(Fx.RotatedBox());
            inverted.ReverseOrientation();
            var invFull = new ExactMeshBoolean(Fx.Unit(), inverted, Ops.Union) { RetainClassification = true, CountInsideOutCells = true };
            var invSkip = new ExactMeshBoolean(Fx.Unit(), inverted, Ops.Union) { RetainClassification = true, SkipMeshOutput = true, CountInsideOutCells = true };
            Assert.True(invFull.Compute(), invFull.Error);
            Assert.True(invSkip.Compute(), invSkip.Error);
            Assert.Equal(1, invFull.InsideOutCells);
            Assert.Equal(1, invSkip.InsideOutCells);
            AssertClassificationEqual(invFull, invSkip);
        }

        [Fact]
        public void PreconditionAndErrors_FailClosedBeforeWork()
        {
            DMesh3 a = Fx.Unit(), b = Fx.RotatedBox();

            // 1. Default SkipMeshOutput is false and produces a valid closed result
            var def = new ExactMeshBoolean(a, b, Ops.Union);
            Assert.False(def.SkipMeshOutput);
            Assert.True(def.Compute(), def.Error);
            AssertValidClosedMesh(def.Result);

            // 2. SkipMeshOutput = true without RetainClassification fails immediately with InvalidInput
            var bad = new ExactMeshBoolean(a, b, Ops.Union) { SkipMeshOutput = true };
            Assert.False(bad.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.InvalidInput, bad.Status);
            Assert.Contains("RetainClassification", bad.Error);
            Assert.Null(bad.Result);
            Assert.Null(bad.Arrangement);
            Assert.Null(bad.CertificateKeep);
            Assert.Null(bad.StacksPerPiece);
            Assert.False(bad.PhaseMilliseconds.ContainsKey("classification"));

            // 3. Open input refused identically with AllowOpenMeshes = false
            DMesh3 open = OpenSquarePatch();
            var openRefused = new ExactMeshBoolean(a, open, Ops.Difference) { RetainClassification = true, SkipMeshOutput = true };
            Assert.False(openRefused.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.OpenInput, openRefused.Status);
            Assert.Null(openRefused.Result);

            // 4. Open cutting plane with AllowOpenMeshes = true preserves OpenInputsWithoutEffect (kills removing openWithoutEffect = classifiedWithoutEffect)
            var openFull = new ExactMeshBoolean(a, open, Ops.Difference) { AllowOpenMeshes = true, RetainClassification = true };
            var openSkip = new ExactMeshBoolean(a, open, Ops.Difference) { AllowOpenMeshes = true, RetainClassification = true, SkipMeshOutput = true };
            Assert.True(openFull.Compute(), openFull.Error);
            Assert.True(openSkip.Compute(), openSkip.Error);
            Assert.Equal(new[] { 1 }, openFull.OpenInputsWithoutEffect.ToArray());
            Assert.Equal(openFull.OpenInputsWithoutEffect.ToArray(), openSkip.OpenInputsWithoutEffect.ToArray());
            Assert.Null(openSkip.Result);

            // 5. Cancellation before Compute stops with Cancelled
            using (var cts = new CancellationTokenSource()) {
                cts.Cancel();
                var canc = new ExactMeshBoolean(a, b, Ops.Union) {
                    RetainClassification = true,
                    SkipMeshOutput = true,
                    Cancellation = cts.Token,
                };
                Assert.False(canc.Compute());
                Assert.Equal(ExactMeshBoolean.BooleanStatus.Cancelled, canc.Status);
                Assert.Null(canc.Result);
            }

            // 6. StrictRounding + RecordCertificate + TrackFaceProvenance with SkipMeshOutput = true: assembly/rounding are skipped cleanly
            var opts = new ExactMeshBoolean(a, b, Ops.Difference) {
                RetainClassification = true,
                SkipMeshOutput = true,
                StrictRounding = true,
                RecordCertificate = true,
                TrackFaceProvenance = true,
                ComputeExactVertices = true,
            };
            Assert.True(opts.Compute(), opts.Error);
            Assert.Null(opts.Result);
            Assert.Null(opts.Rounding);
            Assert.Null(opts.ResultProvenance);
            Assert.Null(opts.ResultExactVertices);
            Assert.Null(opts.CertificateAssembled);
            Assert.NotNull(opts.CertificateKeep);
        }

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void Similarities_All_ClassificationAndVolumeGradientMatchFullRun(string simName)
        {
            Similarity s = Similarity.ByName(simName);
            DMesh3 a0 = Fx.Unit(), b0 = Fx.RotatedBox();
            DMesh3 a = Invariance.Transformed(a0, s), b = Invariance.Transformed(b0, s);

            foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                var full = new ExactMeshBoolean(a, b, op) { RetainClassification = true };
                var skip = new ExactMeshBoolean(a, b, op) { RetainClassification = true, SkipMeshOutput = true };
                Assert.True(full.Compute(), full.Error);
                Assert.True(skip.Compute(), skip.Error);
                AssertValidClosedMesh(full.Result);
                AssertClassificationEqual(full, skip);

                if (s.IsExact) {
                    var unitSkip = new ExactMeshBoolean(a0, b0, op) { RetainClassification = true, SkipMeshOutput = true };
                    Assert.True(unitSkip.Compute(), unitSkip.Error);
                    var g0 = new BooleanVolumeGradient(unitSkip);
                    var gS = new BooleanVolumeGradient(skip);
                    Assert.True(g0.Compute(), g0.Error);
                    Assert.True(gS.Compute(), gS.Error);
                    double s2 = s.Scale * s.Scale;
                    double s3 = s2 * s.Scale;
                    Assert.Equal(g0.Volume * s3, gS.Volume);
                    Assert.Equal(g0.VolumeBound * s3, gS.VolumeBound);
                    for (int m = 0; m < 2; ++m)
                        for (int v = 0; v < g0.Gradient[m].Length; ++v)
                            for (int k = 0; k < 3; ++k) {
                                Assert.Equal(g0.Gradient[m][v][k] * s2, gS.Gradient[m][v][k]);
                                Assert.Equal(g0.GradientBound[m][v][k] * s2, gS.GradientBound[m][v][k]);
                            }
                }
            }
        }

        [Fact]
        public void Reuse_TogglingSkipMeshOutputAndRetainClassification_ResetsCleanlyAndMatchesBits()
        {
            DMesh3 a = Fx.Unit(), b = Fx.RotatedBox();
            var op = new ExactMeshBoolean(a, b, Ops.Difference);

            // Step 1: default full run
            Assert.True(op.Compute(), op.Error);
            AssertValidClosedMesh(op.Result);
            Assert.Null(op.CertificateKeep);
            Assert.Null(op.StacksPerPiece);
            string meshBits1 = MeshBits(op.Result);

            // Step 2: RetainClassification + SkipMeshOutput
            op.RetainClassification = true;
            op.SkipMeshOutput = true;
            Assert.True(op.Compute(), op.Error);
            Assert.Null(op.Result);
            Assert.Null(op.Rounding);
            Assert.NotNull(op.CertificateKeep);
            Assert.NotNull(op.StacksPerPiece);
            string clsBits1 = ClassificationBits(op);
            var g1 = new BooleanVolumeGradient(op);
            Assert.True(g1.Compute(), g1.Error);
            string gradBits1 = GradientBits(g1);

            // Step 3: invalid combination clears stale classification and StacksPerPiece
            op.RetainClassification = false;
            op.SkipMeshOutput = true;
            Assert.False(op.Compute());
            Assert.Equal(ExactMeshBoolean.BooleanStatus.InvalidInput, op.Status);
            Assert.Null(op.Result);
            Assert.Null(op.Arrangement);
            Assert.Null(op.CertificateKeep);
            Assert.Null(op.CertificateFlip);
            Assert.Null(op.CertificateFront);
            Assert.Null(op.StacksPerPiece);

            // Step 4: back to default full run -> bit-identical mesh to step 1
            op.SkipMeshOutput = false;
            Assert.True(op.Compute(), op.Error);
            AssertValidClosedMesh(op.Result);
            Assert.Equal(meshBits1, MeshBits(op.Result));

            // Step 5: back to RetainClassification + SkipMeshOutput -> bit-identical classification & gradient to step 2
            op.RetainClassification = true;
            op.SkipMeshOutput = true;
            Assert.True(op.Compute(), op.Error);
            Assert.Null(op.Result);
            Assert.Equal(clsBits1, ClassificationBits(op));
            var g2 = new BooleanVolumeGradient(op);
            Assert.True(g2.Compute(), g2.Error);
            Assert.Equal(gradBits1, GradientBits(g2));
        }

        [Fact]
        public void Determinism_SerialEqualsParallel_AndRepeatedRunsBitIdentical()
        {
            var cases = new (DMesh3 a, DMesh3 b, Ops op)[] {
                (Sphere(8, Vector3d.One, Vector3d.Zero), Sphere(8, new Vector3d(0.9, 0.85, 0.8), new Vector3d(0.45, 0.2, 0.15)), Ops.Difference),
                (Fx.Unit(), BooleanFuzzShapes.Box(0.5, 0.25, 0.5, 1.5, 0.75, 1), Ops.Union),
            };

            foreach (var (a, b, op) in cases) {
                (string cls, string grad) RunOnce(bool serial)
                {
                    bool prev = gParallel.SerialOnThisThread;
                    gParallel.SerialOnThisThread = serial;
                    try {
                        var bo = new ExactMeshBoolean(a, b, op) { RetainClassification = true, SkipMeshOutput = true };
                        Assert.True(bo.Compute(), bo.Error);
                        Assert.Null(bo.Result);
                        var g = new BooleanVolumeGradient(bo);
                        Assert.True(g.Compute(), g.Error);
                        return (ClassificationBits(bo), GradientBits(g));
                    } finally {
                        gParallel.SerialOnThisThread = prev;
                    }
                }

                var serialRes = RunOnce(serial: true);
                for (int r = 0; r < 3; ++r) {
                    var parRes = RunOnce(serial: false);
                    Assert.Equal(serialRes.cls, parRes.cls);
                    Assert.Equal(serialRes.grad, parRes.grad);
                }
            }
        }

        [Fact]
        public void IntersectEachAndDifferenceEach_ForceSkipMeshOutputOff()
        {
            DMesh3 a = Fx.Unit();
            var bodies = new[] {
                Fx.RotatedBox(),
                BooleanFuzzShapes.Box(0.5, 0.25, 0.25, 1.5, 0.75, 0.75),
            };

            var interStatus = new ExactMeshBoolean.BooleanStatus[bodies.Length];
            DMesh3[] interResults = ExactMeshBoolean.IntersectEach(a, bodies,
                b => { b.RetainClassification = true; b.SkipMeshOutput = true; }, interStatus);
            for (int i = 0; i < bodies.Length; ++i) {
                Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, interStatus[i]);
                Assert.NotNull(interResults[i]);
                AssertValidClosedMesh(interResults[i]);
                Assert.True(interResults[i].TriangleCount > 0);
            }

            var diffStatus = new ExactMeshBoolean.BooleanStatus[bodies.Length];
            DMesh3[] diffResults = ExactMeshBoolean.DifferenceEach(a, bodies,
                b => { b.RetainClassification = true; b.SkipMeshOutput = true; }, diffStatus);
            for (int i = 0; i < bodies.Length; ++i) {
                Assert.Equal(ExactMeshBoolean.BooleanStatus.Success, diffStatus[i]);
                Assert.NotNull(diffResults[i]);
                AssertValidClosedMesh(diffResults[i]);
                Assert.True(diffResults[i].TriangleCount > 0);
            }
        }

        [Fact]
        public void LazyExactMesh_Round_ForcesSkipMeshOutputOff()
        {
            DMesh3 a = Fx.Unit(), b = Fx.RotatedBox();
            DMesh3 res = ExactMesh.FromDMesh(a).Union(ExactMesh.FromDMesh(b))
                .Round(op => { op.RetainClassification = true; op.SkipMeshOutput = true; });
            Assert.NotNull(res);
            AssertValidClosedMesh(res);
            Assert.True(res.TriangleCount > 0);
        }
    }
}
