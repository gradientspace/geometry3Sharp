using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary>
    /// Terrain engineering &amp; LiDAR point clouds: certified cut/fill slope design (TerrainSlopeDesign with optional UTM LocalFrame),
    /// error-certified DGM-to-TIN simplification (TerrainGridTin), and Cloth Simulation ground filtering (ClothSimulationFilter).
    /// </summary>
    public sealed class TerrainParams
    {
        public string Mode = "slope";           // slope | tin | csf
        public double SlopeRatio = 1.5;         // slope mode: 1 : SlopeRatio
        public double PadElevation = 4.0;       // slope mode: elevation of excavation/fill pad (gives both cut and fill)
        public TerrainSlopeDesign.Directions Direction = TerrainSlopeDesign.Directions.Auto;
        public bool UtmLocalFrame = false;      // slope mode: test at UTM coordinates (632117, 5712043)
        public double TinEpsilon = 0.15;        // tin mode: guaranteed max vertical error
        public double ClothResolution = 2.0;    // csf mode: cloth spacing
        public int Rigidness = 2;               // csf mode: 1..3
    }

    public static class TerrainDemo
    {
        static double TerrainZ(double x, double y)
        {
            double u = x / 40.0, v = y / 40.0;
            return 4.0 + 3.2 * u + 1.8 * (u * u - 0.6 * v * v) + 2.5 * (u * v * (1 - u * u)) + 0.8 * v;
        }

        static DMesh3 BuildTerrainMesh(Vector3d origin, int n = 24)
        {
            var mesh = new DMesh3();
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) {
                    double x = -40.0 + 80.0 * i / n, y = -40.0 + 80.0 * j / n;
                    mesh.AppendVertex(origin + new Vector3d(x, y, TerrainZ(x, y)));
                }
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    int v = j * (n + 1) + i;
                    mesh.AppendTriangle(v, v + 1, v + n + 2);
                    mesh.AppendTriangle(v, v + n + 2, v + n + 1);
                }
            return mesh;
        }

        public static DemoResult Compute(TerrainParams p)
        {
            var res = new DemoResult { FitKey = "terrain:" + p.Mode };
            var sw = Stopwatch.StartNew();

            if (p.Mode == "tin") {
                int nx = 33, ny = 33;
                var z = new double[nx * ny];
                for (int j = 0; j < ny; ++j)
                    for (int i = 0; i < nx; ++i) {
                        double x = -40.0 + 80.0 * i / (nx - 1), y = -40.0 + 80.0 * j / (ny - 1);
                        z[i + nx * j] = TerrainZ(x, y);
                    }
                var grid = new HeightGrid(z, nx, ny, -40, -40, 80.0 / (nx - 1));
                var breakline = new TerrainBreakline(new[] { new Vector2d(-30, -18), new Vector2d(0, 6), new Vector2d(28, 22) });
                var tin = new TerrainGridTin {
                    Grid = grid,
                    Epsilon = p.TinEpsilon,
                    Breaklines = { breakline }
                };
                tin.Compute();
                long ms = sw.ElapsedMilliseconds;

                int rawTris = 2 * (nx - 1) * (ny - 1);
                res.Groups.Add(new StatusGroup("TerrainGridTin (certified DGM-to-TIN)")
                    .Check("Status == Ok", tin.Status == TerrainGridTinStatus.Ok, "Ok", tin.Status.ToString())
                    .Add("grid triangles -> TIN triangles", $"{rawTris} -> {tin.Result?.TriangleCount ?? 0} ({(tin.Result != null ? (double)tin.Result.TriangleCount / rawTris : 0):P1})")
                    .Add("surface error / target Epsilon", $"{MeshCheck.F(tin.SurfaceError)} / {MeshCheck.F(p.TinEpsilon)}", tin.SurfaceError <= p.TinEpsilon ? RowState.Good : RowState.Warn)
                    .Add("refinement rounds / time", $"{tin.Rounds} / {ms} ms"));

                if (tin.Result != null) {
                    res.Meshes.Add(ColorByElevation(tin.Result, Vector3d.Zero, out double zMin, out double zMax));
                    res.ColorLegend = $"Elevation Z: {zMin:F1} m (purple) -> {zMax:F1} m (yellow)";
                    res.ExportMesh = tin.Result;
                }
                res.InputHash = $"tin:{p.TinEpsilon:F3}";
                res.OutputHash = $"{tin.Status}:{tin.Result?.TriangleCount ?? 0}:{tin.SurfaceError:G6}";
                res.Headline = tin.Status == TerrainGridTinStatus.Ok
                    ? $"Certified TIN: {tin.Result.TriangleCount} tris ({(double)tin.Result.TriangleCount / rawTris:P0} of grid), max error {tin.SurfaceError:F3} m, {ms} ms"
                    : $"TerrainGridTin: {tin.Status}";
                res.HeadlineState = tin.Status == TerrainGridTinStatus.Ok ? RowState.Good : RowState.Bad;
                return res;
            }

            if (p.Mode == "csf") {
                var pts = new List<Vector3d>();
                var truthGround = new List<bool>();
                int n = 26;
                for (int j = 0; j <= n; ++j)
                    for (int i = 0; i <= n; ++i) {
                        double x = -30.0 + 60.0 * i / n, y = -30.0 + 60.0 * j / n;
                        double gz = TerrainZ(x, y);
                        bool inBuilding = x >= -12 && x <= -2 && y >= -6 && y <= 6;
                        bool inCanopy = (x - 12) * (x - 12) + (y - 8) * (y - 8) <= 36;
                        if (inBuilding) {
                            pts.Add(new Vector3d(x, y, gz + 7.0));
                            truthGround.Add(false);
                        } else if (inCanopy) {
                            pts.Add(new Vector3d(x, y, gz + 4.5 + 0.1 * ((i * 7 + j * 13) % 11)));
                            truthGround.Add(false);
                        } else {
                            pts.Add(new Vector3d(x, y, gz));
                            truthGround.Add(true);
                        }
                    }

                var csf = new ClothSimulationFilter(pts) {
                    ClothResolution = p.ClothResolution,
                    Rigidness = p.Rigidness,
                    ClassThreshold = 0.6
                };
                bool ok = csf.Compute();
                long ms = sw.ElapsedMilliseconds;

                int tp = 0, fp = 0, fn = 0, tn = 0;
                for (int i = 0; i < pts.Count; ++i) {
                    bool pred = ok && csf.IsGround[i];
                    if (pred && truthGround[i]) tp++;
                    else if (pred && !truthGround[i]) fp++;
                    else if (!pred && truthGround[i]) fn++;
                    else tn++;
                }
                double acc = (double)(tp + tn) / pts.Count;
                res.Groups.Add(new StatusGroup("ClothSimulationFilter (LiDAR ground filter)")
                    .Check("Compute() returned", ok, "true", "false")
                    .Add("points (ground / objects)", $"{tp + fn} / {tn + fp}")
                    .Add("classified ground / non-ground", $"{tp + fp} / {tn + fn}")
                    .Add("accuracy (vs synthetic truth)", $"{acc:P1} (FP={fp}, FN={fn})", acc >= 0.95 ? RowState.Good : RowState.Warn)
                    .Add("iterations / time", $"{csf.Iterations} / {ms} ms"));

                res.Meshes.Add(RenderMesh.PointCloud(pts, "#16a34a", pointSize: 1.6, colorOf: i =>
                    (ok && csf.IsGround[i]) ? (0.12f, 0.68f, 0.34f) : (0.88f, 0.18f, 0.24f)));
                res.ColorLegend = "CSF classification: green = ground, red = building/canopy non-ground";

                if (ok && csf.ClothHeight != null) {
                    int cx = csf.ClothHeight.GetLength(0), cy = csf.ClothHeight.GetLength(1);
                    var cloth = new DMesh3();
                    for (int j = 0; j < cy; ++j)
                        for (int i = 0; i < cx; ++i)
                            cloth.AppendVertex(new Vector3d(csf.ClothOrigin.x + i * p.ClothResolution, csf.ClothOrigin.y + j * p.ClothResolution, csf.ClothHeight[i, j]));
                    for (int j = 0; j < cy - 1; ++j)
                        for (int i = 0; i < cx - 1; ++i) {
                            int v = j * cx + i;
                            cloth.AppendTriangle(v, v + 1, v + cx + 1);
                            cloth.AppendTriangle(v, v + cx + 1, v + cx);
                        }
                    res.Meshes.Add(RenderMesh.Of(cloth, "#94a3b8", 0.22, edges: true));
                    res.ExportMesh = cloth;
                }
                res.InputHash = $"csf:{p.ClothResolution:F1}:{p.Rigidness}";
                res.OutputHash = $"{ok}:{tp}:{fp}:{fn}:{tn}";
                res.Headline = ok
                    ? $"CSF ground filter: {acc:P1} accuracy ({tp + fp} ground, {tn + fn} non-ground), {ms} ms"
                    : "CSF failed";
                res.HeadlineState = ok && acc >= 0.9 ? RowState.Good : RowState.Warn;
                return res;
            }

            {
                Vector3d origin = p.UtmLocalFrame ? new Vector3d(632117.25, 5712043.5, 0) : Vector3d.Zero;
                DMesh3 terrain = BuildTerrainMesh(origin, 22);
                var toe = new List<Vector3d> {
                    origin + new Vector3d(-10, -7, p.PadElevation),
                    origin + new Vector3d(10, -7, p.PadElevation),
                    origin + new Vector3d(10, 7, p.PadElevation),
                    origin + new Vector3d(-10, 7, p.PadElevation)
                };
                var design = new TerrainSlopeDesign {
                    Toes = { SlopeToe.Constant(toe, true, SlopeToe.Sides.Outside, SlopeSpec.Ratio(p.SlopeRatio)) },
                    Terrain = terrain,
                    Tolerance = 0.08,
                    BuildComposite = true,
                    Direction = p.Direction,
                    LocalFrame = p.UtmLocalFrame
                };
                string exception = null;
                try {
                    design.Compute();
                } catch (Exception e) {
                    exception = e.GetType().Name + ": " + e.Message;
                }
                long ms = sw.ElapsedMilliseconds;

                bool ok = exception == null && design.Status == TerrainSlopeDesign.Statuses.Success;
                var g = new StatusGroup("TerrainSlopeDesign (certified embankment / pit)")
                    .Check("Status == Success", ok, "Success", exception ?? $"{design.Status} ({design.StatusKind}): {design.Message}")
                    .Add("cut / fill volume (m^3)", $"{MeshCheck.F(design.CutVolume)} / {MeshCheck.F(design.FillVolume)}")
                    .Add("net volume (cut - fill)", MeshCheck.F(design.CutVolume - design.FillVolume))
                    .Add("UsedMinFeatureSize", MeshCheck.F(design.UsedMinFeatureSize))
                    .Add("UTM LocalFrame", p.UtmLocalFrame ? $"on (origin {design.UsedOrigin.x:F1}, {design.UsedOrigin.y:F1})" : "off")
                    .Add("time", $"{ms} ms");
                res.Groups.Add(g);

                // Shift all displayed geometries consistently to local ~[-40,40]^2 near the origin so float32 WebGL never loses precision:
                // - design.Composite and design.CatchLines are in the design.UsedOrigin frame (offset by origin - usedOrigin3 from local zero)
                // - terrain and toe are always in world frame (offset by origin from local zero)
                Vector3d usedOrigin3 = new Vector3d(design.UsedOrigin.x, design.UsedOrigin.y, 0);
                Vector3d outputShift = origin - usedOrigin3;
                DMesh3 shown = design.Composite ?? terrain;
                Vector3d shownShift = design.Composite != null ? outputShift : origin;
                res.Meshes.Add(ColorByElevation(shown, shownShift, out double zMin, out double zMax));
                res.ColorLegend = $"Terrain elevation Z: {zMin:F1} m (purple) -> {zMax:F1} m (yellow); red = catch lines";
                res.ExportMesh = shown;

                if (design.CatchLines != null) {
                    foreach (var line in design.CatchLines)
                        if (line.Points != null && line.Points.Count >= 2)
                            res.Meshes.Add(RenderMesh.Polyline(line.Points.Select(v => v - outputShift + new Vector3d(0, 0, 0.15)).ToList(), "#e11d48", closed: line.Closed));
                }
                var localToe = toe.Select(v => v - origin + new Vector3d(0, 0, 0.15)).ToList();
                res.Meshes.Add(RenderMesh.Polyline(localToe, "#f59e0b", closed: true));

                res.InputHash = $"slope:{p.SlopeRatio:F2}:{p.PadElevation:F1}:{p.Direction}:{p.UtmLocalFrame}";
                res.OutputHash = $"{design.Status}:{design.CutVolume:G6}:{design.FillVolume:G6}";
                res.Headline = ok
                    ? $"Slope 1:{p.SlopeRatio:F1}: cut={design.CutVolume:F0} m^3, fill={design.FillVolume:F0} m^3, {ms} ms"
                    : $"TerrainSlopeDesign: {exception ?? design.Status.ToString()} ({design.Message})";
                res.HeadlineState = ok ? RowState.Good : RowState.Warn;
                return res;
            }
        }

        static RenderMesh ColorByElevation(DMesh3 m, Vector3d shift, out double zMin, out double zMax)
        {
            zMin = double.MaxValue; zMax = double.MinValue;
            foreach (int vid in m.VertexIndices()) {
                double z = m.GetVertex(vid).z;
                zMin = Math.Min(zMin, z); zMax = Math.Max(zMax, z);
            }
            double span = Math.Max(zMax - zMin, 1e-12);
            DMesh3 local = shift == Vector3d.Zero ? m : new DMesh3(m);
            if (shift != Vector3d.Zero) MeshTransforms.Translate(local, -shift);
            double mn = zMin;
            return RenderMesh.OfVertexColored(local, vid => ColorMap.Viridis((local.GetVertex(vid).z - mn) / span), edges: true);
        }
    }
}
