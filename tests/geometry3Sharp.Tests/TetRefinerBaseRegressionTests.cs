using System;
using System.Collections.Generic;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Base-branch-compilable work regression test for Stage-1 Delaunay refinement (#2120): uses only APIs already
    /// present on master so CI's New-tests-on-base check compiles and runs it against master, where the legacy
    /// Insert + UndoLastInsert + allocating Measure loop allocates > 10 KB per trial insertion vs < 1 KB on the
    /// read-only DFS preview path.
    /// </summary>
    public class TetRefinerBaseRegressionTests
    {
        internal static DMesh3 ProceduralLShape()
        {
            const int nx = 10, ny = 10, nz = 4;
            var m = new DMesh3();
            var vid = new Dictionary<(int, int, int), int>();
            int V(int x, int y, int z)
            {
                if (!vid.TryGetValue((x, y, z), out int id)) { id = m.AppendVertex(new Vector3d(x, y, z)); vid[(x, y, z)] = id; }
                return id;
            }
            void Quad(int a, int b, int c, int d) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
            bool S(int x, int y, int z) => x >= 0 && x < nx && y >= 0 && y < ny && z >= 0 && z < nz && !(x >= 5 && y >= 5);
            for (int x = 0; x < nx; ++x)
                for (int y = 0; y < ny; ++y)
                    for (int z = 0; z < nz; ++z) {
                        if (!S(x, y, z)) continue;
                        if (!S(x - 1, y, z)) Quad(V(x, y, z), V(x, y, z + 1), V(x, y + 1, z + 1), V(x, y + 1, z));
                        if (!S(x + 1, y, z)) Quad(V(x + 1, y, z), V(x + 1, y + 1, z), V(x + 1, y + 1, z + 1), V(x + 1, y, z + 1));
                        if (!S(x, y - 1, z)) Quad(V(x, y, z), V(x + 1, y, z), V(x + 1, y, z + 1), V(x, y, z + 1));
                        if (!S(x, y + 1, z)) Quad(V(x, y + 1, z), V(x, y + 1, z + 1), V(x + 1, y + 1, z + 1), V(x + 1, y + 1, z));
                        if (!S(x, y, z - 1)) Quad(V(x, y, z), V(x, y + 1, z), V(x + 1, y + 1, z), V(x + 1, y, z));
                        if (!S(x, y, z + 1)) Quad(V(x, y, z + 1), V(x + 1, y, z + 1), V(x + 1, y + 1, z + 1), V(x, y + 1, z + 1));
                    }
            return m;
        }

        [Fact]
        public void Stage1Refinement_OnLShape_AvoidsPerFacetTrialAllocations()
        {
            DMesh3 lshape = ProceduralLShape();
            double diag = lshape.CachedBounds.DiagonalLength;
            // Build wrap and warm up JIT once, then measure Stage-1 Refiner.Run() allocations alone on one thread.
            var setup = new MeshTetrahedralization(lshape) {
                RelativeAlpha = 40,
                RelativeOffset = 600,
                MaxSurfaceDeviation = diag / (3.75 * 40),
                LocalAlphaPasses = 1,
                Improve = false,
                MaxThreads = 1
            };
            Assert.True(setup.Compute());
            Assert.NotNull(setup.Result);
            Assert.Null(TetMeshQuality.NotValidReason(setup.Result));

#if NET
            Delaunay3 dt = setup.Wrap.Triangulation.Clone();
            dt.RefinementSupport = true;
            foreach (int c in dt.CellIndices())
                dt.SetCellLabel(c, setup.Wrap.IsInsideCell(c) ? 1 : 0);

            var refiner = new MeshTetrahedralization.Refiner(
                dt, setup.UsedFloor, setup.MaxRadiusEdgeRatio, setup.MaxCircumradius,
                setup.SliverDihedralDegrees, setup.MaxSteinerPoints, () => false) {
                TrialLimit = setup.MaxTrialInsertionsPerWrapVertex * dt.VertexCount + 2000,
                Input = lshape
            };

            long allocated;
            MeshTetrahedralization.TetStatus status;
            bool prevSerial = gParallel.SerialOnThisThread;
            gParallel.SerialOnThisThread = true;
            try {
                long before = GC.GetAllocatedBytesForCurrentThread();
                status = refiner.Run();
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            } finally {
                gParallel.SerialOnThisThread = prevSerial;
            }
            Assert.Equal(MeshTetrahedralization.TetStatus.Success, status);
            TetMesh3 extracted = refiner.Extract();
            Assert.Null(TetMeshQuality.NotValidReason(extracted));

            long trials = refiner.Counts["trial_insertions"];
            Assert.True(trials > 1000, "expected > 1000 trial insertions, got " + trials);
            // Legacy master allocates two Vector3d[4] arrays per prospective boundary facet on every undone trial (~18-21 KB/trial);
            // read-only DFS preview + zero-alloc MinDihedralPositive keeps Refiner.Run() around ~1.6 KB/trial (6 KB cap gives >3x margin both ways).
            double bytesPerTrial = (double)allocated / trials;
            Assert.True(bytesPerTrial < 6000.0,
                $"expected < 6000 B/trial in Stage-1 Refiner.Run(), got {bytesPerTrial:F0} B/trial ({allocated:N0} B / {trials:N0} trials)");
#endif
        }
    }
}
