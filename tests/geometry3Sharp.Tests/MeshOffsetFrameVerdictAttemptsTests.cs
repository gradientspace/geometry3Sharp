using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> the attempts of MeshOffset.Compute (#1977, MeshOffsetFrameVerdictTests): one at its own position, a repeat where the way back from a far position broke the verdict </summary>
    public class MeshOffsetFrameVerdictAttemptsTests
    {
        [Fact]
        public void WhenNoAttemptIsFree_TheFirstAttemptsResultIsReturned()
        {
            // seed 300245 at the UTM frame needs three attempts: with two, the second does not resolve (NotResolved on that grid) and the first attempt's
            // Success with SelfIntersectionFree false is the result, not the failure of the last
            DMesh3 input = MeshOffsetFrameVerdictTests.FuzzerInput(300245, out double d);
            var o = new MeshOffset(Invariance.Transformed(input, Similarity.Utm), d) { RelativeCellSize = 0.5, UseParallel = false, MaxAttempts = 2 };
            Assert.True(o.Compute());
            Assert.Equal(MeshOffset.Status.Success, o.ResultStatus);
            Assert.NotNull(o.Result);
            Assert.False(o.SelfIntersectionFree);
            Assert.Equal(2, o.Attempts);
            Assert.True(o.Result.IsClosed());
            Assert.True(o.BandDeviation < double.PositiveInfinity);
        }

        [Theory]
        [InlineData(300245, "utm")] [InlineData(300236, "rotated, scale 1e-3, utm")] [InlineData(300399, "rotated, scale 1e-3, utm")]
        public void FarFrame_RepeatsTheContouring_OriginDoesNot(int seed, string frame)
        {
            Similarity s = Similarity.ByName(frame);
            DMesh3 input = MeshOffsetFrameVerdictTests.FuzzerInput(seed, out double d);
            var at0 = new MeshOffset(new DMesh3(input), d) { RelativeCellSize = 0.5, UseParallel = false };
            Assert.True(at0.Compute());
            Assert.Equal(1, at0.Attempts);
            var far = new MeshOffset(Invariance.Transformed(input, s), d * s.Scale) { RelativeCellSize = 0.5, UseParallel = false };
            Assert.True(far.Compute());
            Assert.True(far.SelfIntersectionFree);
            Assert.True(far.Attempts >= 2, "attempts " + far.Attempts);      // (the first contour broke on the way back)
        }
    }
}
