using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1802: the recentring compared with the path before it (forced with the internal MeshOffset.RecentreExtentsForTests), apart
    /// from MeshOffsetRecentreTests so that those use the public API only and compile against the library before the change.
    /// </summary>
    public class MeshOffsetRecentrePathTests
    {
        // inputs within 16 extents of the origin are not recentred: the result is the one of the path before #1802, bit for bit.
        // Compared in this process with that path forced (RecentreExtentsForTests = +infinity), not with recorded hashes: the
        // input's coordinates (cos, sin) and so the result's bits are not the same on every platform (Windows differed). "edge" is
        // just inside the limit (centre 270 against 16 x 17 = 272); beyond it (274) the two paths differ, which shows that the
        // comparison sees the recentring
        static MeshOffset OffsetWithoutRecentring(DMesh3 m, double d)
        {
            try {
                MeshOffset.RecentreExtentsForTests = double.PositiveInfinity;
                return MeshOffsetRecentreTests.Offset(m, d);
            } finally {
                MeshOffset.RecentreExtentsForTests = 0;
            }
        }

        [Theory]
        [InlineData(0, 0, 0, -1.5)]
        [InlineData(0, 0, 0, 1.5)]
        [InlineData(150, -200, 100, -1.5)]
        [InlineData(150, -200, 100, 1.5)]
        [InlineData(270, 270, -270, -1.5)]
        [InlineData(270, 270, -270, 1.5)]
        public void NearTheOrigin_BitIdenticalToThePathBefore(double x, double y, double z, double d)
        {
            DMesh3 m = MeshOffsetRecentreTests.Translated(MeshOffsetRecentreTests.Cylinder(), new Vector3d(x, y, z));
            Assert.Equal("", Invariance.Difference(OffsetWithoutRecentring(m, d).Result, MeshOffsetRecentreTests.Offset(m, d).Result));
        }

        [Fact]
        public void BeyondTheLimit_ThePathsDiffer()
        {
            DMesh3 m = MeshOffsetRecentreTests.Translated(MeshOffsetRecentreTests.Cylinder(), new Vector3d(1000, 9030, 0));
            Assert.NotEqual("", Invariance.Difference(OffsetWithoutRecentring(m, -1.5).Result, MeshOffsetRecentreTests.Offset(m, -1.5).Result));
        }
    }
}
