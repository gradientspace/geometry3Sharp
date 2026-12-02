using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage-1 Delaunay refinement fast read-only DFS preview, branch-and-bound, FloorVertexGrid, and deterministic
    /// parallel ring/Pass-2 evaluation (#2120): verifies work-counter reductions vs the legacy Insert/UndoLastInsert path,
    /// bit-for-bit identity across shapes/options and thread counts (using explicit MaxThreads >= 2 so WorkerTeam runs on
    /// xUnit ThreadPool threads), Similarity.All() and extreme 2^k scale invariance, instance reuse and stale-stats reset,
    /// MinDihedralPositive edge cases (subnormal d2, -0.0 dot, overflow), and cancellation / work-bound parity.
    /// </summary>
    public class TetRefinerFastPreviewTests : IClassFixture<TetRefinerFastPreviewTests.ReferenceRun>
    {
        readonly ReferenceRun fixture;
        public TetRefinerFastPreviewTests(ReferenceRun f) { fixture = f; }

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

        static MeshTetrahedralization MakeLShape(DMesh3 mesh, double ra, bool localDev, bool improve, int maxThreads, bool fastRefiner)
        {
            double diag = mesh.CachedBounds.DiagonalLength;
            return new MeshTetrahedralization(mesh) {
                RelativeAlpha = ra,
                RelativeOffset = 15.0 * ra,
                MaxSurfaceDeviation = localDev ? diag / (3.75 * ra) : 0,
                LocalAlphaPasses = localDev ? 1 : 0,
                Improve = improve,
                MaxThreads = maxThreads,
                UseFastRefiner = fastRefiner
            };
        }

        static void AssertValidClosedManifold(TetMesh3 mesh)
        {
            Assert.NotNull(mesh);
            Assert.NotEmpty(mesh.Tets);
            Assert.NotEmpty(mesh.BoundaryTriangles);
            Assert.Null(TetMeshQuality.NotValidReason(mesh));
            foreach (Vector3d v in mesh.Vertices)
                Assert.True(v.IsFinite);
        }

        static void AssertBitIdentical(MeshTetrahedralization expected, MeshTetrahedralization actual)
        {
            Assert.Equal(expected.Status, actual.Status);
            Assert.Equal(expected.Result.Vertices, actual.Result.Vertices);
            Assert.Equal(expected.Result.Tets, actual.Result.Tets);
            Assert.Equal(expected.Result.BoundaryTriangles, actual.Result.BoundaryTriangles);
            Assert.Equal(expected.Counts.OrderBy(k => k.Key, StringComparer.Ordinal), actual.Counts.OrderBy(k => k.Key, StringComparer.Ordinal));
            Assert.Equal(TetRefinementWorkBoundTests.Fingerprint(expected), TetRefinementWorkBoundTests.Fingerprint(actual));
        }

        public sealed class ReferenceRun
        {
            public readonly DMesh3 LShape = ProceduralLShape();
            public readonly MeshTetrahedralization RefSim;
            public ReferenceRun()
            {
                // Explicit MaxThreads = 4 so WorkerTeam actually runs even on xUnit ThreadPool threads.
                RefSim = MakeLShape(LShape, 24, false, true, 4, true);
                Assert.True(RefSim.Compute());
                AssertValidClosedManifold(RefSim.Result);
            }
        }

        [Fact]
        public void WorkCounters_FastPreviewEliminatesUndosAndCutsCavityWork_OnLShape()
        {
            DMesh3 lshape = fixture.LShape;
            var legacy = MakeLShape(lshape, 40, true, false, 1, false);
            var fast = MakeLShape(lshape, 40, true, false, 1, true);
            Assert.True(legacy.Compute());
            Assert.True(fast.Compute());
            AssertValidClosedManifold(fast.Result);
            AssertBitIdentical(legacy, fast);

            var ls = legacy.LastWorkStats;
            var fs = fast.LastWorkStats;
            // Legacy path commits and undoes thousands of rejected cavities; fast preview does zero UndoLastInsert calls.
            Assert.True(ls.UndoCalls > 500, "expected legacy undo calls > 500, got " + ls.UndoCalls);
            Assert.Equal(0, fs.UndoCalls);
            // Early-abort DFS + branch-and-bound + cached best-cavity commit cuts cavity cells and InSphere calls sharply.
            Assert.True(fs.CavitySizeTotal * 100 < ls.CavitySizeTotal * 65,
                $"expected fast CavitySizeTotal ({fs.CavitySizeTotal}) < 65% of legacy ({ls.CavitySizeTotal})");
            Assert.True(fs.InSphereCallsTotal * 100 < ls.InSphereCallsTotal * 60,
                $"expected fast InSphereCallsTotal ({fs.InSphereCallsTotal}) < 60% of legacy ({ls.InSphereCallsTotal})");
            // Internal Stage-1 work counters are populated.
            Assert.True(fs.QueuePushesInit > 0 && fs.QueuePops > 0 && fs.QueueSplits > 0);
            Assert.True(fs.LocateCalls > 0 && fs.LocateStepsTotal > 0);
            Assert.True(fs.UndosSurface + fs.UndosSliver > 0);
        }

        public static IEnumerable<object[]> BitIdentityCases() => new[] {
            new object[] { "box", 16.0, false, 10.0, 0.0, 0.05 },
            new object[] { "sphere", 16.0, false, 10.0, 0.0, 0.05 },
            new object[] { "torus thin", 16.0, false, 10.0, 0.0, 0.05 },
            new object[] { "cylinder", 16.0, false, 10.0, 0.0, 0.05 },
            new object[] { "lshape", 30.0, true, 10.0, 0.0, 0.05 },
            new object[] { "box", 16.0, false, 0.0, 0.0, 0.05 },
            new object[] { "box", 16.0, false, 10.0, 0.25, 0.05 },
            new object[] { "box", 16.0, false, 10.0, 0.0, 0.0 },
            // Tiny MinFeatureFactor forces FloorVertexGrid.TryCreate -> null (maxCells >= 5e8) fallback.
            new object[] { "box", 16.0, false, 10.0, 0.0, 1e-10 },
            // Infinite MinFeatureFactor exercises floorGrid == null + non-finite floor guard.
            new object[] { "box", 16.0, false, 10.0, 0.0, double.PositiveInfinity }
        };

        [Theory]
        [MemberData(nameof(BitIdentityCases))]
        public void FastPreview_BitIdenticalToLegacy_AcrossShapesAndOptions(
            string shape, double ra, bool localDev, double sliverDeg, double targetEdge, double minFeatureFactor)
        {
            DMesh3 input = shape == "lshape" ? fixture.LShape : TetMeshingStage2Tests.Input(shape);
            double diag = input.CachedBounds.DiagonalLength;
            MeshTetrahedralization Build(bool fast, int threads) => new MeshTetrahedralization(input) {
                RelativeAlpha = ra,
                RelativeOffset = localDev ? 15.0 * ra : 600,
                MaxSurfaceDeviation = localDev ? diag / (3.75 * ra) : 0,
                LocalAlphaPasses = localDev ? 1 : 0,
                SliverDihedralDegrees = sliverDeg,
                TargetEdgeLength = targetEdge,
                MinFeatureFactor = minFeatureFactor,
                Improve = false,
                MaxThreads = threads,
                UseFastRefiner = fast
            };

            var legacy = Build(false, 1);
            var fast1 = Build(true, 1);
            // Explicit MaxThreads = 4 so WorkerTeam actually runs parallel Pass 1 and Pass 2 on xUnit ThreadPool threads.
            var fastMt = Build(true, 4);
            Assert.True(legacy.Compute());
            Assert.True(fast1.Compute());
            Assert.True(fastMt.Compute());
            AssertValidClosedManifold(fastMt.Result);
            AssertBitIdentical(legacy, fast1);
            AssertBitIdentical(legacy, fastMt);
            Assert.Equal(0, fast1.LastWorkStats.UndoCalls);
            Assert.Equal(0, fastMt.LastWorkStats.UndoCalls);
        }

        [Fact]
        public void FastPreview_ParallelPass2_HighSliverTarget_BitIdenticalToLegacy()
        {
            // High SliverDihedralDegrees exercises heavy parallel Pass 2 branch-and-bound + sharedBestBits.
            DMesh3 box = TetMeshingStage2Tests.Input("box");
            MeshTetrahedralization Build(bool fast, int threads) => new MeshTetrahedralization(box) {
                RelativeAlpha = 12,
                RelativeOffset = 600,
                SliverDihedralDegrees = 40.0,
                Improve = false,
                MaxThreads = threads,
                UseFastRefiner = fast
            };
            var legacy = Build(false, 1);
            var fast1 = Build(true, 1);
            var fastMt = Build(true, 4);
            bool ok = legacy.Compute();
            Assert.Equal(ok, fast1.Compute());
            Assert.Equal(ok, fastMt.Compute());
            AssertValidClosedManifold(fastMt.Result);
            AssertBitIdentical(legacy, fast1);
            AssertBitIdentical(legacy, fastMt);
            Assert.Equal(0, fast1.LastWorkStats.UndoCalls);
            Assert.Equal(0, fastMt.LastWorkStats.UndoCalls);
            Assert.True(fastMt.LastWorkStats.UndosSliver > 0, "expected Pass 2 sliver trials to be exercised");
        }

        [Fact]
        public void FastPreview_NearFloorTooClose_MatchesLegacyBitForBit()
        {
            // Large floor relative to target size forces FloorVertexGrid.HasVertexWithin to disable early abort and hit TooClose,
            // exercising the parallel rngMutated/restartBatch path under MaxThreads = 4.
            DMesh3 box = TetMeshingStage2Tests.Input("box");
            MeshTetrahedralization Build(bool fast, int threads) => new MeshTetrahedralization(box) {
                RelativeAlpha = 16,
                RelativeOffset = 60,
                MinFeatureFactor = 0.9,
                TargetEdgeLength = 0.05,
                Improve = false,
                MaxThreads = threads,
                UseFastRefiner = fast
            };
            var legacy = Build(false, 1);
            var fast1 = Build(true, 1);
            var fastMt = Build(true, 4);
            Assert.True(legacy.Compute());
            Assert.True(fast1.Compute());
            Assert.True(fastMt.Compute());
            AssertValidClosedManifold(fastMt.Result);
            Assert.True(fast1.LastWorkStats.InsertTooClose > 0, "expected TooClose rejections near floor");
            AssertBitIdentical(legacy, fast1);
            AssertBitIdentical(legacy, fastMt);
        }

        [Fact]
        public void FastPreview_Determinism_EveryMaxThreadsAndRepeatedRunsBitIdentical()
        {
            DMesh3 lshape = fixture.LShape;
            var t1 = MakeLShape(lshape, 40, true, true, 1, true);
            var t2 = MakeLShape(lshape, 40, true, true, 2, true);
            var t4a = MakeLShape(lshape, 40, true, true, 4, true);
            var t4b = MakeLShape(lshape, 40, true, true, 4, true);
            var t0 = MakeLShape(lshape, 40, true, true, 0, true);
            Assert.True(t1.Compute());
            Assert.True(t2.Compute());
            Assert.True(t4a.Compute());
            Assert.True(t4b.Compute());
            Assert.True(t0.Compute());
            AssertValidClosedManifold(t4a.Result);
            AssertBitIdentical(t1, t2);
            AssertBitIdentical(t1, t4a);
            AssertBitIdentical(t1, t4b);
            AssertBitIdentical(t1, t0);
        }

        [Fact]
        public void FastPreview_Reuse_ComputeTwiceAndFailedResetClearStats()
        {
            var tm = MakeLShape(fixture.LShape, 30, true, true, 4, true);
            Assert.True(tm.Compute());
            AssertValidClosedManifold(tm.Result);
            ulong fp1 = TetRefinementWorkBoundTests.Fingerprint(tm);
            var verts1 = tm.Result.Vertices.ToList();
            var tets1 = tm.Result.Tets.ToList();
            var bnd1 = tm.Result.BoundaryTriangles.ToList();
            var counts1 = new Dictionary<string, long>(tm.Counts);
            var stats1 = tm.LastWorkStats;
            Assert.True(stats1.QueuePops > 0);

            Assert.True(tm.Compute());
            AssertValidClosedManifold(tm.Result);
            Assert.Equal(fp1, TetRefinementWorkBoundTests.Fingerprint(tm));
            Assert.Equal(verts1, tm.Result.Vertices);
            Assert.Equal(tets1, tm.Result.Tets);
            Assert.Equal(bnd1, tm.Result.BoundaryTriangles);
            Assert.Equal(counts1.OrderBy(k => k.Key, StringComparer.Ordinal), tm.Counts.OrderBy(k => k.Key, StringComparer.Ordinal));
            Assert.Equal(0, tm.LastWorkStats.UndoCalls);
            Assert.Equal(stats1.QueuePops, tm.LastWorkStats.QueuePops);

            // Switch thread count on the same instance and compute a third time: still bit-identical.
            tm.MaxThreads = 1;
            Assert.True(tm.Compute());
            AssertValidClosedManifold(tm.Result);
            Assert.Equal(fp1, TetRefinementWorkBoundTests.Fingerprint(tm));
            Assert.Equal(0, tm.LastWorkStats.UndoCalls);

            // An immediately cancelled call on the same instance must reset LastWorkStats (no stale counters).
            tm.CancelF = () => true;
            Assert.False(tm.Compute());
            Assert.Equal(MeshTetrahedralization.TetStatus.Cancelled, tm.Status);
            Assert.Equal(0, tm.LastWorkStats.QueuePops);
            Assert.Equal(0, tm.LastWorkStats.CavityCalls);
        }

        public static IEnumerable<object[]> SimilarityNames() => Similarity.Names();

        [Theory]
        [MemberData(nameof(SimilarityNames))]
        public void FastPreview_SimilarityInvariance_PowerOfTwoScalesBitIdentical(string simName)
        {
            Similarity s = Similarity.ByName(simName);
            MeshTetrahedralization reference = fixture.RefSim;
            DMesh3 transformed = Invariance.Transformed(fixture.LShape, s);
            var run = MakeLShape(transformed, 24, false, true, 4, true);
            Assert.True(run.Compute());
            Assert.Equal(MeshTetrahedralization.TetStatus.Success, run.Status);
            AssertValidClosedManifold(run.Result);
            Assert.Equal(0, run.LastWorkStats.UndoCalls);
            if (s.IsExact) {
                Assert.Equal(reference.Result.Tets, run.Result.Tets);
                Assert.Equal(reference.Result.BoundaryTriangles, run.Result.BoundaryTriangles);
                Assert.Equal(reference.Result.Vertices.Count, run.Result.Vertices.Count);
                for (int i = 0; i < reference.Result.Vertices.Count; ++i)
                    Assert.Equal(s.Scale * reference.Result.Vertices[i], run.Result.Vertices[i]);
                Assert.Equal(reference.Counts.OrderBy(k => k.Key, StringComparer.Ordinal), run.Counts.OrderBy(k => k.Key, StringComparer.Ordinal));
            }
        }

        [Theory]
        [InlineData(-100)]
        [InlineData(100)]
        public void FastPreview_ExtremePowerOfTwoScale_BitIdenticalToReference(int exp)
        {
            double scale = ExactPoint3.ScaleB(1.0, exp);
            MeshTetrahedralization reference = fixture.RefSim;
            DMesh3 scaled = new DMesh3(fixture.LShape);
            foreach (int vid in scaled.VertexIndices())
                scaled.SetVertex(vid, scale * scaled.GetVertex(vid));
            var run = MakeLShape(scaled, 24, false, true, 4, true);
            Assert.True(run.Compute());
            Assert.Equal(MeshTetrahedralization.TetStatus.Success, run.Status);
            AssertValidClosedManifold(run.Result);
            Assert.Equal(reference.Result.Tets, run.Result.Tets);
            Assert.Equal(reference.Result.BoundaryTriangles, run.Result.BoundaryTriangles);
            Assert.Equal(reference.Result.Vertices.Count, run.Result.Vertices.Count);
            for (int i = 0; i < reference.Result.Vertices.Count; ++i)
                Assert.Equal(scale * reference.Result.Vertices[i], run.Result.Vertices[i]);
            Assert.Equal(reference.Counts.OrderBy(k => k.Key, StringComparer.Ordinal), run.Counts.OrderBy(k => k.Key, StringComparer.Ordinal));
        }

        [Fact]
        public void MinDihedralPositive_MatchesMeasureBitForBit_IncludingSubnormalSignedZeroAndOverflow()
        {
            double[] caps = { 0.0, 10.0, 60.0, 89.0, 90.0, 180.0, double.PositiveInfinity };
            var tets = new List<(Vector3d a, Vector3d b, Vector3d c, Vector3d d)> {
                // Regular-ish and sliver tets at normal scale
                (Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0, 1, 0), new Vector3d(0, 0, 1)),
                (Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0.5, 1, 0), new Vector3d(0.5, 0.5, 1e-4)),
                (Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(0.2, 0.9, 0), new Vector3d(0.1, 0.1, 0.05)),
                // Orthogonal faces at 2^-150 where n_i . n_j can be -0.0 while c2 == 0 and Volume > 0
                (Vector3d.Zero, new Vector3d(-ExactPoint3.ScaleB(1, -150), 0, 0), new Vector3d(0, -ExactPoint3.ScaleB(1, -150), 0), new Vector3d(0, 0, ExactPoint3.ScaleB(1, -150))),
                // Subnormal d2 scale (~2^-134) with angle near 58.6 deg (< 60 deg cap)
                (Vector3d.Zero, new Vector3d(ExactPoint3.ScaleB(1, -134), 0, 0), new Vector3d(0, ExactPoint3.ScaleB(1, -134), 0), new Vector3d(0, 0, ExactPoint3.ScaleB(1.637, -134))),
                // Large scales near squared-norm overflow (2^150, 2^260)
                (Vector3d.Zero, new Vector3d(ExactPoint3.ScaleB(1, 150), 0, 0), new Vector3d(0, ExactPoint3.ScaleB(1, 150), 0), new Vector3d(0, 0, ExactPoint3.ScaleB(0.2, 150))),
                (Vector3d.Zero, new Vector3d(ExactPoint3.ScaleB(1, 260), 0, 0), new Vector3d(0, ExactPoint3.ScaleB(1, 260), 0), new Vector3d(0, 0, ExactPoint3.ScaleB(0.2, 260))),
                // Positive exact orientation but flat in floating point (Volume == 0)
                (Vector3d.Zero, new Vector3d(ExactPoint3.ScaleB(1, -120), 0, 0), new Vector3d(0, ExactPoint3.ScaleB(1, -120), 0), new Vector3d(0, 0, ExactPoint3.ScaleB(1, -120)))
            };

            foreach (var (a, b, c, d) in tets) {
                Assert.True(ExactPredicates.Orient3d(a, b, c, d) > 0);
                Assert.True(TetMeshQuality.Measure(a, b, c, d, out _, out double exactMin, out _));
                foreach (double cap in caps) {
                    double got = TetMeshQuality.MinDihedralPositive(a, b, c, d, cap, TetMeshQuality.TanCapSq(cap), out _);
                    double expected = exactMin < cap ? exactMin : cap;
                    Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(got));
                }
            }
        }

        [Fact]
        public void FastPreview_WorkLimit_MatchesLegacyBitForBit()
        {
            // Work limit parity with legacy path under explicit MaxThreads = 4.
            DMesh3 box = TetMeshingStage2Tests.Input("box");
            var legLim = new MeshTetrahedralization(box) { RelativeAlpha = 10, MaxRadiusEdgeRatio = 1.0, RescuePasses = 0, Improve = false, MaxThreads = 1, UseFastRefiner = false };
            var fastLim = new MeshTetrahedralization(box) { RelativeAlpha = 10, MaxRadiusEdgeRatio = 1.0, RescuePasses = 0, Improve = false, MaxThreads = 4, UseFastRefiner = true };
            legLim.Compute();
            fastLim.Compute();
            Assert.Equal(MeshTetrahedralization.TetStatus.PointLimitReached, fastLim.Status);
            Assert.Equal(1, fastLim.Counts["work_limit_reached"]);
            AssertValidClosedManifold(fastLim.Result);
            AssertBitIdentical(legLim, fastLim);
        }

        [Fact]
        public void FastPreview_CancelDuringParallelRefinement_DisposesCleanly()
        {
            // Mid-refinement cancellation cleanly disposes WorkerTeam and reports Cancelled.
            int checks = 0;
            var cancelled = MakeLShape(fixture.LShape, 30, false, false, 4, true);
            cancelled.CancelF = () => ++checks > 200;
            Assert.False(cancelled.Compute());
            Assert.Equal(MeshTetrahedralization.TetStatus.Cancelled, cancelled.Status);
        }
    }
}
