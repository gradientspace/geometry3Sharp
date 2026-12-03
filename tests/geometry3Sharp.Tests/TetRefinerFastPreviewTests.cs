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

        internal static DMesh3 ProceduralLShape() => TetRefinerBaseRegressionTests.ProceduralLShape();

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

        static double NextUp(double x)
        {
            if (double.IsNaN(x) || double.IsPositiveInfinity(x)) return x;
            if (x == 0.0) return double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble(x > 0 ? bits + 1 : bits - 1);
        }

        static double NextDown(double x)
        {
            if (double.IsNaN(x) || double.IsNegativeInfinity(x)) return x;
            if (x == 0.0) return -double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble(x > 0 ? bits - 1 : bits + 1);
        }

        [Fact]
        public void MinDihedralPositive_MatchesMeasureBitForBit_RandomTetsNearCapBoundary()
        {
            // Exercises TanCapSq cutoff right around exactMin (1 ULP, +/-1e-9, +/-1e-6, +1e-4, +1e-3) across 64 random tets
            // including slivers, needles, and extreme power-of-two scales so any downward shift of TanCapSq fails immediately.
            var rng = new Random(212003);
            double[] scales = { 1.0, ExactPoint3.ScaleB(1.0, -100), ExactPoint3.ScaleB(1.0, 100) };
            int tested = 0;
            while (tested < 64) {
                double s = scales[tested % scales.Length];
                double zScale = (tested % 4 == 0) ? 1e-3 : (tested % 4 == 1 ? 0.05 : 1.0);
                Vector3d RandPt(double zs) => s * new Vector3d(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, (rng.NextDouble() * 2 - 1) * zs);
                Vector3d a = RandPt(1.0), b = RandPt(1.0), c = RandPt(1.0), d = RandPt(zScale);
                int o = ExactPredicates.Orient3d(a, b, c, d);
                if (o == 0) continue;
                if (o < 0) (b, c) = (c, b);
                if (!TetMeshQuality.Measure(a, b, c, d, out _, out double exactMin, out _)) continue;
                if (!(exactMin > 0 && exactMin < 89.0)) continue;

                double[] caps = {
                    exactMin,
                    NextUp(exactMin),
                    NextDown(exactMin),
                    exactMin + 1e-9,
                    Math.Max(0.0, exactMin - 1e-9),
                    exactMin + 1e-6,
                    Math.Max(0.0, exactMin - 1e-6),
                    exactMin + 1e-4,
                    exactMin + 1e-3,
                    exactMin + 1e-2,
                    0.0, 10.0, 60.0, 89.0, 90.0, 180.0, double.PositiveInfinity
                };
                foreach (double cap in caps) {
                    double got = TetMeshQuality.MinDihedralPositive(a, b, c, d, cap, TetMeshQuality.TanCapSq(cap), out _);
                    double expected = exactMin < cap ? exactMin : cap;
                    Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(got));
                }
                tested++;
            }
        }

        [Fact]
        public void Pass2SelectionAndPruning_TieBreakingMatchesBruteForce_SerialAndEveryParallelOrder()
        {
            // Synthetic (k, ub, q) cases with exact dihedral ties, covering both:
            //   - serial Pass 2 strictLess (k < best must NOT abort on q == bestQ; k > best CAN abort on q <= bestQ)
            //   - parallel Pass 2 pruning (ub < curBest must NOT skip ub == curBest so smaller tied k survives)
            var cases = new List<(int initBest, double initBestQ, (int k, double ub, double q)[] items)> {
                // Direct tie where larger k has higher ub, finishes first in parallel, and sets sharedBest = 8.0;
                // smaller k has ub == q == 8.0 and must NOT be pruned by Pass2CanSkipParallel.
                (-1, -1.0, new[] { (5, 9.0, 8.0), (2, 8.0, 8.0), (7, 8.0, 8.0) }),
                // Initial best from Pass 1 at k=5, bestQ=8.0; Pass 2 has k=2 with ub=8.5, q=8.0 (strictLess MUST be true!).
                (5, 8.0, new[] { (2, 8.5, 8.0), (8, 9.0, 7.5), (1, 8.0, 8.0) }),
                // Multiple exact ties with identical ub == q == 6.5; smallest k (1) must always win.
                (-1, -1.0, new[] { (9, 6.5, 6.5), (4, 6.5, 6.5), (1, 6.5, 6.5), (6, 6.5, 6.5) }),
                // Pass-1 winner k=3 ties Pass-2 k=6 (k=3 keeps tie) and beats Pass-2 k=2 only if q is lower.
                (3, 7.0, new[] { (6, 7.0, 7.0), (2, 7.0, 6.9), (1, 7.0, 7.0) }),
                // Higher ub drops to a lower q, while lower ub ties a middle candidate with smaller k.
                (-1, -1.0, new[] { (10, 12.0, 5.0), (8, 9.0, 7.5), (3, 7.5, 7.5), (6, 8.0, 7.5) })
            };

            // Add 40 seeded random tie-heavy synthetic cases (small discrete dihedral grid so exact ties happen constantly).
            var rng = new Random(212002);
            double[] grid = { 1.0, 2.5, 4.0, 5.5, 7.0, 8.5, 9.5 };
            for (int c = 0; c < 40; ++c) {
                int initBest = rng.Next(2) == 0 ? -1 : rng.Next(0, 12);
                double initBestQ = initBest < 0 ? -1.0 : grid[rng.Next(grid.Length)];
                int n = rng.Next(2, 10);
                var usedK = new HashSet<int>();
                if (initBest >= 0) usedK.Add(initBest);
                var items = new (int k, double ub, double q)[n];
                for (int i = 0; i < n; ++i) {
                    int k;
                    do { k = rng.Next(1, 29); } while (!usedK.Add(k));
                    int qi = rng.Next(grid.Length);
                    int ubi = rng.Next(qi, grid.Length); // valid upper bound: ub >= q
                    items[i] = (k, grid[ubi], grid[qi]);
                }
                cases.Add((initBest, initBestQ, items));
            }

            foreach (var (initBest, initBestQ, items) in cases) {
                // Brute-force reference: maximize q, break exact ties by smallest k.
                int expBest = initBest;
                double expQ = initBestQ;
                foreach (var (k, ub, q) in items) {
                    Assert.True(ub >= q);
                    if (expBest < 0 || q > expQ || (q == expQ && k < expBest)) { expBest = k; expQ = q; }
                }

                // Build sorted pass2 list and active prefix exactly as split_tet_fast does.
                var pass2 = items.Select(x => (x.k, x.ub, 0)).ToList();
                var qByK = items.ToDictionary(x => x.k, x => x.q);
                pass2.Sort(MeshTetrahedralization.Refiner.Pass2SortCompare);
                int active = 0;
                for (int pi = 0; pi < pass2.Count; ++pi) {
                    if (MeshTetrahedralization.Refiner.Pass2CanSkipSerial(initBest, initBestQ, pass2[pi].k, pass2[pi].ub)) break;
                    active = pi + 1;
                }

                // 1) Serial Pass 2 using the exact production predicates.
                int serBest = initBest;
                double serQ = initBestQ;
                for (int pi = 0; pi < active; ++pi) {
                    int k = pass2[pi].k;
                    double ub = pass2[pi].ub;
                    if (MeshTetrahedralization.Refiner.Pass2CanSkipSerial(serBest, serQ, k, ub)) continue;
                    bool strictLess = MeshTetrahedralization.Refiner.Pass2SerialAbortStrictLess(serBest, k);
                    double abortThr = serBest >= 0 ? serQ : -1.0;
                    double q = qByK[k];
                    bool aborted = strictLess ? (q < abortThr) : (q <= abortThr);
                    if (!aborted && MeshTetrahedralization.Refiner.Pass2BeatsBest(serBest, serQ, k, q)) {
                        serBest = k; serQ = q;
                    }
                }
                Assert.Equal(expBest, serBest);
                Assert.Equal(expQ, serQ);

                // 2) Parallel Pass 2 under adversarial worker completion orders:
                //    ascending pi, descending pi, and descending k (largest k finishes first and raises sharedBest!).
                var schedules = new List<int[]> {
                    Enumerable.Range(0, active).ToArray(),
                    Enumerable.Range(0, active).Reverse().ToArray(),
                    Enumerable.Range(0, active).OrderByDescending(pi => pass2[pi].k).ToArray()
                };
                foreach (int[] sched in schedules) {
                    double sharedBest = initBest >= 0 ? initBestQ : -1.0;
                    var ready = new bool[active];
                    var readyQ = new double[active];
                    foreach (int pi in sched) {
                        int k = pass2[pi].k;
                        double ub = pass2[pi].ub;
                        double curBest = sharedBest;
                        if (MeshTetrahedralization.Refiner.Pass2CanSkipParallel(curBest, ub)) continue;
                        double q = qByK[k];
                        // Parallel Pass 2 uses strict '<' abort in TryPreviewRefinementInsertReadOnly.
                        if (q < curBest) continue;
                        ready[pi] = true;
                        readyQ[pi] = q;
                        if (q > sharedBest) sharedBest = q;
                    }
                    int parBest = initBest;
                    double parQ = initBestQ;
                    for (int pi = 0; pi < active; ++pi) {
                        if (!ready[pi]) continue;
                        int k = pass2[pi].k;
                        if (MeshTetrahedralization.Refiner.Pass2BeatsBest(parBest, parQ, k, readyQ[pi])) {
                            parBest = k; parQ = readyQ[pi];
                        }
                    }
                    Assert.Equal(expBest, parBest);
                    Assert.Equal(expQ, parQ);
                }
            }

            // 3) Direct Delaunay3.TryPreviewRefinementInsertReadOnly exact-tie check: abortStrictLess = true keeps tie, false aborts it.
            var dt = new Delaunay3(new AxisAlignedBox3d(new Vector3d(-2, -2, -2), new Vector3d(2, 2, 2))) { RefinementSupport = true };
            foreach (int c in dt.CellIndices()) dt.SetCellLabel(c, 1);
            int hint = dt.CellIndices().First();
            Vector3d pt = new Vector3d(0.1, 0.2, 0.3);
            var sc = new Delaunay3.PreviewScratch();
            int noStop = int.MaxValue;
            long noShared = BitConverter.DoubleToInt64Bits(-1.0);
            Assert.Equal(Delaunay3.PreviewStatus.Ready,
                dt.TryPreviewRefinementInsertReadOnly(pt, hint, 0.0, 1, true, 90.0, -1.0, false, dt.RngState, sc, ref noStop, 0, ref noShared));
            double exactDih = sc.MinDihedral;
            Assert.True(exactDih > 0 && exactDih < 90.0);
            Assert.Equal(Delaunay3.PreviewStatus.Ready,
                dt.TryPreviewRefinementInsertReadOnly(pt, hint, 0.0, 1, true, 90.0, exactDih, true, dt.RngState, sc, ref noStop, 0, ref noShared));
            Assert.Equal(Delaunay3.PreviewStatus.DihedralBelowAbort,
                dt.TryPreviewRefinementInsertReadOnly(pt, hint, 0.0, 1, true, 90.0, exactDih, false, dt.RngState, sc, ref noStop, 0, ref noShared));
            // Cover locate_preview's box-exit branch directly (if (next == -1) return -1;).
            Assert.Equal(-1, dt.LocatePreview(new Vector3d(10, 10, 10), hint, dt.RngState, out _, out int outSteps, out bool outFallback));
            Assert.True(outSteps > 0);
            Assert.False(outFallback);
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
