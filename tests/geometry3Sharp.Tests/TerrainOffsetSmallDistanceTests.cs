using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1786 (API pass): TerrainOffset's step count `ToIntSaturating(depth / (0.25 d)) + 10` wrapped to a negative number when the
    /// ratio reached 2^31 - 10 (a small Distance under a high relief), so no sample was found and a valid input returned false; and a
    /// Distance below the precision of the heights could not step at all (each step left z unchanged, up to 2^31 steps per sample).
    /// Uses only members that exist before the fix.
    /// </summary>
    public class TerrainOffsetSmallDistanceTests
    {
        static DMesh3 Grid(double x0, double y0, double x1, double y1, int n, Func<double, double, double> h)
        {
            DMesh3 mesh = new DMesh3();
            int[,] vid = new int[n, n];
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    double x = x0 + (x1 - x0) * i / (n - 1), y = y0 + (y1 - y0) * j / (n - 1);
                    vid[i, j] = mesh.AppendVertex(new Vector3d(x, y, h(x, y)));
                }
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    mesh.AppendTriangle(vid[i, j], vid[i + 1, j], vid[i + 1, j + 1]);
                    mesh.AppendTriangle(vid[i, j], vid[i + 1, j + 1], vid[i, j + 1]);
                }
            return mesh;
        }

        // a 3000 m relief (a plane rising 10 per unit over 300) and a 1e-5 offset: depth / (0.25 d) is about 3.6e9, beyond int. Unit
        // cells, so the distances are exact to about 1e-9 (with long triangles the squared distance of a point 1e-5 away loses its
        // digits), and a merge tolerance in units of d (the default, 5 % of a cell, is far larger than d)
        [Fact]
        public void SmallDistanceUnderAHighRelief_IsComputed()
        {
            DMesh3 terrain = Grid(0, 0, 300, 300, 301, (x, y) => 10 * x);
            const double d = 1e-5;
            var off = new TerrainOffset(terrain, d) { GridResolution = 8, Tolerance = 1e-3 * d };
            Assert.True(off.Compute());
            Assert.True(off.Result.TriangleCount > 0);
            var spatial = new DMeshAABBTree3(terrain, true);
            foreach (Vector3d v in off.Result.Vertices()) {
                Assert.True(v.IsFinite);
                int t = spatial.FindNearestTriangle(v);
                double dist = Math.Sqrt(MeshQueries.TriDistanceSqr(terrain, t, v));
                Assert.InRange(dist, 0.5 * d, 1.5 * d);
            }
        }

        // a Distance below 2^-40 of the largest coordinate is refused at once. Before, on a flat terrain at height 1000 (the distance
        // of a point above it is exact) a Distance of 1.2 ulp(1000) stalled every sample: the first step lands 1 ulp above (distance
        // <= Distance), and a step of 0.3 ulp leaves z unchanged, so each sample ran its full step count, which grows with the relief
        // over Distance (a 1e-6 bump at one corner: 16 s; 6e-5: about 16 minutes). Guarded by a timeout, so the old code fails
        // in 5 s instead of running on.
        [Fact]
        public void DistanceBelowThePrecisionOfTheHeights_IsRefusedQuickly()
        {
            DMesh3 terrain = Grid(0, 0, 1, 1, 5, (x, y) => x == 1 && y == 1 ? 1000 + 1e-6 : 1000);
            bool cancel = false;
            var off = new TerrainOffset(terrain, 1.2 * Math.Pow(2, -43)) { GridResolution = 2, CancelF = () => Volatile.Read(ref cancel) };
            Task<bool> run = Task.Run(() => off.Compute());
            bool ended = run.Wait(TimeSpan.FromSeconds(5));
            if (!ended) Volatile.Write(ref cancel, true);
            Assert.True(ended, "TerrainOffset with Distance 1.2 ulp(1000) did not end within 5 s");
            Assert.False(run.Result);
            Assert.Null(off.Result);

            // the bound for coordinates in [512, 1024): 2^9 * 2^-40 = 2^-31
            double bound = Math.Pow(2, -31);
            Assert.False(new TerrainOffset(terrain, 0.75 * bound) { GridResolution = 2 }.Compute());
            Assert.False(new TerrainOffset(terrain, -0.75 * bound) { GridResolution = 2 }.Compute());
            var at = new TerrainOffset(terrain, bound) { GridResolution = 2 };
            Assert.True(at.Compute());
            Assert.True(at.Result.TriangleCount > 0);
        }

        [Fact]
        public void NullTerrain_ReturnsFalse()
        {
            var off = new TerrainOffset(null, 1);
            Assert.False(off.Compute());
            Assert.Null(off.Result);
        }
    }
}
