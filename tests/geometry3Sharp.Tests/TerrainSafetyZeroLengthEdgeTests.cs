using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1921: TerrainSafetyLines (AlongSurface) in the frame "rotated (about z), scale 1e-3, utm" (cells of 1e-3 m at 5.7e6 m, an ulp of 1e-9):
    /// a split of an edge whose midpoint rounds onto the opposite vertex of a cap left a zero-length interior edge and two triangles of zero area
    /// in RemeshedTerrain; PolyhedralGeodesicDistance refused the mesh. The rough terrain of #1898 on 31 x 31 cells, one source at the middle.
    /// </summary>
    public class TerrainSafetyZeroLengthEdgeTests
    {
        readonly ITestOutputHelper output;
        public TerrainSafetyZeroLengthEdgeTests(ITestOutputHelper output) { this.output = output; }

        static DMesh3 Terrain(Func<Vector3d, Vector3d> f, int n)
        {
            var rnd = new Random(5);
            double a = rnd.NextDouble() * 6, b = rnd.NextDouble() * 6, c = rnd.NextDouble() * 6;
            var m = new DMesh3();
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    var p = new Vector3d(i, j, 3 * PortableMath.Sin(.9 * i + a) * PortableMath.Cos(.8 * j + b) + 1.5 * PortableMath.Sin(2.1 * i + 1.3 * j + c));
                    m.AppendVertex(f == null ? p : f(p));
                }
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    int p = j * n + i;
                    m.AppendTriangle(p, p + 1, p + n + 1);
                    m.AppendTriangle(p, p + n + 1, p + n);
                }
            return m;
        }

        [Fact]
        public void ExtremeFrame_RemeshedTerrain_HasNoZeroLengthEdge_AndNoZeroAreaTriangle()
        {
            Similarity s = Similarity.RotatedUtmMillimetre;
            s = new Similarity(s.Name + " (about z)", s.Scale, Matrix3d.AxisAngleD(Vector3d.AxisZ, 31), s.Translation);
            DMesh3 terrain = Terrain(s.Apply, 31);
            int src = 15 * 31 + 15;
            var sl = new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { terrain.GetVertex(src) } }, s.ApplyLength(5)) { Mode = TerrainSafetyLines.Modes.AlongSurface };
            Assert.True(sl.Compute());
            DMesh3 mesh = sl.RemeshedTerrain;
            int zero = 0;
            foreach (int e in mesh.EdgeIndices()) { Index2i ev = mesh.GetEdgeV(e); if (mesh.GetVertex(ev.a) == mesh.GetVertex(ev.b)) zero++; }
            output.WriteLine($"{mesh.TriangleCount} tris, zero-length edges {zero}");
            Assert.Equal(0, zero);
            Assert.True(mesh.TriangleIndices().All(t => !TerrainSafetyRemeshedTerrainTests.HasZeroArea(mesh, t)));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var pg = new PolyhedralGeodesicDistance(mesh);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, pg.Compute(new[] { mesh.VertexIndices().First() }));
            output.WriteLine($"pg {sw.Elapsed.TotalSeconds:F1}s");
        }
    }
}
