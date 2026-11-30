// Time and allocated bytes of MeshWallThickness (Ray, InscribedSphere) and of a bare NextBoxF traversal on procedural
// meshes. Usage: dotnet run --project benchmarks/WallThicknessBenchmark -c Release [-- <runs>]
// The checksum is a hash of the bits of every thickness value: it must agree between two builds that give the same result.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;

static class Program
{
    static DMesh3 Ball(int ev, Vector3d c)
    {
        DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = ev }.Generate().MakeDMesh();
        MeshTransforms.Translate(m, c);
        return m;
    }
    static DMesh3 Box(Vector3d ext, int ev, Vector3d c)
    {
        DMesh3 m = new GridBox3Generator() { Box = new Box3d(Vector3d.Zero, ext), EdgeVertices = ev }.Generate().MakeDMesh();
        MeshTransforms.Translate(m, c);
        return m;
    }

    static long Hash(double[] a)
    {
        long h = 1469598103934665603L;
        if (a != null) foreach (double d in a) h = (h ^ BitConverter.DoubleToInt64Bits(d)) * 1099511628211L;
        return h;
    }

    static (double ms, double mb, long sum) Once(Func<long> f)
    {
        GC.Collect(); GC.WaitForPendingFinalizers();
        long a0 = GC.GetTotalAllocatedBytes(true);
        var sw = Stopwatch.StartNew();
        long s = f();
        sw.Stop();
        long a1 = GC.GetTotalAllocatedBytes(true);
        return (sw.Elapsed.TotalMilliseconds, (a1 - a0) / 1048576.0, s);
    }

    static void Report(string name, string what, int runs, Func<long> f)
    {
        Once(f);   // warm-up
        var r = new List<(double ms, double mb, long sum)>();
        for (int i = 0; i < runs; ++i) r.Add(Once(f));
        var ms = r.Select(x => x.ms).OrderBy(x => x).ToList();
        var mb = r.Select(x => x.mb).OrderBy(x => x).ToList();
        Console.WriteLine($"{name,-22} {what,-16} ms median {ms[ms.Count / 2],8:F1} min {ms[0],8:F1} max {ms[^1],8:F1} | allocMB median {mb[mb.Count / 2],9:F2} min {mb[0],9:F2} max {mb[^1],9:F2} | checksum {r[0].sum:X}");
    }

    static void Main(string[] args)
    {
        int runs = args.Length > 0 ? int.Parse(args[0]) : 7;
        Console.WriteLine($"runtime {Environment.Version} procs {Environment.ProcessorCount} runs {runs} (median after one warm-up)");
        var cases = new (string, DMesh3)[] {
            ("ball 4k", Ball(20, Vector3d.Zero)),
            ("ball 17k", Ball(39, Vector3d.Zero)),
            ("slab 5x5x0.25", Box(new Vector3d(5, 5, 0.25), 20, Vector3d.Zero)),
            ("bar 5x0.5x0.5", Box(new Vector3d(5, 0.5, 0.5), 20, Vector3d.Zero)),
            ("ball 4k UTM", Ball(20, new Vector3d(500000.25, 5642000.5, 340))),
        };
        foreach (var (name, m) in cases) {
            foreach (var method in new[] { MeshWallThickness.Methods.Ray, MeshWallThickness.Methods.InscribedSphere }) {
                var mm = m;
                Report($"{name} ({mm.TriangleCount})", method.ToString(), runs, () => {
                    var w = new MeshWallThickness(mm) { Method = method };
                    w.Compute();
                    return Hash(w.VertexThickness) ^ Hash(w.TriangleThickness);
                });
            }
        }
        // bare traversal through NextBoxF (float boxes) and through NextBoxDF (exact double boxes)
        DMesh3 ball = cases[0].Item2;
        var tree = new DMeshAABBTree3(ball, true);
        foreach (bool dbl in new[] { false, true })
            Report($"ball 4k ({ball.TriangleCount})", dbl ? "traverse x200 DF" : "traverse x200 F", runs, () => {
                long boxes = 0;
                for (int k = 0; k < 200; ++k)
                    tree.DoTraversal(new DMeshAABBTree3.TreeTraversal() {
                        NextBoxF = dbl ? (Func<AxisAlignedBox3f, int, bool>)null : (b, d) => { ++boxes; return true; },
                        NextBoxDF = dbl ? (Func<AxisAlignedBox3d, int, bool>)((b, d) => { ++boxes; return true; }) : null,
                        NextTriangleF = (ti) => { }
                    });
                return boxes;
            });
    }
}
