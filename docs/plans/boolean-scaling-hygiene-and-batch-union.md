# Plan: Boolean Scaling Hygiene (`4B-0`, done) & Opt-In `BatchUnion` Mode (`4A-2`); `4C-1` Dropped

- **Umbrella study:** [EXACT_BOOLEAN_NEXT_PHASE_2026-11.md](../research/EXACT_BOOLEAN_NEXT_PHASE_2026-11.md) (Area 4)
- **Kind:** Phase 1 (`4B-0`, **done by #1758**, merged 2026-11-29) → Phase 2 (`4A-2`); Spikes `4C-0` & `4A-2-0` **completed 2026-11-28**, **`4C-1` dropped (NO-GO)**; `4A-1` cell-graph DFS is bundled with Phase 3 ([boolean-multimaterial-partition-spike-2b0.md](boolean-multimaterial-partition-spike-2b0.md)); `4B-1` linear coplanar BVH is parked.
- **Tier:** S/L (`4B-0`, done: a small hygiene change that touched `mesh_ops/ExactMeshArrangementRegions.cs` and `mesh_ops/ExactMeshArrangement.cs` under `mesh_ops/ExactMesh*`, so it triggered the incremental mutation gate and exact-code review per `AGENTS.md`) + S/M (`4A-2`: the `SolidBooleanPipeline.BatchUnion` field)
- **Plan status:** (the boolean speed stop of 2026-11-16, under which `4A-2` as a speed lever was not scheduled, was lifted completely by the owner on 2026-11-29) `4B-0` done (#1758); `4A-2` implemented with committed 24-case benchmark ([SolidBooleanBatchUnion](../../benchmarks/SolidBooleanBatchUnion/README.md)) and cross-TFM parity tests (`net10.0`, `netstandard2.0`, `net48`), in draft PR for gate review. Updated 2026-11-29 (Berlin). See [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md).

## Current state (Post-Spike `4C-0` & `4A-2-0`)

- **Spike `4C-0` (`abc-chained` post-`#1744`, Actions run `46138598811`, `chunk=0000`, `chains_per_variant=12`, `threads=all`):**
  - Clean chains: `ours` **32/36** all-steps-clean (0 crashes, 0 failures; `77/77` volumes agree with Geogram within `3.4e-11`) vs. Geogram **3/36** (21 crashes) vs. CGAL EPECK **1/36** (27 degenerate, 11 rejected, 6 failed).
  - Speed across all 77 shared steps: `ours / geogram` median **`0.49×`** (Step 1 `0.36×`, Step 2 `0.66×`, Step 3 median `1.58×` yet total wall time `18,865 ms` vs `28,641 ms = 0.66×`).
  - Phase breakdown across all 35 Step-3 chains (`69,225 ms`): `rounding` `33.2%` (dominated by `iud` sub-ulp sliver cleanup where Geogram/CGAL crash), `intersections.intersect` `18.7%` (cross-mesh coplanar pairs; `31.1%` on Step 2), `classification` `15.4%` (directly helped by `4A-1`), `triangulation` `7.9%`, `merge` `7.6%`, `intersections.planes` `7.8%`, while **`intersections.pairs` (cross + self-join combined) is only `2.9%` on Step 3 (`4.6%` on Step 2, `7.8%` on Step 1)**.
  - **Verdict: `4C-1` (content-stamped self-join skip) is NO-GO** — fails its `>= 15%` stop rule by >5×.
  - **Scope of this verdict:** it concerns the `intersections.pairs` phase (cross + self-join combined) on the `abc-chained` workload, Step 3: `2.9 %` of the run. It is a different workload from [boolean-ember-lever-2.md](boolean-ember-lever-2.md) (parked, owner 2026-11-16; measured −24 % at 1 thread and −15 % at 4 on T6-like steps with two certified operands, [EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md](../research/EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md) section 5) and from item 10 of #1774; both stay as they are. This verdict neither confirms nor refutes them. Cross-reference: the EMBER plan points back here.
- **Spike `4A-2-0` (`BatchUnion` density predictor, uncommitted local scratch probe on `master` `2959dfaa`, 24 procedural cases in 8 families; a committed benchmark replaces the probe, see Acceptance):**
  - `batch16` (Morton-ordered groups of 16 + balanced tree) is **3.3×–11.0× faster** on dense packings (`6.4×–11.0×` on the three largest: `dense104_192`: `20,081 → 3,115 ms = 0.16×`; `dense_cyls_96`: `13,818 → 1,696 ms = 0.12×`; `dense_boxes_144`: `30,364 → 2,758 ms = 0.09×`), 100% clean, volume error `< 1e-10`.
  - **Adversarial bug caught:** Naive `aabb_deg` fails on cubic `lattice_216` (`aabb_deg = 18.0`, yet batching is `1.81×` slower); BOTH `aabb_deg` and 4×4×4 `subbox_deg` fail on thin diagonal rods `diag_rods_144` (`aabb_deg = subbox_deg = 140.0`, yet batching is `2.05×` slower!).
  - **Verified fix (`Sphere ∧ PCA-OBB`):** Tight bounding sphere around `ContOrientedBox3.Box.Center` + 15-axis SAT on `ContOrientedBox3` (`containment/ContBox3.cs`) achieves **24 / 24 perfect separation** (`max sparse = 6.0` on `dense104_12`, `lattice_216 = 5.0`, `diag_rods_144 = 5.1`, `helix = 2.8`; vs. `min dense = 11.6` on `dense_boxes_24`, `dense103_48 = 12.4`, `dense104_48 = 14.2`, `dense104_192 = 33.9`), costing only `1–38 ms`.
  - **Verdict: `4A-2` is GO** with locked routing rule `N >= 24 && meanDegree(Sphere ∧ PCA-OBB) >= 11.0`.
- **`#1630` (`4B-0`) — DONE by #1758 (merged 2026-11-29):** `#1744` (`RegionClipping` default ON) left one small review defect: `ExactMeshArrangementRegions.flat_edge` checked `rep[ti] == rep[oi]` only, so equal planes split by `round_key` or overflowing `MaxPlaneCandidates = 8` (both in `mesh_ops/ExactMeshArrangement.cs`) missed region joins (order-dependent, never unsound). #1758 closed it differently from this plan:
  - **Implementation:** `flat_edge` now decides coplanarity of two non-degenerate triangles that share the edge `a-b` by the exact predicate `ExactPredicates.Orient3d(a, b, c, d) == 0` (filtered double, exact adaptive fallback; no `BigInteger` work on non-coplanar edges), followed by the strict opposite-side test `Orient(T, a, b, d) == -1`. The planned lazy `same_plane` fallback behind a normal-alignment prefilter was **not** built.
  - **Shared-plane eligibility filter dropped:** `ExactMeshArrangement.cs` no longer computes `shared[]`/`eligible[]` (the triangles that share an exact plane with another candidate-pair triangle); `build_regions(needed)` takes every triangle that is in a candidate pair.
  - **Tests:** `tests/geometry3Sharp.Tests/ExactMeshArrangementRegionTests.cs` (not `ExactCoplanarRegionTests.cs`). Design note: [COPLANAR_REGION_CLIPPING.md](../design/COPLANAR_REGION_CLIPPING.md).
  - Full linear pair-stage (`4B-1`) remains parked.

## Goal

1. **Stage `4B-0` (done by #1758):** Close `#1744`'s `MaxPlaneCandidates = 8` / `round_key` bucket-overflow gap in `ExactMeshArrangementRegions.flat_edge` so `RegionOf` is strictly operand-order independent. Done with an exact `Orient3d(a, b, c, d) == 0` test instead of the planned lazy `same_plane` fallback (see Current state).
2. **Stage `4A-2` (Phase 2 — Tier S/M, Spike `4A-2-0` passed):** Add the explicit field `SolidBooleanPipeline.BatchUnion` (type `BatchUnionModes`, default `Off`; approved by the owner 2026-11-29; there is **no** `UnionMany` method, and never a silent reroute inside `ExactMeshBoolean`) using the spike-verified `N >= 24 && meanDegree(Sphere ∧ PCA-OBB) >= 11.0` predictor (`1–38 ms`) to stay single-pass on sparse/chain/diagonal-rod inputs and run Morton-ordered `g = 16` batched unions + balanced reduction tree on dense packings.
3. ~~Stage `4C-1`~~ — **Dropped (`NO-GO`)** after Spike `4C-0` measured `intersections.pairs` (cross + self combined) at `2.9%` on Step 3 (`4.6%` on Step 2), failing the `>= 15%` stop rule.

## Scope

- **`4B-0` (done):** `mesh_ops/ExactMeshArrangementRegions.cs` (`flat_edge`, `build_regions`), `mesh_ops/ExactMeshArrangement.cs` (the shared-plane eligibility filter removed), `tests/geometry3Sharp.Tests/ExactMeshArrangementRegionTests.cs`.
- **`4A-2`:**
  - `mesh_ops/SolidBooleanPipeline.cs` (`BatchUnionModes`, `BatchUnion`, `Sphere ∧ PCA-OBB` degree predictor via `ContOrientedBox3` + 15-axis SAT, deterministic Morton spatial ordering, `g = 16` batches + balanced tree, `RouteStep` recording `"BatchUnion"` with batch size and mean degree).
  - `tests/geometry3Sharp.Tests/SolidBooleanBatchUnionTests.cs` (including adversarial `lattice_216` and `diag_rods_144` sparse regressions!).

## Non-goals

- Do **not** silently reroute `ExactMeshBoolean.Union` to a pairwise/grouped tree (keep `ExactMeshBoolean` strictly single-arrangement exact).
- Do **not** build `4B-1` (Region-Proxy 3D BVH + 2D boundary-edge pairing) unless a real corpus/CAD benchmark hits coplanar `intersect > 50%` and `> 10 s`.
- Do **not** build `4C-1` (content-stamped self-join skip) — stopped by Spike `4C-0`.

## Interface

- **`4B-0` (done):** No public API change.
- **`4A-2` (on `SolidBooleanPipeline`, NOT `ExactMeshBoolean`):**
  - `public enum BatchUnionModes { Off = 0, Auto = 1, ForceBatched = 2 }`
  - `public BatchUnionModes BatchUnion = BatchUnionModes.Off;` (default `Off` preserves bit-identical behavior; `Auto` stays single-pass unless `N >= 24 && meanDegree(Sphere ∧ PCA-OBB) >= 11.0`, otherwise runs Morton-ordered `g = 16` batches + balanced tree, documenting multi-pass rounding and triangle count delta in XML docs and `Report.Route`).

## Look before you build

1. Library: `mesh_ops/ExactMeshArrangementRegions.cs` (`flat_edge`), `mesh_ops/ExactMeshArrangement.cs` (`MaxPlaneCandidates = 8`, `round_key`), `mesh_ops/SolidBooleanPipeline.cs`, `containment/ContBox3.cs` (`ContOrientedBox3`).
2. Spike results & prior research: [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md), [NARY_UNION_DENSE_2026-11.md](../research/NARY_UNION_DENSE_2026-11.md), [COPLANAR_REGION_CLIPPING.md](../design/COPLANAR_REGION_CLIPPING.md), [BOOLEAN_COPLANAR_PREDECISION.md](../perf/BOOLEAN_COPLANAR_PREDECISION.md).

## Steps (separate clean PRs per stage)

1. **PR 1 (`4B-0`) — done, #1758:**
   - `flat_edge` uses exact `Orient3d(a, b, c, d) == 0` (replacing the planned lazy `same_plane` fallback with a normal-alignment prefilter), the shared-plane eligibility filter in `ExactMeshArrangement.cs` is dropped, and `ExactMeshArrangementRegionTests.cs` pins >8 distinct planes in one bucket and `round_key` boundary splits (identical `RegionOf` regardless of triangle order).
2. **PR 2 (`4A-2`):**
   - Implement the field `SolidBooleanPipeline.BatchUnion` (`BatchUnionModes { Off, Auto, ForceBatched }`, default `Off`) using the spike-verified `Sphere ∧ PCA-OBB` degree predictor (`N >= 24 && meanDegree >= 11.0`), deterministic Morton sort + `g = 16` batches + balanced reduction tree + `Report.Route` transparency.
   - Add invariance, determinism, reuse, adversarial sparse regression (`helix`, `lattice_216`, `diag_rods_144` must stay single-pass!), and volume-agreement (`< 1e-9`) tests.

## Acceptance

- **`4B-0` (met by #1758):** `RegionOf` is invariant under arbitrary input triangle permutations even with >8 planes per rounded bucket; zero slowdown on non-coplanar spheres (`benchmarks/CoplanarRegionClipping`).
- **`4A-2`:** `BatchUnion = Auto` achieves $\ge 4\times$ speedup on 192-ball `dense104` and dense boxes/cylinders, $0\%$ regression on `helix` 192, `lattice` 216, and `diag_rods_144` (all stay single-pass via `Sphere ∧ PCA-OBB`), closed/clean output with volume matching single-pass to `< 1e-9`, deterministic across thread counts. Further acceptance points:
  - **The `Auto` route is identical on net10.0, netstandard2.0 and net48.** The route rests on a floating-point PCA (`ContOrientedBox3`), the threshold `11.0` and a closest dense case of `11.6` (`dense_boxes_24`; closest sparse case `6.0`), so a last-bit difference of the PCA between runtimes could in principle flip a borderline input. Test: the chosen route and the mean degree on the committed adversarial and dense cases, compared across the three targets (the net48 test project is built in CI), with the margin to `11.0` stated.
  - **A committed benchmark replaces the scratch probe** (`benchmarks/`, with the 24 cases of Spike `4A-2-0` or procedural equivalents and before/after numbers in its README); the figures in this plan and in the spike note stay labelled as scratch measurements until then.
  - **The `2^k` scales of `Similarity.All()` give bit-identical results** (route, `Report.Route` data and the result mesh); the other similarities are checked within a stated tolerance (CLAUDE.md invariance rule).

## Sources and licences

Internal exact arrangement, `ContOrientedBox3`, & pipeline; Manifold `BatchBoolean` cited conceptually from public docs only (no code ports).

## Budget and stop rule

- `4B-0`: 0.5 day (Tier S/L — small hygiene change touching `mesh_ops/ExactMesh*`, exact-code review + incremental mutation gate).
- `4A-2`: 1 M session.
- `4C-1`: **Stopped by Spike `4C-0`** (`intersections.pairs` = 2.9% on Step 3 < 15% bar; scope of that verdict: see Current state).
