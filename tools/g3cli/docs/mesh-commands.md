# g3cli Mesh Commands

Detailed reference for mesh repair, exact booleans, remeshing, simplification, offsetting, wrapping, quad remeshing, tetrahedralization, UV atlases, and format conversion. See [../README.md](../README.md) for argument rules, JSON envelopes, and exit codes.

---

## `repair`

Repairs a mesh into a closed solid using `MeshRobustRepair` (`--method robust`, default) or `MeshAutoRepair` (`--method auto`).

```bash
# Default robust repair (exact resolve, then solidify / alpha wrap only if needed)
g3cli repair scan.obj scan_fixed.stl
#   -> "used_exact_resolve": true, "used_solidify": false, "fallback_reason": "self-intersections", ...

g3cli repair scan.obj scan_fixed.stl --no-exact-resolve
g3cli repair scan.obj scan_fixed.stl --method auto --tolerance 1e-5
g3cli repair scan.obj scan_fixed.stl --check-lost-components --no-alpha-wrap
g3cli repair scan.obj scan_fixed.stl --rounding-max-displacement 1e-6
```

### Robust Repair Options (`--method robust` only)

- **Pipeline switches & limits:** `--exact-resolve-max-pairs`, `--exact-resolve-rounds` (`1..64`), `--safe-rounding`, `--alpha-wrap`, `--simplify-alpha-wrap`, `--alpha-wrap-quality-pass`, `--wrap-relative-alpha` / `--wrap-relative-offset` (`1..1e6`), `--wrap-target-triangles` / `--wrap-target-factor` / `--wrap-target-max-distance`, `--check-lost-components`, `--reject-topology-change`, `--passthrough-clean-parts`, `--separate-fraction` (`(0, 1)`), `--measure-result-iou`.
- **Exact-stage SafeRounding options:** Same 7 options as `boolean` (`--rounding-max-displacement`, `--rounding-ulp-factor`, `--rounding-absolute-tolerance`, `--rounding-max-pair-tests`, `--rounding-defect-scale`, `--rounding-max-growth`, `--strict-rounding`). A failing `--strict-rounding` rejects the exact stage (`exact_resolve_reason`) and continues to fallback stages; post-separation rounding uses the relative bound only.
- **Scale disparity:** If far-apart parts make the clean-check degenerate threshold engulf real triangles, `repair` fails with `operation_failed` (`result_code: "scale_disparity"`) and writes nothing.

- **`--self-intersections=false`** only skips the exact self-intersection count in the reported `input_mesh` / `mesh` metrics (`not_clean_reason` then reads "self-intersections not checked"); the repair itself always checks and resolves self-intersections (#1834). If the result is not clean (checked exactly, whatever the flag), `warnings` has "the repair result is not clean: <reason>".
- **Clean input:** a `robust` input that is clean as a whole (one or more parts) is returned as it is (`result_path: PassThrough`; `volume_iou` and `phase_milliseconds` are empty) unless `--tolerance` is set.

### Additive Result Fields (`repair`)

- `result_path`: winning stage (`PassThrough`, `Repair`, `ExactResolve`, `Solidify`, `AlphaWrap`).
- `result_code` / `exact_resolve_code`: structured codes (`scale_not_finite`, `scale_disparity`, `outside_range`, `lost_far_part`, `lost_far_open_part`, `lost_separate_part`, `wrap_too_coarse`, `nesting_ambiguous` (an outward inner shell taken as a cavity: the plain union of the shells differs from the result by more than the volume check allows), `thin_shell_wrap` (the alpha wrap is a thin shell around an open surface, refused), `solidify_too_coarse` (the solidify did not keep a part its grid does not resolve: a blob, a speck or a merge, refused), `wrap_part_not_kept` (the same check for the alpha wrap; its text is in `wrap_reason`), or `null`).
- `exact_resolve_rounding` and `separated_rounding`: SafeRounding counts for the two exact-stage rounding passes.
- `genus_before` / `genus_after`: warns when exact resolve alters component genus.
- `result_volume_iou` (with `--measure-result-iou`), `robust_options`, `exact_resolve_rounds_used`, `passed_through_triangles`, `used_alpha_wrap`, `alpha_wrap_simplified`, `wrap_reason`, `alpha_wrap_quality_improved`, `alpha_wrap_target` / `alpha_wrap_target_reached` / `alpha_wrap_target_limit`, `alpha_wrap_min_angle` / `alpha_wrap_max_angle` / `alpha_wrap_share_above_170`, `used_input`, `result_reason`, `phase_milliseconds`.

---

## `boolean` & `resolve`

- `boolean` (`ExactMeshBoolean`): exact binary or n-ary (`--more "c.stl;d.stl"`) `union`, `intersection`, `difference` (first minus others), `at_least --k K`, or `xor` (odd positive winding count; parts touch along crossing curves with duplicated vertices).
- `resolve` (`ExactMeshBoolean.Resolve`): removes self-intersections, nested shells, and duplicate faces in one mesh, automatically reorienting inconsistent components by area majority.

```bash
g3cli boolean part.stl tool.stl cut.3mf --op difference
g3cli boolean --a a.obj --b open.obj --output ab.glb --op union --allow-open
g3cli boolean a.stl b.stl all.stl --op union --more "c.stl;d.stl"
g3cli boolean a.stl b.stl two.stl --op at_least --k 2 --more c.stl
g3cli boolean a.stl b.stl odd.stl --op xor --more c.stl
g3cli boolean a.stl b.stl fast.stl --op union --no-safe-rounding
g3cli resolve assembly.off solid.ply --simplify-flat-regions false
g3cli resolve site_utm.stl solid.stl --strict-rounding
g3cli resolve site_utm.stl solid.stl --rounding-ulp-factor 0 --rounding-absolute-tolerance 1e-3
```

### Open Inputs (`--allow-open`)

An input that is not closed (in the winding number sense: every edge used equally often in both directions) fails with `operation_failed` and `OpenInput` in the message, which names the inputs by index. This is the default since 2026-11-23 (before, open inputs were accepted), as for `ExactMeshBoolean.AllowOpenMeshes`. `--allow-open` accepts them and classifies them by the generalized winding number above 1/2: a deep open shell still encloses, a flat open cutting surface usually cuts nothing and the first input comes back unchanged. `resolve` repairs one mesh and takes open inputs as before.

### Orientation & SafeRounding Options

- **Orientation (`boolean`):** Closed inputs with flipped faces fail with `inconsistent_orientation` unless `--orientation area_majority` is passed; `--orientation by_nesting` orients an embedded input that is closed modulo 2 by the parity of the crossings of one exact ray per component (the solid is what the surface encloses); `--count-inside-out` reports `boolean.inside_out_cells`.
- **SafeRounding (on by default):** `--no-safe-rounding` disables repair after rounding (`boolean.rounding: null`). Tuning options: `--rounding-max-displacement` (default `1e-5` of diagonal), `--rounding-ulp-factor` (default `256`, for large/UTM coordinates), `--rounding-absolute-tolerance`, `--rounding-max-pair-tests` (default `5M`), `--rounding-defect-scale` (`50000`), `--rounding-max-growth` (`4`), `--strict-rounding` (fails with `rounding_not_clean` rather than writing defects).

### Additive Result Fields (`boolean` / `resolve`)

- `boolean.status` (`success`, `open_input`, `invalid_input`, `rounding_not_clean`, `inconsistent_orientation`), `boolean.safe_rounding`, `boolean.rounding_clean`, `boolean.contacts`, `boolean.reoriented_triangles`, `boolean.counts` (`null` on early failure).
- `boolean.rounding`: `initial_intersections`, `remaining_intersections`, `initial_false_contacts`, `remaining_false_contacts`, `vertex_removals`, `max_drift`, `max_length`, `smallest_rejected_drift`, `remaining_defect_at` (`[x, y, z]` or `null`), `scale_disparity`, `scale_not_finite`, `evaluation_limit_reached`.
- On failure (`operation_failed`): `boolean_status`, `boolean_error`, and the `boolean` object.

### Volume Gradient (`--volume-gradient`)

`boolean ... --volume-gradient <out.csv|out.json>` also writes the gradient of the volume of the exact result (before
rounding) with respect to every input vertex (`BooleanVolumeGradient`, [guide](../../../docs/guides/booleans-and-imprint.md#volume-gradient-booleanvolumegradient)).
The option is off by default; without it the boolean runs as before. It turns on `ExactMeshBoolean.RetainClassification`,
which does not change the result. Every input must be closed.

```bash
g3cli boolean part.stl tool.stl cut.stl --op difference --volume-gradient grad.csv
g3cli boolean a.stl b.stl u.stl --op union --more c.stl --volume-gradient grad.json
```

- **`.csv`:** one row per input vertex, `mesh,vertex,x,y,z,gx,gy,gz,bx,by,bz`. `mesh` is the input index (0 for `a`, 1 for
  `b`, then `--more` in order). `vertex` is the 0-based id in the mesh as read (for STL, of the welded vertices: match by `x y z`), `x y z` its position, `g*` the entry
  dV/dx and `b*` its error bound per component (|exact - g| <= b). A vertex of no kept piece has the entry 0.
- **`.json`:** `{volume, volume_bound, contacts, vertices: [{mesh, vertex, position, gradient, bound}, ...]}`.
- **Result field `volume_gradient`:** `output`, `format`, `rows`, `volume`, `volume_bound`, `contacts`.
- **`contacts`:** the flush regions where faces of several inputs overlap in one plane, where the volume has a kink. Each
  has `meshes`, `sheets`, `area` and `alternatives`. The gradient is the branch the exact result realizes. Each
  alternative is a sparse change `[{mesh, vertex, value, bound}, ...]`: added to the gradient, it gives another branch.
- **Errors:** an open input (with `--allow-open`) fails with `operation_failed`, adds `volume_gradient_error` to the
  result, and writes neither file. Another extension fails with `unknown_format`, and a missing directory or a path that
  is a directory with `write_error`, all before the boolean runs. The gradient goes to a new temporary file next to it,
  moved into place after the mesh is written: if the mesh write or the move fails (`write_error`), neither file is left.
- **Smaller option than a new command:** it reuses the inputs, the operations (n-ary, `at_least`, `xor`), the orientation
  and the rounding options of `boolean` (and of its MCP tool, `volume_gradient`), and needs no second arrangement.

### Volumetric Moments & SE(3) Gradients (`--moments-gradient`, `--se3-pivot`)

`boolean ... --moments-gradient <out.json> [--se3-pivot "x,y,z"]` computes certified interval enclosures for volumetric moments ($V$, first moment $M_1$, center of mass, second moment $M_2$, central second moment, unit-density inertia tensor about center of mass), per-mesh $SE(3)$ rigid-body translation and rotation gradients about `se3_pivot` (default `0,0,0`), flush contact regions, and per-vertex gradients of $V$, $M_1$, and $M_2$ (`BooleanVolumeGradient` with `ComputeFirstMoment = true`, `ComputeSecondMoment = true`). Available on both CLI (`--moments-gradient`, `--se3-pivot`) and the MCP `boolean` tool (`moments_gradient`, `se3_pivot`).

```bash
g3cli boolean housing.stl cutout.stl out.stl --op difference --moments-gradient moments.json --se3-pivot "1,0.5,0.5"
```

- **`.json` file:** `{se3_pivot, volume, volume_bound, moment_origin, first_moment, first_moment_bound, center_of_mass, center_of_mass_bound, second_moment, second_moment_bound, central_second_moment, central_second_moment_bound, inertia_tensor, inertia_tensor_bound, se3_gradients: [{mesh, volume, first_moment, center_of_mass, second_moment, inertia_tensor}, ...], contacts, vertices: [{mesh, vertex, position, volume_gradient, volume_bound, first_moment_gradient, first_moment_bound, second_moment_gradient, second_moment_bound}, ...]}`.
- **Result field `moments_gradient`:** `output`, `format`, `rows`, `se3_pivot`, all scalar/vector/tensor values and certified bounds, `se3_gradients`, and `contacts`.
- **Zero-straddling volume (sliver):** if the certified volume interval straddles 0 without being exactly 0, the run still succeeds, but `center_of_mass`, `central_second_moment` and `inertia_tensor` are 0 with infinite bounds. JSON has no infinity, so `center_of_mass_bound`, `central_second_moment_bound` and `inertia_tensor_bound` (and the infinite bounds inside the `center_of_mass` and `inertia_tensor` entries of `se3_gradients`) are written as `null`, and the overflow check of the SE(3) pullbacks is skipped for the center of mass and the inertia tensor (it still runs for the volume, the first and the second moment).
- **Errors & atomicity:** non-`.json` extension (`unknown_format`), invalid `--se3-pivot` (`invalid_arguments`), missing directory or directory target (`write_error`) all fail before the boolean runs; open inputs or overflowing $SE(3)$ pullbacks fail with `operation_failed` (`moments_gradient_error`) and leave neither mesh nor JSON file behind. Pre-existing target files are backed up before replacement and restored if a write or move fails.

---

## `remesh`

Isotropic remeshing (`Remesher`, `MeshConstraintUtil`) preserving boundaries, creases, and sharp vertices.

```bash
g3cli remesh part.stl part_remeshed.obj --edge-length 0.5 --crease-angle 40 --deviation
g3cli remesh part.stl part_remeshed.obj --min-quality 0          # disable quality guard
g3cli remesh part.stl part_remeshed.obj --safe                   # min-quality 0.2 + PreventSelfIntersections
g3cli remesh part.stl part_remeshed.obj --sharp-vertex-angle 0   # disable sharp-vertex pinning
```

- `--min-quality` defaults to `0.2` in `g3cli` (set `0` to disable, e.g., for very thin walls below edge length). With it, collapses and valence flips that turn a triangle away from the surface around the edge are rejected (issue #1441: triangles facing into a smooth surface; measured on jittered spheres, not a guarantee). This changed the output of `remesh` with `--min-quality` above 0.
- `--sharp-vertex-angle` defaults to `75` degrees (`sharp_vertices_pinned` in output).
- `--safe` enables `Remesher.ApplySafePreset()` (`MinTriangleQuality = 0.2` + `PreventSelfIntersections`; reports `self_intersections_rejected`).
- Passes that would turn a closed component inside out are rolled back (`rejected_passes`); warns if target edge length exceeds `4×` estimated wall thickness.

---

## `simplify`

QEM edge-collapse simplification (`Reducer`, `PartitionedReducer`) targeting triangle count, ratio, quadric error, or edge length.

```bash
g3cli simplify scan.ply scan_small.ply --ratio 0.1 --deviation
g3cli simplify scan.ply scan_small.stl --triangles 5000
g3cli simplify big.ply big_small.ply --max-error 1e-6 --partitioned --threads 4
```

- `--partitioned` requires `--max-error` (squared distance) and reduces 8 fixed slabs in parallel deterministically across `--threads` (`used_partition: true`; falls back to serial with a warning below 20,000 triangles; does not preserve boundary shape).
- **Warnings (#1836):** the result is checked after the reduction: if it is not clean (exact check) although the input was, or it stays above a `--triangles` target, `warnings` says so (exit code unchanged, 0).

---

## `offset`

Signed distance offset (`--distance > 0` outward, `< 0` inward) of a closed mesh.

```bash
# Default method: sdf_mc (MeshSignedDistanceGrid + MarchingCubes)
g3cli offset part.stl part_offset.stl --distance 0.5 --cell-size 0.1
g3cli offset part.stl part_offset.stl --distance 0.5 --relative-cell-size 0.005 --root-mode linear_edges

# Certified dual-contouring offset (gs.MeshOffset)
g3cli offset part.stl part_offset.stl --distance 0.5 --method mesh_offset
```

- **`--method sdf_mc` (default):** `--cell-size` / `--relative-cell-size` (default `0.01` of diagonal), `--max-cells`, `--root-mode` (`single_lerp`, `lerp_steps`, `bisection`, `linear_edges`). `linear_edges` fails with `offset_status: "linear_edges_precondition"` without writing on precondition violations. Always reports `enclosure_claim: "none"`.
- **`--method mesh_offset`:** Dual-contours the exact distance field (default cell `|distance| / 4`, max `|distance| / 2`; `--max-cells` up to `2^28`; refuses `--root-mode`/`--root-steps`). Reports `enclosure_claim: "band"`, `band_deviation`, `band_certified`, `uncertified_triangles`, and exact `self_intersection_free`. `offset_status: "empty"` (`operation_failed`, nothing written) means that nothing is left (proven from the distances at the grid nodes). An inset that may have left a part thinner than about a cell between the nodes first refines the cell (twice, within `--max-cells` and a refinement budget of 4 million nodes); if the part is still not found the status is `not_resolved` (`operation_failed`) and the message gives a `cell_size` to try, and says so when `--max-cells` or the budget stopped the refinement (raise `--max-cells`) (#1597).

---

## `wrap`

Alpha wrap (`MeshAlphaWrap`) enclosing any mesh or soup in a closed, 2-manifold surface.

```bash
g3cli wrap scan.obj wrapped.stl                                          # library defaults (diag/20, diag/600)
g3cli wrap assembly.off wrapped.stl --relative-alpha 40 --relative-offset 1000
g3cli wrap scan.obj wrapped.stl --alpha 0.5 --offset 0.02 --max-steiner-points 500000
g3cli wrap part.stl snapped.stl --snap-to-input --pull-pinch-points
g3cli wrap dense.stl budgeted.stl --relative-alpha 100 --max-estimated-triangles 50000 --max-alpha-coarsening 2.0
```

- **Opt-in options (library defaults off / `0`):**
  - `--snap-to-input`: moves result vertices onto the nearest input triangles under exact validity checks, returning `snap_report` with vertex movement counts, refused-move counters, angle metrics, and a certified two-sided Hausdorff interval (`hausdorff_lower`, `hausdorff_upper`, `hausdorff_converged`). If `point_limit_reached` occurs, snapping does not run and an explicit warning is emitted.
  - `--pull-pinch-points`: resolves pinch points by pulling projected circumcenters back to separation depth (at most `2 * offset`).
  - `--max-estimated-triangles <n>` & `--max-alpha-coarsening <f>`: raw-size triangle budget coarsening `alpha` and `offset` together (`max_alpha_coarsening` is `0` or `>= 1`, requires `max_estimated_triangles > 0`).
  - `--timeout-ms <ms>`: cooperative cancellation limit wired to `MeshAlphaWrap.CancelF` (`0` = no extra limit; over MCP the server's `--timeout-ms` also applies, shorter wins); expiry returns `cancelled` (exit `5`) without writing `output`.
- `wrap_status: "point_limit_reached"` succeeds (`ok`) with a warning (valid wrap with less detail); other non-success statuses return `operation_failed` with `wrap_status`. Reports `used_alpha`, `used_offset`, `estimated_triangles`, `alpha_coarsening`, optional `snap_report`, counts, and phase timings.

---

## `passage_wrap`

Clearance-certified alpha wrap (`PassageWrap`, `PassagePin`) that automatically picks the coarsest `alpha` keeping every test pin (polyline axis and radius) open outside the wrap, optionally simplifies, and certifies every pin a posteriori.

```bash
g3cli passage_wrap part.stl wrapped.stl --pins '[{"axis":[[0,0,-2],[0,0,2]],"radius":0.4}]'
g3cli passage_wrap part.stl wrapped.stl --pins @pins.json --offset-ratio 30 --max-triangles 100000
```

- **`--pins` (required):** JSON array `[{"axis": [[x,y,z], ...], "radius": r}, ...]` or `@file.json` reading that JSON from a regular file (up to 4 MB, 1024 pins, 10k points/pin, 50k points total; finite coordinates in `[-1e100, 1e100]`, `radius > 0`; `@file.json` must not be the same path as `output`). Pins whose clearance cannot be certified above the CLI safety floor within the pre-check split budget are refused with `invalid_arguments`.
- **Options:** `--offset-ratio` (`alpha / offset`, `[3, 100000]`, default `30`), `--max-triangles` (`0` = none; fails with `budget_exceeded` without wrapping rather than coarsening past the pins), `--max-alpha-limit`, `--no-simplify`, `--fallback-factor` (`[0.5, 1)`, default `0.8`), `--max-fallback-steps` (`0..10`, default `3`), `--pull-pinch-points`, `--deviation`, `--self-intersections`, `--binary`, `--timeout-ms` (`0` = no extra limit; cooperative cancellation wired to the pre-check and `PassageWrap.CancelF`, returning `cancelled` with exit `5` and no output).
- **Outputs & failure handling:** Succeeds only when every pin passes the certified a posteriori check (`all_passed: true`), returning `passage_status`, `wrap_status`, `alpha`, `offset`, `bound_alpha`, `estimated_triangles`, `fallback_steps`, `simplified`, `bound_premises_held`, `first_attempt_failed_check`, `pin_results[]` (`input_clearance`, `clearance_low`, `clearance_high`, `axis_outside`, `passed`), `counts`, and mesh metrics. On `pin_blocked_by_input`, `budget_exceeded`, `wrap_failed`, `passage_not_kept`, or `invalid_input`, returns `operation_failed` with diagnostic fields and writes nothing to `output`.

---

## `quad`

Quad-dominant or opt-in pure-quad remeshing (`QuadRemesher`, `IntegrableFrames`, `PolyMeshIO`).

```bash
g3cli quad part.stl part.obj --edge-length 2.5
g3cli quad smooth.stl smooth_quads.obj --edge-length 2.5 --size-adaptation scale
g3cli quad part.stl part_pure.ply --edge-length 2.5 --pure-quads
```

- **Formats:** Output must be `.obj` or `.ply` (`--binary false` for ASCII PLY). Triangle-only formats fail with `unknown_format`.
- **`--edge-length`:** Defaults in CLI to `max(diagonal / 30, 2 * meanEdge)` (`used_edge_length`).
- **Opt-in field & sizing options (library defaults off / `0` / `30`):**
  - `--size-adaptation off|scale|scale_and_rotation`: runs `IntegrableFrames` for closed smooth shapes (applied only when curl drops by at least 20 %; can be combined with `--pure-quads`).
  - `--curvature-alignment <num>`: principal-curvature alignment weight (`>= 0`).
  - `--align-creases` / `--crease-angle <deg>`: align the cross field with crease edges above `crease_angle` (`0..180`).
  - `--corner-angle <deg>`: boundary corner threshold (`0..180`) for pinning boundary vertices as lattice corners.
- **`--pure-quads` (closed meshes only):** On fallback, writes the quad-dominant mesh with `pure_quads_fell_back: true`, a warning, and `pure_quad_status` naming the first failed check (open meshes give `flow_infeasible`).
- Reports `quad_status`, `size_adaptation` / `size_adaptation_applied` (`curl_before`, `curl_after`, `min_spacing`, `max_spacing`), `pure_quad_status`, `faces` (`total`, `quads`, `non_quads`, by sides), `irregular_vertices`, `closed`, `manifold`, `quad_quality` (`median`, `p95`, `p99`, `max` for corner deviation and aspect), and `timings_seconds` (including `size_adaptation`).

---

## `tetmesh`

Tetrahedral meshing (`MeshTetrahedralization`, `TetMeshMarkers`, `TetMeshWriter`).

```bash
g3cli tetmesh part.stl part.msh                              # Gmsh 4.1 (--format msh22 for Gmsh 2.2)
g3cli tetmesh part.stl part.mesh --relative-alpha 80 --deviation
```

- **Formats (writers only):** Medit `.mesh`, Gmsh `.msh`, legacy ASCII VTK `.vtk`.
- **Enclosed cavities (#2081):** An input with a closed inward shell inside an outward one (a hollow solid) returns `operation_failed` with `tet_status: "cavity_input"` (no `wrap_status`: the wrap did not run); the message names the cavity and its encloser. No file is written. `--fill-enclosed-cavities` meshes it as before, the cavity filled.
- **Options:** `--relative-alpha`, `--relative-offset`, `--min-dihedral` (default `10`), `--max-radius-edge` (default `2`), `--max-circumradius`, `--target-edge-length`, `--grading-factor`, `--max-steiner-points`, `--no-improve`, `--no-markers`, `--deviation`.
- **Markers & targets:** Boundary triangle refs store `marker + 1` (nearest input group ID or triangle ID) and tet refs store `region + 1` (`0` = unmarked). `targets` reports `min_dihedral_met` and `radius_edge_met` as measured facts; if a target is missed (`targets.met` false) `warnings` says how many tets and how bad (exit code unchanged).

---

## `uv` & `convert`

```bash
# UV atlas (OBJ, PLY, glTF/GLB, g3mesh preserve UVs)
g3cli uv part.stl part_uv.obj
g3cli uv part.stl part_uv.glb --method charts --max-area-distortion 0.1 --max-charts 64

# Format conversion (by file extension)
g3cli convert part.3mf part.glb
g3cli convert part.obj part.stl --binary=false
```

`uv` reports `atlas_status` (`distortion_limit_exceeded` if `--max-charts` was exhausted; layout remains overlap-free), and `achieved_padding`, the gap kept between the charts and to the border: when the packer finds no layout with `--padding` (many charts, or a padding near 0.25), it lowers the gap, `padding_lowered` is true and a warning says so.

---

## `solid_boolean` & `solid_boolean_diagnose`

Wraps `SolidBooleanPipeline` (`mesh_ops/SolidBooleanPipeline.cs`) with exact classification, `SafeRounding`, optional verification (`none`, `no_invented_surface`, `rounding_volume`, `exact_quantities`, `topology_preservation`, `input_intent_guard`, `standard`, or comma-separated combinations), optional `BatchUnion` (`off`, `auto`, `force_batched`), optional `SheetExtension` (`off`, `stated_sheets`, `also_auto_routed_tools`), optional reduction, and strongly-typed `remediations[]` on every refusal or actionable warning.

```bash
# Fast read-only O(V+T) pre-flight check (no boolean, no output file)
g3cli solid_boolean_diagnose a.obj b.obj --op difference
g3cli solid_boolean a.obj b.obj --op difference --diagnose-only

# Verified solid boolean with strict_agent policy
g3cli solid_boolean a.obj b.obj out.obj --op difference \
  --verification standard,input_intent_guard --policy strict_agent

# Cut with an open sheet and extend short rims up to 5% of diagonal
g3cli solid_boolean workpiece.obj sheet.obj cut.obj --op difference \
  --input-roles solid,sheet --sheet-extension stated_sheets
```

- **Default policies:** `--policy default` on CLI; `--policy strict_agent` by default over MCP (`g3cli mcp`). Under `strict_agent`, `solid_boolean` refuses before writing `output` with `code: "policy_refused"` (exit `1`, MCP `isError: true`) and structured `remediations[]` whenever `result_kind` is `empty_after_rounding` or `solid_not_clean`, `thin_components_kept > 0`, or `inputs_with_winding_outside_zero_one` is non-empty. Two other result kinds are accepted on purpose: exact empty results (`empty_exact`, eg disjoint inputs of an intersection: the right answer) and `solid_with_contacts` (the exact result, valid, whose only defects are contacts where solids touch at points or along edges; `report.only_contacts` is `true`).
- **`diagnose_only`:** `solid_boolean --diagnose-only` runs `Diagnose()` like `solid_boolean_diagnose`; it refuses `output` and `policy` with `invalid_arguments` (it writes no file and applies no policy). The verification and reduction parameters are not used by `Diagnose()`.
- **`input_roles`:** a list in input order (`a`, `b`, then `more`), separated by `,` or `;`; every entry is `solid` or `sheet` (an empty entry such as `solid,,sheet` is `invalid_arguments`). Only trailing entries can be omitted: inputs after the last entry stay unstated, and a Difference auto-routes an open unstated tool (tried as a sheet first).
- **Typed `remediations[]`:** Each entry carries `action_id`, `risk` (`geometry_preserving`, `bounded_geometry_change`, `intent_dependent`, `inspect_only`), `requires_intent_confirmation`, `target_input`, `parameter_delta` (the new values of `solid_boolean` CLI/MCP parameters, typed; only keys of the `solid_boolean` input schema), `assumption`, `metrics`, and optional 3D `witness_point`. A library key without a CLI parameter (none today) goes to `unmapped_parameter_delta` instead. The values are full values for the call that was made: `automatic_steps` OR-s the new flags into the call's flags, `max_pieces` doubles the call's budget, and `input_roles` keeps the call's stated roles.
- **`input_roles` deltas are not 1-to-1 with 3+ inputs:** `input_roles` has no "unstated" entry, so a delta that states the role of input `k` must state every input before `k`; positions the call left unstated are filled with `solid` (what an unstated closed input is). An open tool that a Difference auto-routed at such a position would then be refused as open: restate it as `sheet` before applying the delta.
- **Timeout:** `--timeout-ms <ms>` (`0` = no limit) wires a `CancellationTokenSource` to `SolidBooleanPipeline.Cancellation`, which the pipeline polls during the boolean and the reduction; expiry returns `code: "cancelled"` (exit `5`) without writing `output`. When the pipeline itself observed the cancellation, the payload carries `pipeline_status: "cancelled"` with the report (and, for `solid_boolean_diagnose`, `input_diagnostics`). Over MCP the server's `--timeout-ms` caps the call (the shorter limit wins).

---

## `sheet_extend` & `sheet_extend_diagnose`

Wraps `MeshSheetExtension` (`mesh_ops/MeshSheetExtension.cs`) to diagnose or extend the free rim of an open cutting sheet that stops just short of a closed workpiece's surface.

```bash
# Read-only rim diagnosis (runs[], max_depth_relative, u_relative_to_workpiece)
g3cli sheet_extend_diagnose sheet.obj workpiece.obj

# Build and verify extended sheet
g3cli sheet_extend sheet.obj workpiece.obj extended_sheet.obj --max-extension 0.05
```

- **Timeout:** `timeout_ms` is checked between steps only (after each file read, before and after the extension, before the write); it does not stop a running extension, because `MeshSheetExtension` takes no cancellation token.
- **Key outputs:** `extension_status`, `diagnosed`, `extended`, `max_depth_relative`, `u_relative_to_workpiece`, `witness_point`, `runs[]`, `report`, and `frame_limit_note`.
- **Known frame-dependence limit (`#1704`):** `MeshSheetExtension` measures `max_extension` against the sheet's bounding-box diagonal and subdivides outer strip edges in the input coordinate frame, so boundary cases near the depth limit or an exit-wall obstacle (`depth_above_limit`, `outer_edge_inside`, `inverted_quad`) can depend on orientation; no accepted cut is wrong. Refusals for those statuses include this note in `message` and `frame_limit_note`.

