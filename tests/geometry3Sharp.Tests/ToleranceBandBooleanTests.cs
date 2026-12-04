using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    public class ToleranceBandBooleanTests
    {
        // ====================================================================
        // Procedural mesh builders (closed, outward-oriented, 2-manifold)
        // ====================================================================

        static DMesh3 MakeBox(double x0, double x1, double y0, double y1, double z0, double z1)
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(x0, y0, z0));
            int v1 = m.AppendVertex(new Vector3d(x1, y0, z0));
            int v2 = m.AppendVertex(new Vector3d(x1, y1, z0));
            int v3 = m.AppendVertex(new Vector3d(x0, y1, z0));
            int v4 = m.AppendVertex(new Vector3d(x0, y0, z1));
            int v5 = m.AppendVertex(new Vector3d(x1, y0, z1));
            int v6 = m.AppendVertex(new Vector3d(x1, y1, z1));
            int v7 = m.AppendVertex(new Vector3d(x0, y1, z1));

            m.AppendTriangle(v0, v2, v1); m.AppendTriangle(v0, v3, v2); // -Z
            m.AppendTriangle(v4, v5, v6); m.AppendTriangle(v4, v6, v7); // +Z
            m.AppendTriangle(v0, v1, v5); m.AppendTriangle(v0, v5, v4); // -Y
            m.AppendTriangle(v3, v6, v2); m.AppendTriangle(v3, v7, v6); // +Y
            m.AppendTriangle(v0, v4, v7); m.AppendTriangle(v0, v7, v3); // -X
            m.AppendTriangle(v1, v2, v6); m.AppendTriangle(v1, v6, v5); // +X
            return m;
        }

        static ToleranceSolid MakeBoxSolid(double x0, double x1, double y0, double y1, double z0, double z1, double tau)
        {
            DMesh3 outer = MakeBox(x0 - tau, x1 + tau, y0 - tau, y1 + tau, z0 - tau, z1 + tau);
            bool hasInner = (x1 - x0 > 2.0 * tau) && (y1 - y0 > 2.0 * tau) && (z1 - z0 > 2.0 * tau);
            DMesh3 inner = hasInner
                ? MakeBox(x0 + tau, x1 - tau, y0 + tau, y1 - tau, z0 + tau, z1 - tau)
                : null;
            return new ToleranceSolid(inner, outer);
        }

        static DMesh3 MakeCylinderZ(double cx, double cy, double z0, double z1, double apothem, int slices)
        {
            double radius = apothem / Math.Cos(Math.PI / slices);
            var m = new DMesh3();
            int[] bot = new int[slices];
            int[] top = new int[slices];
            for (int i = 0; i < slices; ++i) {
                double ang = (2.0 * Math.PI * i) / slices;
                double x = cx + radius * Math.Cos(ang);
                double y = cy + radius * Math.Sin(ang);
                bot[i] = m.AppendVertex(new Vector3d(x, y, z0));
                top[i] = m.AppendVertex(new Vector3d(x, y, z1));
            }
            int vBot = m.AppendVertex(new Vector3d(cx, cy, z0));
            int vTop = m.AppendVertex(new Vector3d(cx, cy, z1));
            for (int i = 0; i < slices; ++i) {
                int j = (i + 1) % slices;
                m.AppendTriangle(bot[i], bot[j], top[j]);
                m.AppendTriangle(bot[i], top[j], top[i]);
                m.AppendTriangle(vBot, bot[j], bot[i]);
                m.AppendTriangle(vTop, top[i], top[j]);
            }
            return m;
        }

        static DMesh3 PerturbBoxPerFace(double x0, double x1, double y0, double y1, double z0, double z1, double tau, Random rng, bool extreme)
        {
            double D() => extreme ? (rng.Next(2) == 0 ? -tau : tau) : (2.0 * rng.NextDouble() - 1.0) * tau;
            return MakeBox(x0 + D(), x1 + D(), y0 + D(), y1 + D(), z0 + D(), z1 + D());
        }

        static DMesh3 PerturbBoxVertices(double x0, double x1, double y0, double y1, double z0, double z1, double tau, Random rng)
        {
            // Perturb each corner independently inside its [-tau, +tau]^3 box around nominal corner,
            // guaranteeing the deformed hex remains strictly inside [x0-tau,x1+tau]x... and contains [x0+tau,x1-tau]x...
            // (for axis-aligned faces, moving every vertex within [-tau,+tau] in each coordinate preserves containment
            // in the L_inf offset box, which equals the mitered offset of an axis-aligned box).
            var m = MakeBox(x0, x1, y0, y1, z0, z1);
            foreach (int vid in m.VertexIndices()) {
                Vector3d p = m.GetVertex(vid);
                double dx = (2.0 * rng.NextDouble() - 1.0) * tau;
                double dy = (2.0 * rng.NextDouble() - 1.0) * tau;
                double dz = (2.0 * rng.NextDouble() - 1.0) * tau;
                m.SetVertex(vid, new Vector3d(p.x + dx, p.y + dy, p.z + dz));
            }
            return m;
        }

        static DMesh3 TranslateCopy(DMesh3 src, Vector3d delta)
        {
            var copy = new DMesh3(src);
            MeshTransforms.Translate(copy, delta);
            return copy;
        }

        static void AssertCleanClosedManifold(DMesh3 mesh, string label, bool allowEmpty = true)
        {
            Assert.NotNull(mesh);
            if (mesh.TriangleCount == 0) {
                Assert.True(allowEmpty, $"{label}: unexpected empty mesh");
                return;
            }
            Assert.True(Invariance.AllFinite(mesh), $"{label}: non-finite vertex");
            Assert.True(mesh.IsClosed(), $"{label}: mesh is not closed");
            foreach (int eid in mesh.EdgeIndices())
                Assert.NotEqual(DMesh3.InvalidID, mesh.GetEdgeT(eid).b);
            string reason = MeshRobustRepair.NotCleanReason(mesh);
            Assert.Equal("", reason);
        }

        static (int posShells, int negShells) CountSignedShells(DMesh3 mesh)
        {
            if (mesh == null || mesh.TriangleCount == 0)
                return (0, 0);
            var comps = new MeshConnectedComponents(mesh);
            comps.FindConnectedT();
            int pos = 0, neg = 0;
            for (int c = 0; c < comps.Count; ++c) {
                double vol = MeshMeasurements.VolumeArea(mesh, comps[c].Indices, mesh.GetVertex).x;
                if (vol > 0) pos++;
                else if (vol < 0) neg++;
            }
            return (pos, neg);
        }

        static double ExactDifferenceVolume(DMesh3 a, DMesh3 b)
        {
            if (a == null || a.TriangleCount == 0) return 0.0;
            if (b == null || b.TriangleCount == 0) return Invariance.Volume(a);
            var diff = new ExactMeshBoolean(a, b, ExactMeshBoolean.Operations.Difference) { StrictRounding = true };
            Assert.True(diff.Compute(), $"ExactMeshBoolean.Difference failed: {diff.Status} {diff.Error}");
            return diff.Result.TriangleCount == 0 ? 0.0 : Invariance.Volume(diff.Result);
        }

        static void AssertBitIdenticalMeshScaled(DMesh3 refMesh, DMesh3 scaledMesh, double invScale, string label)
        {
            Assert.Equal(refMesh.VertexCount, scaledMesh.VertexCount);
            Assert.Equal(refMesh.TriangleCount, scaledMesh.TriangleCount);
            Assert.Equal(refMesh.MaxVertexID, scaledMesh.MaxVertexID);
            Assert.Equal(refMesh.MaxTriangleID, scaledMesh.MaxTriangleID);
            for (int vid = 0; vid < refMesh.MaxVertexID; ++vid) {
                Assert.Equal(refMesh.IsVertex(vid), scaledMesh.IsVertex(vid));
                if (!refMesh.IsVertex(vid)) continue;
                Vector3d a = refMesh.GetVertex(vid);
                Vector3d b = scaledMesh.GetVertex(vid) * invScale;
                Assert.Equal(BitConverter.DoubleToInt64Bits(a.x), BitConverter.DoubleToInt64Bits(b.x));
                Assert.Equal(BitConverter.DoubleToInt64Bits(a.y), BitConverter.DoubleToInt64Bits(b.y));
                Assert.Equal(BitConverter.DoubleToInt64Bits(a.z), BitConverter.DoubleToInt64Bits(b.z));
            }
            for (int tid = 0; tid < refMesh.MaxTriangleID; ++tid) {
                Assert.Equal(refMesh.IsTriangle(tid), scaledMesh.IsTriangle(tid));
                if (!refMesh.IsTriangle(tid)) continue;
                Assert.Equal(refMesh.GetTriangle(tid), scaledMesh.GetTriangle(tid));
            }
        }

        static void AssertBitIdenticalVolumeScaled(MaterialVolumeInterval refVol, MaterialVolumeInterval scaledVol, double invScaleCubed)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(refVol.Lo), BitConverter.DoubleToInt64Bits(scaledVol.Lo * invScaleCubed));
            Assert.Equal(BitConverter.DoubleToInt64Bits(refVol.Hi), BitConverter.DoubleToInt64Bits(scaledVol.Hi * invScaleCubed));
        }

        // ====================================================================
        // 1. Stratified Exact Monte Carlo Verification (Surface-Profile & Rigid Shifts)
        // ====================================================================

        [Fact]
        public void MonteCarloStratified_SurfaceProfileAndRigidShifts_ZeroViolationsAndExactSetInclusion()
        {
            const double tau = 0.15;
            var sA = MakeBoxSolid(0, 10, 0, 10, 0, 6, tau);
            var sB = MakeBoxSolid(4, 12, 2, 8, 1, 7, tau);
            var sC = MakeBoxSolid(3, 8, 4, 11, -1, 8, tau);

            // (A U B) \ C
            var expr = ToleranceBooleanExpr.Difference(
                ToleranceBooleanExpr.Union(ToleranceBooleanExpr.Input(0), ToleranceBooleanExpr.Input(1)),
                ToleranceBooleanExpr.Input(2));

            var op = new ToleranceBandBoolean(new[] { sA, sB, sC }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };
            Assert.False(op.AbsorbThinCells);
            Assert.True(op.Compute(), $"ToleranceBandBoolean failed: {op.Status} {op.Error}");
            Assert.True(op.RoundingClean);
            Assert.Equal(0L, op.Counts["offset_solids"]);
            Assert.Equal(0L, op.PhaseMilliseconds["offset_ms"]);
            AssertCleanClosedManifold(op.CertainMesh, "CertainMesh", allowEmpty: false);
            AssertCleanClosedManifold(op.PossibleMesh, "PossibleMesh", allowEmpty: false);
            AssertCleanClosedManifold(op.UncertainBandMesh, "UncertainBandMesh", allowEmpty: false);

            var nomA = MakeBox(0, 10, 0, 10, 0, 6);
            var nomB = MakeBox(4, 12, 2, 8, 1, 7);
            var nomC = MakeBox(3, 8, 4, 11, -1, 8);

            var rng = new Random(20261201);
            const int totalSamples = 60;
            int volViolations = 0;
            int inclusionViolations = 0;
            double invSqrt3 = 1.0 / Math.Sqrt(3.0);

            for (int k = 0; k < totalSamples; ++k) {
                DMesh3 pA, pB, pC;
                if (k < 20) {
                    // Surface-profile per-face uniform & extreme corner perturbations
                    bool extreme = k >= 10;
                    pA = PerturbBoxPerFace(0, 10, 0, 10, 0, 6, tau, rng, extreme);
                    pB = PerturbBoxPerFace(4, 12, 2, 8, 1, 7, tau, rng, extreme);
                    pC = PerturbBoxPerFace(3, 8, 4, 11, -1, 8, tau, rng, extreme);
                } else if (k < 40) {
                    // Surface-profile independent vertex perturbations (non-box deformed faces within +-tau)
                    pA = PerturbBoxVertices(0, 10, 0, 10, 0, 6, tau * 0.99, rng);
                    pB = PerturbBoxVertices(4, 12, 2, 8, 1, 7, tau * 0.99, rng);
                    pC = PerturbBoxVertices(3, 8, 4, 11, -1, 8, tau * 0.99, rng);
                } else {
                    // Rigid-body translations strictly inside the L2 ball ||d||_2 <= tau (components within +-tau/sqrt(3))
                    double r = tau * invSqrt3;
                    Vector3d RandShift() => new Vector3d(
                        (2.0 * rng.NextDouble() - 1.0) * r,
                        (2.0 * rng.NextDouble() - 1.0) * r,
                        (2.0 * rng.NextDouble() - 1.0) * r);
                    pA = TranslateCopy(nomA, RandShift());
                    pB = TranslateCopy(nomB, RandShift());
                    pC = TranslateCopy(nomC, RandShift());
                }

                // Evaluate concrete realization via ExactMeshPartition for certified exact sample volume.
                var concrete = new ExactMeshPartition(new[] { pA, pB, pC }) {
                    Rule = PartitionMaterialRule.Custom,
                    MaterialOf = (int[] w) => ((w[0] > 0 || w[1] > 0) && w[2] <= 0) ? 1 : 0,
                    StrictRounding = true
                };
                Assert.True(concrete.Compute(), $"Concrete sample {k} failed: {concrete.Status} {concrete.Error}");
                MaterialVolumeInterval sampleVol = concrete.ExactMaterialVolumes[1];

                // Certified volume enclosure: CertainVolume.Lo <= V_sample <= PossibleVolume.Hi
                if (sampleVol.Hi < op.VolumeInterval.Lo || sampleVol.Lo > op.VolumeInterval.Hi)
                    volViolations++;

                // Check exact 3D set inclusion (Certain <= Sample <= Possible) across all 3 families.
                if (k % 4 == 0) {
                    DMesh3 sampleMesh = concrete.ExtractMaterial(1);
                    var incCheck = new ExactMeshPartition(new[] { op.CertainMesh, sampleMesh, op.PossibleMesh }) {
                        Rule = PartitionMaterialRule.Custom,
                        // Mat 1 = Certain \ Sample (must be empty), Mat 2 = Sample \ Possible (must be empty)
                        MaterialOf = (int[] w) => {
                            if (w[0] > 0 && w[1] <= 0) return 1;
                            if (w[1] > 0 && w[2] <= 0) return 2;
                            return 0;
                        },
                        StrictRounding = true
                    };
                    Assert.True(incCheck.Compute(), $"Inclusion check {k} failed: {incCheck.Status}");
                    if (incCheck.ExactMaterialVolumes.ContainsKey(1) || incCheck.ExactMaterialVolumes.ContainsKey(2))
                        inclusionViolations++;
                }
            }

            Assert.Equal(0, volViolations);
            Assert.Equal(0, inclusionViolations);
        }

        [Fact]
        public void L2VsLInfTranslationalEnvelope_GuardrailSqrt3Factor()
        {
            const double tau = 0.25;
            const int slices = 16;
            DMesh3 nomCyl = MakeCylinderZ(0, 0, 0, 8, 4.0, slices);
            DMesh3 outerTau = MakeCylinderZ(0, 0, -tau, 8 + tau, 4.0 + tau, slices);

            // 1. L2 shift (tau/sqrt(3), tau/sqrt(3), tau/sqrt(3)) has ||d||_2 = tau -> strictly inside normal offset tau.
            double c = tau / Math.Sqrt(3.0) * 0.999999;
            DMesh3 shiftedL2 = TranslateCopy(nomCyl, new Vector3d(c, c, c));
            double leakL2 = ExactDifferenceVolume(shiftedL2, outerTau);
            Assert.Equal(0.0, leakL2);

            // 2. L_inf box shift (tau, tau, tau) has radial shift sqrt(2)*tau > tau -> strictly leaks OUTSIDE normal offset tau!
            DMesh3 shiftedLInf = TranslateCopy(nomCyl, new Vector3d(tau, tau, tau));
            double leakLInf = ExactDifferenceVolume(shiftedLInf, outerTau);
            Assert.True(leakLInf > 0.5, $"Expected L_inf corner shift to leak outside normal offset tau, got {leakLInf}");

            // 3. Inflating normal offset by sqrt(3)*tau strictly encloses the L_inf shift with 0 leak.
            double tauInf = Math.Sqrt(3.0) * tau * 1.001;
            DMesh3 outerSqrt3 = MakeCylinderZ(0, 0, -tauInf, 8 + tauInf, 4.0 + tauInf, slices);
            double leakInflated = ExactDifferenceVolume(shiftedLInf, outerSqrt3);
            Assert.Equal(0.0, leakInflated);
        }

        // ====================================================================
        // 2. Supervaluation vs Kleene K_3 Dependency Elimination
        // ====================================================================

        [Fact]
        public void Supervaluation_EliminatesDependencyOnAXorA_ExactZeroUncertainty()
        {
            var sA = MakeBoxSolid(0, 10, 0, 10, 0, 10, 0.25);
            var expr = ToleranceBooleanExpr.SymmetricDifference(
                ToleranceBooleanExpr.Input(0),
                ToleranceBooleanExpr.Input(0));

            var k3 = new ToleranceBandBoolean(new[] { sA }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Kleene3,
                StrictRounding = true
            };
            var sv = new ToleranceBandBoolean(new[] { sA }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };

            Assert.True(k3.Compute());
            Assert.True(sv.Compute());
            Assert.True(k3.RoundingClean);
            Assert.True(sv.RoundingClean);

            // Kleene K_3 produces spurious uncertainty across A's entire tolerance band.
            Assert.True(k3.UncertainVolume.Lo > 100.0, $"Expected large Kleene K_3 spurious uncertainty, got {k3.UncertainVolume.Lo}");
            Assert.True(k3.UncertainBandMesh.TriangleCount > 0);

            // Supervaluation evaluates A XOR A == false identically -> zero uncertainty!
            Assert.Equal(0.0, sv.CertainVolume.Lo);
            Assert.Equal(0.0, sv.CertainVolume.Hi);
            Assert.Equal(0.0, sv.UncertainVolume.Lo);
            Assert.Equal(0.0, sv.UncertainVolume.Hi);
            Assert.Equal(0.0, sv.PossibleVolume.Lo);
            Assert.Equal(0.0, sv.PossibleVolume.Hi);
            Assert.Equal(0, sv.CertainMesh.TriangleCount);
            Assert.Equal(0, sv.UncertainBandMesh.TriangleCount);
            Assert.Equal(0, sv.PossibleMesh.TriangleCount);
        }

        [Fact]
        public void Supervaluation_EliminatesDependencyOnPartitionIdentity_AMinusBUnionAIntersectB()
        {
            var sA = MakeBoxSolid(0, 10, 0, 10, 0, 6, 0.2);
            var sB = MakeBoxSolid(4, 12, 2, 8, -1, 7, 0.2);

            // (A \ B) U (A ∩ B) === A identically!
            var A = ToleranceBooleanExpr.Input(0);
            var B = ToleranceBooleanExpr.Input(1);
            var expr = ToleranceBooleanExpr.Union(
                ToleranceBooleanExpr.Difference(A, B),
                ToleranceBooleanExpr.Intersection(A, B));

            var k3 = new ToleranceBandBoolean(new[] { sA, sB }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Kleene3,
                StrictRounding = true
            };
            var sv = new ToleranceBandBoolean(new[] { sA, sB }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };
            var refA = new ToleranceBandBoolean(new[] { sA }, ToleranceBooleanExpr.Input(0)) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };

            Assert.True(k3.Compute());
            Assert.True(sv.Compute());
            Assert.True(refA.Compute());

            // Kleene K_3 loses certainty wherever B is uncertain inside A.Inner!
            Assert.True(k3.CertainVolume.Hi < refA.CertainVolume.Lo - 1.0,
                $"Expected Kleene K_3 to lose certainty where B is uncertain: k3={k3.CertainVolume.Hi}, refA={refA.CertainVolume.Lo}");
            Assert.True(k3.UncertainVolume.Lo > refA.UncertainVolume.Hi + 1.0);

            // Supervaluation recovers A's exact Certain and Possible volumes!
            Assert.InRange(sv.CertainVolume.Mid, refA.CertainVolume.Lo - 1e-9, refA.CertainVolume.Hi + 1e-9);
            Assert.InRange(sv.PossibleVolume.Mid, refA.PossibleVolume.Lo - 1e-9, refA.PossibleVolume.Hi + 1e-9);
            Assert.InRange(sv.UncertainVolume.Mid, refA.UncertainVolume.Lo - 1e-9, refA.UncertainVolume.Hi + 1e-9);
            AssertCleanClosedManifold(sv.CertainMesh, "SV Certain", allowEmpty: false);
            AssertCleanClosedManifold(sv.PossibleMesh, "SV Possible", allowEmpty: false);
            AssertCleanClosedManifold(sv.UncertainBandMesh, "SV Uncertain", allowEmpty: false);
        }

        [Fact]
        public void Supervaluation_CustomPredicateMatchesExpressionTree_TighterThanKleene3()
        {
            var sA = MakeBoxSolid(0, 10, 0, 10, 0, 6, 0.15);
            var sB = MakeBoxSolid(3, 9, 2, 8, 1, 7, 0.15);
            var sC = MakeBoxSolid(2, 11, 1, 9, 0, 8, 0.15);
            var solids = new[] { sA, sB, sC };

            // Mixed-polarity repeated B: (A \ B) U (B ∩ C)
            var A = ToleranceBooleanExpr.Input(0);
            var B = ToleranceBooleanExpr.Input(1);
            var C = ToleranceBooleanExpr.Input(2);
            var expr = ToleranceBooleanExpr.Union(
                ToleranceBooleanExpr.Difference(A, B),
                ToleranceBooleanExpr.Intersection(B, C));

            var k3 = new ToleranceBandBoolean(solids, expr) {
                EvaluationMode = ToleranceEvaluationMode.Kleene3,
                StrictRounding = true
            };
            var svTree = new ToleranceBandBoolean(solids, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };
            var svCustom = new ToleranceBandBoolean(solids, (bool[] s) => (s[0] && !s[1]) || (s[1] && s[2])) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };

            Assert.True(k3.Compute());
            Assert.True(svTree.Compute());
            Assert.True(svCustom.Compute());

            // Supervaluation is strictly tighter than Kleene K_3 on mixed-polarity repeated B.
            double wK3 = k3.VolumeInterval.Hi - k3.VolumeInterval.Lo;
            double wSV = svTree.VolumeInterval.Hi - svTree.VolumeInterval.Lo;
            Assert.True(wSV < wK3 - 10.0, $"Expected SV width ({wSV}) < K3 width ({wK3})");

            // Custom predicate produces bit-identical volumes and meshes to the expression tree.
            AssertBitIdenticalVolumeScaled(svTree.CertainVolume, svCustom.CertainVolume, 1.0);
            AssertBitIdenticalVolumeScaled(svTree.UncertainVolume, svCustom.UncertainVolume, 1.0);
            AssertBitIdenticalVolumeScaled(svTree.PossibleVolume, svCustom.PossibleVolume, 1.0);
            AssertBitIdenticalVolumeScaled(svTree.VolumeInterval, svCustom.VolumeInterval, 1.0);
            AssertBitIdenticalMeshScaled(svTree.CertainMesh, svCustom.CertainMesh, 1.0, "Certain");
            AssertBitIdenticalMeshScaled(svTree.PossibleMesh, svCustom.PossibleMesh, 1.0, "Possible");
        }

        // ====================================================================
        // 3. Deterministic Kleene K_3 Fallback Cap
        // ====================================================================

        [Fact]
        public void KleeneFallbackCap_TriggersDeterministicallyAndRemainsSound()
        {
            // 4 overlapping uncertain boxes all sharing a band near (5, 5, 5) so max |U| == 4.
            var s0 = MakeBoxSolid(0, 5, 0, 10, 0, 10, 0.5);
            var s1 = MakeBoxSolid(5, 10, 0, 10, 0, 10, 0.5);
            var s2 = MakeBoxSolid(0, 10, 0, 5, 0, 10, 0.5);
            var s3 = MakeBoxSolid(0, 10, 5, 10, 0, 10, 0.5);
            var solids = new[] { s0, s1, s2, s3 };

            // Mixed-polarity expression referencing all 4 solids: ((s0 \ s1) U (s1 ∩ s2)) U (s3 \ s2)
            var e0 = ToleranceBooleanExpr.Input(0);
            var e1 = ToleranceBooleanExpr.Input(1);
            var e2 = ToleranceBooleanExpr.Input(2);
            var e3 = ToleranceBooleanExpr.Input(3);
            var expr = ToleranceBooleanExpr.Union(
                ToleranceBooleanExpr.Union(
                    ToleranceBooleanExpr.Difference(e0, e1),
                    ToleranceBooleanExpr.Intersection(e1, e2)),
                ToleranceBooleanExpr.Difference(e3, e2));

            var exactSV = new ToleranceBandBoolean(solids, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                MaxSupervaluationUncertainInputs = 10,
                StrictRounding = true
            };
            var cappedSV = new ToleranceBandBoolean(solids, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                MaxSupervaluationUncertainInputs = 2,
                StrictRounding = true
            };
            var cappedCustom = new ToleranceBandBoolean(solids, (bool[] s) => (s[0] && !s[1]) || (s[1] && s[2]) || (s[3] && !s[2])) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                MaxSupervaluationUncertainInputs = 2,
                StrictRounding = true
            };

            Assert.True(exactSV.Compute());
            Assert.True(cappedSV.Compute());
            Assert.True(cappedCustom.Compute());
            Assert.True(exactSV.RoundingClean);
            Assert.True(cappedSV.RoundingClean);
            Assert.True(cappedCustom.RoundingClean);

            Assert.Equal(4L, exactSV.Counts["max_simultaneous_uncertain"]);
            Assert.Equal(0L, exactSV.Counts["kleene_fallback_cells"]);
            Assert.Equal(4L, cappedSV.Counts["max_simultaneous_uncertain"]);
            Assert.True(cappedSV.Counts["kleene_fallback_cells"] > 0, "Expected Kleene fallback cells when cap=2 and max|U|=4");
            Assert.True(cappedCustom.Counts["kleene_fallback_cells"] > 0, "Expected Kleene fallback cells on custom predicate");

            // Soundness: capped fallback interval MUST enclose exact supervaluation interval.
            Assert.True(cappedSV.VolumeInterval.Lo <= exactSV.VolumeInterval.Lo + 1e-9);
            Assert.True(cappedSV.VolumeInterval.Hi >= exactSV.VolumeInterval.Hi - 1e-9);
            Assert.True(cappedCustom.VolumeInterval.Lo <= exactSV.VolumeInterval.Lo + 1e-9);
            Assert.True(cappedCustom.VolumeInterval.Hi >= exactSV.VolumeInterval.Hi - 1e-9);

            // Deterministic: running cappedSV again gives the exact same fallback count and bit-identical volumes.
            long firstFallbacks = cappedSV.Counts["kleene_fallback_cells"];
            MaterialVolumeInterval firstVol = cappedSV.VolumeInterval;
            Assert.True(cappedSV.Compute());
            Assert.Equal(firstFallbacks, cappedSV.Counts["kleene_fallback_cells"]);
            AssertBitIdenticalVolumeScaled(firstVol, cappedSV.VolumeInterval, 1.0);
        }

        // ====================================================================
        // 4. Caller-Supplied vs FromNominal (MeshMiteredOffset) & Topology Modes
        // ====================================================================

        [Fact]
        public void FromNominal_MiteredOffsetMode_MatchesAnalyticEnvelopesAndProducesCleanMeshes()
        {
            const double tau = 0.25;
            DMesh3 nomA = MakeBox(0, 10, 0, 10, 0, 6);
            DMesh3 nomB = MakeBox(5, 13, 2, 8, -1, 7);

            var opAnalytic = new ToleranceBandBoolean(
                MakeBoxSolid(0, 10, 0, 10, 0, 6, tau),
                MakeBoxSolid(5, 13, 2, 8, -1, 7, tau),
                ExactMeshBoolean.Operations.Difference) {
                StrictRounding = true
            };
            var opMitered = new ToleranceBandBoolean(
                ToleranceSolid.FromNominal(nomA, tau),
                ToleranceSolid.FromNominal(nomB, tau),
                ExactMeshBoolean.Operations.Difference) {
                StrictRounding = true
            };

            var opPaddedAnalytic = new ToleranceBandBoolean(
                MakeBoxSolid(0, 10, 0, 10, 0, 6, tau * ToleranceSolid.ConservativeOffsetPadFactor),
                MakeBoxSolid(5, 13, 2, 8, -1, 7, tau * ToleranceSolid.ConservativeOffsetPadFactor),
                ExactMeshBoolean.Operations.Difference) {
                StrictRounding = true
            };

            Assert.True(opAnalytic.Compute(), $"Analytic failed: {opAnalytic.Status} {opAnalytic.Error}");
            Assert.True(opPaddedAnalytic.Compute(), $"Padded analytic failed: {opPaddedAnalytic.Status} {opPaddedAnalytic.Error}");
            Assert.True(opMitered.Compute(), $"Mitered failed: {opMitered.Status} {opMitered.Error}");
            Assert.True(opAnalytic.RoundingClean);
            Assert.True(opPaddedAnalytic.RoundingClean);
            Assert.True(opMitered.RoundingClean);

            AssertCleanClosedManifold(opAnalytic.CertainMesh, "Analytic Certain", allowEmpty: false);
            AssertCleanClosedManifold(opAnalytic.PossibleMesh, "Analytic Possible", allowEmpty: false);
            AssertCleanClosedManifold(opAnalytic.UncertainBandMesh, "Analytic Uncertain", allowEmpty: false);

            AssertCleanClosedManifold(opMitered.CertainMesh, "Mitered Certain", allowEmpty: false);
            AssertCleanClosedManifold(opMitered.PossibleMesh, "Mitered Possible", allowEmpty: false);
            AssertCleanClosedManifold(opMitered.UncertainBandMesh, "Mitered Uncertain", allowEmpty: false);

            // Mitered envelopes use exact dyadic 9/8 padding: volumes match the 9/8-padded analytic boxes tightly
            // AND strictly enclose the unpadded +-tau analytic volume interval.
            Assert.InRange(Math.Abs(opPaddedAnalytic.CertainVolume.Mid - opMitered.CertainVolume.Mid), 0.0, 1e-6);
            Assert.InRange(Math.Abs(opPaddedAnalytic.PossibleVolume.Mid - opMitered.PossibleVolume.Mid), 0.0, 1e-6);
            Assert.InRange(Math.Abs(opPaddedAnalytic.UncertainVolume.Mid - opMitered.UncertainVolume.Mid), 0.0, 1e-6);
            Assert.True(opMitered.VolumeInterval.Lo < opAnalytic.VolumeInterval.Lo);
            Assert.True(opMitered.VolumeInterval.Hi > opAnalytic.VolumeInterval.Hi);
        }

        [Fact]
        public void ConsumedInnerCore_AndExactDatum_HandledCleanly()
        {
            // Thin 1.0 plate with tau = 0.6 -> S^- is consumed (empty).
            DMesh3 thinPlate = MakeBox(0, 10, 0, 10, 0, 1.0);
            DMesh3 exactPost = MakeBox(4, 6, 4, 6, 0, 5.0);

            var opMitered = new ToleranceBandBoolean(
                ToleranceSolid.FromNominal(thinPlate, 0.6),
                ToleranceSolid.FromNominal(exactPost, 0.0),
                ExactMeshBoolean.Operations.Union) {
                StrictRounding = true
            };
            Assert.True(opMitered.Compute(), $"Consumed core failed: {opMitered.Status} {opMitered.Error}");
            Assert.True(opMitered.RoundingClean);
            // Only 2 input meshes: plate outer (inner consumed) + post exact datum (shared once).
            Assert.Equal(2L, opMitered.Counts["input_meshes"]);
            AssertCleanClosedManifold(opMitered.CertainMesh, "Certain", allowEmpty: false);
            AssertCleanClosedManifold(opMitered.PossibleMesh, "Possible", allowEmpty: false);
            AssertCleanClosedManifold(opMitered.UncertainBandMesh, "Uncertain", allowEmpty: false);

            // Exact core is just the post (2*2*5 = 20.0).
            Assert.InRange(opMitered.CertainVolume.Mid, 20.0 - 1e-6, 20.0 + 1e-6);

            // Explicit null inner core at unpadded +-0.6 is strictly enclosed by conservative 9/8-padded mitered envelope.
            var opExplicit = new ToleranceBandBoolean(
                new ToleranceSolid(null, MakeBox(-0.6, 10.6, -0.6, 10.6, -0.6, 1.6)),
                ToleranceSolid.ExactDatum(exactPost),
                ExactMeshBoolean.Operations.Union) {
                StrictRounding = true
            };
            Assert.True(opExplicit.Compute());
            Assert.InRange(opExplicit.CertainVolume.Mid, 20.0 - 1e-6, 20.0 + 1e-6);
            Assert.True(opMitered.PossibleVolume.Lo > opExplicit.PossibleVolume.Hi);
        }

        [Fact]
        public void ThinWallBreakthrough_AndSelfTouchingPossibleMesh_TopologyClean()
        {
            // Enclosure [0, 20]^3 minus cavity [2, 18]^2 x [2, 19.4] (top wall thickness = 0.60).
            // At tau = 0.25 (2*tau = 0.50 < 0.60): CertainMesh still has 1 outer shell + 1 inner cavity.
            // At tau = 0.35 (2*tau = 0.70 > 0.60): CertainMesh loses the cavity (breakthrough!), PossibleMesh retains it.
            var sealedOp = new ToleranceBandBoolean(
                MakeBoxSolid(0, 20, 0, 20, 0, 20, 0.25),
                MakeBoxSolid(2, 18, 2, 18, 2, 19.4, 0.25),
                ExactMeshBoolean.Operations.Difference) { StrictRounding = true };
            var breachOp = new ToleranceBandBoolean(
                MakeBoxSolid(0, 20, 0, 20, 0, 20, 0.35),
                MakeBoxSolid(2, 18, 2, 18, 2, 19.4, 0.35),
                ExactMeshBoolean.Operations.Difference) { StrictRounding = true };

            Assert.True(sealedOp.Compute());
            Assert.True(breachOp.Compute());
            AssertCleanClosedManifold(sealedOp.CertainMesh, "Sealed Certain", allowEmpty: false);
            AssertCleanClosedManifold(sealedOp.PossibleMesh, "Sealed Possible", allowEmpty: false);
            AssertCleanClosedManifold(breachOp.CertainMesh, "Breach Certain", allowEmpty: false);
            AssertCleanClosedManifold(breachOp.PossibleMesh, "Breach Possible", allowEmpty: false);

            Assert.Equal((1, 1), CountSignedShells(sealedOp.CertainMesh));
            Assert.Equal((1, 1), CountSignedShells(sealedOp.PossibleMesh));
            Assert.Equal((1, 0), CountSignedShells(breachOp.CertainMesh));  // Cavity breached!
            Assert.Equal((1, 1), CountSignedShells(breachOp.PossibleMesh)); // Still possibly sealed.

            // Self-touching pinch edge on PossibleMesh: two outer boxes meeting exactly along the line x=5, y=5.
            var pinchA = MakeBoxSolid(0.5, 4.5, 0.5, 4.5, 0.5, 4.5, 0.5); // Outer [0,5]x[0,5]x[0,5]
            var pinchB = MakeBoxSolid(5.5, 9.5, 5.5, 9.5, 0.5, 4.5, 0.5); // Outer [5,10]x[5,10]x[0,5]
            var pinchOp = new ToleranceBandBoolean(pinchA, pinchB, ExactMeshBoolean.Operations.Union) {
                StrictRounding = true
            };
            Assert.True(pinchOp.Compute(), $"Pinch failed: {pinchOp.Status} {pinchOp.Error}");
            Assert.True(pinchOp.RoundingClean);
            Assert.True(pinchOp.PossibleMesh.IsClosed());
            Assert.True(Invariance.AllFinite(pinchOp.PossibleMesh));
            Assert.InRange(Invariance.Volume(pinchOp.PossibleMesh), 250.0 - 1e-6, 250.0 + 1e-6);
        }

        // ====================================================================
        // 5. Input Validation & Inner \ Outer Envelope Violation Detection
        // ====================================================================

        [Fact]
        public void Validation_RejectsInvalidInputsAndOpenMeshes()
        {
            var valid = MakeBoxSolid(0, 4, 0, 4, 0, 4, 0.1);
            var expr0 = ToleranceBooleanExpr.Input(0);

            // Null / empty solids
            var opNullSolids = new ToleranceBandBoolean((IReadOnlyList<ToleranceSolid>)null, expr0);
            Assert.False(opNullSolids.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opNullSolids.Status);

            var opEmptySolids = new ToleranceBandBoolean(new ToleranceSolid[0], expr0);
            Assert.False(opEmptySolids.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opEmptySolids.Status);

            // Null expression
            var opNullExpr = new ToleranceBandBoolean(new[] { valid }, (ToleranceBooleanExpr)null);
            Assert.False(opNullExpr.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opNullExpr.Status);

            // Out-of-range index
            var opBadIdx = new ToleranceBandBoolean(new[] { valid }, ToleranceBooleanExpr.Input(2));
            Assert.False(opBadIdx.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opBadIdx.Status);

            // Unbounded expression (void maps to true)
            var opUnbounded = new ToleranceBandBoolean(new[] { valid }, ToleranceBooleanExpr.Complement(expr0));
            Assert.False(opUnbounded.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opUnbounded.Status);

            // Invalid cap / negative tolerance
            var opBadCap = new ToleranceBandBoolean(new[] { valid }, expr0) { MaxSupervaluationUncertainInputs = -1 };
            Assert.False(opBadCap.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opBadCap.Status);

            var opNegTol = new ToleranceBandBoolean(new[] { ToleranceSolid.FromNominal(MakeBox(0, 4, 0, 4, 0, 4), -0.1) }, expr0);
            Assert.False(opNegTol.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opNegTol.Status);

            // Null outer mesh
            var opNullOuter = new ToleranceBandBoolean(new[] { new ToleranceSolid(MakeBox(1, 3, 1, 3, 1, 3), null) }, expr0);
            Assert.False(opNullOuter.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opNullOuter.Status);

            // Open mesh (delete one triangle from a box)
            DMesh3 openBox = MakeBox(0, 4, 0, 4, 0, 4);
            openBox.RemoveTriangle(0);
            var opOpenExplicit = new ToleranceBandBoolean(new[] { new ToleranceSolid(null, openBox) }, expr0);
            Assert.False(opOpenExplicit.Compute());
            Assert.Equal(ToleranceBandStatus.OpenInput, opOpenExplicit.Status);

            var opOpenNominal = new ToleranceBandBoolean(new[] { ToleranceSolid.FromNominal(openBox, 0.1) }, expr0);
            Assert.False(opOpenNominal.Compute());
            Assert.Equal(ToleranceBandStatus.OpenInput, opOpenNominal.Status);

            // Pre-cancelled token
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var opCancelled = new ToleranceBandBoolean(new[] { valid }, expr0) { Cancellation = cts.Token };
            Assert.False(opCancelled.Compute());
            Assert.Equal(ToleranceBandStatus.Cancelled, opCancelled.Status);
        }

        [Fact]
        public void EnvelopeContainmentValidation_DetectsNonEmptyInnerMinusOuter()
        {
            var expr0 = ToleranceBooleanExpr.Input(0);

            // Case 1: Swapped inner and outer (Inner strictly larger than Outer)
            var swapped = new ToleranceSolid(MakeBox(0, 6, 0, 6, 0, 6), MakeBox(1, 5, 1, 5, 1, 5));
            var opSwapped = new ToleranceBandBoolean(new[] { swapped }, expr0);
            Assert.False(opSwapped.Compute());
            Assert.Equal(ToleranceBandStatus.EnvelopeViolation, opSwapped.Status);
            Assert.True(opSwapped.Counts["envelope_violation_cells"] > 0);
            Assert.Null(opSwapped.CertainMesh);

            // Case 2: Partially protruding inner (sticks out by 0.05 on +X face)
            var protruding = new ToleranceSolid(MakeBox(1, 5.05, 1, 5, 1, 5), MakeBox(0, 5, 0, 6, 0, 6));
            var opProtruding = new ToleranceBandBoolean(new[] { protruding }, expr0);
            Assert.False(opProtruding.Compute());
            Assert.Equal(ToleranceBandStatus.EnvelopeViolation, opProtruding.Status);
            Assert.True(opProtruding.Counts["envelope_violation_cells"] > 0);

            // Case 3: Disjoint inner and outer
            var disjoint = new ToleranceSolid(MakeBox(10, 12, 0, 2, 0, 2), MakeBox(0, 4, 0, 4, 0, 4));
            var opDisjoint = new ToleranceBandBoolean(new[] { disjoint }, expr0);
            Assert.False(opDisjoint.Compute());
            Assert.Equal(ToleranceBandStatus.EnvelopeViolation, opDisjoint.Status);
            Assert.True(opDisjoint.Counts["envelope_violation_cells"] > 0);

            // Case 4: Equal inner and outer (two distinct copies of the same cube) -> valid, 0 violations!
            var equalCopies = new ToleranceSolid(MakeBox(0, 4, 0, 4, 0, 4), MakeBox(0, 4, 0, 4, 0, 4));
            var opEqual = new ToleranceBandBoolean(new[] { equalCopies }, expr0) { StrictRounding = true };
            Assert.True(opEqual.Compute());
            Assert.Equal(0L, opEqual.Counts["envelope_violation_cells"]);
            Assert.Equal(0.0, opEqual.UncertainVolume.Hi);
            Assert.InRange(opEqual.CertainVolume.Mid, 64.0 - 1e-9, 64.0 + 1e-9);
        }

        // ====================================================================
        // 6. Similarity.All() Invariance (2^k Bit-Identity), Reuse & ExactInterval Sum
        // ====================================================================

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void SimilarityInvariance_ExplicitEnvelopes_ExactPow2BitIdentity(string similarityName)
        {
            Similarity s = Similarity.ByName(similarityName);
            const double tau = 0.25;

            var baseA = MakeBoxSolid(0, 8, 0, 8, 0, 6, tau);
            var baseB = MakeBoxSolid(4, 12, 2, 10, 1, 7, tau);
            var expr = ToleranceBooleanExpr.Difference(ToleranceBooleanExpr.Input(0), ToleranceBooleanExpr.Input(1));

            var refOp = new ToleranceBandBoolean(new[] { baseA, baseB }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };
            Assert.True(refOp.Compute());
            Assert.True(refOp.RoundingClean);

            var xformA = new ToleranceSolid(
                Invariance.Transformed(baseA.Inner, s),
                Invariance.Transformed(baseA.Outer, s));
            var xformB = new ToleranceSolid(
                Invariance.Transformed(baseB.Inner, s),
                Invariance.Transformed(baseB.Outer, s));

            var op = new ToleranceBandBoolean(new[] { xformA, xformB }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };
            Assert.True(op.Compute(), $"Failed under {s.Name}: {op.Status} {op.Error}");
            Assert.True(op.RoundingClean, $"Rounding not clean under {s.Name}");
            AssertCleanClosedManifold(op.CertainMesh, $"Certain({s.Name})", allowEmpty: false);
            AssertCleanClosedManifold(op.PossibleMesh, $"Possible({s.Name})", allowEmpty: false);
            AssertCleanClosedManifold(op.UncertainBandMesh, $"Uncertain({s.Name})", allowEmpty: false);

            double invScale = 1.0 / s.Scale;
            double invScale3 = invScale * invScale * invScale;
            if (s.IsExact) {
                AssertBitIdenticalVolumeScaled(refOp.CertainVolume, op.CertainVolume, invScale3);
                AssertBitIdenticalVolumeScaled(refOp.UncertainVolume, op.UncertainVolume, invScale3);
                AssertBitIdenticalVolumeScaled(refOp.PossibleVolume, op.PossibleVolume, invScale3);
                AssertBitIdenticalVolumeScaled(refOp.VolumeInterval, op.VolumeInterval, invScale3);
                AssertBitIdenticalMeshScaled(refOp.CertainMesh, op.CertainMesh, invScale, $"Certain({s.Name})");
                AssertBitIdenticalMeshScaled(refOp.PossibleMesh, op.PossibleMesh, invScale, $"Possible({s.Name})");
                AssertBitIdenticalMeshScaled(refOp.UncertainBandMesh, op.UncertainBandMesh, invScale, $"Uncertain({s.Name})");
            } else {
                double relTol = 1e-6;
                Assert.InRange(Math.Abs(op.CertainVolume.Mid * invScale3 - refOp.CertainVolume.Mid) / refOp.CertainVolume.Mid, 0.0, relTol);
                Assert.InRange(Math.Abs(op.PossibleVolume.Mid * invScale3 - refOp.PossibleVolume.Mid) / refOp.PossibleVolume.Mid, 0.0, relTol);
                Assert.InRange(Math.Abs(op.UncertainVolume.Mid * invScale3 - refOp.UncertainVolume.Mid) / refOp.UncertainVolume.Mid, 0.0, relTol);

                // Verify the 3D geometric containment chain Certain <= F(Nominal) <= Possible under rotated / UTM / scaled frames.
                DMesh3 nomA = Invariance.Transformed(MakeBox(0, 8, 0, 8, 0, 6), s);
                DMesh3 nomB = Invariance.Transformed(MakeBox(4, 12, 2, 10, 1, 7), s);
                var nomDiff = new ExactMeshBoolean(nomA, nomB, ExactMeshBoolean.Operations.Difference) { StrictRounding = true };
                Assert.True(nomDiff.Compute(), $"Nominal diff failed under {s.Name}: {nomDiff.Status} {nomDiff.Error}");
                double nomVol = Invariance.Volume(nomDiff.Result);
                Assert.True(nomVol >= op.VolumeInterval.Lo * (1.0 - 1e-9) && nomVol <= op.VolumeInterval.Hi * (1.0 + 1e-9),
                    $"Nominal volume {nomVol} outside [{op.VolumeInterval.Lo}, {op.VolumeInterval.Hi}] under {s.Name}");
                Assert.Equal(0.0, ExactDifferenceVolume(op.CertainMesh, nomDiff.Result), 12);
                Assert.Equal(0.0, ExactDifferenceVolume(nomDiff.Result, op.PossibleMesh), 12);
            }
        }

        [Fact]
        public void Pow2ScaleBitIdentity_FromNominalMiteredMode()
        {
            const double tau = 0.25;
            DMesh3 nomA = MakeBox(0, 8, 0, 8, 0, 6);
            DMesh3 nomB = MakeBox(4, 12, 2, 10, 1, 7);

            var refOp = new ToleranceBandBoolean(
                ToleranceSolid.FromNominal(nomA, tau),
                ToleranceSolid.FromNominal(nomB, tau),
                ExactMeshBoolean.Operations.Union) { StrictRounding = true };
            Assert.True(refOp.Compute());
            Assert.True(refOp.RoundingClean);

            foreach (Similarity s in new[] { Similarity.Pow2Small, Similarity.Pow2Large }) {
                var scaledOp = new ToleranceBandBoolean(
                    ToleranceSolid.FromNominal(Invariance.Transformed(nomA, s), s.ApplyLength(tau)),
                    ToleranceSolid.FromNominal(Invariance.Transformed(nomB, s), s.ApplyLength(tau)),
                    ExactMeshBoolean.Operations.Union) { StrictRounding = true };
                Assert.True(scaledOp.Compute(), $"FromNominal failed under {s.Name}: {scaledOp.Status} {scaledOp.Error}");
                Assert.True(scaledOp.RoundingClean);

                double inv = 1.0 / s.Scale;
                double inv3 = inv * inv * inv;
                AssertBitIdenticalVolumeScaled(refOp.CertainVolume, scaledOp.CertainVolume, inv3);
                AssertBitIdenticalVolumeScaled(refOp.PossibleVolume, scaledOp.PossibleVolume, inv3);
                AssertBitIdenticalVolumeScaled(refOp.VolumeInterval, scaledOp.VolumeInterval, inv3);
                AssertBitIdenticalMeshScaled(refOp.CertainMesh, scaledOp.CertainMesh, inv, $"MiteredCertain({s.Name})");
                AssertBitIdenticalMeshScaled(refOp.PossibleMesh, scaledOp.PossibleMesh, inv, $"MiteredPossible({s.Name})");
            }
        }

        [Fact]
        public void ReuseDeterminism_ComputeTwiceGivesBitIdenticalResults()
        {
            var sA = MakeBoxSolid(0, 10, 0, 10, 0, 6, 0.15);
            var sB = MakeBoxSolid(3, 9, 2, 8, 1, 7, 0.15);
            var sC = MakeBoxSolid(2, 11, 1, 9, 0, 8, 0.15);

            var expr = ToleranceBooleanExpr.Union(
                ToleranceBooleanExpr.Difference(ToleranceBooleanExpr.Input(0), ToleranceBooleanExpr.Input(1)),
                ToleranceBooleanExpr.Intersection(ToleranceBooleanExpr.Input(1), ToleranceBooleanExpr.Input(2)));

            var op = new ToleranceBandBoolean(new[] { sA, sB, sC }, expr) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };

            Assert.True(op.Compute());
            DMesh3 firstCertain = op.CertainMesh;
            DMesh3 firstPossible = op.PossibleMesh;
            DMesh3 firstUncertain = op.UncertainBandMesh;
            MaterialVolumeInterval firstVol = op.VolumeInterval;

            // Switch to Kleene3, compute, then switch back to Supervaluation and compute again on the same instance.
            op.EvaluationMode = ToleranceEvaluationMode.Kleene3;
            Assert.True(op.Compute());
            Assert.True((op.VolumeInterval.Hi - op.VolumeInterval.Lo) > (firstVol.Hi - firstVol.Lo));

            op.EvaluationMode = ToleranceEvaluationMode.Supervaluation;
            Assert.True(op.Compute());

            AssertBitIdenticalVolumeScaled(firstVol, op.VolumeInterval, 1.0);
            AssertBitIdenticalMeshScaled(firstCertain, op.CertainMesh, 1.0, "ReuseCertain");
            AssertBitIdenticalMeshScaled(firstPossible, op.PossibleMesh, 1.0, "ReusePossible");
            AssertBitIdenticalMeshScaled(firstUncertain, op.UncertainBandMesh, 1.0, "ReuseUncertain");
        }

        [Fact]
        public void OutwardVolumeIntervalSum_EnclosesExactSumAndScalesBitIdentically()
        {
            var a = new MaterialVolumeInterval(1.0, 1.0);
            var b = new MaterialVolumeInterval(1e-16, 1e-16);
            MaterialVolumeInterval sum = ToleranceBandBoolean.AddVolumeIntervalsOutward(a, b);

            // In IEEE-754 double, 1.0 + 1e-16 rounds down to 1.0, so outward upper bound MUST strictly exceed 1.0!
            Assert.True(sum.Lo >= 1.0);
            Assert.True(sum.Hi > 1.0);
            Assert.Equal(ExactInterval.Up(1.0 + 1e-16), sum.Hi);

            // Zero identity does not widen unnecessarily.
            MaterialVolumeInterval withZero = ToleranceBandBoolean.AddVolumeIntervalsOutward(a, new MaterialVolumeInterval(0.0, 0.0));
            Assert.Equal(1.0, withZero.Lo);
            Assert.Equal(1.0, withZero.Hi);

            // Exact 2^k scaling bit-identity.
            double scale = 1024.0;
            var aScaled = new MaterialVolumeInterval(a.Lo * scale, a.Hi * scale);
            var bScaled = new MaterialVolumeInterval(b.Lo * scale, b.Hi * scale);
            MaterialVolumeInterval sumScaled = ToleranceBandBoolean.AddVolumeIntervalsOutward(aScaled, bScaled);
            AssertBitIdenticalVolumeScaled(sum, sumScaled, 1.0 / scale);
        }

        [Fact]
        public void InsideOutClosedInputs_AreRefusedWithInconsistentOrientation_InAllModes()
        {
            DMesh3 goodOuter = MakeBox(0, 4, 0, 4, 0, 4);
            DMesh3 goodInner = MakeBox(0.5, 3.5, 0.5, 3.5, 0.5, 3.5);
            DMesh3 invertedOuter = new DMesh3(goodOuter);
            invertedOuter.ReverseOrientation();
            DMesh3 invertedInner = new DMesh3(goodInner);
            invertedInner.ReverseOrientation();

            // 1. Inside-out ExactDatum must fail with InconsistentOrientation (never silent empty Success).
            var opDatum = new ToleranceBandBoolean(
                new[] { ToleranceSolid.ExactDatum(invertedOuter) },
                ToleranceBooleanExpr.Input(0));
            Assert.False(opDatum.Compute());
            Assert.Equal(ToleranceBandStatus.InconsistentOrientation, opDatum.Status);

            // 2. Inside-out Outer in ExplicitEnvelopes must fail with InconsistentOrientation.
            var opBadOuter = new ToleranceBandBoolean(
                new[] { new ToleranceSolid(null, invertedOuter) },
                ToleranceBooleanExpr.Input(0));
            Assert.False(opBadOuter.Compute());
            Assert.Equal(ToleranceBandStatus.InconsistentOrientation, opBadOuter.Status);

            // 3. Inside-out Inner with outward Outer in ExplicitEnvelopes must fail with InconsistentOrientation.
            var opBadInner = new ToleranceBandBoolean(
                new[] { new ToleranceSolid(invertedInner, goodOuter) },
                ToleranceBooleanExpr.Input(0));
            Assert.False(opBadInner.Compute());
            Assert.Equal(ToleranceBandStatus.InconsistentOrientation, opBadInner.Status);

            // 4. Inside-out nominal in FromNominal mode must also fail with InconsistentOrientation.
            var opNom = new ToleranceBandBoolean(
                new[] { ToleranceSolid.FromNominal(invertedOuter, 0.1) },
                ToleranceBooleanExpr.Input(0));
            Assert.False(opNom.Compute());
            Assert.Equal(ToleranceBandStatus.InconsistentOrientation, opNom.Status);
        }

        [Fact]
        public void TryBuildMiteredEnvelopes_ValidationZeroCancelAndReuseAcrossExpressions()
        {
            DMesh3 boxA = MakeBox(0, 6, 0, 6, 0, 6);
            DMesh3 boxB = MakeBox(3, 9, 0, 6, 0, 6);

            // Unused miterLimit is ignored when tolerance == 0.0 (ExactDatum), but validated when tolerance > 0.0.
            Assert.True(ToleranceSolid.TryBuildMiteredEnvelopes(boxA, 0.0, out ToleranceSolid datumBadMiter, out ToleranceBandStatus stZeroAnyMiter, out _, miterLimit: -5.0));
            Assert.Equal(ToleranceBandStatus.Success, stZeroAnyMiter);
            Assert.Equal(ToleranceSolidMode.ExactDatum, datumBadMiter.Mode);

            Assert.False(ToleranceSolid.TryBuildMiteredEnvelopes(boxA, 0.1, out _, out ToleranceBandStatus stBadMiter, out _, miterLimit: -5.0));
            Assert.Equal(ToleranceBandStatus.InvalidInput, stBadMiter);

            var opZeroAnyMiter = new ToleranceBandBoolean(
                new[] { ToleranceSolid.FromNominal(boxA, 0.0, double.NaN) },
                ToleranceBooleanExpr.Input(0)) { StrictRounding = true };
            Assert.True(opZeroAnyMiter.Compute(), opZeroAnyMiter.Error);
            Assert.Equal(0L, opZeroAnyMiter.Counts["offset_solids"]);

            // tolerance == 0 produces ExactDatum with zero offset work.
            Assert.True(ToleranceSolid.TryBuildMiteredEnvelopes(boxA, 0.0, out ToleranceSolid datumSolid, out ToleranceBandStatus stZero, out _));
            Assert.Equal(ToleranceBandStatus.Success, stZero);
            Assert.Equal(ToleranceSolidMode.ExactDatum, datumSolid.Mode);

            // Cancellation stops cleanly.
            using (var cts = new CancellationTokenSource()) {
                cts.Cancel();
                Assert.False(ToleranceSolid.TryBuildMiteredEnvelopes(boxA, 0.1, out _, out ToleranceBandStatus stCancel, out _, cancellation: cts.Token));
                Assert.Equal(ToleranceBandStatus.Cancelled, stCancel);
            }

            // Build envelopes once and reuse across two different expressions with zero offset_solids.
            Assert.True(ToleranceSolid.TryBuildMiteredEnvelopes(boxA, 0.1, out ToleranceSolid envA, out _, out _));
            Assert.True(ToleranceSolid.TryBuildMiteredEnvelopes(boxB, 0.1, out ToleranceSolid envB, out _, out _));

            var opUnion = new ToleranceBandBoolean(envA, envB, ExactMeshBoolean.Operations.Union) { StrictRounding = true };
            var opDiff = new ToleranceBandBoolean(envA, envB, ExactMeshBoolean.Operations.Difference) { StrictRounding = true };
            Assert.True(opUnion.Compute(), opUnion.Error);
            Assert.True(opDiff.Compute(), opDiff.Error);
            Assert.Equal(0L, opUnion.Counts["offset_solids"]);
            Assert.Equal(0L, opDiff.Counts["offset_solids"]);
            Assert.True(opUnion.CertainVolume.Lo > opDiff.PossibleVolume.Hi);
        }

        [Fact]
        public void EdgeValidation_FailureRecoveryReuse_And_FromNominalUtmRotated()
        {
            Assert.Throws<ArgumentNullException>(() => ToleranceBooleanExpr.Union(new ToleranceBooleanExpr[] { null }));
            Assert.Throws<ArgumentNullException>(() => ToleranceBooleanExpr.Intersection(new ToleranceBooleanExpr[] { null }));

            var sA = MakeBoxSolid(0, 4, 0, 4, 0, 4, 0.1);
            var sB = MakeBoxSolid(2, 6, 0, 4, 0, 4, 0.1);
            var exprNary = ToleranceBooleanExpr.Union(new[] {
                ToleranceBooleanExpr.Input(0),
                ToleranceBooleanExpr.Input(1)
            });

            var op = new ToleranceBandBoolean(new[] { sA, sB }, exprNary) {
                MaxSupervaluationUncertainInputs = 21
            };
            Assert.False(op.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, op.Status);

            op.MaxSupervaluationUncertainInputs = 10;
            op.MaxSupervaluationEvaluations = -1;
            Assert.False(op.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, op.Status);

            op.MaxSupervaluationEvaluations = 1000000;
            op.EvaluationMode = (ToleranceEvaluationMode)99;
            Assert.False(op.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, op.Status);

            op.EvaluationMode = ToleranceEvaluationMode.Supervaluation;
            op.MaxPieces = 1;
            Assert.False(op.Compute());
            Assert.Equal(ToleranceBandStatus.BudgetExceeded, op.Status);

            // Recover on same instance after failures -> bit-identical to fresh instance.
            op.MaxPieces = 0;
            op.StrictRounding = true;
            Assert.True(op.Compute(), op.Error);
            var fresh = new ToleranceBandBoolean(new[] { sA, sB }, exprNary) { StrictRounding = true };
            Assert.True(fresh.Compute(), fresh.Error);
            AssertBitIdenticalVolumeScaled(fresh.VolumeInterval, op.VolumeInterval, 1.0);
            AssertBitIdenticalMeshScaled(fresh.CertainMesh, op.CertainMesh, 1.0, "FailRecoverCertain");
            AssertBitIdenticalMeshScaled(fresh.PossibleMesh, op.PossibleMesh, 1.0, "FailRecoverPossible");

            // FromNominal works cleanly under Utm and Rotated frames.
            DMesh3 nomA = MakeBox(0, 4, 0, 4, 0, 4);
            DMesh3 nomB = MakeBox(2, 6, 0, 4, 0, 4);
            foreach (Similarity sim in new[] { Similarity.Utm, Similarity.Rotated }) {
                var xfOp = new ToleranceBandBoolean(
                    ToleranceSolid.FromNominal(Invariance.Transformed(nomA, sim), sim.ApplyLength(0.1)),
                    ToleranceSolid.FromNominal(Invariance.Transformed(nomB, sim), sim.ApplyLength(0.1)),
                    ExactMeshBoolean.Operations.Union) { StrictRounding = true };
                Assert.True(xfOp.Compute(), $"FromNominal failed under {sim.Name}: {xfOp.Status} {xfOp.Error}");
                Assert.True(xfOp.RoundingClean);
                AssertCleanClosedManifold(xfOp.CertainMesh, $"UtmRotCertain({sim.Name})", allowEmpty: false);
                AssertCleanClosedManifold(xfOp.PossibleMesh, $"UtmRotPossible({sim.Name})", allowEmpty: false);
            }
        }

        [Fact]
        public void FromNominal_ConservativePadding_EnclosesPlusMinusTauOnNeedleTetAndStandardShapes()
        {
            const double tau = 0.1;

            // Sharp needle tetrahedron where unpadded MeshMiteredOffset plane/rounding error left (centroid + tau*n) outside.
            var needleTet = new DMesh3();
            int v0 = needleTet.AppendVertex(new Vector3d(0.0, 0.0, 0.0));
            int v1 = needleTet.AppendVertex(new Vector3d(1.0, 0.0, 0.0));
            int v2 = needleTet.AppendVertex(new Vector3d(0.0, 0.05, 0.0));
            int v3 = needleTet.AppendVertex(new Vector3d(0.5, 0.025, 10.0));
            needleTet.AppendTriangle(v0, v2, v1);
            needleTet.AppendTriangle(v0, v1, v3);
            needleTet.AppendTriangle(v1, v2, v3);
            needleTet.AppendTriangle(v2, v0, v3);
            Assert.True(Invariance.Volume(needleTet) > 0.0);

            var shapes = new (string name, DMesh3 mesh)[] {
                ("NeedleTet", needleTet),
                ("Box", MakeBox(0, 6, 0, 6, 0, 6)),
                ("Cylinder16", MakeCylinderZ(0, 0, 0, 6, 2.5, 16))
            };

            foreach (var (name, shape) in shapes) {
                Assert.True(
                    ToleranceSolid.TryBuildMiteredEnvelopes(shape, tau, out ToleranceSolid env, out ToleranceBandStatus st, out string err),
                    $"{name}: TryBuildMiteredEnvelopes failed: {st} {err}");
                Assert.Equal(ToleranceBandStatus.Success, st);
                Assert.NotNull(env.Outer);

                var nomTree = new DMeshAABBTree3(shape, autoBuild: true);
                var outerTree = new DMeshAABBTree3(env.Outer, autoBuild: true);

                // Every nominal face centroid shifted outward by +tau * n must lie strictly inside Outer (winding == 1).
                foreach (int tid in shape.TriangleIndices()) {
                    Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                    shape.GetTriVertices(tid, ref a, ref b, ref c);
                    Vector3d centroid = (a + b + c) / 3.0;
                    Vector3d n = (b - a).Cross(c - a).Normalized;
                    Vector3d ptOut = centroid + tau * n;
                    double wn = outerTree.WindingNumber(ptOut);
                    Assert.True(wn > 0.9, $"{name} tri {tid}: (centroid + tau*n) outside Outer (winding={wn})");
                }

                // Every vertex of Outer (and Inner if non-empty) must lie at distance >= tau from the nominal boundary.
                foreach (int vid in env.Outer.VertexIndices()) {
                    Vector3d p = env.Outer.GetVertex(vid);
                    nomTree.FindNearestTriangle(p, out double distSq);
                    double dist = Math.Sqrt(distSq);
                    Assert.True(dist >= tau, $"{name} outer vertex {vid}: dist {dist:R} < tau {tau:R}");
                }
                if (env.Inner != null) {
                    foreach (int vid in env.Inner.VertexIndices()) {
                        Vector3d p = env.Inner.GetVertex(vid);
                        nomTree.FindNearestTriangle(p, out double distSq);
                        double dist = Math.Sqrt(distSq);
                        Assert.True(dist >= tau, $"{name} inner vertex {vid}: dist {dist:R} < tau {tau:R}");
                    }
                }
            }
        }

        [Fact]
        public void Supervaluation_18OverlappingBoxes_MemoizedAndFast()
        {
            // 18 nested box envelopes sharing an uncertainty shell where ALL 18 inputs are simultaneously
            // Uncertain (|U| == 18) with MaxSupervaluationUncertainInputs = 20: without memoization/short-circuiting
            // this would evaluate 2^18 combinations per piece side; with memoization + Kleene pre-check +
            // extreme-corner probing it stays O(distinct cell states) in evaluation count.
            const int n = 18;
            var solids = new ToleranceSolid[n];
            var terms = new ToleranceBooleanExpr[n];
            for (int i = 0; i < n; ++i) {
                double e = i * 0.01;
                solids[i] = MakeBoxSolid(-e, 10.0 + e, -e, 10.0 + e, -e, 10.0 + e, 0.5);
                terms[i] = ToleranceBooleanExpr.Input(i);
            }

            var op = new ToleranceBandBoolean(solids, ToleranceBooleanExpr.Intersection(terms)) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                MaxSupervaluationUncertainInputs = 20,
                StrictRounding = true
            };
            Assert.True(op.Compute(), $"18-box intersection failed: {op.Status} {op.Error}");
            Assert.True(op.RoundingClean);
            Assert.Equal(18L, op.Counts["max_simultaneous_uncertain"]);
            Assert.True(op.Counts["material_cache_hits"] > 0);
            Assert.True(op.Counts["supervaluation_evals"] <= 2 * op.Counts["material_cache_entries"],
                $"Expected at most 2 corner evaluations per distinct cell state, got {op.Counts["supervaluation_evals"]} evals for {op.Counts["material_cache_entries"]} entries");
            Assert.Equal(0L, op.Counts["kleene_fallback_cells"]);

            // Intersection of all 18 Inner boxes = smallest Inner [0.5, 9.5]^3 => 9^3 = 729.
            // Intersection of all 18 Outer boxes = smallest Outer [-0.5, 10.5]^3 => 11^3 = 1331.
            Assert.InRange(op.CertainVolume.Mid, 729.0 - 1e-6, 729.0 + 1e-6);
            Assert.InRange(op.PossibleVolume.Mid, 1331.0 - 1e-6, 1331.0 + 1e-6);
        }

        [Fact]
        public void Supervaluation_TotalEvaluationBudget_FallsBackSoundlyToKleene_AndKillsMutants()
        {
            // Pin ConservativeOffsetPadFactor against two 0.05 safe-rounding passes (kills M2: 1.0625).
            Assert.True(ToleranceSolid.ConservativeOffsetPadFactor * (1.0 - 2.0 * 0.05) >= 1.0,
                $"ConservativeOffsetPadFactor {ToleranceSolid.ConservativeOffsetPadFactor} does not cover two 0.05 rounding passes");

            // 1. Adversarial non-monotone custom predicate with tight total budget triggers sound Kleene fallback.
            const int m = 8;
            var solidsM = new ToleranceSolid[m];
            for (int i = 0; i < m; ++i) {
                double e = i * 0.01;
                solidsM[i] = MakeBoxSolid(-e, 6.0 + e, -e, 6.0 + e, -e, 6.0 + e, 0.5);
            }
            // Only true on one interior bit pattern (0x55) -> neither corner (0x00, 0xFF) witnesses true,
            // forcing scanning past corners until MaxSupervaluationEvaluations stops it cleanly.
            Func<bool[], bool> rarePred = (bool[] s) => {
                int mask = 0;
                for (int i = 0; i < s.Length; ++i)
                    if (s[i]) mask |= (1 << i);
                return mask == 0x55;
            };
            var opBudget16 = new ToleranceBandBoolean(solidsM, ToleranceBooleanExpr.Custom(rarePred)) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                MaxSupervaluationUncertainInputs = 10,
                MaxSupervaluationEvaluations = 16,
                StrictRounding = true
            };
            Assert.True(opBudget16.Compute(), opBudget16.Error);
            Assert.True(opBudget16.RoundingClean);
            Assert.Equal(8L, opBudget16.Counts["max_simultaneous_uncertain"]);
            Assert.Equal(16L, opBudget16.Counts["supervaluation_evals"]);
            Assert.True(opBudget16.Counts["kleene_fallback_cells"] > 0);
            Assert.Equal(0.0, opBudget16.CertainVolume.Hi);
            // Kills M7 (returning sawTrue/sawFalse instead of Kleene fallback drops PossibleVolume to ~234.54 instead of ~237.49).
            Assert.InRange(opBudget16.PossibleVolume.Mid, 237.48, 237.50);
            double firstPossHi = opBudget16.PossibleVolume.Hi;
            // Kills N3 (supervalEvals not reset across repeated Compute() calls on the same instance).
            Assert.True(opBudget16.Compute(), opBudget16.Error);
            Assert.Equal(16L, opBudget16.Counts["supervaluation_evals"]);
            Assert.Equal(firstPossHi, opBudget16.PossibleVolume.Hi);

            // 2. Budget = 1: exact count == 1 (kills '>=' -> '>' and missing corner-loop budget check) and matches Kleene3 volumes (kills M7).
            var opBudget1 = new ToleranceBandBoolean(solidsM, ToleranceBooleanExpr.Custom(rarePred)) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                MaxSupervaluationUncertainInputs = 10,
                MaxSupervaluationEvaluations = 1,
                StrictRounding = true
            };
            Assert.True(opBudget1.Compute(), opBudget1.Error);
            Assert.Equal(1L, opBudget1.Counts["supervaluation_evals"]);
            Assert.True(opBudget1.Counts["kleene_fallback_cells"] > 0);

            var opKleene = new ToleranceBandBoolean(solidsM, ToleranceBooleanExpr.Custom(rarePred)) {
                EvaluationMode = ToleranceEvaluationMode.Kleene3,
                StrictRounding = true
            };
            Assert.True(opKleene.Compute(), opKleene.Error);
            Assert.Equal(opKleene.CertainVolume.Lo, opBudget1.CertainVolume.Lo);
            Assert.Equal(opKleene.CertainVolume.Hi, opBudget1.CertainVolume.Hi);
            Assert.Equal(opKleene.PossibleVolume.Lo, opBudget1.PossibleVolume.Lo);
            Assert.Equal(opKleene.PossibleVolume.Hi, opBudget1.PossibleVolume.Hi);

            // 3. Budget = 0 means unlimited evaluation count (kills M9: budget 0 treated as zero instead of unlimited).
            var singleBox = MakeBoxSolid(0, 6, 0, 6, 0, 6, 0.5);
            var xorSelf = ToleranceBooleanExpr.SymmetricDifference(
                ToleranceBooleanExpr.Input(0), ToleranceBooleanExpr.Input(0));
            var opUnlimited = new ToleranceBandBoolean(new[] { singleBox }, xorSelf) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                MaxSupervaluationEvaluations = 0,
                StrictRounding = true
            };
            Assert.True(opUnlimited.Compute(), opUnlimited.Error);
            Assert.Equal(0L, opUnlimited.Counts["kleene_fallback_cells"]);
            Assert.Equal(0.0, opUnlimited.PossibleVolume.Hi);

            // 4. Custom predicate mutating its states array must not corrupt supervaluation.
            Func<bool[], bool> mutatingPred = (bool[] s) => {
                bool result = s[0] && !s[0]; // always false
                s[0] = !s[0]; // mutate caller's array
                return result;
            };
            var opMut = new ToleranceBandBoolean(new[] { singleBox }, ToleranceBooleanExpr.Custom(mutatingPred)) {
                EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                StrictRounding = true
            };
            Assert.True(opMut.Compute(), opMut.Error);
            Assert.Equal(0.0, opMut.PossibleVolume.Hi);
        }

        [Fact]
        public void Supervaluation_NodeVisitWorkCap_BoundsLargeRepeatedAst_DeepChains_AndRejectsDagBombs()
        {
            // 1. Always-false expression over 20 uncertain boxes repeated 200 times (~16,000 AST nodes).
            // Total AST node-visit cap (50M) bounds work both at default MaxSupervaluationEvaluations and at 0 (no eval-count cap).
            const int n = 20;
            var solids = new ToleranceSolid[n];
            var diffTerms = new ToleranceBooleanExpr[n];
            for (int i = 0; i < n; ++i) {
                double e = i * 0.01;
                solids[i] = MakeBoxSolid(-e, 10.0 + e, -e, 10.0 + e, -e, 10.0 + e, 0.5);
                // Input(i) XOR Input(i) is always false under concrete eval, Uncertain under Kleene3.
                diffTerms[i] = ToleranceBooleanExpr.SymmetricDifference(
                    ToleranceBooleanExpr.Input(i), ToleranceBooleanExpr.Input(i));
            }
            ToleranceBooleanExpr oneCopy = ToleranceBooleanExpr.Union(diffTerms);
            var copies = new ToleranceBooleanExpr[200];
            for (int c = 0; c < copies.Length; ++c)
                copies[c] = oneCopy;
            ToleranceBooleanExpr huge = ToleranceBooleanExpr.Union(copies);

            foreach (long evalBudget in new long[] { 1000000L, 0L }) {
                var opHuge = new ToleranceBandBoolean(solids, huge) {
                    EvaluationMode = ToleranceEvaluationMode.Supervaluation,
                    MaxSupervaluationUncertainInputs = 20,
                    MaxSupervaluationEvaluations = evalBudget
                };
                Assert.True(opHuge.Compute(), opHuge.Error);
                Assert.True(opHuge.Counts["expression_tree_nodes"] > 10000);
                Assert.True(opHuge.Counts["total_expression_node_visits"] <= opHuge.MaxTotalExpressionNodeVisits,
                    $"Total node visits {opHuge.Counts["total_expression_node_visits"]} exceeded cap {opHuge.MaxTotalExpressionNodeVisits}");
                Assert.True(opHuge.Counts["kleene_fallback_cells"] > 0);
                Assert.Equal(0.0, opHuge.CertainVolume.Hi);
            }

            // 2. Exponential DAG-doubling bombs (30, 64, and 70 doublings) are rejected immediately with InvalidInput.
            //    Direct saturated walk-size assert kills Mutant N2/G instantaneously without timing out.
            foreach (int doublings in new[] { 30, 64, 70 }) {
                ToleranceBooleanExpr dag = ToleranceBooleanExpr.Input(0);
                for (int d = 0; d < doublings; ++d)
                    dag = ToleranceBooleanExpr.Union(dag, dag);
                long walkCap = ToleranceBandBoolean.MaxExpressionTreeWalkSize + 1L;
                Assert.Equal(walkCap, dag.ComputeTreeWalkSize(new Dictionary<ToleranceBooleanExpr, long>(), walkCap));
                var opDag = new ToleranceBandBoolean(new[] { solids[0] }, dag);
                Assert.False(opDag.Compute());
                Assert.Equal(ToleranceBandStatus.InvalidInput, opDag.Status);
            }

            // 3. B1 reproducer: Union of 47 chained boxes doubled 19 times (~49.28M walk size > 1M limit) -> InvalidInput immediately.
            var chain47 = new ToleranceSolid[47];
            var terms47 = new ToleranceBooleanExpr[47];
            for (int i = 0; i < 47; ++i) {
                chain47[i] = MakeBoxSolid(i * 4.0, i * 4.0 + 2.0, 0, 2, 0, 2, 0.25);
                terms47[i] = ToleranceBooleanExpr.Input(i);
            }
            ToleranceBooleanExpr chainExpr19 = ToleranceBooleanExpr.Union(terms47);
            for (int d = 0; d < 19; ++d)
                chainExpr19 = ToleranceBooleanExpr.Intersection(chainExpr19, chainExpr19);
            var opChain47 = new ToleranceBandBoolean(chain47, chainExpr19);
            Assert.False(opChain47.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opChain47.Status);

            // 4. B1 total definite+Kleene node-visit budget: 47 disjoint boxes with walk size ~770k (< 1M) has > 94 distinct cell
            //    states -> > 72M node visits -> aborts cleanly with BudgetExceeded once total visits reach default 50M.
            ToleranceBooleanExpr chainExpr13 = ToleranceBooleanExpr.Union(terms47); // 93 nodes
            for (int d = 0; d < 13; ++d) // 93 * 2^13 + (2^13 - 1) = 770,047 nodes (<= 1,000,000)
                chainExpr13 = ToleranceBooleanExpr.Intersection(chainExpr13, chainExpr13);
            var opTotalCap = new ToleranceBandBoolean(chain47, chainExpr13);
            Assert.Equal(50000000L, opTotalCap.MaxTotalExpressionNodeVisits);
            Assert.False(opTotalCap.Compute());
            Assert.Equal(ToleranceBandStatus.BudgetExceeded, opTotalCap.Status);
            Assert.Null(opTotalCap.CertainMesh);
            Assert.True(opTotalCap.Counts["total_expression_node_visits"] <= opTotalCap.MaxTotalExpressionNodeVisits);

            // 5. B2 reproducer: 100,000-deep left-folded AST (walk size 200,001 <= 1M) must not stack-overflow.
            ToleranceBooleanExpr deep = ToleranceBooleanExpr.Input(0);
            for (int i = 0; i < 100000; ++i)
                deep = ToleranceBooleanExpr.Union(deep, ToleranceBooleanExpr.Input(0));
            Assert.True(deep.EvalConcrete(new[] { true }));
            Assert.False(deep.EvalConcrete(new[] { false }));
            Assert.Equal(ToleranceTruthValue.Uncertain, deep.EvalKleene(new[] { ToleranceTruthValue.Uncertain }));

            var boxDeep = MakeBoxSolid(0, 4, 0, 4, 0, 4, 0.5);
            var opDeep = new ToleranceBandBoolean(new[] { boxDeep }, deep) { StrictRounding = true };
            Assert.True(opDeep.Compute(), opDeep.Error);
            Assert.Equal(200001L, opDeep.Counts["expression_tree_nodes"]);
            Assert.InRange(opDeep.CertainVolume.Mid, 27.0 - 1e-6, 27.0 + 1e-6); // 3^3
            Assert.InRange(opDeep.PossibleVolume.Mid, 125.0 - 1e-6, 125.0 + 1e-6); // 5^3
        }

        [Fact]
        public void ComplementWalkSize_PublicNodeVisitCap_AndAllDefiniteOrUncertainCells_KillMutantsBCDM()
        {
            var singleSolid = MakeBoxSolid(0, 2, 0, 2, 0, 2, 0.25);

            // 1. Complement nested 1,000,000 times over Input(0) (walk = 1,000,001 > 1,000,000) -> InvalidInput (kills Mutant M).
            ToleranceBooleanExpr notChain = ToleranceBooleanExpr.Input(0);
            for (int i = 0; i < 1000000; ++i)
                notChain = ToleranceBooleanExpr.Complement(notChain);
            var opNot = new ToleranceBandBoolean(new[] { singleSolid }, notChain);
            Assert.False(opNot.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opNot.Status);

            // 2. Public MaxTotalExpressionNodeVisits validation: < 1 -> InvalidInput (finite bound, no 0 = unlimited).
            var opBadCap = new ToleranceBandBoolean(new[] { singleSolid }, ToleranceBooleanExpr.Input(0)) {
                MaxTotalExpressionNodeVisits = 0
            };
            Assert.False(opBadCap.Compute());
            Assert.Equal(ToleranceBandStatus.InvalidInput, opBadCap.Status);

            // 3. 60 disjoint boxes with 10,000-deep Union chain (walk = 20,001): 60 cells -> ~1.2M visits.
            //    At MaxTotalExpressionNodeVisits = 500,000 both all-definite and all-uncertain runs hit BudgetExceeded fast,
            //    and raising MaxTotalExpressionNodeVisits to 5,000,000 lets them succeed cleanly.
            const int count = 60;
            var exactSolids = new ToleranceSolid[count];
            var uncertainOnlySolids = new ToleranceSolid[count];
            for (int i = 0; i < count; ++i) {
                DMesh3 box = MakeBox(i * 4.0, i * 4.0 + 2.0, 0, 2, 0, 2);
                exactSolids[i] = new ToleranceSolid(box, box);
                uncertainOnlySolids[i] = new ToleranceSolid(null, box);
            }

            ToleranceBooleanExpr chain = ToleranceBooleanExpr.Input(0);
            for (int i = 1; i <= 10000; ++i)
                chain = ToleranceBooleanExpr.Union(chain, ToleranceBooleanExpr.Input(i % count));

            // All cells definite (uncCount == 0 for every cell): kills Mutant B (definite visits not counted).
            var opDefinite = new ToleranceBandBoolean(exactSolids, chain) {
                MaxTotalExpressionNodeVisits = 500000L
            };
            Assert.False(opDefinite.Compute());
            Assert.Equal(ToleranceBandStatus.BudgetExceeded, opDefinite.Status);
            Assert.Null(opDefinite.CertainMesh);
            Assert.True(opDefinite.Counts["total_expression_node_visits"] <= opDefinite.MaxTotalExpressionNodeVisits);

            // Raising MaxTotalExpressionNodeVisits lets the same capped input succeed cleanly.
            var opDefiniteRaised = new ToleranceBandBoolean(exactSolids, chain) {
                MaxTotalExpressionNodeVisits = 5000000L
            };
            Assert.True(opDefiniteRaised.Compute(), opDefiniteRaised.Error);
            Assert.True(opDefiniteRaised.Counts["total_expression_node_visits"] > 500000L);

            // All cells uncertain (no inner core) under Kleene3: kills Mutants C and D (Kleene check / count removed).
            var opUncertain = new ToleranceBandBoolean(uncertainOnlySolids, chain) {
                EvaluationMode = ToleranceEvaluationMode.Kleene3,
                MaxTotalExpressionNodeVisits = 500000L
            };
            Assert.False(opUncertain.Compute());
            Assert.Equal(ToleranceBandStatus.BudgetExceeded, opUncertain.Status);
            Assert.Null(opUncertain.CertainMesh);
            Assert.True(opUncertain.Counts["total_expression_node_visits"] <= opUncertain.MaxTotalExpressionNodeVisits);
        }

        [Fact]
        public void KleeneXor_SingleUncertainOperand_And_VerifyEnvelopeContainmentFalse_PokeThroughIsUncertain()
        {
            // 1. Exhaustive 3x3 truth table for ToleranceKleeneOps.Xor (kills mutant requiring BOTH operands uncertain).
            var vals = new[] { ToleranceTruthValue.False, ToleranceTruthValue.Uncertain, ToleranceTruthValue.True };
            foreach (var a in vals) {
                foreach (var b in vals) {
                    ToleranceTruthValue got = ToleranceKleeneOps.Xor(a, b);
                    ToleranceTruthValue expected = (a == ToleranceTruthValue.Uncertain || b == ToleranceTruthValue.Uncertain)
                        ? ToleranceTruthValue.Uncertain
                        : (a != b ? ToleranceTruthValue.True : ToleranceTruthValue.False);
                    Assert.Equal(expected, got);
                }
            }

            // End-to-end Kleene3 SymmetricDifference with solid 0 uncertain and solid 1 ExactDatum (definite).
            var uncBox = MakeBoxSolid(0, 6, 0, 6, 0, 6, 0.25);
            var exactBox = ToleranceSolid.ExactDatum(MakeBox(3, 9, 0, 6, 0, 6));
            var xorExpr = ToleranceBooleanExpr.SymmetricDifference(
                ToleranceBooleanExpr.Input(0),
                ToleranceBooleanExpr.Input(1));
            var opXor = new ToleranceBandBoolean(new[] { uncBox, exactBox }, xorExpr) {
                EvaluationMode = ToleranceEvaluationMode.Kleene3,
                StrictRounding = true
            };
            Assert.True(opXor.Compute(), opXor.Error);
            Assert.True(opXor.RoundingClean);
            Assert.True(opXor.UncertainBandMesh.TriangleCount > 0);
            Assert.True(opXor.UncertainVolume.Lo > 0.0);

            // 2. VerifyEnvelopeContainment = false: inner poke-through [5, 5.5]x[1,5]x[1,5] (vol = 8) must be Uncertain, NOT True!
            var pokeSolid = new ToleranceSolid(
                MakeBox(1, 5.5, 1, 5, 1, 5), // vol = 4.5 * 4 * 4 = 72 (64 inside Outer, 8 poking outside Outer)
                MakeBox(0, 5, 0, 6, 0, 6));  // vol = 5 * 6 * 6 = 180
            var opNoVerify = new ToleranceBandBoolean(new[] { pokeSolid }, ToleranceBooleanExpr.Input(0)) {
                VerifyEnvelopeContainment = false,
                StrictRounding = true
            };
            Assert.True(opNoVerify.Compute(), opNoVerify.Error);
            Assert.True(opNoVerify.RoundingClean);
            Assert.True(opNoVerify.Counts["envelope_violation_cells"] > 0);
            // Certain must be ONLY Inner ∩ Outer = [1, 5]^3 (vol = 64), NOT 72!
            Assert.InRange(opNoVerify.CertainVolume.Mid, 64.0 - 1e-6, 64.0 + 1e-6);
            // Uncertain must include both Outer \ Inner (180 - 64 = 116) AND poke-through Inner \ Outer (8) => 124.
            Assert.InRange(opNoVerify.UncertainVolume.Mid, 124.0 - 1e-6, 124.0 + 1e-6);
        }

        [Fact]
        public void MaxRoundingBound_PopulatedOnSuccess_AndResetOnFailure()
        {
            var sA = new ToleranceSolid(
                Invariance.Transformed(MakeBox(0.2, 5.8, 0.2, 5.8, 0.2, 5.8), Similarity.Rotated),
                Invariance.Transformed(MakeBox(-0.2, 6.2, -0.2, 6.2, -0.2, 6.2), Similarity.Rotated));
            var sB = new ToleranceSolid(
                Invariance.Transformed(MakeBox(3.2, 8.8, 0.2, 5.8, 0.2, 5.8), Similarity.Rotated),
                Invariance.Transformed(MakeBox(2.8, 9.2, -0.2, 6.2, -0.2, 6.2), Similarity.Rotated));

            var op = new ToleranceBandBoolean(sA, sB, ExactMeshBoolean.Operations.Union) {
                StrictRounding = true
            };
            Assert.Equal(0.0, op.MaxRoundingBound);
            Assert.True(op.Compute(), op.Error);
            Assert.True(op.RoundingClean);
            Assert.True(op.MaxRoundingBound > 0.0 && MathUtil.IsFinite(op.MaxRoundingBound));

            // Subsequent failed Compute resets MaxRoundingBound back to 0.
            op.MaxPieces = 1;
            Assert.False(op.Compute());
            Assert.Equal(0.0, op.MaxRoundingBound);
        }
    }
}
