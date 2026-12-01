using System;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #2063, the internals of the open-input guard (QuadRemesher.MinOpenCoverage, Coverage, ClosedOutputGuard, RefinementSplits): without it
    /// the coarse open grid gives the few faces of master; an open input whose first run covers it is the same bits with and without the
    /// guard; Coverage agrees with the area of the triangulated result
    /// </summary>
    public class QuadRemesherOpenCoverageGuardTests
    {
        [Theory]
        [InlineData(0.085)]
        [InlineData(0.09)]
        public void WithoutTheGuard_TheCoarseOpenGridHasAFewFaces_WithItTheRefinedCopyCoversIt(double target)
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.Grid(8);
            var old = new QuadRemesher(m) { TargetEdgeLength = target, ClosedOutputGuard = false };
            Assert.Equal(QuadRemeshStatus.Success, old.Compute());
            Assert.True(QuadRemesher.Coverage(old.Result, m, out _) < 0.05, "master's result covers " + QuadRemesher.Coverage(old.Result, m, out _));
            Assert.Equal(0, old.RefinementSplits);
            var q = new QuadRemesher(m) { TargetEdgeLength = target };
            Assert.Equal(QuadRemeshStatus.Success, q.Compute());
            Assert.True(q.RefinementSplits > 0);
            Assert.True(QuadRemesher.Coverage(q.Result, m, out _) >= QuadRemesher.MinOpenCoverage);
        }

        // the 16 x 16 grid's first run covers it: no second run, the same bits as without the guard
        [Theory]
        [InlineData(0.085)]
        [InlineData(0.09)]
        public void OpenInputThatIsCovered_IsBitIdenticalToTheRunWithoutTheGuard(double target)
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.Grid(16);
            var with = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = target };
            var without = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = target, ClosedOutputGuard = false };
            Assert.Equal(QuadRemeshStatus.Success, with.Compute());
            Assert.Equal(QuadRemeshStatus.Success, without.Compute());
            Assert.Equal(0, with.RefinementSplits);
            Assert.Equal(QuadBooleanScenarioShapes.Hash(without.Result), QuadBooleanScenarioShapes.Hash(with.Result));
        }

        // a small or narrow component below the lattice size (QuadRemesherOpenCoverageTests.SmallOrNarrowComponent_DoesNotFailTheRemesh) triggers
        // the retry, which does not cover more: the first run is kept, the same bits as without the guard
        [Theory]
        [InlineData("debris")]
        [InlineData("strip")]
        public void SmallComponent_TheRetryDoesNotCoverMore_TheFirstRunIsKept(string part)
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.WithPart(QuadRemesherOpenCoverageTests.Rect(40, 40, 0, 0, 1, 1),
                part == "debris" ? QuadRemesherOpenCoverageTests.Rect(4, 4, 1.5, 0.5, 0.04, 0.04) : QuadRemesherOpenCoverageTests.Rect(40, 2, 0, 1.2, 1, 0.03));
            var with = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = 0.05 };
            var without = new QuadRemesher(new DMesh3(m)) { TargetEdgeLength = 0.05, ClosedOutputGuard = false };
            Assert.Equal(QuadRemeshStatus.Success, with.Compute());
            Assert.Equal(QuadRemeshStatus.Success, without.Compute());
            Assert.Equal(0, with.RefinementSplits);
            Assert.Equal(0, QuadRemesher.Coverage(with.Result, m, out double total));
            Assert.True(total >= 0.9, "total " + total);
            Assert.Equal(QuadBooleanScenarioShapes.Hash(without.Result), QuadBooleanScenarioShapes.Hash(with.Result));
        }

        [Fact]
        public void Coverage_IsTheAreaOfTheTriangulatedFacesOverTheInput()
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.Grid(16);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.09 };
            q.Compute();
            // (the fan of a non-planar face and ToDMesh3's triangulation can differ slightly)
            Assert.Equal(QuadRemesherOpenCoverageTests.Coverage(q, m), QuadRemesher.Coverage(q.Result, m, out _), 2);
            Assert.Equal(0, QuadRemesher.Coverage(null, m, out _));
            // a ratio: the same at a power-of-two scale, bit for bit
            DMesh3 big = Invariance.Transformed(m, Similarity.Pow2Large);
            var qb = new QuadRemesher(big) { TargetEdgeLength = Similarity.Pow2Large.Scale * 0.09 };
            qb.Compute();
            Assert.Equal(QuadRemesher.Coverage(q.Result, m, out _), QuadRemesher.Coverage(qb.Result, big, out _));
        }

        // the least over the components: half of the faces of a mesh of two equal components (the second a copy moved apart) covers one of them
        [Fact]
        public void Coverage_IsTheLeastOverTheComponents()
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.Grid(16);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.09 };
            Assert.Equal(QuadRemeshStatus.Success, q.Compute());
            double one = QuadRemesher.Coverage(q.Result, m, out _);
            DMesh3 two = new DMesh3(m);
            DMesh3 copy = new DMesh3(m);
            MeshTransforms.Translate(copy, new Vector3d(3, 0, 0));
            new MeshEditor(two).AppendMesh(copy);
            Assert.Equal(0, QuadRemesher.Coverage(q.Result, two, out double total));
            Assert.InRange(total, 0.47, 0.53);      // (area-weighted: half of the mesh is covered)
            var both = new QuadRemesher(two) { TargetEdgeLength = 0.09 };
            Assert.Equal(QuadRemeshStatus.Success, both.Compute());
            Assert.InRange(QuadRemesher.Coverage(both.Result, two, out _), 0.95, 1.05);
            Assert.InRange(one, 0.95, 1.05);
        }

        // a component of zero area (degenerate triangles: three collinear vertices) is not counted: no 0 / 0
        [Fact]
        public void Coverage_SkipsAComponentOfZeroArea()
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.Grid(16);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.09 };
            Assert.Equal(QuadRemeshStatus.Success, q.Compute());
            double one = QuadRemesher.Coverage(q.Result, m, out double oneTotal);
            DMesh3 withSliver = new DMesh3(m);
            int a = withSliver.AppendVertex(new Vector3d(3, 0, 0)), b = withSliver.AppendVertex(new Vector3d(4, 0, 0)), c = withSliver.AppendVertex(new Vector3d(5, 0, 0));
            withSliver.AppendTriangle(a, b, c);
            double least = QuadRemesher.Coverage(q.Result, withSliver, out double total);
            Assert.False(double.IsNaN(least));
            Assert.Equal(one, least);
            Assert.Equal(oneTotal, total);
        }

        // the status test is NaN-safe: a coverage that is not a number is not enough
        [Fact]
        public void CoversEnough_IsFalseForNaNAndBelowTheThreshold()
        {
            Assert.False(QuadRemesher.CoversEnough(double.NaN));
            Assert.False(QuadRemesher.CoversEnough(0.4999));
            Assert.True(QuadRemesher.CoversEnough(QuadRemesher.MinOpenCoverage));
            Assert.True(QuadRemesher.CoversEnough(1));
        }
    }
}
