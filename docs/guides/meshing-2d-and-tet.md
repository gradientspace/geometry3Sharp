# 2D Meshing, 2D Polygons (Clipper2) & 3D Tetrahedralization

This guide covers exact 2D Delaunay and quality meshing (`DelaunayMesh2`, `ConstrainedDelaunayMesh2`, `QualityMesh2`), 2D polygon booleans/offsets via the optional `geometry3Sharp.Clipper2` add-on (`Clipper2Polygons`), loop nesting (`PlanarComplex`), 2D convex hulls (`ConvexHull2`), and 3D tetrahedral meshing (`MeshTetrahedralization`).

---

## 2D Delaunay & Constrained Delaunay Triangulation

- **Namespace & classes:** `g3.DelaunayMesh2`, `g3.ConstrainedDelaunayMesh2`, `g3.TriangulationMesh2`, `g3.ConstrainedMesh2`
- **Example:** [Meshing2DExample.cs](../examples/Meshing2DExample.cs)
- **Input / mutability:** Read-only points, segments, rings, holes, and regions; produces a `TriangulationMesh2` / `ConstrainedMesh2` (and `ConstrainedMesh2.ToDMesh3()` for a 2.5D `DMesh3`).
- **Guarantees & limits:** Uses exact orientation and in-circle predicates (`ExactPredicates`), producing a valid triangulation on the output `double` coordinates. Coordinates up to `1e70` are supported. Crossing segments are split (noding); intersection points are rounded to nearest `double` (so pieces can sit a few ULPs off the exact line), vertices within `2^-41 * max(|coord|, extent)` of a segment are snapped onto it (unless splitting the segment there would not shorten it), and `ConstrainedDelaunayMesh2` merges input points within that tolerance of each other into one vertex (`ConstrainedMesh2.InputToVertex` maps the others to it); `DelaunayMesh2` merges only exact duplicates. `ConstrainedDelaunayMesh2.TryGetInteriorPoint` finds a double-precision point certified strictly inside an arbitrary closed ring (under exact even-odd parity); every `true` result is strictly inside, and it returns `false` when no interior exists or when only isolated sub-ULP diagonal lattice points exist off the probed scanlines.
- **Further reading:** [MESHING2D_PLAN.md](../design/MESHING2D_PLAN.md)

---

## 2D Quality Meshing (`QualityMesh2`)

- **Namespace & classes:** `g3.QualityMesh2`, `g3.ConstrainedMesh2Input`, `g3.Mesh2Region`
- **Input / mutability:** Produces a refined `ConstrainedMesh2` from points, segments, rings, holes, and labeled regions.
- **Guarantees & limits:** Performs Ruppert / Shewchuk Delaunay refinement to meet a minimum angle, global or per-region maximum area, and optional sizing function, with off-centers (Üngör 2004) for poor-angle triangles and locked-segment / locked-ring support (`Mesh2Segment.Locked`, `Mesh2Ring.Locked`). Near locked constraints, interior triangles continue to meet angle and area bounds via bounded fallback placement; triangles resting on a locked edge of length `L` with an angle bound `θ` keep at most the angle-consistent area floor `(L^2 / 4) * tan(θ)` (zero floor when `MinAngle = 0`), and triangles whose circumcenter lies behind a locked edge are exempt from the angle bound.
  - **Constrained vs. Conforming:** Default `Conforming = false` produces a constrained Delaunay mesh (for `MinAngle <= 25.65°`, segments are encroached only inside their diametral lens; above that, their diametral circle). `Conforming = true` makes every triangle Delaunay across constraint segments as well, except across locked segments (they are never split).
  - **Maximum angle (`MaxAngle`, spec Q3):** `double? MaxAngle`, valid in (60, 180] (180 is a no-op; anything else throws `ArgumentException`), null by default. Combined with `MinAngle`, `MaxArea` and `SizeFunction`; it also starts refinement on its own and applies in `Refine`. **Best effort:** the minimum-angle termination proofs do not cover splitting for the maximum angle, so a run is bounded by `SteinerLimit` and the work cap, and below 90° (all angles acute) there is no guarantee at all. With `MaxAngle` near 90° and small input angles (about 3°) the run goes on to the Steiner limit and ends with `SteinerLimitReached = true`; that fits "best effort". A triangle bad only by its largest angle is split at a point on the Voronoi edges near it whose whole cavity meets both bounds (after Erten and Üngör, ISVD 2009), else at its circumcentre. Refinement for the maximum angle starts once refinement for the other bounds has drained its queues (on the snap grid that phase's retries of refused points then run inside the second one), and the free Steiner vertices are first relocated to lower their stars' largest angles (input points and points on segments never move; not on the snap grid, not after the Steiner limit stopped the first phase, not in stars of more than 32 triangles): on graded inputs 100° costs about 1.4× the triangles of no maximum angle (6.6× with circumcentres alone), 95° finishes (before: the Steiner limit on half the runs), and 90° finishes for `MinAngle` up to 20°; with `MinAngle` 30° or more and `MaxAngle` 90° the run usually stops at the Steiner limit (Q3_MAX_ANGLE.md 4.1). **`BadTriangles` changes when `MaxAngle` is set:** it then lists the union of the triangles below `MinAngle` and those above `MaxAngle`, so every triangle that still violates either bound is in it. On a locked edge of length `L` the area floor becomes the joint one of both bounds (`docs/design/Q3_MAX_ANGLE.md`, section 3). The predicate is exact (floating-point filter with a proved bound, `BigInteger` fallback). Details and proofs: [Q3_MAX_ANGLE.md](../design/Q3_MAX_ANGLE.md).
  - **Small input angles & Steiner limits:** Small angles forced by input constraints remain and are counted in `BadTriangles`. Reaching the Steiner-point budget returns a valid mesh with `SteinerLimitReached = true` (quality bounds not guaranteed).
  - **Grid snapping:** With a snap tolerance (`SnapTolerance`), every vertex—including Steiner points added during refinement—lies on the snap grid (preserving exact `2^k` scale invariance). Setting `OutputDecimalPlaces` (`0..15`, spec O12) snaps onto the exact decimal grid `10^-d` with centres `k / 10^d` (bit-identical to `Math.Round(x, d)` so post-export decimal rounding changes no coordinate and flips no triangle; inherits the `|coord| * 10^d < 2^40` index limit and rejects a conflicting non-zero `SnapTolerance`).
  - **Refining an existing mesh (`QualityMesh2.Refine`):** Accepts an existing `TriangulationMesh2` or `ConstrainedMesh2` with optional per-triangle maximum areas (`triangleMaxAreas`), preserving domain boundaries, holes, islands, region labels, subsegment markers, locks, heights, input vertex mapping, and original constraint endpoints (zero drift across chained refinements) without mutating the input mesh.
  - **Steiner post-processing (opt-in):** `ReduceSteiner = true` removes redundant free interior Steiner points when the exact Delaunay retriangulation of their star still satisfies all active angle, area, and Delaunay constraints (disabled when `SizeFunction` is set). `SmoothingPasses > 0` relocates free interior Steiner points in deterministic order using offset coordinates (safe at `2^20` and UTM offsets), accepting only moves that strictly improve the star's minimum angle while preserving orientation, Delaunay/conforming invariants, area/size bounds, and the snap grid. Measured on the grading cases (2026-11-30, [MESHING2D_GRADED_SEEDING.md](../design/MESHING2D_GRADED_SEEDING.md)): `ReduceSteiner` gives 0.86x the triangles on f-11/a, 0.76x on f-11/b and 0.99x on f-40 at 33.75° (1.71x, 1.34x and 1.40x the reference mesher instead of 1.99x, 1.77x and 1.42x), at several times the mesher time on those small cases; use it when fewer triangles matter more than time.
  - **Coarsening (`CoarseningRounds`, opt-in, default `0`):** after refinement, at most that many rounds of: the `ReduceSteiner` removal; the (2,1) move, which replaces two adjacent free Steiner points by one point of their cavity when the fan from it meets every bound (Delaunay sifting, Abdelkader, Mitchell and Ebeida 2014; not on the snap grid); and one optimal-Delaunay-triangulation smoothing pass (Chen and Xu 2004). Stops when a round neither removes nor moves a vertex, or after two idle rounds in a row: the rounds stop on small relative progress (a round is idle when it removes fewer than one in a thousand of the live Steiner vertices, at least one; below 1000 Steiner vertices that is a round without a removal); a (2,1) move whose made fan differs from the checked one stops the coarsening with a diagnostic (never seen in the tests), and a size function, per-triangle areas or a reached Steiner limit skip it with a diagnostic. Every step keeps every bound refinement met (angle, maximum angle, area, Delaunay, the snap grid) and is deterministic and scale-free. On inputs that grade over many octaves, 100 rounds give 121 / 261 / 367 triangles on f-11/a at 20 / 30 / 33° (215 / 697 / 1673 without; the reference mesher has 108 at 20°), 195 on f-11/b and 146 on f-40 at 33.75° (reference 205 and 130), at 1 to 4 times the mesher time on these small inputs. The cost grows about linearly with the mesh: on the unit square refined by area, 100 rounds take 0.45 / 0.63 / 2.6 s at 0° and 0.15 / 0.77 / 5.2 s at 30° for about 2.4k / 10k / 43k triangles (mesher alone 0.06 to 0.25 s), and for 200k at 20 / 30 / 33° about 8 to 10 s (before the idle rule of #1990: 37 / 39 / 71 s, for 0.20 / 0.22 / 0.27 % fewer triangles); each round still visits every vertex, so much larger meshes cost proportionally more. Herne and the corpus are not measured yet ([MESHING2D_GRADED_SEEDING.md](../design/MESHING2D_GRADED_SEEDING.md), route (c)).
  - **Thin-wedge collapse (`WedgeTolerance`, opt-in, default `0`):** Available on both `ConstrainedDelaunayMesh2` and `QualityMesh2` (typical production value: `3 * SnapTolerance`). Non-locked segments leaving a host segment at `< 10°` with their far end within `WedgeTolerance` are collapsed into the host—projecting free drifting-polyline vertices onto the host or rerouting corner walls via a perpendicular foot while keeping corner vertices present. Short features at `>= 10°` and segments beyond `WedgeTolerance` are untouched, and host segments never move. A projected vertex lies on its host within rounding (a few ulp of the coordinates), not exactly; a move or a corner reroute that would make an edge meet a constraint it did not meet before is not made, and a host replaced by a corner reroute is no host of a later edge.
  - **2.5D export (`ConstrainedMesh2.ToDMesh3()`):** Copies vertex and triangle IDs, writes the vertex heights into `z` (or `0` without heights), and writes region labels as triangle groups.
- **Profile to solid:** [ProfileToSolidExample.cs](../examples/ProfileToSolidExample.cs) meshes a profile with a hole, extrudes it to a closed solid (`MeshExtrudeMesh`), cuts it with a box and joins one to it (`ExactMeshBoolean`), and improves the result with `RemeshQualityPass`; each 3D step's result is a clean solid.
- **CLI:** `g3cli mesh2d` (JSON, or Triangle `.poly` / `.node` input; an output name ending in `.node`, `.ele` or `.poly` writes all three Triangle files; see [g3cli README](../../tools/g3cli/README.md)).
- **Example:** [Meshing2DExample.cs](../examples/Meshing2DExample.cs)

---

## 2D Polygon Booleans & Offsets (`geometry3Sharp.Clipper2`)

- **Namespace & classes:** `g3.Clipper2.Clipper2Polygons`, `ClipperFrame`, `Clipper2Options`, `Clipper2Result` (optional package `addons/geometry3Sharp.Clipper2`, vendoring Clipper2 2.0.0 under Boost-1.0; core library stays dependency-free)
- **Input / mutability:** Read-only `GeneralPolygon2d`, `Polygon2d`, or `PolyLine2d` inputs; returns `Clipper2Result` with `Polygons` (CCW outer rings, CW holes, separate islands) or `PolyLines`.
- **Guarantees & limits:** Single-threaded and deterministic; never throws on bad input (`Status`: `Success`, `InvalidInput`, `InvalidParameter`, `Failed`). Each call maps inputs onto an auto-fitted integer grid (`ClipperFrame`, centered at bounds center, power-of-two scale with `PrecisionBits = 40`, about `1e-12 * extent` resolution—under 10 nm on a 10 km UTM footprint). Power-of-two input scaling produces bit-identical scaled results; features smaller than one grid spacing vanish. Pass `Clipper2Options.Frame` for a fixed grid (e.g., `Scale = 1000` for mm on meter coordinates).
- **Example:** [Clipper2Example.cs](../examples/Clipper2/Clipper2Example.cs)
- **Further reading:** [addons/geometry3Sharp.Clipper2/README.md](../../addons/geometry3Sharp.Clipper2/README.md)

```csharp
using g3;
using g3.Clipper2;

Clipper2Result merged = Clipper2Polygons.Union(footprints);
Clipper2Result zone = Clipper2Polygons.Offset(merged.Polygons, 3.0,
    new Clipper2Options { JoinType = JoinType.Miter, MiterLimit = 2 });
Clipper2Result free = Clipper2Polygons.Difference(new[] { parcel }, zone.Polygons);
if (!free.Ok)
    Console.WriteLine($"{free.Status}: {free.Error}");
```

### Supported Operations

| Method | Input & behavior | Output field |
|---|---|---|
| `Union`, `Intersection`, `Difference`, `Xor`, `Boolean` | Sets of `GeneralPolygon2d` (outer minus holes per polygon, then combined via `FillRule`: `NonZero` default or `EvenOdd`) | `Polygons` |
| `BooleanPaths` | Raw `Polygon2d` rings with orientation preserved (self-intersecting rings, fill rules) | `Polygons` |
| `ClipPolyLines` | Open `PolyLine2d`s clipped against polygons (`Intersection` = inside, `Difference` = outside) | `PolyLines` |
| `Offset` | Polygon inflation (`delta > 0`) / deflation (`delta < 0`); `JoinType` (`Round`, `Miter`, `Square`, `Bevel`), `ArcTolerance` | `Polygons` |
| `OffsetPolyLines` | Band around open/closed polylines (`delta >= 0`); `EndType` (`Round`, `Butt`, `Square`, `Joined`) | `Polygons` |
| `MinkowskiSum`, `MinkowskiDifference` | Pattern polygon around `(0, 0)` swept along a closed polygon or open path | `Polygons` |
| `Simplify`, `SimplifyPolyLines` | Removes vertices within `epsilon` of their neighbor chord; polygons are re-unioned | `Polygons` / `PolyLines` |

---

## Loop Nesting & 2D Convex Hull (Core Library)

- **Solid regions from arbitrary loops (`g3.PlanarComplex.FindSolidRegions`):** Groups outer rings and nested holes purely by containment regardless of input winding. Note that default simplification tolerance is `0.1` (absolute); set it smaller or `0` for closely spaced loops.
- **2D convex hull (`g3.ConvexHull2`):** Supports `QueryNumberType.QT_DOUBLE` (floating-point predicates) and `QT_INT64` (2^20 rounded grid), passed to the constructor (there is no default). `QT_RATIONAL`, `QT_INTEGER` and `QT_FILTERED` are not implemented: the constructor throws `NotImplementedException` for them (on a two-dimensional point set). Coordinates are scaled by an exact power of two internally so small extents behave consistently.

---

## 3D Tetrahedral Meshing (`MeshTetrahedralization`)

- **Namespace & classes:** `gs.MeshTetrahedralization`, `gs.TetMeshMarkers`, `gs.TetMeshWriter`
- **Input / mutability:** Takes any triangle mesh (including soups, open or self-intersecting meshes); builds a valid volumetric tetrahedral mesh via alpha wrap, 3D Delaunay refinement, flips, and smoothing.
- **Guarantees & limits:** The result is a valid tetrahedral mesh; `TetMeshQuality.NotValidReason` checks it exactly (null when every tet is exactly positively oriented, every facet is matched or on the boundary, and the boundary is a closed 2-manifold). Reports target compliance (a measurement of the output, not a promise) (`Targets`) against `SliverDihedralDegrees` (default `10°`) and `MaxRadiusEdgeRatio` (default `2.0`). Boundary triangles receive a marker (nearest input triangle's group ID if present, else triangle ID) and tets receive a connected-component region ID.
- **Example:** [TetMeshExample.cs](../examples/TetMeshExample.cs)
- **Further reading:** [TET_MESHING.md](../design/TET_MESHING.md), [TetMeshBenchmark README](../../benchmarks/TetMeshBenchmark/README.md)

### Limit: radius-edge next to the fixed boundary

The boundary is the alpha wrap's surface, and the refinement never splits a boundary triangle. Delaunay refinement reaches its radius-edge bound only if it may split boundary triangles that a bad tet encroaches (Shewchuk 1998; TetGen with a preserved boundary, `-Y`, makes no promise either). So `MaxRadiusEdgeRatio` (default `2`) is **not reached next to the boundary** in general: tets there whose circumcentre lies beyond the surface stay (`Counts["unrefined_bad_tets"]`, `Targets.TetsAboveRadiusEdge`, `Targets.RadiusEdgeMet`; all within half an alpha of the surface). Measured with the defaults: 0 on a sphere, 24-65 of 3.5k-11k tets on a torus, a box with a hole and a twisted bar. The smallest dihedral angle is not affected (stage 2 works on it; it has no radius-edge objective).

It gets much worse when the interior size (`TargetEdgeLength`, `SizeFunction`) is finer than the wrap's surface spacing: the interior tets shrink, the boundary triangles do not (sphere at `h` = diagonal / 40: 419 of 76k tets; at / 60: 3729 of 255k). Remedies: a finer wrap (`RelativeAlpha`), or the opt-in `BoundaryFollowsSize` below. Details and measurements: [TET_RADIUS_EDGE_AT_SURFACE_2026-11.md](../research/TET_RADIUS_EDGE_AT_SURFACE_2026-11.md).

### Opt-In Controls

- **Interior size control:** `TargetEdgeLength`, `SizeFunction`, and `GradingFactor` refine interior tets independently of the boundary wrap spacing (`RelativeAlpha`); sizes below `alpha / 4` are clamped (`Counts["size_clamped_tets"]`).
- **Boundary follows the size (`BoundaryFollowsSize`, off by default):** With `TargetEdgeLength` or `SizeFunction`, the wrap is made once more with a local alpha of `0.6 * h` at the input surface (graded, between `max(alpha / 4, 3 * offset)` and `alpha`; with the wrap's surface angle refinement, and the half-gradation retry of `Compute()` if the dihedral target is missed), so the fixed boundary is not coarser than the interior next to it. Removes most tets above the radius-edge bound at the boundary (sphere at `h` = diagonal / 40: 419 to 2; four shapes at / 60: 13193 to 113), at 1.1-2.2x the time and 1.03-1.14x the tets. Sizes below about `max(alpha / 4, 3 * offset) / 0.6` are not followed; `Counts["boundary_size_fine_samples"]`, `Counts["boundary_size_wrap_failed"]`.
- **Surface fidelity (`MaxSurfaceDeviation`, `LocalAlphaPasses`):** Locally refines wrap `Alpha` down to `alpha / 4` (graded with slope `0.25`) where the wrap deviates from the input by more than `MaxSurfaceDeviation` (raised to at least `2 * offset`), capturing concave detail and narrow gaps with roughly half the tets of a uniform finer alpha. Requires triangle inputs; `LocalAlphaPasses` accepts `1..3` (default `1`; any other value is taken as `1`).
- **Improvement work cap (`MaxImproveVisitsPerVertex`):** Caps bad-tet improvement visits per stage-1 vertex deterministically (counted, not timed) to bound worst-case runtime (`Counts["improve_work_cap_reached"]`).
- **Stall stop (`StallStopPasses`, off by default):** Ends the improvement passes when that many passes in a row neither remove 1 % of the tets below `SliverDihedralDegrees` nor raise the worst angle by 0.1 degrees (counted, not timed). Only floors above the default `10` need it. On a thin plate (10 x 10 x 0.1, floor 30), `10` takes the improver from 130 s to 48 s, with the same worst angle and 6 % more tets below the floor; `20` takes 55 s with 5 % more. Small inputs barely gain, and they can lose a little of the worst angle (0.01 degrees on a box). On Thingi10K meshes at floor 20-30, `10` leaves 1-36 % more tets below the floor. So it stays opt-in: use it for slow plate-like inputs where time matters more than the last slivers. Details: [TET_MESHING.md](../design/TET_MESHING.md) 17.17.
- **Export formats (`TetMeshWriter`):** Writes Medit `.mesh`, Gmsh `.msh` (4.1 or 2.2), and legacy ASCII VTK `.vtk` (writers only; no readers). Refs store `marker + 1` and `region + 1` (`0` = unmarked).
