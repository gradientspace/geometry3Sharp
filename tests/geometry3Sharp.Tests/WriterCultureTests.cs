using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using g3;
using Xunit;
using static geometry3Sharp.Tests.MeshFormatTestUtil;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The writers and readers under a thread culture with another decimal separator (docs/qa/io-robustness-matrix.md).
    /// StandardMeshWriter / StandardMeshReader switch the thread to the invariant culture by default (WriteInvariantCulture,
    /// ReadInvariantCulture); with the switch turned off the format classes themselves must not depend on the culture,
    /// because they are public and can be called directly. No fuzz run and no writer test covered that.
    /// For every format: the bytes written under de-DE, ar-SA and tr-TR (switch off) equal those written under the invariant
    /// culture, and the file reads back the same under each culture (switch off). Positions, normals, colors, UVs.
    /// </summary>
    public class WriterCultureTests
    {
        public static IEnumerable<object[]> Cases()
        {
            foreach (string culture in new[] { "de-DE", "ar-SA", "tr-TR" })
                foreach (var f in new[] { ("obj", false), ("off", false), ("stl", false), ("stl", true), ("ply", false), ("ply", true), ("xyz", false), ("3mf", true), ("glb", true), ("gltf", false), ("g3mesh", true) })
                    yield return new object[] { f.Item1, f.Item2, culture };
        }

        // a mesh with coordinates that need many digits and exponents, a gap in the ids, and every attribute
        static DMesh3 Mesh()
        {
            DMesh3 mesh = AttributeSphere(new Vector3d(0.1, -2.5e-7, 1234.5678), 0.3333333333333333);
            foreach (int v in mesh.VertexIndices().ToList())
                mesh.SetVertex(v, mesh.GetVertex(v) * (1.0 + 0.1 * Math.Sin(v)));
            mesh.EnableVertexUVs(Vector2f.Zero);
            foreach (int v in mesh.VertexIndices())
                mesh.SetVertexUV(v, new Vector2f(0.1f * (v % 7) + 0.03f, 1f / (1 + v)));
            return mesh;
        }

        static byte[] Write(string ext, bool binary, DMesh3 mesh, string dir, string name)
        {
            string path = Path.Combine(dir, name + "." + ext);
            var writer = new StandardMeshWriter() { WriteInvariantCulture = false };
            IOWriteResult w = writer.Write(path, new List<WriteMesh> { new WriteMesh(mesh) }, AllAttributes(binary));
            Assert.True(w.code == IOCode.Ok, w.message);
            return File.ReadAllBytes(path);
        }

        static DMesh3 Read(string ext, byte[] data)
        {
            var builder = new DMesh3Builder();
            var reader = new StandardMeshReader() { MeshBuilder = builder, ReadInvariantCulture = false };
            IOReadResult r = reader.Read(new MemoryStream(data, false), ext, ReadOptions.Defaults);
            Assert.True(r.code == IOCode.Ok, r.message);
            return builder.Meshes.Single();
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void FormatClasses_DoNotDependOnTheThreadCulture(string ext, bool binary, string culture)
        {
            DMesh3 mesh = Mesh();
            string dir = TempDir();
            CultureInfo saved = System.Threading.Thread.CurrentThread.CurrentCulture;
            try {
                System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                byte[] expected = Write(ext, binary, mesh, dir, "inv");
                DMesh3 expectedMesh = Read(ext, expected);
                System.Threading.Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
                byte[] actual = Write(ext, binary, mesh, dir, "cul");
                DMesh3 actualMesh = Read(ext, expected);                  // the invariant file, read under the culture
                if (ext != "3mf")           // (a zip holds the time of writing)
                    Assert.True(expected.SequenceEqual(actual), $"{ext} written under {culture} differs from the invariant output");
                else
                    AssertSame(expectedMesh, Read(ext, actual));
                AssertSame(expectedMesh, actualMesh);
            } finally {
                System.Threading.Thread.CurrentThread.CurrentCulture = saved;
                Directory.Delete(dir, true);
            }
        }

        static void AssertSame(DMesh3 a, DMesh3 b)
        {
            Assert.Equal(a.VertexCount, b.VertexCount);
            Assert.Equal(a.TriangleCount, b.TriangleCount);
            Assert.Equal(a.HasVertexNormals, b.HasVertexNormals);
            Assert.Equal(a.HasVertexColors, b.HasVertexColors);
            Assert.Equal(a.HasVertexUVs, b.HasVertexUVs);
            int[] va = a.VertexIndices().ToArray(), vb = b.VertexIndices().ToArray();
            for (int i = 0; i < va.Length; ++i) {
                Assert.Equal(a.GetVertex(va[i]), b.GetVertex(vb[i]));
                if (a.HasVertexNormals) Assert.Equal(a.GetVertexNormal(va[i]), b.GetVertexNormal(vb[i]));
                if (a.HasVertexColors) Assert.Equal(a.GetVertexColor(va[i]), b.GetVertexColor(vb[i]));
                if (a.HasVertexUVs) Assert.Equal(a.GetVertexUV(va[i]), b.GetVertexUV(vb[i]));
            }
        }

        [Fact]
        public void Xyz_Writer_RefusesNonFiniteVertices()
        {
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                for (int axis = 0; axis < 3; ++axis) {
                    var mesh = new DMesh3();
                    var p = new Vector3d(0, 0, 0); p[axis] = bad;
                    mesh.AppendVertex(p); mesh.AppendVertex(new Vector3d(1, 0, 0)); mesh.AppendVertex(new Vector3d(0, 1, 0));
                    mesh.AppendTriangle(0, 1, 2);
                    string dir = TempDir();
                    try {
                        IOWriteResult w = StandardMeshWriter.WriteMesh(Path.Combine(dir, "p.xyz"), mesh, WriteOptions.Defaults);
                        Assert.Equal(IOCode.WriterError, w.code);
                        Assert.Contains("not finite", w.message);
                    } finally { Directory.Delete(dir, true); }
                }
        }
    }
}
