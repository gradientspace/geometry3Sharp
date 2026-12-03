using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The claims of docs/guides/terrain-and-pointclouds.md that the contract audit (#1786 section 3) found without a test, or only
    /// partly pinned; each test names its claim. The claims that were tested already keep their tests (the mapping is in docs/qa/guide-claims.md).
    /// </summary>
    public class GuideTerrainClaimsTests
    {
        static DMesh3 Square(double size)
        {
            DMesh3 m = new DMesh3();
            int a = m.AppendVertex(new Vector3d(0, 0, 0)), b = m.AppendVertex(new Vector3d(size, 0, 0));
            int c = m.AppendVertex(new Vector3d(size, size, 0)), d = m.AppendVertex(new Vector3d(0, size, 0));
            m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d);
            return m;
        }

        static double DistanceToPolyline(List<Vector3d> crest, Vector2d q)
        {
            if (crest.Count == 1) return q.Distance(crest[0].xy);
            double d = double.MaxValue;
            for (int i = 0; i + 1 < crest.Count; ++i) d = Math.Min(d, Math.Sqrt(new Segment2d(crest[i].xy, crest[i + 1].xy).DistanceSquared(q)));
            return d;
        }

        // Guide claim: terrain-and-pointclouds#safety-lines (Horizontal): the line is never more than Tolerance inside SafetyDistance
        // (chords of arcs: they do go inside, by a fair share of it) and its vertices lie on it. It is not held to Tolerance outside:
        // across the inner side of a crest corner the chords lie farther out, on the safe side (eg 8.75 Tolerances at Tolerance 0.01 on
        // this corner; it depends on where the corner falls in the refined triangles). In every frame of the plane (the rotations about z
        // keep the terrain a height field), with the lengths scaled.
        [Theory]
        [MemberData(nameof(Similarity.Names2D), MemberType = typeof(Similarity))]
        public void Guide_SafetyLinesHorizontal_NeverMoreThanToleranceInside_VerticesOnTheDistance(string name)
        {
            Similarity s = Similarity.ByName(name);
            var crests = new[] {
                new List<Vector3d>() { new Vector3d(20, 20, 0), new Vector3d(60, 20, 0), new Vector3d(60, 70, 0) },     // a corner
                new List<Vector3d>() { new Vector3d(50, 50, 0) },                                                      // a point: the circle
            };
            double D = s.ApplyLength(8), tol = s.ApplyLength(0.01);
            foreach (var crest0 in crests) {
                var crest = crest0.Select(p => s.Apply(p)).ToList();
                var safety = new TerrainSafetyLines(Invariance.Transformed(Square(100), s), new[] { crest }, D) { Tolerance = tol };
                Assert.True(safety.Compute(), safety.Error);
                Assert.True(safety.DistanceGuaranteed);
                // (the rounding of the distances at the frame's coordinates and of the bisection of the line points: 64 rounding units)
                double eps = 64 * s.Resolution(100) * s.Scale;
                int n = 0; double deepest = 0;
                foreach (var line in safety.Lines)
                    for (int i = 0; i < line.Count; ++i) {
                        Assert.True(Math.Abs(DistanceToPolyline(crest, line[i].xy) - D) <= eps, $"{name}: vertex {line[i]} at {DistanceToPolyline(crest, line[i].xy)}");
                        if (i + 1 == line.Count) continue;
                        for (int k = 0; k <= 8; ++k) {
                            double d = DistanceToPolyline(crest, Vector2d.Lerp(line[i].xy, line[i + 1].xy, k / 8.0));
                            Assert.True(d >= D - tol - eps, $"{name}: {d} more than {tol} inside {D}");
                            deepest = Math.Max(deepest, D - d);
                            n++;
                        }
                    }
                Assert.True(n > 100, name);
                // the chords use the Tolerance (0.36 to 0.59 of it measured): a refinement that ignored it would be far below
                Assert.True(deepest >= 0.2 * tol, $"{name}: deepest {deepest} of {tol}");
            }
        }

        // a 29 x 11 grid with a trench 8 wide and 30 deep at x = 0, the source on its rim at x = -4: across the trench the straight
        // distance is short and along the terrain long, so the line beyond the trench cannot be certified (0.5 s)
        static DMesh3 Trench(int nx, int ny)
        {
            DMesh3 m = new DMesh3();
            int[,] vid = new int[nx, ny];
            for (int j = 0; j < ny; ++j)
                for (int i = 0; i < nx; ++i) {
                    double x = i - nx / 2, y = j;
                    vid[i, j] = m.AppendVertex(new Vector3d(x, y, -30 * Math.Max(0, 1 - Math.Abs(x) / 4)));
                }
            for (int j = 0; j + 1 < ny; ++j)
                for (int i = 0; i + 1 < nx; ++i) {
                    m.AppendTriangle(vid[i, j], vid[i + 1, j], vid[i + 1, j + 1]);
                    m.AppendTriangle(vid[i, j], vid[i + 1, j + 1], vid[i, j + 1]);
                }
            return m;
        }

        // Guide claim: terrain-and-pointclouds#safety-lines (Guaranteed): with RequireCertified false (the default) an uncertified result
        // is still Success, with MaxExcess possibly infinite and DistanceGuaranteed false; RequireCertified gives NotCertified
        [Fact]
        public void Guide_SafetyLinesGuaranteed_UncertifiedIsSuccessByDefault_MaxExcessInfinite_RequireCertifiedRefuses()
        {
            var rim = new List<Vector3d>() { new Vector3d(-4, 0, 0), new Vector3d(-4, 10, 0) };
            var safety = new TerrainSafetyLines(Trench(29, 11), new[] { rim }, 10) { Mode = TerrainSafetyLines.Modes.Guaranteed };
            Assert.False(safety.RequireCertified);
            Assert.True(safety.Compute(), safety.Error);
            Assert.Equal(TerrainSafetyLines.Statuses.Success, safety.Status);
            Assert.False(safety.Certified);
            Assert.True(safety.UncertifiedSegments > 0);
            Assert.True(double.IsPositiveInfinity(safety.MaxExcess), $"{safety.MaxExcess}");
            Assert.False(safety.DistanceGuaranteed);
            // the safe side holds without the certificate
            Assert.True(safety.MinLineDistance >= 10, $"{safety.MinLineDistance}");
            safety.RequireCertified = true;
            Assert.False(safety.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.NotCertified, safety.Status);
            Assert.False(safety.DistanceGuaranteed);
        }

        // Guide claim: terrain-and-pointclouds#safety-lines (DistanceGuaranteed): with no lines (sources off the terrain) it is true in
        // Horizontal and, as Certified, in Guaranteed; in AlongSurface it is false, also with no lines
        [Theory]
        [InlineData(TerrainSafetyLines.Modes.Horizontal, true)]
        [InlineData(TerrainSafetyLines.Modes.Guaranteed, true)]
        [InlineData(TerrainSafetyLines.Modes.AlongSurface, false)]
        public void Guide_SafetyLines_NoLines_DistanceGuaranteedExceptAlongSurface(TerrainSafetyLines.Modes mode, bool guaranteed)
        {
            var outside = new List<Vector3d>() { new Vector3d(-30, 0, 0), new Vector3d(-30, 100, 0) };
            var safety = new TerrainSafetyLines(Square(100), new[] { outside }, 10) { Mode = mode };
            Assert.True(safety.Compute(), safety.Error);
            Assert.Empty(safety.Lines);
            Assert.Equal(guaranteed, safety.DistanceGuaranteed);
            if (mode == TerrainSafetyLines.Modes.Guaranteed) Assert.True(safety.Certified);
        }

        // Guide claim: terrain-and-pointclouds#terrain-tools (bounded safety-line certification): more densified source points than MaxSourcePoints
        // (AlongSurface) and a longer certificate than MaxCertifySteps (Guaranteed) are the status TooLarge, named in Error, not a throw
        [Fact]
        public void Guide_SafetyLines_SourcePointsAndCertifySteps_AboveTheLimits_AreTooLarge()
        {
            Assert.Equal(1e7, TerrainSafetyLines.MaxSourcePoints);
            Assert.Equal(1e9, TerrainSafetyLines.MaxCertifySteps);
            var longSource = new List<Vector3d>() { new Vector3d(10, 50, 0), new Vector3d(90, 50, 0) };
            // 80 m at half of an edge length of 1e-5 m: 1.6e7 points (the check comes before the one of the refinement, MaxRefinedTriangles)
            var along = new TerrainSafetyLines(Square(100), new[] { longSource }, 1e-5) { Mode = TerrainSafetyLines.Modes.AlongSurface, EdgeLength = 1e-5 };
            Assert.False(along.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.TooLarge, along.Status);
            Assert.True(along.Error.Contains("MaxSourcePoints"), along.Error);
            // a source from the terrain 1e12 m beyond it: few triangles near it (the refinement is bounded by the terrain's area), but
            // about 1e13 steps along it for the bound
            var veryLong = new List<Vector3d>() { new Vector3d(40, 50, 0), new Vector3d(40 + 1e12, 50, 0) };
            var guaranteed = new TerrainSafetyLines(Square(100), new[] { veryLong }, 2) { Mode = TerrainSafetyLines.Modes.Guaranteed, ExcessTolerance = 2 };
            Assert.False(guaranteed.Compute());
            Assert.Equal(TerrainSafetyLines.Statuses.TooLarge, guaranteed.Status);
            Assert.True(guaranteed.Error.Contains("MaxCertifySteps"), guaranteed.Error);
        }

        // Guide claim: terrain-and-pointclouds#safety-lines (units): the defaults Tolerance 0.01, ExcessTolerance 0.2, absolute;
        // Horizontal mode, RequireCertified false, the relative tolerances and the measurement off
        [Fact]
        public void Guide_TerrainSafetyLines_Defaults()
        {
            // (SafetyDistance 8: at 5 the relative tolerances, 5 / 500 and 5 / 25, are the same numbers)
            var safety = new TerrainSafetyLines(Square(100), new[] { new List<Vector3d>() { new Vector3d(50, 50, 0) } }, 8);
            Assert.Equal(0.01, safety.Tolerance);
            Assert.Equal(0.2, safety.ExcessTolerance);
            Assert.Equal(TerrainSafetyLines.Modes.Horizontal, safety.Mode);
            Assert.False(safety.RequireCertified);
            Assert.False(safety.TolerancesRelativeToSafetyDistance);
            Assert.False(safety.MeasureAlongSurface);
            // absolute: the same at another SafetyDistance
            Assert.True(safety.Compute(), safety.Error);
            Assert.Equal(0.01, safety.UsedTolerance);
            Assert.Equal(0.2, safety.UsedExcessTolerance);
        }

        // Guide claim: terrain-and-pointclouds#refusals (units of the ground filter): ClothResolution 1, ClassThreshold 0.5, SlopeStep 1.5,
        // SlopeStepDown 20, absolute lengths (LengthsInPointSpacings off)
        [Fact]
        public void Guide_ClothSimulationFilter_Defaults()
        {
            var f = new ClothSimulationFilter(new List<Vector3d>());
            Assert.Equal(1.0, f.ClothResolution);
            Assert.Equal(0.5, f.ClassThreshold);
            Assert.Equal(1.5, f.SlopeStep);
            Assert.Equal(20.0, f.SlopeStepDown);
            Assert.False(f.LengthsInPointSpacings);
        }

        // Guide claim: terrain-and-pointclouds#point-clouds (PointCloudSurface): CubeSize spacing / 2.5 by default, HoleFactor 1.5,
        // MaxGridNodes 20,000,000, MaxUncoveredFraction 1 %, CoverFactor 4
        [Fact]
        public void Guide_PointCloudSurface_Defaults()
        {
            var surface = new PointCloudSurface(PointClouds.Torus(1600, 5, out _, 0.0));
            Assert.Equal(1.5, surface.HoleFactor);
            Assert.Equal(20_000_000L, surface.MaxGridNodes);
            Assert.Equal(0.01, surface.MaxUncoveredFraction);
            Assert.Equal(4.0, surface.CoverFactor);
            Assert.False(surface.CubeSize > 0);
            Assert.True(surface.Compute(), surface.Status + " " + surface.Error);
            Assert.Equal(surface.Spacing / 2.5, surface.UsedCubeSize);
        }

        // Guide claim: terrain-and-pointclouds#point-clouds (PointCloudSurface): Success is a single closed manifold component
        [Fact]
        public void Guide_PointCloudSurface_Success_IsOneClosedManifoldComponent()
        {
            var surface = new PointCloudSurface(PointClouds.Torus(1600, 5, out _, 0.03)) { CubeSize = 0.2 };
            Assert.True(surface.Compute(), surface.Status + " " + surface.Error);
            Assert.Equal(PointCloudSurface.SurfaceStatus.Success, surface.Status);
            ResultChecks.AssertClean(surface.Result, "PointCloudSurface", checkSelfIntersections: false);
            var comps = new MeshConnectedComponents(surface.Result);
            comps.FindConnectedT();
            Assert.Equal(1, comps.Count);
        }

        // Guide claim: terrain-and-pointclouds#slope-design (composite modes): CompositeKinds.Full is the default; Tolerance has no
        // library default (NaN: Compute refuses it)
        [Fact]
        public void Guide_TerrainSlopeDesign_Defaults()
        {
            var d = new TerrainSlopeDesign();
            Assert.Equal(TerrainSlopeDesign.CompositeKinds.Full, d.CompositeKind);
            Assert.True(double.IsNaN(d.Tolerance));
            Assert.Equal(512, d.MaxFanDirections);
            Assert.False(d.LocalFrame);
        }

        // Guide claim: terrain-and-pointclouds#status-reference (Failed): an internal failure is Failed, StatusKind Internal, with no
        // result; reached through the test hook after the simplification (an internal inconsistency raised there)
        [Fact]
        public void Guide_TerrainSlopeDesign_InternalFailure_IsFailed_Internal_WithNoResult()
        {
            var d = TerrainSlopeMixedTests.Make(0.3, 0, 0.4, TerrainSlopeDesign.Directions.Auto, Similarity.Identity);
            d.AfterSimplify = m => throw new InvalidOperationException("an internal inconsistency (test)");
            Assert.False(d.Compute());
            Assert.Equal(TerrainSlopeDesign.Statuses.Failed, d.Status);
            Assert.Equal(TerrainSlopeDesign.StatusKinds.Internal, d.StatusKind);
            Assert.Contains("an internal inconsistency (test)", d.Message);
            Assert.Null(d.SlopeSurface);
            Assert.Null(d.Composite);
            Assert.Empty(d.CatchLines);
            // the next run without the fault is the plain result (nothing of the failure stays)
            d.AfterSimplify = null;
            Assert.True(d.Compute(), d.Status + " " + d.Message);
            Assert.NotNull(d.SlopeSurface);
        }
    }
}
