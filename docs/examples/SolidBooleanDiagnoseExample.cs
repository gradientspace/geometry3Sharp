using System.Linq;
using g3;
using gs;

namespace g3.Examples
{
    /// <summary>
    /// Pre-flight input diagnosis (<see cref="SolidBooleanPipeline.Diagnose"/>) and typed remediation
    /// inspection (<see cref="SolidBooleanReport.Remediations"/>, <see cref="RemediationRiskClass"/>).
    /// </summary>
    public static class SolidBooleanDiagnoseExample
    {
        /// <summary>
        /// Runs <see cref="SolidBooleanPipeline.Diagnose"/> on a closed box and a box missing one face,
        /// inspects <see cref="SolidBooleanReport.InputDiagnostics"/> and <see cref="SolidBooleanReport.Remediations"/>,
        /// then confirms intent (<c>InputRepair = AutoRepair</c>) and runs <see cref="SolidBooleanPipeline.Compute"/>.
        /// </summary>
        public static (SolidBooleanPipeline diagnosis, SolidBooleanPipeline repaired) DiagnoseAndRepairOpenInput()
        {
            DMesh3 solid = new TrivialBox3Generator {
                Box = new Box3d(new AxisAlignedBox3d(new Vector3d(0, 0, 0), new Vector3d(2, 2, 2)))
            }.Generate().MakeDMesh();

            // Second box with its top face removed (4 boundary edges, 1 loop)
            DMesh3 openBox = new TrivialBox3Generator {
                Box = new Box3d(new AxisAlignedBox3d(new Vector3d(1, 0, 0), new Vector3d(3, 2, 2)))
            }.Generate().MakeDMesh();
            foreach (int tid in openBox.TriangleIndices().ToArray()) {
                Index3i tv = openBox.GetTriangle(tid);
                if (openBox.GetVertex(tv.a).z == 2.0 && openBox.GetVertex(tv.b).z == 2.0 && openBox.GetVertex(tv.c).z == 2.0)
                    openBox.RemoveTriangle(tid);
            }

            // 1. Pre-flight diagnosis (non-mutating, O(V + T), does not run ExactMeshBoolean)
            var diag = new SolidBooleanPipeline(solid, openBox, ExactMeshBoolean.Operations.Union);
            diag.Diagnose();

            // 2. Caller inspects InputDiagnostics + Remediations, confirms solid-with-hole intent, and runs Compute()
            var repaired = new SolidBooleanPipeline(solid, openBox, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.AutoRepair
            };
            repaired.Compute();
            return (diag, repaired);
        }

        /// <summary>
        /// Non-finite vertex coordinates (NaN / Infinity) are refused upfront with <c>PipelineStatus.InvalidInput</c>
        /// and an <c>InspectOnly</c> remediation (<c>fix_non_finite_coordinates</c>) naming the input and vertex ID,
        /// even when <c>ThinInputs = TreatAsEmpty</c> would otherwise exit early on a thin first input.
        /// </summary>
        public static SolidBooleanPipeline RefuseNonFiniteVertex()
        {
            DMesh3 thin = new TrivialBox3Generator {
                Box = new Box3d(new AxisAlignedBox3d(new Vector3d(0, 0, 0), new Vector3d(1, 1, 1e-4)))
            }.Generate().MakeDMesh();
            DMesh3 withNaN = new TrivialBox3Generator {
                Box = new Box3d(new AxisAlignedBox3d(new Vector3d(0.2, 0.2, -1), new Vector3d(0.8, 0.8, 1)))
            }.Generate().MakeDMesh();
            withNaN.AppendVertex(new Vector3d(double.NaN, 0, 0));

            var pipeline = new SolidBooleanPipeline(thin, withNaN, ExactMeshBoolean.Operations.Difference) {
                MinThickness = 1e-2,
                ThinInputs = SolidBooleanPipeline.ThinInputModes.TreatAsEmpty
            };
            pipeline.Compute();
            return pipeline;
        }
    }
}
