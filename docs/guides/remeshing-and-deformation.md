# Remeshing, Simplification, Smoothing, Deformation & Cutting

This guide covers isotropic triangle remeshing (`Remesher`, `RemesherPro`), certified remeshing (`CertifiedRemesher`), QEM simplification (`Reducer`, `PartitionedReducer`, `MeshEnvelope`), quad-dominant and pure-quad remeshing (`QuadRemesher`), smoothing, handle-based deformation (`ArapMeshDeformer`, `BiharmonicMeshDeformer`), and plane cutting (`MeshPlaneCut`).

---

## Overview

| Task | Classes | Mutability | Example |
|---|---|---|---|
| Isotropic triangle remeshing | `g3.Remesher`, `gs.RemesherPro`, `g3.RegionRemesher`, `g3.EdgeLoopRemesher` | In-place | [RemeshExample.cs](../examples/RemeshExample.cs) |
| Certified remeshing (homeomorphic, two-sided distance bound) | `g3.CertifiedRemesher` | New mesh | [CertifiedRemeshExample.cs](../examples/CertifiedRemeshExample.cs) |
| QEM simplification & certified deviation | `g3.Reducer`, `gs.PartitionedReducer`, `gs.MeshEnvelope` | In-place (`PartitionedReducer`: new mesh) | [SimplificationExample.cs](../examples/SimplificationExample.cs) |
| Quad-dominant & pure-quad remeshing | `gs.QuadRemesher`, `g3.DPolyMesh`, `g3.PolyMeshIO` | New `DPolyMesh` | [QuadRemeshExample.cs](../examples/QuadRemeshExample.cs) |
| Surface smoothing | `g3.MeshIterativeSmooth`, `g3.LaplacianMeshSmoother` | In-place | [SmoothingExample.cs](../examples/SmoothingExample.cs) |
| Handle-based deformation | `g3.ArapMeshDeformer`, `g3.BiharmonicMeshDeformer`, `g3.LaplacianMeshDeformer` | New (`ArapMeshDeformer`, `BiharmonicMeshDeformer`: `Compute(...).Mesh`) / in-place (`LaplacianMeshDeformer.SolveAndUpdateMesh`) | [DeformationExample.cs](../examples/DeformationExample.cs) |
| Plane cut & cap | `g3.MeshPlaneCut` | In-place | [PlaneCutExample.cs](../examples/PlaneCutExample.cs) |

---

## Isotropic Remeshing (`Remesher`, `RemesherPro`)

- **Namespace & classes:** `g3.Remesher`, `gs.RemesherPro`, `g3.RegionRemesher`, `g3.EdgeLoopRemesher`, `g3.MeshConstraintUtil`, `g3.MeshProjectionTarget`, `gs.RemeshSizing`
- **Input / mutability:** Modifies `DMesh3` in place (pass `new DMesh3(mesh)` to keep the input).
- **Guarantees & limits:** Upstream defaults do not guard against flipped normals, low-quality slivers, or crossing sharp creases. For CAD, flat, or creased inputs, enable constraints and opt-in quality/self-intersection safeguards below. `RejectInvertingPasses` (on by default) rolls back any pass that would turn a closed component inside out or flatten it to zero volume (`InvertingPassesRejected`). Non-finite vertices abort the pass safely (`NonFiniteVertices`).
- **Example:** [RemeshExample.cs](../examples/RemeshExample.cs)
- **Further reading:** [REDUCER_REMESHER_20.md](../design/REDUCER_REMESHER_20.md), [REMESHER_PHASE2_MEASURED.md](../perf/REMESHER_PHASE2_MEASURED.md)

```csharp
using g3;

var remesher = new Remesher(mesh);
remesher.SetTargetEdgeLength(0.5);
remesher.SetProjectionTarget(MeshProjectionTarget.Auto(mesh));
MeshConstraintUtil.PreserveBoundaryAndFeatures(remesher, creaseAngle: 40);
MeshConstraintUtil.PinSharpVertices(remesher, minAngleDeficit: 75);
remesher.PreventNormalFlips = true;
remesher.MinTriangleQuality = 0.2;   // or remesher.ApplySafePreset()
// A fixed pass count can stop in the middle of the refinement (the passes needed grow with the ratio of the
// input's to the target's edge length): loop until few edges are modified, not for a fixed count.
for (int i = 0; i < 50; ++i) {
    remesher.BasicRemeshPass();
    if (remesher.ModifiedEdgesLastPass < 0.15 * mesh.EdgeCount)
        break;      // converged (ish); also stop for good if InvertingPassesRejected > 0
}
```

### Safeguards & Sizing Options

- **Feature preservation:** `MeshConstraintUtil.PreserveBoundaryAndFeatures` locks boundary edges, sharp crease edges, and bowtie vertices. Call `MeshConstraintUtil.PinSharpVertices` afterward to pin sharp apices (such as cone tips) by angle deficit.
- **`MinTriangleQuality` (recommended `0.2`, opt-in):** Rejects flips, collapses, smoothing, and projection moves that create degenerate or sliver triangles.
- **Turns against the surrounding surface (with `PreventNormalFlips` or `MinTriangleQuality`):** A collapse or valence flip is also rejected if a new triangle ends more than 70 degrees from the normal of the triangles around the edge (weighted with the cosine to its own previous normal) and farther from it than before. The flip test alone compares a triangle with its own previous normal, so turns of thin, tilted triangles added up and left triangles facing into smooth surfaces (issue #1441). Triangles that do not turn (collapses along a crease) are never rejected by it. `PreventNormalFlips` also refuses a collapse that leaves a flat triangle and the smoothing and projection moves that turn a triangle inside out (issue #1578); see the summaries of `Remesher.PreventNormalFlips` and `Remesher.MinTriangleQuality` for what stays unguarded.
- **Convergence and what the options do not guarantee (issue #1578):** `ModifiedEdgesLastPass` (edges split, collapsed or flipped in the last pass) divided by the edge count is the convergence signal; there is no other counter. A box of 12 triangles refined to 4 % of its diagonal modifies 32 to 42 % of its edges in passes 3 to 7 and 14 % at pass 13 (`RemesherConvergenceReportTests`). Before the guards of issue #1578, `PreventNormalFlips` held 1 to 11 triangles facing against the input surface and self-intersections in passes 3 to 7 (the same box at a 1 % target and 10 passes: 807 inverted triangles of 103946), from flat triangles that collapses left and from smoothing and projection moves; now it holds none at any pass (`RemesherPreventNormalFlipsTests`), also on a 1 % target. On a coarse curved input (a sphere of 96 triangles, a cylinder) a few triangles can still face against the input during the refinement, up to about 25 of some thousand in the cases measured (splits and the projection of their new vertices are not guarded). `MinTriangleQuality` (also in `ApplySafePreset()`) guards the edge operations and the smoothing and projection moves, not a floor under the result: splits and the projection of their new vertices are not guarded, so after the loop above 8 to 10 triangles of that box stay below 0.2 (11013 of 73274 below 0.1 after the 1 % box's 10 passes). Count them if a bound matters. The safe preset costs about 6 to 17 times the default on these boxes (the exact intersection tests of the new triangles with their neighbours, about 40 % of it in `TriangleHashGrid.Query` and its tests, linear in the triangle count), so a 30 pass 1 % target takes 25 s natively.
- **`PreventSelfIntersections` (opt-in):** Rejects any edit that introduces a new self-intersection; inputs without self-intersections remain self-intersection-free (higher runtime cost).
- **`ApplySafePreset()` (opt-in):** Sets `MinTriangleQuality = 0.2` and `PreventSelfIntersections = true`.
- **`MaxDeviation` (opt-in band, default 0 = off):** Every triangle a collapse or flip creates, the triangles of a split's projected vertex, and every triangle a smoothing or projection move changes are checked to lie within `MaxDeviation` of the deviation reference. The check is `TriangleDeviationBounds.IsWithin`, as in `Reducer.MaxDeviation`: floating point, without a rounding term. A split's halves are not checked (they lie in the old triangles, up to the rounding of the midpoint). Otherwise the operation is refused or the move reverted, and `DeviationRejected` counts it. With the band set, smoothing and projection are buffered so every move is checked (`EnableSmoothInPlace` is ignored). The reference is the mesh before the first pass or edge operation, or the one given to `SetDeviationReference`. With the default reference the whole result is checked to lie within the band of the input; with a reference of your own, the input triangles the remesher never touches are not checked and can stay outside it. **The guard is one-sided** (result to input): every point of the result is within the band of the input, but not every point of the input is within the band of the result. A feature thinner than the band can still be cut off, so check the other direction with `RemeshCertificate`. On 20 Thingi10K meshes at 0.5 % of the diagonal (a run in a session container; a GitHub-hosted re-run is to come), with `MinTriangleQuality = 0.2`, the band cut the mean Hausdorff distance from 0.95 to 0.27 target edge lengths and the self-intersecting pairs from 1962 to 878, at 8.4 times the time of `MinTriangleQuality` alone. The numbers are in the benchmark README section "Remesher.MaxDeviation".
- **`RemeshCertificate.Compute(input, result, maxDeviation)` (a check, changes nothing):** Reports:
  - closed and manifold;
  - exact self-intersecting pairs;
  - certified upper bounds of the Hausdorff distance in both directions (`MeshHausdorffDistance.CertifiedUpper`);
  - components, genus and boundary loops before and after, plus `TopologyChanges`;
  - whether the nesting of closed components is preserved (read by winding numbers: checked, not exact);
  - `Defects` and `NotCleanReason` of the result (`MeshRobustRepair.FindDefects`; `NotClosed` is masked when the input is open);
  - `WithinBand` and `Passed`. `Passed` also needs both Hausdorff computations converged; an empty input or result fails. Boundary loops are compared as totals.

  See [RemeshCertificateExample.cs](../examples/RemeshCertificateExample.cs).
- **Spatially varying edge length (`TargetEdgeLengthF`):** Provide a custom sizing function, or use `RemeshSizing.FromWallThickness` to refine thin walls so opposite faces do not fold through each other.
- **`RemeshSizing.FromCurvature(input, maxDeviation, minEdgeLength)`:** Edges shorter where the surface curves, after Dunyach et al. 2013: L = sqrt(6 eps / k - 3 eps^2), k the largest absolute principal curvature, eps = `maxDeviation`.
  - Creases (above 30 degrees) and boundaries split the input into smooth patches, so a crease is not read as curvature; flat patches get no length of their own (the global target).
  - The lengths are graded (at most 0.3 longer per unit of distance) and at least `minEdgeLength` (default 1e-3 of the diagonal). The global target is the longest edge.
  - **Gain only on mixed curvature:** flat or gently curved parts next to tight curvature (fillets, rounded edges). A surface whose largest curvature is the same everywhere (sphere, cylinder, torus, capsule) gets one length, the uniform target's.
  - **`maxDeviation` is the formula's target, not a bound:** the measured Hausdorff distance of a remesh is about 1.6 to 3 times it on smooth inputs and up to about 5 times on coarse ones (the remesher splits only above 4/3 of the target, (4/3)^2 = 1.8 alone, and the curvature of a faceted input is estimated). Check the result with `RemeshCertificate`.
  - **Cost:** the time follows the triangle count of the passes. On CAD-like inputs with long thin triangles, the first passes split those edges at the field's length and peak at many times the result's count: 10-11x on two Thingi10K meshes (54 s and 23 s in one GitHub-hosted run), up to 290x on procedural sliver cylinders ([design/REMESH_SIZING.md](../design/REMESH_SIZING.md) section 5).
  - Measured on procedural shapes: rounded boxes and ellipsoids need 0.12 - 0.54 of the triangles of a fine uniform remesh (whose error is slightly smaller), and are better than a uniform remesh with the same count; cylinders, cones, gears and the torus gain nothing ([design/REMESH_SIZING.md](../design/REMESH_SIZING.md)). Combine with `FromWallThickness` as the smaller of the two: [CurvatureSizingExample.cs](../examples/CurvatureSizingExample.cs).
- **`RemesherPro`:** Extends `Remesher` with active-set `FastestRemesh()`, `SharpEdgeReprojectionRemesh()`, and `FastSplitIteration()`. Queued passes are deterministic across thread counts.

### Quality Post-Pass (`RemeshQualityPass`, opt-in)

- **Namespace & classes:** `gs.RemeshQualityPass`, `gs.RemeshQualityResult`, `gs.RemeshQualityStatus`. A separate step after `Remesher` / `RemesherPro` (their behaviour and defaults are unchanged).
- **What it does:** Visits the triangles below `TargetMinAngleDegrees` (30) worst first and tries needle collapses, cap splits, needle splits, edge flips and vertex relocations. Crease vertices move, are inserted (crease edge split) and removed (crease edge collapsed) along the reference's creases (Hu et al. 2017; Wang et al. 2019). Crease corners, junctions and span ends keep their position.
- **Guarantees:** The smallest angle never drops: an operation is made only if the smallest angle of its triangles rises. The measure is order-independent, so this holds bit for bit. Every triangle the pass makes is certified within `MaxDeviation` of the reference (`TriangleDeviationBounds.IsWithin`, as `Reducer.MaxDeviation`), and every crease edge it makes is certified within it of the reference's crease edges. With `TwoSided`, every reference triangle that was within the band at the start stays within it of the result. With `PreventSelfIntersections` (default), no new triangle intersects another (exact test). Serial and deterministic; scale invariant (2^k scales give the same result bit for bit).
- **Limits:** No quality floor is promised. The pass certifies only the triangles it makes: `StartWithinBand` / `ResultWithinBand` report whether the whole mesh is in the band. A remesh that left triangles outside it stays outside there, and the pass does not pull them back. `TwoSided` needs a reference of about the mesh's resolution: the triangles of a much coarser reference (a CAD input's few large faces) cannot be certified within the piece budget and are reported as uncovered (`StartWithinBand` false). Acute crease sectors keep their angle: two crease edges meeting at a vertex at angle a bound every triangle between them by a. On the 20 Thingi10K meshes of `benchmarks/RemeshQualityBenchmark` (band 0.5 % of the diagonal) the angle at the 1 % rank rises from 9.7 to 11.7 degrees mean (median 5.7 to 6.9), at 1.07 times the remesh's time (`TwoSided` 2.2 times; small CAD-like gears up to 7 times); see [REMESH_QUALITY_PASS.md](../design/REMESH_QUALITY_PASS.md) for the measurements and the reasons it stays below 20.
- **Crease options (opt-in, defaults unchanged):**
  - `PinCreaseCorners` (default true): corners, junctions and ends of crease spans keep their position. False lets them move along the reference's creases, each crease edge kept within `MaxDeviation` of them. The crease band is one-sided, so a cut L-shaped corner can end up to sqrt(2) times farther from the new crease than the crease is from the reference's; that is why the default pins them.
  - `MergeCreases` (default false): collapses an edge between two creases (a needle across a strip narrower than the band), joining the creases. It changes the crease graph, so it is opt-in. Most useful with `PinCreaseCorners = false`.
  - On 20 Thingi10K meshes (1 % worst angle, 9.67 before the pass; a session-container run): default 11.72, free corners 13.18, free corners and merged strips 13.82 ([design/REMESH_QUALITY_PASS.md](../design/REMESH_QUALITY_PASS.md) section 4).
- **Refusals:** `InvalidInput` (nothing done) for `MaxDeviation` not positive and finite, an empty mesh or reference, the mesh as its own reference, a non-finite vertex, `TargetMinAngleDegrees` or `CreaseAngleDegrees` outside [0, 180], a NaN or negative `MaxTriangleGrowth`, or a negative `MaxPasses`; `RemeshQualityResult.Error` names the cause (#1786; NaN options gave a silent `Unchanged` before).
- **Example:** [RemeshQualityExample.cs](../examples/RemeshQualityExample.cs)

```csharp
using gs;

var pass = new RemeshQualityPass(remeshed, input) { MaxDeviation = 0.005 * input.CachedBounds.DiagonalLength };
RemeshQualityResult r = pass.Compute();   // r.MinAngleAfter >= r.MinAngleBefore; r.ResultWithinBand
```

---

## Certified Remeshing (`CertifiedRemesher`)

- **Namespace & classes:** `g3.CertifiedRemesher` (`ResultStatus`, `ViolationCounts`)
- **Input / mutability:** a clean closed mesh (`MeshRobustRepair.NotCleanReason` empty, self-intersections included); the input is not modified, `Result` is a new mesh of samples on the input surface (the input's vertices are not kept).
- **Guarantees & limits:** `Certified` means every check of the certificate held, decided with exact predicates on the final samples: the result is homeomorphic to the input, within `MaxBallRadius` of it both ways, closed, manifold, oriented like the input. `RadiusEdgeBound` is a goal, not part of the certificate: `Certified` does not guarantee it on every triangle when `MinSeparation` blocks a split. Sharp creases below about 45 degrees end `Uncertified` (the method needs a smooth or mildly creased surface). Only a `Certified` result is guaranteed; for `Uncertified` and `LimitReached` `Result` is the mesh as it stands. Deterministic, single-threaded; a power-of-two scale of the input scales the result exactly, unless a nonzero result coordinate falls below 2^-970 in magnitude (then `Uncertified`). The input is scaled internally by the power of two 2^e of its largest absolute coordinate, and the limits of the settings are relative to it.
- **Example:** [CertifiedRemeshExample.cs](../examples/CertifiedRemeshExample.cs)
- **In a chain:** `ProfileToSolidExample.CertifiedRemesh` ([ProfileToSolidExample.cs](../examples/ProfileToSolidExample.cs)) remeshes an extruded and Boolean-cut solid with 90 degree creases; at its default radius (1/24 of the diagonal) it is Certified.
- **Further reading:** [CERTIFIED_REMESHING.md](../design/CERTIFIED_REMESHING.md) (sections 4, 14.8, 14.9)

```csharp
using g3;

var remesher = new CertifiedRemesher { MaxBallRadius = 0.1 };
remesher.Compute(mesh);
DMesh3 result = remesher.Status == CertifiedRemesher.ResultStatus.Certified ? remesher.Result : null;
```

### Settings, Statuses and Violations

| Member | Meaning |
|---|---|
| `MaxBallRadius` | Required, > 0, at most about 2^509 times 2^e: the largest surface Delaunay ball radius, which is also the distance bound of the result both ways. |
| `RadiusEdgeBound` | Default 1 (angles of at least 30 degrees): the goal for circumradius / shortest edge; its square finite and normal (about 1.5e-154 to 1.3e154). |
| `MinSeparation` | Default 0, meaning `MaxBallRadius / 16`: no sample closer than this to another one; at least 2^-100 times 2^e (not the extent: a mesh far from the origin needs a larger value). |
| `MaxSamples` | Default 2^20, more than 8, at most 2^21 used: the sample budget (8 internal box corners included). |
| `Status` | `NotComputed`, `Certified`, `Uncertified` (violations left; or with `Violations.Total` 0 a nonzero result coordinate below 2^-970), `InvalidInput` (unclean input or a setting out of range; `Result` null; `Error` names the cause), `LimitReached`. Reset at the start of `Compute`. |
| `Violations` | Counts left at the end: `EdgeClause`, `ArcClause`, `CellClause` (the topological ball property), `CornerClause` (too few samples), `FarClause` (beyond `MaxBallRadius`); `Total`. |

Cost: about 160-210 us per output vertex on smooth inputs of about 10k output vertices, plus about 0.25 s per run (`benchmarks/RestrictedDelaunaySpike`, `exact` mode).

---

## Mesh Simplification (`Reducer`, `PartitionedReducer`, `MeshEnvelope`)

- **Namespace & classes:** `g3.Reducer`, `gs.PartitionedReducer`, `gs.MeshEnvelope`
- **Input / mutability:** `Reducer` modifies `DMesh3` in place. `PartitionedReducer` returns a new simplified mesh without attributes.
- **Guarantees & limits:** Uses Quadric Error Metrics (QEM) centered at `quadricOrigin` (bounds center), with `PreserveBoundaryShape` (default on) and `PreventFoldOver` (default on, guarding against multi-collapse surface folding and vertical boundary walls). Bowtie vertices are pinned automatically.
- **Example:** [SimplificationExample.cs](../examples/SimplificationExample.cs)
- **Further reading:** [BOUNDED_SIMPLIFICATION.md](../design/BOUNDED_SIMPLIFICATION.md), [ReducerBenchmark README](../../benchmarks/ReducerBenchmark/README.md)

```csharp
using g3;

var reducer = new Reducer(mesh) {
    MaxDeviation = 0.01,
    PreventSelfIntersections = true
};
reducer.ReduceToTriangleCount(1000);
```

### Deviation Bounds, Guards & Modes

- **`MaxDeviation` (one-sided certified bound):** Guarantees every point of the reduced mesh lies within `MaxDeviation` of the input using certified bounds (`TriangleDeviationBounds`). Thin input spikes or open rims can still be clipped.
- **`MaxDeviationTwoSided` (opt-in):** Also keeps every point of the input within `MaxDeviation` of the result, certifying the two-sided Hausdorff distance. Applies to `FastCollapsePass` as well (cannot be combined with post-reduction projection, custom `SetDeviationReference`, or external mesh edits between passes).
- **`FastCollapseEndpointFallback` (opt-in, `FastCollapsePass` only):** When a midpoint collapse fails a guard (flip, fold-over, `MaxDeviation`, `PreventSelfIntersections`), retries collapsing onto the sharper endpoint while enforcing all bounds and constraints.
- **`ReduceToMaxQuadricError(maxError)`:** Checks the final constrained collapse position's double-precision quadric error against `maxError` (note: quadric error is not a Hausdorff bound and does not cover `AfterRefinement` projection).
- **`PreventSelfIntersections`:** Uses `TriangleTriangleFilter` in front of exact triangle-triangle tests, including axis-flat and touching boxes.
- **`PartitionedReducer` (opt-in):** Runs `ReduceToMaxQuadricError` across 8 fixed slabs in parallel. Deterministic for any thread count (differs from serial `Reducer`), best suited for `PreventSelfIntersections` on meshes above ~20k triangles; does not preserve attributes or boundary shapes.

### Exact Envelope Containment (`MeshEnvelope`)

- **Namespace & class:** `gs.MeshEnvelope`
- **Guarantees & limits:** Decides exactly whether a point (`Contains`), segment (`ContainsSegment`), or triangle (`ContainsTriangle`) lies inside the union of convex prisms around the reference triangles (`0.8 * eps` normal, `0.55 * eps` sideways; Wang et al. 2020). A `true` return guarantees the distance bound regardless of floating-point rounding. Check `Status` (`Ready`, `InvalidEpsilon`, `TooThin`, `Empty`, `TooLarge`, `OutOfRange`).

```csharp
var envelope = new MeshEnvelope(reference, 0.01);
bool inside = envelope.Status == EnvelopeStatus.Ready
    && envelope.ContainsTriangle(a, b, c);
```

---

## Quad Remeshing (`QuadRemesher`, `DPolyMesh`)

- **Namespace & classes:** `gs.QuadRemesher`, `gs.CrossField`, `gs.PositionField`, `gs.IntegrableFrames`, `g3.DPolyMesh`, `g3.PolyMeshIO`, `gs.PolyMeshMetrics`
- **Input / mutability:** Read-only manifold triangle mesh (`DMesh3`); outputs a new `DPolyMesh` (with whole quad/polygon faces).
- **Guarantees & limits:** Computes a smooth cross field (or principal-curvature-aligned / crease-aligned via `CurvatureAlignment`, `AlignCreases`, `CreaseAngleDegrees` when `Field == null`), integrates an integer-lattice position field (boundary corners pinned above `CornerAngleDegrees`), and extracts a quad-dominant polygon mesh (mostly quads with a few triangles/pentagons/hexagons near singularities). Requires an explicit `TargetEdgeLength`. Status `Success` on a closed input means a closed result: a closed input whose run gives no face or a result with a boundary (input edges about the target or longer, eg the cap fans and slivers of a raw Boolean result) is run again on a copy refined by midpoint splits to edges of at most `TargetEdgeLength / 2`; if the result still has a boundary, the status is `NoFaces` with the open mesh in `Result` (#1797). `Success` on an open input means faces over at least `MinOpenCoverage` (one half) of its total area: the same retry runs when the first run gives no face or covers less than 0.9 of any of its components, the run that covers more is kept, and if the faces cover less than one half of the total area the status is `NoFaces` with them in `Result` (#2063). See the coarse-input subsection.
- **Opt-in size adaptation (`SizeAdaptation`):** `Off` (default, uniform spacing), `Scale`, or `ScaleAndRotation` runs `IntegrableFrames` to reduce lattice curl on closed smooth shapes (applied only if curl drops by at least `SizeAdaptationMinGain`, default 20 %; can be combined with `PureQuads`).
- **Same bits on every platform (#1713):** the cross field, the position field, the extraction, the size adaptation and the principal curvature directions call the correctly rounded `CoreMath` sine, cosine, atan2, exp and log, not the platform libm, and so does their crease threshold, so the same input gives the same output bits on Windows and Linux (the libm rule G3E0004 makes a platform call there a build error). This matters because the extraction is sensitive: on a gear at 18 remesh passes a 1-ulp change of an input point decides whether a face is dropped. Not covered: an input built with `Math.Sin / Cos`, a `SizeFunction` you pass. `MeshTopology` used directly keeps `Math.Cos` for its crease threshold, as in 1.0.324.
- **Example:** [QuadRemeshExample.cs](../examples/QuadRemeshExample.cs) (`CrossFieldThenQuads`: the union of two spheres, `CrossField`, `QuadRemesher` with the field)
- **Further reading:** [QUAD_REMESHING.md](../design/QUAD_REMESHING.md)

### Statuses and a Given Field

- **Before the first `Compute()`:** `QuadRemesher.Status` and `CrossField.Status` are `NotComputed` (they were `Success`, so a field whose `Compute()` was never called looked usable, #1786); a `Compute()` that throws leaves `NotComputed` too (also in the second run on the refined copy of a closed input). `QuadRemesher.FieldStatus` is `NotComputed` when the run was refused before a field was computed or given.
- **A given `Field` and a coarse closed input (S4, #1786):** the second run on a refined copy of a coarse closed input (the cap fans and slivers of a raw Boolean result, see above) is only made with the remesher's own field: a given `Field` belongs to `Mesh`, so the copy cannot take it. On such an input a given field gives `NoFaces` ("no face was extracted", or the open mesh with the boundary vertices counted) where `Field = null` refines the copy and succeeds (measured on the Boolean results of two boxes turned by 3 degrees, a box cut by a box turned by 10 degrees: the field null gives a closed result, the given field `NoFaces` at once); never a `Success` with a hole. Giving a mesh with edges below `TargetEdgeLength` is not enough: in the probes the given field also failed on remeshed Boolean results at 0.02 to 0.05 edge length (target 0.1) whose own field needed thousands of refinement splits, and worked where the own field needed none (the union of two cube spheres with 16 edge vertices, target 0.1: [QuadRemeshExample.CrossFieldThenQuads](../examples/QuadRemeshExample.cs); the same spheres with 12 edge vertices fail at target 0.1 and succeed from 0.15). Check the status, and fall back to `Field = null` on `NoFaces` (#2094). The same field computed with the parameters of the remesher (`AlignCreases` = `PreserveCreases` or `AlignCreases`, `CurvatureAlignment`, `CreaseAngleDegrees`) gave the same result bit for bit as the remesher's own in the measured chains (the remesher runs its own field on a copy scaled by a power of two and a given field in the units of the mesh, so this is observed, not guaranteed).
- **A given `Field`:** it must be computed successfully (else `FieldFailed`, with `FieldStatus` its status and an error that says so) and its mesh must have the vertex ids and the triangles (ids and vertex indices) of `Mesh` (else `InvalidInput`; a copy of `Mesh` passes, also with moved vertices; positions are not compared).
- **Options:** `MaxFaceSides` below 3, negative `Sweeps`, `MiddleRegularization` below 1e-6, NaN or negative `MismatchLimit` or `CollapseLength`, and a NaN `SizeAdaptationMinGain` are `InvalidInput` naming the option (they failed later with another cause, or changed the result silently). `CrossField` returns its new `InvalidInput` for no mesh, `ConstraintWeight` not positive and finite (0 or NaN dropped the boundary and crease alignment), `CurvatureAlignment` or `Tolerance` not non-negative and finite, or `CreaseAngleDegrees` outside [0, 180].

### Size Adaptation, User Sizing, Sharp Features & Pure-Quad Mode

- **`SizeAdaptation` (opt-in: `Off`, `Scale`, `ScaleAndRotation`):** Solves `IntegrableFrames` for a smooth spacing field (and optional small cross-field rotation) that lowers lattice curl and cuts irregular vertices on curved surfaces. On open meshes, boundary rotations are eliminated from the normal equations and `IntegrableFrames.BoundarySpacingWeight` (default `0.05`) keeps boundary spacing bounded without changing closed meshes.
- **`SizeFunction` (opt-in, default `null`):** Supplies a desired local edge length in mesh units (`Func<Vector3d, double>`, compatible with `RemeshSizing.FromWallThickness`). Solved through `IntegrableFrames` with weight `SizeWeight` (default `1.0`); when active, omits the mean-log-spacing = 0 gauge so absolute sizes are preserved and skips the `SizeAdaptationMinGain` curl gate. Invalid samples (`NaN`, `<= 0`, infinity) are ignored and counted in `IntegrableFrames.InvalidSizeSamples`. Targets more than `MaxSpacingRatio` (default 2.5) times larger or smaller than `TargetEdgeLength` are clamped, so the requested size is not reached there; `IntegrableFrames.ClampedSizeSamples` counts them (a subset of `ValidSizeSamples`). Can be combined with `PureQuads` (local spacing in the repair).
- **`PreserveCreases` (opt-in, default `false`):** Treats interior sharp creases (dihedral angle above `CreaseAngleDegrees`, default `30°`) as lattice lines and crease corners/junctions as fixed lattice points in `PositionField` (and enables `CrossField.AlignCreases` automatically when `Field` is `null`), preserving sharp CAD edges and corners. Not combined with `PureQuads` (`InvalidInput`: the pure-quad repair does not keep feature curves). After the extraction, crease and corner vertices are moved onto the input's creases and corners (within 0.25 and 0.35 edge lengths; on a shape thinner than that a vertex can snap to the crease of the other side), the links along each crease join consecutive vertices only, and a rim edge whose middle is more than 0.08 edge lengths from a curved crease is split at it (at most 3 % of the faces; each split turns two quads into pentagons, so up to 6 % of the faces become pentagons and a result with 90 % quads keeps 84 %). Each step is kept only if it drops no more faces than the one before it (a dropped face is a hole in a closed input). Issue #1452: of 18 fixture triangulations of four test shapes (10 to 60 remesh passes) the stage 4 gates hold at 11 with this repair (5 on master); an input with a triangle whose three edges are all creases (a fin left at a rim by the remesher) can still miss the 0.1 s feature Hausdorff gate, and the cylinder at 60 passes keeps a hole that the extraction leaves with and without the repair.
- **`PureQuads` (opt-in, closed meshes only):** Runs the pure-quad topology repair stage after extraction (can be combined with `SizeAdaptation` for local spacing and frame rotation). Inspect `PureQuadStatus` (and, as a diagnostic that is not a check, `PureQuadAreaRatio`: the lattice area of the integer map over the surface area, about 1 when the map covers the surface once, NaN when the attempt ended before or in the flow; `PureQuadAreaRatioAfterFlow` is the value right after the flow) (`Success` means quads only; otherwise names the first failed check and falls back to the quad-dominant mesh rather than failing; open meshes report `FlowInfeasible`). A failed attempt on a closed mesh is repeated once internally with the fixed variables of its flow freed (no option; a result that succeeds on the first attempt is unchanged); if both fail, the status and counters are those of the first attempt.
- **Coarse and Boolean inputs (#1797):** The extraction needs input edges well below `TargetEdgeLength`. The refinement above applies without a given `Field` or `Frames` (they belong to the mesh) and only when the first run fails (a closed input: no face or a boundary; an open input: no face or a coverage below 0.9), so an input whose first run is closed, or open and covered, gives the same result bit for bit as before. An edge whose triangles are all degenerate is not split; the copy is capped at 4 times the input's triangles plus 250000 (a target far below the mesh size returns the fast `NoFaces` of the first run). The second run is used only if it succeeds with a closed result (an open input: if it covers more than the first run); otherwise the first run's result stays (a hole there gives `NoFaces`), and the stage times count both runs. "Closed" is judged per mesh: a mesh with any open component is guarded as open, by its coverage, and a closed result is judged by its boundary edges only. An open result that covers its input can still drop a face: check `DroppedFaces`. The coverage is taken per connected component of the input (the area of the faces nearest to it over its area): the least over the components triggers the retry, so a lost component is not hidden by a large covered one; the status judges the area-weighted total, so a small component below the lattice size (a scan's debris island, a narrow flange or strip) may stay uncovered while the rest is a `Success`. Both are ratios and so the same at every scale. Limits: no retry without an edge above half the target (eg a narrow strip of fine cells, one lattice cell across: `NoFaces`), nor above the copy budget (eg a 120 x 120 grid of 28800 triangles at a target below its edges: `Success` at 0.54 of its area, or `NoFaces`; remesh such an input with `Remesher` first). On height grids the refined run covers 0.99 to 1.0 of the input, while a run whose edges exceed the target covers 0.004 to 0.77 (the runs of #2063: 0.4 to 3 %). To remesh a Boolean result first (scenario S4 of #1786), use `Remesher` with `ApplySafePreset()`: its defaults leave slivers and self-intersections on such inputs (`MeshRobustRepair.NotCleanReason` reports them), and the safe preset keeps the solid clean before the quad step. Marching-cubes surfaces with `PreserveCreases` (#1817): MC slivers (area about 1e-15 of the surface, dihedral angles above `CreaseAngleDegrees`) are read as creases, so the first run can drop a face and the refined second run is what closes the result. The contract holds, but such inputs cost the retry; remesh them with `Remesher` first, or raise `CreaseAngleDegrees`, to keep one run.
- **Saving quad meshes:** Use `PolyMeshIO` to write `.obj` (4-vertex `f` lines) or `.ply` (ASCII/binary). Triangle-only formats (STL, OFF, 3MF, glTF) cannot store quads.

---

## Surface Smoothing

- **Namespace & classes:** `g3.MeshIterativeSmooth`, `g3.LaplacianMeshSmoother`
- **Input / mutability:** Modifies `DMesh3` in place.
- **Guarantees & limits:** `MeshIterativeSmooth` applies iterative Laplacian smoothing with uniform, cotangent, or mean-value weights. `LaplacianMeshSmoother` solves a global soft-constrained sparse system centered at the mesh bounding box (so results are translation-invariant even at UTM coordinates).
- **Example:** [SmoothingExample.cs](../examples/SmoothingExample.cs)

---

## Handle-Based Deformation

- **Example:** [DeformationExample.cs](../examples/DeformationExample.cs)

| Class | Energy / properties | Rotation invariance | Further reading |
|---|---|---|---|
| `g3.ArapMeshDeformer` | As-rigid-as-possible local/global iteration, nonnegative cotan weights, Anderson acceleration with energy safeguard, exact handle positions | **Yes** (compatible with rotations of mesh and targets) | [ARAP_DEFORMATION.md](../design/ARAP_DEFORMATION.md) |
| `g3.BiharmonicMeshDeformer` | Minimizes squared cotangent Laplacian, exact handle positions, equivariant under similarity transforms, bounded by `MaxMatrixContributions` | No (use `ArapMeshDeformer` for large rotations) | [BIHARMONIC_DEFORMATION.md](../design/BIHARMONIC_DEFORMATION.md) |
| `g3.LaplacianMeshDeformer` | Basic uniform-weight Laplacian deformation via CG solve | No | — |

Both `ArapMeshDeformer` and `BiharmonicMeshDeformer` report an explicit `Status` and a `Residual` in their `ResultInfo` (ARAP: the largest normalized vertex motion of the last iteration, a stopping heuristic; biharmonic: the largest free-vertex gradient over an absolute contribution bound, a backward-error check).

---

## Plane Cutting (`MeshPlaneCut`)

- **Namespace & class:** `g3.MeshPlaneCut`
- **Input / mutability:** Modifies `DMesh3` in place, removing the positive half-space (`planeNormal` side) and returning `CutLoops` and `CutSpans`.
- **Guarantees & limits:** Uses a scale-relative collapse tolerance (`RelativeDegenerateEdgeTol = 1e-6 * diagonal` when `DegenerateEdgeTol` is at its default) and avoids overflow up to `2^1020`, keeping cuts scale-invariant. `FillHoles()` optionally caps the closed `CutLoops` with `SimpleHoleFiller` (one triangle for a 3-vertex loop, else a fan around a new centroid vertex); open `CutSpans` are not filled.
- **Example:** [PlaneCutExample.cs](../examples/PlaneCutExample.cs)
