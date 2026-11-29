# RemeshQualityBenchmark

`Remesher.MinTriangleQuality` (opt-in, default 0 = off) on and off, with the settings of `g3cli remesh` (20 passes,
smoothing 0.5, projection onto the input, boundary and 30 degree creases kept by `PreserveBoundaryAndFeatures`,
target = a multiple of the input's mean edge length; on = 0.2). Per case: poor (q < 0.1) and flat (q < 1e-3)
triangles, self-intersecting triangle pairs (`MeshRepairMetrics.SelfIntersections`), inside-out components
(`MeshPostRepairCleanup.FindInvertedComponents`, directly: `NotCleanReason` stops at its first failed check), passes
rolled back by `Remesher.RejectInvertingPasses` (default on, in both runs), Hausdorff distance to the input
(`MeshHausdorffDistance`, within 0.01 target) and time, and the cases that get worse with the option. Fidelity
(`MeshFidelityMetrics` against the input, 20k samples): F-score at 0.1 % and 0.5 % of the size, normal consistency,
Edge Chamfer distance and edge recall at 0.5 % on 30 degree sharp edges, the min angle of the 1 % worst triangles,
triangles with zero area (`TriangleQualityStatistics.Degenerate`) and `MeshRobustRepair.NotCleanReasons`.

## Usage
```
python3 benchmarks/RemeshBenchmark/fetch_data.py       # optional: the 20 Thingi10K meshes of RemeshBenchmark
mkdir -p benchmarks/RemeshQualityBenchmark/results
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=3 qualities=0.1,0.2,0.3 thingi=benchmarks/RemeshBenchmark/data/meshes > benchmarks/RemeshQualityBenchmark/results/all.txt
```
`only=<regex>` selects cases, `quality=<q>` or `qualities=<q1>,<q2>,..` the thresholds compared with 0 (off, default
0.2), `fidelity=0` skips the fidelity measures. The JSON line of a case has the keys `off` and `on`, or `off` and
`on_<q>` per threshold with `qualities=`. `base=<q>` sets the quality of the off run (default 0), `si=1` turns on
`Remesher.PreventSelfIntersections` in the on runs, `si_from=<k>` only from pass k on (0-based), `pin=<deg>`
`MeshConstraintUtil.PinSharpVertices` with that angle deficit in the on runs, `sizing=<f>`
`Remesher.TargetEdgeLengthF = RemeshSizing.FromWallThickness(input, f)` in the on runs. The JSON has the volume of the
result over the input's (`VolumeRatio`). `sweep=1` checks the motion of every buffered smoothing / projection pass with `MeshSweepCollision` (outside the reported time; see [REMESHER_PHASE2_MEASURED](../../docs/perf/REMESHER_PHASE2_MEASURED.md)). One JSON line per case (off and on), then the summary
and the list of cases that get worse. No mesh files are committed.

## Inputs
- `primitives` (150 cases): capped cylinders, cones and tapers (top radius 0.3) with 6, 8, 10, 12, 16, 24, 32
  slices, boxes with 2, 3, 4, 6 vertices per edge; targets 0.1, 0.15, 0.2, 0.3, 0.45, 0.6 x mean edge (refinement:
  the inputs have few, long edges). Rims, box edges and coarse sides are feature curves.
- `gears` (18 cases): extruded gears (12, 24, 40 teeth), a CAD-like part with many feature curves and junctions,
  caps as fans around their centres (long thin triangles), and with 3 or 4 collinear points per side (as CAD exports
  often have); targets 0.5, 1, 2 x mean edge.
- `tubes` (24 cases): closed thin-walled tubes (radius 1, height 3, wall 0.05 or 0.1, 16, 32, 64 slices), targets
  0.5, 0.8, 1.2, 1.6, ie 5 to 32 times the wall thickness: an ill-posed input (see below), the procedural equivalent
  of Thingi10K 135363.
- `thingi` (20 meshes): the closed, manifold Thingi10K selection of `benchmarks/RemeshBenchmark`, target 1 x mean edge.

## Results
4 cores, net10.0, Release, `runs=3` (median time; the remeshing is deterministic, two full runs before the fidelity
fields gave the same numbers, and MeshFidelityMetrics samples with a fixed seed), the command above (6 min 41 s), master 121590c plus the fidelity fields of this benchmark. Off = 0, on = 0.2:

| group | cases | q<0.1 off / on | q<1e-3 off / on | cases with q<1e-3 off / on | self-intersecting pairs off / on | cases with self-int. off / on | cases inside-out off / on | cases with rejected passes off / on | mean hausdorff/target off / on | time s off / on | worse: more pairs / more q<1e-3 / hausdorff / inside-out |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| primitives | 150 | 50 / 7 | 38 / 0 | 22 / 0 | 409 / 281 | 35 / 16 | 0 / 0 | 2 / 2 | 0.330 / 0.341 | 4.5 / 6.2 | 11 / 0 / 15 / 0 |
| gears | 18 | 1229 / 438 | 602 / 0 | 10 / 0 | 7697 / 0 | 17 / 0 | 0 / 0 | 0 / 0 | 0.161 / 0.010 | 0.3 / 0.4 | 0 / 0 / 0 / 0 |
| tubes | 24 | 113 / 100 | 1 / 0 | 1 / 0 | 5969 / 5352 | 20 / 24 | 0 / 0 | 8 / 4 | 0.239 / 0.311 | 0.2 / 0.3 | 6 / 0 / 9 / 0 |
| thingi | 20 | 5750 / 1640 | 1536 / 204 | 17 / 11 | 19768 / 3105 | 19 / 17 | 0 / 0 | 1 / 1 | 1.115 / 1.017 | 6.9 / 10.6 | 0 / 0 / 5 / 0 |

Fidelity (means over the cases where both values are finite: Edge Chamfer is infinite and edge recall undefined
when only one or neither of the meshes has sharp edges, 1 Thingi10K case):

| group | F 0.1% off / on | F 0.5% off / on | normal consistency off / on | Edge Chamfer off / on | edge recall 0.5% off / on | min angle 1% worst off / on | cases with zero-area tris off / on | cases not clean off / on | worse: F 0.1% by > 0.01 / edge recall by > 0.02 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| primitives | 0.8221 / 0.8282 | 0.9196 / 0.9245 | 0.9895 / 0.9895 | 0.0157 / 0.0154 | 0.8708 / 0.9017 | 28.3 / 27.5 | 22 / 0 | 37 / 16 | 5 / 4 |
| gears | 0.9824 / 1.0000 | 0.9873 / 1.0000 | 0.9946 / 1.0000 | 0.0037 / 0.0000 | 0.9763 / 1.0000 | 2.4 / 4.5 | 9 / 0 | 17 / 0 | 0 / 0 |
| tubes | 0.2055 / 0.0457 | 0.3702 / 0.2332 | 0.9512 / 0.9355 | 0.0458 / 0.0630 | 0.4393 / 0.3296 | 4.3 / 4.0 | 0 / 0 | 20 / 24 | 6 / 15 |
| thingi | 0.7154 / 0.7205 | 0.9018 / 0.9089 | 0.9369 / 0.9430 | 0.0091 / 0.0088 | 0.9094 / 0.9287 | 7.5 / 9.3 | 17 / 0 | 19 / 17 | 2 / 0 |

Other thresholds, Thingi10K (20), off / 0.1 / 0.2 / 0.3:

| measure | off | 0.1 | 0.2 | 0.3 |
|---|---:|---:|---:|---:|
| q < 0.1 | 5750 | 1852 | 1640 | 1708 |
| q < 1e-3 | 1536 | 206 | 204 | 237 |
| self-intersecting pairs | 19768 | 3167 | 3105 | 3156 |
| mean hausdorff/target | 1.115 | 0.915 | 1.017 | 0.900 |
| F 0.1 % | 0.7154 | 0.7241 | 0.7205 | 0.7208 |
| edge recall 0.5 % | 0.9094 | 0.9295 | 0.9287 | 0.9351 |
| min angle 1 % worst | 7.5 | 9.1 | 9.3 | 9.5 |
| cases worse: hausdorff / F 0.1 % / edge recall | | 4 / 1 / 2 | 5 / 2 / 0 | 5 / 2 / 0 |
| time s | 6.9 | 10.7 | 10.6 | 10.5 |

On the primitives the three thresholds give 337 / 281 / 192 pairs and 18 / 15 / 20 (0.1 / 0.2 / 0.3) cases with a
larger Hausdorff distance (mostly the cone apices, below). The three values are close to each other on every measure,
with trade-offs and no clear winner: 0.3 leaves fewer pairs on the primitives (192 vs 281), a better edge recall
(0.935 vs 0.929) and mean Hausdorff distance (0.900 vs 1.017) on Thingi10K, but 20 instead of 15 primitives with a
larger Hausdorff distance and more flat triangles on Thingi10K (237 vs 204); 0.1 has the most pairs on the primitives
and 2 Thingi10K cases with a worse edge recall. 0.2, the value recommended so far, is kept.

The degenerate test of `NotCleanReason` (area below 1e-12 diagonal^2) finds zero-area triangles in 17 of the 20
Thingi10K results without the option and in none with it; 17 results with it stay not clean, by their
self-intersections (`docs/roadmap/alpha-wrap-and-repair.md`, "Remeshers produce self-intersections").

### Target far above the wall thickness: rolled-back passes
135363 is a 0.8 plate with thin-walled tubes (walls 0.75); the target (its mean edge) is 11.6. The remeshers fold the
inner and outer walls through each other (a tube becomes about four chords) and the signed volume drifts through
zero: before `RejectInvertingPasses`, 4448 (input) -> -4706 without the option (sign change at pass 10), -4021 with
it (pass 8), both results inside out. The `tubes` group reproduces this procedurally: every case ends with dozens to
hundreds of self-intersecting pairs and 2%..700% of the input volume, the sign of the volume changing back and forth
over the passes; which cases ended inside-out was chance (`Remesher`: 3 without the option, none with it;
`RemesherPro`: tube16_w0.05_t1.6 only without, tube32_w0.05_t1.6 only with it). `RejectInvertingPasses` (default on)
rolls such passes back: no result is inside out now, 135363 has 11 / 13 rolled-back passes (off / on), the tubes
8 / 4 cases with rolled-back passes. In 4 tubes without the option the first pass already inverts, so all 20 are
rolled back and the result is the input (0 pairs, Hausdorff 0.01): these account for most of the tubes counted as
worse with the option (more pairs, larger Hausdorff distance), where the passes happen to keep the orientation.
The results of such inputs remain self-intersecting and far off the volume; `g3cli remesh` warns when the edge
length is more than 4 times the estimated wall thickness (`docs/roadmap/alpha-wrap-and-repair.md`).

The guard also catches cone12_x0.6 and cone16_x0.6: without it, the coarse remesh flattens the cone into a double
layer of zero volume (pass 17 / 16, Hausdorff 2.3 / 2.6 target); with it the last passes are rolled back.

### Cases that get worse
(Before the rim fold check of #621, below, which removes the rim cases.)
- **More self-intersecting pairs (11 primitives, none of the gears or Thingi meshes):** taper10_x0.15 (12 -> 16),
  taper16_x0.1 (0 -> 12), taper32_x0.1 (0 -> 12), taper32_x0.6 (0 -> 8), cone16_x0.45 (0 -> 10), cone24_x0.15
  (0 -> 6), cone24_x0.3 (0 -> 10), cone24_x0.6 (0 -> 31), cone32_x0.6 (0 -> 8): all at the bottom rim, where the flat
  cap meets the side; cone12_x0.6 (23 -> 70) and cone16_x0.6 (39 -> 52): the flattened cones above, where the
  rolled-back passes end in different states. Counted per phase (taper16_x0.1, taper10_x0.15), the option creates
  far fewer intersections during the passes (edge operations 1248 -> 230 and 395 -> 56, before the review fixes), but projection moves across
  the rim intersect without flipping a normal, and which intersections survive the last pass is chance.
  `PreventSelfIntersections` (below) prevents them, at about 17x the time.
- **Hausdorff distance, cone apex (12 primitives; fixed by `PinSharpVertices`, below):** cone12, cone16, cone24 and cone32 at some targets, by up to 0.81
  target edge lengths (cone16_x0.1 2.35 -> 3.15). The apex of a cone with 12 or more slices is no feature (its side
  edges are no creases), so both variants round it off (1.4..2.8 without, 1.4..3.2 with the option); the option's
  guards (rejected smoothing moves, shortened projections) keep a few vertices near the apex up to an edge off the
  surface (3 of 9 cases checked: up to 3 vertices). `docs/roadmap/alpha-wrap-and-repair.md`, "Feature detection misses vertex features".
- **Hausdorff distance, other primitives (3):** cylinder16_x0.15 0.121 -> 0.162, taper16_x0.6 0.178 -> 0.235,
  taper32_x0.6 0.131 -> 0.221 target.
- **Hausdorff distance, Thingi10K (5 of 20):** 237642 +0.02, 242225 +0.04, 299291 +0.14, 63709 +0.17, 1053376 +0.30
  target edge lengths; the mean improves from 1.115 to 1.017. Not analysed per mesh: the option rejects some smoothing
  moves, collapses and flips, so the vertices end in other places; these meshes also lose most of their flat triangles
  and self-intersections (eg 1053376: 292 -> 66 pairs, 48 -> 9 flat; 63709: 1366 -> 876 pairs, 12 -> 1 flat).

### Rim self-intersections: diagnosis and the fold check (#621)
Per-operation trace on master (every flip, collapse, split, smoothing and projection pass; pairs identified by their
triangles' vertex ids), the nine cases above plus cone12_x0.15:
- **One configuration.** Every pair left at the end involves a *fold*: a side triangle lying in the cap's plane,
  facing up, over cap triangles facing down (a coplanar overlap; no normal flips, so the normal checks pass it). In
  8 cases its corners are all feature vertices (rim curve or fixed corners), created by a valence flip whose new edge
  joins two rim vertices across a third, sometimes by a collapse of a side vertex onto a rim vertex; in the coarse
  x0.6 cases two corners are on the rim and the third was projected onto the cap. Valence flips of quads with only
  feature vertices are about 10% of the flips but create about 80% of the pairs that flips create (cone24_x0.3: 41
  such flips create 142 pairs, the other 366 flips 34).
- **The final count is chance.** During the passes thousands of pairs appear and disappear in both modes; the
  survivors are created in pass 19. The same inputs moved by 8 small translations (k * (0.37, -0.61, 0.23)), final
  pairs summed, quality 0 -> 0.2: taper16_x0.1 0 -> 66, taper32_x0.1 0 -> 46, cone24_x0.6 0 -> 248, cone32_x0.6
  0 -> 64, taper32_x0.6 0 -> 32, cone16_x0.45 0 -> 54, cone24_x0.3 20 -> 44, cone24_x0.15 16 -> 26, taper10_x0.15
  108 -> 128; better with the option: cone12_x0.15 137 -> 16, taper10_x0.3 160 -> 48, taper12_x0.15 27 -> 12. A
  gate on the single axis-aligned count overfits; the ensemble is the measure (`RemesherRimFoldTests`).
- **No large-coordinate bug.** cone24_x0.3 under the UTM translation ends 0.51 edges from the untranslated result,
  but a translation by (0.5, 0.25, 0.125) gives 0.25..0.53 and quality 0 gives 0.28 (master): rounding tips ties of
  the symmetric input and the passes amplify them. A vertex-distance bound of 0.25 edges holds for cylinder12 (the
  existing similarity test), not for these cones; `Rim_SameResultUnderSimilarity` checks the 2^k scales bit for bit
  and the other transforms by their result.

**The fold check** (`Remesher.flip_creates_feature_fold`, `collapse_creates_feature_fold`): with MinTriangleQuality,
a flip or collapse is rejected if its new triangles with two or more feature vertices intersect (exactly,
`pair_intersects`) more of the triangles around their feature corners that face away from them (> 90 degrees) than
the old triangles did, counted the same way (the same filter and corners: counted at all corners, an existing crossing
at a corner off the features hid new folds, 6 / 7 / 4 pairs on cone12_x0.15 / x0.2 / x0.3 with PinSharpVertices).
Collapses are checked only when a vertex off the features joins one on them. Flips that remove an edge longer than
3 x the split length are not checked: on a coarse input (the 12 edges from the rim to the apex of cone12) those fold
flips are part of the way the passes refine it, and rejecting them sent cone12 with PinSharpVertices into hundreds of
crossings at the cap (264 pairs at x0.3); at 2 x, RemesherPro, which revisits only queued edges, kept folds of coarse
cones (cone24_x0.6: 136 pairs in 4 runs). Not checked: smoothing and projection moves (a variant that did changed
nothing in the default setting) and splits (a split puts its vertex on the edge or, for a curve edge, on the curve; no
pair that survived came from one).

Translation ensemble (4 runs each, 18 cones and tapers incl. the nine, final pairs summed), master -> fold check:
Remesher 440 -> 0, RemesherPro 189 -> 0, Remesher with PinSharpVertices(30) 285 -> 3 (cone24_x0.15, master 12).
The full benchmark (`runs=1`, above):

| setting | self-intersecting pairs master / fold check | cases with pairs | cases not clean | mean hausdorff/target |
|---|---:|---:|---:|---:|
| primitives, quality 0.2 | 281 / 129 | 16 / 2 | 16 / 2 | 0.341 / 0.354 |
| primitives, quality 0.2, `pin=75` | 168 / 9 | 16 / 2 | | 0.115 / 0.119 |
| gears, quality 0.2 | 0 / 0 | 0 / 0 | 0 / 0 | 0.010 / 0.010 |
| tubes, quality 0.2 | 5352 / 5100 | 24 / 23 | 24 / 23 | 0.311 / 0.298 |

The two primitives left with pairs are the flattened cones cone12_x0.6 and cone16_x0.6 (71 and 58; master 70 and 52,
a separate item). F-scores, normal consistency, Edge Chamfer and the 1% worst angle are equal or better
(primitives F 0.1% 0.8282 -> 0.8287, Edge Chamfer 0.0154 -> 0.0146). The Hausdorff distance is the cones' apex
(not a feature, rounded off by 1.4..3.4 target in both), and the single runs differ by chance: over 8 translations of
the 42 cones the mean is 1.078 (master) and 1.088 target, 6 cones worse and 6 better by more than 0.1 (cone12_x0.45
1.46 -> 1.90, cone32_x0.6 1.37 -> 1.85 the largest). Time with the option, the 150 primitives, `runs=3 fidelity=0`,
6 pairs of master and fold-check runs alternating (M F, F M, ...): 4.67 -> 5.13 s, 1.097 x (per pair 1.02..1.24,
median 1.087; the unchanged runs without the option 1.017 x between the same runs). The exact tests are about 3..6%
of a run (box6, taper16); the rest comes from the other evolution of the meshes.
On the 20 Thingi10K meshes (`ReducerRemesherBaseline`, quality 0.2, design note section 13) the check costs more:
x1 9.60 -> 11.14 s (1.16 x), x2 3.95 -> 4.83 s (1.22 x), because 35..94 % of their vertices are feature vertices (30 degree
creases on faceted models); new pairs 2113 -> 1186 (x1), 2833 -> 2047 (x2). The owner accepted the missed 1.1 x gate
(2026-11-12).
The tube135363 tube no longer turns inside out with the option (the rejected flips at its rims were part of the
inversion); `RemesherInversionGuardTests` test the guard with MinTriangleQuality on tubes that still do.

## Triangles facing into a smooth surface: the ring check (#1441)
With `PreventNormalFlips` or `MinTriangleQuality`, a collapse or flip was rejected only if it turned a changed triangle
by 90 degrees or more against its own normal before the operation. On a smooth sphere this left triangles facing inward
(issue #1441). The family (`spheres=<seeds>` of this benchmark): the normalized cube sphere with 8 vertices per edge
(h = 2/7), every vertex moved by up to jit h / 2 per axis (jit 0.3 and 0.45) and put back onto the unit sphere; the
inputs with every triangle facing outward, remeshed to 0.8 h with 6 x `BasicRemeshPass` (serial, projection onto the
sphere). A triangle faces inward if its area is above 1e-12 and normal . centroid < 0.

**Mechanism** (trace of every operation, seed 1, jit 0.3): the inward triangles are thin (quality 0.16 to 0.21 before
the operation) and already stand 41 to 45 degrees from the sphere's normal (cosine 0.71 to 0.76): the sagitta of a
long edge of 0.23 on a unit sphere is 0.007, of the size of the triangle's height, and the midpoints of splits and
collapses lie up to 0.014 below the sphere until the projection at the end of the pass. One collapse then turns such a
triangle by another 46 to 70 degrees against its own normal (cosine 0.35 to 0.70), which the flip test passes, and it
ends 91 to 113 degrees from the sphere's normal. So two steps: an operation or a move that leaves a thin triangle
tilted, and one collapse; the test never sees the sum. A flip can do it in one step (a triangle of quality 0.90 turned
by 89.7 degrees into one of quality 0.15, with a vertex 0.012 below the sphere). Of the inward triangles created by an
edge operation with `MinTriangleQuality = 0.2` (65 inputs, measured right after each operation, before the projection):
301 by collapses, 37 by flips, 70 by splits (a split of an edge of a triangle that already faces inward).

**The check.** A collapse or a valence flip is rejected if a new triangle ends more than 70 degrees from the ring
normal and farther from it than before. The ring normal is the sum of the normals (area weighted) of the triangles
around the edge's two vertices, each weighted with the cosine of its angle to the triangle's old normal, 0 if it faces
against it (a flip: to the summed normals of the old pair).
`dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- spheres=300` (503 inputs), master 3c4d93ac -> this
change, inputs with an inward triangle after some pass / after pass 6:

| setting | master | with the ring check |
|---|---:|---:|
| `MinTriangleQuality = 0.2` | 452 / 105 | 2 / 0 |
| + `PreventNormalFlips = true` | 452 / 105 | 2 / 0 |
| `EnableSmoothing = false` | 497 / 284 | 4 / 2 |
| no projection target | 453 / 127 | 2 / 0 |
| `PreventNormalFlips = true` alone | 420 / 89 | 3 / 0 |
| neither (opt-out) | 501 / 251 | 501 / 251 (bit-identical) |

With `spheres=40` (the 65 inputs of the issue): 61 / 15 -> 0 / 0 with `MinTriangleQuality = 0.2`, 55 / 14 -> 1 / 0 with
`PreventNormalFlips` alone (which does not check the smoothing and projection moves), 64 / 38 -> 1 / 1 without
smoothing. All results are closed and valid; 1 triangle of the 341746 of the 503 results has q < 0.1.

**Alternatives measured** (503 inputs, `MinTriangleQuality = 0.2`, after some pass / after pass 6; the other bounds
with the constant changed by hand, the last four as prototypes, not in the code):

| variant | inward after some pass / after pass 6 |
|---|---:|
| master | 452 / 105 |
| bound 90 degrees | 152 / 15 |
| bound 80 degrees | 27 / 1 |
| bound 70 degrees (chosen) | 2 / 0 |
| bound 60 degrees | 1 / 0 |
| weight 0 or 1 (the triangles that face with the old normal), 70 degrees | 1 / 0 |
| all triangles around the edge with the weight 1, 70 degrees | 1 / 0 |
| weight 1, only triangles that go from within 70 degrees to beyond it | 103 / 19 |
| only the triangles within 70 degrees of the old normal, weight 1 | 9 / 1 |

On the 65 inputs, with a bound of 70 degrees every reference tried gave 0 / 0: the ring normal, the exact normal of the
sphere at the centroid, and the vertex normals at the start of the pass (with a bound of 90 degrees: 8 / 1, 4 / 0 and
4 / 1). The ring normal needs no state and no projection target, so it also holds in `RemesherPro` and
`RegionRemesher` and without a target. The weight 0 or 1 was one inward input better on the spheres, but it switches at
90 degrees, the angle of most CAD creases, on the rounding of a dot product near 0: the result of a cylinder with
12 slices then changed with a rotation of the input (`RemesherQualityTests.SameResultUnderSimilarity`: 1544 against
1600 triangles). The cosine weight is continuous. With the weight 1 for all triangles the other wall of a thin part is
in the reference (tubes: F 0.1 % 0.0456 instead of 0.0868).

**Cost and side effects** on the cases of this benchmark, `MinTriangleQuality = 0.2` (the "on" runs; the "off" runs
are bit-identical), master 3c4d93ac -> this change, `runs=1` with fidelity for the measures, time as the median of
`runs=3 fidelity=0`, master and this change one after the other, alone on the machine (4 cores):

| group | q<0.1 | q<1e-3 (cases) | self-intersecting pairs (cases) | rejected passes (cases) | mean hausdorff/target | F 0.1% | normal consistency | edge recall 0.5% | min angle 1% worst | not clean | time s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| primitives (150) | 5 -> 9 | 0 -> 0 | 129 (2) -> 129 (2) | 2 -> 2 | 0.354 -> 0.348 | 0.8287 -> 0.8273 | 0.9896 -> 0.9896 | 0.9012 -> 0.9012 | 27.72 -> 27.76 | 2 -> 2 | 4.6 -> 5.7 |
| gears (18) | 438 -> 438 | 0 -> 0 | 0 -> 0 | 0 -> 0 | 0.010 -> 0.010 | 1.0000 -> 1.0000 | 1.0000 -> 1.0000 | 1.0000 -> 1.0000 | 4.50 -> 4.50 | 0 -> 0 | 0.3 -> 0.4 |
| tubes (24) | 95 -> 96 | 0 -> 0 | 5100 (23) -> 5324 (23) | 3 -> 4 | 0.298 -> 0.303 | 0.0868 -> 0.0865 | 0.9320 -> 0.9368 | 0.3585 -> 0.3505 | 4.33 -> 4.37 | 23 -> 23 | 0.2 -> 0.3 |
| thingi (20) | 1641 -> 1530 | 195 (7) -> 210 (9) | 2079 (15) -> 1962 (15) | 1 -> 1 | 0.969 -> 0.945 | 0.7225 -> 0.7231 | 0.9428 -> 0.9456 | 0.9299 -> 0.9286 | 9.61 -> 9.67 | 15 -> 15 | 9.2 -> 11.1 |

- The fidelity means move by less than 0.01 in every group. On Thingi10K fewer poor triangles and self-intersecting
  pairs and a smaller Hausdorff distance; the pairs per mesh move both ways.
- Worse: 15 more flat triangles on Thingi10K (196126: 31 -> 43, three meshes with one more, two more results with
  one), and one result (118679) with a zero-area triangle, where master had none. They do not come from the flips that
  repair a degenerate or poor triangle: those keep their own tests and are not checked against the ring (with the
  check on them too: the same 210 flat triangles and 2272 instead of 1962 pairs). So the collapses the check rejects
  keep some slivers; not analysed further. 224 more pairs on the tubes (targets 5 to 32 times the wall thickness).
- `pin=30` (sharp vertices pinned), 150 primitives: 9 pairs in 2 cases (cone24_x0.15, cone24_x0.2) -> 8 pairs in 3
  cases (cone12_x0.15, cone12_x0.6, cone32_x0.2); in cone12_x0.15 one edge below the pinned apex, where the triangles
  face apart by the shape of the input (the others not located). Accepted as a known item (owner 2026-11-23,
  `docs/roadmap/alpha-wrap-and-repair.md`). Leaving out the operations at fixed vertices moved the pairs to other cases (6 pairs
  here, 4 in cone12_x0.2 under a translation); not built.
- Time: +21 % on Thingi10K (9.2 -> 11.1 s), +24 % on the primitives (4.6 -> 5.7 s; two earlier pairs of runs gave
  +19 % and +24 % on Thingi10K). Accepted with the output change by the owner (2026-11-23). It is the check's own cost, not
  a consequence of the rejections (measured with the check computed and its result ignored): one more pass over the
  triangles around the edge per operation that reaches it, on Thingi10K 470k collapses (6.5 % rejected) and 626k
  flips (1.1 % rejected), about 2 microseconds each. A collapse is checked for each triangle around the edge against
  all of them, so above 128 triangles around the edge (a fan with thousands of triangles) it is not checked. Not built: a cheaper pass over the triangles of a vertex in
  `DMesh3`, or a test only for thin new triangles (another threshold, to be measured on this family first).
- `g3cli remesh` (0.2 by default) and `RegionRemesher.QuickRemesh` (`PreventNormalFlips = true`) give other meshes
  than before; with neither option set the results are bit-identical (`OptOut_ResultIsUnchanged`).

## PreventSelfIntersections (opt-in)
`Remesher.PreventSelfIntersections` rejects the collapses, flips and splits whose new triangles would intersect
another triangle, and reverts the smoothing and projection moves that would. 4 cores, net10.0, Release, `runs=1`:
```
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0.2 quality=0.2 si=1 thingi=benchmarks/RemeshBenchmark/data/meshes
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0 quality=0 si=1 thingi=benchmarks/RemeshBenchmark/data/meshes
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0.2 quality=0.2 si=1 si_from=15 thingi=benchmarks/RemeshBenchmark/data/meshes
```

| group | config | self-intersecting pairs without / with | cases with pairs | cases not clean | q<1e-3 | mean hausdorff/target | F 0.1 % | time s |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| primitives (150) | q 0.2 | 281 / 0 | 16 / 0 | 16 / 0 | 0 / 0 | 0.341 / 0.376 | 0.8282 / 0.8276 | 6.8 / 119.2 |
| gears (18) | q 0.2 | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 | 0.010 / 0.010 | 1.0000 / 1.0000 | 0.4 / 12.8 |
| tubes (24) | q 0.2 | 5352 / 0 | 24 / 0 | 24 / 0 | 0 / 0 | 0.311 / 0.996 | 0.0457 / 0.0192 | 0.3 / 2.9 |
| thingi (20) | q 0.2 | 3105 / 1108 | 17 / 5 | 17 / 5 | 204 / 284 | 1.017 / 0.949 | 0.7205 / 0.7200 | 11.3 / 195.7 |
| primitives (150) | q 0 | 409 / 0 | 35 / 0 | 37 / 4 | 38 / 4 | 0.330 / 0.340 | 0.8221 / 0.8213 | 4.5 / 150.1* |
| gears (18) | q 0 | 7697 / 0 | 17 / 0 | 17 / 9 | 602 / 141 | 0.161 / 0.012 | 0.9824 / 1.0000 | 0.3 / 25.3* |
| tubes (24) | q 0 | 5969 / 0 | 20 / 0 | 20 / 0 | 1 / 4 | 0.239 / 0.933 | 0.2055 / 0.0229 | 0.3 / 3.4* |
| thingi (20) | q 0 | 19768 / 1040 | 19 / 4 | 19 / 12 | 1536 / 2049 | 1.115 / 1.024 | 0.7154 / 0.7135 | 7.6 / 545.6* |
| thingi (20) | q 0.2, check from pass 15 | 3105 / 2411 | 17 / 16 | 17 / 16 | 204 / 204 | 1.017 / 1.003 | 0.7205 / 0.7196 | 10.9 / 19.6 |

The times above are from before #261 (`TriangleTriangleFilter`). In an alternating A/B on 2 November 2026 the q 0.2 rows
with the check took 35.9-37.2 / 2.5-2.6 / 2.0-2.1 / 101.7-101.8 s on master b7fbc52 (primitives / gears / tubes /
thingi) and 34.1-35.2 / 2.1-2.2 / 2.0-2.1 / 99.5-101.6 s with the filter's axis-plane case (0.95 / 0.85 / 1.00 / 0.99),
the results identical (`benchmarks/SelfIntersectionBenchmark`, README, 2 November
2026).

\* measured before the parallel first round of the move check (the results are the same, the times about a
quarter lower now: q 0.2 thingi 262.2 -> 193.5 s, primitives 154.7 -> 113.3 s). The q 0.2 rows are from after the
review fix (flips re-checked after reverted moves), which changed a few results (thingi mean Hausdorff 0.960 -> 0.949).

- **Every result whose input is free of self-intersections is free of them** (all procedural cases, 15 of the 20
  Thingi10K meshes). The pairs that remain are in the 5 Thingi10K meshes whose input already intersects itself
  (1053376: input 148 pairs -> 7, 237642: 32 -> 28, 242225: 32 -> 32, 39460: 12 -> 4, 63709: 1298 -> 1037, q 0.2).
  The check does not remove such pairs, and it blocks the operations near them.
- **Fidelity:** unchanged on the primitives, gears and Thingi10K (F and edge recall within 0.002,
  normal consistency on Thingi10K 0.943 -> 0.948; the Thingi10K mean Hausdorff distance improves, 17 primitives get a larger one, mostly cone apices). On Thingi10K
  with q 0.2 the blocked operations leave more flat triangles (204 -> 284; 4 meshes worse). On the tubes (walls far
  below the edge length) the folds are blocked rather than avoided: no pairs, but F 0.1 % 0.046 -> 0.019 and the
  Hausdorff distance 0.31 -> 1.0 target. Those inputs need thickness-aware sizing (`docs/roadmap/alpha-wrap-and-repair.md`).
- **Cost:** in total 17x on Thingi10K (per mesh median 13x, up to 29x), 17x on the primitives, 31x on the gears. Profiled
  on 1043471 (20k triangles, CAD-like): about 18 exact pair tests per changed triangle, nearly all against neighbours
  that share a vertex; on flat faces these neighbours are coplanar and `Orient3d` has to reach its exact stage to
  return 0. The edge operations (serial) take about 60 % of the check's time. Tried:
  - an exact shortcut for neighbours sharing one vertex (the other two corners of one strictly on one side of the
    other's plane): about 7 %;
  - the first round of the move check in parallel over an AABB tree (each pair once): 44 -> 35 s on 1043471, 262 ->
    194 s on all 20;
  - neighbours in one axis plane decided in 2D without `Orient3d`: another 35 -> 25 s on 1043471, but left out: it
    disagrees with `ExactTriangleIntersection.IntersectsBeyondShared` on coplanar slivers, where the library is wrong
    (its projection axis comes from a rounded cross product; `docs/roadmap/exact-boolean.md` stage R). Possible once that is fixed;
  - checking only the last 5 passes (`si_from=15`): 1.8x the time, but 2411 of 3105 pairs remain (most come from the
    earlier passes and survive them), so not a substitute.
  Open: a clearance filter (a triangle whose nearest non-neighbour is farther than its corners move cannot meet a
  new one; most triangles are far from everything but their neighbours).

## PinSharpVertices (opt-in)
`MeshConstraintUtil.PinSharpVertices(r)` after `PreserveBoundaryAndFeatures`: interior vertices without a curve
constraint whose absolute angle deficit is at least 75 degrees (the default) are pinned (the apex of the cones here:
199 degrees). 4 cores, net10.0, Release, `runs=1`:
```
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0.2 quality=0.2 pin=75 thingi=benchmarks/RemeshBenchmark/data/meshes
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0 quality=0 pin=75 thingi=benchmarks/RemeshBenchmark/data/meshes
```

| group | config | mean hausdorff/target without / with | pairs | cases not clean | F 0.1 % | normal consistency | Edge Chamfer | time s |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| primitives (150) | q 0.2 | 0.341 / 0.115 | 281 / 168 | 16 / 16 | 0.8282 / 0.8261 | 0.9895 / 0.9935 | 0.0154 / 0.0197 | 6.9 / 7.1 |
| gears (18) | q 0.2 | 0.010 / 0.010 | 0 / 0 | 0 / 0 | 1.0000 / 1.0000 | 1.0000 / 1.0000 | 0.0000 / 0.0000 | 0.4 / 0.4 |
| tubes (24) | q 0.2 | 0.311 / 0.311 | 5352 / 5352 | 24 / 24 | 0.0457 / 0.0457 | 0.9355 / 0.9355 | 0.0630 / 0.0630 | 0.3 / 0.3 |
| thingi (20) | q 0.2 | 1.017 / 0.994 | 3105 / 3104 | 17 / 17 | 0.7205 / 0.7205 | 0.9430 / 0.9430 | 0.0088 / 0.0088 | 12.5 / 12.0 |
| primitives (150) | q 0 | 0.330 / 0.115 | 409 / 387 | 37 / 43 | 0.8221 / 0.8205 | 0.9895 / 0.9928 | 0.0157 / 0.0206 | 5.3 / 5.0 |
| thingi (20) | q 0 | 1.115 / 1.086 | 19768 / 19796 | 19 / 19 | 0.7154 / 0.7156 | 0.9369 / 0.9370 | 0.0091 / 0.0092 | 8.0 / 7.8 |

- The cones with 12, 16, 24 and 32 slices end 0.20..0.66 target from the input instead of 1.37..3.15 (all 48 cone
  cases, 6 targets each with and without `MinTriangleQuality`); no case gets a larger Hausdorff distance.
- Their F 0.1 % drops slightly in 15 cone cases with q 0.2 (by up to 0.07, cone16_x0.6) and the Edge Chamfer distance
  rises: the pinned, faceted tip has edges sharper than 30 degrees around it that the measures count as extra feature
  edges, while normal consistency rises (eg cone16_x0.6 0.748 -> 0.908). Without `MinTriangleQuality` the pinned tip
  also keeps a few more poor triangles and pairs on the cones (6 more cases not clean); with it 3 cones end with 5..10
  more pairs.
- On the 20 Thingi10K meshes it pins 1 vertex, in 39460 (a point with a deficit of more than 90 degrees; the same at
  any threshold of 30..90): there the Hausdorff distance drops from 0.779 to 0.327 target (q 0, 0.842 -> 0.272), edge
  recall 0.979 -> 0.986, with 6 more poor triangles (26 -> 32) and a 1 % worst min angle of 2.05 instead of 2.52
  degrees. That mesh is the whole change of the Thingi10K means; the other 19 are identical. The gears and tubes have
  no such vertices.
- The default of 75 degrees is above the 60 degrees at every vertex of an icosahedron (60 would pin all 12, decided
  by rounding); a coarse tessellation of a smooth surface can still have every vertex above it (a cube: 90).

## Thin walls: thickness-aware sizing (opt-in)
`Remesher.TargetEdgeLengthF` sets a target edge length per point (capped by the global one);
`RemeshSizing.FromWallThickness(input, f)` makes it f times the local wall thickness (`MeshWallThickness`,
InscribedSphere at the input triangles' centroids, the smallest of the triangles at an input vertex, interpolated
over the nearest input triangle, at least 1e-3 of the diagonal; the remesher splits above 1.33 and collapses below
0.66 times it). The `tubes` (walls 0.05 / 0.1, targets 5..32 times the wall) and Thingi10K 135363 (walls
0.75, target 11.6), with the g3cli settings (q 0.2), 4 cores, net10.0, Release, `runs=1`:
```
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0.2 quality=0.2 si=1 only='tube|^135363$' thingi=benchmarks/RemeshBenchmark/data/meshes
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0.2 quality=0.2 sizing=1 only='tube|^135363$' thingi=benchmarks/RemeshBenchmark/data/meshes
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0.2 quality=0.2 sizing=1 si=1 only='tube'
```

| tubes (24) | pairs | clean | volume / input | F 0.1 % | mean hausdorff/target | q<1e-3 (cases) | min angle 1 % worst | triangles | time s (sum) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| q 0.2 (g3cli default) | 5352 | 0 | 0.16..7.04 | 0.015..0.125 | 0.311 | 0 (0) | 0.9..14.4 | 54..434 | 0.3 |
| + PreventSelfIntersections | 0 | 24 | 0.54..4.77 | 0.005..0.043 | 0.996 | 0 (0) | 0.7..11.4 | 54..346 | 3.3 |
| + sizing 1 | 1524 | 8 | 0.992..1.000 | 0.942..1.000 | 0.025 | 20 (4) | 32.8..34.7 | 12192..50390 | 57.9 |
| + sizing 1 + PreventSelfIntersections | 0 | 24 | 1.000 | 0.944..1.000 | 0.020 | 20 (8) | 33.2..35.0 | 12238..50198 | 2114 |

- `PreventSelfIntersections` alone blocks the folds but does not avoid them: no pairs, no inside-out result, but the
  volume and the surface stay far off (the coarse result cannot represent a wall thinner than its edges).
- The sizing keeps the walls: volume and surface as the input, and the 1 % worst min angle rises to about 33
  degrees, with a few near-degenerate triangles (20 with q < 1e-3 in 4 / 8 of the 24 results). The pairs that remain
  are removed by the check; on tube16_w0.05 (the one case looked at) they are folds of the inner wall onto itself
  (no shared vertex). The result does not depend on
  the global target any more (the field decides everywhere on these inputs), and it costs the triangles the walls
  need: 12k (wall 0.1) to 50k (wall 0.05) instead of about 100.
- The check costs most where the global target is far above the wall (tube64_w0.05: 57 s at target 0.5, 551 s at
  1.6): the passes start from the coarse input and many operations are rejected on the way.
- 135363: `PreventSelfIntersections` alone gives a clean result (0 pairs, `NotCleanReasons` empty) but with 1.31 of
  the volume, F 0.1 % 0.18 and Hausdorff 0.46 target. The sizing alone gives volume 1.00, F 0.1 % 0.98, Hausdorff
  0.04 target, but 1113702 triangles (514 before), 494 s, 22613 pairs (243 before), degenerate triangles, 146193
  triangles with q < 1e-3 (131 before) and a 1 % worst min angle of 0.0002 degrees (0.026 before). A diagnostic run
  (the earlier, not interpolated field: 210k triangles, 30718 pairs) found about 98 % of the pairs in planes x, y or
  z = const, nearly flat slivers; whether some are `ExactTriangleIntersection` false positives (`docs/roadmap/exact-boolean.md` stage R) is
  not checked. With the check as well (the earlier field) it ran for more than 90 minutes and was stopped. Repro for the faster self-intersection check:
  `dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- runs=1 base=0.2 quality=0.2 sizing=1 si=1 only='^135363$' thingi=benchmarks/RemeshBenchmark/data/meshes`
- `g3cli remesh --thickness-sizing 1` uses it (off by default: it multiplies the triangle count at thin walls); the
  warning about an edge length far above the wall thickness names it, and stays when the fraction leaves the edges at
  the thinnest walls above 4 times their thickness.

## RemeshQualityPass after the remesh (`post=<band>`)

`post=<f>` runs `RemeshQualityPass` after the "on" remesh (MinTriangleQuality, default 0.2) with a band of f x the input's diagonal, `post_variant=`
a comma list of `twosided`, `free` (corners not pinned), `merge` (strips between creases collapsed), `c60` / `c180` (crease angle) and `nocrease`. Per
case one JSON line (min angle and its 1 % rank before / after, remesh and pass time, Hausdorff distance, self-intersecting pairs, NotCleanReason,
operation counts, the crease-sector bound), then a summary per group. Design and reading: [REMESH_QUALITY_PASS.md](../../docs/design/REMESH_QUALITY_PASS.md).

```
python3 benchmarks/RemeshBenchmark/fetch_data.py
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- thingi=benchmarks/RemeshBenchmark/data/meshes 'only=^[0-9]+$' post=0.005 runs=3 fidelity=0
```

4 cores, net10.0, 2026-11-28 (after the review fixes), run in a session container; raw output, summaries only, [perf/post_pass_2026-11-28.txt](perf/post_pass_2026-11-28.txt).
**GitHub-hosted** (`remesh-quality.yml` run 46251280345, master `cb6b294`, 4 cores, 2026-11-29): the default row re-run gives the same
quality numbers (9.67 / 11.72, 5.66 / 6.87, 0, 0, 3 in band, 5; 11.99 / 14.55), at 9.4 / 10.2 s:

| variant (Thingi10K, 20) | p01 mean before / after | p01 median before / after | min angle lower | new self-int. pairs | result in band | sector bound < 20: cases; p01 mean of the others before / after | remesh s / pass s |
|---|---:|---:|---:|---:|---:|---:|---:|
| default (corners pinned), band 0.5 % | 9.67 / 11.72 | 5.66 / 6.87 | 0 | 0 | 3 | 5; 11.99 / 14.55 | 8.8 / 9.4 (1.07x) |
| band 0.2 % | 9.67 / 11.31 | 5.66 / 5.90 | 0 | 0 | 0 | 4; 11.35 / 13.27 | 9.1 / 10.6 |
| band 2 % | 9.67 / 12.45 | 5.66 / 7.32 | 0 | 0 | 15 | 8; 14.44 / 18.64 | 9.9 / 7.3 |
| `TwoSided` | 9.67 / 11.72 | 5.66 / 6.87 | 0 | 0 | 1 | 5; 11.99 / 14.55 | 9.0 / 20.1 (2.2x) |
| corners free (internal `PinCreaseCorners = false`) | 9.67 / 13.18 | 5.66 / 7.53 | 0 | 0 | 3 | 7; 13.51 / 18.22 | 9.6 / 15.1 |
| corners free + strips merged (internal `MergeCreases`) | 9.67 / 13.82 | 5.66 / 7.55 | 0 | 0 | 3 | 7; 13.51 / 19.13 | 9.4 / 16.7 |
| creases only above 60 degrees (`CreaseAngleDegrees = 60`, pass only) | 9.67 / 15.61 | 5.66 / 7.38 | 0 | 0 | 3 | 2; 10.46 / 17.03 | 9.1 / 10.2 |
| no creases (`CreaseAngleDegrees = 180`, pass only) | 9.67 / 17.60 | 5.66 / 12.72 | 0 | 0 | 3 | 0; 9.67 / 17.60 | 8.7 / 20.2 |

`MaxTriangleGrowth` is the owner-approved 0.05 here; the previous run at 0.1 (before the review fixes) gave 11.76 for the default, so the lower bound
costs 0.04 degrees.

Procedural groups, default, band 0.5 % (`post=0.005 runs=3 fidelity=0` without `thingi=`):

| group | cases | p01 mean before / after | p01 median before / after | min angle lower | new self-int. pairs | remesh s / pass s |
|---|---:|---:|---:|---:|---:|---:|
| primitives | 150 | 27.76 / 31.22 | 29.27 / 32.33 | 0 | 0 | 4.8 / 1.2 |
| gears | 18 | 4.50 / 11.42 | 2.64 / 8.96 | 0 | 0 | 0.3 / 2.0 (6.7x; 0.03 - 0.4 s per case) |
| tubes | 24 | 4.37 / 4.43 | 3.45 / 3.45 | 0 | 0 | 0.2 / 0.1 |

On the gears (200 - 1000 triangles) the pass costs 6-7 times the remesh: half of it is `IsWithin` of the new triangles and a quarter the start
certificates (a profile with stopwatches, not committed; large flat faces triangulated as fans make the cascade subdivide). Accepted by the
coordinator (2026-11-28, opt-in, at most 0.4 s per case); no speed-up is built. On the Thingi10K set it is 1.07x.

## Remesher.MaxDeviation, the band guard (`band=<f>`)

`band=<f>` sets `Remesher.MaxDeviation = f x the input's diagonal` in the "on" runs (docs/design/CERTIFIED_REMESHING.md section 10, item 1) and
adds the `RemeshCertificate` of every result to the JSON (`CertFwd` / `CertBwd`: the certified Hausdorff upper bounds over the diagonal, `CertPassed`,
`CertWithinBand`, `CertNesting`, `CertTopology`, `DeviationRejected`). Both runs at `MinTriangleQuality = 0.2` (`base=0.2`), so the difference
is the band alone.

```
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- thingi=benchmarks/RemeshBenchmark/data/meshes 'only=^[0-9]+$' base=0.2 quality=0.2 band=0.005 runs=3
```

4 cores, net10.0, 2026-11-28, run in a session container; raw output, summaries only, [perf/band_guard_2026-11-28.txt](perf/band_guard_2026-11-28.txt). Thingi10K (20), off = `MinTriangleQuality 0.2`,
on = the same with the band at 0.5 % of the diagonal. **GitHub-hosted** (`remesh-quality.yml` run 46250267111, master `cb6b294`, 4 cores,
2026-11-29): every quality number of this table is the same (the main table and the fidelity table, and the same 3 cases worse), at
8.6 / 79.0 s (9.2x):

| measure | off | on |
|---|---:|---:|
| result to input, certified upper bound / diagonal, max over the 20 | 0.1154 | 0.0050 (all 20 within the band) |
| input to result, certified upper bound / diagonal, mean | 0.0413 | 0.0064 |
| cases within the band both ways / certificate passed | 2 / 1 | 8 / 5 |
| mean Hausdorff / target (the benchmark's own measure) | 0.945 | 0.267 |
| F-score 0.1 % / 0.5 % | 0.723 / 0.912 | 0.765 / 0.998 |
| normal consistency | 0.946 | 0.981 |
| edge recall 0.5 % | 0.929 | 0.986 |
| self-intersecting pairs (cases) | 1962 (15) | 878 (8) |
| q < 0.1 / q < 1e-3 | 1530 / 210 | 1456 / 207 |
| min angle, 1 % worst | 9.67 | 10.32 |
| band refusals (operations and moves) | - | 169765 |
| time s | 9.9 | 81.7 (8.3x) |

Re-run after the review fixes (projection and smoothing always buffered with the band, the default reference taken before the first change):
the same quality numbers, 9.5 / 80.3 s (raw output appended to the same file).

With `si=1` (the safe preset and the band) the pairs fall to 1173 in 5 cases (the inputs' own intersections stay), at 168.2 s; the band is held
the same way. The procedural groups (`runs=1`): primitives 129 -> 0 pairs, Hausdorff / target 0.348 -> 0.044, 5.0 -> 22.0 s; tubes (thin walls far
below the edge length) 5324 -> 0 pairs, F 0.5 % 0.267 -> 0.958, 0.2 -> 9.4 s; gears unchanged in quality at 0.3 -> 14.1 s.

Cost: the band test of every new and moved triangle (TriangleDeviationBounds.IsWithin; profile: 45 s in the edge operations' tests, 27 s in the
moves', of 85 s). Measured and dropped: the patch bound (111 s), a cache of the answers by corner positions (3 % hits, 99 s); a split is not tested
(its halves lie in the old triangles; 85 -> 82 s). The certificate with the band fails on 15 of 20:
- **7 on the band alone:** input to result is 1.02-1.6 x the band. The guard is one-sided: a thin part of the input can be cut off.
- **5 on the band and self-intersections.**
- **3 on self-intersections alone:** all 3 inputs already self-intersect (148, 32 and 1298 pairs).

The reverse direction is what the stage 1 coverage (`RemeshQualityPass.TwoSided`) would guard inside the remesher, an open item.

## RemeshSizing.FromCurvature (`curv=<f>`)

`curv=<f>` measures `RemeshSizing.FromCurvature(input, f x diagonal)` per case against uniform remeshes: at the case's target, with
the adaptive triangle count, and "fine" (at the 1 % rank of the field's vertex lengths, at least target / 8). It adds a "curved"
group (rounded boxes, ellipsoids, a torus as the no-gain control). The Hausdorff distance is certified (`RemeshCertificate`), the
larger direction, over eps.

```
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- quality=0.2 curv=0.001 runs=1
```

4 cores, net10.0, 2026-11-29, procedural cases only, run in a session container; raw output
[perf/curvature_sizing_2026-11-29.txt](perf/curvature_sizing_2026-11-29.txt):

| group | cases | triangles uniform / adaptive / fine | adaptive / fine (median) | Hausdorff uniform / adaptive / same count / fine | adaptive better than same count | clean uniform / adaptive / same count / fine | time s uniform / adaptive |
|---|---:|---:|---:|---:|---:|---:|---:|
| curved | 6 | 1059 / 3896 / 12280 | 0.464 | 50.94 / 2.14 / 9.27 / 1.93 | 5 | 6 / 6 / 6 / 6 | 0.5 / 1.6 |
| primitives | 150 | 1265 / 1530 / 1642 | 1.000 | 34.58 / 17.22 / 17.00 / 16.59 | 38 | 148 / 150 / 150 / 150 | 5.6 / 10.3 |
| tubes | 24 | 193 / 3841 / 3602 | 0.984 | 82.88 / 4.07 / 4.42 / 4.22 | 15 | 1 / 24 / 21 / 24 | 0.2 / 4.2 |
| gears | 18 | 585 / 585 / 585 | 1.000 | 0.10 / 0.10 / 0.10 / 0.10 | 0 | 18 / 18 / 18 / 18 | 0.4 / 0.9 |

The gain is on mixed curvature only (the curved group without the torus: 0.12 - 0.54 of the fine uniform's triangles, whose Hausdorff
distance is slightly smaller: 1.3 - 2.5 eps against 1.6 - 2.9). Shapes whose largest curvature is constant per smooth patch (the primitives, the torus) or zero (gears)
gain nothing. The reading and the per-case table: [docs/design/REMESH_SIZING.md](../../docs/design/REMESH_SIZING.md) section 3.

**Thingi10K, GitHub-hosted** (`remesh-quality.yml` with `quality=0.2 curv=0.001 runs=1`, run 46252290088, master `cb6b294`, 4 cores,
2026-11-29), the same columns:

| group | cases | triangles uniform / adaptive / fine | adaptive / fine (median) | Hausdorff uniform / adaptive / same count / fine | adaptive better than same count | clean uniform / adaptive / same count / fine | time s uniform / adaptive |
|---|---:|---:|---:|---:|---:|---:|---:|
| thingi | 20 | 7378 / 19160 / 78138 | 0.274 | 41.53 / 4.03 / 7.59 / 2.52 | 16 | 5 / 11 / 10 / 12 | 9.1 / 125.7 |

On the scanned and modelled meshes the adaptive remesh has 2.6x the uniform triangles and about a quarter (median 0.274) of the fine
uniform's, with 4.03 eps against 2.52 (mean); at the same count it is better in 16 of 20 cases (7.59 eps). **The time is the cost:**
the adaptive remesh takes 13.8x the uniform time, 6.3 s per mesh on average (125.7 s for the 20), against 2.6x the triangles. The
per-case times are in the job log since the Report step prints them (the slowest 20); whether a single case is above 20 s is open
until the next run.

## Crease loops and sliver inputs (`slivers=<n1,n2,..>`, #1796)

`slivers=` remeshes cylinders of n slices whose caps are zigzag strips: long thin triangles across the disks, as CAD STL
exports, with two crease loops of n segments. Each is remeshed uniform at the input's mean edge and adaptive
(`FromCurvature`, `curv=`, default 0.001 of the diagonal), 20 passes, `MinTriangleQuality = 0.2`. The columns are the time,
the result's triangles, the adaptive peak over the passes and the sum of the pass triangle counts.

```
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- slivers=2000,8000,32000
```

4 cores, net10.0, 2026-11-29, session container. Before: the library's crease targets scan every segment of their loop
(`DCurveProjectionTarget`). After: they search a box hierarchy over the segments, with the same point bit for bit:

| slices | input tris | uniform s before / after | adaptive s before / after | tris uniform / adaptive | adaptive peak tris (pass, 0-based) | adaptive triangle-passes |
|---:|---:|---:|---:|---:|---:|---:|
| 2000 | 7996 | 0.42 / 0.14 | 2.79 / 1.99 | 36 / 2306 | 42208 (3) | 202726 |
| 8000 | 31996 | 2.35 / 0.40 | 14.80 / 9.06 | 36 / 2304 | 176746 (3) | 732630 |
| 32000 | 127996 | 34.83 / 1.42 | 114.14 / 48.95 | 36 / 2306 | 668406 (3) | 2737838 |

- **The scan was quadratic:** from 8000 to 32000 slices, 4x the loop length cost 15x the uniform time before and costs
  3.5x now (from 2000 to 8000: 5.6x before, 2.9x now). The results are the
  same before and after (the triangle counts here; bit for bit in `CurveProjectionIndexTests`).
- **What remains in the adaptive runs is the overshoot.** The field is shorter than the slivers' long edges, so the
  first passes split those edges along their whole length. The count peaks at 18-290x the result, then collapses back.
  The time follows the triangle-passes, at 10-18 us per triangle and pass (the field query included; it gets slower on
  sliver inputs). The results' validity is not printed here; `CurveProjectionIndexTests` checks the remeshes bit for bit.
- **On Thingi10K** (`remesh-quality.yml` run 46263704774, the `# curv profile` lines): 93370 peaks at 714536 triangles in
  pass 8 (0-based) for a result of 67170, about 5.2M triangle-passes in 54.3 s (10.4 us each). 104582 peaks at 427294 for 39062,
  in 23.5 s. Both inputs have a longest edge about 100x their median one. The field build takes 0.05-0.06 s, and the
  passes converge.
- **Remedies** ([REMESH_SLIVER_OVERSHOOT.md](../../docs/design/REMESH_SLIVER_OVERSHOOT.md); `curv_pre=` and
  `curv_nosplit=` run them in the `curv=` mode):
  - 3 uniform passes before the field (R1) take the 8000-slice cylinder from 10.1 to 0.8 s (a scratch probe), but they
    lose thin features (the thin ellipsoid, the tubes);
  - 3 passes without splits first (R2) are as fast there and keep the fidelity.
  Neither is built into anything.

## On GitHub (`remesh-quality.yml`, Thingi10K)

Thingi10K runs only on GitHub-hosted runners, never in a session container. The manual workflow `.github/workflows/remesh-quality.yml`
(`workflow_dispatch` only) builds this benchmark at a given `ref`, fetches the selection of `benchmarks/RemeshBenchmark/fetch_data.py`
at run time (nothing is committed) and runs `thingi=<selection> only=^[0-9]+$` with the given `args` (space-separated `key=value` of
this benchmark's keys, checked before the run: `quality qualities base si si_from pin sizing sweep band post post_variant curv curv_pre
curv_nosplit curv_order runs fidelity`). The summary tables go to the step summary and to the job log, the 20 slowest cases with their seconds (summed over
the case's timed remeshes) to the job log, the raw output (JSON per case) to the artifact
`remesh-quality-<run id>`. **Dispatch one run at a time:** the workflow's concurrency group keeps one run going and one pending,
and a newer dispatch replaces the pending one (it is cancelled before it starts).
Examples:
- the band guard: `base=0.2 quality=0.2 band=0.005 runs=3`;
- the quality post-pass: `post=0.005 runs=3 fidelity=0`;
- the curvature sizing: `quality=0.2 curv=0.001 runs=1`;
- the overshoot remedies of [REMESH_SLIVER_OVERSHOOT.md](../../docs/design/REMESH_SLIVER_OVERSHOOT.md):
  `quality=0.2 curv=0.001 runs=1 curv_nosplit=3` (R2), `... curv_pre=3` (R1) or `... curv_order=longest` (S2, longest
  edges first). Each changes only the adaptive run.

## Decision
- `g3cli remesh` turns the option on: `min_quality` defaults to 0.2 (`--min-quality 0` for the old behaviour). On the
  inputs the command sees (Thingi10K, CAD-like gears) every fidelity mean is equal or better with it (F-score,
  normal consistency, Edge Chamfer, edge recall, Hausdorff), the zero-area triangles are gone (17 -> 0 results),
  the 1 % worst min angle rises (7.5 -> 9.3 degrees on Thingi10K, 2.4 -> 4.5 on the gears) and 84 % of the
  self-intersecting pairs go away; the price is about 1.5x the time (6.9 -> 10.6 s) and a larger Hausdorff distance on
  5 of 20 meshes (up to +0.30 target, mean 1.115 -> 1.017). The means hide per-mesh losses: F 0.1 % is lower in 9 of
  20 meshes (2 by more than 0.01), normal consistency in 4, edge recall in 6.
- On primitives (coarse cylinders, cones, boxes) the picture is mixed: no flat triangles left (38 -> 0), 31 % fewer
  pairs and 16 instead of 37 results not clean, but the 1 % worst min angle drops (28.3 -> 27.5 degrees, by more than
  a degree in 61 of 150 cases), 11 cases end with more pairs and 15 with a larger Hausdorff distance, up to +0.81
  target at cone apices (cone16_x0.1 2.35 -> 3.15). The losses are local and the cone apices are lost with and
  without the option; the gains on real meshes decide.
- The library default `Remesher.MinTriangleQuality` stays 0: callers of the upstream API get the upstream behaviour
  and time, and the thin walls far below the edge length (`tubes`) get worse with it (F 0.1 % 0.21 -> 0.05, 15 of 24
  cases with a lower edge recall), where `g3cli remesh` already warns about the edge length.
- Open: the cone apices (below) and the self-intersections that remain (`docs/roadmap/alpha-wrap-and-repair.md`).

Earlier decision (#158): the default stayed 0 until the fidelity metrics were measured; this section replaces it.
