using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary>
    /// Geodesic distances (Heat, Intrinsic-refined Heat, Exact Polyhedral), shortest geodesic paths (FlipOut / TracePath),
    /// and geodesic Bezier curves on curved and high-genus surfaces.
    /// </summary>
    public sealed class GeodesicParams
    {
        public string Shape = "torus";          // torus | sheet | genus2 | l-bracket | sphere | uploaded
        public string Method = "exact";         // exact | heat | intrinsic-heat
        public double SeedFraction = 0.0;       // 0..1 vertex index fraction for source
        public double TargetFraction = 0.48;    // 0..1 vertex index fraction for path target
        public int Isolines = 12;               // 0 = smooth gradient, else dark contour bands
        public bool ShowPath = true;
        public bool ShowBezier = false;
        public bool CompareHeatVsExact = false;
    }

    public static class GeodesicDemo
    {
        static DMesh3 MakeInput(GeodesicParams p, UploadedMesh uploaded)
        {
            switch (p.Shape) {
                case "sheet": {
                    int n = 22;
                    var m = new DMesh3();
                    for (int i = 0; i <= n; ++i)
                        for (int j = 0; j <= n; ++j) {
                            double x = -0.5 + (double)i / n, y = -0.5 + (double)j / n;
                            m.AppendVertex(new Vector3d(x, y, 0.35 * (x * x - y * y) + 0.5 * x * y * (x + y)));
                        }
                    for (int i = 0; i < n; ++i)
                        for (int j = 0; j < n; ++j) {
                            int a = i * (n + 1) + j, b = a + n + 1;
                            m.AppendTriangle(a, b, b + 1);
                            m.AppendTriangle(a, b + 1, a + 1);
                        }
                    return m;
                }
                case "genus2":
                    return ComplexShapes.Genus2(24, 10);
                case "l-bracket": {
                    DMesh3 m = ComplexShapes.LBracket(14);
                    var r = new Remesher(m);
                    r.SetTargetEdgeLength(0.08 * m.GetBounds().DiagonalLength);
                    MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 35);
                    for (int i = 0; i < 6; ++i) r.BasicRemeshPass();
                    return m;
                }
                case "sphere":
                    return Shapes.Sphere(Vector3d.Zero, 0.5, 10);
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud:
                    return uploaded.CloneMesh();
                default:
                    return Shapes.Torus(0.55, 0.22, 36, 16);
            }
        }

        public static DemoResult Compute(GeodesicParams p, UploadedMesh uploaded = null)
        {
            var res = new DemoResult { FitKey = "geodesic:" + p.Shape };
            DMesh3 mesh = MakeInput(p, uploaded);
            res.InputHash = Shapes.Hash(mesh);

            var vids = mesh.VertexIndices().ToList();
            if (vids.Count < 3) {
                res.Headline = "Mesh has fewer than 3 vertices.";
                res.HeadlineState = RowState.Bad;
                return res;
            }
            int seedIdx = Math.Max(0, Math.Min(vids.Count - 1, (int)Math.Round(p.SeedFraction * (vids.Count - 1))));
            int targetIdx = Math.Max(0, Math.Min(vids.Count - 1, (int)Math.Round(p.TargetFraction * (vids.Count - 1))));
            if (targetIdx == seedIdx) targetIdx = (seedIdx + vids.Count / 2) % vids.Count;
            int seedVid = vids[seedIdx], targetVid = vids[targetIdx];

            res.Groups.Add(new StatusGroup("Input")
                .Add("shape", $"{p.Shape} ({mesh.TriangleCount} tris, {mesh.VertexCount} verts)")
                .Add("source / target vertex", $"v{seedVid} / v{targetVid}"));

            var sw = Stopwatch.StartNew();
            double[] dist = null;
            string statusText = "";
            bool ok = false;
            string exception = null;
            PolyhedralGeodesicDistance poly = null;
            IntrinsicRefinementResult refineRes = null;

            try {
                if (p.Method == "exact") {
                    poly = new PolyhedralGeodesicDistance(mesh);
                    PolyhedralGeodesicStatus st = poly.Compute(new[] { seedVid });
                    statusText = st.ToString();
                    ok = st == PolyhedralGeodesicStatus.Ok || st == PolyhedralGeodesicStatus.PartiallyReached;
                    dist = poly.Distance;
                } else {
                    var hm = new MeshGeodesicDistance(mesh) { IntrinsicRefine = p.Method == "intrinsic-heat" };
                    ok = hm.Compute(new[] { seedVid });
                    statusText = ok ? "Success" : "Failed";
                    dist = hm.Distance;
                    refineRes = hm.Refinement;
                }
            } catch (Exception e) {
                exception = e.GetType().Name + ": " + e.Message;
            }
            long ms = sw.ElapsedMilliseconds;

            double maxD = 0;
            int reached = 0;
            if (dist != null) {
                foreach (int vid in vids) {
                    if (vid < dist.Length && double.IsFinite(dist[vid])) {
                        reached++;
                        if (dist[vid] > maxD) maxD = dist[vid];
                    }
                }
            }

            var dg = new StatusGroup($"Geodesic distance ({p.Method})")
                .Check("succeeded", ok && exception == null, statusText, exception ?? statusText)
                .Add("reached / max distance", $"{reached}/{vids.Count} / {MeshCheck.F(maxD)}")
                .Add("time", $"{ms} ms");
            if (poly != null)
                dg.Add("windows / unreached", $"{poly.Windows} / {poly.UnreachedVertices}");
            if (refineRes != null)
                dg.Add("intrinsic refinement", $"{refineRes.Status}, +{refineRes.InsertedVertices} verts");
            res.Groups.Add(dg);

            if (p.CompareHeatVsExact && p.Method != "exact" && dist != null && mesh.VertexCount <= 10000) {
                var refPoly = new PolyhedralGeodesicDistance(mesh);
                if (refPoly.Compute(new[] { seedVid }) == PolyhedralGeodesicStatus.Ok && maxD > 0) {
                    double maxErr = 0, sumErr = 0; int cnt = 0;
                    foreach (int vid in vids) {
                        if (vid < dist.Length && vid < refPoly.Distance.Length && double.IsFinite(dist[vid]) && double.IsFinite(refPoly.Distance[vid])) {
                            double e = Math.Abs(dist[vid] - refPoly.Distance[vid]);
                            maxErr = Math.Max(maxErr, e); sumErr += e; cnt++;
                        }
                    }
                    res.Groups.Add(new StatusGroup("Heat vs. exact polyhedral")
                        .Add("mean / max rel. error", $"{(cnt > 0 ? sumErr / cnt / maxD : 0):P2} / {maxErr / maxD:P2}"));
                }
            }

            // Color-mapped mesh (Viridis + optional isoline bands)
            double normMax = Math.Max(maxD, 1e-12);
            res.Meshes.Add(RenderMesh.OfVertexColored(mesh, vid => {
                double d = (dist != null && vid < dist.Length && double.IsFinite(dist[vid])) ? dist[vid] : double.NaN;
                if (double.IsNaN(d)) return (0.5f, 0.5f, 0.5f);
                double u = d / normMax;
                var (r, g, b) = ColorMap.Viridis(u);
                if (p.Isolines > 0) {
                    double phase = (u * p.Isolines) % 1.0;
                    if (phase < 0.08) return (r * 0.25f, g * 0.25f, b * 0.25f);
                }
                return (r, g, b);
            }, edges: false));
            res.ColorLegend = $"Distance: 0 (purple) -> {maxD:G4} (yellow){(p.Isolines > 0 ? $", {p.Isolines} isolines" : "")}";

            // Shortest geodesic path
            double pathLen = double.NaN;
            double chord = mesh.GetVertex(seedVid).Distance(mesh.GetVertex(targetVid));
            if (p.ShowPath) {
                var swp = Stopwatch.StartNew();
                List<Vector3d> pathPts = null;
                string pathStatus = "";
                try {
                    if (p.Method == "exact") {
                        if (poly != null && ok) {
                            PolyhedralGeodesicPath pp = poly.TracePath(targetVid);
                            pathStatus = pp.Status.ToString();
                            if (pp.Status == PolyhedralGeodesicPathStatus.Ok && pp.Points.Count >= 2) {
                                pathPts = pp.Points.Select(pt => pt.Position).ToList();
                                pathLen = pp.Length;
                            }
                        } else {
                            pathStatus = "skipped (exact distance failed)";
                        }
                    } else {
                        var gp = new MeshGeodesicPath(mesh);
                        GeodesicPathStatus st = gp.Compute(seedVid, targetVid);
                        pathStatus = st.ToString();
                        if (st == GeodesicPathStatus.Success) {
                            pathPts = gp.Path;
                            pathLen = gp.Length;
                        }
                    }
                } catch (Exception e) {
                    pathStatus = e.GetType().Name + ": " + e.Message;
                }
                swp.Stop();
                var pg = new StatusGroup("Geodesic path (source -> target)")
                    .Add("status", pathStatus, pathPts != null && pathPts.Count >= 2 ? RowState.Good : RowState.Warn)
                    .Add("geodesic length / Euclidean chord", $"{MeshCheck.F(pathLen)} / {MeshCheck.F(chord)}")
                    .Check("length >= chord", double.IsNaN(pathLen) || pathLen >= chord * (1 - 1e-9))
                    .Add("time", $"{swp.ElapsedMilliseconds} ms");
                res.Groups.Add(pg);
                if (pathPts != null && pathPts.Count >= 2)
                    res.Meshes.Add(RenderMesh.Polyline(pathPts, "#ef4444"));
            }

            // Optional Geodesic Bezier curve through 3 control vertices
            if (p.ShowBezier && vids.Count >= 6) {
                int midIdx = (seedIdx + targetIdx) / 2;
                if (midIdx == seedIdx || midIdx == targetIdx) midIdx = (seedIdx + vids.Count / 3) % vids.Count;
                int midVid = vids[midIdx];
                var swb = Stopwatch.StartNew();
                try {
                    var bz = new MeshGeodesicBezier(mesh);
                    GeodesicPathStatus bst = bz.Compute(new[] { seedVid, midVid, targetVid }, 14);
                    swb.Stop();
                    res.Groups.Add(new StatusGroup("Geodesic Bezier (3 control vertices)")
                        .Add("status", bst.ToString(), bst == GeodesicPathStatus.Success ? RowState.Good : RowState.Warn)
                        .Add("curve length / time", $"{MeshCheck.F(bz.Length)} / {swb.ElapsedMilliseconds} ms"));
                    if (bst == GeodesicPathStatus.Success && bz.Path.Count >= 2)
                        res.Meshes.Add(RenderMesh.Polyline(bz.Path, "#f59e0b"));
                } catch (Exception e) {
                    swb.Stop();
                    res.Groups.Add(new StatusGroup("Geodesic Bezier (3 control vertices)")
                        .Add("exception", e.GetType().Name + ": " + e.Message, RowState.Bad));
                }
            }

            res.ExportMesh = mesh;
            res.OutputHash = $"{reached}:{maxD:G8}:{(double.IsNaN(pathLen) ? "0" : pathLen.ToString("G8"))}";
            res.Headline = (!ok || exception != null)
                ? $"Problem: {exception ?? statusText}"
                : $"Geodesic ({p.Method}): {reached}/{vids.Count} reached, max={maxD:G4}{(double.IsNaN(pathLen) ? "" : $", path={pathLen:G4}")}, {ms} ms";
            res.HeadlineState = (!ok || exception != null) ? RowState.Bad : RowState.Good;
            return res;
        }
    }
}
