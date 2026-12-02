// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
// Mode "sizefield": median-of-5 benchmark for AlphaSizeField.At, local-alpha wrap W1, and end-to-end
// MeshTetrahedralization with MaxSurfaceDeviation (1 and 2 passes), plus bit-identity checksums.
//
//   dotnet run -c Release --project benchmarks/TetMeshBenchmark -- sizefield
using System;
using System.Collections.Generic;
using System.Diagnostics;
using g3;
using gs;

static class SizeFieldProbe
{
    static DMesh3 PolyCube(int nx, int ny, int nz, Func<int, int, int, bool> solid)
    {
        var m = new DMesh3();
        var vid = new Dictionary<(int, int, int), int>();
        int V(int x, int y, int z)
        {
            if (!vid.TryGetValue((x, y, z), out int id)) { id = m.AppendVertex(new Vector3d(x, y, z)); vid[(x, y, z)] = id; }
            return id;
        }
        void Quad(int a, int b, int c, int d) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
        bool S(int x, int y, int z) => x >= 0 && x < nx && y >= 0 && y < ny && z >= 0 && z < nz && solid(x, y, z);
        for (int x = 0; x < nx; ++x)
            for (int y = 0; y < ny; ++y)
                for (int z = 0; z < nz; ++z) {
                    if (!S(x, y, z)) continue;
                    if (!S(x - 1, y, z)) Quad(V(x, y, z), V(x, y, z + 1), V(x, y + 1, z + 1), V(x, y + 1, z));
                    if (!S(x + 1, y, z)) Quad(V(x + 1, y, z), V(x + 1, y + 1, z), V(x + 1, y + 1, z + 1), V(x + 1, y, z + 1));
                    if (!S(x, y - 1, z)) Quad(V(x, y, z), V(x + 1, y, z), V(x + 1, y, z + 1), V(x, y, z + 1));
                    if (!S(x, y + 1, z)) Quad(V(x, y + 1, z), V(x, y + 1, z + 1), V(x + 1, y + 1, z + 1), V(x + 1, y + 1, z));
                    if (!S(x, y, z - 1)) Quad(V(x, y, z), V(x, y + 1, z), V(x + 1, y + 1, z), V(x + 1, y, z));
                    if (!S(x, y, z + 1)) Quad(V(x, y, z + 1), V(x + 1, y, z + 1), V(x + 1, y + 1, z + 1), V(x, y + 1, z + 1));
                }
        return m;
    }

    static DMesh3 Prism(List<Vector2d> pts, double h)
    {
        var poly = new Polygon2d(pts.ToArray());
        if (poly.SignedArea < 0) poly.Reverse();
        var gen = new TriangulatedPolygonGenerator() { Polygon = new GeneralPolygon2d(poly) };
        gen.Generate();
        DMesh3 cap = gen.MakeDMesh();
        var m = new DMesh3();
        int n = poly.VertexCount;
        int[] bot = new int[n], top = new int[n];
        for (int i = 0; i < n; ++i) {
            bot[i] = m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            top[i] = m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, h));
        }
        var mapB = new Dictionary<int, int>();
        var mapT = new Dictionary<int, int>();
        foreach (int vid in cap.VertexIndices()) {
            Vector3d v = cap.GetVertex(vid);
            int best = 0; double bestD = double.MaxValue;
            for (int i = 0; i < n; ++i) {
                double d = (new Vector2d(v.x, v.y) - poly[i]).LengthSquared;
                if (d < bestD) { bestD = d; best = i; }
            }
            mapB[vid] = bot[best]; mapT[vid] = top[best];
        }
        foreach (int tid in cap.TriangleIndices()) {
            Index3i t = cap.GetTriangle(tid);
            m.AppendTriangle(mapB[t.a], mapB[t.c], mapB[t.b]);
            m.AppendTriangle(mapT[t.a], mapT[t.b], mapT[t.c]);
        }
        for (int i = 0; i < n; ++i) {
            int j = (i + 1) % n;
            m.AppendTriangle(bot[i], bot[j], top[j]);
            m.AppendTriangle(bot[i], top[j], top[i]);
        }
        if (MeshMeasurements.VolumeArea(m, m.TriangleIndices(), m.GetVertex).x < 0) m.ReverseOrientation();
        return m;
    }

    static DMesh3 MakeGear(int n)
    {
        var p = new List<Vector2d>();
        double step = 2 * Math.PI / n;
        for (int i = 0; i < n; ++i) {
            double t = i * step;
            foreach (var (f, rad) in new[] { (0.0, 4.0), (0.15, 5.0), (0.40, 5.0), (0.55, 4.0) })
                p.Add(new Vector2d(rad * Math.Cos(t + f * step), rad * Math.Sin(t + f * step)));
        }
        return Prism(p, 2);
    }

    static DMesh3 MakeComb() => PolyCube(21, 8, 4, (x, y, z) => y < 3 || (x % 4 < 2));

    static DMesh3 MakeVNotch() => Prism(new List<Vector2d> {
        new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 6),
        new Vector2d(7, 6), new Vector2d(5, 3), new Vector2d(3, 6), new Vector2d(0, 6)
    }, 4);

    static DMesh3 MakeTwoBox()
    {
        Func<int, int, int, bool> a = (x, y, z) => x < 6 && y < 6 && z < 4;
        Func<int, int, int, bool> b = (x, y, z) => x >= 3 && y >= 2 && y < 8 && z >= 1;
        DMesh3 input = PolyCube(10, 8, 6, a);
        MeshEditor.Append(input, PolyCube(10, 8, 6, b));
        return input;
    }

    static double Median5(Action body)
    {
        body(); // warmup
        var times = new double[5];
        for (int i = 0; i < 5; ++i) {
            var sw = Stopwatch.StartNew();
            body();
            sw.Stop();
            times[i] = sw.Elapsed.TotalMilliseconds;
        }
        Array.Sort(times);
        return times[2];
    }

    public static int Run()
    {
        Console.WriteLine($"SizeFieldProbe: CPU cores={Environment.ProcessorCount}, OS={Environment.OSVersion}, median of 5 (1 warmup)");
        var cases = new (string name, DMesh3 mesh)[] {
            ("Slot", PolyCube(10, 6, 4, (x, y, z) => !(x >= 4 && x < 6 && y >= 3))),
            ("VNotch", MakeVNotch()),
            ("Gear12", MakeGear(12)),
            ("Comb", MakeComb()),
            ("TwoBox", MakeTwoBox()),
        };

        // JIT warmup
        {
            var tm = new MeshTetrahedralization(cases[0].mesh) { RelativeAlpha = 40, RelativeOffset = 600, MaxSurfaceDeviation = cases[0].mesh.CachedBounds.DiagonalLength / 150 };
            if (!tm.Compute()) throw new InvalidOperationException("warmup MeshTetrahedralization failed: " + tm.Status);
        }

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Console.WriteLine($"{"Case",-8} {"Tol",-5} | {"Fine",5} {"Calls",6} | {"At ms",6} {"AvgVis",6} {"Checksum",16} | {"W1 ms",6} | {"Tet1 ms",7} {"Tets1",6} | {"Tet2 ms",7} {"Tets2",6}");
        foreach (var (name, mesh) in cases) {
            double diag = mesh.CachedBounds.DiagonalLength;
            var w0 = new MeshAlphaWrap(mesh) { RelativeAlpha = 40, RelativeOffset = 600, RefineMinAngleDegrees = 0 };
            if (!w0.Compute() || w0.Result == null) throw new InvalidOperationException($"{name} w0 failed: {w0.Status}");
            double a0 = w0.UsedAlpha;
            double aMin = Math.Max(a0 / 4.0, MeshAlphaWrap.AlphaFieldFloorOffsets * w0.UsedOffset);
            Vector3d[] pos = AlphaSizeField.Samples(mesh, 20000);
            var tree = new DMeshAABBTree3(w0.Result, true);

            foreach (int devDiv in new[] { 150, 250 }) {
                double maxDev = diag / devDiv;
                double tol = Math.Max(maxDev, 2 * w0.UsedOffset);
                var aj = new double[pos.Length];
                for (int i = 0; i < pos.Length; ++i) {
                    tree.FindNearestTriangle(pos[i], out double d2);
                    aj[i] = MeshTetrahedralization.NextAlpha(a0, Math.Sqrt(d2), tol, aMin);
                }
                var field = new AlphaSizeField(pos, aj, a0, aMin, 0.25);

                // Record deterministic gate query points from serial W1
                var queryPts = new List<Vector3d>(50000);
                var w1Rec = new MeshAlphaWrap(mesh) {
                    RelativeAlpha = 40, RelativeOffset = 600, RefineMinAngleDegrees = 0, MaxThreads = 1,
                    AlphaField = p => { queryPts.Add(p); return field.At(p); }
                };
                if (!w1Rec.Compute()) throw new InvalidOperationException($"{name} d/{devDiv} w1Rec failed: {w1Rec.Status}");

                long xorHash = 0;
                long totalVis = 0;
                double atMs = Median5(() => {
                    long h = 0, visSum = 0;
                    for (int i = 0; i < queryPts.Count; ++i) {
                        double v = field.At(queryPts[i], out int vis);
                        h = (h * 1099511628211L) ^ BitConverter.DoubleToInt64Bits(v);
                        visSum += vis;
                    }
                    xorHash = h;
                    totalVis = visSum;
                });

                double w1Ms = Median5(() => {
                    var w1 = new MeshAlphaWrap(mesh) { RelativeAlpha = 40, RelativeOffset = 600, RefineMinAngleDegrees = 0, AlphaField = field.At };
                    if (!w1.Compute()) throw new InvalidOperationException($"{name} d/{devDiv} w1 failed: {w1.Status}");
                });

                int tets1 = 0, tets2 = 0;
                double tet1Ms = Median5(() => {
                    var tm = new MeshTetrahedralization(mesh) { RelativeAlpha = 40, RelativeOffset = 600, MaxSurfaceDeviation = maxDev, LocalAlphaPasses = 1 };
                    if (!tm.Compute() || tm.Result == null) throw new InvalidOperationException($"{name} d/{devDiv} tet1 failed: {tm.Status}");
                    tets1 = tm.Result.Tets.Count;
                });
                double tet2Ms = Median5(() => {
                    var tm = new MeshTetrahedralization(mesh) { RelativeAlpha = 40, RelativeOffset = 600, MaxSurfaceDeviation = maxDev, LocalAlphaPasses = 2 };
                    if (!tm.Compute() || tm.Result == null) throw new InvalidOperationException($"{name} d/{devDiv} tet2 failed: {tm.Status}");
                    tets2 = tm.Result.Tets.Count;
                });

                Console.WriteLine(string.Format(inv, "{0,-8} d/{1,-3} | {2,5} {3,6} | {4,6:F1} {5,6:F1} {6,16:X16} | {7,6:F1} | {8,7:F1} {9,6} | {10,7:F1} {11,6}",
                    name, devDiv, field.FineSamples, queryPts.Count, atMs, (double)totalVis / Math.Max(1, queryPts.Count), (ulong)xorHash, w1Ms, tet1Ms, tets1, tet2Ms, tets2));
            }
        }
        return 0;
    }
}
