using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    public sealed class TerrainOffsetParams
    {
        public string Scene = "hill";   // hill | ridge | terraces | pit | rough | uploaded
        public double Distance = 0.2;   // signed: negative = below the terrain
        public int GridResolution = 12;
    }

    /// <summary>
    /// TerrainOffset: a surface at a constant distance above (clearance, keep-out) or below (cover, trench depth) a terrain.
    /// Covers the terrain's XY footprint only; the round part beyond the border is not produced.
    /// </summary>
    public static class TerrainOffsetDemo
    {
        static double Height(string scene, double x, double y)
        {
            switch (scene) {
                case "ridge": return 0.45 * Math.Exp(-8 * (x - 0.1 * y) * (x - 0.1 * y)) - 0.25 * Math.Exp(-10 * (y - 0.5) * (y - 0.5)) + 0.1 * y;
                case "terraces": return 0.12 * Math.Floor((x + 1) * 2.5) / 2.5 * 2 + 0.03 * Math.Sin(3 * y);
                case "pit": return 0.1 * (x * x + y * y) - 0.5 * Math.Exp(-14 * ((x - 0.2) * (x - 0.2) + (y + 0.1) * (y + 0.1)));
                case "rough": {
                    // a fixed sum of sines (deterministic): the same terrain on every run
                    double h = 0;
                    for (int o = 0; o < 4; ++o) {
                        double f = 2 << o;
                        h += Math.Sin(f * x * 1.7 + 0.9 * o) * Math.Cos(f * y * 1.3 + 2.1 * o) / (f * 1.3);
                    }
                    return 0.3 * h;
                }
                default: return 0.25 * (x * x + y * y) + 0.2 * x * y;
            }
        }

        static DMesh3 Grid(string scene, int n)
        {
            var terrain = new DMesh3();
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) {
                    double x = 2.0 * i / n - 1, y = 2.0 * j / n - 1;
                    terrain.AppendVertex(new Vector3d(x, y, Height(scene, x, y)));
                }
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    int v = j * (n + 1) + i;
                    terrain.AppendTriangle(v, v + 1, v + n + 2);
                    terrain.AppendTriangle(v, v + n + 2, v + n + 1);
                }
            return terrain;
        }

        public static DemoResult Compute(TerrainOffsetParams p, UploadedMesh uploaded = null)
        {
            DMesh3 terrain = p.Scene == "uploaded" && uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud
                ? uploaded.CloneMesh() : Grid(p.Scene == "uploaded" ? "hill" : p.Scene, 16);
            var op = new TerrainOffset(terrain, p.Distance) { GridResolution = Math.Max(8, Math.Min(48, p.GridResolution)) };
            var sw = Stopwatch.StartNew(); bool computed = op.Compute(); sw.Stop();
            bool ok = computed && op.Result != null && op.Result.TriangleCount > 0 && op.Result.Vertices().All(v => v.IsFinite);
            string failure = computed ? "Result was empty or non-finite" : op.Error ?? "Compute failed";
            var result = new DemoResult { FitKey = "terrain-offset:" + p.Scene, InputHash = Shapes.Hash(terrain), OutputHash = $"{ok}:{op.Result?.TriangleCount ?? 0}" };
            var g = new StatusGroup("TerrainOffset");
            g.Check("Compute / finite", ok, "Success", failure)
             .Add("distance", $"{MeshCheck.F(p.Distance)} ({(p.Distance >= 0 ? "above" : "below")} the terrain)")
             .Add("terrain / offset triangles", $"{terrain.TriangleCount} / {op.Result?.TriangleCount ?? 0}");
            if (ok) {
                // the benefit in one number: the offset keeps the distance everywhere (checked at the offset's vertices)
                var tree = new DMeshAABBTree3(terrain, true);
                double dMin = double.MaxValue, dMax = 0;
                foreach (int vid in op.Result.VertexIndices()) {
                    Vector3d v = op.Result.GetVertex(vid);
                    int tid = tree.FindNearestTriangle(v);
                    if (tid < 0) continue;
                    double d = Math.Sqrt(MeshQueries.TriDistanceSqr(terrain, tid, v));
                    dMin = Math.Min(dMin, d); dMax = Math.Max(dMax, d);
                }
                double want = Math.Abs(p.Distance);
                if (dMin == double.MaxValue) g.Add("distance to the terrain", "not measured", RowState.Warn);
                else {
                    g.Add("distance to the terrain (min / max, offset vertices)", $"{MeshCheck.F(dMin)} / {MeshCheck.F(dMax)}", want < 1e-12 || dMin >= 0.9 * want ? RowState.Good : RowState.Warn);
                    if (want >= 1e-12) g.Add("min distance / requested", $"{MeshCheck.F(dMin / want)}");
                }
            }
            g.Add("time", $"{sw.ElapsedMilliseconds} ms");
            result.Groups.Add(g);
            result.Meshes.Add(RenderMesh.Of(terrain, "#94a3b8", 0.35, edges: true));
            if (op.Result != null) { result.Meshes.Add(RenderMesh.Of(op.Result, "#0ea5e9", 1, edges: true)); result.ExportMesh = op.Result; }
            result.ColorLegend = "Gray: terrain; blue: " + (p.Distance >= 0 ? "clearance surface above it" : "surface below it (cover / trench depth)");
            result.Headline = ok ? $"Terrain offset {p.Distance:F2}: {op.Result.TriangleCount} triangles, {sw.ElapsedMilliseconds} ms" : $"Terrain offset failed: {failure}";
            result.HeadlineState = ok ? RowState.Good : RowState.Bad;
            return result;
        }
    }
}
