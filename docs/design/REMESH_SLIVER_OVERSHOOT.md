# The remesher's triangle overshoot on sliver inputs (#1796): remedies

Status: closed 2026-11-29 (coordinator decision, #1796). All four remedies were measured and rejected (section 4). The
overshoot stays a documented bound ([REMESH_SIZING.md](REMESH_SIZING.md) section 5), and nothing is built in the library.
The quadratic term of #1796, the full scan of the crease targets, is fixed separately in #1800. The prototypes of section 3
are scratch code only. R1, R2 and S2 can still be run with `benchmarks/RemeshQualityBenchmark` (`curv_pre=<k>`,
`curv_nosplit=<k>`, `curv_order=longest`), locally and on Thingi10K through `remesh-quality.yml`. The open question of S2 is
parked in [docs/roadmap/research.md](../roadmap/research.md).

## 1. The problem

The split, collapse, flip, smooth and project loop of `Remesher` (Botsch and Kobbelt 2004; Dunyach et al. 2013 with a local
length) splits every edge longer than 4/3 of its target in a pass. Many CAD STL inputs have long thin triangles, with edges
up to about 100x the median. When the target is much shorter than those edges, for example under
`RemeshSizing.FromCurvature`, the first passes split them along their whole length. The collapses then take about 10 more
passes to remove the excess. The time follows the sum of the pass triangle counts, at about 10 us per triangle and pass on
4 cores.

| input | peak tris (pass) | final tris | time |
|---|---:|---:|---:|
| Thingi10K 93370, adaptive | 714536 (9) | 67170 | 54.3 s |
| Thingi10K 104582, adaptive | 427294 (8) | 39062 | 23.5 s |
| procedural sliver cylinder, 32000 slices, adaptive | 668406 (3) | 2306 | 49 s |

The 32000-slice row is after the crease-target fix of #1800.

## 2. Literature (papers only)

- **Botsch and Kobbelt 2004**, "A Remeshing Approach to Multiresolution Modeling" (SGP), and **Botsch et al. 2010**,
  *Polygon Mesh Processing*, chapter 6. They give the loop and the 4/3 and 4/5 thresholds. They assume an input of
  roughly the target's resolution and give no bound on the triangle count between passes.
- **Dunyach, Vanderhaeghe, Barthe and Botsch 2013** (Eurographics short paper): the same loop with a curvature-adaptive
  length. Nothing in it addresses the intermediate count either.
- **Botsch and Kobbelt 2001**, "A Robust Procedure to Eliminate Degenerate Faces from Triangle Meshes" (VMV). Needles are
  removed by collapsing their short edge and caps by flipping their long edge. This is the classic sliver cleanup, done
  *before* other processing.
- **Hu et al. 2017**, "Error-Bounded and Feature Preserving Surface Remeshing with Minimal Angle Improvement" (TVCG). It
  orders the local operations by triangle quality, the worst first.

The common thread, read from these papers: clean up or coarsen degenerate input first, then refine. None of them splits
slivers first.

## 3. Candidates, measured with scratch prototypes

The settings are those of `benchmarks/RemeshQualityBenchmark`:
- 20 passes;
- `MinTriangleQuality = 0.2`;
- projection onto the input;
- 30 degree creases kept;
- `FromCurvature` at eps = 1e-3 of the diagonal;
- global target = the input's mean edge.

Hausdorff is the certified `RemeshCertificate` value, the larger direction, over eps. The 1 % angle is the minimum angle at
the 1 % rank. Every result passed its certificate.

**Inputs:**
- **strip:** a cylinder of 8000 slices with zigzag strip caps;
- **fan:** the same with fan caps (two vertices of valence 8000);
- **bumpy:** a smooth bumpy sphere of about 40k triangles, the no-sliver control.

| input | variant | time s | final tris | peak / final | triangle-passes | Hausdorff / eps | 1 % angle |
|---|---|---:|---:|---:|---:|---:|---:|
| strip | base (today) | 10.12 | 2304 | 76.7 | 732630 | 1.83 | 36.6 |
| strip | R1: 3 uniform passes first | 0.77 | 2340 | 1.2 | 46448 | 1.28 | 36.1 |
| strip | R2: 3 passes without splits first | 0.76 | 2334 | 1.2 | 39526 | 1.70 | 32.0 |
| strip | R3: no split next to a sliver (q < 0.1) | 0.39 | 852 | 1.0 | 10766 | 1.92 | **2.8** |
| strip | R4: split budget 0.5x the count per pass | 8.43 | 2304 | 70.1 | 681144 | 1.42 | 33.8 |
| fan | base | 14.03 | 1876 | 64.4 | 544484 | 1.47 | 33.9 |
| fan | R1 | 2.64 | 1884 | 1.4 | 39028 | 1.25 | 37.9 |
| fan | R2 | 3.15 | 1890 | 4.3 | 41158 | 1.51 | 33.1 |
| fan | R3 | 3.88 | 1890 | 4.3 | 40202 | 1.36 | 34.1 |
| fan | R4 | 12.97 | 1876 | 64.4 | 544484 | 1.47 | 33.9 |
| bumpy | base | 4.01 | 41750 | 1.2 | 851116 | 2.10 | 36.0 |
| bumpy | R1 | 3.84 | 41688 | 1.0 | 840818 | 1.91 | 36.5 |
| bumpy | R2 | 3.21 | 42004 | 1.1 | 851488 | 1.71 | 35.2 |
| bumpy | R3 | 3.85 | 41802 | 1.2 | 851110 | 1.90 | 35.8 |
| bumpy | R4 | 3.67 | 41750 | 1.2 | 851116 | 2.10 | 36.0 |

The bumpy base row includes the JIT warm-up.

### R1: coarse-to-fine schedule (3 uniform passes at the global target, then the field). Fast, but it fails on thin shapes (section 3a).

- **Effect:** 13x faster on strip and 5x on fan; the peak/final ratio drops from 64-77 to 1.2-1.4. The fidelity is better
  (Hausdorff 1.28 and 1.25 against 1.83 and 1.47), the angles are the same or better, and the control is unchanged.
- **Why it works:** the uniform passes at the coarse target collapse the slivers first; the crease constraints and the
  projection keep the shape. Botsch and Kobbelt 2001 clean up first, then refine.
- **API:** none needed. It is a calling pattern:
  1. `SetTargetEdgeLength(target)`;
  2. k × `BasicRemeshPass()`;
  3. set `TargetEdgeLengthF`;
  4. the remaining passes.

  It can be documented in the `FromCurvature` guide entry and used by `g3cli remesh` and the benchmark. Folding it into the
  library would mean a new public name, for example a helper on `RemeshSizing` that runs the schedule, which is the owner's
  call.
- **Risk, now measured (section 3a):** where the global target is coarser than a feature, the uniform passes flatten it
  before the field refines, and the projection cannot bring it back. Creases and boundaries are constrained; smooth thin
  shapes are not.

### R2: collapse and flip first (3 passes with `EnableSplits = false`, then normal passes)

- **Effect:** as fast as R1 on strip (0.76 s). On fan the peak is 4.3x and the time 3.15 s. Fidelity is about base,
  and the 1 % angle is somewhat lower on strip (32.0 against 36.6).
- **API:** none; `EnableSplits` is an existing public flag. It is the closest to Botsch and Kobbelt 2001 (needles collapsed
  before anything is split).

### R3: split guard (no split of an edge with a sliver beside it)

- **Rejected.** On strip the slivers are never split, so they stay: the 1 % angle is 2.8 degrees and the result has only
  852 triangles.
- **API:** it would need a new `Remesher` member.

### R4: per-pass split budget (at most 0.5x the pass's start count)

- **Rejected:** almost no effect. The budget grows with the count, so the cascade is barely slowed (peak 70x instead of
  77x).
- **API:** a new `Remesher` member.

### Not prototyped

- **A sliver-cleanup pre-pass in the post-fork path** (`RemeshQualityPass`'s needle collapses and cap flips run on the input
  before the remesh). R1 and R2 already reach peak/final ≈ 1.2 with existing API, so a separate pass would add code for
  little.

## 3a. Fidelity on thin procedural shapes (`curv_pre=3` / `curv_nosplit=3`)

The run uses the benchmark's curved and tube cases, with the case's own global target (5 % of the diagonal for the curved
group, 0.5-1.6 for the tubes):

```
dotnet run -c Release --project benchmarks/RemeshQualityBenchmark -- quality=0.2 curv=0.001 runs=1 curv_pre=3
```

Each cell is the Hausdorff distance over eps, then the certificate (clean or not):

| case | base | R1 (`curv_pre=3`) | R2 (`curv_nosplit=3`) |
|---|---:|---:|---:|
| ellipsoid 1 : 0.3 : 0.1 | 1.71, clean | **114.19**, clean | 1.63, clean |
| ellipsoid 1 : 0.5 : 0.25 | 1.60, clean | 1.59, clean | 1.40, clean |
| rounded box r 0.1 | 2.20, clean | 2.20, clean | 2.32, clean |
| rounded box r 0.3 | 2.42, clean | 2.52, clean | 2.70, clean |
| tube 64, wall 0.05, target 1.6 | 1.32, clean | **230.14, not clean** | 1.40, clean |
| tube 16, wall 0.1, target 0.5 | 4.89, clean | **27.63, not clean** | 4.49, clean |

R2's triangle counts are within 2 % of the base's, and its times equal or lower (0.22-0.48 s against 0.23-0.56 s per case).
R2's Hausdorff distance is up to 12 % higher on the rounded boxes and lower on the others.

- **Group means of an earlier run on 4 of these cases:** curved (the thin ellipsoid and the r 0.1 box) base 1.96, R1 58.19, R2 1.97;
  the 64-tube base 1.32, R1 230.14, R2 1.40.
- **Why R1 fails:** the uniform passes at the global target flatten the thin ellipsoid's rim and fold the tubes' walls
  through each other. The field then refines a surface that has already lost them, and the projection onto the input
  finds the nearest point on the faces, not on the lost rim.
- **R1's speed comes from discarding detail;** the sliver cylinders of section 3 have none to lose.
- **R2 has no such loss:** it never coarsens below the input, it only collapses and flips before the first split.

## 3b. Thingi10K: R2 fails; a remesher-level spike (S1, S2)

**R2 on Thingi10K** (`remesh-quality.yml` run 46283119731, `curv_nosplit=3`, against run 46263704774). The times are
normalized by each run's uniform time, because this runner was about 1.55x slower.

| measure | base | R2 |
|---|---:|---:|
| adaptive triangles, mean | 19160 | 19042 |
| adaptive Hausdorff / eps, mean | 4.03 | 5.59 (+39 %) |
| adaptive clean | 11 of 20 | 9 of 20 |
| adaptive better than the same-count uniform remesh | 16 | 13 |
| adaptive time / uniform time, all 20 | 15.2x | 7.6x |
| 93370 | 51x, peak 714536 | 22x, peak 319898 |

- **R2 fails the bar:** the fidelity and the certificates do not hold.
- **The cause:** its no-split passes collapse detail where the field is longer than the input's edges. 93370 drops from
  45694 to 14930 triangles in the first pass. It is R1's mechanism in a milder form.
- **R1 on Thingi10K** (run 46286411401, `curv_pre=3`) fails much worse:
  - Hausdorff / eps 16.40 against 4.03 (4x);
  - 7 of 20 clean, against 11;
  - better than the same-count uniform remesh in 11 cases, against 16;
  - the time falls to 9.4x the uniform time, against 15.2x (93370: 24x).
  - It loses detail as on the thin procedural shapes of section 3a.

**A spike in the remesher's pass, off by default.** Both variants were prototyped in a scratch worktree and measured with
the benchmark's `slivers=` and `curv=` modes:
- **S1, a collapse guard** (as in Botsch and Kobbelt 2004): no collapse whose merged one-ring would get an edge longer than
  its local split length.
- **S2, longest edges first:** each pass visits its edges longest first, ties by id, instead of the remesher's modulo
  order. It is a `Remesher` subclass over the protected virtual `start_edges` and `next_edge`, and it needs no library
  edit. The benchmark runs it with `curv_order=longest`.

Sliver cylinders, adaptive run, base / S1 / S2:

| slices | time s | peak tris | triangle-passes | final tris |
|---:|---|---|---|---|
| 2000 | 2.30 / 4.92 / 0.67 | 42208 / 85948 / 4156 | 202726 / 370470 / 47572 | 2306 / 2420 / 2380 |
| 8000 | 9.71 / 30.74 / 1.28 | 176746 / 372466 / 16136 | 732630 / 1597130 / 59016 | 2304 / 2412 / 2336 |
| 32000 | 45.65 / 149.41 / 5.55 | 668406 / 1393516 / 64116 | 2737838 / 5579406 / 107408 | 2306 / 2410 / 2382 |

- **S1 is out:** blocking collapses keeps the split slivers longer, so it doubles the peak and triples the time.
- **S2 cuts the 32000-slice case 8.2x** and keeps the peak below the input's count.
- **S2 is also more accurate on the sliver cylinders:**
  - Hausdorff / eps 1.36 -> 1.16 at 2000 slices and 1.83 -> 1.23 at 8000;
  - both clean;
  - the 1 % angle 34.9 -> 38.9 and 36.6 -> 40.9.

**S2 on the thin cases of section 3a,** Hausdorff / eps from base to S2, all clean:
- the thin ellipsoid 1.71 -> 1.65 and the thick one 1.60 -> 1.30;
- the r 0.1 box 2.20 -> 2.10 and the r 0.3 box 2.42 -> 2.32;
- the 64 tube 1.32 -> 1.37 and the 16 tube 4.89 -> 5.01.

**S2 on all 198 procedural `curv=` cases** (group means, base -> S2):

| group | Hausdorff / eps | better than same count | clean adaptive | time s |
|---|---|---|---|---|
| primitives (150) | 17.22 -> 14.96 | 38 -> 95 | 150 -> 150 | 11.5 -> 9.9 |
| gears (18) | 0.10 -> 0.10 | 0 -> 10 | 18 -> 18 | 0.9 -> 0.8 |
| tubes (24) | 4.07 -> 2.93 | 15 -> 14 | 24 -> 24 | 4.5 -> 4.3 |
| curved (6) | 2.14 -> 1.96 | 5 -> 6 | 6 -> 6 | 1.8 -> 1.9 |

- **No certificate is lost.** The adaptive time falls by 10 % in all (18.7 -> 16.9 s), and the triangles rise by 1.6 %.
- **Per-case outliers:** 3 of 198 cases exceed +15 % Hausdorff:
  - taper16_x0.3: 3.90 -> 4.49 (+15 %);
  - taper16_x0.6: 3.81 -> 4.50 (+18 %);
  - cone24_x0.1: 51.0 -> 69.1 (+35 %; the base is already far from the input there).
- **The cost on tiny inputs:** S2 sorts the edges each pass, O(E log E). On 4 inputs of a few hundred triangles that makes
  the adaptive run more than 25 % slower in relative terms, 0.03-0.06 s against 0.03-0.04 s.

## 3c. S2 on Thingi10K, per case

S2 (`curv_order=longest`) ran as `remesh-quality.yml` run 46288941033. The base is run 46291913367: master `cddd95f4`, the
same code without the key, run afterwards because the earlier base (46263704774) has no per-case values in its log. Both
use `quality=0.2 curv=0.001 runs=1` on the 20 meshes of `benchmarks/RemeshBenchmark/fetch_data.py`.

Each cell is the adaptive result's certified Hausdorff distance over eps; "nc" marks a result that is not clean:

| Thingi10K id | base | S2 | change |
|---|---:|---:|---:|
| 78295 | 4.06 nc | **22.28** nc | 5.5x |
| 93370 | 5.16 nc | **19.07** nc | 3.7x |
| 39460 | 18.08 nc | 17.95 nc | -1 % |
| 125069 | 5.03 | 5.78 | +15 % |
| 105686 | 2.23 | 2.51 | +13 % |
| 121869 | 2.05 | 2.25 | +10 % |
| 237642 | 3.40 nc | 3.58 nc | +5 % |
| 267659 | 4.17 nc | 4.28 nc | +3 % |
| 89451 | 1.42 | 1.47 | +4 % |
| 299291 | 2.71 | 2.75 | +1 % |
| 242225 | 2.64 nc | 2.59 nc | -2 % |
| 196126 | 2.48 nc | 2.39 nc | -4 % |
| 996810 | 3.53 | 3.17 | -10 % |
| 118679 | 7.15 | 6.17 | -14 % |
| 1053376 | 2.23 nc | 1.77 nc | -21 % |
| 104582 | 3.45 | 2.65 | -23 % |
| 135363 | 2.87 | 2.16 | -25 % |
| 63709 | 3.60 nc | 2.60 nc | -28 % |
| 129918 | 2.44 | 1.68 | -31 % |
| 1043471 | 2.99 | 1.89 | -37 % |

- **Clean:** the same 11 cases are clean in both runs.
- **Time,** adaptive over uniform:
  - all 20: 14.6x -> 4.9x;
  - 93370: 47.6x (69.6 s) -> 8.9x (13.4 s);
  - 104582: 13.3x -> 2.5x;
  - 78295: 11.0x -> 6.8x.
- **The overshoot is gone on 93370:** the passes stay between 44k and 66k triangles, against a peak of 696k at base.
- **But S2 loses fidelity on the two cases it was meant to fix:** 78295 and 93370 get 3.7-5.5x the base's Hausdorff
  distance, at about the same final count (93370: 65222 against 67390 triangles). It places the vertices differently and
  loses some feature that the base keeps. The log does not say which, and the meshes cannot be inspected in the session
  containers.
- **Against the stop rule** (Hausdorff within about 15 %, certificates as at base): S2 fails.

## 4. Outcome (coordinator decision, 2026-11-29)

| remedy | procedural | Thingi10K | decision |
|---|---|---|---|
| R1: 3 uniform passes first | fast; loses thin features (section 3a) | Hausdorff 4.03 -> 16.40 eps, clean 11 -> 7 (run 46286411401) | rejected |
| R2: 3 passes without splits first | fast, fidelity kept | Hausdorff 4.03 -> 5.59 eps, clean 11 -> 9 (run 46283119731) | rejected |
| R3: no split next to a sliver | the slivers stay (1 % angle 2.8 degrees) | not run | rejected |
| R4: split budget per pass | almost no effect | not run | rejected |
| S1: collapse guard | 2x the peak, 3x the time | not run | rejected |
| S2: longest edges first | 8.2x faster on the sliver cylinders, fidelity equal or better | 78295 and 93370 at 3.7-5.5x the base's Hausdorff (section 3c) | rejected |

- **What stays:** the overshoot is the documented bound of [REMESH_SIZING.md](REMESH_SIZING.md) section 5. On sliver-heavy
  CAD inputs the adaptive remesh costs about 10-18 us per triangle and pass, with passes that peak at many times the
  result's count.
- **No diagnosis spike for S2 without a procedural reproducer** of its fidelity loss. A 3.7-5.5x loss on the target cases
  is not worth chasing blind. The question is parked in [docs/roadmap/research.md](../roadmap/research.md).
- **`Remesher`, its defaults and its off path are unchanged.**

The plan before the Thingi10K runs, kept for the record: R1 or R2 as a documented calling pattern, a thin-fin regression
test with an adopted pattern, and a helper or an internal S2 in the curvature-sizing path (option (c)), only if a remedy
held.
