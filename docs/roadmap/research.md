# Research, Phase 5 candidates and later

Part of the [roadmap](../ROADMAP.md).

- **Scope:** items that are not scheduled: the "Later" list, the Phase 5 candidates from recent research, the open
  research questions, and the SMT pilot.
- **Status (2026-11-17):** Phase 5 #1 (paths, loops, Bézier curves #540) and #7 (#374) done, #5 stopped (#331), the
  affine heat method stopped at its gate (#371). Merged: batch queries stage 2 (#448; callers profiled and closed, #678),
  intersection-free dual contouring options A and B (#552, #572), point clouds step C1 (#580), the D1 drift rule (#513);
  since 2026-11-12: TPMS lattices with follow-ups (#750, #833, #835, #838, #860, CLI #879), CCD stages 1 and 2 (#778,
  #793, follow-ups #845, #857, #872), tet meshing stages 1 and 2 (#775, #821) with the fTetWild comparison (#885),
  `ContourLoft` stage 1 (#741), the contouring topology study and certificate stage 1 (#749, #779), mesh offset A1
  (#799), the sharp-feature pass K (#736, opt-in), determinism proof stage 0 (#776, #786, #810, #871); since
  2026-11-15: ARAP and biharmonic deformation (#896, #897, 2026-11-16; issue #886 closed), the metamorphic relations A1 and
  P1 (#988, 2026-11-16), contouring certificate stage 3 (#944, closed 2026-11-17), `CoreMath.Acos` / `Tan` (#1060) and
  their use in `TerrainSlopeDesign` (#1066, 2026-11-17). Issue #887 (screened Poisson, item 6) is closed as not planned
  (owner 2026-11-15).
- **Related:** [research/CROSS_FIELD_GEOMETRY.md](../research/CROSS_FIELD_GEOMETRY.md),
  [design/RESEARCH_GATES_2026_11_03.md](../design/RESEARCH_GATES_2026_11_03.md),
  [design/INSIDE_OUTSIDE_OPEN_INPUTS.md](../design/INSIDE_OUTSIDE_OPEN_INPUTS.md),
  [design/AFFINE_LOGMAP_GATE.md](../design/AFFINE_LOGMAP_GATE.md); sources in [sources-surveys.md](sources-surveys.md).

### Open

- **Depth over breadth (owner 2026-11-10):** no new topic unless it has a synergy with an existing feature (it
  builds on it or makes it robust, faster or complete); rounding off the existing features comes first. Applied to the
  list below: item 4 (intersection-free DC: option A, then B, owner 2026-11-10) and item 1's caller switches go on;
  item 8 (geodesic Bezier, #540) is finished since it extends the geodesic paths; item 5 (TPMS) waits until DC is done;
  item 9 (`ContourLoft`) stage 1 merged (#741); items 2 (collision detection) and 7
  (deformation) moved to Later (item 2 was since built, #793; item 7 was built, #896 / #897); item 6 (point clouds) is back in front (owner 2026-11-10: the most requested upstream
  feature, issues #65, #141, #96, #164 of gradientspace/geometry3Sharp; it builds on the alpha wrap), stage 1 (prior art,
  upper bound, design note) started, then built up to step C1 (#580, see item 6); item 3 (tet meshing) waits until the alpha wrap has sharp features.
  Must-win hard problems: see the corrected list at the head of "Hard open problems" below (9, 3 with 1, 11).
- **Priority by return on investment (owner 2026-11-08; after the 2.0 milestones, next to the CLI / MCP update;
  each item starts with an upper bound / prior-art check, Sonnet with review; design commands for the CLI / MCP
  alongside):**
  1. Batch ray / point queries (`IntersectBatch`, `IsInsideBatch`; owner idea 2026-11-02), M. Stage 1 done
     (2026-11-08, branch claude/batch-queries-stage1, docs/design/BATCH_QUERIES.md): batching over the existing
     `DMeshAABBTree3` gives 2.2-5.2x (rays) / 3.6-5.3x (inside) on 4 cores, bit-identical to the single calls; an own
     BVH at most ~1.3x more, SIMD 1.05-1.3x. Owner 2026-11-08: stage 2 = that batching only (new file
     `spatial/MeshBatchQueries.cs`), nearest + any-hit in the first PR, plus a batched nearest-point / distance query (`NearestPointBatch`, same
     pattern, bit-identical); after the boolean queue and Lévy phase 2. Internal callers are switched only where the
     spatial-structure profile shows serial loops over single queries that pay (repair volume check, MaxDeviation /
     IsWithin, fidelity metrics, deviation maps).
     Status 2026-11-09: stage 2 merged (#448, fb114adf): `MeshBatchQueries.IntersectBatch` / `AnyHitBatch` /
     `IsInsideBatch` (crossings or winding number) / `NearestPointBatch`, bit-identical to the single calls (48 tests;
     benchmark README: sorted + parallel 3-5.7x on 4 cores, serial sorted 0.9-1.6x). Hand-over for the caller switches
     (a new session after Lévy phase 2; owner 2026-11-12: queued as a Sonnet session after the dirty-side provenance
     session):
     - Profile run 2026-11-12 (#678, merged 2026-11-12, 7b128048; docs/design/BATCH_QUERIES.md section 7): every listed caller already runs its queries in
       parallel (`gParallel`), so a switch adds only the sort (0.9-1.4x on the query part for random input, a loss on the
       callers' coherent order: MeshDeviation 3-12 % slower); no caller reaches the 10 % rule, nothing is switched. The
       only serial query loop is `TerrainSafety`'s source mapping (below 10 % of a terrain case; not switched).
       Item 1 is closed unless a new serial caller appears.
     - (Earlier hand-over text:) Which loops pay is decided by the spatial profile, which this session did not run. Library files that call the
       single queries (grep, not profiled): `MeshFidelityMetrics`, `MeshDeviation` (MaxDeviation / IsWithin),
       `WindingContouring`, `WindingNumberOctree`, `RemoveOccludedTriangles`, `MeshSignedDistanceGrid`,
       `TerrainSafety`, `TerrainOffset`, `AlphaWrapQualityPass`, `MeshRepairOrientation` (the ray time of the repair, 6-7 % of its CPU
       time in the Q2/Q3 measurement) and `MeshRepairMetrics`. Switch a caller only for a serial loop over many independent
       queries; a loop that already runs in parallel gains nothing (the batch is parallel itself), and a batch of fewer than
       about 1000 queries is not sorted.
     - Results do not depend on order, options or threads, so a switch keeps a caller's output bit for bit. One caveat:
       `FindNearestTriangle` picks among equidistant triangles (a point on a vertex or an edge) by traversal order, which
       is not 2^k-scale invariant; the batch inherits that, so a caller must not rely on which one.
     - Not done, by owner decision or dependency: `Span` overloads (owner, later: `ReadOnlySpan<Ray3d>` / `Span<RayHit>`
       under `#if NET`; the core uses closures in the parallel part, which cannot capture a span, so it needs an array or
       pointer core or a copy), the early-out any-hit (needs `DMeshAABBTree3` internals: after the Lévy phase-2 change to
       its cache), all-hits (`FindAllHitTriangles`), `MaxDegreeOfParallelism` (`gParallel.ForRange` has none), the CLI /
       MCP commands `raycast` and `inside` (shape in docs/design/BATCH_QUERIES.md section 5; with the CLI / MCP update).
  2. Continuous collision detection (Tight-Inclusion, Wang et al. 2021, MIT, Phase 5 #8), M: conservative and
     provably correct; Unity, robotics, simulation; nothing comparable in .NET.
     Owner 2026-11-08: after the 2.0 milestones; no internal caller (our pipelines check end states exactly), value
     is for users; stage 1 (licence, prior art, API, plan for the floating-point bounds, which need a bound review)
     first, then 2-3 days with an Opus-level review of the bounds.
     Stage 1 note (#778, merged 2026-11-13): [design/CCD.md](../design/CCD.md) (Tight-Inclusion MIT,
     implemented from the paper; one hand-derived filter bound for review; probe 3-8 µs per random candidate pair).
     Stage 2 merged (#793, 2026-11-13): `ContinuousCollision` and `MeshSweepCollision`, with the bound review fixes.
     Follow-ups merged: nearly parallel edges (#845), a parallel fused broad and narrow phase (#857), sub-steps in the
     broad phase (#872, 2026-11-14). #866 / #940 (the 1M-triangle ToI frame against the 20 s rule): closed 2026-11-16 as a documented limit (owner),
     serial 23.5-24.9 s and parallel 8.8-10.4 s after #945 and #977.
  3. Tetrahedral meshing as an Alpha Wrap follow-up (owner 2026-11-08; after Alpha Wrap 2.0), L: "any input ->
     alpha wrap -> FEM-quality tet mesh". `MeshAlphaWrap` already refines and carves a `Delaunay3` with exact
     predicates; the wrap is a closed, manifold, self-intersection-free surface, which makes a constrained Delaunay
     tetrahedrization much easier than for raw input (fTetWild's problem). Missing: a tetrahedrization bound to a given
     clean surface, 3D Delaunay refinement with a radius-edge bound, sliver removal / exudation. It reuses the Meshing2D
     work: the Delaunay-refinement theory (Ruppert, Shewchuk, Cheng-Dey-Shewchuk 2012, which covers 3D), the
     small-angle handling (in 3D: small dihedral angles, protecting balls), exact-authoritative coordinates with
     rounding to doubles, the independent exact oracle and golden / fuzz infrastructure, and the clean-room provenance
     process. Licences: TetGen AGPL, the CDT of Diazzi et al. GPL / LGPL, fTetWild MPL: paper only. Stage 1 on the large
     model (prior art, what `Delaunay3` lacks, an upper bound on reachable quality, a design note with the
     termination argument); Sonnet only for bounded parts.
     Design note 2026-11-09: [design/TET_MESHING.md](../design/TET_MESHING.md): recommended = wrap, then Delaunay
     refinement of its inside cells (they already are a conforming tet mesh); MVP stages 0+1 about 3 weeks, owner
     decisions in section 9; the boundary is the wrap surface, not the input.
     Targets (owner 2026-11-09), set against fTetWild's published Thingi10K results: 100 % valid tet meshes, minimum
     dihedral angle >= 10°, time in the same order of magnitude; option (a) (alpha wrap + Delaunay refinement, wrap
     surface as boundary), stage 0 running. Sharp features are the main gap for FEM on CAD parts: shared item with
     Alpha Wrap 3.0 (lever 6, dual contouring).
     Status 2026-11-09: stage 0 done (#487: inside cells exactly valid on 40/40 Thingi meshes, raw quality not FEM-ready,
     wrap surfaces on real meshes down to 12° dihedral).
     Status 2026-11-15: stage 1 (`MeshTetrahedralization`, Delaunay refinement of the wrap's inside, #775) and stage 2
     (`TetMeshImprover`, flips and smoothing with exact boundary vertex moves, #821) merged 2026-11-13; the fTetWild
     black-box comparison is TET_MESHING.md section 12 (#885, 2026-11-14). On the 40 meshes: ours stage 2 40 valid (our
     definition), 16 with every tet >= 10°, p01 >= 10° on all 40; fTetWild 33 valid, 34 with every tet >= 10°. The
     target (every tet >= 10° on 100 %) is not reached; see hard problem 5.
     Production quality (owner 2026-11-17): gap study and staged plan P1-P5 in TET_MESHING.md section 17 (surface fidelity
     first; at alpha = diagonal / 40 or / 80 every tet >= 10° on 40 of 40; stage P1 = finer default alpha + a runner sample,
     go / no-go fixed in 17.5; owner decisions 17.7).
     P1 done (17.8): 500-mesh runner sample; default alpha diagonal / 40 as a documented exception to the 17.5 rule (every tet
     >= 10° on 494 of 500, 461 at / 20; 1.3x the time); the 6 meshes left went to the lever #1072 (closed, rescue phase 17.11). P2, P3 (#1155) and P4(a) (#1180) are merged since.
  4. Intersection-free dual contouring (owner 2026-11-09: its own session, probably Opus; owner 2026-11-10: the next
     Phase 5 item, ahead of items 1-3, since it extends existing operations rather than a new topic), M: details in
     [Hard open problems](#hard-open-problems-candidates-for-a-stronger-model), item 13. Ranked here because it
     serves three items at once: sharp features for the alpha wrap and so tet meshing stage 1 (item 3; the later
     study of lever 6's variant B builds on it), TPMS / implicit inputs (item 5) and `WindingContouring` as a repair
     path. Starts with the prior-art check and a self-intersection count of today's `DualContouring` /
     `WindingContouring` on the lever 6 set (#498) as the upper bound.
     Status: options A and B merged (#552, 781729f5, and #572, 2909f3f8, both 2026-11-10); hard problem 13 is done.
     Candidate follow-up (owner 2026-11-10, not scheduled): a topology guarantee for the contouring (the result has the
     topology of the level set, not only no self-intersections), from certified isosurfacing papers such as Plantinga &
     Vegter 2004 (interval arithmetic) and Boissonnat & Oudot (Delaunay refinement; CGAL as paper only); it would make
     `WindingContouring` a certified repair path.
     Study done 2026-11-12 ([design/CONTOURING_TOPOLOGY.md](../design/CONTOURING_TOPOLOGY.md), measurement
     `benchmarks/ContouringTopology`, #749): today's topology is wrong for every feature below about 1.5 cells
     (implicit shapes, 1920 runs) and on 4 of 14 clean lever-6 meshes at one cell size at least (7 of 42 runs; 0 of
     18 on the procedural solids), without a signal; no published method covers winding-number fields.
     Decision (owner 2026-11-13): option A, implement now: stages 1-2, an exact topology certificate for clean closed
     meshes and refinement driven by it (its own session, tier L). Options B (interval implicits / TPMS) and C (broken
     inputs): attempt the proof first (docs only, in the #749 note); build them only once the proof is complete and
     independently reviewed. B and C run alongside and do not delay A.
     Proofs (2026-11-13, section 7 of the note, each independently reviewed): the isotopy proof for clean closed
     meshes (Theorems 1-3); B: Theorem 5 covers level sets that are not piecewise linear under interval tests (its
     citations of Brown 1960 / 1962 and Clarke 1983 are from memory, to be checked before SOURCES.md); C: only a
     partial statement is provable (inside the certified cells the result differs from the level set by a
     deformation that keeps every cell in place), given rigorous enclosures of the winding number that do not exist
     yet; no cell at a defect edge can be certified.
     Stage 1 (#779, merged 2026-11-13): `MeshWindingNumberSolidify.ComputeTopologyCertificate` (adaptive DC, clean
     inputs; report only): the spike refused 0.88 % of the surface cells of the clean T1 meshes at / 128, none for
     general position, and every wrong contour of the lever-6 set (none certified wrong in 78 runs); cost at / 128 on
     4 cores 16-19 % of the contouring on clean T1, 12 % on the CAD solids (parallel path, equal to serial bit for bit;
     serial 33-34 %). Stage 2 (refinement driven by the certificate): spike 2026-11-15 (#923), **stopped by the stop rule**
     ([CONTOURING_TOPOLOGY.md](../design/CONTOURING_TOPOLOGY.md) section 4.8; prototype on the archive branch
     `claude/contouring-cert-stage2-spike`, not merged): on the clean T1 meshes at / 128, three levels certify 53 % of
     the 2322 refused coarse cells at 15 times the contouring time, while 989 others become uncertified (2322 -> 2082
     in total; / 64: 1269 -> 1232); certified runs 4 -> 6 of 14 (/ 64: 2 -> 6). It certifies thin features and one
     wrong clean input (96773 at / 64); the rest are axis lines crossing L twice near silhouette edges (82-100 % of the
     uncertified cells after three levels on the three meshes inspected, against 11-42 % of random surface cells),
     which every finer grid has again. Refinement fixes the 5 wrong implicit-family results, certifying only one of
     them (gap 0.5), and is not monotone (472011 at / 64 becomes wrong), always reported. Next (owner decision): stage
     2a of the note, a proof of an edge lemma (a double crossing next to one silhouette edge, with no contour crossing,
     removed by an isotopy of L supported in the cells around that edge), then stage 2 again on the thin-feature refusals; or stop at stage 1 (report only).
     Stage 2a approved (owner decision relayed by the coordinator, 2026-11-15, after #923): proof first, docs only. Written 2026-11-15 as Theorem 6
     (section 7.10 of the note): refused cells merged into blocks (unions of cells that are balls); Theorem 1 holds on
     the coarser complex, and a block is decided by two exact counts (L: Euler characteristic by triangles, mesh edges
     and vertices; the contour: patches - arcs + crossed edges inside), each against the number of components. Estimate
     (probe on `claude/contouring-cert-merge-probe`): 70 % (/ 64) and 76 % (/ 128) of the refused cells of the clean T1
     meshes lie in clusters that are balls as they are (at most 135 cells; conditions 3 and 4 not tested). Independent
     review of the proof: correct in substance; its findings (the pattern comparison in condition 2, closed-set
     predicates inside blocks, the probe's ball test) worked in. Go / no-go: go for
     stage 2 as the block test first (report only, measured; stop below half of the refused cells at / 128), refinement
     after it for the thin features.
     Stage 2 built as the block test (#935, section 7.11 of the note; report only): clean T1 at / 128 uncertified cells
     2322 -> 651 (72 % certified), certified runs 4 -> 8 of 14 (/ 64: 1269 -> 437, 2 -> 9), never certified wrong (40
     runs, three repetitions); the certificate takes 23-26 % of the contouring at / 128 (16-20 % without blocks). Found and
     fixed on the way: the certificate compared with the oriented copy's level set, so inputs with an inside-out part
     could be certified wrongly (stage 1 defect). Next: refinement only for the thin features the blocks leave.
     Stage 3 (#944, section 7.12 of the note; report only): upper bound first. Of the 651 cells left at / 128, 498 are in
     the three wrong runs, 81 in non-ball clusters of right runs, 72 in one thin tube (104640), none at a transition
     (/ 64: 315 in wrong runs, 122 non-ball, 0 tube or transition). Built: growth of the failing clusters (remark 3 of
     Theorem 6), which certifies every non-ball cluster of a right run: clean T1 / 128 uncertified cells 651 -> 381,
     certified runs 8 -> 10 of 14 (all right runs but 104640); / 64 437 -> 301, 9 -> 12 (all right runs); never certified
     wrong; the certificate 25-28 % of the contouring at / 128 (22-24 % before), 33-37 % at / 64 (24-30 %). Not built, by the stop rule: refinement for the thin features (upper bound one run, at 3-15 times the
     contouring time, section 4.8) and growth across transitions (upper bound 0: only a wrong run has such cells). Issue #944
     closed 2026-11-17.
     Class S (option B), 2026-11-22: an internal certificate for contours of smooth fields
     (`ContouringSmoothCertificate`, #1392, with a proved margin for the cell shape) and the proof for box-shaped
     blocks (Theorem 8, [CONTOURING_BLOCK_CERTIFICATE.md](../design/CONTOURING_BLOCK_CERTIFICATE.md)). Measured
     (its section 3a): blocks cover 96.5 % of the refused cells of smooth TPMS at 32 cells per period, about a third
     overall (9 to 56 % per run) for a TPMS clipped by a ball. Decision (owner 2026-11-22): build Theorem 8 for levels
     of a smooth field only, with the per-level certificate of `TwoLevelMarchingTetrahedra` without a domain: built,
     internal (`TwoLevelSheetCertificate`, section 4b of that note). **Open
     limit, not built:** a lattice clipped to a domain. Box blocks grown by the one rule that was measured do not
     close it; the likely reason is that the refusals follow the rim of the cut, which would need blocks that follow a
     curve or a statement for two crossing surfaces.
  5. TPMS / lattice structures from implicit functions, S: builds on `MarchingCubes` `LinearEdges` and its enclosure
     guarantee; additive manufacturing showcase.
     Status 2026-11-12: owner approved; design note [TPMS_LATTICE.md](../design/TPMS_LATTICE.md) approved by the coordinator
     (marching cubes, `Enclosure` mode in PR 1, `WallThickness` as an approximation; Lidinoid and graded cell size later).
     Built (merged 2026-11-13 to 2026-11-15): `TpmsLattice` with gyroid, P, D, Neovius, I-WP and Lidinoid, sheet / skeletal, box and closed-mesh domain, `WallThickness`,
     `Enclosure` (#750, #835 Lidinoid, #838 sliver guard, #833 conservative-MC worst-case test), graded cell size (`Grade` / `PhaseMap`, #860), the `tpms` command of
     `g3cli` and the MCP server (#879, coverage entries #895), and the two-type hybrid across a plane (`SecondType` / `Blend` / `SigmoidBlend`, design section 9 of the
     note #900, build #907, worst-case enclosure test #918, from Fang et al. 2026); `benchmarks/TpmsLattice`. Open, not scheduled: reading Ren et al. 2021 and Gao et al. 2022 (owner: later; Elsevier,
     they need to be provided) for a transition that keeps the wall thickness, the checkerboard weight and a hybrid of different periods (both dropped from the first hybrid PR),
     and primary-source verification of the nodal Lidinoid formula (the Lidin and Larsson citation data are verified, the paper itself was not opened; see `SOURCES.md`).
  6. Point clouds as "alpha wrap + Poisson" (owner 2026-11-08), M-L: first check whether `MeshAlphaWrap` takes point
     sets as input; the wrap gives a guaranteed watertight reconstruction and settles the hardest part, normal
     orientation (inside / outside from the wrap); then screened Poisson recovers the detail. Fast winding numbers
     and the batch queries (priority 1) are the building blocks. Built 2026-11-10 (design note POINT_CLOUD_RECONSTRUCTION.md): alpha wrap on
     points pinned, `PointCloudNormals`, XYZ reader / writer, `PointCloudSurface` (winding number + wrap); screened Poisson (C2) only on request; issue #887 deferred (owner 2026-11-15: closed as not planned until a scan use case and a measured gap of C1 exist).
     Platform item found on the way, done 2026-11-12: `MeshIOUtil.FormatDouble` / `FormatFloat` write the shortest round-trip text with `ShortestDecimal` (Ryu) on every target; net10 bytes unchanged.
  7. Deformation (ARAP, biharmonic; paper only, libigl is MPL), M; check existing Laplacian building blocks first.
     Issue #886 (closed 2026-11-16): biharmonic displacement done (#897, merged 2026-11-16): `BiharmonicMeshDeformer`, numerical mode with status and
     stationarity residual, 100k vertices in about 7 s cold (design note BIHARMONIC_DEFORMATION.md, benchmark
     `BiharmonicDeformationBenchmark`). The opt-in certified-accuracy mode (interval arithmetic position bounds) is parked
     (owner 2026-11-16, "ship core, cert later") on the branch `claude/biharmonic-certificate-parked`; its open gates are #980
     (aligned 100k does not certify, cold runs 25-60 s) and #976 (a 20 s tail), both still open (2026-11-17). ARAP: `ArapMeshDeformer` (#896, merged 2026-11-16; design note [design/ARAP_DEFORMATION.md](../design/ARAP_DEFORMATION.md)). Issue #886 closed 2026-11-16 (#896 and #897 merged).
  8. Geodesic Bézier curves (rest of Phase 5 #1), S; niche. Done (#540).
  9. General contour lofting `ContourLoft` (owner 2026-11-09; moved out of the terrain topic), S-M for stage 1:
     surface reconstruction between planar contours as a general operation, with the terrain slope constraint as one
     application. Stage 1: two closed polygons in parallel planes -> a triangulated band by the optimal graph search
     of Fuchs, Kedem & Uselton 1977 (also Keppel 1975, Christiansen & Sederberg 1978), with a pluggable cost (minimum
     area, maximum volume, custom) and a pluggable per-triangle admissibility test; a status when no admissible band
     exists; optional caps through `QualityMesh2` for a closed solid; invariance, reuse and an independent procedural
     oracle. Stage 2 (L, not started): several contours per plane and branching (Ekoule, Peyrin & Odet 1991; Meyers, Skinner &
     Sloan 1992; Barequet & Sharir 1996; Bajaj, Coyle & Lin 1996; topology-constrained: Zou et al. 2015), with
     Clipper2 for overlapping contours. Applications: terrain bench strings to a TIN under the exact slope oracle
     ([design/TERRAIN.md](../design/TERRAIN.md) §9.2: plain lofting has no slope guarantee), medical / orthotics
     (segmented CT / MRI slices), CAD lofts between sections, GIS contour lines. Building blocks: exact predicates,
     the polygon types, `QualityMesh2`, Clipper2, possibly the exact 3D LP feasibility solver
     ([exact-boolean.md](exact-boolean.md), mesh-kernel notes) for the admissibility test. Papers only. Stage 1 merged in
     #741 (2026-11-13, design note [CONTOUR_LOFT.md](../design/CONTOUR_LOFT.md) approved by the coordinator): optimal band, exact
     `NoAdmissibleBand`, the non-manifold fan tilings of the FKU graph excluded, 2048 x 2048 in 2.8 s (6.9 s with the slope
     oracle). Stage 2 (several contours per slice, branching, merging, caps, holes; `ContourLoftStack`) in
     the PR of branch `claude/contour-loft-stage2` (merged #1159, 2026-11-19).
  Then: quad remeshing (L; feasibility study and staged plan 2026-11-17: [QUAD_REMESHING.md](../design/QUAD_REMESHING.md)), feature-preserving offsets
  (L, patent check, deferred 2026-11-05), intrinsic simplification (#9), Reach for the Spheres (#10), sparse SDF grids.
  Not to do: Monte Carlo PDEs (#6; no caller, conflicts with bit-for-bit determinism).
- **Synergies between the topics (owner 2026-11-08), to use when an item starts:**
  - Alpha wrap ↔ point clouds: the wrap as watertight reconstruction and as the normal-orientation step (priority 6).
  - Meshing2D ↔ terrain: a TIN with breaklines is constrained quality meshing in 2.5D; the terrain restart (DGM
    reader) designs with `QualityMesh2`, its oracle and golden tests.
  - Exact booleans ↔ tetrahedral meshing ↔ practical 3D snap rounding: exact and implicit points, then doubles
    without inverted tets; SafeRounding, the D1 rule and Z3 as a rule checker serve all three.
  - Conservative marching cubes ↔ TPMS ↔ alpha wrap: lattices with a guaranteed enclosure; infill by intersecting
    implicitly before marching cubes (cheaper than an exact boolean after); a cheap conservative bound for the
    wrap's envelope checks.
  - Batch queries ↔ fidelity metrics, wrap certification, point clouds, terrain height / ray queries, tet labelling,
    CCD broad phase: priority 1 is the base for the others.
  - Polyhedral envelope ↔ Reducer / Remesher ↔ tetrahedral meshing: too slow for the remeshers, but surface
    preservation on a clean wrap surface may fit (fTetWild preserves the surface by an envelope).
  - QA generators and the oracle pattern ↔ all modules: one CsCheck generator of multi-component, scale-disparate
    inputs serves boolean, repair, wrap and later tets.
  - CLI / MCP ↔ everything: batch raycast, inside test, wrap and later tet meshing form the chain agents need for
    simulation and manufacturing.
- **Phase 5 next research items** (owner 2026-11-03, only if the effort is really small): item 1 merged (#374),
  item 2 stopped at its gate (#371), item 3 only as the reduced method; probe `PlanarComplex.FindSolidRegions` first
  when it is picked up (later, owner 2026-11-04). One that is not small goes back to the owner.
- **Phase 5 table:** #1 Bézier curves done (#540, 2026-11-10); #2 the paper's envelope algorithm open; #4 (constrained
  Delaunay tetrahedrization) not started, tet meshing went the wrap route instead (item 3); #8 CCD built from the
  Tight-Inclusion paper (#793); #6, #9, #10 not started; #3 not planned (use Clipper2); #6 stays later (no caller yet).
- **SMT checks with Z3** (owner 2026-11-04): pilot 1 merged in #400 (2026-11-08); pilot 2 for the exact booleans: step (2), the predicate generator's filter-bound rules, merged in #407 (2026-11-08); step (1), the D1 drift lemma: the apex rule merged (#415, #416); step (1b), the reference rule for the rest of D1, checked in `tools/Z3Pilot/drift_reference.py` before it is built (2026-11-09, [design note](../design/SAFE_ROUNDING_D1_DRIFT.md)).
- **Later:** screened Poisson for point clouds (#887, closed as not planned, owner 2026-11-15), mitered feature-preserving
  offsets, quad remeshing, cage coordinates, sparse SDF grids, AI bridges. Not scheduled. (Tet meshing, TPMS, batch queries
  and ARAP / biharmonic deformation left this list: built, see items 1, 3, 5 and 7.)
- **Open research questions:** practical 3D snap rounding (#721, [SNAP_ROUNDING_3D.md](../design/SNAP_ROUNDING_3D.md):
  ideas 1 and 3 of #368 probed 2026-11-12, idea 1 closed, idea 3 built as the position search of #755; its plateau
  variant designed 2026-11-15; owner 2026-11-15: no-go, it stays a design), the
  envelope-guaranteed pipeline, metamorphic testing, bit-for-bit determinism, exact intrinsic triangulations, Monte
  Carlo PDEs on soups, geometry APIs for agents, showcase domains with error bounds.

### Done / history

#### SMT checks with Z3

**SMT checks with Z3 (owner 2026-11-04, a pilot, not scheduled):** Z3 (Microsoft, MIT licence; NuGet `Microsoft.Z3` with a native library) only in a separate test or tool project, never in the library. Pilot, about half a day: (1) prove the `SnapGrid.Pixel` double filter of #380 with Z3's IEEE-754 theory: for every double x and width W in the stated range the filter's decision equals the exact floor(x/W) (today: a written derivation, review and 2.7M sampled cases); (2) for one surviving boundary mutant (e.g. the oracle's zone-filter margins of #376), ask Z3 for an input where original and mutant decide differently and pin it as a test, or show the mutant equivalent. If both work: a standard step for every new double filter in front of an exact test. Further fits: finite rules (EMBER-style early-out over winding numbers, oracle excuse rules never broader than the mesher rule), and an independent check of bit-width tables. Not a fit: error bounds of large predicates (Orient3d, InCircle; bit-precise FP does not scale there; tools like Gappa or FPTaylor, or our derivations plus review) and whole-algorithm properties (termination, Delaunay, boolean correctness; theorem provers, out of proportion; our certifying oracles cover them).

**Pilot 1 result (#400, merged 2026-11-08):** the `SnapGrid.Pixel` filter proved by 6 modular obligations (all unsat, preconditions sat; the monolithic attempt returns unknown and is not counted), a boundary-margin mutant shown equivalent and pinned by a test, in `tools/Z3Pilot` (Python `z3-solver`, hash-pinned, own workflow).

**Pilot 2, exact booleans (owner 2026-11-08, started after #400):** Z3 as a proof checker for small lemmas, never in
the library and never at run time. (1) D1 first: the Boolean 2.0 session states its tighter drift-accounting rule for
SafeRounding as a precise lemma (assumptions; claim: the Hausdorff invariant H(S, S0) <= MaxDrift is kept, while freedom from new intersections and degeneracy comes from the exact checks in improves()); lemma written in docs/design/ROUNDING_DRIFT_APEX.md (claude/d1-drift-lemma), Z3 check started 2026-11-08; Z3 (nonlinear real
arithmetic, with rounding modelled as (1 + δ), |δ| <= u) proves it or returns a counterexample, which becomes a
procedural test; D1 is built only after that. (2) The error-bound rules of the predicate generator (the per-operation
rules from which the static filter bounds are derived), one lemma per rule, as a mechanical second check next to the
bound review CLAUDE.md demands. This is consistent with "not a fit" above: the rules are small, the large predicates
are not proved as a whole. Pilot 1 used the Python package `z3-solver` (MIT), not the NuGet `Microsoft.Z3`; still only
in the tool project.

**Pilot 2, step (1) result (2026-11-08, PR #416, merged 2026-11-08):** the D1 drift lemma of SafeRounding (the apex rule of `docs/design/ROUNDING_DRIFT_APEX.md`) in `tools/Z3Pilot/drift_apex.py`, derived from the rule's specification in the file: I1, I2, `d' >= d` and `max d' <= maxLength` per illustrative edit shape (moves, 25 contractions, removal, flip, strip zips of a 3-vertex loop with the middle chain vertex as apex; zip, 4-vertex strip loop and ear contraction without an apex) and shape-free (only "apex in every added triangle" and "M over R and A" are used): 168 obligations unsat with satisfiable, replayed assumptions; 13 mutants sat (a non-apex vertex charged, `M` without `δ`, `M` over `A` only, no acceptance, an ear with one vertex charged). Zips, longer strip loops and ear contractions (the kept boundary vertex is never moved) have no apex and keep today's rule. The chain bound `d <= d̂ (1 + u)^k + k ε` holds with Higham (2.5) and is SAT with the note's first model (2.4), now a documented witness (note corrected in fd931c69). Review only: (E1)/(E2) per edit type, untouched triangles keep their geometry, the distance model, I1/I2 => Hausdorff, the induction over edits, one chain counter for all vertices; the source contract waits for the D1 implementation (skipped test).

**Pilot 2, step (2) result (2026-11-08, PR #407, merged):** the filter rules of `tools/PredicateCompiler` (leaf, sum, product, magnitude, decision, zero shortcut, gate exponents, no-underflow grid, overflow, and the value rule) as 20 lemmas in `tools/Z3Pilot/filter_rules.py`: all unsat with satisfiable assumptions, 17 mutants (a constant one ulp too small, a missing `cx cy` or `/(1 - u)`, `>=` for `>`, the leaf rule under cancellation, a NaN magnitude that decides) sat with witnesses replayed outside Z3; about 84 s of solver time locally. No rule failed, no library change. A drift check ties the lemmas to `Compiler.cs`, and the generated filters' constants and the gates that run are re-derived from the generated code. Not proved by Z3: the rounding model itself (Higham (2.4)/(2.5); bit-precise binary64 attempts were UNKNOWN or too slow), the monotonicity of rounding (modelled as an axiom), the binary64-to-grid frame, and the structural induction over the expression graph (reviewed; see the README).

#### Later

- Point clouds: normal orientation (Dipole 2021, iPSR 2022, GCNO 2023), screened Poisson reconstruction, fast winding numbers (Barill et al. 2018)
- Conservative marching cubes (size S; noted 2026-11-05, paper only; done: opt-in `RootfindingModes.LinearEdges`,
  see docs/design/CONSERVATIVE_MC_AUDIT.md). Source: A. Jacobson, *A Sharp Conservative Offset
  for Marching Cubes*, arXiv 2609.13430, 2026.
  - The result: for a 1-Lipschitz function sampled on a grid of spacing h, the marching-cubes mesh of the level
    sigma > sqrt(3)/2 h contains the true zero-level set, and sqrt(3)/2 h is sharp. It is proven via a convex lift of
    the corner samples, even though the planar faces can lie on either side of the trilinear level set.
  - For us: a `MarchingCubes` option, or a documented recipe, for a guaranteed enclosing mesh of an SDF (collision
    hulls, cages, safety margins, a cheap conservative wrap or bound for alpha wrap and the envelope checks).
  - Preconditions to check: the guarantee holds only for a true 1-Lipschitz f, so our approximate mesh SDFs (narrow
    band, sweeping) need a margin or an exact distance at the samples; and only for the paper's marching-cubes face
    rules (compare with `MarchingCubes` / `MarchingCubesPro`). It gives containment only, not manifoldness or freedom
    from self-intersections.
  - Test plan: procedural SDFs (sphere, box, a rotated torus), all exact zero-level points inside at sigma slightly
    above the bound, plus a known-wrong case below it.
  - Status 2026-11-08: #423 (merged) adds the opt-in `RootfindingModes.LinearEdges` and a Z3 pilot (conditional winding
    enclosure with a `2^-26` level pad). Follow-up (owner decision 2026-11-08, done in #433): restate the FP obligation in a
    relative error model, which drops the preconditions `|f| <= 1` and sample-value gap `>= 2^-20` (a user cannot
    check that gap for SDFs, and the code does not check it).
  - Found in the #423 review (pre-existing, also in legacy modes, low priority): `MarchingCubesPro.GenerateContinuation`
    runs past `done_cells` at the upper grid edge or with seeds outside the bounds (`IndexOutOfRangeException`, in
    parallel an `AggregateException`, or a silent wrap into the next row), because `GridBounds.Contains` is inclusive.
    Also silent: `done_cells` is sized nx*ny*nz, so cell (n, j, k) shares an index with (0, j+1, k) and a whole
    component can be skipped without an exception (repro in the #423 review: bounds 0..2.5, h 1, spheres r 0.3 at
    nodes (4,1,1) and (1,2,1), seeds in cells (3,0,0) and (0,1,0)). Fix: size `done_cells` (n+1)^3 or make the
    neighbour test exclusive; changes legacy behaviour, so note it in UPSTREAM_CHANGES. Own bugfix PR with a test.
    Fixed in #430 (2026-11-08).
- 2D wrap (idea only, owner 2026-11-08; not scheduled). Clipper2 has no alpha wrap, but the Clipper2 addon can
  already do a morphological closing: `Offset` / `OffsetPolyLines` by r + offset, `Union`, `Offset` by -r, then
  `Simplify` (simple, non-self-intersecting polygons; gaps narrower than about 2r are closed). A small step would be
  a documented recipe or a `Clipper2Polygons.Close(...)` helper with tests. A real 2D alpha wrap (after Portaneri et
  al. 2022, cf. CGAL's 2026 2D package as a black box only) only if a use case needs coarse, low-vertex outlines or
  large point sets as input (concave-hull style).
- Feature-preserving offsets (`MeshOffset`, size L). Candidates: Zint et al. 2023, and Cao, Xu, Gao et al., *Robust and
  Feature-Preserving Offset Meshing* (arXiv 2412.15564, 2024, CC BY 4.0; no code link in the paper). Cao et al.:
  - per-vertex offset points by a constrained least-squares solve, several per vertex by dynamic programming where one
    does not fit;
  - a convex hull per vertex, edge and triangle;
  - the exact union of these hulls, classified by exact ray tests and the generalized winding number, then hole filling;
  - result: mitered (sharp-edge) offsets inward and outward, per-triangle distances, about as many triangles as the input.
  It complements alpha wrapping, it does not extend or replace it: it is watertight only for watertight,
  self-intersection-free input (it relies on the inexact winding number otherwise), while `MeshAlphaWrap` guarantees a
  closed manifold for any input but rounds off features. Its bottleneck, the exact union of many convex bodies, is our
  exact Boolean kernel; the EMBER early-out ideas would apply. Before building: a patent check (authors partly at
  Tencent LightSpeed Studios) and a comparison with Zint 2023. Not scheduled (budget; owner 2026-11-05)
  Study 2026-11-13 ([design/MESH_OFFSET.md](../design/MESH_OFFSET.md)): Euclidean offset / inset with guarantees;
  recommends certified contouring of the distance field (class S of the #749 certificate plus a Lipschitz band
  certificate), the alpha wrap as the fallback for broken inputs, the exact polytope Minkowski sum as a test oracle
  only (measured superlinear); mitered offsets stay this separate item. Decided 2026-11-13 (coordinator): option A,
  A1 next (closed, manifold, no self-intersections, proven band, 2^k invariant); A2 (topology) after a reviewed proof of
  the distance-field enclosure; the Minkowski oracle in the Nightly tier; `g3cli offset` opt-in after A1's benchmark.
  A1 done 2026-11-13 (#799, `gs.MeshOffset`, design note section 10); degenerate triangles fixed in DualContouring's
  quad split (#800). A2 (topology certificate) shelved 2026-11-13 after the probe (design note section 11: certified
  share and cost short of the stop rule); it resumes only with refinement (finer cells where cells are listed, with
  #749 stage 2), starting from `wip/mesh-offset-a2-probe`.
- Quad remeshing (Instant Meshes 2015, QuadWild 2021): study and plan in [QUAD_REMESHING.md](../design/QUAD_REMESHING.md).
  Owner 2026-11-17: quad-dominant stages 1, 2 and 5 (one PR per stage; pure quads, features, MIQ / QEx, QuadWild out);
  paper only (the Instant Meshes Enhancements clause is not accepted); stage 5 is an additive polygon mesh type with
  OBJ / PLY writers and conversion to and from DMesh3. Stage 5 (#1097), stage 1 (#1098; Hermitian form #1099, vector kernels of `SparseCholesky` #1103) and stage 2 (#1100) are merged. Stage 2 (`PositionField`, `QuadRemesher`): manifold, quad share
  93-99 %, but irregular vertices 6 to 12 x the field singularities (the stated no-go; QUAD_REMESHING.md 4.2): owner 2026-11-17: merged with the gates open, next stage 3B (flow from the paper, measurement first)
  Research spike 2026-11-22 (seamless parametrization as a seed or replacement for the position field, SIGGRAPH 2025 papers): [QUAD_SEAMLESS_SEED_2026-11.md](../research/QUAD_SEAMLESS_SEED_2026-11.md); upper bound measured (irregular vertices of 9 closed shapes 863 uniform / 493 size field / 407 with a clamped cone-metric seed / 88 cones; no gain in pure-quad success shown), options with the owner, nothing built.
- Deformation: ARAP and biharmonic are built (item 7, #896 / #897, 2026-11-16); cage coordinates not scheduled
- Tetrahedral meshing: see Phase 5 (constrained Delaunay tetrahedrization). fTetWild is MPL-2.0 (file-level
  copyleft), not MIT: implement from the paper (Hu et al. 2020) rather than port
- TPMS / lattice structures from the implicit functions
- Sparse SDF grids (OpenVDB-like): a CPU structure for large distance-field and contouring grids (callers: MeshOffset,
  alpha wrap, TPMS, contouring; the gain is memory first). Layout from the papers, not from code: Museth 2013 *VDB:
  High-Resolution Sparse Volumes with Dynamic Topology* (shallow fixed-depth tree, bit-masked nodes) and Museth 2021
  *NanoVDB: A GPU-Friendly and Portable VDB Data Structure* (pointer-free, one contiguous block, index offsets instead of
  pointers). Licence of OpenVDB / NanoVDB code to check before anyone reads it. Existing building blocks: `DSparseGrid3`,
  `BiGrid3`, the sparse mode of `DualContouring`, the exact Boolean's octree. When: once a caller needs it, after an
  upper-bound measurement (memory and time of the dense grid in that caller). Not for us (owner question 2026-11-13):
  GPU kernels (netstandard2.0 without a GPU dependency; bit-for-bit determinism), the jump flooding algorithm
  (approximate distances, no certified bound), neural SDFs (Instant-NGP, Neuralangelo, NeuS: training-dependent, no
  guarantee).
- SIMD via `System.Numerics`. For the `Orient3d` filter this was tried: about 2 % in total, not worth a second code path (branch `claude/boolean-simd-spike`, kept as a record)
- Batch ray / point queries against a mesh or BVH (owner idea 2026-11-02): a separate batch API (eg `IntersectBatch(ReadOnlySpan<Ray3d>, ...)`, `IsInsideBatch(points)`), existing API unchanged. Only the floating-point filter of the exact ray-triangle test (Q2/Q3) runs SIMD (`Vector256` / `Vector512`) over the triangles of a BVH leaf or a ray packet; the rare cases inside the bound stay scalar on `Orient3d` + SoS, so results stay exact. No FMA and no cross-lane reduction, so SIMD equals the scalar path bit for bit (tested); netstandard2.0 keeps the scalar path. Prior art: Embree (Apache 2.0; Woop et al. 2013 watertight test over SIMD packets). When: after the Q2/Q3 prefilter, once a real caller needs throughput; upper bound first (the filter's share of the query time). Note the `Orient3d` SIMD spike above gave about 2 %; the difference here is a batch of independent tests per call. Also here: a coarser per-triangle bound (max-norms instead of permanents; new derivation and review) and per-ray reuse of the ray's second point, the two levers left after Q2/Q3 (single-triangle `Intersects` 2.5-4× base with the shared `Orient3d` filter; tree queries +5-30 %, repair total +0.9 %)
- AI bridges as a separate package (ONNX Runtime): project 2D segmentation masks (SAM, DINO) from several views onto face selections, texture reprojection via ExpMap

#### Phase 5: candidates from recent research

Checked against what the library already has (exact booleans, alpha wrap, intrinsic triangulations, BFF / SLIM,
vector heat). Ordered by priority: effort against what it builds on and what it unlocks. Licenses checked at the
source repositories (October 2026); "paper only" means the reference code may not be ported.

**Next research items (owner 2026-11-03), only if the effort is really small:** (1) #7 foldover-free maps
(Garanzha et al. 2021; on `SLIM` and `UVOverlap`; also a lead for the open P1 collapse), (2) the affine heat method
(Soliman & Sharp 2025, port from geometry-central, MIT; an upgrade of the `VectorHeatMethod` log map), (3) generalized
winding numbers for rational curves (Spainhour et al. 2024, Axom, BSD). Each starts with an effort estimate and a §2
prior-art check; one that is not small (about one PR in one short session) goes back to the owner instead of being
started. The owner runs them locally (2026-11-03); the coordinator reviews and merges the PRs. Status 2026-11-04: effort gates in #364 (item 1 stopped at the gate, item 3 only as the reduced method; its one internal caller would be the loop nesting of `PlanarComplex.FindSolidRegions`, which today decides it on sampled polygons with an absolute default tolerance of 0.1, so near-touching curve loops and scale may change the result; probe that first (two close concentric circles over `Similarity.All()`) when item 3 is picked up, later per owner 2026-11-04); item 2 built and stopped at its accuracy gate. Both affine variants are less accurate than the existing log map on the sphere and cylinder, geometry-central's own implementation (potpourri3d) included. The code is not merged; the findings are in [AFFINE_LOGMAP_GATE.md](../design/AFFINE_LOGMAP_GATE.md) (#371, closed). #6 (walk on stars, Zombie) stays later:
no caller yet, Neumann boundaries need a new closest-silhouette query, and Monte Carlo results conflict with the
bit-for-bit determinism and invariance tests.

**Planar nesting probe (#620, 2026-11-11):** With two sampled circles and sampling spacing scaled with the input, the default absolute simplification tolerance changes nesting at small gaps and scales; even a correctly nested hole can lose area to simplification. `SortPolygons` preserves nesting for these cases except at the combined large translation / millimetre scale, where nesting or the reported hole area also fails. The passing cases are regression tests; the failures are tracked in #628, fixed by #634 (2026-11-12). This probe does not test the default absolute sampling spacing or establish a need for generalized winding numbers.

| # | Feature | Research / port source | License of reference code | Why / builds on |
|---|---|---|---|---|
| 1 | Geodesic paths, loops and Bézier curves on surfaces (FlipOut). **Done:** paths, waypoints, loops (`MeshGeodesicPath`); Bézier curves open | Sharp & Crane 2020 *You Can Find Geodesic Paths in Triangle Meshes by Just Flipping Edges*; geometry-central | MIT | Almost entirely on `IntrinsicTriangulation`; cut lines (orthotics), UV seams, curves on surfaces |
| 2 | Polyhedral envelope containment. **Prototype:** `MeshEnvelope` (exact, tested), but not used by the `Reducer`: its exact path clips the query against every prism it spans, about 100 times slower than `TriangleDeviationBounds` once reduced triangles span many prisms (`benchmarks/ReducerBenchmark`). Open: the paper's algorithm (filtered indirect predicates on critical points, no clipping) | Wang, Schneider, Hu, Attene, Panozzo 2020 *Exact and Efficient Polyhedral Envelope Containment Check*; `fast-envelope` | MIT | The `MaxDeviation` check takes 92-97 % of the reduction time (`benchmarks/ReducerBenchmark`), so a fast exact check would pay off. Alternative: speed up `TriangleDeviationBounds` itself |
| 3 | ~~Robust 2D polygon booleans and offsets: port Clipper2~~ Not planned: Clipper2 (Angus Johnson, Boost-1.0) has an official C# version on NuGet; use it directly (at most a thin adapter to `GeneralPolygon2d`). A port would only duplicate it. Straight skeleton / 2D medial axis from papers if needed (CGAL is GPL) | Clipper2 | Boost-1.0 | |
| 4 | Constrained Delaunay tetrahedrization, then tetrahedral meshing | Diazzi, Panozzo, Vaxman, Attene 2023 *Constrained Delaunay Tetrahedrization: A Robust and Practical Approach*; Hu et al. 2020 *Fast Tetrahedral Meshing in the Wild* | CDT: GPL / LGPL, paper only; fTetWild: MPL-2.0, paper only | On `Delaunay3` and the implicit points of `ExactMeshArrangement` |
| 5 | **Next large item (owner 2026-11-02).** Upper bound and literature in [design/INSIDE_OUTSIDE_OPEN_INPUTS.md](../design/INSIDE_OUTSIDE_OPEN_INPUTS.md) (#325): about 100 of 111 fallbacks on 798 meshes hinge on inside / outside, the fallbacks take 54 % of the repair time; **spike result (#331): stop.** Resolving open inputs by GWN labels makes 3 of 111 fallbacks exact (0 regressions); 62 stay open at the structural crack / `ConflictEdges` limit (no labelling closes them), 32 differ from the pointwise GWN reference of the volume check; 12.7 % of 112440 patches are within 0.05 of a half-integer. A certified boundary term would not change this. The wrap fallback stays the answer for these inputs; literature (FEWN, Antipodal, Feng & Crane 2024, Feng's thesis) recorded in the note. Generalized signed distance and winding numbers for open / broken inputs | Feng & Crane 2024 *A Heat Method for Generalized Signed Distance*; Feng, Gillespie, Crane 2023 *Winding Numbers on Discrete Surfaces* | paper | Complements `MeshGeodesicDistance`, `VectorHeatMethod` and the repair stages |
| 6 | Grid-free PDE solving (Monte Carlo geometry processing) | Sawhney & Crane 2020 *Monte Carlo Geometry Processing* (walk on spheres); Sawhney et al. 2023 *Walk on Stars*; Zombie | MIT | Needs only closest-point and ray queries (`DMeshAABBTree`, winding numbers); works on dirty geometry |
| 7 | Foldover-free maps: fixed-boundary local untangling | Garanzha et al. 2021 *Foldover-free maps in 50 lines of code* | paper | **Merged in #374 (2026-11-04):** `FoldoverFreeParameterization`, no default atlas hook; independent review fix: the final flip-free iterate is returned (Converged true on all fixtures, annulus symmetric Dirichlet 686.97 -> 7.46), the epsilon schedule checked against equation 6. Round-off 2026-11-12: the paper's energy-decrease stop replaces epsilon <= 1e-6 (115-169 -> 16-54 iterations, same quality); the SLIM gap is the fixed boundary, the torus overlap a self-crossing fixed boundary (both documented). [Measured acceptance](../../benchmarks/ParameterizationBenchmark/FOLDOVER_FREE.md): folded-disc gate passed; SLIM quality target not universally met; torus global-overlap fallback remains. Local flip freedom does not close the global-injectivity gap in Phase 3 |
| 8 | Continuous collision detection | Wang et al. 2021 *A Large Scale Benchmark and an Inclusion-Based Algorithm for Continuous Collision Detection* (Tight-Inclusion); Li et al. 2020 *IPC* | Tight-Inclusion: MIT | Conservative, provably correct CCD; Unity, robotics |
| 9 | Simplification with intrinsic error metrics | Liu et al. 2023 *Surface Simplification using Intrinsic Error Metrics* | paper | On the intrinsic triangulation infrastructure |
| 10 | Mesh from coarse / sparse SDFs | Sellán et al. 2023 *Reach for the Spheres*; 2024 *Reach for the Arcs* | paper | With the sparse SDF grids and TPMS items under Later |

#### Open research questions

Problems where the library already has a head start and that could be researched (and published) here:

- **Practical 3D snap rounding with guarantees.** `SafeRounding` (after Milenkovic & Sacks 2019) verifies and repairs;
  open is a rounding that *guarantees* no new self-intersections with bounded displacement and practical running time
  (Devillers et al. 2018 is impractical). Thingi10K as the benchmark.
  Status: option B (Valque-Lazard) measured and closed in #313; a patch-wise B is parked (first measure whether a
  re-resolved patch fits back). Lead (owner 2026-11-03, from the walk-on-stars discussion): the transferable part of
  walk on spheres / stars is not the Monte Carlo estimate (a noisy estimate cannot certify combinatorial decisions)
  but its certified empty ball from a closest-point query. Used as a filter it is the "fast and correct" pattern:
  a conservative distance bound shows that a rounding move hits nothing nearby, so the exact check only runs where
  the ball is too small (the same pattern culls hot-pixel tests in 2D snap rounding and candidate pairs in the
  booleans). Monte Carlo stays a verification tool (as in the volume check), not a construction.
  Correction (cross-field report #368, `docs/research/CROSS_FIELD_GEOMETRY.md`): a point returned by a closest-point
  query only gives an *upper* distance bound; an empty ball needs a *lower* one, from a completed certified BVH search
  (conservative bounds on every unvisited node), and it must contain the whole moved primitive plus the motion of both
  sides (L > r + Δa + Δb). The report's idea 1 (a clearance certificate reused until the movement budget is spent,
  after Verlet skins) and idea 3 (fixed-collar search over representable positions per defect cluster) are the next
  probes here; each starts with its stated falsification run on a real rounding trace, not on a synthetic fixture.
  **Z3 as a rule checker (owner 2026-11-08, step 3 of the Z3 pilot, only once someone takes up the empty-ball lead):**
  (a) the lemma that a lower distance bound computed in doubles really is a lower bound (the rounding of every step,
  as in pilot 2); (b) the lemma "the ball contains the whole moved primitive plus the motion of both sides and no
  other primitive ⇒ no new intersection"; (c) for every candidate local rounding rule, a bounded counterexample
  search on tiny configurations (2-3 triangles, small grid) for a new intersection or degenerate triangle; each
  counterexample becomes a test. Not for Z3: the global guarantee over whole meshes (induction over cascades of moves,
  termination) and the running-time question.
- **An envelope-guaranteed exact pipeline.** Boolean → rounding → simplification / remeshing with every stage
  provably inside an ε-envelope and free of self-intersections (needs Phase 5 #2).
- **Metamorphic testing and fuzzing of geometry kernels.** Systematize the invariance tests over `Similarity.All()`,
  the defect generators and the differential predicate tests into a method and benchmark, applicable to other
  kernels as black boxes (without porting their code).
  **Study done 2026-11-16** ([research/METAMORPHIC_TESTING.md](../research/METAMORPHIC_TESTING.md), catalogue
  [design/METAMORPHIC_RELATIONS.md](../design/METAMORPHIC_RELATIONS.md), harness `benchmarks/MetamorphicFalsification`): a
  falsification run over the 83 issues and six executed repros on the fixing commits' parents. A relation was the finding
  mechanism for about 15 of 51 defects (scale and the similarities 8); symmetry and permutation caught no bug that the fixed code
  does not also show. Recommendation: build two relations (anisotropic cost, tiny perturbation), park the rest, drop the
  black-box part (needs a reference); stop rules in the note. Recommendation built as A1 and P1:
  **Bug hunt over chains 2026-11-22** ([research/METAMORPHIC_BUG_HUNT_2026-11.md](../research/METAMORPHIC_BUG_HUNT_2026-11.md), harness
  `benchmarks/MetamorphicBugHunt`): relations and chains Boolean → repair → remesh / reduce / quad / tet, the wrap, contouring,
  the offset and the 2D mesher on procedural inputs, every Success checked independently. One defect (#1337: `MeshRobustRepair`
  changes the solid of a clean one-part mesh); the other stages hold. Totals and what is left in the note.
  **Exact Boolean fuzz 2026-11-22** ([research/EXACT_BOOLEAN_FUZZ_2026-11.md](../research/EXACT_BOOLEAN_FUZZ_2026-11.md), `ExactBooleanFuzzTests`,
  harness `tests/geometry3Sharp.Tests/Harness/BooleanFuzz*.cs`): generated near-degenerate solids (coplanar, shared, offsets of a unit in the
  last place, thin slabs, nested shells, rotated, open) and the set identities as exact equalities of a surface fingerprint. No defect of
  `ExactMeshBoolean`; one of the test certificate (out of memory on a sliver result, fixed); a smoke per family in the PR tier, the campaign Nightly.
  **Bug hunt 2, 2026-11-22** ([research/METAMORPHIC_BUG_HUNT_2_2026-11.md](../research/METAMORPHIC_BUG_HUNT_2_2026-11.md), the stages
  `io` to `findings2` of the same harness, `tests/geometry3Sharp.Tests/MetamorphicBugHunt2Tests.cs`): the wrap and `PassageWrap`, the
  feature pass, the tet, quad and 2D meshers, contouring and `TpmsLattice`, `ContourLoft`, readers and writers, the geodesic family and the
  intrinsic triangulation. 9491 checks hold under the standing relations; three findings from new relations (#1375, #1376, #1377): `TpmsLattice.DomainMesh` with id gaps (a mesh with id gaps is the same solid), `DualContouring` on a field of small
  values (a field times a constant has the same level set), and success with a wrong result outside undocumented magnitude ranges.
  **A1 and P1 built 2026-11-16** (#988, merged 2026-11-16, `tests/geometry3Sharp.Tests/MetamorphicRelationTests.cs`, helpers in `Harness/MetamorphicRelations.cs`): fire on the fix parents (A1 on cbf8b78 with 136 018 wrap triangles, P1 on c677da7 with 402 vs 408 triangles, the open-mesh union only), quiet on master; the winding and `IsInside` checks are a regression net, not validated. The sweeps found two defects on master, pinned with their issues: **#985** (SafeRounding turns a union of flattened inputs into an empty open result, 689 of 1656 rows; fixed in #1027, closed 2026-11-17) and **#986** (QualityMesh2 returns Empty at aspect 2^41 and above; closed 2026-11-17 by #1028 as a documented tolerance limit, not a fix). Stop rule 1 of the note is not met (the relations did find defects).
- **Bit-for-bit determinism across platforms.** net48 / net10, x64 / ARM, FMA, parallel paths: reproducible geometry
  for CAD and certification (eg medical devices).
  **Libm rule (owner 2026-11-11):** only the transcendental functions (`Sin`, `Cos`, `Tan`, `Atan2`, `Asin`, `Acos`, `Exp`,
  `Log`, general `Pow`) differ between platforms (harness: macOS arm64 differs only in libm and its consumers; `+ - * /`,
  `Sqrt`, `Floor`, `Round`, `Abs`, `Min`/`Max` are IEEE-exact everywhere). The correctly rounded `DMath` (C1, from the
  CoreMathSharp port of CORE-MATH, MIT; **merged 2026-11-11 in #617**, 6ce03ee5, as the internal `CoreMath`, analyzer G3E0004; `geodesic.*` bit-identical on linux x64, windows x64 (net10, net48, net48 32-bit) and linux arm64 in CI, macOS arm64 opt-in via `determinism.yml` input `macos`, identical in the run on f3737ba) is used only where the library promises cross-platform bit identity (first the
  geodesic family), not as a global replacement of `System.Math` (cost 1.5-4x per call, more with the software FMA on net48;
  no gain in accuracy that matters to geometry tolerances). It is extended to further code only when the determinism harness
  shows a real difference that the result depends on, with a harness case and benchmark numbers. Files using `DMath` may not
  call the `System.Math` transcendentals (analyzer check).
  `TerrainSlope*` moved to `CoreMath` (#836, closing #802). **Done (coordinator task 2026-11-17, owner approved; #1060 merged 2026-11-17):** `CoreMath.Acos` and
  `CoreMath.Tan`, correctly rounded, ported from CORE-MATH through CoreMathSharp (MIT, `docs/SOURCES.md`); verified bit for bit against the
  BigInteger reference (`CoreMathAcosTanTests`), harness cases `coremath.acos` / `coremath.tan`. **Switched (owner 2026-11-17, #1066 merged 2026-11-17):** `TerrainSlopeDesign` calls `CoreMath.Acos` instead of the composed `CoreMath.AcosByAtan2`
  (within about 1.6 ulps, not monotone in the last ulp for |c| < 1/2; it differed from `Acos` by one ulp in about 12 % of the test arguments, `CoreMathAcosTanTests`);
  `Acos` is cheaper (`benchmarks/CoreMathBenchmark`). `AcosByAtan2` stays for tests and the benchmark only.
- **Exact or certified intrinsic triangulations.** Integer coordinates (Gillespie, Sharp, Crane 2021, Phase 3) combined
  with exact predicates, so that signposts never fail silently.
- **Monte Carlo PDEs directly on polygon soups.** Walk on stars with generalized winding numbers instead of a clean
  inside / outside test, without a prior repair (needs Phase 5 #5, #6).
- **Geometry APIs for coding agents.** A benchmark of mesh / CAD tasks solved by agents through `g3cli` / MCP, and
  which API patterns (result codes, `NotCleanReason`, options objects) actually help them.
- **Showcase domains with error bounds.** Terrain: DEM → TIN with guaranteed error, exact cut / fill volumes (further terrain work,
  berms, GeoTIFF, a showcase: later, the plan is parked, owner 2026-11-17).
  Orthotics: geodesic cut lines, wall thickness, feature-preserving offsets.

#### Hard open problems (candidates for a stronger model)

Must-win for a stronger-model investigation (owner 2026-11-10, corrected; status 2026-11-17): 9 (scale-free repair; Fable
design note, started 2026-11-10; study 2026-11-17: no-go for a larger effort, bugfix F1 done (#1101), study #1095; F2 not now, owner 2026-11-17), 3 together with the leads of 1 (D1 has merged;
the Fable research session of 2026-11-12 ended with the research note of #721, closed unmerged 2026-11-15: 1 has no guarantee, its plateau variant stays a design; 3's
open parts are b to d below), 11 (the proof part: study #776, probes #786 / #810, stage 0 analyzer rules #871 merged, issue #859
closed 2026-11-15; stage 1, the exact building blocks as a closed world, is merged, #1076). Useful, not must-win: 10, 12 (12 largely
addressed, see there). Done: 2 (D1, #513, merged 2026-11-11 as Boolean 2.1), 13 (DC options A and B, #552 and #572), 8 (fixed; Antipodal;
open operands are classified per piece, #528), 14 (closed 2026-11-17, parked as owner options), 4 (answered by the sharp-feature
study 2026-11-12 and the opt-in pass K, #736). Decided: 6 (option D, B reopenable).
Not now: 1 alone, 5 (tet), 7.

Owner 2026-11-09: a new, stronger Fable model is available. The problems below are the ones the known levers did not
solve or that stopped at a stop rule, a fundamental limit or a design question. A Fable session may take one of them
up *selectively*, as a bounded investigation:
- it reads the linked notes first and does not repeat a closed measurement;
- it starts with a prior-art check (papers only; the licence rules of CLAUDE.md hold) and an upper bound or a
  falsification run on real data;
- it ends with a design note and a recommendation to the owner, not with library code;
- building follows the normal process (tiers, review, mutation), on the model the task needs.

Ordered by expected value for the library.

1. **Practical 3D snap rounding with a guarantee.**
   - Problem: round exact results to doubles with no new self-intersections, bounded displacement and practical speed.
   - Tried: `SafeRounding` verifies and repairs; option B (Valque-Lazard) closed in #313; Devillers et al. 2018 is
     impractical.
   - Open leads:
     - the certified empty-ball filter (lower distance bound from a completed BVH search);
     - ideas 1 and 3 of #368;
     - Z3 as the rule checker (see "Open research questions" above).
   - Why a stronger model: proof-level reasoning over cascades of moves and termination.
   - Payoff: exact booleans, repair and tet meshing at once.
   - Spike 2026-11-22 (owner go; [SNAP_ROUNDING_3D_GUARANTEE_2026-11.md](../research/SNAP_ROUNDING_3D_GUARANTEE_2026-11.md)):
     Devillers et al. 2018 read in full and its upper bounds measured on generated inputs, nothing built. The scheme
     proves an intersection-free complex, not a clean closed surface (sheets closer than a cell are merged), keeps no
     solid that SafeRounding removes on the generated sets, and its global form needs at least 16 to 258 times the
     triangles on ordinary results (0.5 to 0.9 √n on a fine grid). The valid thin slabs SafeRounding drops when rotated (pipeline audit,
     #1304) stay clean and unchanged when its removal rule is switched off: a rule decision, not a rounding one (the
     small cube of that audit is lost to the degenerate-area test instead). Leaning: no build. Stopped (owner 2026-11-22): SafeRounding stays, the per-result certificate documented.
   - Study 2026-11-22 of #1216 and plan #1259 ([ROUNDING_THIN_SOLIDS_2026-11.md](../research/ROUNDING_THIN_SOLIDS_2026-11.md),
     no library code): SafeRounding removes a closed component that is thinner than 1e-5 of the diagonal and has an
     edit anywhere (2976 of 2976 such components on 3 529 procedural cases, 0 of 732 without an edit); the issue's
     sheet goes for two contractions of 7.6e-11, and the thinnest sheet kept moves by seven orders of magnitude with
     the frame. 463 of 1106 thin solids of the inputs are lost. Candidate "below 4 ulps, or still defective, or
     changed in volume by more than a factor 2" returns 324 of them, leaves no new result not clean on the measured
     sets and has one threshold in every frame; the other 139 are mangled by the degenerate-area test (a separate question). #1259: no-go (a grid
     rounding would lose 439 of the 463 again). Decided 2026-11-22 (owner): that rule with K = 4 ulps and the
     factor 2; a removal of only components below K ulps stays clean and is reported, any other removal makes the
     result not clean (amended in the build: not clean only from 256 ulps and 1e-3 of the bound, the removal stays at 4). Built in the PR of #1216 (`MeshRoundingRepair`, the exact comparisons of #1191 with two
     integer helpers; every removed component listed); the opt-out follows as a separate PR.
   - Status (2026-11-12, owner; ended 2026-11-15, #721 closed, see the plateau variant below): taken up together with item 3 by a Fable research session
     (session_01AaGT59a53nRKYCZvxKB6Vt): falsification run on real rounding traces first, candidate rules as lemmas
     checked with Z3, ends with docs/design/SNAP_ROUNDING_3D.md and a recommendation; no library code.
   - Result (2026-11-12, research note [SNAP_ROUNDING_3D.md](../design/SNAP_ROUNDING_3D.md), #721, with item 3): no
     guarantee found (literature: Diazzi et al. 2023 call it unsolved). The empty-ball filter is closed (the pair tests
     it could clear are 8 % of the rounding in the median); its directional form (a separating-axis prefilter, lemma
     checked with Z3) is correct and gains −1.6 % in a real A/B, not built. Idea 3 survives: after D1 a random search
     over representable positions with the triangles unchanged makes 29 of the 35 generated leftovers clean within the
     drift left (15 with single-vertex moves that each improve). On the real leftovers (the 5 operations of the D1
     cohort that the rounding leaves) single-vertex moves that each remove a defect make 4 of 5 clean. Owner
     2026-11-12: built in its simple variant (enumerated single-vertex moves that each remove a defect) as the position
     search of #755 (merged 2026-11-13, [SAFE_ROUNDING.md](../design/SAFE_ROUNDING.md) section 9).
   - Plateau variant (2026-11-15, the note's section 10; a design, no library code): chains of single-vertex steps
     that keep the defect counts, committed only when a step removes a defect and rolled back otherwise; termination,
     the bound and the counts checked with Z3 (`tools/Z3Pilot/plateau_search.py`, 9 mutants SAT). Probe on what the
     rounding leaves today: 1 of the 16 239 cohort operations (838003 difference; clean in 2 of 3 seeds at a budget of
     2 000 evaluations), no clean result on the Thingi10K 400 self-unions (34 with a defect left by the rounding, all
     open or with contacts; 21-25 of 31 lose their degenerate triangles, an upper bound), 3-9 of the 19 generated
     leftovers the rule reaches (today's rule: 0). **Recommendation: no-go** (the gain on real results is one operation,
     the cost a rollback inside the repair at tier L; rounding-clean results are bit-identical either way, so nothing
     depends on it). **Owner 2026-11-15 (through the coordinator): no-go, no three-day spike; the rule stays a design.** No guarantee found; problem 1 stays open as a guarantee.
2. **D1: SafeRounding's additive drift budget runs out in clusters.**
   - Cases: 20 of the Boolean 2.0 unclean ops, and the 23 / 5 triangles left on 119829 / 119830, where the smallest
     rejected edit needs 1.01 times the bound.
   - Needed: a tighter drift accounting, stated as a lemma and checked with Z3 before it is built.
   - Status: started 2026-11-09 (owner) as a Fable research session (session_01AaGT5BXr9voD6SYy7KhQDs): design note
     docs/design/SAFE_ROUNDING_D1_DRIFT.md, the lemma checked with Z3, an upper bound on the D1 cases; no library code
     ([exact-boolean.md](exact-boolean.md), D1 order).
   - Result (#503, 2026-11-09): the reference rule (per-triangle anchors and carried bounds, ghosts for collapsed
     triangles; never stricter than the apex rule) checked with Z3 (`tools/Z3Pilot/drift_reference.py`: 7038 scripts on
     tiny configurations UNSAT, 16 mutants SAT, 7 pinned counterexamples; note
     [SAFE_ROUNDING_D1_DRIFT.md](../design/SAFE_ROUNDING_D1_DRIFT.md)); prototype on 75 ops of 25 models: 23 with
     degenerate triangles left on master, 5 with the rule, 0 newly unclean; 7 of the 12 FINAL-1 regressions cleared,
     the other 5 are not budget cases (single edits above the bound or no edit). **Owner 2026-11-10: build it** (owner
     2026-11-10, to save budget: a new Opus session builds from the hand-over in the design note, tier L; the Boolean
     session reviews; a short fresh Fable review of the diff against the lemma only if review or cohort run flag something), gate: the 16 239-op cohort run on the runner after
     the Boolean 2.0 confirmation run; ships as Boolean 2.1 (2.0 is signed off on the 79a2c1ab confirmation run).
   - **Done:** merged 2026-11-11 as 69f13be3 (#513, counted as Boolean 2.1), after its 8 rounding mutation shards passed
     ([exact-boolean.md](exact-boolean.md)).
3. **Rounding cost: box-neighbour enumeration and linear setup** (restated 2026-11-12, owner; before: "rounding cost on
   large or rotated results").
   - Measured before (2026-11-01 to 11-08, out of date since #327, #335, #397, L1, the dirty tree and D1):
     - SafeRounding was 72-86 % of a resolve on rotated inputs ([hotspots.md](hotspots.md));
     - rounding a 520k-triangle result cost 3-5 s; 519511 / 1517923 are documented exceptions to the 5 s target.
   - The architecture survey (EMBER, BSPs, Cherchi 2022, Manifold, Lévy 2024) found no candidate that produces doubles
     with a no-intersection guarantee.
   - Result (2026-11-12, [SNAP_ROUNDING_3D.md](../design/SNAP_ROUNDING_3D.md)): the figures above are out of date.
     On master 46529be the rounding is 1-69 % of a boolean on 33 rotated operations (median 23 %); 519511 union 4.7 of
     17.0 s. Clean large results: the first search is the largest part (59-98 % of it on 519511, 1517923 and 668056, 22-43 %
     on 1063860), and it is the enumeration of 20-355 box neighbours per query triangle (long thin triangles on tilted
     faces), not exact arithmetic. Dirty rotated results: the
     evaluations, and on 1368057 / 42327 union work after the evaluation limit. No sub-linear scheme: edits are local
     already, the first search is linear in the rounded triangles. Found: stopping the passes at the limit gives
     rounding −33 %, booleans −9 %, 33 of 33 hashes identical (changes `SmallestRejectedDrift`; owner decision, option
     1 of the note); `near` is 14-56 % of the rounding where edits are evaluated (not diagnosed).
   - The old question (a rounding scheme sub-linear in the result size, by an incremental search or certified
     clearances) is answered: no, and the certificates do not pay (the note, sections 5.1 to 5.4).
   - Boolean speed work stopped (owner 2026-11-16, [exact-boolean.md](exact-boolean.md)): (b) to (d) below are not scheduled.
   - Open now: (a) done: the passes stop proposing at the evaluation limit (#725, merged 2026-11-12; the drift-only
     variant was measured and dropped, the note, section 5.5); (b) the box-neighbour enumeration of the first search on results with long thin
     triangles (a join of the rounded triangles against all, tree quality); (c) the cost of `near` in the evaluations;
     (d) the tree and the setup over all triangles where few are rounded.
   - Study 2026-11-22 (owner go; [ROUNDING_COST_2026-11.md](../research/ROUNDING_COST_2026-11.md); options with the
     owner, nothing built): re-measured on `57623890`, the rounding is 3-77 % of a boolean on the 33 operations (median
     22 %, 26 % of the sum). Upper bounds end to end: first search −5.5 % (−31 % on a procedural thin-triangle set),
     `near` −8.9 %, tree and setup −1.5 %. (b) is two thirds to four fifths pair tests on box hits, not their
     enumeration; the separating axes of section 5.3 computed once per triangle give −3.5 % of 48 operations (−8.9 % on
     the thin set), hashes the same; split-clipped sub-boxes lose (+3.5 %), k-DOPs are weaker. On 102375 the Morton
     tree visits five times the nodes of a median split (probe: −5 to −26 % on its booleans; not diagnosed). (c) the
     linear list of `near` is its largest part; keeping its boxes gives −17.7 % of the rounding on the 24 operations
     with many evaluations, hashes the same. (d) is lever 1a, below 2 %.
4. **Sharp features (concave creases) in the alpha wrap, for tet meshing on CAD parts.**
   - The concave crease error is set by the empty α-ball: 4.7δ against the α limit (α+δ)/sin(θ/2) − α.
   - Closed without gain:
     - feature quadrics in the Reducer;
     - crease-aware Steiner points.
   - Only a locally smaller α (option 4) or a dual-contouring post-pass (lever 6, measured 2026-11-09, result below) can change it.
   - Open, if lever 6 does not reach it: a provably valid feature recovery (manifold, no self-intersection, angle
     bounds) on top of the wrap.
   - Study 2026-11-22 ([PROVABLE_SHARP_WRAP_STUDY.md](../research/PROVABLE_SHARP_WRAP_STUDY.md), plan #1280; options with the
     owner): validity is an invariant of exactly checked moves, splits and flips (pass K has it up to four small gaps, without the band);
     recovery has no a-priori proof on a wrap. Upper bound on 65 procedural CAD-like cases: K covers 0.945 of the
     mitered-offset creases within 0.25 offsets (oracle 1.0), corners 0 -> 0.81-0.86 with one checked move; soups get no
     features (0.00, welding restores the clean result), overlapping boxes 0.80-0.82 against 0.94-0.96 with the union's
     creases given; the direct mitered offset is valid on 64 / 65. Leaning: write the
     validity theorem, cheap levers into #1237, no weighted-Delaunay wrap.
     Option 1 built 2026-11-22 (owner go): [ALPHA_WRAP_FEATURE_VALIDITY.md](../design/ALPHA_WRAP_FEATURE_VALIDITY.md), the theorem
     with its proof and one test per premise; the pass now refuses an operation next to a degenerate triangle and decides
     the non-degeneracy of new triangles exactly. The band stays open; option 2 comes with #1237, option 3 is not decided.
   - Tet meshing stage 1 waits for it ([alpha-wrap-and-repair.md](alpha-wrap-and-repair.md), Alpha Wrap 3.0 lever 6).
   - Lever 6 result (2026-11-09, #498, 20 T1 + 6 procedural CAD solids, medians against today's pipeline A): only
     B (dual contouring on the winding number) is really sharp (edge Chamfer 0.22, edge F 0.98 against 1 / 0.61),
     but it lies on the input (no offset), has no angle control (triangles > 170°), one self-intersecting result and
     about 3x the time; the C vertex post-passes keep every guarantee but reach only 17-42 % of B's Chamfer gain
     (vertices move, edges do not follow the crease). Owner 2026-11-09: a study of *why B fails* and of a hybrid
     (wrap guarantees with DC creases, e.g. an offset level set, crease-locked angle repair, DC only in crease
     regions) is wanted later, on the strongest model; the C flip prototype waits for it.
     Flip prototype (owner 2026-11-09): not built now. First the fTetWild black-box comparison (JOB-2 on
     runs/tet-meshing) decides whether tet meshing goes on; only then a 2-3 day upper-bound probe on the 6 CAD solids
     (ideal crease-aligned flips and splits, without the exact checks). Below 70 % of B's Chamfer gain the flip path is
     dropped in favour of the B hybrid / intersection-free DC; above it the 1-2 week build is justified. #498 (probe
     harness and results) merges as measurement and docs.
     Sharp-feature study (owner 2026-11-12, branch runs/sharp-features, master 30099f6): the 70 % rule above is
     replaced. Chamfer against the input is the wrong reference for an enclosing result: with an offset, the miter line
     of a 90° crease lies 1.41 offsets from the input edge, so no offset result can reach B's 0.70 (B has no offset).
     The flip / split path is now judged on references an enclosing result can reach: concave crease length within
     1 offset of the miter line, edge F at 0.1 %, crease normal error (as mitered-offset work compares against the
     offset surface, not the input). K (a Kobbelt / EdgeSharpener-style pass on the wrap: plane snap, crease snap, edge
     splits and flips, every move exactly checked) passes: T1 KR edge F 0.61 -> 0.88, crease normal 14.7° -> 4.6°,
     concave within 1 offset 0.02 -> 0.75, 20/20 clean, 0 input crossings, 0.72x triangles, +1.1 s; on the procedural
     CAD solids 0.995 / 0.03° / 0.98. Why B fails: self-intersection fixed on master (#552/#572), angles fixable with
     SimplifyWithin's guard, no offset (inherent to the winding-number field), time (inherent to the uniform grid).
     Offset DC and a local alpha are dominated by K. Owner 2026-11-12: build K as an opt-in pass between the wrap and
     SimplifyAlphaWrap (AW3 work, tier M, one PR, exact KeepClearOf input test; prototype patch on runs/sharp-features);
     default on or off after the 800 run; corners and split retries in a follow-up. Separate small PR:
     WindingContouring.PostProcess with the pipeline's quality guard instead of 0.05 (> 170° triangles 17934 -> 52).
     K merged as the opt-in `AlphaWrapFeaturePass` (#736, 2026-11-13); TET_MESHING.md section 13 checks whether its
     surfaces serve tet stage 1. After the 800 run the pass stays opt-in (owner 2026-11-17; recorded in
     [alpha-wrap-and-repair.md](alpha-wrap-and-repair.md), commit 6a90dc22). Corners and split retries stay follow-ups.
5. **Tet meshing quality: sliver removal and a dihedral floor.**
   - Target: minimum dihedral >= 10° on 100 % of the inputs; stage 0 wrap surfaces go down to 12°.
   - Needed:
     - a termination argument for 3D Delaunay refinement with protecting balls near small dihedral input angles;
     - sliver exudation that keeps the bound.
   - The theory is spread over Cheng-Dey-Shewchuk 2012 and needs a design that fits our exact-authoritative points.
   - [design/TET_MESHING.md](../design/TET_MESHING.md).
   - Status 2026-11-15: stages 1 and 2 merged (#775, #821); on the 40 Thingi10K meshes 16 have every tet >= 10° and all 40
     have p01 >= 10° (section 12, #885). The floor on 100 % is still open.
   - 2026-11-17 (TET_MESHING.md section 16): diagnosis of the tets left (all touch the boundary; needles and wedges on short wrap
     edges, local optima, not the exact checks) and the lever, edge splits with roll-back (boundary edges in place) and interior
     edge contraction in stage 2: 36 of 40 with every tet >= 10° (17 on master), worst 6.1° (839690).
   - 2026-11-18 (TET_MESHING.md 17.11, #1072): a rescue phase (more passes, active-set smoothing after Freitag, Jones, Plassmann 1995)
     for meshes with tets left, on by default (owner): 4 of the 6 meshes left at alpha / 40 reach 10° (sample 494 -> 498 of 500);
     38781 and 282598 stay at 9.4° / 9.5°. Exudation not needed.
   - 2026-11-17 (TET_MESHING.md section 17.2): the floor is a resolution effect; at alpha = diagonal / 40 all 40 reach 10°
     (839690 included); a finer default alpha is stage P1 of the production plan (owner decision).
     At the new default (/ 40, section 17.8) 494 of 500 sample meshes have every tet >= 10° (worst 7.12°, 138102).
   - 2026-11-22, spike on the proven floor (plan #1281, [research/TET_DIHEDRAL_FLOOR_SPIKE_2026-11.md](../research/TET_DIHEDRAL_FLOOR_SPIKE_2026-11.md)):
     the 21 procedural inputs all reach 10° (the wrap's boundary angles do not follow the input's creases); a lattice mesher
     (isosurface stuffing) proves 9.31° on every input (10.78° per tet, validity then checked per run) but rounds features and,
     uniform, is at 10 / 69 times the tets still 6.5 / 1.8 times farther from the input; surface chamfering (SIGGRAPH 2026)
     bounds face angles only. Leaning: stop, keep P5(a). Stopped (owner 2026-11-22, option A).
6. **Meshing2D: the small-angle cascade without a weaker guarantee.**
   - Shewchuk's Terminator breaks the circumcentre link but leaves skinny triangles outside the oracle's excuse
     region.
   - The current answer is the exemption up to 60° (#496).
   - Open:
     - a region-based oracle excuse that is provably tight (the floor arcsin(sin(φ/2)/√2) near clusters);
     - or a refinement rule with a proof that keeps more of the bound ([meshing2d.md](meshing2d.md)).
   - 2026-11-22, spike done ([note](../research/MESHING2D_HP6_HP7_SPIKE_2026-11.md), section 1): the exemption of Miller, Pav and
     Walkington 2005 is proven up to 26.45° with a floor of about φ, for circumcentres only; on 96 procedural inputs the library's
     excused triangles are all at the apex or spanning, 3.5 to 4 % of them below that floor. Option 1 done: the oracle reports the
     excused triangles below that floor (`OracleReport.BelowMpwFloorExcused`, #1358; a report, no rule); the crossing case of the
     note (5.47°) is pinned by a test since 2026-11-25. Options 2 to 5 with the owner; the mesher is unchanged.
7. **Meshing2D oracle speed.**
   - Status: the fast oracle stopped at its stop rule (Herne 3.6x the mesher, target <= 2x).
   - Open: a certifying-algorithm design (McConnell et al. 2011) for the remaining parts, coverage under the Q17
     chain rules and the conforming-mode completion witness, with an equivalence argument per replacement.
   - 2026-11-22, spike done ([note](../research/MESHING2D_HP6_HP7_SPIKE_2026-11.md), section 2): a prototype checker of the core
     (coverage, chains, constrained Delaunay) takes 1 to 13 % of the mesher's time where the oracle takes 15 to 477 times on procedural
     inputs; most of the oracle's time there is per-source scans and the exact area, fixable without a certificate. Options with
     the owner; nothing is built.
8. **Open-operand classification in the exact booleans.**
   - Generalized winding numbers on open meshes: a defect found 2026-11-09 (an intersection is empty although
     w_B = 0.86), fixed: open operands are classified per piece (#528, owner decision A, 2026-11-10).
   - The open cohort also has 736 ops > 5 s.
   - Status 2026-11-17: correctness is fixed (#528); only speed remains, and Boolean speed work is stopped (owner 2026-11-16).
   - Speed leads, not scheduled: Lévy 2024-style propagation across intersection curves (phase 1 #428: no propagation now; phase 2, the
     parallel fast-winding build, merged in #501) and a robust, scale-invariant inside threshold for open operands
     (exact Antipodal Method merged in #539; per-patch evaluation L1 merged in #633, 2026-11-12; T5 PR 2 merged in #675,
     2026-11-12; open inputs to the Antipodal Method up to 20000 boundary segments, #766, and its hierarchical boundary
     sum, #813, merged 2026-11-13/14).
   - A stronger-model review of the classification design pays here.
9. **Robust repair at extreme scale disparity (F1b / F1c).**
   - Problem: cleanups relative to all triangles erode or drop far parts. Design note
     [ROBUST_REPAIR_SCALE_FREE.md](../design/ROBUST_REPAIR_SCALE_FREE.md) (#547); option A with guard G merged in #560,
     B stage 0 in #578.
   - Study 2026-11-17 ([ROBUST_REPAIR_SCALE_FREE_STUDY.md](../design/ROBUST_REPAIR_SCALE_FREE_STUDY.md)): **no-go for a larger
     effort**. On 800 Thingi10K meshes, the library's repair run per part gains 2 to 5 strict repairs (7 with degeneracy per own
     component), below the bar of 8 fixed in advance; a global factor on the repair tolerances and a translation to 5e6 gain none.
     No input has a small separable part (box rule: all at least 8.46 % of the scene). Bugfix F1 built 2026-11-17 (section 6.1 of the note; `LostFarPart`, new `LostFarOpenPart` and `LostSeparatePart`): it reports the loss of a separable part
     (inputs of two or more parts; single-part inputs and components lost inside a part stay unreported). Before it, 29 of 54
     procedural scenes lost a small part with `Apply()` true, in three stages: the rounding's tiny test, the repair stage's cleanup
     for open inputs, the post-resolve cleanup. Now 28 are reported; the 29th is a box lost inside its own part, out of scope. The
     corpus is unchanged (0 of 800 flips).
   - The earlier pointer to "183 `robust` misses" is stale: on master 86e94029 the strict misses are 252 of 800 (first 123, holdout
     129), 242 of them Hausdorff; the scale oracles turn at most 2 of those into repairs. (183 is probably 400 - 217 of the holdout run of
     2026-10-25, before the exact resolve stage.)
10. **Envelope-guaranteed simplification at reasonable speed.**
    - `MaxDeviation` is 92-97 % of the Reducer's time; the polyhedral envelope is too slow for the remeshers.
    - The paper's envelope algorithm (Phase 5 #2) is still open.
    - **Spike 2026-11-22** ([research/ENVELOPE_GUARANTEED_SIMPLIFICATION_2026-11.md](../research/ENVELOPE_GUARANTEED_SIMPLIFICATION_2026-11.md),
      `ReducerBenchmark envelope`): a reduction driven by `PolyhedralEnvelope` is guaranteed inside the envelope, but ends at
      1.13-1.93x the triangles of `MaxDeviation` on curved inputs (the ε/√3 shape) and takes 5-98x the time in 5 of 6 runs (1.4x in one). Leaning: no-go
      for the paper's algorithm as the `Reducer`'s check; stopped (owner 2026-11-22). Side finding:
      `MaxDeviation` took 76 s on a flat-faced cube of 4332 triangles; fixed in #1317 (patch bound in the check, also along
      boundaries and creases: 5.8 s, the same meshes at the benchmark tolerances; 0.9-4.3x on the curved benchmark cases).
    - Question: a conservative bound that is cheap enough per collapse and still certifies the ε-envelope; the base for
      the envelope-guaranteed pipeline above ([hotspots.md](hotspots.md)).
    - Related issues: #848 (certify the patch bound of `TriangleDeviationBounds`, for `MeshHausdorffDistance.CertifiedUpper`; owner
      2026-11-18: unparked, implemented, merged; #848 closed 2026-11-19; design note [CERTIFIED_PATCH_BOUND.md](../design/CERTIFIED_PATCH_BOUND.md)); #873
      (coplanar meshes stall at Upper, closed 2026-11-15, fixed in 5e7577c2).
11. **Bit-for-bit determinism across runtimes and CPUs** (net48 / net10, x64 / ARM, parallel paths).
    - Needed: a systematic method to prove which paths are reproducible (not only test them), as a basis for
      certification use.
    - Status 2026-11-17: proof study (#776), schedule adversary and runtime probes (#786, results #810), stage 0
      closed-world analyzer rules for the exact kernel (#871) merged; #859 (stage 0), #789 (seeded `ExactPoint3` hashes), #803 / #804
      (net48 / net10 audits) closed (2026-11-15 / 2026-11-16). Stage 1 (the exact building blocks as a closed world): merged (#1076).
      The net48 / net10 runtime comparison is the local issue #929 (open).
12. **Mutation-testing cost of the rounding module.**
    - A full rounding run took up to 5 h per part; the 19-term filter would need about 11 parts.
    - Question: a sound selection of tests and mutants that keeps the kill signal at a fraction of the runner time
      ([platform.md](platform.md)).
    - Largely addressed 2026-11-13 to 2026-11-15: `tests/mutation/narrow_tests.py` and `coverage_select.py` (a test cover per
      shard), incremental runs (`incremental.py`, the changed lines against the master baseline) and the rounding shards split
      into 13 parts (`tests/mutation/stryker-mesh-rounding-*.json`); see [platform.md](platform.md).

13. **Intersection-free dual contouring in general. Done: options A and B merged (#552, #572, 2026-11-10).** (owner 2026-11-09; probably within reach of Opus, since it is
    mostly literature and engineering, not a new proof). `mesh_generators/DualContouring.cs` (manifold DC, Schaefer et
    al. 2007, QEF vertices) and `mesh_ops/WindingContouring.cs` (DC on the winding number, with a self-intersection
    check after the fact) can produce self-intersections. Wanted: a contouring that is self-intersection-free by
    construction or by a local exact repair, keeps the QEF sharpness where it can and reports where it cannot.
    Papers to start from: Ju & Udeshi 2006 (intersection-free contouring on an octree grid), Schaefer, Ju & Warren
    2007 (manifold DC), Nielson 2004 (dual marching cubes), and newer DC variants (papers only, licences as usual).
    Serves B above, `WindingContouring`'s repair use and later TPMS / implicit inputs.
14. ~~**Remesher: a cheaper exact `RejectInvertingPasses`.**~~ Closed 2026-11-17
    ([INVERSION_GUARD_SNAPSHOT.md](../design/INVERSION_GUARD_SNAPSHOT.md)): the copy is at most 8.6 % of the run (about 10 %
    with its garbage collection), so no realistic replacement of it reaches 10 %; the combinations with a higher
    ceiling (component labels kept through the edge operations, plus an undo log in `DMesh3` or reused snapshot
    buffers; above 10 % in only 4 of 9 configurations, 3 of them `RemesherPro` on two procedural inputs of up to about
    75k triangles) are parked as owner options.

Not on this list: problems with a measured, working lever or a bug fix in progress and no open design question.

### Open for the future (2026-11-17)

Done and removed from this list (status 2026-11-17): #804 (#973, closed 2026-11-16), #866 / #940 (documented limit, closed 2026-11-16),
#886 (ARAP and biharmonic merged, #896 / #897, closed 2026-11-16), #944 (stage 3 built, the rest not built by the stop rule, closed
2026-11-17), `CoreMath` `Acos` / `Tan` (#1060, used by the terrain slope design in #1066), #721 closed (the plateau variant of the position search stays a design: no-go, owner 2026-11-15), #859 (determinism stage 0) and its obligations #789 / #803, #873 (#941), #869
(geodesic oracle), contouring certificate stages 2 and 3 (#925, #935, #946), #887 closed (screened Poisson deferred,
owner 2026-11-15), CCD broad phase with sub-step boxes (#945).

1. Hard problem 11, determinism proof: stage 1 (the exact building blocks as a closed world, merged in #1076; O2-O5 plan #1240; stage 2 plan #1241; umbrella plan #1286), then the net48 / net10 measurement (#929, local, open).
2. Tet meshing: a dihedral floor of 10° on 100 % of the inputs: 494 of 500 sample meshes at the new default alpha diagonal / 40 (#1073,
   TET_MESHING.md 17.8; 36 of 40 on the earlier 40-mesh set, section 16); the rescue lever (#1072, 17.11) lifts 4 of the 6 left (498 of 500); 38781 and 282598 stay at 9.4° / 9.5°; sliver exudation not needed by the diagnosis (HP 5 / P5(b) study, plan #1281).
3. ~~#866 / #940~~: `MeshSweepCollision` on the 1M-triangle ToI frame; closed 2026-11-16 as a documented limit (owner) after the
   pre-filter #977 (serial 23.5-24.9 s).
4. Contouring topology certificate: stage 3 built (#944, closed 2026-11-17); refinement for the thin features not built by the stop
   rule (upper bound one run). Options B and C only after a reviewed proof (plan #1289).
5. #848: certified Hausdorff upper bound (patch bound); hard problem 10, the envelope algorithm (Phase 5 #2; plan #1288). Design note and upper-bound measurement 2026-11-16 ([CERTIFIED_PATCH_BOUND.md](../design/CERTIFIED_PATCH_BOUND.md)): 61-100 % fewer subdivisions on reduced meshes against their originals; recommendation go for a filtered-double design (spike first). Owner 2026-11-16: parked until a use case; **owner 2026-11-18: unparked, implemented** (merged, #848 closed 2026-11-19; `certified_patch_bound` and `CertifiedDet3`, design note section 10: subdivisions -61 to -100 %, time -28 to -95 % on the reduced rows).
6. ~~#886~~: ARAP (#896) and biharmonic (#897) merged 2026-11-16, issue closed. Open: the certified biharmonic mode, parked (owner 2026-11-16), gates #980 and #976 ([plan #1265](../plans/geodesics-certified-biharmonic-mode.md)).
7. Hard problem 9 (scale-free repair): study done, no-go for a larger effort; bugfix F1 done (#1101, owner 2026-11-17; F2 not now, [plan #1257](../plans/repair-mesh-robust-repair-f2.md))
   ([ROBUST_REPAIR_SCALE_FREE_STUDY.md](../design/ROBUST_REPAIR_SCALE_FREE_STUDY.md), 2026-11-17, #1095). Hard problem 8 (open operands: correctness fixed in #528, only
   speed and Lévy-style propagation left; [plan #1279](../plans/research-hp8-open-operand-speed-levy.md)): not scheduled, Boolean speed work stopped (owner 2026-11-16); the rounding spike is a no-go (HP 1 plan #1278; HP 3 [plan #1258](../plans/repair-rounding-cost-levers.md); HP 4 pass K follow-ups [plan #1237](../plans/alphawrap-feature-pass-k-follow-ups.md), provable recovery plan #1280).
8. `ContourLoft` stage 2 (several contours per slice, branching, merging, caps, holes): `ContourLoftStack`, design approved 2026-11-19 ([CONTOUR_LOFT.md](../design/CONTOUR_LOFT.md) section 10), merged (#1159, 2026-11-19); holes inside branching groups built in #1197 (owner 2026-11-19, section 10.10); the opt-in `LoweredSaddle` for contained groups built (section 10.11, owner 2026-11-19); cut-group saddles at `BranchFraction` (1c probed, no gain), terminal-with-child, islands in branching holes and the straight skeleton (Barequet et al. 2004, not built: no building block, algebraic events) are documented limits (section 10.11). ContourLoft has no open items.
9. Other draft plans for items in this subpage: TPMS Lidinoid primary-source check ([plan #1245](../plans/tpms-lidinoid-primary-source.md)), TPMS wall-thickness transitions ([plan #1274](../plans/tpms-transitions-wall-thickness.md)), open research questions ([plan #1290](../plans/research-open-questions-metamorphic-agents-showcases.md)).
10. **Parked (2026-11-29, #1796): why longest-edges-first remeshing (S2) loses fidelity on Thingi10K 93370 and 78295.**
   - S2 cuts the adaptive remesh's time on sliver-heavy inputs 3-10x and stays within 15 % of the base's Hausdorff distance on 17 of 20 meshes (better on 11).
   - On 93370 and 78295 it gets 3.7-5.5x the base's Hausdorff distance.
   - [REMESH_SLIVER_OVERSHOOT.md](../design/REMESH_SLIVER_OVERSHOOT.md) section 3c has the numbers.
   - Unpark only with a procedural reproducer of the loss. The benchmark key `curv_order=longest` remains for measuring.
