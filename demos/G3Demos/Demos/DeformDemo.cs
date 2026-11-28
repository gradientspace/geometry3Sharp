using System.Diagnostics;
using g3;

namespace G3Demos.Demos
{
    /// <summary>
    /// Handle-based mesh deformation: ARAP (ArapMeshDeformer) and Biharmonic (BiharmonicMeshDeformer)
    /// under bend, twist, and stretch handle motions.
    /// </summary>
    public sealed class DeformParams
    {
        public string Method = "arap";          // arap | biharmonic
        public string Shape = "bar";            // bar | cylinder | torus | uploaded
        public string Motion = "bend";          // bend | twist | stretch
        public double Amount = 0.45;            // handle displacement or twist fraction
        public int MaxIterations = 30;          // ARAP iterations
        public bool ShowRestGhost = true;
    }

    public static class DeformDemo
    {
        static DMesh3 MakeInput(DeformParams p, UploadedMesh uploaded)
        {
            switch (p.Shape) {
                case "cylinder": {
                    DMesh3 m = ComplexShapes.PrismZ(0, 0, 0.16, 16, -0.6, 0.6);
                    var r = new Remesher(m);
                    r.SetTargetEdgeLength(0.11);
                    MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 35);
                    for (int i = 0; i < 6; ++i) r.BasicRemeshPass();
                    return m;
                }
                case "torus":
                    return Shapes.Torus(0.50, 0.16, 28, 12);
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud:
                    return uploaded.CloneMesh();
                default:
                    return Shapes.Box(Vector3d.Zero, new Vector3d(0.65, 0.16, 0.16), 8);
            }
        }

        public static DemoResult Compute(DeformParams p, UploadedMesh uploaded = null)
        {
            var res = new DemoResult { FitKey = $"deform:{p.Shape}" };
            DMesh3 input = MakeInput(p, uploaded);
            res.InputHash = Shapes.Hash(input);
            AxisAlignedBox3d box = input.GetBounds();
            double spanX = Math.Max(box.Width, 1e-12);
            double band = 0.12 * spanX;

            // Pin vertices near -x end; move vertices near +x end according to Motion
            var handles = new Dictionary<int, Vector3d>();
            var fixedPts = new List<Vector3d>();
            var movedPts = new List<Vector3d>();
            Vector3d rightCenter = new Vector3d(box.Max.x, box.Center.y, box.Center.z);
            Vector2d twistRot = Shapes.Circle(p.Amount * 0.25); // up to ~90 deg at Amount=1

            foreach (int vid in input.VertexIndices()) {
                Vector3d v = input.GetVertex(vid);
                if (v.x <= box.Min.x + band) {
                    handles[vid] = v;
                    fixedPts.Add(v);
                } else if (v.x >= box.Max.x - band) {
                    Vector3d target;
                    if (p.Motion == "twist") {
                        Vector3d d = v - rightCenter;
                        target = rightCenter + new Vector3d(d.x, d.y * twistRot.x - d.z * twistRot.y, d.y * twistRot.y + d.z * twistRot.x);
                    } else if (p.Motion == "stretch") {
                        target = v + new Vector3d(p.Amount * 0.45 * spanX, 0, 0);
                    } else {
                        // bend upward in +z with slight inward pullback
                        target = v + new Vector3d(-0.12 * p.Amount * p.Amount * spanX, 0, p.Amount * 0.45 * spanX);
                    }
                    handles[vid] = target;
                    movedPts.Add(target);
                }
            }

            res.Groups.Add(new StatusGroup("Input & handles")
                .Add("shape", $"{p.Shape} ({input.TriangleCount} tris, {input.VertexCount} verts)")
                .Add("handles (fixed / moved)", $"{fixedPts.Count} / {movedPts.Count}")
                .Add("motion / amount", $"{p.Motion} / {p.Amount:F2}"));

            var sw = Stopwatch.StartNew();
            DMesh3 deformed = null;
            bool ok = false;
            string statusStr = "";
            string extra = "";
            string exception = null;

            try {
                if (p.Method == "biharmonic") {
                    var bd = new BiharmonicMeshDeformer(input);
                    BiharmonicMeshDeformer.ResultInfo ri = bd.Compute(handles);
                    statusStr = ri.Status.ToString();
                    ok = ri.Status == BiharmonicMeshDeformer.Status.Success && ri.Mesh != null;
                    deformed = ri.Mesh;
                } else {
                    var ad = new ArapMeshDeformer(input);
                    ad.Options.MaxIterations = p.MaxIterations;
                    ArapMeshDeformer.ResultInfo ri = ad.Compute(handles);
                    statusStr = ri.Status.ToString();
                    ok = (ri.Status == ArapMeshDeformer.Status.Success || ri.Status == ArapMeshDeformer.Status.MaxIterations) && ri.Mesh != null;
                    deformed = ri.Mesh;
                    extra = $"iters={ri.Iterations}, energy={ri.Energy:G4}";
                }
            } catch (Exception e) {
                exception = e.GetType().Name + ": " + e.Message;
            }
            long ms = sw.ElapsedMilliseconds;

            var g = new StatusGroup(p.Method == "biharmonic" ? "BiharmonicMeshDeformer" : "ArapMeshDeformer")
                .Check("succeeded", ok && exception == null, statusStr, exception ?? statusStr);
            if (!string.IsNullOrEmpty(extra)) g.Add("solver", extra);
            g.Add("time", $"{ms} ms");
            res.Groups.Add(g);

            MeshCheck rc = null;
            if (deformed != null) {
                rc = MeshCheck.Of(deformed);
                double volBefore = Shapes.Volume(input);
                double volRatio = Math.Abs(volBefore) > 1e-12 ? rc.Volume / volBefore : double.NaN;
                res.Groups.Add(rc.ToGroup("Deformed mesh checks"));
                res.Groups.Add(new StatusGroup("Volume preservation")
                    .Add("volume after / before", double.IsNaN(volRatio) ? "-" : $"{volRatio:P1}"));
                res.Meshes.Add(RenderMesh.Of(deformed, "#0d9488", 1, edges: true));
                res.ExportMesh = deformed;
                res.OutputHash = Shapes.Hash(deformed);
            } else {
                res.OutputHash = "none";
            }

            if (p.ShowRestGhost)
                res.Meshes.Add(RenderMesh.Of(input, "#94a3b8", 0.16));
            double ptSize = Math.Max(1e-4, 0.025 * box.DiagonalLength);
            if (fixedPts.Count > 0)
                res.Meshes.Add(RenderMesh.PointCloud(fixedPts, "#2563eb", pointSize: ptSize));
            if (movedPts.Count > 0)
                res.Meshes.Add(RenderMesh.PointCloud(movedPts, "#e11d48", pointSize: ptSize));

            bool bad = !ok || exception != null || rc == null || !rc.Finite;
            res.Headline = bad
                ? $"Problem: {exception ?? statusStr}"
                : $"{p.Method.ToUpperInvariant()} {p.Motion}: {statusStr}, {(rc.Clean ? "clean" : rc.NotCleanReasons)}, {ms} ms";
            res.HeadlineState = bad ? RowState.Bad : !rc.Clean ? RowState.Warn : RowState.Good;
            return res;
        }
    }
}
