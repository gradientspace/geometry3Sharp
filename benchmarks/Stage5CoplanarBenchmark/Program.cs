using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using g3;

// Stage 5 (4B-1) A/B benchmark (docs/design/COPLANAR_REGION_CLIPPING.md section 10, #1630):
// Compares ExactMeshBoolean with ArrangementLinearCoplanarPairs = false vs true (both RegionClipping = true)
// on Case S (2 ulp shift), Case R (0.25 shift) for rings 61..961, and crossing spheres (n = 30, 60, 120).
//   dotnet run --project benchmarks/Stage5CoplanarBenchmark -c Release -- [--rings 61,121,241,481,961] [--reps 3] [--spheres-only] [--legacy-961]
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
        long arrCls = 0, rnd = 0, pairsMs = 0;
        if (b.PhaseMilliseconds != null) {
            foreach (var kv in b.PhaseMilliseconds) {
                if (kv.Key == "rounding" || kv.Key == "assembly" || kv.Key == "simplify")
                    rnd += kv.Value;
                else if (kv.Key.Contains(".") == false)
                    arrCls += kv.Value;
                else if (kv.Key == "intersections.pairs")
                    pairsMs = kv.Value;
            }
        }
        return new RunResult {
            TotalMs = ms,
            ArrClassMs = arrCls,
            PairsMs = pairsMs,
            RoundAsmMs = rnd,
            CandidatePairs = b.Arrangement.CandidatePairs,
            IntersectingPairs = b.Arrangement.IntersectingPairs,
            UsedLinear = b.Arrangement.UsedLinearCoplanarPairs,
            Hash = MeshHash(b.Result)
        };
    }

    // Order-balanced A/B measurement (alternates legacy/stage5 per rep after 2 warmups each to settle Tier-1 JIT).
    static (RunResult legacy, RunResult stage5) MeasureAB(IList<DMesh3> meshes, int reps, bool runLegacy)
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
        RunResult Median(List<RunResult> list)
        {
            list.Sort((x, y) => x.TotalMs.CompareTo(y.TotalMs));
            RunResult res = list[list.Count / 2];
            var arrs = list.Select(x => x.ArrClassMs).OrderBy(x => x).ToList();
            var pairs = list.Select(x => x.PairsMs).OrderBy(x => x).ToList();
            var rnds = list.Select(x => x.RoundAsmMs).OrderBy(x => x).ToList();
            res.ArrClassMs = arrs[arrs.Count / 2];
            res.PairsMs = pairs[pairs.Count / 2];
            res.RoundAsmMs = rnds[rnds.Count / 2];
            return res;
        }
        RunResult medLin = Median(linRuns);
        RunResult medLeg = runLegacy ? Median(legRuns) : new RunResult { TotalMs = double.NaN };
        return (medLeg, medLin);
    }

    static void Main(string[] args)
    {
        int reps = 3;
        int[] rings = { 61, 121, 241, 481, 961 };
        bool spheresOnly = args.Contains("--spheres-only");
        bool legacy961 = args.Contains("--legacy-961");
        for (int i = 0; i + 1 < args.Length; ++i) {
            if (args[i] == "--reps") reps = int.Parse(args[i + 1]);
            if (args[i] == "--rings") rings = args[i + 1].Split(',').Select(int.Parse).ToArray();
        }

        Console.WriteLine($"cores={Environment.ProcessorCount}, order-balanced A/B (+2 warmups each; reps={reps}, capped to 1 at ring>=961; full 256-bit SHA-256 equality check, 12-hex prefix shown)");

        if (!spheresOnly) {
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
                    var (leg, lin) = MeasureAB(meshes, rUse, runLeg);
                    string legStr = runLeg ? $"{leg.TotalMs:F0}" : "-";
                    string ratioStr = runLeg ? $"x{lin.TotalMs / Math.Max(leg.TotalMs, 0.1):F2}" : "-";
                    string gTot = prevTot > 0 ? $"x{lin.TotalMs / prevTot:F2}" : "-";
                    string pairsMsStr = runLeg ? $"{leg.PairsMs} -> {lin.PairsMs}" : $"- -> {lin.PairsMs}";
                    string candStr = runLeg ? $"{leg.CandidatePairs} -> {lin.CandidatePairs}" : $"- -> {lin.CandidatePairs}";
                    string interStr = runLeg ? $"{leg.IntersectingPairs} -> {lin.IntersectingPairs}" : $"- -> {lin.IntersectingPairs}";
                    string shortLin = lin.Hash.Substring(0, 12);
                    string hashStr = !runLeg ? shortLin : (leg.Hash == lin.Hash ? $"OK ({shortLin})" : $"MISMATCH {leg.Hash.Substring(0, 12)}!={shortLin}");
                    Console.WriteLine($"| {ring} | {rUse} | {(lin.UsedLinear ? "yes" : "no")} | {legStr} | {lin.TotalMs:F0} | {ratioStr} | {gTot} | {lin.ArrClassMs} | {pairsMsStr} | {lin.RoundAsmMs} | {candStr} | {interStr} | {hashStr} |");
                    prevTot = lin.TotalMs;
                }
            }
        }

        Console.WriteLine("\nCrossing spheres (non-coplanar fallback overhead):");
        Console.WriteLine("| n | triangles | reps | linear | legacy ms | stage5 ms | ratio | arr+cls (leg -> s5) | pairs ms (leg -> s5) | sha256 |");
        Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (int n in new[] { 30, 60, 120 }) {
            var meshes = new[] { Sphere(n, Vector3d.Zero), Sphere(n, new Vector3d(0.3, 0.1, 0.05)) };
            int tris = meshes[0].TriangleCount + meshes[1].TriangleCount;
            var (leg, lin) = MeasureAB(meshes, reps, true);
            string shortLin = lin.Hash.Substring(0, 12);
            string hashStr = leg.Hash == lin.Hash ? $"OK ({shortLin})" : $"MISMATCH {leg.Hash.Substring(0, 12)}!={shortLin}";
            Console.WriteLine($"| {n} | {tris} | {reps} | {(lin.UsedLinear ? "yes" : "no")} | {leg.TotalMs:F0} | {lin.TotalMs:F0} | x{lin.TotalMs / Math.Max(leg.TotalMs, 0.1):F2} | {leg.ArrClassMs} -> {lin.ArrClassMs} | {leg.PairsMs} -> {lin.PairsMs} | {hashStr} |");
        }
    }
}
