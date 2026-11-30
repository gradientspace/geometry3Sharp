using System;
using System.Globalization;
using System.IO;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1868: SimpleQuadMesh.WriteOBJ never wrote the per-vertex UVs: it cleared its UV flag whenever the mesh had its UV buffer, which
    /// is the per-vertex buffer itself (a SimpleQuadMesh has no separate UV set). Uses only members that exist before the fix.
    /// </summary>
    public class SimpleQuadMeshUvTests
    {
        // a strip of three quads (8 vertices) with a UV per vertex
        static SimpleQuadMesh Strip(bool uvs, bool normals = false)
        {
            var q = new SimpleQuadMesh();
            q.Initialize(normals, false, uvs);
            for (int i = 0; i < 8; ++i) {
                var info = new NewVertexInfo(new Vector3d(i / 2, i % 2, 0.25 * i));
                if (uvs) { info.bHaveUV = true; info.uv = new Vector2f(0.1f * i + 0.003f, 1f / (3 + i)); }
                if (normals) { info.bHaveN = true; info.n = new Vector3f(0, 0.6f, 0.8f); }
                q.AppendVertex(info);
            }
            q.AppendQuad(0, 1, 3, 2);
            q.AppendQuad(2, 3, 5, 4);
            q.AppendQuad(4, 5, 7, 6);
            return q;
        }

        static string Write(SimpleQuadMesh q, bool uvs, bool normals = false)
        {
            string path = Path.Combine(Path.GetTempPath(), "g3_quaduv_" + Guid.NewGuid().ToString("N") + ".obj");
            try {
                var o = WriteOptions.Defaults;
                o.bPerVertexUVs = uvs; o.bPerVertexNormals = normals; o.bPerVertexColors = false;
                Assert.Equal(IOCode.Ok, SimpleQuadMesh.WriteOBJ(q, path, o).code);
                return File.ReadAllText(path);
            } finally {
                try { File.Delete(path); } catch (IOException) { }
            }
        }

        static string[] Lines(string text) => text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        [Fact]
        public void UVs_AreWritten_OnePerVertex_AndReadBack()
        {
            SimpleQuadMesh q = Strip(true);
            string text = Write(q, true);
            string[] vt = Lines(text).Where(l => l.StartsWith("vt ")).ToArray();
            Assert.Equal(8, vt.Length);
            // every face corner has a vt index, the same as its vertex index
            Assert.Equal(new[] { "f 1/1 2/2 4/4 3/3", "f 3/3 4/4 6/6 5/5", "f 5/5 6/6 8/8 7/7" }, Lines(text).Where(l => l.StartsWith("f ")).ToArray());
            var builder = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, new OBJReader().Read(new StringReader(text), ReadOptions.Defaults, builder).code);
            DMesh3 m = builder.Meshes.Single();
            Assert.True(m.HasVertexUVs);
            for (int i = 0; i < 8; ++i) {
                int vid = m.VertexIndices().Single(v => m.GetVertex(v) == q.GetVertex(i));
                Assert.Equal(q.GetVertexUV(i), m.GetVertexUV(vid));
            }
        }

        [Fact]
        public void UVs_WithNormals_AreWrittenAsVertexTextureNormal()
        {
            string text = Write(Strip(true, true), true, true);
            Assert.Equal(8, Lines(text).Count(l => l.StartsWith("vt ")));
            Assert.Equal(8, Lines(text).Count(l => l.StartsWith("vn ")));
            Assert.Equal("f 1/1/1 2/2/2 4/4/4 3/3/3", Lines(text).First(l => l.StartsWith("f ")));
        }

        [Fact]
        public void UVs_NotRequested_OrNotThere_AreNotWritten()
        {
            Assert.DoesNotContain("vt ", Write(Strip(true), false));
            string text = Write(Strip(false), true);
            Assert.DoesNotContain("vt ", text);
            Assert.Equal("f 1 2 4 3", Lines(text).First(l => l.StartsWith("f ")));
        }

        [Fact]
        public void UVs_AreWrittenInTheInvariantCulture()
        {
            CultureInfo saved = System.Threading.Thread.CurrentThread.CurrentCulture;
            string text;
            try {
                System.Threading.Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                text = Write(Strip(true), true);
            } finally {
                System.Threading.Thread.CurrentThread.CurrentCulture = saved;
            }
            foreach (string l in Lines(text).Where(l => l.StartsWith("vt ")))
                Assert.DoesNotContain(",", l);
        }
    }
}
