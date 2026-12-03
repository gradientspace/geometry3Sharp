# Plan: Exact Differentiable Volumetric CSG (Phase 2 — Volumetric Moments & $SE(3)$ Pullbacks; Spike `3-0` Passed)

- **Umbrella study:** [EXACT_BOOLEAN_NEXT_PHASE_2026-11.md](../research/EXACT_BOOLEAN_NEXT_PHASE_2026-11.md) (Area 3)
- **Prior prototype:** [EXACT_BOOLEAN_GRADIENTS_2026-11.md](../research/EXACT_BOOLEAN_GRADIENTS_2026-11.md), `mesh_ops/BooleanVolumeGradient.cs`, `benchmarks/BooleanVolumeGradient/README.md`
- **Kind:** Phase 2 — Spike `3-0` **passed (2026-11-28)**; step 1 partly done by #1755 (merged 2026-11-29); Part 1 (#1810, merged 2026-11-30: additive `BooleanVolumeGradient` moments `M1`/`M2`/linear weighted integral, `PullbackSE3`/`PullbackParameters`, `g3cli --moments-gradient` / `--se3-pivot`, benchmark `moments` mode, `BooleanVolumetricGradientTests.cs`), Part 2 (#1900, merged 2026-11-30: `ExactMeshBoolean.SkipMeshOutput`, `ExactBooleanSkipMeshOutputTests.cs`, benchmark `skip-mesh` mode), and the combined `SkipMeshOutput` + moments follow-up (`skip-mesh-moments` benchmark, bit-identity across all moments + `PullbackSE3` + zero-straddling slivers, and end-to-end `SkipMeshOutput` SE(3) optimization checked against a closed form) implemented in #1958
- **Tier:** M for `BooleanVolumeGradient` (Part 1 + follow-up); L for `ExactMeshBoolean.SkipMeshOutput` (Part 2, touches `mesh_ops/ExactMeshBoolean.cs`; $\nabla A$ explicitly excluded)
- **Plan status:** Part 1 (#1810) and Part 2 (#1900) merged; combined follow-up PR #1958 open (2026-11-30, Berlin). See [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md) and [BooleanVolumeGradient benchmark](../../benchmarks/BooleanVolumeGradient/README.md).

## Current state after #1755 (step 1 partly done)

- **What #1755 did (`mesh_ops/BooleanVolumeGradient.cs`, `benchmarks/BooleanVolumeGradient/README.md`):** a fast path for uncut kept pieces (a piece that is a cyclic permutation of its source triangle's corners uses Knuth `TwoDiff` on the input coordinates instead of `BigInteger` points; `BigInteger` fallback outside `2^1020` and at subnormals), a result-vertex volume origin (so far-from-origin offsets such as UTM cancel), and `TwoDiff`/`enclose`/`scale` fast paths for cut pieces. `ExactMeshBoolean` is untouched.
- **Accepted deviations from this plan:**
  - **Not bit-identical to master:** the volume gradients differ from the earlier values in the last bits (accepted by the owner). The plan's "bit-identical volume gradients preserved" non-goal and the acceptance line "existing tests remain bit-identical" are replaced by: the existing tests pass with the bounds they state, and the new tests (`BooleanVolumeGradientTests.cs`) pin the new values.
  - **No parallel reduction:** the evaluation is serial. The "deterministic parallel block reduction" of step 1 and the acceptance line "serial == parallel bit-identical" are still open (only needed if a parallel path is added).
- **Re-baselined cost** (`benchmarks/BooleanVolumeGradient`, `gradient 11`, paired with master `2959dfaa`, 2 vCPU Xeon 2.30 GHz; gradient time divided by boolean time):

| input | op | before (#1755) | after (#1755) |
|---|---|---:|---:|
| spheres n=16 | Union / Intersection / Difference | 87.4 % / 80.7 % / 95.6 % | 18.3 % / 30.4 % / 19.9 % |
| spheres n=32 | Union / Intersection / Difference | 157.3 % / 110.8 % / 154.4 % | 21.2 % / 19.1 % / 20.4 % |
| boxes, flush faces | Union / Intersection / Difference | 22.7–25.5 % | 15.7–17.1 % |

  The gradient now costs about **19–21 %** of the Boolean on `spheres n=32`, against the plan's former target of **< 5 %** for $V$. The spike's scratch probe measured `1.9–2.4 %` (`fastV`); the shipped path does not reach that. **Decided by the owner 2026-11-29: the certified ~20 % serial overhead is accepted and `< 5 %` is not chased first** (the reason for the gap is below), and the earlier "before" figure of `137–171 %` (49k + 49k spheres, spike `3-0`) is superseded by the table.
- **Why the shipped path is slower than the probe, and what that means for the target:**
  - **Probe (Spike `3-0`):** it accumulated the uncut triangles in raw double, **with no error bounds**, on spheres of about 49k triangles each (`n = 64`, `95.8 %` uncut); the probe is an uncommitted scratch measurement, so this description of it comes from the planning session and cannot be re-checked in the repository.
  - **#1755 (checked in `mesh_ops/BooleanVolumeGradient.cs`):** it computes **certified `ExactInterval` enclosures** (`TwoDiff` for the input differences, directed outward rounding per operation) and runs **serially**, measured on `spheres n=32` (`85–92 %` uncut in the benchmark README; `91.7 %` in the planning session's count).
  - **Consequence:** the two figures measure different things (unbounded raw sums against sound bounds), so the gap to `1.9–2.4 %` is **not a defect of #1755**. Reaching `< 5 %` **with sound bounds** would need a running-error-bound accumulation (one bound for the whole sum instead of an interval per operation) or a deterministic parallel block reduction. Until one of them is built, the target `< 5 %` is not reachable by the current design and the acceptance line below stays open.
- **Naming (decided by the owner 2026-11-29):** the mode that skips the rounded mesh output is **`ExactMeshBoolean.SkipMeshOutput`** (a member of `ExactMeshBoolean`, not of a new class); the spike note's older name `SkipRounding` is the same thing.

## Spike `3-0` results (before #1755)

- `BooleanVolumeGradient` (`mesh_ops/BooleanVolumeGradient.cs`) computes exact volume gradients $\partial V / \partial x_v$ from the exact unrounded arrangement $E_s$ (before `MeshRoundingRepair`) via the Hadamard shape derivative over kept pieces, exposed in `g3cli boolean --volume-gradient`.
- **Spike `3-0` empirical results (2026-11-28, uncommitted local scratch probe on `master` `2959dfaa`, `net10.0` Release, 5 reps median):**
  - **Exact $V, M_1, M_2, SE(3)$ finite-difference agreement:** `1e-10..1e-8` across `identity`, `rotated`, and `scaled_2e-10`; `4.9e-7..1.45e-5` on `UTM_1e7_rot` (at $h = 10^{-3}$, where `1 ulp ≈ 9.3e-10` at `5.5e6` sets the binary64 central-FD cancellation floor) — **zero missed intersection-curve terms**.
  - **Untouched-triangle fast path (`49k + 49k` spheres):** **92.4%–95.8%** of kept pieces are untouched input triangles. Current `BooleanVolumeGradient` adds **137%–171%** overhead (`676–689 ms` vs. `402–412 ms` boolean) due to `BigInteger` `arr.Exact(id)` on every untouched triangle vertex. The untouched-triangle fast path cuts `fastV` to **`5.8–9.7 ms` (`1.9%–2.4%` of boolean — ~88× faster)** and full `V + M1 + M2` (`fastVM1M2`) to **`37.3–66.1 ms` (`13.5%–16.4%` of boolean — 11× faster than current volume-only gradient)**!
  - **Unrounded optimization mode (`SkipMeshOutput` + `fastV`):** **2.2×–3.9× faster per optimization step**.
  - **Z3 formal verification (`tools/Z3Pilot/boolean_next_phase_spikes.py`):** proved `TriSq`, `TriCube`, `TriInt2`, and `TriInt3` exact over all reals (`4 UNSAT + 4 SAT`).
- **Conceptual audit result:**
  - **Volumetric moments ($V$, Center of Mass $M_1$, Inertia Tensor $M_2$, weighted depth/buoyancy/cut-fill integrals $\int_\Omega f(x)\,dx$) have no intersection-curve term in exact arithmetic:** by the Reynolds transport / divergence theorem, the intersection-curve boundary terms cancel identically across all continuous integrands $f(x)$! Only kept-face integrals are needed; flush-contact kinks are already detected and reported cleanly.
  - **Surface Area gradient ($\nabla A$) is explicitly PARKED:** it does NOT cancel along intersection curves — it requires Tier-L seam provenance, exhibits a $1/\sin\theta$ dihedral singularity at grazing intersections, and has non-smooth edge-on-face kinks.

## Goal

- Extend `BooleanVolumeGradient` (additive members; no new class, owner 2026-11-29) into a fast, exact, public differentiable volumetric CSG engine supporting `Volume`, `CenterOfMass` ($M_1$), `InertiaTensor` ($M_2$), linear/polynomial depth integrals (buoyancy, cut-fill), **$SE(3)$ rigid-body pose pullbacks** (`PullbackSE3`: $\partial L / \partial t$, $\partial L / \partial \omega$ via exact skew-symmetric cross product), generic **parametric pullback** (`PullbackParameters`), the spike-verified **untouched-triangle fast path** (spike figures `1.9%–2.4%` for $V$ and `13.5%–16.4%` for $V + M_1 + M_2$; the shipped path is at `19–21 %` for $V$, see Current state), deterministic parallel block reduction, and unrounded optimization loop mode (`SkipMeshOutput`).

## Scope

- `mesh_ops/BooleanVolumeGradient.cs`: untouched-triangle fast path using original double coordinates + local origin shift, deterministic parallel block accumulation, $M_1$ & $M_2$ exact integrators, `SkipMeshOutput` evaluation mode.
- Additive public members of `BooleanVolumeGradient` (no new facade class, owner 2026-11-29): the moment outputs, `PullbackSE3`, `PullbackParameters`, a result type for the rigid-body gradient (`RigidBodyGradient`, name as proposed), weighted polynomial integral support; and `ExactMeshBoolean.SkipMeshOutput`. Exact member names and signatures are fixed in the PR (the sketch below is the shape).
- `tools/g3cli/VolumeGradientOutput.cs` & `Commands.cs`: optional `--moments-gradient` / `se3_gradient` JSON output.
- `benchmarks/BooleanVolumeGradient/`: add committed `moments-fd` & `fast-path` benchmark modes to record formal before/after numbers.
- `tests/geometry3Sharp.Tests/BooleanVolumetricGradientTests.cs`.

## Non-goals

- **No Surface Area gradient ($\nabla A$)** (explicitly parked; see umbrella study §5).
- No change to `ExactMeshBoolean` default behavior; `BooleanVolumeGradient` volume results changed in the last bits with #1755 (accepted), and no further change without a stated reason.
- No smooth/SDF approximation — strictly exact double-precision mesh arrangement derivatives.

## Interface

*(decided by the owner 2026-11-29, #1774: additive members of `BooleanVolumeGradient`, and `ExactMeshBoolean.SkipMeshOutput`; the member names in the sketch are proposals to be fixed in the PR)*

```csharp
// members added to the existing BooleanVolumeGradient (no new class):
public sealed partial class BooleanVolumeGradient
{
    public bool ComputeVolume = true;
    public bool ComputeFirstMoment = false;   // M1 -> CenterOfMass
    public bool ComputeSecondMoment = false;  // M2 -> InertiaTensor
    // Optional linear/quadratic weight w(x) = c0 + c1·x for cut-fill / hydrostatic buoyancy:
    public bool ComputeWeightedIntegral = false;

    // Pullback helpers (exact chain rule from per-vertex dF/dx_v):
    public static RigidBodyGradient PullbackSE3(IReadOnlyList<Vector3d> vertexGradients, DMesh3 inputMesh, Vector3d pivot);
    public static double[] PullbackParameters(IReadOnlyList<Vector3d> vertexGradients, Func<int, Vector3d[]> dVertex_dParams, int paramCount);
}
```
```csharp
// on ExactMeshBoolean (decided 2026-11-29):
public bool SkipMeshOutput = false;           // unrounded optimization loop mode (skips SafeRounding & DMesh3 build)
```
Outputs include exact `Value`, sound `ErrorBound`, `FlushContacts` (kink indicator), and per-input-mesh vertex gradients (plus `SE(3)` translation/rotation torque gradients).

## Look before you build

1. Library: `mesh_ops/BooleanVolumeGradient.cs`, `mesh_ops/ExactMeshBoolean.cs` (`RetainClassification`, `Arrangement`), `benchmarks/BooleanVolumeGradient/`.
2. Literature / prior art: [EXACT_BOOLEAN_SPIKES_2026-11.md](../research/EXACT_BOOLEAN_SPIKES_2026-11.md), [EXACT_BOOLEAN_GRADIENTS_2026-11.md](../research/EXACT_BOOLEAN_GRADIENTS_2026-11.md); Edelsbrunner & Koehl (2003) volume/moment derivatives; Mirtich (1996) polyhedral mass properties (local-origin shifted); `vcad` Nov 2026 frozen-tessellation B-rep AD (for contrast — ours differentiates exact moving intersections!).

## Steps

1. **Partly done (#1755):** the untouched-triangle fast path (uncut kept pieces compute exact gradients directly from input vertex triples with `TwoDiff` and a result-vertex origin, without `BigInteger` point materialization). **Closed by the owner's decision of 2026-11-29 (#1774):** the certified ~20 % serial overhead of #1755 is accepted and `< 5 %` is not chased first; a later optimisation (a running-error-bound accumulation or a deterministic parallel block reduction, bit-identical across thread counts) stays optional.
2. Implement `ComputeFirstMoment`, `ComputeSecondMoment`, weighted linear depth integral, `ExactMeshBoolean.SkipMeshOutput`, and the additive `BooleanVolumeGradient` members (`PullbackSE3` / `PullbackParameters`), adding C# source contracts to `tools/Z3Pilot/boolean_next_phase_spikes.py` for the moment formulas.
3. Add committed `benchmarks/BooleanVolumeGradient/` modes to produce formal reproducible before/after timings.
4. Add an end-to-end procedural inverse-design test (e.g., optimize $SE(3)$ pose of a ballast/cutout solid via L-BFGS / gradient descent to hit target volume + CoM + principal inertia alignment — proving zero-noise convergence across topology-changing cuts!).
5. Add `Similarity.All()` invariance (see Acceptance for the tolerance rule), reuse, determinism, flush-contact kink reporting, and hand-mutant tests.

## Acceptance

- Existing `BooleanVolumeGradient` tests pass (not bit-identical to the pre-#1755 values; accepted, see Current state).
- $V, M_1, M_2$ and $SE(3)$ translation/rotation gradients match central finite differences to `< 1e-8` relative on unit, rotated, and `2^-10`/`2^10`-scaled smooth configurations and `< 1e-4` on rotated UTM `1e7` frames (binary64 central-FD cancellation limit), while the `Similarity.All()` invariance follows the CLAUDE.md rule: the `2^k` scales give bit-identical results, and the other similarities are checked within a stated tolerance.
- Committed `benchmarks/BooleanVolumeGradient` confirms the untouched-triangle fast path records the $V$ overhead (`19–21 %` after #1755, accepted by the owner 2026-11-29; the former `< 5 %` bar is dropped) and keeps full $V + M_1 + M_2$ overhead below `20%` of boolean time if that stays reachable with sound bounds (otherwise the benchmark states the measured figure).
- End-to-end optimization test converges cleanly across a crossing/topology event using `SkipMeshOutput = true`.
- Serial == parallel bit-identical (if a parallel path exists); full local CI, `dotnet pack`, and independent review green.

## Sources and licences

Mirtich (J. Graphics Tools 1996, polyhedral mass properties) and Hadamard shape derivative literature (papers only); internal `BooleanVolumeGradient.cs`; no external code ports.

## Budget and stop rule

Spike `3-0` complete (2026-11-28). Step 1 partly done (#1755, merged 2026-11-29). Steps 2–5: Part 1 (#1810) and Part 2 (#1900) merged; combined `SkipMeshOutput` + moments follow-up PR #1958 open.
