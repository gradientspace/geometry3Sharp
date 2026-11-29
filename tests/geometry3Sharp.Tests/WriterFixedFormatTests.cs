using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1826: the writers with a fixed number of decimals (OFF positions, OBJ colours, normals and UVs, the OBJ export of
    /// SimpleQuadMesh) write the same text on every framework. .NET Framework's "F" keeps only 15 significant digits (and 7 for a
    /// float), so OFF positions at UTM coordinates lost their last digits there and did not read back; SimpleQuadMesh wrote its
    /// positions with the default format (15 digits on .NET Framework) in the current culture. The oracle is the exact path of
    /// MeshIOUtil.FormatFixed (the exact decimal value rounded to the nearest, an exact tie to even, checked against the platform in
    /// STLReaderDoubleTests). On .NET 10 the text is byte for byte the one before (the platform's "F" there); the cases include exact
    /// ties (0.125 with 2 decimals: "0.12").
    /// </summary>
    public class WriterFixedFormatTests
    {
        // positions at a UTM offset that need 17 significant digits (632117.25 + k 2^-30 ...), and small and negative ones
        static List<Vector3d> Points()
        {
            var pts = new List<Vector3d>();
            for (int k = 0; k < 12; ++k)
                pts.Add(new Vector3d(632117.25 + k * Math.Pow(2, -30) + 0.1 * k, 5712043.5 - k / 3.0, 113.75 + k * 1e-7));
            pts.Add(new Vector3d(-0.1, 1.0 / 3, -1e-9));
            pts.Add(new Vector3d(0, -0.0, 0.5));
            pts.Add(new Vector3d(632117.25 + 1.0 / 65536, 1 + 1.0 / 65536, 2.5));      // ties at 15 (and 0) decimals
            return pts;
        }

        // a fan of triangles over the points, with float colours, normals and UVs that the old .NET Framework text cut (0.1f
        // is 0.100000001490116 ...: F10 gives 0.1000000015 on .NET Core, 0.1000000000 on .NET Framework)
        static DMesh3 Mesh(bool attributes)
        {
            var m = new DMesh3(attributes, attributes, attributes);
            int i = 0;
            foreach (Vector3d p in Points()) {
                var info = new NewVertexInfo(p);
                if (attributes) {
                    float f = 0.1f + 0.37f * i;
                    info.bHaveN = info.bHaveC = info.bHaveUV = true;
                    info.n = new Vector3f(f, -f / 3, 1.3f);
                    info.c = new Vector3f(f / 7, 0.2f, 1 - f / 9);
                    info.uv = new Vector2f(f, 12345.678f + f);
                    if (i == 1) {
                        // exact ties at 10 and 8 decimals (2^-11 = 0.00048828125, 2^-9 = 0.001953125), rounded to even
                        info.n = new Vector3f(TieAt10, -TieAt10, 1);
                        info.c = new Vector3f(TieAt8, -TieAt8, 0);
                        info.uv = new Vector2f(TieAt10, 3 * TieAt10);
                    }
                }
                m.AppendVertex(info);
                ++i;
            }
            for (int k = 1; k + 1 < m.VertexCount; ++k)
                m.AppendTriangle(0, k, k + 1);
            return m;
        }

        const float TieAt10 = 1f / 2048, TieAt8 = 1f / 512;

        static string Exact(Func<string> write)
        {
            try {
                MeshIOUtil.ForceExactFixedFormat = true;
                return write();
            } finally {
                MeshIOUtil.ForceExactFixedFormat = false;
            }
        }

        // the oracle: the exact path itself, whatever the platform and the switch
        static string Fixed3(Vector3d p, int d) =>
            MeshIOUtil.FormatFixedExact(p.x, d) + " " + MeshIOUtil.FormatFixedExact(p.y, d) + " " + MeshIOUtil.FormatFixedExact(p.z, d);

        static string Fixed2(Vector2f p, int d) => MeshIOUtil.FormatFixedExact(p.x, d) + " " + MeshIOUtil.FormatFixedExact(p.y, d);

        // written under de-DE, into a writer of that culture: a number formatted in the current culture would get a ","
        static string German(Func<TextWriter, IOWriteResult> write)
        {
            string text = WithGermanCulture(() => {
                var sw = new StringWriter();
                Assert.Equal(IOCode.Ok, write(sw).code);
                return sw.ToString();
            });
            Assert.DoesNotContain(",", text);
            return text;
        }

        static string WriteOff(DMesh3 m, int digits)
        {
            var o = WriteOptions.Defaults;
            o.RealPrecisionDigits = digits;
            var sw = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(IOCode.Ok, new OFFWriter().Write(sw, new List<WriteMesh> { new WriteMesh(m) }, o).code);
            return sw.ToString();
        }

        static string[] Lines(string text) => text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        [Fact]
        public void Off_UtmPositions_ReadBackBitForBit()
        {
            DMesh3 m = Mesh(false);
            string text = WriteOff(m, 15);                            // the default of WriteOptions
            var builder = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, new OFFReader().Read(new StringReader(text), ReadOptions.Defaults, builder).code);
            DMesh3 back = builder.Meshes[0];
            Assert.Equal(m.VertexCount, back.VertexCount);
            // 15 decimals are 17 significant digits from |x| >= 10 on: those read back exactly (the UTM points; the small ones of
            // the list do not, on any framework)
            for (int v = 0; v < m.VertexCount; ++v)
                for (int j = 0; j < 3; ++j)
                    if (Math.Abs(m.GetVertex(v)[j]) >= 10)
                        Assert.True(BitConverter.DoubleToInt64Bits(m.GetVertex(v)[j]) == BitConverter.DoubleToInt64Bits(back.GetVertex(v)[j]),
                            $"vertex {v}[{j}]: {m.GetVertex(v)[j]:R} -> {back.GetVertex(v)[j]:R} ({Lines(text)[2 + v]})");
        }

        [Theory]
        [InlineData(15)]
        [InlineData(6)]
        [InlineData(0)]
        [InlineData(20)]
        public void Off_Text_IsTheExactFixedFormat(int digits)
        {
            DMesh3 m = Mesh(false);
            string text = WriteOff(m, digits);
            Assert.Equal(Exact(() => WriteOff(m, digits)), text);
            string[] lines = Lines(text);
            List<Vector3d> pts = Points();
            for (int v = 0; v < pts.Count; ++v)
                Assert.Equal(Fixed3(pts[v], digits), lines[2 + v]);
        }

        static string WriteObj(DMesh3 m)
        {
            var o = WriteOptions.Defaults;
            o.bPerVertexColors = o.bPerVertexNormals = o.bPerVertexUVs = true;
            return German(sw => new OBJWriter().Write(sw, new List<WriteMesh> { new WriteMesh(m) }, o));
        }

        [Fact]
        public void Obj_ColoursNormalsAndUVs_AreTheExactFixedFormat()
        {
            DMesh3 m = Mesh(true);
            string text = WriteObj(m);
            Assert.Equal(Exact(() => WriteObj(m)), text);
            string[] vn = Lines(text).Where(l => l.StartsWith("vn ")).ToArray(), vt = Lines(text).Where(l => l.StartsWith("vt ")).ToArray();
            string[] v = Lines(text).Where(l => l.StartsWith("v ")).ToArray();
            Assert.Equal(m.VertexCount, vn.Length);
            for (int i = 0; i < m.VertexCount; ++i) {
                Vector3d n = m.GetVertexNormal(i), c = m.GetVertexColor(i);
                Vector2f uv = m.GetVertexUV(i);
                Assert.Equal("vn " + Fixed3(n, 10), vn[i]);
                Assert.Equal("vt " + Fixed2(uv, 10), vt[i]);
                Assert.EndsWith(" " + Fixed3(c, 8), v[i]);
            }
            Assert.Equal("vt 0.1000000015 12345.7773437500", vt[0]);
            Assert.Equal("vt 0.0004882812 0.0014648438", vt[1]);
            Assert.Equal("vn 0.0004882812 -0.0004882812 1.0000000000", vn[1]);
            Assert.EndsWith(" 0.00195312 -0.00195312 0.00000000", v[1]);
        }

        // the separate UV set of a WriteMesh (DenseUVMesh) with 8 decimals
        [Fact]
        public void Obj_UVSet_IsTheExactFixedFormat()
        {
            DMesh3 m = Mesh(false);
            var uvs = new DenseUVMesh();
            uvs.UVs.Add(new Vector2f(0.1f, 98765.43f));
            uvs.UVs.Add(new Vector2f(1.3f, -0.7f));
            uvs.UVs.Add(new Vector2f(1e-7f, TieAt8));
            foreach (int t in m.TriangleIndices())
                uvs.TriangleUVs.Add(new Index3i(0, 1, 2));
            string write() => German(sw => new OBJWriter().Write(sw, new List<WriteMesh> { new WriteMesh(m) { UVs = uvs } }, WriteOptions.Defaults));
            string text = write();
            Assert.Equal(Exact(write), text);
            string[] vt = Lines(text).Where(l => l.StartsWith("vt ")).ToArray();
            Assert.Equal(new[] { "vt 0.10000000 98765.42968750", "vt 1.29999995 -0.69999999", "vt 0.00000010 0.00195312" }, vt);
            for (int i = 0; i < uvs.UVs.Length; ++i)
                Assert.Equal("vt " + Fixed2(uvs.UVs[i], 8), vt[i]);
        }

        static SimpleQuadMesh Quads(bool attributes)
        {
            var q = new SimpleQuadMesh();
            q.Initialize(attributes, attributes, attributes);
            List<Vector3d> pts = Points();
            for (int i = 0; i < pts.Count; ++i) {
                var info = new NewVertexInfo(pts[i]);
                if (attributes) {
                    float f = 0.1f + 0.37f * i;
                    info.bHaveN = info.bHaveC = info.bHaveUV = true;
                    info.n = new Vector3f(f, -f / 3, 1.3f);
                    info.c = new Vector3f(f / 7, 0.2f, 1 - f / 9);
                    info.uv = new Vector2f(f, 12345.678f + f);
                    if (i == 1) {
                        // exact ties at 10 and 8 decimals (2^-11 = 0.00048828125, 2^-9 = 0.001953125), rounded to even
                        info.n = new Vector3f(TieAt10, -TieAt10, 1);
                        info.c = new Vector3f(TieAt8, -TieAt8, 0);
                        info.uv = new Vector2f(TieAt10, 3 * TieAt10);
                    }
                }
                q.AppendVertex(info);
            }
            for (int k = 1; k + 2 < pts.Count; k += 2)
                q.AppendQuad(0, k, k + 1, k + 2);
            return q;
        }

        static T WithGermanCulture<T>(Func<T> f)
        {
            CultureInfo current = Thread.CurrentThread.CurrentCulture;
            try {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                return f();
            } finally {
                Thread.CurrentThread.CurrentCulture = current;
            }
        }

        static string WriteQuads(SimpleQuadMesh q, bool attributes)
        {
            string path = Path.Combine(Path.GetTempPath(), "g3_1826_" + Guid.NewGuid().ToString("N") + ".obj");
            try {
                var o = WriteOptions.Defaults;
                o.bPerVertexColors = o.bPerVertexNormals = o.bPerVertexUVs = attributes;
                Assert.Equal(IOCode.Ok, SimpleQuadMesh.WriteOBJ(q, path, o).code);
                return File.ReadAllText(path);
            } finally {
                try { File.Delete(path); } catch (IOException) { }
            }
        }

        // positions: the shortest text that reads back exactly, in invariant culture (it was the current culture: "632117,25" under
        // de-DE); colours, normals and UVs as OBJWriter writes them
        [Fact]
        public void SimpleQuadMesh_Obj_ReadsBackBitForBit_UnderGermanCulture()
        {
            SimpleQuadMesh q = Quads(false);
            string text = WithGermanCulture(() => WriteQuads(q, false));
            string[] v = Lines(text).Where(l => l.StartsWith("v ")).ToArray();
            List<Vector3d> pts = Points();
            Assert.Equal(pts.Count, v.Length);
            for (int i = 0; i < pts.Count; ++i) {
                string[] tok = v[i].Split(' ');
                Assert.Equal(4, tok.Length);
                for (int j = 0; j < 3; ++j) {
                    Assert.True(ExactDecimal.TryParseDouble(tok[j + 1], out double back), v[i]);
                    Assert.True(BitConverter.DoubleToInt64Bits(pts[i][j]) == BitConverter.DoubleToInt64Bits(back), $"{pts[i][j]:R} -> {v[i]}");
                }
            }
            var builder = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, new OBJReader().Read(new StringReader(text), ReadOptions.Defaults, builder).code);
            Assert.Equal(pts.Count, builder.Meshes[0].VertexCount);
        }

        // (WriteOBJ writes no vt lines: it drops the per-vertex UVs when the mesh has its UV buffer, which is the only place they
        // are kept; not changed here)
        [Fact]
        public void SimpleQuadMesh_Obj_Attributes_AreTheExactFixedFormat()
        {
            SimpleQuadMesh q = Quads(true);
            string text = WithGermanCulture(() => WriteQuads(q, true));       // the StreamWriter of WriteOBJ: the current culture
            Assert.DoesNotContain(",", text);
            Assert.Equal(Exact(() => WriteQuads(q, true)), text);
            string[] lines = Lines(text);
            string[] vn = lines.Where(l => l.StartsWith("vn ")).ToArray(), v = lines.Where(l => l.StartsWith("v ")).ToArray();
            Assert.Equal(q.VertexCount, vn.Length);
            for (int i = 0; i < q.VertexCount; ++i) {
                Vector3d n = q.GetVertexNormal(i), c = q.GetVertexColor(i);
                Assert.Equal("vn " + Fixed3(n, 10), vn[i]);
                Assert.Equal("v " + MeshIOUtil.FormatDouble(Points()[i].x) + " " + MeshIOUtil.FormatDouble(Points()[i].y) + " "
                    + MeshIOUtil.FormatDouble(Points()[i].z) + " " + Fixed3(c, 8), v[i]);
            }
            Assert.Equal("vn 0.1000000015 -0.0333333351 1.2999999523", vn[0]);
            Assert.Equal("vn 0.0004882812 -0.0004882812 1.0000000000", vn[1]);
            Assert.EndsWith(" 0.00195312 -0.00195312 0.00000000", v[1]);
        }
    }
}
