# Plan: Exact Boolean Speed Program (Post-Stop Lift)

- **Board row:** [OPEN_TOPICS.md](../OPEN_TOPICS.md) §4 "Parked or on hold by owner decision", row "Boolean: all speed work (#1064 levers, normal-cone certificate, ABC chain step 3 lead)" (see also [boolean-speed-work-parked.md](boolean-speed-work-parked.md), [repair-rounding-cost-levers.md](repair-rounding-cost-levers.md), [boolean-ember-lever-2.md](boolean-ember-lever-2.md), [research-hp8-open-operand-speed-levy.md](research-hp8-open-operand-speed-levy.md))
- **Kind:** Tier-L umbrella execution plan (the 2026-11-16 boolean speed stop was lifted completely by the owner on 2026-11-29; each track starts with an upper-bound measurement before any library code)
- **Tier:** **L** (touches `mesh_ops/ExactMesh*.cs`, `mesh_ops/ExactPlanarSimplify.cs`, `TriangleBoxTree`, and/or exact predicates / error bounds: design doc + proofs, independent exact-code & bounds review via [REVIEW_CHECKLIST.md](../REVIEW_CHECKLIST.md), incremental mutation gate on affected shards, invariance over `Similarity.All()`, reuse, determinism, and order-balanced median-of-5 A/B benchmarks on normal stratum and tail)
- **Plan status:** draft, updated 2026-12-01 11:45 (Berlin) after assessment of `#2032`; reconciled against `master` `a9f483d5`.
- **Related issues:** `#1630` (capped cylinder + 2-ulp shift doubling growth), `#1047` (Thingi10K `42327` + rotated copy, 20 s rule).
- **Guarantees (non-negotiable):** Exact on arbitrary `double` inputs, clean rounded output (`NotCleanReason == None` where clean today), bit-for-bit determinism (serial == parallel, cross-run, `2^k` scale invariance), raw self-intersecting soups handled by default, upstream `1.0.324` API compatibility.
- **Process discipline ([AGENT_WORKFLOW.md](../AGENT_WORKFLOW.md) §§2, 3, 8):** Every speed lever starts with an upper-bound measurement naming its stratum, commit SHA, and cost boundary (self-time vs GC/allocation), and must clear the **≥ 10 % bar** (the 5 % exception applied only to `#1782`). One PR per accepted feature (clean commits, never stacked PRs). A stop ends the design, not the search.
- **Scheduling & concurrency gate:** PR `#2017` (`feat/exact-mesh-partition-2b`) is currently open in the exact core (`ExactMeshArrangement*`, `ExactMeshBoolean*`). No stacking on `#2017`, and at most 2 Tier-L PRs in flight at once: **Track 1 (and any exact-core code track) starts only after `#2017` merges.** **Phase 0** is measurement-only (no library edits) and can start immediately.

---

## 1. Reconciliation: What Already Landed on `master` Since 2026-11-22

Before scheduling work from [EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md](../research/EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md) (written 2026-11-22 on `ed93ef26`) or the last `#1047` diagnosis (2026-11-24 on `ec01c61b`), several ranked levers and related speedups are **already merged** on `master` (`a9f483d5`):

| Item | Origin | Status on `master` (`a9f483d5`) | What remains open |
|---|---|---|---|
| **Lever 3x** (per-block skipped-exact counter in `MeshRoundingRepair`) | Speed levers Rank 1 | **Merged** (`4b7fb07e`) | Closed |
| **Lever 1a, step 1** (lazy full tree in rounding first search) | Speed levers Rank 2 | **Prototyped & stopped** (`#1322`, `#1323`, owner 2026-11-22: 0 % on seam unions with edits because first `improves()` → `near()` builds full tree) | Dropped |
| **Lever 1a, step 2** (rounding setup scans) | Speed levers Rank 3 | **Merged** (`3f24489a`, 2026-11-29): part (a) lazy measurement from flat record kept (−7.7 % at 1 thr / −3.5 % at 4 thr on seam union); parts (b)–(d) dropped below bar ([BooleanComparison README](../../benchmarks/BooleanComparison/README.md#rounding-setup-scans-rounding-setup-lever-1a-step-2-2026-11-29)) | Closed under bit-identity |
| **Rounding cost options 1 & 2** (separating axes + cached pending boxes in `near`) | [ROUNDING_COST_2026-11.md](../research/ROUNDING_COST_2026-11.md) §9 | **Merged** (`#1406`, `eb83b7d6`: −10.4 % rounding on dirty ops; −32..−45 % repair on thin-triangle cases) | **Option 3** (`TriangleBoxTree` Morton diagnosis on `102375` — folded into Phase 0) and **Option 4** (leveled changed tree — parked) |
| **`#1630` Coplanar fans** (Option A stack walk + Option E' `RegionClipping` + `4B-0` exact lean regions) | [COPLANAR_REGION_CLIPPING.md](../design/COPLANAR_REGION_CLIPPING.md), `#1708`, `#1744`, `#1758` | **Merged & ON by default** (`RegionClipping = true`). S ring 481 dropped **40×**: 55.4 s → 27.5 s → **1.40 s**; pieces now linear (`×2.0`) | **Open (`4B-1`):** wall time still grows **`×2.6–×3.9` per doubling** (missed `≤ ×2.5` gate; ring 961 = 5.3 s) due to `O(n²)` coplanar pair clipping/recording (**Track 1**) |
| **Dense n-ary classification (`4A-1`)** (patch cell-graph DFS + degree-4 `Orient3d` fast path) | `#1964` (`50e07fa1`) | **Merged** | Closed |
| **ABC chain Step 3 (`#1253` Lead 3 / `4C-0`)** | [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) §1 | **Diagnosed** (run `46138598811`): `intersections.pairs` = 2.9 % (`4C-1` self-join skip **NO-GO** on ABC chains); `rounding` = 33.2 %, **`intersections.intersect` (coplanar pairs) = 31.1 % Step 2 / 18.7 % Step 3**, `classification` = 15.4 % | Directly intersects **Track 1 (`4B-1`)** |
| **`#1047` (Thingi10K `42327` + rotated copy, 18–26 s)** | Issue `#1047` | **Stale baseline** (last measured 2026-11-24 on `ec01c61b`, before `#1708`, `#1720`, `#1744`, `#1758`, `3f24489a`, `#1964`). Last 4-thr breakdown: `classification` 7.13 s (`open_pass` 4.08 s, `stacks` 2.28 s), `rounding` 4.56 s (budget-capped), `triangulation` 3.66 s, `merge` 2.00 s, GC 2.4 s | **Phase 0 refresh → Track 2** (if still near/above 20 s) |
| **Lever 3 (serial tail)** | Speed levers Rank 4 | **Not built** (16.5 % of T6 at 4 thr; combined ceiling ~−12 % at 4 thr, more at 12 thr) | **Track 3** (evaluated as one combined ≥ 10 % lever, else dropped) |
| **Lever 2 (EMBER certified operands)**, **Lever 1b (pass-through)**, **Normal-cone self-join** | Ranks 5, 6, `#1253` Lead 2 | **Not built** | **Track 4 (conditionally gated)** |

> **Important:** Neither **T6** nor **`#1047` (`42327`)** has been measured on `master` after `#1708`, `#1720`, `#1744`, `#1758`, `3f24489a`, and `#1964`. Starting with a fresh Phase 0 baseline prevents chasing stale shares and immediately shows whether `#1047` still breaches the 20 s rule on 4 cores.

---

## 2. Phase 0 — Fresh Post-`#1964` Baseline, Upper-Bound Refresh & `102375` Diagnosis (Gate Before Any Code)

- **Goal:** Establish reproducible, post-`#1964` phase breakdowns and upper bounds across all four strata — plus the `102375` `TriangleBoxTree` Morton diagnosis — before opening any implementation PR.
- **Scope:** Read-only benchmark runs and scratch probes only (no library edits). Can run immediately without waiting for `#2017`.
- **Commit & data handling:**
  - Phase 0 **must record the exact `master` commit SHA** it measured on (at least `a9f483d5` or newer).
  - **Thingi10K inputs (`42327`, `102375`, T6)** are fetched at run time into a scratch directory and are **never committed** (`CLAUDE.md`). For reference numbers destined to be committed into the repository, measurements can be executed on a **GitHub-hosted runner** for reproducible machine timings.
- **Strata & commands (`DOTNET_TieredPGO=0`, warm, median of 5 where fast, 3–5 single processes for `#1047`):**
  1. **`#1630` doubling series** (`dotnet run --project benchmarks/CoplanarRegionClipping -c Release -- --rings 61,121,241,481,961 --reps 3`, 1 and 4 threads): confirm current doubling factor and isolate `intersections.pairs` + `intersections.intersect` + `prepare_touched` (ghosts) share.
  2. **`#1047` (`42327` + rotated copy)** (`BooleanComparison profile --safe-rounding` and `run`, 4 cores, 5 processes): check current median/max wall time against the 20 s rule, and measure current shares of `classification.open_pass`, `classification.stacks`, `classification.winding`, `rounding`, `triangulation`, `merge`, `assembly`, and GC pauses (self-time vs GC).
  3. **Seam stratum** (`BooleanComparison seam-levers --k 96 --half 3,12,48 --repeat 3`, 1 and 4 threads) and **T6** (294 ops, 1 and 4 threads): refresh the combined serial-tail share (`ExactPlanarSimplify`, `assembly.vertices_us`, `setup.points`, `count_contacts`, `classification` serial steps, `input`) to decide whether Track 3 clears the ≥ 10 % bar as a whole.
  4. **`TriangleBoxTree` Morton diagnosis (`102375` + T6 node-visit scan, formerly Track 4 step 1):** Run `SnapRoundingExperiment cull cases/rot/102375 union --serial --visits --variants enum,own-enum` and inspect `morton_order` / Karras split in [ExactMeshArrangement.cs](../../mesh_ops/ExactMeshArrangement.cs) (why `102375` visits 1,123 nodes vs 230 for median split — outlier box collapsing Morton codes or bypassing the `n/4` rank fallback — and how many T6 models show an elevated visited-nodes / hits ratio). Pure diagnosis: spawns a fix only if Phase 0 shows a broader impact or a clear, zero-regression win.
- **Deliverable:** A concise measurement report naming the exact `master` SHA, commands, raw outputs, and go/no-go upper bounds for Tracks 1–3 (and whether `TriangleBoxTree` warrants a follow-up).
- **Budget:** 1 short session (no library PR).

---

## 3. Prioritized Implementation Tracks (Each Gated by Phase 0 + Its Own Upper Bound)

Recommended execution order: **Phase 0 (incl. `102375` diagnosis) → Track 1 (`#1630` `4B-1`, after `#2017`) → Track 2 (`#1047` / HP 8, if Phase 0 shows `42327` near/above 20 s) → Track 3 (Serial Tail as one combined ≥ 10 % lever, else dropped)**.

```mermaid
flowchart LR
    P0["Phase 0: Fresh Baseline + 102375 Box-Tree Diagnosis (starts immediately)"]
    G2017["Wait for #2017 merge (exact-core lock)"]
    T1["Track 1: #1630 (4B-1) Linear Coplanar Pair Stage"]
    T2["Track 2: #1047 (42327, 20 s rule) & HP 8 (if near 20 s)"]
    T3["Track 3: Serial Tail (one combined >= 10% lever, else drop)"]
    T4["Track 4: Conditionally Gated / Parked"]

    P0 --> G2017 --> T1 --> T2 --> T3
    T1 -. "if large-seam target" .-> T4
    T3 -. "if chaining caller" .-> T4
```

### Track 1 — `#1630` (`4B-1`): Output-Sensitive Coplanar Pair Stage for Embedded Regions

- **Prerequisites:** Phase 0 complete **and PR `#2017` merged** (no stacking in the exact core; at most 2 Tier-L PRs in flight).
- **Goal:** Bring `#1630` (`CappedCylinder` + 2-ulp shift, S and R series) to **≤ 2.5× growth per doubling** through ring 961 and **≤ 0.6 s at ring 481** (4 cores), while cutting cross-mesh coplanar pair cost (`intersections.intersect`, currently 31.1 % of `abc-chained` Step 2 and 18.7 % of Step 3).
- **Known upper bound:** [COPLANAR_REGION_CLIPPING.md](../design/COPLANAR_REGION_CLIPPING.md) §8 Stage 3 probe measured ring 481 **1.40 s → 0.47 s (−66 %)** and ring 961 **5.27 s → 1.34 s (−75 %)** — the largest measured upper bound in the backlog. Phase 0 will also check the coplanar `intersect` share on T6 and `abc-chained`.
- **Output contract (default):** **Bit-identical to current `RegionClipping = true` by default.** A coplanar triangulation change is **not** approved up front: only if the 3+ layer conformity proof demonstrates that strict bit-identity forces `O(n²)` work again does it return to the owner as a separate decision with numbers (measured speedup vs changed test pins and result hashes), verified by exact bidirectional empty difference plus a certifying-checker pass.
- **Why it is still quadratic today:** In [ExactMeshArrangement.cs](../../mesh_ops/ExactMeshArrangement.cs), `find_intersections` enumerates all `O(n²)` crossing wedge pairs `(ti, ui)` via the 3D `TriangleBoxTree`, runs `intersect_coplanar(ti, ui)` clipping all 6 edges, records `t.Coplanar`, and only later turns flat-edge clips into ghosts in `prepare_touched`.
- **Design (to be written and approved in [COPLANAR_REGION_CLIPPING.md](../design/COPLANAR_REGION_CLIPPING.md) before any code):**
  1. **Per-plane grouping of embedded regions:** Group candidate embedded regions (`RegionOf` from [ExactMeshArrangementRegions.cs](../../mesh_ops/ExactMeshArrangementRegions.cs)) by exact canonical plane. Non-embedded and culled regions keep the exact existing triangle-pair path (zero soundness risk on self-overlapping or culled regions).
  2. **Boundary-edge-only coplanar clipping (`4B-1`):** For two embedded regions `RA`, `RB` on the same exact plane from different meshes, only **boundary edges** of `RB` produce real constraints in `RA` (and vice versa). Index each region's boundary edges in a 2D box tree (in the plane's dominant-axis projection, using conservative double AABBs) and clip only `(triangle of RA, overlapping boundary edge of RB)` pairs — avoiding `O(n²)` interior flat-edge pairs.
  3. **Region-aware `coplanar_stack` without `O(n²)` `t.Coplanar` lists:** Replace scanning `t.Coplanar` for embedded regions with a 2D spatial query over the other mesh's coplanar embedded regions/triangles on the same plane (checked with exact `inside_coplanar`).
  4. **3+ coplanar layers conformity (open proof obligation — not yet written):** Must formally prove how `#1725`'s 3-layer ghost-point case (flat edge of `C` crossing boundary edge `f` of `B` inside `A`) stays conforming in `O(n log n)` while preserving bit-identical output — or explicitly demonstrate whether bit-identity forces `O(n²)` work and escalate that trade-off to the owner before coding.
- **Scope:** [ExactMeshArrangement.cs](../../mesh_ops/ExactMeshArrangement.cs), [ExactMeshArrangementRegions.cs](../../mesh_ops/ExactMeshArrangementRegions.cs), [ExactMeshBoolean.cs](../../mesh_ops/ExactMeshBoolean.cs), `tests/geometry3Sharp.Tests/ExactMeshBooleanRegionClippingTests.cs`, [benchmarks/CoplanarRegionClipping/README.md](../../benchmarks/CoplanarRegionClipping/README.md).
- **Non-goals:** No change on inputs without embedded coplanar regions; no weakening of non-embedded / culled fallback; no new public API; no unapproved triangulation change.
- **Gates & acceptance:**
  - Design doc with proofs P1–P5 (including the 3+ coplanar layers conformity proof) written and approved before code.
  - S ring 481 ≤ 0.6 s, ring 961 ≤ 1.8 s, doubling factor **≤ 2.5×**; zero regression on non-coplanar spheres (`benchmarks/CoplanarRegionClipping`) and T6.
  - Bit-identical hashes vs current `RegionClipping = true` (unless a separate owner decision explicitly authorizes a triangulation change); certifying checker (`BooleanCertificate`, `region-clipping-corpus`) 100 % pass; exact difference empty both ways against `RegionClipping = false`; invariance (`Similarity.All()`), reuse, determinism (`SerialEqualsParallel`).
  - Exact-code review + incremental mutation gate on `arrangement-1..4`, `boolean-1..9`.
- **Stop rule:** Stop and escalate if 3+ layer conformity requires `O(n²)` work under bit-identity, or if the 2D index slows non-clustered T6/spheres beyond noise (> 2 %).

---

### Track 2 — `#1047` (Thingi10K `42327`, 20 s Rule) & Open-Operand Classification (`HP 8`)

*(Ordered ahead of the serial tail because `CLAUDE.md` treats an operation above 20 s on one input as a potential defect, outranking a 3–5 % throughput lever.)*

- **Goal:** Bring Thingi10K `42327` + rotated copy safely below the **20 s rule** (target ≤ 15 s median on 4 cores with zero outliers > 20 s) via **bit-identical** improvements, and evaluate open-operand speed ([research-hp8-open-operand-speed-levy.md](research-hp8-open-operand-speed-levy.md)).
- **Decision fork driven by Phase 0:**
  - **If Phase 0 shows `42327` already ≤ 15 s (5/5 runs < 20 s) on 4 cores** after `#1744`, `#1720`, `#1964`: record the post-`#1964` numbers on `#1047` and ask the owner whether to close `#1047` without extra code.
  - **If Phase 0 shows `42327` still near or above 20 s on 4 cores:** do not re-attempt the already-dropped stacks lever (1.8 s ceiling, dropped 2026-11-19). Instead, probe the two largest actual hotspots from the 2026-11-24 profile (requiring ≥ 10 % upper bound to proceed):
    1. **Probe 2a — `classification.open_pass` (4.08 s, 22 % of union; 2.61 GB allocated) in [ExactMeshBoolean.cs](../../mesh_ops/ExactMeshBoolean.cs):**
       - Profile `carried_crossings` (72 % of `open_pass`) and `local_side` (39 %): measure exact share of `BigInteger` loads/allocations (2.61 GB), `Center.Prepared` (14 %), `LocalFrame.Corner` (12 %), and the `Sides` memo dictionary (17 %).
       - Upper-bound check: can `local_side` / `Center.Prepared` reuse existing stack-allocated limb arithmetic ([ExactLimbPrepared.cs](../../math/ExactLimbPrepared.cs) / `ExactLimbSigns`) to eliminate `BigInteger` heap allocations in `open_pass` (bit-identical, zero new predicates if using existing exact limb kernels)?
    2. **Probe 2b — `triangulation` (3.66 s, 20 % of union) & `merge` (2.00 s, 11 %):**
       - Check whether a few high-piece-count triangles dominate `triangulation` (as in `55928`) and measure allocation/GC share vs exact predicate share.
    3. **Probe 2c — HP 8 certified GWN propagation across non-boundary intersection curves:**
       - Only if Probe 2a + 2b still leave `42327` or the open-operand cohort dominated by GWN/Antipodal evaluations (> 15 % of open-cohort time). Write `docs/design/OPEN_OPERAND_CLASSIFICATION_REVIEW.md` with certified Lipschitz / Biot-Savart variation bound before any code.
  - **If bit-identical levers do not bring `42327` safely below 20 s:** **keep `#1047` as a documented tail with its diagnosis.** Changing `MeshRoundingRepair`'s RC4a pair-test budget (`42327` rounding = 4.56 s, 13.04M pair tests, `rounding_clean = false`) changes the output and is **explicitly out of scope for this track** — any RC4a budget change requires its own separate measurement (how many cases it makes clean and what it costs) and owner decision.
- **Gates & acceptance:** Bit-identical output hashes on `42327` + T6 + open-operand suite; never slower on closed meshes (normal stratum); ≥ 10 % gain on `#1047` (or clear 20 s defect resolution); exact-code review + bounds review + incremental mutation gate (`boolean-1..9`, `exact-arithmetic` if limb helpers change).

---

### Track 3 — Serial Tail ([EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md](../research/EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md) Rank 4 / Lever 3, Evaluated as One Combined Lever)

- **Goal:** Cut the serial tail of `ExactMeshBoolean` / `ExactMeshArrangement` with **bit-identical** outputs across 1, 4, and 12 threads — **treated as one combined lever** rather than standalone 3–5 % sub-PRs.
- **Stop rule & ≥ 10 % gate:** None of the individual serial-tail pieces (`ExactPlanarSimplify` 4.9 %, `assembly.vertices_us` + `count_contacts` 4.8 %, `setup.points` 3.1 %) clears the **10 % bar** on its own. Historical combined serial-tail share on T6 at 4 threads is 16.5 % (3.86 s of 23.4 s; combined ceiling ~−12 % at 4 threads, which only just clears 10 %). **Phase 0 refreshes the combined serial-tail upper bound on current `master`: if the combined upper bound at 4 threads is below 10 %, Track 3 is dropped** (unless 12-thread desktop scaling is explicitly elevated as the target stratum by the owner).
- **Components (built as clean commits in one combined feature PR only if the combined bound clears ≥ 10 %):**
  - **3a — Parallel `ExactPlanarSimplify` ([ExactPlanarSimplify.cs](../../mesh_ops/ExactPlanarSimplify.cs), 4.9 % historical):**
    - *Critical proof obligation before any code:* Today `ExactPlanarSimplify` removes all removable points serially in one global `ComparePoints` order, with interior points and crease points interleaved. Running interior points before crease points **changes the removal order**, and bit-identity is **not proven**. Before any code is written, a design doc must either (i) **prove** that removing any interior point never alters the ear-clipping hole, Lawson flip sequence, or removal result of any crease point that came earlier in `ComparePoints` (and vice versa), or (ii) partition work into independent connected components/batches that strictly preserve global `ComparePoints` order. **Without that proof, 3a is an output change, not a bit-identical speed lever, and must be dropped from Track 3.**
    - *Gates:* Tier L (exact file in `.editorconfig`), new entry in [ExactCodeAllowList.cs](../../core/ExactCodeAllowList.cs) for `G3E0002`, `stryker-mesh-planar.json` incremental mutation gate, `ExactBooleanDeterminismTests` (`SerialEqualsParallel_BitIdentical`), `Similarity.All()`, bit-identical hashes on T6 (294/294) and seam tubes.
  - **3b — Assembly result vertices (`assembly.vertices_us`) + flat `count_contacts` (3.6 % + 1.2 % historical):**
    - Parallelize vertex coordinate conversion / slot population in fixed blocks in [ExactMeshBoolean.cs](../../mesh_ops/ExactMeshBoolean.cs) / [ExactMeshResultBuilder.cs](../../mesh_ops/ExactMeshResultBuilder.cs) (preserving canonical vertex IDs bit-for-bit); replace `Dictionary<Vector3d, int>` in `count_contacts` with the open-addressing vertex-ID table prototyped in the speed-levers study (282 → 109 ms on T6, handles `-0.0 == 0.0` identically).
  - **3c — Parallel `setup.points` ([ExactMeshArrangement.cs](../../mesh_ops/ExactMeshArrangement.cs), 3.1 % historical):**
    - Parallelize independent per-vertex setup in fixed blocks with deterministic ID numbering if Phase 0 confirms it contributes meaningfully to the combined ≥ 10 % gain.
- **Stop rule:** Drop Track 3 as a whole if Phase 0's combined upper bound at 4 threads is < 10 %, or if 3a's bit-identity proof fails and the remaining components (3b + 3c) fall below 10 %. Never regress 1-thread time or small-mesh latency.

---

### Track 4 — Conditionally Gated / Parked Levers (Do Not Schedule Without Trigger)

| Lever | Upper bound | Why kept gated | Trigger to reopen |
|---|---|---|---|
| **`TriangleBoxTree` Morton fix** ([ROUNDING_COST_2026-11.md](../research/ROUNDING_COST_2026-11.md) Option 3; diagnosis runs in Phase 0) | −5 to −26 % on `102375` alone; unknown on full T6 until Phase 0 | `TriangleBoxTree` is in the **Determinism Stage 1** closed world ([.editorconfig](../../.editorconfig)); fix must not slow builds on normal inputs | Phase 0 diagnosis shows widespread degradation across T6/Thingi10K (or a clear defect) with a clean, deterministic, zero-regression fix |
| **Lever 1b** (pass-through of untouched regions in classification & assembly, Rank 6) | Seam union −16 % (1 thr) / −14 % (4 thr); T6 est. −7 % | High complexity & risk in exact files (`ExactMeshBoolean.cs`); bit-identical IDs required (check interaction with `#1464` geometric ordering first) | Large-mesh local-seam workload (> 200k tris) becomes an explicit target after Track 1 |
| **Lever 2** (EMBER certified operands skip self-join, Rank 5, [plan #1255](boolean-ember-lever-2.md)) | Certified T6-like step −24 % (1 thr) / −15 % (4 thr); seam −20 % / −9 %; **0 % on raw single booleans**; **2.9 % NO-GO on `abc-chained` Step 3** (`4C-0`) | Zero gain on raw inputs; dominated on `abc-chained` by rounding & coplanar pairs; additive public API (`PreparedBooleanMesh`) needed | Concrete interactive chaining caller where `LazyExactMesh` (`#1107`) does not apply |
| **Normal-cone self-join certificate** (`#1253` Lead 2) | ≤ −18 % (1 thr) / −11 % (4 thr) on T6 if certificate were free | Previously slower than exact tests in `Reducer`; requires new exact error bounds | Self-join becomes the #1 remaining bottleneck on raw T6 after Tracks 1–3 |
| **Rounding changed tree by levels** ([ROUNDING_COST_2026-11.md](../research/ROUNDING_COST_2026-11.md) Option 4) | 0.9 % of 33 rotated ops; 19 % on `119829` union | Narrow tail win for a third spatial structure in `near` | Edit-heavy tail becomes a target |
| **Lever 4** (wide BVH / SIMD double prefilters) & **Lever 5** (weaker-guarantee kernel) | Lever 4 ≤ 4 %; Lever 5 3–4× by dropping guarantees | Lever 4 dropped (below 10 % bar + multi-platform code); Lever 5 is a separate product contract | Lever 4: dropped. Lever 5: explicit owner product decision only |

---

## 4. Prior-Art Check ("How Others Solve It")

Checked papers and public documentation only (no GPL code, no Triangle / Triangle.NET, no `boundaryblaze` code):

- **Coplanar / planar-face booleans (Track 1 / `#1630`):** Bernstein & Fussell (*CGF* 2009, exact planar BSPs) and Nehring-Wirxel, Trettner & Kobbelt (*CAD* 2021 / *EMBER*, *ACM TOG* 2022) avoid triangle-by-triangle coplanar fragmentation by keeping planar regions intact; Martinez, Rueda & Feito (*Computers & Geosciences* 2009) achieve `O((n + k) log n)` 2D polygon booleans by indexing boundary edges only. Triangle-based arrangements (Zhou et al. 2016; Cherchi et al. 2020) clip triangle-by-triangle and pay `O(n²)` on overlaid fans.
- **Open-operand classification (Track 2 / `#1047`):** Lévy (2024/2025, Geogram BSD-3) uses radial-fan propagation across intersection curves for closed meshes (already implemented for closed meshes in `4A-1`); Martens, Trettner & Bessmeltsev (*ACM TOG* 2026, Antipodal Method) and Jacobson et al. (2013) define GWN jump conditions — for open meshes with boundary loops, propagation requires a certified Biot-Savart variation margin to stay sound.
- **Parallel planar simplification (Track 3a):** Independent-set / per-region parallel local remeshing and Lawson flipping is standard for planar subdivisions; preserving bit-identical output against a global removal order additionally requires proving removal independence across plane-group boundaries (or scheduling strictly compatible batches).
- **Hybrid Morton BVH (Phase 0 `102375` diagnosis):** Lauterbach et al. (*CGF* 2009, LBVH + SAH top levels) and Karras (*HPG* 2012) address degenerate Morton code distributions by switching top levels or degenerate spans to SAH / median splits.

---

## 5. Verification & Gate Checklist (Every Code PR)

1. **Before coding:** Upper-bound probe on the named stratum (recording exact commit SHA, self-time vs GC/alloc, clearing ≥ 10 % bar); design doc + exactness/bounds proofs reviewed for Tier L changes.
2. **Correctness & contracts:**
   - Tests that fail on the old code (`New tests on base` CI check).
   - `Similarity.All()` invariance (`2^k` scales bit-identical), reuse (`Compute()` twice), determinism (`ExactBooleanDeterminismTests` serial == parallel, repeated runs), clean output verification (`NotCleanReason == ""`, certifying checker where applicable).
   - Bit-identical result hashes on T6 (294/294) and seam/rotated sets — any intentional triangulation change (only possible in Track 1 after a separate owner decision) explicitly flagged and verified by exact bidirectional empty difference + certifying checker.
3. **Benchmarks:** Order-balanced median-of-5 A/B on both normal stratum and slow tail, command + raw output committed in `benchmarks/` or PR body; never slower on either stratum.
4. **Local CI (`CLAUDE.md`):** Full `dotnet test`, `dotnet pack` (`1.0.324` API compatibility), `PackageSmokeTest`, `net48` builds, `Clipper2` tests/pack, benchmark & `PredicateCompiler` builds, Python tool tests + `check_docs.py`.
5. **Independent review & mutation:** Separate review agent with `python3 tools/review_triggers.py <base>...<head>` and [REVIEW_CHECKLIST.md](../REVIEW_CHECKLIST.md) (including bounds review); incremental mutation gate green on touched exact shards; roadmap & [OPEN_TOPICS.md](../OPEN_TOPICS.md) updated in the same PR.

---

## 6. Decisions for Owner Sign-Off (Recommended Defaults Built In)

1. **Track order (recommended):** **Phase 0 (including `102375` box-tree diagnosis) → Track 1 (`#1630` `4B-1`, after `#2017` merges) → Track 2 (`#1047` / HP 8, if Phase 0 shows `42327` still near/above 20 s) → Track 3 (Serial Tail as one combined ≥ 10 % lever, else dropped).**
2. **Track 1 (`#1630` `4B-1`) output contract (recommended):** **Bit-identical to current `RegionClipping = true` by default.** Only if the 3+ layer conformity proof shows bit-identity forces `O(n²)` work again does a triangulation change return to the owner as a separate decision with measured numbers (gain vs changed pins/hashes), verified by exact bidirectional empty difference and the certifying checker.
3. **`#1047` fallback policy (recommended):** **Keep as a documented tail with diagnosis first** if bit-identical levers do not bring `42327` safely below 20 s. Changing the RC4a rounding pair-test budget is **not** planned as a fallback in this track (any budget change would be a separate measurement of cleanliness vs cost and a separate owner decision).
