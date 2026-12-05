using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    public sealed class CertifiedRemeshParams
    {
        public string Shape = "sphere";   // sphere | torus | ellipsoid | roundbox | cube | wedge | uploaded
        public double MaxBallRadius = 0.2;
        public int MaxSamples = 5000;
    }

    /// <summary>
    /// CertifiedRemesher: resample a closed surface so the result carries a certificate (Certified), or says why not
    /// (Uncertified: sharp creases below about 45 degrees; LimitReached: sample budget used; InvalidInput).
    /// </summary>
    public static class CertifiedRemeshDemo
    {
        static DMesh3 Input(CertifiedRemeshParams p, UploadedMesh uploaded)
        {
            switch (p.Shape) {
                case "torus": return Shapes.Torus(0.4, 0.17, 28, 14);
                case "ellipsoid": { DMesh3 m = Shapes.Sphere(Vector3d.Zero, 0.4, 8); Shapes.Transform(m, v => new Vector3d(1.3 * v.x, v.y, 0.7 * v.z)); return m; }
                case "roundbox": {
                    DMesh3 m = Shapes.Box(Vector3d.Zero, new Vector3d(0.3, 0.3, 0.3), 10);
                    Shapes.Transform(m, v => {
                        var c = new Vector3d(Math.Max(-0.18, Math.Min(0.18, v.x)), Math.Max(-0.18, Math.Min(0.18, v.y)), Math.Max(-0.18, Math.Min(0.18, v.z)));
                        Vector3d d = v - c;
                        return d.Length > 1e-12 ? c + 0.12 * d.Normalized : v;
                    });
                    return m;
                }
                case "cube": return Shapes.Box(Vector3d.Zero, new Vector3d(0.35, 0.35, 0.35), 6);
                // a knife edge: the two faces meet at 25 degrees, below the 45 degrees the method handles
                case "wedge": return ComplexShapes.ExtrudePolygonZ(new List<Vector2d> { new Vector2d(0, 0.3), new Vector2d(-0.133, -0.3), new Vector2d(0.133, -0.3) }, -0.4, 0.4);
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud: return uploaded.CloneMesh();
                default: return Shapes.Sphere(Vector3d.Zero, 0.5, 6);
            }
        }

        public static DemoResult Compute(CertifiedRemeshParams p, UploadedMesh uploaded = null)
        {
            DMesh3 input = Input(p, uploaded);
            var op = new CertifiedRemesher { MaxBallRadius = p.MaxBallRadius, MaxSamples = Math.Max(500, Math.Min(20000, p.MaxSamples)) };
            var sw = Stopwatch.StartNew(); op.Compute(input); sw.Stop();
            bool certified = op.Status == CertifiedRemesher.ResultStatus.Certified;
            bool ok = certified && op.Result != null && op.Result.TriangleCount > 0 && op.Result.IsClosed() && op.Result.Vertices().All(v => v.IsFinite);
            string meaning = op.Status switch {
                CertifiedRemesher.ResultStatus.Certified => "certified: the result is a valid closed surface with the certificate clauses satisfied",
                CertifiedRemesher.ResultStatus.Uncertified => "uncertified: violations are left (typical for creases below about 45 degrees); the result carries no guarantee",
                CertifiedRemesher.ResultStatus.LimitReached => "sample budget used up: the partial mesh carries no guarantee; raise MaxSamples or the ball radius",
                _ => $"input refused: {op.Error}"
            };
            var result = new DemoResult { FitKey = "certified-remesh:" + p.Shape, InputHash = Shapes.Hash(input), OutputHash = $"{op.Status}:{op.Result?.TriangleCount ?? 0}" };
            var g = new StatusGroup("CertifiedRemesher");
            g.Check("Status", ok, "Certified and closed", certified ? "Result failed closed or finite checks" : op.Status.ToString())
             .Add("meaning", meaning, ok ? RowState.Good : RowState.Warn)
             .Add("certificate violations", $"{op.Violations.Total}")
             .Add("input / result triangles", $"{input.TriangleCount} / {op.Result?.TriangleCount ?? 0}")
             .Add("maximum ball radius", MeshCheck.F(p.MaxBallRadius));
            AxisAlignedBox3d bb = input.GetBounds();
            if (op.Result != null && op.Result.TriangleCount > 0) {
                // how close the result stays to the input (result vertices to the input surface), relative to the input's size
                var tree = new DMeshAABBTree3(input, true);
                double dev = 0;
                foreach (int vid in op.Result.VertexIndices()) {
                    int tid = tree.FindNearestTriangle(op.Result.GetVertex(vid));
                    if (tid >= 0) dev = Math.Max(dev, Math.Sqrt(MeshQueries.TriDistanceSqr(input, tid, op.Result.GetVertex(vid))));
                }
                g.Add("max distance result vertex to input", $"{MeshCheck.F(dev)} ({MeshCheck.F(100 * dev / Math.Max(1e-12, bb.MaxDim))} % of the input size)");
                DMesh3 shown = new DMesh3(op.Result);
                MeshTransforms.Translate(shown, new Vector3d(1.2 * bb.Width, 0, 0));
                result.Meshes.Add(RenderMesh.Of(input, "#94a3b8", 1, edges: true));
                result.Meshes.Add(RenderMesh.Of(shown, ok ? "#8b5cf6" : "#f59e0b", 1, edges: true));
                result.ExportMesh = op.Result;
            } else result.Meshes.Add(RenderMesh.Of(input, "#94a3b8", 1, edges: true));
            g.Add("time", $"{sw.ElapsedMilliseconds} ms");
            result.Groups.Add(g);
            result.ColorLegend = "Left (gray): input; right: the remeshed result" + (ok ? " (purple, certified)" : " (orange, not certified)");
            result.Headline = ok ? $"Certified remesh: {op.Result.TriangleCount} triangles, {sw.ElapsedMilliseconds} ms" : $"Certified remesh: {meaning}";
            result.HeadlineState = ok ? RowState.Good : RowState.Warn;
            return result;
        }
    }
}
