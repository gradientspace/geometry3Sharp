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
    /// budget of 1e8, 37 s of it in the first pass). The first pass is now checked against the budget too; and the certificate's AABB tree, the
    /// same in every pass, is built once per Compute instead of once per pass (1.4 to 1.7 s each at slope 100), with the same bits.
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

        static void AssertSameCertificate(TerrainSafetyLines x, TerrainSafetyLines y)
        {
            Assert.Equal(x.Status, y.Status);
            Assert.Equal(x.Certified, y.Certified);
            Assert.Equal(x.UsedSteinerPoints, y.UsedSteinerPoints);
            Assert.Equal(x.CertifyRelaxations, y.CertifyRelaxations);
            Assert.Equal(BitConverter.DoubleToInt64Bits(x.MaxExcess), BitConverter.DoubleToInt64Bits(y.MaxExcess));
            Assert.Equal(x.UncertifiedSegments, y.UncertifiedSegments);
            Assert.Equal(x.Excess.Count, y.Excess.Count);
            for (int i = 0; i < x.Excess.Count; ++i)
                Assert.Equal(x.Excess[i].Select(BitConverter.DoubleToInt64Bits), y.Excess[i].Select(BitConverter.DoubleToInt64Bits));
        }

        // one tree for every pass gives the bits of a tree built in each pass: one pass (slope 1), two (slope 3 with ExcessTolerance 0.1: 3 and
        // 6 points), and a run that is not certified at MaxSteinerPoints (three passes)
        [Theory]
        [InlineData(1.0, 0.2, 12, 3)]
        [InlineData(3.0, 0.1, 12, 6)]
        [InlineData(3.0, 0.02, 12, 12)]
        public void SharedTree_GivesTheBitsOfATreePerPass(double k, double excess, int maxPoints, int points)
        {
            var shared = Safety(20, k, excess);
            shared.MaxSteinerPoints = maxPoints;
            Assert.True(shared.Compute(), shared.Error);
            var perPass = Safety(20, k, excess);
            perPass.MaxSteinerPoints = maxPoints;
            perPass.RebuildCertifyTreePerPassForTests = true;
            Assert.True(perPass.Compute(), perPass.Error);
            Assert.Equal(points, shared.UsedSteinerPoints);       // (one, two, three passes)
            AssertSameCertificate(shared, perPass);
        }

        // a budget below the bound of the first pass: no pass is made. Success, nothing certified (every line point +infinity, every segment
        // uncertified, UsedSteinerPoints 0), the safe side checked; with RequireCertified NotCertified, the first pass named in Error. The ramp of
        // slope 100 (10 x 10 m, SafetyDistance 1.25): the stop costs the refinement only (a certificate there takes seconds)
        [Fact]
        public void FirstPass_OverTheBudget_IsNotMade_Slope100()
        {
            var stopped = Safety(10, 100);
            stopped.MaxCertifyRelaxations = 1e6;       // (far below the bound of the first pass, asserted below; the edge: FirstPass_AtTheBound_IsMade)
            Assert.True(stopped.Compute(), stopped.Error);
            Assert.True(stopped.relaxation_bound(stopped.RefinedTerrain.TriangleCount, 3) > 1e6);
            Assert.Equal(TerrainSafetyLines.Statuses.Success, stopped.Status);
            Assert.Null(stopped.Error);
            Assert.True(stopped.CertifyBudgetExhausted);
            Assert.False(stopped.Certified);
            Assert.False(stopped.DistanceGuaranteed);
            Assert.Equal(0, stopped.UsedSteinerPoints);
            Assert.Equal(0, stopped.CertifyRelaxations);
            Assert.NotEmpty(stopped.Lines);
            Assert.Equal(stopped.Lines.Select(l => l.Count), stopped.Excess.Select(e => e.Count));
            Assert.All(stopped.Excess.SelectMany(e => e), e => Assert.True(double.IsPositiveInfinity(e)));
            Assert.True(double.IsPositiveInfinity(stopped.MaxExcess));
            Assert.Equal(stopped.Lines.Sum(l => l.Count - 1), stopped.UncertifiedSegments);
            Assert.True(stopped.MinLineDistance >= stopped.SafetyDistance);

            stopped.RequireCertified = true;
            Assert.False(stopped.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, stopped.Status);
            Assert.Contains("work budget would be exceeded by its first pass", stopped.Error);
        }

        // the edge: a budget of exactly the bound of the first pass makes it, one less does not (slope 3: one pass at 3 points certifies)
        [Fact]
        public void FirstPass_AtTheBound_IsMade()
        {
            var probe = Safety(20, 3);
            probe.MaxCertifyRelaxations = 0;
            Assert.True(probe.Compute());
            double bound3 = probe.relaxation_bound(probe.RefinedTerrain.TriangleCount, 3);
            var edge = Safety(20, 3);
            edge.MaxCertifyRelaxations = bound3;
            Assert.True(edge.Compute(), edge.Error);
            Assert.True(edge.Certified);
            Assert.False(edge.CertifyBudgetExhausted);
            Assert.Equal(3, edge.UsedSteinerPoints);
            Assert.InRange((double)edge.CertifyRelaxations, 1, bound3);
            var below = Safety(20, 3);
            below.MaxCertifyRelaxations = bound3 - 1;
            Assert.True(below.Compute());
            Assert.True(below.CertifyBudgetExhausted);
            Assert.Equal(0, below.UsedSteinerPoints);
        }

        // the bound of the seeds before any pass: the steps of the densified source lines, their ends and the source points. A flat 4 x 4 m terrain
        // whose whole graph lies within the cutoff (every node settled), a crest polyline of three segments and a source point: the relaxations of
        // the one pass are exactly the bound (kills a seed bound without the steps, the line ends or the points)
        [Fact]
        public void SeedBound_IsReached_WithAPolylineAndAPoint()
        {
            var crest = new List<Vector3d> { new Vector3d(1, 1, 0), new Vector3d(2, 1.2, 0), new Vector3d(2.5, 2.5, 0), new Vector3d(1.5, 3, 0) };
            var safety = new TerrainSafetyLines(Ramp(4, 0), new[] { crest }, 1.0) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 3, SteinerPoints = 3, MaxSteinerPoints = 3
            };
            safety.SourcePoints.Add(new Vector3d(3.5, 0.5, 0));
            Assert.True(safety.Compute(), safety.Error);
            Assert.Equal(3, safety.UsedSteinerPoints);
            Assert.Equal(safety.relaxation_bound(safety.RefinedTerrain.TriangleCount, 3), (double)safety.CertifyRelaxations);
        }

        // the stop before the first pass in every frame of the plane: it depends on counts only (T, the points, the seeds)
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void StopBeforeTheFirstPass_InEveryFrame(string name)
        {
            Similarity s = Similarity.ByName(name);
            var crest = new List<Vector3d> { new Vector3d(5, 5, 15), new Vector3d(15, 12.5, 45) };
            var x = new TerrainSafetyLines(Invariance.Transformed(Ramp(20, 3), s), new[] { crest.Select(s.Apply).ToList() }, s.ApplyLength(2.5)) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, Tolerance = s.ApplyLength(0.01), ExcessTolerance = s.ApplyLength(0.2), MaxCertifyRelaxations = 0
            };
            Assert.True(x.Compute(), x.Error);
            Assert.True(x.CertifyBudgetExhausted);
            Assert.Equal(0, x.UsedSteinerPoints);
            Assert.True(double.IsPositiveInfinity(x.MaxExcess));
            Assert.True(x.MinLineDistance >= x.SafetyDistance);
            Assert.NotEmpty(x.Lines);
        }

        // reuse: a run stopped before its first pass leaves nothing for the next run on the instance (the bits of a fresh one)
        [Fact]
        public void Reuse_AfterAStopBeforeTheFirstPass()
        {
            var a = Safety(20, 3, 0.1);
            a.MaxCertifyRelaxations = 0;
            Assert.True(a.Compute());
            Assert.Equal(0, a.UsedSteinerPoints);
            a.MaxCertifyRelaxations = double.PositiveInfinity;
            Assert.True(a.Compute());
            var b = Safety(20, 3, 0.1);
            Assert.True(b.Compute());
            Assert.False(a.CertifyBudgetExhausted);
            AssertSameCertificate(b, a);
        }
    }
}
