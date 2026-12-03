// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using g3;
using Meshing2Acceptance;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// <see cref="QualityMesh2.CoarseningRounds"/>: removal (O14), the (2,1) move and ODT smoothing alternated after refinement
    /// (docs/design/MESHING2D_GRADED_SEEDING.md, route (c)). The results are judged by the oracle, not only by the status.
    /// </summary>
    public class QualityMesh2CoarseningTests
    {
        /// <summary> f-11's shape: three points 2^-20 apart at the centre of the unit square (grades over 20 octaves) </summary>
        static Mesh2Input Cluster(double degrees, bool constrained)
        {
            double e = Math.Pow(2, -20);
            var input = new B().Square(1).Point(0.5, 0.5).Point(0.5 + e, 0.5).Point(0.5, 0.5 + e).Min(degrees).Build();
            if (constrained) input.ConstrainedQuality = true; else input.Conforming = true;
            return input;
        }

        static ConstrainedTriangulation2Result Run(Mesh2Input input, QualityMesh2 mesher)
        {
            var res = mesher.Compute(ConstrainedDelaunayMesh2Candidate.Convert(input));
            Assert.True(res.Status == Triangulation2Status.Success, string.Join("; ", res.Diagnostics));
            return res;
        }

        /// <summary> the oracle on the result (O2 or constrained Delaunay, coverage, constraints, the angle bound with its exemptions) </summary>
        static void AssertOracleClean(Mesh2Input input, ConstrainedTriangulation2Result res)
        {
            var output = ConstrainedDelaunayMesh2Candidate.Output(res);
            output.BadTriangles = res.Mesh.BadTriangles.ToArray();
            output.SteinerLimitReached = res.Mesh.SteinerLimitReached;
            var report = Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M3 });
            Assert.True(report.Ok, "oracle: " + string.Join("\n", report.Violations.Select(v => v.ToString())));
        }

        /// <summary>
        /// Conforming mode: no vertex of a triangle at a subsegment sees it under more than 90 degrees (no encroached subsegment, the
        /// state refinement ends in; the oracle does not judge it, so the coarsening's own check is pinned here). Counts the violations.
        /// </summary>
        static int EncroachedSubsegments(ConstrainedMesh2 m)
        {
            var subs = new HashSet<(int, int)>();
            foreach (var s in m.Subsegments) subs.Add(s.A < s.B ? (s.A, s.B) : (s.B, s.A));
            int bad = 0;
            foreach (var t in m.Triangles) {
                int[] v = { t.a, t.b, t.c };
                for (int i = 0; i < 3; ++i) {
                    int a = v[i], c = v[(i + 1) % 3], o = v[(i + 2) % 3];
                    if (!subs.Contains(a < c ? (a, c) : (c, a))) continue;
                    if ((m.Vertices[a] - m.Vertices[o]).Dot(m.Vertices[c] - m.Vertices[o]) < 0) ++bad;
                }
            }
            return bad;
        }

        /// <summary> conforming mode: subsegments whose two triangles are not Delaunay across them (the opposite vertex of one in the other's circumcircle) </summary>
        static int NotDelaunayAcross(ConstrainedMesh2 m)
        {
            var subs = new HashSet<(int, int)>();
            foreach (var s in m.Subsegments) subs.Add(s.A < s.B ? (s.A, s.B) : (s.B, s.A));
            var apex = new Dictionary<(int, int), List<int>>();
            foreach (var t in m.Triangles) {
                int[] v = { t.a, t.b, t.c };
                for (int i = 0; i < 3; ++i) {
                    int a = v[i], c = v[(i + 1) % 3];
                    var key = a < c ? (a, c) : (c, a);
                    if (!subs.Contains(key)) continue;
                    if (!apex.TryGetValue(key, out var l)) apex[key] = l = new List<int>();
                    l.Add(v[(i + 2) % 3]);
                }
            }
            int bad = 0;
            foreach (var kv in apex) {
                if (kv.Value.Count != 2) continue;
                Vector2d pa = m.Vertices[kv.Key.Item1], pb = m.Vertices[kv.Key.Item2], p = m.Vertices[kv.Value[0]], o = m.Vertices[kv.Value[1]];
                // (orient a, b, p counter-clockwise, then o strictly inside the circle through a, b, p)
                if (ExactPredicates.Orient2d(pa, pb, p) < 0) { var x = pa; pa = pb; pb = x; }
                if (ExactPredicates.InCircle(pa, pb, p, o) > 0) ++bad;
            }
            return bad;
        }

        static bool SameMesh(ConstrainedMesh2 a, ConstrainedMesh2 b)
        {
            if (a.Vertices.Count != b.Vertices.Count || a.Triangles.Count != b.Triangles.Count) return false;
            for (int i = 0; i < a.Vertices.Count; ++i)
                if (BitConverter.DoubleToInt64Bits(a.Vertices[i].x) != BitConverter.DoubleToInt64Bits(b.Vertices[i].x)
                    || BitConverter.DoubleToInt64Bits(a.Vertices[i].y) != BitConverter.DoubleToInt64Bits(b.Vertices[i].y)) return false;
            for (int i = 0; i < a.Triangles.Count; ++i) if (a.Triangles[i] != b.Triangles[i]) return false;
            return true;
        }

        [Fact]
        public void CoarseningRounds_NegativeThrowsArgumentOutOfRange()
        {
            var input = ConstrainedDelaunayMesh2Candidate.Convert(Cluster(20, false));
            Assert.Throws<ArgumentOutOfRangeException>(() => new QualityMesh2 { MinAngle = 20, CoarseningRounds = -1 }.Compute(input));
        }

        /// <summary>
        /// On the cluster, coarsening removes far more than the removal pass alone (measured 2026-11-30, conforming: 20 degrees
        /// 215 / 185 / 121 triangles without / O14 / coarsening, 33 degrees 1673 / 1573 / 367; the reference mesher's row is 108 at
        /// 20 degrees), the (2,1) moves reproduce their fans exactly, and the result
        /// still meets the bound everywhere and passes the oracle, in both modes
        /// </summary>
        [Theory]
        [InlineData(20.0, false)]
        [InlineData(20.0, true)]
        [InlineData(33.0, false)]
        [InlineData(33.0, true)]
        public void Coarsening_Cluster_FarFewerTriangles_OracleValid(double degrees, bool constrained)
        {
            var input = Cluster(degrees, constrained);
            var plain = Run(input, new QualityMesh2 { MinAngle = degrees, Conforming = !constrained });
            var reduced = Run(input, new QualityMesh2 { MinAngle = degrees, Conforming = !constrained, ReduceSteiner = true });
            QualityMesh2.Refiner.SiftMismatchForTests = 0;
            var coarse = Run(input, new QualityMesh2 { MinAngle = degrees, Conforming = !constrained, CoarseningRounds = 100 });
            Assert.Equal(0, QualityMesh2.Refiner.SiftMismatchForTests);
            AssertOracleClean(input, coarse);
            Assert.Empty(coarse.Mesh.BadTriangles);
            Assert.False(coarse.Mesh.SteinerLimitReached);
            for (int i = 0; i < input.Count; ++i) Assert.Equal(new Vector2d(input.X[i], input.Y[i]), coarse.Mesh.Vertices[coarse.Mesh.InputToVertex[i]]);
            int p = plain.Mesh.Triangles.Count, r = reduced.Mesh.Triangles.Count, c = coarse.Mesh.Triangles.Count;
            // (bounds with a margin below the measured ratios, and above those without the (2,1) move: to plain 0.56 / 0.52 (cq) at 20
            // degrees and 0.22 at 33 with it, 0.68 / 0.55 and 0.30 without; to O14 0.65 (0.77 cq, where O14 alone gives 148) and 0.23 with it)
            double toPlain = degrees < 30 ? (constrained ? 0.8 : 0.62) : 0.26, toReduced = degrees < 30 ? (constrained ? 0.8 : 0.75) : 0.3;
            Assert.True(c <= toPlain * p && c <= toReduced * r, "triangles: plain " + p + ", O14 " + r + ", coarsening " + c);
        }

        /// <summary>
        /// Procedural inputs with free segments, holes and random points at 25 and 33 degrees, both modes: every coarsened result passes
        /// the oracle (O2 or constrained Delaunay, no encroached subsegment, the angle bound), and the (2,1) moves reproduce their fans
        /// </summary>
        [Fact]
        public void Coarsening_SegmentsHolesRandomPoints_BothModes_OracleValid()
        {
            int sifted = 0;
            foreach (ulong seed in new ulong[] { 3, 11, 29 })
                foreach (double degrees in new[] { 25.0, 33.0 })
                    foreach (bool constrained in new[] { false, true }) {
                        var input = new B().Square(32).Hole(12, 12, 18, 12, 18, 15, 12, 15).RandomSegments(32, 4, seed).RandomPoints(32, 12, seed + 100).Min(degrees).Limit(20000).Build();
                        if (constrained) input.ConstrainedQuality = true; else input.Conforming = true;
                        QualityMesh2.Refiner.SiftMismatchForTests = 0;
                        var plain = Run(input, new QualityMesh2 { MinAngle = degrees, Conforming = !constrained, SteinerLimit = 20000 });
                        var res = Run(input, new QualityMesh2 { MinAngle = degrees, Conforming = !constrained, SteinerLimit = 20000, CoarseningRounds = 20 });
                        Assert.Equal(0, QualityMesh2.Refiner.SiftMismatchForTests);
                        AssertOracleClean(input, res);
                        if (!constrained) Assert.True(EncroachedSubsegments(res.Mesh) <= EncroachedSubsegments(plain.Mesh), "an encroached subsegment, seed " + seed + " at " + degrees);
                        Assert.True(res.Mesh.Triangles.Count <= plain.Mesh.Triangles.Count);
                        sifted += plain.Mesh.Triangles.Count - res.Mesh.Triangles.Count;
                    }
            // (the review's inputs of #1989: without the sift's encroachment test, seed 5 at 30 degrees gets an encroached subsegment)
            foreach (ulong seed in new ulong[] { 5, 10 }) {
                var input = new B().Square(32).RandomSegments(32, 6, seed).RandomPoints(32, 10, seed + 50).Min(30).Area(4).Build();
                input.Conforming = true;
                QualityMesh2.Refiner.SiftMismatchForTests = 0;
                var plain = Run(input, new QualityMesh2 { MinAngle = 30, MaxArea = 4, Conforming = true });
                var res = Run(input, new QualityMesh2 { MinAngle = 30, MaxArea = 4, Conforming = true, CoarseningRounds = 30 });
                Assert.Equal(0, QualityMesh2.Refiner.SiftMismatchForTests);
                AssertOracleClean(input, res);
                Assert.True(EncroachedSubsegments(res.Mesh) <= EncroachedSubsegments(plain.Mesh), "an encroached subsegment, seed " + seed);
                sifted += plain.Mesh.Triangles.Count - res.Mesh.Triangles.Count;
            }
            Assert.True(sifted > 0);
        }

        /// <summary>
        /// Locked and free random segments, conforming mode: a (2,1) move must not make a subsegment non-Delaunay across. At a locked
        /// subsegment the encroachment test is skipped, so the Delaunay test across it decides (gate review of #1989: without it 31 of
        /// 90 runs changed); the counts of these four runs are pinned
        /// </summary>
        [Fact]
        public void Coarsening_LockedSegments_Conforming_NoSubsegmentMadeNonDelaunay()
        {
            int changed = 0;
            var counts = new List<int>();
            foreach (ulong seed in new ulong[] { 1, 9 })
                foreach (double degrees in new[] { 20.0, 25.0 }) {
                    var input = new B().Square(32).RandomSegments(32, 4, seed, locked: true).RandomSegments(32, 3, seed + 1000).RandomPoints(32, 10, seed + 77).Min(degrees).Build();
                    input.Conforming = true;
                    QualityMesh2.Refiner.SiftMismatchForTests = 0;
                    var plain = Run(input, new QualityMesh2 { MinAngle = degrees, Conforming = true });
                    var res = Run(input, new QualityMesh2 { MinAngle = degrees, Conforming = true, CoarseningRounds = 30 });
                    Assert.Equal(0, QualityMesh2.Refiner.SiftMismatchForTests);
                    AssertOracleClean(input, res);
                    int before = NotDelaunayAcross(plain.Mesh), after = NotDelaunayAcross(res.Mesh);
                    Assert.True(after <= before, "subsegments not Delaunay across: " + before + " -> " + after + ", seed " + seed + " at " + degrees);
                    changed += plain.Mesh.Triangles.Count - res.Mesh.Triangles.Count;
                    counts.Add(res.Mesh.Triangles.Count);
                }
            Assert.True(changed > 0);
            // (pinned like golden rows, measured 2026-11-30: without the Delaunay test across a locked subsegment the moves it refuses
            // are made, 146 / 172 / 157 / 184; a deliberate change of the moves changes these numbers)
            Assert.Equal(new[] { 150, 174, 157, 186 }, counts.ToArray());
        }

        /// <summary>
        /// Cocircular points (area-refined squares and rectangles): a (2,1) move whose fan has an inner edge exactly on a circle is
        /// refused, so every move made reproduces its checked fan (review of #1989: 134 mismatches in 216 runs before; these three inputs
        /// had 1, 2 and 8)
        /// </summary>
        [Theory]
        [InlineData(2.0, 1.0 / 64, 20.0, false)]
        [InlineData(1.0, 1.0 / 256, 20.0, true)]
        [InlineData(2.0, 1.0 / 1024, 25.0, true)]
        public void Coarsening_CocircularPoints_FanReproduced_OracleValid(double width, double area, double degrees, bool constrained)
        {
            var input = new B().Rect(0, 0, width, 1).Area(area).Min(degrees).Build();
            if (constrained) input.ConstrainedQuality = true; else input.Conforming = true;
            QualityMesh2.Refiner.SiftMismatchForTests = 0;
            var res = Run(input, new QualityMesh2 { MinAngle = degrees, MaxArea = area, Conforming = !constrained, CoarseningRounds = 30 });
            Assert.Equal(0, QualityMesh2.Refiner.SiftMismatchForTests);
            AssertOracleClean(input, res);
            Assert.Empty(res.Mesh.BadTriangles);
        }

        /// <summary>
        /// The (2,1) move takes the candidate with the largest smallest fan angle (not the one that frees most): on f-11/a at 20 degrees
        /// the median smallest angle is 27.4 and the count 121 (26.6 and 113 when the worst is taken, 117 with the first acceptable;
        /// measured 2026-11-30)
        /// </summary>
        [Fact]
        public void Coarsening_SiftPrefersTheBestShapedCandidate()
        {
            var input = Cluster(20, false);
            var res = Run(input, new QualityMesh2 { MinAngle = 20, Conforming = true, CoarseningRounds = 100 });
            var mins = new List<double>();
            foreach (var t in res.Mesh.Triangles) {
                var a = res.Mesh.Vertices[t.a]; var b = res.Mesh.Vertices[t.b]; var c = res.Mesh.Vertices[t.c];
                double m = 180;
                foreach (var (u, v, w) in new[] { (a, b, c), (b, c, a), (c, a, b) })
                    m = Math.Min(m, Math.Acos(Math.Max(-1, Math.Min(1, (v - u).Normalized.Dot((w - u).Normalized)))) * 180 / Math.PI);
                mins.Add(m);
            }
            mins.Sort();
            Assert.True(mins[mins.Count / 2] >= 27.0, "median smallest angle " + mins[mins.Count / 2] + ", " + res.Mesh.Triangles.Count + " triangles");
            // (the exact count pins the rule like a golden row: the first acceptable candidate gives 117, the worst 113; a change of
            // the rule or the candidates is a deliberate change of this number)
            Assert.Equal(121, res.Mesh.Triangles.Count);
        }

        /// <summary>
        /// Candidates of the (2,1) move with the same smallest fan angle bit for bit (on the symmetric area-refined square): the earlier
        /// wins. Pinned like a golden row (measured 2026-11-30: 1361 triangles; 1363 when the later one wins)
        /// </summary>
        [Fact]
        public void Coarsening_CandidateTie_TheEarlierWins()
        {
            var input = new B().Square(1).Area(1.0 / 1024).Min(20).Build();
            input.ConstrainedQuality = true;
            var res = Run(input, new QualityMesh2 { MinAngle = 20, MaxArea = 1.0 / 1024, CoarseningRounds = 30 });
            AssertOracleClean(input, res);
            Assert.Equal(1361, res.Mesh.Triangles.Count);
        }

        /// <summary> holes, regions with areas, a locked segment, the snap grid and MaxAngle: every bound kept, oracle valid </summary>
        [Fact]
        public void Coarsening_HolesRegionsAreasLockedGridAndMaxAngle_OracleValid()
        {
            var holes = new B().Square(20).Hole(7, 7, 11, 7, 11, 11, 7, 11).Segs(2, 2, 18, 3, 2, 15, 17, 14, 4, 1, 16, 19).RandomPoints(20, 15, 42).Min(25).Build();
            holes.Conforming = true;
            AssertOracleClean(holes, Run(holes, new QualityMesh2 { MinAngle = 25, Conforming = true, CoarseningRounds = 20 }));

            var regions = new B().Square(10).Hole(3, 3, 5, 3, 5, 5, 3, 5).Seg(0, 6, 10, 6, marker: 2).RegionSeed(1, 1, 1, 0.5).RegionSeed(5, 8, 2, 2.0).Min(20).Area(2.5).Build();
            regions.Conforming = true;
            AssertOracleClean(regions, Run(regions, new QualityMesh2 { MinAngle = 20, MaxArea = 2.5, Conforming = true, CoarseningRounds = 20 }));

            var locked = new B().Square(10).Seg(4, 5, 6, 5, marker: 7, locked: true).Min(20).Build();
            locked.ConstrainedQuality = true;
            AssertOracleClean(locked, Run(locked, new QualityMesh2 { MinAngle = 20, CoarseningRounds = 20, SmoothingPasses = 2 }));

            var grid = Cluster(25, false);
            grid.SnapTolerance = Math.Pow(2, -12);
            var onGrid = Run(grid, new QualityMesh2 { MinAngle = 25, Conforming = true, SnapTolerance = Math.Pow(2, -12), CoarseningRounds = 20 });
            AssertOracleClean(grid, onGrid);
            foreach (var v in onGrid.Mesh.Vertices) {
                Assert.Equal(Math.Round(v.x * 4096), v.x * 4096);
                Assert.Equal(Math.Round(v.y * 4096), v.y * 4096);
            }

            var maxAngle = Run(Cluster(20, false), new QualityMesh2 { MinAngle = 20, MaxAngle = 120, Conforming = true, CoarseningRounds = 20 });
            Assert.Empty(maxAngle.Mesh.BadTriangles);
            foreach (var t in maxAngle.Mesh.Triangles) {
                var a = maxAngle.Mesh.Vertices[t.a]; var b = maxAngle.Mesh.Vertices[t.b]; var c = maxAngle.Mesh.Vertices[t.c];
                foreach (var (u, v, w) in new[] { (a, b, c), (b, c, a), (c, a, b) })
                    Assert.True((v - u).Dot(w - u) >= -0.5 * (v - u).Length * (w - u).Length * (1 + 1e-9), "an angle above 120 degrees");
            }
        }

        static double SmallestAngle(ConstrainedMesh2 m)
        {
            double min = 180;
            foreach (var t in m.Triangles) {
                var a = m.Vertices[t.a]; var b = m.Vertices[t.b]; var c = m.Vertices[t.c];
                foreach (var (u, v, w) in new[] { (a, b, c), (b, c, a), (c, a, b) })
                    min = Math.Min(min, Math.Acos(Math.Max(-1, Math.Min(1, (v - u).Normalized.Dot((w - u).Normalized)))) * 180 / Math.PI);
            }
            return min;
        }

        /// <summary>
        /// Without an angle bound (f-34: area only) an ODT move must not lower its star's smallest angle. A pin on this one input, not
        /// a property of every input: with MinAngle 0 the removal and the (2,1) move check no angle (on a square with area 1/256 the
        /// smallest angle goes from 29.5 to 25.8 degrees). Measured 2026-11-30 here: 27.8 without, 28.8 with coarsening, lower when ODT
        /// moves may lower it (27.8, f-34 without coarsening also 27.8). Every triangle keeps the area bound (the oracle)
        /// </summary>
        [Fact]
        public void Coarsening_AreaOnly_DoesNotLowerTheSmallestAngle()
        {
            var input = new B().Square(1).Area(1.0 / 1024).Build();
            input.Conforming = true;
            var plain = Run(input, new QualityMesh2 { MinAngle = 0, MaxArea = 1.0 / 1024, Conforming = true });
            var coarse = Run(input, new QualityMesh2 { MinAngle = 0, MaxArea = 1.0 / 1024, Conforming = true, CoarseningRounds = 30 });
            AssertOracleClean(input, coarse);
            Assert.True(coarse.Mesh.Triangles.Count < plain.Mesh.Triangles.Count);
            // (the pin: 28.8 measured, 27.8 when ODT moves may lower their star, as without coarsening)
            Assert.True(SmallestAngle(coarse.Mesh) >= 28.5 && SmallestAngle(coarse.Mesh) >= SmallestAngle(plain.Mesh), "smallest angle " + SmallestAngle(plain.Mesh) + " -> " + SmallestAngle(coarse.Mesh) + ", triangles " + plain.Mesh.Triangles.Count + " -> " + coarse.Mesh.Triangles.Count);
        }

        /// <summary> where the coarsening does not run (a size function, a reached Steiner limit), a diagnostic says so and nothing changes </summary>
        [Fact]
        public void Coarsening_Skipped_IsReported()
        {
            var input = ConstrainedDelaunayMesh2Candidate.Convert(Cluster(20, false));
            var sized = new QualityMesh2 { MinAngle = 20, Conforming = true, SizeFunction = (x, y) => 0.25, CoarseningRounds = 10 }.Compute(input);
            var sizedPlain = new QualityMesh2 { MinAngle = 20, Conforming = true, SizeFunction = (x, y) => 0.25 }.Compute(input);
            Assert.Contains(sized.Diagnostics, d => d.StartsWith("coarsening skipped", StringComparison.Ordinal));
            Assert.True(SameMesh(sized.Mesh, sizedPlain.Mesh));
            var limited = new QualityMesh2 { MinAngle = 20, Conforming = true, SteinerLimit = 10, CoarseningRounds = 10 }.Compute(input);
            Assert.True(limited.Mesh.SteinerLimitReached);
            Assert.Contains(limited.Diagnostics, d => d.StartsWith("coarsening skipped", StringComparison.Ordinal));
            var normal = new QualityMesh2 { MinAngle = 20, Conforming = true, CoarseningRounds = 10 }.Compute(input);
            Assert.DoesNotContain(normal.Diagnostics, d => d.StartsWith("coarsening", StringComparison.Ordinal));
        }

        /// <summary> 0 rounds is the old behaviour bit for bit; one round is between none and many </summary>
        [Fact]
        public void Coarsening_ZeroRoundsUnchanged_OneRoundBounded()
        {
            var input = Cluster(30, false);
            var none = Run(input, new QualityMesh2 { MinAngle = 30, Conforming = true });
            var zero = Run(input, new QualityMesh2 { MinAngle = 30, Conforming = true, CoarseningRounds = 0 });
            Assert.True(SameMesh(none.Mesh, zero.Mesh));
            var one = Run(input, new QualityMesh2 { MinAngle = 30, Conforming = true, CoarseningRounds = 1 });
            var many = Run(input, new QualityMesh2 { MinAngle = 30, Conforming = true, CoarseningRounds = 100 });
            Assert.True(one.Mesh.Triangles.Count < none.Mesh.Triangles.Count && many.Mesh.Triangles.Count < one.Mesh.Triangles.Count,
                "triangles: none " + none.Mesh.Triangles.Count + ", one round " + one.Mesh.Triangles.Count + ", 100 rounds " + many.Mesh.Triangles.Count);
        }

        /// <summary> the idle rule of #1990: fewer than max(1, ceil(S / 1000)) removals of S live Steiner vertices </summary>
        [Theory]
        [InlineData(0, 0, true)]
        [InlineData(0, 500, true)]
        [InlineData(1, 999, false)]
        [InlineData(1, 1000, false)]
        [InlineData(1, 1001, true)]
        [InlineData(2, 2000, false)]
        [InlineData(2, 2001, true)]
        [InlineData(3, 2001, false)]
        [InlineData(200, 1000000, true)]
        [InlineData(1000, 1000000, false)]
        public void IdleRound_FewerThanAThousandthOfTheSteinerVertices(int removed, int steiner, bool idle)
            => Assert.Equal(idle, QualityMesh2.Refiner.IdleRound(removed, steiner));

        static ConstrainedMesh2Input AreaSquare(double scale)
        {
            var input = new ConstrainedMesh2Input();
            foreach (var (x, y) in new[] { (0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0) }) input.Points.Add(new Vector2d(x * scale, y * scale));
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false));
            return input;
        }

        static QualityMesh2 AreaMesher(double scale) => new QualityMesh2 { MinAngle = 20, MaxArea = scale * scale / 4000, CoarseningRounds = 100 };

        /// <summary>
        /// #1990: the rounds stop on small relative progress. The unit square refined to area 1/4000 at 20 degrees (about 2600 Steiner
        /// vertices, so a round with one or two removals is idle): fewer rounds than the 100 allowed, the count pinned (measured
        /// 2026-12-01: 5131 triangles; 5125 with the old rule, which counted only rounds without a removal), valid
        /// </summary>
        [Fact]
        public void Coarsening_IdleRule_StopsOnSmallRelativeProgress()
        {
            var res = AreaMesher(1).Compute(AreaSquare(1));
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.Empty(res.Mesh.BadTriangles);
            Assert.True(QualityMesh2.Refiner.CoarseningRoundsRunForTests < 100, QualityMesh2.Refiner.CoarseningRoundsRunForTests + " rounds");
            var input = new B().Square(1).Area(1.0 / 4000).Min(20).Build();
            var output = ConstrainedDelaunayMesh2Candidate.Output(res);
            output.BadTriangles = res.Mesh.BadTriangles.ToArray();
            var report = Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M3 });
            Assert.True(report.Ok, report.ToString());
            Assert.Equal(5131, res.Mesh.Triangles.Count);
        }

        /// <summary>
        /// The frontier of <see cref="QualityMesh2.CoarseningLocalSmoothing"/> is exact: with the global smoothing kept (a test switch)
        /// it gives the default's mesh bit for bit (a graded and an area-refined square, both modes, segments and a locked ring)
        /// </summary>
        [Fact]
        public void LocalSmoothing_TheFrontierAlone_ChangesNothing()
        {
            var inputs = new List<(ConstrainedMesh2Input input, QualityMesh2 mesher)> {
                (AreaSquare(1), AreaMesher(1)),
                (ConstrainedDelaunayMesh2Candidate.Convert(Cluster(30, false)), new QualityMesh2 { MinAngle = 30, Conforming = true, CoarseningRounds = 30 }),
                (ConstrainedDelaunayMesh2Candidate.Convert(Cluster(25, true)), new QualityMesh2 { MinAngle = 25, CoarseningRounds = 30 }),
                (ConstrainedDelaunayMesh2Candidate.Convert(new B().Square(16).RandomSegments(16, 4, 7).RandomSegments(16, 2, 507, locked: true).RandomPoints(16, 12, 107).Min(20).Area(1).Build()),
                    new QualityMesh2 { MinAngle = 20, MaxArea = 1, Conforming = true, CoarseningRounds = 30 }),
                // (a (2,1) move tried from v reads the triangle beyond a cavity edge on w's far side: changing it marks w, and the
                // neighbour marks reach v; without them this input differs, review of #2059)
                (Square16(59, 5, false), new QualityMesh2 { MinAngle = 20, MaxArea = 1.5, CoarseningRounds = 30 }),
            };
            foreach (var (input, mesher) in inputs) {
                var plain = mesher.Compute(input);
                ConstrainedTriangulation2Result framed;
                try { QualityMesh2.Refiner.FrontierOnlyForTests = true; framed = mesher.Compute(input); }
                finally { QualityMesh2.Refiner.FrontierOnlyForTests = false; }
                Assert.True(SameMesh(plain.Mesh, framed.Mesh), plain.Mesh.Triangles.Count + " vs " + framed.Mesh.Triangles.Count + " triangles");
            }
        }

        static QualityMesh2 LocalMesher(double scale, double area) => new QualityMesh2 { MinAngle = 20, MaxArea = scale * scale * area, CoarseningRounds = 100, CoarseningLocalSmoothing = true };

        /// <summary>
        /// The opt-in: valid (the oracle) with every bound met, the count pinned (measured 2026-12-01: 5183 triangles, the default
        /// 5131), and less than 40 % of the default's work in the three passes (vertices tried)
        /// </summary>
        [Fact]
        public void LocalSmoothing_Valid_Pinned_AndCheaper()
        {
            Assert.False(new QualityMesh2().CoarseningLocalSmoothing);
            QualityMesh2.Refiner.CoarseningTriesForTests = 0;
            var full = AreaMesher(1).Compute(AreaSquare(1));
            long fullTries = QualityMesh2.Refiner.CoarseningTriesForTests;
            QualityMesh2.Refiner.CoarseningTriesForTests = 0;
            var res = LocalMesher(1, 1.0 / 4000).Compute(AreaSquare(1));
            long localTries = QualityMesh2.Refiner.CoarseningTriesForTests;
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.Empty(res.Mesh.BadTriangles);
            var input = new B().Square(1).Area(1.0 / 4000).Min(20).Build();
            var output = ConstrainedDelaunayMesh2Candidate.Output(res);
            output.BadTriangles = res.Mesh.BadTriangles.ToArray();
            var report = Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M3 });
            Assert.True(report.Ok, report.ToString());
            // (measured 2026-12-01: 24 938 against 75 663; trying every vertex in each first removal sweep would be 33 081)
            Assert.True(5 * localTries < 2 * fullTries, "tried " + localTries + " vertices, the default " + fullTries);
            Assert.Equal(5183, res.Mesh.Triangles.Count);
            Assert.Equal(5131, full.Mesh.Triangles.Count);
        }

        [Fact]
        public void LocalSmoothing_TriesFewerVerticesInEachLaterRound()
        {
            const double area = 1.0 / 2000;
            var global = new QualityMesh2 { MinAngle = 20, MaxArea = area };
            var local = LocalMesher(1, area);
            long previousGlobal = 0, previousLocal = 0;
            try {
                for (int round = 1; round <= 5; ++round) {
                    var (globalResult, globalTotal) = ComputeThroughRound(global, round);
                    var (localResult, localTotal) = ComputeThroughRound(local, round);
                    if (round == 1) {
                        Assert.True(SameMesh(globalResult.Mesh, localResult.Mesh));
                    } else {
                        // Each deterministic run repeats the same prefix. Subtract its work to isolate this round.
                        long globalTries = globalTotal - previousGlobal;
                        long localTries = localTotal - previousLocal;
                        Assert.True(localTries > 0 && 4 * localTries < 3 * globalTries,
                            $"round {round}: local tried {localTries} vertices, global tried {globalTries}");
                    }
                    previousGlobal = globalTotal;
                    previousLocal = localTotal;
                }
            } finally {
                QualityMesh2.Refiner.CoarseningTriesForTests = 0;
            }

            static (ConstrainedTriangulation2Result, long) ComputeThroughRound(QualityMesh2 mesher, int round)
            {
                mesher.CoarseningRounds = round;
                QualityMesh2.Refiner.CoarseningTriesForTests = 0;
                var result = mesher.Compute(AreaSquare(1));
                Assert.Equal(Triangulation2Status.Success, result.Status);
                Assert.Empty(result.Mesh.BadTriangles);
                Assert.Equal(round, QualityMesh2.Refiner.CoarseningRoundsRunForTests);
                return (result, QualityMesh2.Refiner.CoarseningTriesForTests);
            }
        }

        static ConstrainedMesh2Input Square16(int seed, int segments, bool locked)
        {
            var input = new ConstrainedMesh2Input();
            foreach (var (x, y) in new[] { (0.0, 0.0), (16.0, 0.0), (16.0, 16.0), (0.0, 16.0) }) input.Points.Add(new Vector2d(x, y));
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false, 0, locked));
            var rnd = new Random(seed);
            for (int i = 0; i < 12; ++i) input.Points.Add(new Vector2d(1 + rnd.NextDouble() * 14, 1 + rnd.NextDouble() * 14));
            for (int i = 0; i < segments; ++i) { int a = 4 + rnd.Next(12), b = 4 + rnd.Next(12); if (a != b) input.Segments.Add(new Mesh2Segment(a, b)); }
            return input;
        }

        /// <summary>
        /// The opt-in's marks, pinned on a 16 x 16 square with random points and segments (measured 2026-12-01): a smoothing move marks
        /// the removal and the (2,1) move around it (256 triangles; 258 if it marks nothing), and a removal marks its neighbourhood at
        /// once (296; 298 if the marks wait for the next pass). Valid (the oracle). Not pinned, no difference seen on 240 inputs: a
        /// smoothing move marking the removal alone, without the (2,1) move (the marks are a choice of the local smoothing, not needed
        /// for the frontier's exactness)
        /// </summary>
        [Theory]
        [InlineData(1, 20.0, true, 1.5, 4, false, 256)]
        [InlineData(2, 30.0, false, 2.5, 5, true, 296)]
        public void LocalSmoothing_Marks_Pinned(int seed, double degrees, bool conforming, double area, int segments, bool locked, int triangles)
        {
            var res = new QualityMesh2 { MinAngle = degrees, MaxArea = area, Conforming = conforming, CoarseningRounds = 50, CoarseningLocalSmoothing = true, SteinerLimit = 30000 }
                .Compute(Square16(seed, segments, locked));
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.False(res.Mesh.SteinerLimitReached);
            // (the oracle: every bound met where it must be, the bad triangles excused, conformity, coverage)
            var c = Square16(seed, segments, locked);
            var input = new Mesh2Input { X = c.Points.Select(p => p.x).ToArray(), Y = c.Points.Select(p => p.y).ToArray(), MinAngleDeg = degrees, MaxArea = area };
            if (conforming) input.Conforming = true; else input.ConstrainedQuality = true;
            input.Rings.Add(new RingInput(new[] { 0, 1, 2, 3 }, false, 0, locked));
            foreach (var sg in c.Segments) input.Segments.Add(new SegmentInput(sg.A, sg.B));
            var output = ConstrainedDelaunayMesh2Candidate.Output(res);
            output.BadTriangles = res.Mesh.BadTriangles.ToArray();
            var report = Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M3 });
            Assert.True(report.Ok, report.ToString());
            Assert.Equal(triangles, res.Mesh.Triangles.Count);
        }

        /// <summary>
        /// The opt-in under every frame of Similarity.All2D() (valid, the bound met), bit for bit under 2^k (also 2^-500 and 2^200);
        /// reuse; parallel = serial; on the snap grid it is ignored (the default's mesh)
        /// </summary>
        [Fact]
        public void LocalSmoothing_Invariance_Reuse_Determinism_SnapGrid()
        {
            const double area = 1.0 / 1500;
            var mesher = LocalMesher(1, area);
            var baseline = mesher.Compute(AreaSquare(1));
            foreach (var sim in Similarity.All2D()) {
                var input = AreaSquare(1);
                input.Points = input.Points.Select(sim.Apply2d).ToList();
                var res = LocalMesher(sim.Scale, area).Compute(input);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                Assert.Empty(res.Mesh.BadTriangles);
                Assert.True(SmallestAngle(res.Mesh) >= 20 - 1e-9, sim.Name);
                if (!sim.IsExact) continue;
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) Assert.Equal(baseline.Mesh.Vertices[i] * sim.Scale, res.Mesh.Vertices[i]);
                Assert.Equal(baseline.Mesh.Triangles, res.Mesh.Triangles);
            }
            foreach (int k in new[] { -500, 200 }) {
                double s2 = Math.Pow(2, k);
                var res = LocalMesher(s2, area).Compute(AreaSquare(s2));
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) Assert.Equal(baseline.Mesh.Vertices[i] * s2, res.Mesh.Vertices[i]);
                Assert.Equal(baseline.Mesh.Triangles, res.Mesh.Triangles);
            }
            Assert.True(SameMesh(baseline.Mesh, mesher.Compute(AreaSquare(1)).Mesh), "reuse of the instance changed the result");
            var results = new ConstrainedMesh2[2];
            Parallel.For(0, results.Length, i => results[i] = LocalMesher(1, area).Compute(AreaSquare(1)).Mesh);
            foreach (var r in results) Assert.True(SameMesh(baseline.Mesh, r), "a parallel run differed from the serial one");
            // the snap grid: the option is ignored
            var gridOn = new QualityMesh2 { MinAngle = 20, MaxArea = 1, SnapTolerance = Math.Pow(2, -4), CoarseningRounds = 30, CoarseningLocalSmoothing = true }.Compute(AreaSquare(16));
            var gridOff = new QualityMesh2 { MinAngle = 20, MaxArea = 1, SnapTolerance = Math.Pow(2, -4), CoarseningRounds = 30 }.Compute(AreaSquare(16));
            Assert.True(SameMesh(gridOff.Mesh, gridOn.Mesh));
        }

        /// <summary>
        /// The idle rule under every frame of Similarity.All2D(): valid with the bound met; under the exact ones the same rounds and the
        /// scaled mesh bit for bit
        /// </summary>
        [Fact]
        public void Coarsening_IdleRule_EverySimilarity()
        {
            var baseline = AreaMesher(1).Compute(AreaSquare(1));
            int rounds = QualityMesh2.Refiner.CoarseningRoundsRunForTests;
            Assert.True(rounds > 2 && rounds < 100, rounds + " rounds");
            foreach (var sim in Similarity.All2D()) {
                var input = AreaSquare(1);
                input.Points = input.Points.Select(sim.Apply2d).ToList();
                var res = AreaMesher(sim.Scale).Compute(input);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                Assert.Empty(res.Mesh.BadTriangles);
                Assert.True(SmallestAngle(res.Mesh) >= 20 - 1e-9, sim.Name + ": smallest angle " + SmallestAngle(res.Mesh));
                if (!sim.IsExact) continue;
                Assert.Equal(rounds, QualityMesh2.Refiner.CoarseningRoundsRunForTests);
                Assert.Equal(baseline.Mesh.Vertices.Count, res.Mesh.Vertices.Count);
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) Assert.Equal(baseline.Mesh.Vertices[i] * sim.Scale, res.Mesh.Vertices[i]);
                Assert.Equal(baseline.Mesh.Triangles, res.Mesh.Triangles);
            }
            new QualityMesh2 { MinAngle = 20 }.Compute(AreaSquare(1));
            Assert.Equal(0, QualityMesh2.Refiner.CoarseningRoundsRunForTests);
        }

        /// <summary>
        /// The idle rule counts in integers: under 2^k (also 2^-500 and 2^200) the same rounds and the scaled mesh bit for bit; reuse;
        /// parallel = serial
        /// </summary>
        [Fact]
        public void Coarsening_IdleRule_ScaleInvariance_Reuse_AndParallelDeterminism()
        {
            var mesher = AreaMesher(1);
            var baseline = mesher.Compute(AreaSquare(1));
            int rounds = QualityMesh2.Refiner.CoarseningRoundsRunForTests;
            foreach (int k in new[] { -500, -3, 7, 200 }) {
                double s2 = Math.Pow(2, k);
                var res = AreaMesher(s2).Compute(AreaSquare(s2));
                Assert.Equal(rounds, QualityMesh2.Refiner.CoarseningRoundsRunForTests);
                Assert.Equal(baseline.Mesh.Triangles.Count, res.Mesh.Triangles.Count);
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) Assert.Equal(baseline.Mesh.Vertices[i] * s2, res.Mesh.Vertices[i]);
                for (int i = 0; i < baseline.Mesh.Triangles.Count; ++i) Assert.Equal(baseline.Mesh.Triangles[i], res.Mesh.Triangles[i]);
            }
            Assert.True(SameMesh(baseline.Mesh, mesher.Compute(AreaSquare(1)).Mesh), "reuse of the instance changed the result");
            var results = new ConstrainedMesh2[2];
            Parallel.For(0, results.Length, i => results[i] = AreaMesher(1).Compute(AreaSquare(1)).Mesh);
            foreach (var r in results) Assert.True(SameMesh(baseline.Mesh, r), "a parallel run differed from the serial one");
        }

        /// <summary>
        /// Similarity.All2D(): valid and the bound met under every frame, bit for bit the scaled result under 2^k; reuse; determinism.
        /// Conforming at 30 degrees, the constrained mode with lenses at 25, and MinAngle 0 with an area bound (the ODT-only angle rule)
        /// </summary>
        [Theory]
        [InlineData(30.0, false, 0.0)]
        [InlineData(25.0, true, 0.0)]
        [InlineData(0.0, false, 1.0 / 64)]
        public void Coarsening_ScaleInvariance_Reuse_AndParallelDeterminism(double degrees, bool constrained, double area)
        {
            double e = Math.Pow(2, -20);
            var basePoints = new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1), new Vector2d(0.5, 0.5), new Vector2d(0.5 + e, 0.5), new Vector2d(0.5, 0.5 + e) };
            ConstrainedMesh2Input Make(IEnumerable<Vector2d> pts) => new ConstrainedMesh2Input {
                Points = pts.ToList(),
                Rings = new List<Mesh2Ring> { new Mesh2Ring(new[] { 0, 1, 2, 3 }, false) }
            };
            QualityMesh2 Mesher() => new QualityMesh2 { MinAngle = degrees, Conforming = !constrained, CoarseningRounds = 30 };
            var mesher = Mesher();
            ConstrainedTriangulation2Result At(QualityMesh2 m, double scale, IEnumerable<Vector2d> pts)
            {
                m.MaxArea = area > 0 ? area * scale * scale : (double?)null;
                return m.Compute(Make(pts));
            }
            var baseline = At(mesher, 1, basePoints);
            Assert.Equal(Triangulation2Status.Success, baseline.Status);
            Assert.Empty(baseline.Mesh.BadTriangles);
            foreach (var sim in Similarity.All2D()) {
                var res = At(mesher, sim.Scale, basePoints.Select(sim.Apply2d));
                Assert.Equal(Triangulation2Status.Success, res.Status);
                Assert.Empty(res.Mesh.BadTriangles);
                if (!sim.IsExact) continue;
                Assert.Equal(baseline.Mesh.Vertices.Count, res.Mesh.Vertices.Count);
                Assert.Equal(baseline.Mesh.Triangles.Count, res.Mesh.Triangles.Count);
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) {
                    Assert.Equal(baseline.Mesh.Vertices[i].x * sim.Scale, res.Mesh.Vertices[i].x);
                    Assert.Equal(baseline.Mesh.Vertices[i].y * sim.Scale, res.Mesh.Vertices[i].y);
                }
                for (int i = 0; i < baseline.Mesh.Triangles.Count; ++i) Assert.Equal(baseline.Mesh.Triangles[i], res.Mesh.Triangles[i]);
            }
            // 2^-500 and 2^200 (the coordinate limit is 1e70): far from the frames above (the ODT and sift frames are scaled locally)
            foreach (int k in new[] { -500, 200 }) {
                double s2 = Math.Pow(2, k);
                var res = At(mesher, s2, basePoints.Select(p => p * s2));
                Assert.Equal(baseline.Mesh.Vertices.Count, res.Mesh.Vertices.Count);
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) Assert.Equal(baseline.Mesh.Vertices[i] * s2, res.Mesh.Vertices[i]);
            }
            Assert.True(SameMesh(baseline.Mesh, At(mesher, 1, basePoints).Mesh), "reuse of the instance changed the result");
            var results = new ConstrainedMesh2[4];
            Parallel.For(0, results.Length, i => results[i] = At(Mesher(), 1, basePoints).Mesh);
            foreach (var r in results) Assert.True(SameMesh(baseline.Mesh, r), "a parallel run differed from the serial one");
        }
    }
}
