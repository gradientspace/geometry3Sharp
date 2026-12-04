# Tolerance-Band / Interval-Solid Booleans (`ToleranceBandBoolean`)

**Status:** Standalone implementation (`mesh_ops/ToleranceBandBoolean.cs`, zero changes to `ExactMeshPartition.cs`, outward non-negative interval sum in `math/ExactIntervals.cs`) · **Upstream follow-up for faster automatic mitered envelopes:** `#2080` (`MeshMiteredOffset(Outward)` coplanar triangle simplification).

---

## 1. Problem Statement & Honest Scope

Given $N$ uncertain solid operands represented as conservative **interval solids** $[S_i^-, S_i^+]$ ($S_i^- \subseteq S_i^+$, allowing $S_i^- = \emptyset$ when tolerance consumes a thin part and $S_i^- = S_i^+$ for an exact datum) and an arbitrary boolean expression $F : \{0, 1\}^N \to \{0, 1\}$ with $F(0, \dots, 0) = 0$, compute in a **single exact 3D arrangement partition**:

1. **`CertainMesh`** ($C \subseteq \mathbb{R}^3$, material `1`): rounded boundary of the exact unrounded region guaranteed inside $F(S_1, \dots, S_N)$ for every admissible realization $S_i^- \subseteq S_i \subseteq S_i^+$.
2. **`UncertainBandMesh`** ($U \subseteq \mathbb{R}^3$, material `2`): rounded boundary of the exact 3D tolerance-uncertainty shell where membership depends on the realization.
3. **`PossibleMesh`** ($P = C \sqcup U$, materials `{1, 2}`): rounded boundary of the exact superset of $F(S_1, \dots, S_N)$, extracted directly from the conformal complex without a second boolean.
4. **Certified Volume Enclosures:** outward-rounded enclosures of the **exact unrounded arrangement regions** (not the rounded mesh volumes) — `CertainVolume`, `UncertainVolume`, `PossibleVolume`, and `VolumeInterval = [CertainVolume.Lo, PossibleVolume.Hi]` — satisfying

$$\text{CertainVolume.Lo} \le \operatorname{Vol}(C) \le \operatorname{Vol}(F(S_1, \dots, S_N)) \le \operatorname{Vol}(P) \le \text{PossibleVolume.Hi}.$$

**Exact unrounded cells vs. rounded output meshes:**
- Exact set containment ($C \subseteq F(S) \subseteq P$) and the volume enclosures hold on the **exact unrounded arrangement cells**.
- `CertainMesh`, `UncertainBandMesh`, and `PossibleMesh` are rounded onto IEEE-754 `double` coordinates within `MaxRoundingBound` (bounded by `RoundingMaxDisplacement * componentDiag`, default `1e-5 * diag`), and are closed, 2-manifold, and defect-free when `RoundingClean == true`.
- Matching `ExactMeshPartition`, `StrictRounding` defaults to `false`: `Status` may be `Success` while `RoundingClean == false`; set `StrictRounding = true` to fail with `ToleranceBandStatus.RoundingNotClean` instead.
- `AbsorbThinCells` defaults to `false` so sub-4-ulp cell absorption never relaxes exact containment or volume bounds; opt-in `AbsorbThinCells = true` reports absorbed cells via `Counts["absorbed_cells"]`.

### Explicit Scope Boundary: Surface-Profile Tolerances vs. Rigid-Body Stack-Up

Static offset envelopes $[S_i^-, S_i^+]$ are mathematically **exact for independent surface-profile / manufacturing-envelope tolerances** ($\pm \tau$ normal to the nominal boundary, ASME Y14.5 / ISO 1101 profile-of-a-surface; Requicha 1983). Every actual manufactured surface lying inside the $\pm\tau$ offset shell around the nominal boundary is an admissible realization $S_i^- \subseteq S_i \subseteq S_i^+$.

Static envelopes do **not** model **rigid-body assembly translation/rotation stack-up** (datum-frame / Tolerance-Map / Jacobian–Torsor kinematic chains; Davidson, Mujezinović & Shah 2002; Desrochers et al. 2003; Sacks & Joskowicz 1998):

- **Soundness is preserved** whenever the rigid motion keeps the moved solid inside $[S_i^-, S_i^+]$ (zero violations for clearance, interference, wall breakthrough, and volume enclosures).
- **Volume variance is conservatively overestimated** for pure rigid shifts because a rigid translation preserves each part's volume identically, whereas static envelopes relax opposite-face coupling and allow opposite faces to expand or shrink simultaneously.

### Translational $L_2$ vs. $L_\infty$ ($\sqrt{3}\tau$) Guardrail

Let $S_i^{\text{nom}}$ be a closed polyhedron with outward unit face normals $\{\mathbf{n}_f\}$ and let $S_i^+(\tau)$ be its outward normal (mitered or Euclidean) offset by distance $\tau > 0$. Under a pure rigid translation $\boldsymbol{\delta} \in \mathbb{R}^3$, the normal displacement of face $f$ is $\boldsymbol{\delta} \cdot \mathbf{n}_f$:

- **Spherical ($L_2$) translational tolerance $\|\boldsymbol{\delta}\|_2 \le \tau$:** By Cauchy–Schwarz, $|\boldsymbol{\delta} \cdot \mathbf{n}_f| \le \|\boldsymbol{\delta}\|_2 \|\mathbf{n}_f\|_2 = \|\boldsymbol{\delta}\|_2 \le \tau$ for every unit normal $\mathbf{n}_f$. Thus $S_i^{\text{nom}} + \boldsymbol{\delta} \subseteq S_i^+(\tau)$ holds for **every** direction $\mathbf{n}_f$.
- **Per-axis box ($L_\infty$) translational tolerance $\|\boldsymbol{\delta}\|_\infty \le \tau$:** For a corner shift $\boldsymbol{\delta} = (\pm\tau, \pm\tau, \pm\tau)$, $\|\boldsymbol{\delta}\|_2 = \sqrt{3}\,\tau$ (and in 2D planar shifts, $\sqrt{2}\,\tau$). On any oblique or cylindrical face whose normal aligns with $\boldsymbol{\delta}$, the face moves outward by $\sqrt{3}\,\tau > \tau$ (or $\sqrt{2}\,\tau$ on a Z-aligned cylinder) and **strictly leaks outside** $S_i^+(\tau)$.
- **Required inflation rule:** Callers modeling independent per-axis $L_\infty$ shifts $|\delta_x|, |\delta_y|, |\delta_z| \le \tau$ on non-axis-aligned parts must inflate the normal offset distance to at least $\sqrt{3}\,\tau$ in 3D (or $\sqrt{2}\,\tau$ for 2D planar shifts). This guardrail is directly verified in `ToleranceBandBooleanTests.L2VsLInfTranslationalEnvelope_GuardrailSqrt3Factor`.

---

## 2. Literature & Prior Art

Implemented strictly from published papers and conceptual engineering standards (ISO 1101 and ASME Y14.5 are cited only by identifier and conceptual scope, with zero verbatim quotes from copyrighted standards); zero GPL/LGPL/MPL code was read or ported.

| Concept | Literature / Standard |
|---|---|
| Offset tolerance zones $S^- \subseteq S \subseteq S^+$ (variational classes, MMC/LMC) | A. A. G. Requicha, *Toward a Theory of Geometric Tolerancing*, Int. J. Robotics Research 2(4), 1983; ISO 1101 / ASME Y14.5 (conceptual reference only) |
| Set intervals $[X^-, X^+]$ and $\epsilon$-solidity | J. Qi, V. Shapiro, *Geometric Interoperability With Epsilon Solidity*, ASME JCISE 6(3), 2006 |
| Interval solid modeling | C.-Y. Hu, N. M. Patrikalakis, X. Ye, *Robust Interval Solid Modeling Parts I & II*, CAD 28(10), 1996 |
| Rigid-body kinematic / datum-frame tolerance contrast (out of scope for static envelopes) | J. K. Davidson, A. Mujezinović, J. J. Shah, *A New Mathematical Model for Geometric Tolerances as Applied to Round Faces (T-Maps)*, ASME JMD 2002; A. Desrochers et al., *Unified Jacobian–Torsor Model*, 2003; E. Sacks, L. Joskowicz, *Parametric Kinematic Tolerance Analysis*, CAD 1998 |
| Strong 3-valued logic $K_3$ | S. C. Kleene, *Introduction to Metamathematics*, 1952 |
| Pointwise supervaluation eliminating syntactic interval dependency | B. C. van Fraassen, *Singular Terms, Truth-Value Gaps, and Free Logic*, J. Philosophy 63(17), 1966; R. E. Moore, *Interval Analysis*, 1966 |
| Outward-rounded floating-point successor / predecessor (`ExactInterval.Up` / `Down`) | S. M. Rump, P. Zimmermann, S. Boldo, G. Melquiond, *Computing predecessor and successor in rounding to nearest*, BIT Numer. Math. 49(2), 419–431, 2009 |
| Underlying exact partition & mitered offset building blocks | `ExactMeshPartition` ([EXACT_MESH_PARTITION.md](EXACT_MESH_PARTITION.md), Zhou et al. 2016) and `MeshMiteredOffset` (Cao et al., arXiv:2412.15564 / ACM TOG 2026) |

---

## 3. Architecture & Input Modes

`ToleranceBandBoolean` (`mesh_ops/ToleranceBandBoolean.cs`, `namespace g3`) is a standalone consumer of `ExactMeshPartition` and `gs.MeshMiteredOffset` (using `ExactInterval.AddNonNegative` in `math/ExactIntervals.cs`, and enrolled in `.editorconfig` exact-code rules `RS0030` and `G3E0001–G3E0003`).

### Two Input Modes (`ToleranceSolid`)

1. **Caller-Supplied Envelopes (`new ToleranceSolid(DMesh3 inner, DMesh3 outer)` & `ToleranceSolid.ExactDatum(DMesh3 solid)`):**
   - Zero mitered-offset overhead (`PhaseMilliseconds["offset_ms"] == 0`, `Counts["offset_solids"] == 0`).
   - Supports analytic envelopes, precomputed/simplified CAD envelopes, empty inner core (`inner == null`), and exact zero-tolerance datums (`ReferenceEquals(inner, outer)`, fed once into the arrangement).
   - Works immediately at full speed regardless of `#2080`.
2. **Automatic Conservative Surface-Profile Envelopes (`ToleranceSolid.FromNominal(DMesh3 nominal, double tolerance, double miterLimit = 4.0)`):**
   - Calls `MeshMiteredOffset` (`Outward` and `Inward`) cleanly separated in Phase 1 (`PhaseMilliseconds["offset_ms"]`), forwarding `SafeRounding`, `MaxPieces`, and `Cancellation`.
   - **Dyadic padding ($9/8 \cdot \tau = 1.125 \cdot \tau$):** `MeshMiteredOffset` constructs offset plane intersections in floating point and runs two `SafeRounding` passes (work frame and world frame), each moving every surface point by at most $0.05\,d_{\text{pad}}$. For $d_{\text{pad}} = (9/8)\tau = 1.125\,\tau$, the two rounding passes consume at most $2 \times 0.05 \times 1.125\,\tau = 0.1125\,\tau$, leaving $0.0125\,\tau$ of empirical headroom for floating-point plane-intersection construction error (which does not have a formal worst-case bound; empirically verified with zero violations across ~150 adversarial shapes, tolerances, and scales, with worst-case outer gap $1.0739\,\tau$ and inner gap $1.12498\,\tau$) while remaining **bit-exact under $2^k$ scaling**. Callers requiring a formal surface-separation proof should verify separation or supply explicit envelopes via `ToleranceSolid(inner, outer)`.
   - When `Inward` returns `OffsetStatus.Empty` (thin part consumed by tolerance), sets `S^- = empty` seamlessly. When `tolerance == 0.0`, delegates directly to `ExactDatum` (ignoring unused `miterLimit`).
   - Also provides `ToleranceSolid.TryBuildMiteredEnvelopes(...)` so callers evaluating multiple expressions over the same parts can materialize mitered envelopes once and pass them as explicit envelopes.

---

## 4. Exact 3-Valued Supervaluation, Memoization & Deterministic Kleene $K_3$ Fallback

In Phase 2, all active inner/outer meshes are passed to a single `ExactMeshPartition` with `Rule = PartitionMaterialRule.Custom`. For each 3D arrangement cell with exact integer winding vector $w$, solid $i$ has 3-valued state:

- `True` (`CertainIn`) if $w[\text{in}_i] > 0$ and $w[\text{out}_i] > 0$,
- `False` (`DefiniteOut`) if $w[\text{in}_i] \le 0$ and $w[\text{out}_i] \le 0$,
- `Uncertain` if $w[\text{in}_i] \le 0$ and $w[\text{out}_i] > 0$.

### Exact Envelope Containment Detection

If any 3D arrangement cell has $w[\text{in}_i] > 0$ and $w[\text{out}_i] \le 0$, that cell is an exact volumetric witness that $S_i^- \setminus S_i^+ \neq \emptyset$. With `VerifyEnvelopeContainment = true` (default), `Compute()` refuses the invalid envelopes with `ToleranceBandStatus.EnvelopeViolation` and reports `Counts["envelope_violation_cells"]`. When `VerifyEnvelopeContainment = false`, such cells are conservatively classified as `Uncertain` (never `True`).

### Supervaluation, Memoization, Short-Circuiting & Work Budgets

Let $U = \{i \in \text{Referenced}(F) : \sigma_i = \text{Uncertain}\}$ be the set of simultaneously uncertain referenced inputs at a cell. (Opaque `ToleranceBooleanExpr.Custom(Func<bool[], bool>)` predicates always treat all $N$ inputs as referenced, receive a defensive copy of the occupancy array, and their per-call runtime cost is the caller's responsibility.)

- **Cell-state memoization:** Because `ExactMeshPartition` invokes `MaterialOf` per piece side, many evaluations share the same 3-valued state vector over referenced inputs. `Compute()` memoizes results keyed by the packed 3-valued vector (`ulong` for $\le 32$ referenced inputs, structural `byte[]` fallback above 32), eliminating redundant re-evaluations (`Counts["material_cache_hits"]`).
- **Kleene $K_3$ pre-check & extreme-corner probe:** On a cache miss with $|U| > 0$, `Compute()` first evaluates $k = E_{K_3}(\sigma)$ in $O(|E|)$. Whenever $k \in \{\text{True}, \text{False}\}$, Kleene soundness guarantees every completion agrees and returns immediately. When $k = \text{Uncertain}$ and `EvaluationMode == Supervaluation`, it probes the extreme assignments `mask = 0` (all false) and `mask = 2^{|U|} - 1` (all true) first—so monotone expressions exit in 2 evaluations instead of $2^{|U|}$—before scanning the remaining assignments with early exit as soon as both `true` and `false` occur.
- **Iterative traversal & deterministic work budgets:** All `ToleranceBooleanExpr` walks (`ComputeTreeWalkSize`, `CollectReferencedInputs`, `EvalKleene`, `EvalConcrete`) execute iteratively on explicit heap stacks so deep left- or right-folded expressions (up to the `1,000,000`-node single-evaluation walk-size cap) never overflow the call stack. DAG-shared or deep expressions whose walk size exceeds `1,000,000` are rejected immediately with `InvalidInput` (saturated safely against 64-bit wraparound). `MaxSupervaluationUncertainInputs` (default `10`, valid range `[0, 20]`) caps $|U|$ per cell; `MaxSupervaluationEvaluations` (default `1,000,000`, `0` = no evaluation-count cap) caps supervaluation evaluations; and the public finite `MaxTotalExpressionNodeVisits` property (default `50,000,000`, must be `>= 1`, recorded in `Counts["total_expression_node_visits"]`) caps total AST node visits across every void, definite, Kleene, and supervaluation evaluation (even when `MaxSupervaluationEvaluations == 0`), reserving half (`MaxTotalExpressionNodeVisits / 2`) for supervaluation before Kleene fallback and half for definite/Kleene classification. Plain unions of $N$ disjoint toleranced inputs cost roughly $8N^2$ visits, so the default refuses unions above roughly `2,500` toleranced inputs unless the caller raises `MaxTotalExpressionNodeVisits`. Exceeding the supervaluation cap falls back deterministically and soundly to $E_{K_3}(\sigma)$ and increments `Counts["kleene_fallback_cells"]`—this preserves soundness but can widen the uncertainty band (e.g. a large repeated always-false expression widens to its Kleene envelope instead of zero volume). Exceeding `MaxTotalExpressionNodeVisits` during definite or Kleene classification aborts cleanly with `ToleranceBandStatus.BudgetExceeded`. Each `Custom` predicate call receives a defensive copy of all `Solids.Count` states, so its cost scales with the input count.

**Theorem (Soundness of Kleene Fallback):** In the information ordering $\text{Uncertain} \sqsubseteq \text{False}$ and $\text{Uncertain} \sqsubseteq \text{True}$, Kleene $K_3$ satisfies $E_{K_3}(\sigma) \sqsubseteq E_{\text{SV}}(\sigma)$ for every formula $E$ and partial assignment $\sigma \in \{0, U, 1\}^N$ (Kleene 1952): whenever $E_{K_3}(\sigma) \in \{0, 1\}$, every total completion $x \sqsupseteq \sigma$ evaluates to the same value. For opaque `Custom` predicates with $|U| > 0$, returning $\text{Uncertain}$ trivially satisfies $\text{Uncertain} \sqsubseteq E_{\text{SV}}(\sigma)$. Therefore, fallback can only promote a cell from `Certain` or `DefiniteOut` into `UncertainBand`; it can **never** violate $C \subseteq F(S_1, \dots, S_N) \subseteq P$.

---

## 5. Certified Volume Enclosures & 2-Manifold `PossibleMesh` Extraction

- **Outward-Rounded Volume Enclosures (Zero `Math.BitIncrement`, `net48`-Safe):**
  `ExactMeshPartition.ExactMaterialVolumes` supplies certified exact unrounded enclosures `CertainVolume` ($[c_{\text{lo}}, c_{\text{hi}}]$) and `UncertainVolume` ($[u_{\text{lo}}, u_{\text{hi}}]$). Because $P = C \sqcup U$ is a disjoint union of exact cells, `PossibleVolume` is computed via `ExactInterval.AddNonNegative` (`math/ExactIntervals.cs`):

  $$\text{sum} = [c_{\text{lo}}, c_{\text{hi}}] \oplus [u_{\text{lo}}, u_{\text{hi}}] = [\max(c_{\text{lo}}, u_{\text{lo}}, \operatorname{Down}(\operatorname{fl}(c_{\text{lo}} + u_{\text{lo}}))),\; \operatorname{Up}(\operatorname{fl}(c_{\text{hi}} + u_{\text{hi}}))]$$

  using Rump's binary64 `ExactInterval.Down` / `ExactInterval.Up` (preserving exact `[0, 0]` identity without widening), and `VolumeInterval = [CertainVolume.Lo, PossibleVolume.Hi]`. This uses zero `Math.BitIncrement`, compiles cleanly on `netstandard2.0` and `net48`, and is **bit-exact under $2^k$ scaling** (volumes scale by $2^{3k}$ bit-for-bit).
- **Direct 2-Manifold `PossibleMesh` Extraction:**
  Every triangle of `ExactMeshPartition.Complex` with `InterfaceMaterials[tid] == (Back, Front)` where `Front == 0` and `Back in {1, 2}` lies on $\partial P$ with outward normal. Self-contact edges (valence $> 2$) are paired radially using exact `ExactPredicates.Orient3d` / `Orient2d` and split at colliding midpoints, producing a strictly closed, 2-manifold, finite `PossibleMesh` with zero extra boolean.

---

## 6. `#2080` Status & Pre-`#2080` Dual Benchmark Baseline

`#2080` (`MeshMiteredOffset(Outward)` emitting 16×–19× unsimplified coplanar triangles) is tracked separately. Full dual-benchmark command and measured results (including the conservative `9/8` `FromNominal` padding) are maintained in [benchmarks/ToleranceBandBooleanBenchmark/README.md](../../benchmarks/ToleranceBandBooleanBenchmark/README.md):

```bash
dotnet run --project benchmarks/ToleranceBandBooleanBenchmark -c Release -m:1 -p:BuildInParallel=false --disable-build-servers
```

Note on `SuiteA` tightness: because `SuiteA` is monotone (`+A, +B, -C`), its reference range `[V_min, V_max]` is evaluated by running exact Booleans directly on the extreme explicit envelopes `(A^- U B^-) \ C^+` and `(A^+ U B^+) \ C^-`, so `1.0000×` tightness for the caller-supplied envelopes verifies exact equivalence against pairwise exact Booleans rather than an independent closed-form formula (whereas `SuiteB` and `SuiteC` compare against independent closed-form / slab-grid analytic formulas). For `FromNominal`, the conservative `9/8` offset padding intentionally widens the volume interval by `~1.125×` so every $\pm\tau$ realization is strictly enclosed despite `MeshMiteredOffset`'s rounding and plane-intersection error.
