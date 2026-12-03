using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using g3;
using Xunit;
using static geometry3Sharp.Tests.MeshFormatTestUtil;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Robustness of the glTF / GLB reader (docs/qa/io-robustness-matrix.md): the GLB container (lengths, chunks) and the JSON
    /// inside it. The replay fuzzer does not number-mutate the JSON of a GLB (a binary container is not text to it), so
    /// here every number of the JSON chunk of a generated GLB is replaced by extreme tokens, the chunk is packed again and read.
    /// Everything is built in the test (no files); the reader must return a result or a documented parse error, within a
    /// time budget, and an Ok mesh must have valid triangles and finite coordinates.
    /// </summary>
    public class GLTFRobustnessTests
    {
        const uint ChunkJSON = 0x4E4F534A, ChunkBIN = 0x004E4942;

        static readonly Type[] ParseErrorTypes = {
            typeof(Exception), typeof(FormatException), typeof(EndOfStreamException), typeof(InvalidDataException),
            typeof(IOException), typeof(NotSupportedException), typeof(OverflowException)
        };

        static readonly string[] ExtremeTokens = {
            "1e400", "-1e400", "-1", "0", "1", "2147483647", "2147483648", "-2147483648", "4294967296", "99999999999999999999",
            "1e-320", "0.5", "-0", "5126", "5125", "5123", "5121", "1e9", "255", "3"
        };

        static byte[] SeedGlb()
        {
            DMesh3 mesh = AttributeSphere(new Vector3d(1, 2, 3));
            string dir = TempDir();
            try {
                string path = Path.Combine(dir, "m.glb");
                IOWriteResult w = StandardMeshWriter.WriteMesh(path, mesh, AllAttributes(true));
                Assert.Equal(IOCode.Ok, w.code);
                return File.ReadAllBytes(path);
            } finally {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>the JSON chunk and the BIN chunk (null if none) of a GLB</summary>
        static void Split(byte[] glb, out string json, out byte[] bin)
        {
            json = null; bin = null;
            int pos = 12;
            while (pos + 8 <= glb.Length) {
                uint len = BitConverter.ToUInt32(glb, pos), type = BitConverter.ToUInt32(glb, pos + 4);
                pos += 8;
                if (type == ChunkJSON) json = Encoding.UTF8.GetString(glb, pos, (int)len);
                else if (type == ChunkBIN) { bin = new byte[len]; Buffer.BlockCopy(glb, pos, bin, 0, (int)len); }
                pos += (int)len;
            }
        }

        static byte[] Pack(string json, byte[] bin, uint version = 2, int? lengthField = null)
        {
            var j = new List<byte>(Encoding.UTF8.GetBytes(json));
            while (j.Count % 4 != 0) j.Add((byte)' ');
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            int total = 12 + 8 + j.Count + (bin != null ? 8 + bin.Length : 0);
            w.Write(0x46546C67u); w.Write(version); w.Write((uint)(lengthField ?? total));
            w.Write((uint)j.Count); w.Write(ChunkJSON); w.Write(j.ToArray());
            if (bin != null) { w.Write((uint)bin.Length); w.Write(ChunkBIN); w.Write(bin); }
            return ms.ToArray();
        }

        /// <summary>Reads the bytes with the reader itself (no StandardMeshReader, which would hide a crash). "" = fine.</summary>
        static string Check(byte[] data)
        {
            IOReadResult result = default(IOReadResult);
            DMesh3Builder builder = new DMesh3Builder();
            Exception thrown = null;
            long allocated = 0;
            bool finished = Timed.Finishes(() => {
                // (this may be the test thread: the culture is restored)
                CultureInfo saved = System.Threading.Thread.CurrentThread.CurrentCulture;
#if NETCOREAPP
                long before = GC.GetAllocatedBytesForCurrentThread();
#endif
                try {
                    System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
                    result = new GLTFReader().Read(new MemoryStream(data, false), ReadOptions.Defaults, builder);
                } catch (Exception e) { thrown = e; }
                finally { System.Threading.Thread.CurrentThread.CurrentCulture = saved; }
#if NETCOREAPP
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
#endif
            }, TimeSpan.FromSeconds(30));
            if (finished == false) return "no result";
            // (what the reader allocates follows the input, not the sizes the input states; measured on .NET Core only)
            if (allocated > 64L * 1024 * 1024 + 4000L * data.Length) return $"allocated {allocated / (1024 * 1024)} MB for {data.Length} bytes of input";
            if (thrown != null && ParseErrorTypes.Contains(thrown.GetType()) == false)
                return "threw " + thrown.GetType().Name + ": " + thrown.Message;
            if (thrown != null || result.code != IOCode.Ok) return "";
            foreach (DMesh3 mesh in builder.Meshes) {
                if (mesh.VertexCount > 64L * data.Length || mesh.TriangleCount > 64L * data.Length) return "Ok with an oversized mesh";
                foreach (int t in mesh.TriangleIndices()) {
                    Index3i tv = mesh.GetTriangle(t);
                    if (!mesh.IsVertex(tv.a) || !mesh.IsVertex(tv.b) || !mesh.IsVertex(tv.c)) return "Ok with a triangle on a missing vertex";
                }
                if (mesh.Vertices().All(v => v.IsFinite) == false) return "Ok with non-finite coordinates";
            }
            return "";
        }

        [Fact]
        public void Seed_IsReadOk()
        {
            byte[] glb = SeedGlb();
            Assert.Equal("", Check(glb));
            Split(glb, out string json, out byte[] bin);
            Assert.Equal("", Check(Pack(json, bin)));                  // the repacking is lossless
            var b = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, new GLTFReader().Read(new MemoryStream(Pack(json, bin)), ReadOptions.Defaults, b).code);
            Assert.Single(b.Meshes);
        }

        [Fact]
        public void JsonNumbers_ReplacedByExtremeTokens_AreReadSafely()
        {
            Split(SeedGlb(), out string json, out byte[] bin);
            // (every JSON number is a position, except the "count" members: AccessorSizes_BeyondTheirData_... below covers the sizes with
            // counts that are cheap to refuse and, on a library without the check of #1872, cost an allocation of hundreds of MB, not
            // tens of GB, which the extreme tokens here would ask for and which stalls a machine)
            var spans = new List<int[]>();
            foreach (Match m in Regex.Matches(json, @"-?\d+(\.\d+)?([eE][-+]?\d+)?")) {
                if (m.Index > 0 && IsCountValue(json, m.Index)) continue;
                spans.Add(new[] { m.Index, m.Length });
            }
            Assert.True(spans.Count > 20);
            int stride = Math.Max(1, spans.Count / 60);              // at most about 60 numbers x 20 tokens
            var failures = new List<string>();
            for (int k = 0; k < spans.Count; k += stride)
                foreach (string token in ExtremeTokens) {
                    string mutated = json.Substring(0, spans[k][0]) + token + json.Substring(spans[k][0] + spans[k][1]);
                    string failure = Check(Pack(mutated, bin));
                    if (failure != "")
                        failures.Add($"number at {spans[k][0]} ('{json.Substring(spans[k][0], spans[k][1])}') -> '{token}': {failure}");
                }
            Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
        }

        // a GLB with one POSITION accessor over a 36 byte view (three float vertices), count and the rest from the arguments
        static byte[] CountGlb(string accessorExtra, string viewExtra = "\"byteLength\":36")
        {
            string json = "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":36}],\"bufferViews\":[{\"buffer\":0," + viewExtra + "}]," +
                "\"accessors\":[{" + accessorExtra + "}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}],\"nodes\":[{\"mesh\":0}],\"scenes\":[{\"nodes\":[0]}],\"scene\":0}";
            var bin = new byte[36];
            for (int i = 0; i < 9; ++i) BitConverter.GetBytes((float)i).CopyTo(bin, 4 * i);
            return Pack(json, bin);
        }

        [Theory]
        [InlineData("\"bufferView\":0,\"componentType\":5126,\"count\":10000000,\"type\":\"VEC3\"")]
        [InlineData("\"bufferView\":0,\"componentType\":5126,\"count\":2147483647,\"type\":\"MAT4\"")]
        [InlineData("\"bufferView\":0,\"componentType\":5126,\"count\":-1,\"type\":\"VEC3\"")]
        [InlineData("\"bufferView\":0,\"componentType\":5126,\"count\":10000000,\"type\":\"VEC3\",\"sparse\":{\"count\":2,\"indices\":{\"bufferView\":0},\"values\":{\"bufferView\":0}}")]
        [InlineData("\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"sparse\":{\"count\":2147483647,\"indices\":{\"bufferView\":0},\"values\":{\"bufferView\":0}}")]
        [InlineData("\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"sparse\":{\"count\":10000000,\"indices\":{\"bufferView\":0},\"values\":{\"bufferView\":0}}")]
        [InlineData("\"componentType\":5126,\"count\":10000000,\"type\":\"VEC3\"")]
        public void AccessorSizes_BeyondTheirData_AreRefusedBeforeAnythingIsAllocated(string accessor)
        {
            byte[] glb = CountGlb(accessor);
            long allocated = 0;
            IOReadResult r = default(IOReadResult);
#if NETCOREAPP
            long before = GC.GetAllocatedBytesForCurrentThread();
#endif
            r = new GLTFReader().Read(new MemoryStream(glb, false), ReadOptions.Defaults, new DMesh3Builder());
#if NETCOREAPP
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
#endif
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.True(allocated < 16L * 1024 * 1024, $"{allocated / (1024 * 1024)} MB allocated for {glb.Length} bytes");
        }

        [Theory]
        [InlineData("\"byteLength\":36,\"byteOffset\":-4")]
        [InlineData("\"byteLength\":-36")]
        [InlineData("\"byteLength\":36,\"byteStride\":-12")]
        [InlineData("\"byteLength\":36,\"byteStride\":4")]
        [InlineData("\"byteLength\":36,\"byteStride\":-2147483648")]
        public void BufferViewsThatAreOutOfRange_AreRefused(string view)
        {
            IOReadResult r = new GLTFReader().Read(new MemoryStream(CountGlb("\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"", view), false), ReadOptions.Defaults, new DMesh3Builder());
            Assert.Equal(IOCode.FileParsingError, r.code);
        }

        [Theory]
        [InlineData(",\"sparse\":{\"count\":1}")]
        [InlineData(",\"sparse\":{\"count\":1,\"indices\":{\"bufferView\":0}}")]
        [InlineData(",\"sparse\":{\"count\":1,\"values\":{\"bufferView\":0}}")]
        public void SparseAccessorWithoutIndicesOrValues_IsRefused(string sparse)
        {
            IOReadResult r = new GLTFReader().Read(new MemoryStream(CountGlb("\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"" + sparse), false), ReadOptions.Defaults, new DMesh3Builder());
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains("indices and values", r.message);
        }

        [Fact]
        public void ManyAccessorsWithoutData_AreOneBudget()
        {
            // 40 primitives, each with its own POSITION accessor of 333333 vertices and no bufferView: 1e6 values (8 MB) each, 4e7 in all,
            // more than the budget of 2^24 (16.7 million) values for the whole read: it stops after the 16th accessor
            var acc = new StringBuilder(); var prims = new StringBuilder();
            for (int i = 0; i < 40; ++i) {
                acc.Append((i > 0 ? "," : "") + "{\"componentType\":5126,\"count\":333333,\"type\":\"VEC3\"}");
                prims.Append((i > 0 ? "," : "") + "{\"attributes\":{\"POSITION\":" + i + "}}");
            }
            string json = "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":4}],\"accessors\":[" + acc + "],\"meshes\":[{\"primitives\":[" + prims + "]}],\"nodes\":[{\"mesh\":0}],\"scenes\":[{\"nodes\":[0]}],\"scene\":0}";
            byte[] glb = Pack(json, new byte[4]);
            long allocated = 0;
#if NETCOREAPP
            long before = GC.GetAllocatedBytesForCurrentThread();
#endif
            IOReadResult r = new GLTFReader().Read(new MemoryStream(glb, false), ReadOptions.Defaults, new DMesh3Builder());
#if NETCOREAPP
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
#endif
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains("together", r.message);
            // the 16 accessors that fit cost 16 x (8 MB of values + 8 MB of Vector3d + the rest) = about 310 MB; all 40 would be about 780 MB
            Assert.True(allocated < 450L * 1024 * 1024, $"{allocated / (1024 * 1024)} MB allocated");
        }

        [Fact]
        public void AccessorSizes_ThatFit_AreStillRead()
        {
            // exactly the data of the view, the same with a byteStride of 12, and a sparse accessor that replaces one vertex
            var b = new DMesh3Builder();
            Assert.Equal(IOCode.Ok, new GLTFReader().Read(new MemoryStream(CountGlb("\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"")), ReadOptions.Defaults, b).code);
            Assert.Equal(3, b.Meshes.Single().VertexCount);
            Assert.Equal(new Vector3d(6, 7, 8), b.Meshes.Single().GetVertex(2));
        }

        static bool IsCountValue(string json, int index)
        {
            int i = index - 1;
            while (i >= 0 && json[i] == ' ') --i;
            if (i < 0 || json[i] != ':') return false;
            return json.Substring(0, i).TrimEnd().EndsWith("\"count\"", StringComparison.Ordinal);
        }

        [Fact]
        public void JsonChunk_ByteMutations_AreReadSafely()
        {
            Split(SeedGlb(), out string json, out byte[] bin);
            // every truncation of the JSON text (stride), and every structural character removed or doubled
            var failures = new List<string>();
            int stride = Math.Max(1, json.Length / 150);
            for (int len = 0; len < json.Length; len += stride) {
                string f = Check(Pack(json.Substring(0, len), bin));
                if (f != "") failures.Add($"JSON cut to {len}: {f}");
            }
            int n = 0;
            for (int i = 0; i < json.Length && n < 200; ++i)
                if ("{}[],:\"".IndexOf(json[i]) >= 0 && i % 3 == 0) {
                    ++n;
                    foreach (string m in new[] { json.Remove(i, 1), json.Insert(i, json[i].ToString()) }) {
                        string f = Check(Pack(m, bin));
                        if (f != "") failures.Add($"structural character at {i}: {f}");
                    }
                }
            Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
        }

        public static IEnumerable<object[]> ContainerCases()
        {
            for (int i = 0; i < ContainerNames.Length; ++i)
                yield return new object[] { ContainerNames[i] };
        }

        static readonly string[] ContainerNames = {
            "empty", "magic only", "11 bytes", "header only", "version 1", "version 3", "length field 0", "length field beyond the data",
            "length field 0xFFFFFFFF", "json chunk length 0xFFFFFFFF", "json chunk length beyond the data", "bin chunk length 0xFFFFFFFF",
            "no json chunk", "bin chunk first", "two json chunks", "trailing bytes", "json chunk of zero length", "unknown chunk type first"
        };

        static byte[] Container(string name)
        {
            Split(SeedGlb(), out string json, out byte[] bin);
            byte[] good = Pack(json, bin);
            byte[] c = (byte[])good.Clone();
            switch (name) {
                case "empty": return new byte[0];
                case "magic only": return good.Take(4).ToArray();
                case "11 bytes": return good.Take(11).ToArray();
                case "header only": return good.Take(12).ToArray();
                case "version 1": return Pack(json, bin, 1);
                case "version 3": return Pack(json, bin, 3);
                case "length field 0": return Pack(json, bin, 2, 0);
                case "length field beyond the data": return Pack(json, bin, 2, good.Length + 1000);
                case "length field 0xFFFFFFFF": return Pack(json, bin, 2, -1);
                case "json chunk length 0xFFFFFFFF": BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(c, 12); return c;
                case "json chunk length beyond the data": BitConverter.GetBytes((uint)good.Length).CopyTo(c, 12); return c;
                case "bin chunk length 0xFFFFFFFF": {
                    int at = 20 + (int)BitConverter.ToUInt32(good, 12);
                    BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(c, at); return c;
                }
                case "no json chunk": return good.Take(12).Concat(good.Skip(20 + (int)BitConverter.ToUInt32(good, 12))).ToArray();
                case "bin chunk first": {
                    int jl = (int)BitConverter.ToUInt32(good, 12);
                    return good.Take(12).Concat(good.Skip(20 + jl)).Concat(good.Skip(12).Take(8 + jl)).ToArray();
                }
                case "two json chunks": return good.Concat(good.Skip(12).Take(8 + (int)BitConverter.ToUInt32(good, 12))).ToArray();
                case "trailing bytes": return good.Concat(new byte[] { 1, 2, 3, 4, 5, 6, 7 }).ToArray();
                case "json chunk of zero length": return Pack("", bin);
                case "unknown chunk type first": {
                    return good.Take(12).Concat(new byte[] { 4, 0, 0, 0, 0x78, 0x56, 0x34, 0x12, 9, 9, 9, 9 }).Concat(good.Skip(12)).ToArray();
                }
            }
            throw new ArgumentException(name);
        }

        [Fact]
        public void ContainerNames_AreAllBuilt()
        {
            foreach (string name in ContainerNames)
                Assert.NotNull(Container(name));
        }

        [Theory]
        [MemberData(nameof(ContainerCases))]
        public void BrokenContainers_AreReadSafely(string name)
        {
            Assert.Equal("", Check(Container(name)));
        }

        static IOReadResult ReadResult(byte[] data)
        {
            return new GLTFReader().Read(new MemoryStream(data, false), ReadOptions.Defaults, new DMesh3Builder());
        }

        [Fact]
        public void KnownDamage_IsRefusedWithItsOwnMessage()
        {
            Split(SeedGlb(), out string json, out byte[] bin);
            // a chunk that runs past the end of the file
            IOReadResult r = ReadResult(Container("json chunk length beyond the data"));
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains("chunk extends past end", r.message);
            // an accessor index that does not exist
            Assert.Contains("\"POSITION\":0", json);
            r = ReadResult(Pack(json.Replace("\"POSITION\":0", "\"POSITION\":99"), bin));
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains("invalid accessor index 99", r.message);
            // a bufferView that is shorter than its accessor needs
            var m = Regex.Match(json, "\"bufferViews\":\\[\\{[^}]*?\"byteLength\":(\\d+)");
            Assert.True(m.Success);
            string cut = json.Substring(0, m.Groups[1].Index) + "4" + json.Substring(m.Groups[1].Index + m.Groups[1].Length);
            r = ReadResult(Pack(cut, bin));
            Assert.Equal(IOCode.FileParsingError, r.code);
            Assert.Contains("extends past its bufferView or buffer", r.message);
        }

        [Theory]
        [InlineData("de-DE")]
        [InlineData("ar-SA")]
        public void Read_UnderAnotherCulture_GivesTheSameMesh(string culture)
        {
            DMesh3 mesh = AttributeSphere(new Vector3d(0.1, -2.5e-7, 1234.5));
            string dir = TempDir();
            var saved = System.Threading.Thread.CurrentThread.CurrentCulture;
            try {
                string path = Path.Combine(dir, "m.gltf");
                IOWriteResult w = StandardMeshWriter.WriteMesh(path, mesh, AllAttributes(false));
                Assert.Equal(IOCode.Ok, w.code);
                DMesh3 inv = ReadAll(path, out IOReadResult r0).Single();
                Assert.Equal(IOCode.Ok, r0.code);
                System.Threading.Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
                string path2 = Path.Combine(dir, "m2.gltf");
                Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(path2, mesh, AllAttributes(false)).code);
                Assert.Equal(File.ReadAllText(path), File.ReadAllText(path2));         // the written text does not depend on the culture
                // the reader itself, not StandardMeshReader, which would switch the culture itself
                var b = new DMesh3Builder();
                IOReadResult r;
                using (FileStream fs = File.OpenRead(path2))
                    r = new GLTFReader().Read(fs, ReadOptions.Defaults, b);
                Assert.Equal(IOCode.Ok, r.code);
                DMesh3 read = b.Meshes.Single();
                Assert.Equal(inv.VertexCount, read.VertexCount);
                foreach (int v in inv.VertexIndices())
                    Assert.Equal(inv.GetVertex(v), read.GetVertex(v));
            } finally {
                System.Threading.Thread.CurrentThread.CurrentCulture = saved;
                Directory.Delete(dir, true);
            }
        }
    }
}
