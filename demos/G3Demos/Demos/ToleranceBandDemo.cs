using System.Diagnostics;
using g3;
using gs;

namespace G3Demos.Demos
{
    public sealed class ToleranceBandParams
    {
        public string Scene = "pin";                 // pin | bolt | stack | cross | uploaded
        public string Operation = "intersection";    // union | intersection | difference
        public double Tolerance = 0.02;
    }

    /// <summary>
    /// Tolerance-band Boolean: each part carries a +/- surface tolerance; the result says what is certain for every part inside its
    /// tolerance, what is only possible, and the interval of the volume. The clearance scenes use Intersection as an interference check.
    /// </summary>
    public static class ToleranceBandDemo
    {
        static DMesh3 Subtract(DMesh3 a, DMesh3 b)
        {
            var d = new ExactMeshBoolean(a, b, ExactMeshBoolean.Operations.Difference);
            if (!d.Compute() || d.Result == null) throw new InvalidOperationException("scene construction failed: " + d.Status);
            return d.Result;
        }

        static (DMesh3 a, DMesh3 b, string what) Scene(ToleranceBandParams p, UploadedMesh uploaded)
        {
            switch (p.Scene) {
                case "bolt": {
                    // the L-bracket of the Repair demo: its bore (r 0.10, 16-gon) and a bolt of r 0.07 (12-gon)
                    DMesh3 bracket = ComplexShapes.LBracket(16);
                    DMesh3 bolt = ComplexShapes.PrismZ(0.16, 0.0, 0.07, 12, -0.62, -0.02);
                    return (bracket, bolt, "bolt in the mounting bore of a bracket (about 0.03 of clearance on the radius)");
                }
                case "stack": {
                    DMesh3 lower = Shapes.Box(new Vector3d(0, 0, -0.16), new Vector3d(0.5, 0.35, 0.15), 2);
                    DMesh3 upper = Shapes.Box(new Vector3d(0, 0, 0.16), new Vector3d(0.35, 0.25, 0.15), 2);
                    return (lower, upper, "two blocks stacked with a nominal gap of 0.02");
                }
                case "cross": {
                    DMesh3 a = Shapes.Box(new Vector3d(-0.12, 0, 0), new Vector3d(0.5, 0.22, 0.22), 2);
                    DMesh3 b = Shapes.Box(new Vector3d(0.12, 0, 0), new Vector3d(0.5, 0.22, 0.22), 2);
                    Shapes.Transform(b, v => { double c = Math.Cos(0.35), s = Math.Sin(0.35); return new Vector3d(c * v.x - s * v.y, s * v.x + c * v.y, v.z); });
                    return (a, b, "two bars crossing at a shallow angle");
                }
                case "uploaded" when uploaded != null && uploaded.IsValid && !uploaded.IsPointCloud: {
                    DMesh3 a = uploaded.CloneMesh();
                    AxisAlignedBox3d bb = a.GetBounds();
                    double h = 0.35 * Math.Max(bb.Width, Math.Max(bb.Height, bb.Depth));
                    DMesh3 b = Shapes.Box(new Vector3d(bb.Max.x, bb.Center.y, bb.Center.z), new Vector3d(h, h, h), 2);
                    return (a, b, "your mesh and a partner box placed at its +X corner");
                }
                default: {
                    DMesh3 plate = Subtract(Shapes.Box(Vector3d.Zero, new Vector3d(0.6, 0.6, 0.1), 2), ComplexShapes.PrismZ(0, 0, 0.25, 16, -0.3, 0.3));
                    DMesh3 pin = ComplexShapes.PrismZ(0, 0, 0.19, 16, -0.3, 0.3);
                    return (plate, pin, "a pin in the hole of a plate (0.06 of clearance on the radius)");
                }
            }
        }

        public static DemoResult Compute(ToleranceBandParams p, UploadedMesh uploaded = null)
        {
            double t = Math.Max(0.005, Math.Min(0.1, p.Tolerance));
            var op = p.Operation switch {
                "union" => ExactMeshBoolean.Operations.Union,
                "difference" => ExactMeshBoolean.Operations.Difference,
                _ => ExactMeshBoolean.Operations.Intersection
            };
            var (nomA, nomB, what) = Scene(p, uploaded);
            var result = new DemoResult { FitKey = "tolerance-band:" + p.Scene, InputHash = Shapes.Hash(nomA, nomB) };
            var boolean = new ToleranceBandBoolean(ToleranceSolid.FromNominal(nomA, t), ToleranceSolid.FromNominal(nomB, t), op) { StrictRounding = true };
            var sw = Stopwatch.StartNew();
            bool computed = boolean.Compute();
            sw.Stop();
            var g = new StatusGroup("ToleranceBandBoolean");
            if (!computed) {
                g.Check("Status", false, "", $"{boolean.Status}: {boolean.Error}");
                result.Groups.Add(g);
                result.Meshes.Add(RenderMesh.Of(nomA, "#94a3b8", 0.5, edges: true));
                result.Meshes.Add(RenderMesh.Of(nomB, "#f59e0b", 0.5, edges: true));
                result.Headline = $"Tolerance {p.Operation}: {boolean.Status}: {boolean.Error}";
                result.HeadlineState = RowState.Bad;
                return result;
            }
            // an empty region is a valid answer (for example "certainly clear"): closed and finite are required only of a non-empty mesh
            static bool Sound(DMesh3 m) => m == null || m.TriangleCount == 0 || (m.IsClosed() && m.Vertices().All(v => v.IsFinite));
            bool ok = Sound(boolean.CertainMesh) && Sound(boolean.PossibleMesh);
            MaterialVolumeInterval cert = boolean.CertainVolume, poss = boolean.PossibleVolume, vol = boolean.VolumeInterval;
            string verdict;
            if (p.Operation == "intersection")
                verdict = poss.Hi <= 0 ? "certainly clear: no part inside its tolerance can touch"
                    : cert.Lo > 0 ? "certainly collides: every part inside its tolerance overlaps"
                    : "undecided: it depends on the actual dimensions";
            else
                verdict = $"the volume lies in [{MeshCheck.F(vol.Lo)}, {MeshCheck.F(vol.Hi)}] for every part inside its tolerance (width {MeshCheck.F(vol.Hi - vol.Lo)})";
            result.Groups.Add(g
                .Check("Status / closed / finite", ok, "Success", "Result failed closed or finite checks")
                .Add("scene", what)
                .Add("operation", p.Operation)
                .Add("tolerance (+/-)", MeshCheck.F(t))
                .Add("verdict", verdict, p.Operation == "intersection" ? (poss.Hi <= 0 ? RowState.Good : cert.Lo > 0 ? RowState.Bad : RowState.Warn) : RowState.Info)
                .Add("certain volume", $"[{MeshCheck.F(cert.Lo)}, {MeshCheck.F(cert.Hi)}]")
                .Add("possible volume", $"[{MeshCheck.F(poss.Lo)}, {MeshCheck.F(poss.Hi)}]")
                .Add("time", $"{sw.ElapsedMilliseconds} ms"));
            DMesh3 pm = boolean.PossibleMesh;
            if (pm != null && pm.TriangleCount > 0) result.Meshes.Add(RenderMesh.Of(pm, "#60a5fa", 0.22, edges: true));
            if (boolean.UncertainBandMesh != null && boolean.UncertainBandMesh.TriangleCount > 0) result.Meshes.Add(RenderMesh.Of(boolean.UncertainBandMesh, "#f59e0b", 0.55));
            if (boolean.CertainMesh != null && boolean.CertainMesh.TriangleCount > 0) { result.Meshes.Add(RenderMesh.Of(boolean.CertainMesh, "#166534", 1, edges: true)); result.ExportMesh = boolean.CertainMesh; }
            if (result.Meshes.Count == 0) {
                result.Meshes.Add(RenderMesh.Of(nomA, "#94a3b8", 0.35, edges: true));
                result.Meshes.Add(RenderMesh.Of(nomB, "#f59e0b", 0.35, edges: true));
            }
            result.ColorLegend = "Green: certainly in the result; orange: the uncertain band; translucent blue: possibly in the result";
            result.Headline = ok ? $"Tolerance {p.Operation}, +/-{MeshCheck.F(t)}: {verdict}" : "Tolerance band: result failed checks";
            result.HeadlineState = ok ? RowState.Good : RowState.Bad;
            return result;
        }
    }
}
