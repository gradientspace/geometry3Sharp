using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace Meshing2Acceptance
{
    /// <summary>
    /// The quality statistics of the 2D quality mesher (step 0 of the grading work, docs/design/MESHING2D_GRADING.md section 5):
    /// per case and minimum angle the triangle and vertex counts, the smallest and largest angle, an angle histogram (share of
    /// triangles with a smallest angle below 20 / 30 degrees, a largest angle above 90 / 120 / 150 degrees), the mesher time (median
    /// of --repeats), the oracle's verdict and, for the cluster cases, the vertices per octave of distance from the cluster.
    /// The reference column holds only the rows of MESHING2D_REFERENCE_COMPARISON.md and MESHING2D_GRADING.md.
    ///
    /// Usage: angles [--cases f-11/a,...|all] [--angles case,20,30,33] [--repeats 3] [--no-oracle] [--mode constrained] [--seconds 60] [--reduce] [--smooth n] [--coarsen rounds] [--coarsen-local] [--max-angle d]
    /// "case" in --angles is the case's own minimum angle.
    /// </summary>
    static class AngleStats
    {
        /// <summary> the reference rows (triangles, vertices; null if not recorded) by case and angle, from the two design notes </summary>
        static readonly Dictionary<(string, double), (int t, int? v)> Reference = new Dictionary<(string, double), (int, int?)> {
            { ("f-11/a", 20), (108, null) },     // MESHING2D_GRADING.md section 1
            { ("f-11/b", 20), (205, null) },
            { ("f-40/angle-33.75", 33.75), (130, 80) },  // MESHING2D_REFERENCE_COMPARISON.md section 3
            { ("f-44", 20), (12, 12) },
            { ("f-48/a", 25), (12, 11) }, { ("f-48/b", 25), (12, 11) }, { ("f-48/c", 25), (12, 11) },
            { ("f-23/angle-0", 0), (313, 170) }, { ("f-23/angle-20", 20), (312, 173) }, { ("f-23/angle-30", 30), (303, 175) },
            { ("f-34", 0), (1613, 833) },
        };

        static readonly string[] DefaultCases = {
            "f-11/a", "f-11/b", "f-11/c", "f-11/d", "f-40/angle-33.75", "f-23/angle-20", "f-34", "f-44", "f-48/a", "f-48/b", "f-48/c",
            "p/cluster-10", "p/cluster-30", "p/pair-24", "p/slit-16", "p/random-64", "p/comb-8",
        };

        /// <summary> procedural inputs (nothing committed): name, input, the cluster centre for the octave count (or null) </summary>
        static (Mesh2Input input, double[] centre, double eps)? Procedural(string id)
        {
            string[] p = id.Substring(2).Split('-');
            int k = int.Parse(p[1], CultureInfo.InvariantCulture);
            double e = Math.Pow(2, -k);
            switch (p[0]) {
                case "cluster":   // f-11's shape at 2^-k: three points at the centre of the unit square
                    return (new B().Square(1).Point(0.5, 0.5).Point(0.5 + e, 0.5).Point(0.5, 0.5 + e).Min(20).Build(), new[] { 0.5, 0.5 }, e);
                case "area":      // the unit square refined to area 1/k (about 1.7 k triangles): the cost of coarsening by size
                    return (new B().Square(1).Area(1.0 / k).Build(), null, 1);
                case "pair":      // two points 2^-k apart, off centre: a single small feature
                    return (new B().Square(1).Point(0.3, 0.4).Point(0.3 + e, 0.4).Min(20).Build(), new[] { 0.3, 0.4 }, e);
                case "slit":      // a hole of width 2^-k and length 1/2: grading across a long thin feature
                    return (new B().Square(1).Hole(0.25, 0.5, 0.75, 0.5, 0.75, 0.5 + e, 0.25, 0.5 + e).Min(20).Build(), null, e);
                case "random":    // k random integer points in a 64 x 64 square (the generator of the catalogue, seed 7)
                    return (new B().Square(64).RandomPoints(64, k, 7).Min(20).Build(), null, 1);
                case "comb":      // k teeth of width 1/16 and gaps 1/16 on a bar: many short features at one scale
                {
                    var xy = new List<double> { 0, 0, 4, 0, 4, 1 };
                    for (int i = k - 1; i >= 0; --i) {
                        double x0 = 0.5 + i * 0.25;
                        xy.AddRange(new[] { x0 + 1.0 / 16, 1, x0 + 1.0 / 16, 2, x0, 2, x0, 1 });
                    }
                    xy.AddRange(new double[] { 0, 1 });
                    return (new B().Outer(xy.ToArray()).Min(20).Build(), null, 1);
                }
            }
            throw new FormatException("unknown procedural case " + id);
        }

        sealed class Stats
        {
            public int T, V;
            public double MinA = 180, MaxA, MedianMin;
            public int Below20, Below30, Above90, Above120, Above150;
        }

        static Stats Measure(Mesh2Output o)
        {
            var s = new Stats { T = o.Triangles.Length, V = o.VX.Length };
            var mins = new List<double>(s.T);
            foreach (var t in o.Triangles) {
                double a = 0, b = 0;
                Angles(o, t, ref a, ref b);
                mins.Add(a);
                s.MinA = Math.Min(s.MinA, a); s.MaxA = Math.Max(s.MaxA, b);
                if (a < 20) ++s.Below20;
                if (a < 30) ++s.Below30;
                if (b > 90) ++s.Above90;
                if (b > 120) ++s.Above120;
                if (b > 150) ++s.Above150;
            }
            mins.Sort();
            s.MedianMin = mins.Count > 0 ? mins[mins.Count / 2] : 0;
            return s;
        }

        /// <summary> smallest and largest angle in degrees, by the law of cosines on the doubles (a statistic, not a judgement) </summary>
        static void Angles(Mesh2Output o, int[] t, ref double min, ref double max)
        {
            min = 180; max = 0;
            for (int i = 0; i < 3; ++i) {
                int a = t[i], b = t[(i + 1) % 3], c = t[(i + 2) % 3];
                double ux = o.VX[b] - o.VX[a], uy = o.VY[b] - o.VY[a], vx = o.VX[c] - o.VX[a], vy = o.VY[c] - o.VY[a];
                double ang = Math.Atan2(Math.Abs(ux * vy - uy * vx), ux * vx + uy * vy) * 180 / Math.PI;
                min = Math.Min(min, ang); max = Math.Max(max, ang);
            }
        }

        /// <summary> vertices per octave of distance from the centre, over the octaves from 4 eps to 1/4 (inside the square) </summary>
        static double PerOctave(Mesh2Output o, double[] c, double eps)
        {
            int lo = (int)Math.Ceiling(Math.Log(4 * eps, 2)), hi = -2;
            if (hi <= lo) return double.NaN;
            int n = 0;
            for (int v = 0; v < o.VX.Length; ++v) {
                double d = Math.Sqrt((o.VX[v] - c[0]) * (o.VX[v] - c[0]) + (o.VY[v] - c[1]) * (o.VY[v] - c[1]));
                if (d >= Math.Pow(2, lo) && d < Math.Pow(2, hi)) ++n;
            }
            return n / (double)(hi - lo);
        }

        public static int Run(string[] args, Func<string[], string, string> arg)
        {
            string casesArg = arg(args, "--cases");
            var ids = casesArg == null ? DefaultCases
                : casesArg == "all" ? Catalogue.Rows().Where(r => r.Case != null && r.Case.Milestone == Milestone.M3 && r.State == CaseState.Covered && !r.Slow).Select(r => r.Case.Id).ToArray()
                : casesArg.Split(',');
            var angles = (arg(args, "--angles") ?? "case,20,30,33").Split(',');
            int repeats = int.Parse(arg(args, "--repeats") ?? "3", CultureInfo.InvariantCulture);
            int seconds = int.Parse(arg(args, "--seconds") ?? "60", CultureInfo.InvariantCulture);
            bool judge = !args.Contains("--no-oracle");
            string mode = arg(args, "--mode");
            // the existing post-passes (O14 reduction, O15 smoothing), for comparison
            bool reduce = args.Contains("--reduce");
            int smooth = int.Parse(arg(args, "--smooth") ?? "0", CultureInfo.InvariantCulture);
            string maxArg = arg(args, "--max-angle");
            double? maxAngle = maxArg == null ? (double?)null : double.Parse(maxArg, CultureInfo.InvariantCulture);
            QualityMesh2Candidate.CoarseningRoundsForBenchmarks = int.Parse(arg(args, "--coarsen") ?? "0", CultureInfo.InvariantCulture);
            QualityMesh2Candidate.CoarseningLocalForBenchmarks = args.Contains("--coarsen-local");
            if (mode != null && mode != "constrained") { Console.Error.WriteLine("--mode: only \"constrained\" is known"); return 2; }
            string F(double x, string f = "F1") => double.IsNaN(x) ? "" : x.ToString(f, CultureInfo.InvariantCulture);
            string Pct(int k, int n) => n == 0 ? "" : (100.0 * k / n).ToString("F1", CultureInfo.InvariantCulture);
            Console.WriteLine("| case | angle | T | V | ref T / V | T / ref | min ∠ | median min ∠ | max ∠ | % <20 | % <30 | % >90 | % >120 | % >150 | V / octave | ms | verdict |");
            Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|");
            int bad = 0;
            foreach (string id in ids) {
                Mesh2Input input; double[] centre = null; double eps = 0; OracleExpect expect = null;
                if (id.StartsWith("p/", StringComparison.Ordinal)) {
                    var p = Procedural(id).Value;
                    input = p.input; centre = p.centre; eps = p.eps;
                } else {
                    var row = Catalogue.Rows().FirstOrDefault(r => r.Case != null && string.Equals(r.Case.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (row == null) { Console.WriteLine("no case " + id); return 2; }
                    input = row.Case.Input; expect = row.Case.Expect;
                    if (id.StartsWith("f-11/", StringComparison.OrdinalIgnoreCase)) {
                        centre = new[] { 0.5, 0.5 };
                        eps = Math.Abs(input.X[input.X.Length - 2] - 0.5);
                    }
                }
                double? own = input.MinAngleDeg;
                int? ownLimit = input.SteinerLimit;
                bool ownCq = input.ConstrainedQuality, ownReduce = input.ReduceSteiner;
                int ownSmooth = input.SmoothingPasses;
                double? ownMax = input.MaxAngleDeg;
                var done = new HashSet<double>();
                foreach (string a in angles) {
                    double? deg = a == "case" ? own : double.Parse(a, CultureInfo.InvariantCulture);
                    if (!done.Add(deg ?? -1)) continue;
                    input.MinAngleDeg = deg;
                    input.SteinerLimit = ownLimit ?? 200000;
                    input.ConstrainedQuality = ownCq || (mode != null && !input.Conforming);
                    input.ReduceSteiner = ownReduce || reduce;
                    if (maxAngle != null) input.MaxAngleDeg = maxAngle;
                    input.SmoothingPasses = Math.Max(ownSmooth, smooth);
                    try {
                        var times = new List<double>();
                        Mesh2Output o = null; Exception error = null;
                        for (int r = 0; r < Math.Max(1, repeats) && error == null; ++r) {
                            var sw = Stopwatch.StartNew();
                            var thread = new System.Threading.Thread(() => { try { o = new QualityMesh2Candidate().Run(input); } catch (Exception e) { error = e; } }, 256 << 20);
                            thread.IsBackground = true;
                            thread.Start();
                            if (!thread.Join(seconds * 1000)) { error = new TimeoutException(seconds + " s"); break; }
                            times.Add(sw.Elapsed.TotalMilliseconds);
                        }
                        string label = deg == null ? "-" : F(deg.Value, "G4");
                        if (error != null) { Console.WriteLine("| " + id + " | " + label + " | " + error.GetType().Name + ": " + error.Message + " |"); ++bad; continue; }
                        if (o.Status != Mesh2Status.Success) { Console.WriteLine("| " + id + " | " + label + " | " + o.Status + " " + o.FailureKind + " |"); ++bad; continue; }
                        times.Sort();
                        var s = Measure(o);
                        string verdict = "";
                        if (judge) {
                            if (s.V > 60000) verdict = "not judged (size)";
                            else {
                                var report = Oracle.Check(input, o, expect ?? new OracleExpect { Milestone = Milestone.M3 });
                                verdict = report.Ok ? "ok" : "FAIL";
                                if (!report.Ok) ++bad;
                            }
                            if (o.SteinerLimitReached) verdict += ", Steiner limit";
                        }
                        string refText = "", ratio = "";
                        if (deg != null && mode == null && Reference.TryGetValue((id.ToLowerInvariant(), deg.Value), out var rf)) {
                            refText = rf.t + " / " + (rf.v?.ToString(CultureInfo.InvariantCulture) ?? "?");
                            ratio = F(s.T / (double)rf.t, "F2");
                        }
                        Console.WriteLine("| " + id + " | " + label + " | " + s.T + " | " + s.V + " | " + refText + " | " + ratio + " | " + F(s.MinA) + " | " + F(s.MedianMin) + " | " + F(s.MaxA) + " | "
                            + Pct(s.Below20, s.T) + " | " + Pct(s.Below30, s.T) + " | " + Pct(s.Above90, s.T) + " | " + Pct(s.Above120, s.T) + " | " + Pct(s.Above150, s.T) + " | "
                            + (centre != null ? F(PerOctave(o, centre, eps)) : "") + " | " + F(times[times.Count / 2], "F0") + " | " + verdict + " |");
                    } finally {
                        input.MinAngleDeg = own; input.SteinerLimit = ownLimit; input.ConstrainedQuality = ownCq;
                        input.ReduceSteiner = ownReduce; input.SmoothingPasses = ownSmooth;
                        input.MaxAngleDeg = ownMax;
                    }
                }
            }
            return bad == 0 ? 0 : 1;
        }
    }
}
