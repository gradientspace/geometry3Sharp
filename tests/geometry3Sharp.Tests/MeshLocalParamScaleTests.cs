using System;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1841: the weights of the upwind-average exponential map must not depend on the scale of the mesh.</summary>
    public class MeshLocalParamScaleTests
    {
        static DMesh3 Bump()
        {
            var m = new DMesh3();
            const int n = 20;
            int[,] id = new int[n, n];
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    double x = -2 + 4.0 * i / (n - 1), y = -2 + 4.0 * j / (n - 1);
                    id[i, j] = m.AppendVertex(new Vector3d(x, y, 0.4 * Math.Exp(-(x * x + y * y) / 2)));
                }
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        // |uv| / scale per vertex (rotation of the frame does not change it)
        static float[] Lengths(DMesh3 m, double scale, out int count)
        {
            MeshNormals.QuickCompute(m);
            int seed = m.VertexIndices().OrderBy(v => (m.GetVertex(v) - m.GetBounds().Center).LengthSquared).First();
            var mlp = new MeshLocalParam(m.MaxVertexID, v => (Vector3f)m.GetVertex(v), v => m.GetVertexNormal(v), v => m.VtxVerticesItr(v));
            Frame3f frame = new Frame3f((Vector3f)m.GetVertex(seed), m.GetVertexNormal(seed));
            mlp.ComputeToMaxDistance(frame, m.GetTriangle(m.VtxTrianglesItr(seed).First()), float.MaxValue / 2);
            var r = m.VertexIndices().Select(v => (float)(mlp.GetUV(v).Length / scale)).ToArray();
            count = r.Length;
            return r;
        }

        // the positions are floats: frames with a translation lose them (UTM coordinates), the others are compared
        [Theory]
        [MemberData(nameof(Frames))]
        public void ExponentialMapUpwindAvg_InEveryFrame_SameUV(string similarity)
        {
            Similarity s = Similarity.ByName(similarity);
            float[] reference = Lengths(Bump(), 1, out int n);
            float[] r = Lengths(Invariance.Transformed(Bump(), s), s.Scale, out int n2);
            Assert.Equal(n, n2);
            Assert.True(reference.Max() > 2.5f && reference.All(x => !float.IsNaN(x) && !float.IsInfinity(x)));
            if (s.IsExact)
                Assert.Equal(reference, r);
            else
                for (int i = 0; i < n; ++i)
                    Assert.True(Math.Abs(reference[i] - r[i]) < 1e-3f, $"{s.Name}: vertex {i}: {reference[i]} vs {r[i]}");
        }

        public static System.Collections.Generic.IEnumerable<object[]> Frames() =>
            Similarity.All().Where(s => s.Translation == Vector3d.Zero).Select(s => new object[] { s.Name });

        [Fact]
        public void Compute_Twice_SameUV()
        {
            DMesh3 m = Bump();
            Assert.Equal(Lengths(m, 1, out _), Lengths(m, 1, out _));
        }

        // the squared distance 1e-40 is a float above zero, its inverse overflows: the UV is the neighbour's, not NaN
        [Fact]
        public void VertexAtTheNeighbourWithinFloatRange_UVIsFinite()
        {
            var m = new DMesh3();
            int c = m.AppendVertex(new Vector3d(0, 0, 0));
            int[] r = new int[6];
            for (int i = 0; i < 6; ++i) r[i] = m.AppendVertex(new Vector3d(Math.Cos(i * Math.PI / 3), Math.Sin(i * Math.PI / 3), 0));
            int e = m.AppendVertex(new Vector3d(1e-20, 1e-21, 0));
            m.AppendTriangle(c, r[0], e); m.AppendTriangle(c, e, r[1]); m.AppendTriangle(e, r[0], r[1]);
            for (int i = 1; i < 6; ++i) m.AppendTriangle(c, r[i], r[(i + 1) % 6]);
            MeshNormals.QuickCompute(m);
            var mlp = new MeshLocalParam(m.MaxVertexID, v => (Vector3f)m.GetVertex(v), v => m.GetVertexNormal(v), v => m.VtxVerticesItr(v));
            Frame3f frame = new Frame3f((Vector3f)m.GetVertex(r[3]), m.GetVertexNormal(r[3]));
            mlp.ComputeToMaxDistance(frame, m.GetTriangle(m.VtxTrianglesItr(r[3]).First()), float.MaxValue / 2);
            foreach (int v in m.VertexIndices()) {
                Vector2f uv = mlp.GetUV(v);
                Assert.True(!float.IsNaN(uv.x) && !float.IsNaN(uv.y) && !float.IsInfinity(uv.x) && !float.IsInfinity(uv.y), "uv of vertex " + v);
            }
            Assert.True(mlp.GetUV(e).Distance(mlp.GetUV(c)) < 1e-4f);
        }
    }
}
