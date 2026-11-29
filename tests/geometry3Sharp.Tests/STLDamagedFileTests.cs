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
    /// #1870 and #1897: a damaged STL file is a read error with a warning, not a mesh of the part that could be read:
    /// a binary file shorter than its triangle count says, a vertex line with fewer than three numbers, a facet that does not have
    /// three vertices, an ASCII file that ends inside a facet or holds neither a facet nor an endsolid; and a binary file is
    /// recognised by its length even if no byte of its first 500 marks it as binary. Every file that read correctly still reads.
    /// </summary>
    public class STLDamagedFileTests
    {
        static readonly float[][] P = { new float[] { 0, 0, 0 }, new float[] { 1.5f, 0, 0 }, new float[] { 0, 2.25f, 0 }, new float[] { 0, 0, 3.125f } };
        static readonly int[][] Tris = { new[] { 0, 2, 1 }, new[] { 0, 1, 3 }, new[] { 1, 2, 3 }, new[] { 0, 3, 2 } };

        static byte[] Binary(int declaredCount, int removeFromEnd = 0, byte[] header = null)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            byte[] h = header ?? new byte[80];
            w.Write(h);
            w.Write(declaredCount);
            foreach (int[] t in Tris) {
                w.Write(0f); w.Write(0f); w.Write(1f);
                foreach (int v in t) { w.Write(P[v][0]); w.Write(P[v][1]); w.Write(P[v][2]); }
                w.Write((short)0);
            }
            byte[] all = ms.ToArray();
            return all.Take(all.Length - removeFromEnd).ToArray();
        }

        static string Ascii(Func<int, int[], string> facet = null)
        {
            var sb = new StringBuilder("solid t\n");
            for (int i = 0; i < Tris.Length; ++i)
                sb.Append(facet != null ? facet(i, Tris[i]) : Facet(Tris[i], 3));
            sb.Append("endsolid t\n");
            return sb.ToString();
        }

        static string Facet(int[] tri, int nVertexLines, string vertexLine = null)
        {
            var sb = new StringBuilder("facet normal 0 0 1\nouter loop\n");
            for (int k = 0; k < nVertexLines; ++k) {
                int v = tri[k % 3];
                sb.Append(vertexLine ?? ("vertex " + P[v][0].ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " " + P[v][1].ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " " + P[v][2].ToString("R", System.Globalization.CultureInfo.InvariantCulture))).Append('\n');
            }
            sb.Append("endloop\nendfacet\n");
            return sb.ToString();
        }

        static IOReadResult Read(byte[] data, out DMesh3Builder builder, List<string> warnings = null)
        {
            builder = new DMesh3Builder();
            var reader = new StandardMeshReader() { MeshBuilder = builder };
            if (warnings != null) reader.warningEvent += (m, o) => warnings.Add(m);
            return reader.Read(new MemoryStream(data, false), "stl", ReadOptions.Defaults);
        }

        static IOReadResult Read(string text, out DMesh3Builder builder, List<string> warnings = null) => Read(Encoding.ASCII.GetBytes(text), out builder, warnings);

        static void AssertRefused(IOReadResult r, DMesh3Builder b, List<string> warnings, string contains)
        {
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains(contains, r.message);
            Assert.Empty(b.Meshes);                                         // no partial mesh
            Assert.Contains(warnings, w => w.Contains(contains));
        }

        // ------------------------------------------------------------ binary

        [Theory]
        [InlineData(4, 50)]
        [InlineData(4, 25)]
        [InlineData(4, 1)]
        [InlineData(5, 0)]
        [InlineData(1000000, 0)]
        [InlineData(int.MaxValue, 0)]
        public void Binary_FewerTrianglesThanDeclared_IsAnError(int declared, int removed)
        {
            var warnings = new List<string>();
            IOReadResult r = Read(Binary(declared, removed), out DMesh3Builder b, warnings);
            AssertRefused(r, b, warnings, "triangles but the file holds only");
        }

        [Fact]
        public void Binary_NegativeCount_IsAnError()
        {
            var warnings = new List<string>();
            IOReadResult r = Read(Binary(-5), out DMesh3Builder b, warnings);
            AssertRefused(r, b, warnings, "negative number of triangles");
        }

        [Theory]
        [InlineData(4, 0)]          // exactly as declared
        [InlineData(3, 0)]          // more data than declared: the declared triangles are read
        [InlineData(0, 0)]          // a count of zero reads nothing
        public void Binary_ThatIsConsistent_StillReads(int declared, int removed)
        {
            IOReadResult r = Read(Binary(declared, removed), out DMesh3Builder b);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(declared, b.Meshes.Single().TriangleCount);
        }

        [Fact]
        public void Binary_WithBytesAfterTheLastTriangle_StillReads()
        {
            byte[] data = Binary(4).Concat(new byte[] { 1, 2, 3, 4, 5, 6, 7 }).ToArray();
            Assert.Equal(IOCode.Ok, Read(data, out DMesh3Builder b).code);
            Assert.Equal(4, b.Meshes.Single().TriangleCount);
        }

        // ------------------------------------------------------------ ASCII

        [Theory]
        [InlineData("vertex 1 2")]
        [InlineData("vertex 1")]
        [InlineData("vertex")]
        public void Ascii_VertexWithFewerThanThreeNumbers_IsAnError(string vertexLine)
        {
            var warnings = new List<string>();
            string text = Ascii((i, t) => i == 0 ? Facet(t, 3, vertexLine) : Facet(t, 3));
            IOReadResult r = Read(text, out DMesh3Builder b, warnings);
            AssertRefused(r, b, warnings, "a vertex needs three numbers");
        }

        [Theory]
        [InlineData(4)]
        [InlineData(7)]
        [InlineData(2)]
        [InlineData(0)]
        public void Ascii_FacetWithoutThreeVertices_IsAnError(int vertexLines)
        {
            var warnings = new List<string>();
            IOReadResult r = Read(Ascii((i, t) => Facet(t, i == 1 ? vertexLines : 3)), out DMesh3Builder b, warnings);
            AssertRefused(r, b, warnings, "three");
        }

        [Theory]
        [InlineData("facet normal", 0, true)]
        [InlineData("outer loop", 0, true)]
        [InlineData("vertex", 1, true)]
        [InlineData("vertex", 2, true)]
        [InlineData("vertex", 3, false)]            // all three vertices are there: only the closing lines are missing
        public void Ascii_CutOffInsideTheLastFacet(string after, int nthVertex, bool isAnError)
        {
            string text = Ascii();
            int last = text.LastIndexOf("facet normal", StringComparison.Ordinal);
            int at = last;
            if (after == "outer loop") at = text.IndexOf("outer loop", last, StringComparison.Ordinal);
            if (after == "vertex")
                for (int k = 0; k < nthVertex; ++k) at = text.IndexOf("vertex", at + 1, StringComparison.Ordinal);
            // cut after the line that starts at 'at'
            int lineEnd = text.IndexOf('\n', at);
            string cut = text.Substring(0, lineEnd + 1);
            var warnings = new List<string>();
            IOReadResult r = Read(cut, out DMesh3Builder b, warnings);
            if (isAnError) {
                Assert.Equal(IOCode.FileParsingError, r.code);
                Assert.Empty(b.Meshes);
                Assert.NotEmpty(warnings);
            } else {
                Assert.Equal(IOCode.Ok, r.code);
                Assert.Equal(4, b.Meshes.Single().TriangleCount);
            }
        }

        [Fact]
        public void Ascii_EndingInsideTheLastFacet_IsAnError()
        {
            string text = Ascii();
            int at = text.LastIndexOf("vertex", StringComparison.Ordinal);
            var warnings = new List<string>();
            IOReadResult r = Read(text.Substring(0, at), out DMesh3Builder b, warnings);
            AssertRefused(r, b, warnings, "ends inside a facet");
        }

        [Fact]
        public void Ascii_VerticesWithoutFacets_ThatAreNotAMultipleOfThree_IsAnError()
        {
            var warnings = new List<string>();
            IOReadResult r = Read("solid t\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nvertex 0 0 1\nendsolid t\n", out DMesh3Builder b, warnings);
            AssertRefused(r, b, warnings, "not a multiple of three");
        }

        [Theory]
        [InlineData("solid t\n")]
        [InlineData("solid t\nfacet normal 0 0 1\n")]
        [InlineData("not an stl file at all\n")]
        public void Ascii_WithNoFacetAndNoEndsolid_IsAnError(string text)
        {
            IOReadResult r = Read(text, out DMesh3Builder b, new List<string>());
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Empty(b.Meshes);
        }

        [Fact]
        public void Ascii_ThatIsComplete_StillReads()
        {
            Assert.Equal(IOCode.Ok, Read(Ascii(), out DMesh3Builder b).code);
            Assert.Equal(4, b.Meshes.Single().TriangleCount);
            // no endsolid at the end, all facets whole
            string text = Ascii();
            Assert.Equal(IOCode.Ok, Read(text.Substring(0, text.LastIndexOf("endsolid", StringComparison.Ordinal)), out b).code);
            Assert.Equal(4, b.Meshes.Single().TriangleCount);
            // an empty solid is an empty mesh, not an error
            Assert.Equal(IOCode.Ok, Read("solid empty\nendsolid empty\n", out b).code);
            Assert.Empty(b.Meshes.Single().TriangleIndices());
            // vertices before any solid and facet (a bad file that has always read), two solids
            Assert.Equal(IOCode.Ok, Read("vertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\n", out b).code);
            Assert.Equal(1, b.Meshes.Single().TriangleCount);
            Assert.Equal(IOCode.Ok, Read("solid a\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\nendsolid a\nsolid b\nfacet normal 0 0 1\nouter loop\nvertex 0 0 1\nvertex 1 0 1\nvertex 0 1 1\nendloop\nendfacet\nendsolid b\n", out b).code);
            Assert.Equal(2, b.Meshes.Count);
        }

        // ------------------------------------------------------------ #1897

        // floats whose four bytes are all >= 0x20 (no control character, no null)
        static float[] PlainFloats()
        {
            var l = new List<float>();
            for (int i = 0; i < 4000 && l.Count < 40; ++i) {
                float f = 1.0f + i * 0.0137f;
                if (BitConverter.GetBytes(f).All(b => b >= 0x20 && b < 0x7F)) l.Add(f);
            }
            return l.ToArray();
        }

        [Fact]
        public void Binary_WithNoByteThatMarksItAsBinary_IsRecognisedByItsLength()
        {
            // the smallest count that has no control character and only one null is 0x00090909 (592137 triangles, 29.6 MB): an 80 byte
            // "solid ..." header of spaces, that count, and in the first 500 bytes triangles of printable bytes only. The text
            // test (Util.IsBinaryStream) calls it ASCII; its length is exactly 84 + 50 x count.
            const int count = 0x00090909;
            float[] f = PlainFloats();
            Assert.True(f.Length >= 12);
            byte[] data = new byte[84 + 50L * count > int.MaxValue ? 0 : 84 + 50 * count];
            for (int i = 0; i < 80; ++i) data[i] = 32;
            Encoding.ASCII.GetBytes("solid t").CopyTo(data, 0);
            BitConverter.GetBytes(count).CopyTo(data, 80);
            int pos = 84;
            for (int t = 0; t < 11; ++t) {          // 11 x 50 bytes: the first 500 characters, all printable
                for (int k = 0; k < 12; ++k) { BitConverter.GetBytes(f[(t * 12 + k) % f.Length]).CopyTo(data, pos); pos += 4; }
                data[pos++] = 0x20; data[pos++] = 0x20;
            }
            Assert.False(Util.IsBinaryStream(new MemoryStream(data, false), 500), "the test file is meant to look like text");
            var builder = new DMesh3Builder();
            var options = ReadOptions.Defaults;
            options.CustomFlags = new CommandArgumentSet();
            options.CustomFlags.Integers[STLReader.StrategyFlag] = (int)STLReader.Strategy.NoProcessing;
            IOReadResult r = new StandardMeshReader() { MeshBuilder = builder }.Read(new MemoryStream(data, false), "stl", options);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Equal(count, builder.Meshes.Single().TriangleCount);
        }
    }
}
