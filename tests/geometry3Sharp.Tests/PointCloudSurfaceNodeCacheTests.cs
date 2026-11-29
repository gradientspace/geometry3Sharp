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
        // limit), in process: the same mesh bit for bit on every platform, n = 1000 with the default cube and n = 4000 with a cube twice the
        // default (the time rule). Also the hash of master's mesh (0b445b1f), on Linux x64 net10.0 only: the normals stage and the wrap use the
        // platform's libm (#1843), so the bits elsewhere are not those of the pin
        [Theory]
        [InlineData(1000, 0.0, 0x07380696503F85EEUL)]
        [InlineData(4000, 0.0436, 0xBF1BA4B312770B20UL)]
        public void DenseCache_GivesTheMeshOfTheBandMemo(int n, double cube, ulong masterHash)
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
        }

        // parallel equals serial with the shared node array (threads that compute the same node store the same bits), and Compute twice on one
        // instance gives the same mesh (the array belongs to the run). A cube twice the default
        [Fact]
        public void ParallelEqualsSerial_AndReuse()
        {
            List<Vector3d> pts = Sphere(1000);
            var parallel = new PointCloudSurface(pts) { Parallel = true, CubeSize = 0.08 };
            Assert.True(parallel.Compute());
            ulong h = Hash(parallel.Result);
            var serial = new PointCloudSurface(pts) { Parallel = false, CubeSize = 0.08 };
            Assert.True(serial.Compute());
            Assert.Equal(h, Hash(serial.Result));
            Assert.True(parallel.Compute());
            Assert.True(parallel.DenseNodeCache);
            Assert.Equal(h, Hash(parallel.Result));
            Assert.Equal(serial.GridNodes, parallel.GridNodes);
        }
    }
}
