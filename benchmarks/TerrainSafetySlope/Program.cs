using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using g3;
using gs;

// #2044: TerrainSafetyLines on a ramp of slope k (40 x 40 m grid of 1 m, a crest polyline on it, SafetyDistance 5) in Horizontal and
// Guaranteed mode: the refinement in queue order (before) against longest-first (after), and the certificate's relaxation budget.
// Orders: queue (before #2044: queue refinement, certificate on it), longestR (#2044: longest first, certificate on the refined terrain),
// longest (#2068: longest first, certificate on the well-shaped certificate mesh).
// Usage: dotnet run -c Release -- [slopes, eg 1,3,10,30,100] [orders: queue,longestR,longest] [budgets: inf,1e8] [ExcessTolerance, default 0.2]
static class Program
{
    static DMesh3 Ramp(int n, double k)
    {
        var m = new DMesh3();
        var id = new int[n + 1, n + 1];
        for (int j = 0; j <= n; ++j)
            for (int i = 0; i <= n; ++i) id[i, j] = m.AppendVertex(new Vector3d(i, j, k * i));
        for (int j = 0; j < n; ++j)
            for (int i = 0; i < n; ++i) {
                m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
            }
        return m;
    }

    static double[] Parse(string s) => s.Split(',').Select(x => x == "inf" ? double.PositiveInfinity : double.Parse(x, CultureInfo.InvariantCulture)).ToArray();

    static void Main(string[] args)
    {
        double[] slopes = args.Length > 0 ? Parse(args[0]) : new[] { 1.0, 3, 10, 30 };
        string[] orders = args.Length > 1 ? args[1].Split(',') : new[] { "queue", "longestR", "longest" };
        double[] budgets = args.Length > 2 ? Parse(args[2]) : new[] { double.PositiveInfinity, 1e8 };
        double excessTolerance = args.Length > 3 ? double.Parse(args[3], CultureInfo.InvariantCulture) : 0.2;
        Console.WriteLine("| slope | mode | order | budget | ms | refined triangles | certificate triangles | certificate mesh ms | min angle: min / p1 / p50 (deg) | S | relaxations | certified | MaxExcess | line points |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (double k in slopes) {
            DMesh3 terrain = Ramp(40, k);
            var crest = new List<Vector3d> { new Vector3d(10, 10, 10 * k), new Vector3d(30, 25, 30 * k) };
            foreach (var mode in new[] { TerrainSafetyLines.Modes.Horizontal, TerrainSafetyLines.Modes.Guaranteed })
                foreach (string order in orders)
                    foreach (double budget in budgets) {
                        if (mode == TerrainSafetyLines.Modes.Horizontal && budget != budgets[0]) continue;      // (no certificate)
                        var s = new TerrainSafetyLines(terrain, new[] { crest }, 5) {
                            Mode = mode, RefineInQueueOrder = order == "queue", CertifyOnRefinedTerrainForTests = order != "longest", MaxCertifyRelaxations = budget,
                            ExcessTolerance = excessTolerance
                        };
                        var sw = Stopwatch.StartNew();
                        bool ok = s.Compute();
                        long ms = sw.ElapsedMilliseconds;
                        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} | {5} | {11} | {12:F0} | {6} | {7} | {8:G3} | {9} | {13:G3} | {10} |",
                            k, mode, order, mode == TerrainSafetyLines.Modes.Horizontal ? "-" : budget.ToString("G3", CultureInfo.InvariantCulture), ms,
                            s.RefinedTerrain?.TriangleCount, MinAngles(s.RefinedTerrain), s.UsedSteinerPoints, (double)s.CertifyRelaxations,
                            ok ? s.Certified.ToString() : s.Status.ToString(), s.Lines.Sum(l => l.Count),
                            mode == TerrainSafetyLines.Modes.Guaranteed ? s.CertificateMesh?.TriangleCount.ToString() ?? "-" : "-", s.CertificateMeshMilliseconds, s.MaxExcess));
                    }
        }
    }

    // the smallest angles of the refined triangles (those with an edge shorter than the grid's 1 m): their minimum, first percentile and median
    static string MinAngles(DMesh3 m)
    {
        if (m == null) return "-";
        var angles = new List<double>();
        foreach (int t in m.TriangleIndices()) {
            Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
            m.GetTriVertices(t, ref a, ref b, ref c);
            if (Math.Min(a.Distance(b), Math.Min(b.Distance(c), c.Distance(a))) >= 0.999) continue;
            angles.Add(Math.Min(Vector3d.AngleD((b - a).Normalized, (c - a).Normalized), Math.Min(Vector3d.AngleD((a - b).Normalized, (c - b).Normalized), Vector3d.AngleD((a - c).Normalized, (b - c).Normalized))));      // (AngleD takes unit vectors)
        }
        if (angles.Count == 0) return "-";
        angles.Sort();
        return string.Format(CultureInfo.InvariantCulture, "{0:F1} / {1:F1} / {2:F1}", angles[0], angles[angles.Count / 100], angles[angles.Count / 2]);
    }
}
