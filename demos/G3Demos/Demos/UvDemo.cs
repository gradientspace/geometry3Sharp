using System.Diagnostics;
using g3;

namespace G3Demos.Demos
{
    /// <summary>
    /// UV Atlas &amp; Parameterization (UVAtlasGenerator, MeshDiscCut, BFF, ConeFlattening) with 3D checkerboard
    /// visualization, highlighted seam edges, and toggleable 2D UV chart layout view.
    /// </summary>
    public sealed class UvParams
    {
        public string Shape = "torus";          // torus | sphere | l-bracket | genus2 | flange | uploaded
        public UVAtlasGenerator.Methods Method = UVAtlasGenerator.Methods.Auto;
        public double MaxAreaDistortion = 0.25;
        public double MaxConformalDistortion = 1.25;
        public double Padding = 0.01;
        public string ViewMode = "3d";          // 3d | 2d
    }

    public static class UvDemo
    {
        static DMesh3 MakeInput(UvParams p, UploadedMesh uploaded)
        {
            switch (p.Shape) {
                case "corrugated-torus": return ComplexShapes.CorrugatedTorus();
                case "twisted-gear": return ComplexShapes.TwistedGear();
                case "sphere": return Shapes.Sphere(Vector3d.Zero, 0.5, 8);
                case "l-bracket": return ComplexShapes.LBracket(14);
                case "genus2": return ComplexShapes.Genus2(20, 10);
                case "flange": return ComplexShapes.Flange(16);
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud:
                    return uploaded.CloneMesh();
                default: return Shapes.Torus(0.55, 0.22, 28, 12);
            }
        }

        public static DemoResult Compute(UvParams p, UploadedMesh uploaded = null)
        {
            var res = new DemoResult {
                FitKey = $"uv:{p.Shape}:{p.ViewMode}",
                FitMode = p.ViewMode == "2d" ? "2d" : "3d"
            };
            DMesh3 input = MakeInput(p, uploaded);
            res.InputHash = Shapes.Hash(input);

            res.Groups.Add(new StatusGroup("Input")
                .Add("shape", $"{p.Shape} ({input.TriangleCount} tris, {input.VertexCount} verts)"));

            var sw = Stopwatch.StartNew();
            var atlas = new UVAtlasGenerator(input) {
                Method = p.Method,
                MaxAreaDistortion = p.MaxAreaDistortion,
                MaxConformalDistortion = p.MaxConformalDistortion,
                Padding = p.Padding
            };
            string exception = null;
            try {
                atlas.Compute();
            } catch (Exception e) {
                exception = e.GetType().Name + ": " + e.Message;
            }
            long ms = sw.ElapsedMilliseconds;

            bool overlapFree = atlas.Overlap != null && atlas.Overlap.OverlappingPairs == 0 && atlas.Overlap.InvertedTriangles == 0;
            var g = new StatusGroup($"UVAtlasGenerator ({p.Method})")
                .Check("Status", atlas.Status == UVAtlasStatus.Success, "Success", exception ?? atlas.Status.ToString());
            if (!string.IsNullOrEmpty(atlas.Error)) g.Add("Error", atlas.Error, RowState.Bad);
            g.Add("charts / cones / components", $"{atlas.ChartCount} / {atlas.ConeCount} / {atlas.ComponentCount}");
            g.Add("packing coverage", $"{atlas.Coverage:P1}");
            g.Add("seam length", MeshCheck.F(atlas.SeamLength));
            if (atlas.Overlap != null) {
                g.Check("overlap-free & zero inverted (exact)", overlapFree, "yes (0 overlaps, 0 inverted)",
                    $"NO ({atlas.Overlap.OverlappingPairs} overlaps, {atlas.Overlap.InvertedTriangles} inverted)");
            }
            if (atlas.Distortion != null) {
                g.Add("area distortion (mean)", MeshCheck.F(atlas.Distortion.MeanAreaDistortion));
                g.Add("conformal distortion (mean)", MeshCheck.F(atlas.Distortion.MeanConformal));
            }
            g.Add("time", $"{ms} ms");
            res.Groups.Add(g);

            if (atlas.AtlasMesh != null && atlas.AtlasMesh.TriangleCount > 0) {
                res.ExportMesh = atlas.AtlasMesh;
                if (p.ViewMode == "2d") {
                    // Build flat 2D UV layout mesh in [0,1]^2 colored by chart id
                    DMesh3 uv2d = new DMesh3();
                    var map = new int[atlas.AtlasMesh.MaxVertexID];
                    foreach (int vid in atlas.AtlasMesh.VertexIndices()) {
                        Vector2d uv = atlas.UV != null && vid < atlas.UV.Length ? atlas.UV[vid] : (Vector2d)atlas.AtlasMesh.GetVertexUV(vid);
                        map[vid] = uv2d.AppendVertex(new Vector3d(uv.x, uv.y, 0));
                    }
                    var triCharts = new List<int>();
                    foreach (int tid in atlas.AtlasMesh.TriangleIndices()) {
                        Index3i t = atlas.AtlasMesh.GetTriangle(tid);
                        int nt = uv2d.AppendTriangle(map[t.a], map[t.b], map[t.c]);
                        if (nt >= 0) {
                            while (triCharts.Count <= nt) triCharts.Add(0);
                            triCharts[nt] = atlas.TriangleChart != null && tid < atlas.TriangleChart.Length ? atlas.TriangleChart[tid] : 0;
                        }
                    }
                    int nCharts = Math.Max(1, atlas.ChartCount);
                    res.Meshes.Add(RenderMesh.OfFaceColored(uv2d, tid => {
                        int cid = tid < triCharts.Count ? triCharts[tid] : 0;
                        return ColorMap.Viridis(((cid * 0.61803398875) % 1.0));
                    }, edges: true));
                    // unit square [0,1]^2 border
                    res.Meshes.Add(RenderMesh.Polyline(new[] {
                        new Vector3d(0, 0, 0.001), new Vector3d(1, 0, 0.001),
                        new Vector3d(1, 1, 0.001), new Vector3d(0, 1, 0.001)
                    }, "#0f172a", closed: true));
                } else {
                    res.Meshes.Add(RenderMesh.OfUv(atlas.AtlasMesh, checkerboard: true, edges: false));
                    res.Meshes.Add(RenderMesh.BoundaryEdges(atlas.AtlasMesh)); // seam edges in red
                }
                res.OutputHash = $"{atlas.Status}:{atlas.ChartCount}:{atlas.Coverage:F4}:{atlas.Overlap?.OverlappingPairs ?? -1}";
            } else {
                res.Meshes.Add(RenderMesh.Of(input, "#94a3b8", 0.7, edges: true));
                res.OutputHash = "none";
            }

            bool bad = exception != null || (atlas.Status != UVAtlasStatus.Success && atlas.Status != UVAtlasStatus.DistortionLimitExceeded) || !overlapFree;
            res.Headline = bad
                ? $"Problem: {exception ?? atlas.Error ?? atlas.Status.ToString()}"
                : $"{atlas.Status}: {atlas.ChartCount} chart(s), {atlas.Coverage:P1} coverage, 0 overlaps, {ms} ms";
            res.HeadlineState = bad ? RowState.Bad : atlas.Status == UVAtlasStatus.DistortionLimitExceeded ? RowState.Warn : RowState.Good;
            return res;
        }
    }
}
