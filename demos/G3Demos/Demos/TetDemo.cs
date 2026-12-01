using System.Diagnostics;
using System.IO;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary>
    /// Volumetric tetrahedral meshing (MeshTetrahedralization) with interior cutaway visualization colored by min dihedral angle,
    /// validity verification (TetMeshQuality.NotValidReason), and Gmsh 4.1 export (TetMeshWriter).
    /// </summary>
    public sealed class TetParams
    {
        public string Shape = "box";          // box | sphere | flange | l-bracket | torus | uploaded
        public double RelativeAlpha = 14;     // coarser default for snappy browser interaction
        public double RelativeOffset = 300;
        public double TargetEdgeRel = 0;      // 0 = auto, else TargetEdgeLength / diagonal
        public double GradingFactor = 0;      // 0 = off, else edge growth rate away from surface
        public double CreaseAngle = 0;        // 0 = off, else CreaseAngleDegrees (e.g. 30)
        public double MaxDeviationRel = 0;    // 0 = off, else MaxSurfaceDeviation / diagonal
        public string SliceAxis = "y";        // none | x | y | z
        public double SliceFraction = 0.55;   // cutaway threshold in [0.1, 1.0]
        public bool ShowSurfaceGhost = true;
    }

    public static class TetDemo
    {
        static DMesh3 MakeInput(TetParams p, UploadedMesh uploaded)
        {
            switch (p.Shape) {
                case "sphere": return Shapes.Sphere(Vector3d.Zero, 0.5, 6);
                case "flange": return ComplexShapes.Flange(16);
                case "l-bracket": return ComplexShapes.LBracket(14);
                case "torus": return Shapes.Torus(0.55, 0.22, 24, 10);
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud:
                    return uploaded.CloneMesh();
                default: return Shapes.Box(Vector3d.Zero, new Vector3d(0.5, 0.35, 0.25), 2);
            }
        }

        public static DemoResult Compute(TetParams p, UploadedMesh uploaded = null)
        {
            var res = new DemoResult { FitKey = "tet:" + p.Shape };
            DMesh3 input = MakeInput(p, uploaded);
            double diag = Math.Max(input.GetBounds().DiagonalLength, 1e-12);
            double inputVol = Shapes.Volume(input);
            res.InputHash = Shapes.Hash(input);

            res.Groups.Add(new StatusGroup("Input")
                .Add("shape", $"{p.Shape} ({input.TriangleCount} tris, volume {MeshCheck.F(inputVol)})"));

            var sw = Stopwatch.StartNew();
            MeshTetrahedralization tet = null;
            bool ok = false;
            string exception = null;
            try {
                tet = new MeshTetrahedralization(input) {
                    RelativeAlpha = p.RelativeAlpha,
                    RelativeOffset = p.RelativeOffset,
                    TargetEdgeLength = p.TargetEdgeRel > 0 ? p.TargetEdgeRel * diag : 0,
                    GradingFactor = p.GradingFactor,
                    CreaseAngleDegrees = p.CreaseAngle,
                    MaxSurfaceDeviation = p.MaxDeviationRel > 0 ? p.MaxDeviationRel * diag : 0
                };
                ok = tet.Compute();
            } catch (Exception e) {
                exception = e.GetType().Name + ": " + e.Message;
            }
            long ms = sw.ElapsedMilliseconds;

            var g = new StatusGroup("MeshTetrahedralization")
                .Check("Compute() returned", ok && exception == null, "true", exception ?? "false");
            if (tet != null) {
                g.Add("Status", tet.Status.ToString(), ok ? RowState.Good : RowState.Bad);
                if (tet.Status == MeshTetrahedralization.TetStatus.WrapFailed)
                    g.Add("WrapStatus", tet.WrapStatus.ToString(), RowState.Bad);
                if (tet.Error != null)
                    g.Add("Error", tet.Error, RowState.Bad);
            }
            g.Add("time", $"{ms} ms");
            res.Groups.Add(g);

            string validErr = null;
            SimpleTetStats stats = null;
            if (tet?.Result != null && tet.Result.Tets.Count > 0) {
                TetMesh3 tm = tet.Result;
                validErr = TetMeshQuality.NotValidReason(tm);
                stats = MeasureStats(tm, out double[] tetMinDih);

                var qg = new StatusGroup("TetMeshQuality (exact checks)")
                    .Check("NotValidReason", validErr == null, "\"\" (valid)", validErr ?? "")
                    .Add("tets / vertices / boundary tris", $"{tm.Tets.Count} / {tm.Vertices.Count} / {tm.BoundaryTriangles.Count}")
                    .Check("degenerate / inverted tets", stats.Degenerate == 0, "0", stats.Degenerate.ToString())
                    .Add("min dihedral angle", $"{stats.MinDihedralMin:F2} deg", stats.MinDihedralMin >= 10 ? RowState.Good : stats.MinDihedralMin >= 5 ? RowState.Warn : RowState.Bad)
                    .Add("max dihedral angle", $"{stats.MaxDihedralMax:F1} deg")
                    .Add("tets with min dihedral < 10 deg", stats.Below10.ToString(), stats.Below10 == 0 ? RowState.Good : RowState.Warn)
                    .Add("total tet volume", MeshCheck.F(stats.TotalVolume));
                res.Groups.Add(qg);

                // Build cutaway solid mesh of exposed tet faces colored by min dihedral angle
                res.Meshes.Add(BuildCutawayMesh(tm, tetMinDih, p.SliceAxis, p.SliceFraction));
                res.ColorLegend = "Tet min dihedral angle: 0 deg (red) -> 30 deg (amber) -> 60+ deg (green)";
                DMesh3 surf = tm.ToSurfaceMesh();
                if (p.ShowSurfaceGhost && p.SliceAxis != "none")
                    res.Meshes.Add(RenderMesh.Of(surf, "#94a3b8", 0.14));

                res.ExportMesh = surf;
                res.ExportCustomName = $"tet-{p.Shape}.msh";
                res.ExportCustomFactory = () => {
                    using var swMsh = new StringWriter();
                    TetMeshMarkers markers = TetMeshMarkers.Compute(tm, input);
                    TetMeshWriter.Write(swMsh, tm, markers, TetMeshWriter.Format.Msh41);
                    return swMsh.ToString();
                };
                res.OutputHash = $"{tm.Vertices.Count}:{tm.Tets.Count}:{stats.TotalVolume:G8}";
            } else {
                res.Meshes.Add(RenderMesh.Of(input, "#94a3b8", 0.5, edges: true));
                res.OutputHash = "none";
            }

            bool bad = !ok || exception != null || tet?.Result == null || validErr != null || (stats != null && stats.Degenerate > 0);
            res.Headline = bad
                ? $"Problem: {exception ?? validErr ?? tet?.Status.ToString() ?? "failed"}"
                : $"Valid tet mesh: {tet.Result.Tets.Count} tets, min dihedral {stats.MinDihedralMin:F1} deg, {ms} ms";
            res.HeadlineState = bad ? RowState.Bad : stats.MinDihedralMin < 10 ? RowState.Warn : RowState.Good;
            return res;
        }

        sealed class SimpleTetStats
        {
            public int Degenerate, Below10;
            public double TotalVolume, MinDihedralMin = 180, MaxDihedralMax = 0;
        }

        static SimpleTetStats MeasureStats(TetMesh3 tm, out double[] minDihedrals)
        {
            var s = new SimpleTetStats();
            minDihedrals = new double[tm.Tets.Count];
            for (int i = 0; i < tm.Tets.Count; ++i) {
                Index4i t = tm.Tets[i];
                Vector3d a = tm.Vertices[t.a], b = tm.Vertices[t.b], c = tm.Vertices[t.c], d = tm.Vertices[t.d];
                if (!TetMeshQuality.Measure(a, b, c, d, out _, out double mn, out double mx)) {
                    s.Degenerate++;
                    minDihedrals[i] = 0;
                    continue;
                }
                minDihedrals[i] = mn;
                s.MinDihedralMin = Math.Min(s.MinDihedralMin, mn);
                s.MaxDihedralMax = Math.Max(s.MaxDihedralMax, mx);
                if (mn < 10) s.Below10++;
                s.TotalVolume += (b - a).Cross(c - a).Dot(d - a) / 6.0;
            }
            return s;
        }

        /// <summary> renders only the exposed facets of tetrahedra on the kept side of the slice plane, colored by min dihedral angle </summary>
        static RenderMesh BuildCutawayMesh(TetMesh3 tm, double[] minDihedrals, string axis, double fraction)
        {
            var box = AxisAlignedBox3d.Empty;
            foreach (var v in tm.Vertices) box.Contain(v);
            double cut = axis switch {
                "x" => box.Min.x + fraction * box.Width,
                "y" => box.Min.y + fraction * box.Height,
                "z" => box.Min.z + fraction * box.Depth,
                _ => double.PositiveInfinity
            };

            var kept = new bool[tm.Tets.Count];
            for (int i = 0; i < tm.Tets.Count; ++i) {
                if (axis == "none") { kept[i] = true; continue; }
                Index4i t = tm.Tets[i];
                Vector3d ctr = (tm.Vertices[t.a] + tm.Vertices[t.b] + tm.Vertices[t.c] + tm.Vertices[t.d]) * 0.25;
                double coord = axis == "x" ? ctr.x : axis == "y" ? ctr.y : ctr.z;
                kept[i] = coord <= cut;
            }

            // Count unordered face keys across kept tets: a face with count == 1 is exposed (outer boundary or cutaway interior)
            var faceCount = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < tm.Tets.Count; ++i) {
                if (!kept[i]) continue;
                Index4i t = tm.Tets[i];
                for (int f = 0; f < 4; ++f) {
                    var key = Sorted3(t[Delaunay3.FacetIndices[f, 0]], t[Delaunay3.FacetIndices[f, 1]], t[Delaunay3.FacetIndices[f, 2]]);
                    faceCount.TryGetValue(key, out int cnt);
                    faceCount[key] = cnt + 1;
                }
            }

            var pos = new List<float>();
            var col = new List<float>();
            var idx = new List<int>();
            int n = 0;
            for (int i = 0; i < tm.Tets.Count; ++i) {
                if (!kept[i]) continue;
                Index4i t = tm.Tets[i];
                var (r, g, b) = ColorMap.Quality(minDihedrals[i] / 60.0);
                for (int f = 0; f < 4; ++f) {
                    int ia = t[Delaunay3.FacetIndices[f, 0]], ib = t[Delaunay3.FacetIndices[f, 1]], ic = t[Delaunay3.FacetIndices[f, 2]];
                    if (faceCount[Sorted3(ia, ib, ic)] != 1) continue;
                    foreach (int vid in new[] { ia, ib, ic }) {
                        Vector3d v = tm.Vertices[vid];
                        pos.Add((float)v.x); pos.Add((float)v.y); pos.Add((float)v.z);
                        col.Add(r); col.Add(g); col.Add(b);
                        idx.Add(n++);
                    }
                }
            }
            return new RenderMesh {
                positions = pos.ToArray(), indices = idx.ToArray(), colors = col.ToArray(),
                color = "#ffffff", opacity = 1, edges = true
            };
        }

        static (int, int, int) Sorted3(int a, int b, int c)
        {
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            return (a, b, c);
        }
    }
}
