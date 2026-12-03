using System;
using System.Collections.Generic;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1799: a vertex whose triangles all have exactly zero area has no normal of its own. It used to refuse the whole mesh
    /// (InvalidMesh, so QuadRemesher reported FieldFailed); it now takes its normal from its neighbours and gets a field like any
    /// other vertex. A whole component without any usable triangle is still refused.
    /// </summary>
    public class CrossFieldDegenerateVertexTests
    {
        static readonly object gate = new object();
        static DMesh3 surface;

        // the marching cubes surface of #1798 (the union of two spheres, 14 slivers round to zero area in the rotated, scale 1e-3, utm frame)
        static DMesh3 Surface()
        {
            lock (gate) {
                if (surface == null) {
                    var u = new ImplicitNaryUnion3d { Children = new List<BoundedImplicitFunction3d> {
                        new ImplicitSphere3d { Origin = Vector3d.Zero, Radius = 0.6 },
                        new ImplicitSphere3d { Origin = new Vector3d(0.7, 0.2, 0.1), Radius = 0.5 } } };
                    var mc = new MarchingCubes { Implicit = u, Bounds = u.Bounds().Expanded(0.1), CubeSize = 0.05, ParallelCompute = false };
                    mc.Generate();
                    surface = mc.Mesh;
                }
                return new DMesh3(surface);
            }
        }

        // a gentle 8 x 8 patch with dyadic coordinates (every product below is exact) and one extra vertex m in the middle of a boundary edge,
        // joined by one triangle of exactly zero area: m has no usable triangle (the field there can only come from its neighbours)
        static DMesh3 PatchWithDegenerateVertex(out int m)
        {
            DMesh3 mesh = CrossFieldShapes.OpenPatch(8);
            foreach (int v in mesh.VertexIndices()) {
                Vector3d p = mesh.GetVertex(v);
                mesh.SetVertex(v, new Vector3d(p.x, p.y, Math.Round(p.z * 1024) / 1024));
            }
            Vector3d a = mesh.GetVertex(3), b = mesh.GetVertex(4);       // the bottom row: vertex ids 0..8
            m = mesh.AppendVertex((a + b) * 0.5);
            mesh.AppendTriangle(4, 3, m);                                  // opposite to the neighbouring triangle (3, 4, ..) along the edge (3, 4)
            return mesh;
        }

        static void AssertSameVector(Vector3d x, Vector3d y)
        {
            for (int k = 0; k < 3; ++k) Assert.Equal(BitConverter.DoubleToInt64Bits(x[k]), BitConverter.DoubleToInt64Bits(y[k]));
        }

        static void CheckAllVerticesHaveAField(CrossField cf)
        {
            foreach (int v in cf.Mesh.VertexIndices()) {
                Assert.True(cf.HasField(v), "vertex " + v);
                Vector3d n = cf.VertexNormal(v);
                Assert.True(n.IsFinite);
                Assert.Equal(1, n.Length, 9);
                for (int k = 0; k < 4; ++k) {
                    Vector3d d = cf.VertexDirection(v, k);
                    Assert.True(d.IsFinite, "vertex " + v + " direction " + k);
                    Assert.Equal(1, d.Length, 9);
                    Assert.Equal(0, d.Dot(n), 9);
                }
            }
        }

        [Fact]
        public void MarchingCubesSurface_InTheExtremeFrame_HasAFieldAtEveryVertex()
        {
            DMesh3 m = Invariance.Transformed(Surface(), Similarity.RotatedUtmMillimetre);
            var cf = new CrossField(m);
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            Assert.Null(cf.Error);
            CheckAllVerticesHaveAField(cf);
        }

        [Fact]
        public void MarchingCubesSurface_InTheExtremeFrame_IsQuadRemeshed()
        {
            Similarity sim = Similarity.RotatedUtmMillimetre;
            var qr = new QuadRemesher(Invariance.Transformed(Surface(), sim)) { TargetEdgeLength = sim.Scale * 0.1 };
            qr.Compute();
            Assert.True(qr.Status == QuadRemeshStatus.Success, qr.Status + " " + qr.Error);
            Assert.Equal(CrossFieldStatus.Success, qr.FieldStatus);
            PolyMeshMetrics pm = PolyMeshMetrics.Compute(qr.Result);
            Assert.True(pm.IsManifold);
            Assert.Equal(0, pm.BoundaryVertices);
            Assert.Equal(2, pm.EulerCharacteristic);
            for (int v = 0; v < qr.Result.VertexCount; ++v) Assert.True(qr.Result.GetVertex(v).IsFinite);
        }

        [Fact]
        public void VertexOfZeroAreaTrianglesOnly_GetsAFieldFromItsNeighbours()
        {
            int m;
            DMesh3 mesh = PatchWithDegenerateVertex(out m);
            Assert.Equal(0, mesh.GetTriArea(mesh.TriangleCount - 1));
            var cf = new CrossField(mesh);
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            CheckAllVerticesHaveAField(cf);
            Assert.True(cf.HasField(m));
            // the frame of m is that of its neighbours: its normal is the mean of theirs, up
            Assert.True(cf.VertexNormal(m).z > 0.9);
        }

        [Fact]
        public void ChainOfVerticesWithZeroAreaTrianglesOnly_GetsFieldsRoundByRound()
        {
            // m2 is next to the vertex 4 that has a normal; m3 only touches m and m2, which have none in the first round
            int m;
            DMesh3 mesh = PatchWithDegenerateVertex(out m);
            Vector3d a = mesh.GetVertex(3), b = mesh.GetVertex(4);
            int m2 = mesh.AppendVertex(a + (b - a) * 0.75), m3 = mesh.AppendVertex(a + (b - a) * 0.25);
            mesh.AppendTriangle(4, m, m2);
            mesh.AppendTriangle(m2, m, m3);
            for (int t = mesh.TriangleCount - 3; t < mesh.TriangleCount; ++t) Assert.Equal(0, mesh.GetTriArea(t));
            var cf = new CrossField(mesh);
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            CheckAllVerticesHaveAField(cf);
            Assert.True(cf.VertexNormal(m3).z > 0.9);
            // the rounds work on a snapshot: m has the mean of the normals of 3 and 4 (round 1), m2 the normal of 4 alone (round 1: m has none yet),
            // m3 the mean of m and m2 (round 2), bit for bit; a mutant that lets the normals travel several hops per round differs
            Vector3d n3 = cf.VertexNormal(3), n4 = cf.VertexNormal(4);
            AssertSameVector((n3 + n4) / (n3 + n4).Length, cf.VertexNormal(m));
            AssertSameVector(n4 / n4.Length, cf.VertexNormal(m2));
            Vector3d s3 = cf.VertexNormal(m) + cf.VertexNormal(m2);
            AssertSameVector(s3 / s3.Length, cf.VertexNormal(m3));
        }

        public static IEnumerable<object[]> Frames() => Similarity.Names();

        [Theory, MemberData(nameof(Frames))]
        public void VertexOfZeroAreaTrianglesOnly_IsInvariantUnderSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            int m;
            DMesh3 mesh = PatchWithDegenerateVertex(out m);
            var a = new CrossField(mesh);
            Assert.Equal(CrossFieldStatus.Success, a.Compute());
            var b = new CrossField(Invariance.Transformed(mesh, s));
            Assert.Equal(CrossFieldStatus.Success, b.Compute());
            CheckAllVerticesHaveAField(b);
            foreach (int v in mesh.VertexIndices()) {
                if (s.IsExact)      // a power of two: the same angles bit for bit
                    Assert.Equal(BitConverter.DoubleToInt64Bits(a.VertexAngle(v)), BitConverter.DoubleToInt64Bits(b.VertexAngle(v)));
                else {              // rotated, translated, scaled: the same cross up to rounding
                    // (the extreme frame rounds the coordinates, 5.7e6 with a model of size 1e-3: the triangle (4, 3, m) keeps an area of 4.3e-19, which
                    // is not degenerate, so m has the normal of its own sliver and never takes the new path: its direction is only approximate)
                    if (v == m && s == Similarity.RotatedUtmMillimetre) continue;
                    Vector3d da = s.ApplyDirection(a.VertexDirection(v)).Normalized, db = b.VertexDirection(v);
                    double c = Math.Min(1, Math.Abs(da.Dot(db)));
                    double th = Math.Acos(c);
                    double angle = Math.Min(th, Math.PI / 2 - th);
                    Assert.True(angle < 1e-3, name + " vertex " + v + ": " + angle);
                }
            }
        }

        [Fact]
        public void Compute_Twice_GivesTheSameField()
        {
            int m;
            var cf = new CrossField(PatchWithDegenerateVertex(out m));
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            var first = new List<long>();
            foreach (int v in cf.Mesh.VertexIndices()) first.Add(BitConverter.DoubleToInt64Bits(cf.VertexAngle(v)));
            Assert.Equal(CrossFieldStatus.Success, cf.Compute());
            int i = 0;
            foreach (int v in cf.Mesh.VertexIndices()) Assert.Equal(first[i++], BitConverter.DoubleToInt64Bits(cf.VertexAngle(v)));
        }

        [Fact]
        public void ComponentOfZeroAreaTrianglesOnly_IsStillRefused()
        {
            DMesh3 mesh = CrossFieldShapes.UnitSphere();
            int a = mesh.AppendVertex(new Vector3d(5, 0, 0)), b = mesh.AppendVertex(new Vector3d(6, 0, 0)), c = mesh.AppendVertex(new Vector3d(7, 0, 0));
            mesh.AppendTriangle(a, b, c);
            var cf = new CrossField(mesh);
            Assert.Equal(CrossFieldStatus.InvalidMesh, cf.Compute());
            Assert.Contains("only degenerate triangles", cf.Error);
        }
    }
}
