using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// QualityMesh2.MaxAngle (spec Q3, O4): option validation, the exact predicate (<see cref="MaxAngleBound"/>) against its exact
    /// fallback, refinement for the bound (invariance under similarities, reuse, determinism), BadTriangles as the union of both
    /// angle bounds, and the joint area floor on a locked edge (a grid check of the theorem in docs/design/Q3_MAX_ANGLE.md).
    /// </summary>
    public class QualityMesh2MaxAngleTests
    {
        static double P(int n) => ExactPoint3.ScaleB(1.0, n);

        static ConstrainedMesh2Input Square(double scale = 1, double ox = 0, double oy = 0, params (double x, double y)[] extra)
        {
            var input = new ConstrainedMesh2Input();
            foreach (var (x, y) in new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0), (0.0, 10.0) }) input.Points.Add(new Vector2d(x * scale + ox, y * scale + oy));
            foreach (var (x, y) in extra) input.Points.Add(new Vector2d(x * scale + ox, y * scale + oy));
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }));
            return input;
        }

        /// <summary> the largest angle of triangle t of the mesh in degrees (acos in doubles: for sanity bounds with a margin only) </summary>
        static double SmallestAngle(ConstrainedMesh2 m, int t)
        {
            var tri = m.Triangles[t];
            var p = new[] { m.Vertices[tri.a], m.Vertices[tri.b], m.Vertices[tri.c] };
            double best = 180;
            for (int j = 0; j < 3; ++j) {
                var o = p[j]; var u = p[(j + 1) % 3] - o; var v = p[(j + 2) % 3] - o;
                double c = u.Dot(v) / (u.Length * v.Length);
                best = Math.Min(best, Math.Acos(Math.Max(-1, Math.Min(1, c))) * 180 / Math.PI);
            }
            return best;
        }

        static double LargestAngle(ConstrainedMesh2 m, int t)
        {
            var tri = m.Triangles[t];
            var p = new[] { m.Vertices[tri.a], m.Vertices[tri.b], m.Vertices[tri.c] };
            double best = 0;
            for (int j = 0; j < 3; ++j) {
                var o = p[j]; var u = p[(j + 1) % 3] - o; var v = p[(j + 2) % 3] - o;
                double c = u.Dot(v) / (u.Length * v.Length);
                best = Math.Max(best, Math.Acos(Math.Max(-1, Math.Min(1, c))) * 180 / Math.PI);
            }
            return best;
        }

        static ConstrainedMesh2 Mesh(QualityMesh2 q, ConstrainedMesh2Input input)
        {
            var r = q.Compute(input);
            Assert.NotNull(r.Mesh);
            Assert.True(r.Status == Triangulation2Status.Success, r.Status + " " + r.FailureDetail);
            return r.Mesh;
        }

        [Theory]
        [InlineData(60.0)]
        [InlineData(59.0)]
        [InlineData(180.0000001)]
        [InlineData(181.0)]
        [InlineData(double.NaN)]
        [InlineData(double.NegativeInfinity)]
        [InlineData(double.PositiveInfinity)]
        public void MaxAngle_OutsideTheRange_Throws(double angle)
        {
            Assert.Throws<ArgumentException>(() => new QualityMesh2 { MinAngle = 0, MaxAngle = angle }.Compute(Square()));
        }

        [Theory]
        [InlineData(60.000001)]
        [InlineData(90.0)]
        [InlineData(179.0)]
        [InlineData(180.0)]
        public void MaxAngle_InsideTheRange_IsAccepted(double angle)
        {
            var r = new QualityMesh2 { MinAngle = 0, MaxAngle = angle, SteinerLimit = 200 }.Compute(Square(1, 0, 0, (5, 1)));
            Assert.NotNull(r.Mesh);
        }

        [Fact]
        public void MaxAngle_180_ChangesNothing()
        {
            var plain = Mesh(new QualityMesh2 { MinAngle = 20 }, Square(1, 0, 0, (5, 1)));
            var with = Mesh(new QualityMesh2 { MinAngle = 20, MaxAngle = 180 }, Square(1, 0, 0, (5, 1)));
            Assert.Equal(plain.Vertices, with.Vertices);
            Assert.Equal(plain.Triangles, with.Triangles);
            Assert.Equal(plain.BadTriangles, with.BadTriangles);
        }

        [Fact]
        public void MaxAngle_AloneWithoutMinAngle_StartsRefinement()
        {
            // F-28: MinAngle = 0 and nothing else asks for refinement, the bound alone does
            var input = Square(1, 0, 0, (5, 1));
            var unrefined = Mesh(new QualityMesh2 { MinAngle = 0 }, input);
            var m = Mesh(new QualityMesh2 { MinAngle = 0, MaxAngle = 100 }, input);
            Assert.True(m.TriangleCount > unrefined.TriangleCount, unrefined.TriangleCount + " -> " + m.TriangleCount);
            Assert.Empty(m.BadTriangles);
            for (int t = 0; t < m.TriangleCount; ++t) Assert.True(LargestAngle(m, t) <= 100 + 1e-9, "triangle " + t + ": " + LargestAngle(m, t));
        }

        [Fact]
        public void MaxAngle_ChainedRefine_AddsTheBound()
        {
            // F-29: a mesh refined for MinAngle, refined again with MaxAngle added
            var first = Mesh(new QualityMesh2 { MinAngle = 0, SteinerLimit = 1000 }, Square(1, 0, 0, (5, 1)));
            var r = new QualityMesh2 { MinAngle = 0, MaxAngle = 100 }.Refine(first);
            Assert.NotNull(r.Mesh);
            Assert.Empty(r.Mesh.BadTriangles);
            for (int t = 0; t < r.Mesh.TriangleCount; ++t) Assert.True(LargestAngle(r.Mesh, t) <= 100 + 1e-9);
        }

        [Fact]
        public void BadTriangles_IsTheUnionOfBothBounds_AtTheSteinerLimit()
        {
            // no budget: nothing is refined, and every triangle violating either bound is listed
            var input = Square(1, 0, 0, (5, 1));
            var q = new QualityMesh2 { MinAngle = 0, MaxAngle = 100, SteinerLimit = 0 };
            var m = Mesh(q, input);
            var expected = Enumerable.Range(0, m.TriangleCount).Where(t => LargestAngle(m, t) > 100 + 1e-9).ToList();
            Assert.NotEmpty(expected);
            Assert.True(expected.All(t => m.BadTriangles.Contains(t)), "listed " + string.Join(",", m.BadTriangles) + " expected " + string.Join(",", expected));
            var both = Mesh(new QualityMesh2 { MinAngle = 20, MaxAngle = 100, SteinerLimit = 0 }, input);
            var minOnly = Mesh(new QualityMesh2 { MinAngle = 20, SteinerLimit = 0 }, input);
            Assert.True(minOnly.BadTriangles.All(t => both.BadTriangles.Contains(t)));
            // the list is exactly the union: below the minimum or above the maximum
            var union = Enumerable.Range(0, both.TriangleCount).Where(t => SmallestAngle(both, t) < 20 - 1e-9 || LargestAngle(both, t) > 100 + 1e-9).ToList();
            Assert.Equal(union, both.BadTriangles.OrderBy(t => t).ToList());
        }

        [Fact]
        public void MaxAngle_WithMinAngle_MeetsBoth()
        {
            var m = Mesh(new QualityMesh2 { MinAngle = 25, MaxAngle = 110 }, Square(1, 0, 0, (5, 1), (9, 9.5)));
            Assert.Empty(m.BadTriangles);
            for (int t = 0; t < m.TriangleCount; ++t) Assert.True(LargestAngle(m, t) <= 110 + 1e-9);
        }

        [Fact]
        public void MaxAngle_IsDeterministic_AndTheMesherIsReusable()
        {
            var q = new QualityMesh2 { MinAngle = 20, MaxAngle = 100 };
            var a = Mesh(q, Square(1, 0, 0, (5, 1)));
            var other = Mesh(q, Square(3, 0, 0, (4, 2), (7, 8)));
            var again = Mesh(q, Square(1, 0, 0, (5, 1)));
            var fresh = Mesh(new QualityMesh2 { MinAngle = 20, MaxAngle = 100 }, Square(1, 0, 0, (5, 1)));
            Assert.NotEqual(a.TriangleCount, other.TriangleCount);
            Assert.Equal(a.Vertices, again.Vertices); Assert.Equal(a.Triangles, again.Triangles);
            Assert.Equal(a.Vertices, fresh.Vertices); Assert.Equal(a.Triangles, fresh.Triangles);
        }

        public static IEnumerable<object[]> Similarities() => Similarity.All2D().Select(s => new object[] { s.Name });

        [Theory]
        [MemberData(nameof(Similarities))]
        public void MaxAngle_UnderSimilarities_PowersOfTwoGiveTheSameMeshBitForBit(string name)
        {
            var s = Similarity.ByName(name);
            var plain = Square(1, 0, 0, (5, 1));
            var moved = new ConstrainedMesh2Input { Rings = plain.Rings };
            foreach (var p in plain.Points) { var q = s.Apply(new Vector3d(p.x, p.y, 0)); moved.Points.Add(new Vector2d(q.x, q.y)); }
            var mesher = new QualityMesh2 { MinAngle = 0, MaxAngle = 100 };
            var a = Mesh(mesher, plain); var b = Mesh(mesher, moved);
            if (s.IsExact) {
                Assert.Equal(a.Vertices.Select(v => v.x * s.Scale), b.Vertices.Select(v => v.x));
                Assert.Equal(a.Vertices.Select(v => v.y * s.Scale), b.Vertices.Select(v => v.y));
                Assert.Equal(a.Triangles, b.Triangles);
            } else {
                Assert.Empty(b.BadTriangles);
            }
        }

        // ---- the predicate -------------------------------------------------------------------------------------------------

        /// <summary> the corner at the origin between u = (1, 0) and v = L (cos phi, sin phi), moved and scaled </summary>
        static (Vector2d a, Vector2d b, Vector2d c) Corner(double phiDeg, double scale, double ox, double oy, double length = 1.7)
        {
            double r = phiDeg * Math.PI / 180;
            return (new Vector2d(ox, oy), new Vector2d(ox + scale, oy), new Vector2d(ox + scale * length * Math.Cos(r), oy + scale * length * Math.Sin(r)));
        }

        [Theory]
        [InlineData(90.0)]
        [InlineData(100.0)]
        [InlineData(120.0)]
        [InlineData(135.0)]
        [InlineData(150.0)]
        [InlineData(75.0)]
        [InlineData(61.0)]
        [InlineData(179.5)]
        public void Predicate_FilterAgreesWithTheExactFallback_NearTheBound(double bound)
        {
            var rb = MaxAngleBound.ForRefine(bound); var rp = MaxAngleBound.ForReport(bound);
            double[] scales = { 1, P(-500), P(200), 1e-3, 1e3, 6.5e6, 1e60 };
            double[] offsets = { 0, 5.7e6, 632117.25, 1e-300 };
            int count = 0;
            foreach (double scale in scales)
                foreach (double off in offsets)
                    for (int i = -40; i <= 40; ++i) {
                        // phi from 1 degree below to 1 degree above the bound, 1 ulp-ish steps around it
                        double phi = bound + i * 1e-13 * (Math.Abs(i) > 20 ? 1e9 : 1);
                        if (phi <= 1 || phi >= 179.999) continue;
                        var (a, b, c) = Corner(phi, scale, off * scale, off * scale);
                        if (ExactPredicates.Orient2d(a, b, c) <= 0) continue;
                        foreach (var bb in new[] { rb, rp }) {
                            Assert.Equal(bb.Exact(a, b, c), bb.CornerAbove(a, b, c));
                            ++count;
                        }
                    }
            Assert.True(count > 500);
        }

        [Fact]
        public void Predicate_RightAngle_IsDecidedExactly()
        {
            var bound = MaxAngleBound.ForRefine(90);
            // (0,0), (1,0), (0,1): exactly 90 degrees: not above; one ulp past: above
            Assert.False(bound.CornerAbove(new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(0, 1)));
            Assert.True(bound.CornerAbove(new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(-1e-300, 1)));
            Assert.False(bound.CornerAbove(new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1e-300, 1)));
            Assert.True(bound.CornerAbove(new Vector2d(P(-500), P(-500)), new Vector2d(2 * P(-500), P(-500)), new Vector2d(P(-500) - P(-553), 2 * P(-500))));
            Assert.False(MaxAngleBound.ForReport(90).AnyCornerAbove(new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(0, 1)) );
        }

        [Fact]
        public void Predicate_ExactAlgebraicAngles_AreExact()
        {
            // 120 degrees: cos^2 = 1/4 exactly: u = (1, 0), v = (-1, sqrt 3) is not representable, so use 2 u.v^2 = ... with integers:
            // u = (2, 0), v = (-1, 3): d = -2, d^2 = 4, lu lv = 4 * 10 = 40, 4/40 = 0.1 < 1/4: not above 120
            var b120 = MaxAngleBound.ForReport(120);
            Assert.False(b120.CornerAbove(new Vector2d(0, 0), new Vector2d(2, 0), new Vector2d(-1, 3)));
            // u = (1, 0), v = (-3, 1): d = -3, d^2 = 9, lu lv = 10: 0.9 > 1/4: above 120
            Assert.True(b120.CornerAbove(new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(-3, 1)));
            // 135 degrees: cos^2 = 1/2: u = (1, 0), v = (-1, 1) is exactly 135: not above; (-1, 0.999999) is above
            var b135 = MaxAngleBound.ForReport(135);
            Assert.False(b135.CornerAbove(new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(-1, 1)));
            Assert.True(b135.CornerAbove(new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(-1, 0.999999)));
            // 150 degrees: cos^2 = 3/4: u = (3, 0)... v = (-3, 1)? d = -9, d^2 = 81, lu lv = 9 * 10 = 90, 81/90 = 0.9 > 0.75: above
            var b150 = MaxAngleBound.ForReport(150);
            Assert.True(b150.CornerAbove(new Vector2d(0, 0), new Vector2d(3, 0), new Vector2d(-3, 1)));
        }

        [Fact]
        public void Predicate_AgreesWithAcosAwayFromTheBound()
        {
            var rng = new Random(12345);
            foreach (double bound in new[] { 65.0, 80.0, 90.0, 100.0, 120.0, 140.0, 170.0 }) {
                var bb = MaxAngleBound.ForReport(bound);
                for (int i = 0; i < 2000; ++i) {
                    var a = new Vector2d(rng.NextDouble(), rng.NextDouble()); var b = new Vector2d(rng.NextDouble(), rng.NextDouble()); var c = new Vector2d(rng.NextDouble(), rng.NextDouble());
                    if (ExactPredicates.Orient2d(a, b, c) <= 0) continue;
                    double largest = 0;
                    var p = new[] { a, b, c };
                    for (int j = 0; j < 3; ++j) {
                        var u = p[(j + 1) % 3] - p[j]; var v = p[(j + 2) % 3] - p[j];
                        largest = Math.Max(largest, Math.Acos(u.Dot(v) / (u.Length * v.Length)) * 180 / Math.PI);
                    }
                    if (Math.Abs(largest - bound) < 1e-6) continue;
                    Assert.Equal(largest > bound, bb.AnyCornerAbove(a, b, c));
                }
            }
        }

        [Fact]
        public void Predicate_SlightlyTighterForRefinementThanForReporting()
        {
            foreach (double bound in new[] { 75.0, 100.0, 110.0 }) {
                var rb = MaxAngleBound.ForRefine(bound); var rp = MaxAngleBound.ForReport(bound);
                // refinement's bound is stricter: what reporting flags, refinement flags too
                var rng = new Random((int)bound);
                for (int i = 0; i < 3000; ++i) {
                    var a = new Vector2d(rng.NextDouble(), rng.NextDouble()); var b = new Vector2d(rng.NextDouble(), rng.NextDouble()); var c = new Vector2d(rng.NextDouble(), rng.NextDouble());
                    if (ExactPredicates.Orient2d(a, b, c) <= 0) continue;
                    if (rp.AnyCornerAbove(a, b, c)) Assert.True(rb.AnyCornerAbove(a, b, c));
                }
            }
        }

        [Theory]
        [InlineData(110.0)]
        [InlineData(100.0)]
        [InlineData(95.0)]
        [InlineData(70.0)]
        [InlineData(80.0)]
        public void Predicate_RefineMargin_FlagsACornerBetweenTheRefineAndTheNominalBound(double bound)
        {
            // a corner whose squared cosine lies 2^-46 inside the refine bound, which is 2^-45 away from the nominal one: refinement
            // flags it (stricter), reporting does not. Swapping the direction of the margin makes refinement the looser one
            double cc = Math.Cos(bound * Math.PI / 180), c2 = cc * cc;
            double target = bound > 90 ? c2 - P(-46) : c2 + P(-46);
            double x = Math.Sqrt(target / (1 - target));
            var a = new Vector2d(0, 0); var b = new Vector2d(1, 0);
            var c = bound > 90 ? new Vector2d(-x, 1) : new Vector2d(x, 1);
            Assert.True(MaxAngleBound.ForRefine(bound).CornerAbove(a, b, c), "refinement flags it");
            Assert.False(MaxAngleBound.ForReport(bound).CornerAbove(a, b, c), "reporting does not");
            // 2^-46 past the nominal bound (the other way) both flag it
            double target2 = bound > 90 ? c2 + P(-46) : c2 - P(-46);
            double x2 = Math.Sqrt(target2 / (1 - target2));
            var c3 = bound > 90 ? new Vector2d(-x2, 1) : new Vector2d(x2, 1);
            Assert.True(MaxAngleBound.ForRefine(bound).CornerAbove(a, b, c3), "refinement also flags what is just inside the nominal bound");
            Assert.True(MaxAngleBound.ForReport(bound).CornerAbove(a, b, c3), "reporting flags it too, it is 2^-46 past the nominal bound");
        }

        [Fact]
        public void Predicate_Filter1_IsExactForNearRightAnglesWhoseOffsetDifferencesRound()
        {
            // generic (non dyadic) coordinates: B - A and C - A round, so the computed dot product has an error of a few u |u||v|;
            // for corners within that of a right angle the filter must hand over to the exact fallback. A bound of 0, or 4 u instead of
            // 16 u in the filter, decides some of these wrongly
            var rng = new Random(2024);
            var bound = MaxAngleBound.ForReport(90);
            int flagged = 0, total = 0;
            for (int i = 0; i < 40000; ++i) {
                // the origin straddles zero, so B - A and C - A are sums of numbers of opposite signs and round
                double ox = (rng.NextDouble() - 0.5) * 4, oy = (rng.NextDouble() - 0.5) * 4;
                double ux = (rng.NextDouble() - 0.5) * 3.7 + 0.01, uy = (rng.NextDouble() - 0.5) * 3.7 + 0.01, t = 0.3 + rng.NextDouble() * 2;
                // v is u rotated by 90 degrees and scaled: the exact dot product of the stored doubles is of the order of their rounding
                double vx = -uy * t, vy = ux * t;
                var a = new Vector2d(ox, oy); var b = new Vector2d(ox + ux, oy + uy); var c = new Vector2d(ox + vx, oy + vy);
                if (ExactPredicates.Orient2d(a, b, c) <= 0) continue;
                ++total;
                bool expected = bound.Exact(a, b, c);
                if (expected) ++flagged;
                Assert.Equal(expected, bound.CornerAbove(a, b, c));
            }
            Assert.True(total > 10000 && flagged > 500 && flagged < total - 500, "total " + total + " flagged " + flagged);
        }

        // ---- integration: the places of the refiner that look at MaxAngle ----------------------------------------------------

        static ConstrainedMesh2Input RandomSquare(int seed, int points)
        {
            var rng = new Random(seed);
            var input = Square(1, 0, 0);
            for (int i = 0; i < points; ++i) input.Points.Add(new Vector2d(0.5 + rng.NextDouble() * 9, 0.5 + rng.NextDouble() * 9));
            return input;
        }

        static (int tris, int bad, double largest, bool limit) Probe(QualityMesh2 q, ConstrainedMesh2Input input)
        {
            var r = q.Compute(input);
            Assert.Equal(Triangulation2Status.Success, r.Status);
            var m = r.Mesh;
            double largest = 0;
            for (int t = 0; t < m.TriangleCount; ++t) largest = Math.Max(largest, LargestAngle(m, t));
            return (m.TriangleCount, m.BadTriangles.Count, largest, m.SteinerLimitReached);
        }

        [Theory]
        [InlineData("base")]
        [InlineData("reduce")]
        [InlineData("smooth")]
        public void MaxAngle_RandomPoints_NoTriangleStaysAboveTheBound_AlsoAfterThePostProcessing(string config)
        {
            // kills: Bad() without the maximum angle (nothing splits for it), ReduceSteiner and SmoothSteiner without their MaxAngle veto
            foreach (double max in new[] { 100.0, 120.0 })
                for (int seed = 1; seed <= 12; ++seed) {
                    var q = new QualityMesh2 { MinAngle = 20, MaxAngle = max, ReduceSteiner = config == "reduce", SmoothingPasses = config == "smooth" ? 3 : 0 };
                    var (tris, bad, largest, limit) = Probe(q, RandomSquare(seed, 6 + seed));
                    string at = config + " seed " + seed + " max " + max;
                    Assert.False(limit, at);
                    Assert.True(bad == 0, at + ": " + bad + " bad triangles");
                    Assert.True(largest <= max + 1e-9, at + ": largest " + largest);
                }
        }

        [Fact]
        public void MaxAngle_WithoutMinAngle_RandomPoints_SplitsForTheMaximumAngleAlone()
        {
            // the encroachment splitting of the square's ring does not remove the obtuse triangles between the random points
            foreach (double max in new[] { 100.0, 120.0 })
                for (int seed = 1; seed <= 12; ++seed) {
                    var (tris, bad, largest, limit) = Probe(new QualityMesh2 { MinAngle = 0, MaxAngle = max }, RandomSquare(seed, 6 + seed));
                    Assert.False(limit);
                    Assert.True(bad == 0 && largest <= max + 1e-9, "seed " + seed + " max " + max + ": bad " + bad + " largest " + largest);
                }
        }

        [Fact]
        public void MaxAngle_TheChoiceOfTheSplitPoint_IsPinned()
        {
            // pins the triangle counts: a max-only triangle takes the Voronoi-edge candidate (MaxAngleCandidate, else the circumcentre;
            // no best candidate), and the score of a candidate counts the triangles above the maximum angle as bad ones too. Counts
            // recorded with `dotnet test` on this implementation (2026-12-01, with the two phases and the relocation; before MaxAngleCandidate
            // 63, 38, 95, ...)
            int[] expected = { 49, 35, 65, 64, 47, 28, 50, 43, 56, 44, 67, 50, 69, 47, 64, 55, 59, 49, 71, 57, 75, 61, 105, 73 };
            var got = new List<int>();
            for (int seed = 1; seed <= 12; ++seed)
                foreach (double max in new[] { 100.0, 120.0 })
                    got.Add(Probe(new QualityMesh2 { MinAngle = 20, MaxAngle = max }, RandomSquare(seed, 6 + seed)).tris);
            Assert.Equal(expected, got.ToArray());
        }

        [Fact]
        public void MaxAngle_TheScoreOfACandidate_CountsTheTrianglesAboveTheMaximumAngle()
        {
            // (min, max, seed, triangles): inputs on which a candidate's score that counts only the triangles below MinAngle picks
            // another point (kills: the score using BadByAngle instead of BadByAnyAngle). Recorded on this implementation
            var rows = new (double min, double max, int seed, int tris)[] {
                (10, 100, 5, 41), (20, 100, 14, 42), (20, 100, 17, 75), (28, 100, 1, 55), (28, 100, 7, 82), (28, 100, 11, 68), (28, 100, 16, 113), (28, 100, 21, 110) };
            foreach (var (min, max, seed, tris) in rows) {
                var p = Probe(new QualityMesh2 { MinAngle = min, MaxAngle = max, SteinerLimit = 3000 }, RandomSquare(seed, 4 + seed % 9));
                Assert.True(tris == p.tris, "min " + min + " max " + max + " seed " + seed + ": " + p.tris + " triangles, recorded " + tris);
            }
        }

        [Theory]
        [InlineData(110.0)]
        [InlineData(100.0)]
        [InlineData(140.0)]
        public void BadTriangles_ReportsAgainstTheNominalBound_NotTheRefineBound(double bound)
        {
            // a triangle whose obtuse corner lies 2^-46 inside the refine bound but not past the nominal one: with no budget nothing
            // is split, and the list must not hold it (kills: the report using the refine bound)
            double cc = Math.Cos(bound * Math.PI / 180), c2 = cc * cc;
            foreach (double side in new[] { -1.0, 1.0 }) {
                double t = side < 0 ? c2 - P(-46) : c2 + P(-46);
                double xs = Math.Sqrt(t / (1 - t));
                var input = new ConstrainedMesh2Input();
                input.Points.Add(new Vector2d(0, 0)); input.Points.Add(new Vector2d(1, 0)); input.Points.Add(new Vector2d(-xs, 1));
                input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2 }));
                var m = Mesh(new QualityMesh2 { MinAngle = 0, MaxAngle = bound, SteinerLimit = 0 }, input);
                Assert.Single(m.Triangles);
                if (side < 0) Assert.Empty(m.BadTriangles);
                else Assert.Single(m.BadTriangles);
            }
        }

        static ConstrainedMesh2Input LockedPentagon(int seed)
        {
            var input = new ConstrainedMesh2Input();
            foreach (var (x, y) in new[] { (0.0, 0.0), (16.0, 1.0), (19.0, 9.0), (13.0, 17.0), (2.0, 15.0) }) input.Points.Add(new Vector2d(x, y));
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3, 4 }, false, 0, true));
            var rng = new Random(seed);
            for (int i = 0; i < 10; ++i) input.Points.Add(new Vector2d(5 + rng.NextDouble() * 8, 5 + rng.NextDouble() * 6));
            return input;
        }

        [Fact]
        public void MaxAngle_LockedEdges_UseTheJointAreaFloor_ForTheAreaExemption()
        {
            // a locked pentagon with random interior points, MaxArea 2: triangles on a locked edge whose area is below the joint floor of
            // both angle bounds are exempt from the area bound (docs/design/Q3_MAX_ANGLE.md, section 3); with only the floor of MinAngle
            // they would be split further. Triangle counts recorded on this implementation (kills: no joint floor)
            var recorded = new (int seed, int tris)[] { (6, 257), (7, 221), (9, 243), (10, 231), (11, 251) };
            foreach (var (seed, tris) in recorded) {
                var r = new QualityMesh2 { MinAngle = 20, MaxAngle = 100, MaxArea = 2, SteinerLimit = 3000 }.Compute(LockedPentagon(seed));
                Assert.Equal(Triangulation2Status.Success, r.Status);
                Assert.False(r.Mesh.SteinerLimitReached);
                Assert.True(tris == r.Mesh.TriangleCount, "seed " + seed + ": " + r.Mesh.TriangleCount + " triangles, recorded " + tris);
            }
        }

        // ---- the joint area floor on a locked edge --------------------------------------------------------------------------

        /// <summary> the production floor: the grid test below judges it as the minimum of the theorem </summary>
        static double AreaFloor(double minDeg, double maxDeg) => QualityMesh2.Refiner.JointAreaFloor(minDeg, maxDeg);

        [Theory]
        [InlineData(20.0, 100.0)]
        [InlineData(20.0, 140.0)]
        [InlineData(20.0, 90.0)]
        [InlineData(0.0, 100.0)]
        [InlineData(30.0, 80.0)]
        [InlineData(30.0, 61.0)]
        [InlineData(10.0, 120.0)]
        [InlineData(45.0, 70.0)]
        public void AreaFloor_IsTheMinimumOverTheFeasibleAngles(double minDeg, double maxDeg)
        {
            double tmin = minDeg * Math.PI / 180, tmax = maxDeg * Math.PI / 180;
            double best = double.MaxValue; int feasible = 0;
            const int n = 1800;
            for (int i = 1; i < n; ++i) {
                double alpha = Math.PI * i / n;
                for (int j = 1; j < n - i; ++j) {
                    double beta = Math.PI * j / n, gamma = Math.PI - alpha - beta;
                    double lo = Math.Min(alpha, Math.Min(beta, gamma)), hi = Math.Max(alpha, Math.Max(beta, gamma));
                    if (lo < tmin - 1e-12 || hi > tmax + 1e-12) continue;
                    ++feasible;
                    double area = 0.5 * Math.Sin(alpha) * Math.Sin(beta) / Math.Sin(alpha + beta);
                    best = Math.Min(best, area);
                }
            }
            double floor = AreaFloor(minDeg, maxDeg);
            Assert.True(feasible > 0);
            // the grid's minimum is never below the floor, and comes within the grid's resolution of it
            Assert.True(best >= floor - 1e-9, "grid " + best + " below floor " + floor);
            Assert.True(best - floor < 2e-3, "grid " + best + " far above floor " + floor);
        }

        [Fact]
        public void AreaFloor_ReproducesTheBriefsExample()
        {
            double l = 16.03;
            Assert.Equal(23.38, l * l * AreaFloor(20, 180), 1);
            Assert.Equal(38.65, l * l * AreaFloor(20, 100), 1);
        }
    }
}
