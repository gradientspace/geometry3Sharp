using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary>
    /// Contouring, offsets, TPMS lattices (box or arbitrary domain mesh), AdaptiveDualContouring on CSG implicits,
    /// and multi-slice branching ContourLoftStack.
    /// </summary>
    public sealed class ContourParams
    {
        public string Mode = "tpms";            // tpms | offset | dc-box | dc-sphere | mc-sphere | adc-csg | loft-stack
        // TpmsLattice
        public TpmsType Type = TpmsType.Gyroid;
        public TpmsStyle Style = TpmsStyle.Sheet;
        public string TpmsDomain = "box";       // box | sphere | torus | flange | uploaded
        public int Cells = 2;                   // periods per box side
        public int Divisions = 16;
        public double VolumeFraction = 0.3;
        public bool Enclosure = false;
        public bool TwoLevelSheet = false;
        // MeshOffset
        public string OffsetShape = "box";      // box | l-bracket | flange | torus | uploaded
        public double Distance = 0.1;           // offset distance (negative: inset)
        public double RelativeCellSize = 0.25;
        public double RotateDeg = 0;            // rotation about z
        // contouring
        public double CellSize = 0.1;
        public double ShiftExp = 0;             // 0: grid aligned; else the field moved by 10^-k
        public double AdaptiveTolerance = 0.25; // AdaptiveDualContouring QEF tolerance (in finest cells)
        public int LoftSides = 20;              // ContourLoftStack ring resolution
        public int ScaleExp = 0;
        public bool CheckScaleInvariance = false;
    }

    public static class ContourDemo
    {
        const double A = 0.5, B = 0.35, C = 0.25;

        sealed class BoxSdf : BoundedImplicitFunction3d
        {
            public Vector3d H, O; public double S;
            public AxisAlignedBox3d Bounds() { return new AxisAlignedBox3d(O, (H.MaxAbs + 0.3) * S); }
            public double Value(ref Vector3d p)
            {
                double dx = Math.Abs(p.x - O.x) - H.x * S, dy = Math.Abs(p.y - O.y) - H.y * S, dz = Math.Abs(p.z - O.z) - H.z * S;
                double outside = new Vector3d(Math.Max(dx, 0), Math.Max(dy, 0), Math.Max(dz, 0)).Length;
                return outside + Math.Min(Math.Max(dx, Math.Max(dy, dz)), 0);
            }
        }

        /// <summary> CSG implicit: box intersected with sphere, minus 3 orthogonal cylinders (sharp edges + smooth curved faces) </summary>
        sealed class CsgDrilledSphereSdf : BoundedImplicitFunction3d
        {
            public double S;
            public AxisAlignedBox3d Bounds() => new AxisAlignedBox3d(Vector3d.Zero, 0.75 * S);
            public double Value(ref Vector3d p)
            {
                double x = p.x / S, y = p.y / S, z = p.z / S;
                double box = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) - 0.48;
                double sph = Math.Sqrt(x * x + y * y + z * z) - 0.60;
                double body = Math.Max(box, sph);
                double cx = Math.Sqrt(y * y + z * z) - 0.24;
                double cy = Math.Sqrt(x * x + z * z) - 0.24;
                double cz = Math.Sqrt(x * x + y * y) - 0.24;
                double holes = Math.Min(cx, Math.Min(cy, cz));
                return Math.Max(body, -holes) * S;
            }
        }

        sealed class Run
        {
            public DMesh3 Mesh;
            public bool Ok;
            public string Status = "", Error = "";
            public long Ms;
            public StatusGroup Group;
            public double Expected = double.NaN, Tolerance = 1e-9;
            public string Exception;
        }

        static List<Vector3d> RingZ(double cx, double cy, double z, double r, int n, double s)
        {
            var pts = new List<Vector3d>(n);
            for (int i = 0; i < n; ++i) {
                Vector2d c = Shapes.Circle((double)i / n);
                pts.Add(new Vector3d((cx + r * c.x) * s, (cy + r * c.y) * s, z * s));
            }
            return pts;
        }

        static Run Execute(ContourParams p, int scaleExp, UploadedMesh uploaded)
        {
            double s = Math.Pow(2, scaleExp);
            var r = new Run();
            var sw = Stopwatch.StartNew();
            try {
                switch (p.Mode) {
                    case "offset": {
                        DMesh3 src = p.OffsetShape switch {
                            "l-bracket" => ComplexShapes.LBracket(16),
                            "flange" => ComplexShapes.Flange(16),
                            "torus" => Shapes.Torus(0.45, 0.16, 24, 12),
                            "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud => uploaded.CloneMesh(),
                            _ => Shapes.Box(Vector3d.Zero, new Vector3d(A, B, C), 2)
                        };
                        if (p.RotateDeg != 0) {
                            Vector2d c = Shapes.Circle(p.RotateDeg / 360);
                            Shapes.Transform(src, v => new Vector3d(v.x * c.x - v.y * c.y, v.x * c.y + v.y * c.x, v.z));
                        }
                        Shapes.Transform(src, v => v * s);
                        var op = new MeshOffset(src, p.Distance * s) { RelativeCellSize = p.RelativeCellSize };
                        r.Ok = op.Compute();
                        r.Mesh = op.Result; r.Status = op.ResultStatus.ToString();
                        if (p.OffsetShape == "box") {
                            double d = p.Distance, a = 2 * A, b = 2 * B, cc = 2 * C;
                            r.Expected = (d >= 0
                                ? a * b * cc + 2 * (a * b + b * cc + a * cc) * d + Math.PI * (a + b + cc) * d * d + 4.0 / 3 * Math.PI * d * d * d
                                : Math.Max(0, a + 2 * d) * Math.Max(0, b + 2 * d) * Math.Max(0, cc + 2 * d)) * s * s * s;
                            r.Tolerance = d >= 0 ? 0.02 : 1e-9;
                        }
                        r.Group = new StatusGroup($"MeshOffset ({p.OffsetShape})")
                            .Add("Status", op.ResultStatus.ToString(), r.Ok ? RowState.Good : RowState.Bad)
                            .Add("UsedCellSize", MeshCheck.F(op.UsedCellSize))
                            .Add("BandCertified / BandDeviation", $"{op.BandCertified} / {MeshCheck.F(op.BandDeviation)}", op.BandCertified ? RowState.Good : RowState.Warn)
                            .Add("UncertifiedTriangles", op.UncertifiedTriangles.ToString(), op.UncertifiedTriangles > 0 ? RowState.Warn : RowState.Info)
                            .Check("SelfIntersectionFree", op.SelfIntersectionFree)
                            .Add("NonManifoldTriangles", op.NonManifoldTriangles.ToString(), op.NonManifoldTriangles > 0 ? RowState.Bad : RowState.Info);
                        break;
                    }
                    case "adc-csg": {
                        var f = new CsgDrilledSphereSdf { S = s };
                        AxisAlignedBox3d bounds = f.Bounds();
                        bounds.Expand(2 * p.CellSize * s);
                        var adc = new AdaptiveDualContouring {
                            Implicit = f,
                            Bounds = bounds,
                            CellSize = p.CellSize * s,
                            InsideIsLess = true,
                            Tolerance = p.AdaptiveTolerance
                        };
                        adc.Generate();
                        r.Mesh = adc.Mesh;
                        r.Ok = adc.Mesh != null && adc.Mesh.TriangleCount > 0 && adc.NonManifoldTriangles == 0;
                        r.Status = r.Ok ? "generated" : "empty or non-manifold";
                        double ratio = adc.UniformTriangles > 0 && adc.Mesh != null ? (double)adc.Mesh.TriangleCount / adc.UniformTriangles : 1.0;
                        r.Group = new StatusGroup("AdaptiveDualContouring (CSG drilled sphere)")
                            .Add("uniform -> adaptive tris", $"{adc.UniformTriangles} -> {adc.Mesh?.TriangleCount ?? 0} ({ratio:P1})")
                            .Add("clusters / merged vertices", $"{adc.Clusters} / {adc.MergedVertices}")
                            .Check("SelfIntersectionFree", adc.SelfIntersectionFree)
                            .Add("NonManifoldTriangles / CheckRounds", $"{adc.NonManifoldTriangles} / {adc.CheckRounds}");
                        break;
                    }
                    case "loft-stack": {
                        int n = Math.Max(8, p.LoftSides);
                        var slice0 = new List<IList<Vector3d>> { RingZ(0, 0, -0.5, 0.45, n, s) };
                        var slice1 = new List<IList<Vector3d>> {
                            RingZ(-0.24, 0, 0.0, 0.20, n, s),
                            RingZ(0.24, 0, 0.0, 0.20, n, s)
                        };
                        var slice2 = new List<IList<Vector3d>> {
                            RingZ(-0.30, 0.06, 0.5, 0.14, n, s),
                            RingZ(0.30, -0.06, 0.5, 0.14, n, s)
                        };
                        var stack = new ContourLoftStack {
                            CapEnds = true,
                            LoweredSaddle = true,
                            CheckSelfIntersections = true
                        };
                        ContourLoftStackResult lr = stack.Compute(new List<IList<IList<Vector3d>>> { slice0, slice1, slice2 });
                        r.Mesh = lr.Mesh;
                        r.Ok = lr.Status == ContourLoftStackStatus.Success && lr.Mesh != null;
                        r.Status = lr.Status.ToString();
                        r.Error = lr.Reason ?? "";
                        r.Group = new StatusGroup("ContourLoftStack (1-to-2 branching Y-junction)")
                            .Add("Status", lr.Status.ToString(), r.Ok ? RowState.Good : RowState.Bad)
                            .Add("slices / contours", "3 slices (1 -> 2 -> 2 rings)");
                        break;
                    }
                    case "dc-box":
                    case "dc-sphere":
                    case "mc-sphere": {
                        double shift = p.ShiftExp > 0 ? Math.Pow(10, -p.ShiftExp) : 0;
                        Vector3d o = new Vector3d(shift, shift * 0.5, shift * 0.25) * s;
                        BoundedImplicitFunction3d f = p.Mode == "dc-box"
                            ? new BoxSdf { H = new Vector3d(A, B, C), O = o, S = s }
                            : new ImplicitSphere3d { Origin = o, Radius = 0.5 * s };
                        AxisAlignedBox3d bounds = f.Bounds();
                        bounds.Expand(2 * p.CellSize * s);
                        if (p.Mode == "mc-sphere") {
                            var mc = new MarchingCubes { Implicit = f, Bounds = bounds, CubeSize = p.CellSize * s, RootMode = MarchingCubes.RootfindingModes.Bisection };
                            mc.Generate();
                            r.Mesh = mc.Mesh; r.Ok = mc.Mesh != null && mc.Mesh.TriangleCount > 0; r.Status = r.Ok ? "generated" : "empty";
                            r.Group = new StatusGroup("MarchingCubes").Add("cells", mc.CellDimensions.ToString());
                        } else {
                            var dc = new DualContouring { Implicit = f, Bounds = bounds, CellSize = p.CellSize * s, InsideIsLess = true, ExactHermite = true };
                            dc.Generate();
                            r.Mesh = dc.Mesh; r.Ok = dc.Mesh != null && dc.Mesh.TriangleCount > 0 && dc.NonManifoldTriangles == 0; r.Status = r.Ok ? "generated" : "empty or non-manifold";
                            r.Group = new StatusGroup("DualContouring")
                                .Add("NonManifoldTriangles", dc.NonManifoldTriangles.ToString(), dc.NonManifoldTriangles > 0 ? RowState.Bad : RowState.Info)
                                .Add("TransitionErrors", dc.TransitionErrors.ToString(), dc.TransitionErrors > 0 ? RowState.Bad : RowState.Info);
                        }
                        r.Expected = (p.Mode == "dc-box" ? 8 * A * B * C : 4.0 / 3 * Math.PI * 0.125) * s * s * s;
                        r.Tolerance = p.Mode == "dc-box" ? 1e-9 : 0.02;
                        break;
                    }
                    default: {
                        DMesh3 domainMesh = p.TpmsDomain switch {
                            "sphere" => Shapes.Sphere(Vector3d.Zero, 1.0, 10),
                            "torus" => Shapes.Torus(0.75, 0.32, 28, 12),
                            "flange" => ComplexShapes.Flange(16),
                            "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud => uploaded.CloneMesh(),
                            _ => null
                        };
                        if (domainMesh != null && scaleExp != 0)
                            Shapes.Transform(domainMesh, v => v * s);

                        double L = domainMesh != null
                            ? domainMesh.GetBounds().MaxDim / Math.Max(1, p.Cells)
                            : 2.0 / p.Cells * s;
                        bool canEnclose = p.Enclosure && domainMesh == null && !p.TwoLevelSheet;
                        var t = new TpmsLattice {
                            Type = p.Type,
                            Style = p.Style,
                            CellSize = L,
                            Divisions = p.Divisions,
                            VolumeFraction = p.VolumeFraction,
                            Box = new AxisAlignedBox3d(Vector3d.Zero, s),
                            DomainMesh = domainMesh,
                            Enclosure = canEnclose,
                            TwoLevelSheet = p.TwoLevelSheet && p.Style == TpmsStyle.Sheet
                        };
                        t.Compute();
                        r.Mesh = t.Mesh; r.Ok = t.Status == TpmsStatus.Ok; r.Status = t.Status.ToString(); r.Error = t.Message;
                        double domainVolume = domainMesh != null ? Shapes.Volume(domainMesh) : 8 * s * s * s;
                        r.Expected = t.RealizedVolumeFraction * domainVolume;
                        r.Tolerance = domainMesh != null ? 0.12 : 0.05;
                        r.Group = new StatusGroup($"TpmsLattice ({p.TpmsDomain})")
                            .Add("Status / Message", t.Status + (string.IsNullOrEmpty(t.Message) ? "" : ": " + t.Message), r.Ok ? RowState.Good : RowState.Bad)
                            .Add("VolumeFraction requested / realized", $"{MeshCheck.F(p.VolumeFraction)} / {MeshCheck.F(t.RealizedVolumeFraction)}")
                            .Add("measured fraction (volume / domain)", r.Mesh != null && domainVolume > 0 ? MeshCheck.F(Shapes.Volume(r.Mesh) / domainVolume) : "-")
                            .Add("MeanWallThickness", MeshCheck.F(t.MeanWallThickness))
                            .Add("TwoLevelSheet / Enclosure", $"{t.TwoLevelSheet} / {t.Enclosure}")
                            .Add("NotCleanReason / SelfIntersectionsFound", $"\"{t.NotCleanReason}\" / {t.SelfIntersectionsFound}", t.NotCleanReason == "" ? RowState.Good : RowState.Bad)
                            .Add("cells evaluated / grid shifts", $"{t.CellsEvaluated} / {t.GridShiftsUsed}");
                        break;
                    }
                }
            } catch (Exception e) {
                r.Exception = e.GetType().Name + ": " + e.Message;
            }
            r.Ms = sw.ElapsedMilliseconds;
            return r;
        }

        public static DemoResult Compute(ContourParams p, UploadedMesh uploaded = null)
        {
            var res = new DemoResult { FitKey = $"contour:{p.Mode}:{p.TpmsDomain}:{p.OffsetShape}" };
            res.InputHash = (p.TpmsDomain == "box" && p.OffsetShape == "box")
                ? $"{p.Mode}/{p.Type}/{p.Style}"
                : $"{p.Mode}/{p.Type}/{p.Style}/{p.TpmsDomain}/{p.OffsetShape}";
            Run run = Execute(p, p.ScaleExp, uploaded);
            double frame = Math.Pow(2, p.ScaleExp);
            StatusGroup g = run.Group ?? new StatusGroup(p.Mode);
            g.Check("succeeded", run.Ok, "yes", "NO");
            if (!string.IsNullOrEmpty(run.Error)) g.Add("Error", run.Error, RowState.Bad);
            if (run.Exception != null) g.Add("exception", run.Exception, RowState.Bad);
            g.Add("time", $"{run.Ms} ms");
            res.Groups.Add(g);

            MeshCheck rc = null;
            if (run.Mesh != null && run.Mesh.TriangleCount > 0) {
                rc = MeshCheck.Of(run.Mesh);
                res.Groups.Add(rc.ToGroup("Result checks", run.Expected, run.Tolerance));
                res.ExportMesh = run.Mesh;
            }
            if (p.CheckScaleInvariance && p.ScaleExp != 0 && run.Mesh != null) {
                Run r0 = Execute(p, 0, uploaded);
                bool same = r0.Mesh != null && r0.Mesh.VertexCount == run.Mesh.VertexCount && r0.Mesh.TriangleCount == run.Mesh.TriangleCount;
                int diff = 0;
                if (same) {
                    var a = r0.Mesh.VertexIndices().Select(r0.Mesh.GetVertex).ToArray();
                    var b = run.Mesh.VertexIndices().Select(run.Mesh.GetVertex).ToArray();
                    for (int i = 0; i < a.Length; ++i) if (a[i] * frame != b[i]) diff++;
                }
                var si = new StatusGroup("2^k invariance (vs. the unscaled run)");
                si.Add("unscaled", $"{r0.Status}, {r0.Mesh?.TriangleCount ?? 0} tris");
                si.Check("bit-identical after scaling", same && diff == 0, "yes", same ? $"NO ({diff} vertices differ)" : "NO (different counts)");
                res.Groups.Add(si);
            }
            res.OutputHash = run.Mesh != null ? Shapes.Hash(run.Mesh) : "none";
            if (run.Mesh != null)
                res.Meshes.Add(RenderMesh.Of(run.Mesh, "#0ea5e9", 1, frame, edges: true));

            double rel = rc != null && !double.IsNaN(run.Expected) ? Math.Abs(rc.Volume - run.Expected) / Math.Abs(run.Expected) : double.NaN;
            bool bad = !run.Ok || run.Exception != null || rc == null || !rc.Clean;
            if (bad)
                res.Headline = $"Problem: {run.Status} {run.Error} {run.Exception} {(rc != null && !rc.Clean ? "not clean: " + rc.NotCleanReasons : "")}".Trim();
            else
                res.Headline = $"{run.Status}: {rc.Triangles} triangles{(double.IsNaN(rel) ? "" : $", volume within {rel:P3} of the reference")}, {run.Ms} ms";
            res.HeadlineState = bad ? RowState.Bad : rel > run.Tolerance ? RowState.Warn : RowState.Good;
            return res;
        }
    }
}
