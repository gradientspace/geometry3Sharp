using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The details of docs/guides/meshing-2d-and-tet.md that the contract audit (#2047) marked as not pinned; each test names its claim.
    /// In a file of its own, so that it does not touch the QualityMesh2 test files.
    /// </summary>
    public class GuideMeshingDetailTests
    {
        static double Up(double x) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + 1);

        // a square domain ring (points 0..3) of side s at the origin
        static ConstrainedMesh2Input Square(double s)
        {
            var input = new ConstrainedMesh2Input { Points = { new Vector2d(0, 0), new Vector2d(s, 0), new Vector2d(s, s), new Vector2d(0, s) } };
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }));
            return input;
        }

        static bool SameMesh(ConstrainedMesh2 a, ConstrainedMesh2 b) =>
            a.Vertices.SequenceEqual(b.Vertices) && a.Triangles.SequenceEqual(b.Triangles);

        // Guide claim: meshing-2d-and-tet#delaunay (TryGetInteriorPoint returns false when no binary64 point lies strictly inside the ring:
        // a triangle one ulp wide has an interior but no double in it, at 1 and scaled by 2^-600 and 2^200)
        [Fact]
        public void Guide_TryGetInteriorPoint_NoDoubleStrictlyInside_IsFalse()
        {
            foreach (double s in new[] { 1.0, Math.Pow(2, -600), Math.Pow(2, 200) }) {
                var thin = new List<Vector2d> { new Vector2d(s, s), new Vector2d(Up(s), s), new Vector2d(s, Up(s)) };
                Assert.False(ConstrainedDelaunayMesh2.TryGetInteriorPoint(thin, out _));
                // three ulps wide it has one: (s + ulp, s + ulp), the only double strictly inside
                var wider = new List<Vector2d> { new Vector2d(s, s), new Vector2d(Up(Up(Up(s))), s), new Vector2d(s, Up(Up(Up(s)))) };
                Assert.True(ConstrainedDelaunayMesh2.TryGetInteriorPoint(wider, out Vector2d p));
                Assert.Equal(new Vector2d(Up(s), Up(s)), p);
            }
        }

        // Guide claim: meshing-2d-and-tet#quality-meshing (OutputDecimalPlaces inherits the snap-grid index limit |coord| * 10^d < 2^40)
        [Fact]
        public void Guide_OutputDecimalPlaces_TheIndexLimit()
        {
            // d = 3: the limit is 2^40 / 1000, about 1.0995e9
            ConstrainedMesh2Input below = Square(1.0e9), above = Square(1.2e9);
            Assert.Equal(Triangulation2Status.Success, new ConstrainedDelaunayMesh2 { OutputDecimalPlaces = 3 }.Compute(below).Status);
            Assert.Equal(Triangulation2Status.Success, new QualityMesh2 { OutputDecimalPlaces = 3, MinAngle = 0 }.Compute(below).Status);
            Assert.Throws<ArgumentException>(() => new ConstrainedDelaunayMesh2 { OutputDecimalPlaces = 3 }.Compute(above));
            Assert.Throws<ArgumentException>(() => new QualityMesh2 { OutputDecimalPlaces = 3, MinAngle = 0 }.Compute(above));
            // the same coordinates without decimal places are no error
            Assert.Equal(Triangulation2Status.Success, new ConstrainedDelaunayMesh2().Compute(above).Status);
        }

        // Guide claim: meshing-2d-and-tet#quality-meshing (CoarseningRounds is skipped with a diagnostic when per-triangle areas are given)
        [Fact]
        public void Guide_Coarsening_IsSkipped_WithPerTriangleAreas()
        {
            ConstrainedMesh2 start = new ConstrainedDelaunayMesh2().Compute(Square(4)).Mesh;
            var areas = Enumerable.Repeat((double?)0.5, start.Triangles.Count).ToList();
            var coarsened = new QualityMesh2 { MinAngle = 20, CoarseningRounds = 10 }.Refine(start, areas);
            var plain = new QualityMesh2 { MinAngle = 20 }.Refine(start, areas);
            Assert.Equal(Triangulation2Status.Success, coarsened.Status);
            Assert.Contains(coarsened.Diagnostics, d => d.StartsWith("coarsening skipped", StringComparison.Ordinal));
            Assert.True(SameMesh(plain.Mesh, coarsened.Mesh));
            Assert.True(plain.Mesh.Triangles.Count > start.Triangles.Count);
            // without the areas the rounds run (no diagnostic)
            var free = new QualityMesh2 { MinAngle = 20, CoarseningRounds = 10 }.Refine(start);
            Assert.DoesNotContain(free.Diagnostics, d => d.StartsWith("coarsening skipped", StringComparison.Ordinal));
        }

        // Guide claim: meshing-2d-and-tet#quality-meshing (WedgeTolerance: a segment leaving its host below 10 degrees with its far end within
        // the tolerance is collapsed onto the host; at 10 degrees or more it is untouched): 9 and 11 degrees, the far end 0.15 out
        [Fact]
        public void Guide_WedgeTolerance_TheTenDegreeEdge()
        {
            foreach (double degrees in new[] { 9.0, 11.0 }) {
                double a = degrees * Math.PI / 180;
                var input = new ConstrainedMesh2Input { Points = {
                    new Vector2d(-1, -1), new Vector2d(21, -1), new Vector2d(21, 6), new Vector2d(-1, 6),
                    new Vector2d(0, 0), new Vector2d(20, 0), new Vector2d(5, 0), new Vector2d(5 + 0.15 * Math.Cos(a), 0.15 * Math.Sin(a)) } };
                input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }));
                input.Segments.Add(new Mesh2Segment(4, 5));
                input.Segments.Add(new Mesh2Segment(6, 7));
                Assert.True(0.15 * Math.Sin(a) < 0.03);
                foreach (bool quality in new[] { false, true }) {
                    ConstrainedTriangulation2Result off = quality ? new QualityMesh2 { MinAngle = 0 }.Compute(input) : new ConstrainedDelaunayMesh2().Compute(input);
                    ConstrainedTriangulation2Result on = quality ? new QualityMesh2 { MinAngle = 0, WedgeTolerance = 0.03 }.Compute(input)
                                                                 : new ConstrainedDelaunayMesh2 { WedgeTolerance = 0.03 }.Compute(input);
                    Assert.Equal(Triangulation2Status.Success, on.Status);
                    Vector2d far = on.Mesh.Vertices[on.Mesh.InputToVertex[7]];
                    if (degrees < 10) {
                        Assert.True(Math.Abs(far.y) < 1e-12, $"{degrees} degrees: the far end {far} is not on the host");
                        Assert.False(SameMesh(off.Mesh, on.Mesh));
                    } else
                        Assert.True(SameMesh(off.Mesh, on.Mesh), $"{degrees} degrees must not be collapsed");
                }
            }
        }

        // Guide claim: meshing-2d-and-tet#delaunay (DelaunayMesh2 merges only exact duplicates: a point one ulp from another keeps its own
        // vertex there, while ConstrainedDelaunayMesh2 merges it within its tolerance)
        [Fact]
        public void Guide_DelaunayMesh2_NearDuplicates_AreNotMerged()
        {
            // inside the square: (0.5, 0.5), one ulp to its right, and an exact duplicate of it
            var pts = new List<Vector2d> { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1),
                new Vector2d(0.5, 0.5), new Vector2d(Up(0.5), 0.5), new Vector2d(0.5, 0.5) };
            TriangulationMesh2 d = new DelaunayMesh2().Compute(pts).Mesh;
            Assert.Equal(4, d.InputToVertex[4]);
            Assert.Equal(5, d.InputToVertex[5]);
            Assert.Contains(d.Triangles, t => t.a == 5 || t.b == 5 || t.c == 5);
            Assert.Equal(4, d.InputToVertex[6]);                 // the exact duplicate is merged
            var input = new ConstrainedMesh2Input();
            input.Points.AddRange(pts);
            ConstrainedMesh2 c = new ConstrainedDelaunayMesh2().Compute(input).Mesh;
            Assert.Equal(c.InputToVertex[4], c.InputToVertex[5]);
        }

        // Guide claim: meshing-2d-and-tet#quality-meshing (Conforming = true: every triangle Delaunay across constraint segments except
        // across locked ones, which are never split): a point that encroaches a segment splits it when it is free, not when it is locked,
        // and the locked edge then has a non-Delaunay pair of triangles across it
        [Fact]
        public void Guide_Conforming_ALockedSegment_IsNotSplit_AndNotDelaunay()
        {
            Func<bool, ConstrainedMesh2> run = locked => {
                ConstrainedMesh2Input input = Square(4);
                input.Points.Add(new Vector2d(1, 1)); input.Points.Add(new Vector2d(3, 1)); input.Points.Add(new Vector2d(2, 1.1));
                input.Segments.Add(new Mesh2Segment(4, 5, 0, locked));
                var r = new QualityMesh2 { MinAngle = 0, Conforming = true }.Compute(input);
                Assert.Equal(Triangulation2Status.Success, r.Status);
                return r.Mesh;
            };
            ConstrainedMesh2 free = run(false), locked = run(true);
            Func<ConstrainedMesh2, int> onSegment = m => m.Vertices.Count(v => v.y == 1 && v.x > 1 && v.x < 3);
            Assert.True(onSegment(free) > 0, "the free segment is split");
            Assert.Equal(0, onSegment(locked));
            int a = locked.InputToVertex[4], b = locked.InputToVertex[5];
            var across = locked.Triangles.Where(t => new[] { t.a, t.b, t.c }.Contains(a) && new[] { t.a, t.b, t.c }.Contains(b)).ToList();
            Assert.Equal(2, across.Count);
            int c = new[] { across[0].a, across[0].b, across[0].c }.Single(v => v != a && v != b);
            int d = new[] { across[1].a, across[1].b, across[1].c }.Single(v => v != a && v != b);
            Vector2d pa = locked.Vertices[a], pb = locked.Vertices[b], pc = locked.Vertices[c], pd = locked.Vertices[d];
            // d inside the circumcircle of (a, b, c), oriented counter-clockwise
            int orient = ExactPredicates.Orient2d(pa, pb, pc);
            Assert.True(orient * ExactPredicates.InCircle(pa, pb, pc, pd) > 0, "the pair across the locked edge is Delaunay");
        }
    }
}
