using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// OBJ forms that exporters write and that must read the same mesh (docs/qa/io-robustness-matrix.md): CRLF, lone CR, BOM, tabs,
    /// comments, relative (negative) indices, the four face forms, polygons, colored vertices, trailing spaces. Only inputs
    /// that read correctly today: a bad or short `v` line (#1869) and dropped faces (#1871) are not tested here.
    /// </summary>
    public class OBJRobustnessTests
    {
        const string Verts = "v 0 0 0\nv 1.5 0 0\nv 0 2.25 0\nv 0 0 3.125\n";
        const string Faces = "f 1 3 2\nf 1 2 4\nf 2 3 4\nf 1 4 3\n";

        static DMesh3 Read(byte[] data, ReadOptions options = null)
        {
            var b = new DMesh3Builder();
            IOReadResult r = new StandardMeshReader() { MeshBuilder = b }.Read(new MemoryStream(data, false), "obj", options ?? ReadOptions.Defaults);
            Assert.True(r.code == IOCode.Ok, r.message);
            return b.Meshes.Single();
        }

        static DMesh3 Read(string text) => Read(Encoding.ASCII.GetBytes(text));

        static readonly Vector3d[] P = { new Vector3d(0, 0, 0), new Vector3d(1.5, 0, 0), new Vector3d(0, 2.25, 0), new Vector3d(0, 0, 3.125) };
        static readonly int[][] Tris = { new[] { 0, 2, 1 }, new[] { 0, 1, 3 }, new[] { 1, 2, 3 }, new[] { 0, 3, 2 } };

        static DMesh3 Reference(Vector3d[] points, int[][] triangles)
        {
            var m = new DMesh3();
            foreach (Vector3d p in points) m.AppendVertex(p);
            foreach (int[] t in triangles) m.AppendTriangle(t[0], t[1], t[2]);
            return m;
        }

        // the same oriented triangles with the same coordinates as the faces of Faces (any vertex and triangle order)
        static void AssertTetrahedron(DMesh3 m)
        {
            Assert.Equal(4, m.VertexCount);
            Assert.Equal(4, m.TriangleCount);
            Assert.True(m.IsClosed());
            Assert.Equal("", Invariance.GeometricDifference(Reference(P, Tris), m));
        }

        static int VertexAt(DMesh3 m, Vector3d p)
        {
            return m.VertexIndices().Single(v => m.GetVertex(v) == p);
        }

        public static IEnumerable<object[]> Variants()
        {
            foreach (string n in new[] { "plain", "CRLF", "lone CR", "BOM", "tabs and trailing spaces", "comments and blank lines", "relative indices",
                "v//vn", "v/vt", "v/vt/vn", "vertex colors", "groups and objects", "usemtl without mtllib", "smoothing groups", "upper-case exponent" })
                yield return new object[] { n };
        }

        static byte[] Bytes(string variant)
        {
            string plain = Verts + Faces;
            switch (variant) {
                case "plain": return Encoding.ASCII.GetBytes(plain);
                case "CRLF": return Encoding.ASCII.GetBytes(plain.Replace("\n", "\r\n"));
                case "lone CR": return Encoding.ASCII.GetBytes(plain.Replace("\n", "\r"));
                case "BOM": return new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.ASCII.GetBytes(plain)).ToArray();
                case "tabs and trailing spaces": return Encoding.ASCII.GetBytes(plain.Replace(" ", "\t").Replace("\n", " \t \n"));
                case "comments and blank lines": return Encoding.ASCII.GetBytes("# a comment\n\n" + Verts.Replace("v 0 0 3.125", "# not a vertex\nv 0 0 3.125") + "\n\n# faces\n" + Faces);
                case "relative indices": return Encoding.ASCII.GetBytes(Verts + "f -4 -2 -3\nf -4 -3 -1\nf -3 -2 -1\nf -4 -1 -2\n");
                case "v//vn": return Encoding.ASCII.GetBytes(Verts + "vn 0 0 1\n" + Faces.Replace("f 1 3 2", "f 1//1 3//1 2//1").Replace("f 1 2 4", "f 1//1 2//1 4//1").Replace("f 2 3 4", "f 2//1 3//1 4//1").Replace("f 1 4 3", "f 1//1 4//1 3//1"));
                case "v/vt": return Encoding.ASCII.GetBytes(Verts + "vt 0 0\nvt 1 0\nvt 0 1\nvt 1 1\n" + Faces.Replace("f 1 3 2", "f 1/1 3/3 2/2").Replace("f 1 2 4", "f 1/1 2/2 4/4").Replace("f 2 3 4", "f 2/2 3/3 4/4").Replace("f 1 4 3", "f 1/1 4/4 3/3"));
                case "v/vt/vn": return Encoding.ASCII.GetBytes(Verts + "vt 0 0\nvn 0 0 1\n" + Faces.Replace("f 1 3 2", "f 1/1/1 3/1/1 2/1/1").Replace("f 1 2 4", "f 1/1/1 2/1/1 4/1/1").Replace("f 2 3 4", "f 2/1/1 3/1/1 4/1/1").Replace("f 1 4 3", "f 1/1/1 4/1/1 3/1/1"));
                case "vertex colors": return Encoding.ASCII.GetBytes(Verts.Replace("\n", " 0.5 0.25 1\n") + Faces);
                case "groups and objects": return Encoding.ASCII.GetBytes("o thing\n" + Verts + "g a\n" + Faces.Substring(0, 16) + "g b\n" + Faces.Substring(16));
                case "usemtl without mtllib": return Encoding.ASCII.GetBytes(Verts + "usemtl nothing\n" + Faces);
                case "smoothing groups": return Encoding.ASCII.GetBytes(Verts + "s 1\n" + Faces + "s off\n");
                case "upper-case exponent": return Encoding.ASCII.GetBytes(Verts.Replace("1.5", "1.5E+0").Replace("2.25", "225e-2").Replace("3.125", "3.125E0"));
            }
            throw new ArgumentException(variant);
        }

        [Theory]
        [MemberData(nameof(Variants))]
        public void Variants_ReadTheSameTetrahedron(string variant)
        {
            byte[] b = Bytes(variant);
            if (variant == "upper-case exponent") b = b.Concat(Encoding.ASCII.GetBytes(Faces)).ToArray();
            DMesh3 m = Read(b);
            AssertTetrahedron(m);
            switch (variant) {
                case "vertex colors":
                    Assert.True(m.HasVertexColors);
                    foreach (int v in m.VertexIndices()) Assert.Equal(new Vector3f(0.5f, 0.25f, 1f), m.GetVertexColor(v));
                    break;
                case "groups and objects": {
                    Assert.True(m.HasTriangleGroups);
                    // "f 1 3 2", "f 1 2 4" are group a, "f 2 3 4", "f 1 4 3" group b
                    var groups = m.TriangleIndices().GroupBy(t => m.GetTriangleGroup(t)).Select(g => g.Count()).OrderBy(c => c).ToArray();
                    Assert.Equal(new[] { 2, 2 }, groups);
                    int ga = m.GetTriangleGroup(m.TriangleIndices().First(t => TriangleHas(m, t, 0, 2, 1))), gb = m.GetTriangleGroup(m.TriangleIndices().First(t => TriangleHas(m, t, 1, 2, 3)));
                    Assert.NotEqual(ga, gb);
                    Assert.Equal(ga, m.GetTriangleGroup(m.TriangleIndices().First(t => TriangleHas(m, t, 0, 1, 3))));
                    Assert.Equal(gb, m.GetTriangleGroup(m.TriangleIndices().First(t => TriangleHas(m, t, 0, 3, 2))));
                    break;
                }
                case "v//vn":
                    Assert.True(m.HasVertexNormals);
                    foreach (int v in m.VertexIndices()) Assert.Equal(Vector3f.AxisZ, m.GetVertexNormal(v));
                    break;
                case "v/vt":
                    Assert.True(m.HasVertexUVs);
                    var uv = new[] { new Vector2f(0, 0), new Vector2f(1, 0), new Vector2f(0, 1), new Vector2f(1, 1) };
                    for (int k = 0; k < 4; ++k) Assert.Equal(uv[k], m.GetVertexUV(VertexAt(m, P[k])));
                    break;
                case "v/vt/vn":
                    Assert.True(m.HasVertexUVs && m.HasVertexNormals);
                    foreach (int v in m.VertexIndices()) { Assert.Equal(Vector2f.Zero, m.GetVertexUV(v)); Assert.Equal(Vector3f.AxisZ, m.GetVertexNormal(v)); }
                    break;
            }
        }

        // does triangle t have the vertices at P[a], P[b], P[c], in this cyclic order
        static bool TriangleHas(DMesh3 m, int t, int a, int b, int c)
        {
            Index3i tv = m.GetTriangle(t);
            Vector3d[] q = { m.GetVertex(tv.a), m.GetVertex(tv.b), m.GetVertex(tv.c) };
            for (int r = 0; r < 3; ++r)
                if (q[r] == P[a] && q[(r + 1) % 3] == P[b] && q[(r + 2) % 3] == P[c]) return true;
            return false;
        }

        [Fact]
        public void Polygons_AreTriangulatedAsAFan()
        {
            // a pentagon and a quad: 3 + 2 triangles
            DMesh3 m = Read("v 0 0 0\nv 1 0 0\nv 2 1 0\nv 1 2 0\nv 0 1 0\nv 3 0 0\nv 3 1 0\nf 1 2 3 4 5\nf 2 6 7 3\n");
            Assert.Equal(7, m.VertexCount);
            Assert.Equal(5, m.TriangleCount);
            // the fan (v0, vi, vi+1) of each polygon
            var pts = new[] { new Vector3d(0, 0, 0), new Vector3d(1, 0, 0), new Vector3d(2, 1, 0), new Vector3d(1, 2, 0), new Vector3d(0, 1, 0), new Vector3d(3, 0, 0), new Vector3d(3, 1, 0) };
            Assert.Equal("", Invariance.GeometricDifference(Reference(pts, new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 3 }, new[] { 0, 3, 4 }, new[] { 1, 5, 6 }, new[] { 1, 6, 2 } }), m));
        }

        [Fact]
        public void RelativeAndAbsoluteIndices_MayBeMixedAfterMoreVertices()
        {
            // a relative index counts from the vertices read so far
            DMesh3 m = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 -1\nv 5 5 5\nv 6 5 5\nv 5 6 5\nf -3 -2 -1\nf 1 2 4\n");
            Assert.Equal(3, m.TriangleCount);
            Assert.Equal(6, m.VertexCount);
            // first face: the three vertices before it; second: the three after; third: absolute 1 2 4
            var pts = new[] { new Vector3d(0, 0, 0), new Vector3d(1, 0, 0), new Vector3d(0, 1, 0), new Vector3d(5, 5, 5), new Vector3d(6, 5, 5), new Vector3d(5, 6, 5) };
            Assert.Equal("", Invariance.GeometricDifference(Reference(pts, new[] { new[] { 0, 1, 2 }, new[] { 3, 4, 5 }, new[] { 0, 1, 3 } }), m));
        }

        [Fact]
        public void SeveralFilesOfOneReader_AreIndependent()
        {
            var reader = new OBJReader();
            for (int i = 0; i < 2; ++i) {
                var b = new DMesh3Builder();
                Assert.Equal(IOCode.Ok, reader.Read(new StringReader(Verts + Faces), ReadOptions.Defaults, b).code);
                AssertTetrahedron(b.Meshes.Single());
            }
        }
    }
}
