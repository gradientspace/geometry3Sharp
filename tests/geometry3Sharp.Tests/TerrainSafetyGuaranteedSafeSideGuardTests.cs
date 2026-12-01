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
            // the same instance without the seam: the fixed reach, a successful run on the safe side (nothing of the refusal stays)
            safety.ReachHorizontalInGuaranteed = false;
            Assert.True(safety.Compute(), safety.Error);
            Assert.True(safety.MinLineDistance >= 8);
            Assert.Null(safety.Error);
        }
    }
}
