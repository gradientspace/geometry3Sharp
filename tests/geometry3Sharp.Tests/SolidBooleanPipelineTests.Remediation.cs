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

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 5A + 5B tests for SolidBooleanPipeline: F6 CountInsideOutCells lock (with SafeRounding kept configurable),
    /// F7 Report.Clean contract, upfront non-finite witness validation, fast O(V+T) Diagnose(), Similarity.All()
    /// invariance, typed SolidBooleanRemediation coverage across all statuses/warnings, reflection schema parity,
    /// reuse, and determinism.
    /// </summary>
    public partial class SolidBooleanPipelineTests
    {
        static DMesh3 RemBox(Vector3d min, Vector3d max, bool invert = false)
        {
            DMesh3 m = new TrivialBox3Generator { Box = new Box3d(new AxisAlignedBox3d(min, max)) }.Generate().MakeDMesh();
            if (invert)
                m.ReverseOrientation();
            return m;
        }

        static DMesh3 RemOpenBoxMissingTop(Vector3d min, Vector3d max)
        {
            DMesh3 m = RemBox(min, max);
            double top = m.GetBounds().Max.z;
            foreach (int tid in m.TriangleIndices().ToList()) {
                Index3i tv = m.GetTriangle(tid);
                if (m.GetVertex(tv.a).z == top && m.GetVertex(tv.b).z == top && m.GetVertex(tv.c).z == top)
                    m.RemoveTriangle(tid);
            }
            return m;
        }

        static DMesh3 RemOpenBoxMissingTopAndBottom(Vector3d min, Vector3d max)
        {
            DMesh3 m = RemOpenBoxMissingTop(min, max);
            double bot = m.GetBounds().Min.z;
            foreach (int tid in m.TriangleIndices().ToList()) {
                Index3i tv = m.GetTriangle(tid);
                if (m.GetVertex(tv.a).z == bot && m.GetVertex(tv.b).z == bot && m.GetVertex(tv.c).z == bot)
                    m.RemoveTriangle(tid);
            }
            return m;
        }

        static DMesh3 RemFlatSheet(double z, double lo, double hi)
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(lo, lo, z));
            int v1 = m.AppendVertex(new Vector3d(hi, lo, z));
            int v2 = m.AppendVertex(new Vector3d(hi, hi, z));
            int v3 = m.AppendVertex(new Vector3d(lo, hi, z));
            m.AppendTriangle(v0, v1, v2);
            m.AppendTriangle(v0, v2, v3);
            return m;
        }

        static DMesh3 RemOutwardCavityBox()
        {
            // Outer box [0, 4]^3 plus inner cavity [1, 3]^3 also oriented outward -> winding number 2 inside cavity
            DMesh3 m = RemBox(Vector3d.Zero, new Vector3d(4, 4, 4));
            DMesh3 inner = RemBox(new Vector3d(1, 1, 1), new Vector3d(3, 3, 3));
            MeshEditor.Append(m, inner);
            return m;
        }

        static void AssertRunRemediationsValid(IEnumerable<SolidBooleanRemediation> runRemediations)
        {
            var seen = new HashSet<(string, int)>();
            foreach (SolidBooleanRemediation r in runRemediations) {
                Assert.True(seen.Add((r.ActionId, r.TargetInput)),
                    $"Duplicate remediation ({r.ActionId}, target={r.TargetInput}) emitted in a single run");
            }
            AssertRemediationSchemaParity(runRemediations);
        }

        static void AssertRemediationSchemaParity(IEnumerable<SolidBooleanRemediation> remediations)
        {
            Type pipeType = typeof(SolidBooleanPipeline);
            Type boolType = typeof(ExactMeshBoolean);
            foreach (SolidBooleanRemediation r in remediations) {
                Assert.False(string.IsNullOrWhiteSpace(r.ActionId));
                Assert.False(string.IsNullOrWhiteSpace(r.Assumption));
                Assert.NotNull(r.ParameterDelta);
                Assert.NotNull(r.Metrics);
                foreach (KeyValuePair<string, double> mkv in r.Metrics) {
                    Assert.True(MathUtil.IsFinite(mkv.Value),
                        $"Remediation '{r.ActionId}' metric '{mkv.Key}' must be finite, got {mkv.Value}");
                }
                if (r.Risk == RemediationRiskClass.IntentDependent)
                    Assert.True(r.RequiresIntentConfirmation, $"IntentDependent action '{r.ActionId}' must require intent confirmation");
                if (r.Risk == RemediationRiskClass.GeometryPreserving)
                    Assert.False(r.RequiresIntentConfirmation, $"GeometryPreserving action '{r.ActionId}' must not require intent confirmation");
                if (r.HasWitnessPoint) {
                    Assert.True(MathUtil.IsFinite(r.WitnessPoint.x) && MathUtil.IsFinite(r.WitnessPoint.y) && MathUtil.IsFinite(r.WitnessPoint.z),
                        $"WitnessPoint of '{r.ActionId}' must be finite");
                }
                foreach (KeyValuePair<string, string> kv in r.ParameterDelta) {
                    FieldInfo field = pipeType.GetField(kv.Key, BindingFlags.Public | BindingFlags.Instance);
                    PropertyInfo prop = pipeType.GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance);
                    Assert.True(field != null || prop != null,
                        $"Remediation '{r.ActionId}' emitted ParameterDelta key '{kv.Key}' which is not a public instance member of SolidBooleanPipeline");
                    Type memberType = field != null ? field.FieldType : prop.PropertyType;
                    Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"Remediation '{r.ActionId}' has empty value for '{kv.Key}'");
                    if (memberType.IsEnum) {
                        bool parsed;
                        try {
                            Enum.Parse(memberType, kv.Value);
                            parsed = true;
                        } catch (ArgumentException) {
                            parsed = false;
                        }
                        Assert.True(parsed,
                            $"Remediation '{r.ActionId}' value '{kv.Value}' does not parse as enum {memberType.Name}");
                    } else if (memberType == typeof(bool)) {
                        Assert.True(bool.TryParse(kv.Value, out _),
                            $"Remediation '{r.ActionId}' value '{kv.Value}' does not parse as bool");
                    } else if (memberType == typeof(int)) {
                        Assert.True(int.TryParse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
                            $"Remediation '{r.ActionId}' value '{kv.Value}' does not parse as int");
                    } else if (memberType == typeof(double)) {
                        Assert.True(double.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv) && MathUtil.IsFinite(dv),
                            $"Remediation '{r.ActionId}' value '{kv.Value}' does not parse as finite double");
                    } else if (kv.Key == "InputRoles") {
                        bool parsedRole;
                        try {
                            Enum.Parse(typeof(ExactMeshBoolean.InputRole), kv.Value);
                            parsedRole = true;
                        } catch (ArgumentException) {
                            parsedRole = false;
                        }
                        Assert.True(parsedRole,
                            $"Remediation '{r.ActionId}' InputRoles value '{kv.Value}' does not parse as ExactMeshBoolean.InputRole");
                    } else if (kv.Key == "ConfigureBoolean") {
                        bool existsOnBool = boolType.GetField(kv.Value, BindingFlags.Public | BindingFlags.Instance) != null
                            || boolType.GetProperty(kv.Value, BindingFlags.Public | BindingFlags.Instance) != null;
                        Assert.True(existsOnBool,
                            $"Remediation '{r.ActionId}' ConfigureBoolean target '{kv.Value}' is not a public instance member of ExactMeshBoolean");
                    }
                }
            }
        }

        [Fact]
        public void F6_ConfigureBoolean_LocksCountInsideOutCells_ButKeepsSafeRoundingConfigurable()
        {
            DMesh3 good = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 inverted = RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2), invert: true);

            // 1. With AllowInsideOutInputs = false, ConfigureBoolean cannot disable CountInsideOutCells (single-pass)
            var locked = new SolidBooleanPipeline(good, inverted, U) {
                ConfigureBoolean = op => op.CountInsideOutCells = false
            };
            Assert.False(locked.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, locked.Status);
            Assert.Null(locked.Result);
            Assert.True(locked.Report.InsideOutCells > 0);
            Assert.Contains(locked.Report.Remediations, r => r.ActionId == "orient_by_nesting");

            // 2. Same F6 lock holds in BatchUnion = ForceBatched (including raw merge node)
            var batchMeshes = new List<DMesh3> {
                RemBox(Vector3d.Zero, new Vector3d(2, 2, 2)),
                RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2)),
                RemBox(new Vector3d(2, 0, 0), new Vector3d(4, 2, 2), invert: true)
            };
            var lockedBatch = new SolidBooleanPipeline(batchMeshes, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                ConfigureBoolean = op => op.CountInsideOutCells = false
            };
            Assert.False(lockedBatch.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, lockedBatch.Status);
            Assert.True(lockedBatch.Report.InsideOutCells > 0);

            // 3. With AllowInsideOutInputs = true, caller may disable CountInsideOutCells via ConfigureBoolean
            var allowed = new SolidBooleanPipeline(good, inverted, U) {
                AllowInsideOutInputs = true,
                ConfigureBoolean = op => op.CountInsideOutCells = false
            };
            Assert.True(allowed.Compute(), allowed.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, allowed.Status);
            Assert.Equal(0, allowed.Report.InsideOutCells);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(allowed.Result));

            // 4. SafeRounding stays configurable (NOT locked): disabling it lets a clean 2^250 box union succeed
            double s = Math.Pow(2.0, 250);
            DMesh3 hugeA = RemBox(Vector3d.Zero, new Vector3d(s, s, s));
            DMesh3 hugeB = RemBox(new Vector3d(0.5 * s, 0, 0), new Vector3d(1.5 * s, s, s));
            bool sawSafeRoundingOff = false;
            var noSafeRound = new SolidBooleanPipeline(hugeA, hugeB, U) {
                ConfigureBoolean = op => { op.SafeRounding = false; sawSafeRoundingOff = !op.SafeRounding; }
            };
            Assert.True(noSafeRound.Compute(), noSafeRound.Error);
            Assert.True(sawSafeRoundingOff);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, noSafeRound.Status);
            Assert.NotNull(noSafeRound.Result);
            Assert.True(noSafeRound.Result.TriangleCount > 0);
        }

        [Fact]
        public void F7_ReportClean_RemainsExactNotCleanReasonEmpty()
        {
            DMesh3 a = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 b = RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2));
            DMesh3 far = RemBox(new Vector3d(10, 0, 0), new Vector3d(12, 2, 2));
            DMesh3 open = RemOpenBoxMissingTop(Vector3d.Zero, new Vector3d(2, 2, 2));

            // Clean success -> NotCleanReason == "" and Clean == true
            var clean = new SolidBooleanPipeline(a, b, U);
            Assert.True(clean.Compute(), clean.Error);
            Assert.Equal("", clean.Report.NotCleanReason);
            Assert.True(clean.Report.Clean);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(clean.Result));

            // Empty intersection -> NotCleanReason == "empty" and Clean == false
            var empty = new SolidBooleanPipeline(a, far, I);
            Assert.True(empty.Compute(), empty.Error);
            Assert.Equal("empty", empty.Report.NotCleanReason);
            Assert.False(empty.Report.Clean);

            // Failed run (OpenInput) -> owner decision F7: Clean stays literally NotCleanReason == ""
            var failed = new SolidBooleanPipeline(a, open, U);
            Assert.False(failed.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, failed.Status);
            Assert.Equal("", failed.Report.NotCleanReason);
            Assert.Equal(failed.Report.NotCleanReason == "", failed.Report.Clean);
            Assert.NotEmpty(failed.Report.Remediations);
        }

        [Fact]
        public void UpfrontValidation_RefusesNonFiniteWithWitness_AllowsValidOutOfRangePaths()
        {
            DMesh3 a = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));

            // 1. NaN and Infinity fail upfront with InvalidInput, vertex witness, and remediation
            foreach (double badVal in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity }) {
                DMesh3 bad = RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2));
                bad.SetVertex(3, new Vector3d(1, badVal, 0));
                var p = new SolidBooleanPipeline(a, bad, U);
                Assert.False(p.Compute());
                Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, p.Status);
                Assert.Contains("input 1", p.Error);
                Assert.Contains("vertex 3", p.Error);
                SolidBooleanRemediation rem = Assert.Single(p.Report.Remediations);
                Assert.Equal("fix_non_finite_coordinates", rem.ActionId);
                Assert.Equal(RemediationRiskClass.InspectOnly, rem.Risk);
                Assert.Equal(1, rem.TargetInput);
                Assert.Equal(3.0, rem.Metrics["vertex_id"]);
            }

            // 2. Disjoint Intersection at 2^250 succeeds today and MUST NOT be refused upfront
            double huge = Math.Pow(2.0, 250);
            DMesh3 h1 = RemBox(Vector3d.Zero, new Vector3d(huge, huge, huge));
            DMesh3 h2 = RemBox(new Vector3d(2 * huge, 0, 0), new Vector3d(3 * huge, huge, huge));
            var disjointHuge = new SolidBooleanPipeline(h1, h2, I);
            Assert.True(disjointHuge.Compute(), disjointHuge.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, disjointHuge.Status);
            Assert.Equal(0, disjointHuge.Result.TriangleCount);

            // 3. When overlapping 2^250 Union hits SafeRounding OutsideRange, it fails with BooleanFailed + rescale remediation
            DMesh3 hOverlap = RemBox(new Vector3d(0.5 * huge, 0, 0), new Vector3d(1.5 * huge, huge, huge));
            var overlapHuge = new SolidBooleanPipeline(h1, hOverlap, U) { AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.None };
            Assert.False(overlapHuge.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, overlapHuge.Status);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.RoundingNotClean, overlapHuge.BooleanStatus);
            Assert.Contains(overlapHuge.Report.Remediations, r => r.ActionId == "rescale_inputs_into_rounding_range" && r.HasWitnessPoint);
        }

        [Fact]
        public void Diagnose_ClassifiesClosedOpenSheetFlippedInsideOutNonFiniteAndOutOfRange_WithoutMutatingInputs()
        {
            DMesh3 closed = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 soupClosed = Soup(closed);
            DMesh3 open1Loop = RemOpenBoxMissingTop(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 open2Loops = RemOpenBoxMissingTopAndBottom(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 sheet = RemFlatSheet(1.0, -1.0, 3.0);
            DMesh3 flipped = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            flipped.ReverseTriOrientation(0);
            flipped.ReverseTriOrientation(1);
            DMesh3 insideOut = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2), invert: true);
            DMesh3 nanMesh = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            nanMesh.SetVertex(2, new Vector3d(0, 0, double.NaN));
            double huge = Math.Pow(2.0, 250);
            DMesh3 hugeMesh = RemBox(Vector3d.Zero, new Vector3d(huge, huge, huge));
            DMesh3 subnormalMesh = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            subnormalMesh.SetVertex(0, new Vector3d(double.Epsilon, 0, 0));

            // Snapshot flipped mesh vertices/triangles to prove Diagnose() never mutates inputs
            Vector3d[] flippedVertsBefore = flipped.VertexIndices().Select(v => flipped.GetVertex(v)).ToArray();
            Index3i[] flippedTrisBefore = flipped.TriangleIndices().Select(t => flipped.GetTriangle(t)).ToArray();

            // 1. Clean closed + unwelded closed soup
            var pClean = new SolidBooleanPipeline(closed, soupClosed, U);
            Assert.True(pClean.Diagnose(), pClean.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, pClean.Status);
            Assert.Null(pClean.Result);
            Assert.Equal(2, pClean.Report.InputDiagnostics.Count);
            foreach (SolidBooleanInputDiagnosis d in pClean.Report.InputDiagnostics) {
                Assert.True(d.Finite);
                Assert.True(d.Closed);
                Assert.True(d.ClosedIgnoringOrientation);
                Assert.Equal(0, d.BoundaryEdgeCount);
                Assert.Equal(0, d.BoundaryLoopCount);
                Assert.Equal(0.0, d.BoundaryLength);
                Assert.Equal(0.0, d.BoundaryLengthRatio);
                Assert.Equal(0, d.InconsistentOrientationFlipCount);
                Assert.False(d.HasInconsistentOrientation);
                Assert.False(d.IsInsideOut);
                Assert.InRange(d.SignedVolume, 7.999999, 8.000001);
                Assert.InRange(d.SurfaceArea, 23.999999, 24.000001);
                Assert.InRange(d.EstimatedThickness, 2.0 / 3.0 - 1e-9, 2.0 / 3.0 + 1e-9);
                Assert.False(d.HasWitnessPoint);
            }
            Assert.Empty(pClean.Report.Remediations);

            // 2. Open box (1 missing face -> 4 boundary edges, 1 loop) + 2 missing faces (8 edges, 2 loops)
            var pOpen = new SolidBooleanPipeline(new[] { open1Loop, open2Loops }, U);
            Assert.False(pOpen.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, pOpen.Status);
            SolidBooleanInputDiagnosis d1 = pOpen.Report.InputDiagnostics[0];
            SolidBooleanInputDiagnosis d2 = pOpen.Report.InputDiagnostics[1];
            Assert.False(d1.Closed);
            Assert.False(d1.ClosedIgnoringOrientation);
            Assert.Equal(4, d1.BoundaryEdgeCount);
            Assert.Equal(1, d1.BoundaryLoopCount);
            Assert.InRange(d1.BoundaryLength, 7.999999, 8.000001);
            Assert.True(d1.BoundaryLengthRatio > 0);
            Assert.True(d1.HasWitnessPoint);
            Assert.Equal(8, d2.BoundaryEdgeCount);
            Assert.Equal(2, d2.BoundaryLoopCount);
            Assert.Contains(pOpen.Report.Remediations, r => r.ActionId == "set_input_repair_auto" && r.TargetInput == 0 && r.HasWitnessPoint);
            Assert.Contains(pOpen.Report.Remediations, r => r.ActionId == "thicken_open_sheet" && r.TargetInput == 1);

            // 3. Open cutting sheet on Difference tool: default auto sheet route succeeds in both Diagnose() and Compute(),
            // emitting an advisory set_input_role_sheet remediation; stating InputRoles = { Solid, Solid } still refuses OpenInput.
            var pSheet = new SolidBooleanPipeline(closed, sheet, D);
            Assert.True(pSheet.Diagnose(), pSheet.Status + ": " + pSheet.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, pSheet.Status);
            Assert.Equal(4, pSheet.Report.InputDiagnostics[1].BoundaryEdgeCount);
            Assert.Equal(1, pSheet.Report.InputDiagnostics[1].BoundaryLoopCount);
            Assert.Contains(pSheet.Report.Remediations, r => r.ActionId == "set_input_role_sheet" && r.TargetInput == 1 && r.RequiresIntentConfirmation);
            AssertRunRemediationsValid(pSheet.Report.Remediations);

            var pSheetCompute = new SolidBooleanPipeline(closed, sheet, D);
            Assert.True(pSheetCompute.Compute(), pSheetCompute.Status + ": " + pSheetCompute.Error);
            Assert.NotNull(pSheetCompute.Result);
            Assert.True(pSheetCompute.Result.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(pSheetCompute.Result));

            var pSheetStatedSolid = new SolidBooleanPipeline(closed, sheet, D) {
                InputRoles = new List<ExactMeshBoolean.InputRole> { ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Solid }
            };
            Assert.False(pSheetStatedSolid.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, pSheetStatedSolid.Status);
            Assert.Contains(pSheetStatedSolid.Report.Remediations, r => r.ActionId == "set_input_role_sheet" && r.TargetInput == 1);

            // 4. Flipped triangles (2 of 12 flipped)
            var pFlip = new SolidBooleanPipeline(closed, flipped, U);
            Assert.False(pFlip.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InconsistentOrientation, pFlip.Status);
            SolidBooleanInputDiagnosis dFlip = pFlip.Report.InputDiagnostics[1];
            Assert.False(dFlip.Closed);
            Assert.True(dFlip.ClosedIgnoringOrientation);
            Assert.True(dFlip.HasInconsistentOrientation);
            Assert.Equal(2, dFlip.InconsistentOrientationFlipCount);
            Assert.True(dFlip.HasWitnessPoint);
            Assert.Contains(pFlip.Report.Remediations, r => r.ActionId == "orient_by_nesting" && r.TargetInput == 1);
            Assert.Contains(pFlip.Report.Remediations, r => r.ActionId == "orient_by_area_majority" && r.TargetInput == 1);
            // Non-mutation verified
            Assert.Equal(flippedVertsBefore, flipped.VertexIndices().Select(v => flipped.GetVertex(v)).ToArray());
            Assert.Equal(flippedTrisBefore, flipped.TriangleIndices().Select(t => flipped.GetTriangle(t)).ToArray());

            // 5. Inside-out closed solid
            var pInv = new SolidBooleanPipeline(closed, insideOut, U);
            Assert.False(pInv.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, pInv.Status);
            SolidBooleanInputDiagnosis dInv = pInv.Report.InputDiagnostics[1];
            Assert.True(dInv.Closed);
            Assert.True(dInv.IsInsideOut);
            Assert.True(dInv.SignedVolume < 0);
            Assert.True(dInv.HasWitnessPoint);
            Assert.Contains(pInv.Report.Remediations, r => r.ActionId == "orient_by_nesting" && r.TargetInput == 1);
            Assert.Contains(pInv.Report.Remediations, r => r.ActionId == "allow_inside_out_inputs" && r.TargetInput == 1);

            // 6. Non-finite input
            var pNan = new SolidBooleanPipeline(closed, nanMesh, U);
            Assert.False(pNan.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, pNan.Status);
            Assert.False(pNan.Report.InputDiagnostics[1].Finite);
            Assert.Equal(2, pNan.Report.InputDiagnostics[1].NonFiniteVertexId);
            Assert.Contains(pNan.Report.Remediations, r => r.ActionId == "fix_non_finite_coordinates" && r.TargetInput == 1);

            // 7. Out-of-range & subnormal -> advisory diagnostic without refusing upfront
            var pRange = new SolidBooleanPipeline(hugeMesh, subnormalMesh, U);
            Assert.True(pRange.Diagnose(), pRange.Error);
            Assert.True(pRange.Report.InputDiagnostics[0].OutsideRoundingRange);
            Assert.False(pRange.Report.InputDiagnostics[0].HasSubnormalCoordinates);
            Assert.True(pRange.Report.InputDiagnostics[1].OutsideRoundingRange);
            Assert.True(pRange.Report.InputDiagnostics[1].HasSubnormalCoordinates);
            Assert.Equal(2, pRange.Report.Remediations.Count(r => r.ActionId == "rescale_inputs_into_rounding_range"));
        }

        [Fact]
        public void Diagnose_IsInvariantAcrossSimilarityAll()
        {
            DMesh3 closed = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 open = RemOpenBoxMissingTop(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 flipped = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            flipped.ReverseTriOrientation(0);
            DMesh3 insideOut = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2), invert: true);

            // Reproducer for DropThinInsideOut invariance across Similarity.All():
            // inverted 20x20x1e-6 sliver + 0.001^3 solid box, unioned with a positive box.
            DMesh3 sliverWithSolid = RemBox(new Vector3d(0, 0, 0), new Vector3d(20.0, 20.0, 1e-6), invert: true);
            MeshEditor.Append(sliverWithSolid, RemBox(new Vector3d(5.0, 5.0, 1.0), new Vector3d(5.001, 5.001, 1.001)));
            DMesh3 companionBox = RemBox(new Vector3d(10.0, 10.0, 10.0), new Vector3d(11.0, 11.0, 11.0));

            SolidBooleanInputDiagnosis[] refDiags = {
                SolidBooleanPipeline.DiagnoseInput(closed, 0),
                SolidBooleanPipeline.DiagnoseInput(open, 1),
                SolidBooleanPipeline.DiagnoseInput(flipped, 2),
                SolidBooleanPipeline.DiagnoseInput(insideOut, 3)
            };
            DMesh3[] originals = { closed, open, flipped, insideOut };

            foreach (Similarity s in Similarity.All()) {
                double tol = Math.Max(1e-7, 1e4 * s.Resolution(4.0));
                for (int k = 0; k < originals.Length; ++k) {
                    DMesh3 tr = Invariance.Transformed(originals[k], s);
                    SolidBooleanInputDiagnosis d = SolidBooleanPipeline.DiagnoseInput(tr, k);
                    SolidBooleanInputDiagnosis r = refDiags[k];

                    Assert.Equal(r.Finite, d.Finite);
                    Assert.Equal(r.Closed, d.Closed);
                    Assert.Equal(r.ClosedIgnoringOrientation, d.ClosedIgnoringOrientation);
                    Assert.Equal(r.BoundaryEdgeCount, d.BoundaryEdgeCount);
                    Assert.Equal(r.BoundaryLoopCount, d.BoundaryLoopCount);
                    Assert.Equal(r.InconsistentOrientationFlipCount, d.InconsistentOrientationFlipCount);
                    Assert.Equal(r.HasInconsistentOrientation, d.HasInconsistentOrientation);
                    Assert.Equal(r.IsInsideOut, d.IsInsideOut);
                    Assert.Equal(r.HasWitnessPoint, d.HasWitnessPoint);

                    if (s.IsExact) {
                        Assert.Equal(r.BoundaryLengthRatio, d.BoundaryLengthRatio);
                        Assert.Equal(r.BoundaryLength * s.Scale, d.BoundaryLength);
                        Assert.Equal(r.SurfaceArea * s.Scale * s.Scale, d.SurfaceArea);
                        Assert.Equal(r.SignedVolume * s.Scale * s.Scale * s.Scale, d.SignedVolume);
                        Assert.Equal(r.EstimatedThickness * s.Scale, d.EstimatedThickness);
                        if (r.HasWitnessPoint)
                            Assert.Equal(s.Apply(r.WitnessPoint), d.WitnessPoint);
                    } else {
                        Assert.True(Math.Abs(d.BoundaryLengthRatio - r.BoundaryLengthRatio) <= tol,
                            $"{s.Name} case {k}: BoundaryLengthRatio {d.BoundaryLengthRatio} vs {r.BoundaryLengthRatio}");
                        Assert.True(Math.Abs(d.BoundaryLength / s.Scale - r.BoundaryLength) <= tol * Math.Max(1.0, r.BoundaryLength),
                            $"{s.Name} case {k}: BoundaryLength");
                        Assert.True(Math.Abs(d.SurfaceArea / (s.Scale * s.Scale) - r.SurfaceArea) <= tol * Math.Max(1.0, r.SurfaceArea),
                            $"{s.Name} case {k}: SurfaceArea");
                        Assert.True(Math.Abs(d.SignedVolume / (s.Scale * s.Scale * s.Scale) - r.SignedVolume) <= tol * Math.Max(1.0, Math.Abs(r.SignedVolume)),
                            $"{s.Name} case {k}: SignedVolume");
                        Assert.True(Math.Abs(d.EstimatedThickness / s.Scale - r.EstimatedThickness) <= tol * Math.Max(1.0, r.EstimatedThickness),
                            $"{s.Name} case {k}: EstimatedThickness");
                        if (r.HasWitnessPoint) {
                            Vector3d back = s.Inverse(d.WitnessPoint);
                            Assert.True(back.Distance(r.WitnessPoint) <= tol,
                                $"{s.Name} case {k}: witness {back} vs {r.WitnessPoint}");
                        }
                    }
                }

                // Full pipeline Diagnose() invariance on the DropThinInsideOut sliver reproducer
                var pSliver = new SolidBooleanPipeline(Invariance.Transformed(sliverWithSolid, s), Invariance.Transformed(companionBox, s), U);
                Assert.True(pSliver.Diagnose(), $"{s.Name}: sliver Diagnose failed ({pSliver.Status}: {pSliver.Error})");
                Assert.Single(pSliver.Report.DroppedInsideOutComponents);
                Assert.False(pSliver.Report.InputDiagnostics[0].IsInsideOut);
            }
        }

        [Fact]
        public void Diagnose_ScalesLinearlyWithTriangleCount()
        {
            // Fast path (clean closed welded spheres): 6*2*(n-1)^2 triangles -> 6,912 / 27,648 / 101,568 tris (~4x / ~14.7x).
            // Count elementary steps (SolidBooleanInputDiagnosis.WorkSteps) rather than wall-clock time so loaded runners never flake.
            int[] fastSizes = { 25, 49, 93 };
            var fastTris = new int[fastSizes.Length];
            var fastSteps = new long[fastSizes.Length];
            for (int k = 0; k < fastSizes.Length; ++k) {
                DMesh3 sphere = new Sphere3Generator_NormalizedCube { EdgeVertices = fastSizes[k], Radius = 2.0 }.Generate().MakeDMesh();
                var p = new SolidBooleanPipeline(new[] { sphere }, U);
                Assert.True(p.Diagnose(), p.Error);
                SolidBooleanInputDiagnosis d = p.Report.InputDiagnostics[0];
                Assert.True(d.Closed);
                Assert.Equal(sphere.TriangleCount, d.TriangleCount);
                fastTris[k] = d.TriangleCount;
                fastSteps[k] = d.WorkSteps;
                Assert.True(d.WorkSteps > 2L * d.TriangleCount, $"WorkSteps counter too low: {d.WorkSteps} for {d.TriangleCount} tris");
            }
            Assert.True(fastTris[2] >= 100000, $"Expected >= 100k triangles, got {fastTris[2]}");
            double fastPerTriSmall = (double)fastSteps[0] / fastTris[0];
            double fastPerTriLarge = (double)fastSteps[2] / fastTris[2];
            Assert.True(fastPerTriLarge <= 1.25 * fastPerTriSmall,
                $"Fast path superlinear: {fastPerTriSmall:F2} steps/tri ({fastTris[0]} tris) vs {fastPerTriLarge:F2} steps/tri ({fastTris[2]} tris)");

            // General open-addressing path (unwelded triangle soup: forces vertex & edge hash-table probing): 3,072 / 12,288 / 49,152 tris (4x / 16x).
            int[] soupSizes = { 17, 33, 65 };
            var soupTris = new int[soupSizes.Length];
            var soupSteps = new long[soupSizes.Length];
            for (int k = 0; k < soupSizes.Length; ++k) {
                DMesh3 welded = new Sphere3Generator_NormalizedCube { EdgeVertices = soupSizes[k], Radius = 2.0 }.Generate().MakeDMesh();
                var soup = new DMesh3();
                foreach (int tid in welded.TriangleIndices()) {
                    Index3i tv = welded.GetTriangle(tid);
                    int a = soup.AppendVertex(welded.GetVertex(tv.a));
                    int b = soup.AppendVertex(welded.GetVertex(tv.b));
                    int c = soup.AppendVertex(welded.GetVertex(tv.c));
                    soup.AppendTriangle(a, b, c);
                }
                var p = new SolidBooleanPipeline(new[] { soup }, U);
                Assert.True(p.Diagnose(), p.Error);
                SolidBooleanInputDiagnosis d = p.Report.InputDiagnostics[0];
                Assert.True(d.Closed);
                Assert.Equal(soup.TriangleCount, d.TriangleCount);
                soupTris[k] = d.TriangleCount;
                soupSteps[k] = d.WorkSteps;
                Assert.True(d.WorkSteps > 4L * d.TriangleCount, $"Soup WorkSteps counter too low: {d.WorkSteps} for {d.TriangleCount} tris");
            }
            double soupPerTriSmall = (double)soupSteps[0] / soupTris[0];
            double soupPerTriLarge = (double)soupSteps[2] / soupTris[2];
            Assert.True(soupPerTriLarge <= 1.5 * soupPerTriSmall,
                $"General soup path superlinear: {soupPerTriSmall:F2} steps/tri ({soupTris[0]} tris) vs {soupPerTriLarge:F2} steps/tri ({soupTris[2]} tris)");
        }

        [Fact]
        public void Remediations_CoverAllStatusesWarningsAndPassReflectionParity()
        {
            var allRemediations = new List<SolidBooleanRemediation>();
            DMesh3 boxA = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 boxB = RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2));

            // ---- A. InvalidInput variants ----
            var invMulti = new SolidBooleanPipeline(boxA, boxB, U) { TargetTriangleCount = 10, TargetFraction = 0.5 };
            Assert.False(invMulti.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, invMulti.Status);
            Assert.Contains(invMulti.Report.Remediations, r => r.ActionId == "use_single_reduction_criterion");
            allRemediations.AddRange(invMulti.Report.Remediations);

            var invPair = new SolidBooleanPipeline(boxA, boxB, U) { PairContacts = true, MaxDeviation = 0.1, MaxDeviationTwoSided = true };
            Assert.False(invPair.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, invPair.Status);
            Assert.Contains(invPair.Report.Remediations, r => r.ActionId == "disable_two_sided_deviation_for_pair_contacts");
            Assert.Contains(invPair.Report.Remediations, r => r.ActionId == "disable_pair_contacts");
            allRemediations.AddRange(invPair.Report.Remediations);

            var invNull = new SolidBooleanPipeline(new DMesh3[] { boxA, null }, U);
            Assert.False(invNull.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, invNull.Status);
            Assert.Contains(invNull.Report.Remediations, r => r.ActionId == "provide_valid_inputs" && r.TargetInput == 1);
            allRemediations.AddRange(invNull.Report.Remediations);

            var invParam = new SolidBooleanPipeline(boxA, boxB, U) { InputGrid = 0.3 };
            Assert.False(invParam.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, invParam.Status);
            Assert.Contains(invParam.Report.Remediations, r => r.ActionId == "fix_invalid_parameter");
            allRemediations.AddRange(invParam.Report.Remediations);

            // ---- B. OpenInput (Refuse + failing AutoRepair on flat sheet) ----
            var openRefuse = new SolidBooleanPipeline(boxA, RemOpenBoxMissingTop(Vector3d.Zero, new Vector3d(2, 2, 2)), U);
            Assert.False(openRefuse.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, openRefuse.Status);
            Assert.NotEmpty(openRefuse.Report.InputDiagnostics);
            Assert.Contains(openRefuse.Report.Remediations, r => r.ActionId == "set_input_repair_auto" && r.TargetInput == 1);
            Assert.Contains(openRefuse.Report.Remediations, r => r.ActionId == "set_input_repair_robust" && r.TargetInput == 1);
            Assert.Contains(openRefuse.Report.Remediations, r => r.ActionId == "thicken_open_sheet" && r.TargetInput == 1);
            allRemediations.AddRange(openRefuse.Report.Remediations);

            var openAutoFail = new SolidBooleanPipeline(boxA, RemFlatSheet(1.0, -1.0, 3.0), U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepair
            };
            Assert.False(openAutoFail.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, openAutoFail.Status);
            Assert.Contains(openAutoFail.Report.Remediations, r => r.ActionId == "inspect_open_boundary" && r.TargetInput == 1);
            allRemediations.AddRange(openAutoFail.Report.Remediations);

            // ---- C. InconsistentOrientation ----
            DMesh3 flipped = RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2));
            flipped.ReverseTriOrientation(0);
            var incOrient = new SolidBooleanPipeline(boxA, flipped, U);
            Assert.False(incOrient.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InconsistentOrientation, incOrient.Status);
            Assert.Contains(incOrient.Report.Remediations, r => r.ActionId == "orient_by_nesting" && r.TargetInput == 1);
            Assert.Contains(incOrient.Report.Remediations, r => r.ActionId == "orient_by_area_majority" && r.TargetInput == 1);
            allRemediations.AddRange(incOrient.Report.Remediations);

            // ---- D. InsideOutInput ----
            var insideOut = new SolidBooleanPipeline(boxA, RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2), invert: true), U);
            Assert.False(insideOut.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, insideOut.Status);
            Assert.Contains(insideOut.Report.Remediations, r => r.ActionId == "orient_by_nesting" && r.TargetInput == 1);
            Assert.Contains(insideOut.Report.Remediations, r => r.ActionId == "allow_inside_out_inputs" && r.TargetInput == 1);
            allRemediations.AddRange(insideOut.Report.Remediations);

            // ---- E. ThinInput ----
            DMesh3 thinPlate = RemBox(Vector3d.Zero, new Vector3d(2, 2, 0.01));
            var thinRefuse = new SolidBooleanPipeline(boxA, thinPlate, U) {
                MinThickness = 0.1,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.Refuse
            };
            Assert.False(thinRefuse.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.ThinInput, thinRefuse.Status);
            Assert.Contains(thinRefuse.Report.Remediations, r => r.ActionId == "treat_thin_inputs_as_empty" && r.TargetInput == 1);
            Assert.Contains(thinRefuse.Report.Remediations, r => r.ActionId == "keep_thin_inputs" && r.TargetInput == 1);
            Assert.Contains(thinRefuse.Report.Remediations, r => r.ActionId == "disable_min_thickness" && r.TargetInput == 1);
            allRemediations.AddRange(thinRefuse.Report.Remediations);

            // ---- F. BooleanFailed: BudgetExceeded, SheetRefused (RimInsideWorkpiece & UncutComponents), RoundingNotClean ----
            var budget = new SolidBooleanPipeline(boxA, boxB, U) {
                ConfigureBoolean = op => op.MaxPieces = 1
            };
            Assert.False(budget.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, budget.Status);
            Assert.Equal(ExactMeshBoolean.BooleanStatus.BudgetExceeded, budget.BooleanStatus);
            Assert.Contains(budget.Report.Remediations, r => r.ActionId == "increase_max_pieces");
            allRemediations.AddRange(budget.Report.Remediations);

            var shortSheet = new SolidBooleanPipeline(boxA, RemFlatSheet(1.0, 0.2, 1.8), D) {
                InputRoles = new List<ExactMeshBoolean.InputRole> { ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Sheet },
                AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.None
            };
            Assert.False(shortSheet.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, shortSheet.Status);
            Assert.Equal(ExactMeshBoolean.SheetRefusal.RimInsideWorkpiece, shortSheet.SheetReason);
            Assert.Contains(shortSheet.Report.Remediations, r => r.ActionId == "enable_sheet_extension" && r.TargetInput == 1);
            Assert.Contains(shortSheet.Report.Remediations, r => r.ActionId == "enable_automatic_grid" && r.TargetInput == 1);
            Assert.Contains(shortSheet.Report.Remediations, r => r.ActionId == "inspect_sheet_rim" && r.TargetInput == 1);
            allRemediations.AddRange(shortSheet.Report.Remediations);

            // Two disjoint boxes minus a sheet cutting only the first -> UncutComponents
            DMesh3 twoBoxes = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            MeshEditor.Append(twoBoxes, RemBox(new Vector3d(5, 0, 0), new Vector3d(7, 2, 2)));
            var uncutSheet = new SolidBooleanPipeline(twoBoxes, RemFlatSheet(1.0, -1.0, 3.0), D) {
                InputRoles = new List<ExactMeshBoolean.InputRole> { ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Sheet }
            };
            Assert.False(uncutSheet.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, uncutSheet.Status);
            Assert.Equal(ExactMeshBoolean.SheetRefusal.UncutComponents, uncutSheet.SheetReason);
            Assert.Contains(uncutSheet.Report.Remediations, r => r.ActionId == "set_uncut_side_outside");
            Assert.Contains(uncutSheet.Report.Remediations, r => r.ActionId == "set_uncut_side_inside");
            allRemediations.AddRange(uncutSheet.Report.Remediations);

            // ---- G. VerificationFailed (InputIntentGuard & NoInventedSurface) ----
            DMesh3 outwardCavity = RemOutwardCavityBox();
            var verifyIntent = new SolidBooleanPipeline(outwardCavity, RemBox(new Vector3d(3, 0, 0), new Vector3d(5, 4, 4)), U) {
                Verification = SolidBooleanPipeline.VerificationModes.InputIntentGuard
            };
            Assert.False(verifyIntent.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.VerificationFailed, verifyIntent.Status);
            Assert.Contains(verifyIntent.Report.Remediations, r => r.ActionId == "orient_by_nesting" && r.TargetInput == 0);
            allRemediations.AddRange(verifyIntent.Report.Remediations);

            var verifyInvented = new SolidBooleanPipeline(boxA, RemOpenBoxMissingTop(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2)), U) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepair,
                Verification = SolidBooleanPipeline.VerificationModes.NoInventedSurface,
                MaxInventedSurfaceShare = 0
            };
            Assert.False(verifyInvented.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.VerificationFailed, verifyInvented.Status);
            Assert.Contains(verifyInvented.Report.Remediations, r => r.ActionId == "inspect_invented_surface");
            allRemediations.AddRange(verifyInvented.Report.Remediations);

            // ---- H. Cancelled ----
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = new SolidBooleanPipeline(boxA, boxB, U) { Cancellation = cts.Token };
            Assert.False(cancelled.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Cancelled, cancelled.Status);
            Assert.Contains(cancelled.Report.Remediations, r => r.ActionId == "retry_without_cancellation");
            allRemediations.AddRange(cancelled.Report.Remediations);

            // ---- I. Actionable Warnings on PipelineStatus.Success ----
            // 1. InputsWithWindingOutsideZeroOne
            var warnWinding = new SolidBooleanPipeline(outwardCavity, RemBox(new Vector3d(3, 0, 0), new Vector3d(5, 4, 4)), U);
            Assert.True(warnWinding.Compute(), warnWinding.Error);
            Assert.Contains(0, warnWinding.Report.InputsWithWindingOutsideZeroOne);
            Assert.Contains(warnWinding.Report.Remediations, r => r.ActionId == "orient_by_nesting" && r.TargetInput == 0);
            allRemediations.AddRange(warnWinding.Report.Remediations);

            // 2. EmptyAfterRounding (MinThickness removes thin intersection slab)
            DMesh3 slabA = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 slabB = RemBox(new Vector3d(1.99, 0, 0), new Vector3d(4, 2, 2));
            var warnEmpty = new SolidBooleanPipeline(slabA, slabB, I) { MinThickness = 0.05 };
            Assert.True(warnEmpty.Compute(), warnEmpty.Error);
            Assert.Equal(SolidBooleanResultKind.EmptyAfterRounding, warnEmpty.Report.ResultKind);
            Assert.Contains(warnEmpty.Report.Remediations, r => r.ActionId == "inspect_empty_after_rounding");
            allRemediations.AddRange(warnEmpty.Report.Remediations);

            // 3. SolidWithContacts (edge-touching boxes in Union)
            DMesh3 touchA = RemBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            DMesh3 touchB = RemBox(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1));
            var warnContacts = new SolidBooleanPipeline(touchA, touchB, U);
            Assert.True(warnContacts.Compute(), warnContacts.Error);
            Assert.Equal(SolidBooleanResultKind.SolidWithContacts, warnContacts.Report.ResultKind);
            Assert.Contains(warnContacts.Report.Remediations, r => r.ActionId == "separate_self_contacts");
            allRemediations.AddRange(warnContacts.Report.Remediations);

            // 4. Reduction StopReason != TargetReached (DeviationBound on sphere with tiny MaxDeviation)
            DMesh3 sphereA = Sphere(Vector3d.Zero, 1.0, 8);
            DMesh3 sphereB = Sphere(new Vector3d(1.0, 0, 0), 1.0, 8);
            var warnStop = new SolidBooleanPipeline(sphereA, sphereB, U) {
                TargetTriangleCount = 12,
                MaxDeviation = 1e-9
            };
            Assert.True(warnStop.Compute(), warnStop.Error);
            Assert.NotEqual(SolidBooleanStopReason.TargetReached, warnStop.Report.StopReason);
            Assert.Contains(warnStop.Report.Remediations, r => r.ActionId == "relax_max_deviation" || r.ActionId == "inspect_reduction_stop");
            allRemediations.AddRange(warnStop.Report.Remediations);

            // 5. ThinComponentsKept > 0 (thin CAD layers thinner than strict rounding bound -> kept by ScaleDisparity)
            var warnThinKept = new SolidBooleanPipeline(SolidBooleanPipelineThinSolidTests.Layers(), U);
            Assert.True(warnThinKept.Compute(), warnThinKept.Error);
            Assert.True(warnThinKept.Report.ThinComponentsKept > 0, "Expected ThinComponentsKept > 0 on thin layers union");
            Assert.Contains(warnThinKept.Report.Remediations, r => r.ActionId == "filter_thin_solids");
            allRemediations.AddRange(warnThinKept.Report.Remediations);

            // ---- J. Enforce reflection schema parity across every single emitted remediation ----
            Assert.NotEmpty(allRemediations);
            AssertRemediationSchemaParity(allRemediations);
            AssertRunRemediationsValid(invMulti.Report.Remediations);
            AssertRunRemediationsValid(invPair.Report.Remediations);
            AssertRunRemediationsValid(openRefuse.Report.Remediations);
            AssertRunRemediationsValid(incOrient.Report.Remediations);
            AssertRunRemediationsValid(insideOut.Report.Remediations);
            AssertRunRemediationsValid(thinRefuse.Report.Remediations);
            AssertRunRemediationsValid(shortSheet.Report.Remediations);
            AssertRunRemediationsValid(warnContacts.Report.Remediations);
            AssertRunRemediationsValid(warnStop.Report.Remediations);
            AssertRunRemediationsValid(warnThinKept.Report.Remediations);
        }

        [Fact]
        public void RemediationAndDiagnose_ReuseClearsStaleState_AndIsDeterministic()
        {
            DMesh3 a = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 b = RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2));
            DMesh3 open = RemOpenBoxMissingTop(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2));
            DMesh3 inv = RemBox(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2), invert: true);

            // Reuse single instance across Diagnose (fail) -> Compute (fail) -> Compute (clean) -> Diagnose (clean)
            var p = new SolidBooleanPipeline(a, open, U);
            Assert.False(p.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, p.Status);
            Assert.Equal(2, p.Report.InputDiagnostics.Count);
            Assert.NotEmpty(p.Report.Remediations);
            AssertRunRemediationsValid(p.Report.Remediations);

            p.Inputs = new List<DMesh3> { a, inv };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, p.Status);
            Assert.Contains(p.Report.Remediations, r => r.ActionId == "orient_by_nesting");
            Assert.DoesNotContain(p.Report.Remediations, r => r.ActionId == "set_input_repair_auto");
            AssertRunRemediationsValid(p.Report.Remediations);

            p.Inputs = new List<DMesh3> { a, b };
            Assert.True(p.Compute(), p.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, p.Status);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(p.Result));
            Assert.Empty(p.Report.InputDiagnostics);
            Assert.Empty(p.Report.Remediations);

            // Compare reused clean Compute() bit-for-bit against a fresh instance
            var fresh = new SolidBooleanPipeline(a, b, U);
            Assert.True(fresh.Compute(), fresh.Error);
            Assert.Equal(fresh.Result.VertexCount, p.Result.VertexCount);
            Assert.Equal(fresh.Result.TriangleCount, p.Result.TriangleCount);
            foreach (int vid in fresh.Result.VertexIndices())
                Assert.Equal(fresh.Result.GetVertex(vid), p.Result.GetVertex(vid));

            // Determinism of Diagnose() and Remediations on repeated runs (Union OpenInput refusal + Difference auto-sheet advisory)
            var d1 = new SolidBooleanPipeline(a, open, U);
            var d2 = new SolidBooleanPipeline(a, open, U);
            Assert.False(d1.Diagnose());
            Assert.False(d2.Diagnose());
            Assert.Equal(d1.Report.InputDiagnostics.Count, d2.Report.InputDiagnostics.Count);
            Assert.Equal(d1.Report.InputDiagnostics[1].WitnessPoint, d2.Report.InputDiagnostics[1].WitnessPoint);
            Assert.Equal(d1.Report.InputDiagnostics[1].BoundaryLength, d2.Report.InputDiagnostics[1].BoundaryLength);
            Assert.Equal(d1.Report.Remediations.Select(r => r.ActionId).ToArray(),
                         d2.Report.Remediations.Select(r => r.ActionId).ToArray());

            var ds1 = new SolidBooleanPipeline(a, open, D);
            var ds2 = new SolidBooleanPipeline(a, open, D);
            Assert.True(ds1.Diagnose(), ds1.Error);
            Assert.True(ds2.Diagnose(), ds2.Error);
            Assert.Equal(ds1.Report.Remediations.Select(r => r.ActionId).ToArray(),
                         ds2.Report.Remediations.Select(r => r.ActionId).ToArray());
        }

        static DMesh3 RemKleinBottle(int m = 8, int n = 8, double r = 2.0)
        {
            // Figure-8 Klein bottle immersion: every undirected edge has degree 2, globally non-orientable
            var mesh = new DMesh3();
            var vid = new int[m, n];
            for (int i = 0; i < m; ++i) {
                double u = 2.0 * Math.PI * i / m;
                double cu = Math.Cos(u), su = Math.Sin(u);
                double cu2 = Math.Cos(0.5 * u), su2 = Math.Sin(0.5 * u);
                for (int j = 0; j < n; ++j) {
                    double v = 2.0 * Math.PI * j / n;
                    double sv = Math.Sin(v), s2v = Math.Sin(2.0 * v);
                    double rad = r + cu2 * sv - su2 * s2v;
                    vid[i, j] = mesh.AppendVertex(new Vector3d(rad * cu, rad * su, su2 * sv + cu2 * s2v));
                }
            }
            for (int i = 0; i < m; ++i) {
                for (int j = 0; j < n; ++j) {
                    int j1 = (j + 1) % n;
                    int a = vid[i, j];
                    int d = vid[i, j1];
                    int b, c;
                    if (i < m - 1) {
                        b = vid[i + 1, j];
                        c = vid[i + 1, j1];
                    } else {
                        b = vid[0, (n - j) % n];
                        c = vid[0, (n - j1) % n];
                    }
                    mesh.AppendTriangle(a, b, c);
                    mesh.AppendTriangle(a, c, d);
                }
            }
            return mesh;
        }

        [Fact]
        public void Diagnose_DisjointTriangleSoup_StaysLinearAndAccurate()
        {
            // 21,845 disjoint triangles yield 65,535 unique edges, one short of the old table capacity.
            const int triangleCount = 21845;
            DMesh3 small = DisjointSoup(triangleCount);
            DMesh3 large = DisjointSoup(8 * triangleCount);

            SolidBooleanPipeline.DiagnoseInput(RemFlatSheet(0, 0, 1), 0);

            long smallTicks = BestDiagnosisTicks(small);
            long largeTicks = BestDiagnosisTicks(large);
            Assert.True(largeTicks < 40 * smallTicks,
                $"DiagnoseInput took {smallTicks} ticks for {triangleCount} triangles and {largeTicks} ticks for {8 * triangleCount} (expected growth below 40x).");

            static DMesh3 DisjointSoup(int count)
            {
                var soup = new DMesh3();
                for (int i = 0; i < count; ++i) {
                    double x = i * 2.0;
                    int v0 = soup.AppendVertex(new Vector3d(x, 0, 0));
                    int v1 = soup.AppendVertex(new Vector3d(x + 1.0, 0, 0));
                    int v2 = soup.AppendVertex(new Vector3d(x, 1.0, 0));
                    soup.AppendTriangle(v0, v1, v2);
                }
                return soup;
            }

            static long BestDiagnosisTicks(DMesh3 soup)
            {
                long best = long.MaxValue;
                for (int i = 0; i < 3; ++i) {
                    long start = Stopwatch.GetTimestamp();
                    SolidBooleanInputDiagnosis d = SolidBooleanPipeline.DiagnoseInput(soup, 0);
                    best = Math.Min(best, Stopwatch.GetTimestamp() - start);

                    Assert.True(d.Finite);
                    Assert.False(d.Closed);
                    Assert.False(d.ClosedIgnoringOrientation);
                    Assert.Equal(3 * soup.TriangleCount, d.BoundaryEdgeCount);
                    Assert.Equal(soup.TriangleCount, d.BoundaryLoopCount);
                    Assert.True(d.HasWitnessPoint);

                    // Both sizes are near a power-of-two edge count. A near-full table can
                    // slow down both runs, so also bound the counted work per triangle.
                    Assert.True(d.WorkSteps < 64L * soup.TriangleCount,
                        $"DiagnoseInput counted {d.WorkSteps} steps for {soup.TriangleCount} triangles (expected fewer than 64 per triangle).");
                }
                return best;
            }
        }

        [Fact]
        public void Diagnose_KleinBottle_ReportsNonOrientableAsOpenInput()
        {
            DMesh3 box = RemBox(new Vector3d(10, 0, 0), new Vector3d(12, 2, 2));
            DMesh3 klein = RemKleinBottle();

            SolidBooleanInputDiagnosis d = SolidBooleanPipeline.DiagnoseInput(klein, 1);
            Assert.True(d.Finite);
            Assert.False(d.Closed);
            Assert.False(d.ClosedIgnoringOrientation);
            Assert.False(d.HasInconsistentOrientation);
            Assert.Equal(0, d.BoundaryEdgeCount);
            Assert.Equal(0, d.InconsistentOrientationFlipCount);
            Assert.True(d.HasWitnessPoint);

            foreach (ExactMeshBoolean.OrientationModes mode in new[] { ExactMeshBoolean.OrientationModes.Refuse, ExactMeshBoolean.OrientationModes.AreaMajority }) {
                var diagPipe = new SolidBooleanPipeline(box, klein, U) { Orientation = mode };
                Assert.False(diagPipe.Diagnose());
                Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, diagPipe.Status);
                AssertRunRemediationsValid(diagPipe.Report.Remediations);

                var compPipe = new SolidBooleanPipeline(box, klein, U) { Orientation = mode };
                Assert.False(compPipe.Compute());
                Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, compPipe.Status);
            }
        }

        [Fact]
        public void Diagnose_ExtremeScales_OverflowAndUnderflowSafe_AndThinInputsParity()
        {
            // 1. Extreme-scale inside-out box [-0.8e308, 0.8e308]^3 -> finite witness point
            double big = 0.8e308;
            DMesh3 bigInv = RemBox(new Vector3d(-big, -big, -big), new Vector3d(big, big, big), invert: true);
            SolidBooleanInputDiagnosis dBigInv = SolidBooleanPipeline.DiagnoseInput(bigInv, 0);
            Assert.True(dBigInv.Finite);
            Assert.True(dBigInv.Closed);
            Assert.True(dBigInv.IsInsideOut);
            Assert.True(dBigInv.HasWitnessPoint);
            Assert.True(MathUtil.IsFinite(dBigInv.WitnessPoint.x) && MathUtil.IsFinite(dBigInv.WitnessPoint.y) && MathUtil.IsFinite(dBigInv.WitnessPoint.z));

            // 2. Wide thin slab [0, 1e200]^2 x [0, 0.01] (SurfaceArea & SignedVolume overflow double, VolumeThickness stays 0.01)
            DMesh3 wideThin = RemBox(Vector3d.Zero, new Vector3d(1e200, 1e200, 0.01));
            var pWideThin = new SolidBooleanPipeline(new[] { wideThin }, U) {
                MinThickness = 1.0,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.Refuse
            };
            Assert.False(pWideThin.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.ThinInput, pWideThin.Status);
            Assert.Single(pWideThin.Report.ThinInputs);
            Assert.InRange(pWideThin.Report.ThinInputs[0].Thickness, 0.0099, 0.0101);
            AssertRunRemediationsValid(pWideThin.Report.Remediations);

            // 3. Tiny cube [0, 2^-500]^3 (SignedVolume underflows double, VolumeThickness stays 2^-500 / 3 > 2^-600)
            double tiny = ExactPoint3.ScaleB(1.0, -500);
            DMesh3 tinyCube = RemBox(Vector3d.Zero, new Vector3d(tiny, tiny, tiny));
            var pTiny = new SolidBooleanPipeline(new[] { tinyCube }, U) {
                MinThickness = ExactPoint3.ScaleB(1.0, -600),
                ThinInputs = SolidBooleanPipeline.ThinInputModes.Refuse
            };
            Assert.True(pTiny.Diagnose(), pTiny.Error);
            Assert.Empty(pTiny.Report.ThinInputs);

            // 4. Thin open sheet priority & TreatAsEmpty parity with Compute()
            DMesh3 normalBox = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 openSheet = RemFlatSheet(1.0, -1.0, 3.0);

            var pThinOpenRefuse = new SolidBooleanPipeline(normalBox, openSheet, U) {
                MinThickness = 0.5,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.Refuse
            };
            Assert.False(pThinOpenRefuse.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.ThinInput, pThinOpenRefuse.Status);

            var pThinOpenEmptyDiag = new SolidBooleanPipeline(normalBox, openSheet, U) {
                MinThickness = 0.5,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty
            };
            Assert.True(pThinOpenEmptyDiag.Diagnose(), pThinOpenEmptyDiag.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, pThinOpenEmptyDiag.Status);

            var pThinOpenEmptyComp = new SolidBooleanPipeline(normalBox, openSheet, U) {
                MinThickness = 0.5,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty
            };
            Assert.True(pThinOpenEmptyComp.Compute(), pThinOpenEmptyComp.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, pThinOpenEmptyComp.Status);
        }

        [Fact]
        public void Diagnose_DegenerateAndSparseInputs_AreHandledCleanly()
        {
            // 1. Empty mesh
            var empty = new DMesh3();
            SolidBooleanInputDiagnosis dEmpty = SolidBooleanPipeline.DiagnoseInput(empty, 0);
            Assert.True(dEmpty.Finite);
            Assert.True(dEmpty.Closed);
            Assert.Equal(0, dEmpty.TriangleCount);
            Assert.Equal(0, dEmpty.VertexCount);
            Assert.False(dEmpty.HasWitnessPoint);

            // 2. Vertices-only mesh with NaN
            var nanVertsOnly = new DMesh3();
            nanVertsOnly.AppendVertex(new Vector3d(double.NaN, 0, 0));
            var pNanVerts = new SolidBooleanPipeline(new[] { nanVertsOnly }, U);
            Assert.False(pNanVerts.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, pNanVerts.Status);
            Assert.False(pNanVerts.Report.InputDiagnostics[0].Finite);
            Assert.Equal(0, pNanVerts.Report.InputDiagnostics[0].NonFiniteVertexId);

            // 3. Unused far vertex does not pollute OutsideRoundingRange or BoundingExtent
            DMesh3 withUnused = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            withUnused.AppendVertex(new Vector3d(1e300, 0, 0));
            SolidBooleanInputDiagnosis dUnused = SolidBooleanPipeline.DiagnoseInput(withUnused, 0);
            Assert.True(dUnused.Finite);
            Assert.False(dUnused.OutsideRoundingRange);
            Assert.InRange(dUnused.BoundingExtent, 2.0 * Math.Sqrt(3.0) - 1e-9, 2.0 * Math.Sqrt(3.0) + 1e-9);

            // 4. Degenerate (collinear) triangle
            var degen = new DMesh3();
            int a = degen.AppendVertex(new Vector3d(0, 0, 0));
            int b = degen.AppendVertex(new Vector3d(1, 0, 0));
            int c = degen.AppendVertex(new Vector3d(2, 0, 0));
            degen.AppendTriangle(a, b, c);
            SolidBooleanInputDiagnosis dDegen = SolidBooleanPipeline.DiagnoseInput(degen, 0);
            Assert.True(dDegen.Finite);
            Assert.False(dDegen.Closed);
            Assert.Equal(0.0, dDegen.SurfaceArea);
            Assert.Equal(0.0, dDegen.BoundaryLengthRatio);
            Assert.True(MathUtil.IsFinite(dDegen.EstimatedThickness));
        }

        [Fact]
        public void Remediations_NoDuplicatePairContacts_AndSkipsAlreadyActiveOptions()
        {
            // 1. Edge-touching boxes with reduction -> SolidWithContacts + StopReason.Contacts must emit enable_pair_contacts_auto at most ONCE
            DMesh3 touchA = RemBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            DMesh3 touchB = RemBox(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1));
            var contactReduce = new SolidBooleanPipeline(touchA, touchB, U) {
                TargetTriangleCount = 4
            };
            Assert.True(contactReduce.Compute(), contactReduce.Error);
            Assert.Equal(SolidBooleanResultKind.SolidWithContacts, contactReduce.Report.ResultKind);
            Assert.True(contactReduce.Report.Remediations.Count(r => r.ActionId == "enable_pair_contacts_auto") <= 1,
                "enable_pair_contacts_auto must not be emitted twice when SolidWithContacts coincides with StopReason.Contacts");
            AssertRunRemediationsValid(contactReduce.Report.Remediations);

            // 2. When SeparateSelfContacts is already > 0 and contacts remain (huge SeparateSelfContacts rejected or tiny), do not emit redundant separate_self_contacts
            var contactWithSep = new SolidBooleanPipeline(touchA, touchB, U) {
                SeparateSelfContacts = 1e-30
            };
            Assert.True(contactWithSep.Compute(), contactWithSep.Error);
            if (contactWithSep.Report.ResultKind == SolidBooleanResultKind.SolidWithContacts) {
                Assert.DoesNotContain(contactWithSep.Report.Remediations, r => r.ActionId == "separate_self_contacts");
                Assert.Contains(contactWithSep.Report.Remediations, r => r.ActionId == "inspect_self_contacts");
                AssertRunRemediationsValid(contactWithSep.Report.Remediations);
            }

            // 3. MaxDeviation near double.MaxValue: even if DeviationBound triggers, never emit "Infinity" in ParameterDelta
            DMesh3 sphereA = Sphere(Vector3d.Zero, 1.0, 6);
            DMesh3 sphereB = Sphere(new Vector3d(1.0, 0, 0), 1.0, 6);
            var hugeDev = new SolidBooleanPipeline(sphereA, sphereB, U) {
                TargetTriangleCount = 12,
                MaxDeviation = 1e308
            };
            Assert.True(hugeDev.Compute(), hugeDev.Error);
            AssertRunRemediationsValid(hugeDev.Report.Remediations);
            Assert.DoesNotContain(hugeDev.Report.Remediations, r => r.ParameterDelta.Values.Any(v => v.Contains("Infinity")));
        }

        [Fact]
        public void NonFinite_ThinDifferenceWithIsolatedNaNVertex_RefusesInvalidInput()
        {
            // Pins the deliberate owner-rule behavior change from pre-5A master:
            // Difference(1x1x1e-4 thin box, box with one isolated NaN vertex), MinThickness = 1e-2, TreatAsEmpty
            // previously exited early via TreatAsEmpty with Success; upfront non-finite validation now refuses it as InvalidInput.
            DMesh3 thinBox = RemBox(Vector3d.Zero, new Vector3d(1.0, 1.0, 1e-4));
            DMesh3 nanBox = RemBox(new Vector3d(0.2, 0.2, -1.0), new Vector3d(0.8, 0.8, 1.0));
            int nanVid = nanBox.AppendVertex(new Vector3d(double.NaN, 0.0, 0.0));

            var diag = new SolidBooleanPipeline(thinBox, nanBox, D) {
                MinThickness = 1e-2,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty
            };
            Assert.False(diag.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, diag.Status);
            Assert.Contains("input 1", diag.Error);
            Assert.Contains("vertex " + nanVid, diag.Error);
            Assert.Contains(diag.Report.Remediations, r => r.ActionId == "fix_non_finite_coordinates" && r.TargetInput == 1);
            AssertRunRemediationsValid(diag.Report.Remediations);

            var comp = new SolidBooleanPipeline(thinBox, nanBox, D) {
                MinThickness = 1e-2,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty
            };
            Assert.False(comp.Compute());
            Assert.Null(comp.Result);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, comp.Status);
            Assert.Contains("input 1", comp.Error);
            Assert.Contains("vertex " + nanVid, comp.Error);
            Assert.Contains(comp.Report.Remediations, r => r.ActionId == "fix_non_finite_coordinates" && r.TargetInput == 1);
            AssertRunRemediationsValid(comp.Report.Remediations);
        }

        [Fact]
        public void Diagnose_ThinInsideOutSliverPlusSolidBox_MatchesComputeSuccess()
        {
            // Review item #3 reproducer: input 0 = inverted 20x20x1e-6 sliver + 0.001^3 positive box, unioned with a positive box.
            // Net signed volume of input 0 is negative, yet Compute() drops the thin inside-out sliver via DropThinInsideOut and succeeds.
            // Diagnose() must also run DropThinInsideOut so it does not refuse what Compute() accepts, without mutating inputs.
            DMesh3 input0 = RemBox(new Vector3d(0, 0, 0), new Vector3d(20.0, 20.0, 1e-6), invert: true);
            DMesh3 tinySolid = RemBox(new Vector3d(5.0, 5.0, 1.0), new Vector3d(5.001, 5.001, 1.001));
            MeshEditor.Append(input0, tinySolid);
            DMesh3 input1 = RemBox(new Vector3d(10.0, 10.0, 10.0), new Vector3d(11.0, 11.0, 11.0));

            int vBefore = input0.VertexCount;
            int tBefore = input0.TriangleCount;

            var pDiag = new SolidBooleanPipeline(input0, input1, U);
            Assert.True(pDiag.Diagnose(), pDiag.Status + ": " + pDiag.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, pDiag.Status);
            Assert.Single(pDiag.Report.DroppedInsideOutComponents);
            Assert.Equal(0, pDiag.Report.DroppedInsideOutComponents[0].Input);
            Assert.False(pDiag.Report.InputDiagnostics[0].IsInsideOut);
            Assert.True(pDiag.Report.InputDiagnostics[0].SignedVolume > 0);
            Assert.Equal(vBefore, input0.VertexCount);
            Assert.Equal(tBefore, input0.TriangleCount);

            var pComp = new SolidBooleanPipeline(input0, input1, U);
            Assert.True(pComp.Compute(), pComp.Status + ": " + pComp.Error);
            // Report.InputClosed after a drop: Diagnose() reports what Compute() reports (the value before the drop; the drop removes whole closed components)
            Assert.Equal(pComp.Report.InputClosed, pDiag.Report.InputClosed);
            Assert.True(pDiag.Report.InputClosed[0]);
            Assert.NotNull(pComp.Result);
            Assert.True(pComp.Result.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(pComp.Result));
            Assert.Single(pComp.Report.DroppedInsideOutComponents);

            // Should-fix B: positive net volume (9^3 box) + thin inverted sliver outside it ->
            // both Diagnose() and Compute() must report 1 dropped component identically.
            DMesh3 posWithSliver = RemBox(Vector3d.Zero, new Vector3d(9, 9, 9));
            MeshEditor.Append(posWithSliver, RemBox(new Vector3d(20, 0, 0), new Vector3d(40, 20, 1e-6), invert: true));
            Assert.False(SolidBooleanPipeline.DiagnoseInput(posWithSliver, 0).IsInsideOut);

            var pPosDiag = new SolidBooleanPipeline(posWithSliver, input1, U);
            Assert.True(pPosDiag.Diagnose(), pPosDiag.Status + ": " + pPosDiag.Error);
            Assert.Single(pPosDiag.Report.DroppedInsideOutComponents);
            Assert.Equal(0, pPosDiag.Report.DroppedInsideOutComponents[0].Input);
            Assert.False(pPosDiag.Report.InputDiagnostics[0].IsInsideOut);

            var pPosComp = new SolidBooleanPipeline(posWithSliver, input1, U);
            Assert.True(pPosComp.Compute(), pPosComp.Status + ": " + pPosComp.Error);
            Assert.NotNull(pPosComp.Result);
            Assert.True(pPosComp.Result.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(pPosComp.Result));
            Assert.Single(pPosComp.Report.DroppedInsideOutComponents);

            // Control: when the inverted sliver is the ONLY component of input 0, DropThinInsideOut keeps it,
            // so both Diagnose() and Compute() still refuse with InsideOutInput.
            DMesh3 onlySliver = RemBox(new Vector3d(0, 0, 0), new Vector3d(20.0, 20.0, 1e-6), invert: true);
            var pOnlyDiag = new SolidBooleanPipeline(onlySliver, input1, U);
            Assert.False(pOnlyDiag.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, pOnlyDiag.Status);
            var pOnlyComp = new SolidBooleanPipeline(onlySliver, input1, U);
            Assert.False(pOnlyComp.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, pOnlyComp.Status);
        }

        [Fact]
        public void Diagnose_AppliesInputGridSnap_MatchesComputeWithoutMutatingInputs()
        {
            double grid = ExactPoint3.ScaleB(1.0, -7); // 1/128 = 0.0078125 (power of two)

            // Case A: a thin box (thickness 1e-4) that snaps flat (thickness 0 < MinThickness) on InputGrid = 2^-7.
            DMesh3 box = RemBox(new Vector3d(0, 0, 0), new Vector3d(1.0, 1.0, 1e-4));
            DMesh3 solid = RemBox(new Vector3d(2, 0, 0), new Vector3d(3, 1, 1));
            Vector3d[] snapBefore = box.VertexIndices().Select(v => box.GetVertex(v)).ToArray();

            var pThinDiag = new SolidBooleanPipeline(box, solid, U) {
                InputGrid = grid,
                MinThickness = 5e-5,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.Refuse
            };
            Assert.False(pThinDiag.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.ThinInput, pThinDiag.Status);
            Assert.True(pThinDiag.Report.InputSnappedVertices > 0);
            Assert.Equal(snapBefore, box.VertexIndices().Select(v => box.GetVertex(v)).ToArray());

            var pThinComp = new SolidBooleanPipeline(box, solid, U) {
                InputGrid = grid,
                MinThickness = 5e-5,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.Refuse
            };
            Assert.False(pThinComp.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.ThinInput, pThinComp.Status);

            // Case B: unwelded box with a 1e-4 vertex crack that snaps closed on InputGrid = 2^-7 -> both Diagnose() and Compute() accept.
            DMesh3 cracked = new DMesh3();
            DMesh3 baseBox = RemBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            bool crackedOne = false;
            foreach (int tid in baseBox.TriangleIndices()) {
                Index3i tv = baseBox.GetTriangle(tid);
                Vector3d a = baseBox.GetVertex(tv.a), b = baseBox.GetVertex(tv.b), c = baseBox.GetVertex(tv.c);
                if (!crackedOne && a == Vector3d.Zero) {
                    a = new Vector3d(1e-4, 0, 0);
                    crackedOne = true;
                }
                cracked.AppendTriangle(cracked.AppendVertex(a), cracked.AppendVertex(b), cracked.AppendVertex(c));
            }
            Assert.False(SolidBooleanPipeline.DiagnoseInput(cracked, 0).Closed);

            var pClosedDiag = new SolidBooleanPipeline(cracked, solid, U) { InputGrid = grid };
            Assert.True(pClosedDiag.Diagnose(), pClosedDiag.Status + ": " + pClosedDiag.Error);
            Assert.True(pClosedDiag.Report.InputClosed[0]);
            Assert.True(pClosedDiag.Report.InputSnappedVertices > 0);

            var pClosedComp = new SolidBooleanPipeline(cracked, solid, U) { InputGrid = grid };
            Assert.True(pClosedComp.Compute(), pClosedComp.Status + ": " + pClosedComp.Error);
            Assert.NotNull(pClosedComp.Result);
            Assert.True(pClosedComp.Result.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(pClosedComp.Result));
        }

        [Fact]
        public void GridRetry_Failure_RestoresFirstFailureRemediationWitness()
        {
            // Kills hand mutant M5 (removing restoreRemediationContext(firstDiag) after a failed gridRetry).
            // A stated cutting sheet at x = 1e6 + 5 + 0.35*cell ends deep inside [1e6, 1e6+10]^3:
            // both the unsnapped first run and the grid-snapped retry fail with SheetRefused (RimInsideWorkpiece),
            // but the retry's witness lies on the snapped grid. The returned remediation must restore the first failure's unsnapped witness.
            DMesh3 work = RemBox(new Vector3d(1e6, 0, 0), new Vector3d(1e6 + 10.0, 10.0, 10.0));
            double cell = SolidBooleanPipeline.DataGrid(new[] { work });
            Assert.True(cell > 0);
            double rimX = 1e6 + 5.0 + 0.35 * cell;

            var sheet = new DMesh3();
            int v0 = sheet.AppendVertex(new Vector3d(1e6 - 2.0, -2.0, 5.0));
            int v1 = sheet.AppendVertex(new Vector3d(rimX, -2.0, 5.0));
            int v2 = sheet.AppendVertex(new Vector3d(rimX, 12.0, 5.0));
            int v3 = sheet.AppendVertex(new Vector3d(1e6 - 2.0, 12.0, 5.0));
            sheet.AppendTriangle(v0, v1, v2);
            sheet.AppendTriangle(v0, v2, v3);

            var roles = new List<ExactMeshBoolean.InputRole> {
                ExactMeshBoolean.InputRole.Solid,
                ExactMeshBoolean.InputRole.Sheet
            };

            var noGrid = new SolidBooleanPipeline(work, sheet, D) {
                InputRoles = roles,
                AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.None
            };
            Assert.False(noGrid.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, noGrid.Status);
            Assert.Equal(ExactMeshBoolean.SheetRefusal.RimInsideWorkpiece, noGrid.SheetReason);
            SolidBooleanRemediation refRem = noGrid.Report.Remediations.First(r => r.ActionId == "inspect_sheet_rim");
            Assert.True(refRem.HasWitnessPoint);
            Assert.Equal(1, refRem.TargetInput);

            var withGrid = new SolidBooleanPipeline(work, sheet, D) {
                InputRoles = roles,
                AutomaticSteps = SolidBooleanPipeline.AutomaticStepModes.Grid
            };
            Assert.False(withGrid.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.BooleanFailed, withGrid.Status);
            Assert.Equal(ExactMeshBoolean.SheetRefusal.RimInsideWorkpiece, withGrid.SheetReason);
            Assert.Contains(withGrid.Report.Route, s => s.Name == "Grid" && s.Change.Contains("failed too"));
            SolidBooleanRemediation retryRem = withGrid.Report.Remediations.First(r => r.ActionId == "inspect_sheet_rim");
            Assert.True(retryRem.HasWitnessPoint);
            Assert.Equal(refRem.TargetInput, retryRem.TargetInput);
            Assert.Equal(refRem.WitnessPoint, retryRem.WitnessPoint);
            AssertRunRemediationsValid(withGrid.Report.Remediations);
        }

        [Fact]
        public void InsideOut_PositiveNetVolumeWithThickInvertedComponent_TargetsCorrectInput()
        {
            // Kills hand mutant M7 (dropping lastInsideOutInputs assignment from the boolean in both single-pass and BatchUnion).
            // Input 1 has a large positive box (+1000) plus a thick inverted box (-8): net signed volume is +992 > 0,
            // so DiagnoseInput(input1).IsInsideOut is false, and only lastInsideOutInputs from ExactMeshBoolean identifies input 1.
            DMesh3 good0 = RemBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            DMesh3 mixed1 = RemBox(new Vector3d(0.5, 0, 0), new Vector3d(10.5, 10, 10));
            MeshEditor.Append(mixed1, RemBox(new Vector3d(20, 0, 0), new Vector3d(22, 2, 2), invert: true));
            Assert.False(SolidBooleanPipeline.DiagnoseInput(mixed1, 1).IsInsideOut);

            // Single-pass
            var single = new SolidBooleanPipeline(good0, mixed1, U);
            Assert.False(single.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, single.Status);
            Assert.NotEmpty(single.Report.Remediations);
            Assert.All(single.Report.Remediations, r => Assert.Equal(1, r.TargetInput));
            AssertRunRemediationsValid(single.Report.Remediations);

            // BatchUnion (3+ inputs so ForceBatched uses runBatchUnion)
            DMesh3 good2 = RemBox(new Vector3d(50, 0, 0), new Vector3d(51, 1, 1));
            var batched = new SolidBooleanPipeline(new[] { good0, mixed1, good2 }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched
            };
            Assert.False(batched.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InsideOutInput, batched.Status);
            Assert.NotEmpty(batched.Report.Remediations);
            Assert.All(batched.Report.Remediations, r => Assert.Equal(1, r.TargetInput));
            AssertRunRemediationsValid(batched.Report.Remediations);
        }

        [Fact]
        public void BatchUnion_LeafExactQuantitiesDrift_EmitsRoundingVolumeRemediation()
        {
            // Kills hand mutant M8 (dropping the BatchUnion ExactQuantities prefix mapping into failedVerificationChecks).
            // Leaf 1's thin-plates union drifts > MaxRoundingVolumeChange while the disjoint root merge has zero drift.
            List<DMesh3> plates = RoundingThinVolumeTests.ThinPlates(
                RoundingThinVolumeTests.TA, RoundingThinVolumeTests.E, RoundingThinVolumeTests.Dz);
            DMesh3 farA = RemBox(new Vector3d(99, 99, 99), new Vector3d(101, 101, 101));
            DMesh3 farB = RemBox(new Vector3d(100, 99, 99), new Vector3d(102, 101, 101));

            var p = new SolidBooleanPipeline(new List<DMesh3> { plates[0], plates[1], farA, farB }, U) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                Verification = SolidBooleanPipeline.VerificationModes.ExactQuantities
            };
            Assert.False(p.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.VerificationFailed, p.Status);
            Assert.Contains("ExactQuantities (batch leaf", p.Error);
            Assert.Contains(p.Report.Remediations, r => r.ActionId == "inspect_rounding_volume_change");
            Assert.DoesNotContain(p.Report.Remediations, r => r.ActionId == "inspect_verification_failure");
            AssertRunRemediationsValid(p.Report.Remediations);
        }

        [Fact]
        public void DiagnoseInput_ExactVolumeSign_DecidesWhenDoubleVolumeCancels()
        {
            // Kills hand mutant M10 (replacing exactVolumeSignOf(mesh) < 0 with vol6Norm < 0).
            // Tiny inverted cube [0, 2^-30]^3 (vol = -2^-90) is appended BEFORE two exact-cancelling unit cubes (+1 and -1):
            // floating-point accumulation swallows -2^-90 into +1 and cancels to 0.0 (vol6Norm < 0 is false),
            // whereas ExactPredicates.VolumeSign proves the exact volume is strictly negative.
            double tiny = ExactPoint3.ScaleB(1.0, -30);
            DMesh3 negCancel = RemBox(Vector3d.Zero, new Vector3d(tiny, tiny, tiny), invert: true);
            MeshEditor.Append(negCancel, RemBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1)));
            MeshEditor.Append(negCancel, RemBox(new Vector3d(2, 0, 0), new Vector3d(3, 1, 1), invert: true));

            SolidBooleanInputDiagnosis dNeg = SolidBooleanPipeline.DiagnoseInput(negCancel, 0);
            Assert.True(dNeg.Closed);
            Assert.Equal(0.0, dNeg.SignedVolume);
            Assert.True(dNeg.IsInsideOut);

            // Control: tiny positive cube FIRST + cancelling pair -> exact volume > 0 -> IsInsideOut must be false
            DMesh3 posCancel = RemBox(Vector3d.Zero, new Vector3d(tiny, tiny, tiny), invert: false);
            MeshEditor.Append(posCancel, RemBox(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1)));
            MeshEditor.Append(posCancel, RemBox(new Vector3d(2, 0, 0), new Vector3d(3, 1, 1), invert: true));

            SolidBooleanInputDiagnosis dPos = SolidBooleanPipeline.DiagnoseInput(posCancel, 0);
            Assert.True(dPos.Closed);
            Assert.Equal(0.0, dPos.SignedVolume);
            Assert.False(dPos.IsInsideOut);
        }

        [Fact]
        public void Diagnose_TreatAsEmptyEarlySuccess_SkipsDownstreamRefusals()
        {
            // Kills hand mutant M11 (disabling Diagnose()'s TreatAsEmpty early success).
            // Input 0 is thin (dropped under TreatAsEmpty), while Input 1 is a thick inverted box (not thin, would fail InsideOutInput).
            // Both Intersection and Difference (with thin Input 0) exit early with Success in Compute() and Diagnose().
            DMesh3 thinBox = RemBox(Vector3d.Zero, new Vector3d(1.0, 1.0, 1e-4));
            DMesh3 invertedThick = RemBox(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2), invert: true);

            foreach (var op in new[] { I, D }) {
                var diag = new SolidBooleanPipeline(thinBox, invertedThick, op) {
                    MinThickness = 1e-2,
                    ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty
                };
                Assert.True(diag.Diagnose(), $"{op} Diagnose failed: {diag.Status} {diag.Error}");
                Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, diag.Status);
                Assert.Single(diag.Report.ThinInputs);
                Assert.Equal(0, diag.Report.ThinInputs[0].Index);

                var comp = new SolidBooleanPipeline(thinBox, invertedThick, op) {
                    MinThickness = 1e-2,
                    ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty
                };
                Assert.True(comp.Compute(), $"{op} Compute failed: {comp.Status} {comp.Error}");
                Assert.NotNull(comp.Result);
                Assert.Equal(0, comp.Result.TriangleCount);
                Assert.Equal(SolidBooleanResultKind.EmptyAfterRounding, comp.Report.ResultKind);
            }
        }

        [Fact]
        public void OpenInputRemediations_ExcludeStatedSheetInput()
        {
            // Kills hand mutant M12 (removing !statedSheet(i) filter in OpenInput remediations).
            // Input 0: closed solid; Input 1: open cutting sheet explicitly stated as Sheet; Input 2: open solid missing a face.
            // OpenInput remediations must target only input 2, never the stated sheet (input 1).
            DMesh3 closedWork = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 cuttingSheet = RemFlatSheet(1.0, -1.0, 3.0);
            DMesh3 openTool = RemOpenBoxMissingTop(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 1.5));
            var roles = new List<ExactMeshBoolean.InputRole> {
                ExactMeshBoolean.InputRole.Solid,
                ExactMeshBoolean.InputRole.Sheet,
                ExactMeshBoolean.InputRole.Solid
            };

            var diag = new SolidBooleanPipeline(new[] { closedWork, cuttingSheet, openTool }, D) {
                InputRoles = roles,
                InputRepair = SolidBooleanPipeline.InputRepairModes.Refuse
            };
            Assert.False(diag.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, diag.Status);
            Assert.Contains(diag.Report.Remediations, r => r.TargetInput == 2);
            Assert.DoesNotContain(diag.Report.Remediations, r => r.TargetInput == 1);
            AssertRunRemediationsValid(diag.Report.Remediations);

            var comp = new SolidBooleanPipeline(new[] { closedWork, cuttingSheet, openTool }, D) {
                InputRoles = roles,
                InputRepair = SolidBooleanPipeline.InputRepairModes.Refuse
            };
            Assert.False(comp.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, comp.Status);
            Assert.Contains(comp.Report.Remediations, r => r.TargetInput == 2);
            Assert.DoesNotContain(comp.Report.Remediations, r => r.TargetInput == 1);
            AssertRunRemediationsValid(comp.Report.Remediations);
        }

        [Fact]
        public void Diagnose_OpenFirstInputOfDifference_IsNeverAutoSheet_MatchesCompute()
        {
            // Kills the mutant that drops the "i > 0" guard of Diagnose()'s automatic sheet route: only a tool (input >= 1) can take
            // that route, never the workpiece (input 0), so an open input 0 of a Difference is an OpenInput in both Diagnose() and Compute().
            DMesh3 openWork = RemOpenBoxMissingTop(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 tool = RemBox(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 3.0));

            var diag = new SolidBooleanPipeline(openWork, tool, D);
            Assert.False(diag.Diagnose());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, diag.Status);
            Assert.DoesNotContain(diag.Report.Remediations, r => r.ActionId == "set_input_role_sheet");

            var comp = new SolidBooleanPipeline(openWork, tool, D);
            Assert.False(comp.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, comp.Status);
            Assert.DoesNotContain(comp.Report.Remediations, r => r.ActionId == "set_input_role_sheet");
        }

        [Fact]
        public void Diagnose_ThickenOpenSheet_SuggestsNoSheetRole_MatchesCompute()
        {
            // Kills the mutant that drops the "InputRepair != ThickenOpenSheet" guard of Diagnose()'s automatic sheet route: with
            // ThickenOpenSheet the open tool is thickened (not routed as a sheet), so the advisory "set_input_role_sheet" is not given.
            DMesh3 work = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 sheet = RemFlatSheet(1.0, -1.0, 3.0);

            var diag = new SolidBooleanPipeline(work, sheet, D) { InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet };
            bool diagOk = diag.Diagnose();
            var comp = new SolidBooleanPipeline(work, sheet, D) { InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet };
            bool compOk = comp.Compute();

            Assert.True(compOk, comp.Status + ": " + comp.Error);
            Assert.True(diagOk, diag.Status + ": " + diag.Error);
            Assert.DoesNotContain(diag.Report.Remediations, r => r.ActionId == "set_input_role_sheet");
            Assert.DoesNotContain(comp.Report.Remediations, r => r.ActionId == "set_input_role_sheet");
        }

        [Fact]
        public void Diagnose_OpenToolWithRimInsideWorkpiece_IsOptimistic_ComputeRefuses()
        {
            // Documented limit, not a contract to keep: Diagnose() does not test whether an unstated open tool's rim ends inside the
            // workpiece (that needs the cut itself). It gives the optimistic answer (Success + the advisory set_input_role_sheet);
            // Compute() tries the sheet route, the sheet role refuses (RimInsideWorkpiece) and the open tool is then refused as OpenInput.
            DMesh3 work = RemBox(Vector3d.Zero, new Vector3d(2, 2, 2));
            DMesh3 openTool = RemOpenBoxMissingTop(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 1.5));

            var diag = new SolidBooleanPipeline(work, openTool, D);
            Assert.True(diag.Diagnose(), diag.Status + ": " + diag.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, diag.Status);
            Assert.Contains(diag.Report.Remediations, r => r.ActionId == "set_input_role_sheet" && r.TargetInput == 1);

            var comp = new SolidBooleanPipeline(work, openTool, D);
            Assert.False(comp.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, comp.Status);
        }
    }
}
