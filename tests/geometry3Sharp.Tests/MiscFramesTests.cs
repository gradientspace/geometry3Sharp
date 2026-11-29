using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Frame invariance of the matrix rows that had no test (scale and position matrix, docs/qa/scale-position-matrix.md, area 6):
    /// IntrTriangle2Triangle2, TriangulatedPolygonGenerator, RayIntersection, DSubmesh3, LaplacianMeshSmoother.
    /// ClothSimulationFilter is not here: its gravity step and convergence threshold are absolute lengths (#1854).
    /// MeshValidation is purely topological (indices only): no position enters, so there is no frame to test.
    /// </summary>
    public class MiscFramesTests
    {
        static double Tol(Similarity s, double terms = 8) => terms * s.Resolution(3);

        // ---- IntrTriangle2Triangle2 ---------------------------------------------------------------------------------------

        static Triangle2d T(Similarity s, params double[] c) =>
            new Triangle2d(s.Apply2d(new Vector2d(c[0], c[1])), s.Apply2d(new Vector2d(c[2], c[3])), s.Apply2d(new Vector2d(c[4], c[5])));

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void IntrTriangle2Triangle2_AllSimilarities2D_SameIntersection(string name)
        {
            Similarity s = Similarity.ByName(name);
            double[] a = { 0, 0, 2, 0, 0, 2 }, b = { 0.5, 0.3, 2.5, 0.4, 0.6, 2.2 };      // overlapping triangles
            double[] far = { 3, 3, 4, 3, 3, 4 };                                       // disjoint
            double[] touch = { 2, 0, 3, 0, 2, 1 };                                      // shares the vertex (2, 0) with a

            var reference = new IntrTriangle2Triangle2(T(Similarity.Identity, a), T(Similarity.Identity, b));
            Assert.True(reference.Find());
            var hit = new IntrTriangle2Triangle2(T(s, a), T(s, b));
            Assert.True(hit.Test(), s.Name);
            Assert.True(hit.Find(), s.Name);
            Assert.Equal(reference.Quantity, hit.Quantity);
            Assert.Equal(reference.Type, hit.Type);
            // the polygon of the overlap, mapped back, has the vertices of the identity frame (the same order)
            for (int i = 0; i < reference.Quantity; ++i) {
                Vector2d back = s.Inverse2d(hit.Points[i]);
                if (s.IsExact) Assert.True(back == reference.Points[i], $"{s.Name}: point {i}");
                else Assert.True(back.Distance(reference.Points[i]) <= Tol(s), $"{s.Name}: point {i} {back} vs {reference.Points[i]}");
            }
            Assert.False(new IntrTriangle2Triangle2(T(s, a), T(s, far)).Test(), s.Name);
            Assert.False(new IntrTriangle2Triangle2(T(s, a), T(s, far)).Find(), s.Name);
        }

        // ---- TriangulatedPolygonGenerator ---------------------------------------------------------------------------------

        static GeneralPolygon2d Ring(Similarity s)
        {
            var outer = new Polygon2d();
            for (int i = 0; i < 24; ++i) { double a = 2 * Math.PI * i / 24; outer.AppendVertex(s.Apply2d(new Vector2d(2 * Math.Cos(a), 1.5 * Math.Sin(a)))); }
            var hole = new Polygon2d();
            for (int i = 0; i < 12; ++i) { double a = -2 * Math.PI * i / 12; hole.AppendVertex(s.Apply2d(new Vector2d(0.3 + 0.6 * Math.Cos(a), 0.1 + 0.5 * Math.Sin(a)))); }
            var poly = new GeneralPolygon2d(outer);
            poly.AddHole(hole);
            return poly;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void TriangulatedPolygonGenerator_AllSimilarities2D_SameTriangulation(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 reference = new TriangulatedPolygonGenerator() { Polygon = Ring(Similarity.Identity) }.Generate().MakeDMesh();
            double refArea = Invariance.Area(reference);
            Assert.InRange(refArea, 0.9 * (Math.PI * 2 * 1.5 - Math.PI * 0.6 * 0.5), 1.01 * Math.PI * 2 * 1.5);
            DMesh3 mesh = new TriangulatedPolygonGenerator() { Polygon = Ring(s) }.Generate().MakeDMesh();
            Assert.True(Invariance.AllFinite(mesh), s.Name);
            Assert.True(mesh.CheckValidity(true, FailMode.ReturnOnly), s.Name);
            Assert.Equal(reference.TriangleCount, mesh.TriangleCount);
            Assert.Equal(reference.VertexCount, mesh.VertexCount);
            // the polygon (outer minus hole) is covered exactly: the area is the polygon's, in every frame
            double area = Invariance.Area(mesh) / (s.Scale * s.Scale);
            Assert.True(Math.Abs(area - refArea) <= 1e-9 * refArea + 8 * s.Resolution(3) * 10, $"{s.Name}: area {area} vs {refArea}");
        }

        // ---- RayIntersection ----------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void RayIntersection_SphereSigned_AllSimilarities(string name)
        {
            Similarity s = Similarity.ByName(name);
            Vector3d o = new Vector3d(-3, 0.2, 0.1), d = new Vector3d(1, 0.05, 0.02).Normalized, c = new Vector3d(0.1, 0, 0);
            Vector3d o0 = o, d0 = d, c0 = c;
            Assert.True(RayIntersection.SphereSigned(ref o0, ref d0, ref c0, 1.2, out double t0));
            Vector3d os = s.Apply(o), ds = s.ApplyDirection(d), cs = s.Apply(c);
            Assert.True(RayIntersection.SphereSigned(ref os, ref ds, ref cs, 1.2 * s.Scale, out double t));
            if (s.IsExact) Assert.Equal(t0 * s.Scale, t);
            else Assert.True(Math.Abs(t / s.Scale - t0) <= Tol(s, 32), $"{s.Name}: {t / s.Scale} vs {t0}");
            // a ray that misses
            Vector3d om = s.Apply(new Vector3d(-3, 5, 0));
            Assert.False(RayIntersection.SphereSigned(ref om, ref ds, ref cs, 1.2 * s.Scale, out double _), s.Name);
        }

        // ---- DSubmesh3 ----------------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void DSubmesh3_AllSimilarities_SameSubmesh(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 baseMesh = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 6 }.Generate().MakeDMesh();
            int[] tris = baseMesh.TriangleIndices().Where(t => baseMesh.GetTriCentroid(t).z > 0.1).ToArray();
            var reference = new DSubmesh3(baseMesh, tris) { ComputeTriMaps = true };
            DMesh3 moved = Invariance.Transformed(baseMesh, s);
            var sub = new DSubmesh3(moved, tris) { ComputeTriMaps = true };
            Assert.Equal(reference.SubMesh.TriangleCount, sub.SubMesh.TriangleCount);
            Assert.Equal(reference.SubMesh.VertexCount, sub.SubMesh.VertexCount);
            Assert.Equal(reference.SubMesh.IsClosed(), sub.SubMesh.IsClosed());
            Assert.Equal(MeshIterators.BoundaryEdges(reference.SubMesh).Count(), MeshIterators.BoundaryEdges(sub.SubMesh).Count());
            // submesh vertices are the base vertices, bit for bit, in every frame
            foreach (int v in sub.SubMesh.VertexIndices())
                Assert.True(sub.SubMesh.GetVertex(v) == moved.GetVertex(sub.MapVertexToBaseMesh(v)), s.Name);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference.SubMesh, Invariance.MappedBack(sub.SubMesh, s)));
        }

        // ---- LaplacianMeshSmoother ----------------------------------------------------------------------------------------

        static DMesh3 BumpSheet(Similarity s, out int[] fixedV)
        {
            int n = 12;
            var m = new DMesh3();
            for (int j = 0; j <= n; ++j) for (int i = 0; i <= n; ++i) {
                double x = i / (double)n, y = j / (double)n;
                m.AppendVertex(new Vector3d(x, y, 0.2 * Math.Sin(7 * x) * Math.Cos(5 * y) + 0.03 * Math.Sin(31 * x + 17 * y)));
            }
            for (int j = 0; j < n; ++j) for (int i = 0; i < n; ++i) {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                m.AppendTriangle(a, c, b); m.AppendTriangle(b, c, d);
            }
            fixedV = m.VertexIndices().Where(v => m.IsBoundaryVertex(v)).ToArray();
            return Invariance.Transformed(m, s);
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void LaplacianMeshSmoother_AllSimilarities_SameSmoothedMesh(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 reference = BumpSheet(Similarity.Identity, out int[] fixedV);
            var smoother = new LaplacianMeshSmoother(reference);
            foreach (int v in fixedV) smoother.SetConstraint(v, reference.GetVertex(v), 100.0);
            Assert.True(smoother.SolveAndUpdateMesh());
            Assert.True(Invariance.AllFinite(reference));

            DMesh3 mesh = BumpSheet(s, out int[] _);
            var sm = new LaplacianMeshSmoother(mesh);
            foreach (int v in fixedV) sm.SetConstraint(v, mesh.GetVertex(v), 100.0);
            Assert.True(sm.SolveAndUpdateMesh(), s.Name);
            Assert.True(Invariance.AllFinite(mesh), s.Name);
            DMesh3 back = Invariance.MappedBack(mesh, s);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference, back));
            else
                // the solution is a conjugate-gradient result: a rotation changes it by the solver tolerance (measured 3e-4 and 4e-4 of the size)
                Assert.True(Invariance.VertexDistance(reference, back) <= 2e-3 + Tol(s, 64), $"{s.Name}: {Invariance.VertexDistance(reference, back)}");
        }
    }
}
