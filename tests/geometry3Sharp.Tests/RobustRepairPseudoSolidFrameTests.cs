using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1983: an open sheet through a box gives the box alone in every frame of Similarity.All(), the same mesh (the 2^k frames bit for bit).
    /// Before, the capped sheet (a closed component without a solid) left its line imprinted in the identity frame (38 triangles), slivers in
    /// the rotated one (458 triangles, area 6.6) and a separate sliver far from the origin. Only members of the base are used here (the
    /// new-tests-on-base check runs them on the base library); the counts and the threshold are in RobustRepairThinComponentTests.
    /// </summary>
    public class RobustRepairPseudoSolidFrameTests
    {
        static double Area(DMesh3 m) => m.TriangleIndices().Sum(t => m.GetTriArea(t));

        // the repair, its result checked: Apply() true and clean (closed, manifold, no self-intersection, NotCleanReason "")
        static MeshRobustRepair Repair(DMesh3 m)
        {
            var r = new MeshRobustRepair(m);
            Assert.True(r.Apply(), r.ResultReason);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(r.Mesh));
            Assert.True(r.Mesh.IsClosed());
            return r;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void SheetThroughABox_EveryFrame_GivesTheBox(string name)
        {
            Similarity s = Similarity.ByName(name);
            var r = Repair(Invariance.Transformed(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop(), s));
            Assert.Equal(MeshRobustRepair.ResultPaths.ExactResolve, r.ResultPath);
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            // the box, nothing else: one component, area 6, volume 1, inside the unit box (up to the frame's rounding)
            Assert.Single(MeshConnectedComponents.Separate(back));
            double tol = 1e-6;
            Assert.True(Math.Abs(Area(back) - 6) < tol, $"{s.Name}: area {Area(back)}");
            Assert.True(Math.Abs(Invariance.Volume(back) - 1) < tol, $"{s.Name}: volume {Invariance.Volume(back)}");
            Assert.True(back.CachedBounds.Max.z < 1 + tol, $"{s.Name}: top {back.CachedBounds.Max.z}");
        }

        [Fact]
        public void SheetThroughABox_TheFramesGiveTheSameMesh()
        {
            // identity and its 2^k scales bit for bit; the rotated frame the same triangles (the box: 12)
            var r0 = Repair(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop());
            Assert.Equal(12, r0.Mesh.TriangleCount);
            foreach (Similarity s in new[] { Similarity.Pow2Small, Similarity.Pow2Large }) {
                var r = Repair(Invariance.Transformed(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop(), s));
                Assert.Equal("", Invariance.GeometricDifference(r0.Mesh, Invariance.MappedBack(r.Mesh, s)));
            }
            var rot = Repair(Invariance.Transformed(MeshRobustRepairLostOutsideTests.BoxWithSheetThroughTop(), Similarity.Rotated));
            Assert.Equal(12, rot.Mesh.TriangleCount);
        }

        static DMesh3 Box(Vector3d c, Vector3d half) { return new TrivialBox3Generator() { Box = new Box3d(c, half) }.Generate().MakeDMesh(); }
        static DMesh3 GridBox() { return new GridBox3Generator() { Box = new Box3d(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5)), EdgeVertices = 3 }.Generate().MakeDMesh(); }

        // an open sheet of n x n quads over the unit square of (u, v)
        static DMesh3 Sheet(Func<double, double, Vector3d> at, int n)
        {
            var m = new DMesh3();
            var id = new int[n + 1, n + 1];
            for (int i = 0; i <= n; ++i)
                for (int j = 0; j <= n; ++j)
                    id[i, j] = m.AppendVertex(at((double)i / n, (double)j / n));
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                    m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                }
            return m;
        }

        static DMesh3 Joined(params DMesh3[] parts)
        {
            var m = new DMesh3();
            foreach (DMesh3 p in parts) MeshEditor.Append(m, p);
            return m;
        }

        // the sheet of #1983: x = 0.5, y 0.25 .. 0.75, z 0.25 .. 1.75
        static DMesh3 Sheet1983() => Sheet((u, v) => new Vector3d(0.5, 0.25 + 0.5 * u, 0.25 + 1.5 * v), 12);

        // the contact scenes of the review of #2000: the sheet shares positions with a closed component. gridbox_interior: its interior vertex
        // (0.5, 0.5, 1) is a vertex of the grid box's top face; diag_corner: a sheet in the plane y = x whose boundary vertices (0, 0, 1) and
        // (1, 1, 1) are box corners; bolt: a closed cube of side 0.1 outside the box with a corner at the sheet's top corner (0.5, 0.25, 1.75);
        // edge_weld: a sheet standing on the grid box's top face (x = 0.5, y 0 .. 0.5, z 1 .. 1.75), its bottom corners on the grid's vertices
        static DMesh3 ContactScene(string name)
        {
            DMesh3 unit = Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(0.5, 0.5, 0.5));
            switch (name) {
                case "gridbox_interior": return Joined(GridBox(), Sheet1983());
                case "diag_corner": return Joined(unit, Sheet((u, v) => new Vector3d(u, u, 0.25 + 1.5 * v), 12));
                case "bolt": return Joined(unit, Sheet1983(), Box(new Vector3d(0.55, 0.2, 1.8), new Vector3d(0.05, 0.05, 0.05)));
                default: return Joined(GridBox(), Sheet((u, v) => new Vector3d(0.5, 0.5 * u, 1 + 0.75 * v), 12));
            }
        }

        public static IEnumerable<object[]> ContactScenesAndFrames()
        {
            foreach (string scene in new[] { "gridbox_interior", "diag_corner", "bolt", "edge_weld" })
                foreach (object[] frame in Similarity.Names())
                    yield return new object[] { scene, frame[0] };
        }

        [Theory]
        [MemberData(nameof(ContactScenesAndFrames))]
        public void ContactScenes_EveryFrame_GiveTheBoxAlone(string scene, string name)
        {
            // the capped sheet goes in every frame although it shares positions with a closed component (on master, as with the first
            // provenance of #2000, it stayed and the result depended on the frame: 72 triangles of area 6 against 504 of area 6.6 rotated). The
            // bolt stays (a real solid)
            Similarity s = Similarity.ByName(name);
            var r = Repair(Invariance.Transformed(ContactScene(scene), s));
            DMesh3 back = Invariance.MappedBack(r.Mesh, s);
            bool bolt = scene == "bolt";
            Assert.Equal(bolt ? 2 : 1, MeshConnectedComponents.Separate(back).Length);
            double tol = 1e-6;
            Assert.True(Math.Abs(Invariance.Volume(back) - (bolt ? 1.001 : 1)) < tol, $"{scene} {s.Name}: volume {Invariance.Volume(back)}");
            Assert.True(Math.Abs(back.TriangleIndices().Sum(t => back.GetTriArea(t)) - (bolt ? 6.06 : 6)) < tol, $"{scene} {s.Name}: area");
            Assert.True(back.CachedBounds.Max.z < (bolt ? 1.85 : 1) + tol, $"{scene} {s.Name}: top {back.CachedBounds.Max.z}");
        }
    }
}
