using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// WindingContouring.WindingNodes (the counted work of MeshRobustRepair's per-cluster repair, #1930): the sum of the node counts of every octree
    /// a contour builds, the coarse one and the fine ones of the local refinement, and across the global retry after a local refinement that is
    /// too large (no octree is left out: the count is a bound)
    /// </summary>
    public class WindingContouringNodesTests
    {
        static (long nodes, long tracked, int refine, int octrees) Contour(int seed, int resolution, double maxLocalFraction)
        {
            DMesh3 m = MeshRobustRepairTests.ThinPlates(seed);
            var wc = new WindingContouring(new DMesh3[] { m }, null, 2.0, false) { LocalRefinement = true, MaxLocalFraction = maxLocalFraction,
                OctreesForTests = new List<WindingNumberOctree>() };
            double cell = m.CachedBounds.MaxDim / resolution;
            Assert.NotNull(wc.ContourRefined(ref cell, 2, 8));
            return (wc.WindingNodes, wc.OctreesForTests.Sum(o => (long)o.NodeCount), wc.RefineFactor, wc.OctreesForTests.Count);
        }

        [Fact]
        public void LocalRefinement_CoarseAndFineOctrees()
        {
            // ThinPlates(1) at resolution 40: refined locally (factor 2), a coarse octree and fine ones
            var r = Contour(1, 40, 0.5);
            Assert.Equal(2, r.refine);
            Assert.True(r.octrees >= 2, r.octrees + " octrees");
            Assert.Equal(r.tracked, r.nodes);
        }

        [Fact]
        public void GlobalRetry_AfterATooLargeLocalRefinement()
        {
            // ThinPlates(1) at resolution 36 with MaxLocalFraction 0: the local refinement is always too large, the contour is refined globally;
            // the nodes of the local attempt count as well
            var r = Contour(1, 36, 0.0);
            Assert.True(r.octrees >= 3, r.octrees + " octrees");
            Assert.Equal(r.tracked, r.nodes);
        }
    }
}
