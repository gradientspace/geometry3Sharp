using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using g3;

// Stage 5 (4B-1) A/B benchmark (docs/design/COPLANAR_REGION_CLIPPING.md section 10, #1630):
// Compares ExactMeshBoolean with ArrangementLinearCoplanarPairs = false vs true (both RegionClipping = true)
// on Case S (2 ulp shift), Case R (0.25 shift) for rings 61..961, crossing spheres (n = 30, 60, 120),
// many meshes on one plane (K x K touching FineBox(n = 3) + 1 slab, Union), and disjoint-sheet allocations.
//   dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- [--rings 61,121,241,481,961] [--grid 4,16,22] [--sheets 2048] [--reps 3] [--spheres-only] [--grid-only] [--sheets-only] [--legacy-961]
static class Program
{
    static DMesh3 Cylinder(int K, double r = 0.5, double h = 1.0)
    {
        var points = new List<Vector2d>();
        for (int k = -K; k <= K; ++k) { double t = (double)k / K; points.Add(new Vector2d(r * (1 - t * t) / (1 + t * t), r * 2 * t / (1 + t * t))); }
        for (int k = -K + 1; k < K; ++k) { double t = (double)k / K; points.Add(new Vector2d(-r * (1 - t * t) / (1 + t * t), -r * 2 * t / (1 + t * t))); }
        points.Sort((a, b) => Math.Atan2(a.y, a.x).CompareTo(Math.Atan2(b.y, b.x)));
        var ring = new List<Vector2d>();
        foreach (Vector2d p in points)
            if (ring.Count == 0 || ring[ring.Count - 1] != p)
                ring.Add(p);
        if (ring[0] == ring[ring.Count - 1])
            ring.RemoveAt(ring.Count - 1);
        int n = ring.Count;
        var m = new DMesh3();
        for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(ring[i].x, 0, ring[i].y));
        for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(ring[i].x, h, ring[i].y));
        int c0 = m.AppendVertex(new Vector3d(0, 0, 0)), c1 = m.AppendVertex(new Vector3d(0, h, 0));
        for (int i = 0; i < n; ++i) {
            int j = (i + 1) % n;
            m.AppendTriangle(c0, i, j); m.AppendTriangle(c1, n + j, n + i);
            m.AppendTriangle(i, n + j, j); m.AppendTriangle(i, n + i, n + j);
        }
        return m;
    }

    static DMesh3 Shifted(DMesh3 a, double dx)
    {
        if (dx == 0) {
            double maxAbs = a.VertexIndices().Max(v => Math.Abs(a.GetVertex(v).x));
            dx = 2 * (BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(maxAbs) + 1) - maxAbs);
        }
        var b = new DMesh3(a);
        foreach (int vid in b.VertexIndices().ToList()) { Vector3d v = b.GetVertex(vid); v.x += dx; b.SetVertex(vid, v); }
        return b;
    }

    static DMesh3 Sphere(int n, Vector3d c)
    {
        var m = new Sphere3Generator_NormalizedCube() { Radius = 0.5, EdgeVertices = n }.Generate().MakeDMesh();
        MeshTransforms.Translate(m, c);
        return m;
    }

    static DMesh3 FineBox(double x0, double y0, double z0, double x1, double y1, double z1, int n)
    {
        return new GridBox3Generator() {
            Box = new Box3d(
                new Vector3d((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2),
                new Vector3d((x1 - x0) / 2, (y1 - y0) / 2, (z1 - z0) / 2)),
            EdgeVertices = n
        }.Generate().MakeDMesh();
    }

    static List<DMesh3> TouchingFineBoxGridPlusSlab(int K, int n = 3)
    {
        var list = new List<DMesh3>(K * K + 1);
        for (int ix = 0; ix < K; ++ix)
            for (int iy = 0; iy < K; ++iy)
                list.Add(FineBox(ix, iy, 0, ix + 1, iy + 1, 1, n));
        list.Add(FineBox(-0.5, -0.5, 1, K + 0.5, K + 0.5, 2, n));
        return list;
    }

    static List<DMesh3> DisjointSheets(int count)
    {
        var list = new List<DMesh3>(count);
        for (int i = 0; i < count; ++i) {
            var m = new DMesh3();
            double z = i * 2.0;
            int v0 = m.AppendVertex(new Vector3d(0, 0, z));
            int v1 = m.AppendVertex(new Vector3d(1, 0, z));
            int v2 = m.AppendVertex(new Vector3d(1, 1, z));
            int v3 = m.AppendVertex(new Vector3d(0, 1, z));
            int vc = m.AppendVertex(new Vector3d(0.5, 0.5, z));
            m.AppendTriangle(v0, v1, vc);
            m.AppendTriangle(v1, v2, vc);
            m.AppendTriangle(v2, v3, vc);
            m.AppendTriangle(v3, v0, vc);
            list.Add(m);
        }
        return list;
    }

    static string MeshHash(DMesh3 mesh)
    {
        using var sha = SHA256.Create();
        var buf = new List<byte>(mesh.VertexCount * 24 + mesh.TriangleCount * 12 + 16);
        void PutInt(int v) { buf.Add((byte)v); buf.Add((byte)(v >> 8)); buf.Add((byte)(v >> 16)); buf.Add((byte)(v >> 24)); }
        void PutDouble(double d) { long bits = BitConverter.DoubleToInt64Bits(d); for (int s = 0; s < 64; s += 8) buf.Add((byte)(bits >> s)); }
        PutInt(mesh.VertexCount); PutInt(mesh.TriangleCount);
        foreach (int vid in mesh.VertexIndices()) { PutInt(vid); var p = mesh.GetVertex(vid); PutDouble(p.x); PutDouble(p.y); PutDouble(p.z); }
        foreach (int tid in mesh.TriangleIndices()) { PutInt(tid); var t = mesh.GetTriangle(tid); PutInt(t.a); PutInt(t.b); PutInt(t.c); }
        return BitConverter.ToString(sha.ComputeHash(buf.ToArray())).Replace("-", "");
    }

    struct RunResult
    {
        public double TotalMs;
        public long ArrClassMs;
        public long PairsMs;
        public long IntersectMs;
        public long StacksUs;
        public long RoundAsmMs;
        public int CandidatePairs;
        public int IntersectingPairs;
        public bool UsedLinear;
        public string Hash; // full 256-bit (64 hex char) SHA-256
    }

    static RunResult RunOnce(IList<DMesh3> meshes, bool linear)
    {
        var b = new ExactMeshBoolean(meshes, ExactMeshBoolean.Operations.Union) {
            RegionClipping = true,
            ArrangementLinearCoplanarPairs = linear
        };
        var sw = Stopwatch.StartNew();
        if (!b.Compute())
            throw new Exception(b.Error);
        double ms = sw.Elapsed.TotalMilliseconds;
        long arrCls = 0, rnd = 0, pairsMs = 0, interMs = 0, stacksUs = 0;
        if (b.PhaseMilliseconds != null) {
            foreach (var kv in b.PhaseMilliseconds) {
                if (kv.Key == "rounding" || kv.Key == "assembly" || kv.Key == "simplify")
                    rnd += kv.Value;
                else if (kv.Key.Contains(".") == false)
                    arrCls += kv.Value;
                else if (kv.Key == "intersections.pairs")
                    pairsMs = kv.Value;
                else if (kv.Key == "intersections.intersect")
                    interMs = kv.Value;
                else if (kv.Key == "classification.stacks_us")
                    stacksUs = kv.Value;
            }
        }
        return new RunResult {
            TotalMs = ms,
            ArrClassMs = arrCls,
            PairsMs = pairsMs,
            IntersectMs = interMs,
            StacksUs = stacksUs,
            RoundAsmMs = rnd,
            CandidatePairs = b.Arrangement.CandidatePairs,
            IntersectingPairs = b.Arrangement.IntersectingPairs,
            UsedLinear = b.Arrangement.UsedLinearCoplanarPairs,
            Hash = MeshHash(b.Result)
        };
    }

    // Order-balanced A/B measurement (alternates legacy/stage5 per rep after 2 warmups each to settle Tier-1 JIT).
    // Verifies full 256-bit SHA-256 hash agreement across ALL repetitions of both legacy and stage5.
    static (RunResult legacy, RunResult stage5, bool hashesOk, string hashReport) MeasureAB(IList<DMesh3> meshes, int reps, bool runLegacy)
    {
        for (int w = 0; w < 2; ++w) {
            RunOnce(meshes, true);
            if (runLegacy) RunOnce(meshes, false);
        }

        var legRuns = new List<RunResult>(reps);
        var linRuns = new List<RunResult>(reps);
        for (int r = 0; r < reps; ++r) {
            if ((r & 1) == 0) {
                linRuns.Add(RunOnce(meshes, true));
                if (runLegacy) legRuns.Add(RunOnce(meshes, false));
            } else {
                if (runLegacy) legRuns.Add(RunOnce(meshes, false));
                linRuns.Add(RunOnce(meshes, true));
            }
        }

        string expected = runLegacy ? legRuns[0].Hash : linRuns[0].Hash;
        bool hashesOk = true;
        string mismatch = null;
        if (runLegacy) {
            for (int r = 0; r < legRuns.Count; ++r) {
                if (legRuns[r].Hash != expected) {
                    hashesOk = false;
                    mismatch = $"MISMATCH leg[{r}] {legRuns[r].Hash.Substring(0, 12)}!={expected.Substring(0, 12)}";
                    break;
                }
            }
        }
        if (hashesOk) {
            for (int r = 0; r < linRuns.Count; ++r) {
                if (linRuns[r].Hash != expected) {
                    hashesOk = false;
                    mismatch = $"MISMATCH s5[{r}] {linRuns[r].Hash.Substring(0, 12)}!={expected.Substring(0, 12)}";
                    break;
                }
            }
        }

        RunResult Median(List<RunResult> list)
        {
            list.Sort((x, y) => x.TotalMs.CompareTo(y.TotalMs));
            RunResult res = list[list.Count / 2];
            var arrs = list.Select(x => x.ArrClassMs).OrderBy(x => x).ToList();
            var pairs = list.Select(x => x.PairsMs).OrderBy(x => x).ToList();
            var inters = list.Select(x => x.IntersectMs).OrderBy(x => x).ToList();
            var stacks = list.Select(x => x.StacksUs).OrderBy(x => x).ToList();
            var rnds = list.Select(x => x.RoundAsmMs).OrderBy(x => x).ToList();
            res.ArrClassMs = arrs[arrs.Count / 2];
            res.PairsMs = pairs[pairs.Count / 2];
            res.IntersectMs = inters[inters.Count / 2];
            res.StacksUs = stacks[stacks.Count / 2];
            res.RoundAsmMs = rnds[rnds.Count / 2];
            return res;
        }
        RunResult medLin = Median(linRuns);
        RunResult medLeg = runLegacy ? Median(legRuns) : new RunResult { TotalMs = double.NaN };
        string shortExp = expected.Substring(0, 12);
        string hashReport = !hashesOk ? mismatch : (runLegacy ? $"OK ({shortExp})" : shortExp);
        return (medLeg, medLin, hashesOk, hashReport);
    }

    static void MeasureDisjointSheets(int count)
    {
        List<DMesh3> sheets = DisjointSheets(count);
        bool prevSerial = gParallel.SerialOnThisThread;
        gParallel.SerialOnThisThread = true;
        try {
            new ExactMeshArrangement(DisjointSheets(16)) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = false }.Compute();
            new ExactMeshArrangement(DisjointSheets(16)) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = true }.Compute();

            double legMiB = 0, linMiB = 0, legMs = 0, linMs = 0;
            bool usedLin = false;
            foreach (bool lin in new[] { false, true }) {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long b0 = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                var arr = new ExactMeshArrangement(sheets) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = lin };
                arr.Compute();
                double ms = sw.Elapsed.TotalMilliseconds;
                long b1 = GC.GetAllocatedBytesForCurrentThread();
                double mib = (b1 - b0) / (1024.0 * 1024.0);
                if (lin) { linMiB = mib; linMs = ms; usedLin = arr.UsedLinearCoplanarPairs; }
                else { legMiB = mib; legMs = ms; }
            }
            Console.WriteLine("\nDisjoint sheets (serial, SelfIntersections = true, 0 candidate pairs):");
            Console.WriteLine("| sheets | linear | legacy MiB | stage5 MiB | legacy ms | stage5 ms |");
            Console.WriteLine("| --- | --- | --- | --- | --- | --- |");
            Console.WriteLine($"| {count} | {(usedLin ? "yes" : "no")} | {legMiB:F2} | {linMiB:F2} | {legMs:F1} | {linMs:F1} |");
        } finally {
            gParallel.SerialOnThisThread = prevSerial;
        }
    }

    static bool TryParsePositiveIntList(string raw, out int[] values)
    {
        values = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        string[] parts = raw.Split(',');
        var res = new int[parts.Length];
        for (int i = 0; i < parts.Length; ++i) {
            if (!int.TryParse(parts[i], out int v) || v < 1)
                return false;
            res[i] = v;
        }
        values = res;
        return res.Length > 0;
    }

    static int Main(string[] args)
    {
        int reps = 3;
        int[] rings = { 61, 121, 241, 481, 961 };
        int[] grids = { 4, 16, 22 };
        int sheets = 2048;
        bool spheresOnly = args.Contains("--spheres-only");
        bool gridOnly = args.Contains("--grid-only");
        bool sheetsOnly = args.Contains("--sheets-only");
        bool legacy961 = args.Contains("--legacy-961");

        for (int i = 0; i < args.Length; ++i) {
            if (args[i] == "--reps") {
                if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out reps) || reps < 1) {
                    Console.Error.WriteLine("Error: --reps must be an integer >= 1.");
                    return 1;
                }
                i++;
            } else if (args[i] == "--rings") {
                if (i + 1 >= args.Length || !TryParsePositiveIntList(args[i + 1], out rings)) {
                    Console.Error.WriteLine("Error: --rings requires a comma-separated list of integers >= 1.");
                    return 1;
                }
                i++;
            } else if (args[i] == "--grid") {
                if (i + 1 >= args.Length || !TryParsePositiveIntList(args[i + 1], out grids)) {
                    Console.Error.WriteLine("Error: --grid requires a comma-separated list of integers >= 1.");
                    return 1;
                }
                i++;
            } else if (args[i] == "--sheets") {
                if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out sheets) || sheets < 1) {
                    Console.Error.WriteLine("Error: --sheets must be an integer >= 1.");
                    return 1;
                }
                i++;
            }
        }

        Console.WriteLine($"cores={Environment.ProcessorCount}, order-balanced A/B (+2 warmups each; reps={reps}, capped to 1 at ring>=961; full 256-bit SHA-256 checked across all reps, 12-hex prefix shown)");

        bool anyMismatch = false;
        bool runAll = !spheresOnly && !gridOnly && !sheetsOnly;

        if (runAll) {
            foreach (double dx in new[] { 0.0, 0.25 }) {
                Console.WriteLine(dx == 0 ? "\nCase S (shift of 2 ulps):" : "\nCase R (shift of 0.25):");
                Console.WriteLine("| ring | reps | linear | legacy ms | stage5 ms | ratio | stage5 growth | arr+cls ms | pairs (leg -> s5) | rnd+asm ms | cand pairs (leg -> s5) | inter pairs (leg -> s5) | sha256 |");
                Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
                double prevTot = 0;
                foreach (int ring in rings) {
                    DMesh3 a = Cylinder((ring + 2) / 4), b = Shifted(a, dx);
                    var meshes = new[] { a, b };
                    bool runLeg = legacy961 || ring <= 481;
                    int rUse = ring >= 961 ? Math.Min(reps, 1) : reps;
                    var (leg, lin, ok, hashStr) = MeasureAB(meshes, rUse, runLeg);
                    if (!ok) anyMismatch = true;
                    string legStr = runLeg ? $"{leg.TotalMs:F0}" : "-";
                    string ratioStr = runLeg ? $"x{lin.TotalMs / Math.Max(leg.TotalMs, 0.1):F2}" : "-";
                    string gTot = prevTot > 0 ? $"x{lin.TotalMs / prevTot:F2}" : "-";
                    string pairsMsStr = runLeg ? $"{leg.PairsMs} -> {lin.PairsMs}" : $"- -> {lin.PairsMs}";
                    string candStr = runLeg ? $"{leg.CandidatePairs} -> {lin.CandidatePairs}" : $"- -> {lin.CandidatePairs}";
                    string interStr = runLeg ? $"{leg.IntersectingPairs} -> {lin.IntersectingPairs}" : $"- -> {lin.IntersectingPairs}";
                    Console.WriteLine($"| {ring} | {rUse} | {(lin.UsedLinear ? "yes" : "no")} | {legStr} | {lin.TotalMs:F0} | {ratioStr} | {gTot} | {lin.ArrClassMs} | {pairsMsStr} | {lin.RoundAsmMs} | {candStr} | {interStr} | {hashStr} |");
                    prevTot = lin.TotalMs;
                }
            }
        }

        if (runAll || spheresOnly) {
            Console.WriteLine("\nCrossing spheres (non-coplanar fallback overhead):");
            Console.WriteLine("| n | triangles | reps | linear | legacy ms | stage5 ms | ratio | arr+cls (leg -> s5) | pairs ms (leg -> s5) | sha256 |");
            Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (int n in new[] { 30, 60, 120 }) {
                var meshes = new[] { Sphere(n, Vector3d.Zero), Sphere(n, new Vector3d(0.3, 0.1, 0.05)) };
                int tris = meshes[0].TriangleCount + meshes[1].TriangleCount;
                var (leg, lin, ok, hashStr) = MeasureAB(meshes, reps, true);
                if (!ok) anyMismatch = true;
                Console.WriteLine($"| {n} | {tris} | {reps} | {(lin.UsedLinear ? "yes" : "no")} | {leg.TotalMs:F0} | {lin.TotalMs:F0} | x{lin.TotalMs / Math.Max(leg.TotalMs, 0.1):F2} | {leg.ArrClassMs} -> {lin.ArrClassMs} | {leg.PairsMs} -> {lin.PairsMs} | {hashStr} |");
            }
        }

        if (runAll || gridOnly) {
            Console.WriteLine("\nMany meshes on one plane (K x K touching FineBox(n = 3) + 1 slab, Union):");
            Console.WriteLine("| K | meshes | reps | linear | legacy ms | stage5 ms | ratio | pairs (leg -> s5) | intersect (leg -> s5) | stacks ms (leg -> s5) | sha256 |");
            Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (int K in grids) {
                List<DMesh3> meshes = TouchingFineBoxGridPlusSlab(K, 3);
                var (leg, lin, ok, hashStr) = MeasureAB(meshes, reps, true);
                if (!ok) anyMismatch = true;
                Console.WriteLine($"| {K} | {meshes.Count} | {reps} | {(lin.UsedLinear ? "yes" : "no")} | {leg.TotalMs:F0} | {lin.TotalMs:F0} | x{lin.TotalMs / Math.Max(leg.TotalMs, 0.1):F2} | {leg.PairsMs} -> {lin.PairsMs} | {leg.IntersectMs} -> {lin.IntersectMs} | {leg.StacksUs / 1000.0:F1} -> {lin.StacksUs / 1000.0:F1} | {hashStr} |");
            }
        }

        if (runAll || sheetsOnly)
            MeasureDisjointSheets(sheets);

        return anyMismatch ? 1 : 0;
    }
}
