using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1818: a cancel first seen after the contouring (during or after the post-processing) makes Compute() false.</summary>
    public class MeshWindingNumberBooleanCancelTests
    {
        static DMesh3 Box(Vector3d p)
        {
            var g = new TrivialBox3Generator { Box = new Box3d(p, Vector3d.One) };
            g.Generate();
            return g.MakeDMesh();
        }

        static MeshWindingNumberBoolean Op() =>
            new MeshWindingNumberBoolean(Box(Vector3d.Zero), Box(new Vector3d(0.5, 0, 0)), MeshWindingNumberBoolean.Operations.Union) {
                GridResolution = 20, CleanupResult = true, ReduceTolerance = 0.1
            };

        [Theory]
        [InlineData("cleanup")]
        [InlineData("reduce")]
        public void CancelFirstSeenInPostProcessing_IsFalse_WithoutResult(string phase)
        {
            var op = Op();
            bool observed = false;
            op.CancelF = () => {
                if (!op.PhaseMilliseconds.ContainsKey(phase)) return false;
                observed = true;
                return true;
            };
            Assert.False(op.Compute());
            Assert.True(observed);
            Assert.Null(op.Result);
        }

        [Fact]
        public void NoCancel_IsASolid_AndTheInstanceIsReusable()
        {
            var op = Op();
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
        }

        // CancelF that is true once (a flag reset when read): the post-processing may consume it, Compute() must still report it
        [Theory]
        [InlineData("cleanup")]
        [InlineData("reduce")]
        public void OneShotCancelFirstSeenInPostProcessing_IsFalse_WithoutResult(string phase)
        {
            var op = Op();
            bool fired = false;
            op.CancelF = () => {
                if (fired || !op.PhaseMilliseconds.ContainsKey(phase)) return false;
                fired = true;
                return true;
            };
            Assert.False(op.Compute());
            Assert.True(fired);
            Assert.Null(op.Result);
            // the next Compute() starts without the old cancel
            Assert.True(op.Compute());
            Assert.True(op.Result.TriangleCount > 0);
        }

        [Fact]
        public void NullCancelF_IsNotCancelled()
        {
            var op = Op();
            op.CancelF = null;
            Assert.True(op.Compute());
            Assert.True(op.Result.TriangleCount > 0);
        }
    }
}
