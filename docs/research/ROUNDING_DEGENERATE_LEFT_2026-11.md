# A degenerate triangle the rounding repair leaves, and why no edit removes it (#1465, 2026-11-24)

Diagnosis of issue #1465 on master f11323390 (after #1464, input order, and #1467, caps first). **No library change in sections 1 to 9; section 10 (2026-11-24) builds the joint move that section 5 found and repairs half of the states.** **Section 11 (2026-11-30) diagnoses the three states that are still open after the joint stage and its extension: the triangle is in the neck of a handle of the exact result, and only a change of topology removes it (options for the owner).** The
reproducer of the issue no longer fails (the order no longer reaches its state), so this note first finds a state of the same kind
that holds on this master, then lists every edit the repair considers on it and the rule that refuses each.

## Answer in short

- **A reproducer exists on this master**, 72 triangles, procedural (section 2). `ExactMeshBoolean` with `SafeRounding` ends with
  1 degenerate triangle, 0 intersecting pairs, 0 contacts, `SmallestRejectedDrift` infinite, the evaluation limit not reached.
  The state is the same in 5 other input orders (it does not depend on the order, #1464).
- **The two families of the issue have none**: `tessellations` (624 cases) and `plates` (396 cases) leave no degenerate triangle on this
  master; their 74 not-clean results are removed components that are resolvable (a different cause), and in one case 6
  intersecting pairs. A wider seeded sample (13 300 cases) finds 90 states of this kind, about 1 %.
- **Diagnosis**: the left-over triangle is the mouth of a thin double layer. It is a flat wedge of two nearly coincident faces
  (opposite orientation, 3.6e-10 apart at the corner, joined along one edge) on the wall of the plate, part of the main surface.
  At the end of the repair no edit of the repair's set is accepted on any of the 89 states examined (each edit tried on the final
  mesh): every contraction either violates the link condition (`DMesh3.CollapseEdge`) or would add an intersecting pair (a folded
  double face: two coincident triangles of opposite orientation), the flips are impossible (the diagonal exists) or add an
  intersecting pair or do not improve, the zips do not apply, and all 624 proposals of the position search leave the triangle
  degenerate. **It is not the order and not the budget.**
- **No rule can be relaxed soundly**: each refusal protects a real invariant (manifoldness; no new intersection; a net gain), and
  the edit that would be sound here (remove or flatten the wedge) is not an existing edit with a rule loosened.
- **A new edit is needed**, and the one that was probed works: a **joint move of two free corners** (section 5). In the minimal case 11 456
  of 16 900 joint moves leave no defect, 1 294 of them also without a turned-over triangle. It is not a small local change
  (a second moved vertex in `improves`, its drift and ghosts, a candidate set, a termination argument that holds
  for it). Not built at the time of sections 1 to 9; **built in section 10**, which repairs about half of the left-overs of two searches (section 10.3); options in section 6.

## 1. What was searched

All with `ExactMeshBoolean` (default `SafeRounding`), the repair's own counts, one input order.

| search | cases | clean | left-over degenerate only | with intersections left | removed resolvable | other |
|---|---:|---:|---:|---:|---:|---:|
| `tessellations --orders 1` | 624 | 557 | **0** | 0 | 64 | 3 (scale disparity or none of the counts) |
| `plates --orders 1` | 396 | 389 | **0** | 1 (6 pairs) | 6 | 0 |
| `search --count 300 --seed 1` | 300 | 265 | 2 | 0 | 26 | 7 |
| `search --count 5000 --seed 2` | 5 000 | 4 347 | **35** | 0 | 542 | 76 |
| `search --count 4000 --seed 3 --tiny` | 4 000 | 3 379 | **53** (+1 with a resolvable removal) | 0 | 521 | 46 |
| `search --count 3000 --seed 7 --n 1` | 3 000 | not tallied | hits listed (smallest 44 and 72 triangles) | | | |

The `tessellations` and `plates` numbers are the issue's 81 of 1020 on master 083ef07b: now 74 of 1020, none of them a left-over
degenerate triangle, so the first class of the issue is gone from these two families and the second (removed resolvable) is not
this issue. The `search` mode (new in `benchmarks/BooleanInputOrder`) draws surface (bowl, wave, dome), grid n (3 to 8, or 1 to 3
with `--tiny`), the second grid larger by 1 to 3, thickness 0.02 / 0.002 / 0.2, rotation 10^-5 to 10^-9, the axis ratio of the second
rotation, a shift of both inputs by 0 / 100 / 10 000, and both ways round. Of the 88 hits of the seeds 2 and 3, 53 have an infinite
`SmallestRejectedDrift`, none stopped at the evaluation limit, 60 have 1, 17 have 2 and 11 have 3 degenerate triangles. In every hit
at least one corner of the triangle is an input vertex (fixed: 1 corner in 65 of 80 triangles of the tiny search, 2 in 15), every edge
is below 1e-6 (all but one of 129 triangles), no triangle is a cap by the rule of #1467 (their edges are too short for it).

## 2. The reproducer

The smallest with an infinite `SmallestRejectedDrift`: 12 + 60 triangles.

```
dotnet run --project benchmarks/BooleanInputOrder -c Release -- search --count 1 --case wave,1,2,0.2,2e-9,-1.1,0,D
```

In words: a plate of thickness 0.2 whose top and bottom follow `z = 0.05 sin(3x + 1) cos(2y)` over the unit square, on a 1 by 1 grid
(`A`, 12 triangles), minus the same plate on a 3 by 3 grid (`B`, 60 triangles) turned about its centre by 2e-9 about x and by -2.2e-9
about y (`Plate(n, t, h, p => Rot(p, e, ratio * e))` of the harness). `new ExactMeshBoolean(a, b, Difference)` ends with

```
defects 0/43/0 left 0/1/0 collapses 23 flips 1 moves 3 zips 0 strips 0 search 1 removed 2 resolvable 0 limit False NOT CLEAN
StrictRounding: RoundingNotClean rounding not clean within the bound 1.42E-05: 0 intersecting pairs, 1 degenerate triangles,
  0 contacts made by the rounding left, eg at 0.9999999998302377 0.9999999655839038 0.11574704638497392; the smallest edit
  rejected by the bound needed Infinity; ...
```

(The 12 + 32 triangle case `wave,1,1,0.2,2.209947632348079E-9,-1.1,0,D` is smaller but has a finite rejected drift of 0.06.)
The triangle (mesh diagonal 1.42, bound 1.42e-5, degenerate area 2.08e-12):

| | |
|---|---|
| area | 1.3e-17 |
| edges | 3.6e-10 (v68-v103), 1.03e-7 (v72-v68), 1.03e-7 (v103-v72) |
| v68 | (1, 1, 0.1157470482156689), valence 11, **fixed** (input vertex, the corner of `A`) |
| v103 | (0.9999999997453565, 0.9999999997453565, 0.11574704822237276), valence 11, free |
| v72 | (0.9999999997453565, 0.9999998970063548, 0.11574704271688012), valence 13, free |
| room (bound minus the bound used) | v72 1.42e-5, v68 and v103 1.41e-5 |

It is not a cap (the shortest and longest edge span 3.7e-17, the cap rule needs 32 times 2.08e-12), so `fix_degenerate` goes straight
to `collapse_any`.

## 3. The configuration

The vertices v68 and v103 are the corner of `A` and the corresponding corner of the turned `B`, 0.5e-9 apart. The faces on the
wall y = 1 that join them with v93 and v90 are two triangles (v90, v93, v68) of `A` and (v90, v93, v103) of `B`, reversed (area
0.0102 each, the wall of the plate between z = 0 and 0.1157): a **flat wedge** of opening 3.6e-10 at the corner and 0 along the shared
edge v90-v93. The same wedge runs along the other wall (x = 1). The corner vertices also carry the big triangles of the top surface
(v103 has neighbours at 0.3 to 0.9, areas 0.07 to 0.08), so this is part of the main surface, not a closed thin component that the
removal of tiny components could take. The left-over triangle (v72, v68, v103) is the mouth of the wedge.

Common neighbours (the link condition needs only the two opposite corners): v68 and v103 share v58, v72, v93, v90 (opposite: v72,
v58): the extra v93 and v90 are the wedge. v72-v68 share v83, v103, v93, v91 (opposite v83, v103). v103-v72 share v68, v93, v53, v55
(opposite v93, v68). All three edges violate the link condition.

## 4. Every edit and the rule that refuses it

The repair was patched temporarily (not committed): each `return false` of `improves`, `try_collapse`, `try_flip`, `try_zip`,
`zip_strip` and `try_move` records its own line, the first one reached wins, and a hook after `RemainingDegenerate = bad.Count` calls
the private edits by reflection on the state the repair leaves, on exactly the proposals `fix_degenerate` makes (`collapse_any`: the
fixed end is kept, both directions and the midpoint only between free ends; flips and zips of the three edges; `try_strip`; the 26
directions by 8 sizes of the position search at every corner). If one had been accepted it would have been reported: none was, in
any of the 89 states. Lines are those of master f11323390 `mesh_ops/MeshRoundingRepair.cs`.

The minimal case (v68 is fixed, so only the contraction toward it is proposed for its edges):

| edit | refused by |
|---|---|
| contract v72 into v68 | L1814 `improves`: a new triangle (v93, v68, v103) meets the new triangle (v51, v68, v53): a new intersecting pair; the link condition would refuse as well |
| contract v103 into v68 | L1810: the new triangle (v90, v93, v68) is the existing triangle (v90, v68, v93) reversed (a folded double face, counted as intersecting); link condition violated (v93, v90) |
| contract v103 into v72, v72 into v103, midpoint | L1810 / L1814: new triangles meet the existing (v55, v53, v72) and (v55, v103, v53) (the second is the reversed double face again); link condition violated |
| flip of v72-v68 | L1796: it does not remove a degenerate triangle and there is no intersection to remove (`newB == oldB && oldI == 0`) |
| flip of v68-v103 | L1810: the new triangle (v72, v58, v103) meets the existing triangle (v55, v74, v103) |
| flip of v103-v72 | L2226: the edge between the opposite corners (v93, v68) exists already |
| zip of v72-v68, v68-v103 | L2292: the apexes are not both strictly between the edge's ends |
| zip of v103-v72 | L2286: the opposite corners are joined by an edge already |
| strip | L2577: the zipped chain duplicates a directed edge the mesh has (not manifold) |
| position search, 624 proposals | L1796 for all: the triangle stays degenerate (see below) |

Over all 89 states (54 of the tiny search, 35 of the seed 2 search; the rule that refused first, per proposal):

- *Contractions* (623 proposals): the link condition is violated in 566 (91 %), in 226 of those by a folded double face (a new
  triangle that exists already, reversed). The refusal that is reported first is mostly an intersecting pair of `improves` (L1810,
  L1814); 133 reach `CollapseEdge` (L2181) because `improves` passed; 3 stop at the drift bound (L1577). The 57 contractions with
  the link condition intact are refused by `improves`: no gain (29, another bad triangle stays) or a new intersection (28).
- *Flips* (384): the diagonal exists, L2226, 39 %; a triangle would turn over (fold rule, L1758) 29 %; no gain (L1796) 18 %; a
  new intersection 14 %.
- *Zips* (384): the apex test (L2292) 61 %, the opposite corners are joined already (L2286) 39 %, 1 other.
- *Strips* (128): manifold check (L2577) 42 %, no strip around the triangle (L2397) 25 %, not a disk or not monotone (L2488,
  L2513, L2530, L2533) 21 %, an outer triangle used twice (L2549) 9 %, the bound 3 %.
- *Position search* (79 872 proposals): 99.0 % no gain (L1796); 418 a new intersection, 119 a new degenerate triangle (L1763), 244 the
  drift bound (L1577; the search resets `SmallestRejectedDrift`, which is why the report stays infinite).

**Why every move of the position search fails.** The shortest edge is 3.6e-10. A triangle with it is above the degenerate area only
if the third corner is at least 2 * 2.08e-12 / 3.6e-10 = 1.2e-2 from the line, far more than the room 1.4e-5. Moving the two free
corners apart, so that both edges are long, would need the single move to produce the area alone (0.5 * 1.03e-7 * d >= 2.08e-12 needs
d = 4e-5, also above the room). Only two corners moving together reach the area (0.5 * d1 * d2 with d1 = d2 = 2e-6).

## 5. The questions

**Is it an order or a budget gap?** No. (a) The state is the same in 5 other input orders for all 88 hits of the two seeds
(`hit in 5 other orders: same result 5`). (b) The evaluation limit was not reached in any hit. (c) On the final mesh no edit of the
repair's set is accepted, so a second pass, another order of the passes or a larger budget changes nothing. (d) The passes' retry
rule (only triangles near changed vertices) is not the cause: the edits are refused on the final mesh itself.

**Can a rule be relaxed soundly?**
- *Link condition* (`DMesh3.CollapseEdge`, L2181): protects a 2-manifold. Here the contraction merges two faces into a coincident
  pair, a non-manifold or folded result. No.
- *New intersection count* (L1810, L1814): the coincident opposite pair is a real defect (it intersects). The edit would trade the
  degenerate triangle for an intersecting pair, no net gain, and the check cannot tell it from a harmful one. No.
- *No gain* (L1796): what the termination argument rests on (every accepted edit lowers the number of defects). No, short of a new
  potential (the plateau variant of `SNAP_ROUNDING_3D.md` section 10, no-go of the owner 2026-11-15).
- *Diagonal exists* (L2226, L2286): a flip would make a double edge. No.

**Is a new edit needed, and which?** Yes. Candidates:
1. **Remove or flatten the wedge** (contract the mouth and cancel the two coincident opposite faces, gluing their other edges).
   Topologically valid when the extra common neighbours are exactly one edge shared by the two faces. But it removes a face pair
   of size 0.1: the surface moves by that, far beyond the drift bound 1.4e-5, which is a bound on the surface (Hausdorff) and not on the
   volume. It is the question of `remove_tiny_components` (by volume, closed components only) extended to flaps: a policy decision
   with a new guarantee. Not an edit within today's contract.
2. **A joint move of two corners** keeps the contract (no topology change, each corner within its room, the same exact `improves`
   check on the union). Probe (temporary code): on the minimal case, the two free corners moved together by room / 2^j (j = 0 to 4)
   along each of the 26 directions: 16 900 joint moves, **11 456 leave no degenerate triangle and no intersecting pair on the whole
   mesh** (exact, from scratch), 1 294 of them also have no triangle above 100 degenerate areas turned over (the rule of
   `improves`); the smallest larger step among those is 3.55e-6 (room / 4), the best is clean as well. Over the 79 left-over triangles of the
   54 states of the tiny search (sizes room to room / 8, 26 by 26 directions; the counts are over 475 probe calls, each state
   run six times, the same result each time): a valid joint move exists in 24 %, a clean mesh only with a turned-over triangle in 16 %, none in 40 %, and 19 % have
   fewer than two free corners (two fixed corners: the move would have to be one of a free corner and a neighbour). So the pair move
   is a partial fix.

**What a new edit has to guarantee.** No new intersection and no new degenerate triangle (the exact `improves` check with two moved
vertices); the drift bound with two moved vertices (the ghosts and `proposed_drift` handle one `movedV`); order independence as
in #1464: candidates enumerated by position (the 26 directions by sizes, corners in the order of their coordinates, not their ids),
decisions by exact checks only; the termination of the passes (an edit lowers the number of defects, as a pair move that removes
the triangle does); no float parallel loop in the exact code. The cost: 26 * 26 * sizes^2 candidates per triangle, each an exact
evaluation; the probe above (16 900 candidates with a from-scratch count) took 8 s, so a real edit needs a pruned set (the
directions that raise the area: perpendicular to the longest edge for the apex, along the short edge for the end).

**Prior art** (short; sources already in `docs/sources`, nothing new read, the full texts of the papers were not reachable):
- Milenkovic and Sacks 2019, the method the repair follows: contractions, flips, then an optimization (separation by linear programs
  over several vertices at once, option A, closed in #313). It moves several vertices at once; the library has single-vertex moves.
- Devillers, Lazard, Lenhart (snap rounding in 3D, 2018/2020): the output is defined by the grid; a collapsed or degenerate triangle is
  a legitimate output there (topology is guaranteed, not a nonzero area), so a leftover degenerate triangle is not an error state.
  From memory, not verified today. The library's clean criterion (area below `DegenerateArea` times the diagonal squared, the
  test of `MeshRobustRepair.NotCleanReason`) is stricter.
- `docs/design/SNAP_ROUNDING_3D.md` section 9 and 10: the position search of #755; its probe on the five D1 leftovers (1 to 3
  degenerate triangles each) found that "a degenerate triangle needs its corner moved by about the bound"; the plateau variant (sideways
  steps) is a design only (owner no-go 2026-11-15, `docs/roadmap/exact-boolean.md`). The joint move here is an improving step, not
  a sideways one, so it needs no termination lemma of its own.

## 6. Options

| option | what | cost | effect |
|---|---|---|---|
| 0. keep | `RoundingNotClean`, the pipeline's `Grid` retry | none | the state is reached by about 1 % of this adversarial sample (near-coincident plates, 1e-9 rotation), 5 of 16 239 operations of the D1 cohort were of this kind |
| 1. pair move | after the single-vertex position search, a search over two corners of a degenerate triangle with an area-raising candidate set; `improves` for two moved vertices | new evaluation path, the drift of two moved vertices, new tests (invariance, reuse, determinism, mutants), a shard baseline for `MeshRoundingRepair` | clean in a quarter of the states (valid joint move) and maybe more with other candidate sets; results that are clean today are not reached |
| 2. flap removal | remove thin double layers by volume (extend `remove_tiny_components` to flaps) | a new guarantee (the surface moves by the flap's size), an owner decision | would clear the wedge states, changes what the pipeline promises |
| 3. count it as clean | accept a nonzero-area triangle that is exactly non-degenerate | changes the contract of `NotCleanReason` | no |

**Leaning**: do not build now. The state is real and deterministic but needs a new edit, not a rule; option 1 is the candidate that keeps the
contract, with a quarter of the states measured, and should be a design with a candidate-set study first (which pairs, which
directions) and a benchmark on the D1 leftovers, not a patch. Options 2 and 3 are the owner's.

## 7. How to repeat

`search` of `benchmarks/BooleanInputOrder` (committed) finds the states and classifies the repair's result. The table of section 4
needs the temporary instrumentation described there (the line of the first `return false` per proposal; the hook is about 150 lines
of reflection and is not committed). Not verified: the joint-move probe does not check the drift bound of the two moves together
(each is within its room) nor the ghosts; the 24 % is over the 79 triangles of the tiny search; `dome` and
bigger grids (non-tiny hits, 35 states) were classified by the refusing rules but not probed for joint moves; the instrumented
counts are per proposal.

## 8. What the pipeline's default grid retry does with these states

Measured on master fc251bad2 (after #1480, the default `AutomaticSteps = GridBeforeFallback | GridAfterRoundingNotClean`, and #1481),
with `search --pipeline` (new): for every case whose repair leaves a degenerate triangle (group "degenerate", 35 + 54 hits; the
one tiny case that also has a resolvable removal is in this group) or only a resolvable removed component (group "removed", 542 + 521 cases),
`SolidBooleanPipeline` on the same inputs and operation with `AutomaticSteps = None` and with the default. Seed 2 (5000 cases),
seed 3 `--tiny` (4000 cases); the minimal reproducer is added as a third column. The retry cells were 2^-40 to 2^-27 (9e-13 at coordinates
up to 1, 7.5e-9 at a shift of 1e4); the size guard (cell above 1/64 of an input's size) never fired and no retry result was empty.

| group | seed | cases | `None`: RoundingNotClean | default: success via Grid, clean | default: success via Grid, only contacts | default: size guard | default: fails again on the grid (RoundingNotClean) |
|---|---|---:|---:|---:|---:|---:|---:|
| degenerate | 2 | 35 | 35 | 9 | 7 | 0 | 19 |
| degenerate | 3 tiny | 54 | 54 | 16 | 9 | 0 | 29 |
| degenerate | minimal | 1 | 1 | 0 | 0 | 0 | 1 |
| **degenerate, total** | | **90** | **90** | **25 (28 %)** | **16 (18 %)** | **0** | **49 (54 %)** |
| removed | 2 | 542 | 542 | 3 | 1 | 0 | 538 |
| removed | 3 tiny | 521 | 521 | 4 | 0 | 0 | 517 |
| **removed, total** | | **1063** | **1063** | **7 (0.7 %)** | **1** | **0** | **1055 (99 %)** |

**Correction (section 9): the volume differences in this paragraph and the next are an artifact of the measure, not a property of the results.** `Volume()` of the harness sums the triple products about the origin; at a shift of 1e4 that sum loses several digits of a volume of 1e-3. Measured about the box centre, all 41 successes agree with an independent estimate to 2.1e-4. Largest relative volume difference of a default success against the non-strict boolean of the unsnapped inputs (about the origin): degenerate group 0.177
(seed 2; seed 3: 0.029), removed group 0.433 (seed 2, the only-contacts case; seed 3: 3.4e-7). Of the 41 successes of the degenerate group, 26 differ by more than 0.1 %, 15 by more than 1 %, 6 of them by more than 1 % of the first input's whole volume (largest 7.5 %, a dome plate of thickness 0.002 at a shift of 1e4); the
others by 1e-10 to 1e-3. All failures are `RoundingNotClean` again on the grid; with `None` every case ends `RoundingNotClean`, as expected, and no run
ended in another status.

Reading: for the left-over-degenerate state the default retry gives a result in 41 of 90 cases (46 %), 25 of them clean, but it is not a cure: a
little over half still end `RoundingNotClean` (the snap moves the corners by up to a cell but the wedge of section 3 is still there), and 26 of the 41
successes differ by more than 0.1 % from the non-strict result (up to 18 % of the result's volume, because the results of these near-coincident plates are slivers of
a volume about 1e-3 of the input and the snap moves their faces by a cell), so a caller sees a state that is half cured and not always in an accurate way
(check `Report.Route` for the Grid step and `Report.Clean`). For the other class (removed resolvable) the retry is almost no help (8 of 1063): the
snapped run ends in the same refusal (the cause of that class was not examined here). The gap of section 6 therefore
matters in practice for the pipeline too: about 54 % of the degenerate states and 99 % of the removed states stay refused by default. The reference volume
is the non-strict boolean's result, which is itself a rounded result of an ill-conditioned input; the differences show the order of magnitude, not an error
against the exact solid. Not measured: other families than these plates; the cells of the retry were not varied.

## 9. Are the retry's successes right?

**Yes. The volume differences of section 8 come from the measure, not from the retry, the repair or the reference.** Question (2026-11-24): the retry
returned `Success` where the volume differed from the non-strict boolean by up to 7.5 % of the first input's volume, which a snap by 1e-12 cannot do.
Settled with `search --pipeline --verify` (new; the same seeds and cases as section 8: seed 2 with 5000 cases, seed 3 `--tiny` with 4000), on master fc251bad2.

### Method

Per case the volumes are measured **about the centre of the box of both inputs** (`VolumeAbout`: the triple products of the vertices minus the centre, sorted, summed).
`V_exact` is `ExactMeshBoolean` with `SafeRounding = false` on the unsnapped inputs; the first run's `Report.RoundingVolumeBefore`
(pipeline with `AutomaticSteps = None`; a failed run keeps it) agrees with it in the 6 digits printed, in all 97 failed-or-successful degenerate and removed cases. `V_nonstrict` is the default `ExactMeshBoolean` (the reference of section 8).
`V_snap_exact` is `RoundingVolumeBefore` of the retry run (and, as a check, `ExactMeshBoolean` with `SafeRounding = false` on the inputs snapped by the pipeline's own `Snapped`: the same).
`V_retry` is the volume of `pipeline.Result`. `V_mc` does not use a boolean: the winding numbers of the INPUTS along vertical lines. Per jittered column (6 replicas of 250 x 250 columns over the
box) the crossings of the line with the triangles of each input give the winding number exactly (+1 entering, -1 leaving), the expected solid is the set where `w(A) > 0 and w(B) <= 0`
(Difference), and its length on the line is summed with the area of a column. The standard error is that of the 6 replicas (1e-5 to 1e-4 of the volume; 1e-3 at most in the control group). The column method is checked against `DMeshAABBTree3.WindingNumber`
(1500 random points between the crossings per case: 0 mismatches in all cases). Because a line is integrated exactly, a sliver costs nothing. The same columns give, per result, the volume where its winding number is
positive, negative, and the symmetric difference with the expectation (the sampled membership error, as a volume).

### The 6 cases (the successes of section 8 that differ by more than 1 % of the first input's volume)

All six have shift 1e4. Volumes about the centre, 6 digits. "section 8" is the relative difference of the origin-based `Volume()` of the retry's result against the non-strict one.

| case (seed, #, `--case`) | `V_in0` | `V_exact` | `V_nonstrict` | `V_snap_exact` | `V_retry` | `V_mc` (SE) | step that differs | section 8 | the retry's result |
|---|---:|---:|---:|---:|---:|---:|---|---:|---|
| 2, 350 `dome,6,3,0.02,1.77e-9,0.7,1e4,Drev` | 0.02 | 0.00138949 | 0.00138949 | 0.00138949 | 0.00138949 | 0.00138942 (6e-8) | none | 0.144 | 34 components, `OnlyContacts` |
| 2, 4821 `dome,3,3,0.002,3.86e-8,0.3,1e4,Drev` | 0.002 | 0.00197463 | 0.00197463 | 0.00197463 | 0.00197463 | 0.00197463 (1e-8) | none | 0.0756 | 1 component, clean |
| 3, 2160 `wave,2,2,0.002,2.44e-9,0.3,1e4,D` | 0.002 | 0.00155248 | 0.00155248 | 0.00155248 | 0.00155248 | 0.00155248 (4e-8) | none | 0.0247 | 4 components, `OnlyContacts` |
| 3, 2466 `wave,3,3,0.002,1.29e-9,-1.1,1e4,Drev` | 0.002 | 0.00130843 | 0.00130843 | 0.00130843 | 0.00130843 | 0.00130847 (3e-8) | none | 0.029 | 5 components, `OnlyContacts` |
| 3, 2897 `wave,2,2,0.002,1.14e-7,0.3,1e4,Drev` | 0.002 | 0.00155248 | 0.00155248 | 0.00155248 | 0.00155248 | 0.00155251 (4e-8) | none | 0.0172 | 2 components, clean |
| 3, 3717 `dome,3,3,0.002,9.98e-9,0.3,1e4,Drev` | 0.002 | 0.00197463 | 0.00197463 | 0.00197463 | 0.00197463 | 0.00197463 (4e-8) | none | 0.0274 | 1 component, clean |

What the results are: the whole solid, not a sliver (the result is 7 % to 99 % of the first input's volume; the "about 1e-3 of the input" of section 8 was wrong for them too). The winding number of the result is never below 0
(volume with winding below 0: 0 in all six), and no part is missing or extra: the symmetric difference with the expectation is 1.3e-6 to 2.0e-6 of `V_mc` (about 2.5e-9 of 1.4e-3), below the area times the cell (the snap's move of the faces by up to 7.45e-9, area 2).
In the retry's rounding (a replica: `ExactMeshBoolean` with `StrictRounding` on the snapped inputs, which gives the pipeline's result volume) the volume before and after the repair is equal in 6 digits,
`MaxDrift` 0 to 3.8e-6, 0 to 59 collapses, at most 1 flip, no resolvable removed component. `NotCleanReason` is "self-intersections" with `OnlyContacts` in three of them (parts that touch), "" in three.
The Grid step's `Change` text: cell 2^-27 (7.45e-9), 68 to 298 vertices moved, the largest relative change of an input's volume -9e-8 to -5e-7. A caller who reads it sees a snap of 1e-7 of a size, which is what happened.

### Which step makes the difference

None. In the six cases `V_exact`, `V_nonstrict`, `V_snap_exact` and `V_retry` agree in the 6 digits printed, and `V_mc` agrees to its standard error (over all 41 successes the largest
`|V - V_mc| / SE` is 3.4). The section 8 reference (the non-strict boolean) is right too. What differed is the measure: `Volume()` in `Program.cs` sums `p . (q x r)` about the **origin**. With coordinates of 1e4 the
cross product of two vectors of 1e4 has a rounding error of 1e-8 per component, times `|p|` = 1e4: 1e-4 per term, against 6 V = 1e-2 for the sum. The same two meshes give, about the origin, 0.00187184 (retry) and 0.00202483 (non-strict), and
0.00197463 for both about their centre (case 4821). The artifact is where it should be: of the 41 successes of the degenerate group, the 26 with a difference above 0.1 % and the 15 above 1 % are all among the 28 at shift 1e4;
the 8 at shift 0 and the 5 at shift 100 have none (largest 1e-6 and 5e-8).

### Totals (all of the successes, about the centre)

| set | cases | largest `|V_retry - V_mc| / V_mc` | largest `|V_nonstrict - V_mc| / V_mc` | largest `|V_exact - V_mc| / V_mc` | `|V - V_mc| / SE` at most |
|---|---:|---:|---:|---:|---:|
| degenerate group, default success via Grid | 41 | 2.1e-4 | 2.1e-4 | 2.1e-4 | 3.4 |
| removed group, default success via Grid | 8 | 1.3e-4 | 1.3e-4 | 1.3e-4 | 3.0 |
| degenerate group, default fails again (no result) | 48 | no result | 9.7e-5 | 9.7e-5 | 4.4 |
| control: clean without a retry, same searches | 40 | 1.7e-3 | 1.7e-3 | 1.7e-3 | 3.4 |

The largest relative errors are the standard error of the estimate (the control group's results are smaller, hence its larger SE); no case is above 4.4 standard errors. The retry's result differs from `V_exact` by at most 1.2e-4 of its volume (the rounding repair's own move in the
retry); the snap alone moves the volume by at most 2.3e-6 of it (`V_snap_exact` against `V_exact`).

### Scope: the rounding repair, and other families

- **Without the retry** the same holds: `V_nonstrict` and `V_exact` are within 2.1e-4 (the successes) and 9.7e-5 (the 48 cases where the retry fails again, so they stay refused) of `V_mc`: the non-strict boolean of these inputs is right too. The repair does not move a volume visibly in these cases.
- **Other families** (new mode `families`): the generated degenerate families (`Cluster`, `FoldedCluster`, `Collinear`, `Sliver`, three frames), and sphere and box pairs that nearly coincide (a copy turned by 1e-9 to 1e-6, another tessellation, `Difference` and `Intersection`, at the origin and at 1e4),
  1 554 cases. 156 end `RoundingNotClean` without the retry; the default retry succeeds in 120 (all `Cluster` or `FoldedCluster`, no sphere or box pair) and fails again in 36. Of the 120 successes none is wrong (largest error 6.7e-5, largest `dV / |Before|` of the retry run 1.2e-8).
  The columns take the expectation as the region of winding number above 0, which is the union with nothing.

### The two rules, by hand

There is no wrong result among the successes, so no rule can refuse one here (0 of 0 refused). What can be said is the false alarms and the margin.

| rule | measure | the 49 successes (41 + 8) | control (40 clean runs) | other families (120) |
|---|---|---|---|---|
| (a) `RoundingVolume`: `dV = abs(After - Before)` of the result's run, fails when `dV > 1e-3 abs(Before)` (and `dV > 1e-6` of the smallest closed input) | `dV / abs(Before)` | 0 alarms; median 7.7e-9, largest 1.2e-4 | 0 alarms; largest 5.2e-5 | 0 alarms; largest 1.2e-8 |
| (b) consistency guard: `abs(V_retry - V_first) / (A (cell + drift))`, A the area of the result, `V_first` the first run's `RoundingVolumeBefore`, drift the retry's `MaxDrift` | ratio | median 1.8e-4, largest 0.084 | | |
| (b') the same with the allowed bound (`RoundingMaxDisplacement` = 1e-5 of the diagonal) in place of the drift | ratio | median 1.3e-5, largest 7.8e-3 | | |
| (b'') the same with the cell alone: `abs(V_retry - V_first) / (A cell)` | ratio | largest 575; above 1 in 17 of 49, above 10 in 9, above 100 in 5 | | |

(a) never fires; its margin to the 1e-3 is a factor 8 on the largest of the successes. (b) and (b') stay below 0.1: a factor of 1 on them would never raise a false alarm, with a margin of 12 (b) or 128 (b'). (b'') is not usable: the cell
(7.5e-9 at 1e4, 9e-13 at 1) is far below the drift of the repair (up to 1.5e-5), and 17 of the 49 correct results would be refused. The drift is not in the `Report` (the pipeline would have to take it from the boolean's `Rounding`).
What neither rule can say is whether it would catch a really wrong retry: none was found.

### Conclusion

**Not a defect of the default retry, of the rounding repair or of the reference.** The retry's results are the right solids (the exact result of the snapped inputs, which is within 2.3e-6 of the volume of the exact result of the given ones; with the repair's own move within 1.2e-4),
the non-strict boolean and the exact result of these inputs are right as well, and the large differences of section 8 are the harness's volume about the origin at a shift of 1e4. Severity: none for the library. Section 8's reading
("not always in an accurate way", "up to 18 % of the result's volume") is withdrawn (corrected there). Recommendation: **no fix, no guard now.** (b) would never fire on these inputs and has nothing to catch; if a guard against an unknown failure is wanted later,
(b) with the drift, or `RoundingVolume` (a), has a margin of 8 or more on everything measured here, but it needs a wrong result to be tuned against. The harness now measures about the centre.

### Smallest reproducer of the observation

Procedural, no mesh files (case 4821 of seed 2: two dome plates of thickness 0.002 on 3 and 6 grid cells, the second turned by 3.9e-8, both at (1e4, 5e3, -2.5e3)):

```
dotnet run --project benchmarks/BooleanInputOrder -c Release -- search --count 1 --verify --case dome,3,3,0.002,3.8598557935951046E-08,0.3,10000,Drev
```

It prints `V_exact`, `V_nonstrict`, `V_snap_exact` and `V_retry` as 0.00197463 each, `V_mc` as 0.00197464 +- 1.8e-8, and a line `VERORIGIN`: about the origin 0.00187184 (retry) against 0.00202483 (non-strict), 7.6 % apart; about the centre they are equal.
The effect of the measure alone: the sum of `p . (q x r) / 6` over the triangles of a closed mesh at an offset of 1e4 (a sphere of radius 0.5 with 40 rings at (1e4, 5e3, -2.5e3), double arithmetic: 0.5220729 about the origin against
0.5222544 about its centre, 3.5e-4 apart; the error is about 1e-4 of absolute size per mesh, so a solid of volume 2e-3 loses several percent). The library's own volumes (`MeshRoundingRepair.VolumeBefore/After`, hence `Report.RoundingVolumeBefore/After`) are computed about the centre of the mesh's box and are not affected.

### How to repeat and what was not verified

`search --count 5000 --seed 2 --verify --controls 20` and `search --count 4000 --seed 3 --tiny --verify --controls 20` (a `VER` line per case; the environment variable `G3_VERIFY_DETAIL=1` adds the components, the retry's rounding replica and the columns); `families`.
Not verified: the estimate's standard error is 1e-5 to 1e-4 of the volume (1e-3 at most), so a wrong volume below about 5e-4 of itself would not be seen (the claim is "within 2e-4 to 4 SE", not "exact"); the replica of the retry's rounding is `ExactMeshBoolean` on the pipeline's snapped
inputs with the pipeline's strict settings, not the pipeline's own object (its volume equals the pipeline's result in the six cases); the section 8 totals for the removed group were re-measured only for its 8 successes; a case with a wrong result, if one exists, is not in these samples
(9 000 cases, 49 successes of the plate searches, 120 of the other families); nothing for coordinates beyond 1e4, nor for other operations than `Difference` here (`Intersection` only in the families run, `Union` with nothing).

## 10. Attempt at a joint move, 2026-11-24

**Answer: a joint move of two corners is possible and sound, and it repairs about half of the states (the minimal reproducer of section 2 and the left-overs of the two searches of section 10.3); the other half has no such move, for reasons that show in the enumeration.** It is built as the last resort of the
repair (`search_pairs`, `JointSearch`, `JointMoves`; design: `docs/design/SAFE_ROUNDING.md` section 9.1). A result that has no degenerate triangle without it is unchanged bit for bit
(it runs only for what is left after everything else, the removal of tiny components included).

### 10.1 The enumeration (outside the library)

`BooleanInputOrder joint --case <spec>` (new mode, `benchmarks/BooleanInputOrder/Joint.cs`): on the state the repair leaves, for each degenerate triangle, the free corners (not fixed, no boundary vertex, no bowtie)
in pairs; each vertex over room / 2^j for j = 4 to 0 (the room: `room_at`, 1.4e-5 here: the bound minus what is used) along the 26 directions, so 130 positions per vertex and 16 900 per pair. A pair counts
as accepted if the rule of `improves` holds for the two stars together (counts recomputed exactly with the library's own `is_bad` and `intersects`: fewer degenerate triangles, no more intersecting pairs,
no triangle that turned over: the enumeration's own stricter test, not the rule of the built stage, section 10.6) and, because each vertex moves by at most its own room, the drift is within the bound by construction (section 10.2). The best pair of the
minimal case was checked from scratch on the whole mesh: 0 degenerate triangles, 0 intersecting pairs. A single-corner search through the same evaluator accepts nothing (it must not: it is the state the repair leaves).

| case (`--case`) | bad triangles | free corners | pairs accepted of 16 900 (cheap test: fewer bad triangles) | best pair (step / room, larger of the two) | with the joint stage |
|---|---:|---:|---|---|---|
| `wave,1,2,0.2,2e-9,-1.1,0,D` (minimal) | 1 | 2 | 310 (11 456) | 0.25 | clean |
| `bowl,3,3,0.2,3.795e-8,0.7,100,Drev` | 1 | 2 | 267 (11 454) | 0.25 | clean |
| `bowl,3,3,0.2,7.157e-9,0.3,0,Drev` | 3 | 2 each | 152, 282, 141 (11 467 to 11 472) | 0.25 | clean |
| `bowl,4,2,0.2,1.514e-9,0.3,0,Drev` | 2 | 2 each | 223, 160 | 0.25 | clean |
| `bowl,4,2,0.2,2.700e-9,1.9,0,Drev` | 2 | 2 each | 160, 220 | 0.25 | clean |
| `dome,3,3,0.002,6.015e-9,0.3,10000,Drev` | 1 | 2 | 49 | 0.25 | clean |
| `wave,3,3,0.2,1.339e-9,-1.1,0,D` | 1 | 2 | 222 | 0.25 | clean |
| `wave,3,3,0.2,1.421e-8,0.3,10000,Drev` (no fixed corner) | 1 | 3 (3 pairs) | 3 722 (first pair) | 0.25 | clean |
| `dome,6,2,0.002,2.537e-9,0.3,100,Drev` | 1 | 2 | **0** (11 472) | none | left |
| `dome,6,2,0.2,1.871e-8,0.3,10000,Drev` | 1 | 2 | **0** (11 475) | none | left |
| `dome,6,2,0.2,2.697e-8,0.3,0,Drev` | 1 | 2 | **0** (11 452) | none | left |
| `dome,6,3,0.02,1.772e-9,0.7,10000,Drev` | 1 | 2 | **0** (11 472) | none | left |
| `dome,6,2,0.02,1.496e-9,0.3,100,Drev` | 1 | 2 | **0** | none | left |
| `wave,3,3,0.002,1.161e-9,-1.1,0,Drev` | 1 | 1 (two fixed corners) | **0** with each of 5 neighbour partners (0 fewer bad) | none | left |
| `wave,3,3,0.002,1.412e-9,-1.1,0,Drev` | 1 | 1 (two fixed corners) | **0** with each of 10 neighbour partners (0 fewer bad) | none | left |

The pairs that work move the two free corners by 3.5e-6 and 1.8e-6 (a quarter and an eighth of the room): the product has to reach 4e-12 for the area (section 4: 0.5 d1 d2 = 2e-12),
so sizes below a sixteenth of the room never remove the triangle, and the pair is the same in every case that has a result (a corner of a plate and its turned copy, one input vertex fixed).
The rows are the minimal reproducer and hits of `search --count 1500 --seed 2` as they were before #1528 (the state of some of them changed since: section 10.6); the counts are of the enumeration over 5 sizes (independent for the two vertices), the built search uses 8 sizes at the same level for both.

Why the other half has none: (a) in the four `dome,6` cases every candidate that lifts the triangle (11 450 of 16 900 do: the area is the only cheap test) makes an intersecting pair; the corners lie in a fan of edges of 1e-7 and the faces
of the double layer are 3e-10 apart on both sides, so a move of 1e-6 either crosses the fan's own link or the other layer. (b) With two fixed corners the apex alone can change the area and
a second vertex elsewhere does nothing for the triangle: no neighbour partner lowers the degenerate count. Both are real limits of a local move within the bound (the wedge of section 3 is not a local defect).

### 10.2 What was built, and the five conditions

- *Candidates (finite and deterministic):* the two free corners of a degenerate triangle that no other edit removes, in the order of their coordinates (x, y, z; not their ids), each by its room over 2^j,
  the same j for both, j = 7 up to 0 (the smaller size first), along the 26 directions of the position search (d1 outer, d2 inner); no random numbers, no thread dependence (serial).
  A proposal goes to `improves` only if it leaves fewer degenerate triangles at the two stars (a probe of its own, outside the budget). At most 26 * 26 * 8 = 5 408 probes per pair, 3 pairs per triangle; the proposals that reach `improves`
  are evaluations, limited by the stage's own budget (section 10.6, finding 3).
- *(a), (b):* `improves` with two moved vertices (`movedV2`): the triangles of both stars are removed and added again, the counts of the two stars together, the same acceptance as every edit (fewer defects in all, none more, the orientation rule of every edit (not "no triangle turned over": section 10.6, finding 2), within the
  bound), `SharedPositionsTouch` and the canonical ids for both. *(c):* `proposed_drift` evaluates the triangles and the ghosts at both vertices at their new positions; each vertex moves by at most its own `room_at`, which
  already counts all of its triangles and ghosts, so the bound holds; `MaxDrift <= MaxLength` is asserted in the tests, with the check mode (every bound from the records) on scripted pairs.
- *(d):* locks, fixed vertices (the free corners only), boundary vertices and bowties are as in the single search; no vertex disappears (no topology change); a result that was clean is unchanged.
- *(e) termination:* every accepted pair lowers the number of defects by at least one (`improves`), no edit raises it; the stage ends at the first round without a move.
- *Last resort:* it runs after the position search, the passes and `remove_tiny_components`, so a state that any earlier edit repairs, or a component that was removed, is as before.

### 10.3 Measured

After #1528 (neutral contractions and the stage limit of the imprint; master of 2026-11-25), stage off against on (`search [--nojoint]`, the same sample):

| search | clean | degenerate only | `degenerate+removed-resolvable` | `removed-resolvable` | other |
|---|---:|---:|---:|---:|---:|
| `--count 1500 --seed 2`, off | 1312 | 13 | 0 | 151 | 24 |
| `--count 1500 --seed 2`, on | 1319 | 6 | 0 | 151 | 24 |
| `--count 4000 --seed 3 --tiny`, off | 3372 | 62 | 1 | 519 | 46 |
| `--count 4000 --seed 3 --tiny`, on | 3411 | 23 | 0 | 520 | 46 |

No hit is new (the hits with the stage on are a subset of those with it off); the case that was `degenerate+removed-resolvable` now ends `removed-resolvable`; the same state in 5 other input orders for every hit (6 of 6, 23 of 23). The remaining hits
are the `dome,6` fans and the plates with two fixed corners of section 10.1 (about half of the states: 7 of 13, 40 of 63). In these states the real runs agree with the enumeration (every state with an accepted pair for each of its bad triangles is
repaired; no other). The minimal reproducer: 3 proposals, 1 joint move, clean. Plate results with 2 to 3 joint moves (search cases 763 and 152 of seed 2, 489 of seed 3) are in `MeshRoundingRepairTestsJointMove`.
(Before #1528 the same two searches gave degenerate 14 -> 7 and 53 -> 19; the enumeration of 10.1 was run then.)

### 10.4 Tests, mutants, moved pins

`MeshRoundingRepairTestsJointMove` (32 tests): the reproducer without the joint search (1 degenerate triangle, the old state), with it (clean up to the one contact the result has, exactly two vertices differ from the old result,
each within the bound, the same level j for both, 3 proposals), check mode on it and on three search cases with 2 to 3 joint moves (the review's finding 1), 2^k scales bit for bit, reuse, serial equals parallel, a result that is clean is unchanged, the cost
(the stage's own budget, no effort limit, the limits of the repair; section 10.6), failed pairs not searched again, a component that is inside out skipped, proposals onto one position or another vertex refused, the displacement of the corners of a triangle, and scripted `MovePair` edits
(bound, refusal, drift counted from the start). Two cases of `MeshRoundingRepairTestsDriftReference` (a ghost at the second vertex of the pair, the second vertex's triangles). The fixtures use the correctly rounded `CoreMath.Sin` / `Cos`, not the platform's.
Hand mutants (the tests fail): the second moved vertex ignored in `pos` (11 tests), in `ghost_bound` (3), the triangle of both stars not deduplicated (8), the second vertex's restore in `improves` (8), the size of the second vertex not doubled (8), `<=` in the
cheap test (1), the stage switched off (8), the pair order by coordinates reversed (1); of the review and the fixes: `mark_dirty` for the first star only (all 4 cases of the new check-mode test: "near found 22 triangles, a scan 23"), the failed pairs cleared every round, no budget,
no pair test guard, no cap at the repair's limit, no skip of an inside-out component, the corners' own displacement computed as the larger of the two moves in `own_displacement`.
**Survivors** (the tests do not see them): the three rules of `SharedPositionsTouch` for a joint move (a vertex onto a position of another, onto the position the other moves from, both onto one position: the pairs the search proposes are the two corners of a triangle, so a vertex within the room of one of them is its neighbour,
and moving onto it makes the triangles at their edge degenerate, which the counts refuse first; `try_move_pair` is the guard of a pair whose vertices are not neighbours, and no caller proposes one); the failed pairs not dropped after a move (`forget_failed_pairs`: the same classes and hits in both
searches of 10.3); the larger of the two moves as the displacement of a triangle in `improves` (the same in both searches); `near()` not clearing `movedV2` (nearly equivalent: only the rebuild path with more than 256 pending boxes).
**Pins that moved by the stage (after the merge of #1528; 1 test of 3 885 in the rounding, imprint, boolean and mutation-config classes changed its half that runs the stage, because a state that was left degenerate is now repaired):** `MeshRoundingRepairIncrementalTests.AtTheLimit_StrictRounding_SaysWhatTheSmallestRejectedEditIs`:
the cluster `Cluster 36 3 8` that stayed unclean without the limit is now repaired (the test runs that half with the joint search off). In `ExactMeshImprintSliverStageTests` the limit of #1489 (the box with `NeutralContractions` off, one sliver whose contraction breaks the link condition) is repaired by the joint move, so it is pinned with the joint stage off
(`AssertOneSliverLeftByTheLinkCondition`), and the new test `LinkConditionLimit_WithTheJointMove_TheSliverIsRepaired_NothingElseMoves` pins the repair (1 joint move, two vertices, the target's vertices and the carried curve unchanged); the halves *without the cleanup stage* (`WithoutTheStage_SliversAreLeft...`, `TheStage_Searches...`) run with the joint stage off.
**The composition with the imprint's cleanup stage (#1528):** the halves *with the stage* run with the **default** (joint stage on) and assert `JointMoves` 0: the cleanup stage makes those results clean before the joint stage, which runs last, so no imprint result of #1528 changed. The pin
`SafeRoundingLastComponentTests...(sliver, 45)` of the first version of this change is gone with master (#1410, #1528: "coplanar faces, 46" is the family turned over now). No hash moved.

### 10.5 Not verified

The `families` mode was not run. The cohort acceptance run (the job of #755 on all 5,413 models of the Thingi10K target class, 16,239 operations, base master ca9b55291 against this branch, 2026-11-25): no operation newly unclean; 1 unclean operation becomes clean (Thingi10K 86593 intersection: 2 degenerate triangles left on master, 0 after one joint move); the 16,036 operations that are rounding clean on master keep their result hash; no operation with more defects; `MaxDrift` never above `MaxLength`, deciles unchanged; the joint stage ran in that one operation only; `EvaluationLimitReached` false everywhere in both builds; time sums +1.2 % (operations) and +3.0 % (rounding), noisy. Observed by the owner on private inputs: no outcome got worse.
The time on large meshes was not measured beyond the table of section 10.6; the remaining half (the dome fans, two fixed corners) needs another edit (section 6, options 2 and 3) and is not addressed.

### 10.6 Review of the joint move (2026-11-24) and the fixes

An independent review judged the change sound to merge after fixes. Per finding:

1. *Test gap, `mark_dirty` for the second star.* A mutant that marks the triangles of the first vertex's star only survived all 32 tests; check mode threw only on two inputs with two joint moves. The check-mode test now runs four inputs with 2 to 3 joint moves (search cases of
   both seeds, one in the UTM frame; the review's own two inputs no longer have two moves since #1528 changed the states); the mutant fails all 4.
2. *"No triangle turned over" is not the rule as built.* The rule is that of every edit (an exemption for slivers and for triangles not higher than the displacement), with the displacement **per triangle**: that of its own moved corners, not the larger of the two moves. That is the exact analogue of the
   single-corner rule (a triangle is exempt only for a move that one of its corners made), and it changed no result (the same hits in both searches of 10.3). It does not stop triangles from turning over: in the repaired results of 5 cases 2 to 7 triangles of 1.5 to 12 600 times the degenerate area (and a few of area below it) turn over,
   all at a corner that moved by 1e-6 or more on edges of 1e-7 (tiny folds); the exact intersection checks, not the orientation, make the result clean. The docs (SAFE_ROUNDING.md 9.1) say so.
3. *Cost.* (a) The failed pairs are kept for the whole stage and dropped only where a move changed a star of one of their vertices. (b) The stage has its own budget of 1 024 evaluations per degenerate triangle at its start (a pair that succeeded took 301 at most in 105 repairs; a failing pair
   1 872 here); it ends at the repair's own limits if they are nearer (the evaluation limit, 15/16 of the pair test budget) **without setting `EvaluationLimitReached`**. So a result that was not at the limit is not reported as out of effort; the stage can end at the repair's limit, and it does not run where the limit was reached before. The probes
   of the cheap test stay outside the budget (at most 5 408 per pair, a pair once). (c) The "at most 1 872 evaluations per failing pair, 5 408 in the worst case" of the first version of 10.5 was the measured proposals of one failing pair and the number of probes, not a bound; the bound is the budget.
   Time and effort, median of 7 runs (15 for the plates), idle machine, stage off / before the fix / after the fix:

   | input | off | stage on, before | stage on, after | proposals that reached `improves`, before -> after | `EvaluationLimitReached` (off / before / after) |
   |---|---:|---:|---:|---:|---|
   | `Cluster` k30 count 8 seed 1, Union with empty, identity (2 degenerate triangles left) | 88 to 113 ms | 330 ms | 113 ms | 27 040 -> 2 048 | F / F / F |
   | `Cluster` k36 count 8 seed 1 (13 degenerate, 8 intersecting pairs left) | 583 to 600 ms | 1 048 ms | 770 ms | 33 189 -> 13 676 | F / **T** / F |
   | plate `dome,6,2,0.02,1.4959e-9,0.3,100,Drev` (1 unrepairable triangle) | 48 to 59 ms | 82 ms | 61 ms | 1 872 -> 1 024 | F / F / F |
   | plate `dome,6,2,0.2,1.8712e-8,0.3,10000,Drev` | 56 to 60 ms | 62 ms | 56 ms | 1 872 -> 1 024 | F / F / F |

   (The review measured 539 -> 846 ms, 1 393 -> 1 981 ms and 20 -> 86 ms, 30 -> 122 ms on a loaded machine; the proposals are the same.) What remains is the price of a failing search: at most 1 024 evaluations per left-over degenerate triangle, bounded
   and independent of the size of the mesh; it grows with the number of triangles that are left degenerate (k36: 13 of them, +190 ms).
4. *`(sliver, 45)`: a worse state reported better.* The stage moved vertices of a needle component that is inside out (volume -2.45e23 -> -2.82e30, within the bound) and only changed the first defect `NotCleanReason` names. The stage now skips a component that is closed and has a negative volume
   (a move there cannot make the result clean), and the test that pinned it is gone with master (#1410, #1528); a new test pins the skip on a plate result turned inside out (`ClosedInsideOutComponent_IsNotSearched...`).
5. *Docs.* "It counts as one evaluation ... so `MaxEvaluationsPerDefect` and `MaxPairTests` bound it" is replaced by the description of the budget (SAFE_ROUNDING.md 9.1, "Cost"); the counts are stated once (10.3); the cohort acceptance run is listed as owed (10.5).
6. *Tests.* The `now` runs of the imprint stage tests use the default (joint stage on) and assert `JointMoves` 0 (10.4). `NoJointSearchOnThisThread` stays (as `CheckOnThisThread`); it does not reach the parallel n-ary path, which the stage's tests do not cover either.
7. *Mutants and fixtures.* See 10.4: the shared-position rules cannot be reached through the search (they guard `try_move_pair` against a pair of vertices that are not neighbours, which no caller proposes); the fixtures of the new tests use `CoreMath.Sin` / `Cos`.

### 10.7 Review of PR #1573 and the fixes

1. *Stale defect lists:* a round that made moves and then reached the stage budget left before the lists were recomputed, so a result the stage had made clean was reported not clean. The lists are recomputed whenever a round made a move (test `StageEndedByItsBudgetAfterMoves_ReportsTheStateOfTheMesh`, which fails with the old order).
2. *Ghost bound at the second vertex:* the case that was meant to pin it listed the ghost at the first vertex too; the new case moves a far vertex and the ghost's vertex (the ghost sets the bound: 0.2 + 0.3, the triangles give 0.3; `Script_JointMove_TheGhostAtTheSecondVertexSetsTheBound`); the mutant that drops the line fails two tests.
3. `try_move_pair` refuses two vertices of different components (the bound of `improves` is that of one component); test `Script_MovePair_VerticesOfTwoComponents_Refused`.
4. The 1 872 is a measurement, not a bound (code comment and SAFE_ROUNDING.md).
5. The script test whose "both onto one position" is refused by the drift bound is renamed; the shared-position rule is tested without a script.


## 11. The three open states: the neck of a handle (2026-11-30)

Diagnosis on master cfdc5540, after the joint stage and its extension (#1573, #1659, #1679). **No library change**; the obstruction is
pinned by `MeshRoundingRepairTestsHandleNeck`. The owner chose to keep the topology (option C, 11.4): a documented limit.

### 11.1 What is left

- `tessellations --orders 1` (624 cases): 67 results are not clean, and **none leaves a degenerate triangle**. All 67 are removed
  components that their coordinates resolve (`removed N resolvable M`, the cause of #1216), a different issue.
- `plates --orders 1` (396 cases): 8 are not clean. 6 are removed and resolvable. 2 (`bowl n14 grid+2 D`, t 0.02 and 0.002) leave 2 and 5
  degenerate triangles; the pipeline's `Grid` retry makes both succeed (11.5).
- `search --count 1500 --seed 2`: none. `search --count 4000 --seed 3 --tiny`: **3**, exactly the three states the oracle left open
  (`ROUNDING_Z3_ORACLE_2026-11.md`, s3_10, s3_23, s3_27):

| case | triangles | left | pipeline (default) |
|---|---|---|---|
| `wave,2,2,0.2,1.8692150461303523E-09,0.3,0,D` | 32 + 96 | 1 degenerate | `Grid` 2^-40, clean |
| `wave,2,2,0.2,2.8027567423689835E-09,0.3,100,D` | 32 + 96 | 1 degenerate | `Grid` 2^-34, RoundingNotClean |
| `wave,2,2,0.02,8.780489247846238E-09,0.3,10000,D` | 32 + 96 | 1 degenerate | `Grid` 2^-27, success with contacts only (`NotCleanReason`: self-intersections) |

`SmallestRejectedDrift` is finite now (0.02 to 0.08: large edits of other defects), not the cause.

### 11.2 The configuration (the first case)

- The triangle (127*, 134, 133), `*` fixed, has edges 2.5e-10, 2.1e-9 and 2.2e-9 and area 2.3e-19; the degenerate area is 2.1e-12 and the bound 1.42e-5.
- Its corners belong to a **cluster of five vertices** (127, 131, 133, 134, 137) within 2.3e-9 of each other. Every edge out of the
  cluster is longer than 0.2, and the cluster is joined to the rest by long slivers (areas 1e-11 to 5e-10).
- The triangle's component is closed and of **genus 1** (V - E + F = 0, pinned by the test). The exact result's component is of genus 1 as well, by
  inference: every contraction of the repair passes the link condition and keeps the topology, and no component was removed here (not checked on the exact result itself).
- **The triangles at the cluster** (21) form a surface of genus 1 with one border: Euler characteristic -1, not a disk. Their border,
  the edges opposite the cluster, is one cycle through its 9 other vertices.
- So the cluster is the **neck of a handle about 1e-9 wide**. The edges 127-131, 131-134 and 134-127 form a 3-cycle that bounds no triangle.
- The other two cases are the same: a cluster of 5 vertices (diameter 2.4e-9; 2.3e-8 in the case with shift 100), one fixed corner, genus 1.

### 11.3 Why no edit removes it

- **Contractions.** No edge of the cluster passes the link condition. No sequence of contractions of single edges that pass it
  contracts any two vertices of the cluster (exhaustive over every order). No connected part of the cluster has a star that is a disk
  whose contraction leaves a disk (exhaustive over every part, the pinned test). The **whole cluster** contracted into its fixed
  vertex leaves a manifold fan without a degenerate triangle (smallest area 34 times the degenerate area), but it closes the handle:
  the component's genus changes from 1 to 0.
- **Moves.** The triangle needs its corners about 2e-6 apart in two directions. The walls of the neck around it are 1e-9 to 1e-10 apart,
  so every move that large crosses them: the position search, the joint stage (5 216 proposals, every round to its end) and the
  oracle's grid and ring-1 samples found none (sections 5 and 10 of this note, oracle section 7).
- **Flips and zips**, as in section 4: the diagonal exists, the fold rule, or no gain.

The triangle can only go with the handle. Keeping the handle needs the corners of the neck spread over far more than its width.

### 11.4 Prototype and options

A **cluster contraction** was built locally (not committed): all vertices of a cluster of short edges at a degenerate triangle go into
one of them (a fixed one, if any) in one edit. The triangles with one vertex of the cluster keep their reference, the others become ghosts,
and the ghosts at the vanished vertices move to the kept one. The edit is accepted by the unchanged `improves`: the drift bound, no defect more, the
orientation rule.
- With its disk check, it makes no move on these states, as 11.3 predicts.
- Without the check, all three become clean. StrictRounding succeeds, `NotCleanReason` is empty, the drift is 1.6e-8 to 3.3e-8 against a bound of 1.4e-5, and 256 triangles become 244 in the first case. The handle is closed.

The options sent to the owner:

| option | what | effect on the three |
|---|---|---|
| A | cluster contraction that may close a handle only where the cluster is narrower than 1e-3 of the bound (the threshold below which a tiny component is removed without making the result not clean, #1216); a closed handle above it would count as not clean, so the edit is not proposed there | 2 clean (shift 0 and 10000); shift 100 (2.3e-8) stays |
| B | the same without the threshold (any cluster within the drift bound) | 3 clean |
| C | no library change: a known limit, pinned by the test; the `Grid` retry | 1 clean, 1 with contacts only, 1 fails |

Every option runs only after the joint stage, so a result that is clean today is unchanged bit for bit.

**Owner decision (2026-11-30): option C.** The rounding keeps the topology; no library change. The limit and the `Grid` retry's outcome on the three cases are stated in [SAFE_ROUNDING.md](../design/SAFE_ROUNDING.md) 9.1.2, the prototype is dropped.

### 11.5 The other not-clean results

- **The removed and resolvable components** of `tessellations` and `plates` are the cause of #1216 (thin solids), not this one.
- **The two bowl cases** leave needles with an edge of 0 to 1e-16 and two of 0.013 to 0.04. The two ends of the short edge both border
  one edge (66-133 in t 0.02) from either side: the flat wedge of section 3. Its contraction would make a folded double face, which is also a
  change of topology. The pipeline's `Grid` retry succeeds on both.

### 11.6 How to repeat

```
dotnet run --project benchmarks/BooleanInputOrder -c Release -- tessellations --orders 1
dotnet run --project benchmarks/BooleanInputOrder -c Release -- search --count 4000 --seed 3 --tiny
dotnet run --project benchmarks/BooleanInputOrder -c Release -- search --case wave,2,2,0.2,1.8692150461303523E-09,0.3,0,D --pipeline
dotnet run --project benchmarks/BooleanInputOrder -c Release -- oracle dump --case wave,2,2,0.2,1.8692150461303523E-09,0.3,0,D --out state.json
dotnet test tests/geometry3Sharp.Tests -c Release --filter "FullyQualifiedName~MeshRoundingRepairTestsHandleNeck"
```
