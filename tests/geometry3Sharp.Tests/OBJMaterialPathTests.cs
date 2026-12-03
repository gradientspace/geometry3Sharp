using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1884: an `mtllib` name that is rooted or leaves the directory of the OBJ file (../) must not make OBJReader open that
    /// file, as for the buffers of a glTF file; a material file inside the directory, also in a subfolder, is still read, and
    /// a warning about a material file carries only a short, printable piece of its content.
    /// </summary>
    public class OBJMaterialPathTests
    {
        const string Secret = "SECRETWORDOFANOTHERFILE";
        const string Body = "v 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl red\nf 1 2 3\n";

        sealed class Tree : IDisposable
        {
            public string Root = MeshFormatTestUtil.TempDir();
            public string Model { get { return Path.Combine(Root, "model"); } }
            public Tree()
            {
                Directory.CreateDirectory(Path.Combine(Model, "sub"));
                Directory.CreateDirectory(Path.Combine(Root, "other"));
                File.WriteAllText(Path.Combine(Root, "other", "secret.mtl"), Secret + " a b\nnewmtl red\nKd 1 0 0\n");
                File.WriteAllText(Path.Combine(Model, "red.mtl"), "newmtl red\nKd 1 0 0\n");
                File.WriteAllText(Path.Combine(Model, "sub", "red.mtl"), "newmtl red\nKd 0 1 0\n");
                // (a name that only starts like the directory: root/model2 must not count as inside root/model)
                Directory.CreateDirectory(Path.Combine(Root, "model2"));
                File.WriteAllText(Path.Combine(Root, "model2", "secret.mtl"), Secret + " a b\nnewmtl red\n");
            }
            public void Dispose() { Directory.Delete(Root, true); }
        }

        static List<string> Read(Tree tree, string mtllib, out IOReadResult result)
        {
            var warnings = new List<string>();
            var reader = new OBJReader();
            reader.MTLFileSearchPaths.Add(tree.Model);
            reader.warningEvent += (m, o) => warnings.Add(m);
            ReadOptions options = ReadOptions.Defaults;
            options.ReadMaterials = true;
            result = reader.Read(new StringReader("mtllib " + mtllib + "\n" + Body), options, new DMesh3Builder());
            return warnings;
        }

        static void AssertRefused(string mtllib)
        {
            using (var tree = new Tree()) {
                string name = mtllib.Replace("{root}", tree.Root);
                List<string> warnings = Read(tree, name, out IOReadResult r);
                Assert.Equal(IOCode.Ok, r.code);                              // (the mesh is read, the material file is not)
                Assert.DoesNotContain(warnings, w => w.Contains(Secret));    // not parsed: no unknown-command warning with its content
                Assert.DoesNotContain(warnings, w => w.Contains("a b"));
            }
        }

        [Theory]
        [InlineData("../other/secret.mtl")]
        [InlineData("sub/../../other/secret.mtl")]
        [InlineData("../model2/secret.mtl")]
        [InlineData("{root}/other/secret.mtl")]
        [InlineData("..\\other\\secret.mtl")]
        public void OutsideTheDirectory_IsNotRead(string mtllib)
        {
            AssertRefused(mtllib);
        }

        [Theory]
        [InlineData("../other/secret.mtl")]
        [InlineData("{root}/other/secret.mtl")]
        [InlineData("../model2/secret.mtl")]
        public void OutsideTheDirectory_GivesAWarningThatSaysSo(string mtllib)
        {
            using (var tree = new Tree()) {
                List<string> warnings = Read(tree, mtllib.Replace("{root}", tree.Root), out IOReadResult r);
                Assert.Contains(warnings, w => w.Contains("is not read"));
                Assert.Contains(warnings, w => w.Contains("unknown material red"));      // nothing was loaded
            }
        }

        [Theory]
        [InlineData("red.mtl")]
        [InlineData("sub/red.mtl")]
        [InlineData("./red.mtl")]
        [InlineData("sub/../red.mtl")]
        public void InsideTheDirectory_IsStillRead(string mtllib)
        {
            using (var tree = new Tree()) {
                List<string> warnings = Read(tree, mtllib, out IOReadResult r);
                Assert.Equal(IOCode.Ok, r.code);
                Assert.DoesNotContain(warnings, w => w.Contains("is not read"));
                Assert.DoesNotContain(warnings, w => w.Contains("unknown material"));    // the material was found
            }
        }

        [Fact]
        public void ThroughStandardMeshReader_ByFileName_RefusesAndReads()
        {
            using (var tree = new Tree()) {
                foreach (string mtllib in new[] { "../other/secret.mtl", "sub/red.mtl" }) {
                    string path = Path.Combine(tree.Model, "a.obj");
                    File.WriteAllText(path, "mtllib " + mtllib + "\n" + Body);
                    var warnings = new List<string>();
                    var reader = new StandardMeshReader() { MeshBuilder = new DMesh3Builder() };
                    reader.warningEvent += (m, o) => warnings.Add(m);
                    ReadOptions options = ReadOptions.Defaults;
                    options.ReadMaterials = true;
                    Assert.Equal(IOCode.Ok, reader.Read(path, options).code);
                    Assert.DoesNotContain(warnings, w => w.Contains(Secret));
                    Assert.Equal(mtllib.StartsWith(".."), warnings.Any(w => w.Contains("is not read")));
                }
            }
        }

        [Fact]
        public void WarningsAboutAMaterialFile_AreShortAndPrintable()
        {
            using (var tree = new Tree()) {
                string longWord = new string('Q', 300);
                File.WriteAllText(Path.Combine(tree.Model, "odd.mtl"),
                    longWord + " x\nnewmtl red\nKd " + "\u0001\u0007bad" + new string('9', 300) + " 0 0\nbump\u0001\u001b[31m 1\n");
                List<string> warnings = Read(tree, "odd.mtl", out IOReadResult r);
                Assert.Equal(IOCode.Ok, r.code);
                Assert.Contains(warnings, w => w.StartsWith("unknown material command"));
                foreach (string w in warnings) {
                    Assert.True(w.Length < 400, w.Length + ": " + w);
                    Assert.DoesNotContain(longWord, w);
                    Assert.True(w.All(c => c >= 0x20 && c < 0x7F), "a warning with a control character: " + w);
                }
            }
        }
    }
}

namespace geometry3Sharp.Tests
{
    [CollectionDefinition("OBJMaterialCwd", DisableParallelization = true)]
    public class OBJMaterialCwdCollection { }

    /// <summary>
    /// Reading by a bare relative file name (the directory of "a.obj" is ""): its materials are read, and the warnings name the
    /// material file as written in the OBJ, not by its path on this machine. Changes the working directory: not run in
    /// parallel with other tests.
    /// </summary>
    [Collection("OBJMaterialCwd")]
    public class OBJMaterialRelativeNameTests
    {
        [Fact]
        public void BareRelativeFileName_StillReadsItsMaterials_AndWarningsKeepTheHostPathOut()
        {
            string dir = MeshFormatTestUtil.TempDir();
            string saved = Environment.CurrentDirectory;
            try {
                Directory.CreateDirectory(Path.Combine(dir, "sub"));
                File.WriteAllText(Path.Combine(dir, "red.mtl"), "newmtl red\nKd 1 0 0\n");
                File.WriteAllText(Path.Combine(dir, "sub", "bad.mtl"), "newmtl blue\nKd 1,5 0 0\n");
                File.WriteAllText(Path.Combine(dir, "a.obj"), "mtllib red.mtl\nmtllib sub/bad.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl red\nf 1 2 3\n");
                Environment.CurrentDirectory = dir;
                var warnings = new List<string>();
                var builder = new DMesh3Builder();
                var reader = new StandardMeshReader() { MeshBuilder = builder };
                reader.warningEvent += (m, o) => warnings.Add(m);
                ReadOptions options = ReadOptions.Defaults;
                options.ReadMaterials = true;
                Assert.Equal(IOCode.Ok, reader.Read("a.obj", options).code);
                Assert.Single(builder.Materials);                                            // red was found
                Assert.DoesNotContain(warnings, w => w.Contains("is not read") || w.Contains("unknown material"));
                Assert.Contains(warnings, w => w.Contains("error parsing material file sub/bad.mtl"));   // the name as written
                Assert.DoesNotContain(warnings, w => w.Contains(dir) || w.Contains(Path.GetFileName(dir)));
            } finally {
                Environment.CurrentDirectory = saved;
                Directory.Delete(dir, true);
            }
        }
    }
}
