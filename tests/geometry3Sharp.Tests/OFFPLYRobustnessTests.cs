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
    /// OFF and PLY forms that exporters write and that must read the same tetrahedron (docs/qa/io-robustness-matrix.md): OFF with CRLF,
    /// a BOM, comments, the counts on the header line, COFF / NOFF / STNOFF vertex columns, polygons; PLY with CRLF headers,
    /// comments and obj_info, any property order, float / double positions, every list count and index type, both byte orders,
    /// extra elements and properties. Only inputs that read correctly today: truncated faces and invalid indices (#1871) are not here.
    /// </summary>
    public class OFFPLYRobustnessTests
    {
        static readonly double[][] P = { new[] { 0.0, 0, 0 }, new[] { 1.5, 0, 0 }, new[] { 0.0, 2.25, 0 }, new[] { 0.0, 0, 3.125 } };
        static readonly int[][] Tris = { new[] { 0, 2, 1 }, new[] { 0, 1, 3 }, new[] { 1, 2, 3 }, new[] { 0, 3, 2 } };

        static DMesh3 Read(byte[] data, string ext)
        {
            var b = new DMesh3Builder();
            IOReadResult r = new StandardMeshReader() { MeshBuilder = b }.Read(new MemoryStream(data, false), ext, ReadOptions.Defaults);
            Assert.True(r.code == IOCode.Ok, r.message);
            return b.Meshes.Single();
        }

        // the vertices in file order and the triangles in face order, each triangle as written up to the start corner (the winding is kept)
        static void AssertTetrahedron(DMesh3 m)
        {
            Assert.Equal(4, m.VertexCount);
            Assert.Equal(4, m.TriangleCount);
            Assert.True(m.IsClosed());
            for (int i = 0; i < 4; ++i)
                Assert.Equal(new Vector3d(P[i][0], P[i][1], P[i][2]), m.GetVertex(i));
            for (int t = 0; t < 4; ++t)
                AssertSameCyclicOrder(Tris[t], m.GetTriangle(t), "triangle " + t);
        }

        static void AssertSameCyclicOrder(int[] expected, Index3i actual, string what)
        {
            for (int r = 0; r < 3; ++r)
                if (actual[r] == expected[0] && actual[(r + 1) % 3] == expected[1] && actual[(r + 2) % 3] == expected[2]) return;
            Assert.Fail(what + ": expected " + string.Join(",", expected) + " (up to its start corner), found " + actual);
        }

        // ---------------------------------------------------------------- OFF

        static string Off(string header, string extraColumns, string nl, bool countsOnHeader = false)
        {
            var sb = new StringBuilder();
            sb.Append(header + (countsOnHeader ? " 4 4 0" : "") + nl);
            if (!countsOnHeader) sb.Append("4 4 0" + nl);
            foreach (double[] p in P)
                sb.Append(string.Join(" ", p.Select(d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + extraColumns + nl);
            foreach (int[] t in Tris) sb.Append("3 " + string.Join(" ", t) + nl);
            return sb.ToString();
        }

        public static IEnumerable<object[]> OffVariants()
        {
            foreach (string n in new[] { "plain", "CRLF", "lone CR", "BOM", "comments", "counts on the header line", "COFF", "NOFF", "CNOFF", "STNOFF", "blank lines", "tabs", "quads", "face colors" })
                yield return new object[] { n };
        }

        static byte[] OffBytes(string variant)
        {
            string s;
            switch (variant) {
                case "plain": s = Off("OFF", "", "\n"); break;
                case "CRLF": s = Off("OFF", "", "\r\n"); break;
                case "lone CR": s = Off("OFF", "", "\r"); break;
                case "BOM": return new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.ASCII.GetBytes(Off("OFF", "", "\n"))).ToArray();
                case "comments": s = "# made by a test\n" + Off("OFF", "", "\n").Replace("4 4 0\n", "# counts\n4 4 0\n"); break;
                case "counts on the header line": s = Off("OFF", "", "\n", true); break;
                case "COFF": s = Off("COFF", " 255 128 0 255", "\n"); break;
                case "NOFF": s = Off("NOFF", " 0 0 1", "\n"); break;
                case "CNOFF": s = Off("CNOFF", " 0 0 1 255 0 0 255", "\n"); break;
                case "STNOFF": s = Off("STNOFF", " 0 0 1 0.5 0.5", "\n"); break;
                case "blank lines": s = Off("OFF", "", "\n\n"); break;
                case "tabs": s = Off("OFF", "", "\n").Replace(" ", "\t"); break;
                case "quads": return Encoding.ASCII.GetBytes("OFF\n5 1 0\n0 0 0\n1 0 0\n1 1 0\n0 1 0\n9 9 9\n4 0 1 2 3\n");
                case "face colors": s = Off("OFF", "", "\n").Replace("3 0 2 1", "3 0 2 1 255 0 0").Replace("3 0 1 3", "3 0 1 3 0 255 0"); break;
                default: throw new ArgumentException(variant);
            }
            return Encoding.ASCII.GetBytes(s);
        }

        [Theory]
        [MemberData(nameof(OffVariants))]
        public void OffVariants_ReadTheSameMesh(string variant)
        {
            DMesh3 m = Read(OffBytes(variant), "off");
            if (variant == "quads") {
                // a quad is a fan of two triangles (0,1,2) and (0,2,3); the unused fifth vertex is kept
                Assert.Equal(5, m.VertexCount);
                Assert.Equal(2, m.TriangleCount);
                AssertSameCyclicOrder(new[] { 0, 1, 2 }, m.GetTriangle(0), "first fan triangle");
                AssertSameCyclicOrder(new[] { 0, 2, 3 }, m.GetTriangle(1), "second fan triangle");
                return;
            }
            AssertTetrahedron(m);
        }

        // ---------------------------------------------------------------- PLY

        static byte[] Ply(string format, string type, string countType, string indexType, string nl = "\n", bool doubleXyz = false,
            bool extraProps = false, bool extraElement = false, bool zyxOrder = false, string faceName = "vertex_indices", bool comments = false)
        {
            bool binary = format != "ascii";
            bool big = format == "binary_big_endian";
            string xyz = doubleXyz ? "double" : "float";
            var h = new StringBuilder("ply" + nl + "format " + format + " 1.0" + nl);
            if (comments) h.Append("comment made by a test" + nl + "obj_info anything 1 2 3" + nl);
            h.Append("element vertex 4" + nl);
            foreach (string a in zyxOrder ? new[] { "z", "y", "x" } : new[] { "x", "y", "z" }) h.Append("property " + xyz + " " + a + nl);
            if (extraProps) h.Append("property uchar red" + nl + "property uchar green" + nl + "property uchar blue" + nl + "property float quality" + nl);
            // (an element the reader does not use goes between vertex and face in the header: the data is written in that order)
            if (extraElement) h.Append("element edge 2" + nl + "property int vertex1" + nl + "property int vertex2" + nl);
            h.Append("element face 4" + nl + "property list " + countType + " " + indexType + " " + faceName + nl + "end_header" + nl);
            string header = h.ToString();
            var ms = new MemoryStream();
            byte[] hb = Encoding.ASCII.GetBytes(header);
            ms.Write(hb, 0, hb.Length);
            if (!binary) {
                var sb = new StringBuilder();
                foreach (double[] p in P) {
                    double[] q = zyxOrder ? new[] { p[2], p[1], p[0] } : p;
                    sb.Append(string.Join(" ", q.Select(d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + (extraProps ? " 255 0 7 0.5" : "") + nl);
                }
                if (extraElement) sb.Append("0 1" + nl + "1 2" + nl);
                foreach (int[] t in Tris) sb.Append("3 " + string.Join(" ", t) + nl);
                byte[] b = Encoding.ASCII.GetBytes(sb.ToString());
                ms.Write(b, 0, b.Length);
                return ms.ToArray();
            }
            Action<byte[]> put = bytes => { if (big) Array.Reverse(bytes); ms.Write(bytes, 0, bytes.Length); };
            Action<string, long> putInt = (ty, v) => {
                switch (ty) {
                    case "uchar": case "uint8": ms.WriteByte((byte)v); break;
                    case "char": case "int8": ms.WriteByte((byte)(sbyte)v); break;
                    case "short": case "int16": put(BitConverter.GetBytes((short)v)); break;
                    case "ushort": case "uint16": put(BitConverter.GetBytes((ushort)v)); break;
                    case "int": case "int32": put(BitConverter.GetBytes((int)v)); break;
                    case "uint": case "uint32": put(BitConverter.GetBytes((uint)v)); break;
                    default: throw new ArgumentException(ty);
                }
            };
            foreach (double[] p in P) {
                double[] q = zyxOrder ? new[] { p[2], p[1], p[0] } : p;
                foreach (double d in q) put(doubleXyz ? BitConverter.GetBytes(d) : BitConverter.GetBytes((float)d));
                if (extraProps) { ms.WriteByte(255); ms.WriteByte(0); ms.WriteByte(7); put(BitConverter.GetBytes(0.5f)); }
            }
            if (extraElement) { putInt("int", 0); putInt("int", 1); putInt("int", 1); putInt("int", 2); }
            foreach (int[] t in Tris) { putInt(countType, 3); foreach (int v in t) putInt(indexType, v); }
            return ms.ToArray();
        }

        public static IEnumerable<object[]> PlyFormats()
        {
            foreach (string f in new[] { "ascii", "binary_little_endian", "binary_big_endian" })
                foreach (string c in new[] { "uchar", "int", "uint8", "ushort" })
                    foreach (string i in new[] { "int", "uint", "ushort", "int32", "uint8" })
                        yield return new object[] { f, c, i };
        }

        [Theory]
        [MemberData(nameof(PlyFormats))]
        public void PlyFormats_ReadTheSameMesh(string format, string countType, string indexType)
        {
            AssertTetrahedron(Read(Ply(format, "", countType, indexType), "ply"));
        }

        [Theory]
        [InlineData("ascii")]
        [InlineData("binary_little_endian")]
        [InlineData("binary_big_endian")]
        public void PlyVariants_ReadTheSameMesh(string format)
        {
            AssertTetrahedron(Read(Ply(format, "", "uchar", "int", doubleXyz: true), "ply"));
            AssertTetrahedron(Read(Ply(format, "", "uchar", "int", zyxOrder: true), "ply"));
            AssertTetrahedron(Read(Ply(format, "", "uchar", "int", extraProps: true), "ply"));
            AssertTetrahedron(Read(Ply(format, "", "uchar", "int", faceName: "vertex_index"), "ply"));
            AssertTetrahedron(Read(Ply(format, "", "uchar", "int", comments: true), "ply"));
            AssertTetrahedron(Read(Ply(format, "", "uchar", "int", extraElement: true), "ply"));       // an element the reader does not use, between vertex and face
            AssertTetrahedron(Read(Ply(format, "", "uchar", "int", extraElement: true, extraProps: true, zyxOrder: true, doubleXyz: true), "ply"));
            if (format == "ascii") {
                AssertTetrahedron(Read(Ply(format, "", "uchar", "int", nl: "\r\n"), "ply"));
                AssertTetrahedron(Read(Ply(format, "", "uchar", "int", nl: "\r\n", comments: true, extraProps: true), "ply"));
            }
        }
    }
}
