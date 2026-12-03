# WrapAccuracyProbe

Measurement and prototype for two ideas on the accuracy of `MeshAlphaWrap` (research note
[docs/research/ALPHA_WRAP_ACCURACY_2026-11.md](../../docs/research/ALPHA_WRAP_ACCURACY_2026-11.md)). No library change, public API only
(the helpers `Procedural.cs` and `Snap.cs` of `benchmarks/SharpFeatureProbe` are linked in; the project needs no `InternalsVisibleTo`).
Every benchmark project under `benchmarks/*/` is built by the CI step of `ci.yml`, so the probe needs no registration.

- **Spike A, snap back.** The raw wrap (`MeshAlphaWrap`, `Alpha` = diagonal / 4, 20, 100, `Offset` = diagonal * 1e-3, 1e-4, 1e-5), then
  *naive* (every vertex to its nearest input point, no check) and *safe* (the same, a vertex only moves while exact checks hold for its
  ring, else 1/2, 1/4, 1/8 of the way or not at all, up to 4 rounds). The checks of the safe version (`SnapBack.cs`): no flipped triangle,
  no degenerate triangle (area >= 1e-12 diagonal^2, the threshold of `MeshRobustRepair.NotCleanReason`, and not exactly collinear), no
  intersection of a ring triangle with another triangle beyond the shared vertices or edge (`ExactTriangleIntersection.IntersectsBeyondShared`
  against a `TriangleHashGrid`, the check of the sharp-feature probe's `Snap.cs` and `AlphaWrapQualityPass`). Not checked, unlike the wrap's
  own passes: the distance to the input and intersections with it (the result is meant to touch it).
- **Spike B, keep the input, wrap only the gaps.** Solids with holes and an open sheet: area share of the result on no input surface
  ("added") and of the input on no result surface ("lost"), far parts of the wrap as patches against the input's boundary loops, for the
  wrap, the wrap after snap back, `MeshAutoRepair` and `MeshRobustRepair`.

Metrics per result: triangles, wall time (best of up to 3 runs when one run is under 5 s), signed volume error, certified one-sided Hausdorff
upper bounds both ways (`MeshHausdorffDistance`, tolerance 0.05 offset, `*` in the tables = not converged in 40 s), p50 / p90 / p99 of 20000
area-stratified sample distances both ways, the verdict of `MeshRobustRepair.NotCleanReason`, an independent self-intersection count
(`MeshRepairMetrics.SelfIntersectionsAtMost`), and for the snap back the share of vertices that moved fully / partially / not.
Timings are relative: other sessions ran on the machine, and up to three probe processes ran at the same time here.

- **Lost area (issue #1479), modes `lost` and `repro`.** What `MeshRobustRepair` loses of an input and why: the structure of the input (components, boundary
  loops, self-intersecting pairs, the generalized winding number field in the box, the surface classified by the winding number on both sides: skin = one
  side inside, interior wall = both inside, outside sheet = both outside), the lost and added area share (tau = 1e-4, 4e-4, 1e-3, 4e-3 of the diagonal; the
  issue's numbers are tau = 4e-4 = 4 offsets at offset 1e-4) of the robust result and of each stage on its own (`MeshAutoRepair`, `ExactMeshBoolean.Resolve` of
  the input and of the repair result, `MeshWindingNumberSolidify` of both, the wrap at the repair's defaults and at d/100, `MeshRobustRepair` with
  `MinVolumeIoU = 0` and with `ExactResolve = false`), and the lost input triangles clustered into regions (whole component or part, skin / interior /
  outside, inside the result's solid, visible: share of 64 rays from just off the triangle that leave the input). `repro` runs the same analysis on
  procedural classes (`Reproducers.cs`). Findings: [docs/research/ROBUST_REPAIR_AREA_LOSS_2026-11.md](../../docs/research/ROBUST_REPAIR_AREA_LOSS_2026-11.md).

- **Library snap (issue #1478), mode `snaplib`.** The library's opt-in `MeshAlphaWrap.SnapToInput` against the wrap without it, on the procedural solids: moved
  fully, clean (`NotCleanReason` and an independent self-intersection count), the angle quality of the wrap and of the snapped result, the report's certified Hausdorff
  interval, and the times; also the probe's safe snap with the angle-floor variants that were measured for the decision (`rel`: per triangle as in the feature pass,
  `global`, `slack50` / `slack25`). Raw rows: `results/snaplib_proc.jsonl` (the shipped pass) and `results/snaplib_proc_floors.jsonl` (the variants, with the
  library pass of the time, which had the per-triangle floors).

## Commands

```
dotnet build benchmarks/WrapAccuracyProbe -c Release
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- selftest
# Spike A: proc:all = box lshape slot0.20 slot0.05 slot0.01 plate1e-2 plate1e-3 plate1e-4 cylinder sphere box_far (box_far: translated by 2^22)
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- a out.jsonl proc:all [--alphas 4,20,100] [--offsets 1e-3,1e-4,1e-5] [--limit 60]
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- a out.jsonl @list.txt          # a list file: one mesh path per line
# Spike B: sheet, hole:<box|cylinder|sphere>:<face|p:<share>|e:<share>|slit>, or mesh paths (open meshes)
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- b out.jsonl @results/spikeB_proc_inputs.txt
# Thingi10K selection (a local copy of the dataset; nothing is copied into the repository)
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- classify <dataset>/raw_meshes --seed 2611 --per-class 8 --out results/thingi
# (the committed results/thingi_*.txt lists name the meshes as <dataset>/raw_meshes/<id>.stl: replace <dataset> with the local copy's path; classify writes real paths)
# issue #1479: what MeshRobustRepair loses (the lists: the 21 open meshes of results/thingi_selection.md, paths as in the line above)
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- lost out.jsonl @list.txt [--taus 1e-4,4e-4,1e-3,4e-3] [--no-stages] [--no-wrap] [--flip]
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- repro out.jsonl [touching_boxes box_in_box box_fin_sheet box_fin_solid box_thin_plate flipped_closed flipped_hole box_flipped_third open_box_3faces open_tube | flipped_closed:<share of reversed triangles>]
python benchmarks/WrapAccuracyProbe/results/make_lost_tables.py results/lost_open5.jsonl results/lost_open16.jsonl results/lost_repro.jsonl > results/tables_lost.md
# issue #1478: the library's SnapToInput (and the probe's angle-floor variants)
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- snaplib out.jsonl proc:all --alphas 4,20,100 --offsets 1e-3,1e-4
# tables
dotnet run -c Release --project benchmarks/WrapAccuracyProbe -- report a|b out.jsonl [more.jsonl]
python benchmarks/WrapAccuracyProbe/summarize.py a out.jsonl [more.jsonl]       # hypothesis summaries (H1-H4)
```

A rerun skips the (input, alpha, offset) rows already in the output file.

## Self-test (`selftest`)

The numbers depend on the ring check of the snap back and on the metrics, so `selftest` checks them (exit code 0 = all pass):
a slab and a pyramid with known moves (a harmless move is accepted; a fold, a collapse onto a neighbour and a move through the opposite layer
are rejected for their reason); each check switched off lets its case through (mutation of the test itself); on a battery of five wraps the
safe result is clean by `NotCleanReason` and has 0 self-intersections by the independent `MeshRepairMetrics` count, while with all checks off
four of the five are not clean (and with only the self check off the cylinder has self-intersections, so the incremental check is needed and
is seen by the independent one); the signed volume of a 10 x 6 x 4 box is 240 from any origin; the Hausdorff interval of a box shifted by
0.25 contains 0.25; the far share of a mesh against itself is 0 and against a copy shifted by 5 is 1.

## Inputs

- Procedural (no mesh files): `Inputs.cs`; the polygon prism and polycube generators are those of `benchmarks/SharpFeatureProbe/Procedural.cs`.
- Thingi10K (the T1 list of the earlier wrap studies and a seeded sample): the ids, the seed and the selection rule are in
  [results/thingi_selection.md](results/thingi_selection.md); the meshes are read from a local copy and never copied or committed
  (licenses are individual; results name ids and numbers only).

## Results

Raw JSONL and logs in `results/`; the tables in [results/tables_A_procedural.md](results/tables_A_procedural.md),
[results/tables_A_thingi.md](results/tables_A_thingi.md), [results/tables_B_procedural.md](results/tables_B_procedural.md),
[results/tables_B_thingi.md](results/tables_B_thingi.md) (generated by `report`), the summaries in `results/summary_*.txt`.
The research note has the analysis.

### Library snap, `SnapToInput` (#1478, 2026-11-30)

66 procedural configurations (11 solids x alpha d/4, d/20, d/100 x offset 1e-3, 1e-4), net10.0, cloud container (4 cores; other processes ran at times, so the
times are indicative). Before = the wrap, after = the wrap with `SnapToInput`; medians over the configurations unless noted (`results/snaplib_proc.jsonl`).

| | before (wrap) | after (snapped) |
|---|---:|---:|
| clean (`NotCleanReason`, 0 self-intersections) | 66 of 66 | 66 of 66 |
| vertices on the input (moved fully) | 0 | 98.3 % (min 81.4 %; 58 of 66 at 95 % or more) |
| triangles with a smallest angle below 5 degrees | 0.5 % | 4.2 % (max 29.6 %, plate 1e-3 at d/4) |
| triangles with a largest angle above 170 degrees | 0.2 % | 2.9 % (max 28.7 %) |
| smallest angle | 2.56 degrees | 0.08 degrees (min 0.000) |
| time | wrap 122 ms (max 4.4 s) | snap 103 ms (max 3.6 s), Hausdorff report 521 ms (max 8.7 s) |
| Hausdorff report converged (tolerance 0.1 offset) | - | 49 of 66; the rest a looser certified upper bound (up to about 20 times the lower bound) |

Angle floors measured for the decision (the probe's safe snap with the floor variant, `results/snaplib_proc_floors.jsonl`): moved fully median / min / configurations at 95 %:
per triangle as in the feature pass 86.3 % / 55.9 % / 19 of 66; global (the result's worst angle no worse than the wrap's or 10 / 150 degrees) 96.8 % / 78.6 % / 45; none 98.4 % / 81.4 % / 58.
The Hausdorff budget (min(64 T, 2^19) subdivisions for T triangles; the table's run had min(64 T, max(2 T, 2^19)), the same on every configuration here, all below 2^18 triangles) replaced 64 per triangle, which took up to 87 s (plate 1e-4, d/100, offset 1e-4:
191k triangles, 1.36M subdivisions to converge).
