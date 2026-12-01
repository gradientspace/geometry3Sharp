# MeshRepairBenchmark

Measures how well `gs.MeshAutoRepair` repairs real-world broken meshes, and what it breaks on the way.
The data comes from [Thingi10K](https://huggingface.co/datasets/Thingi10K/Thingi10K).

## Usage
```
python3 fetch_data.py            # ~1.5 GB: 400 meshes <= 100k faces + 30 meshes 100k..1M faces (--no-large skips those)
./run_all.sh default             # MeshAutoRepair
./run_all.sh cleanup             # MeshAutoRepair with PostRepairCleanup = true
./run_all.sh instr               # instrumented pipeline copy, quality after every step
./run_all.sh robust              # MeshRobustRepair: cleanup, solidify fallback, volume check
BENCH_P=2 ./run_all.sh hybrid    # BENCH_P: meshes in parallel
python3 fetch_data.py --holdout  # disjoint second selection in data/holdout/ (see "Holdout selection")
BENCH_DATA=holdout ./run_all.sh robust              # runs on data/holdout/, writes results/holdout/
python3 analyze_fidelity.py results/robust.jsonl    # repaired = clean + no self-intersections + faithful
python3 analyze.py results/default.jsonl            # status per category, exceptions, triangle loss
python3 analyze_quality.py results/cleanup.jsonl    # quality before/after
python3 analyze_stages.py results/instr.jsonl       # which pipeline step introduces which defect
./run_all.sh steps               # library MeshAutoRepair (OnStage): fidelity and winding closedness after every step
python3 analyze_steps.py results/steps.jsonl 0.01 0.99 123354.stl   # which step crosses the bounds (+ steps of a mesh)
./run_all.sh analysis; ./run_all.sh analysis std meters; ./run_all.sh analysis std geo   # analysis building blocks
python3 analyze_analysis.py results/analysis.jsonl results/analysis_std_meters.jsonl results/analysis_std_geo.jsonl
./run_all.sh wrap                # MeshAlphaWrap (BENCH_WRAP_ALPHA / BENCH_WRAP_OFFSET: diagonal / alpha, / offset)
CGAL_WRAP=/path/to/cgal_wrap ./run_all.sh cgalwrap   # CGAL's alpha wrap, same parameters (see below)
python3 analyze_wrap.py results/wrap.jsonl results/cgalwrap.jsonl   # guarantees, fidelity, time; paired
```

`run_all.sh <mode> [loader] [transform] [tolerance factor]` takes these options:
- **loader:** `std` (StandardMeshReader, STL welding), `soup` (no welding) or `manual` (own exact weld + `AppendTriangle`)
- **transform:** `meters` (scale ×0.001) or `geo` (translate by 500000, 5000000, 0)
- **tolerance factor:** `rel` (default): the library default, `MeshAutoRepair` tolerances relative to the size of
  the mesh; a number: absolute tolerances, the 1.0.324 defaults (`RepairTolerance` 1e-6, `MinEdgeLengthTol` 1e-4)
  times the factor (`1` reproduces the earlier absolute runs)

Each mesh runs in its own process with a timeout (120 s, large meshes 900 s), so hangs and crashes are recorded too.

The "repaired" criterion is defined once in `criteria.py` and used by `analyze_fidelity.py`, `analyze_paths.py` and
`analyze_wrap.py`: results whose exact self-intersections were not computed (more than 300k triangles) and results
without an IoU do not count as repaired. Meshes without a result (exception, timeout) stay in the denominators of
`analyze_quality.py` and `compare_modes.py`. `python3 test_analysis.py` checks the scripts on synthetic rows.
Tables below that were made before this (large meshes "repaired", "7/29"-style counts) may differ by these meshes.

The data selection is fixed (seeded) in `fetch_data.py`:
- 6 defect categories × 60 broken meshes: not closed, not edge-manifold, not vertex-manifold,
  degenerate faces, duplicated faces, not PWN
- 40 clean controls
- 30 large broken meshes

Thingi10K models have individual licenses, see `data/input_summary.csv`.

## Quality metrics
Each metric is counted before and after the repair:

| Metric | Definition |
|---|---|
| boundary edges | open edges |
| bowtie vertices | non-manifold vertices |
| inconsistent orientation | interior edges whose two triangles traverse it in the same direction |
| duplicate triangles | same vertex set |
| degenerate triangles | area < 1e-12 · diag² |
| sliver triangles | aspect ratio > 1000 |
| folds | dihedral angle > 175° |
| self-intersections | triangle pairs without a shared vertex; coplanar overlaps are not detected |
| exact self-intersections (`selfint_exact`) | `MeshRepairMetrics.SelfIntersections`: exact predicates, also pairs sharing a vertex or an edge and coplanar overlaps |
| inside-out components | closed, negative volume, not a cavity of another component |
| Hausdorff (`hd_fwd/back_lo/hi_rel`) | certified bounds (`MeshHausdorffDistance`) in both directions, relative to the diagonal |
| volume IoU (`iou`, `iou_missing`, `iou_extra`) | `MeshRepairMetrics.VolumeIoU`: 100k samples, inside = winding number > 0.5; reference is the input oriented like the solidify fallback (inside-out parts flipped) |

`analyze_fidelity.py` counts a mesh as **repaired** if it is topologically clean¹, has no exact
self-intersections, its Hausdorff upper bound is below 1 % of the diagonal in both directions and the IoU
is above 0.99. Thingi10K has no reference repairs, so the input itself (its winding number solid) is the
reference.

## Volume check: sample cells for closed meshes (`robust`, 2026-11-02)

`MeshRepairMetrics.VolumeIoUAtLeast` samples only the octree cells at the surfaces when the input and the result are
winding-closed, and counts the cells inside with their exact volume
([design/VOLUME_CHECK_SAMPLING.md](../../docs/design/VOLUME_CHECK_SAMPLING.md) section 4). A/B in one build (branch
`claude/iou-sample-region`, 63f4c2e; the later commits change tests and docs only): `BENCH_IOU_CELLS=1` and `=0` (the old region) run one after the other on each mesh,
`BENCH_REPAIR=robust BENCH_FIDELITY=0 TIMEOUT=300`, 2 meshes in parallel on 4 cores, nothing else running (the first 50
meshes were re-run because a test build had overlapped them). The statistics come from the new `robust_volume_checks`
field.

| 400 set | region (before) | cells |
|---|---|---|
| repaired (`analyze_fidelity.py` criterion) | 273 | **273**, no mesh flips |
| repair path (kept / exact / solidify / wrap, exact reason) | | the same on every mesh |
| volume checks / with cells | 445 / 0 | 445 / 195 (189 meshes); 117 more built cells that sampled more volume than the region and fell back to it |
| volume phases (`volume` + `exact.volume`) | 320.6 s | **295.7 s (−7.8 %)** |
| the 195 checks with cells (build + sampling) | 98.5 s | **67.9 s (−31 %)** |
| samples, all checks | 8.23 M | 6.49 M |
| samples in the union, the 195 checks | 17.0 % | 38.0 % |
| median interval width of the IoU at the stop, the 195 checks | 0.0073 | 0.0066 |
| repair time, all meshes | 1777.2 s | 1777.2 s |
| largest change of `robust_repair_iou` | | 0.0028 |

- The noise check: the 250 checks without cells do the same work in both runs; their sampling took 153.3 s and 153.2 s.
- At a fixed sample count the estimate is about 3x more accurate (RMS error 5.4e-4 against 1.5e-3, 20000 samples near the
  threshold, `VolumeIoUSamplingTests`). Most checks stop after the first round of 3125 samples, though, so the gain in
  time is smaller than the gain in variance. The volume phases also hold the setup of the inside tests (the oriented
  copy and the trees), which the cells do not change.
- The whole repair is not measurably faster: 25 s of 1777 s is below the run-to-run noise of the other phases.
- Child budget 4096, chosen on the 25 meshes of the 60-mesh subset (`random.seed(7)`) that use the cells: check time
  16.4 s (region), 11.3 s (16384), 8.7 s (4096) and 8.9 s (8192), the last three before the exact classification. The
  exact classification costs about 50 ms per check.
- Open levers: the 117 checks whose cells were rejected (multi-component inputs: the root box is much larger than the
  components' boxes; one octree per component box would fit them), and the first round of 3125 samples.

Commands: `python3 fetch_data.py --no-large`, then for each mesh `BENCH_IOU_CELLS=1|0 BENCH_REPAIR=robust BENCH_FIDELITY=0
TIMEOUT=300 ./run.sh <mesh>`; the comparison script summed `robust_phases`, `robust_volume_checks` and `criteria.repaired`.

## Re-measured after the boolean performance work (`robust`, 2026-10-28)
Master `e90a034` (after #181 and #183), default options, `BENCH_P=2` on 4 cores and nothing else running, `TIMEOUT=300`
(large set 900), `analyze_fidelity.py` and the `robust_phases` of each run:

| | 400 set | large set (30) |
|---|---|---|
| **repaired** | **274** (before: 270) | 13 (before: 13) |
| path: repair kept / exact resolve / solidify / alpha wrap | 173 / 176 / 34 / 17 | 6 / 18 / 3 / 3 |
| time per path, sum (share) | 248 s / 974 s / 327 s / 1221 s (9 / 35 / 12 / 44 %) | 64 s / 581 s / 360 s / 171 s |
| median / max repair time | 2.8 s / 208 s | 27 s / 147 s |
| timeouts | 0 at 300 s; at the earlier 120 s: 3 (1505037 208 s, 229959 152 s, 96373 130 s; none of them repaired, so still 274) | 0 at 900 s |

- **The exact stage no longer times out on the large meshes of the 400 set:** 42327 and 42329 are repaired by it in
  26 s and 25 s. The slowest exact stage is 498458 with 44 s.
- **The alpha wrap path is still the largest cost**: 17 meshes, 44 % of the total. Within it, the simplification of
  the wrap (`SimplifyAlphaWrap`) takes 680 s, the wrap itself 148 s, the failed solidify 227 s and the failed exact
  stage 111 s.
- **Solidify** takes at most 65 s (1505037, which then goes to the wrap), not 188 s as before.
- **Deciding earlier that the solidify will fail** saves at most the 227 s of failed solidifies, 8 % of the total, and
  only if the decision is never wrong. 16 of the 17 failures are self-intersections of the contoured surface, which are
  known only after contouring. Neither the defect category nor the reason the earlier stages failed separates these
  17 meshes from the 34 that the solidify repairs. The wrap cases are larger in the median (13k against 1.6k triangles),
  but they include meshes of 344 and 448 triangles, so a size rule would also skip solidifies that work. So this is
  not implemented.
- **The larger levers for later performance work** are the wrap simplification (25 % of the 400-set total) and, on the
  large set, the exact stages that fail and then fall back to the solidify: 60458 spends 134 s, 64445 85 s and 64446
  66 s in them.

## Earlier state (`robust`, 2026-10-26)
Build `5130ff3`: master after the review fixes #106, #111 and #112, plus #110. The result is the same as master `3219260`. Run with `BENCH_P=3`, default options, `analyze_fidelity.py` / `criteria.py`. The numbers in the sections further down come from older builds and different machine loads; they are a history, not the current state.

| | 400 set | large set (30) |
|---|---|---|
| **repaired** (clean, no exact self-intersections, Hausdorff < 1 %, IoU > 0.99) | **270** | **13** |
| path: repair kept / exact resolve / solidify / alpha wrap | 171 / 156 / 53 / 20 | 6 / 16 / 3 / 5 |
| repaired per path | 165 / 98 / 6 / 1 | 5 / 8 / 0 / 0 |
| median / p90 / max repair time | 2.9 s / 10.8 s / 99 s | 20.5 s / 50.5 s / 68 s |
| timeouts, crashes | 0 | 0 |

Compared with master `e9e1599` (before #106, `BENCH_P=2`), every mesh takes the same path and gets the same outcome. The fixes of the review change no result on this set; they cover the failure cases found in the review: unused vertices, components far apart, symmetric inputs to the wrap, and more than 500 closed components.

## Relative repair tolerances (`MeshAutoRepair.ToleranceMode`, 2026-10-26)
`MeshAutoRepair` tolerances relative to the diagonal of the triangles (default) instead of absolute (1e-6 / 1e-4).
`robust`, 400 set, `BENCH_P=2`, `TIMEOUT=300`; master `3e3d307` and the branch were run at the same time in the
same container. Transforms: `meters` = scale ×0.001, `geo` = translate by (500000, 5000000, 0).

| | repaired | clean | path: kept / exact / solidify / wrap | timeouts, crashes |
|---|---|---|---|---|
| master, mm | 272 | 400 | 171 / 178 / 34 / 17 | 0 |
| master, meters | 272 | 399 | 149 / 197 / 34 / 20 | 0 |
| master, geo | 273 | 400 | 171 / 178 / 32 / 19 | 0 |
| relative, mm | 272 | 400 | 172 / 177 / 34 / 17 | 0 |
| relative, meters | 273 | 399 | 174 / 172 / 34 / 20 | 0 |
| relative, geo | 273 | 400 | 172 / 177 / 32 / 19 | 0 |

Meshes whose result differs from the same mesh in mm (path / repaired / any of path, repaired, clean, triangle count):

| | meters | geo |
|---|---|---|
| master | 47 / 10 / 332 | 2 / 1 / 73 |
| relative | 6 / 1 / 114 | 2 / 1 / 74 |

- In meters, master collapsed and merged at 1000 times the relative tolerance: 22 meshes went from "repair kept" to
  the exact resolve, and 10 changed their repaired outcome. With relative tolerances 6 meshes still take another
  path in meters (288801, 47979, 61134, 61460, 72002, 76966), and 1 changes its outcome (47918, which also changes
  under geo). These come from rounding in the later stages (exact resolve, solidify, wrap), not from the repair
  tolerances: `geo` has the same 2 path changes on master and on the branch.
- mm, master vs relative: the same repaired count (272). 1 mesh takes another path (46583: exact resolve → repair
  kept, repaired in both), and 32 meshes differ by a few triangles (the tolerances are 1e-8 / 1e-6 of the diagonal
  instead of 1e-6 / 1e-4, and the orientation evidence is summed in a fixed order).

## Findings with geometry3Sharp 1.0.324 (NuGet)
The NuGet columns in this and the next section cannot be reproduced with the code in this repository. The benchmark project only references the fork, and `Program.cs` uses classes that the NuGet package does not have (`MeshPostRepairCleanup`, `MeshRepairMetrics`, ...). They come from an earlier, unversioned setup.
- No exceptions, hangs or crashes in any of the following setups:
  - the three loaders
  - meshes up to 1M triangles
  - geo coordinates
- 398 of 400 meshes are closed after the repair, but only 144 are topologically clean.
- **`MinEdgeLengthTol` and `RepairTolerance` are absolute.** With data in meters instead of mm:
  - 118/400 meshes lose more than 10 % of their triangles (max 88 %).
  - 32 of the 40 clean meshes are changed.

  Scale both tolerances with the model size or unit. (Since the relative tolerances PR this is the library default;
  `run_all.sh` results without a tolerance factor are relative, earlier ones were absolute.)
- Defects introduced by the pipeline (meshes affected, out of 400):
  - duplicate triangles: 40
  - new degenerate triangles: 59
  - new folds: 66
  - inside-out components: 12
  - remaining bowties: 98
- Per step (`analyze_stages.py`):
  - Hole filling (`MinimalHoleFill`, `SimpleHoleFiller`) adds most degenerate triangles and folds.
  - `MeshEditor.DisconnectBowtie` opened 3108 new boundary edges in 9 meshes.
  - `MergeCoincidentEdges` adds duplicates and folds.
  - `MeshRepairOrientation.OrientComponents` can make orientation worse on non-orientable regions.

## Changes in this fork
1. **`MeshEditor.DisconnectBowtie` fix.** The old version grouped the one-ring triangles in a single,
   order-dependent pass and could split one fan into several pieces, which cut cracks into the mesh.
   It now unions the triangles over the edges at the vertex.
   Test: `tests/geometry3Sharp.Tests/MeshEditorBowtieTests.cs`. It fails with 1.0.324 (`dotnet test -p:UseNuGetG3=true`).
2. **`MeshPostRepairCleanup`** (new, `mesh_ops/`). It runs these steps:
   - remove duplicate triangle pairs
   - collapse needles and flip caps
   - flip folds, accepted only if the local fold count drops
   - disconnect bowties
   - reverse inside-out components that are not cavities
3. **`MeshAutoRepair.PostRepairCleanup`** (default `false`) runs the cleanup at the end of `Apply()`.

## Results with this fork (400 set; large set in the last row)
| | NuGet 1.0.324 | fork, default | fork, `PostRepairCleanup = true` |
|---|---|---|---|
| closed | 398 | 397 | 397 |
| topologically clean¹ | 144 | 146 | **289** |
| also no folds / self-intersections | 97 | 97 | **177** |
| meshes with bowtie vertices | 98 | 101 | 1 |
| meshes with duplicate triangles | 40 | 20 | 0 |
| meshes with degenerate triangles | 230 | 230 | 104 |
| meshes with folds | 257 | 257 | 204 |
| meshes with inside-out components | 17 | 14 | 3 |
| clean controls made worse | 0 | 0 | 0 |
| median / max repair time | 0.31 s / 3.7 s | 0.32 s / 3.9 s | 0.39 s / 4.9 s |
| large meshes topologically clean | 7/29 | 7/29 | **16/29** |

¹ closed, no bowties, consistently oriented, no duplicate or degenerate triangles, no inside-out components.

Known remaining issues:
- **Self-intersections are not handled by the cleanup.** `MeshRobustRepair` handles them with a solidify fallback (below).
- **About 100 meshes keep degenerate triangles** that can be neither collapsed nor flipped without creating new defects.
- **One mesh that could not be closed (53121.stl) keeps 2 bowtie vertices.**
- **Results vary slightly between runs (±1–3 defects).** `MeshRepairOrientation` and `MeshNormals` use `gParallel`.

## Fidelity results: solidify fallback and robust repair (400 set; large set in the last row)
Modes (`BENCH_REPAIR`):
- `hybrid_topo`: cleanup; if the result is not topologically clean, solidify the repaired mesh
  (`MeshWindingNumberSolidify`, adaptive dual contouring, resolution 128).
- `hybrid`: as `hybrid_topo`, and exact self-intersections also trigger the solidify. `hybrid_reason` is the first
  failed check of the repair result (`MeshRobustRepair.NotCleanReason`, which decides), `hybrid_defects` all of them
  (`NotCleanReasons`, computed after the timing).
- `solidify_dc_adaptive`: solidify the input directly.
- `robust`: `MeshRobustRepair`, the library version of `hybrid`. In addition, a clean result whose
  solid differs from the input's (volume IoU < 0.99) is replaced by the solidified input.

| | default | cleanup | hybrid_topo | hybrid | solidify | robust |
|---|---|---|---|---|---|---|
| clean¹ + no exact self-intersections | 100 | 188 | 265 | 342 | 316 | **347** |
| **repaired** (also Hausdorff < 1 %, IoU > 0.99) | 95 | 166 | 186 | **211** | 172 | **211** |
| median repair time | 0.37 s | 0.60 s | 0.68 s | 3.5 s | 5.4 s | 5.2 s |
| large meshes repaired | 4/30 | 5/30 | 6/30 | 9/30 | 6/30 | 9/30 |

The `solidify` run used an older build (before the dual contouring self-intersection fix); `hybrid` and
the earlier modes used the old IoU reference (raw winding number), which scored inside-out inputs as IoU 0.

`robust`, what triggers the solidify (400 meshes): kept the repair 173, self-intersections 96, degenerate
triangles 89 (almost all of them also self-intersect), inside-out components 25, volume differs from the
input 16, not closed 1. Three of the 40 clean controls are solidified: closed and manifold, but
self-intersecting.

Why `robust` misses the strict criterion (189 meshes):
- 116: the solidified mesh deviates more than 1 % (Hausdorff); a cell at resolution 128 is 0.8 % of the
  diagonal.
- 47: self-intersections remain after the solidify (hole fill of non-manifold cells, cells with several
  patches).
- 26: volume (IoU) or other.

Known remaining issues:
- Solidify fidelity is bounded by the grid (see the resolution 256 spike below).
- Dual contouring leaves triangles out where neighbouring cells split a shared face into patches
  differently; filling those holes can create self-intersections.
- (Resolved by the exact stage below for many meshes.)

### Exact resolve before the solidify

`MeshRobustRepair.ExactResolve` (default on): if the repaired mesh is not clean, its self-intersections are
resolved exactly (`ExactMeshBoolean.Resolve`; slivers collapsed by the cleanup, touching sheets separated by
`SeparateTouchingVertices`, resolved again while rounding leaves self-intersections), and the result is used if
it is clean and its volume agrees with the input. Otherwise the solidify runs as before. Same machine, same build,
`BENCH_EXACT=0` switches the stage off:

| 400 set | robust, without exact stage | robust, with exact stage |
|---|---|---|
| clean¹ + no exact self-intersections | 347 | **359** |
| **repaired** (also Hausdorff < 1 %, IoU > 0.99) | 211 | **253** |
| Hausdorff (max of both directions): median | 0.66 % | **0.37 %** |
| IoU: median | 0.9981 | **0.9999** |
| median repair time | 4.4 s | **3.9 s** |
| timeouts (120 s) | 1 | 3 |

42 meshes are repaired that were not before, none is lost. The stage is tried for 225 meshes and used for
119 (79 of them repaired; 11 needed more than one resolve round). Where it is used the median repair time drops
from 5.4 to 4.2 s (no solidify); where it is tried but not used it adds about 2 s. Why it is not used: the
result is not closed after the cleanup (32), the volume differs from the input already after the repair (29),
the repaired mesh is not closed in the winding number sense (28), degenerate triangles remain (17). Two large
meshes (42327, 42329) now hit the timeout.

**Solids that touch themselves along an edge.** Where the surface is connected around both ends of such an
edge, `ExactMeshBoolean` gave the two pairs of pieces at the edge the same vertices, and DMesh3 refused one
pair (a hole): the exact stage failed with "not closed" for 31 meshes, 30 of them for this reason. Now each pair
gets the edge split at a vertex of its own. Same machine, both runs on the current master with and without the
change:

| 400 set | before | after |
|---|---|---|
| clean¹ + no exact self-intersections | 368 | **373** |
| **repaired** (also Hausdorff < 1 %, IoU > 0.99) | 253 | **257** |
| exact stage used | 119 | **130** |
| exact stage not used because "not closed" | 31 | **1** |
| exact stage not used because of degenerate triangles | 21 | 37 |
| median repair time | 3.8 s | 3.8 s |

4 meshes are repaired that were not before, none is lost. Most of the former "not closed" cases now stop at the
next check: slivers left after the resolve and the cleanup (they were hidden, closedness is checked first).

**Slivers left after the resolve.** `MeshPostRepairCleanup` keeps slivers whose collapse would distort or fold a
neighbour, so the exact stage failed with "degenerate triangles" for 36 meshes. `CollapseSlivers` now collapses
them anyway (shortest edge below 1e-4 of the diagonal, link condition kept), flips caps and removes tiny closed
sliver components; the self-intersections that may create are resolved by the next exact round. Same machine,
both runs on master 7f40ba1 with and without the change (`results/robust_base52.jsonl`,
`results/robust_slivers.jsonl`, not versioned):

| 400 set | before | after |
|---|---|---|
| clean¹ + no exact self-intersections | 399 | 399 |
| **repaired** (also Hausdorff < 1 %, IoU > 0.99) | 258 | **261** |
| exact stage used | 132 | **140** |
| solidify / alpha wrap | 70 / 26 | 63 / 25 |
| exact stage not used because of degenerate triangles | 36 | **23** |
| ... because of self-intersections after 4 rounds | 1 | 4 |
| median repair time | 3.7 s | 3.9 s |
| total repair time | 2471 s | 2479 s |

3 meshes are repaired that were not before (126545, 255239, 313876), none is lost. Of the 36, 8 now use the exact
stage, 3 end with self-intersections after 4 rounds, 2 with another reason; 23 keep slivers that can neither be
collapsed (edges longer than the limit or link condition) nor flipped.


**Safe rounding of the resolve** (`MeshRobustRepair.SafeRounding`, default on; `BENCH_SAFE_ROUNDING=0` switches it
off). The resolve rounds the exact arrangement to double and then repairs the slivers and self-intersections that
the rounding leaves (`ExactMeshBoolean.SafeRounding`, `MeshRoundingRepair`: local edits, each checked with exact
predicates against the triangles near it), and repairs again after `SeparateTouchingVertices`. Master with #52
(`CollapseSlivers`), #79 and #94/#97, build 9b06745; both columns from the same build (the switch only), run at the
same time on the same machine, `BENCH_P=2` each (`results/robust_0.jsonl`, `results/robust_1.jsonl`, not versioned):

| 400 set | without safe rounding | with |
|---|---|---|
| clean¹ + no exact self-intersections | 398 | 398 |
| **repaired** (also Hausdorff < 1 %, IoU > 0.99) | 265 | **270** |
| exact stage used | 144 | **156** |
| ... of them repaired | 91 | **98** |
| exact stage not used because of degenerate triangles | 15 | **3** |
| ... because of self-intersections after 4 rounds | 1 | **0** |
| exact stage needed more than one resolve round | 23 | **4** |
| solidify / alpha wrap | 60 / 24 | 53 / 19 |
| timeouts (120 s) | 1 | 1 |
| median / p90 repair time | 3.64 s / 14.8 s | **3.38 s / 13.6 s** |
| sum of repair times | 2573 s | **2504 s** |
| sum of the exact stage (228 meshes tried) | 622 s | 746 s |
| large meshes repaired (30) ³ | 18 | **20** |
| large meshes: exact stage used | 13 | 16 |

5 meshes are repaired that were not before, none is lost: 1037029, 110378, 126542 (the cleanup left slivers),
195683, 338196 (self-intersections after the rounds); large: 562346, 816587. The exact stage costs 20 % more where
it is tried, but where it now succeeds the solidify or alpha wrap is saved, so the total time drops a little.
Exact stage used +12 against the two rows below (-13): one mesh failed for degenerate triangles before and now
because its volume differs from the input. Earlier builds of this change (cd15490 / 3d08569, before master's
#94/#97) gave 266 → 273 in the same comparison. Master's changes to the repair before the exact stage account for
the difference: 112532 now deviates 1.12 % (Hausdorff) in both columns (-1 each); 1102667 is now "not closed
(winding number)" before the exact stage and 1505037 hits the timeout in both columns, which were repaired only
with safe rounding before (-2 in the second column).

³ The benchmark does not check results above 300k triangles for self-intersections and counts them as not repaired.
The large results of the exact stage are checked by the stage itself (exactly); counted here, as the stage reports
them. Strictly counted: 14 → 13 (315359, 562346, 816587 are 329k–497k triangles; `MeshRepairMetrics.SelfIntersections`
finds 0 in all three, Hausdorff 0.55 / 0.39 / 0.80 %, IoU 1.0 / 0.9999 / 0.995).

**Bounded work.** On 1368057.stl (93k triangles, 3326 slivers after the rounding, 426 of which cannot be removed
without an intersection) the first build took 27 s for the safe rounding and 800 s for the repair after the
separation, where `CollapseSlivers` had made 3000 intersections. The repair now bounds the evaluations (50 per defect)
and the exact pair tests (2·10⁷), keeps the old count for proposals of the same triangles and indexes the changed
triangles: 1368057 takes 78 s (60 s of it the exact stage, which still fails; then the solidify, as without safe
rounding, which takes 29 s in all), the same edits elsewhere. It is the slowest mesh that finishes; 1505037 hits
the 120 s timeout in both columns.

### Exact booleans with safe rounding (`BENCH_REPAIR=exact`, `analyze_exact.py`)
**SafeRounding on by default (2026-10-28).** The measurement behind the change of the default
(`ExactMeshBoolean.SafeRounding`, before off). 400 set, master `e90a034`, the same build twice, `BENCH_SAFE_ROUNDING=0`
and `=1` run at the same time (`BENCH_P=2` each, 4 cores, so the times are under load; timeout 120 s). Counted on the
385 meshes that finished in both runs (1155 results); "clean" = closed manifold, no exact self-intersections (as
`MeshRepairMetrics` counts them, contacts at duplicated vertices included) and no triangle below 1e-12 diagonal²:

| 400 set | without safe rounding | with |
|---|---|---|
| clean results (of 1155) | 369 | **595** |
| results with degenerate triangles | 697 | **243** |
| results with self-intersections | 616 | **501** |
| results verified clean by the repair (`RoundingClean`)¹ | – | 908 |
| closed inputs without self-intersections (98): all 3 results clean | 66 | **92** |
| closed self-intersecting inputs (103): all 3 results clean | 8 | **51** |
| ... all 3 without self-intersections | 27 | **55** |
| open inputs (184): all 3 results clean | 3 | 7 |
| time, sum of the booleans | 2008 s | 3202 s (**+59 %**) |
| ... closed without / closed with self-intersections / open | 324 / 410 / 1274 s | 400 / 773 / 2029 s (+23 / +89 / +59 %) |
| median per mesh (3 booleans) | 2.9 s | 4.3 s |
| timeouts (120 s) | 8 | 15 |

¹ More than the clean results: `RoundingClean` does not count contacts at duplicated vertices (where solids touch) as
intersections, and it holds for open results (of open inputs) too, which are not closed.

No mesh loses its freedom from self-intersections with the repair (none is free of them only without
it). The volumes change by 3e-17 relative in the median; the largest changes are results that are slivers only
(volume below 1e-8 of the input, eg 83719, 51352, 100040), which the repair removes. The 7 meshes that time out only with
it (1038446, 1681239, 204243, 255241, 277709, 41085, 67709) take 10 to 49 s without it and have 8k to 128k triangles
per result. `benchmarks/BooleanComparison` (cgal, cherchi, synthetic, sequence classes) gives the same picture on
clean inputs: cgal 63 -> 65 clean of 90 (self-intersections 3 -> 1), time +39 %; cherchi all 13 clean in both, +42 %;
synthetic 23 of 24 clean in both (touching at an edge: by design), +59 %; the 1999-boolean cube grid clean in both,
106 -> 168 s.

`BENCH_REPAIR=exact` computes union, intersection and difference of each mesh with a rotated, shifted copy of
itself (`ExactMeshBoolean`), here with `SafeRounding` (the default of the mode and, since 2026-10-28, of the library; `BENCH_SAFE_ROUNDING=0` switches it
off). 400 set; without: build cd15490, `BENCH_P=2`; with: 3d08569, `BENCH_P=3`, the meshes where components were
removed rerun with 9b06745 (only closed components are removed: before, removing tiny open ones left 4 results with
holes). The booleans do not depend on the changes between these builds, but the runs had different loads: the times
are not comparable (on the 391 meshes both finished, 2099 s against 2121 s).

| 400 set | without safe rounding | with |
|---|---|---|
| exact winding (closed input), result closed and clean (`analyze_exact.py`) | 107 | **133** |
| ... results (of 3 per mesh; 561 in both) with degenerate triangles | 286 | **43** |
| ... with exact self-intersections ² | 181 | 111 |
| ... not closed in the winding number sense | 0 | 0 |
| all results (1173 / 1176, by the timeouts) with degenerate triangles | 698 | 291 |
| results verified free of both by the repair (`RoundingClean`) | – | 882 |
| timeouts (120 s) | 9 | 8 |

² `MeshRepairMetrics` counts sheets that touch at duplicated vertices (where the solids touch) as intersecting;
safe rounding keeps those contacts, so part of the remaining count is not an intersection. Most of the results the
repair leaves unclean come from open inputs (generalized winding numbers): their results are open, and the repair
does not edit at boundary vertices. The volume identities (V(A∪B) + V(A∩B) = V(A) + V(B)) stay at 1e-14 relative in
the median. The largest new deviations are inputs that are inside-out, whose solid is empty or tiny, so that the
results consist of slivers only:
- 83719.stl: the resolved solid has volume 1e-12 at a diagonal of 64; it is removed as slivers.
- 51352.stl and 51358.stl: the union's volume changes from 2e-5 to 1.2e-3 and from 0 to -4.4e-3. The vertex moves of
  up to 1e-5 of the diagonal sweep that much; it is below 5e-8 of the inputs' signed volumes (-1e5).

**Open inputs: pieces that run an edge the same way are not joined (`ExactMeshBoolean.ConflictEdges`, 2026-10-27).**
`BENCH_REPAIR=exact` now also records `exact_<op>_inconsistent` (interior edges whose two triangles run the same way)
and `exact_<op>_boundary` per operation. 400 set, master `1c85feb` (booleans as `f2b72bc`) against the branch:

| | master | branch |
|---|---|---|
| inconsistently oriented edges in the results (all from the 195 open inputs) | 3640, in 78 meshes | **0** |
| boundary edges of the results of open inputs | 274278 | 303564 |
| ... change in the results that had no inconsistent edge | | −33 |
| results of open inputs closed (`IsClosed`) | 132 | 128 |
| results of closed inputs | | identical (102375 timed out under load, identical with a longer timeout) |
| `robust`: repaired | 274 | **274** (every mesh the same; 229959 timed out under load, identical with a longer timeout) |

Where the kept pieces at an edge did not fit together (an open boundary of the input on an edge that other pieces
meet), the result had an inconsistently oriented edge; now it is open there. The 4 results that are no longer closed
were closed only with such edges.

**Repair before the exact resolve: cut orientation seams before eroding.** Measured after every step
(`BENCH_REPAIR=steps`), several deviations came from the repair, not the resolve: where a non-orientable
region (a seam of inconsistently oriented edges) ends at a hole, the hole runs against the boundary orientation
and was not filled; the repair eroded the mesh instead (boundary triangles removed, up to 5 times) and filled
the larger holes (123354, 124709: Hausdorff 1.0 % → 1.9–2.3 %). The depth-first `OrientComponents` could also
turn a short seam into a long one (101397: 2 → 175 inconsistent edges), and closed non-orientable meshes
(112866) were not closed in the winding number sense, so the exact stage was not tried. Now:
- `OrientComponents` orients patches of consistent triangles along a maximum spanning tree and keeps a short seam;
- `MeshAutoRepair` cuts the mesh open along remaining seams before the hole filling (and once more at the end
  for closed meshes), so the holes are filled without erosion and the result is closed in the winding number sense;
- `MeshRobustRepair` resolves a repaired mesh whose volume differs once more with its closed components oriented by
  the input's solid (a nested part had been taken for a cavity, 116077), and skips the exact stage above
  `ExactResolveMaxPairs` (200 000) self-intersecting pairs (55928, about 500 000, would otherwise time out).

`MeshAutoRepair.CutOrientationSeams = false` (and `MeshRepairOrientation.KeepShortSeams = false`) restore the
earlier behaviour; the erosion stays as the fallback for holes that still cannot be filled.

Same machine, `BENCH_P=2`, `TIMEOUT=300`, master 7f0f97c (with #44, #52, #79, #96, #110–#112: safe rounding,
lost-component check) with and without the change, both selections run at the same time:

| | first selection, before | after | holdout, before | after |
|---|---|---|---|---|
| **repaired** (clean¹, no exact self-intersections, Hausdorff < 1 %, IoU > 0.99) | 270 | **272** | 266 | **270** |
| meshes repaired / lost | | +3 / −1 | | +4 / −0 |
| IoU < 0.99 | 41 | **35** | 45 | **41** |
| Hausdorff (max of both directions) > 1 % | 122 | **119** | 127 | **123** |
| exact stage used | 156 | **178** | 160 | **168** |
| median / p90 repair time | 3.9 / 15.3 s | 4.4 / 14.7 s | 4.0 / 15.0 s | 4.2 / 17.0 s |
| timeouts (300 s) | 0 | 0 | 1 | 1 (the same mesh, 113906) |

Gained: 101397, 277709, 73932; 132204, 195685, 49874, 88857. Lost: 498458. With the change, its exact stage
succeeds (the repair result oriented by the input), and the safe rounding reports no intersections left, so the
result is used; the benchmark's `MeshRepairMetrics.SelfIntersections` counts 10 pairs in it (the solidify that master
uses there has none). The safe rounding takes its count from `MeshRoundingRepair` when no touching vertices were
separated, which counts contacts differently (see ² above). Earlier measurements of this change: on master a8a5572
266 → 270 / 262 → 267, on 8597e32 258 → 264 / 256 → 260.

Cases the strict criterion cannot reach:
- zero-volume fins of the input (123354, 124709: the repair is faithful, the solid loses them: 1.3–1.5 %);
- a nested inner shell (116077: resolved exactly, the shell is not part of the solid: Hausdorff 4 %);
- inputs with flipped triangles (100037: the repair agrees with the consistently oriented input, IoU 0.9998,
  but the IoU reference is the winding number solid of the input as given, IoU 0.907);
- large open regions (106620, a relief without a bottom: any cap is more than 1 % from the input surface).


### Spike: solidify resolution 256 (`BENCH_SOLID_RES=256`, 30 meshes)
20 meshes that `robust` solidified and that missed the 1 % Hausdorff bound at resolution 128, and 10 it
solidified within the bound (random, seed 1; `results/robust_res256_spike.jsonl`, not versioned):

| | resolution 128 | resolution 256 |
|---|---|---|
| repaired | 7/30 | 13/30 |
| of the 20 over the Hausdorff bound | 0 | 8 |
| of the 10 within the bound: made worse | – | 2 (Hausdorff 0.43 % → 1.15 %; IoU 0.995 → 0.980) |
| self-intersections | – | fewer in 6 meshes, more in 4 |
| median / max repair time | 10.7 s / 42 s | 17.5 s / 293 s |
| output triangles | – | ×2.4 (median) |

Most of the remaining Hausdorff misses at 256 are not grid error: the input has no meaningful solid
(IoU 0.28–0.76 against the winding number solid) or the deviation comes from the repair before the
solidify. Extrapolated to the 400 set, resolution 256 would repair about 30–40 more meshes at 1.6× the
median time, 2.4× the triangles and a few new self-intersections. An adaptive choice (solidify at 128,
check the deviation, repeat at 256 only where it is too large) is cheaper than raising the default.

### Rerun after the dual contouring fixes (`robust`, 400 set)
Same mode on the master of 2026-10-25 evening: dual contouring resolves self-intersections over all
triangles with a last resort position, refines locally where polygons would create non-manifold edges,
the volume IoU reference orients inside-out inputs, and the exact predicates have all adaptive stages.

| | first `robust` run | rerun |
|---|---|---|
| repaired | 211 | 210 |
| clean¹ + no exact self-intersections | 347 | **360** |
| meshes with self-intersections | 51 | **38** |
| median / p90 repair time | 5.2 s / 17.4 s | **3.7 s / 10.6 s** |
| timeouts or crashes | 1 | 0 |
| large meshes repaired | 9/30 | 9/30 |

The fixes remove a quarter of the self-intersecting results and make the repair faster, but the strict
count does not move: the meshes they fix still deviate more than 1 % (Hausdorff), which is the grid limit of
the solidify (136 of the 190 misses). One mesh got worse (61460: 4 self-intersections after the solidify,
before 0, probably at the transition of the new non-manifold refinement).


## Alpha wrapping (`MeshAlphaWrap`)
`BENCH_REPAIR=wrap`: alpha wrap of the input (Portaneri et al. 2022), alpha = diagonal / 100, offset = diagonal /
1000 unless set. Its guarantees are closed, 2-manifold, oriented outwards, no self-intersections, input inside; the
fidelity is set by alpha and offset (cavities and gaps narrower than about 2 alpha are wrapped over, the offset adds
volume). So the strict "repaired" criterion (Hausdorff < 1 %, IoU > 0.99) is not its goal at these settings.

### Against the solidify fallback (400 set; 4 meshes in parallel)
| | wrap (alpha 1/100, offset 1/1000) | `solidify_dc_adaptive` (resolution 128) |
|---|---|---|
| closed, manifold, oriented, no exact self-intersections | **400** | 349 |
| with exact self-intersections | 0 | 49 |
| exceptions / timeouts | 0 | 1 |
| Hausdorff result → input, median / p90 (% diagonal) | 0.99 / 1.15 | 0.46 / 1.18 |
| Hausdorff input → result, median / p90 | 1.57 / 4.80 | 0.91 / 4.95 |
| volume IoU, median | 0.925 | 0.997 |
| output triangles, median | 15k | 7k |
| time, median / max | **2.0 s / 9 s** | 6.8 s / 188 s |

With alpha 1/300 and offset 1/3000 (100 meshes, seed 1, `results/wrap_a300_sample100.jsonl`): all 100 meet the
guarantees (3 results above 300k triangles are not checked for self-intersections by the benchmark; one of them was
checked separately: none), Hausdorff result → input median 0.36 % (solidify 0.48 %), IoU median 0.976 (0.997),
134k triangles, 9 s median (before the speedups of PR #43).

### Against CGAL's alpha wrap
`external/cgal_wrap.cpp` runs `CGAL::alpha_wrap_3` (CGAL 5.6, Ubuntu package, `g++ -O2 -DNDEBUG`, inexact
constructions kernel) with the same relative alpha and offset; `BENCH_REPAIR=cgalwrap` checks its result like the
others. It links against CGAL (GPL): a compiled `cgal_wrap` is not distributed, and CGAL's implementation was not
looked at (docs/SOURCES.md). Build:
```
g++ -O2 -std=c++17 -DNDEBUG -DCGAL_NDEBUG external/cgal_wrap.cpp -o cgal_wrap -lgmp -lmpfr
```
Same 100 meshes (alpha 1/100) and the first 30 of them (alpha 1/300), 4 in parallel; times are each tool's own
wrap time (for MeshAlphaWrap including the JIT warm-up of a fresh process, for CGAL without file I/O):

| | MeshAlphaWrap 1/100 | CGAL 1/100 | MeshAlphaWrap 1/300 | CGAL 1/300 |
|---|---|---|---|---|
| guarantees met | 100/100 | 99/100 ¹ | 30/30 | 30/30 |
| Hausdorff result → input, median (% diagonal) | 0.99 | 0.99 | 0.36 | 0.36 |
| Hausdorff input → result, median | 1.64 | 1.68 | 1.57 | 1.57 |
| volume IoU, median | 0.925 | 0.927 | 0.968 | 0.967 |
| output triangles, median | 15.5k | 17.1k | 141k | 157k |
| time, median / max | **1.5 s / 4.9 s** | 3.7 s / 18.7 s | **7.3 s / 18 s** | 26 s / 110 s |
| time per mesh, ratio MeshAlphaWrap / CGAL, median (p10, p90) | 0.38 (0.17, 1.08) | | 0.27 (0.16, 0.38) | |
| µs per output triangle, median | 94 | 214 | 52 | 158 |

¹ 75846.obj references vertices that do not exist (index 42683 of 41560); CGAL's soup reader does not check the
indices and the driver crashes. g3's OBJ reader drops those faces.

The results agree within the noise; CGAL makes about 10 % more triangles. MeshAlphaWrap is slower than CGAL only on
small inputs (a few hundred triangles, below 1 s), where the JIT warm-up of the fresh process dominates: warm, in
one process, 97171.stl takes 182 ms (cold 451 ms; CGAL 598 ms) and 635745.stl 116 ms (CGAL 344 ms).

### Triangle quality against CGAL's alpha wrap (first look, 30 meshes)
The raw wrap of master (#311), of the branch with the refinement at non-manifold spots (#317, `RefineNonManifold`), and
CGAL's wrap, with the same relative alpha and offset. This is a first look on a small set, not a full benchmark:
- the meshes are the first 30 (by id) of a seeded subset (seed 317) of an 800 mesh Thingi10K sample (random, ≤ 100k
  faces, seed 2611, fetched at run time);
- `BENCH_FIDELITY=hd` (the certified Hausdorff distances only, no IoU or `fm_*`);
- CGAL 5.6 (Ubuntu package) as a black box, as above;
- the times come from overlapping runs (up to 6 processes on 4 cores): compare them only roughly. The timing table
  above is the reference.

Commands: `BENCH_REPAIR=wrap` / `cgalwrap` with `BENCH_WRAP_ALPHA=300 BENCH_WRAP_OFFSET=3000` (and `100` / `1000`),
`run.sh` per mesh, then `analyze_wrap.py <#317>.jsonl <master>.jsonl <cgal>.jsonl`. The band is the certified Hausdorff
distance result → input over offset + alpha.

| alpha / offset = diagonal / 300, / 3000 | #317 | master | CGAL |
|---|---|---|---|
| guarantees met (2 meshes above 300k triangles not checked for self-intersections) | 28 + 2 | 28 + 2 | 28 + 2 |
| triangles < 0.5° / > 170° (sum) | 1 / 2 | 1 / 7 | **0 / 0** |
| meshes with a triangle < 0.5° / > 170° | 1 / 2 | 1 / 6 | **0 / 0** |
| min angle: global / median of meshes | 0.12° / 5.02° | 0.22° / 4.96° | **4.38°** / 4.98° |
| max angle: global / median | 178.5° / 148.4° | 179.1° / 157.5° | **164.1°** / 146.9° |
| p01 angle (1 % worst min angle): median / min | 18.3° / 10.9° | 18.3° / 10.8° | **20.3°** / 11.4° |
| triangles > 150° (sum) | 37 | 110 | 4 |
| band: median / p90 / max | 0.96 / 1.06 / 1.14 | 0.96 / 1.08 / 2.32 | 0.96 / 1.06 / 1.18 |
| Hausdorff result → input, median (% diagonal) | 0.35 | 0.35 | 0.35 |
| output triangles, median | 125.7k | 125.7k | 145.3k |
| time per mesh, median (s; mixed load) | 9.8 | 12.1 | 46.6 |

| alpha / offset = diagonal / 100, / 1000 | #317 | master | CGAL |
|---|---|---|---|
| guarantees met | 30 | 30 | 30 |
| triangles < 0.5° / > 170° (sum) | 0 / 0 | 0 / 1 | 0 / 0 |
| min angle: global / median | 4.01° / 5.34° | 2.53° / 5.21° | 4.48° / 5.59° |
| max angle: global / median | 153.2° / 144.8° | 171.3° / 147.4° | 158.6° / 145.7° |
| p01 angle: median / min | 12.8° / 9.0° | 12.8° / 9.0° | 13.3° / 9.3° |
| band: median / max | 0.82 / 1.01 | 0.82 / 1.06 | 0.83 / 1.01 |
| output triangles, median | 14.6k | 14.6k | 16.7k |
| time per mesh, median (s; mixed load) | 1.8 | 1.7 | 5.4 |

The 19 wrap cases of the 400 set plus 59196 at diagonal / 300, / 3000. For #317 and master these are the runs of #317's
description, which have no p01; for CGAL, `BENCH_FIDELITY=hd`.

| | #317 | master | CGAL |
|---|---|---|---|
| guarantees met (+ not checked above 300k triangles) | 18 + 1 | 18 + 1 | 17 + 2 |
| triangles < 0.5° / > 170° (sum) | 0 / 1 | 2 / 12 | 0 / 0 |
| min angle: global / median | 3.52° / 4.75° | 0.43° / 4.63° | 3.73° / 4.82° |
| max angle: global / median | 170.3° / 150.3° | 179.0° / 165.0° | 160.6° / 149.9° |
| triangles > 150° (sum) | 33 | 103 | 14 |
| band: median / max | 0.98 / 1.20 | 0.98 / 1.31 | 0.98 / 1.25 |
| Hausdorff both ways, IoU (medians) | 0.36 / 2.20 %, 0.769 | 0.36 / 2.18 %, 0.769 | 0.36 / 2.18 %, 0.769 |
| output triangles, median | 136k | 136k | 150k |

- **CGAL is better on the remaining caps and on the p01 angle.**
  - With #317 the meshes with a triangle above 170° or below 0.5° where CGAL has none are 102793 and 118678 (subset,
    300/3000) and 1505037 (wrap cases).
  - CGAL's p01 angle is about 2° higher at 300/3000 (20.3° against 18.3° median). It is higher on 22 of the 30 meshes,
    with 10-15 % more triangles.
  - Per mesh, the global min angle is higher with #317 on 15 of 30 (subset) and 10 of 19 (wrap cases), so the
    difference is in the tail of large angles and the 1 % quantile, not in the worst needle.
- **Fidelity and band are the same within the noise.**
- **Time and size:** CGAL makes 10-15 % more triangles and took about 4-6 times longer here.
- No change to the wrap is based on this comparison (#317).

## Holdout selection (second, independent sample)
All fixes above were developed and measured on the same seeded selection, so the numbers may be tuned
to it. `fetch_data.py --holdout` draws a second selection of the same shape (6 × 60 broken meshes ≤ 100k
faces, 40 clean controls, 30 large meshes) with other seeds (2026, 2027), excluding every mesh of the
default selection: 0 of 430 meshes in common. Runs with `BENCH_P=2 TIMEOUT=300`, library state of
2026-10-25 evening. First selection with the same build: `default`, `cleanup` (rerun for this
comparison; large meshes not rerun) and `robust` (rerun after the dual contouring fixes above);
`solidify` and the large meshes of `default`/`cleanup` from the fidelity table above (older builds).

| | default | cleanup | robust | solidify |
|---|---|---|---|---|
| clean¹ + no exact self-intersections, holdout | 119 | 193 | **367** | 365 |
| ... first selection | 100 | 188 | 360 | 316 |
| **repaired**, holdout | 110 | 170 | **217** | 182 |
| ... first selection | 94 | 165 | 210 | 172 |
| median repair time, holdout | 0.31 s | 0.38 s | 4.1 s | 4.3 s |
| ... first selection | 0.32 s | 0.45 s | 3.7 s | 5.4 s |
| large meshes repaired, holdout | 0/30 | 4/30 | 8/30 | 8/30 |
| ... first selection | 4/30 | 5/30 | 9/30 | 6/30 |

The sampling error is about ±10 meshes (±3 %) per 400. `hybrid` was stopped after 106 meshes
(52 repaired); since `robust` is its library version, it was not rerun.

- **No sign of overfitting.** On the same build, `robust` repairs 217 vs 210 and leaves 367 vs 360 clean
  without self-intersections; `cleanup` repairs 170 vs 165 (193 vs 188 clean). All within the sampling
  error. The differences beyond it go up, not down:
  - `default`: +16 repaired, +19 clean on the same build. The holdout selection is easier for the plain
    pipeline (the first-selection numbers did not change with the later fixes: 95 → 94). The gain
    shrinks with the cleanup (+5) and `robust` (+7), so the fixes on top of it do not do better on the
    first selection than on new data.
  - `solidify`: +49 clean without self-intersections, the dual contouring fixes made after the
    first-selection run (`robust` gained 13 from them on the first selection).
- No crashes and no timeouts in any mode; all 400 meshes are closed after the repair.
- `robust` per category (repaired / 60): degenerate faces 45, not closed 32, not PWN 32, not vertex
  manifold 26, not edge manifold 23, duplicated faces 20; clean controls 39/40. Two clean controls
  (101556.stl, 439140.stl) are solidified because they self-intersect.
- What triggers the solidify in `robust`: kept the repair 174, self-intersections 105, degenerate
  triangles 83, inside-out components 19, volume differs from the input 19 (first selection: 173, 96,
  89, 25, 16).
- Why `robust` misses the strict criterion (183 meshes, first selection rerun 190):
  - 137 (first selection rerun 136): Hausdorff ≥ 1 % (133 of them solidified, e.g. 100026.stl,
    1017013.stl; 4 kept repairs, e.g. 122126.stl). The grid-bounded fidelity of the solidify is the main
    limit on both selections.
  - 29: self-intersections after the solidify (e.g. 101085.stl, 101952.stl; first selection rerun: 38
    meshes with self-intersections).
  - 13: IoU ≤ 0.99 (e.g. 1004826.stl, 104509.stl).
  - **4, not seen before: the solidified mesh is not consistently oriented** (4–87 edges; 100030.stl,
    226568.stl, 37402.stl, the last also with 4 degenerate triangles).
- Time: the solidify takes 85 % of the `robust` repair time (226 meshes, median 6.4 s); kept repairs
  still take 2.1 s (median) against 0.38 s for `cleanup`, spent in the exact self-intersection and
  volume IoU checks. Outliers that the size does not explain: 78968.stl (5k triangles, 150 s),
  49998.stl (12k triangles, 118 s).

### Time per stage (`robust`, 400 set, 1 November 2026)
`analyze_phases.py results/robust.jsonl data/selection.csv [--csv out.csv]` gives per stage of `MeshRobustRepair`
(its `robust_phases`) the number of meshes, the median, the sum and the three slowest meshes. `--csv` writes one row
per mesh with the time of each stage. Two runs, both `BENCH_P=2 TIMEOUT=300 robust`; a timeout under machine load was
rerun alone with the same settings:
- master `6ce2ad3`: [`cases/robust_phases_2026-11-01.csv`](cases/robust_phases_2026-11-01.csv);
- the same with the displacement bound of SafeRounding (#251):
  [`cases/robust_phases_2026-11-01_bound.csv`](cases/robust_phases_2026-11-01_bound.csv).

Master, 3885 s in total:

| stage | meshes | median | sum | slowest (input triangles → wrap triangles) |
|---|---|---|---|---|
| wrap.simplify | 17 | 45 s | 920 s | 96373 147 s (656 → 415k), 229959 126 s (13.9k → 274k), 46542 85 s (574 → 179k) |
| solidify | 51 | 7 s | 577 s | 1505037 100 s, 61134 49 s (2.3k), 106620 30 s |
| volume + exact.volume | 400 + 208 | 1.0 s + 0.6 s | 550 + 213 s | 61765 19 s + 9 s, 1501550 14 s + 12 s, 1505037 17 s + 11 s |
| repair | 400 | 0.7 s | 526 s | 61765 11 s, 1505037 10 s, 113417 9 s |
| exact.resolve | 212 | 1.2 s | 520 s | 1368057 34 s (97k), 67709 26 s (12k), 42327 25 s (4.6k) |
| wrap | 17 | 9 s | 226 s | 96373 67 s, 106620 22 s, 229959 20 s |
| exact.check | 212 | 0.13 s | 188 s | 1368057 22 s, 48954 15 s, 1505037 12 s |

The slowest repairs run through the whole cascade, and every stage fails only after its full work:
1. the repair;
2. the exact stage, which fails on open input ("volume differs", "not closed"), not on the rounding;
3. the solidify;
4. the alpha wrap and its simplification.

The input size does not explain the time: inputs of 448 to 656 triangles give wraps of 180k to 415k triangles. The
single slowest meshes vary with the machine load between the two runs (1505037 solidify 100 s and 35 s, 61765 volume
19 s and 6 s), so remeasure an outlier on a quiet machine before working on it.

### Wrap simplification: certification with the patch bound
The 17 meshes of the 400 set that end in the alpha wrap. `wrap.simplify` (`MeshRobustRepair.SimplifyWithin`) reduces
the wrap and then certifies the result within half the wrap offset of it (one-sided `MeshHausdorffDistance`). Split
of the wrap stage, measured on the wrap input of `robust` (serial, one mesh at a time, a scratch harness, not
committed): wrap 90 s, `Reducer` 87 s (of which its `PreventSelfIntersections` check about 80 %), clean check 4 s,
**Hausdorff certification 196 s**. The certification needed 0.2 to 5 million triangle subdivisions per mesh: its
bounds only resolve a piece of a large reduced triangle once the piece spans about one triangle of the wrap, so the
cost grows with the wrap's triangles (inputs of 344 to 656 triangles give wraps of 99k to 415k triangles), not with
the input.

Options and their upper bounds (`BENCH_REPAIR=robust`, the 17 meshes, `BENCH_P=2`, this container):
- **coarser alpha** (`BENCH_ROBUST_WRAP_ALPHA=150` instead of the default 300): total 838 s → 583 s (−30 %), but
  fidelity drops: Hausdorff result → input median 0.37 % → 0.73 %, F-score 0.1 % median 0.897 → 0.823, F 0.5 %
  0.984 → 0.955, IoU 0.770 → 0.768. Not taken. A size field that coarsens alpha only where the input is flat (see
  "Feature-preserving shrink wrapping with adaptive alpha", CAGD 2024, a follow-up of Portaneri et al. 2022) would
  keep the fidelity, but is a change of the wrap itself, not of its parameters;
- **faster certification** (taken): the patch bound of `TriangleDeviationBounds` (`docs/SOURCES.md`): the wrap
  triangles under a reduced triangle, seen along its normal, bound the distance by their largest height over it,
  once the boundary edges of that patch show that it covers the triangle. Probe on the saved wraps: certification
  207 s → 13 s, the same accept decision on all 17;
- **faster self-intersection check of the `Reducer`**: at most about 70 s (reduction with / without the check, eg
  96373 22.6 s / 3.8 s); 73 % of it is in `TriangleHashGrid.Query`. Not done here: it needs a cheaper certificate per
  collapse (eg the patch certificate of `docs/design/SELF_INTERSECTION_PATCH_CERTIFICATE.md`), not a tuning.

Result, master `7910e06` against the branch, `BENCH_REPAIR=robust BENCH_P=2 TIMEOUT=600`, the 17 meshes
(`run.sh` per mesh as in `run_all.sh`; a second branch run after the review fixes: 137 s and 557 s, results again identical):

| | master | patch bound |
|---|---|---|
| results (triangles, Hausdorff, IoU, every `fm_*` field) | | identical on all 17 |
| `wrap.simplify`, sum | 439 s | **137 s (−69 %)** |
| `wrap`, sum | 112 s | 115 s |
| total of the 17 meshes | 838 s | **558 s (−33 %)** |
| slowest `wrap.simplify` | 96373 83 s, 229959 66 s, 1505037 56 s | 96373 33 s, 229959 15 s, 46244 14 s |

Per mesh (`wrap.simplify` master → branch, s): 106620 19.1 → 6.6, 1505037 56.1 → 10.4, 163738 11.0 → 3.1,
170991 6.4 → 1.9, 229959 65.8 → 15.2, 37010 14.2 → 5.3, 37415 11.0 → 3.6, 45561 13.2 → 4.2, 46244 33.9 → 13.6,
46542 27.2 → 8.7, 47878 18.0 → 5.5, 48950 10.4 → 4.6, 51474 28.3 → 7.8, 55928 6.5 → 3.5, 87345 14.5 → 3.8,
91138 19.8 → 6.2, 96373 83.1 → 32.7. Fidelity of the 17 (unchanged): Hausdorff result → input median 0.37 %,
input → result 2.2 %, F-score 0.1 % / 0.5 % / 1 % median 0.897 / 0.984 / 0.989, 1 %-worst min angle 2.4° to 13°,
39k triangles median. Full 400 set on the branch (`robust`, `BENCH_P=2`, 1833 s in total, `wrap.simplify` 141 s): no timeouts, and 18
meshes reach the wrap: the 17 above and 1102667, which master also wraps since #251 (`cases/robust_phases_2026-11-01_bound.csv`;
the paths before the wrap do not depend on this change). After the bounds review (thin triangles left out of the patch
bound) the 18 were run again against master (1102667 on master separately): **identical results on all 18**
(every field but the times); `wrap.simplify` of 1102667 30 s → 5 s. The patch bound is off for every other use of
`MeshHausdorffDistance` and `TriangleDeviationBounds`, so the results of the other 382 meshes cannot change. With the remaining
`wrap.simplify` time the `Reducer` (mostly its self-intersection check) is now the larger part, next to the wrap.

### Which stage repaired which mesh (`robust`, 400 set)
`analyze_paths.py results/robust.jsonl data/selection.csv [--csv out.csv] [--markdown]` sorts the meshes by the
stage of `MeshRobustRepair` that produced the result: the repair itself (clean and the same volume as the
input), the exact resolve, the solidify, or the alpha wrap (last resort, see above); then the outcome by the
strict criterion and why the earlier stages were not used. One row per mesh (category, stage, outcome, reasons,
Hausdorff, IoU, triangles, time): [`cases/robust_stages_2026-10-25.csv`](cases/robust_stages_2026-10-25.csv).
The run below is master after #47 (alpha wrap fallback), before #44 (touching edges in the exact resolve),
#49 (faster checks) and #40 (orientation seams). Update 2026-11-12: this table was not rerun; the path taken on
master of 2026-10-25 night is in the next section, the stage times of 1 November in "Time per stage" above.

Stage that produced the result, and its outcome ("deviation": Hausdorff ≥ 1 % of the diagonal):

| stage | meshes | repaired | repaired (self-int. not checked) | deviation > 1 % | volume (IoU) | self-intersections | not clean | Hausdorff median | IoU median | triangles median | time median |
|---|---|---|---|---|---|---|---|---|---|---|---|
| repair | 172 | 165 | 0 | 7 | 0 | 0 | 0 | 0.11 % | 1.0000 | 3k | 2.0 s |
| exact resolve | 122 | 80 | 0 | 42 | 0 | 0 | 0 | 0.56 % | 0.9999 | 8k | 4.0 s |
| solidify | 75 | 9 | 0 | 59 | 7 | 0 | 0 | 2.36 % | 0.9735 | 7k | 7.2 s |
| alpha wrap | 31 | 1 | 0 | 24 | 6 | 0 | 0 | 2.37 % | 0.9441 | 133k | 19.0 s |

Why the stages before were not used (meshes):

| exact resolve | meshes |
|---|---|
| repair: self-intersections | 69 |
| repair: degenerate triangles | 40 |
| repair: inside-out components | 10 |
| repair: volume differs from the input | 3 |

| solidify | meshes |
|---|---|
| repair: degenerate triangles | 32 |
| exact: volume differs from the input | 26 |
| repair: self-intersections | 22 |
| exact: not closed (winding number) | 18 |
| exact: not closed | 18 |
| exact: degenerate triangles | 13 |
| repair: inside-out components | 11 |
| repair: volume differs from the input | 9 |
| repair: not closed | 1 |

| alpha wrap | meshes |
|---|---|
| solidify: self-intersections | 31 |
| repair: degenerate triangles | 17 |
| exact: not closed | 15 |
| exact: not closed (winding number) | 10 |
| repair: self-intersections | 6 |
| exact: degenerate triangles | 4 |
| repair: inside-out components | 4 |
| repair: volume differs from the input | 4 |
| exact: volume differs from the input | 2 |

Stage per defect category (meshes; in brackets: repaired):

| category | meshes | repair | exact resolve | solidify | alpha wrap |
|---|---|---|---|---|---|
| broken:Closed | 60 | 30 (29) | 9 (7) | 17 (1) | 4 (0) |
| broken:Edge manifold | 60 | 20 (19) | 26 (19) | 10 (1) | 4 (1) |
| broken:No degenerate faces | 60 | 28 (26) | 22 (16) | 5 (0) | 5 (0) |
| broken:No duplicated faces | 60 | 18 (18) | 24 (15) | 13 (2) | 5 (0) |
| broken:PWN | 60 | 20 (18) | 21 (12) | 14 (1) | 5 (0) |
| broken:Vertex manifold | 60 | 19 (19) | 17 (9) | 16 (4) | 8 (0) |
| clean | 40 | 37 (36) | 3 (2) | 0 (0) | 0 (0) |

Reading: the repair alone gives 165 of the 255 repaired meshes (most clean controls and meshes that are only
open); the exact resolve adds 80 and keeps the geometry (Hausdorff median 0.56 %). The solidify and the alpha
wrap make every remaining mesh closed and free of self-intersections, but remesh it: about 2.4 % deviation in
the median, so they rarely meet the strict criterion. Their inputs are mostly meshes the exact resolve cannot
take: not closed in the winding number sense, or whose resolved solid differs from the input's.


### `robust` on master of 2026-10-25 night (both selections)
Master of 2026-10-25 night (`56a8ed5`), with the changes merged since `a66049b`: among them the exact resolve
before the solidify, the alpha wrap as the last resort (#47) and the faster checks (#49). Before: the holdout run above (build `a66049b`). Same machine, `BENCH_P=2
TIMEOUT=300`. The large meshes of the first selection were not rerun.

| | holdout before | holdout now | first selection now |
|---|---|---|---|
| **repaired** | 217 | **256** | **258** |
| clean¹ + no exact self-intersections | 367 | 399 | 399 |
| meshes with exact self-intersections | 33 | 0 | 1 |
| large meshes repaired | 8/30 | 13/30 | – |
| median / p90 / max repair time | 4.1 s / 15.5 s / 150 s | 1.95 s / 10.0 s / 92 s | 1.96 s / 10.2 s / 57 s |
| sum of repair times | 2991 s | 1782 s | 1731 s |

- Both selections agree within 2 meshes. The holdout selection was used while developing #49, so the
  first selection is the cross-check here: no sign of overfitting to either.
- No crashes or timeouts; all meshes closed.
- The size-independent outliers are gone: 78968.stl 150 s → 2 s, 49998.stl 118 s → 3 s.
- Path taken (holdout / first selection) and median time:

  | path | holdout | first | median (holdout) |
  |---|---|---|---|
  | repair kept | 174 | 172 | 0.67 s |
  | exact resolve | 130 | 133 | 2.7 s |
  | solidify | 73 | 69 | 6.5 s |
  | alpha wrap | 23 | 26 | 22 s |

- The alpha wrap cases now take a third of the total time (659 s holdout, 603 s first selection): each
  first runs the exact resolve and the solidify, which are discarded (113906.stl: 11 s exact, 66 s
  solidify, 12 s wrap). Deciding earlier that the solidify will fail is the next lever.

### Effect of the faster checks (#49) alone
A/B on the same machine, one build after the other: master before #49 (`8e98439`) against the #49 branch
(`c5cf323`, the same master plus the speedups), `robust`, `BENCH_P=2`, `TIMEOUT=300` (large meshes 900).
What #49 changes, all with the same results except where noted:
- volume check: `MeshRepairMetrics.VolumeIoUAtLeast` classifies the samples in doubling rounds and stops
  once a Wilson interval (z = 4) lies on one side of `MinVolumeIoU` (all samples near the threshold);
- exact resolve: plane sides and `orient3d` along the classification rays of `ExactMeshBoolean` decided in
  doubles with error bounds, exact only where the filter cannot decide;
- reduction with `PreventSelfIntersections`: hierarchical `TriangleHashGrid`, each triangle reported once
  per query and only if its box overlaps (before: about 196 candidates per query, mostly duplicates);
- fast winding number: cache in arrays, leaf triangle corners contiguous (same values, about 25 % faster);
- `HasSelfIntersections` stops at the first pair (`NotCleanReason` only needs yes/no).

| | holdout before | holdout after | first selection before | first selection after | holdout large before | holdout large after |
|---|---|---|---|---|---|---|
| repaired | 253 | 253 | 254 | 254 | 13/30 | 13/30 |
| clean¹ + no exact self-intersections | 375 | 375 | 369 | 370 | 20 | 20 |
| sum of repair times | 2665 s | **1600 s** | 2450 s | **1551 s** | 1237 s | **627 s** |
| median repair time | 4.06 s | **1.89 s** | 3.85 s | **1.91 s** | 14.8 s | **10.0 s** |
| p90 / max | 13.9 s / 168 s | 9.3 s / 78 s | 11.2 s / 65 s | 8.9 s / 46 s | 67 s / 550 s | 51 s / 129 s |
| solidified meshes: sum | 1514 s | 1104 s | 1227 s | 956 s | 967 s | 443 s |

- Per mesh the time halves (median ratio 0.50 on both selections, 0.79 on the large meshes). The slowest
  meshes gain least: their time is in the solidify contouring, where the fast winding number is slow for CAD
  meshes with long triangles (hundreds of exact solid angles per query); the slowest 10 % now take 48 %
  of the time (before 42 %).
- Largest gains: 247516.stl (large) 550 → 70 s, 113906.stl 168 → 78 s, 1313553.stl 88 → 40 s (reduction
  50 → 19 s), 270401.stl 64 → 16 s, 1514500.stl 36 → 10 s (exact classification 17.7 → 2.9 s).
- No mesh of the holdout selection takes another path. On the first selection two do: 79020.stl flips
  between the solidify and the exact resolve from run to run already before #49 (`MeshAutoRepair` is not
  deterministic there); 45561.stl was accepted after the exact resolve because the volume check decided
  before any sample had hit the (tiny) input solid, fixed on master since (bfb1b0a: no early answer
  without an input sample).
- The losses are 0.2–1.4 s per mesh on solidified meshes, within the run-to-run noise of the solidify.

## Analysis building blocks (`BENCH_REPAIR=analysis`)
`AnalysisBench.cs` runs `MeshWallThickness`, `MeshDeviation` and `PrimitiveFit3` on the inputs as they are
(no repair). `BENCH_ANALYSIS=thickness,deviation,fitting` picks the parts. Thingi10K has no reference
values, so the run records robustness (exceptions, timeouts, NaN shares, times) and checks invariants that
hold for any input:

| Check | Building block |
|---|---|
| inscribed ball ≤ ray, per triangle | wall thickness (Ray, InscribedSphere, ShapeDiameter up to 50k triangles) |
| deviation of a mesh to itself is 0 | deviation |
| pseudo-normal sign = winding number sign, 2000 random points of the box | deviation |
| largest vertex deviation ≤ certified Hausdorff bound, against a copy reduced to half | deviation |
| every inlier within the threshold; same result twice; same quality for the input rotated by 37° | fitting (plane, sphere, cylinder, cone on ≤ 20k vertices, threshold 1e-3 × diagonal) |
| the same relative values in mm, in meters (×0.001) and far from the origin (geo) | all |

### Found and fixed
Each fix has a unit test that fails on the code before the fix.
- **Inside-out meshes:** 2 of the 40 clean meshes are inside out as a whole: 47–97 % of their rays left
  through front faces (NaN), and the two signs disagreed on up to 72 % of the points. Inside-out closed
  components and inside-out meshes are now taken as flipped (`OrientInvertedParts`). The winding number
  sign uses |w| > 0.5.
- **Unit dependence 1:** on 36 meshes the NaN share changed between mm and meters. Coincident faces of
  touching parts are hit at the same t up to rounding, and the scale 0.001 is not exact in binary, so the
  entering face could win over the face the ray leaves through. Hits within a tolerance now count as the
  same distance, and of those the face the ray leaves through wins.
- **Unit dependence 2:** degenerate triangles (edges of 1e-15) have normals that are rounding noise. Below
  1e-12 diagonal² of area they get no value and do not count as walls. The vertex normal no longer
  compares its length with the absolute `MathUtil.ZeroTolerance` (`MeshAnalysisNormals`).
- **Fit depended on the rotation:** on 18 of 206 meshes, a fit of the rotated input reached another
  quality. RANSAC depended on which of several nearly equal samples won. Changes:
  - LO-RANSAC: every new best is refined by least squares on its inliers. This helped in the first
    configuration (11 of 17 checked meshes became stable). In the final one it helps little; see the table
    below.
  - The better model was often a sphere or cylinder of huge radius, or a flat cone, imitating the dominant
    plane. New limits `MaxRadius` (10 × diagonal) and `MaxConeAngle` (88°). Candidates beyond them are
    counted in `RejectedByLimits`.
- **Fit missed small structures:**
  - Spheres from 4-point samples ran into `MaxIterations` (9 of 12 cases). With normals, every other
    sample is now 2 points with normals.
  - The test that a sample's own points are inliers threw away rough candidates from noisy vertex normals.
    Removed.
  - Instead, a bail-out pre-test on 500 fixed random points keeps the time down (Capel 2005), and the
    local optimization uses at most 2000 inliers.

  Over the 400 meshes: better / worse by more than 1 % of the points, and how often the rotated input
  reaches another quality. "first" is the version with the sample test and 4-point spheres; "now, LO off"
  is `LocalOptimization = false`.

  | | now vs first: better / worse | now, LO on vs off: better / worse | rotated differs: first / LO off / LO on | median time: first / LO off / LO on |
  |---|---|---|---|---|
  | plane | 26 / 4 | 3 / 4 | 0 / 0 / 0 | 52 / 144 / 148 ms |
  | sphere | 131 / 28 | 32 / 15 | 12 / 21 / 27 | 51 / 139 / 145 ms |
  | cylinder | 113 / 43 | 46 / 42 | 23 / 16 / 29 | 37 / 108 / 94 ms |
  | cone | 89 / 21 | 52 / 44 | 16 / 16 / 23 | 250 / 298 / 320 ms |

  - The gain over the first version, and the extra time, come from the sample changes (2-point spheres, no
    sample test).
  - LO-RANSAC costs about the same time (median −13 % to +7 % per primitive). It gives somewhat better models, but a rotated input reaches another quality a
    little more often. It stays on by default (`LocalOptimization`).
- **Tried and dropped:** localized sampling (Schnabel et al.: the other points of a sample near the first).
  It finds some small part quickly and then stops, and as it depends on a grid it is not rotation
  invariant: rotated quality differed on 16 of 17 checked meshes instead of 6.

### Results (400 set, final run, master of 2026-10-26 with #97)
- **No exceptions or wrong results; every invariant holds:**
  - inscribed ball ≤ ray everywhere, with the same NaN pattern (master's separation angle fix);
  - self deviation 0;
  - no bound violated (397 of 397 reductions);
  - every fit deterministic and its inliers within the threshold.
- **Timeouts:** 3 meshes exceed the 120 s budget of the whole analysis. Each fit runs three times
  (normal, determinism, rotated), and on these meshes (44k–93k triangles) a cylinder or cone fit takes
  9–16 s. Alone they finish in 73–112 s.
- **Median / p95 time per mesh:**
  - Ray 0.4 / 1.3 s, InscribedSphere 0.5 / 5.2 s, ShapeDiameter 1.0 / 6.6 s;
  - deviation with the certified bound 0.3 / 1.4 s;
  - fits 0.1–0.4 / 0.9–3.1 s.
- **Fit results:** 6 fits end in `RejectedByLimits` (1 sphere, 2 cylinders, 3 cones), 4 in `Failed`.
- **NaN shares:** the median ray NaN share is 0.3 %. It is above 10 % on 63 meshes, all open or
  self-intersecting (the clean ones stay below 1 %); open meshes are never flipped.
- **Sign disagreement:** pseudo-normal and winding number disagree on more than 1 % of the points on 70
  meshes, all broken ones (holes, self-intersections). On clean meshes there are at most 1.8 %
  disagreements, from self-intersections.
- **Rotated input:** the quality of the rotated fit differs by more than 1 % of the points on 0 (plane),
  27 (sphere), 29 (cylinder) and 23 (cone) meshes. These are mostly ties between equal features, or small
  structures (5–10 % of the points) whose vertex normals are too noisy for the minimal samples at the
  strict threshold.
- **mm vs meters:**
  - Thickness and NaN shares are identical except on 100040: 3 triangles of a mesh without a defined
    inside, whose rays pass exactly through edges of self-intersecting regions.
  - 702409 and 702413, which differed before, now agree: master's `FindInvertedComponents` nesting test
    no longer depends on the unit.
  - ShapeDiameter differs on 14 meshes. The SDF jumps where rays graze a wall.
  - The fits differ on 0–7 meshes per primitive: ties under rounding, as for the rotation.
- **geo (offset 5e6):**
  - Before the copy at the origin, `DMeshAABBTree3`'s float boxes (rounding 0.3 at 5e6) made the analysis
    twice as slow (median 11.1 s vs 5.4 s per mesh, 29 timeouts), with up to 30 % of the NaN pattern
    differing.
  - Now ray and inscribed-ball thickness and their NaN shares are identical to the origin on all meshes,
    with the same 3 timeouts and about the same time (median 6.2 s vs 5.7 s).
  - ShapeDiameter differs on 13 meshes and the fits on 0–9, as for meters.
  - The sign agreement differs on 8 meshes, by points near holes.

## Lost components check (`MeshRobustRepair.CheckLostComponents`, off by default)
`MeshRepairMetrics.LostComponents` finds input components whose solid a result lost. The volume IoU check does not notice such parts when they are below 1 % of the volume (eg a screw of an assembly). When the check is on, a repair result (clean or not) or exact resolve that lost a part is rejected, and the fallbacks start from the input. The table shows its effect on `robust` (400 + 30 set, `BENCH_LOST_COMPONENTS=1`). Base is master d5eeda1. "Meshes changed" counts meshes that ended at a different stage or with a different repaired outcome than the base.

| variant | meshes changed | of those repaired (base → with check) |
|---|---|---|
| all components judged (first version) | 29 | 15 → 9 (all 430: 283 → 276) |
| closed components only, box diagonal ≥ 1e-3 of the input's | 3 | 15 → 14 |

- **First version:** most rejections came from open fragments, such as single soup triangles. Next to them the input's solid is the solid of the parts around them, and the result does not reproduce that. The fallbacks then started from the open input: the exact resolve failed with "not closed (winding number)", and the mesh was solidified instead.
- **Closed components only:** three repairs are still rejected. In each, a nested closed part (a part inside another one) was oriented by the repair as a cavity, and the input reference treats it as solid. The fallbacks from the input were worse for 105335 (repaired before, not repaired after). For 1017012 and 67785 the outcome did not change.
- **Conclusion:** the check found no lost part on Thingi10K. It is off by default and meant for inputs with separate small parts.
- **Method:** only the 29 meshes changed by the first version were rerun with the second. The second version judges a subset of what the first judged, so it can change no other mesh. All runs used `BENCH_P=2` on the same machine.

## Alpha wrap result check and box retry (#110)
`MeshAlphaWrap` now checks its result before it reports Success. The result must be closed, have no bowties and no box corners. If the check fails, the wrap runs once more with a slightly different margin on each side of the box (`Counts["box_retries"]`). Rejected Steiner points are counted per rule (`rejected_rule1`, `rejected_rule2`). `wrap` mode, 400 set, base master d5eeda1, `BENCH_P=2`:

| | master | box with different margins on all sides, always (first version) | same box first, retry if the check fails (merged version) |
|---|---|---|---|
| Success | 400 | 399 (286985: box corner on the result, from the manifold step) | 400 |
| results different from master | | most (other box) | none (no retry needed) |
| Hausdorff both < 1 % | 44 | 46 | 44 |
| meshes with rejected rule 1 points | 3 (99911: 1835, 1681235: 5, 702413: 1) | 2 (99911: 2090, 1681235: 24) | as master |

- Synthetic sweep (spheres, boxes, a cylinder, soups; alpha = diagonal / 5 to / 50; 84 wraps): master reported Success with box corners on the result for 2 of them (a unit sphere, alpha = d/10 and d/15). The merged version retries those 2 and gets results without box corners.
- `robust`: the 25 meshes that reach the wrap fallback give the same results as before.
- Rejected rule 1 points with Success stay possible, as on master (99911). They are counted. The result still encloses the input and does not cross it, but it can come closer to the input than the offset there.
- I also tried exact circumcenters for nearly flat cells. They did not change the rejections on these meshes, so they are not included.

### Wrap fallback without the discarded solidify post-processing (`robust`, both selections)
Meshes that end in the alpha wrap ran the whole solidify first, including its cleanup and reduction, only to
discard the result for its self-intersections. Measured on the 191 meshes that `robust` solidified or wrapped
(both selections, contour checked before and after each post-processing step): all 49 discarded solidifies
already self-intersect in the raw contour, and of the 142 kept ones only one does (56107.stl, whose 4
intersecting pairs the reduction happened to remove; the result misses the strict criterion either way, Hausdorff
4.6 %). No cheap criterion before the solidify separated the two groups: the self-intersections of its input,
the reason the exact resolve failed and the hidden gap counts of the coarsest contour all overlap.

So `MeshWindingNumberSolidify.StopIfSelfIntersecting` (set by `MeshRobustRepair` when it wraps on
self-intersections) checks the raw contour and, if it self-intersects, skips the cleanup and the reduction; the
alpha wrap follows right away (`FinishPostProcess()` completes the solidify if the wrap fails). The check is free
where the dual contouring has already verified its contour (`DualContouring.SelfIntersectionFree`, it resolves
self-intersections and stops when an exact pass finds none): of the 141 kept solidifies, 6 needed the explicit
check (non-manifold fills or unresolved pairs), 2.6 s in total.

`BENCH_P=2 TIMEOUT=300`, both selections run at the same time on a 4-core machine (so the times are about 1.5×
those of a single run), master `d545c60` before, this change after:

| | first selection, before | after | holdout, before | after |
|---|---|---|---|---|
| repaired | 258 | 258 | 256 | 256 |
| clean + no exact self-intersections | 399 | 399 | 399 | 399 |
| path: repair / exact / solidify / wrap | 172 / 133 / 69 / 26 | 172 / 133 / 69 / 26 | 174 / 130 / 73 / 23 | 174 / 130 / 72 / 24 |
| wrap cases (meshes wrapped before): total time | 974 s | 853 s (−12 %) | 1011 s | 866 s (−14 %) |
| ... median | 30.0 s | 26.0 s | 35.0 s | 30.5 s |
| ... of it cleanup + reduce of the solidify | 110 s | 0 s | 122 s | 0 s |
| solidify cases (solidified before): total time | 778 s | 761 s | 872 s | 896 s |
| all 400: total time | 2723 s | 2599 s (−4.6 %) | 2678 s | 2572 s (−4.0 %) |

The only changed path is 56107.stl (solidified before, wrapped now; Hausdorff 4.6 % → 6.4 %, IoU 0.983 →
0.959, neither repaired). The solidify-case times differ within the noise of the shared machine (the holdout
total includes 56107.stl). The raw contour remains the larger part of the remaining wrap-case time (439 s and
463 s of the solidify, wrap 279 s and 284 s); avoiding it would need a predictor before the contouring, which
the data above does not offer.

Rerun after merging master `a8c9f8d` (safe rounding of the exact output, `MeshRoundingRepair`), which sends more
meshes through the exact resolve and fewer to the wrap; same setup, master before, this change after:

| | first selection, before | after | holdout, before | after |
|---|---|---|---|---|
| repaired | 270 | 270 | 266 | 266 |
| clean + no exact self-intersections | 399 | 399 | 395 | 395 |
| path: repair / exact / solidify / wrap | 171 / 156 / 53 / 20 | 171 / 156 / 53 / 20 | 174 / 160 / 51 / 14 | 174 / 160 / 49 / 16 |
| wrap cases (wrapped before): total time | 679 s | 603 s (−11 %) | 467 s | 398 s (−15 %) |
| ... of it cleanup + reduce of the solidify | 77 s | 0 s | 65 s | 0 s |
| all 400: total time | 2724 s | 2629 s (−3.5 %) | 2371 s | 2298 s (−3.1 %) |

113906.stl times out (300 s) before and after (holdout; counted as not repaired). Two more meshes whose contour
self-intersects but whose reduction removed the intersecting pairs are wrapped now instead of solidified:
112854.stl and 99736.stl (holdout). Neither is repaired before or after (Hausdorff 8.8 % and 3.4 % solidified),
but the wrap fits their winding number solid worse (IoU 0.958 → 0.421 and 0.993 → 0.512; Hausdorff 8.8 % → 1.3 % and
3.4 % → 4.8 %). Together with 56107.stl that is 3 of about 150 solidified meshes per two selections
where stopping early gives up a cleaner (though still not repaired) solidify.

### Is the wrap fallback still needed? With and without it, on the former wrap cases
The 32 meshes of both selections that an earlier run (before #44, #49, #40) wrapped, `robust` on master `e30ee26`
with and without `BENCH_WRAP_FALLBACK` (`BENCH_P=2`). 17 of them now go through the exact resolve; 13 are still
wrapped. Without the wrap, these 13 are returned with 6 to 7944 exact self-intersections:

| 32 former wrap cases | without wrap | with wrap |
|---|---|---|
| clean + no exact self-intersections | 19 | 31 (+1 not computed, > 300k triangles) |
| repaired (strict criterion) | 5 | 5 |

The wrap stays on as the last resort: it repairs none of them in the strict sense (its deviation is about the
offset plus what it wraps over), but it turns 12 self-intersecting results into clean ones.

### Simplifying the wrap result (`MeshRobustRepair.SimplifyAlphaWrap`)
The wrap has triangles of about alpha everywhere, also on flat regions: median 160k triangles on the 13 cases above.
`SimplifyAlphaWrap` (default on) reduces it (quadric error up to (offset / 2)², no collapse that creates a
self-intersection) and keeps the result only if it is clean and a one-sided Hausdorff upper bound certifies it
within half the offset of the unsimplified wrap, so that it stays about half an offset outside the input; otherwise
the unsimplified wrap is the result (`AlphaWrapSimplified`). `BENCH_WRAP_SIMPLIFY=0` turns it off;
`robust_wrap_tris` is the triangle count of the unsimplified wrap. The 13 wrapped meshes on master `42f53be` (with
#145) plus this change, 2 in parallel:

| 13 wrap cases | not simplified | simplified |
|---|---|---|
| triangles, median (max) | 160k (415k) | 34k (170k) |
| triangles / not simplified, median (p10, p90) | | 0.29 (0.13, 0.66) |
| simplified wrap accepted | | 13 of 13 |
| Hausdorff to the input, median | 2.20 % | 2.20 % (largest change 0.014 points) |
| IoU, median | 0.769 | 0.769 (largest change 0.002) |
| clean + no exact self-intersections | 12 (+1 not computed, > 300k triangles) | 13 |
| time per mesh, median (max) | 33 s (50 s) | 55 s (141 s) |
| ... of it the simplification, median (max) | | 24 s (101 s) |

Two earlier versions on the same 13 meshes (master `3d58441`):
- Certifying every collapse (`Reducer.MaxDeviation` = offset) took 10 to 30 times longer than the
  self-intersection guard and changed no triangle count (46244.stl: 15356 triangles either way, 176 s vs 14 s):
  median 159 s per mesh, one timeout at 900 s. Checking the whole result afterwards is enough.
- A bound of a full offset gives fewer triangles (median 30k; 46244.stl 15k instead of 22k), but the simplified
  wrap can then reach the input (the wrap lies only about one offset outside it), and on 87345.stl the quadric
  underestimated the distance (2.5 offsets, rejected by the check).

Retry of an uncertified simplification in two stages (#747, 2026-11-13): first with `Reducer.SampleDeviation` (the
centroid and edge midpoints of each new triangle within half the distance of the unsimplified wrap: a sampled filter,
not a certificate; the certification still decides), then, only if that is not certified either, with
`Reducer.MaxDeviation` (#763). `wrappipe`, `BENCH_FIDELITY=0`, the 5 wraps of the 800 sample whose first pass is not
certified plus 30 that are (seed 747), master `cbb96ad` vs the change: the 30 give the same output bit for bit (time
sum x1.012); the 5 all certify in the sampled stage:

| mesh | pipeline before | after | triangles before | after |
|---|---:|---:|---:|---:|
| 175914 | 84.8 s | 29.3 s | 114,202 | 114,276 |
| 42179 | 49.2 s | 19.4 s | 101,804 | 101,886 |
| 64891 | 14.2 s | 8.8 s | 65,072 | 65,072 |
| 67121 | 26.1 s | 8.1 s | 39,172 | 39,188 |
| 69259 | 30.3 s | 14.4 s | 49,904 | 49,970 |

The same sampled guard in the first pass was discarded: median pipeline +9.2 %, simplification +24 %, every output
changed.

## Alpha wrap quality pass (`MeshRobustRepair.AlphaWrapQualityPass`, stage 7b)

The simplified wrap keeps slivers: the `Reducer` stops at needles and caps of about 1.7 degrees.
`AlphaWrapQualityPass` (off by default since Alpha Wrap 2.0, see below; `BENCH_WRAP_QUALITY=1`) improves its triangles with flips, tangential moves, cap flips and cap splits
(at most 5 % more triangles). Every operation is kept only if:
- each new triangle is certified within 0.95 of half the wrap offset of the unsimplified wrap (`IsWithin` with the
  patch bound);
- it creates no self-intersection (exact test);
- it keeps the mean normal deviation from the unsimplified wrap within 0.1 degrees of the triangles it replaces.

The result is used only if it is clean and certified within half the offset, like the simplification. The design,
the gates, the variants tried (including the discarded ones) and the literature are in
[docs/design/ALPHA_WRAP_QUALITY.md](../../docs/design/ALPHA_WRAP_QUALITY.md).

The angle diagnostics of the result are in `AlphaWrapMinAngleDegrees`, `AlphaWrapMaxAngleDegrees` and
`AlphaWrapShareAbove170`. They are measured, not enforced: a mesh that ends with more than 0.1 % of its triangles
above 170 degrees is kept, and only these fields show it.

Switches:
- `BENCH_WRAP_FEATURES=1` (`wrappipe`): the sharp-feature pass (`AlphaWrapFeaturePass`, `MeshRobustRepair.AlphaWrapSharpFeatures`)
  on the raw wrap before the simplification (off by default, as in the library); `features` = plane moves / crease snaps / splits / flips /
  rejected, phase `wrap.features`.
- `BENCH_WRAP_QUALITY=1`: turns the pass on (off by default, as in the library; in `wrappipe` mode it was on unless
  `BENCH_WRAP_QUALITY=0` until 2026-11-09).
- `BENCH_WRAP_THREADS=n`: threads of the simplification's partitioned reduction (0, the default: the platform's; the
  result does not depend on it).

`wrappipe` since Alpha Wrap 3.0 PR 0 (2026-11-12): the simplification gets the wrap's input as `KeepClearOf`, as
`MeshRobustRepair` does since the contact fix (#498); before, the bench left it out, so the 2.0 timings (f800 on
`runs/alpha-wrap-2`) miss its cost (about +3 %, 16 meshes; the output changes where the guard refuses a collapse).
`pipe_phases` also has the parts of each phase, keys with a `/`: `wrap/intersection`, `/touch`, `/insert`, `/carve`
(the whole carving loop) and `/trial` (the manifold-step trials of the pinch passes) for `wrap`, `wrap.pinches`,
`wrap.quality` and `wrap.pinches2`, each the time in that phase only (`wrap.intersection` / `.touch` / `.insert` stay
the totals over all four, which overlapped the pinch passes in the 2.0 split), and `simplify.reduce/setup` / `/rounds`
(the parallel rounds with their stitching) / `/last` (the serial last pass). `analyze_wrap_pipe.py` prints them as
"per phase". The Alpha Wrap 3.0 phase-1 profile with these parts: `runs/alpha-wrap-3`, `aw3/REPORT-phase1.md`.
- `BENCH_WQ="k=v,..."`: internal variant switches, applied on top of the default settings: `turn`, `follow`,
  `crease`, `worst`, `normals`, `nslack`, `nsamples`, `split`, `capflip`, `pin`, `protect`, `protectflipsonly`,
  `flips`, `moves`, `collapse`, `growth`. `default=0`, given first, resets to the pass's own settings, as for the
  variants measured before the default.
- `BENCH_FM_SEED` / `BENCH_FM_SEEDS=2,3,4,5`: the sampled measures with another seed, or again with more seeds
  (`fm_seeds`).

Scripts:
- `noise_floor.py out.json base_seeds.jsonl`: the spread per mesh and metric over the seeds.
- `paired_fidelity.py base cand --noise out.json`: the #199 gate (5 %) or, with `--noise`, the noise-aware gate:
  worse only by more than max(5 %, the spread).
- `wrap_quality_acceptance.py base cand`: the angle gates (c1) and (c2).

### Default off (Alpha Wrap 2.0, owner decision 2026-11-08)
With the simplification's quality guard (`WrapSimplifyMinQuality`, no new triangle below quality 0.3 unless it replaces
a worse one), the simplified wrap no longer has the caps the pass was made for, and the pass adds little. 30 meshes of
the 800 sample (`BENCH_REPAIR=wrappipe`, diagonal / 300, / 3000, full fidelity; the 800-mesh confirmation is in the
PR):

| | pass on | pass without moves | pass off |
|---|---|---|---|
| triangles < 0.5° / > 170° | 0 / 0 | 0 / 0 | 0 / 0 |
| p01 angle, median | 10.67° | 10.59° | 10.52° |
| max angle, median | 154.3° | 155.2° | 156.2° |
| triangles > 150° (sum) | 188 | 347 | 299 |
| F-score 0.1 % / 1 %, IoU (medians) | 0.9888 / 1.0000, 0.9818 | 0.9892 / 1.0000 | 0.9894 / 1.0000, 0.9817 |
| time, paired median | 1 | 0.83 | **0.71** |

So the pass is off by default (`MeshRobustRepair.AlphaWrapQualityPass = false`); `true` runs it as before.

### Before/after on the wrap cases (master `237b316` with #311, paired, P=2)

The 18 wrap cases of the 400 set and the 16 of the holdout. Each mesh ran without and then with the pass, back to
back. The noise floor is from 5 seeds of the baseline, re-measured for the 25 wraps that #311 changed.

| | 400 set: off | 400 set: on | holdout: off | holdout: on |
|---|---|---|---|---|
| pass result used | | 18 of 18 | | 16 of 16 |
| smallest angle, median | 1.68° | 1.96° | 1.68° | 1.90° |
| 1 %-quantile of the smallest angle (p01), median | 3.75° | 8.08° | 3.34° | 7.59° |
| triangles below 10°, median | 0.075 % | 0.024 % | 0.080 % | 0.025 % |
| triangles below 20°, median | 22.6 % | 14.6 % | 24.0 % | 14.9 % |
| triangles above 150°, median | 4.5 % | 0.83 % | 5.0 % | 0.92 % |
| triangles above 170°, median | 0.64 % | 0.05 % | 0.61 % | 0.05 % |
| largest angle, median | 175.0° | 174.9° | 175.0° | 174.9° |
| angle gates (c1), (c2) pass | | 17 of 18 | | 14 of 16 |
| noise-aware fidelity gate fails | | 6 of 18 | | 3 of 16 |
| repair time, total (per mesh: median, max) | 591 s | 1.21× (1.19, 1.77) | 1061 s | 1.07× (1.20, 2.10) |

The angle gates fail on three meshes:
- 112853 and 96306: more than 0.1 % of the triangles above 170 degrees.
- 48950: the simplified wrap of #311 already has a 0.48 degree triangle. The pass keeps its smallest angle, but
  cannot lift it.

The fidelity misses, worse/allowed (allowed = max(5 %, the spread over the seeds)):

| mesh | metric | off → on | worse / allowed |
|---|---|---|---|
| 106620 | fm_reversed_back | 0.4867 → 0.5142 | 1.13 |
| 47878 | fm_k_w1 | 2212 → 2378 | 1.50 |
| 48950 | triangles below 1° (share) | 1 → 2 triangles | 19.3 (no spread) |
| 51474 | fm_nangle_fwd | 1.163 → 1.246 | 1.43 |
| 87345 | fm_k_err | 20795 → 24011 | 1.07 |
| 96373 | fm_ecd_fwd | 0.00111 → 0.00156 | 8.0 |
| 112853 (holdout) | fm_k_w1 | 566 → 649 | 1.92 |
| 59196 (holdout) | fm_k_w1 | 898 → 945 | 1.03 |
| 79136 (holdout) | fm_h_w1 | 9.69 → 10.36 | 1.38 |

96373's feature edges: Chamfer forward 0.00111 → 0.00156, precision (0.005) 0.9885 → 0.9834, recall (0.005)
0.4273 → 0.432, length of the sharp edges of the result 23.2 → 23.6.

The pass took 26 % less time after the memo of local rejections: the passes after the first evaluated the same
rejected operations again. The memo is bit-identical on the 18 wraps. Before the memo, the pass cost 1.30× (400 set)
and 1.28× (holdout), on master before #311.

## Rejected rule 1 Steiner points in the alpha wrap: cause and fix
The cause was the oracle's triangle normals, which came from `Vector3d.Normalized`. That returns zero below an absolute length of 2.2e-16, so a small but valid triangle got no normal (99911 has 10 of them). `slab_entry` then treated every segment through the triangle's node box as starting inside the offset volume (`FirstEntry` = 0). The wrap inserted the far end of the dual edge, which lies outside the box, and the insertion was rejected (`Outside`). The facet stayed on the result and could be closer to the input than the offset.

The normals now come from `AlphaWrapOracle.Unit`, which has no absolute epsilon. A rule 1 rejection that still happens makes a Success result `Failed`. The manifold step keeps outside components with a box corner outside. Base: master 7f0f97c. `BENCH_P=2`, 400 set (`wrap`) and the 25 meshes that reach the wrap fallback (`robust`):

| | master | this change |
|---|---|---|
| `wrap`: Success | 400 | 400 |
| `wrap`: meshes with rejected rule 1 points | 2 (99911: 1835, 1681235: 5) | 0 |
| `wrap`: Hausdorff both < 1 % | 44 | 46 |
| `wrap`: IoU median / p10 | 0.924 / 0.688 | 0.924 / 0.688 |
| `wrap`: box retries | 0 | 0 |
| `robust`, 25 meshes that reach the wrap: repaired / median Hausdorff / median IoU | 1 / 1.93 % / 0.926 | 1 / 1.93 % / 0.926 |
| `robust`, all: repaired | 270 / 400, 13 / 30 | the same (the wrap runs only on those 25) |

Rule 1 rejections no longer happen on this set, so the stricter status (a Success with rejected rule 1 points is now Failed) costs nothing here. The change in how the normals are computed rounds them differently in the last bits. That changes many wrap results slightly: 275 of 400 differ in triangle count, but not in quality.

## Deterministic solidify (`WindingNumberOctree`, propagated node values)
`MeshWindingNumberSolidify` was not bit-for-bit deterministic across runs: with propagation, a node of the
winding number octree either evaluated its own fast winding number or copied a cached neighbour's, depending on
which neighbours other threads had evaluated first. The two differ in the last digits, which moved a few contour
vertices by about 1e-8 and, after the reduction, changed the triangle count (procedural thin plates at resolution
64, 2 cores: 13812 or 13828 triangles; the raw contour differed in 4 vertices in about a third of the runs). Values
that may be copied are now computed from the winding numbers rounded to integers (exact off the surface of closed,
oriented meshes), so a copy equals the node's own value.

`robust` on both selections, `BENCH_P=2 TIMEOUT=300`, both selections at the same time on 4 cores and nothing
else on the machine, master `7f0f97c` before, the change after (the first revision; the final one also no
longer allocates an array per node evaluation, which only removes work, and gives the same node values):

| | first selection, before | after | holdout, before | after |
|---|---|---|---|---|
| repaired | 270 | 270 | 266 | 266 |
| clean + no exact self-intersections | 399 | 399 | 395 | 395 |
| path changes | | 0 | | 0 |
| solidify phase, meshes that solidified (73 / 65) | 1164 s | 1164 s | 1042 s | 1085 s |
| all 400: total time | 4147 s | 4206 s (+1.4 %) | 3573 s | 3663 s (+2.5 %) |
| a second run of the same build: meshes that differ | 1 | 0 | 0 | 0 |

- Time: +1.4 % and +2.5 % in total, the solidify phase +0 % and +4 %. Two other runs of the change (one with
  other load during part of it) differed from each other by 3–5 % in total, so the difference is not clearly
  outside the noise of this machine; the change adds one rounding per evaluated node.
- The rounding does not change the results measurably: the same repaired and clean counts, no path changes; 137 of
  the 138 solidified or wrapped meshes have the same triangle count as on master (not 498458.stl).
- Two runs of the change give the same triangles, Hausdorff bounds, IoU and path on all 800 meshes. On this set
  the solidify's nondeterminism did not show up on master either: the one difference between two master runs,
  1017012.stl, is an exact-resolve result whose Hausdorff bound differs in the fifth digit. The unit tests show it
  (`AdaptiveOctreeTests.Octree_PropagatedNodeValues_DoNotDependOnTheQueryOrder`, which fails on the old code every
  time, and `MeshRobustRepairTests.Solidify_IsDeterministic`).

## Solidify bit for bit under 2^k scales
`InvarianceTests.Solidify_SameResultUnderSimilarity` found that the solidify gave different meshes for the same
input scaled by 2^10 or 2^-10 (exact in floating point), from absolute constants:
- the dual contouring's QEF compared the errors of the cell-restricted solutions with `1e-15 * (1 + |err|)`, an
  absolute tolerance for a squared length (one vertex moved by half a cell at 2^10); now
  `1e-12 * (cellSize^2 * planes + |err|)`;
- `MeshRefinerBase.TriangleQuality` was 0 when the summed squared edge lengths were below 1e-8, so on small meshes
  the reducer's `MinCollapseTriangleQuality` (used by the solidify) did nothing and the remesher's degenerate-flip
  tests were always on; and its normal-flip metric treated cross products below 2.2e-16 as zero;
- `MeshWindingNumberSolidify` and `WindingNumberOctree.Bounds` (also `MeshWindingNumberBoolean`) sized the grid
  from `CachedBounds`, which includes unused vertices: one far away gave an empty result (reported by QA).

`robust` on both selections, `BENCH_P=2 TIMEOUT=300`, both selections at the same time on 4 cores and nothing
else on the machine, master `2a455dc` before, the change after:

| | first selection, before | after | holdout, before | after |
|---|---|---|---|---|
| repaired | 272 | 272 | 270 | 270 |
| clean + no exact self-intersections | 398 | 398 | 395 | 395 |
| path changes | | 0 | | 0 |
| solidified or wrapped meshes / with another triangle count | 51 | 16 | 58 | 21 |
| ... Hausdorff (max of both directions), median | 3.67 % | 3.67 % | 4.66 % | 4.66 % |
| ... IoU, median | 0.9742 | 0.9741 | 0.9808 | 0.9808 |
| solidify phase | 660 s | 648 s | 847 s | 854 s |
| all 400: total time | 4001 s | 3993 s | 3751 s | 3694 s |

The ties in the QEF and the quality checks of small triangles now decide differently, which changes the triangle
count of about a third of the solidified meshes, but not their quality or the time. Repair and exact-resolve
results are unchanged.

## Further fidelity measures (`MeshFidelityMetrics`, `fm_*` fields)

Hausdorff distance and volume IoU decide "repaired". They do not see lost features, reversed patches, topology
changes or slivers, and they count interior faces that a repair to a solid drops on purpose as lost. Every run
now also records `gs.MeshFidelityMetrics` against the input (`benchmarks/Shared/FidelityFields.cs`; inside-out
closed components of the input reversed, and the whole input if its signed volume is negative;
`BENCH_FIDELITY=0` skips it). `analyze_fidelity.py` prints these measures as extra columns. The "repaired"
criterion stays as it is.

| Field | Measure (relative to the input's size: the diameter of its bounding sphere around the area centroid) |
|---|---|
| `fm_f_*`, `fm_p_*`, `fm_r_*` | F-score, precision (result within τ of the input), recall (input within τ of the result) at τ = 0.1 %, 0.5 %, 1 % (Tatarchenko et al. 2019); 50k area-weighted samples per mesh |
| `fm_of_*`, `fm_or_*`, `fm_outer_*` | the same against the input's **outer surface** only: where the input's winding number jumps by one (a single layer) and the rest does not enclose the point. Leaves out interior faces, nested shells, internal double walls and double-sided fins; `fm_outer_share` is the outer share of the input, `fm_outer_max` the largest sampled distance from it to the result |
| `fm_max_fwd/back` | largest sampled distance in each direction (a lower bound of the Hausdorff distance) |
| `fm_nc`, `fm_nangle_*`, `fm_reversed_*` | normal consistency (mean \|cos\| at the closest points), mean angle, share of samples within 1 % whose normals point against the other mesh's |
| `fm_ecd*`, `fm_ef/ep/er_*`, `fm_oer_*` | Edge Chamfer distance and edge F-score / precision / recall on sharp edges (dihedral > 30°, not at slivers narrower than 1e-5 of the size; Chen et al. 2022); `fm_oer_*`: recall of the input's outer sharp edges (edges inside the solid, eg of overlapping parts, left out) |
| `fm_topo_in/out`, `fm_topo_changes` | components, closed components, genus, Euler characteristic, boundary loops, bowties, discs; components lost / added, handles closed / created, boundary loops removed / added |
| `fm_q_in/out` | Verdict triangle quality: min / max angle, aspect ratio, scaled Jacobian, condition number (worst, 1 %, 5 %, median), counts outside the acceptable ranges |

They take a median of 1.5 s per mesh (max 13 s), next to 2.2 s for the Hausdorff and IoU measures.

### What they show that Hausdorff and IoU miss (`robust`, 400 set, branch 8f5fb23, `BENCH_P=3`, `TIMEOUT=300`)

274 of 400 repaired (master with #151: 273; 1102667 is repaired now, see "Deterministic hole fill").
**21 of the 274 repaired meshes** raise a flag
(`analyze_fidelity.py`). These are cases where the "repaired" criterion is satisfied but something is not right,
or at least worth a look:

| Flag | Repaired meshes | Example: what the measures see (Hausdorff max of both directions, IoU) |
|---|---|---|
| handles: genus changed, input topologically clean | 4 | 357788 (exact resolve, HD 0.56 %, IoU 0.9996): one closed component, **genus 1 → 3**: the resolve created two handles |
| parts: components lost, input topologically clean | 3 | 702409, 702413 (exact, HD 0.31 %, IoU 1.0): 18 overlapping parts → 1, genus 4 → 0; the union of overlapping parts, expected for a solid, but the outer sharp edges are only 69 % / 82 % kept (`fm_oer`) and the triangles drop from 9268 to 3748 |
| reversed: > 1 % of the result points against the input | 4 | 814760 (repair kept the triangles, HD 0.10 %, IoU 0.997): **4.8 % of the result is inside-out**. The input has a closed inside-out part, and against the raw input the result agrees everywhere, so the part kept its orientation. `FindInvertedComponents` and `NotCleanReason` no longer report it in the result (3 → 2 components). 105335 (2 inside-out parts in the input) looks the same at 2.1 % (not checked mesh by mesh). 88572: a wall 0.03 % thick moved by 0.1 %, so the closest points lie on its other side (the measure cannot tell this from a flip). 56795 (exact, 252 parts → 1): 1.4 % |
| edges: < 90 % of the outer sharp edges kept within 0.5 % | 7 | 1458679, 301927, 346287 (exact): 26 % / 28 % / 35 % of the outer sharp edges lost at HD 0.11 % / 0.96 % / 0.96 %; 72609 (solidify at 128 cells): 13 % rounded off; 39086 (kept): 13 % of very few edges |
| triangles: share with min angle < 10° up by > 1 % | 9 | 498458 (exact, HD 0.64 %, IoU 0.992): triangles 47k → 91k, **slivers 40 % → 53 %**; 1037029: 35 % → 44 %. The exact resolve's retriangulation adds slivers |
| surface: F-score 0.5 % < 0.95 | 2 | 346287 (exact): F 0.93; 45561 (wrap of an input without a solid): F 0.94 |

Three corrections were needed on real data before the measures could be trusted. All are covered by tests now:
- **Sharp edges at slivers:** a first run counted 16 repaired meshes with lost edges. Every "lost" edge lay at a
  triangle of the input with a height below 1e-5 of the size (float STL rounding tilts such slivers by tens of
  degrees). These edges are no longer sharp (`SharpEdgeMinHeight`).
- **Inside-out open inputs:** two inputs that are open and inside-out as a whole (50309, 51358) showed 100 %
  reversed against correct, outward results. The benchmark now reverses such inputs first.
- **Duplicate shells** (the review of #157): an input whose shell is there twice (winding number 0 and 2 on its
  two sides) counted as inner. 346287 had only 54 % outer sharp edges, so its edge loss was hidden. Now 97 % are
  outer, and it is flagged.

The flags are a list to look at, not a verdict. The union of overlapping parts (702409) and the genus change of
broken inputs are often what a solid repair should do. That is why the topology flags only count inputs whose
topology is defined (closed, no bowties). The reversed share, the outer edge recall, the handle count and the
sliver share are the ones that point at real defects above.

**Outer surface instead of the whole input** (the Objaverse question below): with the input-to-result
Hausdorff distance taken as the largest sampled distance (`fm_max_back`, a lower bound), 279 of 400 pass. Taken
from the outer surface only (`fm_outer_max`), 315 pass, **36 more**. The difference is only the interior and
double-sided faces of the input (its median outer share is 1.0, p10 0.87).

## Objaverse corpus (second data set)

Thingi10K holds broken 3D-print meshes. [Objaverse 1.0](https://huggingface.co/datasets/allenai/objaverse)
(Sketchfab models: game assets, scans, CAD exports) breaks differently: open shells, many separate parts,
double-sided and interior faces, inconsistent normals. `fetch_objaverse.py` downloads a reproducible selection
as a second corpus (docs/QA.md 2.7a):

```
python3 fetch_objaverse.py                      # ~620 MB: 300 objects with 500..100k faces, data/objaverse/
BENCH_DATA=objaverse ./run_all.sh robust        # writes results/objaverse/robust.jsonl
python3 analyze_fidelity.py results/objaverse/robust.jsonl
python3 analyze_paths.py results/objaverse/robust.jsonl
```

- **Selection:** dataset revision pinned (`REVISION` in the script); 4 of the 160 metadata shards and 300 of
  their objects drawn with seed 42 (`--count`, `--shards`, `--seed`).
- **Licenses:** the collection is ODC-By; every object has its own license. Only CC0 and CC-BY objects are
  selected (no NC, ND or SA). `data/objaverse/manifest.csv` lists uid, license, source URL and the
  attribution of every object. Nothing of it is committed (CLAUDE.md); results that name objects must keep
  their attribution.

**Baseline (`robust`, master 6ec47ed, `BENCH_P=4`, 120 s timeout):**

| Objaverse, 300 objects | |
|---|---|
| closed + topologically clean | 279 |
| ... and no exact self-intersections | 272 |
| **repaired** (also Hausdorff < 1 %, IoU > 0.99) | **64** |
| `timeout_or_crash` | 17 |
| repair time median / max | 9.6 s / 104 s |

The 17 are timeouts under the parallel load, not crashes: run alone with a 200 s timeout, three of four
checked finished in 50-60 s without an exception, the fourth took longer than 200 s. For comparison only (other
conditions: `BENCH_P=2`, `TIMEOUT=300`, an older master), the robust repair of the Thingi10K selection repaired
272 of 400 (above).

Per stage (`analyze_paths.py`): the first stage repaired 23 of 26; the exact resolve 39 of 136, solidify
2 of 64, alpha wrap 0 of 57. Most misses are deviation, not defects: the 97 exact-resolve results that miss
are all clean, without self-intersections and with IoU > 0.99, at a median Hausdorff distance of 2.7 %
(1.1 % to 25 %); in 82 of them the larger part is the distance from the input to the result (`hd_back`), ie
input surface that the result does not have. The likely cause was interior and double-sided faces that the
solid's boundary drops on purpose. The outer surface measures (next section) confirm it for most of them.

### With the outer surface measures (branch 8f5fb23, `BENCH_P=3`, `TIMEOUT=300`)

Same 300 objects, robust repair, `fm_*` fields (section "Further fidelity measures"). 65 repaired, one more than
in the baseline above (master with #151), and 5 `timeout_or_crash` (17 above at `BENCH_P=4`, 120 s):

| Objaverse, 300 objects | |
|---|---|
| repaired (certified Hausdorff < 1 % both ways, IoU > 0.99) | 65 |
| ... with Hausdorff input→result sampled from the whole input (`fm_max_back`) | 72 |
| ... sampled from the input's **outer surface** only (`fm_outer_max`) | **121** (+49) |
| outer share of the input: median / p10 | 0.94 / 0.58 (Thingi10K: 1.0 / 0.87) |
| F-score 1 %: against the whole input / its outer surface, median | 0.995 / 1.0 |

The baseline's misses: 119 results are clean, without self-intersections and with IoU > 0.99, but not
repaired. In 94 of them the input→result direction dominates. 56 of these 94 pass once only the outer surface
counts. The outer share of their inputs has a median of 0.91 and a p10 of 0.63: those were interior and
double-sided faces, not losses. The other 38 also miss from the outer surface. 14 of them miss in the
result→input direction as well, so they are real deviations.

Remaining reasons under the outer surface criterion (295 objects with a result, counted once per combination;
"outer" = the sampled outer surface distance is ≥ 1 %; 4 objects without any outer surface count as passing here
and as failing in `analyze_fidelity.py`):

| failing | objects |
|---|---|
| IoU only | 33 |
| result→input Hausdorff only | 31 |
| outer + IoU | 44 |
| outer only | 20 |
| result→input + outer (+ IoU) | 34 |
| other (result→input + IoU, not clean, self-intersections) | 8 |

The IoU uses the input's winding number solid, which the same interior faces also distort. That would be the
next measure to restrict to the outer surface. (Measured in the next section: it is not the cause.) Of the 65 repaired objects, 18 raise a flag: 15 the sliver share,
3 the reversed share and 3 the outer edge recall. So on this corpus too the flags list cases to look at, they do
not change the count.

### Volume IoU against the outer faces, curvature (`fm_oviou`, `fm_h_*`, `fm_k_*`; branch `claude/phase4-metrics`)

Same 300 objects, robust repair, `BENCH_P=3`, `TIMEOUT=300` (20 `timeout_or_crash` rerun once, 10 left; 4 objects
of the first part rerun after the change of the orientation rule). `fm_viou` is the IoU against the input's winding
number solid (as `iou`, with the benchmark's orientation of the input: `|fm_viou - iou| > 0.02` for 6 objects),
`fm_oviou` against the solid of the input's outer faces only (`MeshFidelityMetrics.OuterVolumeIoU`: faces that are
not outer by the `OuterSurface` rule removed in rounds, innermost first).

| Objaverse, 300 objects | |
|---|---|
| repaired (certified Hausdorff < 1 % both ways, IoU > 0.99) | 65 (as above) |
| ... with the IoU against the outer faces' solid instead | **65** (none gained, none lost) |
| repaired with the Hausdorff input→result sampled from the outer surface (`fm_outer_max`) | 121 |
| ... and the IoU against the outer faces' solid | **115** (none gained, 6 lost) |
| `fm_oviou` vs `fm_viou` (284 objects with both) | within 0.01: 221, lower: 53, higher: 10; median difference 0 |
| clean results within the outer surface Hausdorff bound: IoU ≤ 0.99 / outer faces' IoU ≤ 0.99 | 32 / 38 of 153 |

**The IoU misses are not caused by interior faces.** The 32 results that miss only by the IoU differ in real volume:
20 of them miss 25-99 % of the input's solid (`iou_missing`), 15 add more than 5 % to it (`iou_extra`), and for 29 the
outer faces' solid gives the same IoU (within 0.005) or a lower one. Where
it is lower, removing the faces that are not outer opens the shells that the repair closes with them: the 6 objects
lost above keep 37-91 % of the input's area as outer faces (`fm_outer_face_share`) and their outer IoU drops from
0.99-1.0 to 0.62-0.98. So the winding number IoU stays the criterion; the outer faces' IoU is reported as a field.

Cost: the metrics (`fm_ms`) take a median of 7.2 s per object. The outer face classification needs 3 rounds or fewer
for 157 objects and more than 16 for 32. Two objects stop at 64 rounds without converging (`fm_outer_converged`), and
the slowest takes 189 s (63 s with the first version, which classified the faces in a single round but lost outer
faces under stacks of interior layers).

Curvature (`MeshCurvature`, Meyer et al. 2003; H * size, K * size²), medians over all / repaired: mean curvature
error 14.1 / 3.4, its distribution distance (W1) 11.1 / 4.3, mean |H| * size of the input 12.6 / 9.3. Values do not
change any criterion here; the remesh and terrain benchmarks show what they separate (benchmarks/RemeshBenchmark,
benchmarks/TerrainBenchmark READMEs).

## Re-evaluation with the fidelity measures (findings of #157)

Targeted subsets only, master after #157. Each item gives what the measures show, the stage where it happens, and
whether an earlier decision would flip.

**357788: genus 1 → 3 (exact resolve).** The input is closed, genus 1, with 1800 self-intersecting pairs. The
first stage leaves 83 pairs; `ExactMeshBoolean.Resolve` of that result gives genus 3, with or without safe rounding.

- The whole change (Δχ = −4) comes from one of the 6 intersection clusters: a crumpled region that in the input
  has 622 intersecting pairs and 30 folded edges within 10 mm. The repair leaves 8 folds and coplanar flaps folded
  flat onto each other (normal angle 0° / 180°).
- The exact union keeps the thin pockets (winding number 0) between the fold layers. Each one open at both ends is a
  tunnel. The resolve of the raw input has genus 25.
- This is not the assembly at non-manifold edges: no non-manifold triangles, and the 3 split touching points raise χ.
- `MeshMinimizer` does not apply: the resolve needs a closed input, and every triangle it removes opens the mesh.
- Options, not done here: a genus check after the exact resolve (as a reason or a fallback), or flattening folds
  before it.

**814760, 105335: "inside-out" result parts.** The results are right. The input's reference was wrong:
`FindInvertedComponents` let only closed components enclose, so the cavity of a body with a few boundary edges
counted as an inverted part. VolumeIoU's reference and the exact resolve or solidify of the input then filled it.
Fixed in #170 (open bodies can take back an "inverted"). 6 of 400 inputs change, and the IoU of 814760 / 105335 /
76966 goes from 0.994-0.997 to 1.0.

**498458: slivers from 40 % to 53 % (exact resolve).** The union of 1330 overlapping components retriangulates
along every intersection curve: right after the resolve, 63 % of 111k triangles have a min angle below 10°. The
later cleanup collapses part of them (53 % of 91k). The surface stays (F-score 0.1 % 0.93, outer edge recall 1.0).
This is the cost of the exact path, not a defect. A remesh restricted to the triangles next to the intersection
curves would be the remedy; no default changes.

**Sharp edge loss of 26-35 % (exact path).** Stage by stage (outer edge recall at 0.5 %):

| mesh | first stage vs input | resolve vs first stage | robust vs input |
|---|---:|---:|---:|
| 1458679 | 0.741 | 0.997 | 0.740 |
| 301927 | 1.000 | 0.738 | 0.719 |
| 346287 | 1.000 | 0.641 | 0.652 |

- 1458679 loses its edges in `MeshAutoRepair` (with `PostRepairCleanup`), before the resolve; the step is not
  narrowed down yet.
- 301927 and 346287 lose them in the union of their 12 and 150 parts. Where parts lie flush against each other, the
  union is flat and the contact edges go legitimately. The outer edge test cannot tell those from lost features
  (they lie on the outer surface).
- Neither the wrap nor its simplification nor a remesher is involved.

**Earlier default decisions:**

| decision | with the new measures | flips? |
|---|---|---|
| #149 `SimplifyAlphaWrap` (on) | 17 wrap results with and without it: medians F-score 0.1 % 0.8967 / 0.8972, F 0.5 % equal, normal consistency 0.9588 / 0.9587, outer edge recall 0.954 / 0.956, Edge Chamfer 0.0023 / 0.0024, Hausdorff equal, at a quarter of the triangles (39k / 152k). The price is triangle quality: the 1 %-worst min angle drops from 16.2° to 3.8°, the scaled Jacobian from 0.32 to 0.08 | no: same fidelity at a quarter of the triangles; a wrap result is a fallback, not a quality mesh. A quality-aware simplification (min angle bound) would remove the cost |
| #147 relative tolerances (on) | in mm (diagonal about 100) the relative tolerances are the old absolute ones, so no measure changes; the gain is for other units (#147: 47 → 6 path changes in metres) | no |
| #151 deterministic hole fill | changes only the hole triangulation (62 meshes with another triangle count, Hausdorff and IoU medians unchanged); nothing the new measures look at changes beyond noise | no |
| #158 `Remesher.MinTriangleQuality` (opt-in, off) | `RemeshQualityBenchmark` with the `fm_*` fields (temporary, not committed), off / on: **gears** (18) F 0.1 % 0.981 / 1.000, edge precision 0.844 / 1.000, normal consistency 0.994 / 1.000, no case worse; **primitives** (150) F 0.962 / 0.965, but the 1 %-worst min angle 31.0° / 28.7° and 13 cases with lower edge precision; **tubes** (24, ill-posed: target 5-32 x the wall) worse with it: F 0.053 / 0.038, edge recall 0.37 / 0.29, 12 cases with more reversed normals | not by these numbers alone: on clearly helps CAD-like parts and hurts the ill-posed thin walls. A default for `g3cli remesh` on CAD inputs is worth a decision by the owner. Decided later with the full fidelity run: `g3cli remesh` defaults to 0.2, the library stays at 0 (benchmarks/RemeshQualityBenchmark, Decision) |

## Deterministic hole fill (`RemesherPro` queue order)
57312.stl gave 35796 or 35850 triangles from run to run (about one process in five). `MeshAutoRepair`'s hole
filling (`MinimalHoleFill`) remeshes the fill with `RemesherPro`, whose parallel smooth and projection passes
queued the edges for the next pass in thread order; the queue is now processed in a fixed order. The same PR makes
`RemesherPro`'s projection passes scale invariant (relative tolerances, the face-aligned rotation in double); the
repair benchmark does not use them.

`robust` on both selections, `BENCH_P=2 TIMEOUT=300`, master `6ec47ed` before, the change after (the times of the
before run are not comparable: other tests ran on the machine during it):

| | first selection, before | after | holdout, before | after |
|---|---|---|---|---|
| repaired | 272 | 273 | 270 | 270 |
| clean + no exact self-intersections | 397 | 398 | 395 | 395 |
| meshes with another triangle count | | 62 | | 53 |
| ... of them exact resolve / solidify / wrap | | 58 / 1 / 2 | | 51 / 2 / 0 |
| ... Hausdorff (max), median | 1.28 % | 1.28 % | 0.88 % | 0.88 % |
| ... IoU, median | 0.9997 | 0.9997 | 0.9998 | 0.9997 |
| path changes | | 6 | | 3 |

The hole fills are triangulated differently (the queue order changed for serial runs too), which changes the
triangle count of about one mesh in seven and, through the later stages, the path of 9 meshes in both directions:
1102667.stl is now repaired (exact resolve instead of the wrap), 42637.stl now just misses the Hausdorff bound
(1.00 % instead of 0.99 %), 1505037.stl and 94484.stl are wrapped instead of resolved exactly (IoU 0.993 → 0.926 and
0.991 → 0.973, neither repaired before), 1368057.stl no longer times out. 57312.stl now gives 36154 triangles every
run (10 of 10 processes with the final build).

## Alpha Wrap 3.0 L1: oracle pruning (`AlphaWrapOracle`, #681)

Bit-identical to master: the segment query (rule 1) computes the direction's reciprocals once per query, no longer repeats
the child box test, and tests each triangle's vertex balls once; the touch test skips BVH nodes that a face plane of the
tetrahedron separates (the last separating face at inner nodes, all four at leaves); nodes as one array of structs.

`BENCH_REPAIR=wrappipe BENCH_FIDELITY=hd TIMEOUT=400`, one process at a time on the 4-core container, master cab88798 and
the branch alternating per mesh, the 24-mesh list of `runs/alpha-wrap-3` (`aw3/l4/list_ab.txt`; scripts `aw3/l4/ab.sh`,
`aw3/l1/ab2.py`), sums:

| | master | L1 | ratio |
|---|---:|---:|---:|
| pipeline | 242.5 s | 230.2 s | **0.949** (median 0.968) |
| wrap | 171.5 s | 158.0 s | 0.921 |
| intersection oracle (`wrap*/intersection`) | 35.2 s | 22.2 s | **0.631** |
| touch test (`wrap*/touch`) | 25.5 s | 26.5 s | 1.040 |
| insertion (unchanged code) | 31.3 s | 31.7 s | 1.013 |

Output 24/24 identical (`after_hash`, raw triangles); the 269 meshes of phase 1: 269/269 identical. The face test is a
tail lever: 48367 (46 % touch) 4.0 s -> 0.57 s of touch; leaf-only face tests (1.6 s there) and all four faces at every
node (slower on typical meshes) were measured and not taken.

## Alpha Wrap 3.0 lever 2: raw-size budget (`WrapMaxEstimatedTriangles`, #694)

The wrap's size, and the time of the wrap and its simplification, go with the input's surface area / alpha^2, not with its
triangle count: the corpus case "flat" (`RegressionCorpusTests`, a closed sphere of 260 triangles flattened onto z = 0) wraps
to 211,614 raw triangles at the default alpha (diagonal / 300). `MeshAlphaWrap.MaxEstimatedTriangles` (through
`MeshRobustRepair.WrapMaxEstimatedTriangles`; off by default) estimates the size before the refinement as
`EstimateDensity` (3) * input area / alpha^2 and, above the budget, scales alpha and offset by sqrt(estimate / budget)
(`AlphaCoarsening`, `AlphaWrapCoarsening`). `BENCH_WRAP_BUDGET=n` sets it; `robust_wrap_estimate` and
`robust_wrap_coarsening` are in the output.

Density measured (relative alpha 50 to 200, raw triangles per area / alpha^2): closed solids (sphere, box, plate of 1/100
thickness) 1.35 to 1.7; a closed surface of zero volume ("flat") 3.0 to 3.3; an open disc 6.0 to 6.6 (the wrap covers both
sides). So the estimate is about twice the size of a closed solid and about half that of an open sheet.

`BENCH_REPAIR=robust BENCH_FIDELITY=0`, the two corpus cases (written from the test harness, `Defects`), 2 runs each (equal
outputs), 4-core container, one process at a time:

| case | budget | repair time | raw wrap triangles | estimate | coarsening |
|---|---|---:|---:|---:|---:|
| flat | off | 10.1-10.6 s | 211,614 | 213,290 | 1 |
| flat | 20,000 | 3.4-3.5 s | 20,654 | | 3.27 |
| flat | 8,000 | 2.6 s | 8,642 | | 5.16 |
| partly flipped | off | 8.6-8.8 s | 129,632 | 288,187 | 1 |
| partly flipped | 20,000 | 3.8-4.1 s | 9,466 | | 3.80 |
| partly flipped | 8,000 | 3.5-4.1 s | 3,994 | | 6.00 |

All results closed and clean. "partly flipped" is a closed sphere with flipped triangles: its estimate is 2.2 times its
size, as for closed solids. The coarsened wrap is a complete wrap at the larger alpha (bit for bit the wrap with that
alpha and offset given), so it wraps over cavities and gaps up to about 2 * UsedAlpha.

## Alpha wrap triangle target (`WrapTargetTriangles`, `WrapTargetFactor`, `WrapTargetMaxDistance`; opt-in)

`BENCH_WRAP_TARGET`, `BENCH_WRAP_TARGET_FACTOR` (of the input's triangle count) and `BENCH_WRAP_TARGET_DIST` (offsets) set the options;
`robust_wrap_target`, `robust_wrap_target_reached` and `robust_wrap_target_limit` are in the output. Design and the measurement behind it:
[alpha-wrap-and-repair.md](../../docs/roadmap/alpha-wrap-and-repair.md), "Triangle target of the wrap". `BENCH_REPAIR=robust BENCH_FIDELITY=hd`,
the corpus case "flat" (a closed sphere of 1452 triangles flattened onto z = 0, written as an OBJ from the test harness' shape code; the only one of the procedural
shapes that the robust pipeline wraps), one process each, 4-core container, target = the input's count (factor 1):

| alpha | option | output triangles | limit | Hausdorff result -> input / input -> result (diag) | repair time |
|---|---|---:|---|---|---:|
| diag / 100 (raw 24,390) | off | 2352 | | 0.00213 / 0.00201 | 4.8 s |
| | factor 1 | 1844 | no collapse left within the certified distance | 0.00219 / 0.00201 | 7.4 s |
| | factor 1, distance 2 | 1690 | same | 0.00234 / 0.00201 | 6.4 s |
| diag / 300 (raw 210,696) | off | 7526 | | 0.00137 / 0.00134 | 10.4 s |
| | factor 1 | 5890 | same | 0.00143 / 0.00134 | 39.6 s |
| | factor 1, distance 2 | 5360 | same | 0.00153 / 0.00134 | 21.7 s |

The wrap of a zero-volume surface has two layers, so 1452 is out of reach there; the count reached is 0.78x (alpha diag / 300, distance 0.5) and 0.71x (distance 2)
of the pipeline's. The time is the serial reduction with a certified deviation per collapse against the raw wrap (about 27 s of the 39.6 s; the final certification 0.6 s);
`Reducer.SampleDeviation` as a pre-filter changed neither the result nor the time. The shapes with a reachable target (closed solid, thin plate, open sheet, a shell
around a ball) are covered by `AlphaWrapTargetTests` (guarantees checked on each) and the table in the roadmap; they need no wrap in the robust pipeline's
solidify stage, so the benchmark's robust mode does not wrap them. Thingi10K at run time: not run here (no mesh fetch in this session).

### Parallel certification walk of the target reduction (#1109, 2026-11-18)

Profile of the 39.6 s row above (uncommitted probes, replay of the 7,202 triangles that the Reducer's `MaxDeviation` check certified): 97 % of the check
is `TriangleDeviationBounds.IsWithin`, the samples cost 0.3 %. The time is in the accepted collapses with a large new triangle: those of 256 or more raw wrap
triangles in area (1,584 of 7,202 calls) are 86 % of the CPU time (31.5 ms each, up to 175 ms); each needs about 3.5 k bound evaluations and 2.6 k nearest-triangle
queries (0.52 / 0.44 of the CPU; 26 GB of list allocations in all). Cheaper bounds first (the corner-distance bounds before the plane split) pass for only 10 % of
the pieces and changed the time by 0; caching across attempts has nothing to reuse (every attempt has a new vertex position).
`IsWithin` now takes the pieces beyond the first 64 on several threads, in rounds of 128 pieces per task (`ParallelDeviationCheck`, on by default): the answer is
true iff no piece fails, so the thread schedule cannot change it, and the reduction is the same mesh bit for bit (hash of all triangle coordinates equal in every run,
`ReducerParallelDeviationCheckTests`). The serial part left in the phase is the self-intersection check (4.2 s of 18 s) and the Reducer's own loop.
"flat", alpha = diag / 300, factor 1, 4-core container, master f356ab5 against the branch, three runs each, interleaved for distance 0.5 (range in brackets), one run each for distance 2:

| distance | | `wrap.target` | repair total | output |
|---|---|---:|---:|---|
| 0.5 | master | 22.2 s (22.1 .. 22.4) | 30.5 s (30.2 .. 30.7) | 5890 triangles |
| | parallel walk | 18.3 s (18.2 .. 18.4) | 26.6 s (26.5 .. 26.8) | the same bits |
| 2 | master | 10.1 s | 18.6 s | 5360 triangles |
| | parallel walk | 8.4 s | 17.1 s | the same bits |

-18 % and -17 % of the target phase (-13 % and -8 % of the repair). On one core the walk is the same work (not measured). A reduction with a target in
parallel (slabs) would change the result and is not part of this.

## Alpha Wrap 3.0 lever (B): round-based parallel carving (`MeshAlphaWrap`, 2026-11-13)

The main carving in rounds of gates with disjoint cells, evaluated in parallel, committed in heap order
([docs/design/ALPHA_WRAP_ROUNDS.md](../../docs/design/ALPHA_WRAP_ROUNDS.md)); the output bits change against master, the
resolution does not (alpha, offset, size criterion unchanged; raw triangles +0.03 %). Run: master 58644af against the
branch, `BENCH_REPAIR=wrappipe BENCH_FIDELITY=none` (alpha = diag / 300, offset = diag / 3000, warm = soup, quality pass
off), one process at a time on the 4-core cloud container (default thread count 4). Corpus: the first 20 of the
performance study's tail list and its normal stratum of 30 meshes near the median (`aw3study/list_tail.txt`,
`list_normal.txt` on runs/alpha-wrap-3-fable), Thingi10K sample800 seed 2611. 50 / 50 closed on both.

| | tail 20: master | rounds | normal 30: master | rounds |
|---|---:|---:|---:|---:|
| pipeline (`pipe_ms`) sum / max | 760 s / 87.9 s | 603 s / 81.5 s (1.26x) | 179 s / 8.5 s | 163 s / 6.8 s (1.10x) |
| wrap sum | 544 s | 401 s (1.36x) | 109 s | 92 s (1.19x) |
| main carving (`wrap/carve`) sum / max | 402 s / 51.6 s | 263 s / 40.0 s (1.53x) | 82 s / 3.9 s | 65 s / 2.8 s (1.27x) |
| final p01 median / worst | 11.36 / 10.79 | 11.42 / 10.74 | 11.49 / 10.90 | 11.52 / 10.81 |
| final min angle median / worst | 6.99 / 1.29 | 6.84 / 2.95 | 9.98 / 4.74 | 8.45 / 4.64 |
| raw p01 median / worst | 20.90 / 15.78 | 20.93 / 15.77 | 20.44 / 17.21 | 20.45 / 17.23 |
| raw min angle median / worst | 6.18 / 0.72 | 6.84 / 2.95 | 8.98 / 4.26 | 8.44 / 4.34 |
| final triangles < 0.5 deg / > 170 deg | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 |

Paired per mesh: final p01 difference median -0.00 (tail) / +0.01 (normal); raw p01 within -0.62 .. +0.73; the min angle
is one triangle per mesh and moves both ways (tail: median +0.59, 3 meshes more than 0.5 deg worse; normal: median
-0.02, 10 worse, 9 better). The three large p01 / triangle differences are the known case of a simplification that is
not applied (the result is the raw wrap, p01 about 20): 78968 is unsimplified with the rounds (master simplified it),
111959 and 67121 are unsimplified on master and simplified with the rounds; without them the final triangle sums differ
by less than 0.5 %. That defect check is the AW3 session's (roadmap, "Lever choice"); the rounds only change which raw
wraps hit it.

Where the time goes: on the tail the main carving is 1.53x faster on 4 cores; the remaining serial parts (pinch and
manifold trials, the rest of the wrap, the serial share of the simplification) bound the pipeline at 1.26x. A round
evaluates more than the serial loop evaluates: gates deferred because an earlier gate of the round took their cells are
evaluated again (deferred / kept 0.46 on 40118, about 0.2 elsewhere), and the evaluation runs about 1.2x slower per gate
on 4 threads than on one (memory access over a triangulation of up to 7.6 M cells). Before the fixed thread team
(`core/WorkerTeam.cs`), `Parallel.For` per round phase kept only about 2 of the 4 threads busy (49998: carve 14.7 s
against 10.3 s with the team). 16 cores were not available here; the next lever for the tail is the parallel trial
passes (second PR).

### Lever (B), part 2: the trial passes in parallel (2026-11-14)

The pinch refinement's and the manifold step's passes run in parallel (the stars by vertex ranges, the pocket search
level-synchronous, the manifold step's vertex checks prechecked; [ALPHA_WRAP_ROUNDS.md](../../docs/design/ALPHA_WRAP_ROUNDS.md)
section 5). The result is the serial passes' bit for bit: 50 / 50 outputs equal to the round-based carving alone. The run and
corpus are those of the section above: 4 cores, `wrappipe`; master 58644af, the round-based carving, and both levers together.

| | tail 20: master | rounds | rounds + trials | normal 30: master | rounds | rounds + trials |
|---|---:|---:|---:|---:|---:|---:|
| pipeline sum / max | 760 s / 87.9 s | 603 s / 81.5 s | 515 s / 68.7 s (1.47x) | 179 s / 8.5 s | 163 s / 6.8 s | 153 s / 6.4 s (1.17x) |
| wrap sum / max | 544 s / 66.7 s | 401 s / 62.2 s | 326 s / 50.3 s (1.67x) | 109 s / 5.1 s | 92 s / 3.8 s | 83 s / 3.4 s (1.30x) |

On 860049 (the trial-heaviest tail mesh) the trials fall from 14.5 s to 6.9 s and the final manifold step from 1.8 s to
0.55 s. Of the remaining trial time, about 3 s goes to the pocket searches, and the local trials with few seed vertices
stay serial. A first version of the stars with atomic counters was no faster than serial (4.3 s either way, memory bound);
the vertex-range version scans the cells once per part.

## Alpha-wrap defaults on the 800-mesh sample (`alpha-defaults.yml`)

The measurement behind the default decisions for the sharp-feature pass (#736) and the raw-size budget (#846): three
configurations of `BENCH_REPAIR=wrappipe` (diagonal / 300, offset / 3000, full fidelity) over `cases/alpha_defaults_list800.txt`
(the 800 ids of `sample800_2611`): A library defaults, B `BENCH_WRAP_FEATURES=1`, C `BENCH_WRAP_BUDGET=300000`. It runs as the
manual workflow `.github/workflows/alpha-defaults.yml` (GitHub-hosted runners, at most 6 shards at a time, one run at a time):
`alpha_defaults.py select` cuts a round robin shard, `fetch_data.py --ids` fetches only its models, `alpha_defaults.py run` runs
the configurations interleaved per mesh (one process at a time, per-mesh timeout 400 s, resumable), and the last job merges the
shards (`alpha_defaults.py merge`), writes `alpha_defaults_summary.py`'s table to the step summary and pushes the raw rows,
`wall.tsv` and `summary.md` to `runs/alpha-defaults-800/run-<run id>`. `BENCH_WRAP_BUDGET` was read only by the robust mode until
this workflow; the `wrappipe` mode now sets `MeshAlphaWrap.MaxEstimatedTriangles` from it and writes `wrap_estimate` and
`wrap_coarsening` into the row (unset: the output is unchanged). Checks: `python3 test_alpha_defaults.py`.

Limit on the budget's coarsening (`MeshAlphaWrap.MaxAlphaCoarsening`, `MeshRobustRepair.WrapMaxAlphaCoarsening`; off by default;
`BENCH_WRAP_COARSEN_CAP=f` in `wrappipe` and `robust`): with a budget, the factor by which alpha and offset grow is at most `f`
(then the result can be above the budget). Configurations `D` (budget 300000, cap 1.5) and `E` (cap 1.2) of `alpha_defaults.py`;
`alpha-defaults.yml` takes an `ids` input (space-separated mesh ids of the list) for a run on a few meshes.

Repair mode (`repair_mode` input, `alpha_defaults.py run --repair-mode`): `wrappipe` (default, every configuration as above) or
`robust` (`MeshRobustRepair` as a whole, eg an A/B of a volume-check change at two refs on the same meshes). `robust` reads only the
budget and the coarsening cap of the configurations, so it takes `A`, `C`, `D` and `E` only (`B`, `F`, `G` would equal `A`). The
list is fixed (`REPAIR_MODES`; the workflow validates against the same list, `test_alpha_defaults.py` checks both). The rows carry
`repair_mode`; the summary's wrap columns do not apply to `robust` rows (`wrap not Success` counts each of them).

Snap back onto the input (`MeshAlphaWrap.SnapToInput`, #1478; `BENCH_WRAP_SNAP=1` in `wrappipe`): configuration `G` of
`alpha_defaults.py` (A + the snap). The snapped wrap is the pipeline's result, not simplified (the simplification keeps clear of the
input, which the snapped wrap touches at every moved vertex). The row gets the snap report (`snap_vertices`, `snap_moved_fully`,
`snap_moved_partly`, `snap_not_moved`, `snap_refused_intersection` / `_flip` / `_degenerate`, `snap_hd_lower_rel` / `snap_hd_upper_rel`
relative to the input's diagonal, `snap_hd_converged`, `snap_min_angle`, `snap_max_angle`, `snap_below5`, `snap_above170`) and
`snap_not_clean` (`MeshRobustRepair.NotCleanReason` of the snapped wrap); the summary's G section reports criterion (a) of the accuracy
note (the snapped wrap clean on at least 99 % of the meshes) and the report's medians. Dispatch: `configs` = `AG`.

### Outer face classification: stall stop and incremental rounds (#1009)

`fm_ms` of single meshes of the alpha-defaults run was dominated by `MeshFidelityMetrics.OuterFaces` (rounds of 8 fast winding
numbers per face; on a self-intersecting mesh a query sums hundreds of triangles exactly). #1023 stops rounds that stall
(`OuterFaceStallRounds`, `OuterFaceStallShare`). #1036 added `OuterFaceIncremental`, off by default; **owner 2026-11-19: it is
on by default**, `OuterFaceIncremental = false` is the previous behaviour bit for bit (pinned by a unit test).
`BENCH_OUTER_FULL=1` runs the measures a second time with `OuterFaceIncremental = false` (`fm_full_*` fields: time, rounds,
faces judged again (0), `fm_full_changed`: the number of faces whose verdict differs between the opt-out and the incremental default, outer face share and outer IoU); the
table below was measured with the first run `OuterFaceIncremental = false` and the second `true`, the library code of
both paths is unchanged by the default flip, so the numbers hold (nothing was re-measured for the flip; the run order of the table is the reverse of the new benchmark's) for the new default (the `fm_ms` of a run is the "incremental"
column, the opt-out is the "full rounds" column). Rounds after the first update each face's stored winding numbers
by subtracting the winding number of the faces the last round removed (a tree of those only) and judge a face again with the
big tree only if a stored value is within `OuterFaceIncrementalMargin` (0.2) of a decision boundary.

Thingi10K, std mode, net10.0 Release, 4 cores, one mesh at a time, the full rounds first and the incremental ones second
in one process (the second run has warm JIT and caches, which flatters it by a few hundred ms on small meshes); `fm_ms` is all
`MeshFidelityMetrics` measures:

| mesh | rounds | fm_ms before (full rounds) | fm_ms now (incremental, default) | faces judged again | changed verdicts | outer face share, outer IoU |
|---|---:|---:|---:|---:|---:|---|
| 55928 (88k faces, stalls, not converged) | 5 | 12.5 s | 6.2 s | 13,040 | 0 | identical |
| 318843 | 4 | 36.9 s | 20.5 s | 6,847 | 0 | identical |
| 1514905 | 3 | 20.9 s | 16.1 s | 7 | 0 | identical |
| 498456 (55 rounds) | 55 | 67.2 s | 46.7 s | 731,646 | 0 | identical |

Corpus meshes that converge in 1 to 4 rounds (margin 0.1 in that run, not the shipped 0.2; rounds, shares and IoU identical, 0 changed verdicts on all):
37111 (88k faces, 4 rounds) 7.7 s to 4.2 s with 272 faces judged again; 37275, 37329, 37331, 37731, 37788, 37215 and 36075 (1 to 2
rounds, 0 to 0 faces judged again after the first round) 0.2 to 1.9 s faster, the difference of the warm second run.
Stacked interior layers (unit tests): with margin 0.1 the stack of 40 layers (60 rounds) differed in 2 of 320 faces from the
full rounds; from margin 0.15 on none did (5, 20, 40 layers), so the default is 0.2.

Still above 20 s with the new default: 318843 (20.5 s), 498456 (46.7 s, 55 rounds); 1514905 (16.1 s) is below. The rest is the
cost of the winding queries themselves (and of the IoUs on 1514905); the remaining options (query budget, coarser `FWNBeta`,
neighbour verdicts) change the output and are owner decisions (#1009 stays open).

#### Faster winding queries, same bits (#1009 tail)

Where the time of a query went (498456, 845 exact triangle terms, 1,527 child tests and 382 far-field expansions per query, one
thread): the exact terms about a third (25.5 ns each, `Math.Atan2` 12 ns of that), the child tests with their `DVector` lookups
and the construction of a box per test about a third, the expansions the rest. Two changes that keep every value bit for bit
(the tree's `FastWindingNumber` returns the same double as before; the outputs of the benchmark, every field except the times, are identical on all
12 meshes below):

- the traversal of `DMeshAABBTree3.FastWindingNumber` runs on flat arrays (bounds, expansion centre and radius per box in one
  entry; copies of `box_to_index` and `index_list`), with the same tests in the same order (+88 bytes per box, and 144 bytes per leaf triangle for the vector lanes);
- the exact terms of a leaf (2 or 3 triangles on these meshes) are computed four at a time in a `Vector256`
  (`FastWindingLeafKernel`: square roots, dot products and the triple product in the lanes, `Math.Atan2` per triangle, no fused
  multiply-add, the terms added in the order of the triangles); a leaf with a coordinate outside the range where `TriSolidAngle`
  rescales (2^-100 .. 2^100) takes the scalar path. Without 256-bit vectors, or on netstandard2.0, only the scalar path exists.
  `FastWindingForceScalar` (internal) selects the reference path for the tests.

And the two IoUs of `MeshFidelityMetrics` share the answers of the mesh's inside test where their sample points coincide
(same region and seed; most often not, the saving is then nil).

Upper bound (measured before building): kernel share of a query 25 to 30 % (an ideal vector kernel with 4 lanes: -14 % per term in a spike, atan2 stays
scalar), traversal share about a third; the sum of the two was the bound for a change that keeps the bits (the other levers change the output:
`FWNBeta` 1.5 gives 34 s on 498456 but 51 rounds, outer IoU 0.9518 instead of 0.9431).

`fm_ms`, same job, master (77698bc5) and this change alternately, net10.0 Release, 4 cores, one mesh per process, cold JIT in both:

| mesh | rounds | before | after | saved | all other fields |
|---|---:|---:|---:|---:|---|
| 318843 | 4 | 17.7 s | 13.1 s | 26 % | identical |
| 498456 | 55 | 41.6 s | 29.6 s | 29 % | identical |
| 1514905 | 3 | 14.7 s | 9.8 s | 34 % | identical |
| 55928 | 5 | 5.7 s | 4.5 s | 21 % | identical |
| 37111 | 4 | 4.1 s | 3.5 s | 14 % | identical |
| 37275 | 1 | 6.4 s | 4.4 s | 32 % | identical |
| 37329 | 2 | 1.5 s | 1.2 s | 16 % | identical |
| 37331 | 2 | 1.1 s | 1.0 s | 8 % | identical |
| 37731 | 2 | 2.5 s | 1.6 s | 33 % | identical |
| 37788 | 2 | 6.0 s | 4.1 s | 32 % | identical |
| 37215 | 1 | 2.2 s | 1.5 s | 31 % | identical |
| 36075 | 1 | 1.0 s | 0.8 s | 23 % | identical |

**Documented exception of the 20 s rule (owner 2026-11-19, option C): Thingi10K 498456, `fm_ms` 29.6 s after this change (41.6 s before).** Measured
cause: 55 incremental rounds with 731,646 faces judged again (about 14k of about 20k per round), about 670 to 890 exact triangle terms per query, and in the
late rounds 77 % of the stored points lie within the 0.2 margin of a decision boundary (values near w = 1 / 0.5). The default result stays bit for bit; no
option was added. Changes that would be faster alter the output on this mesh: `FWNBeta` 1.5 (34 s) gives 51 rounds and outer IoU 0.9518 instead of 0.9431,
leaf size 2 or 16 and a smaller margin or other stall rule change the rounds too.

318843 is now below 20 s on this machine with room (13.1 s; 20.5 s in the table above, which was measured on another machine). 498456 stays above (29.6 s): its 54
rounds each judge about 14k faces again, 77 % of whose stored points lie within the 0.2 margin of a decision boundary, and its
outputs change under any perturbation of the winding values (the options that do are owner decisions on #1009).

## Morton order of the volume check samples (default, `MeshRepairMetrics.MortonMinTriangles`)

`MeshRobustRepair`'s volume check (`MeshRepairMetrics.VolumeIoUAtLeast`) evaluates the samples of a round in Morton order from 1000 triangles (the larger of
input and result) on, and in input order below; the votes are written at the sample's own index, so the result is the same bit for bit
(`MeshRepairMetricsTests`). Before: input order always (the order of #1765's benchmark switch, off). `BENCH_IOU_PACKED_MORTON=1|0` forces it on or off,
unset takes the guard. The guard comes from this sweep (procedural bumpy spheres and box grids, the result shifted by 0.3 % of the size, 2 logical CPUs,
`DOTNET_TieredPGO=0`, median of 9 to 21 interleaved runs, ms, 29 November 2026):

    DOTNET_PROCESSOR_COUNT=2 DOTNET_TieredPGO=0 dotnet run -c Release --project benchmarks/MeshRepairBenchmark -- --morton-sweep [samples]

`first round`: minIoU 0.9, decided after samples / 32 points; `full`: minIoU just below the IoU, so every round runs. "Morton" is the forced switch, so
the rows below 1000 triangles show what the guard avoids (the default takes input order there).

| shape | triangles | check | samples used | input order (before) | Morton | saving |
|---|---:|---|---:|---:|---:|---:|
| bumpy sphere | 48 | first round | 3125 | 12.6 | 11.2 | 11 % (noise: the sort costs 1 to 2 ms here, 10 to 18 % in other runs) |
| bumpy sphere | 48 | full | 100000 | 237.5 | 235.9 | 1 % |
| box grid | 48 | full | 100000 | 189.3 | 194.5 | -3 % |
| bumpy sphere | 972 | full | 100000 | 527.8 | 462.9 | 12 % |
| box grid | 972 | full | 100000 | 536.2 | 479.6 | 11 % |
| bumpy sphere | 4332 | full | 100000 | 704.8 | 559.2 | 21 % |
| box grid | 4332 | full | 100000 | 859.9 | 649.6 | 24 % |
| bumpy sphere | 74892 | full | 25000 | 400.9 | 254.3 | 37 % |
| box grid | 74892 | full | 100000 | 2084.0 | 1094.6 | 47 % |
| bumpy sphere | 4332 | first round | 3125 | 28.8 | 25.9 | 10 % |
| box grid | 74892 | first round | 3125 | 113.9 | 85.2 | 25 % |

At 12 to 108 triangles a check that is decided in the first round (5 to 17 ms) loses 1 to 2 ms to the sort (10 to 20 % of the check, 1 to 2 % of a 120 ms repair:
the pilot's B01 -3 %); the full-sample checks lose at most 3 % (noise). Between 300 and 2000 triangles the sign of the first-round rows flips with the noise (about ±10 %),
which is why the constant is 1000. Not measured here: the corpus split (Thingi10K, ABC, Objaverse) of the pilot, which needs a runner; the result does not depend on it
(bit-identical), only the speed does.
