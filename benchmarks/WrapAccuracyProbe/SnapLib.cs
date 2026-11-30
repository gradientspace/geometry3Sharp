// Mode "snaplib" (issue #1478): the library's opt-in MeshAlphaWrap.SnapToInput (no angle floors, owner decision 2026-11-30) against the wrap
// without it and against the probe's safe snap (SnapBack.Safe, no angle floors). One line per input, alpha and offset:
//   moved fully (library, probe), clean by NotCleanReason, self-intersections (independent count), the smallest and largest
//   angle of the wrap and of the snapped result, the certified Hausdorff interval of the report, wrap and snap times.
//   dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- snaplib <out.jsonl> proc:all [--alphas 4,20,100] [--offsets 1e-3,1e-4]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using g3;
using gs;

static class SnapLib
{
    public static int Run(string[] args)
    {
        string outFile = args[1];
        var inputs = new List<string>();
        double[] alphas = { 4, 20, 100 }, offsets = { 1e-3, 1e-4 };
        for (int i = 2; i < args.Length; ++i) {
            if (args[i] == "--alphas") alphas = args[++i].Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            else if (args[i] == "--offsets") offsets = args[++i].Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            else if (args[i] == "proc:all") inputs.AddRange(Inputs.SolidNames.Select(n => "proc:" + n));
            else if (args[i].StartsWith("@")) inputs.AddRange(File.ReadAllLines(args[i].Substring(1)).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")));
            else inputs.Add(args[i]);
        }
        { var w = new MeshAlphaWrap(Inputs.Solid("box")) { RelativeAlpha = 20, RelativeOffset = 1000, SnapToInput = true }; w.Compute(); }
        foreach (string spec in inputs) {
            DMesh3 input = Inputs.Load(spec);
            double diag = Inputs.Diag(input);
            foreach (double ad in alphas) foreach (double off in offsets) {
                var r = new Dictionary<string, object> { ["input"] = Inputs.NameOf(spec), ["alpha_den"] = ad, ["offset_rel"] = off };
                try {
                    var sw = Stopwatch.StartNew();
                    var w = new MeshAlphaWrap(input) { RelativeAlpha = ad, RelativeOffset = 1 / off };
                    bool ok = w.Compute();
                    r["wrap_ms"] = sw.Elapsed.TotalMilliseconds;
                    if (!ok) { r["status"] = "wrap " + w.Status; goto write; }
                    DMesh3 wrap = w.Result;
                    sw.Restart();
                    var s = new MeshAlphaWrap(input) { RelativeAlpha = ad, RelativeOffset = 1 / off, SnapToInput = true };
                    ok = s.Compute();
                    r["snap_total_ms"] = sw.Elapsed.TotalMilliseconds;
                    if (!ok) { r["status"] = "snap " + s.Status; goto write; }
                    r["snap_ms"] = s.PhaseMilliseconds["snap"];
                    r["hausdorff_ms"] = s.PhaseMilliseconds["snap.hausdorff"];
                    r["same_wrap"] = SameVertices(wrap, w.Result) && wrap.TriangleCount == s.Result.TriangleCount;
                    var rep = s.SnapReport;
                    r["status"] = "ok";
                    r["tris"] = s.Result.TriangleCount;
                    r["vertices"] = rep.Vertices;
                    r["moved_fully"] = rep.MovedFullyShare;
                    r["moved_partly"] = rep.MovedPartly;
                    r["not_moved"] = rep.NotMoved;
                    r["refused_degenerate"] = rep.RefusedDegenerate; r["refused_flip"] = rep.RefusedFlip;
                    r["refused_intersection"] = rep.RefusedIntersection;
                    r["report_min_angle"] = rep.MinAngleDegrees; r["report_max_angle"] = rep.MaxAngleDegrees;
                    r["report_below5"] = rep.ShareBelow5Degrees; r["report_above170"] = rep.ShareAbove170Degrees;
                    r["h_lower_rel"] = rep.HausdorffLower / diag; r["h_upper_rel"] = rep.HausdorffUpper / diag; r["h_converged"] = rep.HausdorffConverged;
                    string why = MeshRobustRepair.NotCleanReason(s.Result);
                    r["verdict"] = why == "" ? "clean" : why;
                    r["self_int"] = MeshRepairMetrics.SelfIntersectionsAtMost(s.Result, 1000);
                    Angles(wrap, out double wMin, out double wMax);
                    Angles(s.Result, out double sMin, out double sMax);
                    r["wrap_min_angle"] = wMin; r["wrap_max_angle"] = wMax; r["snap_min_angle"] = sMin; r["snap_max_angle"] = sMax;
                    r["floors_kept"] = FloorsKept(wrap, s.Result, 10, 150);
                    // the probe's safe snap without angle floors, for comparison
                    var tree = new DMeshAABBTree3(input, true);
                    foreach (var (tag, mode, slack) in new[] { ("probe", 0, 0.5), ("rel", 1, 0.5), ("global", 2, 0.5), ("slack50", 3, 0.5), ("slack25", 3, 0.25) }) {
                        var st = new BackStats();
                        DMesh3 pm = SnapBack.Safe(wrap, input, tree, diag, new SnapBack.Options { AngleMode = mode, Slack = slack }, st);
                        r[tag + "_moved_fully"] = st.Vertices > 0 ? (double)st.Full / st.Vertices : 1;
                        Quality(pm, out double qMin, out double qMax, out double below5, out double above170);
                        r[tag + "_min_angle"] = qMin; r[tag + "_max_angle"] = qMax; r[tag + "_below5"] = below5; r[tag + "_above170"] = above170;
                        r[tag + "_floors_kept"] = FloorsKept(wrap, pm, 10, 150);
                        r[tag + "_ms"] = st.Ms;
                        if (tag == "probe") { Quality(wrap, out qMin, out qMax, out below5, out above170); r["wrap_below5"] = below5; r["wrap_above170"] = above170; }
                    }
                } catch (Exception e) {
                    r["status"] = "exception"; r["error"] = e.GetType().Name + ": " + e.Message;
                }
            write:
                string json = JsonSerializer.Serialize(r, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals });
                File.AppendAllText(outFile, json + "\n");
                Console.WriteLine(string.Join(" ", r.Select(kv => kv.Key + "=" + (kv.Value is double d ? d.ToString("G4") : kv.Value))));
            }
        }
        return 0;
    }

    // smallest / largest angle, share of triangles with a smallest angle below 5 degrees, a largest above 170
    static void Quality(DMesh3 m, out double lo, out double hi, out double below5, out double above170)
    {
        lo = 180; hi = 0; int b = 0, a = 0;
        foreach (int t in m.TriangleIndices()) { TriAngles(m, t, out double l, out double h); lo = Math.Min(lo, l); hi = Math.Max(hi, h); if (l < 5) b++; if (h > 170) a++; }
        below5 = (double)b / Math.Max(1, m.TriangleCount); above170 = (double)a / Math.Max(1, m.TriangleCount);
    }

    static bool SameVertices(DMesh3 a, DMesh3 b)
    {
        if (a.MaxVertexID != b.MaxVertexID) return false;
        foreach (int v in a.VertexIndices()) if (!b.IsVertex(v) || a.GetVertex(v) != b.GetVertex(v)) return false;
        return true;
    }

    static double Angle(Vector3d u, Vector3d v) { return Math.Acos(Math.Max(-1, Math.Min(1, u.Normalized.Dot(v.Normalized)))) * 180 / Math.PI; }

    static void TriAngles(DMesh3 m, int t, out double lo, out double hi)
    {
        Index3i tv = m.GetTriangle(t);
        Vector3d a = m.GetVertex(tv.a), b = m.GetVertex(tv.b), c = m.GetVertex(tv.c);
        double x = Angle(b - a, c - a), y = Angle(a - b, c - b), z = Angle(a - c, b - c);
        lo = Math.Min(x, Math.Min(y, z)); hi = Math.Max(x, Math.Max(y, z));
    }

    static void Angles(DMesh3 m, out double lo, out double hi)
    {
        lo = 180; hi = 0;
        foreach (int t in m.TriangleIndices()) { TriAngles(m, t, out double l, out double h); lo = Math.Min(lo, l); hi = Math.Max(hi, h); }
    }

    // per triangle (same ids): min angle >= min(wrap's, floor) and max <= max(wrap's, ceiling), with 1e-6 degrees slack
    static bool FloorsKept(DMesh3 wrap, DMesh3 snapped, double floor, double ceiling)
    {
        foreach (int t in wrap.TriangleIndices()) {
            TriAngles(wrap, t, out double l0, out double h0);
            TriAngles(snapped, t, out double l1, out double h1);
            if (l1 < Math.Min(l0, floor) - 1e-6 || h1 > Math.Max(h0, ceiling) + 1e-6) return false;
        }
        return true;
    }
}
