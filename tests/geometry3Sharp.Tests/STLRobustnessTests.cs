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
    /// STL variants that real exporters write and that must read the same mesh (docs/qa/io-robustness-matrix.md): ASCII with CRLF,
    /// a BOM, upper case keywords, tabs, blank lines, exponent forms, garbage in the (ignored) normals; binary with a text
    /// "solid" header padded with spaces, attribute bytes, trailing bytes. Only inputs that read correctly today: the
    /// damaged-file cases (truncated binary, short vertex lines) are #1870, a binary file without any control character in its first 500 bytes is #1897. Bytes are built in the test.
    /// </summary>
    public class STLRobustnessTests
    {
        static readonly Vector3d[] P = { new Vector3d(0, 0, 0), new Vector3d(1.5, 0, 0), new Vector3d(0, 2.25, 0), new Vector3d(0, 0, 3.125) };
        static readonly int[][] Tris = { new[] { 0, 2, 1 }, new[] { 0, 1, 3 }, new[] { 1, 2, 3 }, new[] { 0, 3, 2 } };

        static string Ascii(Func<double, string> num, string nl = "\n", string indent = "  ", string normal = "0 0 0", bool upper = false)
        {
            var sb = new StringBuilder("solid t" + nl);
            foreach (int[] t in Tris) {
                sb.Append(indent + "facet normal " + normal + nl + indent + indent + "outer loop" + nl);
                foreach (int v in t)
                    sb.Append(indent + indent + indent + "vertex " + num(P[v].x) + " " + num(P[v].y) + " " + num(P[v].z) + nl);
                sb.Append(indent + indent + "endloop" + nl + indent + "endfacet" + nl);
            }
            sb.Append("endsolid t" + nl);
            string s = sb.ToString();
            return upper ? s.ToUpperInvariant() : s;
        }

        static byte[] Binary(string header, short attribute, byte[] trailing = null)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            byte[] h = new byte[80];
            for (int i = 0; i < 80; ++i) h[i] = 32;
            Encoding.ASCII.GetBytes(header).CopyTo(h, 0);
            w.Write(h);
            w.Write(Tris.Length);
            foreach (int[] t in Tris) {
                w.Write(0.577f); w.Write(0.577f); w.Write(0.577f);
                foreach (int v in t) { w.Write((float)P[v].x); w.Write((float)P[v].y); w.Write((float)P[v].z); }
                w.Write(attribute);
            }
            if (trailing != null) w.Write(trailing);
            return ms.ToArray();
        }

        static DMesh3 Read(byte[] data)
        {
            var b = new DMesh3Builder();
            IOReadResult r = new StandardMeshReader() { MeshBuilder = b }.Read(new MemoryStream(data, false), "stl", ReadOptions.Defaults);
            Assert.True(r.code == IOCode.Ok, r.message);
            return b.Meshes.Single();
        }

        static void AssertTetrahedron(DMesh3 m)
        {
            Assert.Equal(4, m.VertexCount);
            Assert.Equal(4, m.TriangleCount);
            Assert.True(m.IsClosed());
            foreach (Vector3d p in P)
                Assert.Contains(m.Vertices(), v => v.Distance(p) == 0);
        }

        static string R(double d) => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        public static IEnumerable<object[]> AsciiVariants()
        {
            yield return new object[] { "plain" };
            yield return new object[] { "CRLF" };
            yield return new object[] { "lone CR" };
            yield return new object[] { "BOM" };
            yield return new object[] { "upper case" };
            yield return new object[] { "tabs" };
            yield return new object[] { "tab separated tokens" };
            yield return new object[] { "exponent forms" };
            yield return new object[] { "garbage normals" };
            yield return new object[] { "blank lines" };
            yield return new object[] { "no endsolid" };
        }

        static byte[] AsciiBytes(string variant)
        {
            Func<double, string> num = R;
            switch (variant) {
                case "plain": return Encoding.ASCII.GetBytes(Ascii(num));
                case "CRLF": return Encoding.ASCII.GetBytes(Ascii(num, "\r\n"));
                case "lone CR": return Encoding.ASCII.GetBytes(Ascii(num, "\r"));
                case "BOM": return new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.ASCII.GetBytes(Ascii(num))).ToArray();
                case "upper case": return Encoding.ASCII.GetBytes(Ascii(d => d.ToString("E6", System.Globalization.CultureInfo.InvariantCulture), upper: true));
                case "tabs": return Encoding.ASCII.GetBytes(Ascii(num, "\n", "\t"));
                case "exponent forms": return Encoding.ASCII.GetBytes(Ascii(d => d == 0 ? "-0.0e+00" : d.ToString("0.000000000E+000", System.Globalization.CultureInfo.InvariantCulture)));
                case "garbage normals": return Encoding.ASCII.GetBytes(Ascii(num, normal: "nan x 1e999"));
                case "tab separated tokens": return Encoding.ASCII.GetBytes(Ascii(num).Replace(" ", "\t"));
                case "blank lines": return Encoding.ASCII.GetBytes(Ascii(num, "\n\n"));
                case "no endsolid": {
                    string s = Ascii(num);
                    return Encoding.ASCII.GetBytes(s.Substring(0, s.LastIndexOf("endsolid", StringComparison.Ordinal)));
                }
            }
            throw new ArgumentException(variant);
        }

        [Theory]
        [MemberData(nameof(AsciiVariants))]
        public void AsciiVariants_ReadTheSameTetrahedron(string variant)
        {
            DMesh3 m = Read(AsciiBytes(variant));
            AssertTetrahedron(m);
            Assert.Equal("", Invariance.GeometricDifference(Read(AsciiBytes("plain")), m));
        }

        [Theory]
        [InlineData("solid exported by a CAD system", 0)]
        [InlineData("solid exported by a CAD system", 0x2020)]
        [InlineData("COLOR=\u007f\u007f\u007f", 31744)]
        [InlineData("", -1)]
        public void BinaryWithATextHeader_IsBinary(string header, int attribute)
        {
            AssertTetrahedron(Read(Binary(header, (short)attribute)));
        }

        [Fact]
        public void Binary_BytesAfterTheLastTriangle_AreIgnored()
        {
            AssertTetrahedron(Read(Binary("t", 0, new byte[] { 1, 2, 3, 4, 5, 6, 7 })));
            AssertTetrahedron(Read(Binary("t", 0, new byte[200])));
        }

        [Fact]
        public void BinaryAndAscii_GiveTheSameMesh()
        {
            // (the coordinates are exact floats: same oriented triangles with the same coordinates, any order)
            Assert.Equal("", Invariance.GeometricDifference(Read(AsciiBytes("plain")), Read(Binary("t", 0))));
        }
    }
}
