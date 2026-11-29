# TerrainBenchmark

Benchmark of the terrain functions of geometry3Sharp on real, openly licensed geodata of an open-pit mine:
TIN volumes between surveys, safety lines at crests, terrain offsets, dual contouring of TINs and point
clouds, the ground filter, geodesic distances and the mesh repair on terrain TINs.

## Data
Geobasis NRW (North Rhine-Westphalia, Germany), <https://www.opengeodata.nrw.de/produkte/geobasis/hm/>,
license **Datenlizenz Deutschland – Zero – Version 2.0** (dl-de/zero-2-0, <https://www.govdata.de/dl-de/zero-2-0>).
ETRS89 / UTM zone 32N (EPSG:25832), heights DHHN2016. No geodata is committed; `fetch_data.py` downloads
fixed tiles (sha256 in `data/files.sha256`) and converts them.

| name | product | content |
|---|---|---|
| `dgm2022` | DGM1 (GeoTIFF), airborne laser scan 2022 | 1 m terrain grid, 3 x 4 km of the Hambach lignite mine (E 326–329 km, N 5640–5644 km): cut faces of the advancing pit and the internal dump |
| `bdom2025`, `bdom2025_1m` | bDOM50 (LAZ), aerial images 2025 | 0.5 m image-based surface model of the same area; `_1m` resampled to the DGM nodes. In the active pit (bare faces and benches) surface = terrain, so DGM 2022 vs bDOM 2025 are three years of real excavation and dumping (about 20 Mio. m³ cut per km²) |
| `3dm_322_5642`, `3dm_327_5641` | 3D-Messdaten (LAZ), laser scan 2022 | classified point clouds (9–12M points per km²): the pit edge with the remains of the Hambach forest, and the pit interior |

Note: in these clouds class 2 is ground, class 1 unclassified (vegetation, buildings, vehicles), class 20
is mostly near the ground (median 0.1–0.3 m above the DGM) with a tail up to 20 m, class 26 synthetic points.

## Usage
```
pip install numpy tifffile imagecodecs laspy lazrs
python3 fetch_data.py                 # ~0.9 GB downloads, ~0.8 GB converted
BENCH_P=1 ./run_all.sh all            # all cases, results/all.jsonl (the 24M+24M triangle cases need ~10 GB)
./run_all.sh safety '^safety'         # only cases matching a regex
python3 analyze.py results/all.jsonl  # tables; volumes against the numpy reference
./run.sh tdc grid=dgm2022 win=326000,5641000,327000,5642000 coords=local   # a single case
```
Each case runs in its own process with a timeout (`TIMEOUT`, default 1800 s) and prints one JSON line
(timings, peak memory, results, checks); exceptions, timeouts and crashes are recorded too. `coords=utm`
keeps the UTM coordinates (~3.3e5 / 5.6e6), `coords=local` shifts everything to the window corner.

## Checks (independent of the code under test)
- **Volumes** (`reference.py`, numpy): on a common grid both TINs (cells split along the same diagonal)
  have the same triangles, the difference is linear per triangle, and its positive and negative parts are
  integrated in closed form (exact). Different grids (1 m DGM vs 0.5 m bDOM, offset by 0.25 m): both TINs
  sampled on a 0.125 m grid (midpoint rule; 0.0625 m changes cut by 5e-8, fill by 4e-5). Also the plain
  DEM of difference (sum of height differences x cell area) for comparison.
- **Surface distances** (`Checks.SurfaceDijkstra`): shortest paths on the grid TIN over 32 directions,
  each link measured exactly along the TIN: surface paths, so upper bounds of the geodesic distance (about
  1% long). Between nodes the bound goes through the cell corners (`SurfaceBound`); linear interpolation of
  the node values is no bound (too small at ridges of the distance field). The straight 3D distance is a
  lower bound.
- **Offsets**: exact point-triangle distance of the result vertices to the grid TIN.
- **Repair**: still a height field (XY overlaps, exact predicates), the same top surface (vertical rays on
  200 x 200 samples against the grid TIN), boundary, closedness, down-facing area.
- **Ground filter**: confusion against the LAS classes (ground 2 vs non-ground 1) and against the DGM
  (accepted points more than 0.5 m above it).

## Results (4 cores, 16 GB; geometry3Sharp after the fixes below)

### TerrainVolumeDifference
| case | triangles | time | peak memory | error cut / fill |
|---|---|---|---|---|
| DGM 2022 vs bDOM 2025 on the DGM grid, 1 km² | 2M + 2M | 17 s | 1.0 GB | 1e-14 / 8e-15 (exact) |
| same, 4 km² | 8M + 8M | 69 s (31 s without the height-field check) | 3.9 GB | 6e-14 |
| same, 12 km² | 24M + 24M | 177 s | 9.4 GB | 4e-13 / 1e-14 |
| DGM 1 m vs bDOM 0.5 m (different grids), 1 km² | 2M + 8M | 29 s | 2.9 GB | 4e-7 / 1e-4 (sampling) |
| same, 4 km² | 8M + 32M | 116 s | 9.9 GB | 3e-7 / 1e-4 |
| both simplified with TerrainDualContouring, tol 0.05 / 0.2 m, 1 km² | 1.5M / 0.4M | 3.7 / 1.0 s | | 1e-6 / 6e-5 (cut), 0.2% / 1% (the small fill) |

UTM and local coordinates give identical volumes. The 12 km² window: 144 Mio. m³ cut, 129 Mio. m³ fill.
The plain DEM of difference differs from the TIN volume by 0.02–0.16% (half cells at the window border).

### Repair of terrain TINs (500 x 500 m, 0.5M triangles)
Variants: the clean grid TIN; 2 x 2 tiles not welded (seams); tiles overlapping by 2 cells; 16 no-data holes.

| method | result |
|---|---|
| `MeshAutoRepair`, also with `PostRepairCleanup` | closes the outer boundary with a lid: a closed solid, 1.2–1.4M triangle pairs overlap in XY, the lid lies up to 19–23 m above the pit floor (1 km²: 38 m) |
| `MeshRobustRepair` | not clean (self-intersections), falls back to solidify: a closed coarse solid, top surface off by up to 4–23 m |
| `TerrainDualContouring` (rebuild from vertical rays) | seams welded, overlaps removed, holes kept as holes; a height field again, top surface within 0.24 m (p50 0.7 mm), 4–5 s |

`MeshAutoRepair` / `MeshRobustRepair` repair solids; an open terrain TIN always comes back closed. For terrain
use `TerrainDualContouring` (it also handles soups and overlapping survey files).

### TerrainDualContouring (vertical error at the DGM nodes)
| input | time | memory | triangles | RMS / p99 / max |
|---|---|---|---|---|
| DGM 1 km² (2M triangles), tol 0.05 m | 15 s | 1.1 GB | 0.82M | 2.6 / 8.4 cm / 1.0 m |
| same, tol 0.2 m | 13 s | 0.8 GB | 0.19M | 7.9 / 28 cm / 1.9 m |
| DGM 12 km² (24M triangles) | 300 s | 10 GB | 11M | 2.6 / 8.4 cm / 1.4 m |
| ground points of the laser scan, 1 km² (7.5–9.4M points) | 11–12 s | 2.2 GB | 1.2–1.4M | 3.0–4.6 / 11–16 cm |

The maxima are at vertical walls and conveyor/equipment edges. No XY overlaps, no NaN, UTM = local.

### TerrainGreedyTIN (greedy insertion, Garland and Heckbert 1995) vs TerrainDualContouring
Same DGM, vertical error at every grid node (rays against the result):

| method | area | triangles | max error | p99 | time | memory |
|---|---|---|---|---|---|---|
| TerrainGreedyTIN, MaxError 0.05 m | 1 km² | 0.76M | **0.05 m (guaranteed)** | 4.8 cm | 3.2 s | 0.55 GB |
| TerrainDualContouring, Tolerance 0.05 m (RMS) | 1 km² | 0.82M | 1.0 m | 8.4 cm | 15 s | 1.0 GB |
| TerrainGreedyTIN, MaxError 0.2 m | 1 km² | 0.20M | **0.20 m (guaranteed)** | 18 cm | 1.4 s | 0.38 GB |
| TerrainDualContouring, Tolerance 0.2 m | 1 km² | 0.19M | 1.9 m | 28 cm | 13 s | 0.8 GB |
| TerrainDualContouring, Tolerance 0.2 + MaxError 0.2 m | 1 km² | 0.32M | 0.92 m (walls finer than a cell) | 17 cm | 55 s | 1.2 GB |
| TerrainGreedyTIN, MaxError 0.5 m | 1 km² | 0.065M | 0.5 m | 42 cm | 0.7 s | 0.32 GB |
| TerrainGreedyTIN, MaxError 0.05 / 0.2 m | 12 km² | 9.9M / 2.8M | 0.05 / 0.2 m | | 56 / 16 s | 4.6 / 1.5 GB |
| TerrainGreedyTIN + RemoveVertices, MaxError 0.05 m | 1 km² | **0.52M** (-31%) | 0.05 m (guaranteed) | 4.8 cm | 21 s | 0.68 GB |
| TerrainGreedyTIN + RemoveVertices, MaxError 0.2 m | 1 km² | **0.12M** (-40%) | 0.20 m (guaranteed) | 18 cm | 5.8 s | 0.38 GB |
| TerrainGreedyTIN + RemoveVertices, MaxError 0.5 m | 1 km² | **0.036M** (-46%) | 0.5 m (guaranteed) | 43 cm | 2.7 s | 0.32 GB |

RemoveVertices removes vertices again where the retriangulated hole stays within MaxError (31–46% fewer
triangles here, 94% on synthetic benches). Data-dependent flips during the insertion (Garland and
Heckbert's variant) gave more triangles, not fewer, in all criteria tried (max error, sum of squares).
Seeding the insertion with the crests and toes of TerrainBreakLines (77k or, above 40 degrees, 6k nodes)
gave the same triangle count after RemoveVertices (119.7k–122.5k vs 119.6k at 0.2 m): the removal already
aligns the triangles with the break lines.
For a height grid, greedy insertion is 5–10x faster, needs less memory and guarantees the maximum error
at every node (the result is Delaunay in XY, so a height field by construction). TerrainDualContouring
remains the tool for broken meshes (soups, overlapping survey files) and point clouds.


### Fidelity of the simplified TINs (`gtin ... fidelity=1`, `MeshFidelityMetrics`)
The TerrainGreedyTIN results of the 1 km² window against the TIN of all 1M grid nodes (`fm_*` fields of
`benchmarks/Shared/FidelityFields.cs`, 50k samples; open terrain, so no volume IoU). Relative to the window's size
(1423 m): H * size and K * size² (`MeshCurvature`, Meyer et al. 2003), errors at corresponding points (mean of
both directions), W1 = 1-Wasserstein distance of the curvature distributions, totals Σ|H| A / size and Σ|angle
deficit| of the Valid vertices (grid TIN: 59.0 and 12844):

| MaxError | RemoveVertices | triangles | F 0.1 % | normal consistency | edge recall 0.5 % | H error | H W1 | K W1 | Σ\|H\| A / size | Σ\|deficit\| |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0.05 m | | 758k | 1.000 | 0.9962 | 0.999 | 40.7 | 9.7 | 2831 | 54.2 | 10496 |
| 0.05 m | yes | 525k | 1.000 | 0.9940 | 1.000 | 54.3 | 4.2 | 3774 | 60.2 | 9815 |
| 0.2 m | | 200k | 1.000 | 0.9927 | 0.998 | 61.0 | 34.0 | 9353 | 37.6 | 5772 |
| 0.2 m | yes | 120k | 1.000 | 0.9896 | 0.998 | 67.9 | 30.4 | 10161 | 40.1 | 4913 |
| 0.5 m | | 65k | 1.000 | 0.9885 | 0.976 | 71.8 | 50.5 | 13200 | 25.1 | 2644 |
| 0.5 m | yes | 36k | 1.000 | 0.9857 | 0.976 | 74.9 | 49.6 | 13902 | 25.2 | 2074 |
| 1 m | | 25k | 1.000 | 0.9836 | 0.912 | 76.4 | 60.8 | 15094 | 17.2 | 1181 |
| 1 m | yes | 12k | 1.000 | 0.9805 | 0.913 | 78.2 | 61.0 | 15561 | 16.4 | 798 |

- The F-score cannot tell the TINs apart: at 0.1 % of the size (1.4 m) every one is within the threshold. The
  curvature measures order them by MaxError, as do normal consistency and edge recall at a lower resolution.
- The pointwise H error is about the mean |H| of the grid TIN (82.6) already at 0.05 m: the 1 m laser scan grid
  carries curvature noise at the node spacing, which any simplification removes. The distribution distance and
  the totals show what is kept: the share of the grid's total |H| (92 % at 0.05 m, 29 % at 1 m) and of its total
  |angle deficit| (82 %, 9 %).
- RemoveVertices at 0.05 m keeps the curvature distribution better (H W1 4.2 instead of 9.7, total |H| 102 % of
  the grid's) at 31 % fewer triangles; at 0.2 m and above it is about the same.
- `coords=local` (0.2 m) gives the same values as UTM up to 1e-8 relative (H error 60.973698924 vs 60.973698712).
- The metrics take 16-35 s per case (50k samples, a 2M triangle reference).

### TerrainOffset (250 m crop, d = ±5, 20 m; 500 m crop, d = 10 m)
The distance of the result vertices to the terrain is |d| within -9 / +19 cm (p01 / p99: -3 / +6 cm), none on
the wrong side; 15–24 s for 250 x 250 m, 115 s for 500 x 500 m.

### TerrainSafetyLines (crests from TerrainBreakLines on the DGM, 3.4 km of crests in 250 x 250 m)
| mode | d | time | too close (along the surface) | distance - d: p01 / p50 |
|---|---|---|---|---|
| Horizontal | 5 m | 2.4 s | – (horizontal distance exact to 1e-9 m) | |
| AlongSurface (heat method) | 5 m | 11 s | 11% of the line points | -0.17 / +0.20 m (to re-measure: #1917 changed the remesh) |
| AlongSurface | 10 m (500 m crop) | 13 s | 8% | -0.34 / +0.50 m (to re-measure: #1917 changed the remesh) |
| Guaranteed | 5 m | 66 s | none | +0.01 / +0.11 m |
| Guaranteed | 10 / 20 m (500 m crop) | 266 / 108 s | none | +0.02 / +0.17, +0.03 / +0.19 m |

Guaranteed lies at the straight 3D distance (a lower bound) for certain; its certificate (upper bounds of
the excess, whole segments) is within 0.2 m for 96% (d = 5 m) to 76–82% (d = 10–20 m) of the samples, up to
0.9 m where the path along the terrain bends over another bench. AlongSurface is a best estimate, not a
bound: use Guaranteed for safety lines.

### MeshGeodesicDistance (heat method) vs surface Dijkstra
| case | vertices | time | relative error p01 / p50 / p99 |
|---|---|---|---|
| one source, 250 m / 500 m / 1 km | 62k / 250k / 1M | 3.6 / 19 / 210 s | -3.5 / -1.1 / +0.1% … -2.6 / -0.9 / +0.2% |
| 3100 crest vertices as sources, 250 m | 62k | 4.5 s | -2.9 / +2.5 / +11% |

### ClothSimulationFilter (1 km² laser scan tiles)
| tile | points | time | type I / type II | kappa | accepted > 0.5 m above the DGM |
|---|---|---|---|---|---|
| pit edge with forest | 12.1M | 10 s | 0.54% / 0.04% | 0.986 | 0.5% |
| same, cloth 0.5 m | 12.1M | 63 s | 0.004% / 0.63% | 0.996 | 1.2% |
| pit interior (benches, equipment) | 8.8M | 11 s | 1.8% / 1.1% | 0.59 (few non-ground points) | 0.4% |

1.0–1.3 GB; UTM = local.

## Library defects found with this benchmark (fixed, each with a test failing on the old code)
1. `MeshGeodesicDistance` stalled (Compute false after 140 s) on meshes with caps, eg the remeshed band of
   AlongSurface safety lines along real crests: now on the intrinsic Delaunay triangulation (15 s).
2. `MeshGeodesicDistance` with several sources put the surroundings of all but one source up to 5 m too
   far (AlongSurface safety lines too close to the crest): phi is now 0 at every source; a single source is
   not pinned (pinning one vertex made it up to 11% too short near the source on rough terrain).
3. `TerrainDualContouring` produced triangles overlapping in XY (24 in 11M, 46 from a point cloud), not a
   height field, so the volume of a simplified survey failed: overlapping merged cells are split.
4. New: `TerrainSafetyLines.Modes.Guaranteed` with a certified excess (the heat method has no direction of
   its error).

### TerrainSlopeDesign (`slope`, terrain phase 1a)

Procedural toes, no data needed: `dotnet bin/Release/net10.0/TerrainBenchmark.dll slope [toe=ngon|lshape|wavy] [n=24]
[r=200] [h=60] [ratio=1] [tol=0.01] [coords=utm|local]` (closed toe, slope outside, up to h above the toe). Printed: the
time per phase (`phase_*_s`, summed over the builds), the builds (`attempts`), the kernel's predicate calls and exact
fallbacks, the toe lowering, and the oracle (`Slope.IsSupportedBy`) time per output triangle. 4 cores, 2026-11-01,
`Tolerance` 0.01, slope 1:1:

| case | triangles | builds | time | insert / simplify | predicates (exact) | toe lowering | oracle |
|---|---|---|---|---|---|---|---|
| 24-gon r 20 m, h 6 m, local | 461 | 2 | 1.36 s | 0.62 / 0.52 s | 2.19M (3.7 %) | 1.3e-10 m | 0.95 µs |
| 24-gon r 200 m, h 60 m, local | 1230 | 2 | 8.6 s | 4.9 / 3.5 s | 36.2M (1.6 %) | 5.7e-10 m | 0.92 µs |
| 24-gon r 200 m, h 60 m, UTM | 1222 | 2 | 9.0 s | 5.0 / 3.8 s | 36.2M (2.7 %) | 4.7e-8 m | 1.2 µs |
| L shape 200 m, h 30 m, UTM | 548 | 1 | 0.62 s | 0.25 / 0.19 s | 0.39M (3.9 %) | 7.5e-9 m | 1.6 µs |
| wavy 64-gon r 100 m (toe ±4 m), h 30 m, UTM | 14577 | 3 | 43 s | 17 / 26 s | 79.5M (7.5 %) | 5.9e-6 m | 1.6 µs |

Constructions (vertex positions, heights) are all exact and correctly rounded: 2k to 290k per run, against millions of
predicates. The toe lowering is measured: the first build lowers by the rounding of one vertex (4 e_z), and a build whose
support check fails is repeated with 4 x the largest measured excess, so most cases take 2 builds. A derived start (the
a-priori bound e_z (1 + 4 D / h) per triangle) was considered: it needs the altitudes h of the rounded output triangles,
which exist only after the build, and the build depends on λ, so it is no proven bound before the first build; the
second build (about 2x the time, 4.8 s -> 9.0 s in the UTM case) is kept, and avoiding it is a candidate for 1c.

Before / after in #267, 24-gon r 200 m, h 60 m, UTM, one build each (the toe lowering then fixed at 514 e_z): 9.2 s
at 7e8d251 (simplify 6.1 s, 1.45M exact of 19.2M predicates); 4.8 s with failed merges not retried and the apex shortcut
(simplify 2.1 s, 0.49M of 18.1M). An earlier note of "> 30 min" here was wrong: that run was one command with four
cases in a row, stopped as a whole after 30 min. Open for 1c: the uneven toe (3 builds), the predicate count per
output triangle (15000 to 30000), the km-scale cases of TERRAIN.md section 8.


### TerrainSlopeDesign with a terrain (`slope ... terrain=wave`, terrain phase 1b)

The same toes in a grid terrain h above the toe with a wave of `amp` (default 0.2 h), grid spacing `tgrid`:
`dotnet bin/Release/net10.0/TerrainBenchmark.dll slope n=24 r=200 h=60 coords=utm terrain=wave tgrid=5 [composite=1]`.
`HeightLimit` comes from the terrain (its highest vertex + `Tolerance`). Printed in addition: the overlay and composite
phases, the catch lines and points, the composite and slope-region triangles, `XYOverlaps` of the composite and the
oracle on every slope-region triangle. 4 cores, 2026-11-02, `Tolerance` 0.01, slope 1:1, 24-gon:

| case | terrain tris | builds | time | overlay / composite | catch points | region / composite tris | overlaps | oracle | toe lowering |
|---|---|---|---|---|---|---|---|---|---|
| r 20 m, h 6 m, tgrid 1, local | 7688 | 3 | 2.9 s | 0.08 / 0.41 s | 606 (1 closed line) | 1157 / 7993 | 0 | 1157 / 1157 | 2.2e-11 m |
| r 20 m, h 6 m, tgrid 1, UTM | 7688 | 2 | 2.6 s | 0.09 / 0.43 s | 608 (1 closed) | 1205 / 8044 | 0 | 1205 / 1205 | 7.5e-9 m |
| r 200 m, h 60 m, tgrid 5, UTM | 28322 | 4 | 29.6 s | 0.27 / 0.91 s | 1282 (1 closed) | 3129 / 26384 | 0 | 3129 / 3129 | 1.6e-6 m |

The overlay and the composite are a few percent of the time; the rest is the slope surface of 1a, built up to the
terrain's highest point. The number of builds is 1a's at that height and does not come from the composite here: with
`composite=0` the last case also takes 4 builds (27.5 s), and 1a alone takes 2 to 3 builds for heights between 71.9 and
72.2 m (12.6 to 18.6 s). Where clipped slope triangles fail the support check, the composite raises the measured toe
lowering in the same loop (a build each). Avoiding repeated builds stays a 1c item.

### Terrain 1c, idea A: one build per margin, the toe lowering by re-realization

`TERRAIN_1C_PLAN.md`, idea A: the map is built once per margin δ from the specified toe, and a larger toe lowering λ
only realizes it again (z lowered by λ, exactly rounded), since lowering every plane by λ does not change any line of
two planes. Same machine, 2026-11-02, before = #285 (1b) head d38b030e, after = idea A; same commands as above
(`Tolerance` 0.01, 1:1):

| case | before | after | speedup | builds before / after | triangles |
|---|---|---|---|---|---|
| wavy 64-gon r 100 m (toe ±4 m), h 30 m, UTM | 44.6 s | 30.9 s | 1.44× | 3 / 2 | 14577 / 14577 |
| 24-gon r 200 m, h 60 m, UTM | 9.7 s | 5.2 s | 1.89× | 2 / 1 | 1222 / 1222 |
| 24-gon r 20 m, h 6 m, local | 1.39 s | 1.00 s | 1.39× | 2 / 1 | 461 / 461 |
| L shape 200 m, h 30 m, UTM | 0.93 s | 0.71 s | 1.31× | 3 / 2 | 567 / 567 |
| 24-gon r 200 m, h 60 m, UTM, `terrain=wave tgrid=5` | 36.4 s | 17.0 s | 2.14× | 5 / 2 | 2281 / 2281 |

The upper bound of the plan for the wavy case was 2.8× (one build left); 1.44× is reached because its second build is
a margin raise (a slope failure), which still needs a new map. The results are bit for bit those of a new build at
the final lowering (`TerrainSlopeOneBuildTests`, 19 cases: 20 builds saved, 14 with a raised lowering). The level line
of the cap now lies at H − λ (the map is lowered as a whole, the cap with it, so its lines stay where they are).

### Ramps (`slope ... ramp=1`, terrain ramps R1)

`ramp=1` adds a ramp from toe vertex 0 around the pit (`docs/design/TERRAIN_RAMPS.md`, R1): `rampsegs` path segments
(default n / 3), one per toe vertex, counter-clockwise (every bend turns away from the road, a flat kite each), grade
`rampgrade` % (default 8), width `rampwidth` (default 10 m), leaving the toe at `rampleave` (default 1.5) x the grade
over the slope. Printed in addition: the road and ramp-wall triangles; the oracle counts a road or wall triangle when
it is not steeper than its spec (its support is the library's check). 4 cores, 2026-11-13, `Tolerance` 0.01, slope 1:1,
24-gon r 200 m, h 60 m, UTM, 8 segments (479 m of road, 38 m up), warm medians:

| case | without the ramp | with the ramp | builds | slope triangles (road / wall) | oracle | overlaps |
|---|---|---|---|---|---|---|
| no terrain | 1.80 s | 6.7 s | 1 / 1 | 297 → 1148 (297 / 437) | 1148 / 1148 | 0 |
| `terrain=wave tgrid=5 composite=1` | 3.6 s | 12.1 s | 1 / 1 | 365 → 1400 (360 / 531) | 1400 / 1400, region 2169 / 2169 | 0 |

The ramp adds 15 pieces (8 road polygons and 7 bend kites, each with four corner fans) to the 24 of the toe, and the
insertion takes most of the time (5.3 of 6.7 s, 10.1 of 12.1 s); the facet angle is the same as without the ramp
(0.023 / 0.018 rad). During development the terrain case took 59 s: the road triangles' support was first checked at
the polygon's far corners, whose extrapolation of the rounding raised δ once, and a larger road margin then took the
facets' share (TERRAIN_RAMPS.md, "Margins"); with the support by the road plane and the margin δ sMin / 2 it takes one
build.

### Slope design on the Hambach DGM (`slope ... terrain=dgm`)

The DGM1 2022 of `fetch_data.py` (only the 12 DGM tiles are needed: `dgm2022`, 3 x 4 km, no gaps, z −325 to +103 m) as
the terrain: `slope ... cx=<E> cy=<N> cz=<toe z> terrain=dgm [grid=dgm2022] [tstride=1] [reach=400]`, the grid nodes
within `reach` of the toe, every `tstride`-th. A hypothetical new pit floor below the deepest part of today's pit
(E 328375, N 5642875, floor around −300 m), cut slope up to today's terrain, `Tolerance` 0.05 unless noted, 4 cores,
2026-11-02, with idea A of 1c:

| toe | grid | terrain tris | time | 1a / overlay / composite | builds | catch lines (points) | composite tris | overlaps | O1 | λ | status |
|---|---|---|---|---|---|---|---|---|---|---|---|
| octagon r 100 m at −330 m, 1:1.5 | 4 m | 124500 | 4.3 s | 2.2 / 0.58 / 0.85 s | 1 | 1 closed (967) | 122830 | 0 | 1511 / 1511 | 8.6e-8 m | Success |
| the same | 1 m | 2417800 | 43.6 s | 2.7 / 21.9 / 14.7 s | 1 | 1 closed (2651) | 2352484 | 0 | 3200 / 3200 | 3.7e-7 m | Success |
| L shape 120 m at −335 m, 1:2 | 2 m | 612180 | 12.5 s | 2.1 / 5.5 / 3.4 s | 1 | 2 closed (3049) | 542894 | 0 | 3319 / 3319 | 5.0e-6 m | Success |
| wavy 48-gon r 150 m (toe z ±4 m) at −340 m, 1:1.5 | 2 m | 749070 | 135 s | 132 s in 1a | 1 | – | – | – | – | 5.0e-9 m | **Failed** (non-manifold realization) |
| the same, after the fix of d744efb8 | 2 m | 749070 | 966 s | 926 / 20 / 9.3 s | 3 (δ 6.4e-5) | 1 closed (7523) | 960980 | 0 | 253093 / 253093 | 4.0e-5 m | Success, peak 5.1 GB |
| the same, with the needle flips | 2 m | 749070 | 157 s | 137 / 10.4 / 5.7 s | 1 | 1 closed (5105) | 794379 | 0 | 89355 / 89355 | 3.8e-6 m | Success, peak 2.9 GB |
| the same, `Tolerance` 0.2 | 2 m | 749070 | 92 s | 90 s in 1a | 3 | – | – | – | – | 1.1e-2 m | **SlopeViolation** (13 triangles at δ 5e-4) |

Without the terrain, the wavy toe succeeded up to h 60 m (12 s) and failed with `SlopeViolation` (1 triangle) at
h 100 m. After d744efb8 (two realization defects: needles from edge collapses next to collinear vertices, and faces
narrower than the rounding) h 100 m takes one build (24 s, a unit test now) and the full case succeeds, but its margin
was still raised twice, and the smaller facet share left a smaller facet angle, so 16 min and 253k slope triangles. The
cause: faces of the map between two creases that meet at an angle of 1e-12 (nearly coplanar tangent planes of
neighbouring apexes), which can only be triangulated into needles 90 m long and 1e-10 m wide; flipping needles thinner
than 64 ulps across their sides removes them (h 130 m: one build, 44 s instead of 3 builds and 157 s, a unit test).
The full case then takes one build, 157 s; what is left is the slope surface itself (insert 50 s, simplify 87 s),
ideas B to D of the 1c plan. Open, for 1c: the uneven toe at large heights (230 m here, reach about 350 m) fails in 1a, once with a
non-manifold realization that is reported as `Failed`, not caught by the check; and on the 1 m grid the overlay
(22 s) and the composite (15 s) dominate, which the band-only overlay of 5.5 addresses. Peak memory 3.1 GB on the 1 m grid.

After the local height limit (the cap at the highest terrain near the toe, raised while the region reaches it), the
overlay restricted to the terrain triangles within the box of the slope surface, the terrain check reduced to
finiteness, and the composite's overlap check restricted to the triangles it makes and their surroundings, with the
untouched terrain copied by vertex id (2026-11-02, the same machine; phase times summed over both builds; earlier
values in parentheses, from the tables above or the run before the composite change; the composite triangles are the
same):

```
dotnet bin/Release/net10.0/TerrainBenchmark.dll slope <toe> cx=328375.25 cy=<N> cz=<toe z> ratio=1.5 tol=0.05 terrain=dgm reach=450 [tstride=1|2] [composite=0]
```

| toe | grid | terrain tris | time | terrain check / 1a / overlay / composite | builds | catch lines (points) | composite tris | overlaps | O1 | λ | peak |
|---|---|---|---|---|---|---|---|---|---|---|---|
| one edge, 200 m at −320 m (N 5642700.5), catch line only | 1 m | 1978200 | **0.86 s** | 0.07 / 0.02 / 0.44 / – s | 2 | 1 (426) | – | – | – | 5.0e-9 m | 0.48 GB |
| the same, with the composite | 1 m | 1978200 | 2.3 s (5.6) | 0.09 / 0.02 / 0.48 / 1.4 s (4.6) | 2 | 1 (426) | 1972425 | 0 | 421 / 421 | 5.0e-9 m | 0.88 GB (1.06) |
| octagon r 100 m at −330 m | 1 m | 2417800 | 17.8 s (43.6) | 0.07 / 1.7 / 8.9 / 6.7 s (12.2) | 2 | 1 closed (2548) | 2352098 | 0 | 2920 / 2920 | 1.2e-7 m | 1.50 GB (3.1) |
| L shape 120 m at −335 m | 2 m | 612180 | 6.5 s | 0.03 / 1.0 / 2.8 / 2.3 s | 2 | 2 closed (2089) | 573032 | 0 | 2370 / 2370 | 2.4e-6 m | 0.64 GB |
| wavy 48-gon r 150 m at −340 m | 2 m | 749070 | 87.4 s (157) | 0.03 / 74.0 / 7.3 / 3.6 s | 2 | 1 closed (4357) | 759911 | 0 | 55769 / 55769 | 1.4e-6 m | 1.49 GB (2.9) |

(All rows at 1:1.5: the L shape row above at 1:2 is not comparable. Two builds: the
local cap was raised once.) One toe edge on the 1 m grid now gives its catch line in 0.86 s (before: 4.3 s, of which
the terrain check 2.8 s and the overlay index 1.1 s); with the composite it takes 2.3 s. Of the composite's 1.4 s
(instrumented once): the overlap check 0.13 s (3.3 s over the whole composite before), the slope part 0.16 s, and
1.0 s building the 2 million copied terrain triangles into the composite mesh. This phase split is the baseline for the band-only
overlay and composite (5.5 of the 1c plan); the peak of 3.1 GB on the 1 m grid is its memory target. On the wavy
toe the slope surface itself (insert and simplify, 74 s) is what remains, ideas B to D.

### The replacement output and the start of the local height limit (#307)

`composite=2` asks for `CompositeKind.Replacement`: only the part of the composite that replaces terrain triangles,
with the replaced triangles and the terrain vertex of each of its vertices. The checks join it with the untouched
terrain (outside the timing): `composite_tris` is then that of the full composite, and the overlap and oracle checks
run on it. `repeat=N` runs `Compute` N times on one instance: `slope_first_s` is the first call of the process (with
the JIT of the library's code), `slope_s` the median of the others (warm). The local height limit now starts at a
fixed point (one build where the raise took two), terrain triangles wholly in the region are skipped before their
CDT, and the composite's overlap check takes the nearby terrain from the overlay's pass. 2026-11-02, 4 cores, the
same command as above plus `composite=` and `repeat=`.

One toe edge (200 m at −320 m, N 5642700.5) on the 1 m grid, 1978200 terrain triangles:

| output | warm, median of 8 (min) | first call of a process (median of 7–11 processes) | #297, first call |
|---|---|---|---|
| catch line only (`composite=0`) | **0.14 s** (0.13 s) | 0.63 s | 0.93 s |
| replacement (`composite=2`): 1539 triangles for 7314 replaced | **0.28 s** (0.18 s) | 1.01 s | – |
| full composite (`composite=1`): 1972425 triangles | 0.94 s (0.59 s) | 1.61 s | 2.25 s |

The operation itself (warm) is well below 1 s for one edge with either the catch line or the replacement; the first
call of a process adds about 0.7 s of JIT. The full composite costs about 0.6 s more for building the 2 million
copied triangles into the output mesh.

The other cases (one process each, first call; before: the table above):

| toe | grid | output | time | builds | catch points | output tris (replaced) | joined tris | overlaps | O1 | peak |
|---|---|---|---|---|---|---|---|---|---|---|
| octagon r 100 m | 1 m | full | 6.8 s (17.8) | 1 (2) | 2419 | 2351468 | – | 0 | 2432 / 2432 | 1.25 GB (1.50) |
| the same | 1 m | replacement | 6.2 s | 1 | 2419 | 7933 (74265) | 2351468 | 0 | 2432 / 2432 | 1.20 GB |
| L shape 120 m | 2 m | full | 4.7 s (6.5) | 1 (2) | 2116 | 573104 | – | 0 | 2419 / 2419 | 0.65 GB |
| the same | 2 m | replacement | 4.9 s | 1 | 2116 | 6345 (45421) | 573104 | 0 | 2419 / 2419 | 0.67 GB |
| wavy 48-gon r 150 m | 2 m | full | 47.8 s (87.4) | 1 (2) | 4009 | 746831 | – | 0 | 43055 / 43055 | 1.40 GB (1.49) |
| the same | 2 m | replacement | 49.4 s | 1 | 4009 | 49946 (52185) | 746831 | 0 | 43055 / 43055 | 1.41 GB |

(The catch lines differ from the table above within Tolerance: the cap is another one, and with it the facets; see the
local height limit in TERRAIN_1C_PLAN.md.) On the larger toes the slope surface (wavy: insert and simplify 40 s) and the
overlay (octagon: 2.8 s) remain, the band-only overlay and ideas B to D.

### The slope surface: insert and simplify without wasted work (#307)

Found with a profile (`dotnet-trace`, sampled thread time, cross-checked with counters, since the sampler shows
allocation sites more often than tight loops), each step with the same output (triangles, lowering, catch points; the
predicate count unchanged except where noted):

- `Simplify`: two edges on the same kernel line are collinear without a predicate (the corners of faces split by a
  line that goes on are an exact zero, which the interval filter cannot decide: the exact stage ran every time);
  merge corner orientations are remembered (1.5M tests, 384k distinct); a worklist visits only changed faces and
  their neighbours, in the order of the reference (`Simplify_EqualsItsReference`: the same steps as master's
  Simplify, bit for bit, on 19 stress cases).
- The kernel's caches of plane lines and crossings: a pair hash that mixes both ids (the default hash of a long put
  millions of pairs into a few thousand buckets).
- `InsertPiece`: the relevance prefilter on the face's box before its corners (69 predicates fewer in the wavy case:
  faces narrower than the rounding, which the polygon test took as distance 0).
- Fewer allocations in the cycle walks of the insert.

| case | #297 | now (first call) | insert | simplify | predicates (exact) |
|---|---|---|---|---|---|
| 1a speed case (`slope toe=wavy n=64 r=100 h=30 coords=utm`) | 15.2 s | 7.5 s | 5.7 → 3.9 s | 8.8 → 2.9 s | 25.4M (1.93M) → 23.9M (0.49M) |
| wavy 48-gon r 150 m, Hambach 2 m, replacement | 49.4 s | 24.0 s | 27.8 → 9.7 s | 46.5 → 7.6 s | – |
| octagon r 100 m, Hambach 1 m, replacement (warm) | 24.4 s | 3.6 s (5.9 s) | 0.98 → 0.24 s | 0.78 → 0.04 s | – |
| L shape 120 m, Hambach 2 m | 6.7 s | 3.0 s (4.4 s) | | | |

One toe edge, 1 m grid, warm median of 8 on one instance (first call): catch line 0.17 s (0.72 s), replacement
0.26 s (1.15 s), full composite 0.96 s (1.66 s).

The wavy case now spends 9.7 s inserting (49M side tests, 4.2 s of them filtered and 0.38 s exact; 356k faces made,
12.7k left after simplify) and 7.6 s simplifying (330 rounds; 0.57M orientations, 532k of them exact, 2.8 s). An
experiment with a shuffled piece order (not committed) made 151k faces and 18M predicates instead (insert + simplify
17.7 → 5.8 s), but with another triangulation of the same surface (16007 instead of 46805 triangles): a randomized
order needs a canonical result first (idea D of the 1c plan).

### Randomized insertion with a canonical result (idea D, `TERRAIN_1C_PLAN.md` section 9)

The pieces in a seeded random order, the labels by (height, plane id), and `Simplify` as the canonical partition (one
convex face per part of a label component between the rays from its reflex corners). The output is the same for every
insertion order, and it has far fewer triangles. A/B on the same machine at the same time (2026-11-02), first call of
a process, median of 3 (the #314 head against #318):

| case | #314 | D | insert | simplify | slope triangles | region triangles |
|---|---|---|---|---|---|---|
| wavy 48-gon r 150 m, Hambach 2 m, replacement | 27.4 s | **8.8 s** (3.1×) | 9.7 → 3.4 s | 7.6 → 0.16 s | 475 | 43055 → 2268 |
| 1a speed case (`slope toe=wavy n=64 r=100 h=30 coords=utm`) | 7.3 s | **3.6–4.0 s** (1.9×) | 3.9 → 3.1 s | 2.9 → 0.18 s | 487 | – |
| L shape 120 m, Hambach 2 m, full | 4.9 s | 5.0 s | | | | |
| octagon r 100 m, Hambach 1 m, replacement | 6.1 s | 8.8 s | 0.48 → 0.44 s | 0.13 → 0.05 s | 409 → 159 | 2432 → 2278 |
| one toe edge, 1 m, catch line / replacement (warm, repeat=8) | 0.27 / 0.40 s | 0.28 / 0.41 s | | | | |

The octagon is slower: its slope faces are now large (159 triangles instead of 409), and the exact check of the
region triangles that the composite clips from them measures a support excess above the first toe lowering, so a
second realization runs, with a second overlay and composite (λ 3.0e-8 → 5.1e-8 m). The insert and simplify of the
map are faster there too. A way back is a first lowering that covers the clipped triangles (a change of the lowering's
estimate, with its bound review), or a check of the clipped triangles before the overlay is built again; not in #318.


### The band merge for needles at near-quadruple points (item 4, `TERRAIN.md` 5.4)

Needles whose short edge joins two crease vertices with plane sets that are not nested, closer than
`MinFeatureSize` but further apart than the merge radius 64 e_xy, are merged when they fail the exact check. The
band radius lives in the facets' slack, so designs without such needles are unchanged.

Setup:
- A/B on 2026-11-03, 4 cores, median of 2. Before is the master of #339, after is #350.
- The output hashes (`hash_surface`, `hash_region`, `hash_composite`: FNV over the vertices' bits and the triangles)
  compare the slope surface, the region and the composite bit for bit.
- The Hambach rows use the command of "Slope design on the Hambach DGM", with `composite=1`.
- The last row is the procedural repro of `TerrainSlopeBandRepairTests`:
  `slope toe=wavy n=48 r=150 h=60 cz=-340 ratio=1.5 tol=0.05 terrain=wave amp=20 tgrid=8 composite=1 coords=local`.

| case | before | after | band merges | outputs |
|---|---|---|---|---|
| one toe edge, 1 m | 1.78 s | 1.79 s | 0 | bitwise equal |
| octagon r 100 m, 1 m | 10.24 s | 9.96 s | 0 | bitwise equal |
| L shape 120 m, 2 m | 2.96 s | 2.93 s | 0 | bitwise equal |
| wavy 48-gon r 150 m, 2 m | 8.20 s | 8.35 s | 0 | bitwise equal |
| 1a speed case (`slope toe=wavy n=64 r=100 h=30 coords=utm`) | 3.92 s | 3.90 s | 0 | bitwise equal |
| procedural repro near the origin | `SlopeViolation` after 3 attempts, 6.93 s | `Success` in 1 attempt, 4.19 s | 1 (8.5e-12 m) | – |

A rejected variant reserved a share of `Tolerance` for the band, taken from the facets. It changed every design: the
facet angle shrank by 1–2 %, and the octagon took 10.2 → 14.3 s (one more λ round), although no design used the
band.

### The catch points' move in the budget, and its certificate (item (b), `TERRAIN.md` 5.5)

On a terrain, `Tolerance` / 4 is reserved for the move of the composite's catch points, so the facets are finer. An
exact certificate then bounds the surface's deviation at the moved points; if it does not fit, δ is raised.

Setup:
- A/B on 2026-11-03, 4 cores, 2 runs each. Before is master at cd7fb8ab, after is #363.
- The Hambach rows use the command of "Slope design on the Hambach DGM", with `composite=1`.
- "certificate" is the phase `certificate` (`SlopeComposite.SnapDeviation`) of the final build.

| case | before (s) | after (s) | attempts | realizations | slope triangles | certificate (s) |
|---|---|---|---|---|---|---|
| one toe edge, 1 m | 1.89, 2.04 | 1.93, 2.25 | 1 → 1 | 1 → 1 | 3 → 3 | 0.09, 0.09 |
| octagon r 100 m, 1 m | 10.64, 10.74 | 11.22, 10.83 | 1 → 1 | 2 → 2 | 159 → 182 | 0.27, 0.23 |
| L shape 120 m, 2 m | 3.08, 3.13 | 4.41, 5.13 | 1 → 1 | 2 → 3 | 255 → 294 | 0.06, 0.07 |
| wavy 48-gon r 150 m, 2 m | 9.32, 8.84 | 13.52, 13.78 | 1 → 1 | 2 → 3 | 474 → 565 | 0.21, 0.18 |
| octagon, 1 m, `localframe=1` | 11.07, 10.81 | 10.71, 11.11 | 1 → 1 | 2 → 2 | 159 → 182 | 0.01, 0.01 |
| 1a speed case (`slope toe=wavy n=64 r=100 h=30 coords=utm`, no terrain) | 4.14, 4.27 | 4.10, 4.25 | 1 → 1 | 2 → 2 | 487 → 487 | – |
| wavy 48-gon on waves amp 20, local | 4.52, 4.56 | 4.70, 5.40 | 1 → 1 | 4 → 3 | 371 → 413 | 0.03, 0.03 |
| wavy 32-gon on waves amp 10, local | 3.15, 3.05 | 4.44, 3.61 | 1 → 1 | 3 → 3 | 332 → 369 | 0.04, 0.03 |

What the numbers show:
- **Finer facets.** There are 10–19 % more slope triangles, and the time rises by 4–12 % where the realizations stay
  the same.
- **One more realization on the L shape and the wavy 48-gon (+46 %, +53 %).** Both times the composite's clipped
  region fails its support check twice:
  - λ is raised to 4 × the measured excess.
  - The next realization clips differently and measures an excess 10–14 × the first (L shape 7.1e-7 → 1.0e-5 m,
    wavy 7.3e-8 → 7.3e-7 m), so a third realization is needed.
  - This is the clipped-region item (face 1 of `TERRAIN.md` §11). It is a speed follow-up there.
- **The certificate costs 1.3–2.3 % of the run on the octagon, the L shape and the wavy case, and 4.5 % on the one
  toe edge.** On the toe edge about half of it is the JIT compilation of the certificate's code (the profile's
  unmanaged time), a fixed cost per process.
  - The certificate is fast because of four things:
    - an interval filter: heights and differences come from outward-rounded intervals, and are exact only where an
      interval is wide;
    - point queries in tiny boxes;
    - only the terrain triangles that meet the composite triangle;
    - the triangles of the move's sweep found by exact interior overlap (a box test took the fans around the far
      vertex, 8 × the triangles).
  - The first exact version took 14 % on the octagon.
- **Without the reserved share** (the certificate alone, δ raised where it fails), the run takes more attempts on the
  DGM:
  - one toe edge: 2 attempts, 3.2 s;
  - L shape: 2 attempts, 5.2 s;
  - wavy 48-gon: 3 attempts, 27 s.
  - On Mixed's 180 procedural designs at UTM, 7 need a second attempt.
  - So the share stays.


### RoundToGrid's upper bound (`slope ... round=w1,w2 zround=nearest|down margin=δ`, `TERRAIN_ROUND_TO_GRID.md`)

- `round=`: after the run, the slope region's and the slope surface's coordinates are rounded to each grid width (at the
  origin 0), and the exact checks run again. Each width gives a line: the triangles that flip or degenerate, get
  steeper, or lose their support.
- `zround=down`: rounds z down (a cut plane only lowers) instead of to nearest.
- `margin=`: sets `SlopeMargin`.

It runs only with a terrain and a composite, and it skips the fill pieces. The counts are exclusive, in this order:
flipped or degenerate, then steeper, then unsupported (of those not steeper).

On the Hambach cases about half of the region's triangles fail at 1 mm and at 0.1 mm with the default margin, and
21 % / 28 % (steeper / unsupported) at 1 mm with `margin=1e-4`. The table and the conclusion are in the design note.

## Directed closest-point terrain errors (`tdc`, `gtin`)

Both cases now emit `closest_*` fields against the input grid TIN, including when
`tdc` is constructed from a point cloud. For each sampled result point p, an
unrestricted AABB-tree query finds q on the full valid reference surface:

- `closest_d3_*`: length of p-q;
- `closest_dh_*`: length of its XY component;
- `closest_dv_*`: absolute Z component of the **same displacement**.

Units are meters, Z is up, direction is `result_to_reference`. This is not a ray
along a normal. Existing `dz_*` remains the vertical-ray error on its existing grid
node domain; `missed` and `xy_overlaps` remain visible. Small directed errors do
not establish coverage, absence of holes, or a symmetric Hausdorff bound.

Each component reports `_n`, `_min`, `_p01`, `_p50`, `_p99`, `_max`, `_mean`, `_rms`.
Quantiles use sorted index floor(p*(n-1)), as in `Checks.Stats`. The maximum is a
**sampled maximum**, not a certified bound. Sampling follows
`MeshFidelityMetrics.sample_surface`: stratified cumulative triangle area, uniform
sqrt-barycentric triangle interiors, `System.Random` seed 0. It is benchmark-local
because the existing sampler is internal; shared `fm_*` fields are unchanged.
`closest_samples=10000` selects the default count; any positive integer is accepted.
The JSON records count, seed, sampling, direction and units. Ties follow a fixed
tree's traversal, deterministically for that tree; horizontal/vertical components
need not survive arbitrary retriangulation of ambiguous equal-distance surfaces.

`closest_valid`, `closest_invalid` (failed queries), `closest_missing` (requested
samples not generated), `closest_invalid_reference_triangles`,
`closest_invalid_result_triangles`, and `closest_missing_grid_triangles` expose
validity and no-data exclusions. Non-finite or zero-area triangles are excluded.
`closest_status` is `ok`, `partial` (exclusions or missing/failed samples), or
`unavailable` (no valid correspondences). With no valid samples only `_n=0` is
emitted; no finite zero or sentinel distance is substituted. Partial statistics
refer only to valid correspondences, not to a complete surface measurement.

`closest_reference_s`, `closest_tree_s`, and `closest_measure_s` separately time
grid-TIN construction, reference filtering/tree construction, and sampling plus
queries/statistics. Existing algorithm and check timers exclude these phases;
`total_s` and process peak memory naturally include them.

### Validation and reproduction

No external geodata is needed. `test_analysis.py` writes a temporary procedural
plane grid; integration exercises both commands and the additive JSON schema.
The analyzer accepts old rows without the fields and prints `-` for unavailable
values. CI runs its compatibility and integration tests.

```sh
dotnet test tests/geometry3Sharp.Tests -c Release -f net10.0 --filter FullyQualifiedName~TerrainDistanceMetric
dotnet build benchmarks/TerrainBenchmark -c Release
TERRAIN_BENCHMARK_DLL="$PWD/benchmarks/TerrainBenchmark/bin/Release/net10.0/TerrainBenchmark.dll" python3 -m unittest discover -s benchmarks/TerrainBenchmark -p 'test_*.py' -v
python3 benchmarks/TerrainBenchmark/check_closest_mutations.py dotnet /tmp/terrain-mutations.json
python3 benchmarks/TerrainBenchmark/verify_closest.py --dotnet dotnet --base /path/to/base/TerrainBenchmark.dll --current "$PWD/benchmarks/TerrainBenchmark/bin/Release/net10.0/TerrainBenchmark.dll" --out /tmp/terrain-closest-evidence.json
```

The analytic tests independently check planes, steep facets, all triangle
features, queries outside the footprint, a brute-force projection/segment oracle,
invalid inputs, same-row reuse, fixed-tree ties, area weighting, nonconstant
statistics, and `Similarity.All()` with components recomputed in the fixed Z-up
frame. Four controlled faults replace 3D distance with vertical distance, zero the
horizontal component, mix correspondences, and cap the search. Each must fail the
actual linked-helper tests before the restored implementation is accepted.

Measured on 2026-11-07, .NET SDK 10.0.403, baseline `a482d490`, using the
`verify_closest.py` command above after the builds completed. [Compact summary](validation/closest_runs_2026-11-07.json)
(written by the script; command template, grid checksums, local/UTM placement, the pre-existing
non-timing fields once per case and every new field per sample count; machine paths and
run-to-run timings other than the two closest-point phase times are not kept).
The 48 synthetic rows cover 24×24 flat, sloping and ridge grids, both operations,
both placements, and 1k/10k/50k samples. All pre-existing non-timing fields match
base exactly; the new distance fields are absent on base. Terrain algorithms and
production geometry code are unchanged. No local Hambach geodata was available;
these measurements make no large-TIN performance claim.

Ridge, local coordinates (meters; single-process phase times, including first-use
JIT; no concurrent build/benchmark):

| case | samples | d3 mean | d3 p99 | d3 sampled max | tree/filter s | sample/query/stats s |
|---|---:|---:|---:|---:|---:|---:|
| tdc | 1,000 | 0.0244075 | 0.122011 | 0.132951 | 0.002699 | 0.009804 |
| tdc | 10,000 | 0.0245089 | 0.121042 | 0.223753 | 0.002626 | 0.066025 |
| tdc | 50,000 | 0.0245987 | 0.124365 | 0.266895 | 0.002492 | 0.213292 |
| gtin | 1,000 | 0.0058433 | 0.0428042 | 0.0685863 | 0.002581 | 0.008464 |
| gtin | 10,000 | 0.0057598 | 0.0492665 | 0.0705479 | 0.002702 | 0.065164 |
| gtin | 50,000 | 0.0057979 | 0.0503305 | 0.0718491 | 0.003299 | 0.206402 |

10k is the default compromise for reporting distributions: the ridge mean is
within 0.7% and p99 within 2.7% of the 50k estimate for both operations. The tdc
sampled maximum still changes substantially; this is why it is not called a global
bound. Increase `closest_samples` when studying the tail. The analytic sloping
plane test separately distinguishes d3=sqrt(2) from a vertical-ray error of 2,
with dh=dv=1 at its known correspondence.

[Captured checks](validation/closest_checks_2026-11-07.json): 9 targeted .NET tests,
2 Python tests (including both CLI integrations), net48 builds, API-validated core
and Clipper2 packs, and both package smoke tests pass. Existing compiler warnings
remain. [Controlled mutation output](validation/closest_mutations_2026-11-07.json):
vertical-instead-of-3D fails 3 tests, zero-horizontal 3, mixed-correspondence 2,
capped-search 8; restored implementation passes all 9. The full unrelated .NET
test suite and net48 execution were not run locally; CI runs those suites.

## TIN spike: error-driven rounds around QualityMesh2 (2026-11-09)

`tinspike n=<nodes per side> eps=<m> frac=<threshold fraction>` runs method B2 of
[TERRAIN_DGM_TO_TIN.md](../../docs/design/TERRAIN_DGM_TO_TIN.md) on a procedural grid (hills, an open pit with 8 benches, 2-3 cm of
roughness; cell 1 m, no breaklines, no gaps yet) and compares it with `TerrainGreedyTIN` (same grid, `MaxError = eps`). B2: a constrained
Delaunay triangulation (`QualityMesh2`, `MinAngle 0`) of the selected nodes in grid index space, an exact error scan of the real mesher output, and
the nodes next to the worst violations of every bad triangle are added, until the error is within `eps`. "node": the guarantee is the error at the
grid nodes (as `TerrainGreedyTIN`); "surface": the guarantee is the exact surface error against the grid TIN (overlay vertices: grid nodes inside a
triangle, and crossings of its edges with the lines x = i, y = j and the diagonals; a cell whose four corners are all vertices but whose diagonal
differs from the grid's gets that diagonal as a locked segment). Cloud runner, 1 run each (timings single shot), 513 x 513 nodes (263 169), eps 0.1 m:

| Method | Vertices | vs greedy | Time | Rounds | Node error | Surface error |
|---|---|---|---|---|---|---|
| TerrainGreedyTIN | 5019 | 1.00 | 0.15 s | | <= 0.1 | not measured |
| TerrainGreedyTIN + RemoveVertices | 1958 | 0.39 | 0.56 s | | <= 0.1 | not measured |
| B2 node guarantee, frac 0 (every violation each round) | 8096 | 1.61 | 0.86 s | 20 | 0.0999 | not measured |
| B2 node guarantee, frac 0.5 | 7042 | 1.40 | 2.4 s | 75 | 0.0999 | not measured |
| B2 node guarantee, frac 0.7 | 6604 | 1.32 | 4.3 s | 158 | 0.0999 | not measured |
| **B2 surface guarantee**, frac 0 | 10 748 | **2.14** | 1.6 s (**10.8x**) | 26 | 0.0997 | 0.09993 |
| B2 surface guarantee, frac 0.5 | 10 651 | 2.12 | 5.8 s | 110 | 0.0998 | 0.09998 |
| B2 surface guarantee, frac 0.7 | 10 355 | 2.06 | 10.9 s | 238 | 0.0998 | 0.09999 |

Findings: (1) the time is the mesher: 90 % or more of the time is the `QualityMesh2` call of the rounds, each round a full constrained Delaunay of the
current vertices (the error scan is 0.2-0.4 s in total); fewer rounds cost more vertices (frac 0 -> 0.7: 20 -> 158 rounds, 8096 -> 6604 vertices).
(2) the surface guarantee costs +33 % vertices (10 748 against 8096) and +88 % time at frac 0 against the node guarantee; 1462 diagonals had to
be locked, each adds its two corners. (3) Against the stop rule of D8 (more than 2x the vertices or 5x the time of `TerrainGreedyTIN`): the surface
guarantee is at 2.06-2.14x the vertices and 10.8x the time of the plain greedy, and 5.3x the vertices of greedy with `RemoveVertices` (the
fair comparison for a minimum); the node guarantee is at 1.3-1.6x and 5.7x. Not measured: real DGM data (the Hambach data need the download of `fetch_data.py`),
breaklines, gaps, 12 km^2 windows, the surface error of the greedy results.

### Variant (c): greedy selection, one constrained Delaunay pass, surface correction (owner choice 2026-11-09)

`tinspikec n=513 eps=0.1 [remove=0|1] [breaklines=0|1] [gaps=0|1]`: `TerrainGreedyTIN` (with or without `RemoveVertices`) selects the nodes, `QualityMesh2`
triangulates them once (constrained Delaunay, locked breaklines, a hole for gaps), then the correction pass judges the **final mesh** with the exact overlay scan
and adds a node of the cell, splits a breakline / hole-boundary segment at the violating crossing, or locks the cell's diagonal (as a chain through the
breakline crossings if the diagonal crosses a breakline), until the surface error is within `eps`. Same pit grid (513 x 513), eps 0.1 m, single runs, cloud runner. Breaklines: 4 circles
(radii 135, 96, 58, 19 cells; the cliff lines of the pit's benches) at 2 cells spacing, 1 800 segments. Gaps: a 39 x 29 node no-data block, greedy runs on a filled copy.

| Case | Selected by greedy | Round 0 (the CDT of the selection): surface / node error | Final vertices | Rounds | Time (greedy + mesher + scan) | Final surface / node error |
|---|---|---|---|---|---|---|
| plain, greedy + remove | 1958 | 2.207 / 2.203 | 9961 (5.1x the selection, 2.0x plain greedy, 0.93x B2 surface) | 13 | 2.1 s (0.58 + 1.07 + 0.40) | 0.09999 / 0.09999 |
| plain, greedy | 5019 | 1.929 / 1.929 | 10 320 (0.96x B2 surface) | 14 | 1.8 s (0.13 + 1.44 + 0.22) | 0.09999 / 0.09999 |
| gaps, greedy + remove | 1956 | 2.207 / 2.203 | 9987 | 13 | 2.3 s | 0.09999 / 0.09999 |
| breaklines, greedy + remove | 1958 | 2.207 / 2.203 | 12 726 (not converged) | 12 | 2.5 s | **0.52** / 0.09999 (stuck) |
| gaps + breaklines, greedy + remove | 1956 | 2.207 / 2.203 | 12 722 (not converged) | 13 | 2.6 s | **0.52** / 0.09999 (stuck) |

Findings: (1) The CDT of greedy's selection is far from the guarantee: 22x eps (2.2 m), because the mesher's diagonals at the cocircular grid points differ from greedy's own
triangulation (and greedy with `RemoveVertices` is not Delaunay at all). The correction pass then adds 8 000 vertices (1 460 locked diagonals, each with its two corners),
so (c) ends at the vertex count of B2 (9 961 against 10 748), not near greedy's 1 958 / 5 019, and the time (2.1 s) is not below B2's best (1.6 s). (2) Gaps work
(hole boundary refined by splitting its segments). (3) With breaklines the correction does not converge in this implementation: it stops at 0.52 m with 56 triangles above
eps (node error is within eps); the stuck triangles have breakline chords crossing grid lines inside cells whose diagonals are already locked; the
cause is not found (the breakline splits at the chord's grid-line crossings are requested, but a few violations are on unlocked edges of fully resolved cells).
Not measured: real DGM data, large windows.

### Breakline convergence fixed; the surface error of TerrainGreedyTIN's own output (2026-11-09)

**Breaklines.** The stuck triangles (surface error 0.52 m) were not caused by the two suspects (breakline vertex-to-corner edges, the one-split-per-round rule). Cause: a triangle edge
between a breakline vertex inside a cell and a node can cross a **grid line between two selected nodes**, because with off-lattice breakline vertices the
Delaunay triangulation need not contain that grid edge; S has a crease along it, T does not. Without breaklines the lattice forces the grid edges, which is why only
diagonals needed locking. Fix: the correction locks any **crease** of S (diagonal, horizontal or vertical cell side) where a violation sits on it and all corners are selected, as a chain through the
breakline crossings and vertices. Pit grid 513 x 513, eps 0.1 m, single runs:

| Case | Selection | Vertices | Rounds | Time | Final surface / node error |
|---|---|---|---|---|---|
| plain | greedy + remove | 9961 | 13 | 2.1 s | 0.09999 / 0.09999 |
| breaklines (4 cliff circles, 2 cells, ~1800 segments) | greedy + remove | 12 702 | 15 | 2.9 s | 0.09999 / 0.09999 |
| breaklines | B2 (4 corners only) | 14 027 | 13 | 2.1 s | 0.09999 / 0.09999 |
| gaps + breaklines | B2 (4 corners only) | 14 031 | 17 | 2.8 s | 0.09999 / 0.09993 |

B2 has the same problem with breaklines (the crease locking is part of the shared correction, `tinspikec select=none`).

**Fair baseline: the exact surface error of `TerrainGreedyTIN`'s own output** (same scan; its guarantee is the node error only). Pit grid 513 x 513:

| Terrain (`amp`) | eps | Greedy: vertices, node / **surface** error | Greedy + RemoveVertices: vertices, surface error | B2 surface guarantee: vertices (x greedy) | B2 node guarantee: vertices |
|---|---|---|---|---|---|
| 3 m (gentle) | 0.1 | 3072, 0.1000 / **0.185** | 1006, 0.246 | 4997 (1.63x) | 4554 |
| 8 m | 0.1 | 3915, 0.1000 / **0.437** | 1327, 0.536 | 6562 (1.68x) | 6051 |
| 30 m (cliffs of 1.9 m between neighbouring nodes) | 0.1 | 5019, 0.1000 / **1.55** | 1958, 1.87 | 10 748 (2.14x) | 8096 |
| 30 m | 0.05 | 19 053, 0.0500 / **1.50** | 6359, 1.88 | | |
| 30 m | 0.2 | 4010, 0.2000 / **1.55** | 1507, 1.86 | | |

So the node guarantee of greedy does not bound the surface: its surface error is 1.8-15x the node error, and on the cliffs it does not shrink with eps at all (1.5 m). The surface
guarantee costs +10 % vertices over the node guarantee on the gentle terrains (4997 against 4554; 6562 against 6051) and +33 % on the cliff terrain (10 748 against 8096).
