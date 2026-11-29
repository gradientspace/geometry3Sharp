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

        static void AssertTetrahedron(DMesh3 m)
        {
            Assert.Equal(4, m.VertexCount);
            Assert.Equal(4, m.TriangleCount);
            Assert.True(m.IsClosed());
            Assert.Equal(new Vector3d(1.5, 2.25, 3.125), m.GetBounds().Max);
            Assert.Equal(Vector3d.Zero, m.GetBounds().Min);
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
            AssertTetrahedron(Read(b));
        }

        [Fact]
        public void Polygons_AreTriangulatedAsAFan()
        {
            // a pentagon and a quad: 3 + 2 triangles
            DMesh3 m = Read("v 0 0 0\nv 1 0 0\nv 2 1 0\nv 1 2 0\nv 0 1 0\nv 3 0 0\nv 3 1 0\nf 1 2 3 4 5\nf 2 6 7 3\n");
            Assert.Equal(7, m.VertexCount);
            Assert.Equal(5, m.TriangleCount);
        }

        [Fact]
        public void RelativeAndAbsoluteIndices_MayBeMixedAfterMoreVertices()
        {
            // a relative index counts from the vertices read so far
            DMesh3 m = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nf -3 -2 -1\nv 5 5 5\nv 6 5 5\nv 5 6 5\nf -3 -2 -1\nf 1 2 4\n");
            Assert.Equal(3, m.TriangleCount);
            Assert.Equal(6, m.VertexCount);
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
