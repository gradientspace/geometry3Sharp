# Tolerance-Band / Interval-Solid Booleans (`ToleranceBandBoolean`)

**Status:** Standalone implementation (`mesh_ops/ToleranceBandBoolean.cs`, zero changes to `ExactMeshPartition.cs`) · **Upstream follow-up for faster automatic mitered envelopes:** `#2080` (`MeshMiteredOffset(Outward)` coplanar triangle simplification).

---

## 1. Problem Statement & Honest Scope

Given $N$ uncertain solid operands represented as conservative **interval solids** $[S_i^-, S_i^+]$ ($S_i^- \subseteq S_i^+$, allowing $S_i^- = \emptyset$ when tolerance consumes a thin part and $S_i^- = S_i^+$ for an exact datum) and an arbitrary boolean expression $F : \{0, 1\}^N \to \{0, 1\}$ with $F(0, \dots, 0) = 0$, compute in a **single exact 3D arrangement partition**:

1. **`CertainMesh`** ($C \subseteq \mathbb{R}^3$, material `1`): guaranteed inside $F(S_1, \dots, S_N)$ for every admissible realization $S_i^- \subseteq S_i \subseteq S_i^+$.
2. **`UncertainBandMesh`** ($U \subseteq \mathbb{R}^3$, material `2`): the exact 3D tolerance-uncertainty shell where membership depends on the realization.
3. **`PossibleMesh`** ($P = C \sqcup U$, materials `{1, 2}`): guaranteed superset of $F(S_1, \dots, S_N)$, extracted directly from the conformal complex without a second boolean.
4. **Certified Volume Enclosures:** outward-rounded unrounded exact volume intervals `CertainVolume`, `UncertainVolume`, `PossibleVolume`, and `VolumeInterval = [CertainVolume.Lo, PossibleVolume.Hi]` satisfying

$$\text{CertainVolume.Lo} \le \operatorname{Vol}(C) \le \operatorname{Vol}(F(S_1, \dots, S_N)) \le \operatorname{Vol}(P) \le \text{PossibleVolume.Hi}.$$

(`AbsorbThinCells` defaults to `false` so sub-4-ulp cell absorption never relaxes exact containment or volume bounds; opt-in `AbsorbThinCells = true` reports absorbed cells via `Counts["absorbed_cells"]`.)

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

`ToleranceBandBoolean` (`mesh_ops/ToleranceBandBoolean.cs`, `namespace g3`) is a **pure standalone consumer** of `ExactMeshPartition` and `gs.MeshMiteredOffset`. It makes **zero modifications** to `ExactMeshPartition.cs` or `math/ExactIntervals.cs`.

### Two Input Modes (`ToleranceSolid`)

1. **Caller-Supplied Envelopes (`new ToleranceSolid(DMesh3 inner, DMesh3 outer)` & `ToleranceSolid.ExactDatum(DMesh3 solid)`):**
   - Zero mitered-offset overhead (`PhaseMilliseconds["offset_ms"] == 0`).
   - Supports analytic envelopes, precomputed/simplified CAD envelopes, empty inner core (`inner == null`), and exact zero-tolerance datums (`ReferenceEquals(inner, outer)`, fed once into the arrangement).
   - Works immediately at full speed regardless of `#2080`.
2. **Automatic Surface-Profile Envelopes (`ToleranceSolid.FromNominal(DMesh3 nominal, double tolerance, double miterLimit = 4.0)`):**
   - Calls `MeshMiteredOffset` (`Outward` and `Inward`) cleanly separated in Phase 1 (`PhaseMilliseconds["offset_ms"]`), forwarding `SafeRounding`, `MaxPieces`, and `Cancellation`.
   - When `Inward` returns `OffsetStatus.Empty` (thin part consumed by tolerance), sets `S^- = empty` seamlessly. When `tolerance == 0.0`, delegates directly to `ExactDatum`.
   - Also provides `ToleranceSolid.TryBuildMiteredEnvelopes(...)` so callers evaluating multiple expressions over the same parts can materialize mitered envelopes once and pass them as explicit envelopes.
   - Because offset generation is cleanly isolated behind `MeshMiteredOffset`, any improvement from `#2080` drops straight in with zero changes to `ToleranceBandBoolean`.

---

## 4. Exact 3-Valued Supervaluation & Deterministic Kleene $K_3$ Fallback Cap

In Phase 2, all active inner/outer meshes are passed to a single `ExactMeshPartition` with `Rule = PartitionMaterialRule.Custom`. For each 3D arrangement cell with exact integer winding vector $w$, solid $i$ has 3-valued state:

- `True` (`CertainIn`) if $w[\text{in}_i] > 0$ and $w[\text{out}_i] > 0$,
- `False` (`DefiniteOut`) if $w[\text{in}_i] \le 0$ and $w[\text{out}_i] \le 0$,
- `Uncertain` if $w[\text{in}_i] \le 0$ and $w[\text{out}_i] > 0$.

### Exact Envelope Containment Detection

If any 3D arrangement cell has $w[\text{in}_i] > 0$ and $w[\text{out}_i] \le 0$, that cell is an exact volumetric witness that $S_i^- \setminus S_i^+ \neq \emptyset$. With `VerifyEnvelopeContainment = true` (default), `Compute()` refuses the invalid envelopes with `ToleranceBandStatus.EnvelopeViolation` and reports `Counts["envelope_violation_cells"]`.

### Supervaluation vs. Kleene $K_3$

Let $U = \{i \in \text{Referenced}(F) : \sigma_i = \text{Uncertain}\}$ be the set of simultaneously uncertain referenced inputs at a cell.

- **Kleene $K_3$** (`ToleranceEvaluationMode.Kleene3`): evaluates the expression tree in $O(|E|)$ using Kleene strong 3-valued operators (`Not`, `Or`, `And`, `Difference`, `Xor`). It is pointwise exact on read-once and unate expressions, but suffers syntactic interval dependency on mixed-polarity repeated operands (e.g., `A XOR A` yields `Uncertain` across $A$'s entire band, `(A \ B) U (A ∩ B)` loses certainty where $B$ is uncertain, and `(A \ B) U (B ∩ C)` inflates uncertainty volume by `1.3285×`).
- **Pointwise Supervaluation** (`ToleranceEvaluationMode.Supervaluation`, default): enumerates the $2^{|U|}$ concrete boolean assignments over $U$ (fixing definite inputs), with early exit as soon as both `true` and `false` are observed:
  - All assignments `true` $\implies$ `MaterialCertain` (`1`),
  - All assignments `false` $\implies$ `MaterialDefiniteOut` (`0`),
  - Both observed $\implies$ `MaterialUncertain` (`2`).

Supervaluation is **pointwise exact** for every boolean function $F$ — both expression trees and opaque `Func<bool[], bool>` custom predicates — completely eliminating syntactic dependency (`A XOR A` produces exact zero uncertainty; `(A \ B) U (A ∩ B)` matches `A` identically).

### Deterministic Kleene $K_3$ Fallback Cap & Soundness Proof

To prevent exponential worst-case callback cost when many tolerance bands overlap simultaneously at one point, `MaxSupervaluationUncertainInputs` (default `10`, valid range `[0, 20]`) enforces a deterministic per-cell cap:

- If $|U| \le K$, run exact $2^{|U|}$ supervaluation (at most $2^{10} = 1024$ cheap boolean evaluations per cell, usually early-exiting in 2–4 calls).
- If $|U| > K$, fall back deterministically to `Expression.EvalKleene(kStates)` (exact $O(|E|)$ Kleene $K_3$ for expression trees, conservative `Uncertain` for opaque `Custom` predicates) and increment `Counts["kleene_fallback_cells"]`.

**Theorem (Soundness of Kleene Fallback):** In the information ordering $\text{Uncertain} \sqsubseteq \text{False}$ and $\text{Uncertain} \sqsubseteq \text{True}$, Kleene $K_3$ satisfies $E_{K_3}(\sigma) \sqsubseteq E_{\text{SV}}(\sigma)$ for every formula $E$ and partial assignment $\sigma \in \{0, U, 1\}^N$ (Kleene 1952): whenever $E_{K_3}(\sigma) \in \{0, 1\}$, every total completion $x \sqsupseteq \sigma$ evaluates to the same value. For opaque `Custom` predicates with $|U| > 0$, returning $\text{Uncertain}$ trivially satisfies $\text{Uncertain} \sqsubseteq E_{\text{SV}}(\sigma)$. Therefore, fallback can only promote a cell from `Certain` or `DefiniteOut` into `UncertainBand`; it can **never** violate $C \subseteq F(S_1, \dots, S_N) \subseteq P$.

---

## 5. Certified Volume Enclosures & 2-Manifold `PossibleMesh` Extraction

- **Outward-Rounded Volume Enclosures (Zero `Math.BitIncrement`, `net48`-Safe):**
  `ExactMeshPartition.ExactMaterialVolumes` supplies certified exact unrounded enclosures `CertainVolume` ($[c_{\text{lo}}, c_{\text{hi}}]$) and `UncertainVolume` ($[u_{\text{lo}}, u_{\text{hi}}]$). Because $P = C \sqcup U$ is a disjoint union of exact cells, `PossibleVolume` is computed via internal `ExactInterval` addition:

  $$\text{sum} = [c_{\text{lo}}, c_{\text{hi}}] \oplus [u_{\text{lo}}, u_{\text{hi}}] = [\operatorname{Down}(\operatorname{fl}(c_{\text{lo}} + u_{\text{lo}})),\; \operatorname{Up}(\operatorname{fl}(c_{\text{hi}} + u_{\text{hi}}))]$$

  using Rump's binary64 `ExactInterval.Down` / `ExactInterval.Up` (`math/ExactIntervals.cs`, keeping `ExactInterval` internal and exposing public `MaterialVolumeInterval`), with lower bound clamped to $\max(0, c_{\text{lo}}, u_{\text{lo}}, \text{sum.Lo})$. Then `VolumeInterval = [CertainVolume.Lo, PossibleVolume.Hi]`. This uses zero `Math.BitIncrement`, compiles cleanly on `netstandard2.0` and `net48`, and is **bit-exact under $2^k$ scaling** (volumes scale by $2^{3k}$ bit-for-bit).
- **Direct 2-Manifold `PossibleMesh` Extraction:**
  Every triangle of `ExactMeshPartition.Complex` with `InterfaceMaterials[tid] == (Back, Front)` where `Front == 0` and `Back in {1, 2}` lies on $\partial P$ with outward normal. Self-contact edges (valence $> 2$) are paired radially using exact `ExactPredicates.Orient3d` / `Orient2d` and split at colliding midpoints (mirroring `ExactMeshPartition.ExtractMaterial`), producing a strictly closed, 2-manifold, finite `PossibleMesh` with zero extra boolean.

---

## 6. `#2080` Status & Pre-`#2080` Dual Benchmark Baseline

`#2080` (`MeshMiteredOffset(Outward)` emitting 16×–19× unsimplified coplanar triangles) is tracked separately. Below is the measured pre-`#2080` dual baseline (recorded on the shared 2-vCPU Linux VM) produced by:

```bash
dotnet run --project benchmarks/ToleranceBandBooleanBenchmark -c Release -m:1 -p:BuildInParallel=false --disable-build-servers
```

| Suite | Nominal Exact Partition | Caller-Supplied (overhead vs. nom) | End-to-End `FromNominal` pre-`#2080` (overhead vs. nom) | 200× Exact MC | Speedup vs. 200× MC (Caller / Miter) | Analytic Tightness (`Cert / True`) | Violations (C / M) |
|---|---:|---:|---:|---:|---:|---:|---:|
| **`SuiteA_(AUB)\C`** (Box + 24-gon Cyl − Box, $\tau=0.12$) | 89.5 ms | **304.0 ms** (`3.4×` nom, 240 tris) | 4780.0 ms (`53.4×` nom, `off=4283`, `part=563`, 2062 tris) | 8648.0 ms | **28.4×** / 1.81× | **1.0000×** | **0 / 0** |
| **`SuiteB_(A\B)U(B&C)`** (3 Boxes, mixed polarity, $\tau=0.15$) | 16.0 ms | **43.6 ms** (`2.7×` nom, 72 tris) | 776.0 ms (`48.5×` nom, `off=683`, `part=87`, 720 tris) | 2096.5 ms | **48.1×** / 2.70× | **1.0000×** (`K3=1.3285×`) | **0 / 0** |
| **`SuiteC_PegInHole`** (`(P ∩ H) \ B`, 32-gon bore/peg) | 44.2 ms | **228.7 ms** (`5.2×` nom, 536 tris) | 14486.0 ms (`328.0×` nom, `off=12765`, `part=1466`, 4688 tris) | 11056.4 ms | **48.3×** / 0.76× | **1.0000×** | **0 / 0** |

Key observations from this baseline:
- **Overhead over a single nominal exact Boolean:** Caller-supplied envelopes cost only **2.7×–5.2×** a single nominal `ExactMeshPartition` (doubling $N \to 2N$ meshes in one arrangement) while beating 200× MC by **28.4×–48.3×**. By contrast, pre-`#2080` `FromNominal` costs **48.5×–328.0×** a nominal Boolean (slower than 200× MC on `SuiteC` at `0.76×`).
- **Exact analytic tightness (`1.0000×` on all 3 suites):**
  - `SuiteA`: Analytic extreme realizations `[360.0975, 488.4818]` == Certified `[360.0975, 488.4818]` (`1.0000×`; 200× MC only reached `[368.7321, 477.5389]`).
  - `SuiteB`: Analytic `[568.8030, 708.0570]` (identical for both free surface-profile and exact 6-face axis-aligned box extrema) == Supervaluation `[568.8030, 708.0570]` (`1.0000×`), whereas Kleene $K_3$ inflates width to `1.3285×` (`185.0010` vs. `139.2540`) and 200× MC only reached `[587.1000, 686.7000]`.
  - `SuiteC`: Closed-form regular 32-gon annular prism `[0.0000, 56.9178]` == Certified `[0.0000, 56.9178]` (`1.0000×`).
- **Pre-`#2080` bottleneck quantified:** `MeshMiteredOffset` accounts for **88.0%–89.6%** of end-to-end `FromNominal` runtime (`4283/4780`, `683/776`, `12765/14486 ms`) and bloats partition input triangles **8.6×–10.0×** (`240 → 2062`, `72 → 720`, `536 → 4688`). Once `#2080` lands, re-running `ToleranceBandBooleanBenchmark` will measure the exact before/after gain on `FromNominal`.
