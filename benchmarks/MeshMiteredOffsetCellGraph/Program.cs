using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using g3;
using gs;

// (#2040) Benchmark and differential check of the patch-level cell-graph classification in MeshMiteredOffset's exact boolean:
// per case, the offset with the cell graph off (CellGraphMinMeshes = int.MaxValue, the per-patch rays) against on (the default, 2 meshes and 64 patches),
// asserting a bit-identical result (FNV-1a over the vertex coordinates and the triangles). The internal switches are set by reflection.
// Usage: dotnet run --project benchmarks/MeshMiteredOffsetCellGraph -c Release -- [reps]
static class Program
{
    static readonly BindingFlags All = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    static ulong Hash(DMesh3 m)
    {
        ulong h = 14695981039346656037UL;
        void Mix(long v) { for (int i = 0; i < 8; ++i) { h ^= (ulong)((v >> (8 * i)) & 0xff); h *= 1099511628211UL; } }
        foreach (int v in m.VertexIndices()) { Vector3d p = m.GetVertex(v); Mix(BitConverter.DoubleToInt64Bits(p.x)); Mix(BitConverter.DoubleToInt64Bits(p.y)); Mix(BitConverter.DoubleToInt64Bits(p.z)); }
        foreach (int t in m.TriangleIndices()) { Index3i f = m.GetTriangle(t); Mix(f.a); Mix(f.b); Mix(f.c); }
        return h;
    }

    static DMesh3 Box() => new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(1, 1, 1)) }.Generate().MakeDMesh();
    static DMesh3 Sphere(int ev) => new Sphere3Generator_NormalizedCube { Radius = 1, EdgeVertices = ev }.Generate().MakeDMesh();

    static (double ms, ulong hash, bool used, int patches, int tris) Run(DMesh3 mesh, MeshMiteredOffset.OffsetModes mode, double d, bool cellGraph)
    {
        var op = new MeshMiteredOffset { Mesh = mesh, Mode = mode, Distance = d };
        typeof(MeshMiteredOffset).GetField("ConvexInsetEnabled", All).SetValue(op, false);
        typeof(MeshMiteredOffset).GetField("CellGraphMinMeshes", All).SetValue(op, cellGraph ? 2 : int.MaxValue);
        var sw = Stopwatch.StartNew();
        if (!op.Compute()) throw new Exception("failed: " + op.Error);
        double ms = sw.Elapsed.TotalMilliseconds;
        bool used = (bool)typeof(MeshMiteredOffset).GetField("UsedCellGraph", All).GetValue(op);
        int patches = (int)typeof(MeshMiteredOffset).GetField("BooleanPatches", All).GetValue(op);
        return (ms, Hash(op.Result), used, patches, op.Result.TriangleCount);
    }

    static void Main(string[] args)
    {
        int reps = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 3;
        var cases = new List<(string name, DMesh3 mesh, MeshMiteredOffset.OffsetModes mode, double d, int reps)> {
            ("box Inward d0.1", Box(), MeshMiteredOffset.OffsetModes.Inward, 0.1, reps * 3),
            ("box Outward d0.1", Box(), MeshMiteredOffset.OffsetModes.Outward, 0.1, reps * 3),
            ("sphere ev3 Inward d0.1", Sphere(3), MeshMiteredOffset.OffsetModes.Inward, 0.1, reps),
            ("sphere ev4 Inward d0.1", Sphere(4), MeshMiteredOffset.OffsetModes.Inward, 0.1, reps),
            ("sphere ev8 Inward d0.1", Sphere(8), MeshMiteredOffset.OffsetModes.Inward, 0.1, 1),
            ("sphere ev12 Inward d0.1", Sphere(12), MeshMiteredOffset.OffsetModes.Inward, 0.1, 1),
            ("sphere ev16 Inward d0.1", Sphere(16), MeshMiteredOffset.OffsetModes.Inward, 0.1, 1),
        };
        Console.WriteLine("| case | patches | result tris | off ms | on ms | speedup | identical |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---|");
        foreach (var c in cases) {
            Run(c.mesh, c.mode, c.d, false);   // warm-up
            var off = new List<double>(); var on = new List<double>();
            ulong hOff = 0, hOn = 0; int patches = 0, tris = 0; bool used = false;
            for (int r = 0; r < c.reps; ++r) {
                var a = Run(c.mesh, c.mode, c.d, false); off.Add(a.ms); hOff = a.hash;
                var b = Run(c.mesh, c.mode, c.d, true); on.Add(b.ms); hOn = b.hash; patches = b.patches; tris = b.tris; used = b.used;
            }
            off.Sort(); on.Sort();
            double mOff = off[off.Count / 2], mOn = on[on.Count / 2];
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "| {0} | {1}{2} | {3} | {4:F1} | {5:F1} | {6:F2}x | {7} |", c.name, patches, used ? "" : " (off)", tris, mOff, mOn, mOff / mOn, hOff == hOn ? "yes " + hOn.ToString("x16") : "NO"));
            if (hOff != hOn) Environment.ExitCode = 1;
        }
    }
}
