using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Invariance of the parameterization and mesh-repair helpers over Similarity.All() / All2D() (scale and position matrix,
    /// docs/qa/scale-position-matrix.md, area 2): the 2^k frames must give the same result bit for bit, the other
    /// frames the same up to the coordinate resolution. Results are checked, not only the status.
    /// MeshLocalParam is not here: its exponential map is scale dependent (#1841).
    /// </summary>
    public class ParamHelperFramesTests
    {
        static DMesh3 Sphere(int ev = 6) => new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = ev }.Generate().MakeDMesh();

        // Symmetric inputs (the cube sphere, the torus grid) have exact ties in the shortest seams and the farthest-point seeds,
        // which rounding breaks differently in every frame; a smooth deterministic bump removes them.
        static DMesh3 Bumpy(DMesh3 mesh)
        {
            foreach (int v in mesh.VertexIndices().ToList()) {
                Vector3d p = mesh.GetVertex(v);
                mesh.SetVertex(v, p * (1 + 0.08 * Math.Sin(3.1 * p.x + 2.3 * p.y + 1.7 * p.z + 0.4)) + new Vector3d(0, 0, 0.05 * Math.Cos(2.9 * p.x - 1.3 * p.y)));
            }
            return mesh;
        }

        static void AssertFinite(DMesh3 mesh, string what) => Assert.True(Invariance.AllFinite(mesh), what + ": not finite");

        // ---- MeshDiscCut -------------------------------------------------------------------------------------------------

        static MeshDiscCut Cut(DMesh3 mesh, string what)
        {
            var cut = new MeshDiscCut(mesh);
            Assert.True(cut.Compute(), what + ": " + cut.Error);
            Assert.True(MeshDiscCut.IsDiscs(cut.CutMesh, out string why), what + ": " + why);
            AssertFinite(cut.CutMesh, what);
            return cut;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void MeshDiscCut_AllSimilarities_SameSeams(string name)
        {
            Similarity s = Similarity.ByName(name);
            foreach (var c in new (string n, DMesh3 mesh, int genus)[] { ("sphere", Bumpy(Sphere()), 0), ("torus", Bumpy(UVAtlasTests.Torus(2, 0.7, 24, 10)), 1) }) {
                MeshDiscCut reference = Cut(c.mesh, "identity " + c.n);
                MeshDiscCut cut = Cut(Invariance.Transformed(c.mesh, s), s.Name + " " + c.n);
                Assert.Equal(c.genus, cut.Genus);
                Assert.Equal(1, cut.Components);
                Assert.Equal(reference.SeamEdges.Count, cut.SeamEdges.Count);
                Assert.Equal(reference.CutMesh.TriangleCount, cut.CutMesh.TriangleCount);
                Assert.Equal(reference.CutMesh.VertexCount, cut.CutMesh.VertexCount);
                if (s.IsExact) {
                    Assert.Equal(reference.SeamEdges, cut.SeamEdges);
                    Assert.Equal(reference.SeamLength * s.Scale, cut.SeamLength);
                } else
                    Assert.True(Math.Abs(reference.SeamLength * s.Scale - cut.SeamLength) <= cut.SeamEdges.Count * 8 * s.Resolution(2) * s.Scale, $"{s.Name} {c.n}: seam length {cut.SeamLength / s.Scale} vs {reference.SeamLength}");
            }
        }

        [Fact]
        public void MeshDiscCut_ReuseOnOneInstance_GivesTheFreshResult()
        {
            DMesh3 mesh = UVAtlasTests.Torus(2, 0.7, 24, 10);
            var cut = new MeshDiscCut(mesh);
            Assert.True(cut.Compute());
            List<Index2i> first = new List<Index2i>(cut.SeamEdges);
            Assert.True(cut.Compute());
            Assert.Equal(first, cut.SeamEdges);
            Assert.Equal(1, cut.Genus);
        }

        // ---- MeshChartSegmentation ----------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void MeshChartSegmentation_AllSimilarities_SameCharts(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 mesh = Bumpy(Sphere(8));
            var reference = new MeshChartSegmentation(mesh);
            Assert.True(reference.Compute());
            DMesh3 moved = Invariance.Transformed(mesh, s);
            var seg = new MeshChartSegmentation(moved);
            Assert.True(seg.Compute());
            // every triangle has a chart, every chart is used, the charts respect the normal angle
            foreach (int t in moved.TriangleIndices())
                Assert.InRange(seg.TriangleChart[t], 0, seg.ChartCount - 1);
            Assert.Equal(seg.ChartCount, moved.TriangleIndices().Select(t => seg.TriangleChart[t]).Distinct().Count());
            Assert.True(seg.MaxAngle <= seg.MaxNormalAngle + 1e-6 || seg.ChartCount == seg.MaxCharts, $"{s.Name}: max angle {seg.MaxAngle}");
            if (s.IsExact) {
                Assert.Equal(reference.ChartCount, seg.ChartCount);
                Assert.Equal(reference.TriangleChart, seg.TriangleChart);
            } else {
                // the segmentation is a farthest-point / Lloyd iteration: a rounding-level change of the input may add or remove
                // a chart (measured: 15 vs 16 at scale 1e3 and when rotated), so the count is only compared with a margin
                Assert.InRange(seg.ChartCount, reference.ChartCount - 2, reference.ChartCount + 2);
            }
        }

        [Fact]
        public void MeshChartSegmentation_ReuseOnOneInstance_GivesTheFreshResult()
        {
            var seg = new MeshChartSegmentation(Bumpy(Sphere(8)));
            Assert.True(seg.Compute());
            int[] first = (int[])seg.TriangleChart.Clone();
            Assert.True(seg.Compute());
            Assert.Equal(first, seg.TriangleChart);
        }

        [Fact]
        public void ConeFlattening_ReuseOnOneInstance_GivesTheFreshResult()
        {
            var cf = new ConeFlattening(Sphere(6));
            Vector2d[] first = cf.Compute().UV;
            ParameterizationResult second = cf.Compute();
            Assert.True(second.Succeeded);
            Assert.Equal(first, second.UV);
        }

        // ---- ConeFlattening -----------------------------------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void ConeFlattening_AllSimilarities_SameFlattening(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 mesh = Sphere(6);
            var reference = new ConeFlattening(mesh);
            Assert.True(reference.Compute().Succeeded);
            var cf = new ConeFlattening(Invariance.Transformed(mesh, s));
            ParameterizationResult r = cf.Compute();
            Assert.True(r.Succeeded, s.Name + ": " + r.Error);
            Assert.All(r.UV, uv => Assert.True(MathUtil.IsFinite(uv.x) && MathUtil.IsFinite(uv.y)));
            Assert.Equal(reference.ConeVertices.Count, cf.ConeVertices.Count);
            Assert.Equal(reference.Result.UV.Length, r.UV.Length);
            // ScaleToSurfaceArea: the UV area is the surface area of the input, so the UVs scale with the mesh
            if (s.IsExact) {
                for (int i = 0; i < r.UV.Length; ++i)
                    Assert.True(r.UV[i] == reference.Result.UV[i] * s.Scale, $"{s.Name}: uv {i}");
            }
        }

        // ---- MeshRepairOrientation ----------------------------------------------------------------------------------------

        // two spheres: one inside out, both with a seeded share of reversed triangles (inconsistent edges)
        static DMesh3 TwoSpheres()
        {
            DMesh3 a = Sphere(6), b = Sphere(6);
            b.ReverseOrientation();
            MeshTransforms.Translate(b, new Vector3d(4, 0, 0));
            MeshEditor.Append(a, b);
            var rnd = new Random(5);
            foreach (int t in a.TriangleIndices().ToList())
                if (rnd.NextDouble() < 0.15) a.ReverseTriOrientation(t);
            return a;
        }

        static int InconsistentEdges(DMesh3 mesh)
        {
            int n = 0;
            foreach (int e in mesh.EdgeIndices()) {
                Index2i et = mesh.GetEdgeT(e);
                if (et.b == DMesh3.InvalidID) continue;
                Index2i ev = mesh.GetEdgeV(e);
                Index3i ta = mesh.GetTriangle(et.a), tb = mesh.GetTriangle(et.b);
                bool aFwd = Enumerable.Range(0, 3).Any(k => ta[k] == ev.a && ta[(k + 1) % 3] == ev.b);
                bool bFwd = Enumerable.Range(0, 3).Any(k => tb[k] == ev.a && tb[(k + 1) % 3] == ev.b);
                if (aFwd == bFwd) n++;
            }
            return n;
        }

        static void Orient(DMesh3 mesh)
        {
            var orient = new MeshRepairOrientation(mesh);
            orient.OrientComponents();
            orient.SolveGlobalOrientation();
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void MeshRepairOrientation_AllSimilarities_SameOrientation(string name)
        {
            Similarity s = Similarity.ByName(name);
            DMesh3 input = TwoSpheres();
            Assert.True(InconsistentEdges(input) > 0);
            DMesh3 reference = new DMesh3(input);
            Orient(reference);
            Assert.Equal(0, InconsistentEdges(reference));
            Assert.True(Invariance.Volume(reference) > 7, "two outward unit spheres have a volume of about 8");

            DMesh3 mesh = Invariance.Transformed(input, s);
            Orient(mesh);
            AssertFinite(mesh, s.Name);
            Assert.Equal(0, InconsistentEdges(mesh));
            Assert.True(mesh.IsClosed(), s.Name);
            Assert.Equal(reference.TriangleCount, mesh.TriangleCount);
            double volume = Invariance.Volume(mesh) / (s.Scale * s.Scale * s.Scale);
            Assert.True(Math.Abs(volume - Invariance.Volume(reference)) <= 12 * s.Resolution(3) * 25, $"{s.Name}: volume {volume} vs {Invariance.Volume(reference)}");
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference, Invariance.MappedBack(mesh, s)));
        }

        // ---- MeshLoopClosure ----------------------------------------------------------------------------------------------

        // Frame3f stores float: the plane origin is rounded to float, which is exact only for dyadic coordinates. The sphere
        // centre and the plane are dyadic, so the frames whose images of them are exact floats (identity, UTM, the 2^k scales,
        // and the rotated frame, whose rounding is a few 1e-8 of the origin) give a plane at the intended place; the frames with
        // a decimal scale and a translation (rotated, scale 1e-3, utm) round the origin by up to 0.3 units and are left out.
        static DMesh3 ClosedFlat(Similarity s)
        {
            Vector3d c = new Vector3d(0.125, 0.5, 0.75);
            DMesh3 m = Defects.Sphere(c, 1, 8);
            foreach (int t in m.TriangleIndices().ToList())
                if (m.GetTriCentroid(t).z > c.z + 0.6) m.RemoveTriangle(t, true, false);
            m = new DMesh3(m, true);
            m = Invariance.Transformed(m, s);
            Vector3d origin = s.Apply(c + new Vector3d(0, 0, 1.25));
            var plane = new Frame3f((Vector3f)origin, (Vector3f)s.ApplyDirection(Vector3d.AxisZ), 1);
            var close = new MeshLoopClosure(m, new MeshBoundaryLoops(m).Loops[0]) { FlatClosePlane = plane };
            Assert.True(close.Close(), s.Name);
            return m;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names), MemberType = typeof(Similarity))]
        public void MeshLoopClosure_AllSimilarities_SameClosedMesh(string name)
        {
            Similarity s = Similarity.ByName(name);
            if (s == Similarity.RotatedUtmMillimetre) return;     // the float plane origin is rounded by 0.3 units there (see above)
            DMesh3 reference = ClosedFlat(Similarity.Identity);
            DMesh3 closed = ClosedFlat(s);
            AssertFinite(closed, s.Name);
            ResultChecks.AssertValid(closed, s.Name);
            Assert.Equal(reference.TriangleCount, closed.TriangleCount);
            Assert.Equal(reference.VertexCount, closed.VertexCount);
            Assert.True(closed.IsClosed(), s.Name);
            DMesh3 back = Invariance.MappedBack(closed, s);
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference, back));
            else
                Assert.True(Invariance.VertexDistance(reference, back) <= 1e-5, s.Name + ": " + Invariance.VertexDistance(reference, back));
        }

        // ---- MeshInsertUVPolyCurve ----------------------------------------------------------------------------------------

        static DMesh3 PlaneGrid(Similarity s, int n)
        {
            var m = new DMesh3();
            for (int j = 0; j <= n; ++j)
                for (int i = 0; i <= n; ++i)
                    m.AppendVertex(s.Apply(new Vector3d(i / (double)n, j / (double)n, 0)));
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                    m.AppendTriangle(a, c, b); m.AppendTriangle(b, c, d);
                }
            return m;
        }

        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void MeshInsertUVPolyCurve_AllSimilarities2D_SameInsertion(string name)
        {
            Similarity s = Similarity.ByName(name);
            Vector2d[] curve = { new Vector2d(0.13, 0.21), new Vector2d(0.52, 0.64), new Vector2d(0.87, 0.35) };
            DMesh3 reference = PlaneGrid(Similarity.Identity, 6);
            var refInsert = new MeshInsertUVPolyCurve(reference, new PolyLine2d(curve) ) { PointF = v => reference.GetVertex(v).xy };
            Assert.True(refInsert.Apply());

            DMesh3 mesh = PlaneGrid(s, 6);
            var path = new PolyLine2d(curve.Select(p => s.Apply2d(p)).ToArray());
            var insert = new MeshInsertUVPolyCurve(mesh, path) { PointF = v => mesh.GetVertex(v).xy };
            Assert.True(insert.Apply(), s.Name);
            AssertFinite(mesh, s.Name);
            ResultChecks.AssertValid(mesh, s.Name);
            Assert.Equal(reference.TriangleCount, mesh.TriangleCount);
            Assert.Equal(refInsert.CurveVertices.Length, insert.CurveVertices.Length);
            // every curve vertex is at its input point
            for (int k = 0; k < curve.Length; ++k) {
                Vector2d at = s.Inverse2d(mesh.GetVertex(insert.CurveVertices[k]).xy);
                Assert.True(at.Distance(curve[k]) <= 1e-6, $"{s.Name}: curve vertex {k} at {at}, expected {curve[k]}");
            }
            if (s.IsExact)
                Assert.Equal("", Invariance.Difference(reference, Invariance.MappedBack(mesh, s)));
        }
    }
}
