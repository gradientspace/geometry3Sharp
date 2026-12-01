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
    }
}
