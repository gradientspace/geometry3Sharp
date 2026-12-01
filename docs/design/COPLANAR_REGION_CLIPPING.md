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
  Computational Geometry: Theory and Applications 1(1), 51-64, 1991 (also de Berg et al., *Computational Geometry*, Ch. 6): O(n log n)
  build, O(n) space, O(log n) exact point location in an arbitrary planar subdivision (including fans with high-degree vertices).
- O. Devillers, S. Pion, M. Teillaud, *Walking in a triangulation*, International Journal of Foundations of Computer Science 13(2), 181-199,
  2002: exact orientation-based straight-line walks across adjacent triangles of a planar triangulation.
- H. G. Mairson, J. Stolfi, *Reporting and counting intersections between two sets of line segments*, NATO ASI Series F40, 307-325, 1988;
  L. Palazzi, J. Snoeyink, *Counting and reporting red/blue segment intersections*, Algorithmica 12(4-5), 408-420, 1994: reporting all
  red-blue crossings between interior-disjoint planar subdivisions in O((n + m) log(n + m) + k) without enumerating blue-blue crossings.

The statement that polygon- or plane-based pipelines keep coplanar faces together while triangle-based arrangements (this library,
and the arrangement papers above) split triangle by triangle is the author's reading of the designs, not a claim of these papers
about coplanar fans; the numbers of sections 1 to 3 are this library's.

---

## 10. Stage 5 (`4B-1`): Output-sensitive coplanar pair stage and 3+ layer conformity proof (draft design, 2026-12-01)

- **Status:** **Draft design only — awaiting owner review and approval before any code.** No library code is changed here; per the approved
  speed program (PR `#2032`), implementation starts only after PR `#2017` (`feat/exact-mesh-partition-2b`) merges. Refs `#1630`.
- **Output contract (owner 2026-12-01):** **Bit-identical to current `RegionClipping = true` by default.** As proved in section 10.5 (P1–P2),
  strict bit-identity to current `RegionClipping = true` **does not force O(n^2) work**, even with 3+ coplanar layers and interior-vertex
  flat-edge touches — so no triangulation change and no owner exception are needed.

### 10.1 Fresh Phase 0 profile (`master` `a9f483d5`) and the four quadratic terms

Measured on `master` `a9f483d5` (2 vCPUs, Intel Xeon 2.30 GHz, `DOTNET_TieredPGO=0`, `RegionClipping = true`, single warm run for phase
breakdown; median of 3 warm runs for `CoplanarRegionClipping` totals):

| Case | Ring | Total ms | `pairs` | `planes` | `intersect` | `merge` | `tri` | `classify` | `assembly` | `rounding` | Candidate pairs | Intersecting pairs |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| S (2 ulps) | 241 | 1,561 | 159 | 12 | 1,151 | 35 | 24 | 47 | 18 | 109 | 89,288 | 31,450 |
| S (2 ulps) | 481 | 4,064 | 325 | 7 | 3,070 | 146 | 48 | 135 | 37 | 288 | 351,368 | 120,490 |
| S (2 ulps) | 961 | **15,893** | **1,272** | 29 | **12,587** | **574** | 100 | **449** | 116 | 758 | 1,393,928 | 471,370 |
| R (0.25) | 241 | 549 | 70 | 4 | 350 | 30 | 9 | 62 | 14 | 6 | 77,856 | 23,614 |
| R (0.25) | 481 | 2,066 | 281 | 7 | 1,432 | 101 | 17 | 173 | 37 | 10 | 306,336 | 88,870 |
| R (0.25) | 961 | **7,761** | **1,119** | 21 | **5,512** | **381** | 50 | **516** | 139 | 15 | 1,210,632 | 344,354 |

On general coplanar CAD inputs (`CoplanarRegionClipping` `SizeCases`, 339,864 triangles, 2 vCPUs, median of 3):
- Two grid boxes, face contact, 120/edge: `5,445 ms` total, `intersections.intersect` = **`1,772 ms` (32.5 %)**.
- Two grid boxes overlapping, faces flush, 120/edge: `6,858 ms` total, `intersections.intersect` = **`2,687 ms` (39.2 %)**.
- Control (two spheres crossing, 120/edge, no coplanar faces): `1,383 ms` total, `intersections.intersect` = `18 ms` (`1.3 %`).

**Why replacing `intersect_coplanar` alone misses the `<= x2.5` doubling gate.** Four phases grow quadratically (`x3.3`–`x4.1` per doubling):
1. **`intersections.intersect`** (`12,587 ms`, **79.2 %** of S at ring 961; `x4.10`): clips all 6 edges of all 471,370 intersecting coplanar
   pairs, creating O(n^2) ghost segments and O(n^2) flat-vs-flat implicit crossings that `prepare_touched` later discards.
2. **`intersections.pairs`** (`1,272 ms`, **8.0 %** of S / **14.4 %** of R at ring 961; `x3.91`–`x3.98`): both cross-mesh `candidates`
   (1,393,928 coplanar triangle pairs tested by `separated`) and same-mesh `self_pairs` (within each n-wedge cap fan, all n boxes contain
   the apex and run O(n^2) `touch_only` tests). Leaving `pairs` quadratic leaves `1,272 ms + 758 ms` at ring 961 vs `325 ms + 288 ms` at
   ring 481 (~`x3.1` growth), missing `<= x2.5`.
3. **`merge`** (`574 ms`, **3.6 %** of S; `x3.93`): merges the O(n^2) temporary implicit points created by flat-edge clips before
   `prepare_touched` drops the ghosts.
4. **`classification`** (`449 ms` S / `516 ms` R; `x3.33` / `x2.98`): `coplanar_stack` scans `T.Coplanar`, which holds O(n) coplanar wedges
   per cap triangle across O(n) output pieces = O(n^2) box and exact containment tests.

Stage 5 (`4B-1`) removes all four quadratic terms in one unified design.

---

### 10.2 Architecture: Region-Proxy 3D BVH + Exact 2D Coplanar Plane Arrangement

#### Pipeline order inside `ExactMeshArrangement.find_intersections`

1. **Per-triangle trees & operation-aware culling (unchanged):** Build `Trees[m]` (O(n log n), kept for winding rays and `cull`) and run
   `cull(boxes, trees)`.
2. **Early lean region build:** Run `build_regions()` over non-culled, non-degenerate triangles that share a coplanar edge (filtered
   `ExactPredicates.Orient3d(a, b, c, d) == 0`, exact adaptive fallback — identical to `4B-0`). Mark any region containing a culled
   triangle `regionClipped[R] = false`.
   - **Zero-overhead fast path:** Define a *large region* as a region `R` with `regionClipped[R] == true` and `|R| >= K_min` (`K_min = 4`).
     If a mesh has **no** large regions (e.g., crossing spheres or curved meshes without coplanar clusters), it uses `Trees[m]` directly and
     takes the exact existing path with zero extra tree build and zero coplanar overhead.
3. **Exact plane grouping (order-independent, no lossy buckets):** For each large region `R`, compute its exact normalized integer plane
   `(a, b, c, d)` (divided by `gcd`, first nonzero normal component positive — the same canonical plane key used in
   `ExactPlanarSimplify.group_of`; one `gcd` per region, not per triangle). Group coplanar regions across meshes by exact normalized plane.
   Equal planes never split across `round_key` or `MaxPlaneCandidates = 8`.
4. **Exact planar embedding certificate (Theorem E1, section 10.3):** For each `(mesh m, exact plane Pi)` containing at least one large
   region, run Theorem E1 in O(n_Pi log n_Pi) to certify which large regions `R` of mesh `m` on `Pi` are globally embedded and disjoint
   from every other triangle of `m` on `Pi`. Any region that fails Theorem E1 has `regionClipped[R] = false` and falls back to individual
   triangles (no proxy).
5. **Region-Proxy 3D BVH (`proxyTree[m]`):** For any mesh `m` with at least one certified large region (`regionClipped[R] == true`,
   `|R| >= K_min`), build `proxyTree[m]` whose leaves are:
   - **One proxy box** `Box(R)` per certified large region `R`, plus
   - **Individual triangle boxes** for all remaining triangles of `m` (small regions `< K_min`, non-embedded regions, non-coplanar faces).
   For meshes without certified large regions, `proxyTree[m] = Trees[m]` (no build).
6. **Proxy pair search (`intersections.pairs` on `proxyTree`):**
   - **Same-mesh `self_pairs` on `proxyTree[m]`:**
     - `(R, R)`: skipped — already certified coplanar-self-intersection-free by Theorem E1 (eliminates O(n^2) fan self-pairs).
     - `(R, R')` on the same plane `Pi`: skipped — Theorem E1 already verified disjointness of all certified regions of mesh `m` on `Pi`.
     - `(R, W)` (non-coplanar triangle `W` of mesh `m`) and `(R, R')` (non-coplanar proxy `R'`): handled by the non-coplanar proxy routine
       below.
     - `(T, U)` (two individual triangles): unchanged `touch_only` path.
   - **Cross-mesh `candidates` between `proxyTree[ma]` and `proxyTree[mb]`:**
     - `(R_A, R_B)` on the **same exact plane `Pi`**: recorded as **one region pair** on plane `Pi` (2 pairs total on `#1630` instead of
       1,393,928 triangle pairs).
     - `(R_A, U)` where `U` is a coplanar individual triangle on `Pi` (small region `< K_min` or non-embedded): recorded in plane `Pi`'s
       active singleton set `S(Pi)`.
     - `(R_A, W)` where `W` is **not** coplanar with `Pi(R_A)`: compute `sW[k] = Orient3d(r0, r1, r2, W.v[k])` (exact double predicates).
       If all 3 signs are strictly the same, return in O(1). Otherwise `s = W ∩ Pi(R_A)` is a single point or segment; walk `s` through
       `R_A`'s planar triangulation (section 10.4), visiting only the triangles `T in R_A` that `s` actually meets, and run the standard
       non-coplanar `intersect(ti, wi)` on each visited pair (for same-mesh `W`, apply `touch_only(T, W)` first). If `Pi(R_A)` is an active
       coplanar plane (has another mesh's region/triangle on `Pi`), record the segment `s` in `B(Pi)` so all coplanar layers receive its
       split points.
     - `(R_A, R_B)` on **two different planes** `Pi_A != Pi_B`: intersect the single 3D line `L = Pi_A ∩ Pi_B` with `∂R_A` and `∂R_B` via
       their 2D boundary-edge trees to obtain the 1D overlap intervals `(L ∩ R_A) ∩ (L ∩ R_B)`, then walk each overlap segment through `R_A`
       and `R_B` in O(log n + k), emitting the exact same non-coplanar `intersect(ti, ui)` pairs.
     - `(T, U)` (two individual triangles): unchanged `separated` + `intersect` path.
7. **Exact 2D coplanar plane arrangement (section 10.4):** Run Pass 2A, Pass 2B, and Pass 2C on every active coplanar plane `Pi` (a plane
   with at least one cross-mesh embedded region pair or embedded-vs-singleton pair).
8. **Region-aware `coplanar_stack` in `ExactMeshBoolean` (section 10.5 P3):** For triangles belonging to an embedded region on an active
   coplanar plane `Pi`, query each other mesh's embedded regions on `Pi` via their 2D trapezoidal point-location structure in O(log |R_B|)
   instead of scanning an O(n) `T.Coplanar` list. Any non-embedded/singleton coplanar triangles on `Pi` remain in `T.Coplanar` and are
   tested as today.

---

### 10.3 Theorem E1: Exact O(n log n) Planar Embedding Certificate for Coplanar Regions

**Statement.** Let `m` be one input mesh, `Pi` an exact plane, and `R_1, ..., R_q` the candidate regions of `m` on `Pi` formed by
`build_regions` (joined across `flat_edge`, no culled or degenerate triangles), together with any singleton/small coplanar triangles of `m`
on `Pi`. Let `f : U -> Pi` be the piecewise-linear map on the union `U = union_j R_j`. Then `f` is **globally injective on the interiors
of triangles and flat edges** (no triangle of `R_j` overlaps another triangle of `m` on `Pi` beyond shared vertices/edges, and no two
triangles share all 3 corners) **if and only if** all four conditions hold:

1. **Interior vertices have link winding number `+1`:** For every interior vertex `v` of a region `R_j` (all incident edges of `v` in `R_j`
   are flat edges): the triangles of `R_j` at `v` form a single closed cycle (verified from flat-edge adjacency) and the link polygon around
   `v` has exact winding number `+1` about `v` (counted in O(deg(v)) exact `Orient` tests against a fixed coordinate ray from `v`: rules out
   multi-sheet branch points wrapping by `2 pi k`, `k >= 2`).
2. **Boundary vertices have non-overlapping wedges:** For every vertex `v` incident to at least one boundary edge of `union_j ∂R_j` (or
   singleton triangle on `Pi`), sort all incident open triangle wedges of `m` on `Pi` around `v` by exact angular order (`Orient` around
   `v`, O(deg(v) log deg(v))) and verify that consecutive wedges do not overlap (including identical-corner triangles, which have overlapping
   wedges).
3. **Boundary edges are pairwise interior-disjoint:** Using a 2D box tree (conservative double AABBs of input vertices) over all edges in
   `E_bd = (union_j ∂R_j) union (all edges of singletons of m on Pi)`, verify by exact `Orient` that no two edges of `E_bd` cross properly
   and no edge contains a vertex of another edge in its open interior, and that no boundary edge appears with duplicate identical endpoints
   from two triangles on the same side.
4. **Jordan-loop nesting is alternating (unsigned covering degree in `{0, 1}`):** Normalize every triangle of `m` on `Pi` to positive 2D
   orientation in `Pi`'s projection (if a region `R_j` has 3D normal opposite to `Pi`'s canonical normal, reverse its boundary edge
   directions when forming `E_bd+` so that **every** triangle of `m` on `Pi` contributes `+1` and opposite-normal sheets on the same
   unoriented plane can never cancel). Because (1)–(3) hold, `f` is a local immersion on every `R_j` and `f(E_bd+)` decomposes into
   edge-disjoint simple closed curves (possibly meeting only at non-overlapping pinch vertices where wedges are disjoint). The unsigned
   covering degree `d(x) = |f^-1(x)|` equals the signed winding number `W(E_bd+, x)` on `Pi \ f(E_bd+)`, is locally constant on each face,
   equals `0` on the unbounded component, and jumps by `+1` from right to left across every directed edge `e in E_bd+`. Therefore `d(x) <= 1`
   everywhere on `Pi \ f(E_bd+)` **iff** for one directed edge `e` of each boundary loop of `E_bd+`, the exact right-side limit
   `d_right(e) = lim_{eps -> 0+} W(E_bd+, midpoint(e) + eps * n_right(e))` equals `0` (hence `d_left(e) = d_right(e) + 1 = 1`; this holds
   identically for outer loops, hole loops, and opposite-normal overlapping sheets).

**Proof.**
- *Necessity (`=>`):* If `f` is globally injective on open triangles and flat edges, then `d(x) in {0, 1}` everywhere on `Pi \ f(E_bd+)`,
  so `d_right(e) = 0` and `d_left(e) = 1` on every boundary edge `e in E_bd+`; every interior vertex has link winding `+1`; wedges at
  every boundary vertex are disjoint; and no two boundary edges cross or overlap improperly.
- *Sufficiency (`<=`):* Every triangle is non-degenerate and, after orientation normalization into `E_bd+`, positively oriented (`Orient > 0`),
  and every flat edge joins two triangles on strictly opposite sides (`flat_edge`), so `f` is a local homeomorphism at every interior point
  of every triangle and flat edge. Conditions (1) and (2) extend local injectivity to every vertex of `U`. Thus `f : U -> Pi` is a compact
  branched-free local immersion with positively oriented boundary `E_bd+`. Because every triangle contributes `+1` (never `-1`, even when
  two regions of `m` on `Pi` carry opposite 3D normals), internal flat edges cancel pairwise and `d(x) = W(E_bd+, x) >= 0` on every face of
  `Pi \ f(E_bd+)`. By (3), `d(x)` is constant on each face and jumps by `+1` across `E_bd+` from right to left. Since `d(x) = 0` on the
  unbounded face, a face with `d(x) >= 2` exists iff some boundary edge `e in E_bd+` bounds such a face on its left (so `d_right(e) =
  d_left(e) - 1 >= 1`), and since `d_right` is constant along each loop of `E_bd+` (crossing no other edge by (3)), condition (4) detects
  it on that loop's representative edge.
- *Fallback:* Whenever any condition (1)–(4) fails for a region `R_j` (or a boundary conflict involves `R_j` and `R_k`), mark the affected
  region(s) `regionClipped[R] = false`. On `Spiral()` (450° self-overlapping bar), condition (3) immediately catches the crossing outer
  boundary edges and marks the top/bottom regions not embedded, preserving the exact per-triangle winding (`w[0] == 2`). On two identical
  or overlapping opposite-normal sheets of one mesh on `Pi`, condition (2)/(3)/(4) catches `d_right >= 1` and falls back cleanly.
- *Complexity:* Conditions (1) and (2) take O(n_Pi log n_Pi); condition (3) takes O(|E_bd+| log |E_bd+| + k_self); condition (4) takes
  O(|E_bd+| log |E_bd+|) via a single 2D sweep (or O(L_loops * log |E_bd+|) with a horizontal ray tree) — O(n_Pi log n_Pi) total, using only
  exact in-plane `Orient` of input vertices.

---

### 10.4 Exact 2D Coplanar Arrangement: Why Naive 2D AABB Trees Fail on Case R, and the Walk + Trapezoidal Map Solution

**Why a naive 2D triangle AABB tree stays Theta(n^2) on Case R.**
On Case S (2-ulp shift), the outer chords of `∂R_B` lie on the outer circle of `R_A`, where only O(1) wedges of `R_A` have overlapping 2D
AABBs. On Case R (0.25 shift), however, the outer chords of `∂R_B` pass through the **interior** of `R_A`'s disc: for any point `(x, y)` in
the first quadrant inside the disc, every fan wedge `(0, 0) - p_i - p_{i+1}` with `x_i >= x` and `y_i >= y` contains `(x, y)` in its 2D
AABB `[0, x_i] x [0, y_i]`. That produces Theta(n) wedge-box overlaps per chord across Theta(n) chords = **Theta(n^2)** queries.

**The O((n + k) log n) structure for an embedded region `R` on plane `Pi`:**
Each certified embedded region `R` on an active coplanar plane `Pi` has:
1. **Flat-edge adjacency (`adj[t][k]`):** Already known from `build_regions` (`first[e]`): for every triangle `t in R` and edge `k in {0,1,2}`,
   the neighbouring triangle `t' in R` across flat edge `k` (or `-1` if edge `k` is a boundary edge of `∂R`). Space O(|R|), build O(|R|).
2. **2D boundary-edge box tree (`bdTree(R)`):** A 2D `BoxTree` over ONLY the boundary edges `∂R` (conservative double AABBs of input corners).
   Build O(|∂R| log |∂R|).
3. **Deterministic trapezoidal map (`TrapMap(R)`, Seidel 1991):** Built over the edges of `R`'s triangulation (all endpoints are input
   vertices with exact `double` coordinates; no edges cross because `R` is certified embedded by Theorem E1!).
   - *Determinism (Stage 1 closed world, `.editorconfig` `G3D0001-9`):* Edges are inserted in a fixed deterministic pseudo-random permutation
     computed from pure `ulong` integer arithmetic (SplitMix64 seeded with `0` over indices sorted by canonical `(ComparePoints(p), ComparePoints(q))`
     — zero `System.Random`, zero floating-point, bit-identical across all runtimes and input orders).
   - *Complexity:* Expected O(|R| log |R|) build, O(|R|) space, **O(log |R|) exact point location** even on arbitrary n-wedge fans!
   - *Exact predicates:* Queries compare the query point `p` (input point or exact arrangement point) against trapezoid vertex x-coordinates
     and bounding edge lines using existing exact `Orient(t, a, b, p)` and exact coordinate comparison (`CompareCoord`). When `p` lies on a
     flat edge `e`, point location returns both incident triangles `(t1, t2)` of `R`; when `p` lies on a vertex `v` of `R`, it returns the
     incident triangle(s) of `v`.

**The three passes on an active coplanar plane `Pi`:**
Let `E(Pi)` be the certified embedded regions on `Pi`, `S(Pi)` the non-embedded/small coplanar triangles on `Pi`, and `B(Pi)` the set of
all **real segments** on `Pi`:
- every boundary edge `f in ∂R` of every `R in E(Pi)` (with its owning triangle and edge line key `4 * ti + 1 + k`),
- every edge of every triangle `U in S(Pi)` (line key `4 * ui + 1 + k`),
- every non-coplanar cut segment `s = W ∩ Pi` collected during proxy intersection (line key `4 * wi`).

For each segment `s in B(Pi)`, maintain:
- `carriers[s]`: list of `(triangle T, sub-segment s_T = s ∩ T)` across all meshes on `Pi` (starting with `s`'s own triangle if `s` is a
  boundary/singleton edge);
- `splitPoints[s]`: list of exact points where any flat edge or vertex of any embedded region `R in E(Pi)` meets `s`.

1. **Pass 2A — Walk every real segment `s in B(Pi)` through every other mesh's embedded region `R in E(Pi)` (and intersect against `S(Pi)`):**
   - **Boundary-chain fast path:** Group the boundary edges `∂R_B` of each region `R_B` into connected chains/loops `e_0, e_1, ...`. Locate
     only the first vertex `v_0` of each chain in `TrapMap(R)` (1 O(log |R|) query per loop; on `#1630`, 1 query for the entire outer ring
     of `B`). For each consecutive edge `e_i = (v_i, v_{i+1})`:
     - If `v_i` is inside `R` (at known triangle `T`), walk straight along `e_i` from `T` across flat edges `adj[T][k]` using exact `Orient`
       (Devillers–Pion–Teillaud 2002) until either `v_{i+1}` is reached inside `R` (carrying the ending triangle directly to `e_{i+1}`!) or
       the walk exits through a boundary edge `f in ∂R`.
     - Whenever `e_i` is outside `R` (or exits `∂R`), query `bdTree(R)` for any boundary edges of `∂R` that `e_i` re-enters (exact `Orient`
       crossing sorted along `e_i`'s direction `d`), resuming the walk inside `R` at each re-entry triangle.
   - **Isolated segments (non-coplanar cuts `W ∩ Pi` and singleton edges):** Locate endpoint `p` in `TrapMap(R)` (O(log |R|)) and check
     `bdTree(R)` for any entries across `∂R`, then walk across `R` identically.
   - **Per visited triangle `T in R` (with `M(s) != M(R)`):**
     - Clip `s` to `T` (producing the exact same segment `s_T = s ∩ T` as `clip_into(T, s)`): add `s_T` to `T.Segments` (or single point if
       `lo == hi`), and append `(T, s_T)` to `carriers[s]`.
     - For every flat edge `e in F(R)` crossed strictly by `s` at `x = s ∩ e` (constructed via `SegmentsPointImplicit` / `PlanesPointImplicit`,
       same canonical exact point in `merge_points`), add `x` to `splitPoints[s]`.
     - For every vertex `v` of `R` that `s` passes through (hit on the boundary of `T`), add `v` to `splitPoints[s]`.
   - **Against non-embedded/singleton triangles `S(Pi)`:** Query a 2D box tree of `S(Pi)` with `s` and clip `s` into each overlapping
     `U in S(Pi)` (`M(s) != M(U)`), appending `(U, s ∩ U)` to `carriers[s]`.

2. **Pass 2B — Distribute `splitPoints[s]` to all carriers of `s` (3+ layer conformity):**
   - For each `s in B(Pi)` with non-empty `splitPoints[s]`, deduplicate and sort `splitPoints[s]` along `s`'s direction `d` (O(m_s log m_s)).
   - For each carrier `(T, s_T) in carriers[s]`, binary-search the sorted `splitPoints[s]` for points `x` in `[s_T.P, s_T.Q]` (exact
     `compare_along(d, ...)`): add every such `x` to `T.Points` (unless `x` is a corner of `T`, which `prepare_touched` removes anyway).

3. **Pass 2C — Interior-vertex flat-edge touch pass (for strict bit-identity to `clip_into` line 2871):**
   - For each pair of overlapping embedded regions `(R_A, R_B)` from different meshes on `Pi`, and each **interior vertex** `v` of `R_B`
     (a vertex of `R_B` with no incident boundary edge in `∂R_B`) whose coordinates lie in `Box(R_A)`:
     - Query `TrapMap(R_A)` at `v` (O(log |R_A|)).
     - If `v` lands strictly in the open interior of a **flat edge** `e_A` shared by triangles `T_1, T_2 in R_A`, add `v` to `T_1.Points`
       and `T_2.Points`.

---

### 10.5 Exactness, Conformity, and Bit-Identity Proofs (P1–P6)

#### P1 — 3+ coplanar-layer conformity (Pass 2A + Pass 2B)

**Claim.** For any number of coplanar layers `L >= 2` on plane `Pi` (any combination of certified embedded regions `E(Pi)`, non-embedded or
culled triangles `S(Pi)`, and non-coplanar cuts `W ∩ Pi`), every real constraint segment `s in B(Pi)` receives the **exact same** set of
split vertices on every triangle `T` that carries a sub-segment `s_T = s ∩ T` (whether `s_T` is an interior constraint of `T` or a non-flat
side of `T`), so the triangulations of all coplanar layers are mutually conforming along every shared boundary edge and cut line.

**Proof.**
1. By construction, every output boundary between pieces of different regions/meshes on `Pi` lies on some real segment `s in B(Pi)` (either
   a boundary edge `f in ∂R`, an edge of a non-embedded triangle `U in S(Pi)`, or a non-coplanar intersection `W ∩ Pi`). No flat edge
   `e in F(R)` of an embedded region `R` separates two different stacks (P1–P3 of section 8 Stage 2).
2. Fix any real segment `s in B(Pi)` and any point `x` in the open interior of `s`. Where can a triangulation vertex `x` appear on `s` in
   ANY triangle `T` on `Pi` carrying `s`?
   - *Source 1 (another real segment `s' in B(Pi)`):* If `x = s ∩ s'` or `x` is an endpoint of `s'` on `s`, then `s'` is also in `B(Pi)` and
     is clipped into every triangle `T` containing `x` (by Pass 2A, for every layer containing `x`, since `T` contains an open neighbourhood
     of `x` or carries `s` on its non-flat side). Both `s` and `s'` are real constraints in `T` (or sides of `T`), so `prepare_touched` adds
     `x = s ∩ s'` to `T.Points` identically on every layer containing `x`.
   - *Source 2 (a flat edge `e in F(R_C)` or interior vertex `v` of an embedded region `R_C in E(Pi)`):* Because `x in s` lies inside `R_C`,
     Pass 2A walks `s` across `R_C` (entering via `TrapMap(R_C)` or `bdTree(R_C)` and stepping across every flat edge of `R_C` that `s`
     crosses without skipping any). Therefore Pass 2A visits `e` (or `v`) and inserts `x` into `splitPoints[s]`.
   - Because `splitPoints[s]` depends **only** on `s` and the set of all embedded regions `E(Pi)`, and Pass 2B distributes every
     `x in splitPoints[s] ∩ s_T` to **every** carrier `(T, s_T) in carriers[s]` — including `s`'s own triangle (non-flat side, rule (c)),
     every embedded triangle carrying `s` as a constraint (rules (a) and (b)), and every non-embedded triangle in `S(Pi)` carrying `s` —
     every layer carrying any interval of `s` containing `x` splits `s` at `x`.
3. In particular, this directly covers every `#1725` 3-layer counterexample (`ExactMeshBooleanRegionClippingTests`):
   - *Rule (a) (3 layers: flat edge of `C` crosses boundary edge `f` of `B` inside `A`):* Pass 2A walks `f in B(Pi)` through `R_C`, adds
     `x = f ∩ e_C` to `splitPoints[f]`; Pass 2B adds `x` to both `B`'s triangle (owner of `f`) and `A`'s triangle (carrier of `f`).
   - *Rule (b) (flat edge of `C` ends at vertex `v` in the interior of constraint `s`):* Pass 2A walks `s` through `R_C`, hits vertex `v`,
     adds `v` to `splitPoints[s]`; Pass 2B adds `v` to every carrier of `s`.
   - *Rule (c) (flat edge of `C` crosses non-flat side `f` of `T`, embedded or non-embedded `Spiral()`):* `f in B(Pi)` is walked through
     `R_C`, adds `y = f ∩ e_C` to `splitPoints[f]`, and Pass 2B adds `y` to `T`.

---

#### P2 — Strict bit-identity to current `RegionClipping = true` (exhaustive analysis of `clip_into` line 2871)

**Empirical observation (Case R, `master` `a9f483d5`).** On Case R (`Cylinder(16)` + copy shifted by `+0.25`, `RegionClipping = true`),
the union result has `524` triangles and **contains the apex vertex `cB = (0.25, 0, 0)`** on the bottom cap (and `(0.25, 1, 0)` on the top
cap), even though `cB` is an interior vertex of `R_B` (not on `∂R_B`) and `R_A` wins the overlap. Why? Because `cB` lies strictly on
`R_A`'s horizontal flat spoke from `(0, 0, 0)` to `(0.5, 0, 0)`: under current `RegionClipping = true`, flat spokes of `R_B` starting at
`cB` touch the adjacent wedge of `R_A` in the single point `cB` (`lo == hi`), triggering `clip_into` line 2871 (`t.AddPoint(lo)`), which
`prepare_touched` never strips as a ghost; and because `cB` is an input vertex (`keep[cB] = true`), `ExactPlanarSimplify` keeps it.

**Theorem (Bit-identity of Stage 5 to Stage 2/4 `RegionClipping = true`).**
For every triangle `T` on plane `Pi`, the canonical geometric sets `(T.Segments, T.Points)` produced by Passes 2A + 2B + 2C equal those
produced by current `RegionClipping = true` (`intersect_coplanar` + `prepare_touched` + `ghost_points`). Consequently, `ExactMeshBoolean.Result`
is **bit-identical** (same vertices, triangles, IDs, and SHA-256 hash).

**Proof (exhaustive case analysis).**
1. **`T.Segments` (real constraints):** Every segment surviving ghost removal in current `prepare_touched` is the clip `s ∩ T` (with `lo != hi`)
   of a non-coplanar cut `W ∩ T`, an edge of a non-embedded/culled coplanar triangle `U`, or a non-flat edge `f in ∂R_B` of an embedded
   region `R_B` (`M(B) != M(T)`). Pass 2A visits every triangle `T` that any such `s in B(Pi)` meets and adds the exact same clipped
   segment with the exact same `Line` key. Thus `T.Segments` is identical (same set, same tie-breaking `Line` keys after `prepare_touched`'s
   sort).
2. **`T.Points` from real constraints and `ghost_points` rules (a)–(c):**
   - Endpoints and pairwise crossings of real constraints come from identical `T.Segments` in `prepare_touched`.
   - Every point added by `ghost_points(T, ti, g, grid, real)` is either (a) a proper crossing `g ∩ a`, (b) an endpoint of `g` in the open
     interior of a real constraint `a`, or (c) an endpoint of `g` on a non-flat side `f` of `T`, where `g = e_C ∩ T` is the clip of a flat
     edge `e_C in F(R_C)` (`M(C) != M(T)`). In all three cases the point lies on a real segment `s in B(Pi)` carried by `T` (either `a ⊂ s`
     or `f = s`) and on `e_C` (crossing or endpoint). Pass 2A + Pass 2B add every such point to `T.Points` (and no others).
3. **`T.Points` from degenerate single-point flat-edge clips (`clip_into` line 2871, `lo == hi`):**
   Suppose a flat edge `e_C = [v_1, v_2] in F(R_C)` meets closed triangle `T in R_A` in a single point `{p} = e_C ∩ T`. Four exhaustive
   subcases for the location of `p in T`:
   - *Subcase 3.1 (`p` is a corner of `T`):* `prepare_touched` line 2987 removes all three corners of `T` from `T.Points`. Zero effect.
   - *Subcase 3.2 (`p` lies in the open interior of a non-flat side `f` of `T`):* `f in B(Pi)`, so Pass 2A walks `f` through `R_C`, hits `p`
     (an endpoint of `e_C` on `f`), and Pass 2B adds `p` to `T.Points`.
   - *Subcase 3.3 (`p` lies in the open interior of `T`):* Impossible for non-degenerate `e_C` (`v_1 != v_2`): a segment containing an
     interior point of `T` intersects `T` in a non-degenerate segment (`lo != hi`).
   - *Subcase 3.4 (`p` lies in the open interior of a flat side `e_A in F(R_A)` of `T`):* Since `T` fills an open half-plane on one side of
     line `e_A` near `p`, `e_C ∩ T = {p}` is possible **only if** `p` is an endpoint of `e_C` (`p in {v_1, v_2}`) and the open segment `e_C`
     lies in the opposite half-plane from `T`.
     - If `p in ∂R_C` (boundary vertex of `R_C`), then `p` is an endpoint of a boundary edge `f_C in ∂R_C ⊂ B(Pi)`. Pass 2A walks `f_C`
       through `R_A` and hits `p` on `e_A` (or adds `p` directly as an endpoint of `f_C ∩ T` in `T.Segments` / `T.Points`).
     - If `p not in ∂R_C` (interior vertex of `R_C`), then `R_C` has a full 360° fan of flat edges around `p` (Theorem E1 condition 1), so
       edges of `R_C` enter both open half-planes of `e_A`; current `RegionClipping = true` adds `p` via line 2871 to **both** triangles
       `T_1, T_2 in R_A` sharing `e_A`. **Pass 2C** queries `TrapMap(R_A)` at every interior vertex `p` of `R_C` and adds `p` to `T_1.Points`
       and `T_2.Points` whenever `p` lands in the open interior of a flat edge `e_A`.
4. **From identical `(T.Segments, T.Points)` to bit-identical `ExactMeshBoolean.Result`:**
   - `touched_points(T)` sorts `T.Points` by exact geometric `ComparePoints`; `prepare_touched` sorts `T.Segments` by `(ComparePoints, Line)`.
   - `ExactTriangulation2` evaluates exact geometric `Orient`/`InCircle` in `ComparePoints` order.
   - `ExactMeshBoolean` orders kept pieces geometrically (`#1464`), `ExactPlanarSimplify` runs in `ComparePoints` order (`#1464`), and
     `ExactPoint3.ToDouble()` is correctly rounded to nearest-even (`#1484`) depending only on exact coordinates, never on `PointKey` or
     construction provenance.
   - Together with P3 (identical `coplanar_stack` sets and region ranks), `ExactMeshBoolean.Result` is **bit-identical**.

*(Note: Pass 2C costs O(n log n) total — on `#1630` it queries only the single cap apex `cB` in `R_A` and `cA` in `R_B`, i.e., **2 queries**!
Keeping Pass 2C guarantees bit-identity at negligible cost without needing an owner exception for Case R.)*

---

#### P3 — Exact `coplanar_stack` via 2D point location

In `ExactMeshBoolean.coplanar_stack`, for a piece `ot` of source triangle `T` belonging to a certified embedded region `R_A` on active plane
`Pi`, we need the ascending list of coplanar triangles `U` (`M(U) != M(T)`) whose closed set contains `c = centroid(ot)`.
- For each other mesh's certified embedded region `R_B in E(Pi)` with `Box(R_B)` containing `c` (conservative piece box filter): query
  `TrapMap(R_B)` at `c` (exact `Orient`, O(log |R_B|)). Because `R_B` is embedded (Theorem E1), `c` lies in:
  - `0` triangles of `R_B` if `c not in R_B`;
  - `1` triangle `U in R_B` if `c` is strictly inside `U` (or on a boundary edge of `∂R_B`);
  - `2` triangles `U_1, U_2 in R_B` if `c` lies on a flat edge of `R_B`;
  - `deg(v)` triangles of `R_B` if `c` equals an interior vertex `v` of `R_B` (never happens for a piece centroid unless degenerate, handled
    by returning the incident triangles around `v` if `c == v`).
- Confirm with `inside_coplanar` (or directly from exact `TrapMap` containment), merge with any hits from `T.Coplanar` (non-embedded /
  singleton coplanar triangles on `Pi`), and sort ascending.
- **Result:** Identical stack entries, identical `representative` flag, and identical `region_listed_before` windings, in O(log |R_B|) per
  piece instead of O(|R_B|).

---

#### P4 — Output-sensitive complexity bound

Let `n` be the number of triangles on plane `Pi`, `b = |B(Pi)|` the number of real segments on `Pi`, `k_BB` the number of crossings among
real segments, `k_FB` the number of crossings between real segments and flat edges of embedded regions, and `P` the number of output pieces
on `Pi`:
- `build_regions` + plane grouping: O(n).
- Theorem E1 embedding certificate: O(n log n + b log b + k_self).
- `proxyTree` build + proxy pair search (coplanar region pairs + non-coplanar walks): O(n log n + k_NC).
- `TrapMap(R)` and `bdTree(R)` builds: O(n log n) time, O(n) space.
- Pass 2A (chained boundary walks + isolated segment walks): O(b log n + k_BB + k_FB).
- Pass 2B (split-point distribution): O((b + k_FB) log n).
- Pass 2C (interior-vertex flat-edge touch queries): O(n log n).
- `coplanar_stack` (P3): O(P * L_Pi * log n).

**Total on `#1630` (both Case S and Case R):** `b = O(n)`, `k_BB = O(1)`, `k_FB = O(n)`, `k_NC = O(n)`, `P = O(n)` => **strictly O(n log n)**
across every stage of the arrangement and classification (`<= x2.2` theoretical doubling factor, well below the `<= x2.5` gate!).
**Total on non-coplanar inputs (e.g., spheres, curved T6 models):** 0 large regions => **zero overhead** beyond `build_regions`'s single
filtered `Orient3d` check per shared edge.

---

#### P5 — No new predicate or error bound, and Determinism Stage 1 compliance

Every geometric predicate in Stage 5 calls an existing exact predicate of `ExactMeshArrangement` / `ExactPredicates`:

| Site | Predicate called | Error bound added? |
|---|---|---|
| `build_regions` / `flat_edge` | `ExactPredicates.Orient3d`, `Orient` (input points) | None (unchanged from `4B-0`) |
| Exact normalized plane key | `BigInteger.GreatestCommonDivisor` (once per region) | None (exact integer arithmetic) |
| Theorem E1 (vertex links, wedges, `E_bd`, nesting) | `Orient` (input points) + exact double AABBs | None |
| Non-coplanar proxy `(R_A, W)` | `ExactPredicates.Orient3d`, `plane_points`, existing `intersect` | None |
| `TrapMap(R)` build & query | `Orient(t, a, b, p)`, exact `CompareCoord` (input `double` vs `ExactPoint3`/filtered approx) | None (existing point interval / exact fallback) |
| Pass 2A walk & `clip_into` | `Orient`, `between`, `compare_along`, `SegmentsPointImplicit` / `PlanesPointImplicit` | None |
| Pass 2B / 2C / `coplanar_stack` | `compare_along`, `TrapMap` query, `inside_coplanar` | None |

**Determinism Stage 1 (`G3D0001-9`, `.editorconfig`):**
- `TrapMap(R)` uses a pure-integer SplitMix64 permutation over edges sorted by canonical `(ComparePoints(p), ComparePoints(q))` — no
  `System.Random`, no `Dictionary` iteration order, no floating-point tie-breaking.
- Region lists, plane groups, and `carriers[s]` are processed in deterministic canonical order (region root ID / exact plane key / edge
  line key).
- Any new parallel loop (e.g., parallel per-plane Stage 2 execution or parallel `proxyTree` queries) gets a reviewed entry in
  [core/ExactCodeAllowList.cs](../../core/ExactCodeAllowList.cs) (`G3E0002`) and must pass `ExactBooleanDeterminismTests`
  (`SerialEqualsParallel_BitIdentical`).

---

#### P6 — Compatibility with existing features and gates

- **`BooleanCertificate`:** Unchanged — `RegionOf`, `regionClipped`, pieces, and stacks have the exact same meaning and values.
- **`PreserveTriangleGroups` (`#1764` 2A):** Unchanged — group seams remain non-flat edges in `build_regions` and therefore real segments in
  `B(Pi)`.
- **`RegionClipping = false`:** Unchanged — bypasses Stage 5 completely.
- **`EnableEarlyPieceBudgetCheck`:** Already gated on `!RegionClipping`; unchanged.

---

### 10.6 Staged implementation & verification plan (starts only after PR `#2017` merges)

One feature PR (clean commits, no stacked PRs) gated behind an internal comparison flag `internal bool LinearCoplanarPairs = true;` (allowing
direct bit-for-bit differential tests `LinearCoplanarPairs = true` vs `false` on every test case):

1. **Commit 1 — Theorem E1 embedding certificate + deterministic `TrapMap` (2D point location):**
   - Pure exact 2D helpers in `ExactMeshArrangementRegions.cs` (or new `mesh_ops/ExactMeshCoplanarPlane.cs`, added to `.editorconfig` exact
     & determinism lists and appropriate Stryker shard).
   - Unit tests: fans (`K = 16..240`), grids, polygons with holes, nested islands, pinch vertices, `Spiral()` (450° self-overlap rejected),
     branch-point double-wrap (rejected), identical-corner duplicate triangles (rejected), `Similarity.All()`, `SerialEqualsParallel`.
2. **Commit 2 — Region-Proxy 3D BVH + non-coplanar proxy intersections:**
   - Wire `proxyTree[m]` and non-coplanar `(R_A, W)` / `(R_A, R_B)` walks into `find_intersections`.
   - Differential tests: exact same non-coplanar segments and output hashes vs `LinearCoplanarPairs = false`.
3. **Commit 3 — Passes 2A, 2B, 2C + `coplanar_stack` 2D point location:**
   - Wire Stage 2 coplanar plane arrangement and `ExactMeshBoolean.coplanar_stack` region query.
   - Differential bit-identity gate: `LinearCoplanarPairs = true` vs `false` produces **bit-identical SHA-256 hashes** on:
     - all `ExactMeshBooleanRegionClippingTests` (including Case S, Case R with `cB`, all 3-layer `#1725` cases, `Spiral()`, culled regions,
       and `Rule (b)` flat-edge-ending-on-constraint),
     - `region-clipping-corpus`,
     - T6 (294/294) and seam tubes,
     - `Similarity.All()` (`2^k` scales bit-identical), reuse (`Compute()` twice), determinism (`SerialEqualsParallel`).
4. **Commit 4 — Benchmarks, gates, and review:**
   - Order-balanced median-of-5 A/B on `CoplanarRegionClipping` (S and R rings 61..961, `SizeCases` grid boxes & crossing spheres) and T6:
     - **Gate:** S ring 481 `<= 0.6 s` (4 cores), ring 961 `<= 1.8 s`, doubling factor **`<= x2.5`** through ring 961; zero regression on
       crossing spheres and T6.
   - Independent exact-code review (`docs/REVIEW_CHECKLIST.md`, `tools/review_triggers.py`), full local CI, and incremental mutation gate on
     `arrangement-1..4` and `boolean-1..9`.

