using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary> Quad-dominant and pure-quad remeshing (QuadRemesher + CrossField + DPolyMesh) </summary>
    public sealed class QuadParams
    {
        public string Shape = "torus";          // torus | sphere | box | l-bracket | gear | twisted | uploaded
        public double RelativeEdge = 0.08;      // target quad edge length / bounding-box diagonal
        public bool PureQuads = false;
        public bool PreserveCreases = false;
        public double CreaseAngle = 35;
        public SizeAdaptationMode SizeAdaptation = SizeAdaptationMode.Off;
        public double CurvatureAlignment = 0.0;
        public bool ShowCrossField = false;
    }

    public static class QuadDemo
    {
        static DMesh3 MakeInput(QuadParams p, UploadedMesh uploaded)
        {
            switch (p.Shape) {
                case "sphere":
                    return Shapes.Sphere(Vector3d.Zero, 0.5, 10);
                case "box":
                    return Shapes.Box(Vector3d.Zero, new Vector3d(0.5, 0.35, 0.25), 8);
                case "l-bracket": {
                    DMesh3 m = ComplexShapes.LBracket(16);
                    // subdivide slightly so the cross field has vertices on flat faces
                    var r = new Remesher(m);
                    r.SetTargetEdgeLength(0.08 * m.GetBounds().DiagonalLength);
                    MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 35);
                    for (int i = 0; i < 6; ++i) r.BasicRemeshPass();
                    return m;
                }
                case "gear":
                    return ComplexShapes.SpurGear(12);
                case "twisted": {
                    DMesh3 m = Shapes.Box(Vector3d.Zero, new Vector3d(0.16, 0.16, 0.65), 8);
                    Shapes.Transform(m, v => {
                        Vector2d c = Shapes.Circle((v.z + 0.65) / 1.3 / 4);
                        return new Vector3d(v.x * c.x - v.y * c.y, v.x * c.y + v.y * c.x, v.z);
                    });
                    return m;
                }
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud:
                    return uploaded.CloneMesh();
                default:
                    return Shapes.Torus(0.55, 0.22, 32, 16);
            }
        }

        public static DemoResult Compute(QuadParams p, UploadedMesh uploaded = null)
        {
            var res = new DemoResult { FitKey = "quad:" + p.Shape };
            DMesh3 input = MakeInput(p, uploaded);
            double diag = Math.Max(input.GetBounds().DiagonalLength, 1e-12);
            double targetEdge = p.RelativeEdge * diag;
            res.InputHash = Shapes.Hash(input);

            res.Groups.Add(new StatusGroup("Input")
                .Add("shape", p.Shape)
                .Add("triangles / vertices", $"{input.TriangleCount} / {input.VertexCount}")
                .Add("target quad edge", MeshCheck.F(targetEdge)));

            var sw = Stopwatch.StartNew();
            CrossField field = null;
            QuadRemesher qr = null;
            string exception = null;
            try {
                if (p.ShowCrossField) {
                    field = new CrossField(input) {
                        CurvatureAlignment = p.CurvatureAlignment,
                        AlignCreases = p.PreserveCreases,
                        CreaseAngleDegrees = p.CreaseAngle
                    };
                    field.Compute();
                }
                qr = new QuadRemesher(input) {
                    Field = field != null && field.Status == CrossFieldStatus.Success ? field : null,
                    TargetEdgeLength = targetEdge,
                    PureQuads = p.PureQuads,
                    PreserveCreases = p.PreserveCreases,
                    CreaseAngleDegrees = p.CreaseAngle,
                    SizeAdaptation = p.SizeAdaptation,
                    CurvatureAlignment = p.CurvatureAlignment
                };
                qr.Compute();
            } catch (Exception e) {
                exception = e.GetType().Name + ": " + e.Message;
            }
            long ms = sw.ElapsedMilliseconds;

            var g = new StatusGroup("QuadRemesher");
            if (exception != null) g.Add("exception", exception, RowState.Bad);
            if (qr != null) {
                g.Check("Status == Success", qr.Success, "Success", qr.Status.ToString());
                if (!string.IsNullOrEmpty(qr.Error)) g.Add("Error", qr.Error, RowState.Bad);
                g.Add("FieldStatus", qr.FieldStatus.ToString());
                if (p.PureQuads)
                    g.Add("PureQuadStatus", qr.PureQuadStatus.ToString(), qr.PureQuadStatus == PureQuadStatus.Success ? RowState.Good : RowState.Warn);
                if (p.SizeAdaptation != SizeAdaptationMode.Off)
                    g.Add("SizeAdaptation applied / spacing", $"{qr.SizeAdaptationApplied} ([{qr.MinSpacing:F2}, {qr.MaxSpacing:F2}])");
                g.Add("stage times (field / pos / extract)", $"{qr.FieldSeconds * 1000:F0} / {qr.PositionSeconds * 1000:F0} / {qr.ExtractSeconds * 1000:F0} ms");
            }
            g.Add("total time", $"{ms} ms");
            res.Groups.Add(g);

            PolyMeshMetrics pm = null;
            if (qr?.Result != null && qr.Result.FaceCount > 0) {
                pm = PolyMeshMetrics.Compute(qr.Result);
                double p95Corner = PolyMeshMetrics.Percentile(pm.CornerDeviations, 0.95);
                double p95Aspect = PolyMeshMetrics.Percentile(pm.Aspects, 0.95);
                var mg = new StatusGroup("DPolyMesh metrics")
                    .Add("faces (quads / tris / 5+)", $"{pm.Faces} ({pm.Quads} / {pm.Triangles} / {pm.Pentagons + pm.Hexagons + pm.LargerFaces})")
                    .Add("quad share", $"{pm.QuadFraction:P1}", pm.QuadFraction >= 0.85 ? RowState.Good : RowState.Warn)
                    .Add("vertices / irregular vertices", $"{pm.Vertices} / {pm.IrregularVertices}")
                    .Add("Euler characteristic", pm.EulerCharacteristic.ToString())
                    .Check("manifold polygon mesh", pm.IsManifold, "yes", $"NO (edges:{pm.NonManifoldEdges}, orient:{pm.InconsistentEdges}, verts:{pm.NonManifoldVertices})")
                    .Add("95% |angle - 90 deg|", double.IsNaN(p95Corner) ? "-" : $"{p95Corner:F1} deg")
                    .Add("95% quad aspect ratio", double.IsNaN(p95Aspect) ? "-" : $"{p95Aspect:F2}");
                res.Groups.Add(mg);

                res.Meshes.AddRange(RenderMesh.OfPolyMesh(qr.Result, "#6366f1", "#0f172a"));
                res.ExportPolyMesh = qr.Result;
                res.OutputHash = $"{qr.Result.VertexCount}:{qr.Result.FaceCount}:{pm.Quads}";
            } else {
                res.Meshes.Add(RenderMesh.Of(input, "#94a3b8", 0.6, edges: true));
                res.OutputHash = "none";
            }

            if (p.ShowCrossField && field != null && field.Status == CrossFieldStatus.Success) {
                var segs = new List<(Vector3d, Vector3d)>();
                double tick = 0.25 * targetEdge;
                int step = Math.Max(1, input.VertexCount / 600);
                int idx = 0;
                foreach (int vid in input.VertexIndices()) {
                    if (idx++ % step != 0 || !field.HasField(vid)) continue;
                    Vector3d v = input.GetVertex(vid);
                    Vector3d n = field.VertexNormal(vid);
                    Vector3d d0 = field.VertexDirection(vid, 0) * tick;
                    Vector3d d1 = field.VertexDirection(vid, 1) * tick;
                    Vector3d o = v + n * (0.004 * diag);
                    segs.Add((o - d0, o + d0));
                    segs.Add((o - d1, o + d1));
                }
                if (segs.Count > 0)
                    res.Meshes.Add(RenderMesh.Segments(segs, "#f59e0b"));
            }

            bool bad = exception != null || qr == null || !qr.Success || pm == null || !pm.IsManifold;
            res.Headline = bad
                ? $"Problem: {exception ?? (qr != null ? qr.Status + " " + qr.Error : "failed")}"
                : $"{pm.Faces} faces ({pm.QuadFraction:P1} quads{(p.PureQuads ? ", PureQuad=" + qr.PureQuadStatus : "")}), {pm.IrregularVertices} irregular verts, {ms} ms";
            res.HeadlineState = bad ? RowState.Bad : (p.PureQuads && qr.PureQuadStatus != PureQuadStatus.Success) ? RowState.Warn : RowState.Good;
            return res;
        }
    }
}
