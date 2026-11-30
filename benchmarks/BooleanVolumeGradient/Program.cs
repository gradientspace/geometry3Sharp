using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using Ops = g3.ExactMeshBoolean.Operations;

// Benchmark of BooleanVolumeGradient (README.md): the default ExactMeshBoolean path (before / after the change: the same
// inputs, the median of repeated runs), the boolean with RetainClassification, the volume gradient's own time,
// volumetric moments (V vs V+M1 vs V+M1+M2 + SE(3) pullback), and SkipMeshOutput (V and V+M1+M2).
//   dotnet run -c Release -- default [reps]           (also builds with -p:G3Before=true on the tree before the change)
//   dotnet run -c Release -- gradient [reps]
//   dotnet run -c Release -- moments [reps]
//   dotnet run -c Release -- skip-mesh [reps]
//   dotnet run -c Release -- skip-mesh-moments [reps]
static class Program
{
    static DMesh3 Sphere(int n, Vector3d scale, Vector3d shift)
    {
        DMesh3 m = new Sphere3Generator_NormalizedCube() { EdgeVertices = n, Radius = 1 }.Generate().MakeDMesh();
        foreach (int v in m.VertexIndices()) {
            Vector3d p = m.GetVertex(v);
            m.SetVertex(v, new Vector3d(p.x * scale.x, p.y * scale.y, p.z * scale.z) + shift);
        }
        return m;
    }

    static IEnumerable<(string name, DMesh3 a, DMesh3 b)> Cases()
    {
        foreach (int n in new[] { 16, 32 }) {
            DMesh3 a = Sphere(n, Vector3d.One, Vector3d.Zero);
            DMesh3 b = Sphere(n, new Vector3d(0.9, 0.8, 0.85), new Vector3d(0.53, 0.21, 0.17));
            yield return ($"spheres n={n} ({a.TriangleCount}+{b.TriangleCount} tris)", a, b);
        }
        // boxes with touching and flush faces (contact regions)
        DMesh3 box = new TrivialBox3Generator() { Box = new Box3d(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh();
        DMesh3 flush = new TrivialBox3Generator() { Box = new Box3d(new Vector3d(1, 0.5, 0.75), new Vector3d(0.5, 0.25, 0.25)) }.Generate().MakeDMesh();
        yield return ("boxes, flush faces", box, flush);
    }

    static double Median(List<double> x) { x.Sort(); return x[x.Count / 2]; }

    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "default";
        int reps = args.Length > 1 ? int.Parse(args[1]) : 11;
        bool isSkipMode = mode == "skip-mesh" || mode == "skip-mesh-moments";
        foreach (var (name, a, b) in Cases())
            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                var plain = new List<double>();
                var kept = new List<double>();
                var fullSteps = new List<double>();
                var skipped = new List<double>();
                var grad = new List<double>();
                var gradM1 = new List<double>();
                var gradM2 = new List<double>();
                var bytes = new List<long>();
                int pieces = 0, contacts = 0;
                for (int r = 0; r < reps + 1; ++r) {
                    var sw = new Stopwatch();
                    if (!isSkipMode) {
                        long m0 = GC.GetTotalAllocatedBytes(true);
                        sw.Restart();
                        var bo = new ExactMeshBoolean(a, b, op);
                        if (!bo.Compute()) { Console.WriteLine("failed: " + bo.Error); return 1; }
                        double t0 = sw.Elapsed.TotalMilliseconds;
                        long m1 = GC.GetTotalAllocatedBytes(true);
                        if (r > 0) { plain.Add(t0); bytes.Add(m1 - m0); }       // (the first run warms up the JIT)
                    }
#if !G3_BEFORE
                    if (mode == "gradient" || mode == "moments" || isSkipMode) {
                        sw.Restart();
                        var bk = new ExactMeshBoolean(a, b, op) { RetainClassification = true };
                        if (!bk.Compute()) { Console.WriteLine("failed: " + bk.Error); return 1; }
                        double t1 = sw.Elapsed.TotalMilliseconds;
                        sw.Restart();
                        var g = new BooleanVolumeGradient(bk) {
                            ComputeFirstMoment = mode == "skip-mesh-moments",
                            ComputeSecondMoment = mode == "skip-mesh-moments",
                        };
                        if (!g.Compute()) { Console.WriteLine("failed: " + g.Error); return 1; }
                        double t2 = sw.Elapsed.TotalMilliseconds;
                        if (r > 0) { kept.Add(t1); grad.Add(t2); fullSteps.Add(t1 + t2); }
                        pieces = bk.Counts.TryGetValue("pieces", out long p) ? (int)p : 0;
                        contacts = g.Contacts.Count;

                        if (mode == "moments") {
                            sw.Restart();
                            var g1 = new BooleanVolumeGradient(bk) { ComputeFirstMoment = true };
                            if (!g1.Compute()) { Console.WriteLine("failed M1: " + g1.Error); return 1; }
                            double tM1 = sw.Elapsed.TotalMilliseconds;

                            sw.Restart();
                            var g2 = new BooleanVolumeGradient(bk) { ComputeFirstMoment = true, ComputeSecondMoment = true };
                            if (!g2.Compute()) { Console.WriteLine("failed M2: " + g2.Error); return 1; }
                            _ = BooleanVolumeGradient.PullbackSE3(g2.Gradient[0], a, Vector3d.Zero, g2.GradientBound[0]);
                            _ = BooleanVolumeGradient.PullbackSE3(g2.Gradient[1], b, Vector3d.Zero, g2.GradientBound[1]);
                            double tM2 = sw.Elapsed.TotalMilliseconds;
                            if (r > 0) { gradM1.Add(tM1); gradM2.Add(tM2); }
                        } else if (isSkipMode) {
                            sw.Restart();
                            var bs = new ExactMeshBoolean(a, b, op) { RetainClassification = true, SkipMeshOutput = true };
                            if (!bs.Compute()) { Console.WriteLine("failed: " + bs.Error); return 1; }
                            var gs = new BooleanVolumeGradient(bs) {
                                ComputeFirstMoment = mode == "skip-mesh-moments",
                                ComputeSecondMoment = mode == "skip-mesh-moments",
                            };
                            if (!gs.Compute()) { Console.WriteLine("failed: " + gs.Error); return 1; }
                            double t3 = sw.Elapsed.TotalMilliseconds;
                            if (bs.Result != null
                                || BitConverter.DoubleToInt64Bits(gs.Volume) != BitConverter.DoubleToInt64Bits(g.Volume)
                                || BitConverter.DoubleToInt64Bits(gs.CenterOfMass.x) != BitConverter.DoubleToInt64Bits(g.CenterOfMass.x)
                                || BitConverter.DoubleToInt64Bits(gs.InertiaTensor.XX) != BitConverter.DoubleToInt64Bits(g.InertiaTensor.XX)
                                || gs.Contacts.Count != g.Contacts.Count) {
                                Console.WriteLine($"{mode} mismatch on {name} {op}");
                                return 1;
                            }
                            if (r > 0) skipped.Add(t3);
                        }
                    }
#endif
                }
                if (mode == "moments") {
                    double bMs = Median(plain), vMs = Median(grad), m1Ms = Median(gradM1), m2Ms = Median(gradM2);
                    Console.WriteLine($"{name,-34} {op,-12} pieces {pieces,6}  boolean {bMs,7:F1} ms  V {vMs,6:F1} ms ({100 * vMs / bMs,5:F1}%)  V+M1 {m1Ms,6:F1} ms ({100 * m1Ms / bMs,5:F1}%)  V+M1+M2 {m2Ms,6:F1} ms ({100 * m2Ms / bMs,5:F1}%)");
                } else if (isSkipMode) {
                    double fullStep = Median(fullSteps);
                    double skipStep = Median(skipped);
                    string label = mode == "skip-mesh-moments" ? "bool+V+M1+M2" : "bool+grad";
                    Console.WriteLine($"{name,-34} {op,-12} pieces {pieces,6}  full({label}) {fullStep,7:F1} ms  skip-mesh({label}) {skipStep,7:F1} ms  speedup {fullStep / skipStep,4:F2}x");
                } else if (mode == "gradient")
                    Console.WriteLine($"{name,-34} {op,-12} pieces {pieces,6}  boolean {Median(plain),8:F1} ms  retained {Median(kept),8:F1} ms ({100 * (Median(kept) / Median(plain) - 1),5:F1} %)  gradient {Median(grad),8:F1} ms ({100 * Median(grad) / Median(plain),5:F1} % of the boolean)  contacts {contacts}");
                else
                    Console.WriteLine($"{name,-34} {op,-12} boolean (default) median {Median(plain),8:F2} ms of {reps}, allocated min {bytes.Min()} max {bytes.Max()} bytes");
            }
        return 0;
    }
}
