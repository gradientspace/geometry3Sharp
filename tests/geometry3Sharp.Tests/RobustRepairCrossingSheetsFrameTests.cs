using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2010: the unit box with two crossing open sheets through its top. The volume check read the input's solid as the generalized winding
    /// number above 0.5, and the two flat sheets, oriented alike, read as a solid in the wedge between them (IoU 0.94 of the box against it,
    /// in every frame). The exact resolve's box was refused and the solidify grid, which depends on the frame, was taken: 3344 triangles in
    /// the identity frame, 4130 rotated. The reference now leaves out flat open components (MeshRobustRepair.WithoutFlatSheets), as the
    /// resolve drops their capped pseudo-solids. Only members of the base library are used here (the new-tests-on-base check runs them on
    /// the base); the reference itself is tested in RobustRepairFlatSheetReferenceTests.
    /// </summary>
    public class RobustRepairCrossingSheetsFrameTests
    {
        static DMesh3 UnitBox() => new TrivialBox3Generator() { Box = new Box3d(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)) }.Generate().MakeDMesh();

        // an n x n grid of quads over (u, v) in [0, 1]^2
        internal static DMesh3 Sheet(Func<double, double, Vector3d> f, int n)
        {
            var m = new DMesh3();
            for (int i = 0; i <= n; ++i)
                for (int j = 0; j <= n; ++j)
                    m.AppendVertex(f((double)i / n, (double)j / n));
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    int a = i * (n + 1) + j, b = a + n + 1;
                    m.AppendTriangle(a, b, b + 1);
                    m.AppendTriangle(a, b + 1, a + 1);
                }
            return m;
        }

        // the issue's scene: MeshRobustRepairLostOutsideTests' sheet x = 0.5, y 0.25 .. 0.75, z 0.25 .. 1.75 (12 x 12 quads), and the same
        // sheet turned by 90 degrees about the vertical axis through (0.5, 0.5): they cross along x = y = 0.5
        internal static DMesh3 BoxWithTwoCrossingSheets()
        {
            DMesh3 m = UnitBox();
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.25 + 1.5 * v), 12));
            MeshEditor.Append(m, Sheet((u, v) => new Vector3d(0.75 - 0.5 * u, 0.5, 0.25 + 1.5 * v), 12));
            return m;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void TwoCrossingSheets_EveryFrame_GiveTheBox(string name)
        {
            Similarity s = Similarity.ByName(name);
            var r = new MeshRobustRepair(Invariance.Transformed(BoxWithTwoCrossingSheets(), s)) { MeasureResultVolumeIoU = true };
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
            Assert.Equal(12, r.Mesh.TriangleCount);
            var comps = new MeshConnectedComponents(r.Mesh);
            comps.FindConnectedT();
            Assert.Equal(1, comps.Count);
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            Assert.True(Invariance.AllFinite(back));
            Assert.True(Math.Abs(Invariance.Volume(back) - 1) < 1e-6, $"{name}: volume {Invariance.Volume(back)}");
            Assert.True(Math.Abs(Invariance.Area(back) - 6) < 1e-6, $"{name}: area {Invariance.Area(back)}");
            Assert.True(Math.Abs(back.CachedBounds.Max.z - 1) < 1e-6, $"{name}: top {back.CachedBounds.Max.z}");
            // (against the input's solid without the sheets: the box; against the wedge reading it was 0.94)
            Assert.True(r.ResultVolumeIoU >= 0.999, $"{name}: IoU {r.ResultVolumeIoU}");
        }

        [Fact]
        public void TwoCrossingSheets_The2kFrames_AreBitIdentical()
        {
            var r0 = new MeshRobustRepair(BoxWithTwoCrossingSheets());
            Assert.True(r0.Apply());
            foreach (Similarity s in new[] { Similarity.Pow2Small, Similarity.Pow2Large }) {
                var r = new MeshRobustRepair(Invariance.Transformed(BoxWithTwoCrossingSheets(), s));
                Assert.True(r.Apply());
                Assert.Equal("", Invariance.Difference(r0.Mesh, Invariance.MappedBack(r.Mesh, s)));
            }
        }

        [Fact]
        public void Reuse_OneInstance_GivesTheSameBox()
        {
            // one instance: the two sheets, then the box with one sheet, then the two sheets again (the input's solid is taken once per Apply(),
            // for that Apply()'s input)
            var r = new MeshRobustRepair(BoxWithTwoCrossingSheets());
            Assert.True(r.Apply());
            DMesh3 first = new DMesh3(r.Mesh);
            DMesh3 one = UnitBox();
            MeshEditor.Append(one, Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.25 + 1.5 * v), 12));
            r.Mesh = one;
            Assert.True(r.Apply());
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            r.Mesh = BoxWithTwoCrossingSheets();
            Assert.True(r.Apply());
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            Assert.Equal("", Invariance.Difference(first, r.Mesh));
        }
    }
}
