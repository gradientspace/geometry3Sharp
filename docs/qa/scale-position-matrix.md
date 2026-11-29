# Scale and position coverage matrix

Back to [QA Hub](README.md)

Date: 2026-11-29 (master c766bc4a). Task: which public operations are tested in transformed frames
(`Similarity.All()`, `All2D()`, see [testing-and-invariance.md](testing-and-invariance.md) 2.1), which are not, and which
absolute constants can make an operation give a wrong or refused result at UTM coordinates or at another scale.

## 1. How the matrix was made (read this before trusting a cell)

The matrix is **mechanical**: a script scans the library for public classes whose file has the class's name and a public
`Compute*` / `Apply*` / static entry point, and every test file that uses `Similarity` or `Pow2*` and names the class
(in the file name, or at least 4 times in the file; the sweep files `RobustnessSweep*`, `DocExamples`, `MiscCoverage`,
`MetamorphicBugHunt2`, `ReferenceParts`, `ReaderFuzz*` do not count). It is an **upper bound** of the coverage: a file that
runs `All()` for one aspect of a class counts for the whole class. Columns:

- **2^k**: `bit` = an evidence file uses `Similarity.IsExact` (bit-for-bit check of the 2^k frames); `frame` = the 2^k frames run
  but no `IsExact` was found (compared with a tolerance, or compared bit for bit by another helper); `-` = no evidence.
- **rot / UTM / non-2^k**: an evidence file uses a similarity with a rotation, with the UTM translation, or with a scale that is not a power
  of two (1e-3, 1e3). `All()`, `Names()` and `NamesExceptExtremeFrame()` count for all three, `All2D()` for the in-plane rotation.
- Only classes with the entry points above are rows. Data types, vectors, matrices, colours, containers and classes without such an entry point are not rows; classes whose file name differs from the class name are missed (the reproduction is section 6).
- "owner-local" marks the areas of the brief (alpha wrap, robust / rounding repair, solid Boolean pipeline, `ExactMesh*`, exact code): the row is
  there, no test is to be added without the coordinator's OK.
- Open PRs with frame tests today (do not touch their files): #1820 MeshDeviation, #1821 MeshWallThickness, #1822 PrimitiveFit3.

Result: of the 208 operation rows, 69 have no frame test at all, 6 have frame tests without a bit-for-bit 2^k check.
Most of the mesh operations are covered (the invariance rule of CLAUDE.md has been applied for a long time); the holes are the low-level
classes (distance, curve, 2D graph utilities, parameterization helpers, I/O) and a few repair helpers.

## 2. Matrix

### Mesh operations (`mesh_ops/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| ArapMeshDeformer | ArapMeshDeformer, ArapMeshDeformerPrepare, CholeskyDefaultOrdering | bit | Y | Y | Y | none found |
| AutoHoleFill | AutoHoleFillPlanarSpans | frame | Y | Y | Y | no bit-for-bit 2^k check |
| BiharmonicMeshDeformer | BiharmonicMeshDeformer | bit | Y | Y | Y | none found |
| BooleanVolumeGradient | BooleanVolumeGradient | bit | Y | Y | Y | none found |
| ClothSimulationFilter | - | - | - | - | - | no frame test |
| CrossField | CrossField, QuadSizeAdaptation, CholeskyDefaultOrdering (+5) | bit | Y | Y | Y | none found |
| ExactMeshBoolean | ExactBooleanSheet, ExactBooleanInputOrderProvenance, ExactMeshBooleanCoplanarWalk (+83) | bit | Y | Y | Y | owner-local; #1804 (lazy ExactMesh, rotated frame) |
| ExactMeshImprint | ExactMeshImprint, ExactMeshImprintSliver, ExactMeshImprintSliverStage (+2) | bit | Y | Y | Y | owner-local |
| IntegrableFrames | QuadSizeAdaptation, CholeskyDefaultOrdering, QuadPipelineCoreMath | bit | Y | Y | Y | none found |
| IntrinsicTriangulation | IntrinsicIntegerCoordinates, IntrinsicCommonSubdivisionConsistency, GeodesicsIssueCases | bit | Y | Y | Y | none found |
| LaplacianMeshSmoother | - | - | - | - | - | no frame test |
| MergeCoincidentEdges | ScaleRelativeToleranceEffective | bit | Y | Y | Y | none found |
| MeshAlphaWrap | AlphaWrapBudget, AlphaWrapFixStar, AlphaWrapQualityRefinement (+17) | bit | Y | Y | Y | owner-local |
| MeshAnalysisNormals | - | - | - | - | - | no frame test |
| MeshAttributeTransfer | MeshAttributeTransfer | frame | Y | Y | Y | no bit-for-bit 2^k check |
| MeshAutoRepair | MeshAutoRepairTolerance, MeshRepairIssueCases, RepairSelfIntersection (+1) | bit | Y | Y | Y | none found |
| MeshBoolean | ExactMeshBooleanPerPatch, ExactMeshBooleanRegionClipping, ExactMeshBooleanNegativeVolumeUnderflow (+14) | bit | Y | Y | Y | none found |
| MeshCurvature | MeshCurvature | bit | Y | Y | Y | none found |
| MeshDeviation | MeshDeviation, ExactWindingAdoptionInvariance | bit | Y | Y | Y | PR #1820 open |
| MeshEnvelope | MeshEnvelope | bit | Y | Y | Y | none found |
| MeshFidelityMetrics | MeshFidelityMetrics, ResultVolumeIoU | bit | Y | Y | Y | none found |
| MeshGeodesicBezier | MeshGeodesicBezier | bit | Y | Y | Y | none found |
| MeshGeodesicDistance | ExactMeshGeodesicDistance, GeodesicsIssueCases, CholeskyDefaultOrdering | bit | Y | Y | Y | none found |
| MeshGeodesicPath | MeshGeodesicPath, GeodesicsIssueCases | bit | Y | Y | Y | none found |
| MeshHausdorffDistance | HausdorffRoundedMidpoint, HausdorffDistance, HausdorffScale (+5) | bit | Y | Y | Y | none found |
| MeshInsertUVPolyCurve | - | - | - | - | - | no frame test |
| MeshIsoCurves | MeshIsoCurvesStatus, MeshIsoCurvesExtremeField, InvalidInputGuard | bit | Y | Y | Y | none found |
| MeshLocalParam | - | - | - | - | - | no frame test |
| MeshLoopClosure | - | - | - | - | - | no frame test |
| MeshMeshCut | MeshMeshCutContact, MeshOpsFixes | bit | Y | Y | Y | none found |
| MeshOffset | MeshOffset, MeshOffsetNotResolved, MeshOffsetThinPartRegression (+1) | bit | Y | Y | Y | #1802 (UTM; another worker) |
| MeshOps | MeshOpsFixes | frame | Y | Y | Y | no bit-for-bit 2^k check |
| MeshPostRepairCleanup | MeshPostRepairCleanup, MeshPostRepairCleanupNeedle | frame | Y | Y | Y | no bit-for-bit 2^k check |
| MeshPrincipalCurvature | MeshPrincipalCurvature | bit | Y | Y | Y | none found |
| MeshRepairMetrics | VolumeSampleCells, MeshRobustRepair, RemesherSelfIntersection (+18) | bit | Y | Y | Y | none found |
| MeshRepairOrientation | - | - | - | - | - | no frame test |
| MeshRobustRepair | MeshRobustRepair, MeshRobustRepairLostArea, MeshRobustRepairSmallInputWrap (+58) | bit | Y | Y | Y | owner-local |
| MeshRoundingRepair | MeshRoundingRepairJointMove, MeshRoundingRepairThinSolids, MeshRoundingRepairPositionSearch (+29) | bit | Y | Y | Y | owner-local |
| MeshSheetExtension | MeshSheetExtensionDiagnosis, MeshSheetExtensionInvariance | bit | Y | Y | Y | none found |
| MeshTetrahedralization | TetMeshSizeControl, TetBoundaryFollowsSize, TetMeshLocalAlpha (+11) | bit | Y | Y | Y | none found |
| MeshTopology | QuadCreasePreservation, MeshFidelityMetrics | bit | Y | Y | Y | none found |
| MeshTopologySummary | MeshFidelityMetrics, AlphaWrapQualityPass, TpmsLatticeTwoLevel (+1) | bit | Y | Y | Y | none found |
| MeshWallThickness | OrientedCopyNesting, Invariance | bit | Y | Y | Y | PR #1821 open |
| MeshWindingNumberBoolean | WindingBooleanScale, OrientedCopyNesting, InvalidInputGuard (+2) | bit | Y | Y | Y | none found |
| MeshWindingNumberSolidify | WindingContouringCertificate, OrientedCopyNesting, InvalidInputGuard (+6) | bit | Y | Y | Y | none found |
| MinimalHoleFill | MeshRepairIssueCases | bit | Y | Y | Y | none found |
| PassageWrap | PassageWrap | bit | Y | Y | Y | none found |
| PointCloudNormals | PointCloudNormals | bit | Y | Y | Y | none found |
| PointCloudSurface | PointCloudSurface | bit | Y | Y | Y | none found |
| PolyMeshMetrics | QuadRemesher, PureQuad, QuadSizeAdaptation (+4) | bit | Y | Y | Y | none found |
| PolyhedralGeodesicDistance | PolyhedralGeodesicDistance, PolyhedralGeodesicPath | bit | Y | Y | Y | none found |
| PositionField | QuadRemesher, QuadSizeAdaptation, QuadCreasePreservation (+1) | bit | Y | Y | Y | none found |
| QuadRemesher | QuadRemesher, QuadRemesherCrossing, QuadRemesherClosedOutput (+6) | bit | Y | Y | Y | none found |
| RemeshCertificate | RemesherBand, RemeshCurvatureSizing | bit | Y | Y | Y | none found |
| RemeshQualityPass | RemeshQualityPass | bit | Y | Y | Y | none found |
| RemeshSizing | RemeshSizing, RemeshCurvatureSizing | bit | Y | Y | Y | none found |
| RemoveDuplicateTriangles | ScaleRelativeToleranceEffective, ScaleRelativeTolerance | bit | Y | Y | Y | none found |
| RemoveOccludedTriangles | ScaleRelativeTolerance | bit | Y | Y | Y | none found |
| SmoothedHoleFill | SmoothedHoleFillFold | bit | Y | Y | Y | none found |
| SolidBooleanPipeline | SolidBooleanPipelineVerification, SolidBooleanPipeline, SolidBooleanPipelineGridStep (+25) | bit | Y | Y | Y | owner-local; #1805 (InputGrid rotated; owner-local) |
| TerrainCellVolumes | TerrainCellVolumes | bit | Y | Y | Y | none found |
| TerrainDualContouring | InvalidInputGuard | bit | Y | Y | Y | none found |
| TerrainGreedyTIN | TerrainGreedyTIN | bit | Y | Y | Y | none found |
| TerrainGridTin | TerrainGridTin | bit | Y | Y | Y | none found |
| TerrainOffset | InvalidInputGuard | bit | Y | Y | Y | #1828 (absolute bisection stop, not 2^k-invariant) |
| TerrainSlopeDesign | TerrainSlopeDesignInvariance, TerrainSlopeRamp, TerrainSlopeFanBound (+22) | bit | Y | Y | Y | none found |
| TerrainVolumeDifference | TerrainInputRange, TerrainCellVolumes | bit | Y | Y | Y | none found |
| TetMeshQuality | TetMeshingStage2, TetMeshingStage0, TetMeshExport (+4) | bit | Y | Y | Y | none found |
| TriangleQualityStatistics | MeshFidelityMetrics | bit | Y | Y | Y | none found |
| VectorHeatMethod | GeodesicsIssueCases, CholeskyDefaultOrdering | bit | Y | Y | Y | none found |
| WindingNumberOctree | WindingGridRepresentability | bit | Y | Y | Y | none found |

### Mesh core and remeshing (`mesh/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| DSubmesh3 | - | - | - | - | - | no frame test |
| EdgeLoop | - | - | - | - | - | no frame test |
| EdgeSpan | AutoHoleFillPlanarSpans | frame | Y | Y | Y | no bit-for-bit 2^k check |
| FaceGroupUtil | - | - | - | - | - | no frame test |
| MeshConstraintUtil | PinSharpVertices, RemesherQuality, RemesherBand (+1) | bit | Y | Y | Y | none found |
| MeshEditor | MeshPostRepairCleanup, MeshFidelityMetrics, MeshRobustRepair (+19) | bit | Y | Y | Y | none found |
| MeshIndexUtil | - | - | - | - | - | no frame test |
| MeshIterators | MeshBoundaryLoops | frame | Y | Y | Y | no bit-for-bit 2^k check |
| MeshMeasurements | MeshRobustRepairLostArea, ExactMeshBooleanNaryCull | bit | Y | Y | Y | none found |
| MeshNormals | MeshNormalsScale | bit | Y | Y | Y | none found |
| MeshRefinerBase | - | - | - | - | - | no frame test |
| MeshTransforms | MeshRoundingRepair, MeshDeviation, MeshFidelityMetrics (+19) | bit | Y | Y | Y | none found |
| MeshUtil | - | - | - | - | - | no frame test |
| MeshWeights | - | - | - | - | - | no frame test |
| RegionRemesher | RemesherIssueCases | bit | Y | Y | Y | none found |
| Remesher | RemesherInversionGuard, RemesherPreventNormalFlips, RemesherIssueCases (+14) | bit | Y | Y | Y | none found |
| SimpleQuadMesh | - | - | - | - | - | no frame test |

### Mesh generators (`mesh_generators/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| ContourLoft | ContourLoft, ContourLoftStack, ContourLoftStackHoles (+1) | bit | Y | Y | Y | none found |
| ContourLoftStack | ContourLoftStack, ContourLoftStackHoles, ContourLoftStackLedge | bit | Y | Y | Y | none found |
| TpmsLattice | TpmsLattice, TpmsLatticeTwoLevel, TpmsLatticeWorldFrame (+10) | bit | Y | Y | Y | none found |
| TriangulatedPolygonGenerator | - | - | - | - | - | no frame test |

### Spatial structures (`spatial/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| MeshBatchQueries | MeshBatchQueries | bit | Y | Y | Y | none found |
| MeshScalarSamplingGrid | SpatialFixes, SamplingGridPrecision | bit | Y | Y | Y | none found |
| MeshSignedDistanceGrid | SamplingGridPrecision, SpatialQueryIssueCases, SpatialFixes | bit | Y | Y | Y | none found |
| MeshSweepCollision | MeshSweepCollision | bit | Y | Y | Y | none found |
| MeshWindingNumberGrid | MeshWindingNumberGridNarrowBand, ExactWindingNumber, SpatialFixes (+2) | bit | Y | Y | Y | none found |
| TriangleQuadtree2d | Quadtree2dAcceptance, QuadtreeQueryOptimization, QuadtreeAdapter | bit | Y | Y | Y | none found |

### Queries (`queries/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| IntersectionUtil | QueryThresholdScale, ExactRayTriangleDirection | bit | Y | Y | Y | none found |
| MeshQueries | Frame3dQuery, TriangleDistanceScale, SpatialQueryIssueCases | bit | Y | Y | Y | none found |
| MeshValidation | - | - | - | - | - | no frame test |
| RayIntersection | - | - | - | - | - | no frame test |

### Intersections (`intersection/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| ContinuousCollision | ContinuousCollision | bit | Y | Y | Y | none found |
| ExactTriangleIntersection | ExactTriangleIntersectionDegenerateNeighbour, ExactTriangleIntersectionSliver, TriangleTriangleFilter (+11) | bit | Y | Y | Y | none found |
| IntrLine2Line2 | IntrExact2dDecision | bit | Y | Y | Y | none found |
| IntrLine2Segment2 | IntrExact2dDecision | bit | Y | Y | Y | none found |
| IntrLine2Triangle2 | IntrExact2dDecision | bit | Y | Y | Y | none found |
| IntrLine3AxisAlignedBox3 | IntrBox3Exact | bit | Y | Y | Y | none found |
| IntrLine3Box3 | IntrBox3Exact | bit | Y | Y | Y | none found |
| IntrRay3AxisAlignedBox3 | IntrBox3Exact | bit | Y | Y | Y | none found |
| IntrRay3Box3 | IntrBox3Exact | bit | Y | Y | Y | none found |
| IntrRay3Triangle3 | ExactRayTriangleDirection, RayQueryWatertight, RayQueryScale (+1) | bit | Y | Y | Y | none found |
| IntrSegment2Segment2 | IntrExact2dDecision | bit | Y | Y | Y | none found |
| IntrSegment2Triangle2 | IntrExact2dDecision | bit | Y | Y | Y | none found |
| IntrSegment3Box3 | IntrBox3Exact | bit | Y | Y | Y | none found |
| IntrTriangle2Triangle2 | - | - | - | - | - | no frame test |
| IntrTriangle3Triangle3 | IntrTriangle3Triangle3ExactDecision, IntrTriangle3Triangle3Coplanar, CoplanarTriangleDifferential | bit | Y | Y | Y | none found |

### Distances (`distance/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| DistLine2Line2 | - | - | - | - | - | no frame test |
| DistLine2Segment2 | - | - | - | - | - | no frame test |
| DistLine3Ray3 | - | - | - | - | - | no frame test |
| DistLine3Segment3 | - | - | - | - | - | no frame test |
| DistLine3Triangle3 | - | - | - | - | - | no frame test |
| DistPoint2Box2 | - | - | - | - | - | no frame test |
| DistPoint2Circle2 | - | - | - | - | - | no frame test; #1823 |
| DistPoint3Circle3 | - | - | - | - | - | no frame test; #1823 |
| DistPoint3Cylinder3 | - | - | - | - | - | no frame test |
| DistPoint3Triangle3 | TriangleDistanceScale, IntrTriangle3Triangle3ExactDecision | bit | Y | Y | Y | none found |
| DistRay3Ray3 | - | - | - | - | - | no frame test |
| DistRay3Segment3 | - | - | - | - | - | no frame test |
| DistSegment2Segment2 | - | - | - | - | - | no frame test |
| DistSegment3Triangle3 | - | - | - | - | - | no frame test |
| DistTriangle3Triangle3 | QueryThresholdScale | bit | Y | Y | Y | none found |
| Distance | PolyhedralGeodesicDistance, ExactMeshGeodesicDistance, HausdorffDistance (+35) | bit | Y | Y | Y | none found |

### 2D computational geometry (`comp_geom/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| ConstrainedDelaunayMesh2 | ConstrainedDelaunayMesh2, ConstrainedDelaunayMesh2Bundle, ConstrainedDelaunayMesh2Overlap (+6) | bit | Y | Y | Y | none found |
| Delaunay3 | Delaunay3RoundInsert, Delaunay3RefinementSupport, ExactBisectorSoS (+1) | bit | Y | Y | Y | none found |
| DelaunayMesh2 | ConstrainedDelaunayMesh2Overlap, ConstrainedDelaunayMesh2, ConstrainedDelaunayMesh2Bundle (+1) | bit | Y | Y | Y | none found |
| QualityMesh2 | QualityMesh2RefineAgain, QualityMesh2SteinerPostProcess, QualityMesh2GridRerouteSweep (+34) | bit | Y | Y | Y | none found |

### Curves and 2D graphs (`curve/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| BSplineBasis | - | - | - | - | - | no frame test |
| CurveSampler2 | - | - | - | - | - | no frame test |
| CurveUtils | - | - | - | - | - | no frame test |
| CurveUtils2 | - | - | - | - | - | no frame test |
| DGraph2Util | - | - | - | - | - | no frame test |
| DGraph3Util | - | - | - | - | - | no frame test |
| PolySimplification2 | - | - | - | - | - | no frame test |
| PolygonFont2d | - | - | - | - | - | no frame test |

### Parameterization (`parameterization/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| ARAPParameterization | Parameterization | bit | Y | Y | Y | none found |
| BoundaryFirstFlattening | Parameterization, ParameterizationIssueCases | bit | Y | Y | Y | none found |
| ConeFlattening | - | - | - | - | - | no frame test |
| FoldoverFreeParameterization | FoldoverFree | bit | Y | Y | Y | none found |
| LSCMParameterization | Parameterization, ParameterizationIssueCases | bit | Y | Y | Y | none found |
| MeshChartSegmentation | - | - | - | - | - | no frame test |
| MeshDiscCut | - | - | - | - | - | no frame test |
| SLIMParameterization | Parameterization | bit | Y | Y | Y | none found |
| SpectralConformalParameterization | SpectralConformalParameterization | bit | Y | Y | Y | none found |
| UVAtlasGenerator | ParameterizationIssueCases | bit | Y | Y | Y | none found |
| UVOverlap | Parameterization, ParameterizationIssueCases, FoldoverFree | bit | Y | Y | Y | none found |
| UVPacker | Parameterization | bit | Y | Y | Y | none found |

### Mesh selection (`mesh_selection/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| MeshBoundaryLoops | MeshBoundaryLoops, MeshRepairIssueCases, SmoothedHoleFillFold (+2) | bit | Y | Y | Y | none found |
| MeshConnectedComponents | MeshRoundingRepairThinSolids | bit | Y | Y | Y | none found |
| MeshRegionBoundaryLoops | - | - | - | - | - | no frame test |

### Fitting (`approximation/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| PrimitiveFit3 | - | - | - | - | - | no frame test; PR #1822 open |
| QuadraticFit2 | - | - | - | - | - | no frame test |

### Containment (`containment/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| TilingUtil | - | - | - | - | - | no frame test |

### I/O (`io/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| GLTFReader | - | - | - | - | - | no frame test; #1827 (normals unrotated at node scale <= 2e-3) |
| HeightGrid | HeightGrid, TerrainGridTin | bit | Y | Y | Y | none found |
| HeightGridReader | HeightGrid | bit | Y | Y | Y | none found |
| HeightGridWriter | HeightGrid | bit | Y | Y | Y | none found |
| MeshIOUtil | - | - | - | - | - | no frame test |
| SVGWriter | - | - | - | - | - | no frame test |
| ThreeMFReader | ThreeMFFormat | bit | Y | Y | Y | none found |
| gSerialization | SerializationRoundTrip | bit | Y | Y | Y | none found |

### Math (`math/`)

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| AxisAlignedBox2f | - | - | - | - | - | no frame test |
| AxisAlignedBox3d | IntrBox3Exact, VolumeSampleCells, TpmsLattice (+33) | bit | Y | Y | Y | none found |
| AxisAlignedBox3f | - | - | - | - | - | no frame test |
| BoundsUtil | - | - | - | - | - | no frame test |
| ExactPoint3 | ExactPoint3ToDoubleRounding, BooleanCertificate, GeneratedPredicatesIndirect (+30) | bit | Y | Y | Y | owner-local |
| ExactPredicates | ExactPredicates, ExactPredicates.UnderflowTerm, ExactVolumeSign (+20) | bit | Y | Y | Y | owner-local |
| Frame3d | Frame3dQuery | bit | Y | Y | Y | none found |
| Frame3f | Frame3dQuery, ScalePrecision, SerializationRoundTrip (+2) | bit | Y | Y | Y | none found |
| IndexUtil | MeshCurvature | bit | Y | Y | Y | none found |
| Integrate1d | - | - | - | - | - | no frame test |
| Interval1d | - | - | - | - | - | no frame test |
| MathUtil | ScalePrecision, RemeshQualityPass, CertifiedPatchBound (+16) | bit | Y | Y | Y | none found |
| Matrix3d | ExactMeshImprint, ContouringTopologyCertificate, ArapMeshDeformer (+11) | bit | Y | Y | Y | none found |
| Matrix3f | - | - | - | - | - | no frame test |
| MatrixUtil | - | - | - | - | - | no frame test |
| Quaterniond | MeshRoundingRepairThinSolids, TriangleTriangleFilter, SolidBooleanPipelineVerification | bit | Y | Y | Y | none found |
| Quaternionf | SerializationRoundTrip | bit | Y | Y | Y | none found |
| QueryTuple2d | - | - | - | - | - | no frame test |
| Vector2d | IntrExact2dDecision, RingInterior2, ScalePrecision (+98) | bit | Y | Y | Y | none found |
| Vector2f | MeshAttributeTransfer, Parameterization, SerializationRoundTrip (+1) | bit | Y | Y | Y | none found |
| Vector3d | CertifiedTriangleBounds, IntrBox3Exact, ExactWindingOnSurface (+381) | bit | Y | Y | Y | none found |
| Vector3f | SpatialFixes, MeshAttributeTransfer, ScalePrecision (+5) | bit | Y | Y | Y | none found |
| Vector3i | ContouringCertificateBlock, SpatialFixes, ContouringTopologyCertificate (+11) | bit | Y | Y | Y | none found |
| Vector4d | - | - | - | - | - | no frame test |
| Vector4f | - | - | - | - | - | no frame test |

### Add-ons

| Operation | Frame tests (files, best first) | 2^k | rot | UTM | non-2^k | Gap / note |
|---|---|---|---|---|---|---|
| Clipper2Polygons | Clipper2Robustness, Clipper2Precision, Clipper2OffsetState (+1) | bit | Y | Y | Y | none found |

## 3. The biggest gaps, in the proposed order for the tests

1. **Repair and attribute helpers with frame tests but no bit-for-bit 2^k check**: `AutoHoleFill`, `MeshPostRepairCleanup`, `MeshAttributeTransfer`, `MeshOps`, `EdgeSpan`, `MeshIterators`. Cheap (the harness exists), and the 2^k check is the one that finds absolute constants.
2. **Parameterization helpers without a frame test**: `MeshLocalParam` (float weights `1 / (d^2 + 1e-8)`, section 4), `MeshDiscCut`, `MeshChartSegmentation`, `ConeFlattening`; plus `MeshRepairOrientation`, `MeshLoopClosure`, `MeshInsertUVPolyCurve` (only in a sweep).
3. **Curves and 2D graphs** (`curve/`, 8 of 8 rows without a frame test: `CurveUtils2`, `CurveSampler2`, `DGraph2Util`, `PolySimplification2`, `BSplineBasis`, ...; `BiArcFit2`, `GraphSplitter2d`): absolute `Epsilon` / `ZeroTolerance` in section 4. Use `All2D()`.
4. **I/O with positions** (`GLTFReader` #1827, `STLReader` #1803, the writers): a node-scale / UTM round trip per format. glTF stores float32 positions by definition; check that the writer documents it.
5. **Distance classes** (13 of 16 without a frame test; `DistPoint3Circle3` / `DistPoint2Circle2` = #1823). Most compare unit-direction products, so the risk is low; one table-driven test over the classes covers them.

Owner-local rows with a gap (no test added without the coordinator's OK): `SolidBooleanPipeline` (#1805), `ExactMeshBoolean` (#1804). Known: `MeshOffset` #1802 (another worker).

## 4. Absolute tolerances that do not scale

Method: grep of `1e-5 .. 1e-15`, `MathUtil.Epsilon`, `Epsilonf`, `ZeroTolerance`, `ZeroTolerancef`, `double.Epsilon` in the library
(command in section 6): 849 lines, 539 code lines outside the exact files (`math/Exact*`, `math/AdaptivePredicates.cs`; their bounds are covered by
[exact-bound-inventory.md](exact-bound-inventory.md)), `mesh_ops/ExactMesh*` and `spatial/ExactWinding*`. By a text heuristic
about 144 are scaled by an extent in the same expression (`1e-12 * diag * diag`), 67 are declared settings or constants (most
`Relative*` or applied to a scaled quantity), and the rest are comparisons of unit vectors, angles, cosines, parameters,
weights, `Normalize` / `IsNormalized` and `double.Epsilon` as a smallest-positive guard: **dimensionless, counted only** (they
cannot be hit by a scale or a translation). The dimensional ones were read one by one; the table lists those that can matter, ranked by
the realistic failure path. "Probed" means a procedural repro was run on master.

| # | file:line | constant | what it compares | UTM (~6e6)? | scale 1e-3 / 1e3? | verdict |
|---|---|---|---|---|---|---|
| 1 | io/GLTFReader.cs:536 | `ZeroTolerance` | determinant of the node's linear part (scale^3) | no | node scale <= 2.15e-3 (mm to m): normals unrotated | **defect, probed, #1827** |
| 2 | mesh_ops/TerrainOffset.cs:127 | `1e-6 * (1 + d)` | z bisection interval (length) | no | 4e-4 of the size at 1e-3; 2^-10 differs from 1 | **defect, probed, #1828** |
| 3 | approximation/BiArcFit2.cs:177,179 | `ZeroTolerance` | squared distance of an arc end to its point (length^2) | rounding only | scale <= 1e-4: the arc is never reversed | not probed; no frame test |
| 4 | mesh_ops/MeshLocalParam.cs:240 | `ZeroTolerancef` | float squared neighbour distance in the weight | no | scale <= 1e-4: weights biased | not probed; no frame test |
| 5 | comp_geom/GraphSplitter2d.cs:25,93 | `Epsilonf` (1.2e-7), `Epsilon` | on-vertex tolerance (length), squared length | 1.2e-7 is below the UTM float ulp but above the double one | scale <= 1e-6 merges vertices | not probed; no frame test |
| 6 | curve/PlanarComplex.cs:306,362 | `ZeroTolerance` | loop-closing distance (length) | below the noise at 6e6 for rounded input | scale <= 1e-6 closes everything | covered by #620 probes (All()); low |
| 7 | io/STLReader.cs:61,364 | `ZeroTolerancef` | weld and crack tolerance (length) | float file: coordinates already rounded | fine at 1e-3 | low; see #1803 for the parse |
| 8 | math/Segment2.cs:174 / :372 | `1e-13` / `1e-7` | squared length of a segment (double / float) | no | double: length < 3e-7, float: length < 3e-4 is treated as a point (distance error up to the length) | low; float variant matters for a float mesh at small scale |
| 9 | intersection/IntrTriangle3Triangle3.cs:538 | `ZeroTolerance` | signed vertex-plane distance (length), the classic `Test` | rounding noise (1e-9) is below it | scale <= 1e-6 absorbs the pierce depth | probed at 1e-7 with a pierce of 0.4 percent: still correct; low |
| 10 | intersection/IntrLine2Triangle2.cs:169,174; IntrLine3Box3.cs:119,131; IntrLine3AxisAlignedBox3.cs:117,129 | `ZeroTolerance` | length along a unit direction | no | scale <= 1e-6 | low |
| 11 | curve/DGraph2Util.cs:141..253, PolySimplification2.cs:143..213 | `Epsilon` (2.2e-16) | endpoint distance (length) | equal to exact compare | exact compare | harmless: coincident points stay coincident under one transform |
| 12 | distance/DistPoint3Circle3.cs:59, DistPoint2Circle2.cs:58, curve/Arc2.cs:122,195,217 | `Epsilon` | distance to the circle centre | no | a small circle (see #1823) | known, #1823 |
| 13 | mesh/MeshWeights.cs:131 | `ZeroTolerance` | neighbour distance (length) | no | scale <= 1e-8 | negligible (the cotan test at :45 normalizes first: fine) |
| 14 | mesh_ops/TerrainVolumeDifference.cs:87 | `1e-10 * Max(1, MaxDim)` | zero height (length), floor 1e-10 | no | 1e-7 of the size at 1e-3 | low |
| 15 | mesh_ops/VolumeSampleCells.cs:229,230 | `1e-9` | ray parameter of a box clip (length for a unit direction) | no | widening only (conservative) | harmless |

Seen and fine (not dimensional or already scaled; kept here so the next reader does not redo them): `QualityMesh2.cs:1350` (the input is
scaled by a power of two first), `MeshWeights.cs:45,55` (vectors normalized), `MeshPlaneCut`, `MeshInsertUVPolyCurve`,
`MeshAutoRepair`, `MergeCoincidentEdges`, `RemoveDuplicateTriangles`, `RemoveOccludedTriangles` (absolute value only if the user sets it; the default is
relative through `MeshScaleTolerance`), `RemesherPro.cs:124`, `Reducer.cs:76` (relative to trace(A)), `MeshFidelityMetrics.cs:77,93` (times `size`),
`MeshDeviation.cs:453`, `TriangleQualityStatistics.cs:89`, `MeshWallThickness.cs:394-397`, `TerrainGridTin.cs:256` (cell units),
`TerrainSlopeDesign` (`SlopeMargin` is a slope), the `1e-9 * x` families of the terrain code (times a length of the input).

Ranking by a realistic failure path: 1 and 2 are confirmed on master. 3-5 are plausible for small-scale input and untested. The rest
need a scale below 1e-5 and are listed for completeness. The owner-local files (`SolidBooleanPipeline`, `MeshRobustRepair`, `MeshRoundingRepair`,
`MeshAlphaWrap`, `AlphaWrap*`: 39 code hits, mostly `1e-12 * diag * diag`, `1e-9 * alpha`, relative) were not ranked; the known case of the class is #1805.

## 5. Issues from this task

- #1827 GLTFReader: normals of a node with a small uniform scale are not rotated (probed).
- #1828 TerrainOffset: absolute bisection stop makes the result scale dependent (probed; a scratch change of the constant removed the difference).
- Known, not filed again: #1802 (MeshOffset at UTM), #1803 (ASCII STL as float), #1804, #1805 (InputGrid rotated), #1823 (small circle).

## 6. Reproduction

```
grep -rnE "(1e-(5|6|7|8|9|10|11|12|13|14|15)|MathUtil\.(Epsilon|ZeroTolerance|ZeroTolerancef|Epsilonf)|double\.Epsilon)" --include=*.cs \
  approximation comp_geom containment core curve distance implicit intersection io math mesh mesh_generators mesh_ops mesh_selection \
  parameterization queries shapes3 solvers spatial addons
grep -rlE "Similarity\.(All|All2D|Names|Names2D|NamesExceptExtremeFrame|Utm|Rotated|Pow2)" tests --include=*.cs     # the frame tests (475 files)
```

The matrix script (about 60 lines of Python over those greps and the class names) is not committed; rerun it from the rules in section 1 when the
matrix is updated. The probes of #1827 and #1828 are small console programs against `geometry3Sharp_netstandard.csproj`; their code is in the issues.

## 7. Status of the tests (step 2, 2026-11-29)

The matrix in section 2 is the scan before these PRs; the classes below are covered by the PR named (a PR that is not merged yet is draft or in review).
One PR per area, each from master; a test that failed because the library is wrong in some frame is not in its PR but has an issue.

| Area | PR | Classes | Not in the PR (issue) |
|---|---|---|---|
| 1 repair and attribute helpers | #1838 | AutoHoleFill, MeshPostRepairCleanup, EdgeSpan.IsSameSpan, MeshAttributeTransfer corner UVs | none; MeshOps is empty, MeshIterators is topological |
| 2 parameterization and orientation | #1845 | MeshDiscCut, MeshChartSegmentation, ConeFlattening, MeshRepairOrientation, MeshLoopClosure, MeshInsertUVPolyCurve | MeshLocalParam (#1841) |
| 3 curves and 2D graphs | #1848 | PolySimplification2, CurveUtils2, CurveSampler2, BiArcFit2, GraphSplitter2d, DGraph2Util | GraphSplitter2d near-vertex line (#1847) |
| 4 distance | #1849 | 8 3D and 5 2D distance classes (table-driven) | none (#1823 as is) |
| 5 I/O | #1852 | OBJ, PLY, 3MF, g3mesh round trips (bit for bit), glTF / GLB (float32, within 1e-7 of the size) | STL (#1811), OFF and the other writers (#1826), GLTFReader (#1846 for #1827) |
| 6 rows without evidence | #1856 | IntrTriangle2Triangle2, TriangulatedPolygonGenerator, RayIntersection, DSubmesh3, LaplacianMeshSmoother | ClothSimulationFilter (#1854); MeshValidation is topological |

Defects found by this task (all with a small procedural repro in the issue): #1827 GLTFReader normals at a small node scale, #1828 TerrainOffset absolute bisection stop,
#1841 MeshLocalParam weight, #1847 GraphSplitter2d OnVertexTol, #1854 ClothSimulationFilter gravity step and convergence threshold.

Observations that are not defects, for the next reader: `PolySimplification2` documents its three thresholds in model units (default mm), so its result with the
defaults depends on the scale by contract; `MeshChartSegmentation` changes its chart count by one under rounding-level changes (a farthest-point / Lloyd iteration);
`LaplacianMeshSmoother` (conjugate gradient) differs by the solver tolerance (3e-4 of the size) when rotated; `MeshLoopClosure` takes a float `Frame3f`, so a plane
origin at UTM with a decimal scale is rounded by up to 0.3 units.

What is still open: the owner-local rows (`SolidBooleanPipeline` #1805, `ExactMeshBoolean` #1804, `MeshAlphaWrap`, `MeshRobustRepair`), the remaining dimensional constants of
section 4 (rows 3-5: `BiArcFit2.Epsilon`, `GraphSplitter2d` is now #1847, `PlanarComplex` loop tolerances), and a refresh of the matrix by the section 6 procedure after these PRs merge.
