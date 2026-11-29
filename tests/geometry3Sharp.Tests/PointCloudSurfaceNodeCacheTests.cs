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
            && !System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework");

        // the mesh of master (0b445b1f, before the node cache) bit for bit: every node is now remembered, and a node value is a pure function of
        // the node, so nothing in the output changes. n = 1000 with the default cube, n = 4000 with a cube twice the default (the time rule).
        // Pinned on Linux net10.0 (the normals stage and the wrap use the platform's libm); elsewhere a second run must give the same mesh
        [Theory]
        [InlineData(1000, 0.0, 0x07380696503F85EEUL, 22908)]
        [InlineData(4000, 0.0436, 0xBF1BA4B312770B20UL, 19796)]
        public void Mesh_IsThatOfMasterBitForBit(int n, double cube, ulong expected, int triangles)
        {
            var s = new PointCloudSurface(Sphere(n)) { CubeSize = cube };
            Assert.True(s.Compute(), s.Status + " " + s.Error);
            Assert.Equal(triangles, s.Result.TriangleCount);
            ulong h = Hash(s.Result);
            if (PinnedPlatform) Assert.True(h == expected, "hash " + h.ToString("X16"));
            var again = new PointCloudSurface(Sphere(n)) { CubeSize = cube };
            Assert.True(again.Compute());
            Assert.Equal(h, Hash(again.Result));
        }

        // parallel equals serial with the shared node array (threads that compute the same node store the same bits), and Compute twice on one
        // instance gives the same mesh (the array belongs to the run). A cube twice the default (a serial run of the default grid alone is 3 s)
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
            Assert.Equal(h, Hash(parallel.Result));
            Assert.Equal(serial.GridNodes, parallel.GridNodes);
        }
    }
}
