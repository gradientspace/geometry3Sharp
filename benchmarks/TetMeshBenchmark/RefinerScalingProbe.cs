// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
// Mode "refinerscale": Stage-1 Delaunay refinement scaling benchmark (#2120) on the procedural L-shape
// (PolyCube 10x10x4 minus 5x5x4 corner, LocalDev1: RelativeOffset = 15 * RA, MaxSurfaceDeviation = diag / (3.75 * RA),
// LocalAlphaPasses = 1, Improve = true) at RelativeAlpha = 120, 200, 300, 400.
// Compares Fast-MT (MaxThreads = 0), Fast-1T (MaxThreads = 1), and optionally Legacy (UseFastRefiner = false, via "all")
// with exact bit-for-bit fingerprints and internal Stage-1 work counters.
//
//   dotnet run -c Release --project benchmarks/TetMeshBenchmark -- refinerscale [all] [ra ...]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using g3;
using gs;

static class RefinerScalingProbe
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static DMesh3 ProceduralLShape()
    {
        const int nx = 10, ny = 10, nz = 4;
        var m = new DMesh3();
        var vid = new Dictionary<(int, int, int), int>();
        int V(int x, int y, int z)
        {
            if (!vid.TryGetValue((x, y, z), out int id)) { id = m.AppendVertex(new Vector3d(x, y, z)); vid[(x, y, z)] = id; }
            return id;
        }
        void Quad(int a, int b, int c, int d) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
        bool S(int x, int y, int z) => x >= 0 && x < nx && y >= 0 && y < ny && z >= 0 && z < nz && !(x >= 5 && y >= 5);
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

    static long F(object box, string name) => (long)box.GetType().GetField(name).GetValue(box);

    static ulong Fingerprint(MeshTetrahedralization tet)
    {
        ulong h = 14695981039346656037UL;
        void Mix(ulong x) { h ^= x; h *= 1099511628211UL; }
        void MixD(double d) { Mix((ulong)BitConverter.DoubleToInt64Bits(d)); }
        Mix((ulong)tet.Status);
        Mix((ulong)tet.Result.Vertices.Count);
        foreach (var v in tet.Result.Vertices) { MixD(v.x); MixD(v.y); MixD(v.z); }
        Mix((ulong)tet.Result.Tets.Count);
        foreach (var t in tet.Result.Tets) { Mix((ulong)(uint)t.a); Mix((ulong)(uint)t.b); Mix((ulong)(uint)t.c); Mix((ulong)(uint)t.d); }
        Mix((ulong)tet.Result.BoundaryTriangles.Count);
        foreach (var b in tet.Result.BoundaryTriangles) { Mix((ulong)(uint)b.a); Mix((ulong)(uint)b.b); Mix((ulong)(uint)b.c); }
        var keys = new List<string>(tet.Counts.Keys);
        keys.Sort(StringComparer.Ordinal);
        foreach (string k in keys) {
            foreach (char ch in k) Mix(ch);
            Mix((ulong)tet.Counts[k]);
        }
        return h;
    }

    static ulong RunOne(string tag, DMesh3 mesh, double ra, bool fastRefiner, int maxThreads)
    {
        double diag = mesh.CachedBounds.DiagonalLength;
        var tet = new MeshTetrahedralization(mesh) {
            RelativeAlpha = ra,
            RelativeOffset = 15.0 * ra,
            MaxSurfaceDeviation = diag / (3.75 * ra),
            LocalAlphaPasses = 1,
            Improve = true,
            MaxThreads = maxThreads
        };
        FieldInfo fiFast = typeof(MeshTetrahedralization).GetField("UseFastRefiner", BindingFlags.Instance | BindingFlags.NonPublic);
        fiFast?.SetValue(tet, fastRefiner);
        var sw = Stopwatch.StartNew();
        bool ok = tet.Compute();
        double totS = sw.Elapsed.TotalSeconds;
        FieldInfo fiStats = typeof(MeshTetrahedralization).GetField("LastWorkStats", BindingFlags.Instance | BindingFlags.NonPublic);
        object s = fiStats?.GetValue(tet);
        long cavCalls = s != null ? F(s, "CavityCalls") : 0;
        long cavTot = s != null ? F(s, "CavitySizeTotal") : 0;
        long cavMax = s != null ? F(s, "CavitySizeMax") : 0;
        long insph = s != null ? F(s, "InSphereCallsTotal") : 0;
        long undos = s != null ? F(s, "UndoCalls") : 0;
        long trials = tet.Counts.TryGetValue("trial_insertions", out long tr) ? tr : 0;
        if (!ok || tet.Result == null) {
            Console.Error.WriteLine(string.Format(Inv, "{0,-12} RA={1,3:F0} FAILED status={2}", tag, ra, tet.Status));
            return 0;
        }
        ulong fp = Fingerprint(tet);
        Console.WriteLine(string.Format(Inv,
            "{0,-12} RA={1,3:F0} ok={2} | Tot={3,6:F2}s | WrapV={4,7:N0} Tets={5,7:N0} | trials={6,7:N0} undos={7,7:N0} avgCav={8,5:F1} maxCav={9,6:N0} inSph={10,6:F2}M | fp={11:X16}",
            tag, ra, ok, totS, tet.Wrap.Result.VertexCount, tet.Result.Tets.Count, trials, undos,
            1.0 * cavTot / Math.Max(1, cavCalls), cavMax, insph / 1e6, fp));
        return fp;
    }

    public static int Run(string[] args)
    {
        bool includeLegacy = false;
        var ras = new List<double>();
        for (int i = 1; i < args.Length; ++i) {
            if (args[i] == "all") includeLegacy = true;
            else if (double.TryParse(args[i], NumberStyles.Float, Inv, out double v) && v > 0 && !double.IsInfinity(v) && !double.IsNaN(v)) ras.Add(v);
            else {
                Console.Error.WriteLine("refinerscale: invalid argument '" + args[i] + "' (expected 'all' or positive finite relativeAlpha)");
                return 2;
            }
        }
        if (ras.Count == 0) ras.AddRange(new[] { 200.0, 300.0, 400.0 });
        DMesh3 lshape = ProceduralLShape();
        Console.WriteLine("ProcessorCount=" + Environment.ProcessorCount);
        // JIT + WorkerTeam warmup on the exact LocalDev1 path so the first timed row has no cold-start bias
        double warmDiag = lshape.CachedBounds.DiagonalLength;
        new MeshTetrahedralization(lshape) {
            RelativeAlpha = 40,
            RelativeOffset = 600,
            MaxSurfaceDeviation = warmDiag / (3.75 * 40),
            LocalAlphaPasses = 1,
            Improve = true,
            MaxThreads = 0
        }.Compute();

        int exit = 0;
        foreach (double ra in ras) {
            ulong fpMt = RunOne("Fast-MT(0)", lshape, ra, true, 0);
            ulong fp1t = RunOne("Fast-1T(1)", lshape, ra, true, 1);
            if (fpMt == 0 || fp1t == 0 || fpMt != fp1t) { Console.Error.WriteLine("MISMATCH Fast-MT vs Fast-1T at RA=" + ra); exit = 1; }
            if (includeLegacy) {
                ulong fpLeg = RunOne("Legacy(0)", lshape, ra, false, 0);
                if (fpLeg == 0 || fpMt != fpLeg) { Console.Error.WriteLine("MISMATCH Fast-MT vs Legacy at RA=" + ra); exit = 1; }
            }
        }
        return exit;
    }
}
