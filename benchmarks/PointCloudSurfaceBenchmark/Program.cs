using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using g3;
using gs;

// PointCloudSurface on a Fibonacci sphere of radius 1 with default options (#1842): total and grid-phase time (best of --runs),
// grid nodes, winding-number evaluations, triangles and a hash of the mesh (the same mesh before and after a change of the cost only).
// Usage: dotnet run --project benchmarks/PointCloudSurfaceBenchmark -c Release -- [--runs 3] [--serial] n1 n2 ...
static class Program
{
    static int Main(string[] args)
    {
        int runs = 3;
        bool parallel = true;
        var sizes = new List<int>();
        for (int i = 0; i < args.Length; ++i) {
            if (args[i] == "--runs") runs = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (args[i] == "--serial") parallel = false;
            else sizes.Add(int.Parse(args[i], CultureInfo.InvariantCulture));
        }
        if (sizes.Count == 0) sizes.AddRange(new[] { 1000, 2000, 4000, 8000 });
        Console.WriteLine($"cores {Environment.ProcessorCount}, parallel {parallel}, best of {runs}");
        Console.WriteLine("| n | total s | grid s | grid nodes | winding evaluations | triangles | status | mesh hash |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (int n in sizes) {
            List<Vector3d> pts = Sphere(n);
            double best = double.MaxValue, bestGrid = double.MaxValue;
            PointCloudSurface last = null;
            for (int r = 0; r < runs; ++r) {
                var s = new PointCloudSurface(pts) { Parallel = parallel };
                var sw = Stopwatch.StartNew();
                s.Compute();
                best = Math.Min(best, sw.Elapsed.TotalSeconds);
                bestGrid = Math.Min(bestGrid, s.PhaseMilliseconds.TryGetValue("grid", out long g) ? g / 1000.0 : double.NaN);
                last = s;
            }
            Console.WriteLine(FormattableString.Invariant($"| {n} | {best:F2} | {bestGrid:F2} | {last.GridNodes} | {last.BandNodes} | {last.Result?.TriangleCount ?? 0} | {last.Status} | {Hash(last.Result):X16} |"));
        }
        return 0;
    }

    static List<Vector3d> Sphere(int n)
    {
        var pts = new List<Vector3d>();
        double ga = Math.PI * (3 - Math.Sqrt(5));
        for (int i = 0; i < n; i++) {
            double y = 1 - 2.0 * (i + 0.5) / n, r = Math.Sqrt(1 - y * y), th = ga * i;
            pts.Add(new Vector3d(r * Math.Cos(th), y, r * Math.Sin(th)));
        }
        return pts;
    }

    static ulong Hash(DMesh3 m)
    {
        if (m == null) return 0;
        ulong h = 14695981039346656037UL;
        void Add(ulong x) { h ^= x; h *= 1099511628211UL; }
        Add((ulong)m.MaxVertexID); Add((ulong)m.MaxTriangleID);
        for (int v = 0; v < m.MaxVertexID; ++v) {
            if (!m.IsVertex(v)) { Add(1); continue; }
            Vector3d p = m.GetVertex(v);
            Add((ulong)BitConverter.DoubleToInt64Bits(p.x)); Add((ulong)BitConverter.DoubleToInt64Bits(p.y)); Add((ulong)BitConverter.DoubleToInt64Bits(p.z));
        }
        for (int t = 0; t < m.MaxTriangleID; ++t) {
            if (!m.IsTriangle(t)) { Add(2); continue; }
            Index3i tv = m.GetTriangle(t);
            Add((ulong)tv.a); Add((ulong)tv.b); Add((ulong)tv.c);
        }
        return h;
    }
}
