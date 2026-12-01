# Plans

Work plans for the open items of the board in [OPEN_TOPICS.md](../OPEN_TOPICS.md). Each plan was first held as a draft
PR ("not to be merged as is"); on 2026-11-25 (owner decision, consolidation phase) the plans moved here and the draft PRs
were closed. A plan is a working note, not a contract: it is updated in the PR that does its work, and removed or moved
to [archive](../archive/README.md) when the item is done or dropped.

| Plan | Topic | Former draft PR |
|---|---|---|
| [alphawrap-feature-pass-k-follow-ups.md](alphawrap-feature-pass-k-follow-ups.md) | alpha wrap feature pass K follow-ups (corners, split retries) | #1237 |
| [alphawrap-remove-cgal-wrap-and-second-ref.md](alphawrap-remove-cgal-wrap-and-second-ref.md) | remove `external/cgal_wrap.cpp` and evaluate a second alpha-wrap reference | #1260 |
| [boolean-40-stages-1b-1c.md](boolean-40-stages-1b-1c.md) | Exact Boolean 4.0 stages 1b and 1c | #1254 |
| [boolean-certifying-checker-stage-3.md](boolean-certifying-checker-stage-3.md) | certifying boolean checker stage 3, certified user mode, exact coplanar clip coordinates | #1256 |
| [boolean-differentiable-volumetric-csg.md](boolean-differentiable-volumetric-csg.md) | exact differentiable volumetric CSG (Phase 2 — Spike 3-0 passed; step 1 partly done by #1755; names decided 2026-11-29, steps 2–5 can start) | — |
| [boolean-ember-lever-2.md](boolean-ember-lever-2.md) | EMBER lever 2 — skip self-pairs of certified operands in chained booleans | #1255 |
| [boolean-multimaterial-partition-spike-2b0.md](boolean-multimaterial-partition-spike-2b0.md) | multi-material cellular complexes (2B) & patch cell-graph DFS (4A-1) — Spike 2B-0 passed (Phase 3; needs the sign-off of the not yet written design spec) | — |
| [boolean-provenance-and-attributes.md](boolean-provenance-and-attributes.md) | opt-in attribute & provenance propagation for `ExactMeshBoolean` (Phase 1 — 2A, done by #1764) | — |
| [boolean-scaling-hygiene-and-batch-union.md](boolean-scaling-hygiene-and-batch-union.md) | boolean scaling hygiene (4B-0, done by #1758) & opt-in `SolidBooleanPipeline.BatchUnion` (4A-2, `Auto` route `Sphere ∧ PCA-OBB >= 11.0`); `4C-1` dropped after Spike `4C-0` | — |
| [boolean-speed-program.md](boolean-speed-program.md) | Tier-L exact boolean speed program (post-2026-11-29 stop lift: Phase 0 refresh + `102375` diagnosis, #1630 `4B-1` after #2017, #1047 / HP 8, combined ≥ 10 % serial tail) | — |
| [boolean-speed-work-parked.md](boolean-speed-work-parked.md) | boolean speed work (#1064 levers, normal-cone certificate, ABC chain step 3 lead) | #1253 |
| [boolean-verification-v2.md](boolean-verification-v2.md) | `SolidBooleanPipeline.Verification` v2 & internal certificate hygiene (Phase 1 — 1A + 1B) | — |
| [dc-coarse-first-construction.md](dc-coarse-first-construction.md) | dual contouring coarse-first construction (opt-in sparse grid with implicit bounds) | #1276 |
| [geodesics-certified-biharmonic-mode.md](geodesics-certified-biharmonic-mode.md) | certified biharmonic deformation mode (#976, #980) | #1265 |
| [geodesics-oracle-follow-ups.md](geodesics-oracle-follow-ups.md) | geodesic oracle follow-ups (heat-method tests against the oracle, fragmentation lever) | #1238 |
| [geodesics-rdr-stage-1b.md](geodesics-rdr-stage-1b.md) | RDR stage 1b — true restricted Voronoi cells (Geogram measurement follow-up) | #1266 |
| [meshing2d-fast-oracle-leftovers-stmlf.md](meshing2d-fast-oracle-leftovers-stmlf.md) | 2D meshing fast-oracle leftovers and `stmlf` | #1263 |
| [meshing2d-poly-reader-crossing-segments.md](meshing2d-poly-reader-crossing-segments.md) | `.poly` reader handling of crossing / overlapping segment groups | #1264 |
| [meshing2d-research-items.md](meshing2d-research-items.md) | 2D meshing research items (Terminator, matched shells, grading placement, Chew-2) | #1262 |
| [platform-delete-merged-branches.md](platform-delete-merged-branches.md) | delete merged / superseded remote branches (owner action) | #1252 |
| [platform-dotnet-11-migration.md](platform-dotnet-11-migration.md) | .NET 11 migration (CI leg + optional target evaluation) | #1271 |
| [platform-narrowed-mutation-filters.md](platform-narrowed-mutation-filters.md) | narrowed mutation filters made in CI | #1242 |
| [platform-tests-above-20s.md](platform-tests-above-20s.md) | tests above 20 s in some full runs (#698) | #1243 |
| [platform-third-net48-shard.md](platform-third-net48-shard.md) | a third `net48` test shard in CI | #1272 |
| [quad-stage-3b-follow-ups.md](quad-stage-3b-follow-ups.md) | quad remeshing stage 3B follow-ups (exact flow network, size-field flow, features, boundaries) | #1261 |
| [repair-mesh-robust-repair-f2.md](repair-mesh-robust-repair-f2.md) | `MeshRobustRepair` F2 — prevent silent loss of small separable parts | #1257 |
| [repair-rounding-cost-levers.md](repair-rounding-cost-levers.md) | rounding cost levers (hard problem 3 b-d, #837 lever 2) | #1258 |
| [research-hp8-open-operand-speed-levy.md](research-hp8-open-operand-speed-levy.md) | open-operand boolean speed & Lévy-style propagation (HP 8 — research study) | #1279 |
| [research-open-questions-metamorphic-agents-showcases.md](research-open-questions-metamorphic-agents-showcases.md) | open research questions (metamorphic testing, agent APIs, showcases, sparse SDFs, Monte Carlo PDEs) | #1290 |
| [research-param-p1-collapse-virtual-fans.md](research-param-p1-collapse-virtual-fans.md) | parameterization P1 collapse & virtual fan vertices (research study) | #1285 |
| [solid-boolean-remediation-and-mcp.md](solid-boolean-remediation-and-mcp.md) | agent-native remediation contracts in `SolidBooleanPipeline` + `g3cli` / MCP (Phase 1 — 5A–5C) | — |
| [sources-unread-survey-items.md](sources-unread-survey-items.md) | unread sources survey (permissive libraries, PaMO, RWTH, Minkowski, Sci. Rep.) | #1277 |
| [terrain-perf-roundtogrid-quadtree-uses.md](terrain-perf-roundtogrid-quadtree-uses.md) | terrain §11 performance follow-ups, `RoundToGrid`, and internal quadtree uses | #1269 |
| [terrain-sector-polygons.md](terrain-sector-polygons.md) | terrain sector polygons (E1 exterior distance, S1 sectors, R2 attribution) | #1268 |
| [terrain-slope-blocks-berms-geotiff-showcase.md](terrain-slope-blocks-berms-geotiff-showcase.md) | terrain extensions (slope envelope, 3D blocks, berms, ramps beyond R1, GeoTIFF reader, showcase) | #1267 |
| [tet-p3-follow-ups.md](tet-p3-follow-ups.md) | tet meshing P3 follow-ups (boundary sizing, curvature size field, target element count) | #1244 |
| [tet-p4c-input-conforming-cdt.md](tet-p4c-input-conforming-cdt.md) | Tet P4(c) — input-conforming CDT for clean inputs (owner decision) | #1250 |
| [tpms-lidinoid-primary-source.md](tpms-lidinoid-primary-source.md) | TPMS Lidinoid formula primary-source check | #1245 |
| [tpms-transitions-wall-thickness.md](tpms-transitions-wall-thickness.md) | TPMS hybrid transitions keeping wall thickness (Ren 2021, Gao 2022) | #1274 |
