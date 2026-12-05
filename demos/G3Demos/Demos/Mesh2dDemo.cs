using System.Diagnostics;
using g3;
using g3.Clipper2;

namespace G3Demos.Demos
{
    /// <summary>
    /// 2D Exact Delaunay / Constrained Quality Meshing (QualityMesh2, ConstrainedDelaunayMesh2)
    /// and 2D Polygon Booleans / Offsets via the geometry3Sharp.Clipper2 add-on.
    /// </summary>
    public sealed class Mesh2dParams
    {
        public string Mode = "quality-holes";   // quality-holes | quality-gear | quality-channel | quality-norway | clipper-ops
        public double MinAngle = 25;            // QualityMesh2 min angle (degrees)
        public double MaxArea = 0.25;           // QualityMesh2 max triangle area
        public double OffsetDistance = 0.12;    // clipper-ops: polygon offset setback
        public JoinType JoinType = JoinType.Miter;
    }

    public static class Mesh2dDemo
    {
        public static DemoResult Compute(Mesh2dParams p)
        {
            var res = new DemoResult { FitKey = "mesh2d:" + p.Mode, FitMode = "2d" };
            var sw = Stopwatch.StartNew();

            if (p.Mode == "clipper-ops") {
                var parcel = new GeneralPolygon2d(new Polygon2d(new[] {
                    new Vector2d(-1.5, -1.0), new Vector2d(1.5, -1.0), new Vector2d(1.5, 1.0), new Vector2d(-1.5, 1.0)
                }));
                var b1 = new GeneralPolygon2d(new Polygon2d(new[] {
                    new Vector2d(-0.9, -0.5), new Vector2d(0.2, -0.5), new Vector2d(0.2, 0.55), new Vector2d(-0.9, 0.55)
                }));
                var b2 = new GeneralPolygon2d(new Polygon2d(new[] {
                    new Vector2d(-0.1, -0.25), new Vector2d(0.95, -0.25), new Vector2d(0.95, 0.45), new Vector2d(-0.1, 0.45)
                }));
                var court = new GeneralPolygon2d(new Polygon2d(new[] {
                    new Vector2d(-0.55, -0.15), new Vector2d(-0.20, -0.15), new Vector2d(-0.20, 0.25), new Vector2d(-0.55, 0.25)
                }));

                Clipper2Result footprints = Clipper2Polygons.Difference(new[] { b1, b2 }, new[] { court });
                var opt = new Clipper2Options { JoinType = p.JoinType };
                Clipper2Result setback = Clipper2Polygons.Offset(footprints.Polygons, p.OffsetDistance, opt);
                Clipper2Result freeArea = Clipper2Polygons.Difference(new[] { parcel }, setback.Polygons);
                long ms = sw.ElapsedMilliseconds;

                bool allOk = footprints.Ok && setback.Ok && freeArea.Ok;
                ConstrainedTriangulation2Result tri = null;
                if (allOk && freeArea.Polygons.Count > 0) {
                    var input = PolygonsToMesh2Input(freeArea.Polygons);
                    tri = new ConstrainedDelaunayMesh2().Compute(input);
                }

                var cg = new StatusGroup("Clipper2Polygons (parcel - offset(footprints))")
                    .Check("Union/Diff/Offset succeeded", allOk, "Success", $"footprints:{footprints.Status}, setback:{setback.Status}, diff:{freeArea.Status}")
                    .Add("building polygons / holes", $"{footprints.Polygons.Count} / {footprints.Polygons.Sum(g => g.Holes.Count)}")
                    .Add("free-area polygons / holes", $"{freeArea.Polygons.Count} / {freeArea.Polygons.Sum(g => g.Holes.Count)}")
                    .Add("free area", MeshCheck.F(freeArea.Polygons.Sum(g => g.Area)))
                    .Add("setback / join type", $"{p.OffsetDistance:F3} / {p.JoinType}")
                    .Add("time", $"{ms} ms");
                if (tri != null && tri.Status != Triangulation2Status.Success)
                    cg.Add("fill triangulation", tri.Status.ToString(), RowState.Warn);
                res.Groups.Add(cg);

                if (tri != null && tri.Status == Triangulation2Status.Success && tri.Mesh != null) {
                    DMesh3 fill = tri.Mesh.ToDMesh3();
                    res.Meshes.Add(RenderMesh.Of(fill, "#93c5fd", 0.85, edges: false));
                    res.ExportMesh = fill;
                }
                AddPolygonOutlines(res, new[] { parcel }, "#0f172a", 0.005);
                AddPolygonOutlines(res, footprints.Polygons, "#f59e0b", 0.01);
                AddPolygonOutlines(res, setback.Polygons, "#e11d48", 0.015);

                res.InputHash = $"clipper:{p.OffsetDistance:F3}:{p.JoinType}";
                res.OutputHash = $"{freeArea.Status}:{freeArea.Polygons.Count}:{freeArea.Polygons.Sum(g => g.Area):G6}";
                res.Headline = $"Clipper2 {freeArea.Status}: {freeArea.Polygons.Count} free region(s), area={freeArea.Polygons.Sum(g => g.Area):G5}, {ms} ms";
                res.HeadlineState = allOk ? RowState.Good : RowState.Bad;
                return res;
            }

            ConstrainedMesh2Input meshIn = Build2dDomain(p.Mode, out List<(Vector3d, Vector3d)> constraintSegs, out string desc);
            var qm = new QualityMesh2 { MinAngle = p.MinAngle, MaxArea = p.MaxArea };
            ConstrainedTriangulation2Result qr = qm.Compute(meshIn);
            long qms = sw.ElapsedMilliseconds;

            double minAngleFound = double.NaN;
            int tris = 0, verts = 0, inputAngleExempted = 0, unexplainedBelow = 0;
            DMesh3 m3 = null;
            if (qr.Status == Triangulation2Status.Success && qr.Mesh != null) {
                m3 = qr.Mesh.ToDMesh3(labelsAsGroups: true);
                tris = m3.TriangleCount;
                verts = m3.VertexCount;
                inputAngleExempted = qr.Mesh.InputAngleExemptedTriangles.Count;
                unexplainedBelow = Math.Max(0, qr.Mesh.BadTriangles.Count - inputAngleExempted);
                minAngleFound = 180;
                foreach (int tid in m3.TriangleIndices()) {
                    Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                    m3.GetTriVertices(tid, ref a, ref b, ref c);
                    minAngleFound = Math.Min(minAngleFound, MinTriAngleDeg(a, b, c));
                }
                res.Meshes.Add(RenderMesh.OfFaceColored(m3, tid => {
                    Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                    m3.GetTriVertices(tid, ref a, ref b, ref c);
                    double ang = MinTriAngleDeg(a, b, c);
                    return ColorMap.Quality(ang / 55.0);
                }, edges: true));
                res.ColorLegend = "2D triangle min angle: 0 deg (red) -> 27 deg (amber) -> 55+ deg (green)";
                res.ExportMesh = m3;
            }
            if (constraintSegs.Count > 0)
                res.Meshes.Add(RenderMesh.Segments(constraintSegs, "#e11d48"));

            RowState angleState = qr.Status != Triangulation2Status.Success ? RowState.Bad
                : double.IsNaN(minAngleFound) || minAngleFound >= p.MinAngle - 0.5 ? RowState.Good
                : qr.Mesh.SteinerLimitReached || unexplainedBelow > 0 ? RowState.Bad : RowState.Warn;
            res.Groups.Add(new StatusGroup($"QualityMesh2 ({desc})")
                .Check("Status == Success", qr.Status == Triangulation2Status.Success, "Success", qr.Status.ToString())
                .Add("triangles / vertices", $"{tris} / {verts}")
                .Add("Steiner points inserted", Math.Max(0, verts - meshIn.Points.Count).ToString())
                .Add("min triangle angle",
                    double.IsNaN(minAngleFound) ? "-" : $"{minAngleFound:F2} deg (target >= {p.MinAngle:F0})",
                    angleState)
                .Add("below-target triangles",
                    qr.Mesh == null ? "-" : $"{qr.Mesh.BadTriangles.Count} below; {inputAngleExempted} input-angle exempted",
                    qr.Mesh == null ? RowState.Bad : qr.Mesh.BadTriangles.Count == inputAngleExempted && !qr.Mesh.SteinerLimitReached ? RowState.Good : RowState.Warn)
                .Add("time", $"{qms} ms"));

            res.InputHash = $"m2d:{p.Mode}:{p.MinAngle:F1}:{p.MaxArea:F3}";
            res.OutputHash = $"{qr.Status}:{tris}:{verts}:{(double.IsNaN(minAngleFound) ? "none" : minAngleFound.ToString("F2"))}";
            res.Headline = qr.Status == Triangulation2Status.Success
                ? $"QualityMesh2: {tris} tris, {verts} verts, min angle {minAngleFound:F1} deg, {qms} ms"
                : $"QualityMesh2 failed: {qr.Status}";
            res.HeadlineState = qr.Status == Triangulation2Status.Success ? angleState : RowState.Bad;
            return res;
        }

        static ConstrainedMesh2Input Build2dDomain(string mode, out List<(Vector3d, Vector3d)> segs, out string desc)
        {
            var inp = new ConstrainedMesh2Input();
            segs = new List<(Vector3d, Vector3d)>();
            if (mode == "quality-norway") {
                desc = "Natural Earth northern Norway island coastline";
                Vector2d[] coast = NorwayCoast.Outline();
                var ring = new List<int>(coast.Length);
                foreach (Vector2d point in coast) {
                    ring.Add(inp.Points.Count);
                    inp.Points.Add(point);
                }
                inp.Rings.Add(new Mesh2Ring(ring.ToArray()));
                AddRingSegments(inp.Points, ring, segs);
                return inp;
            }
            if (mode == "quality-gear") {
                desc = "10-tooth gear profile with bore";
                int teeth = 10;
                var outer = new List<int>();
                for (int i = 0; i < teeth; ++i) {
                    double u0 = (double)i / teeth, du = 1.0 / teeth;
                    Vector2d[] ring = {
                        Shapes.Circle(u0) * 1.15,
                        Shapes.Circle(u0 + 0.18 * du) * 1.48,
                        Shapes.Circle(u0 + 0.42 * du) * 1.48,
                        Shapes.Circle(u0 + 0.60 * du) * 1.15
                    };
                    foreach (var pt in ring) { outer.Add(inp.Points.Count); inp.Points.Add(pt); }
                }
                var inner = new List<int>();
                for (int i = 0; i < 16; ++i) {
                    inner.Add(inp.Points.Count);
                    inp.Points.Add(Shapes.Circle((double)i / 16) * 0.45);
                }
                inp.Rings.Add(new Mesh2Ring(outer.ToArray()));
                inp.Rings.Add(new Mesh2Ring(inner.ToArray(), hole: true));
                AddRingSegments(inp.Points, outer, segs);
                AddRingSegments(inp.Points, inner, segs);
                return inp;
            }
            if (mode == "quality-channel") {
                desc = "L-plate with narrow slot & divider";
                var outerPts = new[] {
                    new Vector2d(0, 0), new Vector2d(3.0, 0), new Vector2d(3.0, 1.0),
                    new Vector2d(1.1, 1.0), new Vector2d(1.1, 2.6), new Vector2d(0, 2.6)
                };
                var outer = new List<int>();
                foreach (var pt in outerPts) { outer.Add(inp.Points.Count); inp.Points.Add(pt); }
                var slotPts = new[] {
                    new Vector2d(1.4, 0.35), new Vector2d(2.6, 0.35), new Vector2d(2.6, 0.52), new Vector2d(1.4, 0.52)
                };
                var hole = new List<int>();
                foreach (var pt in slotPts) { hole.Add(inp.Points.Count); inp.Points.Add(pt); }
                int s0 = inp.Points.Count; inp.Points.Add(new Vector2d(0, 1.0));
                inp.Rings.Add(new Mesh2Ring(outer.ToArray()));
                inp.Rings.Add(new Mesh2Ring(hole.ToArray(), hole: true));
                inp.Segments.Add(new Mesh2Segment(s0, 3, marker: 1));
                AddRingSegments(inp.Points, outer, segs);
                AddRingSegments(inp.Points, hole, segs);
                segs.Add((new Vector3d(inp.Points[s0].x, inp.Points[s0].y, 0.005), new Vector3d(inp.Points[3].x, inp.Points[3].y, 0.005)));
                return inp;
            }
            desc = "plate with 3 holes & graded regions";
            var box = new[] { new Vector2d(0, 0), new Vector2d(4, 0), new Vector2d(4, 2.4), new Vector2d(0, 2.4) };
            var boxIdx = new List<int>();
            foreach (var pt in box) { boxIdx.Add(inp.Points.Count); inp.Points.Add(pt); }
            inp.Rings.Add(new Mesh2Ring(boxIdx.ToArray()));
            AddRingSegments(inp.Points, boxIdx, segs);

            var h1 = new List<int>();
            for (int i = 0; i < 12; ++i) { h1.Add(inp.Points.Count); inp.Points.Add(new Vector2d(1.1, 1.2) + Shapes.Circle((double)i / 12) * 0.42); }
            inp.Rings.Add(new Mesh2Ring(h1.ToArray(), hole: true));
            AddRingSegments(inp.Points, h1, segs);

            var h2Pts = new[] { new Vector2d(2.3, 0.5), new Vector2d(2.9, 0.5), new Vector2d(2.9, 1.05), new Vector2d(2.3, 1.05) };
            var h2 = new List<int>();
            foreach (var pt in h2Pts) { h2.Add(inp.Points.Count); inp.Points.Add(pt); }
            inp.Rings.Add(new Mesh2Ring(h2.ToArray(), hole: true));
            AddRingSegments(inp.Points, h2, segs);

            var h3 = new List<int>();
            for (int i = 0; i < 10; ++i) { h3.Add(inp.Points.Count); inp.Points.Add(new Vector2d(3.2, 1.7) + Shapes.Circle((double)i / 10) * 0.28); }
            inp.Rings.Add(new Mesh2Ring(h3.ToArray(), hole: true));
            AddRingSegments(inp.Points, h3, segs);

            int d0 = inp.Points.Count; inp.Points.Add(new Vector2d(2.0, 0));
            int d1 = inp.Points.Count; inp.Points.Add(new Vector2d(2.0, 2.4));
            inp.Segments.Add(new Mesh2Segment(d0, d1, marker: 2));
            segs.Add((new Vector3d(2.0, 0, 0.005), new Vector3d(2.0, 2.4, 0.005)));
            return inp;
        }

        static void AddRingSegments(IList<Vector2d> pts, IList<int> ring, List<(Vector3d, Vector3d)> segs)
        {
            for (int i = 0; i < ring.Count; ++i) {
                Vector2d a = pts[ring[i]], b = pts[ring[(i + 1) % ring.Count]];
                segs.Add((new Vector3d(a.x, a.y, 0.005), new Vector3d(b.x, b.y, 0.005)));
            }
        }

        static ConstrainedMesh2Input PolygonsToMesh2Input(IList<GeneralPolygon2d> polys)
        {
            var inp = new ConstrainedMesh2Input();
            foreach (var gp in polys) {
                var outer = new List<int>();
                foreach (var v in gp.Outer.Vertices) { outer.Add(inp.Points.Count); inp.Points.Add(v); }
                if (outer.Count >= 3) inp.Rings.Add(new Mesh2Ring(outer.ToArray()));
                foreach (var h in gp.Holes) {
                    var hole = new List<int>();
                    foreach (var v in h.Vertices) { hole.Add(inp.Points.Count); inp.Points.Add(v); }
                    if (hole.Count >= 3) inp.Rings.Add(new Mesh2Ring(hole.ToArray(), hole: true));
                }
            }
            return inp;
        }

        static void AddPolygonOutlines(DemoResult res, IList<GeneralPolygon2d> polys, string color, double z)
        {
            var segs = new List<(Vector3d, Vector3d)>();
            foreach (var gp in polys) {
                AddPolySegs(gp.Outer, segs, z);
                foreach (var h in gp.Holes) AddPolySegs(h, segs, z);
            }
            if (segs.Count > 0)
                res.Meshes.Add(RenderMesh.Segments(segs, color));
        }

        static void AddPolySegs(Polygon2d poly, List<(Vector3d, Vector3d)> segs, double z)
        {
            int n = poly.VertexCount;
            for (int i = 0; i < n; ++i) {
                Vector2d a = poly[i], b = poly[(i + 1) % n];
                segs.Add((new Vector3d(a.x, a.y, z), new Vector3d(b.x, b.y, z)));
            }
        }

        static double MinTriAngleDeg(Vector3d a, Vector3d b, Vector3d c)
        {
            double ang(Vector3d u, Vector3d v) {
                double lu = u.Length, lv = v.Length;
                return (lu > 0 && lv > 0) ? Vector3d.AngleD(u / lu, v / lv) : 0;
            }
            return Math.Min(ang(b - a, c - a), Math.Min(ang(a - b, c - b), ang(a - c, b - c)));
        }
    }
}
