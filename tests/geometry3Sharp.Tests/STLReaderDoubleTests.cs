using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1803: STLReader parses the vertices of ascii STL as double (STLWriter writes them with RealPrecisionDigits decimals),
    /// and its welding strategies compare them in double; binary STL stays float by the format and is read as before.
    /// Before, ascii was parsed as float: a 0.3 m box at UTM coordinates came back flat, and a fine mesh lost closure.
    /// </summary>
    public class STLReaderDoubleTests
    {
        static DMesh3 Box(Vector3d lo, Vector3d hi) =>
            new TrivialBox3Generator() { Box = new Box3d(new AxisAlignedBox3d(lo, hi)) }.Generate().MakeDMesh();

        static DMesh3 Sphere(Vector3d c, double r, int edgeVertices)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = r, EdgeVertices = edgeVertices }.Generate().MakeDMesh();
            MeshTransforms.Translate(m, c);
            return m;
        }

        static string WriteAscii(DMesh3 mesh)
        {
            var sw = new StringWriter();
            IOWriteResult w = new STLWriter().Write(sw, new List<WriteMesh> { new WriteMesh(mesh) }, WriteOptions.Defaults);
            Assert.Equal(IOCode.Ok, w.code);
            return sw.ToString();
        }

        static DMesh3 ReadAscii(string text, STLReader.Strategy strategy = STLReader.Strategy.AutoBestResult)
        {
            var builder = new DMesh3Builder();
            IOReadResult r = new STLReader() { RebuildStrategy = strategy }.Read(new StringReader(text), ReadOptions.Defaults, builder);
            Assert.Equal(IOCode.Ok, r.code);
            Assert.Single(builder.Meshes);
            return builder.Meshes[0];
        }

        static byte[] WriteBinary(DMesh3 mesh)
        {
            var ms = new MemoryStream();
            var options = WriteOptions.Defaults;
            options.bWriteBinary = true;
            IOWriteResult w = new STLWriter().Write(new BinaryWriter(ms), new List<WriteMesh> { new WriteMesh(mesh) }, options);
            Assert.Equal(IOCode.Ok, w.code);
            return ms.ToArray();
        }

        static DMesh3 ReadBinary(byte[] bytes)
        {
            var builder = new DMesh3Builder();
            IOReadResult r = new STLReader().Read(new BinaryReader(new MemoryStream(bytes)), ReadOptions.Defaults, builder);
            Assert.Equal(IOCode.Ok, r.code);
            return builder.Meshes[0];
        }

        // every vertex of read is a vertex of input within the writer's printed digits (exact on .NET Core: F15 prints
        // the double exactly enough to read it back), and the counts agree: the round trip is the input up to vertex order
        static void AssertSameVertices(DMesh3 input, DMesh3 read)
        {
            Assert.Equal(input.VertexCount, read.VertexCount);
            Assert.Equal(input.TriangleCount, read.TriangleCount);
            double printed = 0.5 * Math.Pow(10, -WriteOptions.Defaults.RealPrecisionDigits);
            var tree = new PointHashGrid3d<int>(input.CachedBounds.MaxDim / 64, -1);
            foreach (int v in input.VertexIndices())
                tree.InsertPoint(v, input.GetVertex(v));
            foreach (Vector3d p in read.Vertices()) {
                double tol = printed + 4 * MathUtil.Epsilon * Math.Max(1, p.MaxAbs);
                var hit = tree.FindNearestInRadius(p, tol, (v) => p.Distance(input.GetVertex(v)));
                Assert.True(hit.Key >= 0, $"{p} is not a vertex of the input (within {tol})");
            }
        }

        [Fact]
        public void Ascii_SmallBoxAtUtm_RoundTripIsClosedAndExact()
        {
            var lo = new Vector3d(632117.25, 5712043.5, 113.75);
            DMesh3 box = Box(lo, lo + new Vector3d(0.3, 0.2, 0.1));
            DMesh3 read = ReadAscii(WriteAscii(box));
            Assert.True(read.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(read));
            AssertSameVertices(box, read);
            Assert.Equal(box.CachedBounds.Min, read.CachedBounds.Min);
            Assert.Equal(box.CachedBounds.Max, read.CachedBounds.Max);
        }

        // a fine sphere far from the origin: the float spacing at 5000 (4.9e-4) is about its edge length (5e-4), so the
        // float parse merged neighbours and the mesh was no longer closed
        [Fact]
        public void Ascii_FineSphereAwayFromTheOrigin_RoundTripIsClosed()
        {
            DMesh3 sphere = Sphere(new Vector3d(5000, -3000, 700), 0.01, 32);
            DMesh3 read = ReadAscii(WriteAscii(sphere));
            Assert.True(read.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(read));
            AssertSameVertices(sphere, read);
        }

        [Fact]
        public void Ascii_LargeClosedMeshAtTheOrigin_RoundTripIsClosedAndExact()
        {
            DMesh3 sphere = Sphere(Vector3d.Zero, 40, 64);      // 24k triangles
            Assert.True(sphere.TriangleCount > 20000);
            DMesh3 read = ReadAscii(WriteAscii(sphere));
            Assert.True(read.IsClosed());
            Assert.Equal("", MeshRobustRepair.NotCleanReason(read));
            AssertSameVertices(sphere, read);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Ascii_RoundTrip_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 input = Invariance.Transformed(Sphere(new Vector3d(1, 2, 3), 0.5, 12), s);
            DMesh3 read = ReadAscii(WriteAscii(input));
            Assert.True(read.IsClosed(), s.Name);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(read));
            AssertSameVertices(input, read);
        }

        // binary STL is float by the format: the read mesh is the input with its coordinates rounded to float and identical
        // floats welded, exactly as before (the float path is unchanged)
        [Fact]
        public void Binary_RoundTrip_IsTheFloatRoundedInput()
        {
            DMesh3 sphere = Sphere(new Vector3d(5000, -3000, 700), 0.5, 24);
            DMesh3 read = ReadBinary(WriteBinary(sphere));
            var expected = new HashSet<Vector3d>(sphere.Vertices().Select(v => new Vector3d((float)v.x, (float)v.y, (float)v.z)));
            Assert.Equal(expected.Count, read.VertexCount);
            foreach (Vector3d p in read.Vertices())
                Assert.Contains(p, expected);
            Assert.Equal(sphere.TriangleCount, read.TriangleCount);
            Assert.True(read.IsClosed());
            // the same read twice is bit-identical (no state of the double path leaks into the binary one)
            var reader = new STLReader();
            var b1 = new DMesh3Builder(); var b2 = new DMesh3Builder();
            reader.Read(new StringReader(WriteAscii(sphere)), ReadOptions.Defaults, b1);
            reader.Read(new BinaryReader(new MemoryStream(WriteBinary(sphere))), ReadOptions.Defaults, b2);
            Assert.Equal("", Invariance.Difference(read, b2.Meshes[0]));
        }

        // ascii coordinates of floats (as a float tool writes them): the mesh of the binary file of them up to the rounding
        // of the decimals, which is now kept in double: same topology, and the ascii vertices rounded to float are the binary ones
        [Fact]
        public void Ascii_OfFloatCoordinates_BinaryMeshUpToTheDecimals()
        {
            DMesh3 sphere = Sphere(new Vector3d(1, 2, 3), 0.5, 10);
            foreach (int v in sphere.VertexIndices().ToList()) {
                Vector3d p = sphere.GetVertex(v);
                sphere.SetVertex(v, new Vector3d((float)p.x, (float)p.y, (float)p.z));
            }
            DMesh3 ascii = ReadAscii(WriteAscii(sphere)), binary = ReadBinary(WriteBinary(sphere));
            Assert.Equal(binary.VertexCount, ascii.VertexCount);
            Assert.Equal(binary.TriangleCount, ascii.TriangleCount);
            foreach (int v in ascii.VertexIndices()) {
                Vector3d a = ascii.GetVertex(v), f = binary.GetVertex(v);
                Assert.Equal(f, new Vector3d((float)a.x, (float)a.y, (float)a.z));
                Assert.True(a.Distance(f) <= 1e-15 * 2, $"{a} vs {f}");
            }
            foreach (int t in ascii.TriangleIndices())
                Assert.Equal(binary.GetTriangle(t), ascii.GetTriangle(t));
        }

        // the welds compare in double: two copies of a corner 1e-9 apart at UTM are two vertices for the identical weld,
        // one vertex for the tolerant weld (WeldTolerance 1e-6); in float both were one point already
        [Fact]
        public void Ascii_Welds_CompareInDouble()
        {
            const string F = "R";
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            double x = 632117.25, y = 5712043.5, z = 113.75;
            string V(double a, double b, double c) => "vertex " + a.ToString(F, ic) + " " + b.ToString(F, ic) + " " + c.ToString(F, ic) + "\n";
            string tri(string a, string b, string c) => "facet normal 0 0 1\nouter loop\n" + a + b + c + "endloop\nendfacet\n";
            string p0 = V(x, y, z), p0b = V(x + 1e-9, y, z), p1 = V(x + 0.1, y, z), p2 = V(x, y + 0.1, z), p3 = V(x + 0.1, y + 0.1, z);
            string stl = "solid t\n" + tri(p0, p1, p2) + tri(p0b, p3, p1) + "endsolid t\n";
            Assert.Equal(5, ReadAscii(stl, STLReader.Strategy.IdenticalVertexWeld).VertexCount);
            Assert.Equal(4, ReadAscii(stl, STLReader.Strategy.TolerantVertexWeld).VertexCount);
            DMesh3 soup = ReadAscii(stl, STLReader.Strategy.NoProcessing);
            Assert.Equal(6, soup.VertexCount);
            Assert.Equal(x + 1e-9, soup.Vertices().Max(p => p.x == x + 0.1 ? double.MinValue : p.x));
        }
    }
}
