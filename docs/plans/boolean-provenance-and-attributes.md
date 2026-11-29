# Plan: Opt-In Attribute & Provenance Propagation for `ExactMeshBoolean` (Phase 1 — 2A, done by #1764)

- **Umbrella study:** [EXACT_BOOLEAN_NEXT_PHASE_2026-11.md](../research/EXACT_BOOLEAN_NEXT_PHASE_2026-11.md) (Area 2A)
- **Kind:** Phase 1 — **done by #1764** (merged 2026-11-29); no separate pre-implementation spike was needed
- **Tier:** M/L (touches `mesh_ops/ExactMeshBoolean.cs`, `ExactPlanarSimplify`, `mesh_ops/ExactMeshArrangementRegions.cs`, and `MeshRoundingRepair`; no changes to exact predicates or error bounds, but touching `mesh_ops/ExactMesh*` triggers the incremental mutation gate and exact-code review per `AGENTS.md`)
- **Plan status:** implemented by #1764; updated 2026-11-29 (Berlin) with what was built. The text below keeps the plan; the "As built" section lists the differences. The plan moves to the archive when the owner closes the item.

## As built (#1764)

- **Class and file:** `MeshAttributeTransfer` in `mesh_ops/MeshAttributeTransfer.cs` (not `ExactMeshAttributeTransfer`). `Transfer(result, provenance, inputs, options)` and `Transfer(ExactMeshBoolean, options)` exist, each also with an `out int refusedCorners` overload; `EvaluateCorners` and `ApplyCornerAttributes` (also with `out refusedCorners`) split evaluation from application; `LocalBarycentric`, `InterpolateCornerUV/Normal/Color` are public helpers.
- **Extra approved API beyond the plan:** `ExactMeshBoolean.GroupOffsets` (per-input integer offset added to the input triangle group ids when `PreserveTriangleGroups` is set) and the `out refusedCorners` overloads above.
- **Re-derivation lives in `ExactMeshBoolean`** (`rederive_provenance`, `rederive_groups`), not in `MeshRoundingRepair`: after SafeRounding each locally edited triangle is re-associated with its nearest pre-rounding source triangle.
- **Behaviours to know:**
  - `TrackFaceProvenance` keeps every input triangle in its own `ExactPlanarSimplify` group, that is, planar simplification no longer merges across input triangles while it is on (so the output has more triangles than without the flag).
  - `SolidBooleanPipeline.ResultProvenance` is null when a reduction runs (the reduction remeshes its copy); triangles of inputs repaired by `InputRepair` carry `TriangleProvenance.None`.
  - `Reducer.PairCoincidentVertices` is off whenever group boundary edges exist (the reducer does not combine it with `MeshConstraints`).
- **Tests (real file names):** `ExactBooleanInputOrderTestsProvenance.cs`, `ExactMeshArrangementRegionTestsGroups.cs`, `ExactPlanarSimplifyTestsProvenance.cs`, `MeshAttributeTransferTests.cs`, `SolidBooleanPipelineTestsProvenance.cs` (all in `tests/geometry3Sharp.Tests/`; not `ExactBooleanProvenanceTests.cs`). Guide: [booleans-and-imprint.md](../guides/booleans-and-imprint.md); example `docs/examples/BooleanAttributeTransferExample.cs`.

## Current state (before #1764)

- `ExactMeshBoolean` and `SolidBooleanPipeline` output clean, closed, manifold `DMesh3` meshes, but drop input `TriangleGroups`, face provenance `(sourceMesh, sourceTriangle)`, UVs, per-vertex normals, and colors.
- `ExactPlanarSimplify` merges coplanar faces purely by supporting plane, and `ExactMeshArrangementRegions` (`#1744`, default ON) merges adjacent same-plane triangles across flat edges without consulting `TriangleGroups`.
- `MeshRoundingRepair` splits/collapses/retriangulates local triangles during SafeRounding without carrying provenance or re-deriving sources from the pre-rounding mesh.

## Goal

Add opt-in, bit-identical-when-off **face provenance, `TriangleGroups` preservation, and local-frame barycentric attribute transfer (UVs, normals, colors, with optional seam splitting)** to `ExactMeshBoolean` and `SolidBooleanPipeline` — enabling CAD face IDs, multi-material rendering, UV-mapped assets, and 3D-printing region tags.

## Scope

- `mesh_ops/ExactMeshBoolean.cs`:
  - Opt-in `PreserveTriangleGroups` (`bool`, default `false`) and `TrackFaceProvenance` (`bool`, default `false`).
  - Expose `ResultProvenance` (`TriangleProvenance[]` with `(int MeshIndex, int SourceTriangle, bool Reversed)` per output triangle) and preserve `TriangleGroups` on `Result` (mapping `(meshIndex, inputGroup)` deterministically to output group IDs via an explicit group map or caller-provided group offsets).
  - `rederive_sources`: after `MeshRoundingRepair`, re-associate any locally edited/re-triangulated triangles to their nearest consistent pre-rounding provenance face (preserving provenance for 100% of untouched triangles directly via triangle-ID tracking, and exact/closest consistent fallback for the few rounding-edited triangles).
- `mesh_ops/ExactPlanarSimplify.cs`:
  - When `PreserveTriangleGroups` or `TrackFaceProvenance` (with group boundaries) is enabled, key planar regions by `(planeId, groupId)` instead of `planeId` alone so material/face-ID seams are never merged across.
- `mesh_ops/ExactMeshArrangementRegions.cs`:
  - When `PreserveTriangleGroups` is enabled, treat edges between two triangles with different `TriangleGroup` IDs as non-flat region boundaries in `flat_edge` (zero effect when `PreserveTriangleGroups == false`).
- `mesh_ops/MeshAttributeTransfer.cs` (new helper; planned as `ExactMeshAttributeTransfer.cs`):
  - Per-corner **local-frame barycentric interpolation** (shifted to source triangle corner `a` to avoid catastrophic cancellation at UTM `1e7` coordinates!) for vertex UVs, normals, and colors from `ResultProvenance`.
  - Opt-in `SplitAttributeSeams` pass that splits shared output vertices along UV/normal/material discontinuities into duplicate corner vertices (preserving exact geometric position, clean optional post-step so watertight geometry is never corrupted).
- `mesh_ops/SolidBooleanPipeline.cs`: forward `PreserveTriangleGroups` / `TrackFaceProvenance` cleanly (and preserve `TriangleGroups` boundaries in `Reducer` via `MeshConstraints` / group-boundary pinning when enabled).
- Tests: see "As built" for the real file names (planned: `ExactBooleanProvenanceTests.cs`).

## Non-goals

- Default behavior (`PreserveTriangleGroups = false`, `TrackFaceProvenance = false`) must be **bit-identical** to `master` with zero performance overhead.
- No multi-material interior partitions / non-manifold cellular complexes here (that is Phase 3 / Area 2B, [boolean-multimaterial-partition-spike-2b0.md](boolean-multimaterial-partition-spike-2b0.md)).
- No changes to exact predicates, error bounds, or upstream 1.0.324 API signatures.

## Interface

```csharp
// Additive on ExactMeshBoolean:
public struct TriangleProvenance
{
    public int MeshIndex;       // index into input meshes (-1 if none)
    public int SourceTriangle;  // triangle id in Inputs[MeshIndex] (-1 if none)
    public bool Reversed;       // true if piece orientation was flipped (e.g. Difference tool)
}

public bool PreserveTriangleGroups = false;
public bool TrackFaceProvenance = false;
public TriangleProvenance[] ResultProvenance { get; } // indexed by Result triangle id (null unless TrackFaceProvenance)
```
Plus `MeshAttributeTransfer.Transfer(DMesh3 result, TriangleProvenance[] provenance, IReadOnlyList<DMesh3> inputs, AttributeTransferOptions options)` supporting UV, vertex normal, vertex color, and `SplitAttributeSeams`.

## Look before you build

1. Library: `mesh_ops/ExactMeshBoolean.cs`, `mesh_ops/ExactMeshResultBuilder.cs`, `mesh_ops/ExactPlanarSimplify.cs`, `mesh_ops/ExactMeshArrangementRegions.cs`, `mesh_ops/MeshRoundingRepair.cs`, `mesh_ops/ExactMeshImprint.cs`.
2. Literature / prior art: Manifold `originalID` + per-vertex property channels (Apache-2.0, concept only); CGAL PMP face-index maps; [EXACT_BOOLEAN_NEXT_PHASE_2026-11.md](../research/EXACT_BOOLEAN_NEXT_PHASE_2026-11.md) §2.

## Steps (one PR, clean commits)

1. Carry `(meshIndex, sourceTriangle, reversed)` from `ExactMeshArrangement` pieces through `ExactMeshResultBuilder` into `Result` (exact 1-to-1 for every un-edited piece).
2. Add `(plane, group)` partitioning in `ExactPlanarSimplify` and group-boundary check in `ExactMeshArrangementRegions.flat_edge` (strictly gated on `PreserveTriangleGroups`).
3. Implement `rederive_sources` across `MeshRoundingRepair` edits (track unchanged triangles directly; re-derive only rounding-modified triangles by local plane/area overlap against pre-rounding triangles).
4. Implement `MeshAttributeTransfer` with local-frame barycentric coordinates (tested at UTM `1e7` and `2^-20..2^20` scales!) and `SplitAttributeSeams`.
5. Wire `PreserveTriangleGroups` into `SolidBooleanPipeline` (respecting group boundaries during optional `Reducer` simplification).
6. Add full test suite: exact provenance accuracy on boxes/spheres/cylinders/coplanar flush cuts/n-ary unions, UV/normal interpolation error `< 1e-12` on linear fields at UTM `1e7`, `SplitAttributeSeams` non-bleeding check, `Similarity.All()`, reuse (toggling flags between `Compute()` calls), serial == parallel determinism, and hand-mutant checks.

## Acceptance

- With both flags `false` (default): bit-identical result hashes and `< 1%` timing delta against `master`.
- With `PreserveTriangleGroups = true`: 100% of output triangles carry the exact input group of their supporting face; coplanar faces with *different* groups are never merged by `ExactPlanarSimplify` or `RegionClipping`.
- With `TrackFaceProvenance = true`: 100% of output triangles have valid `MeshIndex` and `SourceTriangle` (including after `MeshRoundingRepair` edits on 1-ulp / rotated stress cases), and every output triangle's vertices lie on its cited source triangle up to rounding drift.
- Linear UV / normal / color fields transfer to `< 1e-11` accuracy even at UTM `1e7` offsets. Invariance over `Similarity.All()`: the `2^k` scales give bit-identical results; the other similarities are checked within a stated tolerance (CLAUDE.md rule).
- Full local CI, `dotnet pack` API validation, and independent review green.

## Sources and licences

Conceptually aligned with Manifold `originalID` / property interpolation (Apache-2.0) and CGAL PMP face maps; pure clean implementation in `geometry3Sharp`.

## Budget and stop rule

1–2 M sessions. Stop and report if `PreserveTriangleGroups` causes >15% slowdown on flush multi-group meshes due to excessive region splitting in `RegionClipping`.
