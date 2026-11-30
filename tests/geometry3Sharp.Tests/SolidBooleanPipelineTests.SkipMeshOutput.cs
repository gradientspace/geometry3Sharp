using System.Collections.Generic;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    public partial class SolidBooleanPipelineTests
    {
        [Fact]
        public void ConfigureBoolean_SettingSkipMeshOutput_IsForcedOff_SinglePassAndBatchUnion()
        {
            DMesh3 a = new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(0, 0, 0, 2, 2, 2)) }.Generate().MakeDMesh();
            DMesh3 b = new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(1, 0, 0, 3, 2, 2)) }.Generate().MakeDMesh();
            DMesh3 c = new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(2, 0, 0, 4, 2, 2)) }.Generate().MakeDMesh();

            // 1. Single-pass runBoolean
            var single = new SolidBooleanPipeline(a, b, ExactMeshBoolean.Operations.Union) {
                ConfigureBoolean = op => {
                    op.RetainClassification = true;
                    op.SkipMeshOutput = true;
                }
            };
            Assert.True(single.Compute(), single.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, single.Status);
            Assert.NotNull(single.Result);
            Assert.True(single.Report.Clean, single.Report.NotCleanReason);
            Assert.True(single.Result.IsClosed());
            Assert.True(single.Result.CheckValidity(true, FailMode.ReturnOnly));
            foreach (Vector3d p in single.Result.Vertices())
                Assert.True(p.IsFinite);

            // 2. BatchUnion = ForceBatched (exercises both leaf runBoolean and merge runBatchMerge)
            var batched = new SolidBooleanPipeline(new List<DMesh3> { a, b, c }, ExactMeshBoolean.Operations.Union) {
                BatchUnion = SolidBooleanPipeline.BatchUnionModes.ForceBatched,
                ConfigureBoolean = op => {
                    op.RetainClassification = true;
                    op.SkipMeshOutput = true;
                }
            };
            Assert.True(batched.Compute(), batched.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, batched.Status);
            Assert.NotNull(batched.Result);
            Assert.True(batched.Report.Clean, batched.Report.NotCleanReason);
            Assert.True(batched.Result.IsClosed());
            Assert.True(batched.Result.CheckValidity(true, FailMode.ReturnOnly));
            foreach (Vector3d p in batched.Result.Vertices())
                Assert.True(p.IsFinite);
        }
    }
}
