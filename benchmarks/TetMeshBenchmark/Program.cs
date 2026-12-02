// Stage 0 of docs/design/TET_MESHING.md: the insertion rate of Delaunay3 and the tetrahedral mesh that the inside cells of
// MeshAlphaWrap give (time, size, radius-edge ratio, dihedral angles). Usage:
//   dotnet run -c Release --project benchmarks/TetMeshBenchmark -- insert [n ...]
//   dotnet run -c Release --project benchmarks/TetMeshBenchmark -- wrap [relativeAlpha] [relativeOffset]   (procedural inputs)
//   dotnet run -c Release --project benchmarks/TetMeshBenchmark -- file <mesh.obj|stl|off> [relativeAlpha] [relativeOffset]
//   ... -- export <mesh> <out.mesh|out.msh> [relativeAlpha] [relativeOffset]     (the wrap's inside cells as a tet file)
//   ... -- eval <tet file .mesh|.msh> <input mesh> [name] [time_s] [threads]       (exact validity, quality, deviation: TetFiles.Header)
//   ... -- ours <mesh> [relativeAlpha] [relativeOffset]                           (stage-0 path timed, the same row as eval)
//   ... -- maxdih <mesh|proc> <relativeAlpha> <floor> <G> [nohdr]   (stage 2 with and without MaxDihedralDegrees, MaxDihedral.cs)
//   ... -- tieorder <mesh|proc> <relativeAlpha> <relativeOffset> <floor> [orders] [trace.csv] [nohdr]   (stage 2 under relabelings of the stage-1 mesh, TieOrder.cs)
//   ... -- surfprobe [relativeAlpha] [surfaceMinAngle] [improve 0|1] [slide] [inputs] [relH] [follow 0|1]   (where the tets above the radius-edge bound are, SurfaceProbe.cs)
//   ... -- refine [proc|<mesh>] [relativeAlpha] [relativeOffset] [maxSteiner] [surfaceMinAngle]   (stage 1; refine_s = total - a separate wrap)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using g3;
using gs;

static class Program
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "wrap";
        if (mode == "feature") { FeatureProbe.Run(args.Length > 1 ? double.Parse(args[1], Inv) : 40, args.Length > 2 ? double.Parse(args[2], Inv) : 600); return 0; }
        if (mode == "featurefiles") { FeatureProbe.RunFiles(System.IO.Directory.GetFiles(args[1], "*.stl").OrderBy(x => x), 40, 600); return 0; }
        if (mode == "surfprobe") return SurfaceProbe.Run(args);   // surfprobe [relativeAlpha] [surfaceMinAngle] [improve 0|1] [slide] [inputs] [relH] [follow 0|1]: the bad tets at the surface (SurfaceProbe.cs)
        if (mode == "sizefield") return SizeFieldProbe.Run();     // sizefield: median-of-5 AlphaSizeField.At, W1 wrap, and MaxSurfaceDeviation tet mesh (SizeFieldProbe.cs)
        if (mode == "refinerscale") return RefinerScalingProbe.Run(args); // refinerscale [all] [ra ...]: Stage-1 refinement scaling on L-shape (#2120, RefinerScalingProbe.cs)
        if (mode == "insert") {
            foreach (int n in args.Length > 1 ? args.Skip(1).Select(int.Parse) : new[] { 20000, 100000, 400000 })
                Insert(n);
        } else if (mode == "wrap") {
            double ra = args.Length > 1 ? double.Parse(args[1], Inv) : 20, ro = args.Length > 2 ? double.Parse(args[2], Inv) : 600;
            Header();
            // a 4th argument "hard": the inputs with acute creases, thin parts and near contacts of the dihedral-floor spike instead
            foreach (var kv in args.Length > 3 && args[3] == "hard" ? Stuffing.HardInputs() : Procedural()) Wrap(kv.Key, kv.Value, ra, ro);
        } else if (mode == "file") {
            double ra = args.Length > 2 ? double.Parse(args[2], Inv) : 20, ro = args.Length > 3 ? double.Parse(args[3], Inv) : 600;
            var mesh = StandardMeshReader.ReadMesh(args[1]);
            Header();
            Wrap(System.IO.Path.GetFileName(args[1]), mesh, ra, ro);
        } else if (mode == "export") {          // export <mesh> <out.mesh|out.msh> [relativeAlpha] [relativeOffset]: the wrap's inside cells as a tet file
            double ra = args.Length > 3 ? double.Parse(args[3], Inv) : 20, ro = args.Length > 4 ? double.Parse(args[4], Inv) : 600;
            var w = new MeshAlphaWrap(StandardMeshReader.ReadMesh(args[1])) { RelativeAlpha = ra, RelativeOffset = ro };
            if (!w.Compute()) { Console.Error.WriteLine("wrap failed: " + w.Status); return 2; }
            TetFiles.Write(w.ExtractTetMesh(), args[2]);
        } else if (mode == "eval") {            // eval <tet file .mesh|.msh> <input mesh> [name] [time_s] [threads]: a tet mesh of another mesher
            Console.WriteLine(TetFiles.Header);
            Console.WriteLine(TetFiles.Evaluate(args.Length > 3 ? args[3] : System.IO.Path.GetFileName(args[1]), TetFiles.Read(args[1]),
                StandardMeshReader.ReadMesh(args[2]), args.Length > 4 ? args[4] : "", args.Length > 5 ? args[5] : ""));
        } else if (mode == "ours") {            // ours <mesh> [relativeAlpha] [relativeOffset]: the stage-0 path (wrap + inside cells), timed, same row as eval
            double ra = args.Length > 2 ? double.Parse(args[2], Inv) : 20, ro = args.Length > 3 ? double.Parse(args[3], Inv) : 600;
            DMesh3 input = StandardMeshReader.ReadMesh(args[1]);
            string name = System.IO.Path.GetFileName(args[1]);
            var sw = Stopwatch.StartNew();
            var w = new MeshAlphaWrap(input) { RelativeAlpha = ra, RelativeOffset = ro };
            bool ok = w.Compute();
            TetMesh3 t = ok ? w.ExtractTetMesh() : null;
            double secs = sw.Elapsed.TotalSeconds;
            Console.WriteLine(TetFiles.Header);
            // the wrap is serial (one thread); the evaluation is not timed
            Console.WriteLine(t == null ? name + "," + secs.ToString("G6", Inv) + ",1,WRAP_" + w.Status : TetFiles.Evaluate(name, t, input, secs.ToString("G6", Inv), "1"));
        } else if (mode == "tieorder") {        // tieorder <file|proc> <alpha> <offset> <floor> [orders] [trace.csv] [nohdr] | tieorder check: the improver under relabelings (TieOrder.cs)
            return TieOrder.Run(args, Procedural());
        } else if (mode == "floor") {           // floor [relativeCell ...]: the dihedral-floor spike (Stuffing.cs): a lattice mesher next to MeshTetrahedralization
            return Stuffing.Main(args, Procedural());
        } else if (mode == "floornoise") {      // floornoise [seeds]: the lattice mesher's angle bound on random labels and cut points
            return Stuffing.Noise(args);
        } else if (mode == "maxdih") {          // maxdih <file|proc> <alpha> <floor> <G> [nohdr]: stage 2 with and without MaxDihedralDegrees (MaxDihedral.cs)
            return MaxDihedralSample.Run(args, Procedural());
        } else if (mode == "refine") {          // refine [file|proc] [relativeAlpha] [relativeOffset]: stage 1 (MeshTetrahedralization), same row as eval
            string src = args.Length > 1 ? args[1] : "proc";
            double ra = args.Length > 2 ? double.Parse(args[2], Inv) : 20, ro = args.Length > 3 ? double.Parse(args[3], Inv) : 600;
            var inputs = src == "proc" ? Procedural().ToList()
                : new List<KeyValuePair<string, DMesh3>> { new KeyValuePair<string, DMesh3>(System.IO.Path.GetFileName(src), StandardMeshReader.ReadMesh(src)) };
            Console.WriteLine(TetFiles.Header + ",status,wrap_s,refine_s,us_per_tet,counts");
            foreach (var kv in inputs) {
                var sw = Stopwatch.StartNew();
                // the separate wrap only times the wrap alone (wrap_s); G3_TET_WRAP_TIME=0 skips it (runner sample: halves the time),
                // then wrap_s is 0 and refine_s is the whole Compute
                if (Environment.GetEnvironmentVariable("G3_TET_WRAP_TIME") != "0") {
                    var wrap = new MeshAlphaWrap(kv.Value) { RelativeAlpha = ra, RelativeOffset = ro };
                    if (args.Length > 5) wrap.RefineMinAngleDegrees = double.Parse(args[5], Inv);
                    wrap.Compute();
                }
                double wrapS = sw.Elapsed.TotalSeconds;
                sw.Restart();
                var tm = new MeshTetrahedralization(kv.Value) { RelativeAlpha = ra, RelativeOffset = ro };
                if (args.Length > 4) tm.MaxSteinerPoints = int.Parse(args[4], Inv);
                if (args.Length > 5) tm.SurfaceMinAngleDegrees = double.Parse(args[5], Inv);
                // A/B switches of stage 2 (TET_MESHING.md section 16), from the environment: G3_TET_DIAG=1 (diagnosis lines on stderr),
                // G3_TET_SPLIT=0, G3_TET_CONTRACT=0, G3_TET_PASSES=<n>, G3_TET_RESCUE=<n>, G3_TET_FLOOR=<degrees> (SliverDihedralDegrees)
                tm.DiagnoseImprovement = Environment.GetEnvironmentVariable("G3_TET_DIAG") == "1";
                if (Environment.GetEnvironmentVariable("G3_TET_SPLIT") == "0") tm.SplitEdges = false;
                if (Environment.GetEnvironmentVariable("G3_TET_CONTRACT") == "0") tm.ContractEdges = false;
                if (Environment.GetEnvironmentVariable("G3_TET_PASSES") is string ps) tm.ImprovePasses = int.Parse(ps, Inv);
                if (Environment.GetEnvironmentVariable("G3_TET_RESCUE") is string rp) tm.RescuePasses = int.Parse(rp, Inv);
                // local alpha (TET_MESHING.md 17.13): G3_TET_DEV=<x> sets MaxSurfaceDeviation = diagonal / x, G3_TET_LOCALPASSES=<n> LocalAlphaPasses
                if (Environment.GetEnvironmentVariable("G3_TET_DEV") is string dv) tm.MaxSurfaceDeviation = kv.Value.CachedBounds.DiagonalLength / double.Parse(dv, Inv);
                if (Environment.GetEnvironmentVariable("G3_TET_LOCALPASSES") is string lp) tm.LocalAlphaPasses = int.Parse(lp, Inv);
                if (Environment.GetEnvironmentVariable("G3_TET_FLOOR") is string fl) tm.SliverDihedralDegrees = double.Parse(fl, Inv);
                if (Environment.GetEnvironmentVariable("G3_TET_VISITS") is string vc) tm.MaxImproveVisitsPerVertex = double.Parse(vc, Inv);
                tm.Compute();
                if (tm.DiagnosticLines != null) foreach (string l in tm.DiagnosticLines) Console.Error.WriteLine("diag," + kv.Key + "," + l);
                double totalS = sw.Elapsed.TotalSeconds;
                if (tm.Result == null) { Console.WriteLine(kv.Key + "," + tm.Status + "," + string.Join(" ", tm.Counts.Select(c => c.Key + "=" + c.Value))); continue; }
                double refineS = Math.Max(0, totalS - wrapS);
                string counts = "input_tris=" + kv.Value.TriangleCount + " " + string.Join(" ", tm.Counts.Select(c => c.Key + "=" + c.Value));
                Console.WriteLine(TetFiles.Evaluate(kv.Key, tm.Result, kv.Value, totalS.ToString("G4", Inv), "1") + "," + tm.Status + "," +
                    wrapS.ToString("G4", Inv) + "," + refineS.ToString("G4", Inv) + "," + (refineS * 1e6 / Math.Max(1, tm.Result.Tets.Count)).ToString("G4", Inv) + "," + counts);
            }
        } else if (mode == "size") {            // size [relativeAlpha] [relativeOffset]: tet count and time against the target edge length h and the grading factor (TET_MESHING.md 17.12)
            double ra = args.Length > 1 ? double.Parse(args[1], Inv) : 12, ro = args.Length > 2 ? double.Parse(args[2], Inv) : 600;
            Console.WriteLine("shape,option,value,tets,uniform_estimate,tets_over_estimate,seconds,status,min_dihedral,radius_edge_met,unrefined_bad_tets,size_clamped_tets");
            foreach (var kv in Procedural().Where(k => k.Key == "sphere n=16" || k.Key == "box 1x0.5x0.25" || k.Key == "cylinder" || k.Key == "torus")) {
                double volume = 0;
                foreach (int t in kv.Value.TriangleIndices()) {
                    kv.Value.GetTriVertices(t, ref v0g, ref v1g, ref v2g);
                    volume += v0g.Dot(v1g.Cross(v2g)) / 6;
                }
                volume = Math.Abs(volume);
                double alpha = kv.Value.GetBounds().DiagonalLength / ra;
                foreach (var (option, value) in new[] { ("none", 0.0), ("h_over_alpha", 1.0), ("h_over_alpha", 0.7), ("h_over_alpha", 0.5), ("h_over_alpha", 0.35), ("h_over_alpha", 0.25),
                                                       ("grading", 2.0), ("grading", 1.0), ("grading", 0.5), ("grading", 0.25) }) {
                    var tm = new MeshTetrahedralization(kv.Value) { RelativeAlpha = ra, RelativeOffset = ro };
                    double h = 0;
                    if (option == "h_over_alpha") { h = value * alpha; tm.TargetEdgeLength = h; }
                    if (option == "grading") tm.GradingFactor = value;
                    var sw = Stopwatch.StartNew();
                    tm.Compute();
                    double secs = sw.Elapsed.TotalSeconds;
                    if (tm.Result == null) { Console.WriteLine(kv.Key + "," + option + "," + value.ToString(Inv) + ",," + tm.Status); continue; }
                    double est = h > 0 ? volume / (0.12 * h * h * h) : 0;
                    int n = tm.Result.Tets.Count;
                    Console.WriteLine(string.Join(",", kv.Key, option, value.ToString("G4", Inv), n, est.ToString("F0", Inv), est > 0 ? (n / est).ToString("F2", Inv) : "", secs.ToString("G4", Inv), tm.Status,
                        tm.Targets.WorstMinDihedral.ToString("F2", Inv), tm.Targets.RadiusEdgeMet, tm.Counts["unrefined_bad_tets"], tm.Counts.TryGetValue("size_clamped_tets", out long cl) ? cl : 0));
                }
            }
        } else return 1;
        return 0;
    }

    static Vector3d v0g, v1g, v2g;

    static void Insert(int n)
    {
        var rng = new Random(12345);
        var pts = new Vector3d[n];
        for (int i = 0; i < n; ++i) pts[i] = new Vector3d(rng.NextDouble() * 0.98 + 0.01, rng.NextDouble() * 0.98 + 0.01, rng.NextDouble() * 0.98 + 0.01);
        // insertion in a spatially coherent order (the wrap's points come in coherent order, too): sort by a coarse grid cell
        var sorted = pts.OrderBy(p => (long)(p.x * 32) * 1024 * 1024 + (long)(p.y * 32) * 1024 + (long)(p.z * 32)).ToArray();
        foreach (var (name, order) in new[] { ("random order", pts), ("grid-sorted", sorted) }) {
            var dt = new Delaunay3(new AxisAlignedBox3d(Vector3d.Zero, Vector3d.One));
            var sw = Stopwatch.StartNew();
            int ok = 0;
            foreach (var p in order) {
                if (dt.Insert(p, -1, 0, out int v) == Delaunay3.InsertResult.Inserted) ok++;   // Locate starts from the last cell by itself
            }
            sw.Stop();
            Console.WriteLine($"insert,{name},{n},{ok},{dt.CellCount},{sw.Elapsed.TotalMilliseconds.ToString("F1", Inv)} ms,{(sw.Elapsed.TotalMilliseconds * 1000 / n).ToString("F2", Inv)} us/point,{(sw.Elapsed.TotalMilliseconds * 1000 / dt.CellCount).ToString("F3", Inv)} us/cell");
        }
    }

    static void Header()
    {
        Console.WriteLine("input,status,input_tris,steiner_points,wrap_ms,extract_ms,validity_ms,measure_ms,tets,boundary_tris,wrap_us_per_tet,extract_us_per_tet," +
            "re_worst,re_p1,re_p5,re_median,re_gt2,mindih_worst,mindih_p1,mindih_p5,mindih_median,maxdih_worst,dih_lt10,dih_lt5,dih_lt1,maxdih_gt170,valid," +
            "surf_edges,surf_dih_min,surf_edges_lt90,surf_edges_lt45,surf_edges_lt20,surf_edges_gt270,surf_tri_minangle_worst,surf_tri_minangle_p1");
    }

    static void Wrap(string name, DMesh3 mesh, double ra, double ro)
    {
        var w = new MeshAlphaWrap(mesh) { RelativeAlpha = ra, RelativeOffset = ro };
        var sw = Stopwatch.StartNew();
        bool ok = w.Compute();
        double wrapMs = sw.Elapsed.TotalMilliseconds;
        if (!ok) { Console.WriteLine($"{name},{w.Status},{mesh.TriangleCount},,{wrapMs.ToString("F1", Inv)}"); return; }
        sw.Restart();
        TetMesh3 t = w.ExtractTetMesh();
        double extractMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        string bad = TetMeshQuality.NotValidReason(t);
        double validMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        TetQualityStatistics q = TetMeshQuality.Measure(t);
        double measureMs = sw.Elapsed.TotalMilliseconds;
        string F(double x) => x.ToString("G6", Inv);
        string SurfaceStats()
        {
            DMesh3 sm = t.ToSurfaceMesh();
            int edges = 0, lt90 = 0, lt45 = 0, lt20 = 0, gt270 = 0; double mind = 360;
            foreach (int eid in sm.EdgeIndices()) {
                Index2i et = sm.GetEdgeT(eid);
                if (et.b == DMesh3.InvalidID) continue;
                Index4i ev = sm.GetEdge(eid);
                Vector3d n1 = sm.GetTriNormal(et.a), n2 = sm.GetTriNormal(et.b);
                double theta = Math.Atan2(n1.Cross(n2).Length, n1.Dot(n2)) * 180 / Math.PI;
                Index3i t2 = sm.GetTriangle(et.b);
                int opp = t2.a != ev.a && t2.a != ev.b ? t2.a : t2.b != ev.a && t2.b != ev.b ? t2.b : t2.c;
                bool convex = n1.Dot(sm.GetVertex(opp) - sm.GetVertex(ev.a)) < 0;       // the other triangle bends inwards
                double dih = convex ? 180 - theta : 180 + theta;
                edges++; mind = Math.Min(mind, dih);
                if (dih < 90) lt90++; if (dih < 45) lt45++; if (dih < 20) lt20++; if (dih > 270) gt270++;
            }
            TriangleQualityStatistics ts = TriangleQualityStatistics.Compute(sm);
            return string.Join(",", edges, F(mind), lt90, lt45, lt20, gt270, F(ts.MinAngle.Worst), F(ts.MinAngle.Worst1Percent));
        }
        long steiner = w.Counts.TryGetValue("steiner_points", out long sp) ? sp : -1;
        Console.WriteLine(string.Join(",", name, w.Status, mesh.TriangleCount, steiner, F(wrapMs), F(extractMs), F(validMs), F(measureMs), t.Tets.Count, t.BoundaryTriangles.Count,
            F(wrapMs * 1000 / t.Tets.Count), F(extractMs * 1000 / t.Tets.Count),
            F(q.RadiusEdge.Worst), F(q.RadiusEdge.Worst1Percent), F(q.RadiusEdge.Worst5Percent), F(q.RadiusEdge.Median), q.RadiusEdgeAbove2,
            F(q.MinDihedral.Worst), F(q.MinDihedral.Worst1Percent), F(q.MinDihedral.Worst5Percent), F(q.MinDihedral.Median), F(q.MaxDihedral.Worst),
            q.MinDihedralBelow10, q.MinDihedralBelow5, q.MinDihedralBelow1, q.MaxDihedralAbove170, bad == null ? "yes" : bad.Replace(",", ";"), SurfaceStats()));
    }

    static DMesh3 Sphere(int n) => new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = n }.Generate().MakeDMesh();

    static DMesh3 Torus(int major, int minor, double R, double r)
    {
        var m = new DMesh3();
        for (int i = 0; i < major; ++i)
            for (int j = 0; j < minor; ++j) {
                double u = 2 * Math.PI * i / major, v = 2 * Math.PI * j / minor;
                m.AppendVertex(new Vector3d((R + r * Math.Cos(v)) * Math.Cos(u), (R + r * Math.Cos(v)) * Math.Sin(u), r * Math.Sin(v)));
            }
        for (int i = 0; i < major; ++i)
            for (int j = 0; j < minor; ++j) {
                int a = i * minor + j, b = ((i + 1) % major) * minor + j, c = ((i + 1) % major) * minor + (j + 1) % minor, d = i * minor + (j + 1) % minor;
                m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            }
        return m;
    }

    static IEnumerable<KeyValuePair<string, DMesh3>> Procedural()
    {
        yield return new KeyValuePair<string, DMesh3>("sphere n=6", Sphere(6));
        yield return new KeyValuePair<string, DMesh3>("sphere n=16", Sphere(16));
        yield return new KeyValuePair<string, DMesh3>("sphere n=40", Sphere(40));
        yield return new KeyValuePair<string, DMesh3>("box 1x0.5x0.25", new TrivialBox3Generator() { Box = new Box3d(new Vector3d(0.5, 0.25, 0.125), new Vector3d(0.5, 0.25, 0.125)) }.Generate().MakeDMesh());
        yield return new KeyValuePair<string, DMesh3>("cylinder", new CappedCylinderGenerator() { BaseRadius = 0.5f, TopRadius = 0.5f, Height = 1.5f, Slices = 32 }.Generate().MakeDMesh());
        yield return new KeyValuePair<string, DMesh3>("torus", Torus(48, 24, 1, 0.35));
        yield return new KeyValuePair<string, DMesh3>("torus thin", Torus(64, 16, 1, 0.1));
        var a = Sphere(12); var b = Sphere(12);
        foreach (int v in b.VertexIndices()) b.SetVertex(v, b.GetVertex(v) + new Vector3d(1.2, 0.3, 0));
        new MeshEditor(a).AppendMesh(b);
        yield return new KeyValuePair<string, DMesh3>("two spheres (soup)", a);
    }
}
