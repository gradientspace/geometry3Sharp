using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary>
    /// Mesh analysis &amp; inspection: discrete curvature (MeshCurvature), wall thickness (MeshWallThickness),
    /// signed deviation + certified Hausdorff bounds (MeshDeviation), and RANSAC primitive fitting (PrimitiveFit3).
    /// </summary>
    public sealed class AnalysisParams
    {
        public string Mode = "thickness";       // thickness | curvature-mean | curvature-gauss | deviation | primitive-fit
        public string Shape = "rib";            // rib | flange | torus | gear | l-bracket | sphere | uploaded
        public MeshWallThickness.Methods ThicknessMethod = MeshWallThickness.Methods.InscribedSphere;
        public PrimitiveFit3.Primitives FitPrimitive = PrimitiveFit3.Primitives.Cylinder;
        public double PerturbAmount = 0.02;     // deviation mode: bulge/smooth difference; primitive-fit: noise level
        public bool CertifiedHausdorff = true;  // deviation mode: exact certified Hausdorff bound
    }

    public static class AnalysisDemo
    {
        static DMesh3 MakeInput(AnalysisParams p, UploadedMesh uploaded)
        {
            switch (p.Shape) {
                case "flange": return ComplexShapes.Flange(20);
                case "torus": return Shapes.Torus(0.55, 0.22, 32, 16);
                case "gear": return ComplexShapes.SpurGear(12);
                case "l-bracket": return ComplexShapes.LBracket(16);
                case "corrugated-torus": return ComplexShapes.CorrugatedTorus();
                case "twisted-gear": return ComplexShapes.TwistedGear();
                case "sphere": return Shapes.Sphere(Vector3d.Zero, 0.5, 10);
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud:
                    return uploaded.CloneMesh();
                default: {
                    DMesh3 m = ComplexShapes.ThinRibHousing(0.06);
                    var r = new Remesher(m);
                    r.SetTargetEdgeLength(0.06 * m.GetBounds().DiagonalLength);
                    MeshConstraintUtil.PreserveBoundaryAndFeatures(r, 35);
                    for (int i = 0; i < 6; ++i) r.BasicRemeshPass();
                    return m;
                }
            }
        }

        public static DemoResult Compute(AnalysisParams p, UploadedMesh uploaded = null)
        {
            var res = new DemoResult { FitKey = $"analysis:{p.Mode}:{p.Shape}" };
            DMesh3 mesh = MakeInput(p, uploaded);
            res.InputHash = Shapes.Hash(mesh);
            res.ExportMesh = mesh;
            double diag = Math.Max(mesh.GetBounds().DiagonalLength, 1e-12);

            MeshCheck mc = MeshCheck.Of(mesh, false);
            res.Groups.Add(mc.ToGroup($"Input ({p.Shape})"));

            var sw = Stopwatch.StartNew();
            try {
            if (p.Mode == "thickness") {
                var wt = new MeshWallThickness(mesh) {
                    Method = p.ThicknessMethod,
                    RayCount = 16
                };
                bool ok = wt.Compute();
                long ms = sw.ElapsedMilliseconds;
                if (!ok || wt.VertexThickness == null || wt.Statistics == null) {
                    res.Meshes.Add(RenderMesh.Of(mesh, "#94a3b8", 0.7, edges: true));
                    res.Groups.Add(new StatusGroup($"MeshWallThickness ({p.ThicknessMethod})")
                        .Check("Compute() returned", false, "true", "false")
                        .Add("time", $"{ms} ms"));
                    res.OutputHash = "wt:failed";
                    res.Headline = $"Wall thickness ({p.ThicknessMethod}) failed ({ms} ms)";
                    res.HeadlineState = RowState.Bad;
                    return res;
                }
                double[] vals = wt.VertexThickness;
                double mn = double.MaxValue, mx = 0;
                int valid = 0;
                foreach (int vid in mesh.VertexIndices()) {
                    if (vid < vals.Length && double.IsFinite(vals[vid])) {
                        valid++;
                        mn = Math.Min(mn, vals[vid]);
                        mx = Math.Max(mx, vals[vid]);
                    }
                }
                if (valid == 0) { mn = 0; mx = 1; }
                double span = Math.Max(mx - mn, 1e-12);
                res.Meshes.Add(RenderMesh.OfVertexColored(mesh, vid => {
                    double v = (vid < vals.Length && double.IsFinite(vals[vid])) ? vals[vid] : double.NaN;
                    return double.IsNaN(v) ? (0.5f, 0.5f, 0.5f) : ColorMap.Viridis((v - mn) / span);
                }, edges: false));
                res.ColorLegend = $"Wall thickness ({p.ThicknessMethod}): {mn:G4} (purple/thin) -> {mx:G4} (yellow/thick)";

                var g = new StatusGroup($"MeshWallThickness ({p.ThicknessMethod})")
                    .Add("valid vertices", $"{valid} / {mesh.VertexCount}")
                    .Add("min / max thickness", $"{MeshCheck.F(mn)} / {MeshCheck.F(mx)}")
                    .Add("mean / median (area-weighted)", $"{MeshCheck.F(wt.Statistics.Mean)} / {MeshCheck.F(wt.Statistics.Median)}")
                    .Add("p5 / p95", $"{MeshCheck.F(wt.Statistics.Quantile(0.05))} / {MeshCheck.F(wt.Statistics.Quantile(0.95))}")
                    .Add("time", $"{ms} ms");
                res.Groups.Add(g);
                res.OutputHash = $"wt:{mn:G6}:{mx:G6}:{valid}";
                res.Headline = $"Wall thickness ({p.ThicknessMethod}): min={mn:G4}, median={wt.Statistics.Median:G4}, max={mx:G4} ({ms} ms)";
                res.HeadlineState = valid > 0 ? RowState.Good : RowState.Warn;
                return res;
            }

            if (p.Mode == "curvature-mean" || p.Mode == "curvature-gauss") {
                MeshCurvature curv = MeshCurvature.Compute(mesh);
                long ms = sw.ElapsedMilliseconds;
                bool isGauss = p.Mode == "curvature-gauss";
                double[] vals = isGauss ? curv.Gaussian : curv.Mean;
                var finite = mesh.VertexIndices().Where(v => curv.Valid[v] && double.IsFinite(vals[v])).Select(v => vals[v]).OrderBy(x => x).ToList();
                double lo = finite.Count > 0 ? finite[(int)(0.05 * (finite.Count - 1))] : -1;
                double hi = finite.Count > 0 ? finite[(int)(0.95 * (finite.Count - 1))] : 1;
                double maxAbs = Math.Max(Math.Max(Math.Abs(lo), Math.Abs(hi)), 1e-9);

                res.Meshes.Add(RenderMesh.OfVertexColored(mesh, vid => {
                    if (!curv.Valid[vid] || !double.IsFinite(vals[vid])) return (0.5f, 0.5f, 0.5f);
                    double u = 0.5 + 0.5 * Math.Max(-1, Math.Min(1, vals[vid] / maxAbs));
                    return ColorMap.CoolWarm(u);
                }, edges: false));
                res.ColorLegend = $"{(isGauss ? "Gaussian K" : "Mean H")}: {-maxAbs:G3} (blue) -> 0 (gray) -> +{maxAbs:G3} (red)";

                double gaussBonnet = mesh.VertexIndices().Sum(v => curv.AngleDeficit[v]) / (2 * Math.PI);
                res.Groups.Add(new StatusGroup($"MeshCurvature ({(isGauss ? "Gaussian K" : "Mean H")})")
                    .Add("valid / boundary / degenerate", $"{curv.ValidVertices} / {curv.BoundaryVertices} / {curv.DegenerateTriangles}")
                    .Add("p5 .. p95", $"{MeshCheck.F(lo)} .. {MeshCheck.F(hi)}")
                    .Add("Gauss-Bonnet sum / 2pi (Euler chi)", $"{gaussBonnet:F4}")
                    .Add("time", $"{ms} ms"));
                res.OutputHash = $"curv:{lo:G6}:{hi:G6}:{gaussBonnet:F4}";
                res.Headline = $"{(isGauss ? "Gaussian" : "Mean")} curvature: [{lo:G3}, {hi:G3}], Gauss-Bonnet chi={gaussBonnet:F2} ({ms} ms)";
                res.HeadlineState = RowState.Good;
                return res;
            }

            if (p.Mode == "deviation") {
                // Compare a slightly perturbed/smoothed version against the reference mesh
                var testMesh = new DMesh3(mesh);
                Vector3d ctr = mesh.GetBounds().Center;
                double amp = p.PerturbAmount * diag;
                Shapes.Transform(testMesh, v => {
                    Vector3d d = v - ctr;
                    double bump = amp * (d.x * d.x - d.y * d.y) / Math.Max(diag * diag * 0.25, 1e-12);
                    Vector3d dir = d.Length > 1e-12 ? d.Normalized : Vector3d.AxisZ;
                    return v + dir * bump;
                });
                var dev = new MeshDeviation(testMesh, mesh) {
                    Sign = MeshDeviation.Signs.PseudoNormal,
                    ComputeCertifiedBound = p.CertifiedHausdorff,
                    CertifiedTolerance = 1e-3 * diag
                };
                bool devOk = dev.Compute();
                long ms = sw.ElapsedMilliseconds;
                if (!devOk || dev.VertexDeviation == null || dev.Statistics == null) {
                    res.Meshes.Add(RenderMesh.Of(mesh, "#94a3b8", 0.7, edges: true));
                    res.Groups.Add(new StatusGroup("MeshDeviation").Check("Compute() returned", false, "true", "false").Add("time", $"{ms} ms"));
                    res.OutputHash = "dev:failed";
                    res.Headline = $"MeshDeviation failed ({ms} ms)";
                    res.HeadlineState = RowState.Bad;
                    return res;
                }
                double[] vals = dev.VertexDeviation;
                double maxAbs = 0;
                foreach (int vid in testMesh.VertexIndices())
                    if (vid < vals.Length && double.IsFinite(vals[vid]))
                        maxAbs = Math.Max(maxAbs, Math.Abs(vals[vid]));
                maxAbs = Math.Max(maxAbs, 1e-12);

                res.Meshes.Add(RenderMesh.OfVertexColored(testMesh, vid => {
                    double v = (vid < vals.Length && double.IsFinite(vals[vid])) ? vals[vid] : 0;
                    return ColorMap.CoolWarm(0.5 + 0.5 * (v / maxAbs));
                }, edges: false));
                res.Meshes.Add(RenderMesh.Of(mesh, "#94a3b8", 0.14));
                res.ColorLegend = $"Signed deviation: -{maxAbs:G3} (inside, blue) -> 0 -> +{maxAbs:G3} (outside, red)";
                res.ExportMesh = testMesh;

                var g = new StatusGroup("MeshDeviation (signed + certified Hausdorff)")
                    .Add("min / max signed deviation", $"{MeshCheck.F(dev.Statistics.Min)} / {MeshCheck.F(dev.Statistics.Max)}")
                    .Add("RMS / p95 abs deviation", $"{MeshCheck.F(dev.Statistics.RMS)} / {MeshCheck.F(dev.Statistics.AbsolutePercentile(0.95))}")
                    .Add("certified Hausdorff [lower, upper]", double.IsNaN(dev.HausdorffLowerBound) ? "off" : $"[{MeshCheck.F(dev.HausdorffLowerBound)}, {MeshCheck.F(dev.HausdorffUpperBound)}]")
                    .Add("time", $"{ms} ms");
                res.Groups.Add(g);
                res.OutputHash = $"dev:{dev.Statistics.RMS:G6}:{dev.HausdorffUpperBound:G6}";
                string hText = (p.CertifiedHausdorff && !double.IsNaN(dev.HausdorffUpperBound)) ? $", certified Hausdorff <= {dev.HausdorffUpperBound:G4}" : "";
                res.Headline = $"Deviation RMS={dev.Statistics.RMS:G4}{hText} ({ms} ms)";
                res.HeadlineState = RowState.Good;
                return res;
            }

            // primitive-fit mode
            {
                var fit = new PrimitiveFit3(mesh) {
                    Primitive = p.FitPrimitive,
                    UseRansac = true,
                    InlierDistance = Math.Max(1e-4, p.PerturbAmount) * diag,
                    Seed = 1
                };
                fit.Compute();
                long ms = sw.ElapsedMilliseconds;
                // PrimitiveFit3(DMesh3) skips isolated vertices (GetVtxEdgeCount == 0); mirror that exact indexing
                var vidToIndex = new Dictionary<int, int>();
                int k = 0;
                foreach (int vid in mesh.VertexIndices())
                    if (mesh.GetVtxEdgeCount(vid) > 0)
                        vidToIndex[vid] = k++;

                res.Meshes.Add(RenderMesh.OfVertexColored(mesh, vid => {
                    bool inlier = vidToIndex.TryGetValue(vid, out int idx) && fit.IsInlier != null && idx < fit.IsInlier.Length && fit.IsInlier[idx];
                    return inlier ? (0.13f, 0.72f, 0.38f) : (0.65f, 0.70f, 0.78f);
                }, edges: true));
                res.ColorLegend = "PrimitiveFit3: green = RANSAC inliers, gray = other faces";

                var g = new StatusGroup($"PrimitiveFit3 ({p.FitPrimitive})")
                    .Check("Result == Success", fit.Result == PrimitiveFit3.Results.Success, "Success", fit.Result.ToString())
                    .Add("inliers", $"{fit.InlierCount} / {fit.Points.Length} ({(fit.Points.Length > 0 ? (double)fit.InlierCount / fit.Points.Length : 0):P1})")
                    .Add("RMS / max inlier error", $"{MeshCheck.F(fit.RMSError)} / {MeshCheck.F(fit.MaxError)}")
                    .Add("RANSAC iterations", fit.Iterations.ToString());
                if (fit.Result == PrimitiveFit3.Results.Success) {
                    if (p.FitPrimitive == PrimitiveFit3.Primitives.Sphere)
                        g.Add("fitted sphere", $"radius={MeshCheck.F(fit.SphereRadius)}, center={fit.SphereCenter}");
                    else if (p.FitPrimitive == PrimitiveFit3.Primitives.Cylinder)
                        g.Add("fitted cylinder", $"radius={MeshCheck.F(fit.Cylinder.Radius)}, height={MeshCheck.F(fit.Cylinder.Height)}");
                    else if (p.FitPrimitive == PrimitiveFit3.Primitives.Plane)
                        g.Add("fitted plane normal", fit.Plane.Normal.ToString());
                    else if (p.FitPrimitive == PrimitiveFit3.Primitives.Cone)
                        g.Add("fitted cone angle", $"{fit.Cone.Angle * 180 / Math.PI:F2} deg");
                }
                g.Add("time", $"{ms} ms");
                res.Groups.Add(g);
                res.OutputHash = $"fit:{fit.Result}:{fit.InlierCount}";
                res.Headline = fit.Result == PrimitiveFit3.Results.Success
                    ? $"Fitted {p.FitPrimitive}: {fit.InlierCount}/{fit.Points.Length} inliers, RMS={fit.RMSError:G4} ({ms} ms)"
                    : $"PrimitiveFit3 {p.FitPrimitive}: {fit.Result} ({ms} ms)";
                res.HeadlineState = fit.Result == PrimitiveFit3.Results.Success ? RowState.Good : RowState.Warn;
                return res;
            }
            } catch (Exception e) {
                res.Meshes.Add(RenderMesh.Of(mesh, "#94a3b8", 0.7, edges: true));
                res.Groups.Add(new StatusGroup("Analysis error").Add("exception", e.GetType().Name + ": " + e.Message, RowState.Bad));
                res.Headline = $"Analysis exception: {e.GetType().Name}: {e.Message}";
                res.HeadlineState = RowState.Bad;
                res.OutputHash = "exception";
                return res;
            }
        }
    }
}
