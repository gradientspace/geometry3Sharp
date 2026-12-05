using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    public sealed class CertifiedRemeshParams
    {
        public double MaxBallRadius = 0.2;
    }

    public static class CertifiedRemeshDemo
    {
        public static DemoResult Compute(CertifiedRemeshParams p)
        {
            DMesh3 input = Shapes.Sphere(Vector3d.Zero, 0.5, 6);
            var op = new CertifiedRemesher { MaxBallRadius = p.MaxBallRadius, MaxSamples = 5000 };
            var sw = Stopwatch.StartNew(); op.Compute(input); sw.Stop();
            bool ok = op.Status == CertifiedRemesher.ResultStatus.Certified && op.Result != null && op.Result.TriangleCount > 0 && op.Result.IsClosed() && op.Result.Vertices().All(v => v.IsFinite);
            string failure = op.Status == CertifiedRemesher.ResultStatus.Certified ? "Result failed closed or finite checks" : $"{op.Status}: {op.Error}";
            var result = new DemoResult { FitKey = "certified-remesh", InputHash = Shapes.Hash(input), OutputHash = $"{op.Status}:{op.Result?.TriangleCount ?? 0}" };
            result.Groups.Add(new StatusGroup("CertifiedRemesher")
                .Check("Status", ok, "Certified and closed", failure)
                .Add("certificate violations", $"{op.Violations.Total}")
                .Add("input / result triangles", $"{input.TriangleCount} / {op.Result?.TriangleCount ?? 0}")
                .Add("maximum ball radius", MeshCheck.F(p.MaxBallRadius))
                .Add("time", $"{sw.ElapsedMilliseconds} ms"));
            if (op.Result != null) { result.Meshes.Add(RenderMesh.Of(op.Result, "#8b5cf6", 1, edges: true)); result.ExportMesh = op.Result; }
            result.Headline = ok ? $"Certified remesh: {op.Result.TriangleCount} triangles, {sw.ElapsedMilliseconds} ms" : $"Certified remesh: {failure}";
            result.HeadlineState = ok ? RowState.Good : RowState.Bad;
            return result;
        }
    }
}
