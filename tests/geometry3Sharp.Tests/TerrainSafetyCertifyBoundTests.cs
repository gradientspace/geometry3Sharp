using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2068, the internal side of the certificate's work bound: relaxation_bound(S) = 9 T (1 + S)^2 + the seeds, with T the triangles within
    /// the certificate's cutoff of the sources (ReachableTriangles), checked before every pass; and one AABB tree per Compute instead of one per
    /// pass (RebuildCertifyTreePerPassForTests keeps the old way), with the same bits.
    /// </summary>
    public class TerrainSafetyCertifyBoundTests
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
        // 6 points), three (a 16 m ramp with ExcessTolerance 0.02 from 2 points, not certified at 8)
        [Theory]
        [InlineData(20, 1.0, 0.2, 3, 12, 3)]
        [InlineData(20, 3.0, 0.1, 3, 12, 6)]
        [InlineData(16, 3.0, 0.02, 2, 8, 8)]
        public void SharedTree_GivesTheBitsOfATreePerPass(int n, double k, double excess, int first, int max, int points)
        {
            var shared = Safety(n, k, excess);
            shared.SteinerPoints = first; shared.MaxSteinerPoints = max;
            Assert.True(shared.Compute(), shared.Error);
            var perPass = Safety(n, k, excess);
            perPass.SteinerPoints = first; perPass.MaxSteinerPoints = max;
            perPass.RebuildCertifyTreePerPassForTests = true;
            Assert.True(perPass.Compute(), perPass.Error);
            Assert.Equal(points, shared.UsedSteinerPoints);       // (one, two, three passes)
            AssertSameCertificate(shared, perPass);
        }

        // the edge: a budget of exactly the bound of the first pass makes it, one less does not (slope 3: one pass at 3 points certifies); the
        // bound is an upper bound of the pass and counts only the triangles within reach
        [Fact]
        public void FirstPass_AtTheBound_IsMade()
        {
            var probe = Safety(20, 3);
            probe.MaxCertifyRelaxations = 0;
            Assert.True(probe.Compute());
            Assert.InRange(probe.ReachableTriangles, 1, probe.RefinedTerrain.TriangleCount);
            double bound3 = probe.relaxation_bound(3);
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
        // whose whole graph lies within the cutoff (every node settled, every triangle within reach), a crest polyline of three segments and a source
        // point: the relaxations of the one pass are exactly the bound (kills a seed bound without the steps, the line ends or the points)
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
            Assert.Equal(safety.CertificateMesh.TriangleCount, safety.ReachableTriangles);
            Assert.Equal(safety.relaxation_bound(3), (double)safety.CertifyRelaxations);
        }

        // the reach is what the passes can reach: a flat terrain and a small source; the relaxations stay within the bound, which is far below a
        // bound over the whole terrain (kills a count of every triangle and a cutoff too small)
        [Fact]
        public void ReachableTriangles_AreTheOnesNearTheSources()
        {
            var crest = new List<Vector3d> { new Vector3d(10, 10, 0), new Vector3d(14, 11, 0) };
            var x = new TerrainSafetyLines(Ramp(60, 0), new[] { crest }, 3) { Mode = TerrainSafetyLines.Modes.Guaranteed, MaxSteinerPoints = 3 };
            Assert.True(x.Compute(), x.Error);
            Assert.True(x.ReachableTriangles < x.RefinedTerrain.TriangleCount / 2, x.ReachableTriangles + " of " + x.RefinedTerrain.TriangleCount);
            Assert.InRange((double)x.CertifyRelaxations, 0.5 * x.relaxation_bound(3), x.relaxation_bound(3));
        }

        // in every frame of the plane the bound decides the first pass at its edge (the bound of that frame: a pass at it, none one below); at the
        // 2^k scales the bound is the bits of the unit frame, and so are the lines
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void FirstPassEdge_InEveryFrame_PowerOfTwoScalesBitForBit(string name)
        {
            Similarity s = Similarity.ByName(name);
            var crest = new List<Vector3d> { new Vector3d(5, 5, 15), new Vector3d(15, 12.5, 45) };
            Func<double, TerrainSafetyLines> make = (budget) => new TerrainSafetyLines(Invariance.Transformed(Ramp(20, 3), s), new[] { crest.Select(s.Apply).ToList() }, s.ApplyLength(2.5)) {
                Mode = TerrainSafetyLines.Modes.Guaranteed, Tolerance = s.ApplyLength(0.01), ExcessTolerance = s.ApplyLength(0.2), MaxCertifyRelaxations = budget
            };
            var probe = make(0);
            Assert.True(probe.Compute(), probe.Error);
            double bound3 = probe.relaxation_bound(3);
            var at = make(bound3);
            Assert.True(at.Compute(), at.Error);
            Assert.Equal(3, at.UsedSteinerPoints);
            Assert.True(at.Certified, name);
            var below = make(bound3 - 1);
            Assert.True(below.Compute());
            Assert.Equal(0, below.UsedSteinerPoints);
            Assert.True(below.CertifyBudgetExhausted);
            if (s == Similarity.Pow2Small || s == Similarity.Pow2Large) {
                var one = new TerrainSafetyLines(Ramp(20, 3), new[] { crest }, 2.5) { Mode = TerrainSafetyLines.Modes.Guaranteed, MaxCertifyRelaxations = 0 };
                Assert.True(one.Compute());
                Assert.Equal(BitConverter.DoubleToInt64Bits(one.relaxation_bound(3)), BitConverter.DoubleToInt64Bits(bound3));
                Assert.Equal(one.ReachableTriangles, probe.ReachableTriangles);
                Assert.Equal(one.Lines.Count, at.Lines.Count);
                for (int i = 0; i < one.Lines.Count; ++i) Assert.Equal(one.Lines[i].Select(s.Apply), at.Lines[i]);
            }
        }
    }
}
