using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    public sealed class TerrainOffsetParams
    {
        public double Distance = 0.2;
    }

    public static class TerrainOffsetDemo
    {
        public static DemoResult Compute(TerrainOffsetParams p)
        {
            const int n = 8;
            var terrain = new DMesh3();
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) {
                    double x = 2.0 * i / n - 1, y = 2.0 * j / n - 1;
                    terrain.AppendVertex(new Vector3d(x, y, 0.25 * (x * x + y * y) + 0.2 * x * y));
                }
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    int v = j * (n + 1) + i;
                    terrain.AppendTriangle(v, v + 1, v + n + 2);
                    terrain.AppendTriangle(v, v + n + 2, v + n + 1);
                }
            var op = new TerrainOffset(terrain, p.Distance) { GridResolution = 12 };
            var sw = Stopwatch.StartNew(); bool computed = op.Compute(); sw.Stop();
            bool ok = computed && op.Result != null && op.Result.TriangleCount > 0 && op.Result.Vertices().All(v => v.IsFinite);
            string failure = computed ? "Result was empty or non-finite" : op.Error ?? "Compute failed";
            var result = new DemoResult { FitKey = "terrain-offset", InputHash = Shapes.Hash(terrain), OutputHash = $"{ok}:{op.Result?.TriangleCount ?? 0}" };
            result.Groups.Add(new StatusGroup("TerrainOffset")
                .Check("Compute / finite", ok, "Success", failure)
                .Add("distance", MeshCheck.F(p.Distance))
                .Add("triangles", $"{op.Result?.TriangleCount ?? 0}")
                .Add("time", $"{sw.ElapsedMilliseconds} ms"));
            result.Meshes.Add(RenderMesh.Of(terrain, "#94a3b8", 0.35, edges: true));
            if (op.Result != null) { result.Meshes.Add(RenderMesh.Of(op.Result, "#0ea5e9", 1, edges: true)); result.ExportMesh = op.Result; }
            result.ColorLegend = "Gray: input terrain; blue: offset surface";
            result.Headline = ok ? $"Terrain offset {p.Distance:F2}: {op.Result.TriangleCount} triangles, {sw.ElapsedMilliseconds} ms" : $"Terrain offset failed: {failure}";
            result.HeadlineState = ok ? RowState.Good : RowState.Bad;
            return result;
        }
    }
}
