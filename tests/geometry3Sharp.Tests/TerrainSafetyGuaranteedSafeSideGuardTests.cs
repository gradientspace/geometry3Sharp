using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Issue #2037: a Guaranteed run whose exact MinLineDistance is below SafetyDistance is refused (NotCertified, with the cause in Error), also
    /// with RequireCertified false: the safe side is the promise of the mode, not part of the certificate. The refinement makes it unreachable; the
    /// seam ReachHorizontalInGuaranteed restores the horizontal reach of before the fix, which lets a cliff triangle reach it.
    /// </summary>
    public class TerrainSafetyGuaranteedSafeSideGuardTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void LineInsideTheDistance_IsRefused_NotSuccess(int k)
        {
            DMesh3 terrain = TerrainSafetyGuaranteedCliffTests.Cliff(k, out double tol);
            var safety = TerrainSafetyGuaranteedCliffTests.Guaranteed(terrain, Vector3d.Zero, 8, tol);
            safety.ReachHorizontalInGuaranteed = true;
            Assert.False(safety.RequireCertified);
            Assert.False(safety.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, safety.Status);
            Assert.Contains("inside SafetyDistance", safety.Error);
            Assert.True(safety.MinLineDistance < 8, $"{safety.MinLineDistance}");
            Assert.False(safety.Certified);
            Assert.False(safety.DistanceGuaranteed);
            Assert.NotEmpty(safety.Lines);      // (kept for inspection)
            // nothing is bounded: Excess has the structure of Lines, every point +infinity; every segment uncertified
            Assert.Equal(safety.Lines.Select(l => l.Count), safety.Excess.Select(e => e.Count));
            Assert.All(safety.Excess.SelectMany(e => e), e => Assert.True(double.IsPositiveInfinity(e)));
            Assert.True(double.IsPositiveInfinity(safety.MaxExcess));
            Assert.Equal(safety.Lines.Sum(l => l.Count - 1), safety.UncertifiedSegments);
            // the same instance without the seam: the fixed reach, a successful run on the safe side (nothing of the refusal stays)
            safety.ReachHorizontalInGuaranteed = false;
            Assert.True(safety.Compute(), safety.Error);
            Assert.True(safety.MinLineDistance >= 8);
            Assert.Null(safety.Error);
        }

        // a success, then a refusal on the same instance: nothing of the success stays
        [Fact]
        public void Success_ThenRefusal_KeepsNothingOfTheSuccess()
        {
            DMesh3 terrain = TerrainSafetyGuaranteedCliffTests.Cliff(0, out double tol);
            var safety = TerrainSafetyGuaranteedCliffTests.Guaranteed(terrain, Vector3d.Zero, 8, tol);
            Assert.True(safety.Compute(), safety.Error);
            Assert.True(safety.DistanceGuaranteed || safety.Certified == false);
            safety.ReachHorizontalInGuaranteed = true;
            Assert.False(safety.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, safety.Status);
            Assert.False(safety.Certified);
            Assert.False(safety.DistanceGuaranteed);
            Assert.True(double.IsPositiveInfinity(safety.MaxExcess));
        }

        // the guard is strict, and a chord of the exact full length reaches SafetyDistance: a line crossing a triangle with such an edge
        // is not refused for the rounding of its points, in every frame of the plane (the refinement keeps a margin of 1e-6 Tolerances,
        // so that edge is split)
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void FullLengthChord_IsNotRefusedForTheRounding(string name)
        {
            Similarity s = Similarity.ByName(name);
            foreach (double tolOverD in new[] { 0.01 / 8, 0.1 }) {
                double d = 8, tol = tolOverD * d, level = d + tol;
                // (a chord of the exact full length, whose sagitta is the Tolerance: it reaches SafetyDistance, to the rounding)
                double l = 2 * Math.Sqrt(tol * (2 * level - tol));
                double rp = level * (1 + 1e-15), th = Math.Asin(l / (2 * rp));
                var m = new DMesh3();
                int p = m.AppendVertex(new Vector3d(rp * Math.Cos(th), rp * Math.Sin(th), 0)), q = m.AppendVertex(new Vector3d(rp * Math.Cos(th), -rp * Math.Sin(th), 0));
                int r = m.AppendVertex(new Vector3d(rp * Math.Cos(th) - 0.5 * l, 0, 0));
                m.AppendTriangle(r, q, p);
                var safety = TerrainSafetyGuaranteedCliffTests.Guaranteed(Invariance.Transformed(m, s), s.Apply(Vector3d.Zero), s.ApplyLength(d), s.ApplyLength(tol));
                Assert.True(safety.Compute(), $"{name} {tolOverD}: {safety.Status} {safety.Error}");
                Assert.True(safety.MinLineDistance >= s.ApplyLength(d));
            }
        }
    }
}
