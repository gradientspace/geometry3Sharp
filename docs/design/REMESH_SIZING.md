# Curvature-adaptive remesh sizing (`RemeshSizing.FromCurvature`)

Stage 3 of the remesher quality layer (owner-approved 2026-11-27; the name 2026-11-29). Stages 1 and 2:
[REMESH_QUALITY_PASS.md](REMESH_QUALITY_PASS.md) and [CERTIFIED_REMESHING.md](CERTIFIED_REMESHING.md) section 10.

## 1. What it is

A field for `Remesher.TargetEdgeLengthF`, next to `RemeshSizing.FromWallThickness`, with the same contract: the input is copied,
the field is thread-safe, NaN means the global target, and it can only shorten edges below the global target (the remesher caps
it by `MinEdgeLength` / `MaxEdgeLength`). The remesher itself is unchanged.

- **Length per vertex** (Dunyach, Vanderhaeghe, Barthe, Botsch, Eurographics 2013): L = sqrt(6 eps / k - 3 eps^2), with eps =
  `maxDeviation` and k the largest absolute principal curvature (`MeshPrincipalCurvature`, Rusinkiewicz 2004, one smoothing
  round). An equilateral triangle of edge L inscribed in a sphere of radius r = 1 / k has circumradius L / sqrt(3). Its sagitta
  r - sqrt(r^2 - L^2 / 3) = eps gives L^2 = 6 eps r - 3 eps^2. With the largest curvature the bound holds in the worst direction.
- **Creases** (dihedral above 30 degrees, as `MeshConstraintUtil.PreserveBoundaryAndFeatures`) and boundaries split the input into
  smooth patches. The curvature is computed on each patch on its own: a box edge would otherwise read as k ~ 1 / edge length and
  refine every feature line down to `minEdgeLength`. A vertex on several patches takes the smallest length (a cylinder's rim: its
  side's).
- **No length:** a flat patch (k = 0); a curvature radius at most eps (any triangle on it is then within eps; the formula needs
  r >= eps, and the smallest length, at r = eps, is sqrt(3) eps); an invalid vertex; a vertex with a coordinate that is not finite
  (left out of the grading too); one triangle alone between creases. A triangle of zero area has no normal: its edges count as
  creases.
- **Creases are read from unnormalized cross products** (normalized by their own length, no absolute epsilon), so the field scales
  by 2^k bit for bit at any scale (tested at 2^-60 and 2^60). Each patch is copied with a local vertex map, so the cost is the
  mesh's size, not patches times vertices (a zigzag of 20000 triangles, every edge a crease: well under a second).
- **Grading** (gradient limiting, Persson 2006): along the edges, L(v) at most L(u) + 0.3 |uv|, by Dijkstra from every vertex
  with a length (ties by vertex id, deterministic). Vertices without a length of their own get the graded one; a connected part
  without any keeps NaN.
- **Floor** `minEdgeLength` (default 1e-3 of the diagonal), and the field at a point is interpolated over the nearest input
  triangle from its vertices, as in `FromWallThickness` (the two share the code).
- **Public surface** (owner): `FromCurvature(input, maxDeviation, minEdgeLength = -1)`. Gradation (0.3), crease angle (30 degrees)
  and smoothing rounds (1) are internal until a need shows. `minEdgeLength`: negative is the default, NaN or infinite throws, 0
  is no floor.

## 2. Upper bound, before the build (2026-11-28)

The best-case triangle ratio, adaptive over uniform at the same eps: sum(A_v / L_v^2) / (area / L_u^2). A_v is the vertex area
(a third of its triangles'), L_u the smallest L (a second column: its 1 % rank, against outliers), L clamped to [1e-3, L_max] x
diagonal. There is no grading and no remesher tolerance in it, so the real ratio is higher. Procedural meshes, a scratch probe:

| shape | eps 1e-3, L_max 0.05 | eps 1e-4, L_max 0.05 | eps 1e-3, L_max 0.02 |
|---|---:|---:|---:|
| capped cylinder (16 / 32 / 64 slices) | 0.97 | 0.90 | 1.00 |
| cone | 0.99 - 1.00 | 0.85 | 1.00 |
| tapered cylinder | 0.89 | 0.81 | 1.00 |
| sphere | 0.97 | 0.97 | 1.00 |
| torus R 1 / r 0.3, R 1 / r 0.1 | 1.00 | 1.00 | 1.00 |
| capsule (r 1, h 2) | 0.96 | 0.96 | 1.00 |
| ellipsoid 1 : 0.5 : 0.25 | 0.22 | 0.23 | 0.46 |
| rounded box, r 0.1 | 0.23 | 0.19 | 0.52 |
| rounded box, r 0.02 | 0.06 (0.08 at the 1 % rank) | 0.05 | 0.15 |
| gears, boxes (all faces flat) | 1.00 | 1.00 | 1.00 |

Reading:
1. **Constant largest curvature gains nothing.** The formula uses the largest curvature: on a torus that is the tube's, 1 / r,
   everywhere; on a capsule, a cylinder or a sphere it is 1 / r too. They get one length, the uniform target's. (An estimate of 0.6
   for the torus in the plan was wrong: it took the mean curvature.)
2. **The gain is on mixed curvature:** flat or gently curved parts next to tight curvature (fillets, rounded edges, the tips of an
   ellipsoid): 0.05 - 0.5 of the uniform count.
3. **It depends on L_max / L_u:** a coarse global target against a fine curvature length gains most; at a fine target the field is
   clamped and the ratio goes to 1.

The coordinator's stop rule was a ratio near 1 on the mixed shapes. They are at 0.05 - 0.5, so the build went on.

## 3. Measured (`benchmarks/RemeshQualityBenchmark`, `curv=0.001`)

Per case four remeshes with the "on" settings (`MinTriangleQuality = 0.2`, 20 passes, projection, 30 degree creases kept):
- uniform at the case's target;
- adaptive at the same global target with the field;
- uniform with the adaptive triangle count;
- "fine": uniform at the 1 % rank of the field's vertex lengths, at least target / 8.

The Hausdorff distance is certified (`RemeshCertificate`), the larger direction, over eps. Procedural cases only, in a session
container, 2026-11-29; raw output [curvature_sizing_2026-11-29.txt](../../benchmarks/RemeshQualityBenchmark/perf/curvature_sizing_2026-11-29.txt):

| group | cases | triangles uniform / adaptive / fine | adaptive / fine (median) | Hausdorff uniform / adaptive / same count / fine | adaptive better than same count | clean uniform / adaptive / same count / fine | time s uniform / adaptive |
|---|---:|---:|---:|---:|---:|---:|---:|
| curved (rounded boxes, ellipsoids, a torus) | 6 | 1059 / 3896 / 12280 | 0.464 | 50.94 / 2.14 / 9.27 / 1.93 | 5 | 6 / 6 / 6 / 6 | 0.5 / 1.6 |
| primitives (cylinders, cones, boxes) | 150 | 1265 / 1530 / 1642 | 1.000 | 34.58 / 17.22 / 17.00 / 16.59 | 38 | 148 / 150 / 150 / 150 | 5.6 / 10.3 |
| tubes (thin walls) | 24 | 193 / 3841 / 3602 | 0.984 | 82.88 / 4.07 / 4.42 / 4.22 | 15 | 1 / 24 / 21 / 24 | 0.2 / 4.2 |
| gears (flat faces) | 18 | 585 / 585 / 585 | 1.000 | 0.10 / 0.10 / 0.10 / 0.10 | 0 | 18 / 18 / 18 / 18 | 0.4 / 0.9 |

Per case, curved (triangles; Hausdorff / eps):

| case | adaptive | fine | same count | adaptive / fine |
|---|---:|---:|---:|---:|
| rounded box r 0.3 | 3846; 2.42 | 7158; 2.27 | 3814; 2.88 | 0.54 |
| rounded box r 0.2 | 4222; 2.94 | 9106; 2.45 | 4260; 3.42 | 0.46 |
| rounded box r 0.1 | 5424; 2.20 | 16560; 1.90 | 5422; 4.74 | 0.33 |
| ellipsoid 1 : 0.5 : 0.25 | 2456; 1.60 | 10500; 1.29 | 2412; 4.72 | 0.23 |
| ellipsoid 1 : 0.3 : 0.1 | 3028; 1.71 | 25938; 1.70 | 2930; 38.06 | 0.12 |
| torus 1 / 0.3 (no-gain control) | 4402; 1.96 | 4416; 2.00 | 4404; 1.78 | 1.00 |

Reading:
1. **Mixed curvature:** the fine uniform remesh needs 1.9 to 8.6 times the adaptive triangles, for a slightly smaller error (1.3 -
   2.5 eps against 1.6 - 2.9). At the same count, the uniform remesh is worse by 1.2 to 22 times. The torus gains nothing, as
   section 2 predicts.
2. **Primitives and gears:** no gain (median 1.000). Their curvature is constant on each smooth patch, or zero.
3. **Tubes:** the field refines the thin tubes by their curvature (193 -> 3841 triangles); that is the fine uniform's count too
   (0.98). The thin walls are `FromWallThickness`'s job. The coarse uniform remesh of the tubes is clean in 1 of 24 cases and the
   same-count one in 21 (the walls fold through each other); the adaptive and the fine ones in all 24, so their Hausdorff means
   include unclean baselines there. After the review fixes (radius cutoff, crease test, patch copy) the adaptive results equal the
   first run's in all 198 cases.
4. **Time:** the field costs one nearest-triangle query per processed edge, the same as `FromWallThickness`; the adaptive remesh
   time is mostly the larger triangle count.
5. **`maxDeviation` is the formula's target, not a bound** (coordinator 2026-11-29: kept faithful to the paper, L is not divided by
   4/3): the measured Hausdorff distance is about 1.6 to 3 eps on smooth inputs (the curved group) and up to about 5 eps on coarse
   ones (the tests' inputs). The remesher splits only above 4/3 of the target ((4/3)^2 = 1.8 alone), and the curvature of a faceted input
   is an estimate. The certificate checks the result.

**Thingi10K, GitHub-hosted** (the rule: only there; `remesh-quality.yml` with `quality=0.2 curv=0.001 runs=1`, run 46252290088,
master `cb6b294`, 4 cores, 2026-11-29; the selection of `benchmarks/RemeshBenchmark/fetch_data.py`, 20 meshes):

| group | cases | triangles uniform / adaptive / fine | adaptive / fine (median) | Hausdorff uniform / adaptive / same count / fine | adaptive better than same count | clean uniform / adaptive / same count / fine | time s uniform / adaptive |
|---|---:|---:|---:|---:|---:|---:|---:|
| thingi | 20 | 7378 / 19160 / 78138 | 0.274 | 41.53 / 4.03 / 7.59 / 2.52 | 16 | 5 / 11 / 10 / 12 | 9.1 / 125.7 |

Reading:
6. **Gain:** the adaptive remesh has a quarter (median 0.274) of the fine uniform's triangles, at 4.03 against 2.52 eps (mean), and
   beats the same-count uniform remesh in 16 of 20 cases (4.03 against 7.59 eps). The uniform remesh at the target is far off
   (41.53 eps): eps = 1e-3 of the diagonal is much finer than the case's target.
7. **Clean:** the adaptive result is clean in 11 of 20, the uniform one in 5, the same-count one in 10 and the fine one in 12; the
   inputs of the selection already self-intersect in part (the band guard's section of the benchmark README).
8. **Time, the honest cost:** the adaptive remesh takes 13.8x the uniform time (125.7 against 9.1 s for the 20), 6.3 s per mesh on
   average, for 2.6x the triangles. So the time grows faster than the count here, unlike on the procedural cases (reading 4): the
   per-case times are printed by the workflow's Report step since this run, and a case above 20 s gets an issue with a diagnosis.

## 4. Tests (`RemeshCurvatureSizingTests`)

- **The formula and its parts:**
  - the formula on a sphere, also oriented inward, and the floor;
  - the rim of a capped cylinder from its side, the caps graded;
  - a box: no length, and the remesh is the plain one bit for bit;
  - the smaller length on a crease between two curved patches, in both patch orders;
  - the grading bound on every edge;
  - one smoothing round against vertex noise.
- **The gain, checked with `RemeshCertificate`:**
  - the rounded box and the ellipsoid: fewer than half the triangles of the uniform remesh at the smallest length, and a smaller
    Hausdorff distance than the uniform remesh with the same count, all clean;
  - the torus: one length, the uniform count.
- **Invariance, determinism, reuse and arguments:**
  - invariance over `Similarity.All()`: the lengths bit for bit at 2^k, and the remesh mapped back bit for bit;
  - parallel queries equal serial;
  - reuse: one field in two remeshers, and passes split over two runs;
  - arguments, and an open hemisphere.
- **Hand mutants:** all killed. They were:
  - no crease split; no grading; K1 for the largest absolute curvature; 8 for 6 in the formula;
  - the last patch's length in place of the smallest; no floor; no smoothing round;
  - the interpolation's fraction, shared with `FromWallThickness`.

## 5. Cost on CAD-like inputs (#1796)

`curv=0.001` on Thingi10K (run 46261651531) had two cases above 20 s for the adaptive remesh: 93370 at 68.8 s and 104582
at 23.5 s, against 1.5 and 1.6 s uniform (54.3 and 23.5 s in the profile run 46263704774; the times of these runners vary
by up to 1.6x between runs, the uniform times with them). The diagnosis is from the `# curv profile` lines of the benchmark (run
46263704774) and from procedural probes:

1. **The field is not the cost.** Its build takes 0.05-0.06 s. Its queries take a quarter to a half of the time, at
   about 1.5-3.5 us each, one per processed edge and pass.
2. **The time follows the triangle count of the passes, not of the result.** Per triangle and pass the time is about
   constant (about 10 us on 93370 from the first pass to the last). These inputs have long thin triangles: the longest
   edge is about 100x the median. Where the field is shorter than those edges, the first passes split them along their
   whole length. On 93370 the count peaks at 714536 in pass 8 (0-based) for a result of 67170, about 5.2M triangle-passes in all.
   The passes converge: the modified edges fall to about 15 % of their peak by pass 19.
3. **A quadratic term in the remesher itself, fixed here.** The crease and boundary targets of
   `PreserveBoundaryAndFeatures` scanned every segment of their loop for each projection, which is quadratic in the loop
   length. The library's own targets now search a box hierarchy, with the same point bit for bit
   (`CurveProjectionIndexTests`). Uniform on a 32000-slice sliver cylinder: 34.8 -> 1.4 s. Adaptive: 114 -> 49 s
   (`slivers=` in the benchmark README).

**The bound** (documented, not changed): the adaptive remesh costs about 10-18 us per triangle and pass (4 cores). On
inputs whose longest edges are much longer than the field's lengths, the passes peak at many times the result's count:
10-11x on the two Thingi10K cases, up to 290x on the procedural sliver cylinders. Remedies are compared in
[REMESH_SLIVER_OVERSHOOT.md](REMESH_SLIVER_OVERSHOOT.md):
- **3 uniform passes before the field (R1):** fast on the sliver cylinders (10.1 -> 0.8 s), but it loses thin features
  (the thin ellipsoid at 114 eps instead of 1.7, the tubes not clean), so it is not a recommendation.
- **3 passes without splits first (R2):** as fast there, with the base fidelity on the thin shapes. It is the candidate,
  to be measured on Thingi10K (`curv_nosplit=3`).
A change to the remesher for the overshoot is a separate decision.
