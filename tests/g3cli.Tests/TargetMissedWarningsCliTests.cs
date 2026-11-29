using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using g3;
using static g3cli.Tests.TestMeshes;

namespace g3cli.Tests
{
    /// <summary> simplify, tetmesh, mesh2d and cell_volumes say in warnings when the result misses the target they measured (#1836). </summary>
    public class TargetMissedWarningsCliTests : IClassFixture<TestMeshes>
    {
        readonly TestMeshes m;
        public TargetMissedWarningsCliTests(TestMeshes meshes) { m = meshes; }

        static string[] Warn(JsonObject r) => r["warnings"].AsArray().Select(w => S(w)).ToArray();

        static void AppendBox(DMesh3 mesh, double half, bool inside)
        {
            DMesh3 box = new TrivialBox3Generator() { Box = new Box3d(Vector3d.Zero, new Vector3d(half, half, half)) }.Generate().MakeDMesh();
            if (inside) box.ReverseOrientation();
            new MeshEditor(mesh).AppendMesh(box);
        }

        [Fact]
        public void Simplify_HollowCubeToSixTriangles_WarnsThatTheResultIsNotClean()
        {
            var hollow = new DMesh3();
            AppendBox(hollow, 1.0, false);
            AppendBox(hollow, 0.95, true);
            string input = m.Path_("hollow.obj");
            Assert.Equal(IOCode.Ok, StandardMeshWriter.WriteMesh(input, hollow, WriteOptions.Defaults).code);
            var (exit, r) = Run("simplify", input, m.Path_("hollow_s.obj"), "--triangles", "6", "--compact");
            Assert.Equal(0, exit);
            Assert.False(B(r["mesh"]["clean"]));
            Assert.Contains(Warn(r), w => w.Contains("simplified mesh is not clean"));
        }

        [Fact]
        public void Simplify_ReachableTarget_HasNoWarning()
        {
            var (exit, r) = Run("simplify", m.Sphere, m.Path_("sph_s.obj"), "--triangles", "300", "--compact");
            Assert.Equal(0, exit);
            Assert.Empty(Warn(r));
        }

        [Fact]
        public void TetMesh_TargetsNotMet_AreWarnedAbout_AndMetOnesAreNot()
        {
            var (exit, r) = Run("tetmesh", m.Sphere, m.Path_("sph_t.mesh"), "--min-dihedral", "20", "--relative-alpha", "10", "--compact");
            Assert.Equal(0, exit);
            Assert.False(B(r["targets"]["met"]));
            Assert.Contains(Warn(r), w => w.StartsWith("the quality targets are not met"));

            var (e2, ok) = Run("tetmesh", m.Cube, m.Path_("cube_t.mesh"), "--min-dihedral", "1", "--max-radius-edge", "100", "--relative-alpha", "10", "--compact");
            Assert.Equal(0, e2);
            Assert.True(B(ok["targets"]["met"]));
            Assert.DoesNotContain(Warn(ok), w => w.StartsWith("the quality targets"));
        }

        [Fact]
        public void Mesh2d_InputAngleBelowMinAngle_WarnsAboutBadTriangles()
        {
            string wedge = m.Path_("wedge.json");
            File.WriteAllText(wedge, "{\"points\":[[0,0],[10,0],[9.8481,1.7365]],\"rings\":[[0,1,2]]}");
            var (exit, r) = Run("mesh2d", wedge, m.Path_("wedge.off"), "--min-angle", "30", "--compact");
            Assert.Equal(0, exit);
            Assert.True(I(r["bad_triangles"]) > 0);
            Assert.Contains(Warn(r), w => w.Contains("miss the quality bounds"));
        }

        static DMesh3 Plane(double x0, double z)
        {
            var mesh = new DMesh3();
            for (int j = 0; j < 3; ++j) for (int i = 0; i < 3; ++i) mesh.AppendVertex(new Vector3d(x0 + 5 * i, 5 * j, z));
            for (int j = 0; j < 2; ++j)
                for (int i = 0; i < 2; ++i) {
                    int v = j * 3 + i;
                    mesh.AppendTriangle(v, v + 1, v + 4); mesh.AppendTriangle(v, v + 4, v + 3);
                }
            return mesh;
        }

        [Fact]
        public void CellVolumes_SurfacesWithoutOverlap_WarnsAndOverlappingOnesDoNot()
        {
            string a = m.Path_("cvw_a.obj"), b = m.Path_("cvw_b.obj"), c = m.Path_("cvw_c.obj");
            StandardMeshWriter.WriteMesh(a, Plane(0, 0), WriteOptions.Defaults);
            StandardMeshWriter.WriteMesh(b, Plane(20, 1), WriteOptions.Defaults);
            StandardMeshWriter.WriteMesh(c, Plane(0, 1), WriteOptions.Defaults);
            var (exit, r) = Run("cell_volumes", a, b, "--cell-size", "5", "--compact");
            Assert.Equal(0, exit);
            Assert.Equal(0, I(r["cells_with_overlap"]));
            Assert.Contains(Warn(r), w => w.Contains("no overlap in XY"));
            var (e2, ok) = Run("cell_volumes", a, c, "--cell-size", "5", "--compact");
            Assert.Equal(0, e2);
            Assert.Empty(Warn(ok));
        }
    }
}
