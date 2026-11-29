using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using g3;
using gs;

// Committed benchmark for SolidBooleanPipeline.BatchUnion (Plan 4A-2, replacing the scratch Spike 4A-2-0 probe).
// Procedural 24-case suite across 8 families (dense spheres, dense boxes, dense cylinders, helices, 3D lattices,
// chain boxes, and adversarial thin diagonal rods). Measures Off (single-pass) vs Auto vs ForceBatched:
// wall time, speedup, cleanliness, volume agreement, triangle count, and chosen route (with mean Sphere ^ PCA-OBB degree).
static class Program
{
    struct Ball { public Vector3d C; public double R; public Ball(Vector3d c, double r) { C = c; R = r; } }

    static DMesh3 MakeSphere(Vector3d c, double r, int edgeVerts = 5)
    {
        var m = new Sphere3Generator_NormalizedCube { EdgeVertices = edgeVerts, Radius = r }.Generate().MakeDMesh();
        MeshTransforms.Translate(m, c);
        return m;
    }

    static DMesh3 MakeRotBox(Vector3d c, Vector3d extents, Quaterniond q, int sub = 2)
    {
        var m = new GridBox3Generator { Box = new Box3d(Vector3d.Zero, extents), EdgeVertices = sub + 1 }.Generate().MakeDMesh();
        MeshTransforms.Rotate(m, Vector3d.Zero, q);
        MeshTransforms.Translate(m, c);
        return m;
    }

    static DMesh3 MakeRotCyl(Vector3d c, double r, double h, Quaterniond q, int slices = 16)
    {
        var m = new CappedCylinderGenerator { BaseRadius = (float)r, TopRadius = (float)r, Height = (float)h, Slices = slices }.Generate().MakeDMesh();
        MeshTransforms.Translate(m, new Vector3d(0, -0.5 * h, 0));
        MeshTransforms.Rotate(m, Vector3d.Zero, q);
        MeshTransforms.Translate(m, c);
        return m;
    }

    static Quaterniond RandRot(Random rng)
    {
        double u1 = rng.NextDouble(), u2 = rng.NextDouble() * 2.0 * Math.PI, u3 = rng.NextDouble() * 2.0 * Math.PI;
        double s1 = Math.Sqrt(1.0 - u1), s2 = Math.Sqrt(u1);
        var q = new Quaterniond(s1 * Math.Sin(u2), s1 * Math.Cos(u2), s2 * Math.Sin(u3), s2 * Math.Cos(u3));
        q.Normalize();
        return q;
    }

    static DMesh3[] MakeDenseSpheres(int n, int seed)
    {
        double[] palette = { 0.60, 0.76, 0.775, 0.85, 0.90 };
        var rng = new Random(seed);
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
        return balls.Select(b => MakeSphere(b.C, b.R)).ToArray();
    }

    static DMesh3[] MakeHelix(int n)
    {
        double[] radii = { 1.15, 1.08, 1.18, 1.05, 1.22 };
        var res = new DMesh3[n];
        for (int i = 0; i < n; ++i) {
            double theta = i * (2.0 * Math.PI / 3.6);
            double z = i * (2.5 / 3.6);
            res[i] = MakeSphere(new Vector3d(Math.Cos(theta), Math.Sin(theta), z), radii[i % radii.Length]);
        }
        return res;
    }

    static DMesh3[] MakeLattice(int side)
    {
        var list = new List<DMesh3>(side * side * side);
        const double step = 1.8;
        for (int x = 0; x < side; ++x)
            for (int y = 0; y < side; ++y)
                for (int z = 0; z < side; ++z)
                    list.Add(MakeSphere(new Vector3d(x * step, y * step, z * step), 1.0));
        return list.ToArray();
    }

    static DMesh3[] MakeDenseBoxes(int n, int seed)
    {
        var rng = new Random(seed);
        var centers = new List<Vector3d>(n) { Vector3d.Zero };
        var res = new List<DMesh3>(n) { MakeRotBox(Vector3d.Zero, new Vector3d(0.8, 0.65, 0.75), RandRot(rng), sub: 2) };
        while (res.Count < n) {
            Vector3d anchor = centers[rng.Next(centers.Count)];
            double u = 2.0 * rng.NextDouble() - 1.0;
            double phi = 2.0 * Math.PI * rng.NextDouble();
            double s = Math.Sqrt(1.0 - u * u);
            var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u);
            Vector3d c = anchor + dir * (0.7 + 0.4 * rng.NextDouble());
            if (centers.All(p => p.Distance(c) > 0.35)) {
                centers.Add(c);
                var ext = new Vector3d(0.55 + 0.35 * rng.NextDouble(), 0.55 + 0.35 * rng.NextDouble(), 0.55 + 0.35 * rng.NextDouble());
                res.Add(MakeRotBox(c, ext, RandRot(rng), sub: 2));
            }
        }
        return res.ToArray();
    }

    static DMesh3[] MakeChainBoxes(int n, int seed)
    {
        var rng = new Random(seed);
        var res = new DMesh3[n];
        for (int i = 0; i < n; ++i) {
            Vector3d c = new Vector3d(i * 1.1, Math.Sin(i * 0.4) * 0.3, Math.Cos(i * 0.4) * 0.3);
            res[i] = MakeRotBox(c, new Vector3d(0.8, 0.65, 0.7), RandRot(rng), sub: 2);
        }
        return res;
    }

    static DMesh3[] MakeDenseCyls(int n, int seed)
    {
        var rng = new Random(seed);
        var centers = new List<Vector3d>(n) { Vector3d.Zero };
        var res = new List<DMesh3>(n) { MakeRotCyl(Vector3d.Zero, 0.65, 1.6, RandRot(rng), 16) };
        while (res.Count < n) {
            Vector3d anchor = centers[rng.Next(centers.Count)];
            double u = 2.0 * rng.NextDouble() - 1.0;
            double phi = 2.0 * Math.PI * rng.NextDouble();
            double s = Math.Sqrt(1.0 - u * u);
            var dir = new Vector3d(s * Math.Cos(phi), s * Math.Sin(phi), u);
            Vector3d c = anchor + dir * (0.65 + 0.45 * rng.NextDouble());
            if (centers.All(p => p.Distance(c) > 0.35)) {
                centers.Add(c);
                res.Add(MakeRotCyl(c, 0.5 + 0.3 * rng.NextDouble(), 1.3 + 0.6 * rng.NextDouble(), RandRot(rng), 16));
            }
        }
        return res.ToArray();
    }

    static DMesh3[] MakeDiagRods(int n)
    {
        var res = new DMesh3[n];
        Quaterniond qBase = Quaterniond.AxisAngleD(new Vector3d(1, -1, 0).Normalized, 54.7356);
        Vector3d u = new Vector3d(1, -1, 0).Normalized;
        Vector3d v = new Vector3d(1, 1, -2).Normalized;
        int side = (int)Math.Ceiling(Math.Sqrt(n));
        int k = 0;
        for (int ix = 0; ix < side && k < n; ++ix) {
            for (int iy = 0; iy < side && k < n; ++iy) {
                Vector3d c = (ix - side * 0.5) * 0.32 * u + (iy - side * 0.5) * 0.32 * v;
                Quaterniond q = (k % 12 == 0)
                    ? Quaterniond.AxisAngleD(new Vector3d(1, 1, 0).Normalized, 54.7)
                    : qBase;
                res[k++] = MakeRotCyl(c, 0.14, 12.0, q, 12);
            }
        }
        return res;
    }

    static double SignedVolume(DMesh3 m)
    {
        Vector3d origin = Vector3d.Zero;
        bool haveOrigin = false;
        double v = 0;
        foreach (int tid in m.TriangleIndices()) {
            Index3i t = m.GetTriangle(tid);
            if (!haveOrigin) {
                origin = m.GetVertex(t.a);
                haveOrigin = true;
            }
            Vector3d a = m.GetVertex(t.a) - origin;
            Vector3d b = m.GetVertex(t.b) - origin;
            Vector3d c = m.GetVertex(t.c) - origin;
            v += a.Dot(b.Cross(c));
        }
        return v / 6.0;
    }

    static string ExtractRouteTag(SolidBooleanReport r)
    {
        foreach (SolidBooleanRouteStep s in r.Route) {
            if (s.Name == "BatchUnion") {
                string kind = s.Change.Contains("Morton-ordered batches") ? "batched" : "single";
                int idx = s.Reason.IndexOf("degree = ", StringComparison.Ordinal);
                if (idx >= 0) {
                    string tail = s.Reason.Substring(idx + 9);
                    int end = tail.IndexOfAny(new[] { ' ', ')' });
                    string deg = end > 0 ? tail.Substring(0, end) : tail;
                    return kind + " (deg=" + deg + ")";
                }
                return kind;
            }
        }
        return "single (N<24)";
    }

    static (double ms, bool clean, double vol, int tris, string route) RunMode(
        DMesh3[] parts, SolidBooleanPipeline.BatchUnionModes mode,
        SolidBooleanPipeline.VerificationModes verify = SolidBooleanPipeline.VerificationModes.None)
    {
        var sw = Stopwatch.StartNew();
        var p = new SolidBooleanPipeline(parts, ExactMeshBoolean.Operations.Union) {
            BatchUnion = mode,
            Verification = verify
        };
        bool ok = p.Compute();
        sw.Stop();
        bool clean = ok && p.Report.Clean;
        double vol = (ok && p.Result != null) ? SignedVolume(p.Result) : double.NaN;
        int tris = (ok && p.Result != null) ? p.Result.TriangleCount : 0;
        return (sw.Elapsed.TotalMilliseconds, clean, vol, tris, ExtractRouteTag(p.Report));
    }

    static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string filter = null;
        bool includeForced = true;
        bool verifyMode = false;
        foreach (string a in args) {
            if (a.StartsWith("--filter=", StringComparison.OrdinalIgnoreCase))
                filter = a.Substring("--filter=".Length);
            else if (a.Equals("--no-force", StringComparison.OrdinalIgnoreCase))
                includeForced = false;
            else if (a.Equals("--verify", StringComparison.OrdinalIgnoreCase))
                verifyMode = true;
        }

        // Warmup JIT
        RunMode(MakeDenseBoxes(4, 1), SolidBooleanPipeline.BatchUnionModes.Off);
        RunMode(MakeDenseBoxes(4, 1), SolidBooleanPipeline.BatchUnionModes.ForceBatched,
            verifyMode ? (SolidBooleanPipeline.VerificationModes.Standard | SolidBooleanPipeline.VerificationModes.InputIntentGuard) : SolidBooleanPipeline.VerificationModes.None);

        var cases = new List<(string name, bool expectBatched, Func<DMesh3[]> make)> {
            ("dense104_12",     false, () => MakeDenseSpheres(12, 104)),
            ("dense104_24",     false, () => MakeDenseSpheres(24, 104)),
            ("dense104_48",     true,  () => MakeDenseSpheres(48, 104)),
            ("dense104_96",     true,  () => MakeDenseSpheres(96, 104)),
            ("dense104_144",    true,  () => MakeDenseSpheres(144, 104)),
            ("dense104_192",    true,  () => MakeDenseSpheres(192, 104)),
            ("dense103_48",     true,  () => MakeDenseSpheres(48, 103)),
            ("dense103_96",     true,  () => MakeDenseSpheres(96, 103)),
            ("helix_96",        false, () => MakeHelix(96)),
            ("helix_192",       false, () => MakeHelix(192)),
            ("lattice_64",      false, () => MakeLattice(4)),
            ("lattice_125",     false, () => MakeLattice(5)),
            ("lattice_216",     false, () => MakeLattice(6)),
            ("dense_boxes_24",  true,  () => MakeDenseBoxes(24, 42)),
            ("dense_boxes_48",  true,  () => MakeDenseBoxes(48, 42)),
            ("dense_boxes_96",  true,  () => MakeDenseBoxes(96, 42)),
            ("dense_boxes_144", true,  () => MakeDenseBoxes(144, 42)),
            ("chain_boxes_96",  false, () => MakeChainBoxes(96, 42)),
            ("chain_boxes_192", false, () => MakeChainBoxes(192, 42)),
            ("dense_cyls_24",   true,  () => MakeDenseCyls(24, 42)),
            ("dense_cyls_48",   true,  () => MakeDenseCyls(48, 42)),
            ("dense_cyls_96",   true,  () => MakeDenseCyls(96, 42)),
            ("diag_rods_64",    false, () => MakeDiagRods(64)),
            ("diag_rods_144",   false, () => MakeDiagRods(144)),
        };

        if (verifyMode) {
            const int reps = 5;
            var eqTopo = SolidBooleanPipeline.VerificationModes.ExactQuantities | SolidBooleanPipeline.VerificationModes.TopologyPreservation;
            var strict = SolidBooleanPipeline.VerificationModes.Standard | SolidBooleanPipeline.VerificationModes.InputIntentGuard;
            Console.WriteLine($"# SolidBooleanBatchUnion --verify (median of {reps} interleaved runs, {Environment.Version}, {Environment.ProcessorCount} logical cores)");
            Console.WriteLine("| Case | N | Auto None ms | Auto EQ+Topo ms | EQ+Topo overhead | Auto Strict ms | Strict overhead | Clean |");
            Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---|");
            int vFail = 0;
            foreach (var (name, expectBatched, make) in cases) {
                if (!expectBatched)
                    continue;
                if (filter != null && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                DMesh3[] parts = make();
                var noneTimes = new double[reps];
                var eqTimes = new double[reps];
                var strictTimes = new double[reps];
                bool ok = true;
                // Interleaved rounds (alternating order across rounds to reduce thermal/GC drift)
                for (int r = 0; r < reps; ++r) {
                    (double ms, bool clean, double vol, int tris, string route) rNone, rEq, rStrict;
                    if ((r & 1) == 0) {
                        rNone = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Auto, SolidBooleanPipeline.VerificationModes.None);
                        rEq = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Auto, eqTopo);
                        rStrict = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Auto, strict);
                    } else {
                        rStrict = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Auto, strict);
                        rEq = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Auto, eqTopo);
                        rNone = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Auto, SolidBooleanPipeline.VerificationModes.None);
                    }
                    noneTimes[r] = rNone.ms;
                    eqTimes[r] = rEq.ms;
                    strictTimes[r] = rStrict.ms;
                    ok &= rNone.clean && rEq.clean && rStrict.clean
                        && rNone.route.StartsWith("batched", StringComparison.Ordinal)
                        && rEq.route.StartsWith("batched", StringComparison.Ordinal)
                        && rStrict.route.StartsWith("batched", StringComparison.Ordinal)
                        && rNone.tris == rEq.tris && rNone.tris == rStrict.tris;
                }
                if (!ok) vFail++;
                Array.Sort(noneTimes);
                Array.Sort(eqTimes);
                Array.Sort(strictTimes);
                double mNone = noneTimes[reps / 2];
                double mEq = eqTimes[reps / 2];
                double mStrict = strictTimes[reps / 2];
                double eqPct = mNone > 0 ? 100.0 * (mEq - mNone) / mNone : 0;
                double stPct = mNone > 0 ? 100.0 * (mStrict - mNone) / mNone : 0;
                Console.WriteLine($"| {name} | {parts.Length} | {mNone:F0} | {mEq:F0} | {eqPct:+0.0;-0.0}% | {mStrict:F0} | {stPct:+0.0;-0.0}% | {(ok ? "OK" : "FAIL")} |");
            }
            Console.WriteLine($"# Failures: {vFail}");
            return vFail == 0 ? 0 : 1;
        }

        Console.WriteLine($"# SolidBooleanBatchUnion ({Environment.Version}, {Environment.ProcessorCount} logical cores)");
        Console.WriteLine("| Case | N | Off ms | Auto ms | Auto/Off | Force ms | Force/Off | Auto route | Off tris | Auto tris | Vol rel err | Clean |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---|");

        int failures = 0;
        foreach (var (name, expectBatched, make) in cases) {
            if (filter != null && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            DMesh3[] parts = make();
            var rOff = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Off);
            var rAuto = RunMode(parts, SolidBooleanPipeline.BatchUnionModes.Auto);
            (double ms, bool clean, double vol, int tris, string route) rForce = includeForced
                ? RunMode(parts, SolidBooleanPipeline.BatchUnionModes.ForceBatched)
                : (0.0, true, rOff.vol, 0, "-");

            double relErr = Math.Abs(rAuto.vol - rOff.vol) / Math.Max(1.0, Math.Abs(rOff.vol));
            double forceRelErr = includeForced ? Math.Abs(rForce.vol - rOff.vol) / Math.Max(1.0, Math.Abs(rOff.vol)) : 0.0;
            bool actualBatched = rAuto.route.StartsWith("batched", StringComparison.Ordinal);
            bool routeOk = actualBatched == expectBatched;
            bool ok = rOff.clean && rAuto.clean && rForce.clean && relErr < 1e-9 && forceRelErr < 1e-9 && routeOk;
            if (!ok) failures++;

            double autoRatio = rOff.ms > 0 ? rAuto.ms / rOff.ms : 0;
            double forceRatio = (includeForced && rOff.ms > 0) ? rForce.ms / rOff.ms : 0;
            string forceMsStr = includeForced ? $"{rForce.ms:F0}" : "-";
            string forceRatioStr = includeForced ? $"{forceRatio:F2}x" : "-";
            Console.WriteLine($"| {name} | {parts.Length} | {rOff.ms:F0} | {rAuto.ms:F0} | {autoRatio:F2}x | {forceMsStr} | {forceRatioStr} | {rAuto.route} | {rOff.tris} | {rAuto.tris} | {relErr:E1} | {(ok ? "OK" : "FAIL")} |");
        }

        Console.WriteLine($"# Failures: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
