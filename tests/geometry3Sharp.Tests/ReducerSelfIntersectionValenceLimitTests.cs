using System;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> the internal switch of the valence limit of Reducer (#1975, ReducerSelfIntersectionValenceTests): off, the stars form; a lower limit is held </summary>
    public class ReducerSelfIntersectionValenceLimitTests
    {
        static DMesh3 Lattice()
        {
            DMesh3 box = ScenarioParts.Box(new Vector3d(0, 0, 0), new Vector3d(1, 1, 0.6));
            var offset = new MeshOffset(box, -0.04) { RelativeCellSize = 0.5 };
            offset.Compute();
            Assert.Equal(MeshOffset.Status.Success, offset.ResultStatus);
            return offset.Result;
        }

        static DMesh3 Reduce(DMesh3 m, int target, int limit)
        {
            var copy = new DMesh3(m);
            new Reducer(copy) { PreventSelfIntersections = true, SelfIntersectionValenceLimit = limit }.ReduceToTriangleCount(target);
            return new DMesh3(copy, true);
        }

        static int MaxValence(DMesh3 m) => m.VertexIndices().Max(v => m.GetVtxTriangleCount(v));

        [Fact]
        public void CapCentresAboveTheLimit_ChangeTheResult()
        {
            // an input with a vertex above the limit (the cap centres of a cylinder of 128 slices have 128 triangles) can reduce differently: the limit is the only difference
            DMesh3 cyl = ScenarioParts.Cylinder(0, 0, 0, 1.5, 0.5, 128);
            Assert.Equal(128, MaxValence(cyl));
            DMesh3 limited = Reduce(cyl, cyl.TriangleCount / 2, 64), unlimited = Reduce(cyl, cyl.TriangleCount / 2, int.MaxValue);
            Assert.NotEqual(ReducerSelfIntersectionValenceTests.HashOf(unlimited), ReducerSelfIntersectionValenceTests.HashOf(limited));
        }

        // the output of the reduction where no star forms is the one without the limit, bit for bit, computed on this platform (the floating-point output of the
        // reducer differs between runtimes: no hash is pinned). A default limit that is too low (3) changes it.
        [Theory]
        [MemberData(nameof(ReducerSelfIntersectionValenceTests.Meshes), MemberType = typeof(ReducerSelfIntersectionValenceTests))]
        public void Output_IsTheSameWithAndWithoutTheLimit_WhereNoStarForms(string name)
        {
            DMesh3 m = ReducerSelfIntersectionValenceTests.Procedural(name);
            int target = Math.Max(8, m.TriangleCount / 2);
            bool open = !m.IsClosed();
            DMesh3 Run(bool limit)
            {
                var copy = new DMesh3(m);
                var r = new Reducer(copy) { PreventSelfIntersections = true };
                if (!limit) r.SelfIntersectionValenceLimit = int.MaxValue;      // (the default limit otherwise)
                if (open) { var c = new MeshConstraints(); MeshConstraintUtil.FixAllBoundaryEdges(c, copy); r.SetExternalConstraints(c); }
                r.ReduceToTriangleCount(target);
                return new DMesh3(copy, true);
            }
            DMesh3 withLimit = Run(true), without = Run(false);
            Assert.True(MaxValence(without) <= 64, name + " builds a star without the limit: " + MaxValence(without));
            Assert.Equal("", Invariance.Difference(withLimit, without));
        }

        [Fact]
        public void WithoutTheLimit_TheLatticeBuildsStars()
        {
            // (the guard of the test of the default: the limit is what stops them; 110 on master)
            DMesh3 lattice = Lattice();
            DMesh3 reduced = Reduce(lattice, lattice.TriangleCount * 2 / 3 / 2 * 2, int.MaxValue);
            Assert.True(MaxValence(reduced) > 64, "max valence " + MaxValence(reduced));
        }

        [Theory]
        [InlineData(16)] [InlineData(32)]
        public void ALowerLimit_IsHeld_AndTheTargetStillReached(int limit)
        {
            DMesh3 lattice = Lattice();
            int target = lattice.TriangleCount * 2 / 3 / 2 * 2;
            DMesh3 reduced = Reduce(lattice, target, limit);
            Assert.True(MaxValence(reduced) <= Math.Max(limit, MaxValence(lattice)), "max valence " + MaxValence(reduced));
            Assert.Equal(target, reduced.TriangleCount);
        }

        // the edge (a, b) with p triangles at a and q at b: the two triangles of the edge (a, b, c) and (b, a, d), the other triangles of a around the vertices
        // between c and d, those of b around the ones between d and c. With boundary: no triangle (b, a, d) and the fan of a ends where it was. Positions do not matter here.
        static DMesh3 TwoHubs(int p, int q, bool boundary, out int a, out int b, out int t1, DMesh3 m = null)
        {
            m = m ?? new DMesh3();
            a = m.AppendVertex(new Vector3d(-1, 0, 0)); b = m.AppendVertex(new Vector3d(1, 0, 0));
            int c = m.AppendVertex(new Vector3d(0, 1, 0));
            if (boundary) {
                int prev = c;
                for (int i = 0; i < p - 1; ++i) { int v = m.AppendVertex(new Vector3d(-1 - i, 1 + i, 0)); m.AppendTriangle(a, prev, v); prev = v; }
                int prev2 = c;
                for (int i = 0; i < q - 1; ++i) { int v = m.AppendVertex(new Vector3d(1 + i, 1 + i, 0)); m.AppendTriangle(b, v, prev2); prev2 = v; }
                m.AppendTriangle(a, b, c);
            } else {
                int d = m.AppendVertex(new Vector3d(0, -1, 0));
                int prev = c;
                for (int i = 0; i < p - 3; ++i) { int v = m.AppendVertex(new Vector3d(-1 - i, 1 + i, 0)); m.AppendTriangle(a, prev, v); prev = v; }
                m.AppendTriangle(a, prev, d);
                int prev2 = d;
                for (int i = 0; i < q - 3; ++i) { int v = m.AppendVertex(new Vector3d(1 + i, -1 - i, 0)); m.AppendTriangle(b, prev2, v); prev2 = v; }
                m.AppendTriangle(b, prev2, c);
                m.AppendTriangle(a, b, c); m.AppendTriangle(b, a, d);
            }
            int e = m.FindEdge(a, b);
            t1 = m.GetEdgeT(e).b;
            Assert.Equal(p, m.GetVtxTriangleCount(a)); Assert.Equal(q, m.GetVtxTriangleCount(b));
            return m;
        }

        [Theory]
        // interior edge: the kept vertex gets p + q - 4 triangles; the limit holds up to it, and above the valence of either end
        [InlineData(40, 40, false, 76, false)] [InlineData(40, 40, false, 75, true)] [InlineData(40, 40, false, 64, true)]
        // boundary edge (one triangle): p + q - 2
        [InlineData(40, 40, true, 78, false)] [InlineData(40, 40, true, 77, true)] [InlineData(30, 20, true, 48, false)] [InlineData(30, 20, true, 47, true)]
        // a mesh above the limit already: only an increase over both ends is skipped (100 + 3 - 4 = 99 < 100)
        [InlineData(100, 3, false, 64, false)] [InlineData(100, 20, false, 64, true)] [InlineData(100, 20, false, 116, false)]
        public void Limit_IsExactlyTheValenceOfTheKeptVertex(int p, int q, bool boundary, int limit, bool exceeds)
        {
            DMesh3 m = TwoHubs(p, q, boundary, out int a, out int b, out int t1);
            Assert.Equal(boundary, t1 == DMesh3.InvalidID);
            var r = new Reducer(m) { SelfIntersectionValenceLimit = limit };
            Assert.Equal(exceeds, r.collapse_blocked_by_valence(a, b, t1, -1, -1, -1));
        }

        // PairCoincidentVertices: the edge collapses together with its twin edge (the other sheet at the same place), and the twin's kept vertex is a vertex of the result
        // as well: it is the twin edge that is over the limit here, not the edge
        [Theory]
        [InlineData(10, 10, 40, 40, 64, true)]      // the twin edge: 40 + 40 - 4 = 76
        [InlineData(40, 40, 10, 10, 64, true)]      // the edge itself
        [InlineData(10, 10, 12, 12, 64, false)]
        [InlineData(10, 10, 40, 40, 76, false)]
        public void TwinEdge_IsHeldToTheLimitToo(int p, int q, int p2, int q2, int limit, bool blocked)
        {
            DMesh3 m = TwoHubs(p, q, false, out int a, out int b, out int t1);
            TwoHubs(p2, q2, false, out int ta, out int tb, out int tT1, m);
            var r = new Reducer(m) { SelfIntersectionValenceLimit = limit };
            Assert.Equal(blocked, r.collapse_blocked_by_valence(a, b, t1, ta, tb, tT1));
            Assert.Equal(blocked && p + q - 4 > limit, r.collapse_blocked_by_valence(a, b, t1, -1, -1, -1) && p + q - 4 > limit);      // (without a twin only the edge counts)
        }

        [Fact]
        public void TwinEdge_IsCountedByItsOwnTriangles()
        {
            // the edge is interior, its twin edge lies on a boundary (one triangle): 40 + 40 - 2 = 78 > 77, which is 76 if the edge's second triangle were taken for it
            DMesh3 m = TwoHubs(10, 10, false, out int a, out int b, out int t1);
            TwoHubs(40, 40, true, out int ta, out int tb, out int tT1, m);
            Assert.Equal(DMesh3.InvalidID, tT1);
            var r = new Reducer(m) { SelfIntersectionValenceLimit = 77 };
            Assert.True(r.collapse_blocked_by_valence(a, b, t1, ta, tb, tT1));
            r.SelfIntersectionValenceLimit = 78;
            Assert.False(r.collapse_blocked_by_valence(a, b, t1, ta, tb, tT1));
        }

        // the wiring in CollapseEdge: two boxes that touch along an edge (the exact union has the contact line twice, every position with a twin), reduced with
        // PairCoincidentVertices: an edge is collapsed with its twin edge, and the limit holds for the twin's kept vertex as well. With a limit of the input's maximum
        // valence (6) or just above it, the twin collapses that would build a larger star are skipped (a version that checked only the edge: at n = 8, limit 7 a star of 9
        // triangles and 4 paired collapses instead of 1; also other results at n = 5, 6, 9)
        [Theory]
        [InlineData(5, 6)] [InlineData(6, 7)] [InlineData(8, 7)] [InlineData(9, 7)] [InlineData(4, 7)]
        public void PairedCollapses_OfTouchingBoxes_HoldTheLimitAtBothEdges(int n, int limit)
        {
            DMesh3 start = ReducerPairedContactsTests.TouchingBoxes(n, new Vector3d(2, 2, 0));
            int inputMax = MaxValence(start);
            var m = new DMesh3(start);
            var r = new Reducer(m) { PairCoincidentVertices = true, PreventSelfIntersections = true, MinCollapseTriangleQuality = 0.02, SelfIntersectionValenceLimit = limit };
            r.ReduceToTriangleCount(4);
            Assert.True(m.IsClosed());
            Assert.True(MaxValence(m) <= Math.Max(limit, inputMax), $"n {n}, limit {limit}: max valence {MaxValence(m)} (input {inputMax}), paired {r.PairedCollapses}");
        }

        [Fact]
        public void OpenBoundary_IsCountedWithOneTriangleOnTheEdge()
        {
            // a fan of a flat open plate: the boundary edges count one removed triangle; the limit holds there as well
            DMesh3 plate = ScenarioInputs.HeightGridMesh(30, 1, (x, y) => 0);
            var copy = new DMesh3(plate);
            new Reducer(copy) { PreventSelfIntersections = true, SelfIntersectionValenceLimit = 10 }.ReduceToTriangleCount(plate.TriangleCount / 4);
            Assert.True(MaxValence(copy) <= 10, "max valence " + MaxValence(copy));
        }
    }
}
