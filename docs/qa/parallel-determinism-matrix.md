# Parallel determinism matrix

Back to [QA Hub](README.md)

Date: 2026-11-29 (master 1570c2c4). Task: for every public operation with a parallel path, what turns it on, whether a test
shows that parallel equals serial and that repeated runs agree, how strict that test is, and what is missing; plus the
hazards found by reading the parallel sites, and the defects found by running them. Model of form:
[scale-position-matrix.md](scale-position-matrix.md). Background: [DETERMINISM_PROOF.md](../design/DETERMINISM_PROOF.md) and
`DeterministicApis.txt` (the proof scope is the exact code; this audit covers the rest).

## 1. How the matrix was made (read before trusting a cell)

- **Sites.** `grep` over the library (not tests, benchmarks, tools) for `Parallel.For/ForEach/Invoke`, `gParallel.*`,
  `AsParallel`, `Task.Run`, `ThreadPool`, `Interlocked`, `Concurrent*`, `lock`, `[ThreadStatic]`, `ThreadLocal`, `WorkerTeam`:
  99 files, about 500 sites. No PLINQ, `Task.Run` or raw threads occur outside `gParallel`/`WorkerTeam`. Every site was
  classified by reading its loop body (per-index writes, per-item lists merged in order, integer or `Interlocked` counters,
  sorted collections) or, for the 14 rows marked "probed", by running it.
- **Switch.** The public field that turns the path off (default in brackets). Most operations have **no** switch: they call
  `gParallel` and are parallel always; the tests turn them serial with the internal `gParallel.SerialOnThisThread` and
  permute the item order with `SerialOrderOnThisThread` (the schedule adversary of `OrderAdversaryTests`).
- **Test.** Found by a script: a test method whose body names the class and uses `SerialOnThisThread`, a `Parallel` /
  `ParallelCompute` / `UseParallel` / `MaxThreads` switch, or whose name says parallel / serial / repeat / deterministic /
  bit-identical. It is an **upper bound**: the script does not prove the method checks the operation's whole result. For the
  rows of section 2 the strictness column comes from reading the comparison: `bit` = every vertex and triangle bit and id
  (`Invariance.Difference`, hashes, `BitConverter`), `set` = the triangles as a set (`Invariance.GeometricDifference`,
  order-blind), `tol` = a tolerance, `answers` = booleans or counts.
- **Gap.** What is missing against the CLAUDE.md rule "parallel equals serial, repeated runs, checks the result".
- Meshing2 (`QualityMesh2`, `ConstrainedDelaunayMesh2`, `DelaunayKernel2`) has no parallel loop; its `[ThreadStatic]` fields are
  test hooks. Rows only. Owner-local areas (alpha wrap, robust / rounding repair, solid Boolean pipeline, `ExactMesh*`) are rows only.
- Probes (section 4) ran the operation with the loop order -1, 1, 2, 3 and 12 to 20 parallel runs, also under CPU load, and
  compared bits. Probe code is not committed (step 2 turns the useful ones into tests).

Result: the matrix has about 70 rows (classes that share a loop pattern share a row). Roughly half have a test that compares parallel
with serial bit for bit; the rest have only a repeat check, an answers-only check, or none (the "Gap" column). The counts are
read off the tables, not computed by a script. Two real defects were found (section 4), both where the existing test compares
order-blind or numerically.

## 2. Matrix

Columns: Switch (default) | Determinism test (parallel == serial, repeats) | Strictness | Gap.

### Infrastructure and solvers

| Operation | Switch | Test | Strictness | Gap |
|---|---|---|---|---|
| gParallel (ForEach, ForRange, Small loops, BlockStartEnd) | none; block size fixed at 100 (not the core count) | GParallelSmallLoopTests, GParallelCallerFirstTests, OrderAdversaryTests (adversary self-test) | bit | none; item bodies are what matter |
| WorkerTeam | `MaxThreads` of its users | WorkerTeamTests | n/a | none |
| SparseCholesky / SparseHermitianCholesky / CholeskyNestedDissection | none | CholeskyNestedDissectionTests.Determinism_AcrossSerialParallelAndAdversarialSchedules_BitIdentical; CholeskyParallelNumericTests; CholeskyParallelSolveTests | bit | none |
| PackedSparseMatrix.Square / Multiply | none | LaplacianSquareDeterminismTests; SymmetricSparseSquareDeterminismTests (after #1314) | bit | none |
| LaplacianMeshSmoother, LaplacianMeshDeformer | none | LaplacianSquareDeterminismTests.Smoother_.../Deformer_... | bit | none |
| LaplacianCurveDeformer | none | none | - | no test; shares Square and per-axis solves with the mesh deformer (probe candidate) |
| SparseSymmetricCG (`gParallel.Evaluate`, `ForEach(rhs)`) | none | none | - | no test. Read: dot products are serial, the two `Evaluate` actions write disjoint buffers, so bit-stable by reading |
| SparseMatrix.Multiply, DenseMatrix.Multiply(`bParallel` = true) | `bParallel` argument | none | - | no parallel == serial test |
| CholeskyDecomposition.ComputeParallel (dense) | separate method | SolverIntersectionFixesTests (1x1 and an indefinite matrix only) | - | the parallel path is not tested above 1x1. Probed (120x120, 20 runs): bit-equal to `Compute` |
| MeshParameterization (frame and bowtie loops) | none | ParamMeshParallelTests | to check | the test is not name-matched; row unverified |

### Contouring and generators

| Operation | Switch | Test | Strictness | Gap |
|---|---|---|---|---|
| MarchingCubes | `ParallelCompute` (true) | DeterminismTests.MarchingCubes_ParallelEqualsSerial | set | order-blind. Probed with `Invariance.Difference`: bit-equal in 10 runs |
| MarchingCubesPro (Generate, GenerateContinuation) | `ParallelCompute` (true) | MarchingCubesProDeterminismTests (Generate: serial, loop orders, parallel runs, thread witness, many slabs, similarity, reuse); ThreadingFixesTests; MarchingCubesContinuationTests | Generate: bit; continuation: set / counts | #1877 fixed for Generate: the slabs record in their own indices and are appended in z order |
| DualContouring | `ParallelCompute` (true) | DeterminismTests.DualContouring_ParallelEqualsSerial; DualContouringSparseScaleTests.Sparse_ParallelEqualsSerial_AndRepeats; DualContouringSimplifyDefaultTests.ParallelEqualsSerial_AndRepeatedRunsAreIdentical; OrderAdversaryTests.Contouring_AnyLoopOrder_BitIdentical | bit | none for the uniform path. Hazard H5 (global `CollectDiagnostics`) |
| AdaptiveDualContouring | `ParallelCompute` (true) | none | - | no test. Probed (10 runs, `MaxLevel` 3, two spheres): bit-equal |
| TwoLevelMarchingTetrahedra | `ParallelCompute` (true) | TwoLevelMarchingTetrahedraRecordTests.Determinism_ParallelEqualsSerial_AndRepeatedRuns | to check | strictness not read |
| TpmsLattice, TpmsLatticeField caches | `ParallelCompute` (true) | TpmsDeterminismTests.Lattice_ParallelEqualsSerial_AndRepeatedRuns; Caches_EqualTheirSerialFactories | bit, result checked | none |
| ContouringSmoothCertificate | `ParallelCompute` (true) | Affine3Tests.ContouringSmoothCertificate_UsesCacheAndMatchesSerialParallelAndReuse | bit | none |
| ContouringTopologyCertificate | none | ContouringTopologyCertificateTests.Cells_ParallelEqualsSerial_Repeated; OrderAdversaryTests.TopologyCertificate_AnyLoopOrder_SameCellsAndReasons | cells and reasons | none |
| WindingContouring, VolumeSampleCells | none | OrderAdversaryTests.Contouring_AnyLoopOrder_BitIdentical (indirect) | bit | no test of its own |
| WindingNumberOctree | none | WindingNumberOctreeDeterminismTests (serial, loop orders, parallel builds, thread witness, two meshes, similarity, reuse) | bit | #1878 fixed: a rounded zero is +0 |
| TerrainDualContouring | none | ParallelOrderDeterminismTests.TerrainDualContouring_RepeatedRuns_BitIdentical | bit, repeats only | no parallel == serial test. Probed (adaptive and uniform, 8 runs): bit-equal |
| TerrainGridTin | none (`Parallel.For` with per-thread maxima) | TerrainGridTinTests.Compute_InParallelThreads_GivesTheSameResult | mesh equal | reduction is a max (exact); no serial run |
| TerrainVolumeDifference, TerrainSlope | none | ParallelOrderDeterminismTests.XYOverlapPairs_Sorted | sorted | `TerrainSlope.tanCache` is a static cache (H6), no concurrency test |
| ImplicitFieldSampler3d, MeshScalarSamplingGrid, CachingMeshSDF, MeshSignedDistanceGrid (`UseParallel`, true) | `UseParallel` (true) | SamplingGridPrecisionTests (position checks only) | - | no parallel == serial test. Probed (NarrowBand, FloodFill, FullGrid; 8 to 10 runs, loop orders): bit-equal, the closest-triangle grid too |
| PrimitiveFit3 (normal estimate loop) | none | PrimitiveFitTests.TooFewPoints_AndDeterminism (name only) | to check | |

### Meshing, reduction, remeshing

| Operation | Switch | Test | Strictness | Gap |
|---|---|---|---|---|
| Remesher | `EnableParallelProjection`, `EnableParallelSmooth` (true) | RemesherDeterminismTests (3); RemesherBandTests.Determinism_WithSelfIntersectionGuard_ParallelEqualsSerial; OrderAdversaryTests.RemesherAndReducer_AnyLoopOrder_BitIdentical | bit | none |
| RemesherPro | same | RemesherInversionGuardTests.ParallelEqualsSerial_RepeatedRuns; ThreadingFixesTests | bit, result checked | none |
| Reducer, ReducerReverseCoverage | none | ReducerFlatInputTests.FlatInputs_Repeatable_ParallelEqualsSerial_Reuse; DeterminismTests.Reducer_RepeatedRuns_BitIdentical; OrderAdversary | bit | none |
| TriangleDeviationBounds (IsWithin, QueryCache) | internal `parallel` flag | ReducerParallelDeviationCheckTests.IsWithin_ParallelEqualsSerial; ReducerSharedDeviationQueriesTests | answers | answers only, by design (a bool) |
| PartitionedReduction / Reducer | `MaxThreads` (0 = all) | PartitionedReductionTests.SameResult_AnyThreadCount_AndRepeated | bit | none |
| MeshNormals, MeshCaches, MeshDecomposition | none | MeshNormalsScaleTests (3); GParallelSmallLoopTests.MeshNormals_AreTheSameBits_SerialInlineAndParallel | bit | MeshCaches, MeshDecomposition: no test of their own |
| MeshIterativeSmooth, MeshLoopSmooth | none | none | - | no test. Probed (IterativeSmooth, three smooth types, 8 runs): bit-equal; LoopSmooth not probed |
| MeshPlaneCut, MeshMeshCut, MeshInsertUVPolyCurve, MeshIsoCurves | none | MeshMeshCut sorts its list (read); others none | - | per-index writes by reading; no tests |
| MeshOffset | `UseParallel` (true) | MeshOffsetThinPartRegressionTests.Parallel_EqualsSerial_OnTheRefinedPath; MeshOffsetTests (Similarity 2^k) | bit | none |
| DSubmesh3Set, DMesh3_bulk (Interlocked corner counts) | none | RobustnessSweepRemainingTests.Submeshes_KeepKeyOrderAcrossSchedules | order | DMesh3_bulk: integer counts, exact; no test |
| RemoveOccludedTriangles | none | ParallelOrderDeterminismTests.RemoveOccludedTriangles_RemovedInIdOrder_RepeatedRunsBitIdentical | bit, repeats | no serial run |
| MeshSpatialSort | none | none | - | no test |
| QuadRemesher, PositionField, CrossField, IntegrableFrames | `Parallel` (true) | QuadRemesherTests.PositionField_IsTheSameSerialAndParallel; CrossFieldTests.ParallelLoops_EqualSerialOnes_BitForBit; CholeskyDefaultOrderingTests | bit | none |
| MeshPrincipalCurvature | none | MeshPrincipalCurvatureTests.ParallelLoops_EqualSerialOnes_BitForBit | bit | none |
| ClothSimulationFilter | none | ClothSimulationScaleTests.Compute_Twice_SameResult | repeats | no serial run. Probed (8 runs): bit-equal |
| PointCloudSurface, PointCloudNormals | `Parallel` (true) | PointCloudSurfaceTests / PointCloudNormalsTests .Determinism_ParallelEqualsSerial | mesh equal | none |
| MeshICP | none | none | - | no test. Probed (6 runs): bit-equal |
| LooseQuadtree2d, TriangleQuadtree2d | `ParallelBuild` | LooseQuadtree2dTests.LargeBulkBuildSerialParallelAndRepeatedResultsAgree; QuadtreeQueryOptimizationTests | tree and item order | none |

### Queries, metrics, spatial

| Operation | Switch | Test | Strictness | Gap |
|---|---|---|---|---|
| MeshHausdorffDistance | none | HausdorffScaleTests.ScaledPath_Reuse_Serial_Repeated_Same; HausdorffCertifiedUpperTests | bit | none |
| MeshDeviation | none | DeterminismTests.Deviation_And_Hausdorff_RepeatedRuns_BitIdentical | bit, repeats | no serial run |
| MeshFidelityMetrics | `Parallel` (true) | MeshFidelityMetricsTests.Determinism_ParallelEqualsSerial_RepeatedRuns | to check | |
| MeshEnvelope | none (queries are thread-safe) | MeshEnvelopeTests.ParallelQueries_SameAnswersAsSerial | answers | `ThreadLocal` witness is test-only |
| MeshWallThickness | none | DeterminismTests.WallThickness_RepeatedRuns_BitIdentical | bit, repeats | no serial run. Probed (3 methods, loop orders, 6 runs): bit-equal |
| MeshBatchQueries | `Parallel` (true) | MeshBatchQueriesTests.SerialOnThisThread_EqualsParallel; Results_DoNotDependOnOptionsThreadsOrRepeats | answers and bits | none |
| MeshSweepCollision, SubStepBoxTree | `Parallel` (true) | MeshSweepCollisionTests (3 parallel-equals-serial); BoxTreeParallelBuildTests | to check | |
| MeshWindingNumberGrid | none | MeshWindingNumberGridNarrowBandTests.NarrowBand_ParallelEqualsSerial_InEveryOrder_...; ExactWindingNumberTests.MeshWindingNumberGrid_ReuseAndDeterminism_BitIdentical | bit | none |
| DMeshAABBTree3 (fast winding build, exact winding cache) | none | FastWindingParallelBuildTests; FastWindingCacheOrderTests; ExactWindingCacheInternalTestsNearOpenEdge | bit | lazily built caches under `lock` (H3) |
| PointAABBTree3, DenseGrid2/3 (Interlocked) | none | none | - | integer counts only |
| MeshRepairMetrics, VolumeSampleCells, MeshRepairOrientation | none | OrientedCopyNestingTests.NestingCheck_ParallelEqualsSerial_AndRepeatable; MeshRepairMetricsTests.MortonOrder_...; VolumeSampleCellsTests | bit | MeshRepairOrientation: no test |

### Repair, wrap, Boolean (owner-local: rows only)

| Operation | Switch | Test | Strictness | Gap |
|---|---|---|---|---|
| ExactMeshBoolean, ExactMeshArrangement, ExactMeshEdgeGroups, ExactMeshResultBuilder | none (`SerialOnThisThread` in tests) | ExactBooleanDeterminismTests (serial equals parallel, repeats, hash independence); OrderAdversaryTests (6 Boolean cases); ExactBooleanParallelAssemblyTests; BoxTreeThresholdTests | bit | covered; point ids come from `Interlocked` (H2) and are the proof scope |
| MeshRoundingRepair | none | RoundingCapFirstTests.Step_SerialAndParallelAndRepeatedRuns_GiveTheSameMesh; RoundingSetupScansTests; SafeRoundingZeroVolumeSheetTests | bit | covered |
| MeshRobustRepair | none | DeterminismTests.RobustRepair_RepeatedRuns_SameTriangles; OrderAdversaryTests.RobustRepair_AnyLoopOrder_BitIdentical | bit | covered |
| MeshAlphaWrap, PassageWrap, MeshTetrahedralization | `MaxThreads` (0) | AlphaWrapParallelTrialsTests; AlphaWrapTargetTests | to check | `reachedAt` CAS (H4) |
| SolidBooleanPipeline | none | SolidBooleanPipelineTests (via `SerialOnThisThread`) | to check | |

### Meshing2 (another session: rows only)

| Operation | Switch | Test | Strictness | Gap |
|---|---|---|---|---|
| QualityMesh2, ConstrainedDelaunayMesh2, DelaunayKernel2 | none: no parallel loop; the `[ThreadStatic]` fields are test hooks | Reuse_And_Parallel_RunsAreIdentical (several classes: instances run on parallel threads) | bit | hooks are per thread: a hook set on the test thread does not reach a pool thread (H7) |

## 3. Hazards, ranked

Reading found no schedule-dependent result beyond the two defects of section 4; the ranking is by how likely a future change is
to turn the pattern into one.

1. **H1. Order-blind comparison in a determinism test** (`Invariance.GeometricDifference`): `DeterminismTests.MarchingCubes_ParallelEqualsSerial`
   and others cannot see id or triangle order. This hid #1877. Realistic path: any generator that appends under a lock.
   Fix in step 2: compare with `Invariance.Difference`.
2. **H2. Interlocked-allocated ids**: `ExactMeshArrangement.cs:525` (`nextPoint`), `:3346` (CAS count in the point store),
   `FixedPoint3.cs:672`. Ids follow the thread order; the results do not, because points are sorted or hashed afterwards
   (`PointHashes_DoNotAffectTheResult`, the adversary tests). Exact scope; owner-local.
3. **H3. Lazily built shared structures under `lock`**: `DMeshAABBTree.cs:1279` (exact winding cache: timestamp read outside the
   lock, cache written before timestamp, fine on the CLR memory model but not `volatile`), `:1317`, `:1591`; `PointAABBTree3.cs:254`;
   `MeshDeviation.cs:352`; `MeshWallThickness.cs:83,205,303,379`. No failure found; a port to a weaker memory model (arm64 is in
   the L2 level of the proof note) would need `Volatile.Read`.
4. **H4. CAS races**: `MeshAlphaWrap.cs:2165` (`reachedAt`), `ExactMeshEdgeGroups.cs:263` (union-find parent CAS; the root
   choice must not depend on order), `ExactMeshBoolean.cs:3983,4872,5445` (first writer wins; all writers write equal values).
   Owner-local.
5. **H5. Process-global switches that change the algorithm path**: `DualContouring.CollectDiagnostics` and `GenerateFinished`
   (statics, `DualContouring.cs:730,732`) make `Generate()` take the uniform path instead of the simplified one
   (`simplify_applies`, line 311). Tests that set them are in the collection `DualContouringDiagnostics`, but other test classes
   that call `Generate()` run in parallel with that collection and could silently get the other path. 6 local runs of the four
   classes together did not fail; not confirmed as a flake. Same class: the static `ParallelFrom`, `BuildBlock`, `ParallelBuildFrom`
   tuning fields.
6. **H6. Static caches**: `TerrainSlope.tanCache` (`ConcurrentDictionary`, `Clear()` at 4096 entries, recomputed value is the
   same), `TpmsLattice.areaRatios`, `TpmsLatticeField.tables`: pure functions, so benign; `ExactMeshArrangement.PermutedTrees`,
   `TetFeatureSurface.LastFailure`, `ExactMeshResultBuilder.Built` are plain statics written from several instances (diagnostic).
7. **H7. `[ThreadStatic]` test hooks**: `*ForTests` / `*OnThisThread` fields (`QualityMesh2`, `MeshRoundingRepair`, `WindingContouring`,
   `DelaunayKernel2`) are read by code that a parallel loop may run on a pool thread, where the hook is off: a test that sets a
   hook can check less than it thinks. Product code unaffected.
8. **H8. Benign order dependence verified by reading**: `DualContouring.cs:1803` iterates the `HashSet` `moving`, filled in thread order;
   each vertex is moved independently and the next candidate set is a set, so the result does not depend on it. `ConcurrentBag`
   reads are sorted (`DualContouring.cs:1401`, `WindingNumberOctree.cs:213`); `SafeListBuilder` is sorted (`MeshMeshCut.cs:143`);
   `TerrainVolumeDifference` pairs are sorted. A change that stops sorting turns each into a defect.
9. **H9. Cap that depends on timing**: `MeshRepairMetrics.cs:88` stops at `maxPairs` pairs, "which thread timing decides";
   only `HasSelfIntersections` uses it (answer `Count > 0`, unaffected). Keep it internal.
10. **H10. Floating-point reductions across threads**: none found. `BlockStartEnd` blocks have a fixed size (100 or the caller's),
    not one per core; the per-block results are written to indexed slots or are exact (`max`, integer counts).
    `TerrainGridTin.cs:262,599` merge per-thread maxima under a lock (exact).

## 4. Defects found by running the operations

| Issue | Operation | Difference | Runs |
|---|---|---|---|
| [#1877](https://github.com/HarmenGrosseDeters/geometry3Sharp/issues/1877) | `MarchingCubesPro.Generate`, `ParallelCompute` = true | vertex and triangle ids / order differ between runs and from serial; geometry equal as a set | 20 of 20; fixed |
| [#1878](https://github.com/HarmenGrosseDeters/geometry3Sharp/issues/1878) | `WindingNumberOctree.NodeValue`, `PropagateValues` = true | the sign of a zero value is +0 or -0 by schedule; cells and values otherwise equal | 12 of 12 (2365 nodes); fixed |

Probed without a difference (bit compare, loop orders -1/1/2/3 and 6 to 20 parallel runs, also under load): MarchingCubes,
MeshSignedDistanceGrid (narrow band, flood fill), CachingMeshSDF, MeshScalarSamplingGrid, MeshWallThickness (3 methods), MeshICP,
ClothSimulationFilter, TerrainDualContouring, AdaptiveDualContouring, MeshIterativeSmooth (3 types), dense `ComputeParallel`.

## 5. Ranked gaps for step 2 (tests only)

1. **Generators with an order-blind or missing check**: `MarchingCubes` / `MarchingCubesPro` (bit compare; for Pro the bit compare fails until #1877 is fixed, so the coordinator decides: geometric check now, bit check with the fix), `AdaptiveDualContouring`, `TerrainDualContouring` parallel == serial.
2. **Grids and distance fields**: `MeshSignedDistanceGrid` (3 modes), `CachingMeshSDF`, `MeshScalarSamplingGrid`, `ImplicitFieldSampler3d`, `WindingNumberOctree` (after #1878: signed-zero-aware compare).
3. **Solvers**: dense `CholeskyDecomposition.ComputeParallel` above 1x1, `DenseMatrix.Multiply`, `SparseMatrix.Multiply`, `SparseSymmetricCG`, `LaplacianCurveDeformer`.
4. **Mesh edit operations**: `MeshIterativeSmooth`, `MeshLoopSmooth`, `MeshPlaneCut`, `MeshMeshCut`, `MeshIsoCurves`, `MeshInsertUVPolyCurve`, `MeshSpatialSort`, `MeshICP`, `ClothSimulationFilter`.
5. **Metrics with repeats only**: `MeshDeviation`, `MeshWallThickness`, `RemoveOccludedTriangles`, `TerrainGridTin` (add a serial run and the loop-order adversary).

## 6. How the step-2 tests prove that the parallel path ran

A parallel == serial test is worth nothing if the "parallel" run was serial (one processor, a loop that stayed inline). The tests of
[#1881](https://github.com/HarmenGrosseDeters/geometry3Sharp/pull/1881), #1883, #1885, #1887 and #1889 skip with a reason on one processor and
prove the parallel path in one of two ways: a **thread witness** (a callback the operation calls from its loop, here `Implicit.Value`,
`ScalarF`, `CancelF`, `RegionF`, `ValueF`, records the calling threads; more than one thread over the parallel runs proves it) or the
**pool counter** (`ThreadPool.CompletedWorkItemCount` grew during the parallel runs; other tests add to it, so in a busy run it proves
little). A mutation check (the loop replaced by its sequential form, the library restored afterwards) says which tests notice:

| Proof | Operations (tests) | Mutation check |
|---|---|---|
| Thread witness | MarchingCubes, MarchingCubesPro, AdaptiveDualContouring (implicit function); MeshScalarSamplingGrid, ImplicitFieldSampler3d, MeshSignedDistanceGrid (2 modes), CachingMeshSDF, WindingNumberOctree, MeshIsoCurves | killed for MarchingCubes (forced serial path) and for the 7 grid tests and MeshIsoCurves; not run for MarchingCubesPro and AdaptiveDualContouring |
| Pool counter, killed | `CholeskyDecomposition.ComputeParallel`, `SparseSymmetricCGMultipleRHS`, MeshPlaneCut, MeshLoopSmooth, MeshWallThickness (Ray) | killed in a run of the class alone |
| Pool counter only, survived | `DenseMatrix.Multiply`, `SymmetricSparseMatrix.Multiply`, `SparseSymmetricCG` (2), MeshIterativeSmooth (3), MeshMeshCut, MeshICP, ClothSimulationFilter, MeshSignedDistanceGrid `UseParallel`, MeshWallThickness (ShapeDiameter, InscribedSphere), RemoveOccludedTriangles, TerrainGridTin | survived: a serial-only path would pass these; the bit-for-bit comparison still holds for the paths that ran |
| Pool counter only, not mutated | TerrainDualContouring (2) | not run |

A stronger proof would need a loop counter inside `gParallel`, which is pinned by the determinism proof scope (`DeterministicApis.txt`
lines 416-451) and would need new body hashes, a ledger line and a gate-change label. Decision of the coordinator (2026-11-29): not worth
it for about 13 tests; this table is the record.
