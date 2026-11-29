using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    /// <summary>
    /// Exact Boolean of procedural or uploaded operands, through SolidBooleanPipeline, ExactMeshBoolean,
    /// ExactMeshImprint, or a lazy N-ary ExactMesh chain.
    /// </summary>
    public sealed class BooleanParams
    {
        public ExactMeshBoolean.Operations Operation = ExactMeshBoolean.Operations.Union;
        public string Engine = "pipeline";   // pipeline | exact | imprint | chain
        public bool UsePipeline => Engine == "pipeline";
        public string ShapeA = "box";        // box | flange | gear | l-bracket | trefoil | uploaded
        public string ShapeB = "box";        // box | sphere | pocket | keyway | uploaded
        public int Resolution = 6;           // edge vertices of the grid box / sphere
        public double Overlap = 0.3;         // coarse: how far B reaches into A along x (0 = touching)
        public int GapSign = 0;              // -1 overlap, 0 exact contact, +1 gap: added to Overlap as sign * 10^-GapExp
        public int GapExp = 6;
        public double RotZDeg = 0;           // rotation of B about z through its contact point
        public int TiltExp = 0;              // 0 = no tilt; else tilt B about x by 10^-TiltExp rad (near-coplanar top faces)
        public int ScaleExp = 0;             // operands scaled by 2^ScaleExp
        public double TargetFraction = 0;    // pipeline reduction (0 = none)
        public int ChainBores = 4;           // chain mode: number of through-bores in the plate
        public bool CheckInclusionExclusion = true;
        public bool CheckScaleInvariance = true;
        public bool ShowInputs = true;
    }

    public static class BooleanDemo
    {
        public static void MakeOperands(BooleanParams p, int scaleExp, out DMesh3 a, out DMesh3 b, out double gap, UploadedMesh uploadedA = null, UploadedMesh uploadedB = null)
        {
            gap = -p.Overlap + p.GapSign * Math.Pow(10, -p.GapExp);
            a = p.ShapeA switch {
                "flange" => ComplexShapes.Flange(Math.Max(12, p.Resolution * 3)),
                "gear" => ComplexShapes.SpurGear(12),
                "l-bracket" => ComplexShapes.LBracket(Math.Max(12, p.Resolution * 2)),
                "trefoil" => ComplexShapes.TrefoilKnot(64, 12),
                "uploaded" when uploadedA != null && uploadedA.IsValid && !uploadedA.IsPointCloud => uploadedA.CloneMesh(),
                _ => Shapes.Box(Vector3d.Zero, new Vector3d(0.5, 0.5, 0.5), p.Resolution)
            };

            double localGap = gap;
            if (p.ShapeB == "uploaded" && uploadedB != null && uploadedB.IsValid && !uploadedB.IsPointCloud) {
                b = uploadedB.CloneMesh();
                // shift uploaded B relative to A's bounds if user uses overlap slider
                AxisAlignedBox3d ba = a.GetBounds(), bb = b.GetBounds();
                if (bb.DiagonalLength > 0 && ba.DiagonalLength > 0) {
                    double targetScale = ba.DiagonalLength / bb.DiagonalLength * 0.7;
                    Vector3d bc = bb.Center;
                    Shapes.Transform(b, v => ba.Center + (v - bc) * targetScale + new Vector3d(localGap * ba.Width, 0, 0));
                }
            } else if (p.ShapeB == "pocket") {
                b = ComplexShapes.FlangePocketCutter();
                MeshTransforms.Translate(b, new Vector3d(gap + 0.3, 0, 0));
            } else if (p.ShapeB == "keyway") {
                b = Shapes.Box(new Vector3d(0.18 + gap + 0.3, 0, 0), new Vector3d(0.12, 0.06, 0.25), Math.Max(2, p.Resolution / 2));
            } else if (p.ShapeB == "sphere") {
                b = Shapes.Sphere(new Vector3d(0.5 + gap + 0.4, 0.15, 0.1), 0.4, p.Resolution + 2);
            } else {
                // B: its -x extreme at x = 0.5 + gap; the box has the same top face z = 0.5 as A (coplanar before the tilt)
                b = Shapes.Box(new Vector3d(0.5 + gap + 0.35, 0.1, 0.2), new Vector3d(0.35, 0.3, 0.3), p.Resolution);
            }

            Vector3d pivot = new Vector3d(0.5 + gap, 0.1, 0.5);
            Quaterniond rz = new Quaterniond(Vector3d.AxisZ, p.RotZDeg);
            double tilt = p.TiltExp > 0 ? Math.Pow(10, -p.TiltExp) * 180 / Math.PI : 0;
            Quaterniond rx = new Quaterniond(Vector3d.AxisX, tilt);
            if (p.RotZDeg != 0 || tilt != 0)
                Shapes.Transform(b, v => pivot + rz * (rx * (v - pivot)));
            if (scaleExp != 0) {
                double s = Math.Pow(2, scaleExp);
                Shapes.Transform(a, v => v * s);
                Shapes.Transform(b, v => v * s);
            }
        }

        sealed class Run
        {
            public DMesh3 Result;
            public bool Ok;
            public string Status, Error;
            public long Ms;
            public SolidBooleanPipeline Pipeline;
            public ExactMeshBoolean Boolean;
            public ExactMeshImprint Imprint;
        }

        static Run RunOp(BooleanParams p, DMesh3 a, DMesh3 b, ExactMeshBoolean.Operations op, string engine)
        {
            var sw = Stopwatch.StartNew();
            var r = new Run();
            if (engine == "imprint") {
                var imp = new ExactMeshImprint { Target = a, Cutter = b, LabelCurves = true };
                r.Ok = imp.Compute();
                r.Result = imp.Result;
                r.Status = imp.Status.ToString();
                r.Error = imp.Error;
                r.Imprint = imp;
            } else if (engine == "pipeline") {
                var pipe = new SolidBooleanPipeline(a, b, op);
                if (p.TargetFraction > 0)
                    pipe.TargetFraction = p.TargetFraction;
                r.Ok = pipe.Compute();
                r.Result = pipe.Result;
                r.Status = pipe.Status.ToString() + (pipe.BooleanStatus != ExactMeshBoolean.BooleanStatus.Success ? " / boolean " + pipe.BooleanStatus : "");
                r.Error = pipe.Error;
                r.Pipeline = pipe;
            } else {
                var eb = new ExactMeshBoolean(a, b, op);
                r.Ok = eb.Compute();
                r.Result = eb.Result;
                r.Status = eb.Status.ToString();
                r.Error = eb.Error;
                r.Boolean = eb;
            }
            r.Ms = sw.ElapsedMilliseconds;
            return r;
        }

        static DemoResult ComputeChain(BooleanParams p)
        {
            var res = new DemoResult { FitKey = "boolean:chain" };
            double s = Math.Pow(2, p.ScaleExp);
            int nBores = Math.Max(1, Math.Min(8, p.ChainBores));
            DMesh3 plate = Shapes.Box(Vector3d.Zero, new Vector3d(0.6, 0.45, 0.12), 2);
            DMesh3 boss = ComplexShapes.PrismZ(0, 0, 0.20, 16, 0.0, 0.24);
            DMesh3 centerHole = ComplexShapes.PrismZ(0, 0, 0.09, 16, -0.3, 0.4);
            var cutters = new List<DMesh3>();
            for (int i = 0; i < nBores; ++i) {
                Vector2d c = Shapes.Circle((double)i / nBores);
                cutters.Add(ComplexShapes.PrismZ(0.38 * c.x, 0.28 * c.y, 0.06, 12, -0.3, 0.3));
            }
            if (p.ScaleExp != 0) {
                Shapes.Transform(plate, v => v * s);
                Shapes.Transform(boss, v => v * s);
                Shapes.Transform(centerHole, v => v * s);
                foreach (var c in cutters) Shapes.Transform(c, v => v * s);
            }
            res.InputHash = Shapes.Hash(plate, boss, centerHole);

            var sw = Stopwatch.StartNew();
            ExactMesh expr = ExactMesh.FromDMesh(plate).Union(ExactMesh.FromDMesh(boss)).Difference(ExactMesh.FromDMesh(centerHole));
            foreach (var c in cutters)
                expr = expr.Difference(ExactMesh.FromDMesh(c));
            ExactMeshBoolean eb = expr.ToBoolean();
            bool ok = eb.Compute();
            long ms = sw.ElapsedMilliseconds;

            res.Groups.Add(new StatusGroup("Lazy ExactMesh Chain (single exact pass)")
                .Add("operands", $"plate + boss - center bore - {nBores} ring bores ({3 + nBores} meshes)")
                .Check("Compute() returned", ok, "true", "false")
                .Add("Status", eb.Status.ToString(), ok ? RowState.Good : RowState.Bad)
                .Add("RoundingClean", eb.RoundingClean.ToString(), eb.RoundingClean ? RowState.Good : RowState.Warn)
                .Add("time", $"{ms} ms"));

            MeshCheck rc = null;
            if (eb.Result != null) {
                rc = MeshCheck.Of(eb.Result);
                res.Groups.Add(rc.ToGroup("Result checks (single rounding)"));
                res.Meshes.Add(RenderMesh.Of(eb.Result, "#3b82f6", 1, s, edges: true));
                res.ExportMesh = eb.Result;
            }
            if (p.ShowInputs) {
                res.Meshes.Add(RenderMesh.Of(plate, "#94a3b8", 0.14, s));
                foreach (var c in cutters)
                    res.Meshes.Add(RenderMesh.Of(c, "#f59e0b", 0.16, s));
            }
            res.OutputHash = eb.Result != null ? Shapes.Hash(eb.Result) : "none";
            bool bad = !ok || rc == null || !rc.Clean;
            res.Headline = bad
                ? $"Chain failed: {eb.Status} {eb.Error} {rc?.NotCleanReasons}"
                : $"Lazy ExactMesh chain ({3 + nBores} solids), clean, {rc.Triangles} triangles in {ms} ms";
            res.HeadlineState = bad ? RowState.Bad : RowState.Good;
            return res;
        }

        /// <summary> exact volume of the boolean for axis-aligned boxes (no rotation, no tilt), else NaN </summary>
        static double ExpectedBoxVolume(BooleanParams p, DMesh3 a, DMesh3 b, ExactMeshBoolean.Operations op)
        {
            if (p.ShapeA != "box" || p.ShapeB != "box" || p.RotZDeg != 0 || p.TiltExp != 0 || p.Engine == "imprint")
                return double.NaN;
            AxisAlignedBox3d ba = a.GetBounds(), bb = b.GetBounds();
            AxisAlignedBox3d i = ba.Intersect(bb);
            double vi = (i.Max.x > i.Min.x && i.Max.y > i.Min.y && i.Max.z > i.Min.z) ? i.Volume : 0;
            double va = ba.Volume, vb = bb.Volume;
            switch (op) {
                case ExactMeshBoolean.Operations.Union: return va + vb - vi;
                case ExactMeshBoolean.Operations.Intersection: return vi;
                default: return va - vi;
            }
        }

        public static DemoResult Compute(BooleanParams p, UploadedMesh uploadedA = null, UploadedMesh uploadedB = null)
        {
            if (p.Engine == "chain")
                return ComputeChain(p);

            var res = new DemoResult { FitKey = $"boolean:{p.ShapeA}:{p.ShapeB}" };
            MakeOperands(p, p.ScaleExp, out DMesh3 a, out DMesh3 b, out double gap, uploadedA, uploadedB);
            double frame = Math.Pow(2, p.ScaleExp);
            res.InputHash = Shapes.Hash(a, b);

            var inputs = new StatusGroup("Inputs")
                .Add("operands", $"A {p.ShapeA} ({a.TriangleCount} tris), B {p.ShapeB} ({b.TriangleCount} tris)")
                .Add("gap along x (unscaled)", MeshCheck.F(gap) + (gap == 0 ? " (exact contact)" : gap > 0 ? " (apart)" : " (overlap)"))
                .Add("scale", $"2^{p.ScaleExp}");
            res.Groups.Add(inputs);

            Run main = RunOp(p, a, b, p.Operation, p.Engine);
            string title = p.Engine switch {
                "imprint" => "ExactMeshImprint (cut B into A)",
                "pipeline" => "SolidBooleanPipeline " + p.Operation,
                _ => "ExactMeshBoolean " + p.Operation
            };
            var op = new StatusGroup(title);
            op.Check("Compute() returned", main.Ok, "true", "false");
            op.Add("Status", main.Status, main.Ok ? RowState.Good : RowState.Bad);
            if (!string.IsNullOrEmpty(main.Error))
                op.Add("Error", main.Error, RowState.Bad);
            op.Add("time", $"{main.Ms} ms");
            if (main.Pipeline != null) {
                SolidBooleanReport rep = main.Pipeline.Report;
                op.Add("Report.Clean / NotCleanReason", rep.Clean ? "true" : "false: " + rep.NotCleanReason, rep.Clean ? RowState.Good : RowState.Bad);
                op.Add("boolean / result triangles", $"{rep.BooleanTriangles} / {rep.ResultTriangles}");
                op.Add("contacts (boolean / result)", $"{rep.ContactsBoolean} / {rep.ContactsResult}");
                op.Add("StopReason", rep.StopReason + (string.IsNullOrEmpty(rep.StopDetail) ? "" : ": " + rep.StopDetail));
                op.Add("rounding volume before / after", $"{MeshCheck.F(rep.RoundingVolumeBefore)} / {MeshCheck.F(rep.RoundingVolumeAfter)}");
                if (rep.RoundingRemoved.Count > 0)
                    op.Add("rounding removed components", rep.RoundingRemoved.Count.ToString(), RowState.Warn);
                if (rep.RemovedThinSolids.Count > 0)
                    op.Add("removed thin solids", rep.RemovedThinSolids.Count.ToString(), RowState.Warn);
                if (rep.Route.Count > 0)
                    op.Add("route", string.Join(" > ", rep.Route.Select(s => s.Name)));
                op.Add("stage ms (check/bool/reduce/final)", $"{rep.InputCheckMilliseconds}/{rep.BooleanMilliseconds}/{rep.ReductionMilliseconds}/{rep.FinalCheckMilliseconds}");
            }
            if (main.Boolean != null) {
                ExactMeshBoolean eb = main.Boolean;
                op.Add("RoundingClean", eb.RoundingClean.ToString(), eb.RoundingClean ? RowState.Good : RowState.Warn);
                op.Add("intersecting pairs / contacts", $"{eb.IntersectingPairs} / {eb.Contacts}");
                if (eb.Rounding != null && eb.Rounding.RemovedComponents > 0)
                    op.Add("rounding removed components", eb.Rounding.RemovedComponents.ToString(), RowState.Warn);
            }
            if (main.Imprint != null) {
                ExactMeshImprint imp = main.Imprint;
                op.Add("curve edges imprinted", (imp.CurveEdges?.Count ?? 0).ToString());
                op.Add("RoundingClean", imp.RoundingClean.ToString(), imp.RoundingClean ? RowState.Good : RowState.Warn);
            }
            res.Groups.Add(op);

            double expected = main.Result != null ? ExpectedBoxVolume(p, a, b, p.Operation) : double.NaN;
            MeshCheck rc = null;
            if (main.Result != null) {
                rc = MeshCheck.Of(main.Result);
                res.Groups.Add(rc.ToGroup("Result checks (MeshRobustRepair.NotCleanReasons)", expected, 1e-12));
                res.ExportMesh = main.Result;
            }

            if (p.CheckInclusionExclusion && p.Engine != "imprint" && main.Result != null) {
                var ie = new StatusGroup("Inclusion-exclusion (same engine, all three operations)");
                double va = Shapes.Volume(a), vb = Shapes.Volume(b);
                var vols = new Dictionary<ExactMeshBoolean.Operations, double>();
                foreach (ExactMeshBoolean.Operations o in new[] { ExactMeshBoolean.Operations.Union, ExactMeshBoolean.Operations.Intersection, ExactMeshBoolean.Operations.Difference }) {
                    Run r = o == p.Operation ? main : RunOp(p, a, b, o, p.Engine);
                    vols[o] = r.Result != null ? Shapes.Volume(r.Result) : double.NaN;
                    ie.Add($"V({o})", (r.Ok ? "" : r.Status + ": ") + MeshCheck.F(vols[o]) + $" ({r.Ms} ms)", r.Ok ? RowState.Info : RowState.Bad);
                }
                double scaleV = Math.Pow(frame, 3);
                double e1 = (vols[ExactMeshBoolean.Operations.Union] + vols[ExactMeshBoolean.Operations.Intersection] - va - vb) / scaleV;
                double e2 = (vols[ExactMeshBoolean.Operations.Difference] - va + vols[ExactMeshBoolean.Operations.Intersection]) / scaleV;
                ie.Add("V(AuB)+V(AnB)-V(A)-V(B)", MeshCheck.F(e1), Math.Abs(e1) < 1e-9 ? RowState.Good : RowState.Bad);
                ie.Add("V(A-B)-V(A)+V(AnB)", MeshCheck.F(e2), Math.Abs(e2) < 1e-9 ? RowState.Good : RowState.Bad);
                res.Groups.Add(ie);
            }

            if (p.CheckScaleInvariance && p.ScaleExp != 0 && main.Result != null) {
                MakeOperands(p, 0, out DMesh3 a0, out DMesh3 b0, out _, uploadedA, uploadedB);
                Run r0 = RunOp(p, a0, b0, p.Operation, p.Engine);
                var si = new StatusGroup("2^k invariance (vs. the unscaled run)");
                bool same = r0.Result != null && r0.Result.TriangleCount == main.Result.TriangleCount && r0.Result.VertexCount == main.Result.VertexCount;
                int differing = 0;
                if (same) {
                    var v0 = r0.Result.VertexIndices().Select(r0.Result.GetVertex).ToArray();
                    var v1 = main.Result.VertexIndices().Select(main.Result.GetVertex).ToArray();
                    for (int i = 0; i < v0.Length; ++i)
                        if (v0[i] * frame != v1[i])
                            differing++;
                }
                si.Add("unscaled", $"{r0.Status}, {r0.Result?.TriangleCount ?? 0} tris");
                si.Check("bit-identical after scaling", same && differing == 0, "yes", same ? $"NO ({differing} vertices differ)" : "NO (different counts)");
                res.Groups.Add(si);
            }

            res.OutputHash = main.Result != null ? Shapes.Hash(main.Result) : "none";
            if (main.Result != null) {
                res.Meshes.Add(RenderMesh.Of(main.Result, "#3b82f6", 1, frame, edges: true));
                if (main.Imprint?.CurveEdges != null && main.Imprint.CurveEdges.Count > 0) {
                    var curveSegs = new List<(Vector3d, Vector3d)>();
                    foreach (int eid in main.Imprint.CurveEdges) {
                        if (!main.Result.IsEdge(eid)) continue;
                        Index2i ev = main.Result.GetEdgeV(eid);
                        curveSegs.Add((main.Result.GetVertex(ev.a), main.Result.GetVertex(ev.b)));
                    }
                    res.Meshes.Add(RenderMesh.Segments(curveSegs, "#e11d48", frame));
                }
            }
            if (p.ShowInputs || main.Result == null) {
                res.Meshes.Add(RenderMesh.Of(a, "#94a3b8", 0.18, frame));
                res.Meshes.Add(RenderMesh.Of(b, "#f59e0b", 0.18, frame));
            }

            if (!main.Ok) {
                res.Headline = $"Refused / failed: {main.Status}. {main.Error}";
                res.HeadlineState = RowState.Bad;
            } else if (rc != null && !rc.Clean) {
                res.Headline = $"Success reported, but the result is not clean: {rc.NotCleanReasons}";
                res.HeadlineState = RowState.Bad;
            } else {
                res.Headline = $"Success, clean result, {main.Result.TriangleCount} triangles in {main.Ms} ms";
                res.HeadlineState = RowState.Good;
            }
            return res;
        }
    }
}
