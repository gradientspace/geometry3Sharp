using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using g3;
using gs;

namespace ToleranceBandBooleanBenchmark
{
    static class Program
    {
        static DMesh3 MakeBox(double x0, double x1, double y0, double y1, double z0, double z1)
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(x0, y0, z0));
            int v1 = m.AppendVertex(new Vector3d(x1, y0, z0));
            int v2 = m.AppendVertex(new Vector3d(x1, y1, z0));
            int v3 = m.AppendVertex(new Vector3d(x0, y1, z0));
            int v4 = m.AppendVertex(new Vector3d(x0, y0, z1));
            int v5 = m.AppendVertex(new Vector3d(x1, y0, z1));
            int v6 = m.AppendVertex(new Vector3d(x1, y1, z1));
            int v7 = m.AppendVertex(new Vector3d(x0, y1, z1));

            m.AppendTriangle(v0, v2, v1); m.AppendTriangle(v0, v3, v2);
            m.AppendTriangle(v4, v5, v6); m.AppendTriangle(v4, v6, v7);
            m.AppendTriangle(v0, v1, v5); m.AppendTriangle(v0, v5, v4);
            m.AppendTriangle(v3, v6, v2); m.AppendTriangle(v3, v7, v6);
            m.AppendTriangle(v0, v4, v7); m.AppendTriangle(v0, v7, v3);
            m.AppendTriangle(v1, v2, v6); m.AppendTriangle(v1, v6, v5);
            return m;
        }

        static DMesh3 MakeCylinderZ(double cx, double cy, double z0, double z1, double apothem, int slices)
        {
            double radius = apothem / Math.Cos(Math.PI / slices);
            var m = new DMesh3();
            int[] bot = new int[slices];
            int[] top = new int[slices];
            for (int i = 0; i < slices; ++i) {
                double ang = (2.0 * Math.PI * i) / slices;
                double x = cx + radius * Math.Cos(ang);
                double y = cy + radius * Math.Sin(ang);
                bot[i] = m.AppendVertex(new Vector3d(x, y, z0));
                top[i] = m.AppendVertex(new Vector3d(x, y, z1));
            }
            int vBot = m.AppendVertex(new Vector3d(cx, cy, z0));
            int vTop = m.AppendVertex(new Vector3d(cx, cy, z1));
            for (int i = 0; i < slices; ++i) {
                int j = (i + 1) % slices;
                m.AppendTriangle(bot[i], bot[j], top[j]);
                m.AppendTriangle(bot[i], top[j], top[i]);
                m.AppendTriangle(vBot, bot[j], bot[i]);
                m.AppendTriangle(vTop, top[i], top[j]);
            }
            return m;
        }

        static ToleranceSolid MakeBoxEnvelope(double x0, double x1, double y0, double y1, double z0, double z1, double tau)
        {
            return new ToleranceSolid(
                MakeBox(x0 + tau, x1 - tau, y0 + tau, y1 - tau, z0 + tau, z1 - tau),
                MakeBox(x0 - tau, x1 + tau, y0 - tau, y1 + tau, z0 - tau, z1 + tau));
        }

        static ToleranceSolid MakeCylEnvelope(double cx, double cy, double z0, double z1, double apothem, int slices, double tau)
        {
            return new ToleranceSolid(
                MakeCylinderZ(cx, cy, z0 + tau, z1 - tau, apothem - tau, slices),
                MakeCylinderZ(cx, cy, z0 - tau, z1 + tau, apothem + tau, slices));
        }

        static DMesh3 PerturbBox(double x0, double x1, double y0, double y1, double z0, double z1, double tau, Random rng, bool corner)
        {
            double D() => corner ? (rng.Next(2) == 0 ? -tau : tau) : (2.0 * rng.NextDouble() - 1.0) * tau;
            return MakeBox(x0 + D(), x1 + D(), y0 + D(), y1 + D(), z0 + D(), z1 + D());
        }

        static DMesh3 PerturbCylinder(double cx, double cy, double z0, double z1, double apothem, int slices, double tau, Random rng, bool corner)
        {
            double D() => corner ? (rng.Next(2) == 0 ? -tau : tau) : (2.0 * rng.NextDouble() - 1.0) * tau;
            return MakeCylinderZ(cx, cy, z0 + D(), z1 + D(), apothem + D(), slices);
        }

        static double SignedVolume(DMesh3 mesh)
        {
            if (mesh == null || mesh.TriangleCount == 0) return 0.0;
            return MeshMeasurements.VolumeArea(mesh, mesh.TriangleIndices(), mesh.GetVertex).x;
        }

        static double Median(double[] vals)
        {
            var copy = (double[])vals.Clone();
            Array.Sort(copy);
            int n = copy.Length;
            return (n % 2 == 1) ? copy[n / 2] : 0.5 * (copy[n / 2 - 1] + copy[n / 2]);
        }

        static double TimeNominalPartition(DMesh3[] nominals, Func<int[], int> materialOf, int runs)
        {
            // Warmup once
            var w = new ExactMeshPartition(nominals) {
                Rule = PartitionMaterialRule.Custom,
                MaterialOf = materialOf,
                StrictRounding = true
            };
            if (!w.Compute())
                throw new InvalidOperationException($"Nominal warmup failed: {w.Status} {w.Error}");
            w.ExtractMaterial(1);

            var times = new double[runs];
            for (int r = 0; r < runs; ++r) {
                int iters = 0;
                var sw = Stopwatch.StartNew();
                do {
                    var p = new ExactMeshPartition(nominals) {
                        Rule = PartitionMaterialRule.Custom,
                        MaterialOf = materialOf,
                        StrictRounding = true
                    };
                    bool ok = p.Compute();
                    if (!ok)
                        throw new InvalidOperationException($"Nominal run {r} failed: {p.Status} {p.Error}");
                    p.ExtractMaterial(1);
                    iters++;
                } while (sw.Elapsed.TotalMilliseconds < 50.0);
                sw.Stop();
                times[r] = sw.Elapsed.TotalMilliseconds / iters;
            }
            return Median(times);
        }

        static (double totalMs, double offsetMs, double partMs, double extMs, long inTris, MaterialVolumeInterval vol, bool clean)
            TimeToleranceBoolean(Func<ToleranceBandBoolean> factory, int runs)
        {
            // Warmup once
            var w = factory();
            if (!w.Compute())
                throw new InvalidOperationException($"Warmup failed: {w.Status} {w.Error}");

            var tot = new double[runs];
            var off = new double[runs];
            var prt = new double[runs];
            var ext = new double[runs];
            long inTris = 0;
            MaterialVolumeInterval vol = default;
            bool clean = true;

            for (int r = 0; r < runs; ++r) {
                var op = factory();
                var sw = Stopwatch.StartNew();
                bool ok = op.Compute();
                sw.Stop();
                if (!ok)
                    throw new InvalidOperationException($"Run {r} failed: {op.Status} {op.Error}");
                tot[r] = sw.Elapsed.TotalMilliseconds;
                off[r] = op.PhaseMilliseconds["offset_ms"];
                prt[r] = op.PhaseMilliseconds["partition_ms"];
                ext[r] = op.PhaseMilliseconds["extract_ms"];
                inTris = op.Counts["input_triangles"];
                vol = op.VolumeInterval;
                clean = clean && op.RoundingClean;
            }
            return (Median(tot), Median(off), Median(prt), Median(ext), inTris, vol, clean);
        }

        struct Box3 { public double X0, X1, Y0, Y1, Z0, Z1; }

        static bool InsideBox(Box3 b, double x, double y, double z) =>
            x > b.X0 && x < b.X1 && y > b.Y0 && y < b.Y1 && z > b.Z0 && z < b.Z1;

        static double[] SortedUnique(params double[] coords)
        {
            Array.Sort(coords);
            var list = new List<double>(coords.Length);
            for (int i = 0; i < coords.Length; ++i) {
                if (list.Count == 0 || coords[i] > list[list.Count - 1])
                    list.Add(coords[i]);
            }
            return list.ToArray();
        }

        /// <summary>
        /// Exact analytic volume of F(A, B, C) = (A \ B) U (B ∩ C) for three axis-aligned boxes via exact coordinate-slab summation.
        /// </summary>
        static double ExactAxisAlignedSuiteBVolume(Box3 a, Box3 b, Box3 c)
        {
            double[] xs = SortedUnique(a.X0, a.X1, b.X0, b.X1, c.X0, c.X1);
            double[] ys = SortedUnique(a.Y0, a.Y1, b.Y0, b.Y1, c.Y0, c.Y1);
            double[] zs = SortedUnique(a.Z0, a.Z1, b.Z0, b.Z1, c.Z0, c.Z1);
            double vol = 0.0;
            for (int ix = 0; ix + 1 < xs.Length; ++ix) {
                double mx = 0.5 * (xs[ix] + xs[ix + 1]);
                double dx = xs[ix + 1] - xs[ix];
                for (int iy = 0; iy + 1 < ys.Length; ++iy) {
                    double my = 0.5 * (ys[iy] + ys[iy + 1]);
                    double dxy = dx * (ys[iy + 1] - ys[iy]);
                    for (int iz = 0; iz + 1 < zs.Length; ++iz) {
                        double mz = 0.5 * (zs[iz] + zs[iz + 1]);
                        bool inA = InsideBox(a, mx, my, mz);
                        bool inB = InsideBox(b, mx, my, mz);
                        bool inC = InsideBox(c, mx, my, mz);
                        if ((inA && !inB) || (inB && inC))
                            vol += dxy * (zs[iz + 1] - zs[iz]);
                    }
                }
            }
            return vol;
        }

        /// <summary>
        /// Computes BOTH exact analytic [V_min, V_max] for Suite B:
        /// (1) Free surface-profile variational optimum over [S_i^-, S_i^+] (ISO 1101 surface-profile class), and
        /// (2) Coupled 6-face axis-aligned box optimum over all 2^6 extreme face shifts of B (multilinear exact on Suite B).
        /// </summary>
        static (double spMin, double spMax, double boxMin, double boxMax) AnalyticSuiteBRanges(double tau)
        {
            Box3 Expand(Box3 q, double d) => new Box3 {
                X0 = q.X0 - d, X1 = q.X1 + d,
                Y0 = q.Y0 - d, Y1 = q.Y1 + d,
                Z0 = q.Z0 - d, Z1 = q.Z1 + d
            };

            Box3 nomA = new Box3 { X0 = 0, X1 = 10, Y0 = 0, Y1 = 10, Z0 = 0, Z1 = 6 };
            Box3 nomB = new Box3 { X0 = 3, X1 = 9, Y0 = 2, Y1 = 8, Z0 = 1, Z1 = 7 };
            Box3 nomC = new Box3 { X0 = 2, X1 = 11, Y0 = 1, Y1 = 9, Z0 = 0, Z1 = 8 };

            Box3 aIn = Expand(nomA, -tau), aOut = Expand(nomA, +tau);
            Box3 bIn = Expand(nomB, -tau), bOut = Expand(nomB, +tau);
            Box3 cIn = Expand(nomC, -tau), cOut = Expand(nomC, +tau);

            // (1) Exact surface-profile variational optimum via pointwise supervaluation over the 3D slab grid:
            // At each cell, check if any concrete assignment (a, b, c) consistent with [S^-, S^+] can make F=0 / F=1.
            double[] xs = SortedUnique(aIn.X0, aIn.X1, aOut.X0, aOut.X1, bIn.X0, bIn.X1, bOut.X0, bOut.X1, cIn.X0, cIn.X1, cOut.X0, cOut.X1);
            double[] ys = SortedUnique(aIn.Y0, aIn.Y1, aOut.Y0, aOut.Y1, bIn.Y0, bIn.Y1, bOut.Y0, bOut.Y1, cIn.Y0, cIn.Y1, cOut.Y0, cOut.Y1);
            double[] zs = SortedUnique(aIn.Z0, aIn.Z1, aOut.Z0, aOut.Z1, bIn.Z0, bIn.Z1, bOut.Z0, bOut.Z1, cIn.Z0, cIn.Z1, cOut.Z0, cOut.Z1);
            double spMin = 0.0, spMax = 0.0;
            for (int ix = 0; ix + 1 < xs.Length; ++ix) {
                double mx = 0.5 * (xs[ix] + xs[ix + 1]);
                double dx = xs[ix + 1] - xs[ix];
                for (int iy = 0; iy + 1 < ys.Length; ++iy) {
                    double my = 0.5 * (ys[iy] + ys[iy + 1]);
                    double dxy = dx * (ys[iy + 1] - ys[iy]);
                    for (int iz = 0; iz + 1 < zs.Length; ++iz) {
                        double mz = 0.5 * (zs[iz] + zs[iz + 1]);
                        double cellV = dxy * (zs[iz + 1] - zs[iz]);
                        // F is monotone increasing in A and C: min uses (aIn, cIn), max uses (aOut, cOut).
                        bool aMin = InsideBox(aIn, mx, my, mz), cMin = InsideBox(cIn, mx, my, mz);
                        bool aMax = InsideBox(aOut, mx, my, mz), cMax = InsideBox(cOut, mx, my, mz);
                        bool bMustIn = InsideBox(bIn, mx, my, mz);
                        bool bCanIn = InsideBox(bOut, mx, my, mz);

                        // Pointwise min over b in [bMustIn, bCanIn]
                        bool fMin0 = !bMustIn && ((aMin && true) || false); // b=0 allowed iff !bMustIn
                        bool fMin1 = bCanIn && ((aMin && false) || cMin);   // b=1 allowed iff bCanIn
                        bool alwaysIn = (!bMustIn ? fMin0 : true) && (bCanIn ? fMin1 : true);
                        if (alwaysIn) spMin += cellV;

                        // Pointwise max over b in [bMustIn, bCanIn]
                        bool fMax0 = !bMustIn && aMax;
                        bool fMax1 = bCanIn && cMax;
                        if (fMax0 || fMax1) spMax += cellV;
                    }
                }
            }

            // (2) Exact 6-face axis-aligned box optimum: F is monotone increasing in A, C and multilinear in B's 6 faces
            // (none of A^± or C^± face planes intersect B's ±tau bands), so global extrema occur on the 2^6 = 64 corners of B.
            double boxMin = double.PositiveInfinity, boxMax = double.NegativeInfinity;
            for (int mask = 0; mask < 64; ++mask) {
                Box3 b = new Box3 {
                    X0 = nomB.X0 + (((mask & 1) != 0) ? tau : -tau),
                    X1 = nomB.X1 + (((mask & 2) != 0) ? tau : -tau),
                    Y0 = nomB.Y0 + (((mask & 4) != 0) ? tau : -tau),
                    Y1 = nomB.Y1 + (((mask & 8) != 0) ? tau : -tau),
                    Z0 = nomB.Z0 + (((mask & 16) != 0) ? tau : -tau),
                    Z1 = nomB.Z1 + (((mask & 32) != 0) ? tau : -tau)
                };
                double vMinCand = ExactAxisAlignedSuiteBVolume(aIn, b, cIn);
                double vMaxCand = ExactAxisAlignedSuiteBVolume(aOut, b, cOut);
                if (vMinCand < boxMin) boxMin = vMinCand;
                if (vMaxCand > boxMax) boxMax = vMaxCand;
            }
            return (spMin, spMax, boxMin, boxMax);
        }

        static double EvaluateSuiteAExtreme(DMesh3 a, DMesh3 b, DMesh3 c)
        {
            var u = new ExactMeshBoolean(a, b, ExactMeshBoolean.Operations.Union) { StrictRounding = true };
            if (!u.Compute()) throw new InvalidOperationException("SuiteA extreme Union failed");
            var d = new ExactMeshBoolean(u.Result, c, ExactMeshBoolean.Operations.Difference) { StrictRounding = true };
            if (!d.Compute()) throw new InvalidOperationException("SuiteA extreme Diff failed");
            return SignedVolume(d.Result);
        }

        static int RunSuiteA()
        {
            const double tau = 0.12;
            const int slices = 24;
            const int mcN = 200;

            DMesh3 nomA = MakeBox(0, 10, 0, 10, 0, 6);
            DMesh3 nomB = MakeCylinderZ(8, 5, 1, 7, 4.0, slices);
            DMesh3 nomC = MakeBox(4, 11, 3, 9, -1, 8);

            double nomMs = TimeNominalPartition(
                new[] { nomA, nomB, nomC },
                (int[] w) => ((w[0] > 0 || w[1] > 0) && w[2] <= 0) ? 1 : 0,
                runs: 5);

            var expr = ToleranceBooleanExpr.Difference(
                ToleranceBooleanExpr.Union(ToleranceBooleanExpr.Input(0), ToleranceBooleanExpr.Input(1)),
                ToleranceBooleanExpr.Input(2));

            var envA = MakeBoxEnvelope(0, 10, 0, 10, 0, 6, tau);
            var envB = MakeCylEnvelope(8, 5, 1, 7, 4.0, slices, tau);
            var envC = MakeBoxEnvelope(4, 11, 3, 9, -1, 8, tau);

            var callerRes = TimeToleranceBoolean(() => new ToleranceBandBoolean(new[] { envA, envB, envC }, expr) {
                StrictRounding = true
            }, runs: 5);

            var miterRes = TimeToleranceBoolean(() => new ToleranceBandBoolean(new[] {
                ToleranceSolid.FromNominal(nomA, tau),
                ToleranceSolid.FromNominal(nomB, tau),
                ToleranceSolid.FromNominal(nomC, tau)
            }, expr) { StrictRounding = true }, runs: 3);

            // Suite A is monotone (+A, +B, -C): reference range is evaluated via pairwise exact Booleans on the
            // extreme explicit envelopes (A^- U B^-) \ C^+ and (A^+ U B^+) \ C^- (1.0000x verifies equivalence
            // to pairwise exact Booleans on the same envelopes, not an independent closed-form formula).
            double extremeEnvMin = EvaluateSuiteAExtreme(envA.Inner, envB.Inner, envC.Outer);
            double extremeEnvMax = EvaluateSuiteAExtreme(envA.Outer, envB.Outer, envC.Inner);

            // 200x Pairwise ExactMeshBoolean MC (100 uniform + 100 extreme corners)
            var rng = new Random(42);
            double mcMin = double.PositiveInfinity, mcMax = double.NegativeInfinity;
            int violCaller = 0, violMiter = 0;
            var swMc = Stopwatch.StartNew();
            for (int k = 0; k < mcN; ++k) {
                bool corner = k >= mcN / 2;
                var pA = PerturbBox(0, 10, 0, 10, 0, 6, tau, rng, corner);
                var pB = PerturbCylinder(8, 5, 1, 7, 4.0, slices, tau, rng, corner);
                var pC = PerturbBox(4, 11, 3, 9, -1, 8, tau, rng, corner);
                var op1 = new ExactMeshBoolean(pA, pB, ExactMeshBoolean.Operations.Union) { StrictRounding = true };
                if (!op1.Compute()) throw new InvalidOperationException("MC Union failed");
                var op2 = new ExactMeshBoolean(op1.Result, pC, ExactMeshBoolean.Operations.Difference) { StrictRounding = true };
                if (!op2.Compute()) throw new InvalidOperationException("MC Diff failed");
                double v = SignedVolume(op2.Result);
                if (v < mcMin) mcMin = v;
                if (v > mcMax) mcMax = v;
                if (v < callerRes.vol.Lo || v > callerRes.vol.Hi) violCaller++;
                if (v < miterRes.vol.Lo || v > miterRes.vol.Hi) violMiter++;
            }
            swMc.Stop();
            double mcMs = swMc.Elapsed.TotalMilliseconds;

            PrintRow("SuiteA_(AUB)\\C", nomMs, callerRes, miterRes, mcMs, extremeEnvMin, extremeEnvMax, "ExtremeEnv", mcMin, mcMax, violCaller, violMiter);
            return violCaller + violMiter + (callerRes.clean ? 0 : 1) + (miterRes.clean ? 0 : 1);
        }

        static int RunSuiteB()
        {
            const double tau = 0.15;
            const int mcN = 200;

            DMesh3 nomA = MakeBox(0, 10, 0, 10, 0, 6);
            DMesh3 nomB = MakeBox(3, 9, 2, 8, 1, 7);
            DMesh3 nomC = MakeBox(2, 11, 1, 9, 0, 8);

            double nomMs = TimeNominalPartition(
                new[] { nomA, nomB, nomC },
                (int[] w) => ((w[0] > 0 && w[1] <= 0) || (w[1] > 0 && w[2] > 0)) ? 1 : 0,
                runs: 5);

            var A = ToleranceBooleanExpr.Input(0);
            var B = ToleranceBooleanExpr.Input(1);
            var C = ToleranceBooleanExpr.Input(2);
            var expr = ToleranceBooleanExpr.Union(
                ToleranceBooleanExpr.Difference(A, B),
                ToleranceBooleanExpr.Intersection(B, C));

            var callerRes = TimeToleranceBoolean(() => new ToleranceBandBoolean(new[] {
                MakeBoxEnvelope(0, 10, 0, 10, 0, 6, tau),
                MakeBoxEnvelope(3, 9, 2, 8, 1, 7, tau),
                MakeBoxEnvelope(2, 11, 1, 9, 0, 8, tau)
            }, expr) { EvaluationMode = ToleranceEvaluationMode.Supervaluation, StrictRounding = true }, runs: 5);

            var miterRes = TimeToleranceBoolean(() => new ToleranceBandBoolean(new[] {
                ToleranceSolid.FromNominal(nomA, tau),
                ToleranceSolid.FromNominal(nomB, tau),
                ToleranceSolid.FromNominal(nomC, tau)
            }, expr) { EvaluationMode = ToleranceEvaluationMode.Supervaluation, StrictRounding = true }, runs: 3);

            var k3Check = new ToleranceBandBoolean(new[] {
                MakeBoxEnvelope(0, 10, 0, 10, 0, 6, tau),
                MakeBoxEnvelope(3, 9, 2, 8, 1, 7, tau),
                MakeBoxEnvelope(2, 11, 1, 9, 0, 8, tau)
            }, expr) { EvaluationMode = ToleranceEvaluationMode.Kleene3, StrictRounding = true };
            if (!k3Check.Compute())
                throw new InvalidOperationException("SuiteB Kleene3 check failed: " + k3Check.Status + " " + k3Check.Error);

            var (spMin, spMax, boxMin, boxMax) = AnalyticSuiteBRanges(tau);

            var rng = new Random(99);
            double mcMin = double.PositiveInfinity, mcMax = double.NegativeInfinity;
            int violCaller = 0, violMiter = 0;
            var swMc = Stopwatch.StartNew();
            for (int k = 0; k < mcN; ++k) {
                bool corner = k >= mcN / 2;
                var pA = PerturbBox(0, 10, 0, 10, 0, 6, tau, rng, corner);
                var pB = PerturbBox(3, 9, 2, 8, 1, 7, tau, rng, corner);
                var pC = PerturbBox(2, 11, 1, 9, 0, 8, tau, rng, corner);
                var part = new ExactMeshPartition(new[] { pA, pB, pC }) {
                    Rule = PartitionMaterialRule.Custom,
                    MaterialOf = (int[] w) => ((w[0] > 0 && w[1] <= 0) || (w[1] > 0 && w[2] > 0)) ? 1 : 0,
                    StrictRounding = true
                };
                if (!part.Compute()) throw new InvalidOperationException("MC partition failed");
                double v = part.ExactMaterialVolumes[1].Mid;
                if (v < mcMin) mcMin = v;
                if (v > mcMax) mcMax = v;
                if (v < callerRes.vol.Lo || v > callerRes.vol.Hi) violCaller++;
                if (v < miterRes.vol.Lo || v > miterRes.vol.Hi) violMiter++;
            }
            swMc.Stop();
            double mcMs = swMc.Elapsed.TotalMilliseconds;

            PrintRow("SuiteB_(A\\B)U(B&C)", nomMs, callerRes, miterRes, mcMs, spMin, spMax, "Analytic", mcMin, mcMax, violCaller, violMiter);
            double wK3 = k3Check.VolumeInterval.Hi - k3Check.VolumeInterval.Lo;
            double wSV = callerRes.vol.Hi - callerRes.vol.Lo;
            double wSp = spMax - spMin;
            double wBox = boxMax - boxMin;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  SuiteB Analytic Detail: SurfaceProfile=[{0:F4}, {1:F4}] (SV/True={2:F4}x, K3/True={3:F4}x) | 6-FaceBox=[{4:F4}, {5:F4}] (SV/Box={6:F4}x, K3/Box={7:F4}x)",
                spMin, spMax, wSV / wSp, wK3 / wSp, boxMin, boxMax, wSV / wBox, wK3 / wBox));
            return violCaller + violMiter + (callerRes.clean ? 0 : 1) + (miterRes.clean ? 0 : 1);
        }

        static int RunSuiteC()
        {
            const int slices = 32;
            const int mcN = 200;
            const double tauH = 0.05, tauB = 0.10, tauP = 0.10;

            DMesh3 nomH = MakeBox(-10, 10, -10, 10, 0, 12);
            DMesh3 nomB = MakeCylinderZ(0, 0, -2, 14, 5.0, slices);
            DMesh3 nomP = MakeCylinderZ(0, 0, -1, 13, 4.95, slices);

            double nomMs = TimeNominalPartition(
                new[] { nomH, nomB, nomP },
                (int[] w) => (w[2] > 0 && w[0] > 0 && w[1] <= 0) ? 1 : 0,
                runs: 5);

            // (P ∩ H) \ B
            var expr = ToleranceBooleanExpr.Difference(
                ToleranceBooleanExpr.Intersection(ToleranceBooleanExpr.Input(2), ToleranceBooleanExpr.Input(0)),
                ToleranceBooleanExpr.Input(1));

            var callerRes = TimeToleranceBoolean(() => new ToleranceBandBoolean(new[] {
                MakeBoxEnvelope(-10, 10, -10, 10, 0, 12, tauH),
                MakeCylEnvelope(0, 0, -2, 14, 5.0, slices, tauB),
                MakeCylEnvelope(0, 0, -1, 13, 4.95, slices, tauP)
            }, expr) { StrictRounding = true }, runs: 5);

            var miterRes = TimeToleranceBoolean(() => new ToleranceBandBoolean(new[] {
                ToleranceSolid.FromNominal(nomH, tauH),
                ToleranceSolid.FromNominal(nomB, tauB),
                ToleranceSolid.FromNominal(nomP, tauP)
            }, expr) { StrictRounding = true }, runs: 3);

            // Closed-form analytic interference range for coaxial regular 32-gon peg in 32-gon bore:
            // P^- apothem = 4.85 < B^+ apothem = 5.10 => V_min = 0.
            // P^+ apothem = 5.05 > B^- apothem = 4.90, H^+ height = 12 + 2*0.05 = 12.10 =>
            // V_max = H_max * n * tan(pi/n) * (a_Pmax^2 - a_Bmin^2).
            double aPMax = 4.95 + tauP;
            double aBMin = 5.0 - tauB;
            double hMax = 12.0 + 2.0 * tauH;
            double analyticMin = 0.0;
            double analyticMax = hMax * slices * Math.Tan(Math.PI / slices) * (aPMax * aPMax - aBMin * aBMin);

            var rng = new Random(777);
            double mcMin = double.PositiveInfinity, mcMax = double.NegativeInfinity;
            int violCaller = 0, violMiter = 0;
            var swMc = Stopwatch.StartNew();
            for (int k = 0; k < mcN; ++k) {
                bool corner = k >= mcN / 2;
                var pH = PerturbBox(-10, 10, -10, 10, 0, 12, tauH, rng, corner);
                var pB = PerturbCylinder(0, 0, -2, 14, 5.0, slices, tauB, rng, corner);
                var pP = PerturbCylinder(0, 0, -1, 13, 4.95, slices, tauP, rng, corner);
                var op1 = new ExactMeshBoolean(pP, pH, ExactMeshBoolean.Operations.Intersection) { StrictRounding = true };
                if (!op1.Compute()) throw new InvalidOperationException("MC Intersect failed");
                double v = 0.0;
                if (op1.Result.TriangleCount > 0) {
                    var op2 = new ExactMeshBoolean(op1.Result, pB, ExactMeshBoolean.Operations.Difference) { StrictRounding = true };
                    if (!op2.Compute()) throw new InvalidOperationException("MC Diff failed");
                    v = SignedVolume(op2.Result);
                }
                if (v < mcMin) mcMin = v;
                if (v > mcMax) mcMax = v;
                if (v < callerRes.vol.Lo || v > callerRes.vol.Hi) violCaller++;
                if (v < miterRes.vol.Lo || v > miterRes.vol.Hi) violMiter++;
            }
            swMc.Stop();
            double mcMs = swMc.Elapsed.TotalMilliseconds;

            PrintRow("SuiteC_PegInHole", nomMs, callerRes, miterRes, mcMs, analyticMin, analyticMax, "Analytic", mcMin, mcMax, violCaller, violMiter);
            return violCaller + violMiter + (callerRes.clean ? 0 : 1) + (miterRes.clean ? 0 : 1);
        }

        static void PrintRow(
            string name,
            double nomMs,
            (double totalMs, double offsetMs, double partMs, double extMs, long inTris, MaterialVolumeInterval vol, bool clean) caller,
            (double totalMs, double offsetMs, double partMs, double extMs, long inTris, MaterialVolumeInterval vol, bool clean) miter,
            double mcMs, double refMin, double refMax, string refLabel, double mcMin, double mcMax, int violCaller, int violMiter)
        {
            double certWidth = caller.vol.Hi - caller.vol.Lo;
            double miterWidth = miter.vol.Hi - miter.vol.Lo;
            double trueWidth = refMax - refMin;
            double tightnessCaller = trueWidth > 0.0 ? certWidth / trueWidth : 1.0;
            double tightnessMiter = trueWidth > 0.0 ? miterWidth / trueWidth : 1.0;

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "| {0,-18} | {1,6:F1} ms | {2,7:F1} ms ({3,4:F1}x nom, {4,4} tris) | {5,8:F1} ms ({6,5:F1}x nom, off={7:F0}, part={8:F0}, {9,4} tris) | {10,8:F1} ms | {11,6:F1}x / {12,4:F2}x | {13,6:F4}x / {14,6:F4}x | {15}/{16} |",
                name,
                nomMs,
                caller.totalMs, caller.totalMs / nomMs, caller.inTris,
                miter.totalMs, miter.totalMs / nomMs, miter.offsetMs, miter.partMs, miter.inTris,
                mcMs,
                mcMs / caller.totalMs,
                mcMs / miter.totalMs,
                tightnessCaller,
                tightnessMiter,
                violCaller, violMiter));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  Volumes: {0}=[{1:F4}, {2:F4}] | Caller=[{3:F4}, {4:F4}] (clean={5}) | Miter(9/8)=[{6:F4}, {7:F4}] (clean={8}) | 200xMC=[{9:F4}, {10:F4}]",
                refLabel, refMin, refMax,
                caller.vol.Lo, caller.vol.Hi, caller.clean,
                miter.vol.Lo, miter.vol.Hi, miter.clean,
                mcMin, mcMax));
        }

        static int Main(string[] args)
        {
            Console.WriteLine("=== ToleranceBandBoolean Dual Benchmark (Nominal vs Caller-Supplied vs Mitered-Offset(9/8) vs 200x Exact MC) ===");
            Console.WriteLine("| Suite              | Nominal   | Caller-Supplied               | End-to-End Mitered (pre-#2080)                         | 200x Exact MC | MC/C  / MC/M   | Tightness (C / M) | Viol(C/M) |");
            Console.WriteLine("|--------------------|-----------|-------------------------------|--------------------------------------------------------|---------------|----------------|-------------------|-----------|");
            int failures = 0;
            failures += RunSuiteA();
            failures += RunSuiteB();
            failures += RunSuiteC();
            if (failures > 0) {
                Console.Error.WriteLine($"FAILED: {failures} violation(s) or unclean rounding detected.");
                return 1;
            }
            return 0;
        }
    }
}
