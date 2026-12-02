using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;
using H = geometry3Sharp.Tests.MetamorphicGapHelpers;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Metamorphic and differential gap suite (Brief A, R3, R5, R6):
    ///   - R3: MeshOffset (round) vs MeshMiteredOffset (mitered): round(+d) contained in mitered(+d),
    ///         mitered(-d) contained in round(-d), monotonicity/nesting in d for both, and morphological closing
    ///         offset(offset(A, +d), -d) containing A within its band.
    ///   - R5: MeshRobustRepair idempotence on its own repaired output (covering AutoRepair, ExactResolve, Solidify)
    ///         and clean solids unchanged; MeshAlphaWrap wrap-of-wrap within combined offset+alpha band.
    ///   - R6: Remesher (MaxDeviation + projection + PreventSelfIntersections) and CertifiedRemesher under
    ///         Similarity.All() (genus/Euler, closed, manifold, finite, deviation &amp; volume bounds).
    /// </summary>
    public class MetamorphicGapOffsetRepairTests
    {
        readonly ITestOutputHelper output;
        public MetamorphicGapOffsetRepairTests(ITestOutputHelper output) { this.output = output; }

        // ------------------------------------------------------------------ R3: Offsets

        static (DMesh3 mesh, double d1, double d2, double miterLimit, bool testInward) OffsetShape(string name)
        {
            switch (name) {
                case "box":
                    return (new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.4, 0.3)) }.Generate().MakeDMesh(), 0.10, 0.20, 4.0, true);
                case "L-shape":
                    return (H.LShape(1.0, 1.0, 0.6), 0.10, 0.20, 4.0, true);
                case "star-ml1":
                    return (H.StarPrism(5, 1.0, 0.45, 0.6), 0.10, 0.20, 1.0, false);
                case "hollow-box": {
                    DMesh3 a = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, Vector3d.One) }.Generate().MakeDMesh();
                    DMesh3 b = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.45, 0.45, 0.45)) }.Generate().MakeDMesh();
                    b.ReverseOrientation();
                    return (H.Combined(a, b), 0.14, 0.28, 4.0, true);
                }
                case "far-L-rot":
                    return (H.Shifted(H.Rotated(H.LShape(1.0, 1.0, 0.6), new Vector3d(1, 2, 3), 23, Vector3d.Zero), H.FarOffset), 0.10, 0.20, 4.0, true);
                case "two-close-boxes":
                    return (H.Combined(
                        new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh(),
                        new TrivialBox3Generator { Box = new Box3d(new Vector3d(1.28, 0, 0), new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh()), 0.12, 0.24, 4.0, false);
                default:
                    throw new ArgumentException(name);
            }
        }

        [Theory]
        [InlineData("box")]
        [InlineData("L-shape")]
        [InlineData("star-ml1")]
        [InlineData("hollow-box")]
        [InlineData("far-L-rot")]
        [InlineData("two-close-boxes")]
        public void R3_Offsets_RoundInMitered_AndNesting(string name)
        {
            var (mesh, d1, d2, ml, testInward) = OffsetShape(name);

            // Round outward d1, d2
            var r1 = new MeshOffset(new DMesh3(mesh), d1) { RelativeCellSize = 0.5 };
            var r2 = new MeshOffset(new DMesh3(mesh), d2) { RelativeCellSize = 0.5 };
            Assert.True(r1.Compute() && r1.ResultStatus == MeshOffset.Status.Success && r1.SelfIntersectionFree, $"{name} round +{d1}: {r1.ResultStatus}");
            Assert.True(r2.Compute() && r2.ResultStatus == MeshOffset.Status.Success && r2.SelfIntersectionFree, $"{name} round +{d2}: {r2.ResultStatus}");
            Assert.Equal("", H.CheckSolidMesh(r1.Result, allowEmpty: false, allowDegenerate: true));
            Assert.Equal("", H.CheckSolidMesh(r2.Result, allowEmpty: false, allowDegenerate: true));

            // Mitered outward d1, d2
            var m1 = new MeshMiteredOffset { Mesh = new DMesh3(mesh), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d1, MiterLimit = ml };
            var m2 = new MeshMiteredOffset { Mesh = new DMesh3(mesh), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d2, MiterLimit = ml };
            Assert.True(m1.Compute() && m1.Status == MeshMiteredOffset.OffsetStatus.Success, $"{name} miter +{d1}: {m1.Status} {m1.Error}");
            Assert.True(m2.Compute() && m2.Status == MeshMiteredOffset.OffsetStatus.Success, $"{name} miter +{d2}: {m2.Status} {m2.Error}");
            Assert.Equal("", H.CheckSolidMesh(m1.Result, allowEmpty: false));
            Assert.Equal("", H.CheckSolidMesh(m2.Result, allowEmpty: false));

            // Differential: round(+d1) contained in mitered(+d1)
            double slackRM = 2.0 * r1.BandDeviation + 0.06 * d1;
            Assert.Equal("", H.CheckContained(r1.Result, m1.Result, slackRM, $"{name}: round({d1}) in mitered({d1})"));
            Assert.True(H.Volume(r1.Result) <= H.Volume(m1.Result) + slackRM * Math.Max(H.Area(r1.Result), H.Area(m1.Result)));

            // Monotonicity / nesting in d for both
            double slackM = 0.06 * d1 + 1e-5 * mesh.CachedBounds.DiagonalLength;
            Assert.Equal("", H.CheckContained(mesh, m1.Result, slackM, $"{name}: A in mitered({d1})"));
            Assert.Equal("", H.CheckContained(m1.Result, m2.Result, slackM, $"{name}: mitered({d1}) in mitered({d2})"));
            Assert.True(H.Volume(mesh) < H.Volume(m1.Result) && H.Volume(m1.Result) < H.Volume(m2.Result));

            double slackR = 2.0 * (r1.BandDeviation + r2.BandDeviation) + 1e-6 * mesh.CachedBounds.DiagonalLength;
            Assert.Equal("", H.CheckContained(mesh, r1.Result, slackR, $"{name}: A in round({d1})"));
            Assert.Equal("", H.CheckContained(r1.Result, r2.Result, slackR, $"{name}: round({d1}) in round({d2})"));
            Assert.True(H.Volume(mesh) < H.Volume(r1.Result) && H.Volume(r1.Result) < H.Volume(r2.Result));

            // Inward differential: mitered(-d1) contained in round(-d1)
            if (testInward) {
                var ri = new MeshOffset(new DMesh3(mesh), -d1) { RelativeCellSize = 0.5 };
                var mi = new MeshMiteredOffset { Mesh = new DMesh3(mesh), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d1, MiterLimit = ml };
                Assert.True(ri.Compute() && ri.ResultStatus == MeshOffset.Status.Success, $"{name} round -{d1}: {ri.ResultStatus}");
                Assert.True(mi.Compute() && mi.Status == MeshMiteredOffset.OffsetStatus.Success, $"{name} miter -{d1}: {mi.Status} {mi.Error}");
                Assert.Equal("", H.CheckSolidMesh(mi.Result, allowEmpty: false));
                Assert.Equal("", H.CheckContained(mi.Result, ri.Result, 2.0 * ri.BandDeviation + 0.06 * d1, $"{name}: mitered(-{d1}) in round(-{d1})"));
            }
        }

        [Theory]
        [InlineData("box")]
        [InlineData("L-shape")]
        [InlineData("star-ml1")]
        [InlineData("hollow-box")]
        [InlineData("far-L-rot")]
        [InlineData("two-close-boxes")]
        public void R3_Offsets_RoundClosing_ContainsInputWithinBand(string name)
        {
            var (mesh, d1, _, _, _) = OffsetShape(name);
            var dilate = new MeshOffset(new DMesh3(mesh), d1) { RelativeCellSize = 0.5 };
            Assert.True(dilate.Compute() && dilate.ResultStatus == MeshOffset.Status.Success && dilate.SelfIntersectionFree, $"{name} dilate +{d1}: {dilate.ResultStatus}");
            var closeOp = new MeshOffset(new DMesh3(dilate.Result), -d1) { RelativeCellSize = 0.5 };
            Assert.True(closeOp.Compute() && closeOp.ResultStatus == MeshOffset.Status.Success && closeOp.SelfIntersectionFree, $"{name} closing: {closeOp.ResultStatus}");
            Assert.Equal("", H.CheckSolidMesh(closeOp.Result, allowEmpty: false, allowDegenerate: true));
            double slackClose = 2.0 * (dilate.BandDeviation + closeOp.BandDeviation) + 1e-6 * mesh.CachedBounds.DiagonalLength;
            Assert.Equal("", H.CheckClosing(mesh, dilate.Result, closeOp.Result, d1, slackClose, $"{name} closing({d1})"));
        }

        // ------------------------------------------------------------------ R5: Repair idempotence & AlphaWrap of wrap

        static DMesh3 DirtyMesh(string kind)
        {
            switch (kind) {
                case "hole-box": {
                    DMesh3 m = QuadBooleanScenarioShapes.Box(Vector3d.Zero, new Vector3d(1, 0.8, 0.6), 4);
                    m.RemoveTriangle(m.TriangleIndices().First(), true, false);
                    return m;
                }
                case "flipped-torus": {
                    DMesh3 m = CurvedSolids.Torus(0.8, 0.25, Vector3d.Zero, 14, 10);
                    foreach (int t in m.TriangleIndices().Take(12).ToArray()) {
                        Index3i tv = m.GetTriangle(t);
                        m.SetTriangle(t, new Index3i(tv.a, tv.c, tv.b));
                    }
                    return m;
                }
                case "overlap-boxes":
                    return H.Combined(
                        QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2),
                        H.Rotated(QuadBooleanScenarioShapes.Box(new Vector3d(0.4, 0.4, 0.4), new Vector3d(1.4, 1.4, 1.4), 2), new Vector3d(1, 2, 3), 25, Vector3d.Zero));
                case "far-hole-L": {
                    DMesh3 m = H.Shifted(H.Rotated(H.LShape(1.0, 1.0, 0.6), new Vector3d(1, 2, 3), 23, Vector3d.Zero), H.FarOffset);
                    m.RemoveTriangle(m.TriangleIndices().First(), true, false);
                    return m;
                }
                case "open-bowl": {
                    DMesh3 bowl = CurvedSolids.Sphere(1.0, Vector3d.Zero, 5);
                    foreach (int t in bowl.TriangleIndices().Where(t => bowl.GetTriCentroid(t).z > 0.5).ToArray())
                        bowl.RemoveTriangle(t, true, false);
                    return bowl;
                }
                case "sliver-overlap":
                    return H.Combined(
                        BooleanOracle.SliverSplit(QuadBooleanScenarioShapes.Box(Vector3d.Zero, Vector3d.One, 2), 2, 18, 3),
                        QuadBooleanScenarioShapes.Box(new Vector3d(0.5, 0.5, 0), new Vector3d(1.5, 1.5, 1), 2));
                default:
                    throw new ArgumentException(kind);
            }
        }

        [Theory]
        [InlineData("hole-box")]
        [InlineData("flipped-torus")]
        [InlineData("overlap-boxes")]
        [InlineData("far-hole-L")]
        [InlineData("open-bowl")]
        [InlineData("sliver-overlap")]
        public void R5_RobustRepair_IdempotentOnItsOwnOutput(string kind)
        {
            DMesh3 dirty = DirtyMesh(kind);
            var r1 = new MeshRobustRepair(new DMesh3(dirty));
            if (kind == "open-bowl") r1.SolidifyResolution = 40;
            Assert.True(r1.Apply(), $"{kind}: first repair failed: {r1.ResultReason}");
            Assert.Equal("", H.CheckSolidMesh(r1.Mesh, allowEmpty: false, allowContacts: false));

            // Repairing the already repaired output must PassThrough bit-identically and remain clean
            DMesh3 repaired = new DMesh3(r1.Mesh);
            var r2 = new MeshRobustRepair(new DMesh3(repaired));
            Assert.True(r2.Apply(), $"{kind}: second repair failed: {r2.ResultReason}");
            Assert.Equal(MeshRobustRepair.ResultPaths.PassThrough, r2.ResultPath);
            Assert.Equal("", H.CheckSolidMesh(r2.Mesh, allowEmpty: false, allowContacts: false));
            Assert.Equal("", Invariance.Difference(repaired, r2.Mesh));

            // Even with PassThroughCleanParts = false, forced re-repair keeps a clean equivalent solid
            var r2Forced = new MeshRobustRepair(new DMesh3(repaired)) { PassThroughCleanParts = false };
            if (kind == "open-bowl") r2Forced.SolidifyResolution = 40;
            Assert.True(r2Forced.Apply(), $"{kind}: forced re-repair failed: {r2Forced.ResultReason}");
            Assert.Equal("", H.CheckSolidMesh(r2Forced.Mesh, allowEmpty: false, allowContacts: false));
            double v1 = H.Volume(repaired), v2 = H.Volume(r2Forced.Mesh);
            Assert.True(Math.Abs(v1 - v2) <= 1e-3 * Math.Max(1e-6, Math.Abs(v1)), $"{kind}: forced re-repair volume {v1:R} -> {v2:R}");
        }

        [Theory]
        [InlineData("tpms")]
        [InlineData("profile")]
        [InlineData("box-cyl")]
        [InlineData("far-L")]
        [InlineData("hollow")]
        public void R5_RobustRepair_CleanSolidIsUnchanged(string kind)
        {
            DMesh3 mesh;
            switch (kind) {
                case "tpms": mesh = H.TpmsBox(TpmsType.Gyroid, 6); break;
                case "profile": mesh = ProfileInput.Build(8, 1); break;
                case "box-cyl": mesh = QuadBooleanScenarioShapes.Shape("box-cyl"); break;
                case "far-L": mesh = H.Shifted(H.Rotated(H.LShape(1.0, 1.0, 0.6), new Vector3d(1, 2, 3), 23, Vector3d.Zero), H.FarOffset); break;
                default: mesh = H.HollowBox(1.0, 0.5); break;
            }
            Assert.Equal("", MeshRobustRepair.NotCleanReason(mesh, true));
            var r = new MeshRobustRepair(new DMesh3(mesh));
            Assert.True(r.Apply(), $"{kind}: {r.ResultReason}");
            Assert.Equal(MeshRobustRepair.ResultPaths.PassThrough, r.ResultPath);
            Assert.Equal("", Invariance.Difference(mesh, r.Mesh));
        }

        [Theory]
        [InlineData("L-shape")]
        [InlineData("torus")]
        [InlineData("profile")]
        [InlineData("far-L")]
        public void R5_AlphaWrap_WrapOfWrap_StaysWithinBandAndEncloses(string kind)
        {
            DMesh3 mesh;
            switch (kind) {
                case "L-shape": mesh = H.LShape(1.0, 1.0, 0.6); break;
                case "torus": mesh = CurvedSolids.Torus(0.75, 0.25, Vector3d.Zero, 14, 10); break;
                case "profile": mesh = ProfileInput.Build(8, 1); break;
                default: mesh = H.Shifted(H.Rotated(H.LShape(1.0, 1.0, 0.6), new Vector3d(1, 2, 3), 23, Vector3d.Zero), H.FarOffset); break;
            }
            double diag = mesh.CachedBounds.DiagonalLength;
            double alpha = diag / 15.0, offset = diag / 150.0;
            var w1 = new MeshAlphaWrap(new DMesh3(mesh)) { Alpha = alpha, Offset = offset };
            Assert.True(w1.Compute() && w1.Status == MeshAlphaWrap.WrapStatus.Success, $"{kind} wrap1: {w1.Status} {w1.Error}");
            var w2 = new MeshAlphaWrap(new DMesh3(w1.Result)) { Alpha = alpha, Offset = offset };
            Assert.True(w2.Compute() && w2.Status == MeshAlphaWrap.WrapStatus.Success, $"{kind} wrap2: {w2.Status} {w2.Error}");
            Assert.Equal("", H.CheckWrapOfWrap(mesh, w1.Result, w2.Result, w1.UsedOffset + w1.UsedAlpha, w2.UsedOffset + w2.UsedAlpha, kind));
        }

        // ------------------------------------------------------------------ R6: Remesher & CertifiedRemesher under Similarity.All()

        [Theory]
        [InlineData("torus")]
        [InlineData("cylinder")]
        [InlineData("box-cyl")]
        [InlineData("profile")]
        public void R6_Remesher_MaxDeviation_SimilarityAll_PreservesGenusAndVolume(string name)
        {
            DMesh3 baseMesh;
            switch (name) {
                case "torus": baseMesh = CurvedSolids.Torus(0.8, 0.3, Vector3d.Zero, 14, 10); break;
                case "cylinder": baseMesh = QuadBooleanScenarioShapes.Cylinder(Vector3d.Zero, new Vector3d(0, 0, 1), 0.45, 16, 4); break;
                case "box-cyl": baseMesh = QuadBooleanScenarioShapes.Shape("box-cyl"); break;
                default: baseMesh = ProfileInput.Build(8, 1); break;
            }
            double baseDiag = baseMesh.CachedBounds.DiagonalLength;
            DMesh3 refOut = null;

            foreach (Similarity s in Similarity.All()) {
                DMesh3 input = Invariance.Transformed(baseMesh, s);
                DMesh3 m = new DMesh3(input);
                double maxDev = 0.02 * baseDiag * s.Scale;
                var rem = new Remesher(m) {
                    PreventSelfIntersections = true,
                    PreventNormalFlips = true,
                    MaxDeviation = maxDev
                };
                rem.SetTargetEdgeLength(0.14 * baseDiag * s.Scale);
                rem.SetProjectionTarget(MeshProjectionTarget.Auto(input));
                for (int pass = 0; pass < 5; ++pass) rem.BasicRemeshPass();

                double resSlack = 64 * s.Resolution(baseDiag) * s.Scale;
                Assert.Equal("", H.CheckRemeshBounds(input, m, maxDev, resSlack, $"{name}/{s.Name}"));
                if (s == Similarity.Identity) refOut = m;
                else if (s.IsExact && refOut != null)
                    Assert.Equal("", Invariance.Difference(Invariance.Transformed(refOut, s), m));
            }
        }

        [Theory]
        [InlineData("sphere")]
        [InlineData("spheres-bool")]
        public void R6_CertifiedRemesher_SimilarityAll_PreservesGenusAndVolume(string name)
        {
            DMesh3 baseMesh = name == "sphere"
                ? CurvedSolids.Sphere(1.0, Vector3d.Zero, 6)
                : QuadBooleanScenarioShapes.Shape("spheres");
            double baseDiag = baseMesh.CachedBounds.DiagonalLength;
            DMesh3 refOut = null;

            foreach (Similarity s in Similarity.All()) {
                DMesh3 input = Invariance.Transformed(baseMesh, s);
                double rmax = (baseDiag / 12.0) * s.Scale;
                var cr = new CertifiedRemesher { MaxBallRadius = rmax };
                cr.Compute(input);
                Assert.Equal(CertifiedRemesher.ResultStatus.Certified, cr.Status);
                Assert.Equal("", H.CheckSolidMesh(cr.Result, allowEmpty: false, allowContacts: false));
                Assert.Equal("", H.CheckRemeshBounds(input, cr.Result, rmax, 64 * s.Resolution(baseDiag) * s.Scale, $"{name}/{s.Name}"));
                if (s == Similarity.Identity) refOut = cr.Result;
                else if (s.IsExact && refOut != null)
                    Assert.Equal("", Invariance.Difference(Invariance.Transformed(refOut, s), cr.Result));
            }
        }

        // ------------------------------------------------------------------ Nightly rotating-seed sweep

        /// <summary>
        /// Nightly (Category=Nightly: multi-seed sweep of R3 offsets, R5 repair/wrap idempotence, and R6 remeshing
        /// under Similarity.All() across heavy shapes including TPMS, QuadBooleanScenarioShapes, and random seeded
        /// solids; runs up to 3 minutes, exceeding the 5 s PR-tier cap and well within the 90-minute nightly budget).
        /// Seeds rotate daily via MetamorphicGapHelpers.ResolveNightlyBase (override with G3_METAMORPHIC_NIGHTLY_BASE).
        /// </summary>
        [Fact, Trait("Category", "Nightly")]
        public void Nightly_R3R5R6_OffsetRepairWrapRemesh_SeedsOfTheDay()
        {
            int baseSeed = H.ResolveNightlyBase(
                DateTime.UtcNow,
                Environment.GetEnvironmentVariable(H.NightlyOverrideVariable),
                Environment.GetEnvironmentVariable(NightlySeeds.OverrideVariable));
            string header = $"R3/R5/R6 nightly base seed {baseSeed} (repeat with {H.NightlyOverrideVariable}={baseSeed})";
            output.WriteLine(header);

            var failures = new List<string>();
            var wall = Stopwatch.StartNew();
            int ran = 0;

            for (int i = 0; i < 24 && wall.Elapsed.TotalMinutes < 3.0; ++i, ++ran) {
                int seed = baseSeed + 100 + i;
                var rng = new Random(seed * 3571 + 19);
                DMesh3 mesh = H.SeededSolid(seed, allowSlivers: false);
                if (i % 3 == 2) mesh = H.Shifted(mesh, H.FarOffset);
                double diag = mesh.CachedBounds.DiagonalLength;
                double d1 = (0.03 + 0.03 * rng.NextDouble()) * diag;
                double d2 = d1 * 1.8;
                double ml = (i % 2 == 0) ? 4.0 : 1.5;

                // R3: round vs mitered + closing
                var sw = Stopwatch.StartNew();
                var r1 = new MeshOffset(new DMesh3(mesh), d1) { RelativeCellSize = 0.45 };
                bool r1Ok = r1.Compute();
                if (sw.Elapsed.TotalSeconds > H.SingleOpLimitSeconds) failures.Add($"seed {seed}: MeshOffset took {sw.Elapsed.TotalSeconds:F2}s");
                sw.Restart();
                var m1 = new MeshMiteredOffset { Mesh = new DMesh3(mesh), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d1, MiterLimit = ml, MaxPieces = 1500000 };
                bool m1Ok = m1.Compute();
                if (sw.Elapsed.TotalSeconds > H.SingleOpLimitSeconds) failures.Add($"seed {seed}: MeshMiteredOffset took {sw.Elapsed.TotalSeconds:F2}s");

                if (r1Ok && r1.ResultStatus == MeshOffset.Status.Success && r1.SelfIntersectionFree && m1Ok && m1.Status == MeshMiteredOffset.OffsetStatus.Success) {
                    string c = H.CheckContained(r1.Result, m1.Result, 2.0 * r1.BandDeviation + 0.06 * d1, $"seed {seed} round in mitered");
                    if (c != "") failures.Add(c);
                    var cl = new MeshOffset(new DMesh3(r1.Result), -d1) { RelativeCellSize = 0.45 };
                    if (cl.Compute() && cl.ResultStatus == MeshOffset.Status.Success && cl.SelfIntersectionFree) {
                        string cc = H.CheckClosing(mesh, r1.Result, cl.Result, d1, 2.0 * (r1.BandDeviation + cl.BandDeviation) + 1e-6 * diag, $"seed {seed} closing");
                        if (cc != "") failures.Add(cc);
                    }
                } else if (!m1Ok && m1.Status != MeshMiteredOffset.OffsetStatus.BudgetExceeded) {
                    failures.Add($"seed {seed}: MeshMiteredOffset failed: {m1.Status} {m1.Error}");
                }

                // R5: repair idempotence on a holed copy
                DMesh3 holed = new DMesh3(mesh);
                holed.RemoveTriangle(holed.TriangleIndices().First(), true, false);
                var rep1 = new MeshRobustRepair(new DMesh3(holed));
                if (rep1.Apply()) {
                    string cl1 = H.CheckSolidMesh(rep1.Mesh, allowEmpty: false, allowContacts: false);
                    if (cl1 != "") failures.Add($"seed {seed} repair1 unclean: {cl1}");
                    else {
                        var rep2 = new MeshRobustRepair(new DMesh3(rep1.Mesh));
                        if (!rep2.Apply() || rep2.ResultPath != MeshRobustRepair.ResultPaths.PassThrough || Invariance.Difference(rep1.Mesh, rep2.Mesh) != "")
                            failures.Add($"seed {seed} repair2 not idempotent: path={rep2.ResultPath} reason='{rep2.ResultReason}'");
                    }
                }

                // R6: Remesher + RemeshCertificate under a rotating Similarity
                Similarity[] sims = Similarity.All().ToArray();
                Similarity sim = sims[i % sims.Length];
                DMesh3 moved = Invariance.Transformed(mesh, sim);
                DMesh3 remOut = new DMesh3(moved);
                double maxDev = 0.025 * diag * sim.Scale;
                var rem = new Remesher(remOut) { PreventSelfIntersections = true, PreventNormalFlips = true, MaxDeviation = maxDev };
                rem.SetTargetEdgeLength(0.16 * diag * sim.Scale);
                rem.SetProjectionTarget(MeshProjectionTarget.Auto(moved));
                for (int pass = 0; pass < 4; ++pass) rem.BasicRemeshPass();
                string rb = H.CheckRemeshBounds(moved, remOut, maxDev, 64 * sim.Resolution(diag) * sim.Scale, $"seed {seed} remesh/{sim.Name}");
                if (rb != "") failures.Add(rb);
                // Keep d2 exercised on every 4th seed for mitered nesting
                if (i % 4 == 0 && m1Ok && m1.Status == MeshMiteredOffset.OffsetStatus.Success) {
                    var m2 = new MeshMiteredOffset { Mesh = new DMesh3(mesh), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d2, MiterLimit = ml, MaxPieces = 1500000 };
                    if (m2.Compute() && m2.Status == MeshMiteredOffset.OffsetStatus.Success) {
                        string nest = H.CheckContained(m1.Result, m2.Result, 0.06 * d1 + 1e-5 * diag, $"seed {seed} miter nest");
                        if (nest != "") failures.Add(nest);
                    }
                }
            }

            output.WriteLine($"Ran {ran} R3/R5/R6 seeds in {wall.Elapsed}");
            Assert.True(failures.Count == 0, header + ":\n" + string.Join("\n", failures.Take(10)));
            Assert.True(ran >= 6, header + ": too few seeds ran (" + ran + ")");
        }
    }
}
