using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using g3;

// Committed benchmark & large-scale differential verifier for Stage 3A (4A-1, ExactMeshBoolean patch cell-graph DFS).
// Measures per-patch ray casting (4A-1 OFF) vs patch cell-graph DFS (4A-1 ON) on dense104 (12, 24, 48, 96, 192 balls),
// verifying bit-exact Result equivalence on every run. Two adverse rows follow: many disjoint components (one exact anchor
// ray per component, so the cell graph saves no rays) and a coplanar grid of face-sharing boxes.
static class Program
{
    struct Ball { public Vector3d C; public double R; public Ball(Vector3d c, double r) { C = c; R = r; } }

    static DMesh3 MakeSphere(Vector3d c, double r, int edgeVerts = 5)
    {
        var m = new Sphere3Generator_NormalizedCube { EdgeVertices = edgeVerts, Radius = r }.Generate().MakeDMesh();
        MeshTransforms.Translate(m, c);
        return m;
    }

    static DMesh3[] MakeDense104(int n, int edgeVerts = 5)
    {
        double[] palette = { 0.60, 0.76, 0.775, 0.85, 0.90 };
        var rng = new Random(104);
        var balls = new List<Ball>(n) { new Ball(Vector3d.Zero, 0.85) };
        while (balls.Count < n) {
            double r = palette[rng.Next(palette.Length)];
            Ball anchor = balls[rng.Next(balls.Count)];
            double u = 2.0 * rng.NextDouble() - 1.0;
            double phi = 2.0 * Math.PI * rng.NextDouble();
            double s = Math.Sqrt(1.0 - u * u);
            var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u);
            double frac = 0.55 + 0.30 * rng.NextDouble();
            Vector3d c = anchor.C + dir * (frac * (anchor.R + r));
            if (balls.All(b => b.C.Distance(c) > 0.35 * Math.Min(b.R, r)))
                balls.Add(new Ball(c, r));
        }
        return balls.Select(b => MakeSphere(b.C, b.R, edgeVerts)).ToArray();
    }

    // count meshes, each holding perMesh disjoint spheres; all count * perMesh spheres are pairwise disjoint (one
    // cell-graph component, hence one anchor ray, per sphere).
    static DMesh3[] MakeDisjointSpheres(int count, int perMesh, int edgeVerts = 5)
    {
        var meshes = new DMesh3[count];
        int side = (int)Math.Ceiling(Math.Sqrt(count * perMesh));
        for (int m = 0; m < count; ++m) {
            var mesh = new DMesh3();
            var editor = new MeshEditor(mesh);
            for (int k = 0; k < perMesh; ++k) {
                int idx = k * count + m;
                editor.AppendMesh(MakeSphere(new Vector3d(3.0 * (idx % side), 3.0 * (idx / side), 0), 1.0, edgeVerts));
            }
            meshes[m] = mesh;
        }
        return meshes;
    }

    // n x n unit boxes, one mesh each, sharing their side faces (coplanar opposite stacks along every inner face).
    static DMesh3[] MakeBoxGrid(int n)
    {
        var meshes = new List<DMesh3>();
        for (int i = 0; i < n; ++i)
            for (int j = 0; j < n; ++j)
                meshes.Add(new GridBox3Generator { Box = new Box3d(new Vector3d(i + 0.5, j + 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)), EdgeVertices = 3 }.Generate().MakeDMesh());
        return meshes.ToArray();
    }

    static ulong HashMesh(DMesh3 mesh)
    {
        ulong h = 14695981039346656037UL;
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
        Mix((ulong)mesh.VertexCount);
        Mix((ulong)mesh.TriangleCount);
        foreach (int vid in mesh.VertexIndices()) {
            Vector3d p = mesh.GetVertex(vid);
            Mix((ulong)vid);
            Mix((ulong)BitConverter.DoubleToInt64Bits(p.x));
            Mix((ulong)BitConverter.DoubleToInt64Bits(p.y));
            Mix((ulong)BitConverter.DoubleToInt64Bits(p.z));
        }
        foreach (int tid in mesh.TriangleIndices()) {
            Index3i t = mesh.GetTriangle(tid);
            Mix((ulong)tid);
            Mix((ulong)t.a);
            Mix((ulong)t.b);
            Mix((ulong)t.c);
        }
        return h;
    }

    static long PhaseMs(Dictionary<string, long> d, string key)
    {
        return d.TryGetValue(key, out long v) ? v : 0;
    }

    static long CountVal(Dictionary<string, long> d, string key)
    {
        return d.TryGetValue(key, out long v) ? v : 0;
    }

    static void RunCase(string name, DMesh3[] meshes, int reps)
    {
        // Warm-up
        var warm = new ExactMeshBoolean(meshes, ExactMeshBoolean.Operations.Union);
        if (!warm.Compute()) throw new Exception($"{name} warmup failed: {warm.Error}");

        var offWinding = new List<double>();
        var onWinding = new List<double>();
        var offTotal = new List<double>();
        var onTotal = new List<double>();

        ulong hashOff = 0, hashOn = 0;
        long pieces = 0, patches = 0, cells = 0, anchors = 0, chainReused = 0, fast1 = 0, fast2 = 0, fallbacks = 0;

        for (int r = 0; r < reps; ++r) {
            var sw = Stopwatch.StartNew();
            var bOff = new ExactMeshBoolean(meshes, ExactMeshBoolean.Operations.Union);
            typeof(ExactMeshBoolean).GetField("CellGraphMinMeshes",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(bOff, int.MaxValue);
            if (!bOff.Compute()) throw new Exception($"{name} OFF failed: {bOff.Error}");
            sw.Stop();
            offTotal.Add(sw.Elapsed.TotalMilliseconds);
            offWinding.Add(PhaseMs(bOff.PhaseMilliseconds, "classification.winding_us") / 1000.0);
            hashOff = HashMesh(bOff.Result);
            pieces = CountVal(bOff.Counts, "pieces");
            patches = bOff.Patches;

            sw.Restart();
            var bOn = new ExactMeshBoolean(meshes, ExactMeshBoolean.Operations.Union);
            if (!bOn.Compute()) throw new Exception($"{name} ON failed: {bOn.Error}");
            sw.Stop();
            onTotal.Add(sw.Elapsed.TotalMilliseconds);
            onWinding.Add(PhaseMs(bOn.PhaseMilliseconds, "classification.winding_us") / 1000.0);
            hashOn = HashMesh(bOn.Result);
            cells = CountVal(bOn.Counts, "cell_graph_cells");
            anchors = CountVal(bOn.Counts, "cell_graph_anchors");
            chainReused = CountVal(bOn.Counts, "cell_graph_chain_reused");
            fast1 = CountVal(bOn.Counts, "cell_graph_fast1");
            fast2 = CountVal(bOn.Counts, "cell_graph_fast2");
            fallbacks = CountVal(bOn.Counts, "cell_graph_radial_fallbacks");

            if (hashOff != hashOn)
                throw new Exception($"{name} HASH MISMATCH: off={hashOff:x16} on={hashOn:x16}");
        }

        offWinding.Sort(); onWinding.Sort(); offTotal.Sort(); onTotal.Sort();
        int mid = reps / 2;
        double wOff = offWinding[mid], wOn = onWinding[mid];
        double tOff = offTotal[mid], tOn = onTotal[mid];
        double wSpeed = wOn > 0 ? wOff / wOn : 0;
        double tSpeed = tOn > 0 ? tOff / tOn : 0;

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "| {0} | {1} | {2} | {3} | {4} | {5:F1} ms | {6:F1} ms | {7:F2}x | {8:F1} ms | {9:F1} ms | {10:F2}x | {11} / {12} / {13} / {14} | {15:x16} |",
            name, pieces, patches, cells, anchors, wOff, wOn, wSpeed, tOff, tOn, tSpeed, chainReused, fast1, fast2, fallbacks, hashOn));
    }

    static void Main(string[] args)
    {
        int[] sizes = args.Length > 0
            ? args[0].Split(',').Select(int.Parse).ToArray()
            : new[] { 12, 24, 48, 96, 192 };
        int reps = args.Length > 1 ? int.Parse(args[1]) : 3;

        Console.WriteLine("| case | pieces | patches | cells | anchors | winding OFF | winding ON | winding speedup | total OFF | total ON | total speedup | chain / fast1 / fast2 / fallback | hash (bit-exact) |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---|");
        foreach (int n in sizes)
            RunCase($"dense104_{n}", MakeDense104(n), n >= 96 ? Math.Min(reps, 1) : reps);
        RunCase("disjoint_3x60", MakeDisjointSpheres(3, 60), Math.Max(reps, 5));
        RunCase("boxgrid_4x4", MakeBoxGrid(4), Math.Max(reps, 5));
    }
}
