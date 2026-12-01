# 2D meshing: the fast oracle

Owner decision of 2026-11-04: the fast path of the oracle (`benchmarks/Meshing2Benchmark/Oracle`) should take at most 2× the mesher's
time per run. The reference path (every test exact, every scan full) is exempt. It stays as it is, and `Meshing2OracleModesTests`
compares the two paths on the catalogue, on corrupted meshes and at extreme scales.

The approach follows certifying algorithms (McConnell, Mehlhorn, Näher, Schweitzer 2011, papers only):

1. Prove a valid planar triangulation of the domain.
2. Then run the local (constrained) Delaunay test per edge.
3. Make the input-only rounding and the Q17 rules linear with filters and indexes.

Every replacement of a scan or an exact test needs an equivalence argument. Those arguments are in this note and in the code comments.

## 1. Measurement (master c0f7de6e, 2026-11-04)

Each check is timed by `G3_ORACLE_TIMING`. The laps now also cover input, vertices, domain, indices and identity, sources and filters,
and the two Q17 parts of the segment check. One run per input, on an idle machine. The full numbers and profiles are in section 5.

| set | mesher | oracle | ratio | largest checks |
|---|---|---|---|---|
| Herne (12 runs, master mesher's outputs) | 27.2 s | 163 s | 6.0× (2.0–11.3× per run) | quality 37 %, delaunay 24 % |
| corpus (406 runs) | 4.5 s | 150 s | 34× | coverage 35 %, segments 19 %, marks 11 % |

Profiles of the two worst runs:

- **Herne 373600 q30, quality.**
  - The merge-zone test spends 45 % on exact distances. The double filter in front of them only proved "farther", but all 625 000 tests
    came out "within".
  - `GridBlocked` spends 36 % recomputing every vertex's exact pixel index, for every triangle.
- **Herne 373600 q30, Delaunay.** 97 % is in the global pass's candidate checks; needles go against every vertex.
- **Corpus earcut/water M2, coverage.** It scans all domain edges per point and per boundary edge, which is O(triangles × boundary
  edges).

## 2. Steps (1) and (2): what changed, and why each gives the same answer

The verdicts are identical before and after: the Herne reports line by line, the corpus in both modes, and the catalogue rows.
`Oracle.CheckFastPathForTests` checks every index and filter below against the scan or exact test it replaces while it runs
(`Meshing2OracleFastPathCheckTests`: the catalogue, the grid fuzz in both modes, hull domains, star polygons).

### (1) The domain's edges near a point (`DomainEdgesNear`)

**Change.** A grid over the boxes of the domain's ring edges (`BoxGrid`, the oracle's own: the oracle references nothing of the
library). It answers "the edges that may lie within √d of p" and replaces five scans of `domain.Edges()`:
- the boundary probe and `NearBoundary` in Coverage;
- the hull tests of a boundary edge in Coverage;
- the hull test of an unsourced subsegment in Marks;
- the moved-vertex minimum over the hull edges.

**Argument.**
- The distance from p to a segment is at least the distance from p to the segment's box.
- The query box is p's box (an interval around the exact point) widened by √d from above: the square root of d's upper bound, times
  1 + 1e-12, plus 1e-300.
- An edge whose box (from its ends' intervals, `SegmentBox`) misses the query box is therefore farther than √d, and fails the exact
  test that every caller still runs.
- The grid returns a superset of the boxes that meet the query box. A cell index is the floor of a monotone expression, so
  overlapping intervals map to overlapping cell ranges.
- The edges come in the order of `Edges()`, so a caller taking the first match or the minimum sees what the full scan gives.
- For the minimum: it counts only when it is within the tube, and then its edge is among those within the tube.

**Marks.** The sources that cover a subsegment come from the existing grid over the source boxes widened by the tube, queried with
the box of the subsegment's first end. This is the argument `InventedVertices` already uses: a superset in ascending order, and
`MayBeNear` drops only sources certainly farther than the tube.

**Source coverage (2026-11-08).** With no reported subsegments, `Sources` previously
tried every input source against every output edge. It now uses `SourceCovers`,
also used by Coverage, with the existing source `BoxGrid`. Source boxes are built
lazily with exactly the previous Filters envelope and reused by Filters. A query
uses the closed interval box of the first endpoint. A covering source must contain
that endpoint within its tube, so its tube-widened box must meet the query. The
grid returns a superset in source order. The same necessary overlap test excludes
candidates whose known box misses either endpoint; unknown source boxes remain
candidates and an unknown query endpoint falls back to the scan. Both original
exact `WithinTube` predicates remain the final decision. Thus every true source
survives and every accepted source still passes the same exact definition.

`G3_ORACLE_SOURCE_INDEX=scan` restores the full scan independently of the other
fast paths; `grid` is the default. Empty/blank values mean default and names are
case-insensitive. Invalid values fail before geometry work (the command line
validates before its self-check). Reference runs and exact-coordinate outputs
retain their full scans. The grid and boxes belong to one Run, and sources and
tolerance stay fixed for its lifetime. `Oracle.CheckFastPathForTests` checks both
the candidate superset and each resulting coverage boolean against the exact scan.

This reuses the envelope/grid argument above and the existing exact distance
definition; no predicate, margin or library dependency is introduced. It does not
promise a subquadratic worst case: the exact fallback may still scan the
entire source set. Coverage's `QueryBounded` caps candidate enumeration at 4096
work units (copied/marked unknowns, visited cells and bucket entries) and returns
null on exhaustion, never a partial result. The exact scan then restarts from the
first source. This avoids materializing an unbounded candidate list where the
previous scan would stop early, including dense buckets next to an outlier.
Ordinary grid callers retain their previous Query implementation. The grid build
and the existing amortized generation-counter reset are outside this enumeration
budget. `OracleSourcePilot` records component work, complete reports
on identical meshes, the original implementation and a scan control; its `phase`
command is explicitly a partial diagnostic and never issues a validity verdict.

### (2) Quality

- **`GridBlocked`: vertices.** It asked whether any vertex lies at the centre of the circumcentre's pixel. It now buckets the vertices
  by their exact pixel index once, instead of recomputing every vertex's index for every triangle. The keys are the same exact
  integers the scan compares, and the question is existence, so order does not matter.
- **`GridBlocked`: subsegments.** A grid over the subsegments' boxes, queried with the pixel's box in doubles from outside. A subsegment
  whose box misses the pixel fails the exact box test that is kept.
- **Merge zone, the near sources.** These come from the source grid, queried with the triangle's box, and each is decided by
  `NearSource`: the existing, tested tube filter in doubles, then the exact test. This gives the same list in the same order as the
  scan of all sources.
- **Merge zone, pair-only exits.** `apexOnBoth` depends on the pair only, and now comes before the distances. All the conditions are
  exits, so their order does not change the result.
- **Merge zone, the distance filter (`ZoneFilter`, `RadiusBounds`).** It now decides both ways.
  - The zone's radius is bounded from above and from below in doubles: the square roots of the bounds of its square, times
    1 ± 1e-12.
  - The point's distance to the source (or to the apex, a segment of length 0) is computed in doubles from the doubles of the exact
    points, or within an ulp of them. It is within 1e-12 of the largest magnitude m of the exact distance, because the projection and
    the square root round by a few ulps of m. That is the slack on either side, as before.
  - Farther if dist − slack > hi; within if dist + slack < lo; otherwise the exact test decides. This holds for magnitudes in
    [1e-140, 1e140].
  - Tests (`Meshing2OracleZoneFilterTests`):
    - points at the radius times 1 ± 10⁻² … 10⁻¹⁵, on segments and points, in the frames 2^−300 … 2^400; every decision agrees with
      the exact distance, and the filter decides many cases both ways;
    - lo² ≤ r² ≤ hi² exactly, and hi / lo < 1 + 1e-11.

### Mutants (by hand, against the oracle's tests)

19 mutants on the new code. 18 die and 1 is argued equivalent below. After the review of #376, three more mutants on the margins of the domain-edge query are argued equivalent (see the box-level checks below).

Killed by the filter tests (`Meshing2OracleZoneFilterTests`):
- the within threshold always true, or taken from the upper bound;
- the farther threshold taken from the lower bound;
- lo from the upper bound, hi from the lower bound;
- the apex call site always within;
- an undecided filter taken as within, and the exact test taken always.

Killed by `Meshing2OracleFastPathCheckTests` with the check switch on:
- domain reach 0;
- the merge-zone sources queried with one vertex's box;
- the near-source test on one vertex;
- the pixel key;
- the subsegment query of a point. Its case: a steep subsegment across a corner of the circumcentre's pixel, with a grid fine enough
  to tell (`GridBlocked_SubsegmentAcrossACornerOfThePixel`).
- the minimum over the edges within distance 0. Its case: a 400-gon hull domain with a vertex 0.09 outside an edge at 45 degrees,
  tube 0.1 (`HullDomain_BoundaryVertexOffTheHullEdge`).

Argued equivalent: a mutant of the marks' source query. The code queries the grid with the full box of the subsegment's first end;
the mutant queries with only the lower corner of that box.
- A vertex's box is an interval of about 2e-13 of its magnitude around the exact point. `BoxGrid` returns every box registered in the
  cells the query meets.
- The corner query and the full-box query therefore give different answers only when the vertex's box straddles a cell boundary and a
  qualifying source's box starts inside that strip.
- The cells are at least the extent over the square root of the number of sources, many orders of magnitude wider than the strip.

**Box-level checks** (review of #376). The check switch also tests the grids' superset property on its own,
`BoxGrid.CheckSuperset`: every box that meets the query box must be in the grid's answer. GridBlocked compares the set of subsegments
the exact box test keeps, not only the boolean. The margins of the domain-edge query (`Oracle.DistanceQueryBox`) are tested directly:
- for 3 000 random segments, horizontal segments and points, with d2 set to their exact squared distance from a point;
- in the frames 2^−500 … 2^500 (where the squares do not fit doubles the query box is refused and the caller scans every edge);
- the segment's box must meet the query box (`DistanceQueryBox_MeetsEverySegmentAtExactlyTheDistance`).

A widening from d2's lower bound with a factor below 1 fails this test. The three single margins are argued equivalent:
- no factor 1 + 1e-12;
- no 1e-300;
- d2's lower bound in place of its upper.

Each is one of several layers: d2's upper bound is padded by 1e-13 relative and 1e-300 absolute, p's box by 1e-13 of its magnitude,
and the factor. Dropping one leaves the others to cover the rounding of the square root and of the subtraction, which is far below
1e-15 relative. The mutation runs agree.

**The one intended output difference.** A hull domain without any hull edge (all input points the same) whose output has triangles.
The scan's minimum over no hull edges threw out of `Oracle.Check`. Now the boundary vertices count as not moved, and the degenerate
domain is reported as `TrianglesOnDegenerate`, on both paths (`HullDomain_WithoutHullEdges_IsReportedNotThrown`).

**Cost notes for later** (no change needed now):
- The subsegment and domain-edge grids span the whole extent of their boxes, so one far-away part coarsens all the cells.
- A box over more than 256 cells (a long diagonal) is returned by every query.

Both cost time, never correctness.

## 3. Results

| set | oracle before → after | ratio | runs with mesher ≥ 100 ms: max / median |
|---|---|---|---|
| Herne | 153.6 → 111.8 s | 5.6× → 4.1× | 11.3× → 8.1× / 1.9× |
| corpus | 151.2 → 102.3 s | 36.5× → 24.7× | 103× → 92× / 8.6× (8 runs) |
| corpus, constrained | 121.0 → 87.2 s | 20.5× → 14.8× | 31× → 16× / 7.5× (14 runs) |

Herne's worst run (373600 q30): 59.2 → 42.4 s. Of that, quality goes from 18.7 to 4.9 s, and Delaunay (25 s) is what is left.

The runs where the mesher takes under 100 ms are counted apart, by absolute oracle time. They are the large polygons at M2 and M3@0,
with quadratic scans rather than constants. For example, earcut/water M2 goes from 15.0 to 7.1 s and water-huge3 M2 from 21.9 to
13.7 s.

**Stop rule:** more than 4× is left. The numbers went to the owner (coordinator 2026-11-04) before any further step.

## 4. Next (pending the owner's decision)

Update 2026-11-12: item (3) was decided by the owner on 2026-11-04 (A+C) and is worked out in section 6.

- **(3) Delaunay with a completion witness.** The global pass cannot simply be replaced by the local test.
  - The Delaunay lemma is about a triangulation of the convex hull, but O2 (conforming, the default with quality) asks for empty
    circumcircles against all vertices, also across holes and concave boundaries, where the output has no triangles.
  - Plan: the oracle builds its own completion of the output to the convex hull of the used vertices (independent of the mesher), and
    checks that the union is a valid triangulation of the hull. It then checks every edge locally:
    - output edges with the excuses O2 allows;
    - completion edges by Lawson's criterion, after flipping the completion only.
  - By the lemma every circumcircle of an output triangle is then empty of all vertices.
  - The argument, and what the excuses (merge zones, O11-unsplittable, grid-unsplittable) need in it, is written here before the code.
  - In the constrained-Delaunay modes (cq, M2), the local test is exact by the constrained Delaunay lemma (Chew 1989; Cheng–Dey–Shewchuk
    2012, ch. 2) once validity is proven.
- **(c) The corpus items:** segments (poly2tri/debug2: 6.8 s for 10 000 ring edges), conformity and domain.

## 5. Preparation note

The measurement plan, the profiles and the options for (3) as prepared before the work:

- The global Delaunay pass in `Delaunay()` already documents why the lemma alone does not cover O2. Options considered:
  - (a) the mesher's full hull triangulation as a certificate;
  - (b) a completion built by the oracle;
  - (c) keep the pass and index it better.

  (b) is chosen, for the oracle's independence (coordinator 2026-11-04).
- **Herne per run.** Mesher → oracle (master): 1.6 → 3.9, 1.9 → 5.6, 3.7 → 29.2, 5.3 → 59.4, 0.9 → 2.9, 1.1 → 3.0, 1.3 → 2.6, 1.7 → 4.9,
  2.8 → 12.4, 5.2 → 35.0, 0.7 → 1.9 and 1.2 → 2.6 s. Base and cq, tiles 371800 / 373600 / 381000, q20 / q30.
- **Literature:**
  - McConnell, Mehlhorn, Näher, Schweitzer, *Certifying algorithms*, Computer Science Review 5(2), 2011;
  - the constrained Delaunay lemma (Chew 1989; Cheng–Dey–Shewchuk 2012, ch. 2);
  - CGAL's `is_valid()` concept, as a black box only (no code read).

## 6. Step (3): the global Delaunay pass with a witness (owner decision 2026-11-04, A+C; argument written before the code)

Targets from the owner's decision:
- the fast path at most 2× the mesher per run where the mesher takes at least 100 ms;
- for smaller runs, at most 1 s of oracle time per run;
- stop rule: if (3) does not bring Herne to at most 2.5× in total, stop and go to grading step 2.

### 6.1 What the pass decides

`Delaunay()` runs the global pass when the milestone is M1, or when the mesh is conforming (O2) and no source is locked:
- every output triangle t is tested against every used vertex v, the vertices of the output's triangles;
- t has a violation when v lies strictly inside t's circumcircle (in-circle sign > 0) and no excuse applies (`ExcusedOffSegment`,
  `Zone`, `HiddenByGridUnsplittable`, `HiddenByO11Unsplittable`; the O11 excuses are counted per triangle);
- one report per triangle, in the order of the triangles;
- the fast path indexes the candidates with a 2-d tree, but needles and nearly degenerate triangles go against every vertex. That is
  most of the pass's time on Herne (section 1).

The local test per edge, which the plan named, cannot replace the pass by itself. The Delaunay lemma is about a triangulation of the
convex hull of the vertices, while the output triangulates only the domain, and O2 asks for empty circles across holes and concave
boundaries too. Hence a witness.

### 6.2 The witness: the oracle's own Delaunay triangulation of the used vertices

The oracle builds a triangulation W of the used vertices U itself:
- incremental insertion with exact predicates (the oracle's `Exact`, filtered); nothing of the library and nothing of the mesher's
  output beyond U;
- certified before it is used:
  - **(a) it triangulates conv(U):** every triangle positive; no directed edge in two triangles, so every edge is in at most two, in
    opposite directions; the edges in one triangle (the boundary), followed from a corner of conv(U), run along conv(U)'s edges in
    order, each on the current hull edge and forward, back to the start after the last hull edge, and that walk takes every boundary
    edge (no vertex starts two boundary edges); the vertices of W are exactly U. Exact: orientations, and coordinates compared along
    a hull edge;
  - **(b) it is Delaunay:** every edge in two triangles is locally Delaunay. The fourth vertex is not strictly inside the circumcircle
    (in-circle sign ≤ 0).

**(a) makes W a triangulation of conv(U).** Positive triangles whose edges pair up in opposite directions cover the plane with a
locally constant number of layers, away from the vertices and edges. The boundary edges lie on conv(U)'s boundary, so outside conv(U)
that number is 0. The boundary is conv(U)'s boundary, run once, so crossing it changes the number by exactly 1: it is 1 inside. A
vertex of U in the interior of another triangle or edge would put a second layer there. (A first version compared the boundary's
cross sum with the hull's, exactly, after testing every boundary edge against every hull corner: quadratic in convex position, as
the coordinator's review found. The walk is linear and gives the same conclusion.) (This is the standard degree argument of a triangulation
checker; own write-up, and [MMNS11] is cited for the approach.)

**(b) with (a) makes W Delaunay** by the Delaunay lemma ([CDS] ch. 2; [L77]): every circumcircle of a triangle of W has no vertex of
U strictly inside. If W fails (a) or (b), or cannot be built (U has fewer than three vertices not on one line, or a step limit is
reached), the pass runs as before, over all triangles. The witness is then not used at all, so a defect in building it can cost
time, never a verdict.

### 6.3 The reduction

Let S be the output triangles that are not triangles of W, compared as unordered vertex triples.
- **A triangle of the output that is in W has no vertex of U strictly inside its circumcircle** (6.2). The global pass reports
  nothing for it, and counts no O11 excuse for it, since an excuse is counted only for a vertex inside.
- **So the pass over S alone gives the same reports, in the same order (S kept in the triangles' order), and the same counts.** The
  pass on S is the existing one: the 2-d tree, the exact in-circle test, every excuse.

What S holds:
- **real violations**, which are never in W: some vertex is inside;
- **excused ones**, likewise;
- **cocircular ties**: W picks one of the possible diagonals, and an output triangle with a cocircular fourth vertex, but none inside,
  may not be in W. Common on the snap grid, where squares of pixel centres are cocircular. The pass checks them exactly and finds
  nothing, as it would.

Three conditions the step "in W, so empty" rests on (coordinator 2026-11-04), each held by the code:
1. **U is exactly the vertex set the pass tests against.** `Delaunay()` computes `used`, the vertices of the output's triangles, once,
   and gives that same array to the witness and to the pass. Unused input points and isolated vertices are in neither.
2. **The same predicate and the same strictness.** The certificate and the pass both call the oracle's filtered exact `InCircle` on
   the output's doubles. The certificate demands sign ≤ 0 for every interior edge, which gives "no vertex strictly inside"; the pass
   reports, and counts an excuse, only at sign > 0. A cocircular fourth vertex is therefore neither; an output triangle whose
   diagonal differs from W's at a tie lands in S and is checked there.
3. **Triangles are identified by their sorted vertex ids, and no two used vertices share coordinates.** Sorting removes rotation and
   orientation. Two vertices at the same point stop the build ("two vertices coincide": the walk ends at a triangle with the other
   vertex as a corner), and a degenerate triangle in W fails the certificate's positivity, so the pass then runs in full
   (`DuplicateCoordinates_FallBackToTheFullPass`).

A wrong W cannot make the reduction accept a violation, because only a certified W is used. A certified W that is still unlucky
(many ties) only makes S larger.

### 6.4 What stays and how it is checked

- **The reference path is unchanged**: all exact, the full pass.
- **`Meshing2OracleModesTests`** keeps comparing the two paths on the catalogue, on corrupted meshes and at extreme scales.
- **Check mode** (`Oracle.CheckFastPathForTests`): the full pass and the pass on S run into scratch reports, and their
  `NotDelaunayGlobal` reports (in order), the merge-zone count and the O11 count must agree. Every triangle of W is tested against
  every vertex of U (the lemma's conclusion, directly).
- **Mutants:** on the certificate (each of the conditions of (a) and (b)), on the membership test (triples), and on the fallback.
  They must die: an uncertified or wrong W must be caught by the check mode, or by a verdict difference on corrupted meshes. Two
  conditions of the walk are defensive and have no mutant-killing case: "forward" along a hull edge (a boundary edge back along a
  hull edge needs a triangle outside the hull, whose edges fail the walk anyway) and "the corner reached is the hull corner's id"
  (two used vertices at one point stop the build before the certificate).
- **Corrupted meshes and witnesses** (`Meshing2OracleDelaunayWitnessTests`):
  - a constrained Delaunay mesh with a vertex inside a circumcircle across a thin hole (the case the local test misses), judged as
    conforming, is rejected with the witness, as on the reference path;
  - a flipped edge in a Delaunay triangulation is reported for both its triangles;
  - a witness made wrong in each way the certificate tests (a triangle reversed, duplicated or dropped, an interior vertex dropped,
    an edge flipped, an ear at the hull dropped, and a second layer on the half and the whole sides of a square) is refused for that
    reason, and the verdicts stay the full pass's;
  - a witness that throws while it is built or certified falls back to the full pass (`try`/`catch`: a defect of the witness costs
    time, never a verdict);
  - invariance: random points under every similarity of `Similarity.All()` and the scales 2^-500 and 2^200 use the witness, with the
    full pass's reports; under the exact scales the report is the identity's;
  - with the certificate skipped, a witness holding the output's non-Delaunay triangles hides their violation: the certificate is
    what the reduction rests on;
  - the witness is not built from the output's triangles at all, only from U, so a mesh that is no triangulation reaches it like any
    other.

### 6.5 Cost

- **Building W:** O(|U| log |U|) expected with a randomized insertion order: rounds of doubling size over a fixed pseudo-random
  permutation, each round sorted along a Morton curve of the coordinates' ranks (the biased randomized insertion order, [ACR]; own
  code), and a visibility walk from the last new triangle for the point location.
- **The certificate:** linear (the boundary walk; a hash of the directed edges, with a mixing hash).
- **Membership:** a hash of the triples.
- **The pass:** over S only.

On a valid conforming Herne mesh, S is the ties and the excused triangles. The aim is for the pass to drop from 25 s (373600 q30) to
the cost of building W: about the mesher's own Delaunay time, a few hundred ms.

### 6.6 Sources

- [CDS] S.-W. Cheng, T. K. Dey, J. R. Shewchuk, *Delaunay Mesh Generation*, CRC Press 2012: ch. 2 (the Delaunay lemma), ch. 3
  (incremental insertion, ghost triangles, conflict sets).
- [L77] C. L. Lawson, *Software for C1 surface interpolation*, 1977 (the local Delaunay criterion).
- [ACR] N. Amenta, S. Choi, G. Rote, *Incremental constructions con BRIO*, SoCG 2003 (the insertion order in rounds).
- [MMNS11] R. M. McConnell, K. Mehlhorn, S. Näher, P. Schweitzer, *Certifying algorithms*, Computer Science Review 5(2), 2011.
- The hash of the edge keys in the certificate: the SplitMix64 finalizer (G. L. Steele, D. Lea, C. H. Flood, *Fast splittable
  pseudorandom number generators*, OOPSLA 2014).

The keys are those of `MESHING2D_PROVENANCE.md`. The witness is the oracle's own code, written from these sources; nothing of the
mesher (`DelaunayKernel2`) or of the library is used or read for it.

### 6.7 Measured (2026-11-04, Herne, the step-1 mesher's outputs)

Oracle seconds per run, fast path, `G3_ORACLE_TIMING`, before (master after #376) → after this step. The cq runs ask for constrained
Delaunay only and have no global pass.

| run | mesher s | delaunay s | oracle s | oracle / mesher |
|---|---|---|---|---|
| base 371800 q20 | 1.6 | 0.6 → 0.7 | 3.0 → 3.3 | 1.9× → 2.1× |
| base 371800 q30 | 1.9 | 0.9 → 0.8 | 4.3 → 4.4 | 2.3× → 2.3× |
| base 373600 q20 | 3.7 | 8.9 → 6.5 | 20.4 → 18.5 | 5.6× → 5.1× |
| base 373600 q30 | 5.3 | 25.2 → 10.3 | 42.4 → 28.9 | 8.1× → 5.5× |
| base 381000 q20 | 0.9 | 0.3 → 0.5 | 1.5 → 1.5 | 1.7× → 1.7× |
| base 381000 q30 | 1.1 | 0.4 → 0.4 | 1.9 → 1.9 | 1.7× → 1.7× |
| cq 371800 q20 | 1.3 | 0.0 → 0.0 | 1.7 → 1.5 | 1.3× → 1.1× |
| cq 371800 q30 | 1.7 | 0.0 → 0.0 | 3.9 → 3.8 | 2.3× → 2.2× |
| cq 373600 q20 | 2.8 | 0.0 → 0.0 | 9.1 → 9.3 | 3.3× → 3.4× |
| cq 373600 q30 | 5.2 | 0.1 → 0.1 | 21.4 → 21.7 | 4.1× → 4.1× |
| cq 381000 q20 | 0.7 | 0.0 → 0.0 | 0.7 → 0.9 | 1.1× → 1.4× |
| cq 381000 q30 | 1.1 | 0.0 → 0.0 | 1.7 → 1.6 | 1.5× → 1.4× |

- **In total 111.8 → 97.3 s, 4.1× → 3.6× of the mesher.** The stop rule (at most 2.5×) is not met: the work goes on with grading
  step 2, as decided.
- **Where 373600 q30's delaunay time went.** The witness itself: 0.45 s to build, 0.9 s to certify, for 122721 vertices; S is 4367
  of 245104 triangles. The pass on S took 24.6 s at first, almost all in `HiddenByGridUnsplittable`: `Behind` tested every
  subsegment exactly, 14 ms per call. For a vertex it now asks the subsegment grid (21 → 3 s).
- **What remains.** 2.9 million in-circle hits of S's triangles, nearly all excused by the merge zone; `ExcusedOffSegment` runs
  first on each, by the order the counts depend on (3.2 s). The local test per edge is 1.9 s.
- **An early version's certificate took 220 s:** its edge keys `(x << 32) | y` used `long`'s own hash, x ^ y, which collides for
  every pair with the same xor. A mixing hash took it below a second.
- **Verdicts unchanged:** the twelve Herne reports and the corpus verdicts (both modes) are those of master; one corpus run below the
  judge limit now (water-huge3 M3@25, ok) only because the step-1 mesher makes fewer triangles there.

## 7. Step (4): the oracle on large inputs (#1319, 2026-11-22)

`Meshing2HardProblems hp7 --size large` showed the oracle at 195 s on coast8000 q20 (401 151 triangles; the mesher takes 6.6 s) and at
18 to 21 s on parcels60 (mesher 40 to 125 ms). The profiles (dotnet-trace, `profile_split.py`, and per-check laps) found the time
in exact rational arithmetic where a double or an integer test decides, and in scans where an index exists. The replacements below are
all on the fast path or equal to the exact computation on both paths; each has its argument. Times: section 7.9.

### 7.1 `Q`: a power of two as denominator

Every value the oracle builds from doubles by `+ - *` has a power of two as its denominator, and `Q`'s constructor ran a gcd on every
operation (11 to 20 % of the oracle's time on coast8000). For `d = 2^e` the gcd with `n` is `2^min(tz(n), e)`, `tz` the number of
trailing zero bits of `n` (of `|n|`: the two's complement of a negative number has the same count). The constructor shifts both by
that count: the reduced form is the same as with the gcd. `0 / 2^e` is `0 / 1`, as before. `Meshing2OracleSpeedTests.Q_PowerOfTwoDenominators_ReduceLikeTheGcd`
compares with the gcd on 3000 random values and on the negative case.

### 7.2 `Exact.Dist2ToSegmentCompare`: the distance to a segment against a limit, without rationals

`Dist2ToSegment(a, b, p) <= limit` was a rational computation (`Q` operations, each with a gcd), 27 call sites. With `D = Wa Wb Wp`
(the homogeneous denominators), `u = b - a` and `v = p - a` are integer vectors over `D`: `UX = (Xb Wa - Xa Wb) Wp`, `VX = (Xp Wa - Xa Wp) Wb`.
The three cases of `Dist2ToSegment` depend on `t = u.v / u.u`, which does not change under the common scale, and their values are
quotients with positive denominators: `v.v / D^2` for `t <= 0`, `w.w / D^2` with `w = v - u` for `t >= 1`, `cross^2 / (u.u D^2)` between
(the true cross product is `cross / D^2`, the true `u.u` is `u.u / D^2`). The quotient is compared with `limit = ln / ld` by cross
multiplication (`ld`, the denominators positive). The sign is that of the rational difference, exactly; a degenerate segment (`u.u = 0`)
takes the first case, as before. The equivalence test (`Dist2ToSegmentCompare_HasTheSignOfTheRationalDistance`) compares the sign with
`Dist2ToSegment` for lattice points (ties at the ends, the feet and on the segment), rationals with odd denominators, equal ends and
limits of both signs. `Segments` keeps the exact `moved2` maximum but evaluates the distance only where it exceeds the current maximum
(`MaxDist2`: the comparison decides that, and `Q.Max` returns the same value).

### 7.3 Doubles of a point without a gcd (`PtD`)

`PtD(p)` took `p.Qx`, which reduces (a gcd), then `Bounds`. It now takes `Pt.Bounds` of the homogeneous parts: the middle of the same
kind of interval, within a few units in the last place of the old value, far inside the slack (1e-12 of the magnitude) of every
filter that reads it. The filters only decide where the doubles are surely on one side; the exact test decides the rest, so no
verdict depends on those units.

### 7.4 `Segments` (lever a)

The ring edges were already indexed (`ringGrid`); the time was in what runs per source and per piece.

- **`RetainedPieces`**: before the rational intersection of a ring edge with `a-b`, two exact orientation tests drop the edges whose ends lie
  strictly on one side of `a-b`'s line or `a-b`'s ends strictly on one side of the edge's line. For such an edge no case below adds a
  cut: with non-parallel lines the intersection of the lines lies outside the closed edge (first test) or outside the open `a-b` (second:
  `t` must lie in `(0, 1)`, which needs the ends of `a-b` strictly apart or on the line); parallel and off the line, both ends of the edge are on one
  side, and the old code `continue`d. A collinear overlap has all four orientations zero and is not dropped. The doubles of the ring
  edges' ends are kept once per `Segments` (`ringD`) and read by index for the filtered lists.
- **The vertices in a source's tube** (`near`): `NearSource` (the box test, the double filters on the stored ends, then the exact distance) in place
  of `InTube`, which converted three points to doubles per call: on coast8000 a long source's box holds thousands of vertices (24 million
  calls). `NearSource` is the test `InTube` makes (a vertex is near a source when its exact distance is at most the tube). The check mode compares with the scan.
- **The starts and goals of a chain** (`candidates` against `piece.from` / `piece.to`): a filter in front of the exact `Len2`: a vertex
  surely beyond the tube (the lower bound of `InTube`'s filter, for a point) is no start. `OnCut` converts the vertex from the output
  doubles. Only rejections are filtered, so the exact result is unchanged.
- **`NearSourceIds`** (the sources within the tube of a vertex, used by the small-angle excuse): from `sourceGridForZones` in ascending order, as the
  scan; `NearSource` decides each. The check mode compares with the full scan.

### 7.5 `Domain.ComputeArea` (lever b)

The area is read by `Coverage` (against the mesh's), by the degenerate test and by the empty-mesh rule, so it cannot be skipped. For the
slab sweep the set of rings of odd parity was rebuilt for every gap by a scan of all rings (3600 on parcels60, per gap of each slab).
It is now kept as the sorted list of the toggled rings' ids: insertion and removal at the position of the ring that the gap's lower
edge belongs to. The list after each toggle is the one the scan gave (the same ids, ascending), so `Decide` sees the same input. The constructor's
gcds went with 7.1. `Domain_AreaOfSharedBorderParcels_IsTheSquare` and `Domain_AreaOfNestedRings_FollowsTheInnermostRule` pin the sweep.

### 7.6 Point in ring (`InRing`)

On a ring of 8000 thin edges the y bucket holds hundreds of edges, each tested exactly where its box meets the point's.

- **A filter in doubles** (`SureOrient`): the orientation of `a, b, p` from the middles of the vertices' boxes, with the error bound of
  `SurelyOneSide` (1e-12 of the largest coordinate times the factors, plus 1e-12 of the products). Where its sign is decided, `p` is off the line
  (so `OnClosedSegment` is false) and the side is the exact `Orient`'s. The `a`/`b` above `p` test uses the boxes' separation from `p`'s y interval first,
  the rational `Qy` only when they overlap, and `p.Qy` is computed on its first use (a gcd per call before).
- **The edge boxes** (`EdgeBoxes`) are kept per ring (the union of the two ends' boxes), instead of being formed with `Math.Min`/`Max` per edge per call.

### 7.7 `Coverage`: the vertices outside the domain (F-36)

A vertex rounded off a boundary edge (a split point) lies outside by a few ulps, and the check scanned all ring edges for each (the
box test per edge, an exact test where it met). It queries a `BoxGrid` over the boxes widened by the tube (the superset
property is checked by `BoxGrid.CheckSuperset` in the check mode), and takes the double filter `TubeFilter` for edges whose ends are doubles,
the exact test otherwise. One edge within the tube decides, so the candidates' order does not matter. A triangle's centroid is built in
homogeneous parts (`(Xa Wb Wc + Xb Wa Wc + Xc Wa Wb) / (3 Wa Wb Wc)`, the same point), without the reductions of the rational sums.

### 7.8 What was measured and not built (coast, lever c)

The remaining checks are mostly the oracle's reference-style structures: `conformity: edge-crossings` (the STR-tree with certified hulls,
5 s) and `point-triangle`, the witness and its certificate (3 s), `Quality`'s excuses (4 s). Each of those already has a filter in
front of its exact tests (an earlier step), so the "exact tests without a filter" of the coast profile were the distance tests and rational
sums above, not those. The profile of the largest checks is in section 7.9.

### 7.9 Measured

See the PR for the commands. Raw output: `benchmarks/Meshing2HardProblems/perf/hp7-net10.txt` (before: master 0f35a98c with #1325 is the
older numbers of the spike; the before column below was measured in the same container immediately before the change).

| case | oracle before ms | oracle after ms | speedup | verdict before | after |
|---|---|---|---|---|---|
| parcels30 q20 default | 3357 | 1948 | 1.7x | ok | ok |
| parcels30 q30 default | 3505 | 1676 | 2.1x | ok | ok |
| parcels60 q20 default | 19252 | 9829 | 2.0x | ok | ok |
| parcels60 q30 default | 19108 | 10891 | 1.8x | ok | ok |
| coast2000 q20 default | 5989 | 1692 | 3.5x | ok | ok |
| coast8000 q20 default | 192781 | 29007 | 6.6x | ok | ok |
| comb40 phi1 q20 default | 24 | 12 | 2.0x | ok | ok |
| fan12 phi2 q20 default | 14 | 6.58 | 2.1x | ok | ok |
| parcels30 q20 cq | 3264 | 1578 | 2.1x | ok | ok |
| parcels30 q30 cq | 3326 | 1564 | 2.1x | ok | ok |
| parcels60 q20 cq | 18997 | 9226 | 2.1x | ok | ok |
| parcels60 q30 cq | 20027 | 9987 | 2.0x | ok | ok |
| coast2000 q20 cq | 2452 | 723 | 3.4x | ok | ok |
| coast8000 q20 cq | 45159 | 8173 | 5.5x | ok | ok |
| comb40 phi1 q20 cq | 25 | 15 | 1.7x | ok | ok |
| fan12 phi2 q20 cq | 14 | 8.74 | 1.6x | ok | ok |
| parcels2 q20 snap 1/64 | 8.18 | 5.12 | 1.6x | BoundaryOutsideTube | ok |
| parcels10 q20 snap 1/64 | 515 | 227 | 2.3x | BoundaryOutsideTube | ok |
| parcels30 q20 snap 1/64 | 16378 | 12552 | 1.3x | BoundaryOutsideTube | ok |
| wide exponents q20 default | 102 | 45 | 2.3x | ok | ok |

`Meshing2HardProblems hp7 --size large`, 4 cores, net10.0, the oracle's second (timed) run of each case; before: master before this step,
with the snap rows measured before #1325 (the three snap rows change to ok with #1325, not with this step). Verdicts of the 17 other rows
are unchanged. **coast8000 q20 goes from 193 s to 29 s (6.6x), not under the 20 s target.** What is left there (isolated run, 30 s):
`conformity: edge-crossings` 5.5 s and `point-triangle` 2.6 s (the certified STR-tree searches), `coverage` 5.4 s (the point-in-ring test
per centroid, the boundary probes), `quality` 3.9 s, `segments` 3.6 s, the global Delaunay witness 3.4 s. Each is a flat share below 20 %;
the next levers are a per-cell classification of the point-in-ring test for single-ring domains and the STR-tree walk's own orientation
tests. parcels60 stays at 10 s: its `Domain` constructor (the slab sweep's rational heights, 5 s) and `Segments` (4 s).

## 8. Test time of the oracle's tests (#1928, 2026-12-01)

The slowest Meshing2 oracle tests (PR #2012, "Left for M1") were the oracle's own cost, not the mesher's. The changes, each giving
the same report:

- **The reference path's global Delaunay pass by cofactors** (owner 2026-12-01: the reference path may use the cofactor expansion;
  still exact, every test, every scan). It tests every triangle against every vertex exactly, with the in-circle determinant expanded
  along the vertex's row: the triangle's four cofactors once, each vertex's lifted row once, then four exact products per pair
  (`Exact.InCircleCofactors`, `Exact.InCircleWith`: the same integer determinant, with the terms of `Det4` collected by the vertex's
  entries; `Meshing2OracleExactTests` compares the sign with `Exact.InCircle` on cocircular grid points and rational points, every
  orientation).
- **The reference path's independent exact tests in parallel.** The global Delaunay pass computes, per triangle, the vertices inside
  its circumcircle in parallel; the excusals and the reports then run in the order of the serial pass. The conformity sweeps (point
  in triangle, crossing edges) collect the box pairs first, test them exactly in parallel and sort the list, as before.
  `Oracle.SerialReferenceForTests` runs them one after another, and `ReferencePath_ParallelTests_SameReportAsSerial` compares the
  reports (every violation in order, the counts) on corrupted meshes, global violations among them, in three parallel runs.
- **The marker check's stretch ends** (`StretchEnds`, both paths) walked from every subsegment to the end of its stretch, quadratic
  in the stretch with an exact pixel index per step: now the hot test is kept per vertex, and each walk that ends at a hot pixel or a
  chain end stores that end for every step it took (a walk stopped by a cycle is not kept), read where a walk starts (on #729 3290
  of 3372 walks start in the memo). Read in the middle of a walk the memo could differ from the plain walk (a ring whose one hot
  vertex is the walk's other end). The check mode compares the plain walk on every subsegment, also on a ring without hot pixels.

One test at a time on 4 cores: `Meshing2OracleModesTests` (without the Nightly rows) 63 s → 31 s (36 s with the three catalogue rows that left Nightly; F-5 7.5 → 0.5 s; F-34
corrupted 5.2 → 0.4 s; without the cofactors 38 s and F-5 2.4 s); the oracle check of #729 3.4 → 1.1 s; `DiagonalStrip_IsValid(30)`
2.9 → 0.8 s. The catalogue rows F-39, F-42 and F-24/b left the Nightly tier.
