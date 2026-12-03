# Design Specification: Patch Cell-Graph DFS (`4A-1`) & Multi-Material Cellular Complexes (`2B` — `ExactMeshPartition`)

> **Status:** Owner signed off (2026-11-30, Berlin: `Rule = LowestIndexWins`, `AbsorbThinCells = true`, two separate PRs); Stage 3A (`4A-1`, #1964) merged and Stage 3B (`2B` `ExactMeshPartition`) implemented.
> **Tier:** L (touches `mesh_ops/ExactMeshBoolean.cs`, adds `mesh_ops/ExactMeshPartition.cs`; requires bounds/combinatorial review, independent oracle acceptance, and mutation gate).
> **Owner decisions recorded (2026-11-29):**
> - The 2026-11-16 boolean speed stop was lifted completely, so `4A-1` inside `ExactMeshBoolean` is no longer blocked by it.
> - The `2B` acceptance bar has **two clauses**: (1) **$\ge 98\%$** clean conformal output on resolvable, non-collapsed junctions, **AND** (2) **100% honest detection** (`AbsorbThinCells` collapse or `RoundingNotClean` refusal with witness) on `shared = 3` collapsed double faces.
> **Pre-implementation evidence & prerequisites (all merged on `master`):**
> - Spike `2B-0` & Z3 proofs: [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md), [boolean-multimaterial-partition-spike-2b0.md](../plans/boolean-multimaterial-partition-spike-2b0.md), `tools/Z3Pilot/boolean_next_phase_spikes.py` (PR `#1754`).
> - Merged code prerequisites: PR `#1758` (`4B-0` exact `flat_edge`) and PR `#1764` (`2A` `TriangleProvenance`, `ExactPlanarSimplify.EnablePreserveSources()`, `ExactPlanarSimplify.SetGroupKeys()`).

---

## 1. Goal, Scope & Non-Goals

### Goal
Unify exact arrangement cell-graph classification across two tightly coupled capabilities:
1. **Stage 3A (`4A-1`):** Replace per-patch exact ray casting in `ExactMeshBoolean` on dense $N \ge 3$ closed-solid arrangements with **Patch-Level Cell-Graph DFS**, accelerated by connected-chain curve deduplication and a **filtered degree-4 `Orient3d` radial-order fast path** (fallback to `ExactMeshBoolean.radial_order`), producing **bit-identical** classification, `Result`, certificates, and provenance on `ExactMeshBoolean`.
2. **Stage 3B (`2B`):** Add **`g3.ExactMeshPartition`** to compute conformal multi-material cellular complexes from $N$ closed input meshes and a winding-vector material rule, exposing synchronized unrounded exact volume intervals (`MaterialVolumeInterval`, computed internally with `ExactInterval` and outward-rounded to `double`), a conformal non-manifold `NTMesh3` complex, and closed 2-manifold per-material `DMesh3` extractions with bit-identical shared interfaces — rounded to `double` via **Sheet-Decomposed Coupled Rounding (Policy R2)** with explicit `shared = 3` sub-resolution thin-cell absorption ($\le 4 \cdot \operatorname{ulp}$) or honest `RoundingNotClean` refusal with 3D witness.

### Scope
- `mesh_ops/ExactMeshBoolean.cs`: `4A-1` patch-boundary radial ordering (connected-chain curve dedup + filtered degree-4 `Orient3d` fast path + fallback to `radial_order`), per-component exact `patch_winding` anchoring, iterative deterministic `int[nm]` DFS with incremental `nonZeroCount`, behind an activation gate with zero binary-boolean overhead; extract a shared static provenance re-derivation helper `RederiveProvenance` *(new)* from `rederive_provenance` for reuse by `ExactMeshPartition`.
- `mesh_ops/ExactMeshPartition.cs` (new): multi-material arrangement classification, cell/sheet data model, exact unrounded per-material volume intervals (`MaterialVolumeInterval`), per-sheet exact planar simplification, Policy R2 coupled rounding, `shared = 3` thin-cell absorption / witness refusal, conformal `NTMesh3` complex export, and per-material closed 2-manifold `DMesh3` extraction.
- `tests/geometry3Sharp.Tests/`: `ExactMeshPartitionTests.cs`, `4A-1` tests matching existing `stryker-mesh-boolean-*.json` filters, and a committed `benchmarks/` mode for reproducible A/B measurements (including large 48–192 ball scaling runs).
- `tests/mutation/` & `.github/workflows/mutation.yml`: span-only updates to `stryker-mesh-boolean-*.json` via `python3 tests/mutation/resplit.py apply`, plus a new `stryker-mesh-partition.json` shard config and coordinated `.github/workflows/mutation.yml` `paths`/matrix entry (per `AGENTS.md`).
- Docs & determinism ledgers (added in the Stage 3B implementation PR when `mesh_ops/ExactMeshPartition.cs` is created; this PR is docs-only): `docs/guides/booleans-and-imprint.md`, `docs/sources/exact-arithmetic-and-booleans.md`, `.editorconfig` (explicit `G3D0001-9` file list on line 58 and `CS1591` list on line 69), `DeterministicApis.txt`, and `docs/design/DETERMINISM_PROOF.md` (for any newly called `NTMesh3` members in exact code).

### Non-Goals
- Do **not** rewrite `MeshRoundingRepair` on top of `NTMesh3`.
- Do **not** change any upstream `1.0.324` public signatures or default `ExactMeshBoolean` results.
- Do **not** expose `internal struct ExactInterval` (`math/ExactIntervals.cs`) publicly.
- Do **not** support open/sheet inputs in `ExactMeshPartition` v1 (closed finite solids only; open inputs return `PartitionStatus.OpenInput`).
- Do **not** silently emit self-intersecting or cracked double meshes: any unresolvable `shared = 3` double face or triple-junction defect sets `RoundingClean = false` (and refuses with `PartitionStatus.RoundingNotClean` when `StrictRounding == true`).
- Do **not** wire `g3cli`/MCP or `MeshTetrahedralization` in this phase (deferred to follow-up Stage `2B-2`).

---

## 2. Stage 3A (`4A-1`): Patch-Level Cell-Graph DFS in `ExactMeshBoolean`

### 2.1 Motivation & Measured Baseline
Per-patch exact ray casting (`ExactMeshBoolean.patch_winding`) scales as $\approx 0.28 N k^3$ on dense multi-solid arrangements (64% of 4.6 s at 192 dense balls in `#1466`, [NARY_UNION_DENSE_2026-11.md](../research/NARY_UNION_DENSE_2026-11.md)), and `classification` accounts for `15.4%` (`10,679 ms` of `69,225 ms`) on Step 3 of `abc-chained` (GitHub Actions run `46138598811`, [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) §1). Pairwise batch trees (`SolidBooleanPipeline.BatchUnion`, `4A-2`) apply only to associative unions, not general $N$-ary predicates (`AtLeast(k)`, `XOR`, `Difference`), unrounded `ExactMesh`, or multi-material partitions (`2B`).

In Spike `2B-0` Part A (uncommitted local scratch probe on `master` `2959dfaa`, `dense104` 192 balls, 861,508 pieces, [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) §4 & [boolean-multimaterial-partition-spike-2b0.md](../plans/boolean-multimaterial-partition-spike-2b0.md)):
- Exact agreement against per-patch `patch_winding`: **`mis = 0`, `unv = 0`** across all **861,508 pieces**.
- Iterative DFS propagation itself: **`50.9 ms`** (single `int[nm]` state, zero $O(C \cdot N)$ allocation).
- Curve-level deduplication reduced `radial_order` calls from `265,756` to `119,200` (`5,297 ms` vs. `13,574 ms` old winding = `2.6×` faster), with unfiltered `BigInteger` `radial_order` taking `5,246 ms` (99% of `4A-1` time) — establishing why the filtered degree-4 `Orient3d` fast path (§2.4) is a locked requirement.

### 2.2 Activation Gate
`4A-1` activates inside `ExactMeshBoolean.classify` (using `classify`'s existing variables `nm = arr.Meshes.Count`, `openMeshes`, `ExactWinding[]`, and `sheetRole`) **only** when **all** of the following hold:
1. `nm >= CellGraphMinMeshes` *(new `internal int CellGraphMinMeshes = 3`)*: defaults to `3` (**0% overhead on binary booleans** — the 2-mesh path stays bit-for-bit untouched), while differential tests can lower both `CellGraphMinMeshes` and `CellGraphMinPatches` to exercise any $N \ge 1$ (e.g. self-intersecting single meshes and 2-mesh coplanar stacks).
2. `firsts.Count >= CellGraphMinPatches` *(new `internal int CellGraphMinPatches = 64`)*.
3. `arr.CulledCount == 0`: in `ExactMeshBoolean.Compute` (`ExactMeshBoolean.cs:1095-1102`), `arr.CullOutsideOf` is enabled when `CullOutsideA && WindingPredicate is null && (Operation == Operations.Difference || Operation == Operations.Intersection)` (with `inputs.Count > 1`; `Difference` culls against a closed first mesh, while `Intersection` culls against every closed mesh). Whenever any triangle was actually culled (`arr.CulledCount > 0`), the arrangement output is no longer a closed cell complex, so `4A-1` must not run.
4. `openMeshes.Count == 0 && sheetRole == null`: every active input `m ∈ [0, nm)` has `ExactWinding[m] == true` (every input is a closed solid; `ExactMeshBoolean.classify` reads `patchWinding[find(i)]` for open/sheet representative pieces too, so mixed open/sheet runs stay on the existing per-patch `patch_winding` + `open_winding` path).

*Bit-identity contract:* Whenever `4A-1` activates, `patchWinding[find(r)]` populated for every `join_pieces` root `r` in `firsts` must have the **exact same contents** as the sparse `int[]` returned by `patch_winding(r, stack[r], closedTree, noOpen, candidates)` (`ExactMeshBoolean.cs:2882`) — i.e. alternating `[m0, w0, m1, w1, ...]` pairs for all `m` with `w[m] != 0` in ascending `m` order, or an empty `int[]` (compared by contents) when `nonZeroCount == 0` — converted directly from the DFS's dense `int[nm]` state `w` (§2.6). Downstream keep/flip decisions, `Result`, certificates (`CertificateKeep`, `CertificateAssembled`), and `ResultProvenance` are therefore **bit-identical** to `4A-1` OFF (`Counts` and `PhaseMilliseconds` differ by design, as ray counts and phase breakdowns reflect the cell-graph path).

### 2.3 Coplanar-Stack Wall Representation & Mapping to `join_pieces`
To handle arbitrary coplanar overlaps (beyond the non-coplanar `dense104` spike):
- In `ExactMeshBoolean.classify`, overlapping coplanar arrangement pieces share one `representative[i] == true` piece with `stack[i]` (a `List<int>` of input triangle indices in `arr.Triangles`, or `null` when piece `i` has no coplanar overlap). Throughout §2.3–§2.6, **edge degree counts representative pieces (`representative[i] == true`) only**; non-representative duplicates hidden inside `stack[i]` are never inserted into the cell-graph edge table.
- **Exact `RegionClipping` stack deduplication:** Under default `RegionClipping = true`, a centroid lying on a flat edge of a coplanar region can match two input triangles of the same region in `stack[i]`, which represents one crossing. Just as `ExactMeshBoolean.classify` skips `ti` in `stack[i]` whenever `region_listed_before(stack[i], ti)` is true, `4A-1` applies `region_listed_before` when building each representative piece's wall delta $\Delta$ so flat-edge region overlaps are never double-counted.
- For each representative piece `i`, compute its canonical sorted sparse stack delta $\Delta(i) = \{ (m_r, s_r) \}$: one entry per distinct closed mesh present in piece `i` (and its deduplicated `stack[i]`), summing relative orientation signs $s \in \{+1, -1\}$ (computed via exact `ExactLimbSigns.Dot` against the representative's source normal, matching `ExactMeshBoolean.classify`) if a self-overlapping closed mesh appears more than once in the same stack.
- **Cell-graph patches (`cgPatch` *(new)*) vs. `join_pieces` patches:**
  - `ExactMeshBoolean.join_pieces` (existing) merges pieces across non-`ConstraintEdges` where a mesh has exactly two pieces with `same_stack`. That grouping is used by `classify` to index `patchWinding[find(r)]` for each root `r` in `firsts` (where every `r` in `firsts` has `representative[r] == true`).
  - `4A-1` builds its own cell-graph patches `cgPatch[i]` over representative pieces (`representative[i] == true`) by union-find across undirected edges $(u, v)$ where **exactly 2 representative pieces** $a, b$ meet and:
    1. They have **opposite half-edge directions** along $(u, v)$ (`runs(a, u, v) != runs(b, u, v)` — guaranteeing consistent orientation across the entire `cgPatch` and guarding against a balanced degree-4 pinch where 2 of 4 pieces are hidden in coplanar stacks, leaving 2 same-direction representative pieces), **and**
       *When the guard decides (review of PR #1964):* the winding numbers jump by $\Delta(a)$ and $\Delta(b)$ across the only two walls at the edge, and a full turn around the edge returns to the same cell, so $d_a \Delta(a) + d_b \Delta(b) = 0$ with $d = \pm 1$ the half-edge direction. With equal directions and $\Delta(a) = \Delta(b)$ (condition 2), both deltas are zero: two zero-net (double-cover) stacks, as in a zero-thickness input whose stacks have representatives of opposite orientation (`ExactBooleanCellGraphTests.DegreeTwoSameDirection_ZeroNetStacks_StayApartAndMatchPerPatch`). Merging them would not change a winding number (both walls are crossed at no cost), but the merged patch would have no consistent front side, so its two sides would glue cells from both sides of the wall; the guard keeps every `cgPatch` oriented, which the side numbering below and the cells of Stage 3B rely on.
    2. They carry the **exact same canonical stack signature** $\Delta(a) = \Delta(b)$.
    Every edge of representative pieces failing either condition (or with representative-piece degree $\neq 2$) is a **patch-boundary edge**.
  - **Mapping `cgPatch` back to `join_pieces` (`firsts`):** Because two representative pieces in the same `cgPatch` always have opposite half-edge directions along every merged edge, every piece `i` in `cgPatch` `pid` has a consistent front side `2 * pid` and back side `2 * pid + 1` (relative to `firstPiece[pid]` *(new)*, the lowest-indexed representative piece in `pid`). Each `join_pieces` root `r` in `firsts` is a representative piece (`representative[r] == true`), so `pid = cgPatch[r]` is unique, `r`'s front side is `2 * pid`, and the winding vector `w` of the cell containing side `2 * pid` equals `r`'s exact front-side winding vector — regardless of whether `cgPatch` is finer or coarser than `join_pieces`.
- Crossing cell-graph patch `pid` from its **front** side (`2 * pid`) to its **back** side (`2 * pid + 1`) adds $\Delta(\text{pid})$ to the winding vector `w`; crossing back-to-front subtracts $\Delta(\text{pid})$.

### 2.4 Patch-Boundary Radial Sort, Connected-Chain Dedup & Filtered Degree-4 `Orient3d` Fast Path
Along every patch-boundary edge $e = (u, v)$ (oriented canonically so `arr.ComparePoints(u, v) < 0`):
- **Degree 2:** No geometric test needed; pair the two half-sides directly by half-edge direction (`runs(t, u, v)`).
- **Degree 4 — Connected-Chain Curve Deduplication:**
  - Group degree-4 patch-boundary edges whose 4 incident `cgPatch` IDs are all distinct into connected **degree-2 curve chains**: two degree-4 edges sharing a vertex $w$ belong to the same chain **only** when $w$ has degree 2 among **all** patch-boundary edges (of any degree) and both edges carry the exact same unordered set of 4 distinct `cgPatch` IDs (so no 5th patch, boundary junction, or extra patch-boundary edge meets $w$).
  - **Deterministic chain start edge $e_0$:**
    - For an **open chain** (two degree-$\neq 2$ junction endpoints), pick the endpoint edge whose canonical vertex-ID pair `(u, v)` (`arr.ComparePoints(u, v) < 0`) is lexicographically smaller (ordered by `ComparePoints` on `u`, then `v`), and traverse from that endpoint along the chain.
    - For a **closed chain** (a loop with no junction vertices, where every vertex has patch-boundary degree 2 and the same 4 distinct `cgPatch` IDs), pick $e_0$ as the chain edge with the lexicographically smallest canonical pair `(u, v)` (`ComparePoints` on `u`, then `v`), oriented from `u` to `v`.
  - Compute the exact cyclic order of the 4 `cgPatch` IDs **once** on $e_0$, and propagate that cyclic permutation along consecutive edges $e_k$ of the chain (reversing the cyclic permutation whenever `ComparePoints` orients $e_k$ oppositely to the directed chain traversal). **Direction signs are never copied from $e_0$:** at every $e_k$, each incident representative piece's half-edge direction sign `runs(t, u_k, v_k)` is read directly from `runs` on $e_k$ alone.
  - **Soundness argument (review obligation next to §2.5 Part B — not formalised in Z3):**
    Let $e_{k-1} = (u', w)$ and $e_k = (w, v')$ be two consecutive chain edges meeting at interior chain vertex $w$:
    1. Because `ExactMeshArrangement` already split all triangles along every intersection, intersecting all representative pieces incident to $w$ with a sufficiently small sphere $S_\varepsilon(w)$ centered at $w$ produces an **embedded graph** $G_w \subset S_\varepsilon(w)$ with no edge crossings.
    2. Every arrangement edge at $w$ **other than** $e_{k-1}$ and $e_k$ is an interior (merged) edge of its `cgPatch` where exactly 2 representative pieces meet, while $e_{k-1}$ and $e_k$ each have 4 incident representative pieces. Hence in $G_w$, every vertex has degree `2`, **except** the two punctures $p = e_{k-1} \cap S_\varepsilon(w)$ and $p' = e_k \cap S_\varepsilon(w)$, which each have degree `4`.
    3. Any finite graph whose vertices all have degree `2` except two vertices $p, p'$ of degree `4` decomposes uniquely into **4 edge-disjoint simple paths** with endpoints in $\{p, p'\}$ plus **zero or more vertex-disjoint simple cycles** (such as another `cgPatch` touching $w$ at a single vertex only).
    4. Every interior merged edge connects two pieces of the same `cgPatch`, so all edges along any path in $G_w$ carry a single `cgPatch` ID. A path starting at $p$ **cannot** return to $p$, because its `cgPatch` would then appear twice among the 4 incident pieces at $e_{k-1}$, contradicting the **4-distinct-`cgPatch`-IDs** guard. Therefore all 4 paths connect $p$ to $p'$, forming 4 pairwise-disjoint simple arcs on $S_\varepsilon(w)$ from $p$ to $p'$; any disjoint cycles lie strictly inside one of the 4 digons bounded by those arcs and do not alter their cyclic order. By planarity of $S_\varepsilon(w)$, the cyclic order of the 4 arcs around $p'$ is the reverse of that around $p$ — equivalently, the **same** right-hand cyclic order along the directed curve $e_{k-1} \to e_k$ (and reversed whenever `ComparePoints` orients $e_k$ oppositely to the directed chain).
  - *Why connected-chain scoped (not global 4-tuple cache):* Two disconnected curve components on a self-touching/pinched solid can share the exact same 4-tuple of patches with opposite cyclic orders. Scoping dedup strictly to degree-2 connected chains between junction vertices avoids that bug while any separate chain falls through cheaply to the 1-`Orient3d` Fast Case 1 below.
  - **Self-touching guard:** Edges where two of the 4 pieces belong to the **same `cgPatch`** are excluded from chaining and evaluated explicitly.
- **Degree 4 — Filtered `Orient3d` Fast Path (Zero New Error Bounds):**
  Let the 4 incident pieces at directed edge $U \to V$ (`arr.ComparePoints(u, v) < 0`) have opposite vertices $P_0, P_1, P_2, P_3$.
  - Evaluate in the arrangement's normalized coordinate frame using the **already-proven** `ExactMeshBoolean.orient3d_filtered_err(ref uPos, ref vPos, ref paPos, ref pbPos, eu, ev, ea, eb)` with `ExactMeshArrangement.ApproxError` (bypassed immediately to fallback whenever `DisableFilters == true`).
  - Recall from `ExactMeshBoolean.orient3d_rows_filtered` (`mesh_ops/ExactMeshBoolean.cs`): `orient3d_filtered_err(U, V, P_a, P_b)` computes $\det(V - U, P_a - U, P_b - U) = ((V - U) \times (P_a - U)) \cdot (P_b - U)$ and returns `-1` when strictly positive beyond its certified bound, `+1` when strictly negative beyond its certified bound, and `2` when undecided.
  - Define `turn(a, b) = -orient3d_filtered_err(U, V, P_a, P_b)`:
    - `turn(a, b) == +1` certifies $\det(V - U, P_a - U, P_b - U) > 0$,
    - `turn(a, b) == -1` certifies $\det(V - U, P_a - U, P_b - U) < 0$,
    - `turn(a, b) == -2` means undecided (immediate fallback).
  - **Fast Case 1 (Flat-cut opposite half-planes — 1 `Orient3d`):**
    Applies **only** when the 4 pieces partition into two opposite-half-plane pairs `(0, 2)` and `(1, 3)` such that within each pair $(i, j)$:
    1. Both pieces share the same unoriented arrangement plane: `arr.CanonicalPlane(4 * ot_i.Source) == arr.CanonicalPlane(4 * ot_j.Source)` (note: `CanonicalPlane` takes `4 * ot.Source` and is a one-sided exact test backed by `BigInteger` `same_plane`; rare bucket misses safely fall through to Fast Case 2 / `radial_order`), **and**
    2. Their exact source-triangle plane normal orientations and edge directions satisfy the opposite-side condition $\operatorname{sign}(\mathbf{n}_i \cdot \mathbf{n}_j) \cdot (\text{dirSign}_i \cdot \text{dirSign}_j) < 0$, where $\operatorname{sign}(\mathbf{n}_i \cdot \mathbf{n}_j)$ is evaluated **exactly** via `ExactLimbSigns.Dot(Ti.NX, Ti.NY, Ti.NZ, Tj.NX, Tj.NY, Tj.NZ)` (matching `ExactMeshBoolean.classify`; proved equivalent to opposite half-planes in §2.5 below).
    - If `turn(0, 1) == +1`, exact CCW order around $U \to V$ is **`(0, 1, 2, 3)`**.
    - If `turn(0, 1) == -1`, exact CCW order around $U \to V$ is **`(0, 3, 2, 1)`**.
    - If `turn(0, 1) == -2` (undecided or collinear), fall back unconditionally to `ExactMeshBoolean.radial_order`.
  - **Fast Case 2 (General convex transverse crease — 4 `Orient3d`s):**
    When Fast Case 1 does not apply, seed a candidate cyclic permutation $(r_0, r_1, r_2, r_3)$ from approximate double angles around $V - U$ and verify **all four consecutive strict positive turns**:
    ```csharp
    turn(r0, r1) == 1 && turn(r1, r2) == 1 && turn(r2, r3) == 1 && turn(r3, r0) == 1
    ```
    - If all four hold, the exact CCW cyclic order around $U \to V$ is **`(r0, r1, r2, r3)`**.
    - If **any** of the four returns `-1` or `-2` (reflex dihedral angle $\ge \pi$, coplanar tie, or filter miss), fall back unconditionally to `ExactMeshBoolean.radial_order`.
- **Degree $\neq 2, 4$ (including all degree $\ge 5$ edges) or any fallback:** Call existing exact `ExactMeshBoolean.radial_order(arr, tris, edgeList, u, v, reportTies: false)`.

### 2.5 2D $\to$ 3D Geometric Lifting Argument (Explicit Scope Separation)
This subsection makes explicit the boundary between what Z3 proves mechanically and the geometric/topological arguments to be verified in design review (as required by [boolean-multimaterial-partition-spike-2b0.md](../plans/boolean-multimaterial-partition-spike-2b0.md) and [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) §5):

#### Part A — What Z3 Mechanically Proves (2D `cross2` Model)
In `tools/Z3Pilot/boolean_next_phase_spikes.py` (33 total obligations across all spikes; Family 1 has `2 UNSAT + 10 SAT`, `0 UNKNOWN` on `z3-solver==4.15.4.0`), Z3 proves in exact real arithmetic (`QF_NRA`) over 2D vectors in $\mathbb{R}^2$ with $\mathbf{a}_1 = (1, 0)$ fixed and an independent non-circular angular total order `strictly_before_from_pos_x(p, q)` ($0 < \theta(p) < \theta(q) < 2\pi$):
1. **Flat-cut sufficiency (`deg4_flat_1orient_sufficient`: `UNSAT`; non-vacuity `deg4_flat_premises_sat`: `SAT`):**
   Given $\mathbf{a}_1 = (1, 0)$, $\mathbf{a}_2 = (-1, 0)$, $\mathbf{b}_1 = (b_x, b_y)$, $\mathbf{b}_2 = (-b_x, -b_y)$, the single strict inequality $\operatorname{cross}_2(\mathbf{a}_1, \mathbf{b}_1) > 0$ implies $0 < \theta(\mathbf{b}_1) < \theta(\mathbf{a}_2) < \theta(\mathbf{b}_2) < 2\pi$.
   Controlled mutants: reversed sign (`deg4_flat_1orient_reversed_mutant`: `SAT`) and relaxed $\ge 0$ tie (`deg4_flat_1orient_collinear_tie_mutant`: `SAT`).
2. **General degree-4 irreducible sufficiency (`deg4_crease_4orient_sufficient`: `UNSAT`; non-vacuity `deg4_crease_4orient_premises_sat`: `SAT`):**
   For arbitrary nonzero $\mathbf{b}_1, \mathbf{a}_2, \mathbf{b}_2 \in \mathbb{R}^2 \setminus \{\mathbf{0}\}$, the 4 consecutive strict inequalities $\operatorname{cross}_2(\mathbf{a}_1, \mathbf{b}_1) > 0$, $\operatorname{cross}_2(\mathbf{b}_1, \mathbf{a}_2) > 0$, $\operatorname{cross}_2(\mathbf{a}_2, \mathbf{b}_2) > 0$, $\operatorname{cross}_2(\mathbf{b}_2, \mathbf{a}_1) > 0$ imply $0 < \theta(\mathbf{b}_1) < \theta(\mathbf{a}_2) < \theta(\mathbf{b}_2) < 2\pi$.
   Controlled mutants: dropping *any* one of the 4 conjuncts (`deg4_crease_drop_a2b2_mutant`, `deg4_crease_drop_b1a2_mutant`, `deg4_crease_drop_a1b1_mutant`, `deg4_crease_drop_b2a1_mutant`) is `SAT`.
   Non-necessity witness (`deg4_crease_reflex_ccw_witness`: `SAT`): a strict CCW configuration with a reflex angle $\ge \pi$ fails one conjunct and safely takes the `radial_order` fallback.
3. **Degree-5 counterexample (`deg5_pentagram_double_wrap_mutant`: `SAT`):**
   For $n = 5$ rays, 5 consecutive $\operatorname{cross}_2 > 0$ inequalities do **not** imply single-turn CCW order (pentagram double-wrap), proving why the fast path must be restricted strictly to degree 4.

#### Part B — 3D `Orient3d` Lifting & Chain-Reuse Arguments (For Design Review — Not Formalised in Z3)
We bridge from actual 3D arrangement vertices $U, V, P_0, P_1, P_2, P_3 \in \mathbb{R}^3$ and `orient3d_filtered_err` to Part A's 2D model in five elementary steps (plus obligation 6 for connected-chain propagation):

1. **Right-handed edge-aligned orthonormal frame:**
   Since `arr.ComparePoints(u, v) < 0`, the exact endpoints satisfy $U \neq V$, so $\mathbf{a} = V - U$ has strictly positive length $L = \|\mathbf{a}\| > 0$ and unit axis $\hat{\mathbf{e}}_3 = \mathbf{a} / L$.
   For any reference piece $r_0$ with $\mathbf{d}_0 = P_{r_0} - U$ not collinear with $\mathbf{a}$, define its orthogonal projection onto $\mathbf{a}^\perp$:
   $$\mathbf{d}_0^\perp = \mathbf{d}_0 - (\mathbf{d}_0 \cdot \hat{\mathbf{e}}_3)\hat{\mathbf{e}}_3 \neq \mathbf{0}, \qquad \hat{\mathbf{e}}_1 = \frac{\mathbf{d}_0^\perp}{\|\mathbf{d}_0^\perp\|}, \qquad \hat{\mathbf{e}}_2 = \hat{\mathbf{e}}_3 \times \hat{\mathbf{e}}_1.$$
   Then $(\hat{\mathbf{e}}_1, \hat{\mathbf{e}}_2, \hat{\mathbf{e}}_3)$ is a right-handed orthonormal basis of $\mathbb{R}^3$ ($\det[\hat{\mathbf{e}}_1, \hat{\mathbf{e}}_2, \hat{\mathbf{e}}_3] = +1$).
   Express every $\mathbf{d}_i = P_i - U = x_i \hat{\mathbf{e}}_1 + y_i \hat{\mathbf{e}}_2 + z_i \hat{\mathbf{e}}_3$ with 2D projection $\mathbf{r}_i = (x_i, y_i) \in \mathbb{R}^2$. By construction, $\mathbf{r}_0 = (x_0, 0)$ with $x_0 = \|\mathbf{d}_0^\perp\| > 0$.

2. **Exact algebraic equivalence of 3D determinant and 2D `cross2`:**
   In the right-handed orthonormal basis $(\hat{\mathbf{e}}_1, \hat{\mathbf{e}}_2, \hat{\mathbf{e}}_3)$, $\mathbf{a} = (0, 0, L)$, so for any $i, j \in \{0, 1, 2, 3\}$:
   $$\det(\mathbf{a}, \mathbf{d}_i, \mathbf{d}_j) = (\mathbf{a} \times \mathbf{d}_i) \cdot \mathbf{d}_j = \det \begin{pmatrix} 0 & 0 & L \\ x_i & y_i & z_i \\ x_j & y_j & z_j \end{pmatrix} = L (x_i y_j - y_i x_j) = L \cdot \operatorname{cross}_2(\mathbf{r}_i, \mathbf{r}_j).$$
   Because $L > 0$, the exact sign of $\det(V - U, P_i - U, P_j - U)$ equals $\operatorname{sign}(\operatorname{cross}_2(\mathbf{r}_i, \mathbf{r}_j))$ identically; the axial offsets $z_i, z_j$ drop out completely.

3. **Equivalence of angular order with `ExactMeshBoolean.radial_order`:**
   In `ExactMeshBoolean.radial_order` (`mesh_ops/ExactMeshBoolean.cs`), the reference ray is $\mathbf{r} = \mathbf{d}_0$, $\mathbf{y} = \mathbf{a} \times \mathbf{d}_0 = L x_0 \hat{\mathbf{e}}_2$, and the half-plane class of $\mathbf{d}_i$ is determined by $\operatorname{sign}(\mathbf{y} \cdot \mathbf{d}_i) = \operatorname{sign}(L x_0 y_i) = \operatorname{sign}(y_i)$ and (when $y_i = 0$) $\operatorname{sign}((\mathbf{a} \times \mathbf{d}_i) \cdot \mathbf{y}) = \operatorname{sign}(L^2 x_0 x_i) = \operatorname{sign}(x_i)$, while within each open half-plane ($y_i > 0$ or $y_i < 0$) pieces are ordered by $-\operatorname{sign}((\mathbf{a} \times \mathbf{d}_i) \cdot \mathbf{d}_j) = -\operatorname{sign}(\operatorname{cross}_2(\mathbf{r}_i, \mathbf{r}_j))$.
   Thus `radial_order` sorts strictly by the exact same non-circular right-hand angular order `strictly_before_from_pos_x` around $\mathbf{a} = V - U$ (positive ray rescaling $\mathbf{r}_i \mapsto c_i \mathbf{r}_i$ for $c_i > 0$ preserves both `strictly_before_from_pos_x` and $\operatorname{sign}(\operatorname{cross}_2)$, reducing $\mathbf{r}_0 = (x_0, 0)$ to $(1, 0)$ and any opposite-ray pair $\mathbf{r}_2 = -\lambda \mathbf{r}_0$ ($\lambda > 0$) to $(-1, 0)$).

4. **Automatic non-collinearity and Fast Case 1 opposite-half-plane guarantee:**
   - **Non-zero projections ($\mathbf{r}_i \neq \mathbf{0}$):** If any $\mathbf{r}_i = \mathbf{0}$, then $\det(\mathbf{a}, \mathbf{d}_i, \mathbf{d}_j) = 0$ for all $j$. Hence any certified strict sign `turn(i, j) ∈ {+1, -1}` proves $\mathbf{r}_i \neq \mathbf{0}$ and $\mathbf{r}_j \neq \mathbf{0}$. In Fast Case 2, all 4 indices appear in strict `turn == +1` calls, certifying $\mathbf{r}_0, \mathbf{r}_1, \mathbf{r}_2, \mathbf{r}_3 \neq \mathbf{0}$ without an extra check.
   - **Fast Case 1 opposite half-planes:** Each non-degenerate arrangement piece $T_i$ incident to edge $U \to V$ with direction sign $s_i \in \{+1, -1\}$ has exact non-zero geometric normal $\mathbf{n}_i = s_i ((V - U) \times (P_i - U)) = s_i L (-y_i \hat{\mathbf{e}}_1 + x_i \hat{\mathbf{e}}_2) = s_i L \mathbf{r}_i^\perp$, positively proportional to its source `InputTriangle` exact normal `(Ti.NX, Ti.NY, Ti.NZ)`. If two non-degenerate arrangement triangles $T_i, T_j$ share the same unoriented exact plane (`arr.CanonicalPlane(4 * ot_i.Source) == arr.CanonicalPlane(4 * ot_j.Source)`), then $\mathbf{r}_j = \mu \mathbf{r}_i$ for some $\mu \in \mathbb{R} \setminus \{0\}$, whence $\mathbf{n}_j = \mu (s_j / s_i) \mathbf{n}_i$. Therefore $\mu < 0$ (strictly opposite half-planes, reducible by positive rescaling to $\mathbf{a}_2 = -\mathbf{a}_1$ and $\mathbf{b}_2 = -\mathbf{b}_1$) **if and only if** `ExactLimbSigns.Dot(Ti.NX, Ti.NY, Ti.NZ, Tj.NX, Tj.NY, Tj.NZ) * (s_i * s_j) < 0`. Checking `CanonicalPlane` **and** this exact oriented-normal/direction sign product (never `CanonicalPlane` + `dirSign` alone!) guarantees opposite half-planes even when coplanar pieces originate from oppositely oriented meshes. If the condition fails (same half-plane), Fast Case 1 does not trigger and falls back to `radial_order`.

5. **Floating-point filter soundness (zero new error bounds):**
   `ExactMeshBoolean.orient3d_filtered_err` already bounds both input-coordinate approximation error (`ExactMeshArrangement.ApproxError` in normalized coordinates) and floating-point determinant evaluation error via Hadamard's inequality and the permanent bound. Whenever `turn(i, j)` returns `+1` or `-1` (never `-2`), the exact determinant $\det(V - U, P_i - U, P_j - U)$ is guaranteed to have that strict sign. Whenever any filter call is undecided (`-2`) or `DisableFilters` is set, the fast path aborts and delegates to `ExactMeshBoolean.radial_order`.

6. **Connected-chain cyclic-order invariance (review obligation, §2.4):**
   The 4-step spherical-link decomposition in §2.4 (degree-2 vertices + two degree-4 punctures $p, p' \implies$ 4 paths + disjoint cycles; 4-distinct-`cgPatch`-IDs prevents any path from returning to $p$, forcing all 4 paths to connect $p \to p'$; disjoint cycles sit inside digons and do not alter the cyclic order; per-edge `runs` provides direction signs) guarantees that along any degree-2 chain of distinct-patch degree-4 patch-boundary edges, the directed cyclic order is invariant across every interior vertex. In addition to review sign-off, §5 includes a differential test comparing connected-chain dedup ON vs. OFF against un-deduplicated `ExactMeshBoolean.radial_order`.

### 2.6 Component Anchoring & Iterative DFS
- *Why §2.6 does not call `ExactMeshCells.Build`:* `ExactMeshCells.Build` builds a per-triangle edge table over **all** arrangement triangles (`861,508` pieces in `dense104` 192 balls) and calls unfiltered `BigInteger` `ExactMeshBoolean.radial_order` on every non-manifold edge. `4A-1` collapses coplanar-stack patches first (§2.3) so interior patch edges are never sorted, and replaces `radial_order` on degree-4 patch-boundary edges with connected-chain dedup + the filtered degree-4 `Orient3d` fast path (§2.4), while keeping the **exact same wedge-gluing convention** as `ExactMeshCells.Build`.
1. **Cell union-find:** For every patch-boundary edge, glue patch sides `2 * pid` (front) and `2 * pid + 1` (back) using the exact cyclic radial order (identical wedge convention to `ExactMeshCells.Build`: adjacent ordered entries `p` and next `q` join `(dp > 0 ? 2 * pp : 2 * pp + 1)` with `(dq > 0 ? 2 * pq + 1 : 2 * pq)`). Compact cells into `0 .. numCells - 1` deterministically by lowest side index.
2. **Deterministic adjacency:** Build per-cell adjacency lists `adj[c]` sorted deterministically by `(patchId, side)`.
3. **Exact per-component anchoring (1 `patch_winding` ray per connected cell-graph component — zero heuristics):**
   - The components and their start cells (the lowest cell of each) are found first by a serial integer traversal; the anchor rays of all components are then cast in parallel, each into its own slot (`cg_anchor_rays`, the same `patch_winding` call that the per-patch path casts in parallel; no reduction across threads, allow-listed in `core/ExactCodeAllowList.cs`), and the DFS below runs serially in ascending start-cell order. Without this, many disjoint components (one anchor each, e.g. `disjoint_3x60` in `benchmarks/BooleanCellGraph`) would cast serially what the per-patch path casts in parallel.
   - Scan `c = 0 .. numCells - 1` in ascending order. Whenever cell `c` is not yet visited:
     - Pick the lowest-indexed `cgPatch` `pid` incident to `c`, evaluate **1 exact anchor `patch_winding`** on `firstPiece[pid]` *(new)* (reusing `ExactMeshBoolean.patch_winding` verbatim, which returns the sparse `(m, w)` winding vector on the **front** side `2 * pid` of `pid`), unpack it into the dense `int[nm]` array `w` (initializing `nonZeroCount`), and if `c` is the back side `2 * pid + 1` of `pid`, add $\Delta(\text{pid})$ to `w`.
     - *Why no zero-ray max-$x$ shortcut:* An incident face at a max-$x$ vertex can have $n_x < 0$ whose $+x$ side enters the interior of even a single convex tetrahedron, and on non-convex solids an overhang can enclose an extreme face. Using 1 exact `patch_winding` call per connected cell-graph component eliminates the heuristic completely at negligible cost (typically 1 ray for a whole dense cluster, +1 per nested cavity or disjoint shell, versus hundreds of thousands of rays before) and is unconditionally exact for convex, non-convex, inverted, and self-intersecting solids.
4. **Iterative deterministic DFS with $O(N)$ state:**
   - Maintain a single mutable `int[nm]` winding array `w`, an $O(1)$ incremental `nonZeroCount` counter, and an explicit stack of `(cell, adjIdx, undoPatch, undoSign)` frames — zero recursion-depth risk and zero $O(C \cdot N)$ cell-vector memory.
   - Upon visiting cell `c`, convert dense `w` into `patch_winding`'s sparse `int[]` format (`Array.Empty<int>()` when `nonZeroCount == 0`, else an `int[2 * nonZeroCount]` array of `(m, w[m])` pairs for `w[m] != 0` in ascending `m` order — allocated once per visited cell and shared across all `join_pieces` roots whose front side lies in `c`, matching `patch_winding`'s `sparse.ToArray()` by contents), and assign `patchWinding[find(r)]` for every `join_pieces` root `r` in `firsts` whose `cgPatch[r]` front side `2 * cgPatch[r]` belongs to cell `c`.
   - Total exact rays drop from $O(\text{Patches})$ to **$O(\text{ConnectedComponents})$**, preserving 100% exactness for arbitrary nesting depth, cavities, and self-intersecting solids.

### 2.7 Exactness Obligations (`4A-1`)
- **O1 (No new error bound):** Every filtered sign uses `ExactMeshBoolean.orient3d_filtered_err` with `ExactMeshArrangement.ApproxError`; any undecided result falls back to `BigInteger` `radial_order`.
- **O2 (Degree-4 sufficiency, 3D lifting & chain reuse):** Z3 proves the 2D `cross2` guards (`deg4_flat_1orient_sufficient`, `deg4_crease_4orient_sufficient`, `deg5_pentagram_double_wrap_mutant`); §2.5 Part B provides the 3D `Orient3d`, opposite-half-plane, and 4-step spherical-link connected-chain arguments for review.
- **O3 (Coplanar stacks & `RegionClipping`):** Cell-graph patches never merge across differing canonical `(mesh, summedSign)` stack signatures or same-direction degree-2 representative-piece edges; `region_listed_before` prevents double-counting flat-edge region overlaps; crossing a patch adds/subtracts its exact sparse stack delta.
- **O4 (Arbitrary nesting, overhangs & cavities):** Every connected cell-graph component is anchored by 1 exact `patch_winding` call (zero geometric shortcuts).
- **O5 (Determinism):** Canonical edge ordering (`ComparePoints`), deterministic open/closed chain start edge, deterministic cell IDs, sorted adjacency lists, and iterative DFS yield identical output independent of thread scheduling.

---

## 3. Stage 3B (`2B`): Multi-Material Cellular Complexes (`ExactMeshPartition`)

### 3.1 Public API Surface (`namespace g3`)

```csharp
public enum PartitionMaterialRule
{
    LowestIndexWins = 0,     // lowest i with w[i] > 0 -> material id i + 1, else 0 (void)
    HighestIndexWins = 1,    // highest i with w[i] > 0 -> material id i + 1, else 0 (void)
    ExactOccupancyMask = 2,  // distinct non-zero occupancy tuple (w[i] > 0) -> deterministic id 1..K
    Custom = 3               // caller supplies Func<int[], int> MaterialOf (0 = void, >0 = material id; MaterialOf(0..0) must be 0)
}

public enum PartitionStatus
{
    Success = 0,
    InvalidInput = 1,
    OpenInput = 2,
    NotComputed = 3,
    RoundingNotClean = 4,
    BudgetExceeded = 5,
    Cancelled = 6,
    InconsistentOrientation = 7,
    SelfIntersectingInconsistent = 8
}

/// <summary>
/// Certified double enclosure [Lo, Hi] of an exact unrounded material volume, outward-rounded from
/// ExactInterval (Lo <= V_exact <= Hi). Mid and HalfWidth are uncertified double convenience helpers;
/// callers needing a certified upper bound should read Lo and Hi directly.
/// </summary>
public readonly struct MaterialVolumeInterval
{
    public double Lo { get; }
    public double Hi { get; }
    public MaterialVolumeInterval(double lo, double hi) { Lo = lo; Hi = hi; }
    public double Mid { get { return 0.5 * Lo + 0.5 * Hi; } }
    public double HalfWidth { get { return 0.5 * Hi - 0.5 * Lo; } }
}

/// <summary>
/// Self-contained 3D witness for an unresolvable shared=3 collapsed double face.
/// A, B, C are the rounded double vertex positions of the colliding face (valid even when StrictRounding fails and Complex is null).
/// </summary>
public readonly struct SharedThreeWitness
{
    public Vector3d A { get; }
    public Vector3d B { get; }
    public Vector3d C { get; }
    public Index2i SheetA { get; }                                // (BackMaterial, FrontMaterial) of first colliding sheet
    public Index2i SheetB { get; }                                // (BackMaterial, FrontMaterial) of second colliding sheet
    public SharedThreeWitness(Vector3d a, Vector3d b, Vector3d c, Index2i sheetA, Index2i sheetB)
    { A = a; B = b; C = c; SheetA = sheetA; SheetB = sheetB; }
}

public sealed class ExactMeshPartition
{
    // Inputs & configuration
    public IReadOnlyList<DMesh3> Inputs { get; }
    public PartitionMaterialRule Rule { get; set; } = PartitionMaterialRule.LowestIndexWins;
    public Func<int[], int> MaterialOf { get; set; }              // required iff Rule == Custom; must return >= 0 and MaterialOf(zeros) == 0
    public ExactMeshBoolean.OrientationModes Orientation { get; set; } = ExactMeshBoolean.OrientationModes.Refuse;
    public long MaxPieces { get; set; } = 0;                      // 0 = unlimited; matches ExactMeshBoolean.MaxPieces (long, ExactMeshBoolean.cs:305)
    public bool SimplifyFlatRegions { get; set; } = true;
    internal bool RegionClipping { get; set; } = true;            // internal, matching ExactMeshBoolean.RegionClipping (ExactMeshBoolean.cs:923)
    public bool SafeRounding { get; set; } = true;
    public bool StrictRounding { get; set; } = false;
    public bool AbsorbThinCells { get; set; } = true;
    public double RoundingMaxDisplacement { get; set; } = 1e-5;   // fraction of each connected component's diagonal (#2079)
    public int MaxRoundingCandidatesPerVertex { get; set; } = 0;  // 0 = unlimited; optional counted Policy R2 cap per defect vertex per pass
    public bool TrackFaceProvenance { get; set; } = false;
    public CancellationToken Cancellation { get; set; }

    // Constructors
    public ExactMeshPartition(IReadOnlyList<DMesh3> inputs);
    public ExactMeshPartition(DMesh3 a, DMesh3 b, DMesh3 c);      // convenience overload

    // Execution
    public bool Compute();

    // Status & diagnostics (Status starts at PartitionStatus.NotComputed before Compute())
    public PartitionStatus Status { get; } = PartitionStatus.NotComputed;
    public string Error { get; }
    public bool RoundingClean { get; }
    public int[] MaterialIds { get; }                             // sorted distinct non-zero material IDs present
    public IReadOnlyList<int> AbsorbedCells { get; }              // cell IDs absorbed because shared=3 collapsed and exact thickness <= 4 ulp(cellMaxAbs)
    public IReadOnlyList<SharedThreeWitness> SharedThreeWitnesses { get; } // 3D rounded-coordinate witnesses for unresolvable shared=3 faces if !RoundingClean
    public Dictionary<string, long> Counts { get; }               // includes partition_r2_candidates, partition_r2_work_cap_hits
    public Dictionary<string, long> PhaseMilliseconds { get; }    // includes arrangement/classification plus stage1, audit, policy_r2, absorption

    // Synchronized output views (valid when Compute() == true)
    public NTMesh3 Complex { get; }                               // conformal non-manifold complex (1 shared vertex per junction)
    public Index2i[] InterfaceMaterials { get; }                  // per Complex tid: (BackMaterial, FrontMaterial), Back > Front >= 0
    public TriangleProvenance[] ResultProvenance { get; }         // non-null iff TrackFaceProvenance == true (aligned with Complex.MaxTriangleID)
    public Dictionary<int, MaterialVolumeInterval> ExactMaterialVolumes { get; } // certified outward-rounded [Lo, Hi] on unrounded E_s (recomputed if cells absorbed)
    public Dictionary<int, bool[]> OccupancyMaskOfMaterial { get; }     // populated when Rule == ExactOccupancyMask

    // Per-material closed 2-manifold extraction (bit-identical shared interfaces, outward normals)
    public DMesh3 ExtractMaterial(int materialId);
}
```

*API compatibility:* Purely additive public types in `namespace g3` (keeping `internal struct ExactInterval` internal); zero breaking changes to upstream `1.0.324`.

### 3.2 Cell/Sheet Data Model & Exact Construction (Unrounded $E_s$)
1. **Input validation & `prepare_input` semantics:**
   - Verify `Inputs != null && Inputs.Count > 0` (empty input list returns `PartitionStatus.InvalidInput`, matching `ExactMeshBoolean.cs:1006`), every input mesh is non-null and finite (no `NaN`/`Infinity` coordinates), `MaxPieces >= 0`, `RoundingMaxDisplacement >= 0` and finite, and `MaterialOf != null` iff `Rule == Custom`.
   - For `Rule == Custom`, invoke `MaterialOf(new int[Inputs.Count])` up-front and **require it to return `0`** (the unbounded exterior cell has winding vector `0…0` and must be void so all material regions are bounded and volume additivity holds; a nonzero or negative return fails immediately with `PartitionStatus.InvalidInput`).
   - Run the same input preparation as `ExactMeshBoolean.prepare_input` using `this.Orientation` (default `Refuse`):
     - **Closedness & orientation modes:** An input must be closed in the winding-number sense (after optional reorientation per `Orientation`):
       - Under `Orientation == Refuse`: closed-modulo-2 inputs with flipped triangles fail with `PartitionStatus.InconsistentOrientation`; open inputs fail with `PartitionStatus.OpenInput`.
       - Under `Orientation == AreaMajority`: minority flipped triangles per orientable component are reoriented consistently; remaining open or non-orientable inputs fail with `PartitionStatus.OpenInput`.
       - Under `Orientation == ByNesting`: embedded closed-modulo-2 inputs are oriented by nesting parity (including inside-out shells); a self-intersecting inconsistently oriented input fails with `PartitionStatus.SelfIntersectingInconsistent`, and a non-embedded input with a consistently oriented negative-volume component fails with `PartitionStatus.InconsistentOrientation` (class doc of `OrientationModes.ByNesting`, `ExactMeshBoolean.cs:279-282`; the check is `negative_volume`, used at `:1382`); remaining open inputs fail with `PartitionStatus.OpenInput`.
     - **Inverted inputs:** Under default `Orientation == Refuse` (and `AreaMajority`), consistently oriented inside-out shells are **not** reoriented (`w = -1`, so `w[i] > 0` is false and the shell contributes void, matching `ExactMeshBoolean` semantics). Under `Orientation == ByNesting`, embedded inverted shells are reoriented outward.
     - **Degenerate & duplicate inputs:** `prepare_input` (`ExactMeshBoolean.cs:1478`) keeps zero-area triangles; `ExactMeshArrangement` subsequently flags them in `triDegenerate` (declared `ExactMeshArrangement.cs:240`, set at `:1721`) and does not output them (class doc, `ExactMeshArrangement.cs:26`). Duplicate/identical inputs (or duplicated faces within an input) are valid under winding-number semantics (e.g., two identical inputs $M_0 = M_1$ yield $w = (1, 1)$ inside, resolved deterministically by `Rule`: `LowestIndexWins` $\to 1$, `HighestIndexWins` $\to 2$, `ExactOccupancyMask` $\to (true, true)$).
   - Non-empty input lists whose meshes all have zero non-degenerate triangles succeed cleanly (`PartitionStatus.Success`) with an empty `Complex`, empty `MaterialIds`, and `RoundingClean = true`.
2. **Exact arrangement:** Run `ExactMeshArrangement(Inputs)` with `SelfIntersections = true`, `RegionClipping = this.RegionClipping`, and `MaxPieces = this.MaxPieces` (failing cleanly with `PartitionStatus.BudgetExceeded` if the piece budget is exceeded).
3. **Cell-graph classification (reusing `4A-1`):**
   - Form `cgPatch`es by canonical coplanar-stack signature (applying `region_listed_before` and the opposite-direction degree-2 representative-piece merge guard from §2.3), glue patch sides into 3D cells via `4A-1`'s boundary-edge radial sort (including connected-chain dedup and the filtered degree-4 `Orient3d` fast path), and run iterative deterministic DFS (with 1 exact `patch_winding` anchor per connected cell-graph component) to evaluate `cellMat[c] = EvalMaterial(w)` *(new helper)* for every 3D cell `c`.
   - For `Rule == Custom`, validate `cellMat[c] >= 0` for every cell (a negative return fails cleanly with `PartitionStatus.InvalidInput`; the unbounded cell has `w == 0…0`, already validated to return `0`).
   - For `Rule == ExactOccupancyMask`, sort distinct non-zero boolean occupancy tuples lexicographically before assigning deterministic material IDs `1 .. K` so IDs do not depend on traversal order.
4. **Exact unrounded per-material volumes (`MaterialVolumeInterval` via internal `ExactInterval`):**
   - Compute `ExactMaterialVolumes[m]` in a single pass over all kept interface pieces $(p, \text{BackMat}, \text{FrontMat})$ from unrounded exact points `arr.Exact(id)` using local-origin-shifted `ExactInterval` summation (reusing the internal interval helpers in `BooleanVolumeGradient` / `math/ExactIntervals.cs`), storing the **outward-rounded** certified `[Lo, Hi]` endpoints in `MaterialVolumeInterval` (`Lo <= V_exact <= Hi`).
   - Each piece oriented with `BackMat > FrontMat` contributes $+\Delta V(p)$ to `BackMat` and (if `FrontMat > 0`) $-\Delta V(p)$ to `FrontMat`.
   - **Exact additivity:** Because the unbounded cell is always void (`0`) and every interior interface cancels identically between its two adjacent materials, $\sum_{m > 0} V(m)$ encloses $V(\bigcup \{x : \text{EvalMaterial}(w(x)) > 0\})$ within certified interval bounds.
   - **Synchronization after `AbsorbThinCells`:** If Stage 2 (§3.3) absorbs one or more sub-resolution cells and updates `cellMat`, `ExactMaterialVolumes` is **recomputed from unrounded `arr.Exact(id)` vertices on the final `cellMat`** so `ExactMaterialVolumes`, `MaterialIds`, `Complex`, and `ExtractMaterial(m)` always refer to the exact same partition and preserve exact additivity.
5. **Interface sheet extraction & canonical orientation:**
   - Keep representative piece $i$ iff `cellMat[front] != cellMat[back]`.
   - Orient each kept piece canonically so `BackMaterial > FrontMaterial` (outer boundaries against void `0` always have outward normals).
   - Group kept pieces into **interface sheets** keyed by ordered pair `(BackMaterial, FrontMaterial)` (`Back > Front >= 0`). Every sheet is a surface whose boundary edges lie strictly on **junction curves** (edges shared by $\ge 3$ sheets), and a sheet may also touch itself along a **self-contact non-manifold edge or pinch vertex** (handled by the manifold split in §3.3 Stage 1 below).
6. **Per-sheet exact planar simplification:**
   - When `SimplifyFlatRegions == true`, run `ExactPlanarSimplify` **independently on each interface sheet** (never passing per-piece sheet keys into `SetGroupKeys(int[])`, because `ExactPlanarSimplify.SetGroupKeys` indexes by input triangle `source[i]`, and a single input triangle can span multiple interface sheets).
   - Enable `EnablePreserveSources()` (PR `#1764`) when `TrackFaceProvenance == true`.
   - *Conformal preservation:* Within each sheet, every junction curve, quad-corner vertex, and self-contact non-manifold edge/pinch vertex is either an open boundary edge or a non-manifold edge/vertex of that sheet. Because `ExactPlanarSimplify.fan()` removes only strictly interior vertices whose incident triangles form a closed 2-manifold fan with matching keys, **every junction curve, quad-corner, and self-contact vertex stays fixed and conformal automatically**, without modifying `ExactPlanarSimplify`.

### 3.3 Sheet-Decomposed Coupled Rounding (Policy R2) & `shared = 3` Handling

In Spike `2B-0` Part B (9 adversarial fixtures $\times$ 6 frames = 54 cases, uncommitted local scratch probe on `master` `2959dfaa`, audited with exact `ExactTriangleIntersection`, [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) §4):
- **RAW double rounding:** `21 / 54` (`38.9%`) clean.
- **Policy R1** (per-sheet `MeshRoundingRepair` with `FixedVertexF` selecting seam vertices and `FixedHard = true`): still `21 / 54` (`38.9%`) — insufficient alone because triple-junction defects sit on the seam vertices themselves.
- **Policy R2** (coupled seam-vertex moves across all incident sheets): **`48 / 48` (`100.0%`)** across all 8 non-1-ulp fixtures and **`51 / 51` (`100.0%`)** across all resolvable cases (overall `51 / 54 = 94.4%`), including `0.1°` acute dihedral seams, `4mat_quad_spheres` (960 tris, 5 quad corners: `33d/69x -> 0d/0x` in 41 ms), `3mat_nested_cut`, `8mat_dense_boxes` (33 sheets, 329 triple edges, 48 quad corners), and rotated UTM `5.5e6`.
- **Root cause of the 3 leftovers (`3mat_1ulp_coplanar@s2e-20`, `@s2e+20`, `@UTM_rot`):** all 3 contained **`shared = 3` collapsed double faces** (two distinct sheets sharing the exact same 3 vertex IDs after a 1-ulp slab collapsed to zero thickness). By Z3 proof `shared3_3d_no_strict_separator` (`UNSAT` in `tools/Z3Pilot/boolean_next_phase_spikes.py`, contrasted with `shared3_3d_split_vertex_mutant` and `shared2_3d_hinge_separable`, both `SAT`), no vertex move in $\mathbb{R}^9$ can strictly separate two triangles sharing all 3 vertex IDs.

```mermaid
flowchart TD
    A["Kept Interface Sheets S_{b,f} (exact vertex IDs)"] --> B["Stage 1: Manifold Split + Per-(Sheet, Component) Interior Repair<br/>Split each sheet by complex component &amp; self-contact edges into manifold DMesh3s;<br/>MeshRoundingRepair with FixedVertexF selecting junction &amp; seam vertices,<br/>FixedHard = true, MaxDisplacement scaled to compDiag(c)"]
    B --> C["Global Exact Audit (TriangleBoxTree + ExactTriangleIntersection)<br/>Detect IsDegenerate and IntersectsBeyondShared"]
    C -->|"0 degs and 0 crossings"| G["Build Conformal NTMesh3 Complex<br/>RoundingClean = true"]
    C -->|"defects present"| D["Stage 2: Policy R2 Coupled Seam-Vertex Moves<br/>Move all incident sheets &amp; split copies together (26 dirs x pow2 ladder)<br/>bounded by RoundingMaxDisplacement * compDiag(v), checked via TriangleBoxTree"]
    D -->|"re-audit: 0 degs and 0 crossings"| G
    D -->|"shared=3, inverted, or degen/crossing defects?"| E{"AbsorbThinCells and<br/>exact cell thickness &lt;= 4 ulp(cellMaxAbs)?"}
    E -->|"Yes"| F["Absorb thin cell into deterministic neighbor,<br/>record in AbsorbedCells, recompute ExactMaterialVolumes, re-run from Stage 1"]
    E -->|"No"| H["Record SharedThreeWitnesses (rounded 3D coords + sheet keys), RoundingClean = false<br/>StrictRounding ? fail(RoundingNotClean) : return with !RoundingClean"]
```

Engineering requirements for the production implementation:
1. **When `SafeRounding == false`:** Emit rounded double coordinates (`arr.PointsToVectors`), skip Stage 1 (and its `[2^-200, 2^200]` range gate) and Stage 2, run the global exact audit and exact orientation audit to set `RoundingClean` and `SharedThreeWitnesses`, fail with `PartitionStatus.RoundingNotClean` if `!RoundingClean && StrictRounding`, else build `Complex`.
2. **Stage 1 manifold decomposition & per-component tolerance scaling:**
   - Because a `DMesh3` cannot store non-manifold edges and disjoint complex components must stay isolated, each interface sheet `(BackMat, FrontMat)` is partitioned by complex connected component `c` and any self-contact non-manifold edges/pinch vertices are deterministically split into manifold `DMesh3` copies (using the same deterministic edge/vertex splitting as `ExactMeshBoolean.assemble`), keeping a `localVid -> globalExactVid` map.
   - On each manifold `(sheet, comp)` copy, run `MeshRoundingRepair` with **`FixedVertexF` selecting all junction-curve and split self-contact seam vertices, and `FixedHard = true`** (which keeps those vertices strictly fixed and disables `RemoveTinyComponents` so no pinned seam vertex is lost). **Supported coordinate range (`SafeRounding = true`):** `MeshRoundingRepair` supports coordinates in `[2^-200, 2^200]`; if any sheet reports `OutsideRange` or `ScaleNotFinite`, Stage 1 did not run, `RoundingClean` is set to `false` (never silently reported clean), and `StrictRounding = true` refuses with `PartitionStatus.RoundingNotClean`.
   - **Stage 1 / Stage 2 per-component scale alignment (#2079):** Define `compDiag(c)` as the bounding-box diagonal of complex connected component `c`, so an isolated distant component can never inflate another component's tolerance or change its rounded vertices. Because `MeshRoundingRepair` computes its drift bound per sub-component as `max(MaxDisplacement * size, UlpFactor * ulp(largest abs coordinate of the sub-component), AbsoluteTolerance)`, where `size` is the diagonal of the `(sheet, c)` mesh's largest component, `sheetDiag` (`component_scales`, `MeshRoundingRepair.cs:1173-1219`: `size` at `:1184`, ulp term at `:1209-1210`, bound at `:1213`; `MaxDisplacement` is declared at `:166`), Stage 1 passes **`MaxDisplacement = RoundingMaxDisplacement * (compDiag(c) / sheetDiag)`** when `sheetDiag > 0` (and `AbsoluteTolerance = RoundingMaxDisplacement * compDiag(c)` when `sheetDiag == 0`), keeping `UlpFactor = 256` unchanged. This aligns only the **relative term**, and only **up to rounding**: `(RoundingMaxDisplacement * (compDiag(c) / sheetDiag)) * sheetDiag` is not bit-equal to `RoundingMaxDisplacement * compDiag(c)` (two floating-point roundings, relative error $\le 2^{-53}$ each, the unit roundoff). The **ulp term is not aligned**: Stage 1 uses `256 * ulp` of the largest absolute coordinate of the *sheet sub-component* of each vertex (a subset of complex component `c`). So the **combined drift bound of an interior vertex in Stage 1 is** `D1(v) = max(RoundingMaxDisplacement * compDiag(v), 256 * ulp(sheetCompMax(v)))` up to the rounding of the relative term, and in UTM-like frames (large coordinates, small extent) the ulp term dominates. Stage 2 therefore uses the same form of bound per component (requirement 4 below, `D2(v)`), so that `D1(v) <= D2(v)` for every vertex up to that rounding: no Stage 1 move of an interior vertex exceeds what Stage 2 allows a seam vertex. Seam vertices are fixed in Stage 1 (`FixedHard`) and only move in Stage 2.
3. **$O(F \log F)$ global audit, exact orientation check & local 1-ring checks:** Use `TriangleBoxTree` (never $O(F^2)$ nested loops) for global audits and for checking candidate coupled seam-vertex moves in $O(\text{deg}(v) \cdot \log F)$, using each triangle's own `compDiag(v)` for the area degeneracy threshold. In addition to degeneracies, `shared = 3`, and crossings, run an exact post-rounding orientation audit per positive material shell (`ExactPredicates.VolumeSign` + `ExactRayTriangle` nesting parity) so an inverted or zero-volume rounded shell is never reported clean (and when `AbsorbThinCells = true`, is absorbed only if its certified exact unrounded thickness is `<= 4 * ulp(cellMaxAbs)`).
4. **Power-of-two scale-invariant step ladder in Policy R2:**
   - For each seam vertex with original rounded coordinate `p`, define `maxAbsCoord` *(new)* $= \max(|p_x|, |p_y|, |p_z|)$, and derive the base step using `ExactMeshBoolean.ilogb_pos` / `ExactMeshBoolean.ldexp_exact` relative to `maxAbsCoord` and `compDiag(v)` (avoiding `Math.Max(1.0, maxAbsCoord)` so $2^k$ scales remain strictly invariant down to tiny scales).
   - Fixed deterministic 26-direction table, ascending global vertex ID order, at most 4 passes, and a hard cap on cumulative displacement `<= D2(v) = max(RoundingMaxDisplacement * compDiag(v), 256 * ulp(compMaxAbs(v)))` measured from the original rounded position (no multi-pass drift), where `compDiag(v)` and `compMaxAbs(v)` are the bounding-box diagonal and largest absolute coordinate of the connected component of the complex that contains `v` (a superset of any sheet sub-component of `v`, so `D2(v) >= D1(v)`; `ulp` is a power of two, so $2^k$ scales stay bit-identical). `maxAbsCoord` of `v` is used only to pick the base step. All incident sheets and split copies referencing the same `globalExactVid` move together before re-welding into the conformal `NTMesh3` `Complex`.
   - Where a short junction edge (`< RoundingMaxDisplacement * compDiag(v)`) causes a degenerate sliver that no pure vertex move clears, permit **coupled junction-edge collapse** simultaneously across all incident sheets iff every incident sheet preserves its manifold link condition and global exact non-intersection holds.
5. **Explicit `shared = 3` detection, single thin-cell absorption threshold (`<= 4 ulp`), and honest witness refusal:**
   - Scan all surviving triangles for unordered global vertex triples `(a, b, c)` appearing on $\ge 2$ distinct sheets (or duplicated with opposite orientation).
   - **Single consistent sub-resolution absorption threshold (used everywhere in this spec):** A closed cell `c` bounded by a `shared = 3` collapsed double-face pair, an inverted/zero-volume rounded shell, or (when `SafeRounding == true`) a sheet retaining degenerate triangles or crossing pairs after Policy R2 is absorbed **if and only if** `AbsorbThinCells == true` **and** its unrounded exact thickness $t_{\text{exact}}(c) = 2 |V_{\text{exact}}(c)| / A_{\text{exact}}(c)$ (certified via `ExactInterval` bounds on `arr.Exact(id)`) satisfies the test below. **An undecided interval refuses:** a cell is absorbed only if the certified *upper* bound `Hi(t_exact(c))` is `<= 4 ulp(cellMaxAbs(c))`; if the interval straddles the threshold, the cell is not absorbed (it takes the `RoundingNotClean` path of the last bullet), so no cell thicker than the threshold is ever absorbed. (Equivalently, `2 |V| <= 4 ulp * A` may be decided exactly in rationals; the two are the same set up to the undecided band.)
     $$t_{\text{exact}}(c) \le 4 \cdot \operatorname{ulp}(\text{cellMaxAbs}(c))$$
     where `cellMaxAbs(c)` *(new)* is the largest absolute rounded coordinate of `c`'s vertices, and `ulp(x)` is defined like `MeshRoundingRepair.ulp` (`MeshRoundingRepair.cs:2891`): `2^(ilogb_pos(x) - 52)` (`ldexp_exact(1.0, ilogb_pos(x) - 52)`) for normal `x >= 2^-1022`, and `double.Epsilon` for zero and subnormal `x` (so `4 * ulp` never underflows to `0`). This matches `SafeRounding`'s 4-ulp sub-resolution rule in `docs/guides/booleans-and-imprint.md` and is power-of-two scale-invariant. **Limit (see `SAFE_ROUNDING.md`, "Known limit: no fixed multiple of the ulp is safe for every placement"):** the threshold depends on the coordinates' magnitude, so it is invariant under the $2^k$ scales of `Similarity.All()` (bit for bit) but **not under translations or rotations**: a fixture can absorb in one frame and be refused in another (`Utm`, `RotatedUtmMillimetre`); the tests of §5 must expect that and compare only within the same frame class. Any cell thicker than $4 \cdot \operatorname{ulp}(\text{cellMaxAbs}(c))$ (including any real `1e-5`-thick material layer) is **never** silently absorbed. Note that when an entire input material or enclosed cavity has certified thickness $\le 4 \cdot \operatorname{ulp}(\text{cellMaxAbs}(c))$, absorption can remove that material completely (leaving an empty partition if all materials absorb into void) or fill that cavity; every absorbed cell is reported in `AbsorbedCells`.
   - **Deterministic absorption target:** Reassign `cellMat[c]` to an adjacent material from the set $N(c)$ of distinct neighbor materials of `c` (for `shared = 3`, across the collapsed `(SheetA, SheetB)` pair; for inverted shells or degenerate/crossing defect sheets, across all sheets bounding `c`, excluding `cellMat[c]`):
     - `LowestIndexWins`: smallest nonzero material ID in $N(c)$ (choosing void `0` **only** when every neighbor in $N(c)$ is void).
     - `HighestIndexWins`: largest nonzero material ID in $N(c)$ (choosing void `0` **only** when every neighbor in $N(c)$ is void).
     - `ExactOccupancyMask` and `Custom`: neighbor in $N(c)$ with the **largest shared interface area** with `c` (computed in the power-of-two normalized double frame — bit-identical across $2^k$ scales; note that an exact area tie can flip under a general rotation due to double rounding; equal-area ties break by smallest nonzero material ID, choosing void `0` **only** when every neighbor in $N(c)$ is void).
     Record `c` in `AbsorbedCells`, **recompute `ExactMaterialVolumes`** from unrounded `arr.Exact(id)` vertices on the updated `cellMat`, and **re-run from Stage 1** as in the flowchart (per-sheet simplification, manifold split, per-sheet rounding, global audit and, if needed, Policy R2; bounded by a finite cap $\le \text{numCells}$ absorptions).
   - If `AbsorbThinCells == false`, or any defect cell exceeds $4 \cdot \operatorname{ulp}(\text{cellMaxAbs}(c))$, or a defect remains unresolvable: set `RoundingClean = false`, populate `SharedThreeWitnesses` (with self-contained `SharedThreeWitness` structs holding the **rounded `double` vertex positions `A, B, C`** of the colliding face and `(SheetA, SheetB)` keys, sorted deterministically — valid even when `StrictRounding == true` leaves `Complex == null`), and if `StrictRounding == true`, return `false` with `Status = PartitionStatus.RoundingNotClean` and a descriptive `Error`.
6. **Provenance preservation:** When `TrackFaceProvenance == true`, carry provenance across Stage 1 using a shared static helper `RederiveProvenance` *(new)* factored out of `ExactMeshBoolean.rederive_provenance` (taking a `DMesh3` and its before-rounding triangles/provenance) and across Stage 2 (coupled vertex moves preserve triangle connectivity 1:1).

### 3.4 Output Views, Conformality & Failure Modes
- **`Complex` (`NTMesh3`):**
  - Constructed from the final global vertex array and surviving sheet triangles; every junction vertex appears once, every interface triangle appears once with `InterfaceMaterials[tid] = new Index2i(backMat, frontMat)` (`backMat > frontMat >= 0`), and `Complex.EnableTriangleGroups()` + `Complex.SetTriangleGroup(tid, sheetId)` assigns a deterministic sheet ID (read via `Complex.GetTriangleGroup(tid)`).
- **`ExtractMaterial(int materialId)` (`DMesh3`):**
  - Collects every `Complex` triangle with `BackMaterial == materialId` (kept forward) or `FrontMaterial == materialId` (reversed `(a, c, b)`), copying the **bit-identical `Vector3d` coordinates** from `Complex`.
  - If a single material touches itself along a non-manifold edge or pinch vertex (e.g. checkerboard cubes of the same material), applies the same deterministic vertex/edge splitting used by `ExactMeshBoolean.assemble` so `ExtractMaterial(m)` is always closed and 2-manifold.
  - **Shared interface conformality:** For any two adjacent materials $a < b$ without self-pinch, every shared interface triangle in `ExtractMaterial(a)` has a bit-identical vertex-coordinate twin with exact opposite winding in `ExtractMaterial(b)`.
- **Failure modes (explicit status contracts):**
  - `NotComputed`: initial status before `Compute()` is called.
  - `InvalidInput`: null or empty input list (`Inputs.Count == 0`), null input mesh, non-finite vertex coordinate (with vertex witness in `Error`), `Rule == Custom` with `MaterialOf == null` or `MaterialOf(zeros) != 0`, custom `MaterialOf` returning `< 0`, or invalid `MaxPieces` / `RoundingMaxDisplacement`.
  - `InconsistentOrientation`: `Orientation == Refuse` and a closed-modulo-2 input has flipped triangles, **or** `Orientation == ByNesting` and a non-embedded input has a consistently oriented negative-volume component (class doc of `OrientationModes.ByNesting`, `ExactMeshBoolean.cs:279-282`; the check is `negative_volume`, used at `:1382`).
  - `SelfIntersectingInconsistent`: `Orientation == ByNesting` and a self-intersecting input has inconsistently oriented components.
  - `OpenInput`: any input mesh is not closed in the winding-number sense (after optional reorientation per `Orientation`).
  - `BudgetExceeded`: `MaxPieces > 0` and the exact arrangement piece count exceeds `MaxPieces`.
  - `RoundingNotClean`: `StrictRounding == true` and global exact audit finds remaining degeneracies, crossings, or unabsorbed `shared = 3` faces (`RoundingClean = false`, `Complex = null`, `SharedThreeWitnesses` populated with rounded 3D coordinates and sheet keys).
  - `Cancelled`: `Cancellation.IsCancellationRequested` observed during arrangement, classification, or rounding; leaves no stale prior results.

---

## 4. Determinism, Analyzer Scope & Mutation Tooling Plan

- **Exact-code & determinism analyzers (`G3E0001-3`, `G3D0001-9`):**
  - `mesh_ops/ExactMeshBoolean.cs` and `mesh_ops/ExactMeshPartition.cs` both match `mesh_ops/ExactMesh*.cs` in `.editorconfig` (line 34) for `G3E0001-3` / `RS0030` (no `float`, no FMA, no unapproved parallel loops).
  - Because `.editorconfig` line 58 lists `G3D0001-9` determinism-proof files individually (currently naming `ExactMeshBoolean.cs` but not `ExactMeshPartition.cs`, which does not exist yet in this docs-only PR), the **Stage 3B implementation PR must explicitly add `mesh_ops/ExactMeshPartition.cs` to `.editorconfig` line 58 (`G3D0001-9`)** and line 69 (`CS1591`), verified by `DeterminismScopeAnalyzerTests`.
  - All hash collections used for output order are sorted deterministically by `ComparePoints` or integer IDs before emitting vertices, triangles, or DFS order.
  - Any `NTMesh3` members called from `ExactMeshPartition.cs` (e.g. `AppendVertex`, `AppendTriangle`, `EnableTriangleGroups`, `SetTriangleGroup`, `GetTriangleGroup`) will be audited and listed in `DeterministicApis.txt` and `docs/design/DETERMINISM_PROOF.md`.
- **Mutation shards (`AGENTS.md`):**
  - `ExactMeshBoolean.cs` (`4A-1`): covered by existing `stryker-mesh-boolean-*.json` shards (line spans updated via `python3 tests/mutation/resplit.py apply`; new `4A-1` test class/method names match existing shard `test-case-filter`s).
  - `ExactMeshPartition.cs` (`2B`): add a new `tests/mutation/stryker-mesh-partition.json` shard config **and** coordinate the corresponding `paths` / matrix addition in `.github/workflows/mutation.yml` with the coordinator (per `AGENTS.md`, since `mutation.yml` edits gate every PR; baseline seeded on `master` after merge per `CLAUDE.md`).

---

## 5. Acceptance & Test Plan (Tier L — per `docs/design/ACCEPTANCE_STRATEGY.md`)

1. **Stage 3A (`4A-1`) Differential Oracle & Benchmark:**
   - **Fast PR xUnit differential tests ($\le 5$ s per test):** `4A-1` forced ON (lowering `CellGraphMinMeshes` / `CellGraphMinPatches`) vs. OFF across: `dense104` (`6` and `12` balls), coplanar stacks (including oppositely oriented coplanar faces to exercise §2.5 Fast Case 1's oriented-normal guard, and `RegionClipping` flat-edge stacks), connected-chain dedup ON vs. OFF against un-deduplicated `radial_order` (including both open chains and closed junction-free loops), nested concentric shells/cavities, disjoint multi-component meshes, non-union operations (`Intersection`, `Difference`, `AtLeast(k)`, `XOR`, including `arr.CulledCount > 0` gate fallback), and `Similarity.All()`.
   - **`24`-ball differential test:** Tag `dense104` at `24` balls (running both `4A-1` ON and OFF) with **`[Trait("Category", "Slow")]`** (unless measured $< 5$ s in Release CI during Stage 3A implementation, in which case the measured ON + OFF timings are recorded in the PR). Measured `1.23` s: untagged, kept in its own class `ExactBooleanCellGraphSlowTests` so the narrowed Stryker filters of the boolean shards skip it.
   - **Large scaling differential & timing in `benchmarks/` (and optional `[Trait("Category", "Nightly")]`):** `dense104` at `48`, `96`, and `192` balls (reproducible before/after numbers in `benchmarks/` without breaching the 5 s PR unit-test cap).
   - Gate: `0` classification mismatches, **bit-identical** keep/flip, `Result`, `CertificateKeep`, and `ResultProvenance` on every case (`Counts` and `PhaseMilliseconds` differ by design), and `0%` overhead on binary booleans (`nm == 2`).
2. **Stage 3B (`2B`) Two-Clause Acceptance Bar & Independent Oracle:**
   - **Clause 1 ($\ge 98\%$ clean conformal on resolvable, non-collapsed junctions):** Across multi-material fixtures (3-mat ortho boxes, acute wedges `15° / 5° / 1° / 0.1°`, 4-mat quad spheres, nested concentric shells cut by a wedge, 8-mat dense rotated boxes, flush coplanar strata, self-contacting same-material checkerboards, all 4 `PartitionMaterialRule` modes, and `Similarity.All()` including `Pow2Small`, `Pow2Large`, `Utm`, and `RotatedUtmMillimetre`):
     - **Independent single-arrangement N-ary `ExactMeshBoolean` oracle (4A-1 forced OFF):** For each material $m > 0$, run **one N-ary `ExactMeshBoolean`** on `Inputs` with `WindingPredicate = w => EvalMaterial(w) == m` (`ExactMeshBoolean.cs:367`), `RetainClassification = true`, `RecordCertificate = true`, and **`CellGraphMinMeshes = int.MaxValue`** (so the oracle runs per-patch `patch_winding`, not the `4A-1` DFS under test, and performs **no** intermediate rounding). **Same configuration as the partition under test:** the oracle uses the same `Inputs`, `Orientation`, `RegionClipping`, `DisableFilters`, `Seed`, `StrictRounding`, `RoundingUlpFactor` and `RoundingAbsoluteTolerance` (the oracle's `Rounding.MaxLength` depends on them; `StrictRounding` zeroes both the ulp factor and the absolute tolerance, `ExactMeshBoolean.cs:529, 1245`), and `CullOutsideA` is moot (a `WindingPredicate` is set). The per-piece `CertificateKeep` comparison assumes identical arrangement piece indices, so the test first asserts equal piece counts and equal piece vertex data in both arrangements; a mismatch there fails the fixture before any classification is compared.
       - *Unrounded exact comparison (zero tolerance):* Compare `ExactMeshPartition`'s unrounded kept/flipped interface classification for material $m$ against the oracle's unrounded `CertificateKeep` / `RetainClassification` on the arrangement pieces (`0` classification mismatches), and verify `ExactMaterialVolumes[m]` overlaps the oracle's exact unrounded volume enclosure (`SolidBooleanPipeline.ComputeExactQuantities` / `BooleanVolumeGradient`).
       - *Rounded comparison (exempting fixtures where `AbsorbThinCells` absorbed a cell, i.e. `AbsorbedCells.Count > 0`, which are checked under Clause 2 and against post-absorption `cellMat`):* Verify exact topological agreement (connected-component count, Euler characteristic, closedness, cleanliness) between rounded `ExtractMaterial(m)` and the rounded oracle, **but only where the oracle removed no component**: the oracle keeps `RemoveTinyComponents` at its default and may remove any tiny or thin component (below the bound, with the removal reasons of `MeshRoundingRepair.cs:44-60`: below resolution, still defective, volume changed by more than a factor 2, not measured; listed in `Rounding.RemovedComponentInfos`), whereas Stage 1 runs with `FixedHard`, which removes none (`MeshRoundingRepair.cs:1012, 1058`). A `RemovedComponentInfo` (`MeshRoundingRepair.cs:398-421`) has `Triangles`, `Area`, `Volume`, `Thickness`, `Bounds`, `Reason` and `Resolvable` but no vertex count or genus, so the Euler characteristic of a removed component cannot be read from it. For a material where the oracle's `RemovedComponentInfos` is non-empty, the check therefore excludes from the partition's `ExtractMaterial(m)` the components that correspond to the removed ones, and compares the component count and Euler characteristic of the rest; the volume check below still applies. **Matching rule:** the oracle's `Bounds` is the box after its own rounding, while the partition's components went through a different rounding, so an exact box match usually fails. A removed oracle component matches a partition component if the partition component's box lies within the oracle `Bounds` expanded by $2\delta$ ($\delta$ as defined below), and the match must be **one-to-one**: each removed oracle component matches exactly one partition component and vice versa. The ambiguity is real: nested slivers and flush-strata fixtures can have boxes that overlap within $2\delta$. **If a match is ambiguous or missing, the topology check is skipped for that material** (recorded as a skipped topology check in the test output) **and only the volume check applies**, so a real defect still shows in the volume. **If a removed oracle component has `Resolvable` set (`RemovedResolvable > 0`), this is reported as an oracle failure** (the fixture is invalid as a reference, to be fixed in the fixture), not as a partition failure. Verify symmetric-difference volume $\text{Vol}(M_{\text{part}} \triangle M_{\text{oracle}}) \le C \cdot \delta \cdot \text{Area}(M_{\text{oracle}})$ with explicit constant **$C = 4.0$** ($2\times$ safety margin above the first-order $2\delta \cdot \text{Area}$ envelope of two independently rounded surfaces), where $\delta$ is the **larger of the two runs' rounding bounds**, each of the form `max(RoundingMaxDisplacement * maxCompDiag, 256 * ulp(largest abs coordinate), AbsoluteTolerance)`: for the oracle `Rounding.MaxLength` (`MeshRoundingRepair.cs:362`), for the partition the largest `D2(v)` of §3.3 (so UTM-like fixtures such as `Utm` and `RotatedUtmMillimetre`, where the ulp term dominates, keep the margin). $\text{Vol}(M_{\text{part}} \triangle M_{\text{oracle}})$ is computed exactly: an `ExactMeshBoolean` of the two rounded meshes (`SafeRounding = false`, `RecordCertificate = true`, which `ComputeExactQuantities` needs: it returns `false` without `CertificateKeep` and `CertificateFlip`, `SolidBooleanPipeline.cs:4312-4315`) with `WindingPredicate = w => (w[0] != 0) != (w[1] != 0)` (symmetric difference), whose exact volume enclosure (`SolidBooleanPipeline.ComputeExactQuantities`) gives `volMax`, the upper bound compared with the right-hand side.
     - **Certified `MaterialVolumeInterval` volume additivity:** $\sum_{m > 0} V(m)$ overlaps $V(\bigcup \{x : \text{EvalMaterial}(w(x)) > 0\})$ (both before and after `AbsorbThinCells` recomputation).
     - **Conformal shared interfaces:** bit-identical vertex coordinates and exact reversed-twin triangles between adjacent extracted materials.
     - **Cleanliness:** `MeshRobustRepair.NotCleanReason(ExtractMaterial(m)) == ""` for every material $m$, and `0` degeneracies / `0` crossings under exact `ExactTriangleIntersection` on `Complex`.
   - **Clause 2 (100% honest detection on `shared = 3` collapsed double faces):**
     - Adversarial 1-ulp coplanar wafer fixtures ($t_{\text{exact}} \le 4 \cdot \operatorname{ulp}(\text{cellMaxAbs})$): with `AbsorbThinCells = false` and `StrictRounding = true`, must return `Status == PartitionStatus.RoundingNotClean`, `RoundingClean == false`, `Complex == null`, and non-empty `SharedThreeWitnesses` (with finite rounded 3D vertex coordinates `A, B, C` and valid sheet keys); with `AbsorbThinCells = true`, must absorb the $\le 4\text{-ulp}$ cell cleanly, record it in `AbsorbedCells`, recompute `ExactMaterialVolumes`, and produce `RoundingClean == true`.
     - Negative control (real thin layer $> 4 \cdot \operatorname{ulp}(\text{cellMaxAbs})$, e.g. `1e-5 * compDiag`): `AbsorbThinCells = true` must **never** silently absorb it.
3. **Mandatory `CLAUDE.md` Tests (Invariance, Reuse, Determinism, Hand-Mutants):**
   - **Invariance:** `Similarity.All()` (including exact bit-for-bit equality on $2^k$ scales after Policy R2's power-of-two ladder).
   - **Reuse:** Calling `Compute()` repeatedly on one `ExactMeshPartition` instance while toggling `Rule`, `Orientation`, `SafeRounding`, `StrictRounding`, `AbsorbThinCells`, `TrackFaceProvenance`, and invalid/open/custom-nonzero-void inputs clears all stale outputs and matches fresh instances bit-for-bit.
   - **Determinism:** Repeated runs and serial vs. parallel runs produce bit-identical `Complex`, `InterfaceMaterials`, `ExtractMaterial(m)`, and `ExactMaterialVolumes`; `DeterminismScopeAnalyzerTests` covers `ExactMeshPartition.cs` via `.editorconfig` line 58.
   - **Hand-mutants:** Verify tests fail if Fast Case 1's oriented-normal guard, Fast Case 2's 4-turn guard, Policy R2 coupled seam moves, `MaterialOf(zeros) == 0` guard, `4 * ulp` absorption guard, or `shared = 3` detection is broken.

---

## 6. Sources & Prior Art

- **Zhou, Grinspun, Zorin, Jacobson (SIGGRAPH 2016):** *Mesh Arrangements for Solid Geometry* — winding-vector cellular arrangement classification and material-rule extraction (paper only; no libigl (MPL-2.0) or CGAL (GPL) code read).
- **Shewchuk (1997):** Adaptive precision floating-point geometric predicates (`Orient3d` error analysis, already implemented in `ExactMeshBoolean.orient3d_filtered_err`).
- **Da, Batty, Grinspun (TOG 2014):** *Multimaterial Mesh-Based Surface Tracking* — coupled multi-sheet topological invariants around triple junctions (concept only).
- **B. Lévy (arXiv 2405.12949 / ACM TOG 2025):** *Exact predicates, exact constructions and combinatorics for mesh CSG* — multi-operand exact arrangement cell tracking (paper/prior-art comparison only; Policy R2 coupled rounding addresses double-rounded seam non-intersection).

---

## 7. Owner Sign-Off Decisions (Decided 2026-11-30)

1. **Default `Rule`:** **`LowestIndexWins`** (confirmed 2026-11-30; matches `ExactMeshBoolean`'s coplanar stack rank, with `HighestIndexWins` available as an enum switch).
2. **`AbsorbThinCells` default:** **`true`** (confirmed 2026-11-30; restricted strictly to `shared = 3` collapsed cells with exact thickness $\le 4 \cdot \operatorname{ulp}(\text{cellMaxAbs})$, with every absorbed cell listed in `AbsorbedCells`).
3. **Implementation PR structure:** **Two separate PRs** (confirmed 2026-11-30): Stage 3A (`4A-1` in `ExactMeshBoolean.cs`) first, then Stage 3B (`2B` `ExactMeshPartition.cs`).
