# Coplanar region clipping (option E'): O(n) pieces for overlaid coplanar fans, #1630

Status: approved by the owner on 2026-11-27; stage 0 measured (a scratch spike, not merged) and stage 1 (region identification, `BuildRegions`, no behaviour change) built (section 8). Refs #1630. It changes the output
triangulation of every boolean whose inputs have coplanar clusters (section 5). The stack walk of
[COPLANAR_PROPAGATION.md](COPLANAR_PROPAGATION.md) (option A) is built and is the base of this design.
[COPLANAR_FAN_DIAGNOSIS.md](COPLANAR_FAN_DIAGNOSIS.md) has the earlier measurements.

## 1. Where the time is after the walk

Case S: a capped cylinder (ring points on the rational circle) and its copy shifted by 2 ulps of the x extent, `ExactMeshBoolean`,
`Union`, defaults. Release, net10.0, 4 cores, one run each, milliseconds.

| ring (+ centre) | input tris | pieces | total | intersections | merge | triangulation | classify | of it stacks / winding | assembly | of it simplify | rounding |
|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|
| 121 | 480 | 29,808 | 857 | 73 | 92 | 198 | 201 | 104 / 89 | 269 | 238 | 19 |
| 241 | 960 | 117,168 | 4,604 | 210 | 527 | 1,088 | 1,141 | 281 / 830 | 1,584 | 1,463 | 51 |
| 481 | 1,920 | 464,688 | 27,529 | 989 | 3,203 | 7,298 | 6,575 | 1,375 / 5,100 | 9,348 | 8,785 | 113 |

From ring 241 to 481 the pieces grow x3.97 and the time x6.0 (winding x6.1, simplify x6.0, triangulation x6.7, merge x6.1): the
cost per piece also rises, by about x1.5 per doubling (triangulation 9.3 to 15.7 microseconds per piece, simplify 12.5 to 18.9).

## 2. What the other levers can give (upper bounds at ring 481, 27.5 s)

- **Winding regions (option B).** The winding stage is 5.1 s. With one ray per winding region (about one per cap source) it falls to
  0.1 to 0.3 s: at most -4.8 s, 22.6 s left. Needs the label proof of obligation 3 in COPLANAR_PROPAGATION.md.
- **Simplify.** 8.8 s, fully serial: `ExactPlanarSimplify.Run` sorts the candidate points, removes them one by one (ear clipping,
  exact predicates) and runs one Lawson flip queue; the file has no parallel loop. Switching it off is no bound:
  `SimplifyFlatRegions = false` gives 22.8 s in all, 227,418 output triangles and a rounding stage of 4.0 s instead of 0.1 s (the
  rounding then does the work). Batches of removals whose fans are disjoint, run in parallel with a fixed batch and flip order, would
  take 8.8 s to about 2.5 to 3 s on 4 cores: about -6 s, 21.5 s left.
- **Both:** about 16.7 s, below 20 s, the growth stays about x6 per doubling (3,840 input triangles would be about 100 s again).
  This is the fallback of section 8.

## 3. The probe that changes the growth

The pieces are Theta(n^2) because of the fan topology: every wedge of one cap is crossed by the radial edges of the other. The same
2-ulp union with other cap triangulations (same harness, same shift):

| cap | ring | pieces | union ms |
|---|---:|---:|---:|
| zigzag strip, no apex | 120 / 240 / 480 / 960 | 4,288 / 8,608 / 17,248 / 34,528 | 145 / 285 / 579 / 1,093 |
| none (open cylinders, `AllowOpenMeshes`) | 120 / 240 / 480 / 960 | 504 / 984 / 1,944 / 3,864 | 486 (JIT) / 102 / 246 / 379 |
| fan (today, with the walk; ring + 1 centre) | 120 / 240 / 480 | 29,808 / 117,168 / 464,688 | 857 / 4,604 / 27,529 |

The pieces and the time of the zigzag caps grow x2 per doubling. So if the overlay of the two caps had O(n) pieces, the union at
1,920 input triangles would take about 0.6 s, not 27.5 s, and the growth rate would be linear. That is the only lever that changes
the growth, and it is the content of this note.

## 4. The rule E'

Today a triangle T of mesh A is cut by the clipped edges of every coplanar triangle U of mesh B (`intersect_coplanar` /
`clip_into`): also by the edges that U shares with another triangle of B in the same plane, which are not a boundary of anything.

- **Region.** A maximal set of triangles of one mesh in one plane, connected through *flat edges*: an edge shared by exactly two
  triangles of that mesh that lie in the same exact plane and traverse the edge in opposite directions (consistent orientation; not "opposite normals"). The plane test is the exact
  integer plane that `ExactPlanarSimplify` and `CanonicalPlane` already compare. An edge whose two triangles traverse it in the same direction (a fin), with
  three or more triangles, or with one triangle is a boundary edge.
- **Rule.** Clip an edge of U into T only if the edge is a boundary edge of U's region. The flat edges of the other mesh no longer
  cut T. The edges of the triangles of T itself stay what they are: they are the pieces' units.
- **Effect on the repro.** The disc of mesh B has one boundary edge per ring segment; each fan wedge of A meets O(1) of them. The
  pieces of the cap are O(n), as in the zigzag probe. The pair loop still looks at the O(n^2) coplanar pairs (the intersections
  stage, 1.0 s at ring 481), but adds almost nothing for them.

## 5. What changes in the output and what stays

Stays: the surface as a set (the same points, the same orientation and sidedness); closed, manifold, the exact volume; every input
vertex; the result of every boolean without coplanar clusters, bit for bit (the rule never fires); the flat-region points that
`ExactPlanarSimplify` removes (the removal is by exact plane and keeps its meaning); the winding labels of the non-coplanar
segments.

Changes: for a boolean with a coplanar cluster, the cut lines of the other mesh's flat edges disappear from the pieces, so the
triangulation of that cluster in the result differs (fewer triangles before simplification; after it the retriangulation of the
region by ear clipping and Lawson flips can differ in the diagonals). Where the other mesh's flat edges met T's boundary, T gets no
split point, so fewer vertices on the shared edge; the mesh stays conforming because both neighbours skip the same edges.
Comparisons of results triangle by triangle, or by vertex count, against today's output change; comparisons by surface (exact
difference empty both ways) do not. That is the owner's decision.

## 6. Exactness obligations

1. **Region membership instead of one triangle.** The coplanar stack lists the triangles whose closed set contains the piece. With
   regions the stack member is the region, entered once: a piece can straddle two triangles U1, U2 of a region. Obligations:
   (a) a region has at most one member per piece (the triangles of a region overlap only on shared edges, since they are a surface
   in one plane with one orientation: no two interiors meet); (b) the centroid is in the closed region iff it is in one of its
   triangles. The walk of option A carries it: membership of a region changes only across a boundary edge of the region, and there
   one test against the triangle that carries the edge decides it (the other side of a boundary edge is outside the region
   locally). So the labels are the edge planes of boundary edges only, the re-test is today's `inside_coplanar`, and the list
   removes the region's entry (keyed by region) when its triangle says "outside". The seed scan tests the triangles of the candidate
   regions: O(|region|) per source, O(n^2) over a cap, as today's seeds.
2. **Completeness of the labels.** The proof of COPLANAR_PROPAGATION.md section 9 holds with "boundary of the region" in place of
   "boundary of u": the boundary of the region inside T is a union of clipped boundary edges, each a chain of constraint edges
   with its label; a piece interior or an open flat edge does not meet it.
3. **Which side supplies the output.** Today the piece is output from the lowest-numbered triangle of its stack. With regions the
   rank must be the region's (the lowest triangle index in it), and the pieces of the winning region's triangles then partition the
   overlap exactly once; a piece of a losing region is dropped. Without this a piece of T could be dropped for a triangle U1 whose
   own pieces do not cover T's part (they are cut by A's boundary only).
4. **Orientation and sidedness.** Members of a stack are used with their mesh and the orientation of their normal
   (`BooleanVolumeGradient`, the winding of the other orders of a stack). A region has one orientation by construction, so a region
   member gives the same vector as its triangles did.
5. **Conformity.** The decision "clip this edge of U" depends on U's edge and its region only, not on the receiving triangle:
   all triangles that share an edge of the receiving mesh skip the same cuts, so the pieces meet along shared edges.
6. **Exact proof tools.** No new arithmetic: exact planes, `Orient`, the existing predicates; one exact-code review and the
   incremental mutation run (exact shards), as for option A.

### Proofs to write before stage 2 is built (each goes into this note as a section, then to the review)

- **P1, membership.** For a region R of mesh B and a piece p of a triangle T of mesh A: the centroid of p is in the closed R iff it is in one triangle
  of R; and two pieces that share an edge e are on the same side of the boundary of R unless e carries a label of a boundary edge of R. From the
  clipped boundary edges being constraint chains (as COPLANAR_PROPAGATION.md section 9, steps 2 to 5), with "boundary of R" for "boundary of u".
- **P2, one entry per region.** The triangles of one region have disjoint interiors (a surface in one plane, one orientation), so a stack has at most one
  entry per region; a piece on a flat edge of R is in two triangles of R and one entry.
- **P3, the partition of an overlap.** For regions RA and RB that overlap, exactly one of the two supplies each point of RA intersect RB as output, the
  rank being the region's lowest triangle index; the pieces of the winning region's triangles are a partition of the overlap, because the pieces of
  one triangle are a partition of it and the triangles of a region partition it.
- **P4, equal surface.** The set covered by the output pieces with the rule E' equals the set covered today: both are the same decision per point
  of the plane (the stack is the same set of meshes and orientations at every point, only its members' granularity differs); the exact test is the
  difference of the two results being empty both ways, run on the cases of stage 2.
- **P5, no new bound.** Every decision is an exact orientation of input points or of arrangement points with the existing predicates; the proof lists
  the new call sites and confirms that no filter and no error bound is added; if a filter is added later it needs its own bound.

## 7. What it replaces and what it keeps

Keeps: the stack walk, the edge-plane labels and their aliases (now fewer: only boundary edges), the pair loop, the arrangement,
simplify, the certifying checker. Replaces: the "stack member = triangle" meaning and the "lowest triangle index decides" rule
(region membership and region rank); the clipping of flat edges in `intersect_coplanar`. Adds: region identification per mesh
(a union-find over the flat edges, once per input mesh, O(triangles)).

Library building blocks (searched first): `ExactPlanarSimplify` groups triangles by exact plane and orientation (the same key);
`ExactMeshArrangement.CanonicalPlane`, `Orient`, `clip_into`, `meets_only_at_shared`; the edge neighbour structure of `DMesh3`
(`GetTriNeighbourTris`) or the arrangement's own edge groups (`ExactMeshEdgeGroups`, a union-find with a deterministic root);
`ExactTriangulation2` (the exact CDT of the pieces); the coplanar walk of option A. The Clipper2 addon is a 2D polygon boolean on
integer coordinates: not usable for exact rational points. There is no code to take over.

## 8. Staged plan with a gate per stage

| stage | what | gate to go on |
|---|---|---|
| 0 | spike behind an internal flag: skip the clips of flat edges, nothing else (classification wrong); measure pieces and time on S, R and the box cases | pieces grow at most x2.3 per doubling and S at ring 481 takes at most 3 s (the zigzag probe says 0.6 s); else stop |
| 1 | region identification (exact planes, flat edges, union-find) with unit tests: box faces, fans, a fin, a non-manifold edge, two meshes | no change of any output when no region has more than one triangle: the existing exact suites bit for bit |
| 2 | stack members and rank by region; the walk with region keys; the output rule of obligation 3 | on S, R, plate and boxes, identical boxes: valid result (`MeshRobustRepair.NotCleanReason` empty), exact difference of old and new result empty both ways, the certifying checker certifies, invariance over `Similarity.All()`, reuse, determinism |
| 3 | measurement on the doubling series | S at ring 481 at most 3 s; the growth at most x2.5 per doubling; no regression on the cases without clusters |
| 4 | owner's decision on the default (flag on or off) and the release note: the triangulation of coplanar clusters differs | owner |

Stages 0 and 3 are measurements in a scratch run and in `benchmarks/`; each stage is a PR of its own, no stacked PRs.

**Fallback if the owner keeps the output.** Winding regions (option B) plus the parallel batches of simplify: about 16.7 s at ring
481 (an estimate on 4 cores), growth unchanged at about x6 per doubling, #1630 closed as a bounded constant factor. B needs the
obligation-3 proof of COPLANAR_PROPAGATION.md; the parallel simplify needs a bit-identical batch order and a review for the
allow-list.

### Stage 0 measured (2026-11-27, scratch spike, not merged)

The spike skips the constraint of every clip of a flat edge (two triangles of one mesh in the same exact plane, the edge traversed in opposite directions by the two
(consistent orientation, not an opposite normal), third corners strictly on opposite sides by the exact in-plane `Orient`); the pair is still clipped, so the coplanar relation is recorded. Stacks are not region aware
yet, so only pieces and time are meaningful. Union of a capped cylinder and a copy shifted by dx:

| case | ring | pieces before | pieces with the switch | Compute ms before / with |
| --- | --- | --- | --- | --- |
| S (2 ulps) | 121 | 29,808 | 2,184 | 930 / 771 |
| S | 241 | 117,168 | 4,344 (x1.99) | 6,185 / 555 |
| S | 481 | (27.5 s run) | 8,664 (x1.99) | 27,529 / 2,614 |
| R (0.25) | 61 | 6,064 | 1,128 | 204 / 165 |
| R | 121 | 22,480 | 2,232 (x1.98) | 948 / 319 |
| R | 241 | | 4,448 (x1.99) | / 847 |
| R | 481 | | 8,880 (x2.0) | / 2,236 |
| plate and 9 boxes | | 1,092 | 852 | 18 / 7 |

Gate (pieces at most x2.3 per doubling, ring 481 at most 3 s): met. The flat-edge test adds no predicate (exact `Orient` of input points as in
`meets_only_at_shared`). The spike was an internal switch with a wrong classification, so it is not merged; its patch is kept outside the repository.

### Stage 1 built (2026-11-27): region identification

`ExactMeshArrangement.RegionOf` (internal, in `mesh_ops/ExactMeshArrangementRegions.cs`, a partial of the arrangement; filled in `find_intersections` only
with the internal flag `BuildRegions`, null otherwise): per input triangle the lowest triangle index of its region, by a serial union-find over the flat
edges, a function of the triangles alone. Nothing uses it yet: the output is bit-identical with the flag on and off (tested). Unit tests: a grid in one plane
is one region and a bent grid two, a box has six regions of two triangles, two meshes never share a region, a neighbour that traverses the edge the same
way (a flipped one) or that folds over (same side) is not flat, a cylinder has two caps and one region per side quad, the regions are the same for every
power-of-two scale and when computed twice. (A non-manifold edge cannot occur: `DMesh3` does not hold one.) The file is in the determinism proof
scope and in the shard `stryker-mesh-arrangement-4`.

### Stage 2 built (2026-11-27): the rule behind `RegionClipping`

Internal switch `ExactMeshBoolean.RegionClipping` (off by default; `ExactMeshArrangement.RegionClipping` below it). With it on:

1. **Clips.** `intersect_coplanar` clips every edge of each triangle into the other as before and adds every clip as a segment. In `prepare_touched`, the segments
   that are clips of a flat edge of an *embedded* region become **ghosts**: not constraints (that is the whole saving), but their vertices are kept so that the
   triangles stay conforming: (a) a ghost's **crossings with the constraints** of the triangle (a proper crossing of the ghost and a constraint segment) are points of
   the triangle; (b) a ghost's **end on the interior of a constraint segment** is a point; (c) a ghost's end on a **side of the triangle that is not a flat edge of
   its own region** is a point (exact `Orient`). All three are decided by the constraint segment or the side, not by the triangle: every triangle that carries the same
   constraint segment (a boundary edge of a region of another layer, or the contact segment of a non-coplanar triangle) or the same side gets the same points from its
   own pair with the triangle that carries the flat edge. A first version (points only for (c), at clip time) was not conforming with three or more coplanar layers: a flat
   edge of C crossed a boundary edge f of B, B's triangle got the point on its side f, but the triangle of A that carries f as a constraint did not (review of #1725, 6
   inputs reproduced, now tests). Points on a flat side of the region are not added (both triangles of the region skip them alike; adding every end gave back the old
   29,808 pieces at ring 121). Crossings of two ghosts are not needed (neither is a constraint).
   **Embedded regions only.** A region is embedded, and its flat edges are ghosts, unless (a) two triangles of one mesh in one plane meet and are not neighbours: the pair
   loop marks both regions (`any` is true), and the pairs that share three corners; such a region overlaps itself or another region of its mesh (a self-overlapping prism:
   winding number 2 in the overlap). "Not neighbours" is the pair that `meets_only_at_shared` does not pre-decide, so it assumes `PreDecideCoplanar` (the default): with it
   off every pair of triangles that meet is clipped, and every region is marked not embedded (the old rule, as it should be). (b) The region contains a **culled**
   triangle (`CullOutsideA`, the default of Difference and Intersection): the boundary edges on a culled triangle are never paired, so a piece of another triangle could
   cross the region's real boundary and P1 would fail (found by the second review: certificate C2 on a Difference of three fine boxes). A region that is not embedded
   is clipped as before (no ghosts), counted per triangle in the stacks (`RegionKey` is the triangle), and its triangles keep points on every side (rule (c) above takes
   all sides of such a triangle, since its flat neighbour may be culled or marked alike). P1 and P2 below are for embedded regions; the others keep the old rule, so
   a `WindingPredicate` that reads exact winding numbers gives the same result as before (test).
2. **Stacks.** `coplanar_stack` is unchanged: it lists every triangle of another mesh that contains the piece's centroid, ascending, and the piece is output from
   the first. The members are triangles of other meshes, and all triangles of a mesh come before those of the next, so the region of the lowest rank is the
   lowest mesh's: the old rule and the rank by region are the same (a region is inside one mesh), and the code keeps the old one.
3. **One crossing per region.** A centroid on a flat edge of a region is in two triangles of it. The windings behind the piece add one crossing per region
   (`region_listed_before`); the ray of `front_crossings` skips every triangle in the list, as before.
4. The stack walk is not used (`RecordEdgeLines` and `walked_sources` are off with the switch): the pieces are linear, the scan is not cubic any more.

Proofs (P1 to P5 of section 6; "region" is as in section 4):

- **P1, membership.** (Embedded regions, none of whose triangles is culled; others are clipped as before.) Let R be a region of mesh B and p a piece of a triangle T of mesh A (coplanar). Every boundary edge of R meeting T is clipped into T (the
  pair of T with the triangle that carries the edge is a candidate pair, `any` is true when the clip is not empty, and the segment is added since the edge is
  not flat). So the interior of p, which is a face of the arrangement of T, meets no boundary edge of R; as it is connected, it is inside R or disjoint from the
  interior of R. The centroid is interior to p, hence in the closed R iff p is, and then it is in at least one triangle of R, which `coplanar_stack` finds
  (`inside_coplanar` is the closed containment, exact). A piece that is inside R but whose centroid is on a flat edge of R is in two triangles of R: P2.
- **P2, one entry per region.** The triangles of R are in one plane with consistent orientation and are joined through edges whose third corners are on opposite
  sides, so their interiors are disjoint; a point of the plane is in at most two triangles of R, both only on a flat edge. `region_listed_before` counts the first
  triangle of each region in the list only, so a stack contributes one crossing per region, the sign from the normal of the first triangle, which is the
  region's normal (same plane, same orientation).
- **P3, the partition of an overlap.** Two regions RA, RB of different meshes overlap in a set that both partition into pieces (the pieces of the triangles of RA
  cover RA, and likewise RB). By P1 each piece of RA inside RB has the stack [source, a triangle of RB]; the piece is output iff its source is lower than the
  member, i.e. iff mesh A is below mesh B. So the overlap is covered by the pieces of exactly one region (the lower mesh's), and the pieces of the other region
  inside it are copies that are not output; the pieces of either outside the overlap have no such member and are output. With several meshes the first triangle
  of the stack is the lowest mesh's, as before.
- **P4, equal surface.** The old rule outputs, for each point of the plane, the pieces of the lowest mesh covering it, with the crossings of every triangle that
  contains the piece's centroid (one per mesh and orientation at a point not on an edge); the new rule outputs the same sets (P3) and the same crossings (P1, P2).
  Both therefore classify every point of the plane alike; only the cut of the pieces differs. The test is exact: the difference of the two results is empty both
  ways (`ExactMeshBooleanRegionClippingTests`).
- **P5, no new predicate or bound.** The flat test (`flat_edge`) uses exact `ExactPredicates.Orient3d` (two non-degenerate triangles sharing edge `a-b` lie in one exact plane iff `Orient3d(a, b, c, d) == 0`) plus exact `Orient` of input points (as `meets_only_at_shared`); `on_boundary` is `Orient` of an arrangement point against input corners (the existing predicate, the same call as `clip_into` makes). No filter and no error bound is added.

Mutant of the one-crossing rule in `label_sheets` (the second dedupe site): equivalent because the site cannot be reached with two triangles of one region in a stack: a representative's source is the lowest stack entry and the stack holds no other triangle of its region (same-mesh coplanar entries exist only for regions that are not embedded, which are keyed per triangle). The first site is killed by a test with a predicate that reads the exact winding. The ghosts are not sorted (stage 3): `ghost_points` only adds points to a set that `touched_points` sorts, so the order of the ghosts (the pair loop's) changes nothing.

Checker: the certifying checker (`BooleanCertificate`) is extended for `RegionClipping`: its own regions (not embedded ones as singletons, found by an exact overlap test of the triangles of one mesh in a plane) (flat edge = two triangles of one mesh in one exact plane
with their third corners on opposite sides), the stack by region (a centroid on flat edges only is inside, on a boundary edge of a region is an error as before), and
C2's straddle test against the boundary edges of the regions only (an exact segment against the open piece, by the signs of the forms). It does not use the arrangement.

### Stage 3 measured (2026-11-27)

[benchmarks/CoplanarRegionClipping](../../benchmarks/CoplanarRegionClipping/README.md) has the doubling series (S and R, ring 61 to 961, old rule up to 241) and a case
without a coplanar cluster (13 ms against 12 ms, the same pieces and triangles). Against the gate of stage 3:

- **S at ring 481 at most 3 s: met**, 1.4 s warm (27.5 s before; 3.2 s on the first run of a process with the JIT). R: 0.8 s.
- **Growth at most x2.5 per doubling: NOT MET (stated plainly; decided 2026-11-27 to accept the measurement).** Pieces are x2.0, the time x2.6 / x2.9 / x3.8 on S (ring 241 to 961) and x3.0 / x4.4 / x3.2 on R. The cause is the
  pair stage: the intersecting coplanar pairs are x3.9 per doubling because the 2 ulp shift makes every thin wedge of one fan cross about half of the wedges of the
  other at the common centre (genuinely, not a box artefact), and each pair is clipped six times and recorded. Ring 961: 5.3 s (S).
- **No regression without clusters: met** (13 ms against 12 ms).
- **Upper bound for a linear pair stage** (open item, not built; roadmap/exact-boolean.md): a probe that clips only the pairs of neighbouring wedges (the results are invalid, only
  the time is meaningful) takes S ring 481 in 0.47 s instead of 1.40 s and ring 961 in 1.34 s instead of 5.27 s: the coplanar pair stage (pairs, clipping, recording, ghosts)
  is about 0.93 s of 1.40 s (two thirds) at ring 481 and 3.9 s of 5.3 s (three quarters) at ring 961; with it linear the time would grow x1.4 and x2.9 per doubling (the
  rest is the box search and the exact tests of the 351k and 1.39M candidate pairs, still quadratic in count). Option (1) of the PR, stacks by spatial query and no clipping of the
  pairs that cannot cut, is what it would build; decided 2026-11-27 not to build it now.
- One cost found on the way and removed: the sort of the ghosts in `prepare_touched` (the defensive sort of the second review round) was 600 ms of 1.7 s at ring 481 for
  no effect (`ghost_points` only adds points to a set that `touched_points` sorts), so it is gone; the equivalent mutant is the same: no sort of the ghosts at all.

### Stage 4: the owner's decision (2026-11-27) and its first PR, the corpus gate

The owner decided that `RegionClipping` becomes the default after a corpus run. First PR: the comparison, flag on against off, no default change. It is
`benchmarks/BooleanComparison` `region-compare` (rows from `RegionClippingCompare`), the test `RegionClippingCorpusTests` and the workflow
`.github/workflows/region-clipping-corpus.yml`; the gate per case is the same Status, the same `NotCleanReason`, the exact difference empty both ways, and the certificate
with the switch on; the time with and without is reported. Second PR, only if the gate is clean: the default switches to on (the flag stays as an opt-out), the pins and
hashes move with a reason each, and a release note says "the triangulation of coplanar clusters differs; same surface".

### Stage 4 part 2: the default switch (2026-11-28)

`ExactMeshBoolean.RegionClipping` is on by default (`internal`, the opt-out stays: `RegionClipping = false`). What moved with it:

- **Regions are built lean**: only for triangles in a candidate pair (`needed`), and `flat_edge` checks coplanarity via filtered `ExactPredicates.Orient3d(a, b, c, d) == 0`
  (no `BigInteger` work in `flat_edge` on non-coplanar edges and no work outside `needed`). `#1744` originally gated eligibility on `shared[rep[ti]] >= 2` (`rep` equality) to
  avoid `BigInteger` `same_plane` on non-coplanar inputs; the `4B-0` follow-up below replaced that with `build_regions(needed)` + `ExactPredicates.Orient3d`
  (`dotnet run --project benchmarks/CoplanarRegionClipping -c Release -- --rings 61,121 --reps 3`, 2 cores: crossing spheres 30/60/120 `91/305/1354 ms` before vs `89/292/1158 ms` after; `planes` `1/6/14 ms` vs `1/6/12 ms`).
- **Two consumers of the stacks became region-aware** (found by the suite with the default on): the contact regions of `BooleanVolumeGradient` (a piece with its centroid on a
  flat edge listed two triangles of one region: one contact region of area 0.25 came out as two of 0.125) and the fast generalized winding number in front of a piece
  (`front_generalized_winding` counted the +-1/2 of a region twice: the intersection of two coplanar boxes through `ForceGeneralizedWinding` was open with 15 boundary edges).
  Both are pinned by existing tests that fail on the old code of this branch (`GeneralizedWinding_MatchesExactForClosedMeshes` with the mutation: the dedup off, red).
- **Pins**: tests that compare the old rule's mechanics (coplanar walk, certificate fan and box tree tests, certificate file round trip: the file format has no regions) set
  `RegionClipping = false` explicitly; `GeneralizedWinding_MatchesExactForClosedMeshes` compares triangle counts with the old rule (the exact path culls, the generalized does not,
  and the triangulations can then differ) and the volumes with the default.
- **Correction (review of #1744)**: an earlier text of this PR said the flush-box intersection goes from 12 to 21 triangles. The 21 was the open result of the
  winding bug above; with the fix it is 12 closed, equal to the old rule. Measured counts with regions are equal or lower (fine boxes 5 per edge, offset (0.3, 0.2): union 312
  against 324, intersection 160 against 172; 7 per edge, offset (0.3, 0.1): 596 against 676); `TheDefaultIsOn_AndShowsInTheTriangulationOfOffsetFineBoxes` pins the default with the
  first case. The walk is off with regions, so a larger count in another case is not excluded.
- **Exact lean regions (follow-up to #1744, `4B-0`)**: `#1744`'s initial `rep`-equality test skipped joins on equal planes split by `round_key`, overflowing `MaxPlaneCandidates = 8` in one bucket (making `RegionOf` order-dependent), or having non-finite `PlaneApprox` under mixed exponents. `build_regions(needed)` now tests coplanarity directly in `flat_edge` via `ExactPredicates.Orient3d(a, b, c, d) == 0` (two non-degenerate triangles sharing edge `a-b` lie in one exact plane iff `Orient3d == 0`): filtered double on non-coplanar edges with exact adaptive fallback, no `BigInteger` work in `flat_edge` on non-coplanar edges, and independent of `plane_bucket`, `round_key`, `MaxPlaneCandidates`, and triangle order for edges shared by at most two triangles of one mesh (manifold inputs; `ExactMeshArrangementRegionTests`).
- **Certificate files**: a certificate file (`CertificateFile`, format R version 2) of a region-clipped result is checked stand-alone: the header flags carry `RegionClipping` (bit 1), and the checker applies the region rule (C2 straddle) when it is set. A version 1 file is read as `RegionClipping = false`; tampering the flag off on a region-clipped certificate is rejected (`CertificateFileTests`).

Cost of the `#1744` switch on procedural inputs of the corpus's sizes (`dotnet run --project benchmarks/CoplanarRegionClipping -c Release`, 4 cores, median of 3, ms; phases of the last run):

| case | triangles | ms off | ms on | on / off | planes off / on | intersect off / on | merge off / on | classification off / on | assembly off / on |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| two spheres crossing (no coplanar face), 30 per edge | 20184 | 47 | 46 | x0.98 | 1 / 1 | 1 / 1 | 2 / 2 | 3 / 4 | 8 / 8 |
| two spheres crossing (no coplanar face), 60 per edge | 83544 | 148 | 141 | x0.95 | 1 / 2 | 2 / 2 | 8 / 7 | 11 / 9 | 25 / 33 |
| two spheres crossing (no coplanar face), 120 per edge | 339864 | 540 | 535 | x0.99 | 5 / 17 | 5 / 10 | 25 / 22 | 40 / 39 | 120 / 122 |
| two grid boxes, face contact, 30 per edge | 20184 | 302 | 110 | x0.36 | 2 / 4 | 26 / 31 | 17 / 6 | 159 / 20 | 9 / 9 |
| two grid boxes, face contact, 60 per edge | 83544 | 1453 | 540 | x0.37 | 13 / 16 | 184 / 147 | 82 / 27 | 690 / 177 | 39 / 29 |
| two grid boxes, face contact, 120 per edge | 339864 | 5700 | 2467 | x0.43 | 96 / 65 | 649 / 750 | 705 / 237 | 2509 / 611 | 191 / 173 |
| two grid boxes overlapping, faces flush, 30 per edge | 20184 | 461 | 163 | x0.35 | 5 / 12 | 33 / 57 | 20 / 6 | 170 / 19 | 69 / 15 |
| two grid boxes overlapping, faces flush, 60 per edge | 83544 | 1668 | 728 | x0.44 | 17 / 26 | 203 / 172 | 217 / 135 | 632 / 178 | 269 / 40 |
| two grid boxes overlapping, faces flush, 120 per edge | 339864 | 7094 | 3007 | x0.42 | 63 / 91 | 1270 / 1257 | 733 / 235 | 2299 / 561 | 1088 / 218 |
| two capped cylinders, shifted by 0.25 (fans) | 1920 | 1062 | 220 | x0.21 | 1 / 1 | 122 / 104 | 58 / 67 | 486 / 15 | 231 / 7 |

Without a coplanar cluster the switch costs nothing measurable (spheres, perpendicular cylinders: 11 against 10 ms); with face contact it is x0.2-0.45 of the old time, the saving
in the classification and the merge. Where the corpus run still shows slower medians, the planes phase (x1.3-3 in the table: the regions of the clustered inputs) is the first suspect.

## 9. Prior art (papers only; no code read)

- G. Bernstein, D. Fussell, *Fast, Exact, Linear Booleans*, Computer Graphics Forum 28(5), 1269-1278, 2009 (Eurographics SGP): exact BSP
  booleans on planar polygons.
- J. Nehring-Wirxel, P. Trettner, L. Kobbelt, *Fast Exact Booleans for Iterated CSG using Octree-Embedded BSPs*, Computer-Aided
  Design 135, 103015, 2021: plane-based exact geometry with integer arithmetic, a BSP in each octree cell.
- Q. Zhou, E. Grinspun, D. Zorin, A. Jacobson, *Mesh Arrangements for Solid Geometry*, ACM TOG 35(4), 2016 (SIGGRAPH): exact
  arrangement of triangle meshes, the base of this library's arrangement.
- G. Cherchi, M. Livesu, R. Scateni, M. Attene, *Fast and Robust Mesh Arrangements using Floating-Point Arithmetic*, ACM TOG 39(6), 2020
  (SIGGRAPH Asia): arrangement without computing intersection coordinates (indirect predicates).
- F. Martinez, A. J. Rueda, F. R. Feito, *A new algorithm for computing Boolean operations on polygons*, Computers & Geosciences
  35(6), 1177-1185, 2009: output-sensitive 2D polygon booleans in O((n + k) log n), n edges, k intersections: the size that E' gives
  the cap overlay.
- R. Seidel, *A simple and fast incremental randomized algorithm for computing trapezoidal decompositions and for triangulating polygons*,
  Computational Geometry: Theory and Applications 1(1), 51-64, 1991 (also de Berg et al., *Computational Geometry*, Ch. 6): **expected**
  O(n log n) build, O(n) space, and **expected** O(log n) exact point location in an arbitrary planar subdivision (including fans with
  high-degree vertices). *(To be added to `docs/sources/` when Stage 5 code lands.)*
- O. Devillers, S. Pion, M. Teillaud, *Walking in a triangulation*, International Journal of Foundations of Computer Science 13(2), 181-199,
  2002: exact orientation-based straight-line walks across adjacent triangles of a planar triangulation. *(To be added to `docs/sources/`
  when Stage 5 code lands.)*

The statement that polygon- or plane-based pipelines keep coplanar faces together while triangle-based arrangements (this library,
and the arrangement papers above) split triangle by triangle is the author's reading of the designs, not a claim of these papers
about coplanar fans; the numbers of sections 1 to 3 are this library's.

---

## 10. Stage 5 (`4B-1`): Output-sensitive coplanar pair stage and 3+ layer conformity proof (revised design, 2026-12-01)

- **Status:** **Design revision addressing PR `#2052` independent review (B1–B4, S1–S7, N1–N5) — awaiting re-review and owner approval
  before any code.** No library code is changed here; per the approved speed program (`#2032`), implementation starts only after PR `#2017`
  (`feat/exact-mesh-partition-2b`) merges. Refs `#1630`.
- **Output contract (owner 2026-12-01):** **Bit-identical mesh output (`ExactMeshBoolean.Result`) to current `RegionClipping = true` by
  default.** Observable diagnostic pair counts (`CandidatePairs`, `IntersectingPairs`, `PreDecidedPairs`, `CandidatePairList`) intentionally
  shrink (section 10.5 P6), while `SelfIntersectingPairs` (which drives `ExactMeshBoolean.Embedded`) stays exact. As proved in section 10.5
  (P1–P2), bit-identical mesh output **does not force O(n^2) work**, even with 3+ coplanar layers, small embedded regions, self-intersection
  cuts, and single-point flat-edge contacts.

### 10.1 Fresh Phase 0 profile (`master` `a9f483d5`) and the quadratic terms

Measured on `master` `a9f483d5` (**2 vCPUs**, Intel Xeon 2.30 GHz, **`DOTNET_TieredPGO=0`**, `RegionClipping = true`, single warm run for
phase breakdown; median of 3 warm runs for `CoplanarRegionClipping` `SizeCases`). **Condition note (N1):** Section 8 and the 10.6 acceptance
gates use **4 cores** (where S ring 481 is `1,401 ms` vs `4,064 ms` on this 2-vCPU container); pair counts (`351,368` / `1,393,928`) and
phase shares are directly comparable, while absolute times are 2-vCPU numbers:

| Case (2 vCPUs) | Ring | Total ms | `pairs` | `planes` | `intersect` | `merge` | `tri` | `classify` | `assembly` | `rounding` | Candidate pairs | Intersecting pairs |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| S (2 ulps) | 241 | 1,561 | 159 | 12 | 1,151 | 35 | 24 | 47 | 18 | 109 | 89,288 | 31,450 |
| S (2 ulps) | 481 | 4,064 | 325 | 7 | 3,070 | 146 | 48 | 135 | 37 | 288 | 351,368 | 120,490 |
| S (2 ulps) | 961 | **15,893** | **1,272** | 29 | **12,587** | **574** | 100 | **449** | 116 | **758** | 1,393,928 | 471,370 |
| R (0.25) | 241 | 549 | 70 | 4 | 350 | 30 | 9 | 62 | 14 | 6 | 77,856 | 23,614 |
| R (0.25) | 481 | 2,066 | 281 | 7 | 1,432 | 101 | 17 | 173 | 37 | 10 | 306,336 | 88,870 |
| R (0.25) | 961 | **7,761** | **1,119** | 21 | **5,512** | **381** | 50 | **516** | 139 | 15 | 1,210,632 | 344,354 |

On general coplanar CAD inputs (`CoplanarRegionClipping` `SizeCases`, 339,864 triangles, 2 vCPUs, median of 3):
- Two grid boxes, face contact, 120/edge: `5,445 ms` total, `intersections.intersect` = **`1,772 ms` (32.5 %)**.
- Two grid boxes overlapping, faces flush, 120/edge: `6,858 ms` total, `intersections.intersect` = **`2,687 ms` (39.2 %)**.
- Control (two spheres crossing, 120/edge, no coplanar faces): `1,383 ms` total, `intersections.intersect` = `18 ms` (`1.3 %`).

**Why replacing `intersect_coplanar` alone misses the `<= x2.5` doubling gate.** Four arrangement/classification phases grow quadratically
(`x3.0`–`x4.1` per doubling), plus a fifth superlinear term in `rounding` on Case S:
1. **`intersections.intersect`** (`12,587 ms`, **79.2 %** of S at ring 961; `x4.10`): clips all 6 edges of all 471,370 intersecting coplanar
   pairs, creating O(n^2) ghost segments and O(n^2) flat-vs-flat implicit crossings that `prepare_touched` later discards.
2. **`intersections.pairs`** (`1,272 ms`, **8.0 %** of S / **14.4 %** of R at ring 961; `x3.91`–`x3.98`): both cross-mesh `candidates`
   (1,393,928 coplanar triangle pairs tested by `separated`) and same-mesh `self_pairs` (within each n-wedge cap fan, all n boxes contain
   the apex and run O(n^2) `touch_only` tests). Leaving `pairs` quadratic leaves `1,272 + 758 = 2,030 ms` at ring 961 vs `325 + 288 =
   613 ms` at ring 481 (**`x3.31`** growth), missing `<= x2.5`.
3. **`merge`** (`574 ms`, **3.6 %** of S; `x3.93`): merges the O(n^2) temporary implicit points created by flat-edge clips before
   `prepare_touched` drops the ghosts.
4. **`classification`** (`449 ms` S / `516 ms` R; `x3.33` / `x2.98`): `coplanar_stack` scans `T.Coplanar`, which holds O(n) coplanar wedges
   per cap triangle across O(n) output pieces = O(n^2) box and exact containment tests.
5. **`rounding` on Case S (S7):** On Case R (`0.25` shift), rounding stays negligible (`6 -> 10 -> 15 ms`, `x1.50`). On Case S (2-ulp
   shift), rounding grows **`x2.64` / `x2.63`** (`109 -> 288 -> 758 ms` on 2 vCPUs) because the 2-ulp shifted cap creates O(n) near-slivers
   incident to the degree-n cap apexes `cA`/`cB` (whose boxes overlap edits in `near`). Stage 5 targets the arrangement and classification
   (`15.1 s` of `15.9 s` at ring 961 on 2 vCPUs) and does **not** touch `MeshRoundingRepair`; once Stage 5 brings arrangement + classification
   to O(n log n), `rounding` will become a significant fraction of Case S at ring 961, so the 10.6 gate measures both **arrangement +
   classification** growth and **end-to-end** growth on 4 cores.

---

### 10.2 Architecture: Region-Proxy 3D BVH + Exact 2D Coplanar Plane Arrangement

#### Critical separation of concerns (fixes B1, B2, S4, S5)

1. **Culled triangles (`Culled[ti] == true`) are excluded everywhere (S5):** Matches `ExactMeshArrangement.cs:2471, 2480`. Culled triangles
   are skipped in coarse region building, never proxied, never placed in `E(Pi)` or `S_nonemb(Pi)`, and never contribute edges to `B(Pi)`.
   Any edge of a non-culled triangle shared with a culled triangle stays a non-flat boundary edge (identical to today's
   `build_regions(needed)`).
2. **Globally certified proxies vs fallback to exact legacy `needed` regions (B1):**
   - Stage 5 builds **coarse** coplanar components `coarseReg` over non-culled, non-degenerate triangles of each mesh `m` on each exact
     plane `Pi`, and runs **Theorem E1** (section 10.3) per `(mesh m, exact plane Pi)` over **all** non-culled, non-degenerate triangles of
     `m` on `Pi`.
   - **Whole-plane fallback rule for `(m, Pi)`:** If Theorem E1 **passes** for `(m, Pi)` (meaning NO two triangles of `m` on `Pi` have any
     same-mesh coplanar non-`touch_only` overlap, T-junction, duplicate triangle, or non-manifold welded edge), then **every** coplanar
     component of `m` on `Pi` is globally certified embedded (`planeEmbedded[m, Pi] = true`)!
   - If Theorem E1 **fails** for `(m, Pi)` (e.g., `Spiral()`'s top face with a small box resting far from the overlap — **B1 counterexample**),
     then **ZERO** triangles of `(m, Pi)` are proxied: every triangle of `(m, Pi)` stays an individual triangle leaf in `proxyTree[m]`, goes
     through the exact existing `candidates` + `self_pairs` + `needed` + `build_regions(needed)` + `intersect_coplanar` path, and reproduces
     today's `RegionOf` and `regionClipped` **100 % identically**!
   - Why this solves B1 completely (Lemma B1 in section 10.5 P2): inside a certified embedded `(m, Pi)`, any edge separating a `needed`
     triangle `T_in` from a non-`needed` triangle `T_out` cannot be met by any external triangle (otherwise `T_out` would itself be `needed`),
     so coarse regions inside a certified `(m, Pi)` produce the exact same segments, points, and stacks as `build_regions(needed)`.
3. **Proxy threshold `K_min` is decoupled from embedded flat-edge status (B2):**
   - A certified `(m, Pi)` with `planeEmbedded[m, Pi] == true` may contain both *large* components (`|R| >= K_min`, `K_min = 4`) and *small*
     components (`1 <= |R| < K_min`, e.g., a 2-triangle box top face).
   - **Only large components (`|R| >= K_min`) are collapsed into single proxy boxes in `proxyTree[m]`** (and if a mesh `m` has no large
     certified components, `proxyTree[m] = Trees[m]` with zero extra build).
   - **ALL components of a certified `(m, Pi)` — regardless of size (`|R| >= 1`) — belong to `E(m, Pi)`**: their flat edges `F(m, Pi)` are
     **ALWAYS** treated as flat (ghosts, NEVER added to `B(Pi)` as real constraints!) and only their boundary edges `∂E(m, Pi)` enter
     `B(Pi)`! This fixes B2 completely (a 2-triangle box face coplanar on a fan cap keeps its diagonal flat, identical to today).
4. **One combined 2D structure per `(mesh m, plane Pi)` (fixes S1's `Θ(n)` strip-region blowup):**
   - Because Theorem E1 certifies that **all** components of `E(m, Pi)` on a certified `(m, Pi)` are pairwise disjoint, Stage 5 builds **ONE**
     `TrapMap(m, Pi)` and **ONE** `bdTree(m, Pi)` per certified `(m, Pi)` (covering all triangles and boundary edges of `m` on `Pi`), rather
     than one structure per region component. Therefore on any active plane `Pi`, the number of `TrapMap` structures is at most
     `L_Pi <= Meshes.Count`, independent of how many disconnected coplanar strips mesh `m` has on `Pi`.

#### Pipeline order inside `ExactMeshArrangement.find_intersections`

1. **Per-triangle trees & culling (unchanged):** Build `Trees[m]` (O(n log n), kept for winding rays and `cull`) and run `cull(boxes, trees)`.
2. **Coarse coplanar components (non-culled, non-degenerate):** Scan shared edges of non-culled, non-degenerate triangles per mesh using
   existing exact `flat_edge` (`ExactPredicates.Orient3d(a, b, c, d) == 0` + `Orient == -1`, respecting `PreserveTriangleGroups`). Also
   record any welded edge key `{a, b}` shared by `>= 3` triangles of one mesh on the same plane (`multiEdge[m]`, S6).
   - **Zero-overhead fast path:** If no mesh has any component with `|R| >= K_min`, skip Stage 5 entirely and run the exact existing
     `find_intersections` path (zero extra work on spheres and curved T6 models).
3. **Exact plane grouping & canonical plane reference (order-independent, S2):**
   - For every triangle of any mesh that belongs to a component of size `>= 2` (or shares a mesh box with another mesh's large component),
     group by exact normalized integer plane `(a, b, c, d)` (divided by `gcd`, first nonzero normal component positive; computed once per
     component via its representative triangle, plus per-triangle only for candidate singletons whose box meets a large component's plane
     box).
   - Assign **one canonical reference triangle `refTri(Pi)`** per plane `Pi` (lowest triangle index on `Pi`, normalized to `Pi`'s canonical
     positive normal `+N`) and **one canonical projection axis `axis(Pi)`** (largest component of `+N`) so every 2D predicate on `Pi` uses
     a single consistent orientation even when two meshes meet face-to-face with opposite 3D normals (S2).
   - *(Note N4: `CanonicalPlane` / `planeRep` for implicit point construction can either keep today's `planeRep` untouched — zero change to
     `CanonicalPlane` keys! — or use the exact plane rep; keeping today's `planeRep` avoids touching `CanonicalPlane` at all, and Commit 1/3
     adds a test verifying `ExactMeshBoolean.Result` is independent of `CanonicalPlane` provenance.)*
4. **Sufficient planar embedding certificate (Theorem E1, section 10.3):**
   - For each `(mesh m, plane Pi)` on a plane that has at least one component of size `>= K_min` (across any mesh), run Theorem E1 over ALL
     non-culled, non-degenerate triangles of `m` on `Pi`.
   - If E1 passes: `planeEmbedded[m, Pi] = true`, every triangle of `(m, Pi)` belongs to `E(m, Pi)`, and its components with `|R| >= K_min`
     become proxy leaves in `proxyTree[m]`.
   - If E1 fails: `planeEmbedded[m, Pi] = false`, zero triangles of `(m, Pi)` are proxied (all stay individual triangle leaves in
     `proxyTree[m]`), and if another mesh `m'` HAS a certified proxy on `Pi`, the non-culled triangles of `(m, Pi)` are registered in
     `S_nonemb(Pi)` (with their own legacy `needed` + `build_regions(needed)` + same-mesh `self_pairs` running unchanged!).
5. **Region-Proxy 3D BVH (`proxyTree[m]`):**
   - For any mesh `m` with at least one certified proxy component (`planeEmbedded[m, Pi] == true` and `|R| >= K_min`): build `proxyTree[m]`
     with 1 box `Box(R)` per certified proxy `R` and 1 box per remaining non-culled triangle of `m`. For all other meshes,
     `proxyTree[m] = Trees[m]`.
6. **Proxy pair search (`intersections.pairs` on `proxyTree`):**
   - **Same-mesh `self_pairs` on `proxyTree[m]`:**
     - `(R, R)` or `(R, R')` or `(R, U)` where both sides lie on the **same certified `(m, Pi)`** (`planeEmbedded[m, Pi] == true`): **skipped**
       — Theorem E1 already certified that EVERY pair of triangles of `m` on `Pi` is disjoint or `meets_only_at_shared` (`touch_only == true`,
       so `SelfIntersectingPairs` contribution is provably **0**, resolving S3 & S4!).
     - `(R, W)` (non-coplanar triangle `W` of mesh `m`) and `(R, R')` (non-coplanar proxy `R'` of mesh `m`): handled by the non-coplanar
       proxy routine below, which checks `touch_only(T, W)` on every visited triangle `T in R` and increments `SelfIntersectingPairs`
       identically to today!
     - `(T, U)` (two individual triangles not both on the same certified `(m, Pi)`): unchanged `touch_only` path (exact same
       `SelfIntersectingPairs`!).
   - **Cross-mesh `candidates` between `proxyTree[ma]` and `proxyTree[mb]`:**
     - `(R_A, R_B)` on the **same exact plane `Pi`**: mark `Pi` active (1 region pair instead of O(n^2) triangle pairs).
     - `(R_A, U)` where `U` is a coplanar individual triangle on `Pi`:
       - If `U` belongs to a certified small component `planeEmbedded[mb, Pi] == true` (`|R_U| < K_min`): mark `Pi` active (`U` is already in
         `E(mb, Pi)` — its flat edges stay flat, B2!).
       - If `U` belongs to a non-embedded `(mb, Pi)` (`planeEmbedded[mb, Pi] == false`): mark `Pi` active, record `U in S_nonemb(Pi)`, and
         query the existing per-triangle tree `Trees[ma]` with an early-exit overlap check (`trees[ma].Any(boxes[U], kb => kb in R_A &&
         !separated(T_A, U))`, O(log n) — zero cost on clean inputs where E1 passes) to set `needed[U]` identically to today's `candidates`,
         even if `U` sits inside an empty notch of `Box(R_A)`.
     - `(R_A, W)` where `W` is **not** coplanar with `Pi(R_A)`: compute `sW[k] = Orient3d(r0, r1, r2, W.v[k])`. If strictly same sign,
       return in O(1). Otherwise `s = W ∩ Pi(R_A)` is a single point `{p}` or segment `[p, q]`; walk `s` through `E(ma, Pi)` using the
       **closed-set visit rule** (section 10.4, B3), running standard `intersect(ti, wi)` on each visited triangle `T in R_A` (for same-mesh
       `W`, applying `touch_only(T, W)` and counting `SelfIntersectingPairs` identically). If `Pi(R_A)` is an active coplanar plane, add
       `s` to `B(Pi)` (regardless of whether `M(W) == ma` or `M(W) != ma` — **fixes B4**!).
     - `(R_A, R_B)` on **two different planes `Pi_A != Pi_B`**: intersect the line `L = Pi_A ∩ Pi_B` with `E(ma, Pi_A)` and `E(mb, Pi_B)`
       (section 10.4 N3 handling of tangent vertices and collinear flat edges) to obtain exact overlap segments/points, walk each through
       both regions using the closed-set visit rule, run standard `intersect(ti, ui)` on visited pairs, and add non-empty cuts on active
       coplanar planes to `B(Pi_A)` / `B(Pi_B)` (including same-mesh cuts, B4).
     - `(T, U)` (two individual triangles not handled by a coplanar proxy pair): unchanged `separated` + `intersect` path.
7. **Legacy `build_regions(needed)` and legacy triangle pairs for non-embedded `(m, Pi)`:** For any `(m, Pi)` with
   `planeEmbedded[m, Pi] == false`, run today's exact `build_regions(needed)` over its triangles (using the exact `needed` flags from Step 6,
   **fixing B1**!) and execute all legacy triangle-level pairs involving those triangles (including same-mesh `self_pairs` and
   non-embedded-vs-non-embedded pairs), finalizing `regionClipped[r]` for every sub-region of `S_nonemb(Pi)` before Step 8 runs.
8. **Exact 2D coplanar plane arrangement (section 10.4):** Run Pass 2A, Pass 2B, and Pass 2C on every active coplanar plane `Pi`.
9. **Region-aware `coplanar_stack` in `ExactMeshBoolean` (section 10.5 P3, fixes S4):** For **EVERY** source triangle `T` on an active
   coplanar plane `Pi` — **both** embedded sources (`T in E(m, Pi)`) **and** non-embedded/small sources (`T in S_nonemb(Pi)`)! — query
   `TrapMap(m', Pi)` for every OTHER mesh `m' != M(T)` that has `planeEmbedded[m', Pi] == true`, AND scan `T.Coplanar` for any non-embedded
   coplanar partners on `Pi`. Merge and sort ascending.

---

### 10.3 Theorem E1: Exact O(n log n) Sufficient Planar Embedding Certificate (revised per S6)

**Statement (Sufficient Certificate against `intersect_coplanar`'s marking rule).**
Let `m` be one input mesh, `Pi` an exact plane with canonical reference triangle `refTri(Pi)` and positive 2D projection orientation, and
let `U` be the set of all non-culled, non-degenerate triangles of `m` on `Pi`, partitioned into components `R_1, ..., R_q` joined across
`flat_edge`. If all five conditions hold:

0. **No non-manifold welded edges (S6):** No undirected edge key `{a, b}` (by welded input point ID) occurs in `>= 3` triangles of `U`.
   *(Equivalently: every edge in `U` belongs to 1 triangle — a boundary edge in `E_bd` — or to 2 triangles — either a `flat_edge` or a
   non-flat fold/same-direction edge; a fold/same-direction edge is rejected by condition (2)/(3).)*
1. **Interior vertices have link winding number `+1`:** For every interior vertex `v` of `U` (every edge of `U` incident to `v` is a flat
   edge): the triangles of `U` at `v` form a single closed cycle (verified from flat-edge adjacency) and the positively normalized link
   polygon around `v` has exact winding number `+1` about `v` (O(deg(v)) exact `Orient` tests against a fixed ray from `v`; rules out
   `2 pi k`, `k >= 2` branch wraps).
2. **Boundary vertices have non-overlapping wedges:** For every vertex `v` incident to at least one edge of `E_bd` (every non-flat edge of
   `U`), sort all incident open triangle wedges of `U` around `v` in exact CCW angular order (`Orient` using `refTri(Pi)`, O(deg(v) log
   deg(v))) and verify that consecutive open wedges are strictly disjoint (rejects identical-corner triangles, overlapping wedges, and
   folded-over edges where both triangles lie on the same side of a shared edge). *(This sorted angular fan around every vertex `v` is also
   retained for O(log deg(v)) vertex-pass-through walks, S1!)*
3. **Boundary edges are pairwise interior-disjoint and T-junction-free:** Using a 2D box tree (conservative double AABBs of input vertices)
   over `E_bd`, verify by exact `Orient` that no two distinct edges of `E_bd` cross properly, no edge contains a vertex of another edge in
   its open interior (which rejects T-junctions!), and no two edges share both endpoints.
4. **Unsigned covering degree is in `{0, 1}`:** Form `E_bd+` by orienting every triangle of `U` positively in `refTri(Pi)`'s 2D projection
   (reversing boundary edge directions of any component whose 3D normal opposes `+N`, so every triangle of `U` contributes strictly `+1` and
   opposite-normal sheets on `Pi` can never cancel). For one directed edge `e` of each closed boundary loop of `E_bd+`, verify that the
   exact right-side limit `d_right(e) = lim_{eps -> 0+} W(E_bd+, midpoint(e) + eps * n_right(e))` equals `0` (hence `d_left(e) = 1`).

**Then:** For **every** pair of distinct triangles `(T, V)` in `U`:
- `same_corners(T, V)` is `false`, AND
- either `T ∩ V == ∅` or `meets_only_at_shared(T, V)` is `true` (so `touch_only(T, V)` is `true`, `SelfIntersectingPairs` gets `0` pairs
  from `U x U`, and `intersect_coplanar` would never mark any region of `U` non-embedded).

**Proof (Sufficiency — note why it is strictly sufficient, not "iff", S6).**
- *Why not "iff":* Two triangles of `U` meeting at a T-junction (a vertex of `V` in the open interior of an edge of `T`) are interior-disjoint
  (injective on interiors), yet `meets_only_at_shared(T, V)` is `false` (they share 0 corners by ID and meet at a point!), so today's
  `intersect_coplanar` marks their regions non-embedded. Condition (3) rejects T-junctions as well, so Theorem E1 conservatively falls back
  to the legacy path whenever today's code would mark non-embedded.
- *Proof of sufficiency:*
  1. By (0) and `flat_edge`, every flat edge joins two triangles on strictly opposite sides, so `f : U -> Pi` is a local homeomorphism at
     every interior point of every triangle and flat edge. Conditions (1) and (2) extend local injectivity to every vertex of `U`. Thus `f`
     is a compact branched-free local immersion with positively oriented boundary `E_bd+`.
  2. Because every triangle contributes `+1` to `W(E_bd+, x)` (zero cancellation even for opposite-normal sheets), internal flat edges cancel
     pairwise and the unsigned covering degree satisfies `d(x) = |f^-1(x)| = W(E_bd+, x) >= 0` for all `x in Pi \ f(E_bd+)`.
  3. By (3), `d(x)` is locally constant on each face of `Pi \ f(E_bd+)` and jumps by `+1` from right to left across every edge of `E_bd+`.
     Since `d(x) = 0` on the unbounded face, a face with `d(x) >= 2` exists iff some edge `e in E_bd+` has `d_left(e) >= 2`, i.e.,
     `d_right(e) >= 1`; because `d_right` is constant along each loop of `E_bd+` (crossing no other edge by (3)), condition (4) rules out
     `d(x) >= 2` everywhere.
  4. Therefore the open interiors of all triangles in `U` are pairwise disjoint, and no triangle contains a flat edge or vertex of another
     triangle in its open interior. Now take any two distinct triangles `T, V in U` with `T ∩ V != ∅`:
     - `same_corners(T, V)` is `false` (else `d >= 2` on their common interior).
     - `T` and `V` cannot meet at an interior point of either triangle (else their open interiors overlap, `d >= 2`).
     - Therefore `T ∩ V ⊂ ∂T ∩ ∂V`. Can a vertex of `V` lie in the open interior of an edge `e` of `T`? Not if `e` is a flat edge (then
       `V`'s vertex lies in the interior of the union of the two triangles sharing `e`, giving `d >= 2` or overlapping interior), and not if
       `e in E_bd` (ruled out by condition (3), no T-junctions!). Can two edges of `T` and `V` cross at an interior point? Not flat-flat
       (disjoint interiors), not flat-boundary (would put a boundary edge inside a flat edge's neighbourhood, `d >= 2`), and not
       boundary-boundary (ruled out by condition (3)).
     - Hence `T ∩ V` consists solely of shared corners (1 corner or 2 corners = 1 shared edge):
       - If 2 shared corners `a, b`: by (0) and disjoint interiors, their third corners lie strictly on opposite sides of `a-b`, so
         `meets_only_at_shared(T, V) == true`.
       - If 1 shared corner `v`: by (1) and (2), the open wedges of `T` and `V` at `v` are strictly disjoint and share no ray, so
         `meets_only_at_shared(T, V) == true`.
- *Fallback:* If ANY condition (0)–(4) fails on `(m, Pi)`, set `planeEmbedded[m, Pi] = false` (zero triangles of `(m, Pi)` are proxied;
  all take the exact legacy triangle-level `candidates`, `self_pairs`, `needed`, `build_regions(needed)` path, resolving B1 and S6).

---

### 10.4 Exact 2D Coplanar Arrangement: `TrapMap` with Symbolic Shear, Closed-Set Walks, and Passes 2A–2C

#### Deterministic `TrapMap(m, Pi)` (revised per S1, S2)

Built **once per certified `(mesh m, plane Pi)`** over all edges of `E(m, Pi)` (all endpoints are exact input vertices; interior-disjoint by
Theorem E1), using `refTri(Pi)` and `axis(Pi)` for one consistent 2D projection `(u, v)`:

- **Symbolic lexicographic shear (handles equal-x and vertical edges cleanly, S2):**
  Define the strict total order on 2D points `(u_1, v_1) <_lex (u_2, v_2)` iff `compare_along(dirU, p_1, p_2) < 0` or
  (`compare_along(dirU, p_1, p_2) == 0` and `compare_along(dirV, p_1, p_2) < 0`), where `dirU`, `dirV` are the two exact coordinate axis
  directions in `Pi`'s projection (`compare_along` is the library's existing exact primitive — no new `CompareCoord` helper and no new error
  bound!). Every edge `e = (p, q)` is oriented left-to-right with `p <_lex q`, eliminating vertical-edge and equal-x degeneracies
  symbolically (de Berg et al. Ch. 6 §6.3).
- **Exact point-above-segment test:** Uses existing `Orient(refTri(Pi), p, q, x)` (plane-wide consistent orientation, S2).
- **Query degeneracies (query point `x` on a vertical wall, vertex, or edge):**
  - On an x-node matching `x ==_lex v`: return `Location.Vertex(v)` directly (giving access to all incident triangles of `v` in `E(m, Pi)`).
  - On an x-node with `compare_along(dirU, x, v) == 0` and `v` strictly above/below `x`: `<_lex` routes `x` cleanly left or right!
  - On a y-node where `Orient(refTri(Pi), p, q, x) == 0`: return `Location.Edge(e)` directly (with BOTH incident triangles `(T_1, T_2)` if
    `e` is a flat edge, or the single incident triangle `T_1` if `e in ∂E(m, Pi)`!).
  - At a trapezoid leaf: return `Location.Interior(T)` (or `Location.Outside` if the trapezoid lies outside `E(m, Pi)`).
- **Deterministic insertion order with worst-case depth guard (S2):**
  Sort the edges of `E(m, Pi)` by canonical `(ComparePoints(p), ComparePoints(q))` (independent of input order and thread schedule) and
  permute with pure-integer `ulong` SplitMix64 (`seed = 0`, Determinism Stage 1 `G3D0001-9` compliant). Seidel's O(n log n) build and
  O(log n) query are **expected** over random order; to guard against an adversarial fixed-seed permutation, track maximum DAG depth during
  insertion: if `maxDepth > 8 * ceil(log2(|E| + 2))`, deterministically rebuild with `seed = 1, 2, 3` (at most 4 attempts; if all 4 exceed
  the depth cap, mark `planeEmbedded[m, Pi] = false` and fall back to the legacy path).

#### Closed-set straight-line walk through `E(m, Pi)` (fixes B3, S1, N3)

Given a real segment `s = [a, b]` (or single point `{a}`) on `Pi`:
- **Visit set definition (B3):** The walk MUST visit **every triangle `T in E(m, Pi)` whose CLOSED set meets `s`** (`T ∩ s != ∅`).
- **Endpoint & single-point contact rule (B3):**
  - Locate `a` in `TrapMap(m, Pi)`:
    - `Interior(T)`: start in `T`.
    - `Edge(e)`: **BOTH** incident triangles of `e` (if `e` is flat) meet `s` at `a`! Emit single-point contact `a` to any incident
      triangle `T_other` that `s` does not enter, and walk into the triangle(s) that `s` enters (or along `e` if `s` is collinear with `e`).
    - `Vertex(v)`: `v` is a corner of every incident triangle (removed by `prepare_touched` line 2987); **binary-search the sorted angular
      fan around `v`** (saved from E1 conditions 1–2, **O(log deg(v))**, **fixing S1's O(deg) apex scan!**) using exact `Orient(refTri(Pi),
      v, ray_k, b)` to jump directly into the unique triangle (or collinear edge) along direction `v -> b`!
  - Apply the identical endpoint rule when the walk terminates at `b`: if `b` lands in the open interior of a flat edge `e` shared by
    `T_curr` and `T_other`, emit single-point contact `b` to `T_other` too!
- **Stepping across interior flat edges and vertices:**
  - Inside triangle `T`, test `b` against `T`'s edges (`Orient`); if outside, exit across the unique crossed edge `e` (if flat, step to
    `adj[T][e]`; if boundary, exit `E(m, Pi)` and resume at next entry from `bdTree(m, Pi)`).
  - If `s` passes exactly through a vertex `v` of `T`, record `v in splitPoints[s]` and **binary-search `v`'s sorted angular fan in
    O(log deg(v))** to jump to the outgoing triangle or outgoing collinear edge (never scanning all `deg(v)` triangles at a fan apex!).
  - If `s` runs **collinearly along a flat edge `e`** shared by `T_1, T_2`: visit **BOTH `T_1` and `T_2`** (both receive `s ∩ e` as a
    segment and carrier), and step at the far vertex of `e` via `O(log deg)` fan binary search.
- **Line-vs-region intervals for non-coplanar `(R_A, R_B)` (N3):**
  When intersecting line `L = Pi_A ∩ Pi_B` with `E(m, Pi_A)`: query `bdTree(m, Pi_A)` with the 2D line `L` (conservative slab check on
  input AABBs; note honestly: `O(log b + h_box)` where `h_box` is the number of boundary-edge AABBs meeting `L`). At each hit boundary edge
  or vertex:
  - Proper crossing of a boundary edge `e in ∂E`: toggles inside/outside parity along `L`.
  - Vertex `v in ∂E` on `L`: inspect the two incident boundary edges at `v` (or sorted wedges at `v` from E1 condition 2) using exact
    `Orient` against `L` to decide cleanly whether `L` enters, exits, grazes `v` as a single-point touch (emitted as `{v}`), or runs
    collinearly along a boundary edge!
  - Sort entry/exit/touch events along `L`'s exact direction `d_L` to form exact disjoint intervals `(L ∩ E(m, Pi_A))`, intersect with
    `(L ∩ E(mb, Pi_B))`, and walk each resulting segment/point through both regions using the closed-set walk above.

#### The three passes on an active coplanar plane `Pi` (fixes B2, B3, B4, S4, S5)

On an active coplanar plane `Pi`, let `E_all(Pi) = union_{m : planeEmbedded[m, Pi]} E(m, Pi)` (all certified embedded triangles of **every**
size `|R| >= 1`, B2), and `S_nonemb(Pi)` be all non-culled, non-degenerate triangles on `Pi` from meshes with `planeEmbedded[m, Pi] == false`
(culled triangles excluded, S5). Let `B(Pi)` be the set of all **real segments** (and single-point non-coplanar touches) on `Pi`:
- every boundary edge `f in ∂E(m, Pi)` of every certified `(m, Pi)` (NEVER flat edges, whatever region size, B2!),
- for every triangle `U in S_nonemb(Pi)` (whose `regionClipped[RegionOf[U]]` was finalized in Step 7): all 3 edges if
  `regionClipped[RegionOf[U]] == false`, or only its non-flat boundary edges if `regionClipped[RegionOf[U]] == true` (so flat edges of a
  `regionClipped == true` sub-region inside a non-embedded `(m, Pi)` stay flat, matching B1/B2),
- every non-coplanar cut `s = W ∩ Pi` collected during proxy intersection (including same-mesh self-intersection cuts, B4!).

1. **Pass 2A — Walk every `s in B(Pi)` across ALL certified `E(m, Pi)` (collecting split points from every mesh, clipping only when valid):**
   - For boundary chains of `∂E(m_s, Pi)`: chained walking (1 `TrapMap` query per boundary loop, carrying the ending triangle from `e_i` to
     `e_{i+1}`, resuming via `bdTree` on re-entry). For isolated segments / non-coplanar cuts: locate endpoints in `TrapMap` + `bdTree`.
   - **Split-point collection (B4):** Walk `s` through **EVERY** certified `E(m, Pi)` whose plane box meets `s` — **including `m == M(s)`
     for non-coplanar self-intersection cuts `W ∩ Pi`**! Record every flat-edge crossing `x = s ∩ e` and every hit interior/boundary vertex
     `v` of `E(m, Pi)` in `splitPoints[s]`.
   - **Constraint clipping & single-point contacts (B3, B4):**
     - For coplanar real segments `s` (`M(s) != m`): for every triangle `T in E(m, Pi)` in the closed-set visit set of `s`, add `s ∩ T` to
       `T.Segments` (or `T.AddPoint(p)` if `lo == hi`, including flat-edge touches on `T_other`!) and append `(T, s ∩ T)` to `carriers[s]`.
     - For non-coplanar cuts `s = W ∩ Pi`: clipping into `T in E(m, Pi)` and into `W` itself was already performed by the closed-set
       non-coplanar proxy walk in Step 6 (so `W.Segments` already contains every crossing `x = (W ∩ Pi) ∩ e_T` from every visited triangle
       `T` of every mesh); Pass 2A records `(T, s ∩ T)` in `carriers[s]` (for every visited `T` where `!touch_only(T, W)` when `m == M(W)`).
   - **Against `S_nonemb(Pi)`:** Query a 2D box tree of `S_nonemb(Pi)` with `s`:
     - For coplanar `s` with `M(U) != M(s)`: clip `s` into `U` (closed-set rule), append `(U, s ∩ U)` to `carriers[s]`, and record the
       clipped endpoints `(s ∩ U).P, (s ∩ U).Q` in `splitPoints[s]` (so crossings with flat edges of `regionClipped == true` sub-regions in
       `S_nonemb(Pi)` are also distributed to every other layer in Pass 2B).
     - For non-coplanar cuts `s = W ∩ Pi`: across ALL hit `U in S_nonemb(Pi)` (including `M(U) == M(W)` when `!touch_only(U, W)`, B4),
       record `(U, s ∩ U)` in `carriers[s]` and `(s ∩ U).P, (s ∩ U).Q` in `splitPoints[s]` (clipping `intersect(U, W)` already ran in Step 7).
2. **Pass 2B — Deterministic distribution of `splitPoints[s]` to all carriers (3+ layer conformity, N5):**
   - For each `s in B(Pi)` (processed in canonical order of `s.Line`), sort and deduplicate `splitPoints[s]` along `s`'s direction `d`, and
     sort `carriers[s]` by `(triangle index, s.Line)` (deterministic merge order for parallel allow-list review, N5).
   - For each carrier `(T, s_T) in carriers[s]`, binary-search `splitPoints[s]` for points `x` in `[s_T.P, s_T.Q]` (`compare_along(d, ...)`):
     add every such `x` to `T.Points`.
3. **Pass 2C — Interior-vertex flat-edge touch pass (strict bit-identity to `clip_into` line 2871):**
   - For each pair of distinct meshes `(m_A, m_B)` on `Pi` with `planeEmbedded[m_A, Pi] == true`, and each **interior vertex** `v` of an
     embedded region of `m_B` on `Pi` (certified `E(m_B, Pi)` or a `regionClipped == true` sub-region of `S_nonemb(Pi)`, i.e., no incident
     non-flat edge in `B(Pi)`) whose coordinates lie in `Box(E(m_A, Pi))`:
     - Query `TrapMap(m_A, Pi)` at `v` (expected O(log n)).
     - If `v` lands strictly in the open interior of a flat edge `e_A` shared by `T_1, T_2 in E(m_A, Pi)`, add `v` to `T_1.Points` and
       `T_2.Points`.
   - Symmetrically, if `S_nonemb(Pi)` contains any `regionClipped == true` sub-region from mesh `m_B`, query `S_nonemb(Pi)`'s 2D box tree
     for each interior vertex `v` of `E(m_A, Pi)` (`m_A != m_B`) and emit `AddPoint(v)` to both incident triangles whenever `v` lies strictly
     in the open interior of a flat edge of that sub-region.

---

### 10.5 Exactness, Conformity, and Bit-Identity Proofs (P1–P6, revised for B1–B4 & S1–S7)

#### P1 — 3+ coplanar-layer conformity (Pass 2A + Pass 2B, including self-cuts B4 and single-point touches B3)

**Claim.** For any number of coplanar layers `L >= 2` on plane `Pi` (certified embedded `E(m, Pi)` of any size, non-embedded `S_nonemb(Pi)`,
and non-coplanar cuts `W ∩ Pi` including same-mesh self-cuts), every real constraint segment `s in B(Pi)` and every flat edge `e` carrying a
single-point contact receives the **exact same** set of split vertices on every triangle `T` that carries it, so the triangulations of all
coplanar layers are mutually conforming with zero T-junctions.

**Proof.**
1. Every output boundary between pieces of different regions/meshes on `Pi` lies on a real segment `s in B(Pi)` (boundary edge of a
   certified region, non-flat edge of `S_nonemb(Pi)`, or non-coplanar cut `W ∩ Pi`).
2. For any `s in B(Pi)` and any split point `x` in the open interior of `s`:
   - *From another real segment `s' in B(Pi)`:* Both `s` and `s'` are clipped into every triangle containing `x`, so `prepare_touched` adds
     `x = s ∩ s'` identically on every layer containing `x`.
   - *From a flat edge `e` or vertex `v` of ANY embedded region `R_C` (including `M(R_C) == M(W)` for a non-coplanar self-cut `s = W ∩ Pi`,
     B4!):* Pass 2A walks `s` across **every** certified `E(m, Pi)` (regardless of mesh match for non-coplanar cuts) and visits every flat
     edge crossed and vertex hit, inserting `x` into `splitPoints[s]`. Pass 2B distributes every `x in splitPoints[s] ∩ s_T` to **every**
     carrier `(T, s_T)` of `s` across all layers (owner non-flat side, embedded constraint carriers, and `S_nonemb(Pi)` carriers).
3. *Single-point contacts on flat edges (B3):* If an endpoint `p` of a real segment `s in B(Pi)` (or a non-coplanar point touch `{p}`) lies
   in the open interior of a flat edge `e` shared by `T_1, T_2 in E(m, Pi)`, the closed-set walk emits `AddPoint(p)` to **BOTH** `T_1` and
   `T_2` (even when `s` enters only `T_1`'s half-plane), so `T_1` and `T_2` split `e` identically at `p` — zero T-junctions!
4. *Interior vertices of `R_C` on a flat edge `e_A` of `R_A` (Pass 2C):* Pass 2C emits `AddPoint(v)` to **BOTH** `T_1, T_2` sharing `e_A`.

---

#### P2 — Strict bit-identity of `ExactMeshBoolean.Result` to current `RegionClipping = true`

**Lemma B1 (Coarse regions inside certified `(m, Pi)` vs `build_regions(needed)`).**
Suppose `(m, Pi)` passes Theorem E1 (`planeEmbedded[m, Pi] == true`), and let `e` be a flat edge of `E(m, Pi)` between triangle `T_in`
(`needed == true`) and triangle `T_out` (`needed == false`). Then no triangle `V` outside `E(m, Pi)` (from another mesh, or non-coplanar
from `m`) meets the closed edge `e`.
- *Proof:* If any non-culled triangle `V` outside `E(m, Pi)` met any point `q in e`, then `q in V ∩ T_out`, so `Box(V)` and `Box(T_out)`
  overlap and `V` cannot be strictly separated from `T_out` (nor `touch_only` if non-coplanar and meeting at a non-shared point; if `V` is
  same-mesh non-coplanar and `touch_only` at `e`, `V` adds nothing to `T_in` or `T_out`). Hence `(T_out, V)` would be a candidate pair,
  contradicting `needed[T_out] == false`. Therefore `e` never carries any constraint, ghost point, or single-point touch, and `T_out` is
  never in any stack; marking `e` flat vs boundary has zero effect on any triangle's points, segments, or stacks.
- Meanwhile, whenever `(m, Pi)` **fails** Theorem E1 (like the Spiral + small box counterexample of B1), zero triangles of `(m, Pi)` are
  proxied and Step 7 runs today's exact `build_regions(needed)` over the exact same `needed` flags!

**Theorem (Bit-identity of `ExactMeshBoolean.Result`).**
For every non-culled triangle `T` on plane `Pi`, the canonical geometric sets `(T.Segments, T.Points)` produced by Stage 5 equal those
produced by current `RegionClipping = true`, and every stack (P3) is identical; hence `ExactMeshBoolean.Result` is **bit-identical** (same
vertices, triangles, IDs, and SHA-256 hash).

**Proof (exhaustive over every source of segments and points in `intersect_coplanar`, `intersect`, `prepare_touched`, `ghost_points`):**
1. **`RegionOf` and `regionClipped` equivalence (B1, B2):** Certified `(m, Pi)` planes match by Lemma B1 (all region sizes `|R| >= 1` keep
   flat edges flat, B2); non-embedded `(m, Pi)` planes run the exact legacy `build_regions(needed)` path (B1); culled triangles are excluded
   everywhere (S5).
2. **`T.Segments`:** Identical set of non-flat coplanar boundary clips (with identical `Line` keys `4*ui+1+k`), non-embedded clips, and
   non-coplanar cuts `W ∩ T`.
3. **`T.Points` from real constraints and `ghost_points` rules (a)–(c):** Identical by Pass 2A + Pass 2B (including same-mesh non-coplanar
   self-cuts `W ∩ Pi`, B4).
4. **`T.Points` from single-point contacts (`clip_into` line 2871 and `intersect` line 2697, `lo == hi`, B3):**
   - *Real segment `s in B(Pi)` or non-coplanar cut `W ∩ Pi` touching `T` at a single point `p`:* Handled by the closed-set visit rule in
     Step 6 and Pass 2A (if `p` is a corner of `T`, removed by line 2987; if `p` is on a non-flat side or flat side of `T`, `T.AddPoint(p)`
     is called on every incident triangle containing `p`).
   - *Flat edge `e_C` of an embedded region touching `T` at a single point `p`:* Exhaustive 4 subcases: (i) corner of `T` → removed by line
     2987; (ii) open interior of non-flat side `f` of `T` → `f in B(Pi)` walked through `R_C` in Pass 2A/2B; (iii) open interior of `T` →
     impossible for non-degenerate `e_C`; (iv) open interior of flat side `e_A` of `T` → `p` must be an endpoint of `e_C`: if `p in ∂R_C`,
     then `p` is an endpoint of a boundary edge in `B(Pi)` handled by the closed-set walk above; if `p` is an interior vertex of `R_C` (as
     verified empirically on Case R `Cylinder(16)` + `0.25`, `524` tris, where `cB = (0.25, 0, 0)` lies on `R_A`'s x-axis spoke), Pass 2C
     finds `p` on `e_A` in expected O(log n) and emits `AddPoint(p)` to both triangles sharing `e_A`.
5. **Result bit-identity (N4):** `touched_points`, `prepare_touched`, `ExactTriangulation2`, `#1464` geometric ordering, `ExactPlanarSimplify`,
   and `#1484` correctly rounded `ToDouble()` depend solely on canonical exact geometry `(T.Segments, T.Points)` and stacks (P3), never on
   `PointKey` or `CanonicalPlane` provenance (pinned by an explicit provenance-independence unit test in Commit 1/3).

---

#### P3 — Exact `coplanar_stack` for ALL sources on `Pi` (revised per S4)

In `ExactMeshBoolean.coplanar_stack`, for **every** piece `ot` of source triangle `T` on an active coplanar plane `Pi` — whether `T` is in a
certified embedded `E(m, Pi)` **OR** in `S_nonemb(Pi)` (fixes S4!):
- For each other mesh `m' != M(T)` with `planeEmbedded[m', Pi] == true` whose plane box contains `c = centroid(ot)`: query `TrapMap(m', Pi)`
  at `c` (expected O(log |E(m', Pi)|)) returning 0 triangles (`Outside`), 1 triangle (`Interior` or boundary edge), 2 triangles (flat edge),
  or incident triangles (`Vertex`, confirmed by `inside_coplanar`).
- Also scan `T.Coplanar` for any coplanar partner triangles from meshes with `planeEmbedded[m', Pi] == false` (populated by the legacy pair
  path).
- Merge and sort ascending. Produces the **exact same** stack list, `representative` flag, and `region_listed_before` windings for every
  piece on `Pi`.

---

#### P4 — Complexity bound with explicit assumptions (revised per S1, S2, S7)

Let `n_Pi` be the triangles on plane `Pi`, `L_Pi <= Meshes.Count` the meshes active on `Pi` (one `TrapMap(m, Pi)` and `bdTree(m, Pi)` per
certified `(m, Pi)`, eliminating the `Θ(n)` strip-region blowup of S1), `b = |B(Pi)|` the real segments on `Pi`, `k_FB` the flat-vs-real
crossings, `k_BB` the real-vs-real crossings, `h_box` the boundary-edge AABB query hits against `bdTree`, and `P` the output pieces on `Pi`:

- `build_regions` + plane grouping: O(n_Pi).
- Theorem E1 certificate: O(n_Pi log n_Pi + b log b + k_self).
- `TrapMap(m, Pi)` build (expected over SplitMix64 permutation, depth-guarded): expected O(n_Pi log n_Pi) time, O(n_Pi) space.
- Pass 2A (chained boundary walks + O(log deg(v)) binary-searched angular fan at vertices, S1): expected O(L_Pi * b * log n_Pi + k_FB +
  h_box) — note explicitly that `h_box` is O(b) on convex rings (`#1630`) and grid boxes, and can reach `Θ(b^2)` on an adversarial long
  diagonal edge crossing a fine zigzag boundary without crossing it (S1).
- Pass 2B + 2C: expected O((b + k_FB + L_Pi * n_Pi) log n_Pi).
- `coplanar_stack` (P3): expected O(P * L_Pi * log n_Pi).

**On `#1630` (both Case S and Case R):** `L_Pi = 2`, `b = O(n)`, `h_box = O(n)`, `k_BB = O(1)`, `k_FB = O(n)`, `P = O(n)` => **arrangement
and classification are expected O(n log n)** (doubling factor `<= x2.2`). End-to-end wall time on Case S additionally includes
`MeshRoundingRepair` (S7, currently `x2.63` on 2 vCPUs), which is measured separately and end-to-end in 10.6 on 4 cores.

---

#### P5 — No new predicate or error bound, and Determinism Stage 1 compliance (revised per S2, N5)

Every geometric predicate in Stage 5 calls an existing exact predicate of `ExactMeshArrangement` / `ExactPredicates`:

| Site | Predicate called | Error bound added? |
|---|---|---|
| `build_regions` / `flat_edge` | `ExactPredicates.Orient3d`, `Orient` (input points) | None (unchanged from `4B-0`) |
| Exact normalized plane key | `BigInteger.GreatestCommonDivisor` (once per component) | None (exact integer arithmetic) |
| Theorem E1 (conditions 0–4) | `Orient(refTri(Pi), ...)` (input points) + exact double AABBs | None |
| Non-coplanar proxy `(R_A, W)` / `(R_A, R_B)` | `ExactPredicates.Orient3d`, `plane_points`, `Orient`, existing `intersect` | None |
| `TrapMap(m, Pi)` build & query | `compare_along(dirU/dirV, ...)`, `Orient(refTri(Pi), ...)` (existing exact primitives, S2) | None |
| Pass 2A walk & `clip_into` | `Orient(refTri(Pi), ...)`, `between`, `compare_along`, `SegmentsPointImplicit` / `PlanesPointImplicit` | None |
| Pass 2B / 2C / `coplanar_stack` | `compare_along`, `TrapMap` query, `inside_coplanar` | None |

**Determinism Stage 1 (`G3D0001-9`, `.editorconfig`) & Allow-list (N5):**
- `TrapMap(m, Pi)` uses pure-integer `ulong` SplitMix64 (seeds `0..3` under deterministic depth guard) over canonically sorted edges — no
  `System.Random`, no `Dictionary` iteration order, no floating-point tie-breaking.
- Parallel per-plane Stage 2 execution merges `carriers[s]` and `splitPoints[s]` sorted deterministically by `(triangle index, s.Line)` and
  `compare_along(d, ...)` before writing `T.Points` / `T.Segments` (explicitly documented for the `core/ExactCodeAllowList.cs` review, N5).

---

#### P6 — Compatibility & observable diagnostic outputs (revised per S3)

- **Bit-identical outputs:** `ExactMeshBoolean.Result` (mesh vertices, triangles, IDs, SHA-256), `NotCleanReason`, `Status`, `Volume`,
  `SelfIntersectingPairs` (hence `ExactMeshBoolean.Embedded`, `:1724`), `BooleanCertificate` verdicts, `PreserveTriangleGroups`, and
  `RegionClipping = false`.
- **Intentional diagnostic count changes (S3):** `CandidatePairs`, `IntersectingPairs`, `PreDecidedPairs`, `CandidatePairList`, and
  `Counts["candidate_pairs" / "intersecting_pairs"]` shrink on coplanar-cluster inputs (from `1,393,928` to O(n) on `#1630` ring 961).
  Existing tests (~20 test files + CLI tests) that pin exact pair counts or inspect `CandidatePairList` are audited in Commit 4 (setting
  `LinearCoplanarPairs = false` where they specifically test the legacy pair loop, or updating pinned counts where they assert general
  behaviour).

---

### 10.6 Staged implementation & verification plan (starts only after PR `#2017` merges)

One feature PR (clean commits, no stacked PRs) behind an internal comparison flag `internal bool LinearCoplanarPairs = true;` (allowing
bit-for-bit differential verification `true` vs `false` on every test case):

1. **Commit 1 — Standalone helpers & tests (Theorem E1 embedding certificate + deterministic `TrapMap`):**
   - Pure exact 2D helpers in a new file `mesh_ops/ExactMeshCoplanarPlane.cs` (added to `.editorconfig` exact & Determinism Stage 1 lists
     and Stryker arrangement shard). Zero changes to `ExactMeshArrangement.find_intersections` or `ExactMeshBoolean` yet.
   - Unit tests: fans (`K = 16..240`), grids, polygons with holes, nested islands, pinch vertices, T-junctions (rejected by E1),
     opposite-normal overlapping sheets (rejected by E1 condition 4), `Spiral()` (450° self-overlap rejected), branch-point double-wrap
     (rejected), welded multi-triangle edge key (rejected by E1 condition 0), identical-corner duplicate triangles (rejected), `TrapMap`
     vertical edges / equal-x / on-edge / on-vertex queries & depth-guard rebuild, `Similarity.All()`, `SerialEqualsParallel`.
2. **Commit 2 — Region-Proxy 3D BVH + non-coplanar proxy intersections:**
   - Wire `proxyTree[m]` (decoupled `K_min = 4`, whole-plane E1 fallback for B1, culled exclusion for S5) and closed-set non-coplanar walks.
   - Differential tests: exact same `SelfIntersectingPairs`, non-coplanar segments, and output hashes vs `LinearCoplanarPairs = false`.
3. **Commit 3 — Passes 2A, 2B, 2C + `coplanar_stack` 2D point location (all sources on `Pi`, S4):**
   - Wire Stage 2 coplanar plane arrangement and `ExactMeshBoolean.coplanar_stack`.
   - Mandatory fixed regression tests for every PR `#2052` review counterexample, asserting **bit-identical SHA-256 hashes** (`LinearCoplanarPairs
     = true` vs `false`):
     - **B1 test:** `Spiral()` + small box resting on the middle of its top face far from the self-overlap;
     - **B2 test:** fan-capped cylinder + box with a 2-triangle coplanar top face (`|R| < K_min`);
     - **B3 test:** fan cap + coplanar region with boundary vertex on a flat spoke whose two edges both enter one half-plane, plus
       non-coplanar cut ending on a flat spoke;
     - **B4 test:** self-intersecting mesh `C` whose non-coplanar triangle `W` pierces `C`'s own embedded coplanar region under a coplanar
       triangle of mesh `A`;
     - **S4 test:** non-embedded / small source triangle overlapping a certified large region (verifying `coplanar_stack` classification);
     - **S5 test:** N-ary cull with a culled `B` triangle coplanar over a kept `C` triangle;
     - **P2 / Case R test:** `Cylinder(16)` + `0.25` shift (`cB` on flat spoke, `524` tris, bit-identical);
     - **N4 test:** `CanonicalPlane` / `PointKey` provenance independence;
     - plus all existing `ExactMeshBooleanRegionClippingTests`, `region-clipping-corpus`, T6 (294/294), `Similarity.All()`, reuse, and
       `SerialEqualsParallel`.
4. **Commit 4 — Pair-count test audit, 4-core benchmarks, gates, and review:**
   - Audit ~20 test files + CLI tests pinning `CandidatePairs`/`IntersectingPairs`/`PreDecidedPairs`/`CandidatePairList` (S3).
   - Order-balanced median-of-5 A/B on **4 cores** (`CoplanarRegionClipping` S & R rings 61..961, `SizeCases` grid boxes & crossing spheres,
     and T6):
     - **Gate (4 cores):** arrangement + classification doubling factor **`<= x2.2`** through ring 961; S ring 481 `<= 0.6 s`, ring 961
       `<= 1.8 s`, end-to-end doubling factor **`<= x2.5`** (reporting `rounding` separately per S7); zero regression on crossing spheres
       and T6.
   - Update `docs/sources/` with Seidel 1991 and Devillers–Pion–Teillaud 2002 (N2).
   - Independent exact-code review (`docs/REVIEW_CHECKLIST.md`, `tools/review_triggers.py`), full local CI, and incremental mutation gate on
     `arrangement-1..4` and `boolean-1..9`.
