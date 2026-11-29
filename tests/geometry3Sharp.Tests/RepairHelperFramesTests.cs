using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Invariance of the repair and attribute helpers over Similarity.All() (scale and position coverage matrix,
    /// docs/qa/scale-position-matrix.md, area 1): the 2^k frames must give the same result bit for bit, the other frames
    /// the same result within a tolerance derived from the coordinate resolution. The results are checked (closed,
    /// manifold, finite), not only the status.
    /// </summary>
    public class RepairHelperFramesTests
    {
        static DMesh3 Sphere()
        {
            return new Sphere3Generator_NormalizedCube() { EdgeVertices = 8, Radius = 1 }.Generate().MakeDMesh();
        }

        static void AssertClosedManifoldFinite(DMesh3 mesh, string what)
        {
            Assert.True(mesh.IsClosed(), what + ": not closed");
            Assert.True(mesh.CheckValidity(true, FailMode.ReturnOnly), what + ": invalid");
            Assert.Empty(MeshIterators.BowtieVertices(mesh));
            Assert.True(Invariance.AllFinite(mesh), what + ": not finite");
        }

        // a sphere with the triangles around one vertex removed: one hole
        static DMesh3 SphereWithHole()
        {
            DMesh3 mesh = Sphere();
            int vid = mesh.VertexIndices().OrderByDescending(v => mesh.GetVertex(v).z).First();
            foreach (int t in mesh.VtxTrianglesItr(vid).ToList())
                mesh.RemoveTriangle(t);
            return mesh;
        }

        static DMesh3 FillHole(DMesh3 mesh)
        {
            var loops = new MeshBoundaryLoops(mesh);
            Assert.True(loops.Compute());
            Assert.Single(loops.Loops);
            var fill = new AutoHoleFill(mesh, loops.Loops[0]);
            Assert.True(fill.Apply());
            return mesh;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void AutoHoleFill_AllSimilarities_SameFilledSurface(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 reference = FillHole(SphereWithHole());
            AssertClosedManifoldFinite(reference, "identity");

            DMesh3 filled = FillHole(Invariance.Transformed(SphereWithHole(), s));
            AssertClosedManifoldFinite(filled, s.Name);
            DMesh3 back = Invariance.MappedBack(filled, s);
            Assert.Equal(reference.TriangleCount, filled.TriangleCount);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference, back));
            else
                Assert.True(Invariance.VertexDistance(reference, back) <= s.DistanceResolution(1), s.Name);
        }

        // a sphere, a separate pair of oppositely oriented duplicate triangles, and an inside-out sphere apart from it
        static DMesh3 DefectiveSphere()
        {
            DMesh3 mesh = Sphere();
            int a = mesh.AppendVertex(new Vector3d(5, 0, 0)), b = mesh.AppendVertex(new Vector3d(6, 0, 0)), c = mesh.AppendVertex(new Vector3d(5, 1, 0));
            Assert.True(mesh.AppendTriangle(a, b, c) >= 0);
            Assert.True(mesh.AppendTriangle(a, c, b) >= 0);
            DMesh3 inverted = Sphere();
            MeshTransforms.Translate(inverted, new Vector3d(0, 5, 0));
            inverted.ReverseOrientation();
            MeshEditor.Append(mesh, inverted);
            return mesh;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void MeshPostRepairCleanup_AllSimilarities_SameCleanedMesh(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 reference = DefectiveSphere();
            var refCleanup = new MeshPostRepairCleanup(reference);
            refCleanup.Apply();
            Assert.Equal(2, refCleanup.RemovedDuplicates);
            Assert.Equal(1, refCleanup.FlippedComponents);
            AssertClosedManifoldFinite(reference, "identity");

            DMesh3 mesh = Invariance.Transformed(DefectiveSphere(), s);
            var cleanup = new MeshPostRepairCleanup(mesh);
            cleanup.Apply();
            Assert.Equal(refCleanup.RemovedDuplicates, cleanup.RemovedDuplicates);
            Assert.Equal(refCleanup.FixedDegenerate, cleanup.FixedDegenerate);
            Assert.True(Invariance.Volume(mesh) > 0, s.Name);
            Assert.Equal(refCleanup.FlippedComponents, cleanup.FlippedComponents);
            AssertClosedManifoldFinite(mesh, s.Name);
            DMesh3 back = Invariance.MappedBack(mesh, s);
            Assert.Equal(reference.TriangleCount, mesh.TriangleCount);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference, back));
            else
                Assert.True(Invariance.VertexDistance(reference, back) <= s.DistanceResolution(1), s.Name);
        }

        [Fact]
        public void MeshPostRepairCleanup_ReuseOnOneInstance_GivesTheFreshResult()
        {
            DMesh3 mesh = DefectiveSphere();
            var cleanup = new MeshPostRepairCleanup(mesh);
            cleanup.Apply();
            string first = Invariance.Difference(mesh, mesh);
            Assert.Equal("", first);
            int removed = cleanup.RemovedDuplicates;
            DMesh3 snapshot = new DMesh3(mesh);
            cleanup.Apply();            // a second run on the cleaned mesh: nothing left to do, counters reset
            Assert.Equal(0, cleanup.RemovedDuplicates);
            Assert.True(removed > 0);
            Assert.Equal("", Invariance.Difference(snapshot, mesh));
        }

        // EdgeSpan.IsSameSpan compares vertex positions with a tolerance: the default is an absolute 1e-8. Copies of one
        // span in the same frame are equal in every frame, and a span moved by a fraction of its size is different in every frame.
        static EdgeSpan Span(DMesh3 mesh)
        {
            int[] verts = { 0, 1, 2, 3 };
            int[] edges = new int[3];
            for (int i = 0; i < 3; ++i) edges[i] = mesh.FindEdge(verts[i], verts[i + 1]);
            return new EdgeSpan(mesh, verts, edges, false);
        }

        static DMesh3 Strip(Similarity s, double shift)
        {
            var mesh = new DMesh3();
            Vector3d[] p = { new Vector3d(0, 0, 0), new Vector3d(1, 0, 0), new Vector3d(1, 1, 0), new Vector3d(2, 1, 0), new Vector3d(0, 1, 0), new Vector3d(2, 0, 0) };
            foreach (Vector3d v in p) mesh.AppendVertex(s.Apply(v + new Vector3d(0, 0, shift)));
            mesh.AppendTriangle(0, 1, 4); mesh.AppendTriangle(1, 2, 4); mesh.AppendTriangle(1, 5, 2); mesh.AppendTriangle(5, 3, 2);
            return mesh;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void EdgeSpan_IsSameSpan_AllSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            EdgeSpan a = Span(Strip(s, 0)), b = Span(Strip(s, 0)), moved = Span(Strip(s, 1e-3));
            Assert.True(a.IsSameSpan(b), s.Name);
            Assert.True(a.IsSameSpan(b, false, 1e-12 * s.Scale), s.Name);
            // a displacement of 1e-3 of the size: different with a tolerance relative to the size
            Assert.False(a.IsSameSpan(moved, false, 1e-4 * s.Scale), s.Name);
        }

        // MeshAttributeTransfer: the corner UVs of a Boolean result are the same in every frame (they come from the
        // barycentric coordinates in the source triangle); for the 2^k frames bit for bit.
        static DMesh3 Box(Similarity s, double x0, double y0, double z0, double x1, double y1, double z1, int group)
        {
            var g = new TrivialBox3Generator {
                Box = new Box3d(new Vector3d(0.5 * (x0 + x1), 0.5 * (y0 + y1), 0.5 * (z0 + z1)),
                    new Vector3d(0.5 * (x1 - x0), 0.5 * (y1 - y0), 0.5 * (z1 - z0))),
                NoSharedVertices = true
            };
            DMesh3 m = g.Generate().MakeDMesh();
            m.EnableTriangleGroups(group);
            m.EnableVertexUVs(Vector2f.Zero);
            foreach (int v in m.VertexIndices())
                m.SetVertexUV(v, UvF(m.GetVertex(v)));
            return Invariance.Transformed(m, s);
        }

        static Func<Vector3d, Vector2f> UvF = p => new Vector2f((float)(p.x * 0.25), (float)((p.y + p.z) * 0.125));

        static Vector2d[] CornerUVs(Similarity s, out DMesh3 result)
        {
            DMesh3 a = Box(s, 0, 0, 0, 2, 2, 2, 1), b = Box(s, 1, 1, 1, 3, 3, 3, 2);
            var eb = new ExactMeshBoolean(a, b, ExactMeshBoolean.Operations.Difference) { TrackFaceProvenance = true };
            Assert.True(eb.Compute(), s.Name);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(eb.Result));
            CornerAttributes corners = MeshAttributeTransfer.EvaluateCorners(eb.Result, eb.ResultProvenance, new[] { a, b });
            Assert.NotNull(corners.UVs);
            result = eb.Result;
            return corners.UVs;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void MeshAttributeTransfer_CornerUVs_AllSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            Vector2d[] reference = CornerUVs(Similarity.Identity, out DMesh3 _), uvs = CornerUVs(s, out DMesh3 result);
            if (s.IsExact)
                Assert.Equal(reference, uvs);       // bit for bit
            // every frame: the corner UV is the linear field of the position in the original frame
            int n = 0;
            foreach (int tid in result.TriangleIndices()) {
                Index3i tv = result.GetTriangle(tid);
                for (int k = 0; k < 3; ++k) {
                    Vector2d uv = uvs[3 * tid + k];
                    Assert.True(MathUtil.IsFinite(uv.x) && MathUtil.IsFinite(uv.y), s.Name);
                    Vector3d p = s.Inverse(result.GetVertex(tv[k]));
                    Vector2f expected = UvF(p);
                    Assert.True(Math.Abs(uv.x - expected.x) < 1e-5 && Math.Abs(uv.y - expected.y) < 1e-5, $"{s.Name}: corner {tid}/{k} uv {uv} expected {expected}");
                    n++;
                }
            }
            Assert.True(n > 0);
        }
    }
}
