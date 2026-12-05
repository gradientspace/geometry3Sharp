# 2D meshing: graded seeding, three routes to the grading target

Status: design note for decision (2026-11-30), nothing built. The owner's target is at most 1.25× the reference's triangles on
f-11/a, f-11/b and f-40 (33.75°), and on a corpus sample at the same angle bound, with no verdict worse
([roadmap/meshing2d.md](../roadmap/meshing2d.md), "Grading placement strategy"). Step 0, the measurement, is the benchmark `angles`
(PR #1980, [MESHING2D_GRADING.md](MESHING2D_GRADING.md) section 5). This note records the step-1 probes and compares three routes.

Comparison data are only the reference rows of [MESHING2D_REFERENCE_COMPARISON.md](MESHING2D_REFERENCE_COMPARISON.md) section 3
and MESHING2D_GRADING.md section 1 (f-11/a 108, f-11/b 205 triangles at 20°; f-40 130 at 33.75°; no reference rows at other angles)
and values stated in the papers below. Papers only; no Triangle material.

## 1. What the probes showed

All probes are local patches (kept out of the repository), run with
`dotnet run --project benchmarks/Meshing2Benchmark -c Release -f net10.0 -- angles --angles case,20,30,33 --cases f-11/a,f-11/b,f-40/angle-33.75`
on master 4af6cbe8 plus #1980. Triangles; "ok" means the oracle judged every run of the line valid.

| run | f-11/a 20 / 30 / 33° | f-11/b 20 / 30 / 33° | f-40 20 / 30 / 33 / 33.75° |
|---|---|---|---|
| master | 215 / 697 / 1673 | 363 / 1464 / 3183 | 80 / 153 / 160 / 184 |
| reference rows | 108 / – / – | 205 / – / – | – / – / – / 130 |
| (1) size field choosing among the existing candidates, 18 settings | 219–339 / 684–1331 / 1573–2831 | 363–506 / 1400–2273 / 3022–4367 | 80–82 / 138–163 / 156–217 / 181–232 |
| (2) hand log-spiral seeds, density tuned per angle | **138 / 344 / 437** | **225** at 20° | not applicable |
| (2') the same spiral, a neighbouring density | 285 / 863 / 1897 | 477 at 20° | |
| (3) generic frontal seeds (Rebay placement, crude, brute force), 17 settings | 243–2125 / 730–3067 / 1659–4772 | 398–4230 / 1319–5601 / 2977–8811 | 85–1897 / 152–2663 / 169–3929 / 188–4725 |
| (4) O14 `ReduceSteiner` once (existing) | 185 / 629 / 1573 | 275 / 1310 / 3027 | 80 / 153 / 158 / 182 |
| (5) O14 and O15 smoothing alternated, 10 rounds (ok) | 155 / 527 / 1233 | 221 / 994 / 2135 | 80 / 143 / 154 / 174 |
| (6) graded 2:1 quadtree corners as seeds, c = 1 (ok at 33°) | 580 / 874 / 874 | 996 / 1498 / 1498 | 3987 / 5499 / 5547 / 5657 |

1. **The choice among candidates is not the lever.** A gradient-limited size field (P.-O. Persson 2006; seeds at the input vertices
   with their lfs, g 0.5 and 1, c 0.5 to 2), used three ways to pick among the petal and bisector candidates with the floor kept,
   moves the counts by about ±10 % in its better settings and never below master on all three cases.
2. **Regular graded points are the lever, and they clear the target by far.** Seeds on a logarithmic spiral around the f-11 cluster
   (golden-angle turn, 3.25 to 11 points per octave), meshed as extra input points by the unchanged refinement: f-11/a 1.28×,
   f-11/b 1.10× the reference at 20°, and a quarter of master's triangles at 33°. This is the upper bound of the placement idea.
3. **It is chaotic.** A neighbouring density or turn angle gives up to 1.9× master (row 2'): where the seeds do not fit the angle
   bound locally, refinement repairs them with a cascade. A route that relies on seeds must make them fit by construction.
4. **A crude generic seed generator loses.** The frontal probe placed half of its points nowhere (refused near existing points) and
   left 25 to 60 triangles below 20° in its seed set; refinement then made 2 to 5× master's triangles.
5. **Coarsening and smoothing alternated is robust.** Each step is a checked local operation (O14 deletes a free Steiner vertex only if
   the exact retriangulation of its star meets every active bound; O15 moves one only if its star's smallest angle rises), so the
   count can only fall, and every run is valid. Ten rounds give f-11/a 1.44×, f-11/b 1.08×, f-40 1.34×; 30 rounds the same (a
   plateau: 159 / 225 / 176). The mesher takes 10 to 30× longer on these small cases (30 rounds, f-11/a at 20°: 9 → 165 ms).
6. **A graded quadtree is angle-insensitive but coarse at 20°.** Its corners give right isosceles triangles (45°), so refinement adds
   almost nothing and the count is the same at 30° and 33°: half of master at 33° on f-11, but 2.7× master at 20°. On f-40 the
   corners land next to input points and the refinement cascades (30×): the input points need Bern, Eppstein and Gilbert's
   treatment, which the probe did not have.

## 2. Literature: three routes

### (a) Frontal-Delaunay point placement inside the refiner

S. Rebay, *Efficient unstructured mesh generation by means of Delaunay triangulation and Bowyer-Watson algorithm*, J. Comput. Phys.
106 (1993); D. J. Mavriplis, *An advancing front Delaunay triangulation algorithm designed for robustness*, J. Comput. Phys. 117
(1995); P. J. Frey, H. Borouchaki, P.-L. George, *3D Delaunay mesh generation coupled with an advancing-front approach*, CMAME 157
(1998). The mesh grows from a front of accepted triangles; each new point lies on the Voronoi segment of a front edge, at the
distance that makes a near-equilateral triangle of the local size. The meshes are very regular (the spiral is such a mesh); the
papers give no angle guarantee and no termination proof, and Mavriplis's paper is about the failure cases of the front.

- **Guarantees:** none of its own. Kept by running the unchanged Delaunay refinement afterwards (it fixes any bad triangle and
  terminates as today), or by using the frontal point only as a candidate that passes the floor (then it is step 2's choice, and
  probe 1 says that does not help).
- **Bound:** the spiral row, 1.10–1.28× at 20°; the crude probe, 2–5× master.
- **Chaos:** the front decides where seeds go; where two fronts meet (around clusters, between features) the seeds do not fit and the
  final refinement cascades. That is the failure the probe showed. Robustness needs front merging rules, which is what the papers
  spend their effort on.
- **Effort and risk:** several days for a front on the exact kernel (exact predicates, 2^k invariance, determinism with a priority
  order), constraints and holes as front sources; risk high, no guarantee to show.

### (b) A graded, well-shaped quadtree seed, then the unchanged refinement

M. Bern, D. Eppstein, J. Gilbert, *Provably good mesh generation*, JCSS 48 (1994); S. A. Mitchell, S. A. Vavasis, *Quality mesh
generation in three dimensions*, SoCG 1992. A balanced quadtree graded by the feature size, input points handled by warping nearby
cell corners onto them, cells triangulated by templates: all angles at least about 18.4° (arctan 1/3) and size-optimal, the number of
triangles within a constant of any mesh with that angle bound.

- **Guarantees:** the quadtree mesh has its own angle bound (about 18.4° before refinement); the final refinement restores the asked
  bound and terminates as today. The seeds are input-like points: the oracle's rules do not change.
- **Bound:** the probe (corners only, no warping) halves master at 33° on f-11 and is angle-insensitive, but is 2.7× master at 20°
  and fails on f-40 without warping. The constant of size optimality is known to be large for quadtrees (axis-aligned cells, 45° and
  90° angles): a quadtree is a step back at low bounds, as recorded in MESHING2D_GRADING.md's list of options (4).
- **Chaos:** none from the placement (the tree is deterministic and its triangles fit by construction); the risk moves to the warping
  near input points and segments.
- **Effort and risk:** medium (quadtree, balance, warping, segments through cells, the grid); gain only at high angle bounds.

### (c) Refine, coarsen by quality-preserving vertex removal, smooth (ODT)

G. L. Miller, D. Talmor, S.-H. Teng, *Optimal coarsening of unstructured meshes*, J. Algorithms 31 (1999); L. Chen, J. Xu, *Optimal
Delaunay triangulations*, J. Comput. Math. 22 (2004); P. Alliez, D. Cohen-Steiner, M. Yvinec, M. Desbrun, *Variational tetrahedral
meshing*, ACM TOG (SIGGRAPH) 2005; O. Devillers, *On deletion in Delaunay triangulations*, SoCG 1999. Coarsening removes vertices
where the size allows; ODT moves each free vertex to the area-weighted average of its triangles' circumcentres (a closed form),
which minimises the interpolation error and evens out the mesh. The existing O14 (deletion) and O15 (local smoothing) are a first
version of both.

- **Guarantees:** by construction. Refinement first (the guarantee holds), then only operations that are checked exactly to keep every
  active bound (angle, area, encroachment, Delaunay, the grid). The count can only fall; termination is trivial (each deletion
  lowers the vertex count, each move raises a bounded quantity or is refused).
- **Bound:** measured with the existing passes: 1.44× / 1.08× / 1.34× at 20° and 33.75°, 0.74× master at 33° on f-11/a. ODT in
  place of O15's local move is not measured yet; it is the step that makes room for further deletions (row 5 shows smoothing
  alone does not delete, alternation does).
- **Chaos:** none: every step is local, ordered by vertex index and checked; no step can make the mesh worse.
- **Effort and risk:** low to medium (ODT move with the same exact checks as O15, an alternation loop, a work bound); the risk is time
  (10–30× on small cases today; Herne and the corpus must be measured) and a ceiling: it removes points refinement placed badly but
  cannot create the regular structure of (a), so at 33° it stays at about 2.5× the spiral bound on f-11.

Also considered: sparse Voronoi refinement (B. Hudson, G. L. Miller, T. Phillips, *Sparse Voronoi refinement*, IMR 2006) bounds the
running time, not the count; Persson's DistMesh (P.-O. Persson, G. Strang, *A simple mesh generator in MATLAB*, SIAM Review 46,
2004) gives regular meshes by force smoothing but has no angle guarantee and needs a size function and an initial point set, so
it is (c)'s smoothing with (a)'s seeding problem.

## 3. Recommendation and stop rule

Build (c) first, as an opt-in mode (`ReduceSteiner` with an ODT smoothing step and alternation), with the CLAUDE.md tests (2^k
invariance, determinism, reuse, results checked for validity) and benchmark numbers before and after. It is the only route with
guarantees by construction and no chaos, and it reaches 1.08× on f-11/b and 1.34× on f-40 already with the existing passes.

**Stop rule for (c):** after the ODT step, measure f-11/a, f-11/b, f-40 at 20 / 30 / 33° and the corpus sample at 33° (via the
coordinator), and Herne mesher times. Propose it as the default only if f-11/a, f-11/b and f-40 are at most 1.25× the reference rows and
the 30° / 33° counts at most 0.6× master, with no verdict worse; otherwise keep it opt-in, report the numbers and stop. A change of
the default changes every caller's output and is not a bug fix: it goes to the owner with these numbers and the time cost, in its
own PR after the opt-in has merged.

**(a) only as a research project** with its own design note, if (c) stops short at high angle bounds and the owner wants the spiral's
numbers there: its upper bound is the best, but none of the papers gives the robustness our guarantees need. **(b) not now:** it gains
only above about 30°, needs the warping near inputs, and is a step back at low bounds.

## 4. Route (c) built: `CoarseningRounds` (2026-11-30, opt-in)

Coordinator decision 2026-11-30: build (c) as an opt-in; a probe of each move first. Each round of `QualityMesh2.CoarseningRounds`
is three passes, all in vertex-index order and checked exactly against every active bound:

1. the O14 removal (`ReduceSteiner`);
2. **the (2,1) move**: two adjacent free Steiner vertices replaced by one point of their cavity, after M. A. Abdelkader, S. A.
   Mitchell, M. S. Ebeida, *Steiner point reduction in planar Delaunay meshes* (Delaunay sifting), CG:YRF 2014 (paper text read; its
   random order and random points replaced by a fixed candidate list: the centroid of the cavity's boundary, the midpoint of the pair,
   the ODT point of the cavity and two halfway points; the one with the largest smallest fan angle wins). The paper's region becomes
   exact tests: the candidate in the kernel of the cavity, every fan triangle within the angle, maximum-angle and area bounds, no
   encroached subsegment, the fan's edges and the cavity's boundary edges locally Delaunay against the triangles outside. Then v and w
   are deleted and the point inserted. The fan's inner edges must be strictly Delaunay: with a tie (cocircular points, common on
   area-refined squares) the cavity may keep the other diagonal, which the insertion does not flip (the review of #1989 found 134
   such cases in 216 runs with a non-strict test); with the strict test the insertion reproduces the checked fan (a test counter: 0).
   The region was compared with MeshImp's (BSD-2, `src/constraint/Constraints.cpp` and `src/operator/Operator.cpp`, 2026-11-30): its
   two-vertex `Ejection` uses the same kernel, Delaunay exclusion / inclusion and angle conditions (its angle planes bound the base
   angles only; ours test every fan angle), with random sampling where ours has the fixed candidate list. Not on the snap grid in this version; no ear cutting, no
   moves along segments;
3. one ODT smoothing pass (Chen and Xu 2004): each free Steiner vertex towards the area-weighted mean of its triangles' circumcentres,
   by the first of the steps 1, 1/2, 1/4 that keeps its star above the minimum angle (or not lower where it is below).

The rounds stop when a round neither removes nor moves a vertex, or after two idle rounds in a row, and never run more than
`CoarseningRounds` times. A round is idle when it removes fewer than ceil(S / 1000) of the S live Steiner vertices, at least one
(issue #1990, 2026-12-01; before: a round without a removal, which on 200k triangles let rounds 10 to 30 remove 220 triangles in
18 s). The counts are integers, so the rounds are the same at every 2^k scale. A (2,1) move whose made fan is not the checked one (deletion refused, another fan, a bound broken on the
made fan) stops the coarsening for the run with a diagnostic. Cost: about linear in the mesh, 5.2 s for 43k triangles at 30° with 100
rounds; on 200k (`p/area-130000`) at 20 / 30 / 33°: 163 886 / 168 361 / 169 157 triangles in 7.8 / 7.5 / 8.4 s with the idle rule,
163 558 / 167 987 / 168 695 in 37 / 39 / 71 s before. On the 56 default cases of the `angles` benchmark nothing changes.
Measured and not built (#1990): a frontier across rounds (only vertices whose neighbourhood changed are tried again) gives the same
results but no gain, since the smoothing moves about 70 % of the vertices in every round. The idle rule is a stopping rule: each
round still visits every vertex, so the theoretical cost remains linear in the mesh per round. A run stopped by the Steiner limit
does not enter coarsening. A caller that raises that limit can still choose `CoarseningLocalSmoothing` for the lower-work frontier.

**Opt-in `CoarseningLocalSmoothing` (2026-12-01, #1990).** After the first round the smoothing moves only vertices near the
removals and (2,1) moves, and each pass tries only the vertices whose neighbourhood changed since it last tried them (one flag per
vertex and pass, set from the kernel's written slots: the vertices of the changed triangles, of the triangles sharing an edge with
them, and their neighbours for the (2,1) move; a smoothing move sets the flags of the removal and the (2,1) move only). Every
decision of the three passes reads only that neighbourhood, so the frontier alone is exact: with the global smoothing kept (a test
switch) it gives the default's mesh bit for bit. Measured with 100 rounds (raw:
`benchmarks/Meshing2Benchmark/perf/angles-coarsen-local-2026-12-01-net10.txt`; one run per row, so the times differ from the
paragraph above, another run of the same default by a few tenths of a second):

| case | default | `CoarseningLocalSmoothing` |
|---|---|---|
| p/area-130000 (200k triangles) at 20° | 163 886 triangles, 8.1 s | 165 226 (+0.82 %), 5.4 s |
| at 30° | 168 361, 8.2 s | 169 571 (+0.72 %), 5.8 s |
| at 33° | 169 157, 9.0 s | 170 291 (+0.67 %), 5.6 s |
| the 56 default cases of `angles` | 14 753 triangles, 1.9 s | 15 065 (+2.1 %), 2.0 s |
| the unit square at area 1/4000, 20°: vertices tried by the passes | 75 663 | 24 938 |

So on large meshes about 30 to 40 % less time (29 to 38 % in this run, 35 to 39 % in an earlier one) for 0.7 to 0.8 % more
triangles; on small meshes 2 % more triangles and no gain in time.

The default is unchanged. Not on the snap grid (its pixel checks reach beyond a vertex's neighbourhood; the option is ignored
there). A default change would be an owner decision with corpus and Herne numbers.
Refinement never runs again after a coarsening step, so termination is that of refinement plus a bounded number of passes.

**Issue #1990 recheck (2026-12-05).** The original 200k regression no longer reproduces after the idle rule (#2019) and the
local frontier (#2059, #2132). Current master, Release net10.0, one run:

```text
dotnet run --project benchmarks\Meshing2Benchmark -c Release -f net10.0 --no-restore -- angles --no-oracle --repeats 1 --seconds 300 --angles 20,30,33 --cases p/area-130000 --coarsen 100
```

The global path took 7,518 / 7,669 / 7,408 ms at 20 / 30 / 33 degrees and produced the same 163,886 / 168,361 / 169,157 triangles
already pinned in the design note, so it is below the 20 s rule and preserves the output. Raw output:
`benchmarks/Meshing2Benchmark/perf/angles-coarsen-recheck-2026-12-05-net10.txt`. #1990 therefore closes after its GitHub
bookkeeping is updated; its remaining choices (local smoothing by default and a further work cap for caller-raised Steiner limits)
are optional feature work, not defects in the current default path.

**Default-path recheck (2026-12-05).** The complete non-slow catalogue through `angles --cases all` (252 pairs at
20 / 25 / 30 / 33°) was compared with 10 coarsening rounds. Coarsening produced no row with more triangles and lowered
1,077,184 triangles to 944,088 (0.876×), but total mesher time rose from 5,487 to 12,374 ms (2.255×). It therefore fails the
repository's 10 % time rule for making an opt-in behaviour the default. Keep `CoarseningRounds = 0`; the public corpus and
Herne decisions remain optional product work, not a reason to change the API default. Raw output and commands:
`benchmarks/Meshing2Benchmark/perf/angles-coarsen-default-recheck-2026-12-05-net10.txt`.

**Results** (100 rounds; `benchmarks/Meshing2Benchmark/perf/angles-coarsen-2026-11-30-net10.txt`, every run judged ok, both modes):

| case | master 20 / 30 / 33° | coarsened 20 / 30 / 33° | against the reference row |
|---|---|---|---|
| f-11/a | 215 / 697 / 1673 | 121 / 261 / 367 | 1.12× at 20° (constrained mode 114: 1.06×) |
| f-11/b | 363 / 1464 / 3183 | 195 / 430 / 663 | 0.95× at 20° |
| f-40 | 80 / 153 / 160, 184 at 33.75° | 80 / 123 / 134, 146 at 33.75° | 1.12× at 33.75° |
| p/cluster-30, p/pair-24 | 340 / 1314 / 3040, 294 / 990 / 1965 | 172 / 390 / 566, 132 / 294 / 435 | |
| f-34 (area only), p/random-64 | 1768, 227 / 452 / 643 | 1402, 203 / 348 / 419 | |

Mesher time on these small cases goes from 1–47 ms to 1–131 ms. The intermediate steps: O14 alone 1.71× / 1.34× / 1.40×;
O14 and ODT alternated 1.36× / 1.05× / 1.34×; with the (2,1) move as above. In the constrained mode f-44 and f-48 come out at the
reference's 12 triangles. The single small feature (`p/pair-24`) has 6.5 vertices per octave on master at 20°, as the cluster: the
excess is the placement rule in general, which the coarsening removes afterwards.

**Open:** the stop rule's corpus sample and Herne times (dispatched by the coordinator); the variants the probe did not try (ear
cutting before sampling, smallest-angle-first order, the 1D move along segments); a change of the default is a separate owner decision.

### 4.1 Literature noted, not built

- S. P. Sastry, Comput. Geom. 2021 (arXiv 1808.01539): segments split along an lfs-tracking ODE, size-optimal below 30°; a
  refinement-side answer to the per-octave excess (title not checked here).
- D. Engwirda, D. Ivers, *Off-centre Steiner points for Delaunay-refinement on curved surfaces*, CAD 2016 (arXiv 1501.04002): the frontal
  off-centre, a concrete form of route (a).
- M.-C. Rivara, C. Calderón, Lepp-centroid refinement: terminates in practice up to about 36°, for the 30–33° range.
- P. Foteinos, A. Chernikov, N. Chrisochoides, *Fully generalized two-dimensional constrained Delaunay mesh refinement*, SIAM J.
  Sci. Comput. 32(5), 2010: any point in a selection disk (and in intervals on segments) keeps termination and good grading up to but
  not at 30°, for constrained Delaunay refinement and input angles above 60°. A grading guarantee for a chosen point, not a way to
  fewer triangles (our off-centres lie outside the disk, and many of our inputs have smaller input angles): a possible later
  refinement-time option, not built.
- M. A. Abdelkader et al., *A constrained resampling strategy for mesh improvement*, CGF 36(5) (SGP 2017): the resampling region in
  general; obtuse triangles repaired by deleting a free obtuse vertex, else splitting the longest edge (for the maximum angle, step 2).
- M. Abrahamsen, F. Brunck, J. Conradi, B. Kolbe, A. Nusser, *Computing non-obtuse triangulations with few Steiner points*, arXiv
  2505.23375 (2025): a pair replacement of the same kind for 90°; heuristic, no minimum angle.
- H. Zhang et al., *Constrained remeshing using evolutionary vertex optimization*, CGF 2022: candidate positions under hard filters;
  the (2,1) move's fixed candidate list follows the same idea, deterministically.
