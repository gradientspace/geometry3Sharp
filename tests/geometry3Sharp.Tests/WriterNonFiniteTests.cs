using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1873: the writers refuse a mesh with a NaN or infinite coordinate (WriterError, nothing written) instead of writing a file the reader refuses; finite meshes are written byte for byte as before.</summary>
    public class WriterNonFiniteTests
    {
        public static readonly string[] Formats = { "obj", "off", "stl-text", "stl-bin", "ply-text", "ply-bin", "3mf", "glb", "gltf", "g3mesh" };

        static DMesh3 Triangle(Vector3d a, Vector3d b, Vector3d c)
        {
            var m = new DMesh3(true, true, true, true);
            m.AppendVertex(new NewVertexInfo(a, new Vector3f(0, 0, 1), new Vector3f(0.5f, 0.25f, 0.125f), new Vector2f(0, 0)));
            m.AppendVertex(new NewVertexInfo(b, new Vector3f(0, 0, 1), new Vector3f(0.5f, 0.25f, 0.125f), new Vector2f(1, 0)));
            m.AppendVertex(new NewVertexInfo(c, new Vector3f(0, 0, 1), new Vector3f(0.5f, 0.25f, 0.125f), new Vector2f(0, 1)));
            m.AppendTriangle(0, 1, 2);
            return m;
        }

        static DMesh3 Finite() => Triangle(new Vector3d(0.1, 0.2, 0.3), new Vector3d(1.5, -2.25, 3.125), new Vector3d(0, 1, -1e-3));

        static WriteOptions Options(string format)
        {
            WriteOptions o = WriteOptions.Defaults;
            o.bWriteBinary = format.EndsWith("-bin");
            o.bPerVertexNormals = o.bPerVertexColors = o.bPerVertexUVs = true;
            o.bWriteMaterials = false;
            return o;
        }

        // writes to memory with the format writer itself
        static IOWriteResult WriteTo(string format, DMesh3 m, out byte[] bytes)
        {
            var meshes = new List<WriteMesh> { new WriteMesh(m) };
            WriteOptions o = Options(format);
            var ms = new MemoryStream();
            IOWriteResult r;
            switch (format) {
                case "obj": case "off": case "stl-text": case "ply-text": case "gltf": {
                    var sw = new StreamWriter(ms, new UTF8Encoding(false));
                    r = format == "obj" ? new OBJWriter().Write(sw, meshes, o)
                      : format == "off" ? new OFFWriter().Write(sw, meshes, o)
                      : format == "stl-text" ? new STLWriter().Write(sw, meshes, o)
                      : format == "ply-text" ? new PLYWriter().Write(sw, meshes, o)
                      : new GLTFWriter().WriteGLTF(sw, meshes, o);
                    sw.Flush();
                    break;
                }
                case "stl-bin": case "ply-bin": case "g3mesh": {
                    var bw = new BinaryWriter(ms);
                    r = format == "stl-bin" ? new STLWriter().Write(bw, meshes, o)
                      : format == "ply-bin" ? new PLYWriter().Write(bw, meshes, o)
                      : new BinaryG3Writer().Write(bw, meshes, o);
                    bw.Flush();
                    break;
                }
                case "3mf": r = new ThreeMFWriter().Write(ms, meshes, o); break;
                default: r = new GLTFWriter().WriteGLB(ms, meshes, o); break;
            }
            bytes = ms.ToArray();
            return r;
        }

        public static IEnumerable<object[]> BadCases()
        {
            double[] bad = { double.NaN, double.PositiveInfinity, double.NegativeInfinity };
            foreach (string f in Formats)
                foreach (double v in bad)
                    for (int axis = 0; axis < 3; ++axis)
                        yield return new object[] { f, v, axis };
        }

        [Theory]
        [MemberData(nameof(BadCases))]
        public void NonFinitePosition_IsAWriterError_AndNothingIsWritten(string format, double value, int axis)
        {
            Vector3d p = new Vector3d(1, 2, 3);
            p[axis] = value;
            DMesh3 m = Triangle(Vector3d.Zero, new Vector3d(1, 0, 0), p);
            byte[] bytes;
            IOWriteResult r = WriteTo(format, m, out bytes);
            Assert.Equal(IOCode.WriterError, r.code);
            Assert.Contains("vertex 2", r.message);
            Assert.Empty(bytes);
        }

        [Theory]
        [InlineData("obj")]
        [InlineData("ply-text")]
        [InlineData("ply-bin")]
        [InlineData("glb")]
        [InlineData("gltf")]
        public void NonFiniteNormalColorOrUV_IsAWriterError(string format)
        {
            foreach (int what in new[] { 0, 1, 2 }) {
                DMesh3 m = Finite();
                if (what == 0) m.SetVertexNormal(1, new Vector3f(float.NaN, 0, 1));
                if (what == 1) m.SetVertexColor(1, new Vector3f(0, float.PositiveInfinity, 0));
                if (what == 2) m.SetVertexUV(1, new Vector2f(0, float.NaN));
                byte[] bytes;
                IOWriteResult r = WriteTo(format, m, out bytes);
                Assert.True(r.code == IOCode.WriterError, $"{format} {what}: {r.code}");
                Assert.Empty(bytes);
            }
        }

        // finite as a double, an infinity as a float: the float formats refuse it
        [Theory]
        [InlineData("stl-bin")]
        [InlineData("glb")]
        [InlineData("gltf")]
        public void PositionBeyondFloatRange_InAFloatFormat_IsAWriterError(string format)
        {
            DMesh3 m = Triangle(Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0, 1e300, 0));
            byte[] bytes;
            Assert.Equal(IOCode.WriterError, WriteTo(format, m, out bytes).code);
            Assert.Empty(bytes);
        }

        // a vertex that no triangle uses is not written by STL: no error there
        [Fact]
        public void Stl_UnusedNonFiniteVertex_IsNotWritten_ButObjRefuses()
        {
            DMesh3 m = Finite();
            m.AppendVertex(new Vector3d(double.NaN, 0, 0));
            byte[] bytes;
            Assert.Equal(IOCode.Ok, WriteTo("stl-text", m, out bytes).code);
            Assert.Equal(IOCode.WriterError, WriteTo("obj", m, out bytes).code);
        }

        // StandardMeshWriter: the same result for every extension, and no file is created
        public static IEnumerable<object[]> Extensions() => new[] { "obj", "off", "stl", "ply", "3mf", "glb", "gltf", "g3mesh", "xyz" }.Select(e => new object[] { e });

        [Theory]
        [MemberData(nameof(Extensions))]
        public void StandardMeshWriter_NonFinite_IsAWriterError_WithoutAFile(string ext)
        {
            string dir = Path.Combine(Path.GetTempPath(), "g3_nonfinite_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                DMesh3 m = Triangle(Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(double.NaN, 1, 0));
                string path = Path.Combine(dir, "mesh." + ext);
                IOWriteResult r = StandardMeshWriter.WriteMesh(path, m, WriteOptions.Defaults);
                Assert.Equal(IOCode.WriterError, r.code);
                Assert.False(File.Exists(path), "a file was left behind");
                // and a finite mesh is written and read back
                IOWriteResult ok = StandardMeshWriter.WriteMesh(path, Finite(), WriteOptions.Defaults);
                Assert.Equal(IOCode.Ok, ok.code);
                Assert.True(new FileInfo(path).Length > 0);
            } finally {
                Directory.Delete(dir, true);
            }
        }

        // a finite mesh is written byte for byte as before (SHA-256 of the bytes, taken on master on Linux; text formats with their line ends as LF, 3MF: of the text of its parts, the zip has time stamps)
        public static readonly Dictionary<string, string> Pinned = new Dictionary<string, string> {
            { "g3mesh", "1274BB4A953D2D24C8A6F91E995E0BB81D3364735CBC9C8319C1BC1EB23CBC91" },
            { "glb", "A8CFADC82076320DD2B75F5E52849177D0AC80925C874591905974428B23020B" },
            { "gltf", "AE53DA69680135BE0D6C382193E467241A4CDF8A868388ADDE5E84EE77CC29FF" },
            { "obj", "D7CB51695C785DF7F124F85E9CEA67CE7767A124EBD605279B1F307B10348AAE" },
            { "off", "702CD8CA0626598F03102BDC0777CEE18D502AFAAB2D63B1061582C3B54BD1F1" },
            { "ply-bin", "FFE2B777BBA522FCCB8289FB044B05DF1369B50EEBF14C55D11DBA3C7EBC4ACB" },
            { "ply-text", "1D73E3D86F295C0FA751A79D7AE04ED5CBE62AC8AE41AA010D30919680ADDE9D" },
            { "stl-bin", "A34445578BC646714E314C9B6FF5862B0D35887DCB2DEB4A22AA591627F6F74C" },
            { "stl-text", "EC0C66C52F097278D034F28345E1D4A424ABF398CA2B71A7AB89D5BF7F6E179B" },
        };

        // the text writers end their lines with Environment.NewLine (CRLF on Windows, also inside the XML of 3MF): the hash is of the text with "\n" lines, as on Linux
        static byte[] LinesAsLf(byte[] bytes) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n"));

        // 3MF: the parts of the zip as canonical text: the elements with their attributes in document order, the text nodes, no declaration and no
        // indentation (the XmlWriter of .NET Framework lays the XML out differently from .NET: the zip bytes and the raw text are no pin), the names of the parts in order
        static string CanonicalThreeMF(byte[] zipBytes)
        {
            var sb = new StringBuilder();
            using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(zipBytes))) {
                foreach (var e in zip.Entries.OrderBy(x => x.FullName, StringComparer.Ordinal)) {
                    sb.Append("== ").Append(e.FullName).Append('\n');
                    using (var rd = new StreamReader(e.Open()))
                        Canonical(System.Xml.Linq.XDocument.Parse(rd.ReadToEnd()).Root, sb);
                }
            }
            return sb.ToString();
        }

        static void Canonical(System.Xml.Linq.XElement el, StringBuilder sb)
        {
            sb.Append('<').Append(el.Name.ToString());
            foreach (var at in el.Attributes()) sb.Append(' ').Append(at.Name.ToString()).Append("=\"").Append(at.Value).Append('"');
            sb.Append(">\n");
            foreach (var node in el.Nodes()) {
                if (node is System.Xml.Linq.XElement child) Canonical(child, sb);
                else if (node is System.Xml.Linq.XText t && t.Value.Trim().Length > 0) sb.Append(t.Value.Trim()).Append('\n');
            }
        }

        // the text of the pinned 3MF output (taken on master on Linux); a difference shows the first lines of both
        const string Pinned3mf = "== 3D/3dmodel.model\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}model unit=\"millimeter\" {http://www.w3.org/XML/1998/namespace}lang=\"en-US\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}metadata name=\"Application\">\ngeometry3Sharp\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}resources>\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}object id=\"1\" type=\"model\">\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}mesh>\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}vertices>\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}vertex x=\"0.1\" y=\"0.2\" z=\"0.3\">\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}vertex x=\"1.5\" y=\"-2.25\" z=\"3.125\">\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}vertex x=\"0\" y=\"1\" z=\"-0.001\">\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}triangles>\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}triangle v1=\"0\" v2=\"1\" v3=\"2\">\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}build>\n<{http://schemas.microsoft.com/3dmanufacturing/core/2015/02}item objectid=\"1\">\n== [Content_Types].xml\n<{http://schemas.openxmlformats.org/package/2006/content-types}Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n<{http://schemas.openxmlformats.org/package/2006/content-types}Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\">\n<{http://schemas.openxmlformats.org/package/2006/content-types}Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\">\n== _rels/.rels\n<{http://schemas.openxmlformats.org/package/2006/relationships}Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n<{http://schemas.openxmlformats.org/package/2006/relationships}Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\">\n";

        static string Hash(string format, byte[] bytes)
        {
            if (format == "3mf")
                return null;       // compared as text, see FiniteMesh_IsWrittenByteForByteAsOnMaster
            if (format == "obj" || format == "off" || format == "stl-text" || format == "ply-text" || format == "gltf")
                bytes = LinesAsLf(bytes);
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        [Theory]
        [MemberData(nameof(FormatNames))]
        public void FiniteMesh_IsWrittenByteForByteAsOnMaster(string format)
        {
            byte[] bytes;
            Assert.Equal(IOCode.Ok, WriteTo(format, Finite(), out bytes).code);
            if (format == "3mf") {
                string text = CanonicalThreeMF(bytes);
                Assert.True(text == Pinned3mf, "3MF parts differ from the pinned text. Got (first 700 chars):\n" + text.Substring(0, Math.Min(700, text.Length)) + "\nPinned (first 700 chars):\n" + Pinned3mf.Substring(0, Math.Min(700, Pinned3mf.Length)));
                return;
            }
            string h = Hash(format, bytes);
            Assert.Equal(Pinned[format], h);
        }

        // what Windows gives: the same text with CRLF line ends hashes as the pinned one
        [Theory]
        [InlineData("obj")]
        [InlineData("off")]
        [InlineData("stl-text")]
        [InlineData("ply-text")]
        [InlineData("gltf")]
        public void FiniteMesh_TextWithCrLfLineEnds_HasThePinnedHash(string format)
        {
            byte[] bytes;
            Assert.Equal(IOCode.Ok, WriteTo(format, Finite(), out bytes).code);
            string crlf = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n").Replace("\n", "\r\n");
            Assert.Equal(Pinned[format], Hash(format, Encoding.UTF8.GetBytes(crlf)));
        }

        public static IEnumerable<object[]> FormatNames() => Formats.Select(f => new object[] { f });
    }
}
