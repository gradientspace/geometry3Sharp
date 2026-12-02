using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using g3.Clipper2;
using Xunit;

namespace geometry3Sharp.Clipper2.Tests
{
    /// <summary>
    /// Metamorphic and differential gap suite (Brief A, R8 part 2):
    /// High-level Clipper2Polygons Boolean API (automatic ClipperFrame, holes, rotations, UTM offset 5712043.5)
    /// checked against the independent exact slab area oracle (ExactRegionArea) and QualityMesh2 triangulation area.
    /// </summary>
    public class Clipper2MetamorphicGapTests
    {
        static readonly Vector2d FarOffset = new Vector2d(632117.25, 5712043.5);
        const double GridScale = 65536.0; // 2^16: exact in double even after adding FarOffset

        static GeneralPolygon2d MakePoly(List<Vector2d> outer, params List<Vector2d>[] holes)
        {
            var gp = new GeneralPolygon2d(new Polygon2d(outer.ToArray()));
            foreach (var h in holes) gp.AddHole(new Polygon2d(h.ToArray()), false, false);
            return gp;
        }

        static double TotalArea(IList<GeneralPolygon2d> polys) =>
            polys.Sum(p => p.Outer.SignedArea + p.Holes.Sum(h => h.SignedArea));

        static double TotalPerimeter(IList<GeneralPolygon2d> polys)
        {
            double s = 0;
            foreach (var p in polys) {
                s += p.Outer.ArcLength;
                foreach (var h in p.Holes) s += h.ArcLength;
            }
            return s;
        }

        static double ExactAreaFromPolys(IList<GeneralPolygon2d> a, IList<GeneralPolygon2d> b, Vector2d origin, g3.Clipper2.ClipType op)
        {
            (long x, long y)[] ToLong(Polygon2d poly) =>
                poly.Vertices.Select(p => ((long)Math.Round((p.x - origin.x) * GridScale), (long)Math.Round((p.y - origin.y) * GridScale))).ToArray();
            var ringsA = new List<(long x, long y)[]>();
            foreach (var g in a) {
                ringsA.Add(ToLong(g.Outer));
                foreach (var h in g.Holes) ringsA.Add(ToLong(h));
            }
            var ringsB = new List<(long x, long y)[]>();
            foreach (var g in b) {
                ringsB.Add(ToLong(g.Outer));
                foreach (var h in g.Holes) ringsB.Add(ToLong(h));
            }
            Func<int[], bool> pred = Clipper2DegenerateUnionTests.Predicate(op, g3.Clipper2.FillRule.NonZero);
            return ExactRegionArea.Area(new[] { ringsA, ringsB }, pred) / (GridScale * GridScale);
        }

        static List<Vector2d> DyadicStar(int pts, double rOut, double rIn, Vector2d c, double phase, bool ccw)
        {
            var list = new List<Vector2d>(2 * pts);
            for (int i = 0; i < 2 * pts; ++i) {
                double ang = phase + (ccw ? 1 : -1) * Math.PI * i / pts;
                double r = (i % 2 == 0) ? rOut : rIn;
                // Quantized to 2^-16 (GridScale), well above 1-ulp libm differences
                double x = Math.Round((c.x + r * Math.Cos(ang)) * GridScale) / GridScale;
                double y = Math.Round((c.y + r * Math.Sin(ang)) * GridScale) / GridScale;
                list.Add(new Vector2d(x, y));
            }
            return list;
        }

        static List<Vector2d> OverlapSamples(Vector2d origin, int seed)
        {
            var rng = new Random(seed * 503 + 7);
            var pts = new List<Vector2d>(48);
            for (int i = 0; i < 48; ++i)
                pts.Add(origin + new Vector2d(-2.5 + 6.0 * rng.NextDouble(), -2.5 + 5.5 * rng.NextDouble()));
            return pts;
        }

        static string CheckClipperVsExactAndMesh2(
            IList<GeneralPolygon2d> polyA, IList<GeneralPolygon2d> polyB, Vector2d origin,
            g3.Clipper2.ClipType op, Clipper2Result res, string label, IEnumerable<Vector2d> samples = null)
        {
            if (res == null || !res.Ok) return $"{label}: Clipper2 failed with status {res?.Status}";
            try {
                Oracle.CheckWellFormed(res, samples);
            } catch (Exception ex) {
                return $"{label}: CheckWellFormed failed: {ex.Message}";
            }

            double cArea = TotalArea(res.Polygons);
            double exactArea = ExactAreaFromPolys(polyA, polyB, origin, op);
            double perim = TotalPerimeter(res.Polygons);
            double oMax = Math.Max(Math.Abs(origin.x), Math.Abs(origin.y));
            double resStep = Math.Max(res.Frame.Resolution, 64 * Math.Max(1.0, oMax) * MathUtil.Epsilon);
            double areaTol = 4.0 * resStep * perim + 1e-10 * Math.Max(exactArea, cArea);
            if (!(Math.Abs(cArea - exactArea) <= areaTol))
                return $"{label}: Clipper2 area {cArea:R} != exact {exactArea:R} (diff {Math.Abs(cArea - exactArea):E3} > tol {areaTol:E3})";

            if (res.Polygons.Count > 0 && cArea > 1e-4) {
                var m2In = new ConstrainedMesh2Input();
                int ringVerts = 0;
                foreach (var gp in res.Polygons) {
                    int os = m2In.Points.Count;
                    foreach (Vector2d v in gp.Outer.Vertices) m2In.Points.Add(v);
                    m2In.Rings.Add(new Mesh2Ring(Enumerable.Range(os, gp.Outer.VertexCount).ToArray(), false));
                    ringVerts += gp.Outer.VertexCount;
                    foreach (var h in gp.Holes) {
                        int hs = m2In.Points.Count;
                        foreach (Vector2d v in h.Vertices) m2In.Points.Add(v);
                        m2In.Rings.Add(new Mesh2Ring(Enumerable.Range(hs, h.VertexCount).ToArray(), true));
                        ringVerts += h.VertexCount;
                    }
                }
                ConstrainedTriangulation2Result m2 = new QualityMesh2 { MinAngle = 20 }.Compute(m2In);
                if (m2.Status != Triangulation2Status.Success || m2.Mesh == null || m2.Mesh.Triangles.Count == 0)
                    return $"{label}: QualityMesh2 failed on Clipper2 result ({m2.Status})";
                double triArea = 0;
                var dirEdges = new HashSet<(int, int)>();
                for (int t = 0; t < m2.Mesh.Triangles.Count; ++t) {
                    Index3i tv = m2.Mesh.Triangles[t];
                    Vector2d p0 = m2.Mesh.Vertices[tv.a], p1 = m2.Mesh.Vertices[tv.b], p2 = m2.Mesh.Vertices[tv.c];
                    if (!p0.IsFinite || !p1.IsFinite || !p2.IsFinite)
                        return $"{label}: QualityMesh2 non-finite vertex in tri {t}";
                    double ar = 0.5 * ((p1.x - p0.x) * (p2.y - p0.y) - (p1.y - p0.y) * (p2.x - p0.x));
                    if (!(ar > 0))
                        return $"{label}: QualityMesh2 non-positive triangle {t} area {ar:R}";
                    triArea += ar;
                    for (int k = 0; k < 3; ++k) {
                        var e = (tv[k], tv[(k + 1) % 3]);
                        if (!dirEdges.Add(e))
                            return $"{label}: QualityMesh2 duplicate directed edge {e}";
                    }
                }
                double bndPerim = 0;
                foreach (var e in dirEdges)
                    if (!dirEdges.Contains((e.Item2, e.Item1)))
                        bndPerim += m2.Mesh.Vertices[e.Item1].Distance(m2.Mesh.Vertices[e.Item2]);
                double perimTol = 1e-8 * perim + 64 * Math.Max(1.0, oMax) * MathUtil.Epsilon * ringVerts;
                if (!(Math.Abs(triArea - cArea) <= areaTol))
                    return $"{label}: QualityMesh2 area {triArea:R} != Clipper2 area {cArea:R}";
                if (!(Math.Abs(bndPerim - perim) <= perimTol))
                    return $"{label}: QualityMesh2 boundary perimeter {bndPerim:R} != Clipper2 perimeter {perim:R}";
            }
            return "";
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(2, false)]
        [InlineData(0, true)]
        [InlineData(1, true)]
        [InlineData(2, true)]
        public void R8_Clipper2Polygons_MatchesExactAreaAndQualityMesh2(int seed, bool farOrigin)
        {
            var rng = new Random(9000 + seed);
            double rotA = rng.NextDouble() * Math.PI;
            double rotB = rng.NextDouble() * Math.PI;
            Vector2d o = farOrigin ? FarOffset : Vector2d.Zero;
            List<Vector2d> samples = OverlapSamples(o, seed);

            var polyA = new List<GeneralPolygon2d> {
                MakePoly(
                    DyadicStar(5, 2.0, 1.0, Vector2d.Zero, rotA, true).Select(p => p + o).ToList(),
                    DyadicStar(4, 0.55, 0.35, new Vector2d(0.1, -0.1), rotA, false).Select(p => p + o).ToList())
            };
            var polyB = new List<GeneralPolygon2d> {
                MakePoly(
                    DyadicStar(5, 1.8, 0.85, new Vector2d(0.9, 0.4), rotB, true).Select(p => p + o).ToList(),
                    DyadicStar(3, 0.45, 0.3, new Vector2d(0.9, 0.4), rotB, false).Select(p => p + o).ToList())
            };

            foreach (g3.Clipper2.ClipType op in new[] { g3.Clipper2.ClipType.Union, g3.Clipper2.ClipType.Intersection, g3.Clipper2.ClipType.Difference, g3.Clipper2.ClipType.Xor }) {
                Clipper2Result res = Clipper2Polygons.Boolean(op, polyA, polyB);
                Assert.Equal("", CheckClipperVsExactAndMesh2(polyA, polyB, o, op, res, $"seed {seed} far={farOrigin} {op}", samples));
            }
        }

        /// <summary>Mutation check: wrong op area and malformed (reversed) outer ring must be rejected.</summary>
        [Fact]
        public void MutationCheck_Clipper2Differential_RejectsWrongOperationResult()
        {
            var polyA = new List<GeneralPolygon2d> { MakePoly(DyadicStar(4, 2.0, 1.2, Vector2d.Zero, 0.1, true)) };
            var polyB = new List<GeneralPolygon2d> { MakePoly(DyadicStar(4, 2.0, 1.2, new Vector2d(1.0, 0.3), 0.4, true)) };
            Clipper2Result unionRes = Clipper2Polygons.Boolean(g3.Clipper2.ClipType.Union, polyA, polyB);
            Assert.Equal("", CheckClipperVsExactAndMesh2(polyA, polyB, Vector2d.Zero, g3.Clipper2.ClipType.Union, unionRes, "valid union"));
            // Feed the Union result into the Intersection check: must fail!
            Assert.NotEqual("", CheckClipperVsExactAndMesh2(polyA, polyB, Vector2d.Zero, g3.Clipper2.ClipType.Intersection, unionRes, "wrong op"));
            // Reverse outer ring: CheckWellFormed must reject!
            unionRes.Polygons[0].Outer.Reverse();
            Assert.NotEqual("", CheckClipperVsExactAndMesh2(polyA, polyB, Vector2d.Zero, g3.Clipper2.ClipType.Union, unionRes, "reversed outer"));
        }
    }
}
