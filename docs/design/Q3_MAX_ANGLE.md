# Q3: the maximum angle of `QualityMesh2`

Status: implemented (`QualityMesh2.MaxAngle`, [`comp_geom/QualityMesh2AnglePredicates.cs`](../../comp_geom/QualityMesh2AnglePredicates.cs)), opened by the owner on
2026-11-29 for the catalogue rows F-28, F-29, F-30/b, F-31/b and F-41/b. Arbitrary user predicates stay out of scope (D9, the size function).

Rechecked 2026-12-05 on current master: the 8-case by 4-angle `angles` matrix at `MaxAngle = 95°` completed all 32 runs without
the Steiner limit; its largest reported angle was 95.0°. The run took 1,777 ms and produced 130,041 triangles with the documented
best-effort algorithm. Raw output and the command are in
`benchmarks/Meshing2Benchmark/perf/angles-maxangle-recheck-2026-12-05-net10.txt`. The 90°/tight-min-angle limit in section 4.2 is
unchanged and remains a documented termination limit, not a correctness failure.

**Clean room.** No Triangle or Triangle.NET code or documentation was read, opened or used (Triangle.NET also offers a maximum-angle option; this design does not
come from it). Everything here follows the repository's own specification, existing code and the papers listed in [SOURCES.md](../SOURCES.md) (Ruppert 1995,
Shewchuk 2002, Üngör 2004, Edelsbrunner and Guoy 2002, Chew 1993).

## 1. The option and its contract

`public double? MaxAngle;` on `QualityMesh2`, null by default (no bound). Valid range (60, 180]; 60 or below, above 180 and NaN throw `ArgumentException`
(F-30/b). 180 is valid and vacuous (no triangle can exceed it; nothing changes, bit for bit). Every pair (MinAngle, MaxAngle) in [0, 60) x (60, 180] is feasible
(the equilateral triangle), so no valid pair is rejected.

* **Best effort.** The minimum-angle termination proofs (Ruppert, Shewchuk) do not cover splitting for the maximum angle: not F-28 (MinAngle 0, MaxAngle 100), not
  small input angles. Shewchuk's 26.45 degrees give a largest angle of at most 127.1 degrees as a corollary of the minimum-angle proof only. A run is bounded by
  `SteinerLimit` and the refinement work cap and always ends with a valid triangulation. Below 90 degrees (all angles acute) there is no guarantee at all.
* **`BadTriangles`** is, with MaxAngle set, the union of the triangles below `MinAngle` and those above `MaxAngle` (the nominal bound, section 2.3). Without
  MaxAngle it is what it was.
* Refinement runs when MaxAngle is set (F-28), also in `Refine` of an existing mesh (F-29). `ReduceSteiner` refuses a deletion that makes a triangle exceed the
  bound; `SmoothSteiner` refuses a move that makes a triangle exceed it. Not applied on the snap grid below its two-pixel floor, and not to triangles a locked
  edge forces.

## 2. The exact predicate

### 2.1 Algebra (no acos, no atan2)

At the corner A of a triangle ABC with u = B - A and v = C - A, write d = u.v, lu = |u|^2, lv = |v|^2. The angle alpha at A exceeds theta = MaxAngle iff
cos alpha < c = cos theta (cosine is strictly decreasing on (0, 180)), so:

| theta | alpha > theta iff |
|---|---|
| 90 | d < 0 |
| above 90 (c < 0) | d < 0 and d^2 > c^2 lu lv |
| below 90 (c > 0) | d <= 0 or d^2 < c^2 lu lv |

### 2.2 The threshold c^2

A dyadic rational num / 2^shift: exact for 90, 120, 135, 150 degrees (0, 1/4, 1/2, 3/4), otherwise the exact value of the double `c * c` with
`c = CoreMath.Cos(theta * (pi / 180))`, the library's correctly rounded cosine, identical on every runtime. The radians conversion and the cosine carry at most a
few units of 2^-53 relative error, and the square one more.

### 2.3 Two bounds

* **Refinement** splits against c^2 moved by 2^-45 towards more triangles being bad (down above 90 degrees, up below). A triangle refinement accepts therefore lies
  clear of the nominal bound by about 2^-45, which is far above the error of 2.2 (at most about 2^-49, from the conversions of pi/180 and the square), and the 90, 120, 135 and 150 degree bounds are exact and carry no margin.
* **Reporting** (`BadTriangles`) uses the nominal c^2. The oracle (independent code, `Oracle.cs`, `MaxAngleCheck`) judges with exact rationals and a band of 2^-30
  around the nominal value (none at 90, 120, 135, 150 where the value is exact): a triangle clearly above must be listed, a listed one must be below the minimum
  or possibly above the maximum.

### 2.4 Filter and error bounds (review class 5)

u = 2^-53. FMA is banned in the file (`G3E0003`), so every operation rounds once. Coordinates are at most 1e70 in magnitude (`CoordinateLimit`), so B - A cannot
overflow. eta = 2^-1074.

**Step 1, edge vectors.** fl(b_i - a_i) = (b_i - a_i)(1 + delta_i), |delta_i| <= u (exact when the operands are close, Sterbenz, or the difference is subnormal;
at UTM coordinates it is not exact, and that is the rounding counted here). Each vector is scaled by its own power of two (exact unless a component falls
subnormal: then an additive error of at most eta), so that its larger component lies in [1, 2): tu, tv with |tu_i - u_i| <= u |u_i| + eta, and |tu|^2, |tv|^2 in [1, 8).
Scaling a vector by a power of two does not change the angle.

**Step 2, the sign of d (filter 1).** With p_i = fl(tu_i tv_i) and d^ = fl(p_x + p_y): each product has three roundings (two for the vector components, one for the
multiplication), the sum one more, so with S = |tu_x tv_x| + |tu_y tv_y|

    | d^ - u.v | <= ((1 + u)^3 - 1) S + u (1 + u) S + 12 eta <= 4.03 u S + 12 eta.

The sign of d^ is taken as the sign of d when `|d^| > 16 u S^ + 2^-1000` (S^ the computed S, within 2u relative of S): a margin of 3.9 over the proved bound, the
absolute term covering the subnormal case. The bound is relative to S, **not** an absolute constant (an absolute 4.5e-16 would be wrong for S up to 8, where the
error reaches 1.8e-15). Otherwise: exact.

**Step 3, d^2 against c^2 lu lv (filter 2).** The computed lu^, lv^ in [1, 8] satisfy |lu^ - |tu|^2| <= 4.03 u lu^ + 12 eta (same argument, sums of two squares);
P^ = fl(lu^ lv^) in [1, 64] is within 9.08 u P^ of |tu|^2 |tv|^2; R^ = fl(c2^ P^) with c2^ the double of c^2 (one conversion rounding, one product rounding) is within
11.1 u P^ of c^2 |tu|^2 |tv|^2. L^ = fl(d^ d^): by Cauchy-Schwarz S <= |tu| |tv| (a loose bound, sqrt 2 times larger is used, which is safe) and |u.v| <= |tu| |tv|, so |L^ - (u.v)^2| <= (1 + 2 x 4.03 sqrt 2) u P^ + O(u^2 P^)
<= 12.5 u P^. Together

    | (L^ - R^) - ((u.v)^2 - c^2 lu lv) | <= 24 u P^.

The comparison is taken as decided when `|L^ - R^| > 128 u P^` (= 2^-46 P^): a margin of 5. Otherwise: exact. The margin of 2^-45 does not depend on this
threshold: both bounds end in the exact fallback, so refinement and reporting are exact decisions against their own c^2.

**Exact fallback.** `ExactPoint3.Decompose` of the six coordinates, a common exponent, `BigInteger` d, lu, lv, and the test of 2.1 as `(d d) << shift` against
`num lu lv`. A test (`Predicate_FilterAgreesWithTheExactFallback_NearTheBound`) compares filter and fallback at 1 ulp steps around 75, 90, 100, 120, 135, 150
degrees at scales 2^-500 .. 1e60 and offsets up to UTM.

## 3. The joint area floor on a locked edge (F-31/b)

A locked edge is never split, so a triangle on it cannot shrink below the least area the angle bounds allow. Without MaxAngle that is (L^2 / 4) tan(MinAngle). With
both bounds:

**Theorem.** Let ABC have the locked edge AB of length L, base angles alpha, beta and apex gamma = 180 - alpha - beta, with all angles in [tmin, tmax], tmin in
[0, 60) degrees, tmax in (60, 180]. Let a = max(tmin, 180 - 2 tmax). The least area is

* 0 if a = 0;
* (L^2 / 4) tan tmin if tmax >= 180 - 2 tmin;
* (L^2 / 2) sin a sin(tmax + a) / sin tmax otherwise.

**Proof.** By the law of sines the area is (L^2 / 2) / (cot alpha + cot beta), strictly increasing in both alpha and beta (cot is strictly decreasing on (0, 180)).
The feasible set F = {(alpha, beta): alpha, beta in [tmin, tmax], 180 - tmax <= alpha + beta <= 180 - tmin} is a nonempty convex polygon ((60, 60) lies in it).

*Case tmax >= 180 - 2 tmin.* (tmin, tmin) lies in F and every point has both angles at least tmin, so the area is at least that at (tmin, tmin), which is
(L^2 / 4) tan tmin.

*Case tmax < 180 - 2 tmin.* Then 2 tmin < 180 - tmax, so a point of F with alpha + beta > s = 180 - tmax can be moved to alpha + beta = s by decreasing alpha or beta
(not both are at tmin), which decreases the area while staying in F. The minimum is therefore on the segment alpha + beta = s, where sin(alpha + beta) = sin tmax is
constant and the area is (L^2 / (4 sin s)) (cos(2 alpha - s) - cos s), strictly decreasing in |2 alpha - s| < 180, so it is least at the ends of the segment. On it
alpha >= tmin and beta = s - alpha <= tmax, ie alpha >= 180 - 2 tmax, so alpha >= a; symmetrically beta >= a. If a = 0 the end is the limit alpha -> 0, area -> 0.
Otherwise [a, s - a] is nonempty (2a <= s, because 2 tmin < s and 2 (180 - 2 tmax) <= 180 - tmax iff tmax >= 60) and the minimum is at (a, s - a):
(L^2 / 2) sin a sin(s - a) / sin s = (L^2 / 2) sin a sin(tmax + a) / sin tmax. []

The mesher exempts a triangle on a locked edge from the area bound below this floor (the same exemption as before, now with the joint floor); the oracle
exempts below the floor with a relative 1e-9 more. The test `AreaFloor_IsTheMinimumOverTheFeasibleAngles` checks the theorem against a grid of 1800 x 1800 feasible
angle pairs for eight (tmin, tmax) pairs. Sanity: L = 16.03, tmin = 20: 23.38 without MaxAngle, 38.65 with MaxAngle 100.

## 4. What refinement does, and what it does not (yet)

Refinement runs in two phases (since 2026-12-01, section 4.2): first for MinAngle, MaxArea and the size function alone; then the free
Steiner vertices are relocated to lower their stars' largest angles, and from there a triangle above MaxAngle is bad as well
(`BadByMaxAngle`). A triangle bad only by its largest angle (not below MinAngle) is split at a point on the
Voronoi edges near it whose whole cavity meets both bounds (`MaxAngleCandidate`, since 2026-12-01, section 4.1); where there is none, and on
the snap grid, at its circumcentre, with the existing walk, encroachment (the subsegment is split first) and locked handling. A triangle that is also below MinAngle takes the existing choice (off-centre, candidates). Triangles bad only for the maximum angle wait in the FIFO
behind those below the minimum angle. Not built: a heap ordered by the largest angle; the longest-edge midpoint and the altitude foot were measured and are
worse (4.1). A bad triangle behind a locked edge is a genuine exemption (as for the minimum angle); the oracle excuses it.

**Baseline (2026-11-30, master 252d9b7c, `Meshing2Benchmark angles` with a MaxAngle override; 8 cases f-11/a, f-11/b, f-40, f-23,
f-34, p/random-64, p/comb-8, p/slit-16 at MinAngle 0, 20, 30 and 33°, SteinerLimit 200 000, every result valid).** Triangles against no
maximum angle, summed: 150° 1.00×, 120° 1.02× (worst run 1.6×), 110° 1.33× (2.8×), 100° 6.6× (16.8×: f-11/b at 33° 3183 → 53 411), with
the bound met in every run; 95° 275× with 15 of the 32 runs at the Steiner limit, 90° 521× with 29 of 32. Where the limit stops a run
the bound is missed (largest angle 114 to 151°, what the minimum angle alone gives). The catalogue rows: F-28 5 triangles, largest
90°; F-31/b 139, largest 179.8° on the locked-edge exemption; F-41/b 16 384, largest 90°. So the circumcentre split meets bounds down to
about 110° cheaply and 100° at a high count; at or below about 95° it does not finish in practice. An obtuse-repair pass (delete a free
obtuse vertex, else split at the altitude foot or the longest-edge midpoint; Abdelkader et al., CGF 36(5), 2017) was the planned spike;
section 4.1 is what it found.

### 4.1 The split point for the largest angle (2026-11-30 spike, 2026-12-01 build)

Same 8 cases × MinAngle 0, 20, 30, 33°, SteinerLimit 200 000; triangles summed against no maximum angle, "runs at the limit" of 32,
every finished result valid with the bound met (raw: `benchmarks/Meshing2Benchmark/perf/angles-maxangle-*-2026-12-01-net10.txt` and the
spike's scratch tables).

| split point of a triangle bad only by its largest angle | 100° | 95° (at the limit) | 90° (at the limit) |
|---|---|---|---|
| circumcentre (master) | 6.6× | 275× (15) | 521× (29) |
| altitude foot on the longest edge (spike) | 134× (7) | 520× (29) | 521× (29) |
| longest-edge midpoint (spike) | 522× (29) | (29) | (29) |
| circumcentre + relocation post-pass (spike) | 6.6× | 275× (15) | 521× (29) |
| relocation + two-stage refinement (spike) | 2.55× | 170× (9) | 522× (29) |
| **Voronoi-edge candidates (built)** | **2.03×** (worst 3.1×) | **7.6× (0)** (worst 22.7×) | 270× (15) |
| Voronoi + relocation + two-stage (spike) | 1.31× | 5.3× (0) | 271× (15) |
| **Voronoi + two phases with relocation between them (built, 4.2)** | **1.36×** (worst 2.6×) | **5.85× (0)** (worst 21.8×) | 252× (14) |

- **Points on an edge fail.** The foot or the midpoint of the longest edge also splits the neighbour across it; the two new triangles there
  meet at the new point at angles that sum to 180°, so one of them is obtuse unless the neighbour's apex projects exactly there, and the
  repair propagates.
- **The built rule** (H. Erten, A. Ungor, *Computing triangulations without small and large angles*, ISVD 2009, the idea of searching the
  Voronoi edges; paper only): the circumcentres of the triangles reached from t across unconstrained edges (at most 64, within twice t's
  circumradius) that lie inside t's circumcircle, then 7 evenly spaced points of each Voronoi edge between two of them inside it, in that
  fixed order; a candidate is fit when every new triangle of its cavity is positively oriented (exact), at least MinAngle (the test
  refinement uses, without the exemptions for small angles the input forces: stricter than refinement) and at most MaxAngle (the
  exact predicate), and it encroaches no subsegment; the farthest from its fan's vertices wins, ties to the earlier; none fit: the circumcentre.
  Only triangles bad by the largest angle alone: not below MinAngle and not too big (those keep their points, which the
  insertion-radius argument covers; gate review of #1999). Lists and mark arrays only, the distance tests in the
  triangle's frame scaled by a power of two: deterministic and 2^k scale-invariant down to 2^-1000. Not on the snap grid.
- **90°** finishes on every case at MinAngle 0 and 20° (17 of 32 runs, master 3; eg f-11/a at 20° 2140 triangles, f-40 120) and not at
  30 or 33° except p/comb-8 at 30°: the pair [30°, 90°] is too tight for one point per triangle. There it stays best effort: the run
  stops at the Steiner limit with `SteinerLimitReached`, as before, and takes about twice as long to get there (3.5 to 4.8 s per run
  at 200 000 vertices; the slowest run of all, f-11/a at MinAngle 30° and MaxAngle 90°, 4.4 s; master's slowest 2.3 s).
- **100° and 95°:** f-11/b at 33° 53 411 → 10 018 triangles at 100°; the 15 runs at 95° that reached the limit now finish (eg f-40 at
  33°: 244 triangles, f-23 at 30°: 358; with the two phases of 4.2 165 and 316, pinned in `QualityMesh2MaxAngleCandidateTests`). Mesher time per finished run 1 to 556 ms.
- **The off-centre factor of Ungor's journal version** (A. Ungor, *Off-centers*, CGTA 42(2), 2009; scaling the off-centre's distance by
  α1 in (0.95, 1)), probed 2026-11-30 for the minimum angle: 4 to 24 % fewer triangles on f-11 without coarsening at 0.95 to 0.99,
  noise of −22 % to +10 % with `CoarseningRounds`, no change on f-40; no default change (coordinator 2026-11-30).
- Relocation and two-stage refinement on top of the candidates: built (coordinator 2026-12-01), section 4.2.

### 4.2 Two phases with relocation between them (built 2026-12-01)

**Which part gives the gain.** Same 8 × 4 runs; the earlier note credited the spike's gain to the wrong part. Measured one at a time on
top of the Voronoi candidates:

| on top of the Voronoi candidates (#1999) | 100° | 95° (at the limit) | 90° (at the limit) |
|---|---|---|---|
| nothing (#1999) | 2.03× | 7.61× (0) | (15) |
| two phases alone, no relocation | 2.04× | 8.51× (0) | (15) |
| relocation alone, as a post-pass after refinement | 2.03× | 7.61× (0) | (15) |
| relocation between the phases, every star with an obtuse triangle moves | 1.29 to 1.33× | 4.84 to 4.88× (0) | (14) |
| **relocation between the phases, only stars with a triangle above MaxAngle (built)** | **1.36×** | **5.85× (0)** | **252× (14)** |

A post-pass moves vertices after the last split, so it cannot change the count; two phases alone only postpone the same splits. The gain
comes from moving the vertices of the finished first-phase mesh before any split for the maximum angle: most obtuse stars then fall
below the bound and the splits are few (after the relocation 4 corners above 100° remain on f-11/a at 20°, 7 on f-11/b at 33°, 16
above 95° on p/slit-16 at 33°). The built rule moves only stars with a triangle above MaxAngle: the wider rule (any obtuse triangle)
was 0.03 to 0.07× better at 100° and 1× at 95°, but it changed meshes whose largest angle is below the bound (MaxAngle 179 on an
area-refined square: other mesh than without MaxAngle), and a bound no triangle reaches must change nothing
(`NonBindingMaxAngle_AreaRefinement_Unchanged`).

**The algorithm.** When the queues of the first phase are empty: (1) relocation passes; (2) the exemptions of the first phase are
cleared (the moves changed triangles it may have given up); (3) every triangle is queued again, now judged by MaxAngle too (a moved vertex's star triangles lose a
first-phase exemption, the other exemptions stay: a bound no triangle reaches changes nothing, also on locked edges); the first
phase's rules (off-centres, candidates, encroachment, locked edges) apply unchanged. A pass visits the vertices from the first Steiner
vertex upwards in index order (deterministic; no hash iteration, no parallel loop). It moves only a free Steiner vertex: a Steiner point
whose star lies in the domain with no subsegment at it (`FreeSteiner`); input points and points on segments never move (pinned by
`OnlyFreeSteinerVerticesMove`). Of a star with a triangle above MaxAngle (the exact predicate), the candidates are the centroid of its
link, the area-weighted mean of its triangles' circumcentres (the ODT point; L. Chen, J. Xu, J. Comput. Math. 22, 2004; a triangle whose
circumcentre lies more than 4 times its own scale (a power of two) away, a very flat one, is left out of the mean) and the apex of
the equilateral triangle on each link edge, on the vertex's side; each at steps 1, 1/2 and 1/4 of the way. All are computed as
offsets in a frame scaled by 2^-ex around the vertex (ex: the largest exponent of the link's offsets; `ScaleB`, exact), so a 2^k scaled
input gives the 2^k scaled mesh bit for bit (tested down to 2^-1000 and up to 2^200, triangles compared). The candidate taken is the one
that raises the cosine of the star's largest angle most (strictly, by rounded cosines: a guide, the exact checks below decide
validity; ties to the earlier), among those the existing exact move check
accepts (`CanMoveSteiner`, as in the smoothing: every star triangle positively oriented (exact), the Delaunay property kept, no new
encroachment, the smallest angle not below min(old smallest, MinAngle), area and size bounds not newly exceeded). On the snap grid the
pass is skipped (a moved point would have to be rounded to the grid, which the move check does not cover); refinement there runs the
two phases without the moves, and the switch takes the place of the grid's re-sweep (after a sweep that inserted vertices the refusals
are dropped and the counts start again, as at any re-sweep).

**The work bound (review of PR 2).** A star of degree d has up to d + 2 candidates at 3 steps, each tested in O(d)
(`StarLargestAngleCos`, `CanMoveSteiner`): O(d²) per star. Stars of more than 32 triangles are left alone (`MaxRelocationDegree`;
refinement with an angle bound makes stars of about 6), so a pass costs at most a constant per vertex; and a run that the Steiner
limit stopped in the first phase is not relocated (its fans can have thousands of triangles, and the second phase cannot insert
there). Before, a 16 × 16 square with a size function at the limit 10 000 took 72 s with MaxAngle 150 against 0.4 s without
(`SteinerLimitedRun_RelocationWithinTheWorkBound`). Taking apex candidates only over the link edges of the triangles above the
bound would bound the candidates too, but cost 25 to 38 % more triangles on the pinned graded inputs; not built.

**The pass cap.** A move lowers the star's largest angle (by rounded cosines), but a later move of a neighbour can raise it again,
so the passes need not stop by themselves. They stop when a pass moves nothing, at the latest after 16 (`MaxAngleRelocationPasses`, a work bound
like the smoothing's; each pass is linear in the vertices). On the 96 runs (8 × 4 at 100, 95 and 90°) the most passes used were 13,
the median 3; none reached the cap. The tests pin the result with the cap at 0 and at 1 apart from the default.

**Results (2026-12-01, net10.0, the 8 × 4 runs, against #1999; raw: `benchmarks/Meshing2Benchmark/perf/angles-maxangle-relocate-2026-12-01-net10.txt`).**

- **100°: 2.03× → 1.36×**, every run within the bound. Worst run f-11/a at 20°: 558 triangles (none 215, #1999 568): the
  three-point cluster at 2^-20 forces a steeply graded mesh, and each of the 4 remaining splits cascades through it at MinAngle 20°.
  Big gains where the first phase leaves few obtuse stars: f-11/b at 33° 10 018 → 4 093, f-11/a at 33° 4 676 → 1 688. Worse than #1999
  by more than 5 %: p/comb-8 at 0° 66 → 80 (the 12 corners above 100° are at input points of the comb, which do not move).
- **95°: 7.61× → 5.85×**, 0 of 32 at the limit. Worst run p/slit-16 at 33°: 50 280 triangles (none 2 302, #1999 39 070): the pair
  [33°, 95°] leaves a narrow band of fit points, and the splits for the 16 remaining corners cascade through the slits' graded
  regions. Worse than #1999 by more than 5 %: that run and f-11/a at 20° (974 → 1 033); better elsewhere (f-11/b at 33° 72 270 → 35 537).
- **90°:** 14 of 32 runs at the limit (#1999 15): f-23 at 30° (345 triangles) and f-40 at 30° (441) now finish, p/comb-8 at 30° now
  stops at the limit (its splits for the obtuse corners at the comb's input points meet MinAngle 30°). The finished runs: f-23 at 20°
  388 → 469 and p/comb-8 at 20° 509 → 312, others within a few per cent.
- **Time:** mesher time summed over the 32 runs 961 ms at 100°, 1.9 s at 95°, 54 s at 90° (mostly the runs at the limit, 3.5 to
  4.4 s each); the slowest single run f-11/a at 30° and 90°, 4.4 s (at the limit; #1999 4.4 s).
- **Catalogue:** F-31/b 139 → 121 triangles (master → this change; #1999 131), 23 bad triangles, all exempt on the locked edges.

### 4.3 The wide relocation rule when the bound binds: measured, not adopted (2026-12-01)

The rule of 4.2 moves only stars with a triangle above MaxAngle. The wider rule of the spike (every star with an obtuse triangle)
gave fewer triangles but changed meshes whose bound no triangle reaches. Measured: the wide rule only when the bound binds (some
triangle above it when the relocation starts; otherwise nothing moves, so a bound no triangle reaches still changes nothing), globally
and only for stars within k rings of a triangle above the bound (k = 0, 1, 2; marks per pass). The degree cap and the skips on the snap
grid and after the Steiner limit stayed. Master 10af4203, net10.0, one run per row.

8 × 4 runs (MinAngle 0 / 20 / 30 / 33°), triangles against no maximum angle:

| rule | 100° | 95° (at the limit) | 90° (at the limit) |
|---|---|---|---|
| master (4.2) | 1.36× | 5.85× (0) | 252× (14) |
| wide, global | 1.29× | 4.88× (0) | 252× (14) |
| wide, k = 1 | 1.25× | 5.53× (0) | 252× (14) |
| wide, k = 2 | 1.31× | 3.48× (0) | 252× (14) |
| wide, k = 0 (control: close to the rule of 4.2) | 1.43× | 6.55× (0) | 252× (14) |

The 56 default rows of `Meshing2Benchmark angles` (its default cases and MinAngle values), against master:

| rule | 95° total | 95° rows better / worse / within 5 % | worst 95° rows | 100° total | worst 100° row | mesher time, 95° rows |
|---|---|---|---|---|---|---|
| master | 251 385 | | | 43 631 | | 3.5 s |
| wide, global | −25.5 % | 8 / 12 / 36 | p/cluster-10 at 30° +88 %, p/random-64 at 33° +82 % | −4.3 % | p/pair-24 at 33° +22 % | 3.0 s |
| wide, k = 1 | −21.9 % | 14 / 9 / 33 | p/random-64 at 33° +183 %, p/cluster-10 at 30° +76 %, f-11/a at 33° +58 % | −8.5 % | p/cluster-30 at 20° +16 % | 2.9 s |
| wide, k = 2 | −43.6 % | 11 / 12 / 33 | p/random-64 at 33° +205 %, p/cluster-10 at 30° +77 % | −3.8 % | p/slit-16 at 33° +34 % | 2.8 s |
| wide, k = 0 | +1.3 % | 8 / 8 / 40 | p/random-64 at 33° +168 %, f-11/a at 33° +149 % | +1.0 % | f-11/b at 33° +29 % | 3.9 s |

- **Sensitive rows.** The k = 0 control moves nearly the same stars as the rule of 4.2 (only the marks are taken at the start of
  each pass), yet p/random-64 at 33° and 95° swings by +168 %: near the pair [33°, 95°] the count depends strongly on the mesh
  the second phase starts from, so a single row's change says little about a rule.
- **Open, unexplained:** p/cluster-10 at 30° and 95° gets worse under every wide variant (+76 to +88 %), not only by sensitivity;
  its cause was not found in a time-boxed look.
- **Smallest angles** (at MinAngle 20°): f-23 21.3° in every rule; f-34 at 100° 24.8° (master) → 20.5° (global), 21.6° (k = 1, 2),
  still at least the bound.
- **Decision (coordinator 2026-12-01):** no variant keeps its worst row within +25 % of master while gaining at 95° and not losing
  at 100°; not adopted, no opt-in option until a caller asks for one.

