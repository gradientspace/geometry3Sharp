using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The claims of docs/guides/meshing-2d-and-tet.md that the contract audit (#1786 section 3) found without a test, or only partly
    /// pinned; each test names its claim. The claims that were tested already keep their tests (the mapping is in docs/qa/guide-claims.md).
    /// </summary>
    public class GuideMeshingClaimsTests
    {
        // Guide claim: meshing-2d-and-tet#tet (the targets are SliverDihedralDegrees, default 10, and MaxRadiusEdgeRatio, default 2; the
        // opt-in controls are off: TargetEdgeLength, SizeFunction, GradingFactor, BoundaryFollowsSize, MaxSurfaceDeviation, StallStopPasses,
        // MaxImproveVisitsPerVertex; LocalAlphaPasses 1)
        [Fact]
        public void Guide_Tet_Defaults()
        {
            var tm = new MeshTetrahedralization(new DMesh3());
            Assert.Equal(10.0, tm.SliverDihedralDegrees);
            Assert.Equal(2.0, tm.MaxRadiusEdgeRatio);
            Assert.Equal(0.0, tm.TargetEdgeLength);
            Assert.Null(tm.SizeFunction);
            Assert.Equal(0.0, tm.GradingFactor);
            Assert.False(tm.BoundaryFollowsSize);
            Assert.Equal(0.0, tm.MaxSurfaceDeviation);
            Assert.Equal(1, tm.LocalAlphaPasses);
            Assert.Equal(0, tm.StallStopPasses);
            Assert.Equal(0.0, tm.MaxImproveVisitsPerVertex);
        }

        // Guide claim: meshing-2d-and-tet#tet (LocalAlphaPasses accepts 1..3; any other value is taken as 1: 0 gives the result and counts of 1;
        // that 4 is one pass is pinned by TetMeshLocalAlphaTests.MorePasses_NeverMakeTheDeviationLarger_AndTheCountsSaySo)
        [Fact]
        public void Guide_Tet_LocalAlphaPasses_Zero_IsOne()
        {
            DMesh3 comb = TetMeshLocalAlphaTests.Comb();
            Func<int, MeshTetrahedralization> run = passes => {
                var tm = new MeshTetrahedralization(comb) { RelativeAlpha = 6, MaxSurfaceDeviation = comb.CachedBounds.DiagonalLength / 60, LocalAlphaPasses = passes, Improve = false };
                tm.Compute();
                Assert.NotNull(tm.Result);
                return tm;
            };
            MeshTetrahedralization one = run(1), zero = run(0);
            Assert.True(one.Counts.ContainsKey("local_alpha_passes"));
            Assert.Equal(one.Counts, zero.Counts);
            Assert.Equal(one.Result.Vertices, zero.Result.Vertices);
            Assert.Equal(one.Result.Tets, zero.Result.Tets);
        }

        // Guide claim: meshing-2d-and-tet#loop-nesting (PlanarComplex.FindSolidRegions: the default simplification tolerance is 0.1, absolute)
        [Fact]
        public void Guide_FindSolidRegions_DefaultTolerance_IsAbsolute0Point1()
        {
            Assert.Equal(0.1, PlanarComplex.FindSolidsOptions.Default.SimplifyDeviationTolerance);
            Assert.False(PlanarComplex.FindSolidsOptions.Default.TrustOrientations);
            // the overload with the tolerance has 0.1 as its default
            var m = typeof(PlanarComplex).GetMethod(nameof(PlanarComplex.FindSolidRegions), new[] { typeof(double), typeof(bool) });
            Assert.Equal(0.1, (double)m.GetParameters()[0].DefaultValue);
        }

        // Guide claim: meshing-2d-and-tet#loop-nesting (ConvexHull2: QT_DOUBLE and QT_INT64 are supported, the query type is a required
        // argument; the exact modes throw NotImplementedException)
        [Fact]
        public void Guide_ConvexHull2_DoubleAndInt64_TheExactModesThrow()
        {
            var pts = new List<Vector2d> { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(0, 1), new Vector2d(0.5, 0.5) };
            foreach (var q in new[] { QueryNumberType.QT_DOUBLE, QueryNumberType.QT_INT64 })
                Assert.Equal(4, new ConvexHull2(pts, 1e-12, q).HullIndices.Length);
            foreach (var q in new[] { QueryNumberType.QT_RATIONAL, QueryNumberType.QT_INTEGER, QueryNumberType.QT_FILTERED })
                Assert.Throws<NotImplementedException>(() => new ConvexHull2(pts, 1e-12, q));
            Assert.All(typeof(ConvexHull2).GetConstructors(), c => Assert.False(c.GetParameters().Last().HasDefaultValue));
        }

        // Guide claim: meshing-2d-and-tet#quality-meshing (defaults: Conforming false, MaxAngle null, CoarseningRounds 0, WedgeTolerance 0
        // on both ConstrainedDelaunayMesh2 and QualityMesh2, ReduceSteiner off, SmoothingPasses 0, no OutputDecimalPlaces)
        [Fact]
        public void Guide_QualityMesh2_Defaults()
        {
            var q = new QualityMesh2();
            Assert.False(q.Conforming);
            Assert.Null(q.MaxAngle);
            Assert.Equal(0, q.CoarseningRounds);
            Assert.Equal(0.0, q.WedgeTolerance);
            Assert.False(q.ReduceSteiner);
            Assert.Equal(0, q.SmoothingPasses);
            Assert.Null(q.OutputDecimalPlaces);
            Assert.Equal(0.0, new ConstrainedDelaunayMesh2().WedgeTolerance);
        }

        // Guide claim: meshing-2d-and-tet#delaunay (coordinates up to 1e70 are supported; beyond, the constrained and the quality mesher
        // refuse the input with an ArgumentException, as DelaunayMesh2 does)
        [Fact]
        public void Guide_ConstrainedAndQualityMesh2_CoordinatesAbove1e70_AreArgumentErrors()
        {
            foreach (double x in new[] { 1e70, 2e70 }) {
                var input = new ConstrainedMesh2Input { Points = { new Vector2d(0, 0), new Vector2d(x, 0), new Vector2d(0, x) } };
                if (x <= DelaunayMesh2.CoordinateLimit) {
                    var cdt = new ConstrainedDelaunayMesh2().Compute(input);
                    Assert.Equal(3, cdt.Mesh.Vertices.Count);
                    Assert.Equal(1, cdt.Mesh.Triangles.Count);
                    var qm = new QualityMesh2() { MinAngle = 0 }.Compute(input);
                    Assert.True(qm.Mesh.Triangles.Count >= 1);
                } else {
                    Assert.Contains("1e70", Assert.Throws<ArgumentException>(() => new ConstrainedDelaunayMesh2().Compute(input)).Message);
                    Assert.Contains("1e70", Assert.Throws<ArgumentException>(() => new QualityMesh2().Compute(input)).Message);
                }
            }
        }
    }
}
