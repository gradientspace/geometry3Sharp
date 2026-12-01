using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The claims of docs/guides/analysis-and-queries.md that the contract audit (#1786 section 3) found without a test, or only partly pinned;
    /// each test names its claim. The claims that were tested already keep their tests (the mapping is in docs/qa/guide-claims.md).
    /// </summary>
    public class GuideAnalysisClaimsTests
    {
        // the closed outward surface of a set of unit voxels at integer positions
        static DMesh3 Voxels(IEnumerable<(int, int, int)> cells)
        {
            var set = new HashSet<(int, int, int)>(cells);
            var m = new DMesh3();
            var ids = new Dictionary<(int, int, int), int>();
            Func<Vector3d, int> vertex = (p) => {
                var key = ((int)Math.Round(p.x), (int)Math.Round(p.y), (int)Math.Round(p.z));
                if (!ids.TryGetValue(key, out int i)) { i = m.AppendVertex(new Vector3d(key.Item1, key.Item2, key.Item3)); ids[key] = i; }
                return i;
            };
            var dirs = new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) };
            foreach (var c in set.OrderBy(c => c))
                foreach (var d in dirs) {
                    if (set.Contains((c.Item1 + d.Item1, c.Item2 + d.Item2, c.Item3 + d.Item3))) continue;
                    Vector3d n = new Vector3d(d.Item1, d.Item2, d.Item3);
                    Vector3d ctr = new Vector3d(c.Item1 + 0.5, c.Item2 + 0.5, c.Item3 + 0.5) + 0.5 * n;
                    Vector3d u = Math.Abs(n.x) > 0 ? Vector3d.AxisY : Vector3d.AxisX, w = n.Cross(u);
                    int[] q = { vertex(ctr - 0.5 * u - 0.5 * w), vertex(ctr + 0.5 * u - 0.5 * w), vertex(ctr + 0.5 * u + 0.5 * w), vertex(ctr - 0.5 * u + 0.5 * w) };
                    m.AppendTriangle(q[0], q[1], q[2]); m.AppendTriangle(q[0], q[2], q[3]);
                }
            return m;
        }

        // Guide claim: analysis-and-queries#spatial-query-guarantees (winding number on the surface): reflex edges and corners above one half,
        // with the solid-angle fractions exactly: a 2 x 2 x 2 cube without one octant has a pure reflex corner (7/8) and reflex edges (3/4); its
        // outer corners are 1/8, its flat faces 1/2. In every frame that keeps the points on the surface (Similarity.All() without the rotations:
        // a rotated point is rounded off the rotated surface, where the value is that of a point beside it)
        public static IEnumerable<object[]> OnSurfaceFrames() => Similarity.All().Where(s => !s.IsRotated).Select(s => new object[] { s.Name });

        [Theory]
        [MemberData(nameof(OnSurfaceFrames))]
        public void Guide_WindingNumber_ReflexCornerAndEdge_AreTheSolidAngleFractions(string name)
        {
            Similarity s = Similarity.ByName(name);
            var cells = new List<(int, int, int)>();
            for (int x = 0; x < 2; ++x) for (int y = 0; y < 2; ++y) for (int z = 0; z < 2; ++z)
                if (!(x == 1 && y == 1 && z == 1)) cells.Add((x, y, z));
            DMesh3 m = Voxels(cells);
            Assert.True(m.IsClosed());
            var tree = new DMeshAABBTree3(Invariance.Transformed(m, s), true);
            var expected = new (Vector3d p, double w)[] {
                (new Vector3d(1, 1, 1), 0.875), (new Vector3d(1, 1, 1.5), 0.75), (new Vector3d(0, 0, 0), 0.125), (new Vector3d(1.5, 1, 1.5), 0.5) };
            foreach (var (p, w) in expected)
                Assert.Equal(w, tree.WindingNumber(s.Apply(p)));
        }

        // Guide claim: analysis-and-queries#spatial-query-guarantees: exactly 0 on a single triangle or a flat sheet (inside, on an edge, at a
        // vertex), in every frame that keeps the points on the surface (beside a sheet the value is about +-1/2)
        [Theory]
        [MemberData(nameof(OnSurfaceFrames))]
        public void Guide_WindingNumber_OnASingleTriangleOrAFlatSheet_IsExactlyZero(string name)
        {
            Similarity s = Similarity.ByName(name);
            var t = new DMesh3();
            int a = t.AppendVertex(new Vector3d(0, 0, 0)), b = t.AppendVertex(new Vector3d(2, 0, 0)), c = t.AppendVertex(new Vector3d(2, 2, 0)), d = t.AppendVertex(new Vector3d(0, 2, 0));
            t.AppendTriangle(a, b, c);
            DMesh3 sheet = new DMesh3(t);
            sheet.AppendTriangle(a, c, d);
            foreach (DMesh3 m in new[] { t, sheet }) {
                var tree = new DMeshAABBTree3(Invariance.Transformed(m, s), true);
                foreach (Vector3d p in new[] { new Vector3d(1.5, 0.5, 0), new Vector3d(1, 0, 0), new Vector3d(0, 0, 0), new Vector3d(1, 1, 0) })
                    Assert.Equal(0.0, tree.WindingNumber(s.Apply(p)));
            }
        }

        // Guide claim: analysis-and-queries#spatial-query-guarantees: FastWindingNumber is scale-free across 2^-200..2^200: the same bits as at unit
        // scale, for a point inside, one near the surface and one outside
        [Fact]
        public void Guide_FastWindingNumber_ScaleFree_SameBitsAcross2PowMinus200To2Pow200()
        {
            DMesh3 sphere = new Sphere3Generator_NormalizedCube() { EdgeVertices = 8 }.Generate().MakeDMesh();
            var points = new[] { new Vector3d(0.3, 0.2, -0.1), new Vector3d(0.95, 0.1, 0.05), new Vector3d(2.5, -1, 0.5) };
            var unit = new DMeshAABBTree3(sphere, true);
            double[] atUnit = points.Select(p => unit.FastWindingNumber(p)).ToArray();
            foreach (int k in new[] { -200, -100, -10, 10, 100, 200 }) {
                double f = Math.Pow(2, k);
                var scaled = new DMesh3(sphere);
                foreach (int v in scaled.VertexIndices().ToArray()) scaled.SetVertex(v, f * scaled.GetVertex(v));
                var tree = new DMeshAABBTree3(scaled, true);
                for (int i = 0; i < points.Length; ++i)
                    Assert.Equal(atUnit[i], tree.FastWindingNumber(f * points[i]));
            }
        }

        // Guide claim: analysis-and-queries#key-semantics (TryGetHeight): of several exact hits the lowest ID gives the height (both input orders)
        [Fact]
        public void Guide_TryGetHeight_OverlappingExactHits_TheLowestIdWins()
        {
            var low = new Triangle3d(new Vector3d(0, 0, 5), new Vector3d(10, 0, 5), new Vector3d(0, 10, 5));
            var high = new Triangle3d(new Vector3d(0, 0, 9), new Vector3d(10, 0, 9), new Vector3d(0, 10, 9));
            foreach (double tol in new[] { 0.0, 0.01 }) {
                Assert.True(new TriangleQuadtree2d(new[] { low, high }).TryGetHeight(new Vector2d(2, 2), out double h0, tol));
                Assert.Equal(5.0, h0);
                Assert.True(new TriangleQuadtree2d(new[] { high, low }).TryGetHeight(new Vector2d(2, 2), out double h1, tol));
                Assert.Equal(9.0, h1);
            }
        }

        // Guide claim: analysis-and-queries#key-semantics (TryGetHeight): the height stays within the triangle's z range, also at extreme
        // coordinates and heights (so it is finite for finite input; the ArithmeticException is a guard)
        [Theory]
        [InlineData(1e300, 1.0)]
        [InlineData(1e300, 1e300)]
        [InlineData(1.0, 1.7e308)]
        [InlineData(1e-300, 1.7e308)]
        public void Guide_TryGetHeight_ExtremeCoordinates_HeightWithinTheZRange(double xy, double z)
        {
            var tri = new Triangle3d(new Vector3d(0, 0, z), new Vector3d(xy, 0, -z), new Vector3d(0, xy, z));
            foreach (double tol in new[] { 0.0, 0.01 }) {
                Assert.True(new TriangleQuadtree2d(new[] { tri }).TryGetHeight(new Vector2d(0.25 * xy, 0.25 * xy), out double h, tol));
                Assert.True(h >= -z && h <= z && !double.IsInfinity(h) && !double.IsNaN(h), $"{h}");
            }
        }

        // Guide claim: analysis-and-queries#comparison (MeshDeviation): the statistics are area-weighted (each vertex by a third of the area of its
        // triangles): a quad of area 1 at height 1 and one of area 9 at height 2 over the plane z = 0 have the weighted mean 1.9 (unweighted 1.5)
        [Fact]
        public void Guide_MeshDeviation_Statistics_AreAreaWeighted()
        {
            var m = new DMesh3();
            Action<double, double, double> quad = (x0, size, z) => {
                int a = m.AppendVertex(new Vector3d(x0, 0, z)), b = m.AppendVertex(new Vector3d(x0 + size, 0, z));
                int c = m.AppendVertex(new Vector3d(x0 + size, size, z)), d = m.AppendVertex(new Vector3d(x0, size, z));
                m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            };
            quad(0, 1, 1);
            quad(5, 3, 2);
            var plane = new DMesh3();
            int p0 = plane.AppendVertex(new Vector3d(-50, -50, 0)), p1 = plane.AppendVertex(new Vector3d(50, -50, 0));
            int p2 = plane.AppendVertex(new Vector3d(50, 50, 0)), p3 = plane.AppendVertex(new Vector3d(-50, 50, 0));
            plane.AppendTriangle(p0, p1, p2); plane.AppendTriangle(p0, p2, p3);
            var dev = new MeshDeviation(m, plane);
            Assert.True(dev.Compute());
            Assert.Equal(1.9, Math.Abs(dev.Statistics.Mean), 12);
            Assert.Equal(1.5, Math.Abs(dev.VertexStatistics.Mean), 12);
        }

        // Guide claim: analysis-and-queries#key-metrics (MeshWallThickness nesting by parity): a shell inside an odd number of others is a cavity: of
        // three nested outward boxes the middle one (inside one) is reversed, the inner one (inside two) is a solid again: one shell counted
        [Fact]
        public void Guide_MeshWallThickness_ThreeNestedShells_OnlyTheOddDepthIsACavity()
        {
            DMesh3 m = new DMesh3();
            foreach (double size in new[] { 3.0, 2.0, 1.0 }) {
                DMesh3 box = new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(size, size, size)) }.Generate().MakeDMesh();
                MeshEditor.Append(m, box);
            }
            var w = new MeshWallThickness(m);
            Assert.True(w.OrientInvertedParts);
            Assert.Equal(1, w.ComponentsFlippedByNesting);
            // the middle box flipped: the inner and the middle one inward-facing would be two
            DMesh3 two = new DMesh3();
            foreach (double size in new[] { 3.0, 2.0 }) MeshEditor.Append(two, new TrivialBox3Generator { Box = new Box3d(Vector3d.Zero, new Vector3d(size, size, size)) }.Generate().MakeDMesh());
            Assert.Equal(1, new MeshWallThickness(two).ComponentsFlippedByNesting);
        }

        // Guide claim: analysis-and-queries#spatial-query-guarantees: a true triangle soup (boundary edges >= triangles and more than 64 triangles)
        // takes the floating-point solid-angle sum; 64 triangles do not; threshold queries on open meshes with at least 500 boundary edges use the
        // boundary clustering
        [Fact]
        public void Guide_WindingNumber_SoupAndBoundaryThresholds()
        {
            Assert.Equal(500, ExactWindingCache.BoundaryTreeMinEdges);
            Func<int, DMesh3> soup = (n) => {
                var rnd = new Random(19); var m = new DMesh3();
                for (int i = 0; i < n; ++i) {
                    Vector3d o = new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1);
                    Vector3d d1 = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5) * 0.2;
                    Vector3d d2 = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5) * 0.2;
                    m.AppendTriangle(m.AppendVertex(o), m.AppendVertex(o + d1), m.AppendVertex(o + d2));
                }
                return m;
            };
            Assert.False(new DMeshAABBTree3(soup(64), true).GetExactWindingCache().UseDirectSum);
            Assert.True(new DMeshAABBTree3(soup(65), true).GetExactWindingCache().UseDirectSum);
        }
    }
}
