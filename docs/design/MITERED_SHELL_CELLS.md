# Mitered offset: disjoint shell cells instead of overlapping prisms (design note, #2040)

Status: design note and a throwaway counting prototype; no library code. The question: can `MeshMiteredOffset` shrink the exact arrangement it builds (about 800 pieces per input vertex on a smooth non-convex solid, the cost measured in [#2040](https://github.com/HarmenGrosseDeters/geometry3Sharp/issues/2040)) by replacing the overlapping face prisms with cells that do not overlap?

## 1. Problem (measured)

`Inward` and `Outward` put one prism per face (plus wedges and corner polyhedra) into one exact arrangement. Neighbouring prisms overlap in thin lens-shaped slivers, and the 5 or 6 prisms of a vertex star overlap each other around the vertex. On the cube sphere (`Sphere3Generator_NormalizedCube`, radius 1, d = 0.1) the arrangement has about 800 triangles per input vertex whatever d is (up to about 0.3 R), 1.39 million pieces at 16 edge vertices, 1.3 % of which end up on the result; the time is about 15 us per piece (diagnosis comment on #2040). #2046 (cell-graph classification) took 24 s to 17 s at 16 edge vertices; the pieces themselves are the remaining cost.

## 2. Idea

Use non-overlapping cells: the shell near a convex edge is the union of two prisms that overlap in a lens, but it is also the union of two cells that only touch along the bisector plane of the edge (every point of the shell assigned to the nearest face plane). The arrangement then has the cells' triangles, each wall shared by two cells appearing twice as coincident triangles (one stack, not a crossing), instead of the crossing curves of the overlaps.

**Exactness for a convex solid (the proof).** For a convex solid S with face planes (n_f, c_f) (dist_f(x) = c_f - n_f . x) the shell is {x in S : min_f dist_f(x) <= d} and the nearest plane's projection lies in its face (the proof in the comment above `try_convex_inset`). Hence the cells C_f = {x : 0 <= dist_f(x) <= d, dist_f(x) <= dist_g(x) for all g} are convex polytopes (the bisector half-spaces (n_g - n_f) . x <= c_g - c_f), their union is the shell, and two cells meet only in their common bisector wall, where both sides have the same set {x in W_fg : dist_f = dist_g <= dist_h for all h, <= d}: the walls are shared exactly as sets. For a non-convex solid this is false (the projection of the nearest plane may leave its face), so the partition is valid only between two faces that share a convex edge and then only near it; see 5.

## 3. Prototype (counting only, throwaway, not committed)

Test code on convex inputs: the cube sphere with every reflex edge flipped (the convex hull of its vertices, outer-side distance below 3e-16), cells built from the plane sets above with triple-plane vertices welded on a 2e-10 grid (so both cells use the same doubles), each wall fanned from its lexicographically smallest vertex (the same triangles on both sides), then `ExactMeshBoolean(S, cells, Difference)` with the offset's options, against the general path of the offset on the same S (convex fast path off; both without the cell-graph classification, so the two columns are comparable):

| EdgeVertices | d | pieces general | pieces cells | fewer | time general | time cells | result volume |
|---:|---:|---:|---:|---:|---:|---:|---|
| 4 (108 tris) | 0.1 | 24 140 | 6 742 | 3.6x | 0.48 s | 0.26 s | equal to 9 digits |
| 8 (588) | 0.1 | 157 960 | 34 598 | 4.6x | 2.0 s | 1.6 s | equal |
| 12 (1452) | 0.1 | 410 478 | 81 030 | 5.1x | 7.2 s | 3.9 s | equal |
| 12 | 0.3 | 411 828 | 80 980 | 5.1x | 8.2 s | 4.3 s | equal |
| 12 | 0.5 | 494 810 | 81 000 | 6.1x | 8.4 s | 4.9 s | equal |

Reading: the cell arrangement does not depend on d (as the shell cells do not overlap, only the depth of the bottoms changes), and the union of the cells gives the general path's solid to nine digits, so the construction is right. The estimate of the diagnosis (about 9x fewer pieces) is **not** confirmed: 3.6x to 6.1x measured, 5x at 12 edge vertices. About 55 % of the cell triangles pair up as exact coincident walls (5 352 of 11 400 distinct triangles at 12 edge vertices appear twice, 4 896 once, 1 152 three times or more); the rest of the pieces come from cells that still overlap (the prototype's cells have a summed volume 17 to 60 % above the shell's, cause not found) and from degenerate slivers of the prototype's polygon fans. A construction that is exact by design (5) could be nearer the floor of about one piece per wall triangle pair (about 10 000 at 12 edge vertices), which is unproven. At 16 and 20 edge vertices the prototype's slivers made the cells an open mesh (refused by the boolean), so the measured range stops at 12.
The prototype source is attached to the issue comment that links this note.

## 4. How the walls would stay exact (the #1806 crack history)

A union of rounded intermediate results cracks along the faces that two parts share only up to rounding (#1806: measured). The cells must therefore share their walls by construction, not by computing them twice:
1. **Walls once.** Compute every bisector wall polygon once per face pair (f, g), as an indexed list of vertices from a vertex cache keyed by the sorted plane indices that define it (three planes, or four for an interior equidistance point; an input vertex is a fixed vertex), triangulate it once by a rule that depends only on the vertex ids, and give both cells the same triangles with opposite orientation. Coincidence is then bit for bit, not up to rounding.
2. **Tops are the input triangles** (the cell's top face is the input triangle itself, as the prism's cap is today), **bottoms** lie on the shifted plane and form the result's boundary: only they carry the rounding the result has anyway (the rounding repair of the exact boolean moves a vertex by at most 5 % of d, `RoundingMaxDisplacement`).
3. Vertex points of three or four planes are computed in exact arithmetic and rounded once to doubles (the same machinery as `emit_vertex_corner_clipped`, exact indexed half-space clipping); the cell mesh is a plain `DMesh3` of doubles, as today.
4. Degenerate concurrency (more than four planes through one point: a regular vertex star whose shifted planes meet in one apex) must resolve to one cached vertex, not to several within rounding: the prototype's welding grid is not an acceptable rule, it needs a symbolic or exact rule (the same problem as the weld of the convex fast path, 1e-3 d there).

## 5. Where the partition applies, and what stays

- **Convex edge in `Inward` (reflex edge in `Outward`):** prisms of the two faces overlap; cut both by the bisector plane through the edge. The miter limit and bevel clamps act on wedges only, so they do not change here.
- **Reflex edge in `Inward` (convex in `Outward`):** prisms diverge, a wedge fills the gap with the miter / bevel logic; unchanged. A bisector cut between two faces that share a reflex edge would leave the part of one prism outside the other prism uncovered (the nearest-plane argument fails), so no cut is made there.
- **Vertex stars:** the cube sphere has 12 to 16 % reflex edges, so most stars mix both kinds; the corner polyhedra of the reflex vertices stay. Where the faces of a star are not all pairwise cut (a reflex edge between them) leftover overlaps remain, the piece reduction on such inputs is below the convex-only table above (unmeasured; the prototype covers convex inputs, where the fast path of #2022 already exists).
- The convex-only case is already solved by `ConvexInsetEnabled` (closed form, milliseconds); the cells matter for non-convex inputs only.

## 6. Effect on the certificate and the verification

The boolean, its certificates (`RecordCertificate`) and `RoundingClean` are unchanged: it is the same `ExactMeshBoolean` call on other input polyhedra. `verify_result_distances_core`, `NotCleanReason` and the self-intersection check judge the result as before. What changes: `PolyhedraCount` (cells instead of prisms), the triangulation of the result (the same solid, other triangles, so it changes the default output bit for bit: the owner's decision as for #1806 options B and C), and the proof obligations: (a) that the cells' union equals the prisms' (plus wedges and corners) union for the non-convex case, (b) that the shared walls are bit-identical, (c) invariance over `Similarity.All()` (the vertex cache keyed by plane indices is invariant under 2^k scaling; the exact rounding of the cell vertices must be too).

## 7. Prior art (papers only)

- Cao et al., [Robust and Feature-Preserving Offset Meshing](https://arxiv.org/html/2412.15564v1): mitered offsets with exact rational arithmetic and spatial domain decomposition, to keep the arrangement local.
- Zint et al., [Topological Offsets](https://cims.nyu.edu/gcl/papers/2025-Topological-Offsets.pdf): combinatorial offsets on a background tetrahedral mesh; an approximate, non-mitered result, so another semantics.
- Jacobson et al. 2013, [generalized winding numbers](https://users.cs.utah.edu/~ladislav/jacobson13robust/jacobson13robust.pdf), and Zhou et al. 2016, [Boolean Operations using Generalized Winding Numbers](https://arxiv.org/pdf/1601.07953): the classification used by the boolean.
None analyses the piece count of overlapping prisms.

## 8. Assessment

| | |
|---|---|
| Measured upper bound (convex inputs) | 3.6x to 6.1x fewer pieces, 1.25x to 1.9x faster (12 edge vertices: 7.2 s to 3.9 s); not the 9x estimated |
| Expected on the cube sphere (15 % reflex edges) | below that; unmeasured. At 16 edge vertices (17 s after #2046) perhaps 8 to 10 s; 32 edge vertices stays above 20 s |
| Cost | large: new polyhedron generation with an exact vertex cache and shared walls, a degenerate-concurrency rule, a proof for the non-convex rule, changes the default triangulation (owner) |
| Stop rule of #2040 (well under 20 s on the sphere, normal stratum not slower) | not shown at 16 edge vertices (the convex-only gain would give about 8 to 10 s, the real input is mixed), not met at 32 |
Recommendation: do not implement now. If the owner wants the sphere family under 20 s beyond 16 edge vertices, the next step is a prototype with exactly shared walls and a cell construction for the mixed convex / reflex star, with the same counting, before any library code.
