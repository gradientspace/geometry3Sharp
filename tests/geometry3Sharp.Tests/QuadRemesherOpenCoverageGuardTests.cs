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
            Assert.True(QuadRemesher.Coverage(old.Result, m) < 0.05, "master's result covers " + QuadRemesher.Coverage(old.Result, m));
            Assert.Equal(0, old.RefinementSplits);
            var q = new QuadRemesher(m) { TargetEdgeLength = target };
            Assert.Equal(QuadRemeshStatus.Success, q.Compute());
            Assert.True(q.RefinementSplits > 0);
            Assert.True(QuadRemesher.Coverage(q.Result, m) >= QuadRemesher.MinOpenCoverage);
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

        [Fact]
        public void Coverage_IsTheAreaOfTheTriangulatedFacesOverTheInput()
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.Grid(16);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.09 };
            q.Compute();
            // (the fan of a non-planar face and ToDMesh3's triangulation can differ slightly)
            Assert.Equal(QuadRemesherOpenCoverageTests.Coverage(q, m), QuadRemesher.Coverage(q.Result, m), 2);
            Assert.Equal(0, QuadRemesher.Coverage(null, m));
            // a ratio: the same at a power-of-two scale, bit for bit
            DMesh3 big = Invariance.Transformed(m, Similarity.Pow2Large);
            var qb = new QuadRemesher(big) { TargetEdgeLength = Similarity.Pow2Large.Scale * 0.09 };
            qb.Compute();
            Assert.Equal(QuadRemesher.Coverage(q.Result, m), QuadRemesher.Coverage(qb.Result, big));
        }

        // the least over the components: half of the faces of a mesh of two equal components (the second a copy moved apart) covers one of them
        [Fact]
        public void Coverage_IsTheLeastOverTheComponents()
        {
            DMesh3 m = QuadRemesherOpenCoverageTests.Grid(16);
            var q = new QuadRemesher(m) { TargetEdgeLength = 0.09 };
            Assert.Equal(QuadRemeshStatus.Success, q.Compute());
            double one = QuadRemesher.Coverage(q.Result, m);
            DMesh3 two = new DMesh3(m);
            DMesh3 copy = new DMesh3(m);
            MeshTransforms.Translate(copy, new Vector3d(3, 0, 0));
            new MeshEditor(two).AppendMesh(copy);
            Assert.Equal(0, QuadRemesher.Coverage(q.Result, two));
            var both = new QuadRemesher(two) { TargetEdgeLength = 0.09 };
            Assert.Equal(QuadRemeshStatus.Success, both.Compute());
            Assert.InRange(QuadRemesher.Coverage(both.Result, two), 0.95, 1.05);
            Assert.InRange(one, 0.95, 1.05);
        }
    }
}
