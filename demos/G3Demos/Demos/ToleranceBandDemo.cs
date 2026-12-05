using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    public sealed class ToleranceBandParams
    {
        public double Tolerance = 0.1;
    }

    public static class ToleranceBandDemo
    {
        public static DemoResult Compute(ToleranceBandParams p)
        {
            double t = Math.Max(0.01, Math.Min(0.2, p.Tolerance));
            DMesh3 Box(Vector3d c, double half) => Shapes.Box(c, new Vector3d(half, half, half), 2);
            var a = new ToleranceSolid(Box(new Vector3d(-0.25, 0, 0), 0.5 - t), Box(new Vector3d(-0.25, 0, 0), 0.5 + t));
            var b = new ToleranceSolid(Box(new Vector3d(0.25, 0, 0), 0.5 - t), Box(new Vector3d(0.25, 0, 0), 0.5 + t));
            var op = new ToleranceBandBoolean(a, b, ExactMeshBoolean.Operations.Union) { StrictRounding = true };
            var sw = Stopwatch.StartNew();
            bool computed = op.Compute();
            sw.Stop();
            bool ok = computed && op.CertainMesh != null && op.PossibleMesh != null
                && op.CertainMesh.TriangleCount > 0 && op.PossibleMesh.TriangleCount > 0
                && op.CertainMesh.IsClosed() && op.PossibleMesh.IsClosed()
                && op.CertainMesh.Vertices().All(v => v.IsFinite) && op.PossibleMesh.Vertices().All(v => v.IsFinite);
            string failure = computed ? "Result failed closed or finite checks" : $"{op.Status}: {op.Error}";
            var result = new DemoResult { FitKey = "tolerance-band", InputHash = $"boxes:{t:F3}", OutputHash = $"{op.Status}:{op.CertainMesh?.TriangleCount ?? 0}:{op.PossibleMesh?.TriangleCount ?? 0}" };
            result.Groups.Add(new StatusGroup("ToleranceBandBoolean")
                .Check("Status / closed / finite", ok, "Success", failure)
                .Add("tolerance", MeshCheck.F(t))
                .Add("certain / possible triangles", $"{op.CertainMesh?.TriangleCount ?? 0} / {op.PossibleMesh?.TriangleCount ?? 0}")
                .Add("volume interval", $"[{MeshCheck.F(op.VolumeInterval.Lo)}, {MeshCheck.F(op.VolumeInterval.Hi)}]")
                .Add("time", $"{sw.ElapsedMilliseconds} ms"));
            if (op.PossibleMesh != null) result.Meshes.Add(RenderMesh.Of(op.PossibleMesh, "#60a5fa", 0.25, edges: true));
            if (op.CertainMesh != null) { result.Meshes.Add(RenderMesh.Of(op.CertainMesh, "#166534", 1, edges: true)); result.ExportMesh = op.CertainMesh; }
            result.ColorLegend = "Green: certainly inside; translucent blue: possibly inside";
            result.Headline = ok ? $"Tolerance union: certain and possible regions, {sw.ElapsedMilliseconds} ms" : $"Tolerance union: {failure}";
            result.HeadlineState = ok ? RowState.Good : RowState.Bad;
            return result;
        }
    }
}
