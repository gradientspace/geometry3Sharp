# SharpFeatureProbe

Measure-first probe for sharp features of the alpha wrap (Alpha Wrap 3.0 lever 6, owner 2026-11-09). No library change
(only an `InternalsVisibleTo` entry for `SimplifyWithin`). Sharp features gate the tet meshing.

```
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- out.jsonl <mesh.stl>... proc:all [-- A,R,B,C1,C2,C3,D1]
python3 benchmarks/SharpFeatureProbe/analyze.py out.jsonl [more.jsonl] [--per-mesh]
```

Inputs: the 20 meshes of the T1 sweep (Thingi10K, fetched with `benchmarks/LevyClassification/fetch_thingi.py`, not
committed; ids in `results/tables.md`) and six procedural CAD-like solids (`Procedural.cs`: box, L-shape, cube minus an
octant, slot, V-notch, chamfered block). Warm process (a warm-up pipeline run first), one process, 4 cores.

| variant | what |
|---|---|
| A | the current pipeline: `MeshAlphaWrap` 300 / 3000, `SimplifyWithin` 0.5 offset (library defaults, quality pass off) |
| R | the raw wrap of A (guarantee reference) |
| B | `MeshWindingNumberSolidify` (adaptive dual contouring on the winding number), cell size searched (up to 4 runs) for A's triangle count; its default post-processing (cleanup, reduction) |
| C1 | post-pass on A: each vertex moves toward the QEF point of the planes of the input triangles within 1 alpha (Ju et al. 2002, singular values < 0.1 cut off, the vertex as mass point), planes shifted by one offset (the miter of the offset surface), 2 rounds, step 1 / 0.5 / 0.25 |
| C2 | the same with planes through the input itself (the vertex may come down to 0.1 offset from it) |
| C3 | C1 on the raw wrap, then the pipeline's simplification |
| D1 | A with half the alpha, same offset: the bound for a locally smaller alpha near creases (old option 4); only where the raw wrap has <= 120k triangles (9 of 20) |

A snap move is accepted only if, for the ring triangles: no exact self-intersection (`ExactTriangleIntersection`, the grid of
`AlphaWrapQualityPass`), no new hit with the input, normals turn <= 60°, min angle >= min(old, 10°), max angle <= max(old, 150°),
and the vertex keeps >= 0.9 offset (C1) / 0.1 offset (C2) from the input. Serial, fixed vertex order, deterministic.

Metrics (`MeshFidelityMetrics`, reference = the input): sharp-edge Chamfer and edge F-score (edges > 30°), "in offsets" =
Chamfer · size / offset; **crease normal**: on both faces of a sampled input crease, at 2 offsets (and 1 alpha) from the edge, the angle
between the face normal and the normal of the nearest result triangle (3000 random creases). Guarantees: `NotCleanReasons`
(closed, manifold, no self-intersections), vertex distance to the input (min over the offset, <1 means closer than the offset),
whether the result intersects the input (`hits input`), angles.

## Result (2026-11-09; raw rows not committed, tables in `results/tables.md`)

T1, 20 meshes, medians (paired ratios against A):

| variant | triangles | time s | clean | hits input | edge Chamfer (offsets) | edge F 0.1 % | edge F 0.5 % | crease normal 2δ mean / p90 | min angle / p01 | tris <0.5° / >170° |
|---|---|---|---|---|---|---|---|---|---|---|
| A | 1 | 4.1 | 20/20 | 20/20 | 4.75 | 0.61 | 0.938 | 14.9° / 55° | 4.7° / 11.5° | 0 / 0 |
| R (raw) | 4.0 | 2.8 | 20/20 | 0/20 | 4.73 | 0.61 | 0.939 | 14.7° / 54° | 4.7° / 20.1° | 0 / 0 |
| B (DC) | 0.70 | 13.9 (search 20.7) | 19/20 | 20/20 (on the input) | 0.68 | 0.98 | 0.992 | 2.8° / 4.5° | 0.09° / 1.8° | 24 / 17765 |
| C1 | 1 | 4.8 | 20/20 | 20/20 | 3.28 | 0.75 | 0.958 | 8.0° / 23° | 4.7° / 11.1° | 0 / 0 |
| C2 | 1 | 5.5 | 20/20 | 20/20 | 2.82 | 0.76 | 0.953 | 10.7° / 43° | 4.7° / 10.6° | 0 / 0 |
| C3 | 0.84 (1 fallback) | 5.8 | 20/20 | 17/20 | 3.21 | 0.76 | 0.965 | 7.9° / 22° | 4.7° / 11.3° | 0 / 0 |
| D1 (9 meshes) | 1.71 | 10.2 | 9/9 | 9/9 | 2.34 | 0.70 | 0.998 | 7.1° / 17.5° | 10.1° / 11.2° | 0 / 0 |

Paired edge-Chamfer ratio to A: B 0.22 (19 better, 0 worse), C1 0.87, C2 0.68, C3 0.86, D1 0.75. Crease-normal ratio: B 0.19, C1 0.58, C2 0.78, C3 0.56.
Procedural CAD solids (6): B is exact (Chamfer 0.0024 of A, 30-160 triangles, but 35 triangles > 170°, min angle 0.9°); A, R at 4.75-1.8 offsets;
C1 / C3 halve the crease normal error (5.8° → 2.2°) at equal Chamfer, C2 halves the Chamfer; D1 0.74.

Findings: (1) B is the only variant that is sharp (3.5x lower Chamfer, edge F 0.1 % 0.98), but its triangles have no angle control (min 0.09°, 17765 triangles > 170°
over the 20 meshes), it lies on the input (no offset, it is not outside it), one of 20 results self-intersects (116871) and it needs 3x the time. (2) The vertex post-pass
recovers about 17-42 % of B's Chamfer gain and about 40 % of its edge F at 0.1 %, with every guarantee and angle floor unchanged, at +15-35 % time: it can only move
vertices, but a crease needs vertices *on* it and edges along it. (3) The simplified wrap A touches the input (20/20, a chord across a convex crease; the raw wrap never does, minimum vertex
distance 0.35 offset after simplification): independent of this work, worth a note on the offset guarantee. (4) A smaller alpha helps linearly and costs 1.7x triangles and 2.5x time (D1).

### Guarantee audit (variant G, independent of the pipeline's certification)

Exact triangle-triangle tests (`ExactTriangleIntersection`) and nearest distances on sample points (corners, edge midpoints, centroid); T1 20 meshes / 6 procedural.
Raw wrap: 0 vertices < offset, 0 triangles cross the input (the class guarantee "the input is strictly inside" holds). Simplified wrap (A): T1 346k vertices, 1 below 0.5 offset (minimum 0.352),
0 inside the input; 692k triangles, 247 cross the input exactly (all 20 meshes), 10 have a sample point inside the input's solid (3 meshes); procedural: 29 of 68.8k cross (6/6).
The raw wrap's triangles already come within 0.007 offset of the input between their vertices (sagitta; 49k of 2.67M triangles have a sample < 0.5 offset), so a simplification within 0.5 offset can cross it.

## Variant KR: the library's sharp-feature pass (2026-11-12, PR #736)

`KR` runs `AlphaWrapFeaturePass` (`MeshRobustRepair.AlphaWrapSharpFeatures`, opt-in) on the raw wrap, then the pipeline's
simplification with the input kept clear; every variant now also gets the sharp-feature study's class metric (`EdgeClass`,
`ec_*`: the input's sharp edges by convex / concave, at the edge and on the offset surface's miter line; recall within 1 / 3
offsets) and the exact count of result triangles crossing the input (`fin_cross_input`). The simplification of every variant
keeps the input clear, as the library pipeline does since the contact fix.

```
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- out.jsonl proc:all <T1 meshes> -- A,KR
```

Master 14a27e45 + the PR, one process, 4-core container, 300 / 3000, medians (rows: runs/alpha-wrap-3, aw3/features/kr_final.jsonl;
the study's probe variant on the same run: aw3/features/t1.jsonl):

| T1 (20) | A | KR | the study's probe K (same run) |
|---|---:|---:|---:|
| triangles / A | 1 | 0.722 | 0.721 |
| clean, exact crossings of the input | 20/20, 0 | 20/20, 0 | 20/20, 0 |
| pipeline time | 3.79 s | 5.06 s (pass 0.79 s) | |
| angle min / p01 | 4.67 / 11.5 | 5.53 / 11.0 | 5.53 / 11.0 |
| edge F 0.1 % | 0.61 | **0.875** | 0.876 |
| crease normal at 2 offsets | 14.7 deg | **4.67 deg** | 4.63 deg |
| concave crease on the miter line within 1 offset | 0.022 | **0.745** | 0.746 |
| convex within 1 offset | 0.832 | 0.957 | 0.957 |

Procedural solids (6): 6/6 clean, 0 crossings, 0.36x triangles, concave within 1 offset 0.016 -> 0.981, crease normal 5.8 -> 0.03
deg, the same operation counts as the study's probe on every solid. What it cannot do (the study): creases of features smaller
than alpha, corners (three planes).

## Mode `bound`: upper bound for provable sharp-feature recovery (2026-11-22, HP 4)

`Bound.cs`, for [PROVABLE_SHARP_WRAP_STUDY.md](../../docs/research/PROVABLE_SHARP_WRAP_STUDY.md) (plan #1280). No library change.

```
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- bound out.jsonl <case>... [-- A,K,KC,KCK,KO,KOC,O]
python3 benchmarks/SharpFeatureProbe/bound_tables.py out.jsonl
```

Cases: `[soup:]<solid>[@rot|@far|@rotfar]` or `twobox[@...]`; solids: the six above, `gear`, `finegear`, `microgear`, `fillet`,
`wedge:<deg>`, `ridge:<deg>`, `notch:<alphas>`. The oracle `O` is the mitered offset of the clean reference, built by moving its
vertices; its sharp edges and corners are the network every variant is measured against. `KC` adds a corner step through the
pass's own checked move, `KO` gives the pass the clean reference of a dirty input.

Result (65 cases, master ed93ef26, tables in [results/bound_tables.md](results/bound_tables.md)): all 270 wrap-based results valid;
clean solids, crease length within 0.25 offsets of a sharp result edge: A 0.001, K 0.945, KC 0.954, O 1; corners A / K 0, KC 0.86;
soups K 0.00 (no shared edges; KO equals the clean K), two overlapping boxes K 0.80-0.82, KO 0.94-0.96; O valid on 64 / 65 (not on a slot one offset wide) with 4-8 times fewer triangles than K.

## Mode `varifold`: a kernel varifold distance as a quality measure (2026-11-22)

`Varifold.cs`, `VarifoldMeasure.cs`, for [VARIFOLD_WRAP_QUALITY_2026-11.md](../../docs/research/VARIFOLD_WRAP_QUALITY_2026-11.md).
No library change.

```
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- varifold out.jsonl <item>... [-- sigmas=5,10,20,40 q=1]
python3 benchmarks/SharpFeatureProbe/varifold_tables.py out.jsonl [more.jsonl]
```

Items: a case of `bound` (plus `fin:<alphas>`, a thin wall, and `fslot`, a slot with filleted bottom edges): variants R (raw
wrap), A (pipeline), K (feature pass, then the simplification) against the oracle O and the input I; `floor:<case>` (O against
itself with another triangulation); `bevel:<w,...>`, `count:<w>`, `shift:<x,...>` (controlled damage of a prism, no wrap);
`pose:<case>` (similarities of both meshes); `selftest` (closed form: two parallel squares; exit code 1 above 1e-4). sigma in
offsets. The distance is `|S - T|^2 / (|S|^2 + |T|^2)` for the normal kernels mass (1), current (u), varifold (u^2), oriented2 and
oriented8 (((1 + u) / 2)^m), Gaussian in space; beside it the sampled Hausdorff distance, the mean distance, the mean normal
angle and the area ratio.

Before and after (16 clean cases, master 57623890, 4-core container; oriented8, sigma = 10 offsets, reference O; tables in
[results/varifold_tables.md](results/varifold_tables.md)):

| | plain wrap (A) | feature pass (K) | A / K median (min - max) |
|---|---:|---:|---:|
| varifold distance, median | 4.5e-4 | 9.8e-6 | 37.5 (3.2 - 81) |
| equivalent chamfer width, offsets | 0.8 - 3.4 | 0.16 - 0.5 (V-notches 0.8, 1.9) | |
| Hausdorff (sampled), offsets | 0.8 - 15 | 0.5 - 7 | 1.35 (1.0 - 2.2) |
| mean distance (Chamfer) | | | 32.5 (1.4 - 74) |
| mean normal angle | | | 23.1 (1.6 - 42) |
| area defect | | | 34.8 (9.6 - 390), smallest on results with 4 - 8 % of the creases missing |
| every varifold kernel against the input I | | | 0.99 - 1.14 (the offset dominates) |

Time of a fresh pair (median): 5.3 s at sigma = 10 offsets, 1.5 s at 20, 0.5 s at 40 (the pipeline: 4.9 s); sigma = 20 separates
as well as 10. The quadrature floor is 1e-6 (0.1 offsets of chamfer width); 2^k scales give the same value bit for bit, a
rotation, a translation or a scale alone agree to 1e-8, all three together at coordinates of 6e6 to 6e-6.

## Mode `soup`: creases and curvature without connectivity (2026-11-24)

Study [docs/research/VARIFOLD_FEATURES_CURVATURE_2026-11.md](../../docs/research/VARIFOLD_FEATURES_CURVATURE_2026-11.md): the
unoriented varifold of a broken soup (or a point cloud) for crease detection and curvature, against the welded dihedral,
`MeshPrincipalCurvature` after a weld, a PCA surface variation and a 2-jet fit. Procedural shapes only (`SoupShapes.cs`: box,
slot, vnotch, fillet, rbox), breakages in `SoupBreak.cs`, methods in `SoupFeatures.cs`, driver `SoupRun.cs`.

```
benchmarks/SharpFeatureProbe/run_soup.sh            # all runs (about 25 min on 4 cores), raw rows and tables in results/soup/
SharpFeatureProbe soup crease <out.jsonl> [tris=50000] [shapes=...] [breaks=clean;soup;nonconf;...] [c=2] [tol=0.3]
SharpFeatureProbe soup curv   <out.jsonl> [tris=50000] [shapes=fillet,rbox] [breaks=...] [eps=3,5]
SharpFeatureProbe soup cloud  <out.jsonl> [tris=50000] [shapes=fillet,rbox] [noise=0,0.05,0.2] [eps=3,5]
SharpFeatureProbe soup time   <out.jsonl> [sizes=10000,50000,100000,200000]
SharpFeatureProbe soup check  <out.jsonl>          # threads 1 / 4, repeated runs, the Similarity.All() list
python3 benchmarks/SharpFeatureProbe/soup_tables.py benchmarks/SharpFeatureProbe/results/soup
```

Result (median of box, slot, vnotch, fillet at 50k triangles; [results/soup/tables.md](results/soup/tables.md)): crease F1 of
the varifold two-plane test 0.998-1.000 on every breakage up to `mix:0.5` (welded dihedral: 0.56 on T-junctions, 0.08 with 20 %
flips, 0.03 at `mix:0.5`), 2.1 s at 143k triangles. Curvature: the varifold estimator beats weld + `MeshPrincipalCurvature` on
broken soups, the 2-jet fit beats or ties it everywhere. Bit-identical across threads and runs and under 2^k scales.

### `soup soupwrap`: the varifold crease input of the sharp-feature pass (2026-11-24, #1541)

```
SharpFeatureProbe soup soupwrap <out.jsonl> [tris=100000] [shapes=slot,vnotch,box,fillet] [breaks=...] [radius=3.5]
SharpFeatureProbe soup wrapbound <out.jsonl> [tris=100000]     # the cost bound of the design (before the build)
SharpFeatureProbe soup wrapbreak <out.jsonl> [tris=100000]     # the wrap's time per breakage (issue #1542)
```

For each case the wrap of the broken soup gets three passes:

| row | input of the pass | creases from |
|---|---|---|
| before | the soup | the dihedral |
| after | the soup | `VarifoldCreases` |
| oracle | the clean copy | its exact creases |

The ceiling is the clean copy wrapped. Metric: recall and precision of the result's sharp edges against the offset surface's
creases of the broken input, moved with the gaps (`MiterMetric`).

Result at 100k ([design/VARIFOLD_CREASE_INPUT.md](../../docs/design/VARIFOLD_CREASE_INPUT.md) section 9, raw rows
`results/soup/soupwrap.jsonl`):

- unwelded, T-junction, duplicated and flipped soups go from recall 0.84-0.98 to the ceiling (0.98-1.00);
- jittered soups with the fitted vertex planes (section 10) reach the oracle;
- the varifold costs 0.20-0.65 s, 7-21 % of the wrap;
- every result is clean.

## Mode `postpasses`: parallel independent-set rounds for snap and feature post-passes (2026-12-01, PR #2053)

`PostPassRounds.cs` benchmarks `AlphaWrapSnapPass` and `AlphaWrapFeaturePass` on procedural solids (`Gear24`, `BumpySphere`,
`ThinPlate`) at normal and large wrap resolutions, reporting median wall time over 5 measured iterations (1 warm-up) and
process-wide managed allocations (`GC.GetTotalAllocatedBytes(true)` across all threads).

```
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- postpasses
```

Back-to-back comparison of clean `master` (`6188c1ff`, serial vid-order passes) vs PR #2053 (`f9b22457`, independent-set rounds
with `RoundWindow = 256` at `T=1` and `T=all`, 2-core Linux x64, Release, median of 5):

| Pass / Case (verts/tris) | `master` ms (MB) | PR `T=1` ms (vs `master`) | PR `T=all` (2 cores) ms (speedup) | PR alloc MB (delta) |
|---|---:|---:|---:|---:|
| Snap `Gear24` normal (13.2k/26.5k) | 530.1 (29.7) | 536.5 (+1.2%) | **309.5 (1.71x)** | 11.0 (-63%) |
| Snap `BumpySphere` normal (7.1k/14.2k) | 216.4 (16.4) | 218.0 (+0.7%) | **136.2 (1.59x)** | 6.4 (-61%) |
| Snap `ThinPlate` large (33.8k/67.5k) | 1411.4 (80.3) | **1317.0 (-6.7%)** | **821.2 (1.72x)** | 32.8 (-59%) |
| Snap `Gear24` large (54.1k/108.1k) | 2255.9 (121.1) | **2147.7 (-4.8%)** | **1341.7 (1.68x)** | 44.6 (-63%) |
| Feature `Gear24` dihedral normal | 524.8 (36.1) | **475.1 (-9.5%)** | **319.5 (1.64x)** | 22.2 (-39%) |
| Feature `Gear24` varifold soup normal | 668.4 (68.3) | **623.0 (-6.8%)** | **408.5 (1.64x)** | 54.3 (-21%) |
| Feature `ThinPlate` dihedral large | 396.8 (52.0) | **355.7 (-10.4%)** | **267.2 (1.49x)** | 47.7 (-8%) |
| Feature `Gear24` dihedral large | 1287.3 (105.6) | **1263.2 (-1.9%)** | **860.0 (1.50x)** | 77.3 (-27%) |

Note: the `W=0` column printed by `postpasses` runs `RoundWindow = 0` on the PR branch (pre-PR serial vertex order with the
shared `ClearReadOnly` and in-place `TriangleHashGrid.Update` helpers, producing the bit-identical result as `master`), not the
unmodified `master` binary.

## Feature pass K follow-ups: corners and bounded retries (2026-12-01)

All benchmark geometries below are generated procedurally (`Procedural.cs` and `Bound.cs`; no mesh files committed).

```
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- bound out.jsonl box lshape octant slot vnotch chamfer gear fillet twobox fslot wedge:45 ridge:60 -- K
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- proc_kr.jsonl proc:all -- KR
dotnet run -c Release --project benchmarks/SharpFeatureProbe -- postpasses
```

Back-to-back `bound -- K` comparison of `origin/master` (`b8ca5512`) vs corners + bounded retries (`Corners = true, RetryRefused = true`), 2-core Linux x64, Release, 300 / 3000:

| Case (`net_corners`) | `corner025` before -> after | `corner1` after | `corner_max` (offsets) before -> after | `cov025` before -> after | `clean` / `cross_input` |
|---|---:|---:|---:|---:|---|
| `box` (8) | 0.00 -> **1.00** | **1.00** | 0.69 -> **0.00** | 0.953 -> 0.955 | True / 0 |
| `lshape` (12) | 0.00 -> **0.92** | **0.92** | 6.83 -> 6.83 | 0.963 -> 0.970 | True / 0 |
| `octant` (14) | 0.00 -> **0.86** | **0.86** | 10.03 -> **6.06** | 0.940 -> 0.946 | True / 0 |
| `slot` (16) | 0.00 -> **0.81** | **0.81** | 10.33 -> **8.26** | 0.960 -> 0.967 | True / 0 |
| `vnotch` (14) | 0.00 -> **0.86** | **0.86** | 7.80 -> 7.80 | 0.928 -> 0.936 | True / 0 |
| `chamfer` (16) | 0.38 -> **1.00** | **1.00** | 0.70 -> **0.00** | 0.951 -> 0.959 | True / 0 |
| `gear` (96) | 0.01 -> **0.77** | **0.77** | 10.51 -> 10.51 | 0.920 -> **0.956** | True / 0 |
| `fillet` (0) | NaN -> NaN | NaN | — (0 false corners) | 0.963 -> 0.963 | True / 0 |
| `twobox` (20) | 0.00 -> **0.65** | **0.85** | 5.83 -> 5.83 | 0.818 -> 0.825 | True / 0 |
| `fslot` (12) | 0.00 -> **1.00** | **1.00** | 1.28 -> **0.00** | 0.952 -> 0.959 | True / 0 |
| `wedge:45` (14) | 0.00 -> **1.00** | **1.00** | 12.90 -> **0.16** | 0.942 -> 0.949 | True / 0 |
| `ridge:60` (6) | 0.00 -> **1.00** | **1.00** | 1.99 -> **0.00** | 0.888 -> 0.893 | True / 0 |

- **6 procedural CAD solids combined:** **72/80 = 90.0%** of corners within 0.25 offset (and 1.0 offset) after simplification (77/80 = 96.3% before simplification, matching the oracle corner step `KC` on `lshape`, `octant`, `slot`, and `vnotch`); 12/12 clean, 0 input crossings, 0 false corners on `fillet`.
- **`proc:all -- KR` (6 procedural CAD solids):** 6/6 clean, 0 crossings, median edge F 0.1% `0.9972`, median crease normal at 2 offsets `0.035°`, median concave within 1 offset `0.991`, `angle_min >= 10.02°`.
- **Pass time (`postpasses`, `W=256, T=all`, median of 5 vs PR #2053 baseline):** `Gear24` dihedral normal `319.5 -> 319.2 ms` (-0.1%), `Gear24` varifold soup `408.5 -> 444.8 ms` (+8.9%), `ThinPlate` large `267.2 -> 235.4 ms` (-11.9%), `Gear24` large `860.0 -> 781.8 ms` (-9.1%).


