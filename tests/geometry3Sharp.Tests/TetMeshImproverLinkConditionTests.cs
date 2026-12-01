using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The link condition of an edge contraction (Dey, Edelsbrunner, Guha, Nekhayev 1999: Lk(u) n Lk(w) = Lk(uw)) in TetMeshImprover.LinkCondition
    /// has three parts: a vertex, an edge and a triangle of Lk(u) n Lk(w) must be in Lk(uw) (there is no triangle in Lk(uw) of a 3-complex). The
    /// stage-1 meshes of TetMeshingStage2SplitTests decide every pair by the vertex part. Here two small combinatorial complexes (the link condition
    /// reads only the tets; the positions do not matter) where only the edge part, and only the triangle part, decides; each against the
    /// brute-force merge of TetMeshingStage2SplitTests (#1928 follow-up)
    /// </summary>
    public class TetMeshImproverLinkConditionTests
    {
        // the complex of the tets: vertices 0 .. n-1 at distinct positions, the boundary triangles those in one tet
        static TetMeshImprover Improver(int n, int[][] tets, out List<Index4i> list)
        {
            var m = new TetMesh3();
            for (int i = 0; i < n; ++i)
                m.Vertices.Add(new Vector3d(i, i * i % 7, i * i * i % 11));
            list = tets.Select(t => new Index4i(t[0], t[1], t[2], t[3])).ToList();
            m.Tets.AddRange(list);
            var count = new Dictionary<(int, int, int), (int, Index3i)>();
            foreach (Index4i t in list)
                for (int i = 0; i < 4; ++i) {
                    var f = new Index3i(t[Delaunay3.FacetIndices[i, 0]], t[Delaunay3.FacetIndices[i, 1]], t[Delaunay3.FacetIndices[i, 2]]);
                    var s = new[] { f.a, f.b, f.c };
                    Array.Sort(s);
                    var k = (s[0], s[1], s[2]);
                    count[k] = count.TryGetValue(k, out var c) ? (c.Item1 + 1, c.Item2) : (1, f);
                }
            foreach (var kv in count)
                Assert.True(kv.Value.Item1 <= 2, "a triangle in more than two tets");
            m.BoundaryTriangles.AddRange(count.Values.Where(c => c.Item1 == 1).Select(c => c.Item2));
            return new TetMeshImprover(m);
        }

        static Dictionary<int, List<int>> VertexTets(List<Index4i> tets)
        {
            var vt = new Dictionary<int, List<int>>();
            for (int k = 0; k < tets.Count; ++k)
                for (int i = 0; i < 4; ++i) {
                    if (!vt.TryGetValue(tets[k][i], out var l)) vt[tets[k][i]] = l = new List<int>();
                    l.Add(k);
                }
            return vt;
        }

        [Fact]
        public void OnlyTheTrianglePart_Decides_OnTheBoundaryOfA4Simplex()
        {
            // the boundary of the 4-simplex u w a b c (a 3-sphere, 5 tets): Lk(u) and Lk(w) are the boundaries of the tets w a b c and u a b c,
            // their intersection is the triangle a b c with its edges and vertices, Lk(uw) the boundary of a b c: every vertex and edge of the
            // intersection is in Lk(uw), the triangle is not. Merging u into w doubles the tet w a b c
            int[][] tets = Enumerable.Range(0, 5).Select(skip => Enumerable.Range(0, 5).Where(i => i != skip).ToArray()).ToArray();
            TetMeshImprover imp = Improver(5, tets, out List<Index4i> list);
            Assert.False(imp.LinkCondition(0, 1));
            Assert.False(TetMeshingStage2SplitTests.MergeIsAComplex(list, VertexTets(list), 0, 1));
            // (a closed 3-manifold: every vertex link a 2-sphere)
            for (int x = 0; x < 5; ++x)
                Assert.True(TetMeshingStage2SplitTests.LinkIsSphereOrDisk(list, x), "the link of " + x);
        }

        [Fact]
        public void OnlyTheEdgePart_Decides_WhereTheTwoLinksShareADiagonal()
        {
            // u, w and the ring a c b d of the edge u w (Lk(uw) is the cycle a c b d). The rest of Lk(u) is the disk a c b d split by the
            // diagonal a b (triangles a c b, a b d); the rest of Lk(w) is that disk with the edge a b and two inner vertices e, f (triangles
            // a c e, c b e, b a e, a b f, b d f, d a f). Lk(u) n Lk(w): the vertices a b c d (all in Lk(uw)), the ring's edges and the edge a b,
            // which is not in Lk(uw), and no triangle. Merging u into w is no complex (the brute-force merge says so too)
            const int u = 0, w = 1, a = 2, b = 3, c = 4, d = 5, e = 6, f = 7;
            int[][] tets = {
                new[] { u, w, a, c }, new[] { u, w, c, b }, new[] { u, w, b, d }, new[] { u, w, d, a },
                new[] { u, a, c, b }, new[] { u, a, b, d },
                new[] { w, a, c, e }, new[] { w, c, b, e }, new[] { w, b, a, e }, new[] { w, a, b, f }, new[] { w, b, d, f }, new[] { w, d, a, f },
                new[] { a, c, b, e }, new[] { a, b, d, f } };
            TetMeshImprover imp = Improver(8, tets, out List<Index4i> list);
            Assert.False(imp.IsBoundaryVertex(u));
            Assert.False(imp.IsBoundaryVertex(w));
            Assert.False(imp.LinkCondition(u, w));
            Assert.False(imp.LinkCondition(w, u));
            Assert.False(TetMeshingStage2SplitTests.MergeIsAComplex(list, VertexTets(list), u, w));
            // (a control: the edge u c of the same complex satisfies the condition, and its merge is a complex)
            // (a 3-manifold with boundary: every vertex link a 2-sphere or a disk; the tets a c b e and a b d f close the links of a and b
            // and contain neither u nor w)
            for (int x = 0; x < 8; ++x)
                Assert.True(TetMeshingStage2SplitTests.LinkIsSphereOrDisk(list, x), "the link of " + x);
            Assert.True(imp.LinkCondition(u, c));
            Assert.True(TetMeshingStage2SplitTests.MergeIsAComplex(list, VertexTets(list), u, c));
        }
    }
}
