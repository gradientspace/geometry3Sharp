# Design Specification: Patch Cell-Graph DFS (`4A-1`) & Multi-Material Cellular Complexes (`2B` — `ExactMeshPartition`)

> **Status:** Draft — written and awaiting owner sign-off before Tier-L implementation (2026-11-29, Berlin).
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
1. **Stage 3A (`4A-1`):** Replace per-patch exact ray casting in `ExactMeshBoolean` on dense $N \ge 3$ closed-solid arrangements with **Patch-Level Cell-Graph DFS**, accelerated by connected-chain curve deduplication and a **filtered degree-4 `Orient3d` radial-order fast path** (fallback to `ExactMeshBoolean.radial_order`), producing **bit-identical** classification on `ExactMeshBoolean`.
2. **Stage 3B (`2B`):** Add **`g3.ExactMeshPartition`** to compute conformal multi-material cellular complexes from $N$ closed input meshes and a winding-vector material rule, exposing synchronized unrounded exact volume intervals (`MaterialVolumeInterval`, computed internally with `ExactInterval`), a conformal non-manifold `NTMesh3` complex, and closed 2-manifold per-material `DMesh3` extractions with bit-identical shared interfaces — rounded to `double` via **Sheet-Decomposed Coupled Rounding (Policy R2)** with explicit `shared = 3` thin-cell collapse or honest `RoundingNotClean` refusal with witness.

### Scope
- `mesh_ops/ExactMeshBoolean.cs`: `4A-1` patch-boundary radial ordering (connected-chain curve dedup + filtered degree-4 `Orient3d` fast path + fallback to `radial_order`), per-component exact `patch_winding` anchoring, iterative deterministic `int[N]` DFS with incremental `nonZeroCount`, behind an activation gate with zero binary-boolean overhead; extract a shared static provenance re-derivation helper from `rederive_provenance` for reuse by `ExactMeshPartition`.
- `mesh_ops/ExactMeshPartition.cs` (new): multi-material arrangement classification, cell/sheet data model, exact unrounded per-material volume intervals (`MaterialVolumeInterval`), per-sheet exact planar simplification, Policy R2 coupled rounding, `shared = 3` thin-cell collapse / witness refusal, conformal `NTMesh3` complex export, and per-material closed 2-manifold `DMesh3` extraction.
- `tests/geometry3Sharp.Tests/`: `ExactMeshPartitionTests.cs`, `4A-1` tests matching existing `stryker-mesh-boolean-*.json` filters, and a committed `benchmarks/` mode for reproducible A/B measurements.
- `tests/mutation/`: span-only updates to `stryker-mesh-boolean-*.json` via `python3 tests/mutation/resplit.py apply`, plus a new `stryker-mesh-partition.json` shard config for `ExactMeshPartition.cs`.
- Docs & determinism ledgers: `docs/guides/booleans-and-imprint.md`, `docs/sources/exact-arithmetic-and-booleans.md`, `DeterministicApis.txt`, and `docs/design/DETERMINISM_PROOF.md` (for any newly called `NTMesh3` members in exact code).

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
- Iterative DFS propagation itself: **`50.9 ms`** (single `int[N]` state, zero $O(C \cdot N)$ allocation).
- Curve-level deduplication reduced `radial_order` calls from `265,756` to `119,200` (`5,297 ms` vs. `13,574 ms` old winding = `2.6×` faster), with unfiltered `BigInteger` `radial_order` taking `5,246 ms` (99% of `4A-1` time) — establishing why the filtered degree-4 `Orient3d` fast path (§2.4) is a locked requirement.

### 2.2 Activation Gate
`4A-1` activates inside `ExactMeshBoolean.classify` **only** when **all** of the following hold:
1. `closedMeshes.Count >= 3` (**0% overhead on binary booleans** — the 2-mesh path stays bit-for-bit untouched).
2. `firsts.Count >= CellGraphMinPatches` (default `64`; exposed `internal` for differential testing at any $N \ge 1$).
3. `arr.CulledCount == 0` (`ExactMeshBoolean.Compute` enables `arr.CullOutsideOf` for `Difference` and `Intersection` whenever `inputs.Count > 1`; when any triangle was culled, the arrangement output is no longer a closed cell complex, so `4A-1` must not run).
4. `openMeshes.Count == 0 && sheetRole == null` (every active input is a closed solid; `ExactMeshBoolean.classify` reads `patchWinding[find(i)]` for open/sheet representative pieces too, so mixed open/sheet runs stay on the existing per-patch `patch_winding` + `open_winding` path).

*Bit-identity contract:* Whenever `4A-1` activates, `patchWinding[find(i)]` populated for every `join_pieces` root `i` in `firsts` must be **entry-for-entry identical** to `patch_winding(i, stack[i], closedTree, noOpen, candidates)`, so downstream keep/flip decisions, certificates, simplification, rounding, and assembled `DMesh3` outputs are **bit-identical** to `4A-1` OFF.

### 2.3 Coplanar-Stack Wall Representation
To handle arbitrary coplanar overlaps (beyond the non-coplanar `dense104` spike):
- In `ExactMeshBoolean.classify`, overlapping coplanar arrangement pieces share one `representative[i] == true` piece with `stack[i]` (a `List<int>` of input triangle indices in `arr.Triangles`, or `null` when piece `i` has no coplanar overlap).
- **Exact `RegionClipping` stack deduplication:** Under default `RegionClipping = true`, a centroid lying on a flat edge of a coplanar region can match two input triangles of the same region in `stack[i]`, which represents one crossing. Just as `ExactMeshBoolean.classify` skips `ti` in `stack[i]` whenever `region_listed_before(stack[i], ti)` is true, `4A-1` applies `region_listed_before` when building each representative piece's wall delta $\Delta$ so flat-edge region overlaps are never double-counted.
- For each representative piece `i`, compute its canonical sorted sparse stack delta $\Delta(i) = \{ (m_r, s_r) \}$: one entry per distinct closed mesh present in piece `i` (and its deduplicated `stack[i]`), summing relative orientation signs $s \in \{+1, -1\}$ (computed via exact `ExactLimbSigns.Dot` against the representative's source normal, matching `ExactMeshBoolean.classify`) if a self-overlapping closed mesh appears more than once in the same stack.
- Patches are formed by union-find across degree-2 edges $(u, v)$ whose two incident representative pieces $a, b$:
  1. Have **opposite half-edge directions** along $(u, v)$ (`runs(a, u, v) != runs(b, u, v)` — guarding against a balanced degree-4 pinch where 2 of 4 pieces are hidden in coplanar stacks, leaving 2 same-direction representative pieces), **and**
  2. Carry the **exact same canonical stack signature** $\Delta(a) = \Delta(b)$.
  Any edge failing either condition (or with degree $\neq 2$) is a **patch-boundary edge**.
- Crossing patch `pid` from its **front** side (`2 * pid`) to its **back** side (`2 * pid + 1`) adds $\Delta(\text{pid})$ to the winding vector `w`; crossing back-to-front subtracts $\Delta(\text{pid})$.

### 2.4 Patch-Boundary Radial Sort, Connected-Chain Dedup & Filtered Degree-4 `Orient3d` Fast Path
Along every patch-boundary edge $e = (u, v)$ (oriented canonically so `arr.ComparePoints(u, v) < 0`):
- **Degree 2:** No geometric test needed; pair the two half-sides directly by half-edge direction (`runs(t, u, v)`).
- **Degree 4 — Connected-Chain Curve Deduplication:**
  - Group degree-4 patch-boundary edges whose 4 incident `patchId`s are all distinct into connected **degree-2 curve chains**: two degree-4 edges sharing a vertex $w$ belong to the same chain **only** when $w$ has degree 2 among all patch-boundary edges and both edges carry the exact same unordered set of 4 distinct `patchId`s (so no 5th patch or patch-boundary junction meets $w$).
  - Compute the exact radial order **once** on the chain's first edge $e_0$, and propagate that cyclic permutation along consecutive edges $e_k$ of the chain (reversing the permutation whenever `ComparePoints` flips edge traversal direction relative to the directed chain).
  - *Why connected-chain scoped (not global 4-tuple cache):* Two disconnected curve components on a self-touching/pinched solid can share the exact same directed 4-tuple of patches with opposite cyclic orders. Scoping dedup strictly to degree-2 connected chains between junction vertices makes reuse unconditionally sound, while any separate chain falls through cheaply to the 1-`Orient3d` Fast Case 1 below.
  - **Self-touching guard:** Edges where two of the 4 pieces belong to the **same patch** are excluded from chaining and evaluated explicitly.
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
This subsection makes explicit the boundary between what Z3 proves mechanically and the 3D projection argument to be verified in design review (as required by [boolean-multimaterial-partition-spike-2b0.md](../plans/boolean-multimaterial-partition-spike-2b0.md) and [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) §5):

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

#### Part B — 3D `Orient3d` Lifting Argument (For Design Review — Not Formalised in Z3)
We bridge from actual 3D arrangement vertices $U, V, P_0, P_1, P_2, P_3 \in \mathbb{R}^3$ and `orient3d_filtered_err` to Part A's 2D model in five elementary steps:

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

### 2.6 Component Anchoring & Iterative DFS
1. **Cell union-find:** For every patch-boundary edge, glue patch sides `2 * pid` (front) and `2 * pid + 1` (back) using the exact cyclic radial order (identical wedge convention to `ExactMeshCells.Build`: adjacent ordered entries `p` and next `q` join `(dp > 0 ? 2 * pp : 2 * pp + 1)` with `(dq > 0 ? 2 * pq + 1 : 2 * pq)`). Compact cells into `0 .. numCells - 1` deterministically by lowest side index.
2. **Deterministic adjacency:** Build per-cell adjacency lists `adj[c]` sorted deterministically by `(patchId, side)`.
3. **Exact per-component anchoring (1 `patch_winding` ray per connected cell-graph component — zero heuristics):**
   - Scan `c = 0 .. numCells - 1` in ascending order. Whenever cell `c` is not yet visited:
     - Pick the lowest-indexed patch `pid` incident to `c`, evaluate **1 exact anchor `patch_winding`** on `firstPiece[pid]` (reusing `ExactMeshBoolean.patch_winding` verbatim, which gives the exact winding vector on the **front** side `2 * pid` of `pid`), and seed `w` for `c` (adding $\Delta(\text{pid})$ if `c` is the back side `2 * pid + 1` of `pid`).
     - *Why no zero-ray max-$x$ shortcut:* An incident face at a max-$x$ vertex can have $n_x < 0$ whose $+x$ side enters the interior of even a single convex tetrahedron, and on non-convex solids an overhang can enclose an extreme face. Using 1 exact `patch_winding` call per connected cell-graph component eliminates the heuristic completely at negligible cost (typically 1 ray for a whole dense cluster, +1 per nested cavity or disjoint shell, versus hundreds of thousands of rays before) and is unconditionally exact for convex, non-convex, inverted, and self-intersecting solids.
4. **Iterative deterministic DFS with $O(N)$ state:**
   - Maintain a single mutable `int[numClosed]` winding array `w`, an $O(1)$ incremental `nonZeroCount` counter (for fast union occupancy queries), and an explicit stack of `(cell, adjIdx, undoPatch, undoSign)` frames — zero recursion-depth risk and zero $O(C \cdot N)$ cell-vector memory.
   - Upon visiting cell `c`, record `patchWinding[find(firstPiece)]` (matching `ExactMeshBoolean.classify`'s `join_pieces` root indexing and front-side winding convention!) for every `join_pieces` root whose patch's front side lies in `c`.
   - Total exact rays drop from $O(\text{Patches})$ to **$O(\text{ConnectedComponents})$**, preserving 100% exactness for arbitrary nesting depth, cavities, and self-intersecting solids.

### 2.7 Exactness Obligations (`4A-1`)
- **O1 (No new error bound):** Every filtered sign uses `ExactMeshBoolean.orient3d_filtered_err` with `ExactMeshArrangement.ApproxError`; any undecided result falls back to `BigInteger` `radial_order`.
- **O2 (Degree-4 sufficiency & 3D lifting):** Z3 proves the 2D `cross2` guards (`deg4_flat_1orient_sufficient`, `deg4_crease_4orient_sufficient`, `deg5_pentagram_double_wrap_mutant`); §2.5 Part B provides the 3D `Orient3d` and opposite-half-plane lifting argument for review.
- **O3 (Coplanar stacks & `RegionClipping`):** Patches never merge across differing canonical `(mesh, summedSign)` stack signatures or same-direction degree-2 edges; `region_listed_before` prevents double-counting flat-edge region overlaps; crossing a patch adds/subtracts its exact sparse stack delta.
- **O4 (Arbitrary nesting, overhangs & cavities):** Every connected cell-graph component is anchored by 1 exact `patch_winding` call (zero geometric shortcuts).
- **O5 (Determinism):** Canonical edge ordering (`ComparePoints`), connected-chain dedup, deterministic cell IDs, sorted adjacency lists, and iterative DFS yield identical output independent of thread scheduling.

---

## 3. Stage 3B (`2B`): Multi-Material Cellular Complexes (`ExactMeshPartition`)

### 3.1 Public API Surface (`namespace g3`)

```csharp
public enum PartitionMaterialRule
{
    LowestIndexWins = 0,     // lowest i with w[i] > 0 -> material id i + 1, else 0 (void)
    HighestIndexWins = 1,    // highest i with w[i] > 0 -> material id i + 1, else 0 (void)
    ExactOccupancyMask = 2,  // distinct non-zero occupancy tuple (w[i] > 0) -> deterministic id 1..K
    Custom = 3               // caller supplies Func<int[], int> MaterialOf (0 = void, >0 = material id)
}

public enum PartitionStatus
{
    Ok = 0,
    InvalidInput = 1,
    OpenInput = 2,
    RoundingNotClean = 3,
    Cancelled = 4
}

/// <summary> Certified double enclosure [Lo, Hi] of an exact unrounded material volume. </summary>
public readonly struct MaterialVolumeInterval
{
    public double Lo { get; }
    public double Hi { get; }
    public MaterialVolumeInterval(double lo, double hi) { Lo = lo; Hi = hi; }
    public double Mid { get { return 0.5 * Lo + 0.5 * Hi; } }
    public double HalfWidth { get { return 0.5 * Hi - 0.5 * Lo; } }
}

public sealed class ExactMeshPartition
{
    // Inputs & configuration
    public IReadOnlyList<DMesh3> Inputs { get; }
    public PartitionMaterialRule Rule { get; set; } = PartitionMaterialRule.LowestIndexWins;
    public Func<int[], int> MaterialOf { get; set; }              // required iff Rule == Custom; must return >= 0
    public bool SimplifyFlatRegions { get; set; } = true;
    public bool RegionClipping { get; set; } = true;
    public bool SafeRounding { get; set; } = true;
    public bool StrictRounding { get; set; } = false;
    public bool AbsorbThinCells { get; set; } = true;
    public double MaxDisplacement { get; set; } = 1e-5;           // fraction of complex bounding-box diagonal
    public bool TrackFaceProvenance { get; set; } = false;
    public CancellationToken Cancellation { get; set; }

    // Constructors
    public ExactMeshPartition(IReadOnlyList<DMesh3> inputs);
    public ExactMeshPartition(DMesh3 a, DMesh3 b, DMesh3 c);      // convenience overload

    // Execution
    public bool Compute();

    // Status & diagnostics
    public PartitionStatus Status { get; }
    public string Error { get; }
    public bool RoundingClean { get; }
    public int[] MaterialIds { get; }                             // sorted distinct non-zero material IDs present
    public IReadOnlyList<int> AbsorbedCells { get; }              // cell IDs absorbed due to sub-ulp thickness
    public IReadOnlyList<Index3i> SharedThreeWitnesses { get; }   // unresolvable shared=3 vertex triples if !RoundingClean
    public Dictionary<string, long> Counts { get; }
    public Dictionary<string, long> PhaseMilliseconds { get; }

    // Synchronized output views (valid when Compute() == true)
    public NTMesh3 Complex { get; }                               // conformal non-manifold complex (1 shared vertex per junction)
    public Index2i[] InterfaceMaterials { get; }                  // per Complex tid: (BackMaterial, FrontMaterial), Back > Front >= 0
    public TriangleProvenance[] ResultProvenance { get; }         // non-null iff TrackFaceProvenance == true (aligned with Complex.MaxTriangleID)
    public Dictionary<int, MaterialVolumeInterval> ExactMaterialVolumes { get; } // certified [Lo, Hi] computed on unrounded E_s
    public Dictionary<int, bool[]> OccupancyMaskOfMaterial { get; }     // populated when Rule == ExactOccupancyMask

    // Per-material closed 2-manifold extraction (bit-identical shared interfaces, outward normals)
    public DMesh3 ExtractMaterial(int materialId);
}
```

*API compatibility:* Purely additive public types in `namespace g3` (keeping `internal struct ExactInterval` internal); zero breaking changes to upstream `1.0.324`.

### 3.2 Cell/Sheet Data Model & Exact Construction (Unrounded $E_s$)
1. **Input validation:** Verify every input mesh is non-null, finite (no NaN/Infinity coordinates), and closed (using the same watertightness check as `ExactMeshBoolean.prepare_input`; any open mesh sets `Status = PartitionStatus.OpenInput`). Validate `MaterialOf != null` iff `Rule == Custom`, and `MaxDisplacement >= 0` finite. Empty input lists or all-empty closed meshes succeed cleanly with an empty `Complex` and empty `MaterialIds`.
2. **Exact arrangement:** Run `ExactMeshArrangement(Inputs)` with `SelfIntersections = true` and `RegionClipping = this.RegionClipping`.
3. **Cell-graph classification (reusing `4A-1`):**
   - Form patches by canonical coplanar-stack signature (applying `region_listed_before` and the opposite-direction degree-2 merge guard from §2.3), glue patch sides into 3D cells via `4A-1`'s boundary-edge radial sort (including connected-chain dedup and the filtered degree-4 `Orient3d` fast path), and run iterative deterministic DFS (with 1 exact `patch_winding` anchor per connected cell-graph component) to evaluate `cellMat[c] = EvalMaterial(w)` for every 3D cell `c`.
   - For `Rule == Custom`, validate `cellMat[c] >= 0` (a negative return fails cleanly with `Status = PartitionStatus.InvalidInput`).
   - For `Rule == ExactOccupancyMask`, sort distinct non-zero boolean occupancy tuples lexicographically before assigning deterministic material IDs `1 .. K` so IDs do not depend on traversal order.
4. **Exact unrounded per-material volumes (`MaterialVolumeInterval` via internal `ExactInterval`):**
   - Before any `double` rounding, compute `ExactMaterialVolumes[m]` in a single pass over all kept interface pieces $(p, \text{BackMat}, \text{FrontMat})$ from unrounded exact points `arr.Exact(id)` using local-origin-shifted `ExactInterval` summation (reusing the internal interval helpers in `BooleanVolumeGradient` / `math/ExactIntervals.cs`), storing the certified `[Lo, Hi]` endpoints in `MaterialVolumeInterval`.
   - Each piece oriented with `BackMat > FrontMat` contributes $+\Delta V(p)$ to `BackMat` and (if `FrontMat > 0`) $-\Delta V(p)$ to `FrontMat`.
   - **Exact additivity:** Every interior interface cancels identically between its two adjacent materials, so $\sum_{m > 0} V(m)$ encloses $V(\bigcup \{x : \text{MaterialOf}(w(x)) > 0\})$ within certified interval bounds.
5. **Interface sheet extraction & canonical orientation:**
   - Keep representative piece $i$ iff `cellMat[front] != cellMat[back]`.
   - Orient each kept piece canonically so `BackMaterial > FrontMaterial` (outer boundaries against void `0` always have outward normals).
   - Group kept pieces into **interface sheets** keyed by ordered pair `(BackMaterial, FrontMaterial)` (`Back > Front >= 0`). Every sheet is a 2-manifold surface whose boundary edges lie strictly on **junction curves** (edges shared by $\ge 3$ sheets or self-contacts of one sheet).
6. **Per-sheet exact planar simplification:**
   - When `SimplifyFlatRegions == true`, run `ExactPlanarSimplify` **independently on each interface sheet** (never passing per-piece sheet keys into `SetGroupKeys(int[])`, because `ExactPlanarSimplify.SetGroupKeys` indexes by input triangle `source[i]`, and a single input triangle can span multiple interface sheets).
   - Enable `EnablePreserveSources()` (PR `#1764`) when `TrackFaceProvenance == true`.
   - *Conformal preservation:* Within each sheet, every junction curve (and every quad-corner vertex) is an open boundary edge (or non-manifold vertex) of that sheet. Because `ExactPlanarSimplify.fan()` removes only strictly interior vertices whose incident triangles form a closed 2-manifold fan with matching keys, **every junction curve and quad-corner vertex stays fixed and conformal automatically**, without modifying `ExactPlanarSimplify`.

### 3.3 Sheet-Decomposed Coupled Rounding (Policy R2) & `shared = 3` Handling

In Spike `2B-0` Part B (9 adversarial fixtures $\times$ 6 frames = 54 cases, uncommitted local scratch probe on `master` `2959dfaa`, audited with exact `ExactTriangleIntersection`, [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) §4):
- **RAW double rounding:** `21 / 54` (`38.9%`) clean.
- **Policy R1** (per-sheet `MeshRoundingRepair` with pinned seams `FixedHard = true`): still `21 / 54` (`38.9%`) — insufficient alone because triple-junction defects sit on the seam vertices themselves.
- **Policy R2** (coupled seam-vertex moves across all incident sheets): **`48 / 48` (`100.0%`)** across all 8 non-1-ulp fixtures and **`51 / 51` (`100.0%`)** across all resolvable cases (overall `51 / 54 = 94.4%`), including `0.1°` acute dihedral seams, `4mat_quad_spheres` (960 tris, 5 quad corners: `33d/69x -> 0d/0x` in 41 ms), `3mat_nested_cut`, `8mat_dense_boxes` (33 sheets, 329 triple edges, 48 quad corners), and rotated UTM `5.5e6`.
- **Root cause of the 3 leftovers (`3mat_1ulp_coplanar@s2e-20`, `@s2e+20`, `@UTM_rot`):** all 3 contained **`shared = 3` collapsed double faces** (two distinct sheets sharing the exact same 3 vertex IDs after a 1-ulp slab collapsed to zero thickness). By Z3 proof `shared3_3d_no_strict_separator` (`UNSAT` in `tools/Z3Pilot/boolean_next_phase_spikes.py`, contrasted with `shared3_3d_split_vertex_mutant` and `shared2_3d_hinge_separable`, both `SAT`), no vertex move in $\mathbb{R}^9$ can strictly separate two triangles sharing all 3 vertex IDs.

```mermaid
flowchart TD
    A["Kept Interface Sheets S_{b,f} (exact vertex IDs)"] --> B["Stage 1: Per-Sheet Interior Repair<br/>MeshRoundingRepair per sheet with FixedHard = true on junction vertices"]
    B --> C["Global Exact Audit (TriangleBoxTree + ExactTriangleIntersection)<br/>Detect IsDegenerate and IntersectsBeyondShared"]
    C -->|"0 degs and 0 crossings"| G["Build Conformal NTMesh3 Complex<br/>RoundingClean = true"]
    C -->|"defects present"| D["Stage 2: Policy R2 Coupled Seam-Vertex Moves<br/>Move all incident sheets together (26 dirs x pow2 ladder)<br/>bounded by MaxDisplacement * diag, checked via TriangleBoxTree"]
    D -->|"re-audit: 0 degs and 0 crossings"| G
    D -->|"shared=3 collapsed double-faces?"| E{"AbsorbThinCells and<br/>cell thickness/vol below resolution?"}
    E -->|"Yes"| F["Absorb thin cell into higher-priority neighbor,<br/>record in AbsorbedCells, re-run from Stage 1"]
    E -->|"No"| H["Record SharedThreeWitnesses, RoundingClean = false<br/>StrictRounding ? fail(RoundingNotClean) : return with !RoundingClean"]
```

Engineering requirements for the production implementation:
1. **When `SafeRounding == false`:** Emit rounded double coordinates (`arr.PointsToVectors`), run the global exact audit to set `RoundingClean` and `SharedThreeWitnesses`, fail with `PartitionStatus.RoundingNotClean` if `!RoundingClean && StrictRounding`, else build `Complex`.
2. **$O(F \log F)$ global audit & local 1-ring checks:** Use `TriangleBoxTree` (never $O(F^2)$ nested loops) for global audits and for checking candidate coupled seam-vertex moves in $O(\text{deg}(v) \cdot \log F)$.
3. **Power-of-two scale-invariant step ladder in Policy R2:**
   - Derive the base step using `ExactMeshBoolean.ilogb_pos` / `ExactMeshBoolean.ldexp_exact` relative to `orig.MaxAbs` and `diag` (avoiding `Math.Max(1.0, orig.MaxAbs)` so $2^k$ scales remain strictly invariant down to tiny scales).
   - Fixed deterministic 26-direction table, ascending global vertex ID order, at most 4 passes, and a hard cap on cumulative displacement `<= MaxDisplacement * diag` measured from the original rounded position (no multi-pass drift).
   - Where a short junction edge (`< MaxDisplacement * diag`) causes a degenerate sliver that no pure vertex move clears, permit **coupled junction-edge collapse** simultaneously across all incident sheets iff every incident sheet preserves its manifold link condition and global exact non-intersection holds.
4. **Explicit `shared = 3` detection, `AbsorbThinCells`, and honest witness refusal:**
   - Scan all surviving triangles for unordered vertex triples `(a, b, c)` appearing on $\ge 2$ distinct sheets (or duplicated with opposite orientation).
   - If `AbsorbThinCells == true`: locate the closed cell `c` bounded between the collapsed sheets; if its exact volume interval (or bounding thickness) is below resolution (`<= MaxDisplacement * diag` thickness or zero double volume), deterministically reassign `cellMat[c]` to the adjacent material chosen by the active priority rule (removing the degenerate wafer's interface pair, merging adjacent same-material cells, and recording `c` in `AbsorbedCells`), then re-run per-sheet simplification + Policy R2 (bounded by a finite cap $\le \text{numCells}$).
   - If `AbsorbThinCells == false`, or a non-thin cell or non-`shared = 3` defect remains unresolvable: set `RoundingClean = false`, populate `SharedThreeWitnesses` (with sorted deterministic `Index3i` vertex triples for any `shared = 3` faces), and if `StrictRounding == true`, return `false` with `Status = PartitionStatus.RoundingNotClean` and a descriptive `Error`.
5. **Provenance preservation:** When `TrackFaceProvenance == true`, carry provenance across Stage 1 using a shared static helper factored out of `ExactMeshBoolean.rederive_provenance` (taking a `DMesh3` and its before-rounding triangles/provenance) and across Stage 2 (coupled vertex moves preserve triangle connectivity 1:1).

### 3.4 Output Views, Conformality & Failure Modes
- **`Complex` (`NTMesh3`):**
  - Constructed from the final global vertex array and surviving sheet triangles; every junction vertex appears once, every interface triangle appears once with `InterfaceMaterials[tid] = new Index2i(backMat, frontMat)` (`backMat > frontMat >= 0`), and `Complex.TriangleGroups` carries a deterministic sheet ID.
- **`ExtractMaterial(int materialId)` (`DMesh3`):**
  - Collects every `Complex` triangle with `BackMaterial == materialId` (kept forward) or `FrontMaterial == materialId` (reversed `(a, c, b)`), copying the **bit-identical `Vector3d` coordinates** from `Complex`.
  - If a single material touches itself along a non-manifold edge or pinch vertex (e.g. checkerboard cubes of the same material), applies the same deterministic vertex/edge splitting used by `ExactMeshBoolean.assemble` so `ExtractMaterial(m)` is always closed and 2-manifold.
  - **Shared interface conformality:** For any two adjacent materials $a < b$ without self-pinch, every shared interface triangle in `ExtractMaterial(a)` has a bit-identical vertex-coordinate twin with exact opposite winding in `ExtractMaterial(b)`.
- **Failure modes (explicit status contracts):**
  - `InvalidInput`: null input list/mesh, non-finite vertex coordinate (with vertex witness in `Error`), `Rule == Custom` with `MaterialOf == null`, custom `MaterialOf` returning `< 0`, or invalid `MaxDisplacement`.
  - `OpenInput`: any input mesh has boundary edges or non-closed topology.
  - `RoundingNotClean`: `StrictRounding == true` and global exact audit finds remaining degeneracies, crossings, or unabsorbed `shared = 3` faces (`RoundingClean == false`, witnesses populated).
  - `Cancelled`: `Cancellation.IsCancellationRequested` observed during arrangement, classification, or rounding; leaves no stale prior results.

---

## 4. Determinism, Analyzer Scope & Mutation Tooling Plan

- **Exact-code & determinism analyzers (`G3E0001-3`, `G3D0001-9`):**
  - Both `mesh_ops/ExactMeshBoolean.cs` and `mesh_ops/ExactMeshPartition.cs` fall under `mesh_ops/ExactMesh*.cs` in `.editorconfig` (no `float`, no FMA, no unapproved parallel loops).
  - All hash collections used for output order are sorted deterministically by `ComparePoints` or integer IDs before emitting vertices, triangles, or DFS order.
  - Any `NTMesh3` members called from `ExactMeshPartition.cs` (e.g. `AppendVertex`, `AppendTriangle`, `SetTriangleGroup`, `EnableTriangleGroups`) will be audited and listed in `DeterministicApis.txt` and `docs/design/DETERMINISM_PROOF.md`.
- **Mutation shards (`AGENTS.md`):**
  - `ExactMeshBoolean.cs` (`4A-1`): covered by existing `stryker-mesh-boolean-*.json` shards (line spans updated via `python3 tests/mutation/resplit.py apply`; new `4A-1` test class/method names match existing shard `test-case-filter`s).
  - `ExactMeshPartition.cs` (`2B`): add a new `tests/mutation/stryker-mesh-partition.json` shard config (auto-discovered by `select_shards.py`; baseline seeded on `master` after merge per `CLAUDE.md` cost controls).

---

## 5. Acceptance & Test Plan (Tier L — per `docs/design/ACCEPTANCE_STRATEGY.md`)

1. **Stage 3A (`4A-1`) Differential Oracle & Benchmark:**
   - Differential check (`4A-1` forced ON vs OFF) across: `dense104` (12, 24, 48, 96 balls), coplanar stacks (including oppositely oriented coplanar faces to exercise §2.5 Fast Case 1's oriented-normal guard, and `RegionClipping` flat-edge stacks), nested concentric shells/cavities, disjoint multi-component meshes, non-union operations (`Intersection`, `Difference`, `AtLeast(k)`, `XOR`, including `arr.CulledCount > 0` gate fallback), and `Similarity.All()`.
   - Gate: `0` classification mismatches, **bit-identical** `Result` and `CertificateKeep` on every case, `0%` overhead on binary booleans, and reproducible before/after numbers in `benchmarks/` on `dense104` 96–192 balls.
2. **Stage 3B (`2B`) Two-Clause Acceptance Bar & Independent Oracle:**
   - **Clause 1 ($\ge 98\%$ clean conformal on resolvable, non-collapsed junctions):** Across multi-material fixtures (3-mat ortho boxes, acute wedges `15° / 5° / 1° / 0.1°`, 4-mat quad spheres, nested concentric shells cut by a wedge, 8-mat dense rotated boxes, flush coplanar strata, all 4 `PartitionMaterialRule` modes, and `Similarity.All()` including `Pow2Small`, `Pow2Large`, and rotated UTM `5.5e6`):
     - Independent pairwise `ExactMeshBoolean` CSG oracle: exact symmetric difference empty both ways for every `ExtractMaterial(m)`.
     - Certified `MaterialVolumeInterval` volume additivity: $\sum_{m > 0} V(m)$ overlaps $V(\bigcup_i M_i)$.
     - Conformal shared interfaces: bit-identical vertex coordinates and exact reversed-twin triangles between adjacent extracted materials.
     - Cleanliness: `MeshRobustRepair.NotCleanReason(ExtractMaterial(m)) == ""` for every material $m$, and `0` degeneracies / `0` crossings under exact `ExactTriangleIntersection` on `Complex`.
   - **Clause 2 (100% honest detection on `shared = 3` collapsed double faces):**
     - Adversarial 1-ulp coplanar wafer fixtures: with `AbsorbThinCells = false` and `StrictRounding = true`, must return `Status == PartitionStatus.RoundingNotClean`, `RoundingClean == false`, and non-empty `SharedThreeWitnesses`; with `AbsorbThinCells = true`, must absorb the sub-ulp cell cleanly, record it in `AbsorbedCells`, and produce `RoundingClean == true`.
3. **Mandatory `CLAUDE.md` Tests (Invariance, Reuse, Determinism, Hand-Mutants):**
   - **Invariance:** `Similarity.All()` (including exact bit-for-bit equality on $2^k$ scales after Policy R2's power-of-two ladder).
   - **Reuse:** Calling `Compute()` repeatedly on one `ExactMeshPartition` instance while toggling `Rule`, `SafeRounding`, `StrictRounding`, `AbsorbThinCells`, `TrackFaceProvenance`, and invalid/open inputs clears all stale outputs and matches fresh instances bit-for-bit.
   - **Determinism:** Repeated runs and serial vs. parallel runs produce bit-identical `Complex`, `InterfaceMaterials`, `ExtractMaterial(m)`, and `ExactMaterialVolumes`.
   - **Hand-mutants:** Verify tests fail if Fast Case 1's oriented-normal guard, Fast Case 2's 4-turn guard, Policy R2 coupled seam moves, or `shared = 3` detection is broken.

---

## 6. Sources & Prior Art

- **Zhou, Grinspun, Zorin, Jacobson (SIGGRAPH 2016):** *Mesh Arrangements for Solid Geometry* — winding-vector cellular arrangement classification and material-rule extraction (paper only; no GPL libigl/CGAL code).
- **Shewchuk (1997):** Adaptive precision floating-point geometric predicates (`Orient3d` error analysis, already implemented in `ExactMeshBoolean.orient3d_filtered_err`).
- **Da, Batty, Grinspun (TOG 2014):** *Multimaterial Mesh-Based Surface Tracking* — coupled multi-sheet topological invariants around triple junctions (concept only).
- **Lévy (2024, Geogram):** Multi-operand exact arrangement cell tracking (prior-art comparison only; Policy R2 coupled rounding addresses double-rounded seam non-intersection).

---

## 7. Open Decisions for Owner Sign-Off

1. **Default `Rule` (`LowestIndexWins` vs `HighestIndexWins`):** Proposed default is `LowestIndexWins` (matching `ExactMeshBoolean`'s coplanar stack rank where lower input index wins), with `HighestIndexWins` (painter's / geological strata order) as a one-line enum switch. Confirm?
2. **`AbsorbThinCells` default (`true` vs `false`):** Proposed default is `true` (matching `ExactMeshBoolean.SafeRounding`'s `RemoveTinyComponents = true` contract, with every absorbed cell listed in `AbsorbedCells`). Confirm?
3. **Implementation PR structure:** Land Stage 3A (`4A-1` in `ExactMeshBoolean.cs`) and Stage 3B (`2B` `ExactMeshPartition.cs`) as **two clean commits in one PR** (per `docs/AGENT_WORKFLOW.md` §2) or **two separate PRs** (`4A-1` first, then `2B`)?
