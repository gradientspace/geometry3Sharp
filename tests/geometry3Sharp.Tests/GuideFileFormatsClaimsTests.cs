using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using g3;
using gs;
using Xunit;
using static geometry3Sharp.Tests.MeshFormatTestUtil;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The claims of docs/guides/file-formats.md that the contract audit (#1786 section 3) found without a test, or only partly
    /// pinned; each test names its claim. The claims that were tested already keep their tests (the mapping is in docs/qa/guide-claims.md).
    /// </summary>
    public class GuideFileFormatsClaimsTests
    {
        // a new temporary directory for the action, deleted after it
        static void InTempDir(Action<string> action)
        {
            string dir = TempDir();
            try { action(dir); } finally { Directory.Delete(dir, true); }
        }

        static DMesh3 Tetra(Vector3d o)
        {
            var m = new DMesh3();
            int a = m.AppendVertex(o), b = m.AppendVertex(o + new Vector3d(1, 0, 0)), c = m.AppendVertex(o + new Vector3d(0, 1, 0)), d = m.AppendVertex(o + new Vector3d(0, 0, 1));
            m.AppendTriangle(a, c, b); m.AppendTriangle(a, b, d); m.AppendTriangle(b, c, d); m.AppendTriangle(a, d, c);
            return m;
        }

        // Guide claim: file-formats#error-handling (WriteMesh returns IOWriteResult without throwing): an unknown extension, a name without
        // an extension and a path that cannot be created are result codes
        [Fact]
        public void Guide_WriteMesh_UnknownExtensionAndUnwritablePath_AreResultCodes_NotExceptions()
        {
            InTempDir(dir => {
                DMesh3 m = Tetra(Vector3d.Zero);
                Assert.Equal(IOCode.UnknownFormatError, StandardMeshWriter.WriteMesh(Path.Combine(dir, "mesh.unknownext"), m, WriteOptions.Defaults).code);
                Assert.Equal(IOCode.UnknownFormatError, StandardMeshWriter.WriteMesh(Path.Combine(dir, "mesh"), m, WriteOptions.Defaults).code);
                IOWriteResult r = StandardMeshWriter.WriteMesh(Path.Combine(dir, "no-such-directory", "sub", "mesh.obj"), m, WriteOptions.Defaults);
                Assert.Equal(IOCode.WriterError, r.code);
                Assert.False(string.IsNullOrEmpty(r.message));
        
            });
        }

        // Guide claim: file-formats#error-handling (ReadMesh returns null on a read failure, and throws if a file reads cleanly but
        // contains no mesh)
        [Fact]
        public void Guide_ReadMesh_NullOnAFailedRead_ThrowsWhenTheReadSucceedsWithoutAMesh()
        {
            InTempDir(dir => {
                Assert.Null(StandardMeshReader.ReadMesh(Path.Combine(dir, "does-not-exist.obj")));
                string bad = Path.Combine(dir, "bad.off");
                File.WriteAllText(bad, "OFF\n3 1 0\n0 0 0\n1 0 0\n0 1 0\n3 0 1 7\n");
                Assert.Null(StandardMeshReader.ReadMesh(bad));
                Assert.Null(StandardMeshReader.ReadMesh(new MemoryStream(Encoding.ASCII.GetBytes("OFF\n3 1 0\n0 0 0\n")), "off"));
                // a glTF without meshes reads cleanly and gives no mesh
                string empty = "{\"asset\":{\"version\":\"2.0\"}}";
                File.WriteAllText(Path.Combine(dir, "empty.gltf"), empty);
                var builder = new DMesh3Builder();
                Assert.Equal(IOCode.Ok, new StandardMeshReader() { MeshBuilder = builder }.Read(Path.Combine(dir, "empty.gltf"), ReadOptions.Defaults).code);
                Assert.Empty(builder.Meshes);
                Assert.Throws<ArgumentOutOfRangeException>(() => StandardMeshReader.ReadMesh(Path.Combine(dir, "empty.gltf")));
                Assert.Throws<ArgumentOutOfRangeException>(() => StandardMeshReader.ReadMesh(new MemoryStream(Encoding.UTF8.GetBytes(empty)), "gltf"));
        
            });
        }

        static string GltfTriangle(bool nanY = false)
        {
            float[] pos = { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
            byte[] b = new byte[36];
            Buffer.BlockCopy(pos, 0, b, 0, 36);
            if (nanY) {      // (the y of vertex 0)
                float nan = float.NaN;
                Buffer.BlockCopy(new[] { nan }, 0, b, 4, 4);
            }
            return "{\"asset\":{\"version\":\"2.0\"}," +
                "\"buffers\":[{\"byteLength\":36,\"uri\":\"data:application/octet-stream;base64," + Convert.ToBase64String(b) + "\"}]," +
                "\"bufferViews\":[{\"buffer\":0,\"byteLength\":36}]," +
                "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"}]," +
                "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}]," +
                "\"nodes\":[{\"mesh\":0}],\"scenes\":[{\"nodes\":[0]}],\"scene\":0}";
        }

        // Guide claim: file-formats#error-handling (non-finite coordinates fail with FileParsingError unless AllowNonFiniteCoordinates), for the
        // text .gltf container (the other formats: NonFiniteCoordinatesTests); and the coordinates are not axis-converted (glTF is Y-up)
        [Fact]
        public void Guide_GltfText_NonFinitePosition_IsAParseErrorUnlessAllowed_AndTheAxesAreNotConverted()
        {
            InTempDir(dir => {
                string ok = Path.Combine(dir, "tri.gltf"), nan = Path.Combine(dir, "nan.gltf");
                File.WriteAllText(ok, GltfTriangle());
                File.WriteAllText(nan, GltfTriangle(nanY: true));
                DMesh3 m = StandardMeshReader.ReadMesh(ok);
                Assert.Equal(new Vector3d(0, 1, 0), m.GetVertex(2));      // y stays y
                var builder = new DMesh3Builder();
                Assert.Equal(IOCode.FileParsingError, new StandardMeshReader() { MeshBuilder = builder }.Read(nan, ReadOptions.Defaults).code);
                Assert.Empty(builder.Meshes);
                var allow = ReadOptions.Defaults; allow.AllowNonFiniteCoordinates = true;
                builder = new DMesh3Builder();
                Assert.Equal(IOCode.Ok, new StandardMeshReader() { MeshBuilder = builder }.Read(nan, allow).code);
                Assert.True(double.IsNaN(builder.Meshes[0].GetVertex(0).y));
        
            });
        }

        // Guide claim: file-formats#supported-formats (.gltf/.glb: indices must be unsigned integer accessors): signed bytes and shorts are
        // refused (floats: ApiPassValidationTests.Gltf_FloatIndices_AreRefused), and nothing is appended
        [Theory]
        [InlineData(5120)]
        [InlineData(5122)]
        public void Guide_Gltf_SignedIndexAccessors_AreRefused_NothingAppended(int componentType)
        {
            float[] pos = { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
            byte[] b = new byte[36 + 6];
            Buffer.BlockCopy(pos, 0, b, 0, 36);
            int size = componentType == 5120 ? 1 : 2;
            for (int k = 0; k < 3; ++k) b[36 + k * size] = (byte)k;
            string json = "{\"asset\":{\"version\":\"2.0\"}," +
                "\"buffers\":[{\"byteLength\":42,\"uri\":\"data:application/octet-stream;base64," + Convert.ToBase64String(b) + "\"}]," +
                "\"bufferViews\":[{\"buffer\":0,\"byteLength\":36},{\"buffer\":0,\"byteOffset\":36,\"byteLength\":" + (3 * size) + "}]," +
                "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"},{\"bufferView\":1,\"componentType\":" + componentType + ",\"count\":3,\"type\":\"SCALAR\"}]," +
                "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}]," +
                "\"nodes\":[{\"mesh\":0}],\"scenes\":[{\"nodes\":[0]}],\"scene\":0}";
            var builder = new DMesh3Builder();
            IOReadResult r = new GLTFReader().Read(new MemoryStream(Encoding.UTF8.GetBytes(json)), ReadOptions.Defaults, builder);
            Assert.NotEqual(IOCode.Ok, r.code);
            Assert.Contains("unsigned", r.message);
            Assert.Empty(builder.Meshes);
        }

        // Guide claim: file-formats#precision (glTF: Draco and meshopt are not supported): a required meshopt extension is
        // FormatNotSupportedError, not garbage
        [Theory]
        [InlineData("EXT_meshopt_compression")]
        [InlineData("KHR_meshopt_compression")]
        public void Guide_Gltf_MeshoptRequired_IsNotSupported(string extension)
        {
            string json = GltfTriangle().Replace("{\"asset\":{\"version\":\"2.0\"},", "{\"asset\":{\"version\":\"2.0\"},\"extensionsUsed\":[\"" + extension + "\"],\"extensionsRequired\":[\"" + extension + "\"],");
            var builder = new DMesh3Builder();
            IOReadResult r = new GLTFReader().Read(new MemoryStream(Encoding.UTF8.GetBytes(json)), ReadOptions.Defaults, builder);
            Assert.Equal(IOCode.FormatNotSupportedError, r.code);
            Assert.Empty(builder.Meshes);
        }

        // Guide claim: file-formats#precision (GLTFWriter writes vertices relative to each mesh's bounding-box centre and stores the centre in the
        // node translation; the reader applies it in double): the translation is the centre, bit for bit, and the read vertex is within the
        // float rounding of the offset, not of the coordinate
        [Fact]
        public void Guide_GltfWriter_NodeTranslation_IsTheBoundingBoxCentre()
        {
            // (a centre that float32 cannot hold: a translation written in float, or no centring, is off by up to 0.25)
            DMesh3 m = Tetra(new Vector3d(632117.123, 5712043.457, 113.789));
            Assert.NotEqual(m.CachedBounds.Center.y, (double)(float)m.CachedBounds.Center.y);
            var sw = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(IOCode.Ok, new GLTFWriter().WriteGLTF(sw, new List<WriteMesh>() { new WriteMesh(m) }, WriteOptions.Defaults).code);
            string json = sw.ToString();
            Match t = Regex.Match(json, "\"translation\":\\[([^,\\]]+),([^,\\]]+),([^,\\]]+)\\]");
            Assert.True(t.Success, json);
            Vector3d c = m.CachedBounds.Center;
            Assert.Equal(c.x, double.Parse(t.Groups[1].Value, CultureInfo.InvariantCulture));
            Assert.Equal(c.y, double.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture));
            Assert.Equal(c.z, double.Parse(t.Groups[3].Value, CultureInfo.InvariantCulture));
            var builder = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, new GLTFReader().Read(new MemoryStream(Encoding.UTF8.GetBytes(json)), ReadOptions.Defaults, builder).code);
            DMesh3 r = builder.Meshes[0];
            for (int v = 0; v < 4; ++v)
                Assert.True(r.GetVertex(v).Distance(m.GetVertex(v)) <= 1e-6, $"{r.GetVertex(v)} {m.GetVertex(v)}");
        }

        // Guide claim: file-formats#precision (PLY positions are written as double unless RealPrecisionDigits <= 7), binary little endian
        [Theory]
        [InlineData(7, "float")]
        [InlineData(8, "double")]
        [InlineData(15, "double")]
        public void Guide_PlyWriter_PositionType_FollowsRealPrecisionDigits_BinaryIsLittleEndian(int digits, string type)
        {
            DMesh3 m = Tetra(new Vector3d(0.1, 0.2, 0.3));
            var options = WriteOptions.Defaults; options.RealPrecisionDigits = digits;
            foreach (bool binary in new[] { false, true }) {
                var ms = new MemoryStream();
                IOWriteResult w;
                if (binary) w = new PLYWriter().Write(new BinaryWriter(ms), new List<WriteMesh>() { new WriteMesh(m) }, options);
                else { var tw = new StreamWriter(ms, new UTF8Encoding(false)); w = new PLYWriter().Write(tw, new List<WriteMesh>() { new WriteMesh(m) }, options); tw.Flush(); }
                Assert.Equal(IOCode.Ok, w.code);
                string text = Encoding.ASCII.GetString(ms.ToArray());
                string header = text.Substring(0, text.IndexOf("end_header", StringComparison.Ordinal));
                Assert.Contains("property " + type + " x\n", header);
                Assert.Contains(binary ? "format binary_little_endian 1.0" : "format ascii 1.0", header);
                if (binary) {
                    // the payload in that byte order: the first x, little endian, right after the header
                    int start = text.IndexOf("end_header\n", StringComparison.Ordinal) + "end_header\n".Length;
                    byte[] bytes = ms.ToArray();
                    byte[] first = new byte[type == "float" ? 4 : 8];
                    Array.Copy(bytes, start, first, 0, first.Length);
                    if (!BitConverter.IsLittleEndian) Array.Reverse(first);
                    double x = type == "float" ? BitConverter.ToSingle(first, 0) : BitConverter.ToDouble(first, 0);
                    Assert.Equal(type == "float" ? (double)(float)0.1 : 0.1, x);
                }
            }
        }

        // Guide claim: file-formats#precision (ThreeMFWriter writes coordinates unscaled in its Unit, millimeter by default; the reader converts to mm by default)
        [Fact]
        public void Guide_ThreeMFWriter_WritesUnscaledInItsUnit_TheReaderConvertsToMillimetres()
        {
            DMesh3 m = Tetra(new Vector3d(1, 2, 3));
            Assert.Equal("millimeter", new ThreeMFWriter().Unit);
            var ms = new MemoryStream();
            Assert.Equal(IOCode.Ok, new ThreeMFWriter() { Unit = "inch" }.Write(ms, new List<WriteMesh>() { new WriteMesh(m) }, WriteOptions.Defaults).code);
            byte[] bytes = ms.ToArray();
            var reader = new ThreeMFReader();
            Assert.True(reader.ConvertToMillimeters);
            var mm = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, reader.Read(new MemoryStream(bytes), ReadOptions.Defaults, mm).code);
            var raw = new DMesh3Builder();
            var rawReader = new ThreeMFReader() { ConvertToMillimeters = false };
            Assert.Equal(IOCode.Ok, rawReader.Read(new MemoryStream(bytes), ReadOptions.Defaults, raw).code);
            Assert.Equal("inch", rawReader.FileUnit);
            for (int v = 0; v < 4; ++v) {
                Assert.Equal(m.GetVertex(v), raw.Meshes[0].GetVertex(v));
                Assert.True(mm.Meshes[0].GetVertex(v).Distance(25.4 * m.GetVertex(v)) <= 1e-9, $"{mm.Meshes[0].GetVertex(v)}");
            }
        }

        // Guide claim: file-formats#precision (face-less .ply loads as a vertex-only DMesh3, which MeshAlphaWrap(mesh) accepts directly)
        [Fact]
        public void Guide_FacelessPly_IsAVertexOnlyMesh_ThatTheAlphaWrapAccepts()
        {
            var pts = new DMesh3();
            var rnd = new Random(3);
            for (int i = 0; i < 400; ++i) {
                Vector3d d = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5).Normalized;
                pts.AppendVertex(d);
            }
            DMesh3 read = null;
            InTempDir(dir => {
                string path = Path.Combine(dir, "points.ply");
                Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(path, pts, WriteOptions.Defaults).code);
                read = StandardMeshReader.ReadMesh(path);
            });
            Assert.Equal(400, read.VertexCount);
            Assert.Equal(0, read.TriangleCount);
            var wrap = new MeshAlphaWrap(read) { Alpha = 0.4 };
            Assert.True(wrap.Compute(), wrap.Status.ToString());
            Assert.True(wrap.Result.IsClosed());
        }

        // Guide claim: file-formats#specialized (SVGWriter exports 2D curves, polygons and polylines)
        [Fact]
        public void Guide_SVGWriter_ExportsPolygonsPolylinesAndCircles()
        {
            var svg = new SVGWriter();
            svg.AddPolygon(Polygon2d.MakeRectangle(new Vector2d(1, 2), 4, 2));
            svg.AddPolyline(new PolyLine2d(new[] { new Vector2d(0, 0), new Vector2d(3, 1), new Vector2d(5, 0) }));
            svg.AddCircle(new Circle2d(new Vector2d(2, 2), 1.5));
            string text = null;
            InTempDir(dir => {
                string path = Path.Combine(dir, "out.svg");
                Assert.Equal(IOCode.Ok, svg.Write(path).code);
                text = File.ReadAllText(path);
            });
            Match poly = Regex.Match(text, "<polygon points=\"([^\"]*)\"");
            Assert.True(poly.Success, text);
            Assert.Equal(4, poly.Groups[1].Value.Split(' ').Length);
            Match line = Regex.Match(text, "<polyline points=\"([^\"]*)\"");
            Assert.True(line.Success, text);
            string[] lp = line.Groups[1].Value.Split(' ');
            Assert.Equal(3, lp.Length);
            // x as given; y flipped (FlipY, the default): the differences between the points are kept, y negated
            Vector2d[] q = lp.Select(t => { string[] xy = t.Split(','); return new Vector2d(double.Parse(xy[0], CultureInfo.InvariantCulture), double.Parse(xy[1], CultureInfo.InvariantCulture)); }).ToArray();
            Assert.Equal(new[] { 0.0, 3.0, 5.0 }, q.Select(v => v.x - q[0].x + 0.0).ToArray());
            Assert.Equal(new[] { 0.0, -1.0, 0.0 }, q.Select(v => v.y - q[0].y + 0.0).ToArray());
            Assert.Contains("<circle ", text);
        }
    }
}
