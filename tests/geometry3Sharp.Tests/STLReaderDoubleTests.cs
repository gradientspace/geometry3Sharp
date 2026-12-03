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

        // Guide claim: file-formats#precision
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

        // a large mesh at the origin: closed before too, but its vertices were float (2e-6 off at radius 40); now exact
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

        // ascii text with the shortest round-trip digits of every coordinate (MeshIOUtil.FormatDouble, the same on every framework), as a double-precision tool writes it
        static string AsciiShortest(DMesh3 mesh)
        {
            var sb = new System.Text.StringBuilder("solid shortest\n");
            foreach (int t in mesh.TriangleIndices()) {
                sb.Append("facet normal 0 0 0\nouter loop\n");
                Index3i tri = mesh.GetTriangle(t);
                for (int j = 0; j < 3; ++j) {
                    Vector3d p = mesh.GetVertex(tri[j]);
                    sb.Append("vertex ").Append(MeshIOUtil.FormatDouble(p.x)).Append(' ').Append(MeshIOUtil.FormatDouble(p.y)).Append(' ').Append(MeshIOUtil.FormatDouble(p.z)).Append('\n');
                }
                sb.Append("endloop\nendfacet\n");
            }
            return sb.Append("endsolid shortest\n").ToString();
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Ascii_RoundTrip_UnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 sphere = Sphere(new Vector3d(1, 2, 3), 0.5, 12);
            DMesh3 input = Invariance.Transformed(sphere, s);
            DMesh3 read = ReadAscii(WriteAscii(input));
            Assert.True(read.IsClosed(), s.Name);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(read));
            AssertSameVertices(input, read);
            // from the shortest digits the read is the input bit for bit (vertex ids in the order of first use), so for
            // 2^k the read of the scaled input mapped back is the read of the input, bit for bit
            DMesh3 exact = ReadAscii(AsciiShortest(input));
            Assert.Equal(input.VertexCount, exact.VertexCount);
            var inputVertices = new HashSet<Vector3d>(input.Vertices());
            foreach (Vector3d p in exact.Vertices())
                Assert.Contains(p, inputVertices);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(ReadAscii(AsciiShortest(sphere)), Invariance.MappedBack(exact, s)));
        }

        // binary STL is float by the format: the read mesh is the input with its coordinates rounded to float and identical
        // floats welded, exactly as before (the float path is unchanged)
        [Theory]
        [InlineData(STLReader.Strategy.AutoBestResult)]
        [InlineData(STLReader.Strategy.IdenticalVertexWeld)]
        [InlineData(STLReader.Strategy.TolerantVertexWeld)]
        [InlineData(STLReader.Strategy.NoProcessing)]
        public void Binary_RoundTrip_IsTheFloatRoundedInput(STLReader.Strategy strategy)
        {
            DMesh3 sphere = Sphere(new Vector3d(5000, -3000, 700), 0.5, 24);
            byte[] bytes = WriteBinary(sphere);
            var builder = new DMesh3Builder();
            IOReadResult r = new STLReader() { RebuildStrategy = strategy }.Read(new BinaryReader(new MemoryStream(bytes)), ReadOptions.Defaults, builder);
            Assert.Equal(IOCode.Ok, r.code);
            DMesh3 read = builder.Meshes[0];
            var expected = new HashSet<Vector3d>(sphere.Vertices().Select(v => new Vector3d((float)v.x, (float)v.y, (float)v.z)));
            foreach (Vector3d p in read.Vertices())
                Assert.Contains(p, expected);
            Assert.Equal(sphere.TriangleCount, read.TriangleCount);
            if (strategy == STLReader.Strategy.NoProcessing) {
                Assert.Equal(3 * sphere.TriangleCount, read.VertexCount);
            } else {
                Assert.Equal(expected.Count, read.VertexCount);
                Assert.True(read.IsClosed());
            }
            // the same reader after an ascii read gives the same binary result, bit for bit (no state of the double path
            // leaks into the binary one)
            var reader = new STLReader() { RebuildStrategy = strategy };
            var b1 = new DMesh3Builder(); var b2 = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, reader.Read(new StringReader(WriteAscii(sphere)), ReadOptions.Defaults, b1).code);
            Assert.Equal(IOCode.Ok, reader.Read(new BinaryReader(new MemoryStream(bytes)), ReadOptions.Defaults, b2).code);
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
            double x = 632117.25, y = 5712043.5, z = 113.75;
            string V(double a, double b, double c) => "vertex " + MeshIOUtil.FormatDouble(a) + " " + MeshIOUtil.FormatDouble(b) + " " + MeshIOUtil.FormatDouble(c) + "\n";
            string tri(string a, string b, string c) => "facet normal 0 0 1\nouter loop\n" + a + b + c + "endloop\nendfacet\n";
            string p0 = V(x, y, z), p0b = V(x + 1e-9, y, z), p1 = V(x + 0.1, y, z), p2 = V(x, y + 0.1, z), p3 = V(x + 0.1, y + 0.1, z);
            string stl = "solid t\n" + tri(p0, p1, p2) + tri(p0b, p3, p1) + "endsolid t\n";
            Assert.Equal(5, ReadAscii(stl, STLReader.Strategy.IdenticalVertexWeld).VertexCount);
            Assert.Equal(4, ReadAscii(stl, STLReader.Strategy.TolerantVertexWeld).VertexCount);
            DMesh3 soup = ReadAscii(stl, STLReader.Strategy.NoProcessing);
            Assert.Equal(6, soup.VertexCount);
            Assert.Equal(x + 1e-9, soup.Vertices().Max(p => p.x == x + 0.1 ? double.MinValue : p.x));
        }
    
        const string Facet = "facet normal 0 0 1\nouter loop\nvertex {0}\nvertex {1}\nvertex {2}\nendloop\nendfacet\n";
        static string Tri(string a, string b, string c) => string.Format(Facet, a, b, c);

        // a coordinate beyond the float range was infinity (refused by default); it is a finite double now. One below the
        // float range was 0; now it is kept
        [Fact]
        public void Ascii_BeyondTheFloatRange_IsFinite()
        {
            string stl = "solid t\n" + Tri("1e39 0 0", "0 1 0", "0 0 1e-46") + "endsolid t\n";
            DMesh3 m = ReadAscii(stl, STLReader.Strategy.NoProcessing);
            Assert.Equal(1e39, m.Vertices().Max(p => p.x));
            Assert.Equal(1e-46, m.Vertices().Max(p => p.z));
            Assert.True(Invariance.AllFinite(m));
            // a double overflow is still refused
            var builder = new DMesh3Builder();
            IOReadResult r = new STLReader().Read(new StringReader("solid t\n" + Tri("1e400 0 0", "0 1 0", "0 0 1") + "endsolid t\n"), ReadOptions.Defaults, builder);
            Assert.Equal(IOCode.FileParsingError, r.code);
        }

        // several solids, a vertex line before any solid, and one reader used twice: each solid is its own mesh in double
        [Fact]
        public void Ascii_SeveralSolids_VertexBeforeAnySolid_ReaderUsedTwice()
        {
            double u = 632117.123456789;
            string a = MeshIOUtil.FormatDouble(u);
            string first = "outer loop\nvertex " + a + " 0 0\nvertex 0 1 0\nvertex 0 0 1\nendloop\n";
            string two = "solid a\n" + Tri(a + " 1 1", "1 2 1", "1 1 2") + "endsolid a\nsolid b\n" + Tri(a + " 5 5", "5 6 5", "5 5 6") + "endsolid b\n";
            var reader = new STLReader();
            for (int k = 0; k < 2; ++k) {
                var b0 = new DMesh3Builder();
                Assert.Equal(IOCode.Ok, reader.Read(new StringReader(first), ReadOptions.Defaults, b0).code);
                Assert.Single(b0.Meshes);
                Assert.Equal(u, b0.Meshes[0].Vertices().Max(p => p.x));
                var b2 = new DMesh3Builder();
                Assert.Equal(IOCode.Ok, reader.Read(new StringReader(two), ReadOptions.Defaults, b2).code);
                Assert.Equal(2, b2.Meshes.Count);
                Assert.Equal(u, b2.Meshes[0].Vertices().Max(p => p.x));
                Assert.Equal(u, b2.Meshes[1].Vertices().Max(p => p.x));
                Assert.Equal(5, b2.Meshes[1].Vertices().Min(p => p.y));
            }
        }

        // Auto on double data: a corner written with two sets of digits 1e-9 apart at UTM (two points for the identical weld,
        // so the mesh has a crack) falls back to the tolerant weld, which joins them in double: the mesh is closed
        [Fact]
        public void Ascii_Auto_FallsBackToTheTolerantWeldInDouble()
        {
            var lo = new Vector3d(632117.25, 5712043.5, 113.75);
            DMesh3 box = Box(lo, lo + new Vector3d(0.3, 0.2, 0.1));
            string text = AsciiShortest(box);
            string corner = MeshIOUtil.FormatDouble(lo.x);
            string moved = MeshIOUtil.FormatDouble(lo.x + 1e-9);
            int at = text.IndexOf("vertex " + corner + " ", StringComparison.Ordinal);
            Assert.True(at >= 0);
            text = text.Substring(0, at) + "vertex " + moved + " " + text.Substring(at + ("vertex " + corner + " ").Length);
            Assert.False(ReadAscii(text, STLReader.Strategy.IdenticalVertexWeld).IsClosed());
            DMesh3 auto = ReadAscii(text);
            Assert.True(auto.IsClosed());
            Assert.Equal(8, auto.VertexCount);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(auto));
        }

        // a subclass that changes the float copy of the vertices before the build: the build uses its floats (as before)
        sealed class ScalingReader : STLReader
        {
            protected override void BuildMesh(STLSolid solid, IMeshBuilder builder)
            {
                for (int i = 0; i < solid.Vertices.Count; ++i) {
                    Vector3f v = solid.Vertices[i];
                    solid.Vertices[i] = new Vector3f(2 * v.x, 2 * v.y, 2 * v.z);
                }
                base.BuildMesh(solid, builder);
            }
        }

        [Fact]
        public void Ascii_SubclassThatChangesTheFloatVertices_IsBuiltFromThem()
        {
            DMesh3 sphere = Sphere(new Vector3d(1, 2, 3), 0.5, 8);
            var builder = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, new ScalingReader().Read(new StringReader(WriteAscii(sphere)), ReadOptions.Defaults, builder).code);
            DMesh3 read = builder.Meshes[0];
            Assert.Equal(sphere.VertexCount, read.VertexCount);
            Assert.True(read.IsClosed());
            var expected = new HashSet<Vector3d>(sphere.Vertices().Select(v => new Vector3d(2 * (float)v.x, 2 * (float)v.y, 2 * (float)v.z)));
            foreach (Vector3d p in read.Vertices())
                Assert.Contains(p, expected);
        }
    
        // ties of the binary value at some decimal count (k/2^j has exactly j decimals, the last a 5) and non-ties next to them
        static readonly (double v, int d, string text)[] Ties = {
            (0.125, 2, "0.12"), (-0.125, 2, "-0.12"), (0.375, 2, "0.38"), (-0.375, 2, "-0.38"), (2.5, 0, "2"), (3.5, 0, "4"),
            (0.5, 0, "0"), (-0.5, 0, "-0"), (1.5, 0, "2"), (12.5, 0, "12"), (5712042.5, 0, "5712042"), (5712043.5, 0, "5712044"),
            (1.0 / 2048, 10, "0.0004882812"), (3.0 / 2048, 10, "0.0014648438"), (1.0 / 512, 8, "0.00195312"),
            (1 + 1.0 / 65536, 15, "1.000015258789062"), (632117.25 + 1.0 / 65536, 15, "632117.250015258789062"),
            (632117.25 + 3.0 / 65536, 15, "632117.250045776367188"), (0.1, 1, "0.1"), (0.15, 1, "0.1"), (0.25, 1, "0.2"),
            (0.35, 1, "0.3"), (0.45, 1, "0.5"), (1.0 / 3, 5, "0.33333"), (-0.001, 2, "-0.00"), (-0.0, 2, "-0.00"),
            (0.1, 20, "0.10000000000000000555"), (632117.55, 15, "632117.550000000046566"), (1e20, 0, "100000000000000000000"),
        };

        static List<double> FixedFormatValues()
        {
            var values = new List<double> { 0, -0.0, 0.5, -0.5, 1.5, 2.5, 0.125, -0.125, 0.1, 632117.55, 5712043.5, 1e-20, -1e-20,
                double.Epsilon, -double.Epsilon, 1e20, 123456789012345678, double.MaxValue, 0.045, 9.995, 1.0 / 3 };
            var rnd = new Random(1803);
            for (int k = 0; k < 2000; ++k) {
                double v = (rnd.NextDouble() - 0.5) * Math.Pow(10, rnd.Next(-25, 25));
                values.Add(v);
                values.Add(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) & ~0xFFFFFL));   // few mantissa bits: ties at some count
                values.Add(Math.Round(v * 65536) / 65536);                                                 // on a 2^-16 grid: ties at 15 decimals
            }
            return values;
        }

        static bool OnNetFramework => System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework");

        // MeshIOUtil.FormatFixed computed exactly (the BigInteger path) gives the expected text of exact ties (to even) and of their
        // neighbours on every framework, and with 17 or more significant digits it reads back
        [Fact]
        public void FormatFixed_ExactPath_TiesToEven_AndReadsBack()
        {
            try {
                MeshIOUtil.ForceExactFixedFormat = true;
                foreach (var (v, d, text) in Ties)
                    Assert.True(text == MeshIOUtil.FormatFixed(v, d), $"{v:R} F{d}: {MeshIOUtil.FormatFixed(v, d)}, expected {text}");
                foreach (double v in FixedFormatValues())
                    foreach (int d in new[] { 0, 1, 2, 3, 7, 15, 17, 20 }) {
                        string exact = MeshIOUtil.FormatFixed(v, d);
                        if (v != 0 && Math.Floor(Math.Log10(Math.Abs(v))) + 1 + d >= 17)
                            Assert.True(MeshIOUtil.ParseDouble(exact) == v, $"{v:R} F{d}: {exact}");
                    }
            } finally {
                MeshIOUtil.ForceExactFixedFormat = false;
            }
        }

        // the two paths against each other: on .NET Core (the CI runtime) the probe passes, so FormatFixed is the platform's "F", and
        // the exact path equals it over the ties and the random values; on .NET Framework the probe fails ("F" keeps 15 digits)
        [Fact]
        public void FormatFixed_ExactPath_EqualsThePlatform_OnDotNetCore()
        {
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal(!OnNetFramework, MeshIOUtil.PlatformFixedFormatIsExact);
            if (OnNetFramework)
                return;
            foreach (var (v, d, text) in Ties)
                Assert.Equal(text, v.ToString("F" + d, ic));
            try {
                MeshIOUtil.ForceExactFixedFormat = true;
                foreach (double v in FixedFormatValues())
                    foreach (int d in new[] { 0, 1, 2, 3, 7, 10, 15, 17, 20 })
                        Assert.True(v.ToString("F" + d, ic) == MeshIOUtil.FormatFixed(v, d), $"{v:R} F{d}: platform {v.ToString("F" + d, ic)}, exact {MeshIOUtil.FormatFixed(v, d)}");
            } finally {
                MeshIOUtil.ForceExactFixedFormat = false;
            }
        }

        // the switch of the tests reaches FormatFixed (else the writers' "exact" comparisons would compare the platform with itself),
        // FormatFixed is FormatFixedExact on the forced path, and an absurd decimal count does not reach the exact path (10^count)
        [Fact]
        public void FormatFixed_ForcedPath_IsFormatFixedExact_AndLargeCountsUseThePlatform()
        {
            Assert.Equal(MeshIOUtil.PlatformFixedFormatIsExact, MeshIOUtil.UsesPlatformFixedFormat);
            try {
                MeshIOUtil.ForceExactFixedFormat = true;
                Assert.False(MeshIOUtil.UsesPlatformFixedFormat);
                foreach (var (v, d, text) in Ties)
                    Assert.Equal(MeshIOUtil.FormatFixedExact(v, d), MeshIOUtil.FormatFixed(v, d));
                var ic = System.Globalization.CultureInfo.InvariantCulture;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int big = MeshIOUtil.MaxExactFixedDecimals + 1;
                // (more decimals than the exact path takes: the platform's text on every framework; .NET Framework's "F" takes a count of
                // this size too, it does not throw, so the text is the platform's own there as well)
                Assert.Equal(1.5.ToString("F" + big, ic), MeshIOUtil.FormatFixed(1.5, big));
                if (OnNetFramework == false) {
                    // (on .NET Framework the platform's "F" keeps 15 significant digits, so there is nothing to compare the exact digits with)
                    Assert.Equal(double.Epsilon.ToString("F" + MeshIOUtil.MaxExactFixedDecimals, ic),
                        MeshIOUtil.FormatFixed(double.Epsilon, MeshIOUtil.MaxExactFixedDecimals));
                }
                Assert.StartsWith("0.000", MeshIOUtil.FormatFixed(double.Epsilon, MeshIOUtil.MaxExactFixedDecimals));
                Assert.True(sw.ElapsedMilliseconds < 2000, sw.ElapsedMilliseconds + " ms");
            } finally {
                MeshIOUtil.ForceExactFixedFormat = false;
            }
        }

        // the writer's ascii text with the exact path is the text of the platform path (byte for byte on .NET Core): the output does
        // not depend on the framework, and its round trip is the one the tests above check
        [Fact]
        public void Ascii_Writer_SameTextOnTheExactPath()
        {
            DMesh3 sphere = Sphere(new Vector3d(5000, -3000, 700), 0.01, 8);
            string platform = WriteAscii(sphere), exact;
            try {
                MeshIOUtil.ForceExactFixedFormat = true;
                exact = WriteAscii(sphere);
            } finally {
                MeshIOUtil.ForceExactFixedFormat = false;
            }
            if (MeshIOUtil.PlatformFixedFormatIsExact)
                Assert.Equal(platform, exact);
            DMesh3 read = ReadAscii(exact);
            Assert.True(read.IsClosed());
            AssertSameVertices(sphere, read);
        }
    }
}
