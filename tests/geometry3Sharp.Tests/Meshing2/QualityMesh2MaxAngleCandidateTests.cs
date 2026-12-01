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
    /// The split point of a triangle bad by its largest angle only (<see cref="QualityMesh2.MaxAngle"/>): a point on the Voronoi edges
    /// near it whose whole cavity meets both angle bounds (after Erten and Ungor, ISVD 2009), the circumcentre only where there is none.
    /// docs/design/Q3_MAX_ANGLE.md section 4. The results are judged by the oracle, not only by the status.
    /// </summary>
    public class QualityMesh2MaxAngleCandidateTests
    {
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

        /// <summary> f-40's random points and f-23's square: at MaxAngle 95 the circumcentre split ran into the Steiner limit </summary>
        static Mesh2Input F40(double degrees) => new B().Square(16).RandomPoints(16, 30, 40).Min(degrees).Build();
        static Mesh2Input F23(double degrees) => new B().Square(10).Area(0.5).Min(degrees).Build();

        /// <summary>
        /// At MaxAngle 95 these runs reached a Steiner limit of 20 000 with the circumcentre split (measured 2026-11-30: 200 000 was
        /// not enough either); with the candidates they finish, every triangle within both bounds, judged valid. The counts are pinned
        /// like golden rows (a deliberate change of the candidates changes them)
        /// </summary>
        [Theory]
        [InlineData("f-40", 33.0, 95.0, 165)]
        [InlineData("f-23", 30.0, 95.0, 316)]
        public void MaxAngle95_PreviouslyAtTheLimit_Finishes(string name, double degrees, double maxAngle, int triangles)
        {
            var input = name == "f-40" ? F40(degrees) : F23(degrees);
            input.MaxAngleDeg = maxAngle;
            input.Conforming = true;
            var res = Run(input, new QualityMesh2 { MinAngle = degrees, MaxAngle = maxAngle, MaxArea = input.MaxArea, Conforming = true, SteinerLimit = 20000 });
            Assert.False(res.Mesh.SteinerLimitReached);
            Assert.Empty(res.Mesh.BadTriangles);
            Assert.True(LargestAngle(res.Mesh) <= maxAngle + 1e-9, "largest angle " + LargestAngle(res.Mesh));
            AssertOracleClean(input, res);
            Assert.Equal(triangles, res.Mesh.Triangles.Count);
        }

        /// <summary>
        /// MaxAngle 100 on a graded input (three points 2^-20 apart): far fewer triangles than with the circumcentre split (measured
        /// 2026-11-30: f-11/a at 20 degrees 1708 before, 568 after), the bound met and the result valid, in both modes
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MaxAngle100_GradedInput_FewerTriangles_BoundMet(bool constrained)
        {
            double e = Math.Pow(2, -20);
            var input = new B().Square(1).Point(0.5, 0.5).Point(0.5 + e, 0.5).Point(0.5, 0.5 + e).Min(20).Build();
            input.MaxAngleDeg = 100;
            if (constrained) input.ConstrainedQuality = true; else input.Conforming = true;
            var res = Run(input, new QualityMesh2 { MinAngle = 20, MaxAngle = 100, Conforming = !constrained });
            Assert.Empty(res.Mesh.BadTriangles);
            Assert.True(LargestAngle(res.Mesh) <= 100 + 1e-9);
            AssertOracleClean(input, res);
            Assert.True(res.Mesh.Triangles.Count < 1000, res.Mesh.Triangles.Count + " triangles");
        }

        /// <summary> holes, free and locked segments, regions with areas, at MaxAngle 100: every result valid and within both bounds </summary>
        [Fact]
        public void MaxAngle_SegmentsHolesRegions_OracleValid()
        {
            foreach (ulong seed in new ulong[] { 3, 11 })
                foreach (bool constrained in new[] { false, true }) {
                    var input = new B().Square(32).Hole(12, 12, 18, 12, 18, 15, 12, 15).RandomSegments(32, 4, seed).RandomSegments(32, 2, seed + 500, locked: true)
                        .RandomPoints(32, 12, seed + 100).RegionSeed(1, 1, 1, 8).Min(25).Build();
                    input.MaxAngleDeg = 100;
                    if (constrained) input.ConstrainedQuality = true; else input.Conforming = true;
                    var res = Run(input, new QualityMesh2 { MinAngle = 25, MaxAngle = 100, Conforming = !constrained, SteinerLimit = 50000 });
                    Assert.False(res.Mesh.SteinerLimitReached);
                    AssertOracleClean(input, res);
                }
        }

        /// <summary>
        /// Similarity.All2D(): valid and within the bounds under every frame, the scaled result bit for bit under 2^k (also 2^-500 to
        /// 2^-1000 and 2^200); reuse of one instance; repeated and parallel runs equal (the search has no parallel path; the runs check that no
        /// state leaks between instances or calls)
        /// </summary>
        [Fact]
        public void MaxAngle_ScaleInvariance_Reuse_Determinism()
        {
            double e = Math.Pow(2, -12);
            var basePoints = new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1), new Vector2d(0.5, 0.5), new Vector2d(0.5 + e, 0.5), new Vector2d(0.3, 0.7) };
            ConstrainedMesh2Input Make(IEnumerable<Vector2d> pts) => new ConstrainedMesh2Input { Points = pts.ToList(), Rings = new List<Mesh2Ring> { new Mesh2Ring(new[] { 0, 1, 2, 3 }, false) } };
            QualityMesh2 Mesher() => new QualityMesh2 { MinAngle = 20, MaxAngle = 95, Conforming = true };
            var mesher = Mesher();
            var baseline = mesher.Compute(Make(basePoints));
            Assert.Equal(Triangulation2Status.Success, baseline.Status);
            Assert.Empty(baseline.Mesh.BadTriangles);
            foreach (var sim in Similarity.All2D()) {
                var res = mesher.Compute(Make(basePoints.Select(sim.Apply2d)));
                Assert.Equal(Triangulation2Status.Success, res.Status);
                Assert.Empty(res.Mesh.BadTriangles);
                if (!sim.IsExact) continue;
                Assert.Equal(baseline.Mesh.Vertices.Count, res.Mesh.Vertices.Count);
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) {
                    Assert.Equal(baseline.Mesh.Vertices[i].x * sim.Scale, res.Mesh.Vertices[i].x);
                    Assert.Equal(baseline.Mesh.Vertices[i].y * sim.Scale, res.Mesh.Vertices[i].y);
                }
                for (int i = 0; i < baseline.Mesh.Triangles.Count; ++i) Assert.Equal(baseline.Mesh.Triangles[i], res.Mesh.Triangles[i]);
            }
            // (-520 and below: squared world lengths are subnormal or zero there; the search works in t's scaled frame: review of #1999)
            foreach (int k in new[] { -500, -520, -540, -900, -1000, 200 }) {
                double s = Math.Pow(2, k);
                var res = mesher.Compute(Make(basePoints.Select(p => p * s)));
                Assert.Equal(baseline.Mesh.Vertices.Count, res.Mesh.Vertices.Count);
                Assert.Equal(baseline.Mesh.Triangles.Count, res.Mesh.Triangles.Count);
                for (int i = 0; i < baseline.Mesh.Vertices.Count; ++i) Assert.Equal(baseline.Mesh.Vertices[i] * s, res.Mesh.Vertices[i]);
                for (int i = 0; i < baseline.Mesh.Triangles.Count; ++i) Assert.Equal(baseline.Mesh.Triangles[i], res.Mesh.Triangles[i]);
            }
            Assert.True(SameMesh(baseline.Mesh, mesher.Compute(Make(basePoints)).Mesh), "reuse of the instance changed the result");
            var results = new ConstrainedMesh2[4];
            Parallel.For(0, results.Length, i => results[i] = Mesher().Compute(Make(basePoints)).Mesh);
            foreach (var r in results) Assert.True(SameMesh(baseline.Mesh, r), "a parallel run differed from the serial one");
        }

        /// <summary>
        /// A maximum angle no triangle reaches changes nothing: triangles bad only by their size keep the circumcentre (review of #1999:
        /// with MaxAngle 179 an area-refined square got 1632 instead of 1393 triangles and a largest angle of 143 degrees)
        /// </summary>
        [Theory]
        [InlineData(0.0)]
        [InlineData(20.0)]
        public void NonBindingMaxAngle_AreaRefinement_Unchanged(double degrees)
        {
            var input = ConstrainedDelaunayMesh2Candidate.Convert(new B().Square(1).Build());
            var none = new QualityMesh2 { MinAngle = degrees, MaxArea = 0.001, Conforming = true }.Compute(input);
            var loose = new QualityMesh2 { MinAngle = degrees, MaxAngle = 179, MaxArea = 0.001, Conforming = true }.Compute(input);
            Assert.True(LargestAngle(none.Mesh) < 179);
            Assert.True(SameMesh(none.Mesh, loose.Mesh), none.Mesh.Triangles.Count + " vs " + loose.Mesh.Triangles.Count + " triangles");
        }

        /// <summary>
        /// A triangle too big and too obtuse keeps the circumcentre (gate review of #1999: no insertion-radius argument covers the
        /// candidate for it). With the two phases this input no longer reaches the guard (the size refinement ends first); the count
        /// stays pinned as a golden row of area and maximum angle together (measured 2026-12-01 on the unit square at area 0.01: 136).
        /// The guard is pinned with a size function in QualityMesh2MaxAngleRelocationTests.SizeFunction_SizeBadObtuseTriangles_KeepTheCircumcentre;
        /// valid, within both bounds
        /// </summary>
        [Fact]
        public void SizeBadObtuseTriangles_KeepTheCircumcentre()
        {
            var input = new B().Square(1).Area(0.01).Min(20).Build();
            input.MaxAngleDeg = 100;
            input.Conforming = true;
            var res = Run(input, new QualityMesh2 { MinAngle = 20, MaxAngle = 100, MaxArea = 0.01, Conforming = true });
            Assert.Empty(res.Mesh.BadTriangles);
            AssertOracleClean(input, res);
            Assert.Equal(PinnedSizeBad, res.Mesh.Triangles.Count);
        }

        const int PinnedSizeBad = 136;

        /// <summary>
        /// Without MaxAngle nothing changes: the candidates are only tried for triangles bad by the largest angle (the golden rows of
        /// the catalogue, MinAngle only, are the full guard in CI); with MaxAngle 180 (vacuous) the output equals the one without
        /// </summary>
        [Fact]
        public void WithoutMaxAngle_OutputUnchanged()
        {
            var input = ConstrainedDelaunayMesh2Candidate.Convert(F40(30));
            var none = new QualityMesh2 { MinAngle = 30, Conforming = true }.Compute(input);
            var vacuous = new QualityMesh2 { MinAngle = 30, MaxAngle = 180, Conforming = true }.Compute(input);
            Assert.True(SameMesh(none.Mesh, vacuous.Mesh));
        }
    }
}
