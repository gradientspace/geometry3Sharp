using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2101: on a steep (slope-30) terrain at tight ExcessTolerance = 0.05, Guaranteed mode took 36-42 s
    /// (67.5 s on a slower runner): M ended uncertified at S = 12 (MaxExcess 0.0627), and the fallback ran S = 3, 6, 12
    /// on RefinedTerrain's slivers (351k triangles) only to get a worse MaxExcess (0.102) and discard it.
    /// Certify now caches edge/triangle data, uses a 4-ary indexed min-heap (no duplicate entries) and skips the shared
    /// edge on twin triangles, and the RefinedTerrain fallback stops doubling once a pass at S does not improve on M at
    /// the same S in either MaxExcess or UncertifiedSegments.
    /// </summary>
    public class TerrainSafetySlopeTightExcessTests
    {
        static DMesh3 Ramp(int n, double k)
        {
            var m = new DMesh3();
            var id = new int[n + 1, n + 1];
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) id[i, j] = m.AppendVertex(new Vector3d(i, j, k * i));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        // Procedural slope-k ramp of n x n m with crest from 0.25 n to 0.75 n, transformed by s.
        static TerrainSafetyLines SlopeSafety(Similarity s, int n, double k, double safetyDistance, double excessTolerance, int maxSteiner = 12)
        {
            double a = 0.25 * n, b = 0.75 * n;
            var crest = new List<Vector3d> {
                new Vector3d(a, a, a * k),
                new Vector3d(b, 0.625 * n, b * k)
            };
            return new TerrainSafetyLines(Invariance.Transformed(Ramp(n, k), s), new[] { crest.Select(s.Apply).ToList() }, s.ApplyLength(safetyDistance)) {
                Mode = TerrainSafetyLines.Modes.Guaranteed,
                Tolerance = s.ApplyLength(0.01),
                ExcessTolerance = s.ApplyLength(excessTolerance),
                MaxSteinerPoints = maxSteiner
            };
        }

        static void AssertValidResult(TerrainSafetyLines x)
        {
            Assert.Equal(TerrainSafetyLines.Statuses.Success, x.Status);
            Assert.Null(x.Error);
            Assert.NotEmpty(x.Lines);
            int totalSegments = 0;
            Assert.Equal(x.Lines.Count, x.Excess.Count);
            for (int i = 0; i < x.Lines.Count; ++i) {
                var line = x.Lines[i];
                var ex = x.Excess[i];
                Assert.True(line.Count >= 2);
                Assert.Equal(line.Count, ex.Count);
                totalSegments += line.Count - 1;
                foreach (Vector3d p in line) {
                    Assert.True(MathUtil.IsFinite(p.x) && MathUtil.IsFinite(p.y) && MathUtil.IsFinite(p.z));
                }
                foreach (double e in ex) {
                    Assert.True(MathUtil.IsFinite(e));
                }
            }
            Assert.True(totalSegments > 0);
            Assert.True(MathUtil.IsFinite(x.MinLineDistance) && x.MinLineDistance >= x.SafetyDistance);
            Assert.True(MathUtil.IsFinite(x.MaxExcess) && x.MaxExcess > 0);
            Assert.InRange(x.UncertifiedSegments, 0, totalSegments);
        }

        // Slope-30 terrain at ExcessTolerance = 0.05 (SafetyDistance 5, 16 x 16 m ramp, default MaxSteinerPoints 12:
        // same edge spacing as the 40 x 40 m benchmark so M ends uncertified at S = 12 and R is worse at S = 3, while
        // staying well under 5 s): checks finite lines, segment counts, safe side, reported excess, deterministic work
        // bound (fails on master where R runs S = 3, 6, 12 with ~2.3e8 relaxations), and runtime (< 20 s).
        [Fact]
        public void Slope30_Excess005_FinishesFast_WithFiniteResult()
        {
            var sw = Stopwatch.StartNew();
            var x = SlopeSafety(Similarity.Identity, 16, 30, 5.0, 0.05);
            Assert.True(x.Compute(), x.Error);
            sw.Stop();

            AssertValidResult(x);
            Assert.False(x.Certified);
            Assert.False(x.CertifyBudgetExhausted);
            Assert.NotSame(x.RefinedTerrain, x.CertificateMesh);
            Assert.Equal(12, x.UsedSteinerPoints);
            Assert.True(x.MaxExcess > x.ExcessTolerance && x.MaxExcess < 0.1);
            Assert.True(x.UncertifiedSegments > 0);
            // Deterministic work check: M (S=3,6,12) + R (S=3 probe only) is well under 6e7 relaxations;
            // without the early stop, R doubles to S=6,12 (~2.3e8 relaxations).
            Assert.True(x.CertifyRelaxations < 80_000_000L, $"Unexpectedly high relaxations: {x.CertifyRelaxations}");
            Assert.True(sw.Elapsed.TotalSeconds < 20.0, $"Slope-30 ExcessTolerance=0.05 took {sw.Elapsed.TotalSeconds:F2} s (>= 20 s)");
        }

        // Proves the RefinedTerrain fallback stops after its S = 3 probe pass when R is worse than M at S = 3
        // (exact relaxation count M + R(S=3), bit-identical to M-only). Deterministically fails on master before #2101,
        // where R also doubles to S = 6.
        [Fact]
        public void Slope30_TightExcess_StopsWorseRefinedFallbackAfterFirstPass()
        {
            var x = SlopeSafety(Similarity.Identity, 12, 30, 4.0, 0.05, maxSteiner: 6);
            Assert.True(x.Compute(), x.Error);
            AssertValidResult(x);
            Assert.False(x.Certified);
            Assert.False(x.CertifyBudgetExhausted);
            Assert.NotSame(x.RefinedTerrain, x.CertificateMesh);
            Assert.Equal(6, x.UsedSteinerPoints);

            var mOnly = SlopeSafety(Similarity.Identity, 12, 30, 4.0, 0.05, maxSteiner: 6);
            mOnly.SkipRefinedTerrainFallbackForTests = true;
            Assert.True(mOnly.Compute(), mOnly.Error);

            var rS3 = SlopeSafety(Similarity.Identity, 12, 30, 4.0, 0.05, maxSteiner: 3);
            rS3.CertifyOnRefinedTerrainForTests = true;
            Assert.True(rS3.Compute(), rS3.Error);

            Assert.Equal(mOnly.UncertifiedSegments, x.UncertifiedSegments);
            Assert.Equal(BitConverter.DoubleToInt64Bits(mOnly.MaxExcess), BitConverter.DoubleToInt64Bits(x.MaxExcess));
            Assert.Equal(mOnly.CertifyRelaxations + rS3.CertifyRelaxations, x.CertifyRelaxations);
            for (int i = 0; i < mOnly.Excess.Count; ++i)
                Assert.Equal(mOnly.Excess[i].Select(BitConverter.DoubleToInt64Bits), x.Excess[i].Select(BitConverter.DoubleToInt64Bits));
        }

        // When both M and RefinedTerrain saturate the cutoff (+Infinity, all segments uncertified) at a coarse initial
        // SteinerPoints (e.g. S0 = 1), that tie carries no evidence that R is worse than M; the fallback must continue
        // doubling rather than aborting at S0.
        [Fact]
        public void Fallback_ContinuesPastUninformativeInfinityTie_AndDoubles()
        {
            // Flat 12 x 12 m terrain with a 1.5 m deep moat ringing the source at (6, 6, 0): the 3D iso-line at
            // SafetyDistance = 3 m lies outside the moat, while every surface path must descend and climb the moat
            // (+3 m > cutoff - SafetyDistance), so at S = 1 both M and R clamp every segment to +Infinity with equal
            // UncertifiedSegments and nonzero relaxations. The fallback must not abort on that uninformative tie.
            DMesh3 terrain = Ramp(12, 0);
            foreach (int vid in terrain.VertexIndices()) {
                Vector3d v = terrain.GetVertex(vid);
                double r = Math.Sqrt((v.x - 6.0) * (v.x - 6.0) + (v.y - 6.0) * (v.y - 6.0));
                if (r >= 1.2 && r <= 2.2) terrain.SetVertex(vid, new Vector3d(v.x, v.y, -1.5));
            }
            Func<int, bool, bool, TerrainSafetyLines> make = (maxS, onR, skipFallback) => {
                var s = new TerrainSafetyLines(terrain, new int[0], 3.0) {
                    Mode = TerrainSafetyLines.Modes.Guaranteed,
                    ExcessTolerance = 0.05,
                    SteinerPoints = 1,
                    MaxSteinerPoints = maxS,
                    CertifyOnRefinedTerrainForTests = onR,
                    SkipRefinedTerrainFallbackForTests = skipFallback
                };
                s.SourcePoints.Add(new Vector3d(6.0, 6.0, 0.0));
                return s;
            };

            // Verify the precondition: at S = 1, both M and R hit +Infinity with equal UncertifiedSegments and nonzero work.
            var m1 = make(1, false, true);
            Assert.True(m1.Compute(), m1.Error);
            var r1 = make(1, true, true);
            Assert.True(r1.Compute(), r1.Error);
            Assert.NotSame(m1.RefinedTerrain, m1.CertificateMesh);
            Assert.True(m1.CertifyRelaxations > 0 && r1.CertifyRelaxations > 0);
            Assert.True(double.IsPositiveInfinity(m1.MaxExcess) && double.IsPositiveInfinity(r1.MaxExcess));
            Assert.Equal(m1.UncertifiedSegments, r1.UncertifiedSegments);
            Assert.True(m1.UncertifiedSegments > 0);

            // With MaxSteinerPoints = 2, the fallback must not abort at S = 1 and must run S = 2 as well.
            var mOnly = make(2, false, true);
            Assert.True(mOnly.Compute(), mOnly.Error);
            Assert.False(mOnly.Certified);

            var full = make(2, false, false);
            Assert.True(full.Compute(), full.Error);
            Assert.True(full.CertifyRelaxations > mOnly.CertifyRelaxations + r1.CertifyRelaxations,
                "RefinedTerrain fallback stopped at S = 1 on an uninformative (+Infinity, equal UncertifiedSegments) tie");
            Assert.True(full.MinLineDistance >= full.SafetyDistance);
        }

        // Coordinator review regression (#2116): 8 x 8 m ramp (slope 0.5) plus a sine bump (amplitude 0.8),
        // SafetyDistance 2.5, ExcessTolerance 0.08, SteinerPoints 1, MaxSteinerPoints 8. At S0 = 1 both M and R have
        // MaxExcess = +Infinity and R has MORE uncertified segments than M; yet after doubling to S = 8, R ends ahead
        // of M (fewer uncertified segments) and must be reported bit-identically to the full RefinedTerrain run.
        [Fact]
        public void Fallback_ContinuesWhenMIsInfiniteAndRBehindAtS0_MatchesFullRefinedRun()
        {
            const int n = 8;
            var terrain = new DMesh3();
            var id = new int[n + 1, n + 1];
            Func<double, double, double> zAt = (x, y) => 0.5 * x + 0.8 * Math.Sin(2.0 * x) * Math.Sin(2.0 * y);
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i) id[i, j] = terrain.AppendVertex(new Vector3d(i, j, zAt(i, j)));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    terrain.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    terrain.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            var crest = new List<Vector3d> {
                new Vector3d(2.0, 2.0, zAt(2.0, 2.0)),
                new Vector3d(6.0, 5.0, zAt(6.0, 5.0))
            };
            Func<int, bool, bool, TerrainSafetyLines> make = (maxS, onR, skipFallback) => new TerrainSafetyLines(terrain, new[] { crest }, 2.5) {
                Mode = TerrainSafetyLines.Modes.Guaranteed,
                Tolerance = 0.01,
                ExcessTolerance = 0.08,
                SteinerPoints = 1,
                MaxSteinerPoints = maxS,
                CertifyOnRefinedTerrainForTests = onR,
                SkipRefinedTerrainFallbackForTests = skipFallback
            };

            // Precondition at S0 = 1: M's MaxExcess is +Infinity and R has strictly more uncertified segments than M.
            var m1 = make(1, false, true);
            Assert.True(m1.Compute(), m1.Error);
            var r1 = make(1, true, true);
            Assert.True(r1.Compute(), r1.Error);
            Assert.NotSame(m1.RefinedTerrain, m1.CertificateMesh);
            Assert.True(double.IsPositiveInfinity(m1.MaxExcess));
            Assert.True(r1.UncertifiedSegments > m1.UncertifiedSegments,
                $"Expected R behind M at S=1 (R={r1.UncertifiedSegments}, M={m1.UncertifiedSegments})");

            // At MaxSteinerPoints = 8, R overtakes M; the default path must not stop at S = 1 and must match full R bit-for-bit.
            var m8 = make(8, false, true);
            Assert.True(m8.Compute(), m8.Error);
            var r8 = make(8, true, true);
            Assert.True(r8.Compute(), r8.Error);
            Assert.True(r8.UncertifiedSegments < m8.UncertifiedSegments,
                $"Expected R ahead of M at S=8 (R={r8.UncertifiedSegments}, M={m8.UncertifiedSegments})");

            var full = make(8, false, false);
            Assert.True(full.Compute(), full.Error);
            Assert.Same(full.RefinedTerrain, full.CertificateMesh);
            Assert.Equal(r8.UsedSteinerPoints, full.UsedSteinerPoints);
            Assert.Equal(r8.UncertifiedSegments, full.UncertifiedSegments);
            Assert.Equal(BitConverter.DoubleToInt64Bits(r8.MaxExcess), BitConverter.DoubleToInt64Bits(full.MaxExcess));
            Assert.Equal(r8.Excess.Count, full.Excess.Count);
            for (int i = 0; i < r8.Excess.Count; ++i)
                Assert.Equal(r8.Excess[i].Select(BitConverter.DoubleToInt64Bits), full.Excess[i].Select(BitConverter.DoubleToInt64Bits));
            Assert.True(full.MinLineDistance >= full.SafetyDistance);
        }

        static readonly Lazy<TerrainSafetyLines> InvarianceRef = new Lazy<TerrainSafetyLines>(() => {
            var one = SlopeSafety(Similarity.Identity, 10, 30, 3.5, 0.05, maxSteiner: 6);
            Assert.True(one.Compute(), one.Error);
            return one;
        });

        // Invariance over every 2D frame (All2D keeps the terrain a height field): the early-stopped slope-30 path
        // produces finite, safe-side results in every frame, agrees on scaled MaxExcess across all frames, and scales
        // bit-for-bit at exact 2^k scales.
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void Slope30_TightExcess_EveryFrame_PowerOfTwoScalesBitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            var x = SlopeSafety(s, 10, 30, 3.5, 0.05, maxSteiner: 6);
            Assert.True(x.Compute(), x.Error);
            AssertValidResult(x);
            Assert.False(x.Certified);
            Assert.NotSame(x.RefinedTerrain, x.CertificateMesh);
            Assert.Equal(6, x.UsedSteinerPoints);

            var one = InvarianceRef.Value;
            double relDiff = Math.Abs(x.MaxExcess / s.Scale - one.MaxExcess) / one.MaxExcess;
            Assert.True(relDiff < 0.1, $"{name}: scaled MaxExcess {x.MaxExcess / s.Scale} differs from {one.MaxExcess} (rel {relDiff})");

            if (s == Similarity.Pow2Small || s == Similarity.Pow2Large) {
                Assert.Equal(one.CertifyRelaxations, x.CertifyRelaxations);
                Assert.Equal(one.UncertifiedSegments, x.UncertifiedSegments);
                Assert.Equal(one.UsedSteinerPoints, x.UsedSteinerPoints);
                Assert.Equal(BitConverter.DoubleToInt64Bits(s.ApplyLength(one.MaxExcess)), BitConverter.DoubleToInt64Bits(x.MaxExcess));
                Assert.Equal(one.Lines.Count, x.Lines.Count);
                for (int i = 0; i < one.Lines.Count; ++i) {
                    Assert.Equal(one.Lines[i].Select(s.Apply), x.Lines[i]);
                    Assert.Equal(one.Excess[i].Select(e => BitConverter.DoubleToInt64Bits(s.ApplyLength(e))),
                                 x.Excess[i].Select(BitConverter.DoubleToInt64Bits));
                }
            }
        }

        // Reuse and determinism: computing twice on one instance (including switching ExcessTolerance between runs)
        // and on a fresh instance yields bit-identical lines, excess, relaxations, and certificate mesh.
        [Fact]
        public void RepeatedRuns_AndReuse_GiveTheSameBits()
        {
            var a = SlopeSafety(Similarity.Identity, 10, 30, 3.5, 0.05, maxSteiner: 6);
            Assert.True(a.Compute(), a.Error);
            AssertValidResult(a);
            DMesh3 m1 = a.CertificateMesh;
            long relax1 = a.CertifyRelaxations;
            double max1 = a.MaxExcess;
            int uncert1 = a.UncertifiedSegments;
            var ex1 = a.Excess.Select(e => e.Select(BitConverter.DoubleToInt64Bits).ToList()).ToList();

            // Intermediate run with loose tolerance that certifies on M without fallback
            a.ExcessTolerance = 0.2;
            Assert.True(a.Compute(), a.Error);
            Assert.True(a.Certified);

            // Second tight run on the same instance must match the first bit-for-bit
            a.ExcessTolerance = 0.05;
            Assert.True(a.Compute(), a.Error);
            var b = SlopeSafety(Similarity.Identity, 10, 30, 3.5, 0.05, maxSteiner: 6);
            Assert.True(b.Compute(), b.Error);

            foreach (var y in new[] { a, b }) {
                Assert.Equal("", Invariance.Difference(m1, y.CertificateMesh));
                Assert.Equal(relax1, y.CertifyRelaxations);
                Assert.Equal(uncert1, y.UncertifiedSegments);
                Assert.Equal(BitConverter.DoubleToInt64Bits(max1), BitConverter.DoubleToInt64Bits(y.MaxExcess));
                Assert.Equal(ex1.Count, y.Excess.Count);
                for (int i = 0; i < ex1.Count; ++i)
                    Assert.Equal(ex1[i], y.Excess[i].Select(BitConverter.DoubleToInt64Bits));
            }
        }

        // Edge case for relax_certify_tri's squared-distance bound: ExcessTolerance = +Infinity makes cutoff = +Infinity.
        // Certify must still produce finite bounds and certify on the first pass.
        [Fact]
        public void InfiniteExcessTolerance_SucceedsAndCertifies()
        {
            var x = SlopeSafety(Similarity.Identity, 10, 3, 2.0, double.PositiveInfinity);
            Assert.True(x.Compute(), x.Error);
            AssertValidResult(x);
            Assert.True(x.Certified);
            Assert.Equal(0, x.UncertifiedSegments);
            Assert.Equal(3, x.UsedSteinerPoints);
        }

        // Wide power-of-two scaling (2^-20 and 2^100, inside CDT and segment-grid exact ranges): certify's
        // squared-distance pruning and indexed min-heap must remain bit-exact under exact power-of-two scaling.
        [Theory]
        [InlineData(-20)]
        [InlineData(100)]
        public void ExtremePowerOfTwoScale_CertifiesBitIdentically(int exp)
        {
            double scale = Math.Pow(2.0, exp);
            var sim = new Similarity($"scale 2^{exp}", scale, Matrix3d.Identity, Vector3d.Zero);
            var one = SlopeSafety(Similarity.Identity, 8, 3, 2.0, 0.2);
            Assert.True(one.Compute(), one.Error);
            var scaled = SlopeSafety(sim, 8, 3, 2.0, 0.2);
            Assert.True(scaled.Compute(), scaled.Error);

            AssertValidResult(scaled);
            Assert.True(scaled.Certified);
            Assert.Equal(one.UsedSteinerPoints, scaled.UsedSteinerPoints);
            Assert.Equal(one.CertifyRelaxations, scaled.CertifyRelaxations);
            Assert.Equal(BitConverter.DoubleToInt64Bits(sim.ApplyLength(one.MaxExcess)), BitConverter.DoubleToInt64Bits(scaled.MaxExcess));
        }
    }
}
