using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1816: two triangles are duplicates if some one-to-one matching of their corners has every pair within VertexTolerance; the
    /// first partner within tolerance for a corner is not always the one that lets the other two match.
    /// </summary>
    public class RemoveDuplicateTrianglesMatchingTests
    {
        // Corners (0,0) and (0,4) of the first triangle; the second has (-0.5,0), (0.4,0), (0,4). Both (-0.5,0) and (0.4,0) are within 1 of
        // (0,0). The old code took the first partner found, (-0.5,0), after which b = (-1.2,0) is too far (1.6) from the remaining
        // (0.4,0): the matching a-(0.4,0), b-(-0.5,0), c-c (distances 0.4, 0.7, 0) was never tried
        static DMesh3 Wedges(double extra = 0)
        {
            var mesh = new DMesh3();
            int V(double x, double y) => mesh.AppendVertex(new Vector3d(x, y, 0));
            mesh.AppendTriangle(V(0, 0), V(-1.2, 0), V(0, 4));
            mesh.AppendTriangle(V(-0.5, 0), V(0.4 + extra, 0), V(0, 4));
            return mesh;
        }

        [Fact]
        public void ShadowedMatching_IsFound()
        {
            DMesh3 mesh = Wedges();
            var op = new RemoveDuplicateTriangles(mesh) { VertexTolerance = 1, CheckOrientation = false };
            Assert.True(op.Apply());
            Assert.Equal(1, op.Removed);
            Assert.Equal(1, mesh.TriangleCount);
            Assert.True(mesh.IsTriangle(0));          // the lowest id remains
        }

        [Fact]
        public void ShadowedMatching_InTheOrderOfTheIssue_KeepsTheLowestId()
        {
            // the order of #1816: the old code deleted triangle 0 here (the matching was found only from the other triangle)
            var mesh = new DMesh3();
            int V(double x, double y) => mesh.AppendVertex(new Vector3d(x, y, 0));
            mesh.AppendTriangle(V(0, 0), V(-1.2, 0), V(0, 4));
            mesh.AppendTriangle(V(0, 4), V(-0.5, 0), V(0.4, 0));
            var op = new RemoveDuplicateTriangles(mesh) { VertexTolerance = 1, CheckOrientation = false };
            Assert.True(op.Apply());
            Assert.Equal(1, op.Removed);
            Assert.True(mesh.IsTriangle(0));
            Assert.False(mesh.IsTriangle(1));
        }

        [Fact]
        public void CornerOutsideTheTolerance_KeepsBoth()
        {
            DMesh3 mesh = Wedges(extra: 0.7);          // 0 ~ 1.1 is now farther than 1: no matching
            var op = new RemoveDuplicateTriangles(mesh) { VertexTolerance = 1, CheckOrientation = false };
            op.Apply();
            Assert.Equal(0, op.Removed);
            Assert.Equal(2, mesh.TriangleCount);
        }

        static readonly int[][] Perms = {
            new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } };

        [Fact]
        public void EveryCornerAssignment_IsAMatch_AndOneCornerOutsideTheToleranceIsNot()
        {
            Vector3d[] p = { new Vector3d(0, 0, 0), new Vector3d(4, 0, 0), new Vector3d(0, 4, 0) };
            foreach (int[] perm in Perms)
                for (int bad = -1; bad < 3; ++bad) {          // -1: all within the tolerance (exact copy, plus a small shift)
                    var mesh = new DMesh3();
                    mesh.AppendTriangle(mesh.AppendVertex(p[0]), mesh.AppendVertex(p[1]), mesh.AppendVertex(p[2]));
                    var q = new Vector3d[3];
                    for (int k = 0; k < 3; ++k)
                        q[k] = p[perm[k]] + new Vector3d(0.01, 0, 0) + (k == bad ? new Vector3d(0, 0.2, 0) : Vector3d.Zero);
                    mesh.AppendTriangle(mesh.AppendVertex(q[0]), mesh.AppendVertex(q[1]), mesh.AppendVertex(q[2]));
                    var op = new RemoveDuplicateTriangles(mesh) { VertexTolerance = 0.1, CheckOrientation = false };
                    op.Apply();
                    Assert.True(op.Removed == (bad < 0 ? 1 : 0), $"perm {string.Join("", perm)}, bad corner {bad}: removed {op.Removed}");
                    // (the lowest id remains: a matching found only from the other triangle's side would remove it instead)
                    Assert.True(mesh.IsTriangle(0), $"perm {string.Join("", perm)}, bad corner {bad}: triangle 0 removed");
                }
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void ShadowedMatching_SameResultUnderSimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 m0 = Wedges();
            var d0 = new RemoveDuplicateTriangles(m0) { VertexTolerance = 1, CheckOrientation = false };
            d0.Apply();
            DMesh3 m = Invariance.Transformed(Wedges(), s);
            var d = new RemoveDuplicateTriangles(m) { VertexTolerance = s.ApplyLength(1), CheckOrientation = false };
            d.Apply();
            Assert.Equal(1, d.Removed);
            Assert.Equal(d0.Removed, d.Removed);
            Assert.Equal(m0.TriangleCount, m.TriangleCount);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(m0, Invariance.MappedBack(m, s)));
        }

        [Fact]
        public void Apply_Twice_RemovesNothingTheSecondTime()
        {
            DMesh3 mesh = Wedges();
            var op = new RemoveDuplicateTriangles(mesh) { VertexTolerance = 1, CheckOrientation = false };
            op.Apply();
            Assert.Equal(1, op.Removed);
            op.Apply();
            Assert.Equal(0, op.Removed);
            Assert.Equal(1, mesh.TriangleCount);
        }
    }
}
