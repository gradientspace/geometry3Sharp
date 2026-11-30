using System;
using System.Collections.Generic;
using System.Diagnostics;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    public class PointCloudSurfaceNodeCacheTests
    {
        readonly ITestOutputHelper output;
        public PointCloudSurfaceNodeCacheTests(ITestOutputHelper output) { this.output = output; }

        // a Fibonacci sphere of radius 1 with correctly rounded sine and cosine (PortableMath: the same input bits on every platform)
        internal static List<Vector3d> Sphere(int n)
        {
            var pts = new List<Vector3d>();
            double ga = Math.PI * (3 - Math.Sqrt(5));
            for (int i = 0; i < n; i++) {
                double y = 1 - 2.0 * (i + 0.5) / n, r = Math.Sqrt(1 - y * y), th = ga * i;
                pts.Add(new Vector3d(r * PortableMath.Cos(th), y, r * PortableMath.Sin(th)));
            }
            return pts;
        }

        internal static ulong Hash(DMesh3 m)
        {
            ulong h = 14695981039346656037UL;
            Action<ulong> add = x => { h ^= x; h *= 1099511628211UL; };
            add((ulong)m.MaxVertexID); add((ulong)m.MaxTriangleID);
            for (int v = 0; v < m.MaxVertexID; ++v) {
                if (!m.IsVertex(v)) { add(1); continue; }
                Vector3d p = m.GetVertex(v);
                add((ulong)BitConverter.DoubleToInt64Bits(p.x)); add((ulong)BitConverter.DoubleToInt64Bits(p.y)); add((ulong)BitConverter.DoubleToInt64Bits(p.z));
            }
            for (int t = 0; t < m.MaxTriangleID; ++t) {
                if (!m.IsTriangle(t)) { add(2); continue; }
                Index3i tv = m.GetTriangle(t);
                add((ulong)tv.a); add((ulong)tv.b); add((ulong)tv.c);
            }
            return h;
        }

        static bool PinnedPlatform =>
            System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux)
            && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64
            && !System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework");

        // the dense cache of every node against the band-only memo of before (DenseNodeLimit 0: the path of master, kept for grids above the
        // limit), in process: the same mesh bit for bit on every platform. Small inputs (the time rule: two runs each): n = 400 with the default
        // cube, n = 1000 with a cube twice the default. Also the hash of master's mesh (0b445b1f), on Linux x64 net10.0 only: the normals stage
        // and the wrap use the platform's libm (#1843), so the bits elsewhere are not those of the pin. And the speed-up itself: with the dense
        // cache the field is evaluated about once per lattice node (at most 1.1 times: two threads can evaluate the same node), with the band-only
        // memo the wrap-only nodes are evaluated up to four times each (1.8 to 2.4 times the nodes here, asserted above 1.5)
        [Theory]
        [InlineData(400, 0.0, 0xBF2F7AF550211507UL)]
        [InlineData(1000, 0.08, 0x5F2E4166B7F1728FUL)]
        public void DenseCache_GivesTheMeshOfTheBandMemo_EvaluatingEachNodeOnce(int n, double cube, ulong masterHash)
        {
            List<Vector3d> pts = Sphere(n);
            var dense = new PointCloudSurface(pts) { CubeSize = cube };
            Assert.True(dense.Compute(), dense.Status + " " + dense.Error);
            Assert.True(dense.DenseNodeCache);
            var band = new PointCloudSurface(pts) { CubeSize = cube, DenseNodeLimit = 0 };
            Assert.True(band.Compute(), band.Status + " " + band.Error);
            Assert.False(band.DenseNodeCache);
            ulong h = Hash(dense.Result);
            Assert.Equal(Hash(band.Result), h);
            if (PinnedPlatform) Assert.True(h == masterHash, "hash " + h.ToString("X16"));
            Assert.True(dense.LatticeNodes > 0 && dense.LatticeNodes == band.LatticeNodes);
            Assert.True(dense.LatticeEvaluations <= 1.1 * dense.LatticeNodes, "dense: " + dense.LatticeEvaluations + " evaluations for " + dense.LatticeNodes + " nodes");
            Assert.True(band.LatticeEvaluations > 1.5 * band.LatticeNodes, "band memo: " + band.LatticeEvaluations + " evaluations for " + band.LatticeNodes + " nodes");
        }

        // parallel equals serial with the shared node array (threads that compute the same node store the same bits), and Compute twice on one
        // instance gives the same mesh and counts (the array and the counters belong to the run). n = 400, a cube twice the default
        [Fact]
        public void ParallelEqualsSerial_AndReuse()
        {
            List<Vector3d> pts = Sphere(400);
            var parallel = new PointCloudSurface(pts) { Parallel = true, CubeSize = 0.2 };
            Assert.True(parallel.Compute(), "parallel Compute: " + parallel.Status + " " + parallel.Error);
            ulong h = Hash(parallel.Result);
            long nodes = parallel.LatticeNodes;
            var serial = new PointCloudSurface(pts) { Parallel = false, CubeSize = 0.2 };
            Assert.True(serial.Compute(), "serial Compute: " + serial.Status + " " + serial.Error);
            Assert.Equal(h, Hash(serial.Result));
            Assert.Equal(nodes, serial.LatticeEvaluations);         // (serial: exactly once per node)
            Assert.True(parallel.Compute(), "parallel Compute, second run on the instance: " + parallel.Status + " " + parallel.Error);
            Assert.True(parallel.DenseNodeCache, "the dense node cache was not used (the grid is small enough for it)");
            Assert.Equal(h, Hash(parallel.Result));
            Assert.Equal(nodes, parallel.LatticeNodes);
            // (parallel: every node is evaluated at least once; two threads can evaluate the same node before either stores it, so there is
            // no upper bound that does not depend on the schedule, #1940: the exact count is the serial assertion above)
            Assert.True(nodes <= parallel.LatticeEvaluations,
                "parallel evaluations " + parallel.LatticeEvaluations + " are fewer than the " + nodes + " lattice nodes");
        }
    }
}
