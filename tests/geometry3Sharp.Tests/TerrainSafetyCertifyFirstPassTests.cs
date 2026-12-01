using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2068: MaxCertifyRelaxations bounded the doublings of the certificate's Steiner points, not its first pass (slope 100: 52 s with a
    /// budget of 1e8, 37 s of it in the first pass). The first pass is now checked against the budget too, with the triangles the passes can reach
    /// (within the certificate's cutoff of the sources), not the whole terrain. Public API only: these tests compile against the library before
    /// the change (the internal checks of the bound: TerrainSafetyCertifyBoundTests).
    /// </summary>
    public class TerrainSafetyCertifyFirstPassTests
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

        // a ramp of n x n m at slope k, a crest from a quarter to three quarters across it, SafetyDistance n / 8
        static TerrainSafetyLines Safety(int n, double k, double excessTolerance = 0.2)
        {
            double a = 0.25 * n, b = 0.75 * n;
            var crest = new List<Vector3d> { new Vector3d(a, a, a * k), new Vector3d(b, 0.625 * n, b * k) };
            return new TerrainSafetyLines(Ramp(n, k), new[] { crest }, n / 8.0) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = excessTolerance
            };
        }

        // a budget below the bound of the first pass: no pass is made. Success, nothing certified (every line point +infinity, every segment
        // uncertified, UsedSteinerPoints 0), the safe side checked. The ramp of slope 100 (6 x 6 m, SafetyDistance 0.75; its first pass could need
        // 3.7e7 relaxations): the stop costs the refinement only. With RequireCertified NotCertified, the first pass named in Error (on a ramp of
        // slope 3, budget 0: the same path, cheaper)
        [Fact]
        public void FirstPass_OverTheBudget_IsNotMade_Slope100()
        {
            var stopped = Safety(6, 100);
            stopped.MaxCertifyRelaxations = 1e6;
            Assert.True(stopped.Compute(), stopped.Error);
            Assert.Equal(TerrainSafetyLines.Statuses.Success, stopped.Status);
            Assert.Null(stopped.Error);
            Assert.True(stopped.CertifyBudgetExhausted);
            Assert.False(stopped.Certified);
            Assert.False(stopped.DistanceGuaranteed);
            Assert.Equal(0, stopped.UsedSteinerPoints);
            Assert.NotEmpty(stopped.Lines);
            Assert.Equal(stopped.Lines.Select(l => l.Count), stopped.Excess.Select(e => e.Count));
            Assert.All(stopped.Excess.SelectMany(e => e), e => Assert.True(double.IsPositiveInfinity(e)));
            Assert.True(double.IsPositiveInfinity(stopped.MaxExcess));
            Assert.Equal(stopped.Lines.Sum(l => l.Count - 1), stopped.UncertifiedSegments);
            Assert.True(stopped.MinLineDistance >= stopped.SafetyDistance);

            var required = Safety(20, 3);
            required.MaxCertifyRelaxations = 0;
            required.RequireCertified = true;
            Assert.False(required.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, required.Status);
            Assert.Contains("work budget would be exceeded by its first pass", required.Error);
            Assert.Equal(0, required.UsedSteinerPoints);
        }

        // a large terrain and a small source: the passes reach only the triangles near the source (2096 of 321906 here), and the budget counts
        // only those. A flat 400 x 400 m grid, a crest of 4 m, SafetyDistance 3: certified at 3 points within 1e7 relaxations (it needs 3e5; a
        // bound over the whole terrain, 4.6e7, stopped it before its first pass)
        [Fact]
        public void LargeTerrain_SmallSource_IsCertifiedWithinASmallBudget()
        {
            var crest = new List<Vector3d> { new Vector3d(10, 10, 0), new Vector3d(14, 11, 0) };
            var x = new TerrainSafetyLines(Ramp(400, 0), new[] { crest }, 3) { Mode = TerrainSafetyLines.Modes.Guaranteed, MaxCertifyRelaxations = 1e7 };
            Assert.True(x.Compute(), x.Error);
            Assert.True(x.Certified, "MaxExcess " + x.MaxExcess);
            Assert.False(x.CertifyBudgetExhausted);
            Assert.Equal(3, x.UsedSteinerPoints);
            Assert.True(x.MaxExcess <= x.ExcessTolerance);
            Assert.True(x.MinLineDistance >= x.SafetyDistance);
        }

        // reuse: a run stopped before its first pass leaves nothing for the next run on the instance (the bits of a fresh one)
        [Fact]
        public void Reuse_AfterAStopBeforeTheFirstPass()
        {
            var a = Safety(20, 3, 0.1);
            a.MaxCertifyRelaxations = 0;
            Assert.True(a.Compute());
            Assert.Equal(0, a.UsedSteinerPoints);
            Assert.True(a.CertifyBudgetExhausted);
            a.MaxCertifyRelaxations = double.PositiveInfinity;
            Assert.True(a.Compute());
            var b = Safety(20, 3, 0.1);
            Assert.True(b.Compute());
            Assert.False(a.CertifyBudgetExhausted);
            Assert.Equal(b.UsedSteinerPoints, a.UsedSteinerPoints);
            Assert.Equal(BitConverter.DoubleToInt64Bits(b.MaxExcess), BitConverter.DoubleToInt64Bits(a.MaxExcess));
            Assert.Equal(b.Excess.Count, a.Excess.Count);
            for (int i = 0; i < b.Excess.Count; ++i) Assert.Equal(b.Excess[i].Select(BitConverter.DoubleToInt64Bits), a.Excess[i].Select(BitConverter.DoubleToInt64Bits));
        }
    }
}
