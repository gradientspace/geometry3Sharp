using System;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The float boxes of <see cref="DMeshAABBTree3"/> contain the double boxes also for finite coordinates beyond the float
    /// range (#1950: such a value rounded to the wrong infinity, so the float box lay inside the double box).
    /// </summary>
    public class AabbFloatBoxRangeTests
    {
        [Theory]
        [InlineData(double.MaxValue)] [InlineData(-double.MaxValue)] [InlineData(1e39)] [InlineData(-1e39)]
        [InlineData(3.5e38)] [InlineData(-3.5e38)] [InlineData(3.4028235677973366e38)] [InlineData(-3.4028235677973366e38)]
        [InlineData(3.4028234663852886e38)] [InlineData(-3.4028234663852886e38)] [InlineData(3.4028235e38)]
        public void RoundDownUp_Contain_TheFiniteValue(double v)
        {
            double lo = DMeshAABBTree3.round_down(v), hi = DMeshAABBTree3.round_up(v);
            Assert.True(lo <= v && v <= hi, v + ": [" + lo + ", " + hi + "]");
        }

        [Fact]
        public void RoundDownUp_BeyondTheFloatRange_AreTheNearFloatLimitAndTheInfinity()
        {
            Assert.Equal(float.NegativeInfinity, DMeshAABBTree3.round_down(-double.MaxValue));
            Assert.Equal(-float.MaxValue, DMeshAABBTree3.round_up(-double.MaxValue));
            Assert.Equal(float.MaxValue, DMeshAABBTree3.round_down(double.MaxValue));
            Assert.Equal(float.PositiveInfinity, DMeshAABBTree3.round_up(double.MaxValue));
            Assert.Equal(float.MaxValue, DMeshAABBTree3.round_down(1e39));
            Assert.Equal(-float.MaxValue, DMeshAABBTree3.round_up(-1e39));
        }

        [Fact]
        public void RoundDownUp_InfinitiesAndNaN_KeepTheirValue()
        {
            Assert.Equal(float.PositiveInfinity, DMeshAABBTree3.round_up(double.PositiveInfinity));
            Assert.Equal(float.PositiveInfinity, DMeshAABBTree3.round_down(double.PositiveInfinity));
            Assert.Equal(float.NegativeInfinity, DMeshAABBTree3.round_up(double.NegativeInfinity));
            Assert.Equal(float.NegativeInfinity, DMeshAABBTree3.round_down(double.NegativeInfinity));
            Assert.True(float.IsNaN(DMeshAABBTree3.round_down(double.NaN)) && float.IsNaN(DMeshAABBTree3.round_up(double.NaN)));
        }

        // a triangle whose x lies at +-x0 (x0 beyond the float range): every float box of the traversal contains its double box
        [Theory]
        [InlineData(1e39)] [InlineData(-1e39)] [InlineData(1e300)] [InlineData(-1e300)]
        public void NextBoxF_ContainsTheTriangle_BeyondTheFloatRange(double x0)
        {
            var mesh = new DMesh3();
            for (int k = 0; k < 20; ++k) {      // a strip of 38 triangles (a single triangle is a leaf root with no box visit)
                mesh.AppendVertex(new Vector3d(x0, k, 0));
                mesh.AppendVertex(new Vector3d(x0, k, 1));
                if (k > 0) {
                    mesh.AppendTriangle(2 * k - 2, 2 * k - 1, 2 * k);
                    mesh.AppendTriangle(2 * k - 1, 2 * k + 1, 2 * k);
                }
            }
            var tree = new DMeshAABBTree3(mesh, true);
            int boxes = 0;
            var traversal = new DMeshAABBTree3.TreeTraversal() {
                NextBoxF = (b, d) => {
                    ++boxes;
                    Assert.True((double)b.Min.x <= x0 && x0 <= (double)b.Max.x, x0 + ": box x [" + b.Min.x + ", " + b.Max.x + "]");
                    return true;
                },
                NextTriangleF = t => { }
            };
            tree.DoTraversal(traversal);
            Assert.True(boxes > 0);
        }
    }
}
