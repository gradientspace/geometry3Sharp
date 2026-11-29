using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// A cancel first seen during or after the post-processing makes Solidify.Compute() false with no result (the Boolean got it in #1818),
    /// also a CancelF that is true only once (the post-processing consumes it), and it is not reported as an empty result.
    /// </summary>
    public class MeshWindingNumberSolidifyCancelTests
    {
        // extent 1.5: inside [1, 2), so that Compute() runs on the mesh as it is and PhaseMilliseconds of the instance fills while it runs
        static DMesh3 Slab(double thickness)
        {
            var g = new TrivialBox3Generator { Box = new Box3d(new Vector3d(0.75, 0.75, thickness / 2), new Vector3d(0.75, 0.75, thickness / 2)) };
            g.Generate();
            return g.MakeDMesh();
        }

        static MeshWindingNumberSolidify Op(double thickness) =>
            new MeshWindingNumberSolidify(Slab(thickness)) { GridResolution = 24, CleanupResult = true, ReduceTolerance = 0.1 };

        [Theory]
        [InlineData("cleanup", false)]
        [InlineData("reduce", false)]
        [InlineData("cleanup", true)]
        [InlineData("reduce", true)]
        public void CancelFirstSeenInPostProcessing_IsFalse_WithoutResult(string phase, bool oneShot)
        {
            var op = Op(0.5);
            bool fired = false;
            op.CancelF = () => {
                if (!op.PhaseMilliseconds.ContainsKey(phase)) return false;
                if (oneShot && fired) return false;
                fired = true;
                return true;
            };
            Assert.False(op.Compute());
            Assert.True(fired);
            Assert.Null(op.Result);
            Assert.Equal("", op.ResultReason);
        }

        // a thin foil gives an empty contour: a cancel seen in the post-processing is a cancel, not "result empty"
        [Fact]
        public void CancelOnAThinFoil_IsNotReportedAsAnEmptyResult()
        {
            var op = Op(0.005);
            bool fired = false;
            op.CancelF = () => {
                if (fired || !op.PhaseMilliseconds.ContainsKey("cleanup")) return false;
                fired = true;
                return true;
            };
            Assert.False(op.Compute());
            Assert.True(fired);
            Assert.Null(op.Result);
            Assert.NotEqual(MeshWindingNumberSolidify.EmptyResult, op.ResultReason);
        }

        [Fact]
        public void NoCancel_IsASolid_AndTheInstanceIsReusableAfterACancel_AndNullCancelFIsNotCancelled()
        {
            var op = Op(0.5);
            Assert.True(op.Compute());
            Assert.True(op.Result.TriangleCount > 0 && Invariance.AllFinite(op.Result));
            Assert.Equal("", MeshRobustRepair.NotCleanReasons(op.Result));
            DMesh3 first = op.Result;

            bool cancel = true;
            op.CancelF = () => cancel;
            Assert.False(op.Compute());
            Assert.Null(op.Result);
            cancel = false;
            Assert.True(op.Compute());
            Assert.Equal("", Invariance.Difference(first, op.Result));

            op.CancelF = null;
            Assert.True(op.Compute());
            Assert.Equal("", Invariance.Difference(first, op.Result));
        }
    }
}
