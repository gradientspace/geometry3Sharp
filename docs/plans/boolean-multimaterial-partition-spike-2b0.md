# Plan: Multi-Material Cellular Complexes (`2B`) & Patch Cell-Graph DFS (`4A-1`) — Spike `2B-0` Passed (Phase 3)

- **Umbrella study:** [EXACT_BOOLEAN_NEXT_PHASE_2026-11.md](../research/EXACT_BOOLEAN_NEXT_PHASE_2026-11.md) (Areas 2B & 4A-1)
- **Kind:** Phase 3 — Spike `2B-0` **done (2026-11-28)**: the `2B` bar is met on the resolvable cases (`51/51`; `51/54 = 94.4 %` overall) and `4A-1` agreed on all pieces, with 2 locked design requirements; formal design spec written at [EXACT_MESH_PARTITION.md](../design/EXACT_MESH_PARTITION.md) (awaiting owner sign-off)
- **Tier:** **L** for the unified `4A-1` + `2B` implementation (touches `mesh_ops/ExactMesh*`, requires formal `docs/design/` spec, bounds/combinatorial review, and full mutation gate).
- **Plan status:** spike done, formal spec [EXACT_MESH_PARTITION.md](../design/EXACT_MESH_PARTITION.md) written and awaiting the owner's sign-off, 2026-11-29 (Berlin; speed stop lifted and two-clause `2B` bar decided by the owner). See [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md).

## Current state (Post-Spike `2B-0`)

- **Why `4A-1` and `2B` are bundled together:**
  - `#1466` ([NARY_UNION_DENSE_2026-11.md](../research/NARY_UNION_DENSE_2026-11.md)) showed per-patch ray casting scales as $\approx 0.28 N k^3$ (64% of 4.6 s at 192 dense balls), and `abc-chained` Step 3 spends `15.4%` in `classification`. While the opt-in `SolidBooleanPipeline.BatchUnion` (`4A-2`) handles dense *pure unions*, pairwise trees are **mathematically invalid** for general n-ary predicates (`AtLeast(k)`, `XOR`), unrounded `ExactMesh`, and **conformal multi-material cellular partitions (`ExactMeshPartition`)**.
- **Spike `2B-0` Part A (`4A-1` Cell-Graph DFS on `dense104` 12..192 balls; uncommitted local scratch probe on `master` `2959dfaa`):**
  - **Exact bit-level agreement:** `mis = 0, unv = 0` across **all 861,508 pieces** at 192 balls!
  - **Iterative DFS itself takes only `50.9 ms`** (single `int[N]` state, zero $O(C \cdot N)$ memory).
  - Curve-level deduplication cut `radial_order` calls from `265,756 → 119,200` (`5,297 ms` vs. `13,574 ms` old winding = `2.6×` faster).
  - **Critical Design Fix #1:** Unfiltered `BigInteger` `ExactMeshBoolean.radial_order` on those 119k degree-4 transverse edges dominates (`5,246 ms`). Adding a **filtered `Orient3d` fast path for degree-4 transverse edges** (1 strict `Orient3d` for opposite-side flat cuts; 4 consecutive strict `Orient3d > 0` as an irreducible sufficient guard for non-flat creases with angles $< \pi$; fallback to general `radial_order` for reflex creases $\ge \pi$, degree $\ge 5$, or ties — proved in `tools/Z3Pilot/boolean_next_phase_spikes.py`) is mandatory to unlock the full ~20–30× speedup!
- **Spike `2B-0` Part B (`2B` Sheet-Decomposed Coupled Rounding — 9 adversarial fixtures × 6 frames = 54 cases, audited with exact `ExactTriangleIntersection`; the bar is stated in the Verdict below):**
  - **RAW double rounding:** `21 / 54` clean (`38.9%`).
  - **Policy R1 (pinned-seam per-sheet `MeshRoundingRepair` with `FixedHard = true`):** **STILL `21 / 54` (`38.9%`) — FAILS ALONE** because triple-junction defects sit at the seam vertices themselves!
  - **Policy R2 (coupled seam-vertex moves across all incident sheets):** **`48 / 48` (`100.0%`)** clean across all 8 non-1-ulp fixtures and **`51 / 51` (`100.0%`)** clean across all resolvable cases (3 of 6 `3mat_1ulp_coplanar` frames also resolved cleanly; overall `51 / 54 = 94.4%`) — including `0.1°` acute dihedral seams, `4mat_quad_spheres` (960 tris, 5 quad corners: `33d/69x → 0d/0x` in 41 ms), `3mat_nested_cut`, `8mat_dense_boxes` (33 sheets, 329 triple edges, 48 quad corners), and **rotated UTM `5.5e6`**!
  - **Critical Design Fix #2:** Diagnostic dumps of the **ONLY 3 leftovers** (`3mat_1ulp_coplanar@s2e-20`, `@s2e+20`, `@UTM_rot`) proved ALL 3 contain **`shared = 3` collapsed double-faces** (two distinct sheets sharing the exact same 3 vertex IDs from a 1-ulp slab collapsing to 0 thickness under double rounding). Combinatorially unresolvable by *any* vertex displacement in $\mathbb{R}^9$ (proved in Z3); `ExactMeshPartition` must either collapse sub-ulp thin cells (`BelowResolution`, mirroring `MeshRoundingRepair`) or refuse honestly with `RoundingNotClean` + `shared=3` witness.

## Verdict: spike passed, with 2 locked design requirements and one open owner decision

- **The `2B` bar (**decided by the owner 2026-11-29**):** two clauses: (1) $\ge 98\%$ clean conformal on the resolvable, non-collapsed junctions, and (2) **100 % honest detection** (`AbsorbThinCells`, or `RoundingNotClean` with a witness) on the collapsed `shared = 3` faces. The spike was run against the single clause $\ge 98\%$ over all cases. What was measured: Policy R2 measured **`51 / 54 = 94.4 %` overall** (below the bar), and **`51 / 51` of the resolvable cases** (including `48 / 48` across all 8 non-1-ulp fixtures); the 3 leftovers are `shared = 3` collapsed double faces, which no vertex move resolves (see Design Fix #2). All figures are on 9 synthetic fixtures × 6 frames, scratch probes. `4A-1` agreed on `861,508` pieces (`mis = 0, unv = 0`) on the synthetic `dense104` family.
- **Phase 3 needs one owner decision before any code:** the sign-off of [EXACT_MESH_PARTITION.md](../design/EXACT_MESH_PARTITION.md) (written, awaiting review and sign-off). (`4A-1` is a classification speed lever inside `ExactMeshBoolean`; the boolean speed stop of 2026-11-16 was lifted completely by the owner on 2026-11-29, so it no longer blocks it.)
- **Z3 scope of the degree-4 fast path:** the proofs (`tools/Z3Pilot/boolean_next_phase_spikes.py`) are on **2D `cross2` projections** of the half-plane order around an edge; the step from there to the 3D `Orient3d` tests of the fast path is **not formalised** (an argument in the design spec, to be reviewed, not a proof).

The spike's two requirements, once the decision above is made:
1. **Filtered degree-4 `Orient3d` fast path** inside `4A-1` radial sorting (keeping full `radial_order` for reflex creases $\ge \pi$, degree $\ge 5$, or filtered ties).
2. **Policy R2 coupled seam-vertex moves + `shared=3` thin-cell collapse / `RoundingNotClean` refusal** inside `2B` Sheet-Decomposed Coupled Rounding (dropping R1-only).

## High-Level Umbrella Outline (See [EXACT_MESH_PARTITION.md](../design/EXACT_MESH_PARTITION.md))

The formal [EXACT_MESH_PARTITION.md](../design/EXACT_MESH_PARTITION.md) spec is written and awaiting owner sign-off before code:
1. **Stage 3A (`4A-1` — Patch-Level Cell-Graph DFS Winding Propagation):**
   - Radial sort ONLY on patch-boundary edges (edges of representative pieces with degree $\neq 2$, agreeing half-edge directions, or differing canonical stack signatures $\Delta$) with connected-chain curve deduplication + **filtered degree-4 `Orient3d` fast path** (fallback to `ExactMeshBoolean.radial_order` on reflex creases, degree $\ge 5$, or ties).
   - Exact per-component anchoring (1 exact `patch_winding` ray per connected cell-graph component — no max-X geometric heuristic).
   - Iterative deterministic DFS with a single `int[nm]` state + $O(1)$ incremental `nonZeroCount` (zero $O(C \cdot N)$ memory!).
   - Activation gate (`nm >= CellGraphMinMeshes` [default 3], `firsts.Count >= CellGraphMinPatches` [default 64], `arr.CulledCount == 0`, `openMeshes.Count == 0 && sheetRole == null`) → `0%` overhead on binary booleans; bit-identical output on `ExactMeshBoolean`.
2. **Stage 3B (`2B` — `ExactMeshPartition`):**
   - Input: `IReadOnlyList<DMesh3> inputs` + `PartitionMaterialRule` (`LowestIndexWins`, `HighestIndexWins`, `ExactOccupancyMask`, or `Custom` with `Func<int[], int> MaterialOf`).
   - Output: exact cellular complex (per-material exact volume intervals `MaterialVolumeInterval`, oriented interface sheets `(BackMaterial, FrontMaterial)`), plus conformal rounded `NTMesh3` export (Policy R2 + `shared=3` collapse/refusal) and per-material watertight `DMesh3` extraction.

## Non-goals

- Do not rewrite `MeshRoundingRepair` on top of `NTMesh3` (use Sheet-Decomposed Coupled Rounding via Policy R2).
- Do not start Tier-L `mesh_ops/` implementation before `docs/design/EXACT_MESH_PARTITION.md` is reviewed and signed off.

## Look before you build

1. Library: `mesh_ops/ExactMeshCells.cs`, `mesh_ops/ExactMeshBoolean.cs` (`radial_order`, `join_pieces`, `patch_winding`), `mesh_ops/MeshRoundingRepair.cs`, `mesh/NTMesh3.cs`.
2. Prior research & literature: [NARY_UNION_DENSE_2026-11.md](../research/NARY_UNION_DENSE_2026-11.md), [LEVY_CLASSIFICATION.md](../design/LEVY_CLASSIFICATION.md), Zhou et al. (SIGGRAPH 2016, *Mesh Arrangements for Solid Geometry*), Da et al. / Wojtan multi-material surface tracking (papers only; no GPL code).

## Acceptance (Spike `2B-0` — SATISFIED 2026-11-28)

- Research report and Z3 proofs committed at [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) and `tools/Z3Pilot/boolean_next_phase_spikes.py`, with clean-rate table across 9 adversarial fixtures × 6 frames (54 cases, Policies R1 & R2), `4A-1` patch-boundary radial-sort timing on 192-ball `dense104`, and a go recommendation for the next step (the formal spec) with 2 locked design fixes.

## Sources and licences

Zhou et al. (2016) paper; internal `ExactMeshCells` / `MeshRoundingRepair`; no external code ports.

## Budget and stop rule

Spike `2B-0` complete (2026-11-28). Next step before code: the owner's sign-off of [EXACT_MESH_PARTITION.md](../design/EXACT_MESH_PARTITION.md) (the speed stop is lifted since 2026-11-29), after review of [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md).
