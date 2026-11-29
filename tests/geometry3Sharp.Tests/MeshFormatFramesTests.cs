using System;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Position round trips of the mesh formats over Similarity.All() (scale and position matrix,
    /// docs/qa/scale-position-matrix.md, area 5): a mesh far from the origin (UTM) or at another scale must come back from a
    /// write and a read with the precision of the format: the double formats bit for bit (so also the 2^k frames and the rotations),
    /// glTF (float32 by definition; the writer keeps the offset in the node) within 1e-7 of the model size, not of the
    /// coordinate magnitude. Not covered, owned by open PRs: STL (#1811), OFF and the other writers of #1826, GLTFReader (#1846).
    /// </summary>
    public class MeshFormatFramesTests
    {
        static DMesh3 Model(Similarity s)
        {
            DMesh3 mesh = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 5 }.Generate().MakeDMesh();
            foreach (int v in mesh.VertexIndices().ToList())
                mesh.SetVertex(v, mesh.GetVertex(v) * (1.0 + 0.1 * Math.Sin(v)));      // no round coordinates
            return Invariance.Transformed(mesh, s);
        }

        public static System.Collections.Generic.IEnumerable<object[]> DoubleFormats() =>
            Similarity.All().SelectMany(s => new[] { "obj", "ply", "3mf", "g3mesh" }.Select(e => new object[] { e, s.Name }));

        [Theory]
        [MemberData(nameof(DoubleFormats))]
        public void DoubleFormats_RoundTrip_PositionsBitForBit(string extension, string frame)
        {
            Similarity s = Similarity.ByName(frame);
            DMesh3 mesh = Model(s);
            foreach (bool binary in new[] { false, true }) {
                WriteOptions options = WriteOptions.Defaults;
                options.bWriteBinary = binary;
                DMesh3 back = MeshFormatTestUtil.WriteRead(mesh, extension, options);
                Assert.Equal(mesh.VertexCount, back.VertexCount);
                Assert.Equal(mesh.TriangleCount, back.TriangleCount);
                Assert.Equal("", Invariance.Difference(mesh, back));
                Assert.True(back.IsClosed());
            }
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Gltf_RoundTrip_PositionsWithinFloatOfTheModelSize(string frame)
        {
            Similarity s = Similarity.ByName(frame);
            DMesh3 mesh = Model(s);
            double size = mesh.GetBounds().MaxDim;
            foreach (string extension in new[] { "gltf", "glb" }) {
                DMesh3 back = MeshFormatTestUtil.WriteRead(mesh, extension, WriteOptions.Defaults);
                Assert.Equal(mesh.VertexCount, back.VertexCount);
                Assert.Equal(mesh.TriangleCount, back.TriangleCount);
                double max = 0;
                var a = mesh.Vertices().ToArray(); var b = back.Vertices().ToArray();
                for (int i = 0; i < a.Length; ++i) max = Math.Max(max, a[i].Distance(b[i]));
                Assert.True(max <= 1e-7 * size, $"{frame} {extension}: error {max} for a model of size {size}");
                Assert.True(back.IsClosed());
            }
        }
    }
}
