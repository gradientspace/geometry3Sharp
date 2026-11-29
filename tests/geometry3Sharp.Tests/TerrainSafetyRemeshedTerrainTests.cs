using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1898: TerrainSafetyLines (AlongSurface) left triangles of exactly zero area in RemeshedTerrain: a collapse along a constrained break
    /// line or the band's boundary left three collinear corners, all fixed, that no later pass removed (the remesher refused flat collapses
    /// only with PreventNormalFlips or MinTriangleQuality). PolyhedralGeodesicDistance refused the mesh (DegenerateTriangles), and the heat
    /// method had no cotangent weights there. The rough terrain of #1833 (81 x 81 grid of 1 m cells), one source at its middle.
    /// </summary>
    public class TerrainSafetyRemeshedTerrainTests : IClassFixture<TerrainSafetyRemeshedTerrainTests.IdentityRun>
    {
        readonly ITestOutputHelper output;
        readonly IdentityRun identity;
        public TerrainSafetyRemeshedTerrainTests(ITestOutputHelper output, IdentityRun identity) { this.output = output; this.identity = identity; }

        static DMesh3 Terrain(Func<Vector3d, Vector3d> f = null, int n = 81)
        {
            var rnd = new Random(5);
            double a = rnd.NextDouble() * 6, b = rnd.NextDouble() * 6, c = rnd.NextDouble() * 6;
            var m = new DMesh3();
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i) {
                    var p = new Vector3d(i, j, 3 * PortableMath.Sin(.9 * i + a) * PortableMath.Cos(.8 * j + b) + 1.5 * PortableMath.Sin(2.1 * i + 1.3 * j + c));
                    m.AppendVertex(f == null ? p : f(p));
                }
            for (int j = 0; j + 1 < n; ++j)
                for (int i = 0; i + 1 < n; ++i) {
                    int p = j * n + i;
                    m.AppendTriangle(p, p + 1, p + n + 1);
                    m.AppendTriangle(p, p + n + 1, p + n);
                }
            return m;
        }

        const int Source = 40 * 81 + 40;

        // exactly collinear corners: all three coordinate-plane projections have an exactly zero orientation (no epsilon)
        internal static bool HasZeroArea(DMesh3 m, int t)
        {
            Index3i tv = m.GetTriangle(t);
            Vector3d a = m.GetVertex(tv.a), b = m.GetVertex(tv.b), c = m.GetVertex(tv.c);
            return ExactPredicates.Orient2d(new Vector2d(a.x, a.y), new Vector2d(b.x, b.y), new Vector2d(c.x, c.y)) == 0
                && ExactPredicates.Orient2d(new Vector2d(a.y, a.z), new Vector2d(b.y, b.z), new Vector2d(c.y, c.z)) == 0
                && ExactPredicates.Orient2d(new Vector2d(a.z, a.x), new Vector2d(b.z, b.x), new Vector2d(c.z, c.x)) == 0;
        }

        static TerrainSafetyLines Run(DMesh3 terrain, Vector3d source, double sd)
        {
            var sl = new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { source } }, sd) { Mode = TerrainSafetyLines.Modes.AlongSurface };
            Assert.True(sl.Compute(), sl.Status.ToString());
            Assert.NotNull(sl.RemeshedTerrain);
            return sl;
        }

        // the repro of the issue at SD 5 and 12: no triangle of zero area, PolyhedralGeodesicDistance accepts the mesh; and the line still keeps
        // its distance: at every line point the exact polyhedral geodesic distance from the source vertex is the level of the line (SafetyDistance
        // plus the default margin of 0.35 h) to within one edge length h
        [Theory]
        [InlineData(5.0)]
        [InlineData(12.0)]
        public void RemeshedTerrain_HasNoZeroAreaTriangle_AndTheLineKeepsItsDistance(double sd)
        {
            DMesh3 terrain = Terrain();
            TerrainSafetyLines sl = Run(terrain, terrain.GetVertex(Source), sd);
            DMesh3 mesh = sl.RemeshedTerrain;
            Assert.Equal(0, mesh.TriangleIndices().Count(t => HasZeroArea(mesh, t)));

            int src = mesh.VertexIndices().OrderBy(v => mesh.GetVertex(v).DistanceSquared(terrain.GetVertex(Source))).First();
            var pg = new PolyhedralGeodesicDistance(mesh);
            Assert.Equal(PolyhedralGeodesicStatus.Ok, pg.Compute(new[] { src }));

            double h = sd / 8, level = sd + 0.35 * h, maxError = 0;
            var tree = new DMeshAABBTree3(mesh, true);
            int points = 0;
            Assert.NotEmpty(sl.Lines);
            foreach (List<Vector3d> line in sl.Lines)
                foreach (Vector3d p in line) {
                    int tid = tree.FindNearestTriangle(p);
                    Index3i tv = mesh.GetTriangle(tid);
                    Vector3d bary = MathUtil.BarycentricCoords(p, mesh.GetVertex(tv.a), mesh.GetVertex(tv.b), mesh.GetVertex(tv.c));
                    double d = bary.x * pg.Distance[tv.a] + bary.y * pg.Distance[tv.b] + bary.z * pg.Distance[tv.c];
                    maxError = Math.Max(maxError, Math.Abs(d - level));
                    points++;
                }
            output.WriteLine($"SD {sd}: {points} line points, largest |exact geodesic - level| {maxError:F4} (h = {h})");
            Assert.True(points > 50);
            Assert.True(maxError <= h, "largest deviation of the line from the level: " + maxError);
        }

        // the frame tests use a 31 x 31 part of the terrain (the time rule; the same rough surface), the source at its middle; the run of the
        // identity at SD 5 is shared by the frames: computed once, in the class fixture (outside the time of every test)
        const int SmallN = 31, SmallSource = 15 * SmallN + 15;
        public sealed class IdentityRun
        {
            public readonly TerrainSafetyLines Value;
            public IdentityRun() { DMesh3 unit = Terrain(null, SmallN); Value = Run(unit, unit.GetVertex(SmallSource), 5); }
        }

        // terrain is z-up (the band is cut by horizontal distance): a rotated frame is rotated about z only
        static Similarity ZUp(Similarity s) =>
            s.IsRotated ? new Similarity(s.Name + " (about z)", s.Scale, Matrix3d.AxisAngleD(Vector3d.AxisZ, 31), s.Translation) : s;

        // over Similarity.All() (rotations about z), on the 31 x 31 part: no zero-area triangle in any frame (PolyhedralGeodesicDistance, exact and
        // slow at UTM coordinates, is run at the identity and in the repro test above), the band and the line of the identity bit for bit (scaled)
        // under 2^k, and otherwise the same line to rounding (length within 1 %, points within h / 2). Without "rotated, scale 1e-3, utm": there
        // (1e-3 m cells at 5.7e6 m) the remesh keeps a zero-length interior edge with two zero-area triangles on it, on master too (#1921)
        [Theory]
        [MemberData(nameof(Similarity.NamesExceptExtremeFrame), MemberType = typeof(Similarity))]
        public void RemeshedTerrain_IsCleanInEveryFrame(string name)
        {
            Similarity s = ZUp(Similarity.ByName(name));
            DMesh3 terrain = Terrain(s.Apply, SmallN);
            TerrainSafetyLines sl = Run(terrain, terrain.GetVertex(SmallSource), s.ApplyLength(5));
            DMesh3 mesh = sl.RemeshedTerrain;
            Assert.True(mesh.TriangleIndices().All(t => !HasZeroArea(mesh, t)), name + ": a triangle of zero area");
            if (s == Similarity.Identity) {
                var pg = new PolyhedralGeodesicDistance(mesh);
                Assert.Equal(PolyhedralGeodesicStatus.Ok, pg.Compute(new[] { mesh.VertexIndices().First() }));
                return;
            }
            TerrainSafetyLines reference = identity.Value;
            var back = sl.Lines.Select(l => l.Select(s.Inverse).ToList()).ToList();
            if (s.IsExact) {
                Assert.Equal("", Invariance.Difference(reference.RemeshedTerrain, Invariance.MappedBack(mesh, s)));
                Assert.Equal(reference.Lines.Count, back.Count);
                for (int i = 0; i < back.Count; ++i) Assert.Equal(reference.Lines[i], back[i]);
            } else {
                Func<List<Vector3d>, double> length = l => { double sum = 0; for (int i = 1; i < l.Count; ++i) sum += l[i].Distance(l[i - 1]); return sum; };
                double l0 = reference.Lines.Sum(length), l1 = back.Sum(length);
                Assert.True(Math.Abs(l1 - l0) < 0.01 * l0, name + ": line length " + l1 + " vs " + l0);
                double dev = 0;
                foreach (var line in back)
                    foreach (Vector3d p in line) {
                        double best = double.MaxValue;
                        foreach (var other in reference.Lines)
                            for (int k = 0; k + 1 < other.Count; ++k) best = Math.Min(best, Math.Sqrt(new Segment3d(other[k], other[k + 1]).DistanceSquared(p)));
                        dev = Math.Max(dev, best);
                    }
                Assert.True(dev < 0.5 * 5 / 8.0, name + ": lines " + dev + " m apart");
            }
        }

        // reuse: Compute twice on one instance gives the same band and the same lines, bit for bit
        [Fact]
        public void Compute_IsReusable()
        {
            DMesh3 terrain = Terrain(null, SmallN);
            var sl = new TerrainSafetyLines(terrain, new[] { new List<Vector3d> { terrain.GetVertex(SmallSource) } }, 5) { Mode = TerrainSafetyLines.Modes.AlongSurface };
            Assert.True(sl.Compute());
            DMesh3 first = new DMesh3(sl.RemeshedTerrain);
            var lines = sl.Lines.Select(l => l.ToList()).ToList();
            Assert.True(sl.Compute());
            Assert.Equal("", Invariance.Difference(first, sl.RemeshedTerrain));
            Assert.Equal(lines.Count, sl.Lines.Count);
            for (int i = 0; i < lines.Count; ++i) Assert.Equal(lines[i], sl.Lines[i]);
            Assert.True(sl.RemeshedTerrain.TriangleIndices().All(t => !HasZeroArea(sl.RemeshedTerrain, t)));
        }
    }
}
