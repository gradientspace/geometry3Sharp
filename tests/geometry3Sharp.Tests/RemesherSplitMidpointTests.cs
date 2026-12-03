using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1921: a split whose midpoint, in doubles, is the position of the edge's opposite vertex (a cap: the vertex within rounding of the middle of
    /// the edge, as at 1e-3 m edges at coordinates of 5.7e6 m) would leave a zero-length edge and triangles of zero area. The split is refused.
    /// </summary>
    public class RemesherSplitMidpointTests
    {
        // two triangles on the edge a-b (length 1), the opposite vertices c exactly in its middle and d below it; the other edges are shorter than 0.6
        static DMesh3 CapMesh(Similarity s, bool capOnD = false)
        {
            var m = new DMesh3();
            int a = m.AppendVertex(s.Apply(new Vector3d(0, 0, 0))), b = m.AppendVertex(s.Apply(new Vector3d(1, 0, 0)));
            int c = m.AppendVertex(s.Apply(capOnD ? new Vector3d(0.5, 0.3, 0) : new Vector3d(0.5, 0, 0))), d = m.AppendVertex(s.Apply(capOnD ? new Vector3d(0.5, 0, 0) : new Vector3d(0.5, -0.3, 0)));
            m.AppendTriangle(a, b, c);
            m.AppendTriangle(b, a, d);
            return m;
        }

        static int ZeroLengthEdges(DMesh3 m) => m.EdgeIndices().Count(e => { Index2i v = m.GetEdgeV(e); return m.GetVertex(v.a) == m.GetVertex(v.b); });

        static Remesher SplitsOnly(DMesh3 m, double h)
        {
            var r = new Remesher(m) { EnableFlips = false, EnableCollapses = false, EnableSmoothing = false, PreventCoincidentSplits = true };
            r.SetTargetEdgeLength(h);
            return r;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void Split_WhoseMidpointIsTheOppositeVertex_IsRefused_UnderEverySimilarity(string name)
        {
            Similarity s = Similarity.ByName(name);
            foreach (bool capOnD in new[] { false, true })
            {
            DMesh3 m = CapMesh(s, capOnD);
            // (the cap's middle vertex is exactly the rounded midpoint in the frames where the transform keeps it, 2^k and the identity; elsewhere
            // the property still holds: no zero-length edge)
            Remesher r = SplitsOnly(m, s.ApplyLength(0.7));      // only a-b is longer than 4/3 of it
            for (int k = 0; k < 3; ++k) r.BasicRemeshPass();
            Assert.Equal(0, ZeroLengthEdges(m));
            // the long edge a-b is not split (exact frames: its midpoint is c's position)
            if (s.IsExact) {
                Assert.Equal(4, m.VertexCount);
                Assert.Equal(2, m.TriangleCount);
            }
            }
        }

        // an edge of the length of an ulp of its coordinates: its midpoint, in doubles, is one of its ends
        [Fact]
        public void Split_OfAnEdgeAtTheResolutionOfItsCoordinates_IsRefused()
        {
            double X = 1e6, u = System.BitConverter.Int64BitsToDouble(System.BitConverter.DoubleToInt64Bits(X) + 1) - X;
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(X, 0, 0)), b = m.AppendVertex(new Vector3d(X + u, 0, 0)), c = m.AppendVertex(new Vector3d(X, u, 0));
            m.AppendTriangle(a, b, c);
            Remesher r = SplitsOnly(m, 0.4 * u);
            for (int k = 0; k < 3; ++k) r.BasicRemeshPass();
            Assert.Equal(0, ZeroLengthEdges(m));
        }

        [Fact]
        public void Split_ThatIsFine_StillSplits()
        {
            // the same edge without the cap (d and c apart from the midpoint): split as before, one vertex more
            var m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(1, 0, 0)), c = m.AppendVertex(new Vector3d(0.5, 1, 0)), d = m.AppendVertex(new Vector3d(0.5, -0.3, 0));
            m.AppendTriangle(a, b, c);
            m.AppendTriangle(b, a, d);
            Remesher r = SplitsOnly(m, 0.7);
            r.BasicRemeshPass();
            Assert.True(m.VertexCount > 4, "no split");
            Assert.Equal(0, ZeroLengthEdges(m));
        }

        [Fact]
        public void Default_SplitsAsBefore()
        {
            // the option is off by default: the 1.0.324 behaviour (the split is made, a zero-length edge is left)
            DMesh3 m = CapMesh(Similarity.Identity);
            var r = new Remesher(m) { EnableFlips = false, EnableCollapses = false, EnableSmoothing = false };
            r.SetTargetEdgeLength(0.7);
            r.BasicRemeshPass();
            Assert.True(ZeroLengthEdges(m) > 0);
        }

        [Fact]
        public void Pass_Twice_GivesTheSameMesh()
        {
            DMesh3 m1 = CapMesh(Similarity.Identity), m2 = CapMesh(Similarity.Identity);
            Remesher r1 = SplitsOnly(m1, 0.7), r2 = SplitsOnly(m2, 0.7);
            r1.BasicRemeshPass(); r1.BasicRemeshPass();
            r2.BasicRemeshPass(); r2.BasicRemeshPass();
            Assert.Equal("", Invariance.Difference(m1, m2));
        }
    }
}
