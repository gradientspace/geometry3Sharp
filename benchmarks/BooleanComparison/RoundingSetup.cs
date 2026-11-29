// The rounding's setup scans (lever 1a, step 2 of docs/research/EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md): ExactMeshBoolean on the
// procedural seam inputs of SeamLevers (two long tubes that cross near the origin), run alternately with the reference path of
// MeshRoundingRepair (EagerSetupOnThisThread: the measurement before the edits taken at once, the removal's component sums in
// one serial loop) and the default path (the measurement lazy, from a copy taken at the first edit; the removal's terms in
// parallel, summed serially), in one process, so that both see the same machine state. Per case and operation one JSON line:
// the fastest and the median boolean and rounding time of each path, and whether the results are the same (hash of ids and
// coordinates, RemovedComponents, RemovedTriangles, ScaleDisparity, the removed components' reasons).
//   rounding-setup [--k <n>] [--half <l1,l2,...>] [--ops union,...] [--rounds <r>]
//     defaults: k 96, half 12,48, all three operations, 5 rounds (each round runs both paths, the order alternating)
// Run it under `taskset -c 0` with DOTNET_PROCESSOR_COUNT=1 for one thread. The other changes of the step (one scan for the
// finite and range checks, ComponentBoxes without a dictionary, exactAtStart in parallel) are in both paths: their share is
// measured against the library before the change (README, "Rounding setup scans").
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using g3;

static class RoundingSetup
{
    sealed class Run1
    {
        public double Ms, RoundingMs;
        public string Key;
    }

    static Run1 Once(DMesh3 a, DMesh3 b, ExactMeshBoolean.Operations op, bool eager)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        MeshRoundingRepair.EagerSetupOnThisThread = eager;
        try {
            var boolean = new ExactMeshBoolean(a, b, op) { AllowOpenMeshes = true };
            var sw = Stopwatch.StartNew();
            bool ok = boolean.Compute();
            double ms = sw.Elapsed.TotalMilliseconds;
            MeshRoundingRepair r = boolean.Rounding;
            string key = ok ? Profile.Hash(boolean.Result) : "-";
            if (r != null)
                key += string.Format(CultureInfo.InvariantCulture, " removed {0}/{1} disparity {2} reasons {3}", r.RemovedComponents, r.RemovedTriangles,
                    r.ScaleDisparity, string.Join(",", r.RemovedComponentInfos.Select(i => i.Reason)));
            long rounding;
            boolean.PhaseMilliseconds.TryGetValue("rounding", out rounding);
            return new Run1() { Ms = ms, RoundingMs = rounding, Key = key };
        } finally {
            MeshRoundingRepair.EagerSetupOnThisThread = false;
        }
    }

    static double Median(List<double> x)
    {
        var s = x.OrderBy(v => v).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : 0.5 * (s[s.Count / 2 - 1] + s[s.Count / 2]);
    }

    public static int Run(string[] args)
    {
        int k = 96, rounds = 5;
        var halves = new List<double> { 12, 48 };
        var ops = new List<string> { "union", "intersection", "difference" };
        for (int i = 0; i < args.Length; ++i) {
            if (args[i] == "--k") k = int.Parse(args[++i]);
            else if (args[i] == "--half") halves = args[++i].Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToList();
            else if (args[i] == "--ops") ops = args[++i].Split(',').ToList();
            else if (args[i] == "--rounds") rounds = int.Parse(args[++i]);
            else { Console.Error.WriteLine("unknown option " + args[i]); return 1; }
        }
        var opOf = new Dictionary<string, ExactMeshBoolean.Operations> {
            ["union"] = ExactMeshBoolean.Operations.Union, ["intersection"] = ExactMeshBoolean.Operations.Intersection,
            ["difference"] = ExactMeshBoolean.Operations.Difference };
        // warm-up (JIT) of both paths on a small pair
        {
            SeamLevers.Pair(Math.Min(k, 48), 3, out DMesh3 wa, out DMesh3 wb);
            for (int r = 0; r < 2; ++r)
                foreach (var o in opOf.Values) {
                    Once(wa, wb, o, true);
                    Once(wa, wb, o, false);
                }
        }
        foreach (double half in halves) {
            SeamLevers.Pair(k, half, out DMesh3 a, out DMesh3 b);
            foreach (string op in ops) {
                var ms = new Dictionary<bool, List<double>> { [true] = new List<double>(), [false] = new List<double>() };
                var roundingMs = new Dictionary<bool, List<double>> { [true] = new List<double>(), [false] = new List<double>() };
                var keys = new HashSet<string>();
                for (int r = 0; r < rounds; ++r)
                    foreach (bool eager in (r % 2 == 0 ? new[] { true, false } : new[] { false, true })) {
                        Run1 run = Once(a, b, opOf[op], eager);
                        ms[eager].Add(run.Ms);
                        roundingMs[eager].Add(run.RoundingMs);
                        keys.Add(run.Key);
                    }
                var row = new Dictionary<string, object> {
                    ["case"] = string.Format(CultureInfo.InvariantCulture, "tubes:{0}:{1}", k, half), ["op"] = op,
                    ["cores"] = Environment.ProcessorCount, ["rounds"] = rounds,
                    ["eager_best_ms"] = Math.Round(ms[true].Min(), 1), ["lazy_best_ms"] = Math.Round(ms[false].Min(), 1),
                    ["eager_median_ms"] = Math.Round(Median(ms[true]), 1), ["lazy_median_ms"] = Math.Round(Median(ms[false]), 1),
                    ["eager_rounding_best_ms"] = roundingMs[true].Min(), ["lazy_rounding_best_ms"] = roundingMs[false].Min(),
                    ["eager_rounding_median_ms"] = Median(roundingMs[true]), ["lazy_rounding_median_ms"] = Median(roundingMs[false]),
                    ["same"] = keys.Count == 1, ["key"] = string.Join(" | ", keys),
                };
                Console.WriteLine(JsonSerializer.Serialize(row));
            }
        }
        return 0;
    }
}
