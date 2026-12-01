using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The degenerate triangle that MeshRoundingRepair leaves in the three open states of #1465 (docs/research/ROUNDING_DEGENERATE_LEFT_2026-11.md
    /// section 11): it lies in the neck of a handle of the exact result. The reduced reproducer is a wave plate on 2 by 2 cells minus the one on
    /// 4 by 4, turned by 1.87e-9 (32 + 96 triangles). Its result has a component of genus 1 whose handle narrows to a cluster of five vertices
    /// within 2.3e-9 of each other; the triangle has three of them as its corners. The triangles at the cluster form a surface of genus 1
    /// with one border (Euler characteristic -1, not a disk), so no contraction of an edge of the cluster passes the link condition, and no
    /// contraction of any connected part of it leaves a disk: every contraction that would remove the triangle changes the topology. These
    /// tests pin that obstruction, a documented limit (docs/design/SAFE_ROUNDING.md 9.1.2: the rounding keeps the topology, owner 2026-11-30;
    /// the Grid retry of SolidBooleanPipeline is the fallback).
    /// </summary>
    public class MeshRoundingRepairTestsHandleNeck
    {
        // (the CORE-MATH sin and cos, as in MeshRoundingRepairTestsJointMove: the state depends on the bits of the inputs)
        static double Wave(double x, double y) { return 0.05 * g3.CoreMathPort.CoreMath.Sin(3 * x + 1) * g3.CoreMathPort.CoreMath.Cos(2 * y); }

        // the reduced reproducer (search --count 4000 --seed 3 --tiny of benchmarks/BooleanInputOrder, case 3270)
        static ExactMeshBoolean Neck(Similarity s = null)
        {
            return MeshRoundingRepairTestsJointMove.RunPlates(Wave, 2, 2, 0.2, 1.8692150461303523E-09, 0.3, 0.0, true, s);
        }

        // the triangles of the mesh as vertex triples (each vertex an id of the mesh)
        static List<Index3i> Triangles(DMesh3 m) { return m.TriangleIndices().Select(t => m.GetTriangle(t)).ToList(); }

        // V - E + F of a set of triangles (their vertices and edges)
        static int Euler(IEnumerable<Index3i> tris)
        {
            var vs = new HashSet<int>();
            var es = new HashSet<long>();
            int f = 0;
            foreach (Index3i t in tris) {
                f++;
                for (int k = 0; k < 3; ++k) {
                    vs.Add(t[k]);
                    es.Add(MeshRoundingRepair.LockedKey(t[k], t[(k + 1) % 3]));
                }
            }
            return vs.Count - es.Count + f;
        }

        // the triangles with a vertex in the set; the edges opposite it of those with one, in their direction, must form one cycle through all
        // other vertices of them, and the set's star must be a disk (Euler characteristic 1): then its contraction into one vertex leaves a disk
        static bool ContractionLeavesADisk(List<Index3i> tris, HashSet<int> set, out int euler)
        {
            return BorderIsOneCycle(tris, set, out euler, out _) && euler == 1;
        }

        // the star of the set (the triangles with a vertex in it): its Euler characteristic, and whether its border (the edges opposite the set
        // of the triangles with one vertex in it, in their direction) is one cycle through all other vertices of the star, of length n
        static bool BorderIsOneCycle(List<Index3i> tris, HashSet<int> set, out int euler, out int n)
        {
            List<Index3i> star = tris.Where(t => set.Contains(t.a) || set.Contains(t.b) || set.Contains(t.c)).ToList();
            euler = Euler(star);
            n = 0;
            var next = new Dictionary<int, int>();
            var others = new HashSet<int>();
            foreach (Index3i t in star)
                for (int k = 0; k < 3; ++k) {
                    if (set.Contains(t[k]) == false)
                        others.Add(t[k]);
                    else if (set.Contains(t[(k + 1) % 3]) == false && set.Contains(t[(k + 2) % 3]) == false) {
                        if (next.ContainsKey(t[(k + 1) % 3]))
                            return false;
                        next[t[(k + 1) % 3]] = t[(k + 2) % 3];
                    }
                }
            n = next.Count;
            if (next.Count < 3 || next.Count != others.Count)
                return false;
            int first = others.First(), x = first, steps = 0;
            do {
                if (next.TryGetValue(x, out x) == false)
                    return false;
                steps++;
            } while (x != first && steps <= next.Count);
            return x == first && steps == next.Count;
        }

        // the link condition of edge (a, b): the common neighbours of its ends are exactly its two opposite corners
        static bool PassesLinkCondition(DMesh3 m, int a, int b)
        {
            int eid = m.FindEdge(a, b);
            if (eid < 0)
                return false;
            Index2i ov = m.GetEdgeOpposingV(eid);
            var common = new HashSet<int>(m.VtxVerticesItr(a));
            common.IntersectWith(m.VtxVerticesItr(b));
            return common.SetEquals(new[] { ov.a, ov.b });
        }

        // the vertices joined to the corners of t by paths of edges no longer than s
        static HashSet<int> Cluster(DMesh3 m, Index3i t, double s)
        {
            var set = new HashSet<int> { t.a, t.b, t.c };
            var front = new Stack<int>(set);
            while (front.Count > 0) {
                int v = front.Pop();
                foreach (int u in m.VtxVerticesItr(v))
                    if (set.Contains(u) == false && m.GetVertex(u).Distance(m.GetVertex(v)) <= s) {
                        set.Add(u);
                        front.Push(u);
                    }
            }
            return set;
        }

        sealed class NeckState
        {
            public int Degenerate, ClusterSize, ComponentEuler, ComponentBorderEdges, StarEuler, StarBorder, LinkEdges, DiskParts;
            public bool StarBorderIsOneCycle;
            public double Area, NextArea, Diameter, Bound;
        }

        static NeckState Describe(ExactMeshBoolean op)
        {
            MeshRoundingRepair r = op.Rounding;
            DMesh3 m = r.Mesh;
            var st = new NeckState { Degenerate = r.RemainingDegenerate, Bound = r.MaxLength };
            List<int> byArea = m.TriangleIndices().OrderBy(t => m.GetTriArea(t)).ToList();
            int bad = byArea[0];
            st.Area = m.GetTriArea(bad);
            st.NextArea = m.GetTriArea(byArea[1]);
            Index3i tv = m.GetTriangle(bad);
            // (edges up to 1e-6: the cluster's are below 3e-9, the edges out of it longer than 0.2; the same cluster for any length between)
            HashSet<int> cluster = Cluster(m, tv, 1e-6 * r.MaxLength / 1.42e-5);
            st.ClusterSize = cluster.Count;
            st.Diameter = cluster.Max(a => cluster.Max(b => m.GetVertex(a).Distance(m.GetVertex(b))));
            List<Index3i> tris = Triangles(m);
            // the component of the triangle (closed: genus = 1 - Euler / 2)
            HashSet<int> comp = MeshRoundingRepair.connected_components(m).Select(c => new HashSet<int>(c)).First(c => c.Contains(bad));
            st.ComponentEuler = Euler(comp.Select(t => m.GetTriangle(t)));
            foreach (int t in comp) {
                Index3i te = m.GetTriEdges(t);
                for (int k = 0; k < 3; ++k)
                    if (m.IsBoundaryEdge(te[k]))
                        st.ComponentBorderEdges++;
            }
            // (Euler characteristic -1 and one border: genus 1; a sphere with three holes would have three borders)
            st.StarBorderIsOneCycle = BorderIsOneCycle(tris, cluster, out st.StarEuler, out st.StarBorder);
            // every edge within the cluster: the link condition (the common neighbours of its ends are the two opposite corners)
            List<int> cl = cluster.ToList();
            for (int i = 0; i < cl.Count; ++i)
                for (int j = i + 1; j < cl.Count; ++j) {
                    if (PassesLinkCondition(m, cl[i], cl[j]))
                        st.LinkEdges++;
                }
            // every part of the cluster with two vertices or more: does its contraction into one vertex leave a disk
            for (int mask = 1; mask < (1 << cl.Count); ++mask) {
                var part = new HashSet<int>();
                for (int k = 0; k < cl.Count; ++k)
                    if ((mask >> k & 1) != 0)
                        part.Add(cl[k]);
                if (part.Count >= 2 && ContractionLeavesADisk(tris, part, out _))
                    st.DiskParts++;
            }
            return st;
        }

        [Fact]
        public void OpenState_DegenerateTriangleInTheNeckOfAHandle_NoContractionKeepsTheTopology()
        {
            NeckState st = Describe(Neck());
            // one degenerate triangle left (area 2.3e-19; the next smallest is above the degenerate area 2.1e-12)
            Assert.Equal(1, st.Degenerate);
            Assert.True(st.Area < 1e-17, "area " + st.Area);
            Assert.True(st.NextArea > 2.1e-12, "next area " + st.NextArea);
            // the neck: five vertices within 2.3e-9, far below the bound 1.42e-5
            Assert.Equal(5, st.ClusterSize);
            Assert.True(st.Diameter < 3e-9 && st.Diameter < 1e-3 * st.Bound, "diameter " + st.Diameter);
            // the component is a torus (closed, Euler characteristic 0, genus 1), the star of the cluster a genus-1 surface with one border
            Assert.Equal(0, st.ComponentEuler);
            Assert.Equal(0, st.ComponentBorderEdges);
            Assert.Equal(-1, st.StarEuler);
            Assert.True(st.StarBorderIsOneCycle);
            Assert.Equal(9, st.StarBorder);
            // no edge of the cluster passes the link condition, and no part of it contracts to a disk
            Assert.Equal(0, st.LinkEdges);
            Assert.Equal(0, st.DiskParts);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void OpenState_UnderSimilarities_TheSameObstructionOrClean(string name)
        {
            // the 2^k scales: the identity's result bit for bit, and the same obstruction. The other frames change the bits of the inputs and so
            // the state (in these frames the repair leaves no degenerate triangle); there: the result clean, or the same obstruction
            Similarity s = Similarity.ByName(name);
            ExactMeshBoolean op = Neck(s);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(Neck().Result, Invariance.MappedBack(op.Result, s)));
            if (s.IsExact == false && op.Rounding.RemainingDegenerate == 0) {
                Assert.True(op.RoundingClean);
                Assert.Equal("", MeshRobustRepair.NotCleanReason(op.Result));
                Assert.True(op.Result.IsClosed());
                Assert.True(Invariance.AllFinite(op.Result));
                return;
            }
            NeckState st = Describe(op);
            Assert.Equal(1, st.Degenerate);
            Assert.Equal(5, st.ClusterSize);
            Assert.Equal(0, st.ComponentEuler);
            Assert.Equal(0, st.ComponentBorderEdges);
            Assert.Equal(-1, st.StarEuler);
            Assert.True(st.StarBorderIsOneCycle);
            Assert.Equal(0, st.LinkEdges);
            Assert.Equal(0, st.DiskParts);
        }

        // a torus on an n by m grid (closed, genus 1): vertex (i, j) is i * m + j
        static DMesh3 Torus(int n, int m)
        {
            var mesh = new DMesh3();
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < m; ++j) {
                    double u = 2 * Math.PI * i / n, v = 2 * Math.PI * j / m;
                    mesh.AppendVertex(new Vector3d((2 + Math.Cos(v)) * Math.Cos(u), (2 + Math.Cos(v)) * Math.Sin(u), Math.Sin(v)));
                }
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < m; ++j) {
                    int a = i * m + j, b = (i + 1) % n * m + j, c = (i + 1) % n * m + (j + 1) % m, d = i * m + (j + 1) % m;
                    mesh.AppendTriangle(a, b, c);
                    mesh.AppendTriangle(a, c, d);
                }
            return mesh;
        }

        [Fact]
        public void Helpers_OnATorus_TellADiskFromAnAnnulusAndPassTheLinkCondition()
        {
            // the positive control of the helpers the obstruction rests on: on a torus of 8 by 6 cells (Euler characteristic 0), an edge passes
            // the link condition and contracts to a disk; a meridian (a ring of 6 vertices around the tube) has an annulus as its star (Euler
            // characteristic 0, two borders), not a disk; and a part of the meridian (3 vertices of a path) contracts to a disk
            DMesh3 torus = Torus(8, 6);
            List<Index3i> tris = Triangles(torus);
            Assert.Equal(0, Euler(tris));
            Assert.True(PassesLinkCondition(torus, 0, 6));
            Assert.True(ContractionLeavesADisk(tris, new HashSet<int> { 0, 6 }, out int edgeEuler));
            Assert.Equal(1, edgeEuler);
            var meridian = new HashSet<int>(Enumerable.Range(0, 6));
            Assert.False(BorderIsOneCycle(tris, meridian, out int ringEuler, out _));
            Assert.Equal(0, ringEuler);
            Assert.False(ContractionLeavesADisk(tris, meridian, out _));
            Assert.True(ContractionLeavesADisk(tris, new HashSet<int> { 0, 1, 2 }, out int pathEuler));
            Assert.Equal(1, pathEuler);
        }
    }
}
