using g3;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 3A (4A-1) 24-ball dense104 differential test (tagged Slow per docs/design/EXACT_MESH_PARTITION.md §5.1).
    /// Separate class from ExactBooleanCellGraphTests so Stryker's narrowed boolean shard filters keep fast coverage passes.
    /// </summary>
    public class ExactBooleanCellGraphSlowTests
    {
        [Fact]
        [Trait("Category", "Slow")]
        public void Dense104_24Balls_CellGraphMatchesPerPatchBitForBit()
        {
            DMesh3[] balls = ExactBooleanCellGraphTests.MakeDense104(24);
            var on = new ExactMeshBoolean(balls, Ops.Union) {
                RecordCertificate = true,
                TrackFaceProvenance = true
            };
            var off = new ExactMeshBoolean(balls, Ops.Union) {
                RecordCertificate = true,
                TrackFaceProvenance = true,
                CellGraphMinMeshes = int.MaxValue
            };
            Assert.True(on.Compute(), on.Error ?? on.Status.ToString());
            Assert.True(off.Compute(), off.Error ?? off.Status.ToString());
            ExactBooleanCellGraphTests.AssertBitIdentical(on, off);
            Assert.True(on.CellGraphAnchorRays < on.Patches);
            Assert.True(on.CellGraphChainReused > 0);
            Assert.True(on.CellGraphFastCase1 + on.CellGraphFastCase2 > 0);
        }
    }
}
