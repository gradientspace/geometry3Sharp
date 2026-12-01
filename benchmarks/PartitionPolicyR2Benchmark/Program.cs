using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using g3;

namespace PartitionPolicyR2Benchmark
{
    static class Program
    {
        const ulong ExpectedUtmSlabHash = 0xa593c76c24fe8217UL;

        static DMesh3 MakeExactBox(Vector3d min, Vector3d max)
        {
            var m = new DMesh3();
            m.AppendVertex(new Vector3d(min.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, min.y, min.z));
            m.AppendVertex(new Vector3d(max.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, max.y, min.z));
            m.AppendVertex(new Vector3d(min.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, min.y, max.z));
            m.AppendVertex(new Vector3d(max.x, max.y, max.z));
            m.AppendVertex(new Vector3d(min.x, max.y, max.z));
            m.AppendTriangle(0, 3, 2); m.AppendTriangle(0, 2, 1);
            m.AppendTriangle(4, 5, 6); m.AppendTriangle(4, 6, 7);
            m.AppendTriangle(0, 1, 5); m.AppendTriangle(0, 5, 4);
            m.AppendTriangle(3, 7, 6); m.AppendTriangle(3, 6, 2);
            m.AppendTriangle(0, 4, 7); m.AppendTriangle(0, 7, 3);
            m.AppendTriangle(1, 2, 6); m.AppendTriangle(1, 6, 5);
            return m;
        }

        static void RotateTranslate(DMesh3 m, Vector3d t, double rx, double ry)
        {
            double cx = Math.Cos(rx), sx = Math.Sin(rx), cy = Math.Cos(ry), sy = Math.Sin(ry);
            foreach (int v in m.VertexIndices()) {
                var p = m.GetVertex(v);
                m.SetVertex(v, new Vector3d(
                    cy * p.x + sy * sx * p.y + sy * cx * p.z + t.x,
                    cx * p.y - sx * p.z + t.y,
                    -sy * p.x + cy * sx * p.y + cy * cx * p.z + t.z));
            }
        }

        static DMesh3[] BuildIssue2078SlabScene()
        {
            var g = new double[] {
                0.84999410186428292, -0.036891726980401079, 0.77679026274792395,
                0.010555114313287248, -0.0017164115336334405, -0.018904612119730848
            };
            var off = new Vector3d(500000.0, 5712043.5, 100.0);
            var boxA = MakeExactBox(Vector3d.Zero, new Vector3d(1, 1, 1));
            var boxB = MakeExactBox(new Vector3d(-0.2, -0.2, 0.0), new Vector3d(1.2, 1.2, 0.5));
            var boxC = MakeExactBox(new Vector3d(-0.1, -0.1, 0.0), new Vector3d(1.1, 1.1, 0.5));
            RotateTranslate(boxB, new Vector3d(0, 0, g[2]), g[3], g[4]);
            RotateTranslate(boxC, new Vector3d(g[0] * 0.1, g[1] * 0.1, g[2] + g[5]), g[3] * 0.5, g[4] * 0.5);
            foreach (var m in new[] { boxA, boxB, boxC })
                foreach (int v in m.VertexIndices())
                    m.SetVertex(v, m.GetVertex(v) + off);
            return new[] { boxA, boxB, boxC };
        }

        static DMesh3[] BuildQuadSpheresUtm()
        {
            var off = new Vector3d(500000.0, 5712043.5, 100.0);
            var centers = new[] {
                new Vector3d(0, 0, 0),
                new Vector3d(0.7, 0, 0),
                new Vector3d(0.35, 0.6, 0),
                new Vector3d(0.35, 0.2, 0.55)
            };
            var list = new DMesh3[centers.Length];
            for (int i = 0; i < centers.Length; ++i) {
                var gen = new Sphere3Generator_NormalizedCube { Radius = 0.65, EdgeVertices = 5 };
                gen.Generate();
                var m = gen.MakeDMesh();
                MeshTransforms.Translate(m, centers[i] + off);
                list[i] = m;
            }
            return list;
        }

        static ulong HashComplex(NTMesh3 c)
        {
            ulong h = 14695981039346656037UL;
            void Mix(long v)
            {
                h ^= (ulong)v;
                h *= 1099511628211UL;
            }
            Mix(c.VertexCount);
            Mix(c.TriangleCount);
            for (int vid = 0; vid < c.MaxVertexID; ++vid) {
                if (!c.IsVertex(vid)) continue;
                var p = c.GetVertex(vid);
                Mix(BitConverter.DoubleToInt64Bits(p.x));
                Mix(BitConverter.DoubleToInt64Bits(p.y));
                Mix(BitConverter.DoubleToInt64Bits(p.z));
            }
            for (int tid = 0; tid < c.MaxTriangleID; ++tid) {
                if (!c.IsTriangle(tid)) continue;
                var t = c.GetTriangle(tid);
                Mix(t.a); Mix(t.b); Mix(t.c);
            }
            return h;
        }

        static double Median(List<double> vals)
        {
            vals.Sort();
            int n = vals.Count;
            return (n % 2 == 1) ? vals[n / 2] : 0.5 * (vals[n / 2 - 1] + vals[n / 2]);
        }

        static long GetOrZero(Dictionary<string, long> d, string k)
        {
            return d != null && d.TryGetValue(k, out long v) ? v : 0;
        }

        static int RunCase(string name, Func<DMesh3[]> factory, PartitionMaterialRule rule, bool safeRounding, int cap, int reps, ulong? expectedHash)
        {
            // Warm-up
            var warm = new ExactMeshPartition(factory()) {
                Rule = rule,
                SafeRounding = safeRounding,
                StrictRounding = false,
                AbsorbThinCells = true,
                SimplifyFlatRegions = true,
                MaxRoundingCandidatesPerVertex = cap
            };
            if (!warm.Compute()) {
                Console.Error.WriteLine($"FAIL {name} (warm-up): status={warm.Status} error={warm.Error}");
                return 1;
            }

            var totals = new List<double>(reps);
            var s1List = new List<double>(reps);
            var audList = new List<double>(reps);
            var r2List = new List<double>(reps);
            var absList = new List<double>(reps);
            ExactMeshPartition last = null;
            ulong hash = 0;

            for (int r = 0; r < reps; ++r) {
                var sw = Stopwatch.StartNew();
                var p = new ExactMeshPartition(factory()) {
                    Rule = rule,
                    SafeRounding = safeRounding,
                    StrictRounding = false,
                    AbsorbThinCells = true,
                    SimplifyFlatRegions = true,
                    MaxRoundingCandidatesPerVertex = cap
                };
                bool ok = p.Compute();
                sw.Stop();
                if (!ok || p.Complex == null) {
                    Console.Error.WriteLine($"FAIL {name} (rep {r}): status={p.Status} error={p.Error}");
                    return 1;
                }
                totals.Add(sw.Elapsed.TotalMilliseconds);
                s1List.Add(GetOrZero(p.PhaseMilliseconds, "stage1"));
                audList.Add(GetOrZero(p.PhaseMilliseconds, "audit"));
                r2List.Add(GetOrZero(p.PhaseMilliseconds, "policy_r2"));
                absList.Add(GetOrZero(p.PhaseMilliseconds, "absorption"));
                ulong h = HashComplex(p.Complex);
                if (r > 0 && h != hash) {
                    Console.Error.WriteLine($"FAIL {name}: non-deterministic hash {h:x16} != {hash:x16}");
                    return 1;
                }
                hash = h;
                last = p;
            }

            if (expectedHash.HasValue && hash != expectedHash.Value) {
                Console.Error.WriteLine($"FAIL {name}: hash {hash:x16} != expected {expectedHash.Value:x16}");
                return 1;
            }

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "| {0,-28} | {1,7:F1} | {2,6:F0} | {3,5:F0} | {4,9:F0} | {5,6:F0} | {6,7} | {7,4} | {8,-5} | {9,2} | `{10:x16}` |",
                name, Median(totals), Median(s1List), Median(audList), Median(r2List), Median(absList),
                GetOrZero(last.Counts, "partition_r2_candidates"),
                GetOrZero(last.Counts, "partition_r2_work_cap_hits"),
                last.RoundingClean ? "yes" : "no",
                last.SharedThreeWitnesses.Count,
                hash));
            return 0;
        }

        static int Main(string[] args)
        {
            int reps = args.Length > 0 && int.TryParse(args[0], out int r) && r > 0 ? r : 5;
            Console.WriteLine($"# PartitionPolicyR2Benchmark (reps={reps}, median ms)");
            Console.WriteLine("| case | total ms | stage1 | audit | policy_r2 | absorb | r2_cand | caps | clean | w3 | hash |");
            Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---|---:|---|");

            int rc = 0;
            rc |= RunCase("utm_3box_safe (default)", BuildIssue2078SlabScene, PartitionMaterialRule.ExactOccupancyMask, true, 0, reps, ExpectedUtmSlabHash);
            rc |= RunCase("utm_3box_safe (cap=104)", BuildIssue2078SlabScene, PartitionMaterialRule.ExactOccupancyMask, true, 104, reps, null);
            rc |= RunCase("utm_3box_unsafe", BuildIssue2078SlabScene, PartitionMaterialRule.ExactOccupancyMask, false, 0, reps, null);
            rc |= RunCase("utm_4spheres_safe (default)", BuildQuadSpheresUtm, PartitionMaterialRule.LowestIndexWins, true, 0, reps, null);
            return rc;
        }
    }
}
