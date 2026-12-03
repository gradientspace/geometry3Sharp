using System;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// The public NextBoxF traversal of DMeshAABBTree3 converts every box to float boxes. That conversion allocated
    /// two byte arrays per rounded coordinate (up to about 200 B per box visit). Uses only public API.
    /// </summary>
    public class AabbFloatBoxAllocationTests
    {
        // fails on the old code: up to about 200 B per box visit (the bound below: under 1 B per visit)
        [Fact]
        public void NextBoxF_Traversal_DoesNotAllocatePerBox()
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 20 }.Generate().MakeDMesh();
            var tree = new DMeshAABBTree3(m, true);
            int boxes = 0;
            var traversal = new DMeshAABBTree3.TreeTraversal() { NextBoxF = (b, d) => { ++boxes; return true; }, NextTriangleF = t => { } };
            tree.DoTraversal(traversal);        // warm-up (JIT)
            int perTraversal = boxes;
            Assert.True(perTraversal > 1000);
            boxes = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int k = 0; k < 20; ++k) tree.DoTraversal(traversal);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(20 * perTraversal, boxes);
            // under 1 B per box visit, plus one allocation quantum: .NET Framework updates GetAllocatedBytesForCurrentThread per
            // allocation context (about 8 KB), so an unrelated allocation can count 8 KB at once; a fixed bound of 4 KB failed on net48
            // with 7912 B for 74440 visits (0.1 B per visit). The old conversion allocated about 200 B per visit, 15 MB here
            const long quantum = 16 * 1024;
            Assert.True(allocated < boxes + quantum, $"allocated {allocated} bytes for {boxes} box visits");
        }
    }
}
