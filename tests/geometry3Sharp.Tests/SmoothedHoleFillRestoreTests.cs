using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>#1830: a failed unconstrained SmoothedHoleFill.Apply() leaves the whole mesh as it was (ids, positions, attributes, groups).</summary>
    public class SmoothedHoleFillRestoreTests
    {
        static DMesh3 WithAttributes(DMesh3 m)
        {
            m.EnableVertexNormals(Vector3f.AxisZ); m.EnableVertexColors(Vector3f.One); m.EnableVertexUVs(Vector2f.Zero); m.EnableTriangleGroups(0);
            foreach (int v in m.VertexIndices().ToList()) {
                m.SetVertexNormal(v, new Vector3f(1, 0.1f * (v % 7), 0.05f * (v % 5)).Normalized);
                m.SetVertexColor(v, new Vector3f((v % 11) / 11f, (v % 3) / 3f, 0.5f));
                m.SetVertexUV(v, new Vector2f((v % 13) / 13f, (v % 17) / 17f));
            }
            foreach (int t in m.TriangleIndices().ToList()) m.SetTriangleGroup(t, 1 + t % 5);
            return m;
        }

        // a hole by removing the triangles near a point of the surface; ids keep their gaps
        static DMesh3 Hole(DMesh3 m, Vector3d near, double radius)
        {
            foreach (int t in m.TriangleIndices().ToList())
                if (m.GetTriCentroid(t).Distance(near) < radius) m.RemoveTriangle(t, true, false);
            return m;
        }

        public static DMesh3 Build(string name)
        {
            switch (name) {
                case "sphere": {
                    var g = new Sphere3Generator_NormalizedCube { Radius = 1, EdgeVertices = 14 }; g.Generate();
                    return WithAttributes(Hole(g.MakeDMesh(), new Vector3d(0, 0, 1), 0.3));
                }
                case "box": {
                    var g = new GridBox3Generator { Box = new Box3d(Vector3d.Zero, Vector3d.One), EdgeVertices = 7 }; g.Generate();
                    return WithAttributes(Hole(g.MakeDMesh(), new Vector3d(0.2, 0.1, 1), 0.45));
                }
                default: {      // noisy plane
                    var m = new DMesh3();
                    var rnd = new Random(7);
                    const int n = 20;
                    int[,] id = new int[n, n];
                    for (int j = 0; j < n; ++j) for (int i = 0; i < n; ++i)
                        id[i, j] = m.AppendVertex(new Vector3d(i, j, 0.15 * rnd.NextDouble()));
                    for (int j = 0; j + 1 < n; ++j) for (int i = 0; i + 1 < n; ++i) {
                        m.AppendTriangle(id[i, j], id[i + 1, j], id[i + 1, j + 1]);
                        m.AppendTriangle(id[i, j], id[i + 1, j + 1], id[i, j + 1]);
                    }
                    return WithAttributes(Hole(m, new Vector3d(9.5, 9.5, 0), 3.2));
                }
            }
        }

        // a triangle standing through the middle of the hole: every fill intersects it, so Apply() gives up
        static void Stray(DMesh3 m, EdgeLoop loop, double h)
        {
            Vector3d c = Vector3d.Zero;
            foreach (int v in loop.Vertices) c += m.GetVertex(v);
            c /= loop.Vertices.Length;
            Vector3d nrm = Vector3d.Zero;
            foreach (int e in loop.Edges) nrm += m.GetTriNormal(m.GetEdgeT(e).a);
            nrm = nrm.Normalized;
            Vector3d t1 = nrm.Cross(Math.Abs(nrm.x) < 0.9 ? Vector3d.AxisX : Vector3d.AxisY).Normalized;
            Vector3d t2 = nrm.Cross(t1);
            foreach (Vector3d t in new[] { t1, t2 })
                m.AppendTriangle(m.AppendVertex(c - t * 2 * h - nrm * h), m.AppendVertex(c + t * 2 * h - nrm * h), m.AppendVertex(c + nrm * 3 * h));
        }

        public static IEnumerable<object[]> Cases()
        {
            foreach (string name in new[] { "sphere", "box", "plane" })
                foreach (double f in new[] { 0.5, 1.0, 2.0, 3.0 })
                    yield return new object[] { name, f };
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void FailedUnconstrainedFill_LeavesTheWholeMeshAsItWas(string name, double f)
        {
            DMesh3 m = Build(name);
            EdgeLoop loop = new MeshBoundaryLoops(m).Loops.OrderByDescending(l => l.VertexCount).First();
            double mean = 0; foreach (int e in loop.Edges) { Index2i ev = m.GetEdgeV(e); mean += m.GetVertex(ev.a).Distance(m.GetVertex(ev.b)); }
            mean /= loop.EdgeCount;
            Stray(m, loop, mean);
            loop = new MeshBoundaryLoops(m).Loops.OrderByDescending(l => l.VertexCount).First();
            var before = new DMesh3(m);
            var fill = new SmoothedHoleFill(m, loop) { TargetEdgeLength = f * mean };
            Assert.False(fill.Apply());
            Assert.False(fill.RestoreIncomplete);
            Assert.Empty(fill.FillTriangles);

            Assert.Equal(before.VertexCount, m.VertexCount);
            Assert.Equal(before.TriangleCount, m.TriangleCount);
            foreach (int v in before.VertexIndices()) {
                Assert.True(m.IsVertex(v), "vertex " + v);
                Assert.True(m.GetVertex(v) == before.GetVertex(v), "position " + v);
                Assert.True(m.GetVertexNormal(v) == before.GetVertexNormal(v), "normal " + v);
                Assert.True(m.GetVertexColor(v) == before.GetVertexColor(v), "colour " + v);
                Assert.True(m.GetVertexUV(v) == before.GetVertexUV(v), "uv " + v);
            }
            foreach (int t in before.TriangleIndices()) {
                Assert.True(m.IsTriangle(t) && m.GetTriangle(t) == before.GetTriangle(t), "triangle " + t);
                Assert.Equal(before.GetTriangleGroup(t), m.GetTriangleGroup(t));
            }
            Assert.True(m.CheckValidity(false, FailMode.ReturnOnly));
            var a = new MeshBoundaryLoops(m).Loops.Select(l => string.Join(",", l.Vertices.OrderBy(v => v))).OrderBy(x => x).ToList();
            var b = new MeshBoundaryLoops(before).Loops.Select(l => string.Join(",", l.Vertices.OrderBy(v => v))).OrderBy(x => x).ToList();
            Assert.Equal(b, a);
            Assert.True(loop.CheckValidity(FailMode.ReturnOnly));
        }
    }
}
