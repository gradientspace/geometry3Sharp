// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
// Mode "postpasses": median-of-5 benchmark for AlphaWrapSnapPass and AlphaWrapFeaturePass (serial W=0 vs
// deterministic independent-set rounds W=256 at MaxThreads=1 and MaxThreads=0) across normal (7k-26k tris)
// and large (67k-108k tris) procedural wraps. Managed allocations are measured process-wide across all threads
// via GC.GetTotalAllocatedBytes(true).
//
//   dotnet run -c Release --project benchmarks/SharpFeatureProbe -- postpasses
using System;
using System.Collections.Generic;
using System.Diagnostics;
using g3;
using gs;

static class PostPassRounds
{
    static DMesh3 MakeGear(int teeth = 24)
    {
        var pts = new List<Vector2d>();
        int steps = teeth * 4;
        for (int i = 0; i < steps; ++i) {
            double ang = 2 * Math.PI * i / steps;
            int phase = i % 4;
            double r = (phase == 1 || phase == 2) ? 10.0 : 8.2;
            pts.Add(new Vector2d(r * Math.Cos(ang), r * Math.Sin(ang)));
        }
        var poly = new Polygon2d(pts.ToArray());
        var pgen = new TriangulatedPolygonGenerator() { Polygon = new GeneralPolygon2d(poly) };
        pgen.Generate();
        DMesh3 baseMesh = pgen.MakeDMesh();
        var mesh = new DMesh3();
        int n = poly.VertexCount;
        int[] bot = new int[n], top = new int[n];
        for (int i = 0; i < n; ++i) {
            bot[i] = mesh.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            top[i] = mesh.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 4));
        }
        var mapBot = new Dictionary<int, int>();
        var mapTop = new Dictionary<int, int>();
        foreach (int vid in baseMesh.VertexIndices()) {
            Vector3d v = baseMesh.GetVertex(vid);
            int best = 0; double bestD = double.MaxValue;
            for (int i = 0; i < n; ++i) {
                double d = (new Vector2d(v.x, v.y) - poly[i]).LengthSquared;
                if (d < bestD) { bestD = d; best = i; }
            }
            mapBot[vid] = bot[best]; mapTop[vid] = top[best];
        }
        foreach (int tid in baseMesh.TriangleIndices()) {
            Index3i t = baseMesh.GetTriangle(tid);
            mesh.AppendTriangle(mapBot[t.a], mapBot[t.c], mapBot[t.b]);
            mesh.AppendTriangle(mapTop[t.a], mapTop[t.b], mapTop[t.c]);
        }
        for (int i = 0; i < n; ++i) {
            int j = (i + 1) % n;
            mesh.AppendTriangle(bot[i], bot[j], top[j]);
            mesh.AppendTriangle(bot[i], top[j], top[i]);
        }
        if (MeshMeasurements.VolumeArea(mesh, mesh.TriangleIndices(), mesh.GetVertex).x < 0)
            mesh.ReverseOrientation();
        return mesh;
    }

    static DMesh3 MakeThinPlate()
    {
        var g = new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(1, 1, 1e-3)), EdgeVertices = 8 };
        g.Generate();
        return g.MakeDMesh();
    }

    static DMesh3 MakeBumpySphere()
    {
        var g = new Sphere3Generator_NormalizedCube() { Radius = 1.0, EdgeVertices = 24 };
        g.Generate();
        DMesh3 m = g.MakeDMesh();
        foreach (int vid in m.VertexIndices()) {
            Vector3d v = m.GetVertex(vid);
            double bump = 1.0 + 0.12 * Math.Sin(6 * v.x) * Math.Cos(6 * v.y) * Math.Sin(6 * v.z);
            m.SetVertex(vid, v * bump);
        }
        return m;
    }

    static DMesh3 Unweld(DMesh3 src)
    {
        var dst = new DMesh3();
        foreach (int tid in src.TriangleIndices()) {
            Index3i t = src.GetTriangle(tid);
            int a = dst.AppendVertex(src.GetVertex(t.a));
            int b = dst.AppendVertex(src.GetVertex(t.b));
            int c = dst.AppendVertex(src.GetVertex(t.c));
            dst.AppendTriangle(a, b, c);
        }
        return dst;
    }

    static (double medMs, long medAllocKB, string extra) Bench5(Func<(double ms, long allocB, string info)> run)
    {
        run(); // warmup
        var times = new double[5];
        var allocs = new long[5];
        string lastInfo = "";
        for (int i = 0; i < 5; ++i) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var (ms, ab, info) = run();
            times[i] = ms;
            allocs[i] = ab;
            lastInfo = info;
        }
        Array.Sort(times);
        Array.Sort(allocs);
        return (times[2], allocs[2] / 1024, lastInfo);
    }

    static void BenchSnap(string label, DMesh3 input, DMesh3 rawWrap)
    {
        var tree = new DMeshAABBTree3(input, true);
        Console.WriteLine($"\n--- SnapPass: {label} (wrap V={rawWrap.VertexCount}, T={rawWrap.TriangleCount}) ---");
        var configs = new (string name, int win, int threads)[] {
            ("serial (W=0, T=1)", 0, 1),
            ("rounds (W=256, T=1)", 256, 1),
            ("rounds (W=256, T=all)", 256, 0),
        };
        double baseMs = 0;
        foreach (var cfg in configs) {
            var (ms, kb, info) = Bench5(() => {
                var copy = new DMesh3(rawWrap, true);
                long a0 = GC.GetTotalAllocatedBytes(true);
                var sw = Stopwatch.StartNew();
                var pass = new AlphaWrapSnapPass(copy, input) {
                    InputTree = tree, RoundWindow = cfg.win, MaxThreads = cfg.threads
                };
                bool ok = pass.Compute();
                sw.Stop();
                long a1 = GC.GetTotalAllocatedBytes(true);
                if (!ok) throw new InvalidOperationException("AlphaWrapSnapPass failed");
                return (sw.Elapsed.TotalMilliseconds, a1 - a0, $"full={pass.MovedFully}/{pass.Vertices} part={pass.MovedPartly} subr={pass.SubRoundsRun}");
            });
            if (baseMs == 0) baseMs = ms;
            Console.WriteLine($"  {cfg.name,-24} | med={ms,7:F1} ms ({baseMs / ms,4:F2}x) | alloc_all_threads={kb,6} KB | {info}");
        }
    }

    static void BenchFeature(string label, DMesh3 input, DMesh3 rawWrap, double alpha, double offset, bool varifold)
    {
        var tree = new DMeshAABBTree3(input, true);
        Console.WriteLine($"\n--- FeaturePass: {label} (wrap V={rawWrap.VertexCount}, T={rawWrap.TriangleCount}, vf={varifold}) ---");
        var configs = new (string name, int win, int threads)[] {
            ("serial (W=0, T=1)", 0, 1),
            ("rounds (W=256, T=1)", 256, 1),
            ("rounds (W=256, T=all)", 256, 0),
        };
        double baseMs = 0;
        foreach (var cfg in configs) {
            var (ms, kb, info) = Bench5(() => {
                var copy = new DMesh3(rawWrap, true);
                long a0 = GC.GetTotalAllocatedBytes(true);
                var sw = Stopwatch.StartNew();
                var pass = new AlphaWrapFeaturePass(copy, input, alpha, offset) {
                    InputTree = tree, VarifoldCreases = varifold, RoundWindow = cfg.win, MaxThreads = cfg.threads
                };
                bool ok = pass.Compute();
                sw.Stop();
                long a1 = GC.GetTotalAllocatedBytes(true);
                if (!ok) throw new InvalidOperationException("AlphaWrapFeaturePass failed");
                return (sw.Elapsed.TotalMilliseconds, a1 - a0, $"plane={pass.PlaneMoves} crease={pass.CreaseSnaps} split={pass.Splits} flip={pass.Flips} subr={pass.PlaneSubRounds}+{pass.CreaseSubRounds}");
            });
            if (baseMs == 0) baseMs = ms;
            Console.WriteLine($"  {cfg.name,-24} | med={ms,7:F1} ms ({baseMs / ms,4:F2}x) | alloc_all_threads={kb,6} KB | {info}");
        }
    }

    public static int Run(string[] args)
    {
        Console.WriteLine($"PostPassRounds: CPU cores={Environment.ProcessorCount}, OS={Environment.OSVersion}, alloc=GC.GetTotalAllocatedBytes(true) (process-wide across all threads)");

        DMesh3 gear = MakeGear(24);
        var wGearN = new MeshAlphaWrap(gear) { RelativeAlpha = 120, RelativeOffset = 1200 };
        wGearN.Compute();
        BenchSnap("Gear24 normal (a=d/120)", gear, wGearN.Result);
        BenchFeature("Gear24 normal (a=d/120)", gear, wGearN.Result, wGearN.UsedAlpha, wGearN.UsedOffset, false);

        DMesh3 gearSoup = Unweld(gear);
        BenchFeature("Gear24 soup normal (a=d/120)", gearSoup, wGearN.Result, wGearN.UsedAlpha, wGearN.UsedOffset, true);

        DMesh3 bumpy = MakeBumpySphere();
        var wBumpy = new MeshAlphaWrap(bumpy) { RelativeAlpha = 100, RelativeOffset = 1000 };
        wBumpy.Compute();
        BenchSnap("BumpySphere normal (a=d/100)", bumpy, wBumpy.Result);

        DMesh3 plate = MakeThinPlate();
        var wPlate = new MeshAlphaWrap(plate) { RelativeAlpha = 180, RelativeOffset = 1800 };
        wPlate.Compute();
        BenchSnap("ThinPlate large (a=d/180)", plate, wPlate.Result);
        BenchFeature("ThinPlate large (a=d/180)", plate, wPlate.Result, wPlate.UsedAlpha, wPlate.UsedOffset, false);

        var wGearL = new MeshAlphaWrap(gear) { RelativeAlpha = 250, RelativeOffset = 2500 };
        wGearL.Compute();
        BenchSnap("Gear24 large (a=d/250)", gear, wGearL.Result);
        BenchFeature("Gear24 large (a=d/250)", gear, wGearL.Result, wGearL.UsedAlpha, wGearL.UsedOffset, false);
        return 0;
    }
}
