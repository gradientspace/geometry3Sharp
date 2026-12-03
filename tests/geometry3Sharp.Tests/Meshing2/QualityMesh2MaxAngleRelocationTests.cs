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
    /// The two phases of the maximum angle (<see cref="QualityMesh2.MaxAngle"/>, docs/design/Q3_MAX_ANGLE.md 4.1): refinement for the
    /// other bounds first, then the free Steiner vertices moved to lower their stars' largest angles, then the splits for the maximum
    /// angle. Results judged by the oracle, not only by the status.
    /// </summary>
    public class QualityMesh2MaxAngleRelocationTests
    {
        static Mesh2Input Cluster(double degrees, double e)
            => new B().Square(1).Point(0.5, 0.5).Point(0.5 + e, 0.5).Point(0.5, 0.5 + e).Min(degrees).Build();

        static ConstrainedTriangulation2Result Run(Mesh2Input input, QualityMesh2 mesher)
        {
            var res = mesher.Compute(ConstrainedDelaunayMesh2Candidate.Convert(input));
            Assert.True(res.Status == Triangulation2Status.Success, string.Join("; ", res.Diagnostics));
            return res;
        }

        static void AssertOracleClean(Mesh2Input input, ConstrainedTriangulation2Result res)
        {
            var output = ConstrainedDelaunayMesh2Candidate.Output(res);
            output.BadTriangles = res.Mesh.BadTriangles.ToArray();
            output.SteinerLimitReached = res.Mesh.SteinerLimitReached;
            var report = Oracle.Check(input, output, new OracleExpect { Milestone = Milestone.M3 });
            Assert.True(report.Ok, "oracle: " + string.Join("\n", report.Violations.Select(v => v.ToString())));
        }

        /// <summary> the oracle's input for a run of <paramref name="m"/> on <paramref name="c"/> (the bounds, the mode, the snap tolerance, the rings and segments) </summary>
        static Mesh2Input OracleInput(ConstrainedMesh2Input c, QualityMesh2 m)
        {
            var input = new Mesh2Input { X = c.Points.Select(p => p.x).ToArray(), Y = c.Points.Select(p => p.y).ToArray(),
                MinAngleDeg = m.MinAngle, MaxAngleDeg = m.MaxAngle, MaxArea = m.MaxArea, SnapTolerance = m.SnapTolerance, SteinerLimit = m.SteinerLimit };
            if (m.Conforming) input.Conforming = true; else input.ConstrainedQuality = true;
            foreach (var r in c.Rings) input.Rings.Add(new RingInput(r.Vertices.ToArray(), r.Hole, r.Marker, r.Locked));
            foreach (var sg in c.Segments) input.Segments.Add(new SegmentInput(sg.A, sg.B, sg.Marker, sg.Locked));
            return input;
        }

        static double LargestAngle(ConstrainedMesh2 m)
        {
            double max = 0;
            foreach (var t in m.Triangles) {
                var a = m.Vertices[t.a]; var b = m.Vertices[t.b]; var c = m.Vertices[t.c];
                foreach (var (u, v, w) in new[] { (a, b, c), (b, c, a), (c, a, b) })
                    max = Math.Max(max, Math.Acos(Math.Max(-1, Math.Min(1, (v - u).Normalized.Dot((w - u).Normalized)))) * 180 / Math.PI);
            }
            return max;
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

        /// <summary>
        /// Graded inputs at 100 and 95 degrees, both modes: every triangle within both bounds, the result valid, vertices actually moved.
        /// The counts are pinned like golden rows (measured 2026-12-01); they change without the relocation, without the second phase,
        /// or with the pass cap at 0 or 1
        /// </summary>
        [Theory]
        [InlineData(20.0, 100.0, false, PinA)]
        [InlineData(20.0, 100.0, true, PinB)]
        [InlineData(33.0, 95.0, false, PinC)]
        public void TwoPhases_GradedInput_BoundsMet_CountPinned(double degrees, double maxAngle, bool constrained, int triangles)
        {
            var input = Cluster(degrees, Math.Pow(2, -20));
            input.MaxAngleDeg = maxAngle;
            if (constrained) input.ConstrainedQuality = true; else input.Conforming = true;
            QualityMesh2.Refiner.RelocatedForTests = 0; QualityMesh2.Refiner.RelocationEvaluationsForTests = 0;
            var res = Run(input, new QualityMesh2 { MinAngle = degrees, MaxAngle = maxAngle, Conforming = !constrained });
            Assert.True(QualityMesh2.Refiner.RelocatedForTests > 0, "no vertex was relocated");
            // (every move is one of the evaluated candidates)
            Assert.True(QualityMesh2.Refiner.RelocationEvaluationsForTests >= QualityMesh2.Refiner.RelocatedForTests, "evaluations " + QualityMesh2.Refiner.RelocationEvaluationsForTests);
            Assert.Empty(res.Mesh.BadTriangles);
            Assert.False(res.Mesh.SteinerLimitReached);
            Assert.True(LargestAngle(res.Mesh) <= maxAngle + 1e-9);
            AssertOracleClean(input, res);
            Assert.Equal(triangles, res.Mesh.Triangles.Count);
        }

        const int PinA = 558, PinB = 385, PinC = 15192;

        /// <summary> the pass cap: one pass and no pass give other meshes than the default (16, cut earlier when a pass moves nothing) </summary>
        [Fact]
        public void PassCap_ZeroAndOnePass_Differ()
        {
            var input = ConstrainedDelaunayMesh2Candidate.Convert(Cluster(20, Math.Pow(2, -20)));
            QualityMesh2 M() => new QualityMesh2 { MinAngle = 20, MaxAngle = 100, Conforming = true };
            var full = M().Compute(input);
            try {
                QualityMesh2.Refiner.RelocationPassesForTests = 0;
                var none = M().Compute(input);
                QualityMesh2.Refiner.RelocationPassesForTests = 1;
                var one = M().Compute(input);
                Assert.False(SameMesh(full.Mesh, none.Mesh));
                Assert.False(SameMesh(full.Mesh, one.Mesh));
                Assert.Empty(one.Mesh.BadTriangles);
                Assert.Empty(none.Mesh.BadTriangles);
            } finally { QualityMesh2.Refiner.RelocationPassesForTests = null; }
        }

        /// <summary>
        /// Only free Steiner vertices move: the input points stay where they are, and every vertex of a subsegment lies on an input
        /// segment (free and locked segments, a hole, both modes, 95 degrees)
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OnlyFreeSteinerVerticesMove(bool constrained)
        {
            var input = new B().Square(32).Hole(12, 12, 18, 12, 18, 15, 12, 15).RandomSegments(32, 4, 7).RandomSegments(32, 2, 507, locked: true)
                .RandomPoints(32, 12, 107).Min(20).Build();
            input.MaxAngleDeg = 95;
            if (constrained) input.ConstrainedQuality = true; else input.Conforming = true;
            QualityMesh2.Refiner.RelocatedForTests = 0;
            var res = Run(input, new QualityMesh2 { MinAngle = 20, MaxAngle = 95, Conforming = !constrained, SteinerLimit = 50000 });
            Assert.True(QualityMesh2.Refiner.RelocatedForTests > 0, "no vertex was relocated");
            AssertOracleClean(input, res);
            var m = res.Mesh;
            for (int i = 0; i < input.Count; ++i) Assert.Equal(new Vector2d(input.X[i], input.Y[i]), m.Vertices[m.InputToVertex[i]]);
            // the input segments: free and locked ones, the rings' edges
            var segs = new List<(Vector2d a, Vector2d b)>();
            foreach (var sg in input.Segments) segs.Add((new Vector2d(input.X[sg.A], input.Y[sg.A]), new Vector2d(input.X[sg.B], input.Y[sg.B])));
            foreach (var r in input.Rings) {
                int n = r.Vertices.Length > 1 && r.Vertices[0] == r.Vertices[r.Vertices.Length - 1] ? r.Vertices.Length - 1 : r.Vertices.Length;
                for (int i = 0; i < n; ++i) { int a = r.Vertices[i], b = r.Vertices[(i + 1) % n]; segs.Add((new Vector2d(input.X[a], input.Y[a]), new Vector2d(input.X[b], input.Y[b]))); }
            }
            // (split points and crossings are rounded to doubles, so "on" is within 1e-12 of the 32-wide square: a moved vertex is far off)
            bool OnSegment(Vector2d p) => segs.Any(sg => {
                var d = sg.b - sg.a; double t = Math.Max(0, Math.Min(1, (p - sg.a).Dot(d) / d.LengthSquared));
                return (sg.a + d * t - p).Length <= 1e-12 * 32;
            });
            foreach (var sub in m.Subsegments) {
                Assert.True(OnSegment(m.Vertices[sub.A]), "a subsegment vertex off every input segment: " + m.Vertices[sub.A]);
                Assert.True(OnSegment(m.Vertices[sub.B]), "a subsegment vertex off every input segment: " + m.Vertices[sub.B]);
            }
        }

        /// <summary>
        /// Similarity.All2D(): valid and within the bounds; under 2^k (also 2^-1000 to 2^200) the scaled result bit for bit, triangles
        /// compared; reuse; parallel = serial (no parallel path: no state between calls or instances); vertices are relocated here
        /// </summary>
        [Fact]
        public void Relocation_ScaleInvariance_Reuse_Determinism()
        {
            double e = Math.Pow(2, -16);
            var basePoints = new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1), new Vector2d(0.5, 0.5), new Vector2d(0.5 + e, 0.5), new Vector2d(0.5, 0.5 + e) };
            ConstrainedMesh2Input Make(IEnumerable<Vector2d> pts) => new ConstrainedMesh2Input { Points = pts.ToList(), Rings = new List<Mesh2Ring> { new Mesh2Ring(new[] { 0, 1, 2, 3 }, false) } };
            QualityMesh2 Mesher() => new QualityMesh2 { MinAngle = 25, MaxAngle = 100, Conforming = true };
            var mesher = Mesher();
            QualityMesh2.Refiner.RelocatedForTests = 0;
            var baseline = mesher.Compute(Make(basePoints));
            Assert.True(QualityMesh2.Refiner.RelocatedForTests > 0, "no vertex was relocated");
            Assert.Empty(baseline.Mesh.BadTriangles);
            void Same(ConstrainedMesh2 res, double s)
            {
                Assert.Equal(baseline.Mesh.Vertices.Count, res.Vertices.Count);
                Assert.Equal(baseline.Mesh.Triangles.Count, res.Triangles.Count);
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) Assert.Equal(baseline.Mesh.Vertices[i] * s, res.Vertices[i]);
                for (int i = 0; i < baseline.Mesh.Triangles.Count; ++i) Assert.Equal(baseline.Mesh.Triangles[i], res.Triangles[i]);
            }
            void SameReport(ConstrainedTriangulation2Result res)
            {
                Assert.Equal(baseline.Mesh.BadTriangles, res.Mesh.BadTriangles);
                Assert.Equal(baseline.Diagnostics, res.Diagnostics);
            }
            foreach (var sim in Similarity.All2D()) {
                var res = mesher.Compute(Make(basePoints.Select(sim.Apply2d)));
                Assert.Equal(Triangulation2Status.Success, res.Status);
                Assert.Empty(res.Mesh.BadTriangles);
                // (every frame, the rotated ones too: the bounds themselves, not only the status)
                Assert.True(LargestAngle(res.Mesh) <= 100 + 1e-9, sim.Name + ": largest angle " + LargestAngle(res.Mesh));
                if (sim.IsExact) { Same(res.Mesh, sim.Scale); SameReport(res); }
            }
            foreach (int k in new[] { -1000, -900, -540, -500, 200 }) {
                double s = Math.Pow(2, k);
                var res = mesher.Compute(Make(basePoints.Select(p => p * s)));
                Same(res.Mesh, s);
                SameReport(res);
            }
            Assert.True(SameMesh(baseline.Mesh, mesher.Compute(Make(basePoints)).Mesh), "reuse of the instance changed the result");
            var results = new ConstrainedMesh2[4];
            Parallel.For(0, results.Length, i => results[i] = Mesher().Compute(Make(basePoints)).Mesh);
            foreach (var r in results) Assert.True(SameMesh(baseline.Mesh, r), "a parallel run differed from the serial one");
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

        static ConstrainedMesh2Input SquareWithSegments(int seed)
        {
            var input = new ConstrainedMesh2Input();
            foreach (var (x, y) in new[] { (0.0, 0.0), (16.0, 0.0), (16.0, 16.0), (0.0, 16.0) }) input.Points.Add(new Vector2d(x, y));
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false));
            var rng = new Random(seed);
            for (int i = 0; i < 12; ++i) input.Points.Add(new Vector2d(1 + rng.NextDouble() * 14, 1 + rng.NextDouble() * 14));
            for (int i = 0; i < 10; ++i) {
                int a = 4 + rng.Next(12), b = 4 + rng.Next(12);
                if (a != b) input.Segments.Add(new Mesh2Segment(a, b));
            }
            return input;
        }

        static void AssertSameResult(ConstrainedTriangulation2Result none, ConstrainedTriangulation2Result loose, string what)
        {
            Assert.True(SameMesh(none.Mesh, loose.Mesh), what + ": " + none.Mesh.Triangles.Count + " vs " + loose.Mesh.Triangles.Count + " triangles");
            Assert.Equal(none.Mesh.BadTriangles, loose.Mesh.BadTriangles);
            Assert.Equal(none.Diagnostics, loose.Diagnostics);
        }

        /// <summary>
        /// A maximum angle no triangle reaches changes nothing, also where the first phase gave triangles up (locked edges: their
        /// exemptions survive the phase switch unless a relocation changed the triangle; review of PR 2: with all of them dropped
        /// seed 10 got 227 instead of 221 triangles at MaxAngle 179.9)
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NonBindingMaxAngle_LockedRing_Unchanged(bool conforming)
        {
            int compared = 0;
            for (int seed = 0; seed < 16; ++seed) {
                var none = new QualityMesh2 { MinAngle = 20, MaxArea = 2, Conforming = conforming, SteinerLimit = 3000 }.Compute(LockedPentagon(seed));
                if (LargestAngle(none.Mesh) >= 179.8) continue;
                var loose = new QualityMesh2 { MinAngle = 20, MaxAngle = 179.9, MaxArea = 2, Conforming = conforming, SteinerLimit = 3000 }.Compute(LockedPentagon(seed));
                AssertSameResult(none, loose, "seed " + seed);
                ++compared;
            }
            Assert.True(compared >= 8, compared + " seeds compared");
        }

        /// <summary>
        /// The same on the snap grid: the phase switch takes the place of the grid's re-sweep, refusals dropped and counts reset after
        /// a sweep that inserted (review of PR 2: without that, subsegments refused in the first phase were never tried again, other
        /// meshes and bad lists than without MaxAngle and a stale diagnostic)
        /// </summary>
        [Fact]
        public void NonBindingMaxAngle_SnapGrid_Unchanged()
        {
            int compared = 0;
            for (int seed = 0; seed < 64; ++seed) {
                var none = new QualityMesh2 { MinAngle = 33, SnapTolerance = 1.0, Conforming = true, SteinerLimit = 20000 }.Compute(SquareWithSegments(seed));
                if (none.Status != Triangulation2Status.Success || LargestAngle(none.Mesh) >= 179.8) continue;
                var loose = new QualityMesh2 { MinAngle = 33, MaxAngle = 179.9, SnapTolerance = 1.0, Conforming = true, SteinerLimit = 20000 }.Compute(SquareWithSegments(seed));
                AssertSameResult(none, loose, "seed " + seed);
                ++compared;
            }
            Assert.True(compared >= 32, compared + " seeds compared");
        }

        /// <summary> a relocated vertex takes the height of the reference surface at its new place (a plane here, so exactly
        /// up to rounding) </summary>
        [Fact]
        public void Relocation_Heights_FollowTheReferenceSurface()
        {
            double e = Math.Pow(2, -20);
            var pts = new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1), new Vector2d(0.5, 0.5), new Vector2d(0.5 + e, 0.5), new Vector2d(0.5, 0.5 + e) };
            double H(Vector2d p) => 1 + 2 * p.x + 3 * p.y;
            var input = new ConstrainedMesh2Input { Points = pts.ToList(), Heights = pts.Select(H).ToList(), Rings = new List<Mesh2Ring> { new Mesh2Ring(new[] { 0, 1, 2, 3 }, false) } };
            QualityMesh2.Refiner.RelocatedForTests = 0;
            var res = new QualityMesh2 { MinAngle = 20, MaxAngle = 100, Conforming = true }.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.True(QualityMesh2.Refiner.RelocatedForTests > 0, "no vertex was relocated");
            var m = res.Mesh;
            Assert.Equal(m.Vertices.Count, m.Heights.Count);
            for (int i = 0; i < m.Vertices.Count; ++i)
                Assert.True(Math.Abs(m.Heights[i] - H(m.Vertices[i])) <= 1e-9, "vertex " + i + ": height " + m.Heights[i] + ", plane " + H(m.Vertices[i]));
        }

        /// <summary> the review's input shape: a 16 x 16 square (a locked ring or not), 12 random points in [1, 15]^2, random segments between them </summary>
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
        /// Work bound (review of PR 2): a run that the Steiner limit stopped in the first phase leaves fans of thousands of triangles;
        /// the relocation skips such a run, and stars above <see cref="QualityMesh2.Refiner.MaxRelocationDegree"/> triangles, so the
        /// maximum angle costs about what the run without it costs (before: 72 s at the limit 10 000 against 0.4 s without MaxAngle)
        /// </summary>
        [Fact]
        public void SteinerLimitedRun_RelocationWithinTheWorkBound()
        {
            var input = Square16(0, 6, true);
            QualityMesh2 M(double? maxAngle) => new QualityMesh2 { MinAngle = 20, MaxAngle = maxAngle, SizeFunction = (x, y) => 0.5 + 0.2 * x, SteinerLimit = 10000 };
            var w0 = System.Diagnostics.Stopwatch.StartNew();
            var none = M(null).Compute(input);
            w0.Stop();
            Assert.True(none.Mesh.SteinerLimitReached);
            QualityMesh2.Refiner.RelocatedForTests = 0;
            var w1 = System.Diagnostics.Stopwatch.StartNew();
            var with = M(150).Compute(input);
            w1.Stop();
            Assert.Equal(Triangulation2Status.Success, with.Status);
            Assert.True(with.Mesh.SteinerLimitReached);
            // (a run stopped by the limit is not relocated: the second phase cannot insert anything there either)
            Assert.Equal(0, QualityMesh2.Refiner.RelocatedForTests);
            Assert.True(w1.ElapsedMilliseconds < 5 * w0.ElapsedMilliseconds + 1000 && w1.ElapsedMilliseconds < 5000,
                "MaxAngle 150: " + w1.ElapsedMilliseconds + " ms, without: " + w0.ElapsedMilliseconds + " ms");
        }

        /// <summary>
        /// A triangle too big and too obtuse keeps the circumcentre, also in the second phase (review of PR 2: with a size function the
        /// fan triangles of a second-phase insertion can be both). A step size function (0.4 left of x = 8, 2 right of it) at 95
        /// degrees, pinned (measured 2026-12-01; 4290 and 4365 triangles when such triangles take the Voronoi candidate): every
        /// triangle within the bounds
        /// </summary>
        [Theory]
        [InlineData(16, 4288)]
        [InlineData(17, 4367)]
        public void SizeFunction_SizeBadObtuseTriangles_KeepTheCircumcentre(int seed, int triangles)
        {
            var res = new QualityMesh2 { MinAngle = 20, MaxAngle = 95, SizeFunction = (x, y) => x < 8 ? 0.4 : 2.0, SteinerLimit = 20000 }
                .Compute(Square16(seed, 4, false));
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.False(res.Mesh.SteinerLimitReached);
            Assert.Empty(res.Mesh.BadTriangles);
            Assert.True(LargestAngle(res.Mesh) <= 95 + 1e-9);
            Assert.Equal(triangles, res.Mesh.Triangles.Count);
        }

        /// <summary> the unit square with three points 2^-e apart at its centre (as ConstrainedMesh2Input) </summary>
        static ConstrainedMesh2Input ClusterInput(int e)
        {
            double d = Math.Pow(2, -e);
            var input = new ConstrainedMesh2Input();
            foreach (var p in new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1), new Vector2d(0.5, 0.5), new Vector2d(0.5 + d, 0.5), new Vector2d(0.5, 0.5 + d) })
                input.Points.Add(p);
            input.Rings.Add(new Mesh2Ring(new[] { 0, 1, 2, 3 }, false));
            return input;
        }

        /// <summary>
        /// Pinned rows for the mutation shard quality-relocate (tests/mutation/README.md; measured 2026-12-01): each row's count
        /// changes under the mutant named, which no other test kills: (a) a star of exactly 3 triangles taken as too small (500 ->
        /// 492); (b) the Voronoi walk crossing a constrained edge (126 -> 122); (c) the circumcentres of the walk not limited to
        /// 4 r^2 (247 -> 249); (d) the Voronoi candidate on the snap grid (373 -> 175); (e) the candidate also for triangles below
        /// MinAngle (250 -> 247); (f) the relocation's smallest-angle bookkeeping of the old star (the maximum instead of the
        /// minimum, or no count of the triangles below the bound: 5056 -> 5006). Valid results with the pinned bad lists
        /// </summary>
        [Theory]
        [InlineData("a", 500, 48)]
        [InlineData("b", 126, 10)]
        [InlineData("c", 247, 0)]
        [InlineData("d", 373, 14)]
        [InlineData("e", 250, 0)]
        [InlineData("f", 5056, 50)]
        public void MutationShard_PinnedRows(string row, int triangles, int bad)
        {
            ConstrainedMesh2Input input; QualityMesh2 m;
            switch (row) {
                case "a": input = Square16(3, 4, true); m = new QualityMesh2 { MinAngle = 20, MaxAngle = 95, MaxArea = 2 }; break;
                case "b": input = Square16(5, 4, false); m = new QualityMesh2 { MinAngle = 20, MaxAngle = 100 }; break;
                case "c": input = ClusterInput(8); m = new QualityMesh2 { MinAngle = 20, MaxAngle = 95 }; break;
                case "d": input = Square16(0, 4, false); m = new QualityMesh2 { MinAngle = 20, MaxAngle = 95, SnapTolerance = 0.25 }; break;
                case "e": input = ClusterInput(8); m = new QualityMesh2 { MinAngle = 25, MaxAngle = 95, Conforming = true }; break;
                default: input = Square16(11, 4, true); m = new QualityMesh2 { MinAngle = 20, MaxAngle = 100 }; break;
            }
            m.SteinerLimit = 30000;
            var res = m.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.False(res.Mesh.SteinerLimitReached);
            AssertOracleClean(OracleInput(input, m), res);
            Assert.Equal(triangles, res.Mesh.Triangles.Count);
            Assert.Equal(bad, res.Mesh.BadTriangles.Count);
        }

        /// <summary> Square16 without the ring: the hull is the domain, the first source is an input segment </summary>
        static ConstrainedMesh2Input Square16NoRing(int seed, int segments)
        {
            var input = new ConstrainedMesh2Input();
            foreach (var (x, y) in new[] { (0.0, 0.0), (16.0, 0.0), (16.0, 16.0), (0.0, 16.0) }) input.Points.Add(new Vector2d(x, y));
            var rnd = new Random(seed);
            for (int i = 0; i < 12; ++i) input.Points.Add(new Vector2d(1 + rnd.NextDouble() * 14, 1 + rnd.NextDouble() * 14));
            for (int i = 0; i < segments; ++i) { int a = 4 + rnd.Next(12), b = 4 + rnd.Next(12); if (a != b) input.Segments.Add(new Mesh2Segment(a, b)); }
            return input;
        }

        /// <summary>
        /// A pinned row for the mutation shard quality-relocate (measured 2026-12-01): on a hull with interior segments the Voronoi
        /// edges across a constraint give no candidate (the constraint test of the edge loop removed: 8 of 160 probe meshes differ,
        /// these three rows by 1 or 2 triangles). Valid (the oracle), the pinned bad lists
        /// </summary>
        [Theory]
        [InlineData(3, 20.0, 95.0, true, 687, 4)]
        [InlineData(15, 20.0, 95.0, false, 159, 0)]
        [InlineData(25, 20.0, 95.0, false, 84, 0)]
        public void MutationShard_NoRing_Rows(int seed, double degrees, double maxAngle, bool conforming, int triangles, int bad)
        {
            var input = Square16NoRing(seed, 3 + seed % 4);
            var m = new QualityMesh2 { MinAngle = degrees, MaxAngle = maxAngle, Conforming = conforming, SteinerLimit = 30000 };
            var res = m.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            Assert.False(res.Mesh.SteinerLimitReached);
            AssertOracleClean(OracleInput(input, m), res);
            Assert.Equal(triangles, res.Mesh.Triangles.Count);
            Assert.Equal(bad, res.Mesh.BadTriangles.Count);
        }

        /// <summary>
        /// Pinned rows for the mutation shard quality-relocate (measured 2026-12-01): on the snap grid the refusals of the first phase
        /// (the subsegments with no split point) are dropped at the phase switch, as at a re-sweep (without `unsplittable.Clear()`
        /// 9 of 400 seeds differ, and NonBindingMaxAngle_SnapGrid_Unchanged also fails). Valid (the oracle), the pinned bad lists
        /// </summary>
        [Theory]
        [InlineData(23, 63, 12)]
        [InlineData(58, 81, 28)]
        [InlineData(109, 75, 17)]
        [InlineData(136, 68, 29)]
        public void MutationShard_SnapGrid_Rows(int seed, int triangles, int bad)
        {
            var input = Square16(seed, 10, false);
            var m = new QualityMesh2 { MinAngle = 33, MaxAngle = 179.9, SnapTolerance = 1.0, Conforming = true, SteinerLimit = 20000 };
            var res = m.Compute(input);
            Assert.Equal(Triangulation2Status.Success, res.Status);
            AssertOracleClean(OracleInput(input, m), res);
            Assert.Equal(triangles, res.Mesh.Triangles.Count);
            Assert.Equal(bad, res.Mesh.BadTriangles.Count);
        }

        /// <summary>
        /// The degree cap's comparisons, pinned (measured 2026-12-01): a cap of 5, 6, 7 and 8 triangles give 532, 451, 532 and 558
        /// triangles on the graded cluster (a star of exactly the cap moves; a star one above does not and is not cut short; the
        /// `>=` of either comparison gives other counts). Valid (the oracle)
        /// </summary>
        [Theory]
        [InlineData(5, 532, 27)]
        [InlineData(6, 451, 59)]
        [InlineData(7, 532, 66)]
        [InlineData(8, 558, 70)]
        public void DegreeCap_FiveToEight_Pinned(int cap, int triangles, int relocated)
        {
            var input = ClusterInput(20);
            try {
                QualityMesh2.Refiner.MaxRelocationDegreeForTests = cap; QualityMesh2.Refiner.RelocatedForTests = 0;
                var m = new QualityMesh2 { MinAngle = 20, MaxAngle = 100, Conforming = true, SteinerLimit = 30000 };
                var res = m.Compute(input);
                Assert.Equal(Triangulation2Status.Success, res.Status);
                AssertOracleClean(OracleInput(input, m), res);
                Assert.Equal(triangles, res.Mesh.Triangles.Count);
                Assert.Equal(relocated, QualityMesh2.Refiner.RelocatedForTests);
            } finally { QualityMesh2.Refiner.MaxRelocationDegreeForTests = null; }
        }

        /// <summary>
        /// Cancellation between the passes: the token is cancelled from the size function during the first candidate evaluation of the
        /// relocation (the size function is asked by every move check). The run is two dozen triangles (the cluster 2^-3 apart), so the
        /// refinement's own check (every 256 dequeues) cannot see the cancellation before the run ends: only the check at the start of
        /// the next pass throws (the removed check returns a mesh of 23 triangles)
        /// </summary>
        [Fact]
        public void Relocation_CancelledDuringTheFirstPass_ThrowsAtTheNextPass()
        {
            using (var cts = new System.Threading.CancellationTokenSource()) {
                QualityMesh2.Refiner.RelocationEvaluationsForTests = 0;
                var mesher = new QualityMesh2 { MinAngle = 20, MaxAngle = 95, SteinerLimit = 30000,
                    SizeFunction = (x, y) => { if (QualityMesh2.Refiner.RelocationEvaluationsForTests > 0) cts.Cancel(); return 1e9; } };
                Assert.Throws<OperationCanceledException>(() => mesher.Compute(ClusterInput(3), cts.Token));
                Assert.True(QualityMesh2.Refiner.RelocationEvaluationsForTests > 0);
            }
        }

        /// <summary> the degree cap: with a cap below every star no vertex moves, and the result is that of no relocation </summary>
        [Fact]
        public void DegreeCap_BelowEveryStar_NothingMoves()
        {
            var input = ConstrainedDelaunayMesh2Candidate.Convert(Cluster(20, Math.Pow(2, -20)));
            QualityMesh2 M() => new QualityMesh2 { MinAngle = 20, MaxAngle = 100, Conforming = true };
            ConstrainedTriangulation2Result capped, none;
            try {
                QualityMesh2.Refiner.MaxRelocationDegreeForTests = 2;
                QualityMesh2.Refiner.RelocatedForTests = 0;
                capped = M().Compute(input);
                Assert.Equal(0, QualityMesh2.Refiner.RelocatedForTests);
                QualityMesh2.Refiner.MaxRelocationDegreeForTests = null;
                QualityMesh2.Refiner.RelocationPassesForTests = 0;
                none = M().Compute(input);
            } finally { QualityMesh2.Refiner.MaxRelocationDegreeForTests = null; QualityMesh2.Refiner.RelocationPassesForTests = null; }
            Assert.True(SameMesh(capped.Mesh, none.Mesh));
            Assert.Empty(capped.Mesh.BadTriangles);
        }

        /// <summary> on the snap grid the relocation does not run (the moves would need rounding); the result stays valid </summary>
        [Fact]
        public void SnapGrid_NoRelocation()
        {
            var input = Cluster(20, Math.Pow(2, -8));
            input.SnapTolerance = Math.Pow(2, -12);
            input.MaxAngleDeg = 100;
            input.Conforming = true;
            QualityMesh2.Refiner.RelocatedForTests = 0;
            var res = Run(input, new QualityMesh2 { MinAngle = 20, MaxAngle = 100, Conforming = true, SnapTolerance = Math.Pow(2, -12) });
            Assert.Equal(0, QualityMesh2.Refiner.RelocatedForTests);
            AssertOracleClean(input, res);
        }
    }
}
