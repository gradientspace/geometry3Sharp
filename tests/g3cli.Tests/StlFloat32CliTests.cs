using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using g3;
using static g3cli.Tests.TestMeshes;

namespace g3cli.Tests
{
    /// <summary>
    /// Binary STL (the default output) stores float32: g3cli checks the rounding after the write (#1835), warns on a loss
    /// and fails if nothing survives. A double format keeps the mesh.
    /// </summary>
    public class StlFloat32CliTests : IClassFixture<TestMeshes>
    {
        readonly TestMeshes m;
        public StlFloat32CliTests(TestMeshes meshes) { m = meshes; }

        string WriteCube(string name, double edge, double offset)
        {
            DMesh3 cube = new TrivialBox3Generator() { Box = new Box3d(new Vector3d(offset, offset, offset), new Vector3d(edge / 2, edge / 2, edge / 2)) }.Generate().MakeDMesh();
            string path = m.Path_(name);
            using (var w = new StreamWriter(path)) {
                foreach (int vid in cube.VertexIndices()) {
                    Vector3d v = cube.GetVertex(vid);
                    w.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "v {0:R} {1:R} {2:R}", v.x, v.y, v.z));
                }
                foreach (int tid in cube.TriangleIndices()) {
                    Index3i t = cube.GetTriangle(tid);
                    w.WriteLine("f " + (t.a + 1) + " " + (t.b + 1) + " " + (t.c + 1));
                }
            }
            return path;
        }

        static JsonArray Warnings(JsonObject r) => r["warnings"].AsArray();

        [Fact]
        public void Convert_FarCube_WarnsAboutFloat32VolumeLoss()
        {
            // edge 0.1 at 2e5: float32 spacing there is 0.0156, the written cube has a different volume (-18 % in #1835)
            string input = WriteCube("far3.obj", 0.1, 2e5);
            string output = m.Path_("far3.stl");
            var (exit, r) = Run("convert", input, output, "--compact");
            Assert.Equal(0, exit);
            Assert.NotEmpty(Warnings(r));
            string w = S(Warnings(r)[0]);
            Assert.Contains("float32", w);
            Assert.Contains("volume", w);
            Assert.Contains("--binary=false", w);
        }

        [Fact]
        public void Convert_FarCube_AsciiOrDoubleFormat_HasNoWarning()
        {
            string input = WriteCube("far4.obj", 0.1, 2e5);
            foreach (string args in new[] { "far4a.stl --binary=false", "far4.ply", "far4.obj" }) {
                var parts = args.Split(' ');
                var (exit, r) = Run(new[] { "convert", input, m.Path_(parts[0]), "--compact" }.Concat(parts.Skip(1)).ToArray());
                Assert.Equal(0, exit);
                Assert.Empty(Warnings(r));
            }
        }

        [Fact]
        public void Convert_CubeFarAway_ThatCollapsesCompletely_FailsAndNamesTheLimit()
        {
            // edge 0.5 at 1e8: every triangle is degenerate after float32 (the file reads back empty, #1835)
            string input = WriteCube("far.obj", 0.5, 1e8);
            string output = m.Path_("far.stl");
            var (exit, r) = Run("convert", input, output, "--compact");
            Assert.Equal(1, exit);
            Assert.Equal("operation_failed", S(r["code"]));
            Assert.Contains("float32", S(r["message"]));
            Assert.Contains("collapse", S(r["message"]));
        }

        [Fact]
        public void Convert_NormalPart_HasNoWarning()
        {
            var (exit, r) = Run("convert", m.Cube, m.Path_("cube_ok.stl"), "--compact");
            Assert.Equal(0, exit);
            Assert.Empty(Warnings(r));
        }

        [Fact]
        public void Tpms_FarOrigin_ReportsExactlyTheTrianglesTheFileLoses()
        {
            // the reported count is what the reader drops: written minus read back
            string output = m.Path_("tp.stl");
            var (exit, r) = Run("tpms", output, "--box-max", "2,2,2", "--divisions", "12", "--origin", "1000000,1000000,1000000", "--compact");
            Assert.Equal(0, exit);
            int written = I(r["mesh"]["triangles"]);
            var (e2, back) = Run("measure", output, "--compact");
            Assert.Equal(0, e2);
            int lost = written - I(back["mesh"]["triangles"]);
            Assert.True(lost > 0);
            Assert.Contains($"{lost} of {written} triangles collapse", S(Warnings(r)[0]));
        }
    }
}
