// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace g3
{
    /// <summary>
    /// Input-face provenance of one triangle of an <see cref="ExactMeshBoolean"/> result: which input mesh and which
    /// triangle of that mesh produced it, and whether its orientation is reversed relative to that input triangle
    /// (for example on the cut cavity of a Difference, or after input reorientation).
    /// </summary>
    public struct TriangleProvenance : IEquatable<TriangleProvenance>
    {
        /// <summary> index into the input meshes (0 for MeshA, 1 for MeshB, or index into Meshes), or -1 if none </summary>
        public int MeshIndex;
        /// <summary> triangle id in the corresponding input mesh, or -1 if none </summary>
        public int SourceTriangle;
        /// <summary> true if the output triangle's orientation is opposite to the source input triangle </summary>
        public bool Reversed;

        /// <summary> sentinel value for an unused triangle id or missing provenance </summary>
        public static readonly TriangleProvenance None = new TriangleProvenance { MeshIndex = -1, SourceTriangle = -1, Reversed = false };

        /// <summary> true if MeshIndex and SourceTriangle are non-negative </summary>
        public bool IsValid { get { return MeshIndex >= 0 && SourceTriangle >= 0; } }

        /// <summary> exact component-wise equality </summary>
        public bool Equals(TriangleProvenance other)
        {
            return MeshIndex == other.MeshIndex && SourceTriangle == other.SourceTriangle && Reversed == other.Reversed;
        }

        /// <summary> exact component-wise equality </summary>
        public override bool Equals(object obj)
        {
            return obj is TriangleProvenance other && Equals(other);
        }

        /// <summary> deterministic integer hash </summary>
        public override int GetHashCode()
        {
            return ((MeshIndex * 397) ^ (SourceTriangle * 17)) ^ (Reversed ? 1 : 0);
        }

        /// <summary> exact equality </summary>
        public static bool operator ==(TriangleProvenance a, TriangleProvenance b) { return a.Equals(b); }
        /// <summary> exact inequality </summary>
        public static bool operator !=(TriangleProvenance a, TriangleProvenance b) { return a.Equals(b) == false; }
    }

    /// <summary>
    /// Boolean operations (union, intersection, difference) of two triangle meshes, with exact arithmetic:
    /// the intersection curves, the retriangulation and the inside/outside decisions are computed exactly
    /// (ExactMeshArrangement), so touching, coplanar and nearly degenerate configurations give a closed
    /// result, at any scale. Only the output vertex coordinates are rounded to double.
    ///
    /// The solid of a mesh is where its winding number is positive (Zhou et al., "Mesh Arrangements for Solid
    /// Geometry", 2016), so self-intersecting meshes, nested and overlapping shells and duplicated faces are
    /// handled. The triangles of both meshes are split along all intersections, also of a mesh with itself.
    /// For each patch of pieces between intersection curves, the winding numbers of both meshes on its front
    /// side are counted exactly along a ray (signed crossings); the back side differs by the orientations of
    /// the triangles at the patch. A piece is part of the result if the operation is true on one side and
    /// false on the other, oriented towards the false side. Pieces where several triangles coincide are
    /// output once.
    ///
    /// The winding numbers are exact for meshes that are closed in the winding number sense (every edge used
    /// equally often in both directions; non-manifold edges and self-intersections are allowed). Other (open) meshes
    /// are refused by default (AllowOpenMeshes is false: Status OpenInput, unless the mesh has the role Sheet). With
    /// AllowOpenMeshes for such meshes the generalized winding number is used (Jacobson et al. 2013, fast approximation), with the
    /// solid where it is above 0.5, evaluated at every output piece (it varies within a patch: see Performance of open
    /// inputs below); then the result is generally not closed, also along edges where an open boundary
    /// of an input meets other pieces and the kept pieces run the edge the same way (ConflictEdges). An inside-out mesh (winding
    /// number -1) has an empty solid. A mesh with inconsistently oriented triangles (flipped faces) that is closed once
    /// they are oriented consistently is refused by default (Orientation = Refuse, Status InconsistentOrientation): which
    /// side is inside is not in the data, and the earlier rule (keep the orientation of the larger part by area) turned eg
    /// a cube tool with three of its six faces flipped into an empty tool, silently (#1210). With Orientation =
    /// AreaMajority (and always for a mesh that stays open, with AllowOpenMeshes) each component (triangles connected
    /// across edges with two triangles, by vertex position) is oriented consistently, keeping the orientation of the
    /// larger part by area (ReorientedTriangles); components that cannot be oriented are left as they are. With Orientation =
    /// ByNesting, an input that is closed modulo 2 and embedded is oriented by nesting instead (the front of every triangle faces
    /// the even side; one exact ray per component, no area), also where it is consistently oriented, so an inside-out cube
    /// becomes a cube; it is refused with SelfIntersectingInconsistent if it self-intersects and is inconsistently oriented.
    /// InsideOutCells (with CountInsideOutCells) reports the closed components that are inside-out (their solid is empty or reversed). Where solids touch along an edge, the result is
    /// non-manifold there when welded by position, by design (as in Manifold): the triangles at such an edge are split
    /// into manifold pairs with copies of its vertices (NonManifoldEdges); Contacts counts the positions with two or more
    /// vertices, so that a caller that welds (eg writes STL) knows. Two different exact points that round to one double
    /// would be such a contact as well, one the exact solid does not have: SafeRounding separates them (see
    /// MeshRoundingRepair.InitialFalseContacts) and RoundingClean requires that none is left. Degenerate (zero-area) input
    /// triangles are dropped. The rounding of new vertices can create tiny self-intersections, and intersection
    /// points that nearly coincide give degenerate slivers: SafeRounding repairs both after the rounding
    /// (MeshRoundingRepair, verified with exact predicates on the doubles), ComputeExactVertices gives the
    /// exact rational coordinates of the vertices instead.
    /// New vertices that lie exactly inside a flat region of the result or on a straight edge between two flat
    /// regions (eg the crossings of the edges of overlapping coplanar faces) are removed and the regions
    /// retriangulated (SimplifyFlatRegions, ExactPlanarSimplify), so that repeated booleans do not split the
    /// faces again and again at rounded points.
    ///
    /// Usage: construct with the two meshes and the operation, call Compute(), and read Result (a new mesh;
    /// the inputs are not modified). Compute() returns false and sets Error for null inputs, non-finite
    /// coordinates, open meshes when AllowOpenMeshes is false, or a result that is not clean with StrictRounding; it throws InvalidOperationException in the
    /// (not expected) case that no non-degenerate ray is found. Result has no normals, colors, UVs or groups.
    /// Compute() can be called again after changing the meshes or the operation.
    ///
    /// Cost: exact predicates behind floating-point filters (BigInteger only where the filters cannot decide);
    /// slower than floating-point methods, the phases run in parallel.
    ///
    /// Performance of open inputs: an open mesh's generalized winding number is evaluated at every output piece (one
    /// fast-winding query per piece and open mesh), not once per patch as the exact winding numbers of closed meshes;
    /// on the open Thingi10K cohort of docs/design/LEVY_CLASSIFICATION.md (21 models, 63 operations) that costs 4.3
    /// times the total time of the per-patch evaluation (classification 18 times; up to 10 times on single
    /// operations, about 100 s). Closed inputs are not affected.
    /// Orientation (Refuse, AreaMajority, ByNesting) and CountInsideOutCells apply to the solid inputs only: a sheet is used as given, never reoriented, never oriented by
    /// nesting and never counted as inside-out (its orientation is the caller's statement, checked by prepare_sheet).
    /// Roles: an input can be given the role Sheet (Roles): an open, oriented cutting surface that is the tool of a Difference. Its
    /// normals point away from the part that is cut off: the cells of the first mesh (closed) that the sheet divides are labelled
    /// from the sheet pieces around them, front 0 (kept) and back 1 (inside the tool), exactly; where that is not possible (a free
    /// edge of the sheet inside the first mesh, a cell on both sides of the sheet, a part of the first mesh that the sheet does not
    /// touch, a sheet that is not an oriented manifold surface, a Union or Intersection) Compute() fails with Status SheetRefused and
    /// SheetReason, and nothing is guessed or repaired. The side convention is fixed: the front side of the sheet (where its normals point) is kept, the tool
    /// is behind it; a sheet that only touches the first mesh's surface, with no piece inside, separates nothing and is refused as UncutComponents.
    /// The part of the first mesh that the sheet does not touch is handled by
    /// SheetUncutSide where the first mesh has one shell and every part of the sheet (and of any other tool inside it) shares an edge with its surface or with a part that does; with several shells, or a part that floats, the nesting of the shells would be needed and the sheet is refused (SheetRefusal.UncutComponents, FloatingComponent).
    /// Prefer this class over <see cref="MeshBoolean"/> (floating-point, not robust, union of closed meshes
    /// only). Use <see cref="gs.MeshWindingNumberBoolean"/> instead when a remeshed, volumetric result is
    /// acceptable and very broken input (triangle soups) must give a closed mesh.
    ///
    /// Implemented from the papers cited here and in ExactMeshArrangement, no code taken over (docs/SOURCES.md).
    /// </summary>
    public class ExactMeshBoolean
    {
        /// <summary>
        /// the boolean operation; Difference is A minus B. With more than two meshes (Meshes): Union is inside
        /// any of them, Intersection inside all of them, Difference inside the first and none of the others.
        /// </summary>
        public enum Operations { Union = 0, Intersection = 1, Difference = 2 }

        /// <summary> result code of Compute() </summary>
        public enum BooleanStatus
        {
            /// <summary> Result is set (possibly empty, eg the intersection of disjoint meshes) </summary>
            Success = 0,
            /// <summary> no input mesh, a null mesh, or non-finite coordinates (see Error) </summary>
            InvalidInput = 1,
            /// <summary>
            /// a mesh is not closed in the winding number sense while AllowOpenMeshes is false (after flipped
            /// triangles are reoriented, see ReorientedTriangles)
            /// </summary>
            OpenInput = 2,
            /// <summary> Compute() was not called yet </summary>
            NotComputed = 3,
            /// <summary>
            /// StrictRounding: the rounded result is not clean within the relative bound (see Error: the defects
            /// left, where, and the drift the smallest rejected edit needed); Result is null
            /// </summary>
            RoundingNotClean = 4,
            /// <summary>
            /// MaxPieces: the arrangement would have more pieces than that (Counts["predicted_pieces"], or the certified
            /// Counts["piece_lower_bound"] with EnableEarlyPieceBudgetCheck); found before its
            /// triangulation, Result is null
            /// </summary>
            BudgetExceeded = 5,
            /// <summary> Cancellation was cancelled during Compute(); Result is null </summary>
            Cancelled = 6,
            /// <summary>
            /// Orientation = Refuse: a mesh is closed only after some of its triangles are flipped (inconsistently oriented
            /// faces); Error names the mesh and how many triangles disagree with the orientation of the larger part. Result is null
            /// </summary>
            InconsistentOrientation = 7,
            /// <summary>
            /// Orientation = ByNesting: a mesh that is closed modulo 2 has triangles that meet beyond a common edge or vertex
            /// (self-intersections, a vertex on another triangle's edge or face, coincident faces: SelfIntersectingPairs of its own
            /// arrangement is not 0) and some of its components are inconsistently oriented. Which side of a triangle is inside
            /// is then not decided by the parity of crossings (it alternates within the triangle), so the mesh cannot be
            /// oriented by nesting; Error names the mesh and the numbers. Result is null
            /// </summary>
            SelfIntersectingInconsistent = 8,
            /// <summary>
            /// an input with the role Sheet cannot be used as stated (see SheetReason, Error and the Sheet witness fields); Result is null.
            /// A sheet is never repaired, reoriented or classified by generalized winding numbers: it is an exact tool or it is refused
            /// </summary>
            SheetRefused = 9
        }

        /// <summary> the role of an input mesh (see Roles) </summary>
        public enum InputRole
        {
            /// <summary> a solid: the points with winding number above 0 (the default) </summary>
            Solid = 0,
            /// <summary>
            /// an open, oriented cutting surface used as a tool of a Difference: the part of the first mesh behind it (the side its normals
            /// point away from) is inside the tool, the part in front of it is outside. Exact, with no threshold: it needs the first mesh
            /// closed, the sheet an oriented manifold surface (every edge once or in both directions twice), no free edge of the sheet
            /// inside the first mesh, and no cell of the first mesh in front of one piece of the sheet and behind another (SheetRefusal).
            /// Only as a tool of a Difference, never as its first operand. The sheet is used as given (not reoriented, not repaired)
            /// </summary>
            Sheet = 1
        }

        /// <summary> what a sheet cannot be used for, or why not (SheetReason) </summary>
        public enum SheetRefusal
        {
            None = 0,
            /// <summary> the operation is a Union </summary>
            InUnion = 1,
            /// <summary> the operation is an Intersection </summary>
            InIntersection = 2,
            /// <summary> the first mesh is a sheet </summary>
            AsFirstOperand = 3,
            /// <summary> WindingPredicate is set (the winding numbers of a sheet are not integers of a solid) </summary>
            WithWindingPredicate = 4,
            /// <summary> the first mesh (the workpiece) is not closed in the winding number sense </summary>
            WorkpieceNotClosed = 5,
            /// <summary> an edge of the sheet is used by more than two triangles (by position); SheetWitnessTriangle names one </summary>
            NotSurface = 6,
            /// <summary> two triangles of the sheet run through an edge in the same direction (the sheet is not consistently oriented as given); SheetWitnessTriangle names one </summary>
            OrientationInconsistent = 7,
            /// <summary> a free edge (boundary edge) of the sheet lies inside the first mesh, not on its surface: the sheet does not separate; SheetWitnessPoint is one end </summary>
            RimInsideWorkpiece = 8,
            /// <summary>
            /// a cell of the first mesh is in front of a piece of the sheet and behind another (or both sides of one): SheetWitnessTriangle is the piece it is in front of, SheetWitnessTriangle2 the one it is behind.
            /// Also the reason for a free edge of a piece that belongs to another tool or another sheet, not to the sheet that is checked: that edge only shows as the two sides of the cell
            /// being one, while a free edge of the checked sheet itself is RimInsideWorkpiece. Also: the first mesh has two shells whose boxes nest (a cavity may lie in a shell) and
            /// the sheet marks cells of them with both labels: two cells of different shells are joined by no edge, so the cut cannot be checked without the nesting of the shells and
            /// is refused, also where it is consistent (a legitimate cut through a hollow body); shells with disjoint boxes are independent
            /// </summary>
            SidesInconsistent = 9,
            /// <summary> a part of the first mesh that no piece of the sheet touches, and UncutSide does not say where it is (or the first mesh has more than one shell, where this version cannot tell a separate part from a cavity); also a sheet that only touches the first mesh's surface (every piece of it that meets the first mesh lies on its surface, as a patch or a full sheet on a face: no piece inside, so it separates nothing), whatever UncutSide says </summary>
            UncutComponents = 10,
            /// <summary>
            /// a component of the sheet (a closed part, or any part with no edge in common with the first mesh's surface or with a part that has)
            /// floats inside the first mesh: its cell is not joined to the surface, so it may be the same region as a cell with the other label, which only
            /// the nesting of the shells could tell. Refused, also where it would be right (a closed bubble in the kept half), and whatever UncutSide says;
            /// SheetWitnessTriangle names a triangle of it
            /// </summary>
            FloatingComponent = 11
        }

        /// <summary> the side of the sheet that a part of the first mesh without any piece of the sheet is on (SheetUncutSide) </summary>
        public enum SheetUncutSides
        {
            /// <summary> refuse (SheetRefusal.UncutComponents) </summary>
            Refuse = 0,
            /// <summary> it is outside the tool: kept by the Difference </summary>
            Outside = 1,
            /// <summary> it is inside the tool: removed by the Difference </summary>
            Inside = 2
        }

        /// <summary> what Compute() does with a mesh whose triangles are inconsistently oriented (Orientation) </summary>
        public enum OrientationModes
        {
            /// <summary>
            /// a mesh with a component that is closed by itself only after flipping some of its triangles fails with Status
            /// InconsistentOrientation (default). A consistently oriented mesh is used as given (an inside-out one has an empty
            /// solid); a component that stays open is oriented by AreaMajority (its rim does not close a side either way)
            /// </summary>
            Refuse = 0,
            /// <summary>
            /// each component is oriented consistently, keeping the orientation of the larger part by area (ties within a
            /// relative 1e-9: of its first triangle); ReorientedTriangles counts the flips. A heuristic: with nearly equal
            /// parts the larger area is not the outside (a cube with three of six faces flipped becomes inside-out, an empty
            /// solid). For repairs of broken meshes, where any consistent orientation is wanted
            /// </summary>
            AreaMajority = 1,
            /// <summary>
            /// every input that is closed modulo 2 (each edge, by vertex position, has an even number of triangles) and embedded
            /// (no two of its triangles meet except in a common edge or vertex, so no self-intersection and no coincident faces)
            /// is oriented so that the front of every triangle faces the even side of the nesting: the depth of a point
            /// is the parity of the crossings of a ray from it with the triangles of its mesh, and the solid is the odd region.
            /// Each component (triangles connected across edges with two triangles, by vertex position) is decided by one exact ray
            /// from a triangle of it, no area is compared, so nested shells come out right (a cavity wall faces the cavity, a solid
            /// inside the cavity is solid again) and a consistently inside-out closed input becomes the solid it encloses.
            /// ReorientedTriangles counts the flips. Overlapping shells of one mesh are read even-odd (a doubly covered region is
            /// empty); such a mesh self-intersects, so it keeps its own orientation if it is oriented consistently (the winding
            /// number decides, as with Refuse) and is refused with SelfIntersectingInconsistent otherwise. The decision is made per
            /// input mesh, not per component: one pair of triangles that meet beyond a common edge or vertex anywhere in a mesh
            /// makes the whole mesh "not embedded". A component of such a mesh that is oriented consistently but encloses a negative
            /// volume (an inside-out solid, or the wall of a cavity: nesting cannot tell them apart there) is refused with
            /// InconsistentOrientation; one that encloses a positive volume keeps its orientation, so an outward-given cavity wall
            /// in a mesh that is not embedded is not flipped (nesting per component is not implemented). A component whose
            /// triangles all have no area has no side and is left as given. An input that is not closed modulo 2 is oriented as with
            /// AreaMajority (and refused as open unless AllowOpenMeshes). The extra arrangement of each input makes ByNesting cost
            /// more than the other modes (not benchmarked); DifferenceEach / IntersectEach prepare the shared first mesh again for every body
            /// </summary>
            ByNesting = 2
        }

        /// <summary>
        /// what to do with a mesh whose triangles are inconsistently oriented and that is closed once they agree (default
        /// Refuse: Status InconsistentOrientation). Meshes that stay open are oriented by AreaMajority in either mode (they
        /// fail with OpenInput anyway unless AllowOpenMeshes)
        /// </summary>
        // (a mesh with the role Sheet is not subject to it: it is used as given)
        public OrientationModes Orientation = OrientationModes.Refuse;

        /// <summary>
        /// budget: the largest number of pieces (triangles of the arrangement, Counts["pieces"]) that Compute() takes on;
        /// with more, it stops before the triangulation with Status BudgetExceeded. By default, the count is computed
        /// exactly after preparing the intersection crossings. 0 (the default): no limit.
        /// The time of the classification grows with the pieces: for open input meshes, a winding number per piece and
        /// open mesh, most of them carried from a neighbouring piece.
        /// </summary>
        public long MaxPieces;

        /// <summary>
        /// For a positive MaxPieces, allow refusal before crossing preparation when distinct known vertices already
        /// certify that the arrangement exceeds the budget. On early refusal Counts["piece_lower_bound"] is a lower
        /// bound and Counts["predicted_pieces"] is absent. With this option and a positive budget, predicted_pieces
        /// is reported only after a complete prediction. The check runs only while RegionClipping is off (region clipping
        /// can discard endpoints of embedded regions' flat-edge clips, so an endpoint lower bound would not be sound), and
        /// RegionClipping is on by default: with it on, the budget is enforced by the exact prediction, the same as
        /// without this option (Counts["predicted_pieces"] is present, Counts["piece_lower_bound"] is not).
        /// Defaults to false.
        /// </summary>
        public bool EnableEarlyPieceBudgetCheck;

        /// <summary>
        /// Compute() checks it between its phases and within the long ones (intersections, triangulation,
        /// classification) and stops with Status Cancelled and no Result once it is cancelled; the instance can be
        /// computed again. Default: none.
        /// </summary>
        public System.Threading.CancellationToken Cancellation;

        /// <summary> the input meshes of A op B (not modified); unused if Meshes is set </summary>
        public DMesh3 MeshA, MeshB;
        /// <summary>
        /// the input meshes of an operation on any number of meshes, in one arrangement (not modified). If null,
        /// the inputs are MeshA and MeshB. Mesh i is entry i of the winding number vector of WindingPredicate.
        /// </summary>
        public List<DMesh3> Meshes;
        /// <summary> the operation computed by Compute() (unless WindingPredicate is set) </summary>
        public Operations Operation;
        /// <summary>
        /// the role of each input, in the order of Meshes (or A, B); null: all Solid; a shorter list: the others are Solid. An input with
        /// the role Sheet is an open, oriented cutting surface that is the tool of a Difference (see <see cref="InputRole.Sheet"/>); with a
        /// sheet, Compute() fails with Status SheetRefused (and SheetReason) unless the operation is a Difference and the sheet is not the
        /// first mesh. ExactWinding is false for a sheet.
        /// </summary>
        public List<InputRole> Roles;
        /// <summary>
        /// the side of a sheet that the part of the first mesh is on that no piece of the sheet touches (or reaches only as far as
        /// a free edge does not): Refuse (the default) fails with SheetRefusal.UncutComponents. Outside and Inside are applied only if the first
        /// mesh has a single shell (edge-connected boundary), and then only if every part of the sheet is joined to its surface (a part with no
        /// edge in common with the surface or with a part that has one is refused as FloatingComponent first): with several shells, a part that the
        /// sheet misses may be a cavity of a part it cuts, and that needs the nesting of the shells, so it is refused.
        /// </summary>
        public SheetUncutSides SheetUncutSide = SheetUncutSides.Refuse;
        /// <summary> the reason of Status SheetRefused, else None </summary>
        public SheetRefusal SheetReason;
        /// <summary> witness of SheetReason: the mesh of the sheet (index of Meshes) and the triangle(s) of its input mesh, -1 if none </summary>
        public int SheetWitnessMesh = -1, SheetWitnessTriangle = -1, SheetWitnessTriangle2 = -1;
        /// <summary> witness of SheetReason: a point (input coordinates, rounded) of the free edge, or of the conflicting or uncut cell </summary>
        public Vector3d SheetWitnessPoint;
        /// <summary> the cells that SidesInconsistent found with both marks, the cells that no sheet marks </summary>
        public int SheetConflictingCells, SheetUncutCells;
        /// <summary>
        /// if set, decides instead of Operation where the result's solid is (Zhou et al. 2016): called with the
        /// winding numbers of all input meshes at a point (entry i for mesh i, in the order of Meshes, or A, B),
        /// returns true for inside. The winding numbers are exact integers for closed meshes; for open meshes the
        /// generalized winding number w is rounded to ceil(w - 1/2) (so w > 1/2 is at least 1). Called on both
        /// sides of every patch, from one thread; the array is reused and must not be modified or kept. A point
        /// far from all meshes has all winding numbers 0, so a predicate that is true there gives an unbounded
        /// solid and no closed result. Examples: AtLeast(k), (w) => (w[0] > 0) != (w[1] > 0) (symmetric difference).
        /// </summary>
        public Func<int[], bool> WindingPredicate;

        /// <summary> seed of the random ray directions (the result does not depend on it) </summary>
        public int Seed = 31337;

        /// <summary> the result of Compute(): a new mesh (closed and manifold for closed inputs), or null if Compute() failed or SkipMeshOutput is true </summary>
        public DMesh3 Result;
        /// <summary> why Compute() failed, otherwise null </summary>
        public string Error;
        /// <summary> result code of Compute(); Success iff Compute() returned true </summary>
        public BooleanStatus Status = BooleanStatus.NotComputed;
        /// <summary>
        /// pairs of triangles of different meshes that intersect (in the arrangement: for Difference and Intersection with a
        /// closed first mesh, without the triangles of the other meshes that lie wholly outside it, which are left out)
        /// </summary>
        public int IntersectingPairs;
        /// <summary>
        /// pairs of triangles of the same mesh that intersect (other than at shared vertices and edges); in the arrangement,
        /// as IntersectingPairs: self-intersections wholly outside a closed first mesh are not counted by Difference and
        /// Intersection
        /// </summary>
        public int SelfIntersectingPairs;
        /// <summary> edges of the result where solids touch (more than two pieces); split into manifold pairs </summary>
        public int NonManifoldEdges;
        /// <summary>
        /// triangles that could not be added to the result mesh and got copies of some of their vertices: at an edge with
        /// more than two triangles that could not be split, or at an edge they would run the same way as the triangle
        /// there (see ConflictEdges); or at a vertex that already has 32,766 triangles (a DMesh3 vertex count is a short, #1693: the triangle takes a copy of
        /// that vertex, one copy for the following ones that fit it). Expected to be 0 for closed inputs whose result has no vertex that large
        /// </summary>
        public int NonManifoldTriangles;
        /// <summary>
        /// triangles that could not be added to the result at all, not even with copies of all their vertices (a degenerate piece that no copy can make a triangle of):
        /// they are missing from Result. Expected to be 0
        /// </summary>
        public int DroppedTriangles;
        /// <summary>
        /// edges where the kept pieces cannot all be joined as neighbours that run the edge in opposite directions (two
        /// that run it the same way, or pieces left without such a neighbour around the edge), so that the result is open
        /// along the edge (and consistently oriented). Only with open inputs: where an open boundary of an input lies on an
        /// edge that other pieces meet, the jumps of the winding numbers across the pieces around the edge do not add up
        /// to zero, and no inside/outside choice for the regions around the edge fits all the pieces. 0 for closed inputs.
        /// </summary>
        public int ConflictEdges;
        /// <summary> edges where the solid touches itself and that were split per pair of triangles (see assemble) </summary>
        public int SplitNonManifoldEdges;
        /// <summary> number of patches classified (of the pieces in the arrangement, see IntersectingPairs) </summary>
        public int Patches;
        /// <summary>
        /// input triangles flipped to orient their component consistently (see Compute; 0 for consistently oriented
        /// inputs). Counted also when Compute() then fails with InconsistentOrientation (what AreaMajority would flip)
        /// </summary>
        public int ReorientedTriangles;
        /// <summary>
        /// the number of components (triangles connected across edges with two triangles, by vertex position) of the closed inputs,
        /// as oriented for the boolean, that are inside-out: the winding number of their mesh just in front of a triangle of the
        /// component (the exact signed crossings of a ray from its centroid into its front side with the other triangles of the
        /// mesh) is odd and negative, so that the front of the surface is inside the solid it bounds (a consistently inverted cube:
        /// 1, and its solid is empty). Computed only with CountInsideOutCells (else 0), in every Orientation mode, also on success; 0 after Orientation = ByNesting of an
        /// embedded input (the solid is then what the surface encloses). ByNesting does not change it for an input that is not
        /// embedded (SelfIntersectingPairs of its own arrangement above 0): such an input keeps its given orientation, so a
        /// consistently oriented, self-intersecting input with an inside-out part (eg a box with a face pushed through the opposite
        /// one) is counted in every mode. Exact, no tolerance; for an input that self-intersects
        /// it reads the one triangle of each component, so a component that is inside-out only in part is not seen. An
        /// overlapping or nested shell with the right orientation for the winding number (eg a cavity wall given outward: its
        /// front is inside the solid, the winding number there is 1) is not counted: that is a union, not an inversion.
        /// Not counted for an open input
        /// </summary>
        public int InsideOutCells;
        /// <summary>
        /// with CountInsideOutCells: the components whose ray found no direction in 200 attempts (not expected), so that it is not
        /// known whether they are inside-out; not part of InsideOutCells. SolidBooleanPipeline refuses them like inside-out ones
        /// </summary>
        public int InsideOutUndecided;
        // (internal, for the messages of SolidBooleanPipeline) per input of Compute(): its part of InsideOutCells (null without
        // CountInsideOutCells), and with Orientation = ByNesting the SelfIntersectingPairs of its own one-mesh arrangement (0:
        // embedded, so nesting oriented it; > 0: not embedded, the given orientation stayed; -1: not closed modulo 2, not tested);
        // null in the other modes
        internal int[] InsideOutCellsOfInput;
        // (internal, for SolidBooleanReport.InputsWithWindingOutsideZeroOne) per input of Compute(): the winding number of the closed (not sheet) input
        // is outside {0, 1} on a side of some classified piece (it overlaps itself: 2 or more, or it is inside out: -1); null before the classification
        // ran (also after a failure before it)
        internal bool[] WindingOutsideZeroOneOfInput;
        internal int[] NestingSelfIntersectingPairsOfInput;
        // tests: called with the input triangle of each component's ray before it is shot (it may throw InvalidOperationException,
        // as a ray that finds no direction does)
        internal Action<int> CountRayObserverForTests;
        /// <summary>
        /// compute InsideOutCells (default false: it stays 0). It costs a welding of the closed inputs' vertices, an edge table and
        /// a component traversal at their preparation, and one exact ray per component: measured up to about 10 percent of a
        /// boolean on the largest inputs tried (800k triangles), within noise below 200k; off, there is no cost. SolidBooleanPipeline
        /// turns it on for its InsideOutInput refusal (a ConfigureBoolean callback that sets it to false again turns that refusal off)
        /// </summary>
        public bool CountInsideOutCells;
        /// <summary>
        /// remove new vertices (not input vertices) that lie exactly inside a flat region of the result or on a
        /// straight edge between two flat regions, and retriangulate there (ExactPlanarSimplify). Without it,
        /// coplanar overlapping faces leave the crossings of their edges and diagonals in the result, which
        /// repeated booleans split at again (the number of triangles grows quickly).
        /// </summary>
        public bool SimplifyFlatRegions = true;
        /// <summary> vertices removed by SimplifyFlatRegions </summary>
        public int RemovedVertices;
        /// <summary>
        /// false (default): Compute() fails with Status OpenInput for a mesh that is not closed in the winding number sense and has no
        /// role Sheet (Roles); Error names the meshes. true: such a mesh is classified by the generalized winding number, the solid
        /// where it is above 1/2 (see the class comment); an open cutting surface then usually cuts nothing, silently
        /// (OpenInputsWithoutEffect), which is why this is stated by the caller (#1211; the default was true before)
        /// </summary>
        public bool AllowOpenMeshes = false;
        /// <summary>
        /// after rounding the vertices to double, repair the self-intersections and degenerate triangles (area below
        /// 1e-12 of the squared diagonal; the diagonal of the result's largest connected component, here and below) the
        /// rounding left, by local edits checked with exact predicates on the doubles
        /// (MeshRoundingRepair: contractions of short edges, flips, tiny vertex moves, removal of closed components that
        /// keep a sliver or were edited and are tiny or thinner than RoundingMaxDisplacement (1e-5) of the diagonal, if they were thinner than
        /// 4 units in the last place of their largest coordinate, keep a defect, or had their volume changed by more than a factor 2 by the
        /// edits (#1216; a thin solid the edits left as it was stays). They are counted in Rounding.RemovedComponents and listed in
        /// Rounding.RemovedComponentInfos; a removal, for one of the last two reasons, of a component of at least 256 ulps and 1e-3 of the bound (Rounding.RemovedResolvable) makes the result not
        /// clean, so with StrictRounding the run fails. Not all of them go where an exact input is itself that thin or tiny: then every one is kept, counted in Rounding.ScaleDisparity (#985);
        /// a thin one that holds real volume for its area is kept and counted in Rounding.ScaleDisparity, not clean). Input vertices are kept
        /// where possible, and sheets that touch at duplicated vertices still touch, at the same points; vertices of
        /// different exact points that rounded to one double (a contact the rounding made, not one of the exact solid)
        /// are moved apart by a few units in the last place where that adds no defect (Rounding.InitialFalseContacts,
        /// RemainingFalseContacts; Contacts counts the positions with several vertices left). Not every case
        /// can be repaired: Compute() still succeeds (Status Success) if defects remain (unless StrictRounding); RoundingClean tells whether the
        /// result is verified free of both, Rounding has the counts. On by default (since October 2026; before, off):
        /// on the Thingi10K benchmark it makes about 1.6 times as many results clean, for about 1.2 to 1.9 times the time
        /// of the boolean (benchmarks/MeshRepairBenchmark README). Off, the new vertices are only rounded to the nearest
        /// double.
        /// </summary>
        public bool SafeRounding = true;
        /// <summary>
        /// false (default): nothing beyond the result is kept. true: Compute() also keeps, per piece of the arrangement, what the
        /// classification decided (kept, flipped, the coplanar stack and the winding numbers in front of the pieces with one), for
        /// <see cref="BooleanVolumeGradient"/>. Recording only: it changes no decision and no result; it costs memory linear in the
        /// pieces and is read after Compute() until the next one
        /// </summary>
        public bool RetainClassification = false;
        /// <summary>
        /// false (default): Compute() assembles and rounds Result as usual (Result is bit-identical to runs without SkipMeshOutput).
        /// true: stops after exact classification (and CountInsideOutCells, if enabled), skipping planar simplification,
        /// mesh assembly, SafeRounding, provenance/group re-derivation, and contact counting. Result stays null (and
        /// Rounding, ResultExactVertices, ResultProvenance, RoundingProvenance, and CertificateAssembled stay null),
        /// while Status is Success and the retained exact arrangement and classification are ready for
        /// <see cref="BooleanVolumeGradient"/>. Requires <see cref="RetainClassification"/> = true (otherwise Compute()
        /// fails immediately with Status InvalidInput).
        /// </summary>
        public bool SkipMeshOutput = false;

        /// <summary> for tests (issue 789): ExactMeshArrangement.HashSalt and SingleShard of the arrangement </summary>
        internal int ArrangementHashSalt;
        internal bool ArrangementSingleShard;
        /// <summary> for tests and the benchmark A/B: ExactMeshArrangement.PreDecideCoplanar (default true; the result is the same either way) </summary>
        internal bool ArrangementPreDecideCoplanar = true;
        /// <summary> for tests and the benchmark A/B: ExactMeshArrangement.LinearCoplanarPairs (Stage 5 Commit 2, default false; bit-identical result) </summary>
        internal bool ArrangementLinearCoplanarPairs = false;
        /// <summary> coplanar pairs the arrangement decided without clipping (ExactMeshArrangement.PreDecidedPairs) </summary>
        internal int ArrangementPreDecidedPairs;
        /// <summary>
        /// SafeRounding's tolerance far from the origin (MeshRoundingRepair.UlpFactor, AbsoluteTolerance): beyond
        /// RoundingMaxDisplacement of the diagonal, up to this many units in the last place of the largest coordinate, or this absolute
        /// distance (docs/design/SAFE_ROUNDING.md section 5)
        /// </summary>
        public double RoundingUlpFactor = 256, RoundingAbsoluteTolerance = 0;
        /// <summary>
        /// SafeRounding's relative bound (MeshRoundingRepair.MaxDisplacement): the longest edge contracted and the
        /// farthest the surface moves, relative to the diagonal of the largest connected component (not of the
        /// bounding box of all: a small part far away does not widen it). (A larger value also switches off sooner
        /// what applies where the coordinates are coarse: there the ulp term must exceed this one)
        /// </summary>
        public double RoundingMaxDisplacement = 1e-5;
        /// <summary>
        /// SafeRounding's effort budget (MeshRoundingRepair.MaxPairTests): no edit is evaluated once the exact triangle
        /// pair tests of its evaluations exceed it (grown with the initial defects by up to 4 times, RoundingPairTestsDefectScale / RoundingPairTestsMaxGrowth). Past it, the repair stops editing (Rounding.EvaluationLimitReached) and the result is valid with the
        /// defects left counted; it bounds the time on inputs it cannot repair. Default 5M
        /// </summary>
        public long RoundingMaxPairTests = 5000000;
        /// <summary> SafeRounding's growth of the budget with the defects (MeshRoundingRepair.PairTestsDefectScale) </summary>
        public double RoundingPairTestsDefectScale = 50000;
        /// <summary> its ceiling, as a factor of RoundingMaxPairTests (MeshRoundingRepair.PairTestsMaxGrowth) </summary>
        public double RoundingPairTestsMaxGrowth = 4;
        /// <summary>
        /// SafeRounding within the relative bound only (no ulp or absolute term); if its result is not clean, Compute()
        /// fails with Status RoundingNotClean instead of returning a result with defects (Result null; Rounding and
        /// ResultExactVertices stay set, for the diagnosis). Off by default. Not strict, where the coordinates are coarse
        /// (see RoundingUlpFactor), input vertices may move within the bound like the others.
        /// </summary>
        public bool StrictRounding = false;
        /// <summary> the repair run by SafeRounding (its counts), or null </summary>
        public MeshRoundingRepair Rounding;
        /// <summary>
        /// SafeRounding ran and its result has no self-intersections, no degenerate triangles and no contacts made by the
        /// rounding (exact check; contacts at duplicated vertices of one exact point, where solids touch, are not
        /// intersections; vertices of different exact points that the rounding put at one position are, until the repair
        /// separates them). False with Status Success means that defects remain (Rounding.RemainingIntersections,
        /// RemainingDegenerate, RemainingFalseContacts).
        /// It says nothing about the orientation of the components: a closed sliver of the exact result whose thickness is below
        /// the resolution of its coordinates can come out of the rounding inside out (the volume of its doubles is negative). It
        /// meets nothing and has no degenerate triangle, so RoundingClean is true, and MeshRobustRepair.NotCleanReason(Result)
        /// says "inside-out components". The repair removes such a residue only where it is tiny and enclosed by nothing, and only
        /// when it ran its removal at all (it found or edited something); a thin one is kept, because it may be a real foil with
        /// the wrong orientation (MeshRoundingRepair.remove_tiny_components, #1067). Seen at coarse coordinates (eg millimetre
        /// parts at UTM coordinates) and with inputs a few units in the last place apart
        /// (docs/research/EXACT_BOOLEAN_FUZZ_2026-11.md, section 5.1). Where the orientation matters, check NotCleanReason too.
        /// </summary>
        public bool RoundingClean { get { return Rounding != null && Rounding.IsClean; } }

        /// <summary>
        /// positions in Result where two or more vertices lie: where the solid touches itself (at a point, or along an edge
        /// split into manifold pairs, see the class comment), plus contacts the rounding made and SafeRounding left
        /// (Rounding.RemainingFalseContacts), plus the copies of a vertex that has more than 32,766 triangles in the result (a DMesh3 vertex count is a short, #1693;
        /// the copy is a seam: NonManifoldTriangles counts its triangles). Result is manifold with its duplicated vertices; welded by position (eg
        /// written to STL and read back) it is not manifold there. 0 for a result without contacts
        /// </summary>
        public int Contacts;
        /// <summary>
        /// compute ResultExactVertices: the exact coordinates of the result's vertices, before they are rounded
        /// </summary>
        public bool ComputeExactVertices = false;
        /// <summary>
        /// if ComputeExactVertices: per vertex id of Result, its exact (rational) coordinates in the input's
        /// coordinate system; Result's coordinates are these rounded to the nearest double, except the vertices that split
        /// edges where solids touch: their entries are the exact midpoints of the edges, their coordinates the midpoints
        /// of the rounded ends (which can differ from the rounded exact midpoint by an ulp). With SafeRounding (the default)
        /// the entries are those before the repair, for the vertex ids that remain: the repair moves some vertices by tiny
        /// amounts, so that their entries no longer round to Result's coordinates. Set SafeRounding = false where the
        /// rounded exact coordinates are needed.
        /// </summary>
        public ExactPoint3[] ResultExactVertices;
        /// <summary>
        /// When true (default false), Result enables TriangleGroups and every output triangle carries the group id of
        /// its supporting input triangle (0 for inputs without TriangleGroups), plus GroupOffsets[meshIndex] if set.
        /// Both RegionClipping and ExactPlanarSimplify preserve boundaries between different output groups so material
        /// or CAD face seams are never merged across. Bit-identical to the default path when false.
        /// </summary>
        public bool PreserveTriangleGroups = false;
        /// <summary>
        /// Optional per-input integer offset added to each input mesh's triangle group id when PreserveTriangleGroups is
        /// true (indexed by input mesh index; entries past the array length default to 0). Useful when multiple inputs
        /// share overlapping group id ranges (for example 0..5 on two boxes) and should stay distinct in Result.
        /// </summary>
        public int[] GroupOffsets;
        /// <summary>
        /// When true (default false), Compute() populates <see cref="ResultProvenance"/> with per-triangle
        /// (MeshIndex, SourceTriangle, Reversed) provenance. ExactPlanarSimplify keeps each input triangle in its own
        /// simplification group so every output triangle's vertices lie on its cited source triangle (up to rounding
        /// drift); triangles locally edited by SafeRounding are re-derived to their nearest pre-rounding source triangle.
        /// </summary>
        public bool TrackFaceProvenance = false;
        /// <summary>
        /// Per-triangle provenance of Result, indexed by Result triangle id (length Result.MaxTriangleID); unused
        /// triangle ids hold <see cref="TriangleProvenance.None"/>. Null unless TrackFaceProvenance is true and
        /// Compute() succeeded.
        /// </summary>
        public TriangleProvenance[] ResultProvenance { get; private set; }
        // (for SolidBooleanPipeline's OnlyThinComponents path: provenance of Rounding.Mesh even when StrictRounding cleared Result/ResultProvenance)
        internal TriangleProvenance[] RoundingProvenance;
        /// <summary>
        /// per input mesh: winding numbers exact (closed mesh, after flipped triangles are reoriented) or generalized
        /// (open mesh)
        /// </summary>
        public bool ExactWindingA, ExactWindingB;
        /// <summary> the same for every input mesh (in the order of Meshes, or A, B), after Compute() </summary>
        public bool[] ExactWinding;
        /// <summary>
        /// after Compute(): the open inputs (indices as in Meshes, or 0 and 1 for A and B, ascending) that enclose nothing where it would
        /// count. An input is listed if it is classified by the generalized winding number (ExactWinding false, not a Sheet), the
        /// result at one of its pieces would depend on it (the operation there is true with the input's winding number 1 and
        /// false with 0, or the reverse, given the other inputs: for a Difference, a piece of a tool inside the first mesh and outside
        /// the other tools), and yet the result is the one of an input that encloses nothing: no piece's decision changes when the
        /// input's winding number is taken as 0. The typical case is an open cutting surface used as the tool of a Difference
        /// without the role Sheet: its generalized winding number usually stays below 1/2, so it cuts nothing and the result is the
        /// first mesh, with Status Success (#1211). Each listed input is one that encloses nothing by itself: for the tool of a
        /// Difference or an operand of a Union the result is the one without it; for an operand of an Intersection or the first mesh
        /// of a Difference the result is empty. Two listed inputs can still have an effect together (the same open tool given twice:
        /// either could be left out, not both). Decided with the integers of the classification, no tolerance. An open input that
        /// changes the result is not listed, also where the change is wrong (pieces kept where its generalized winding number
        /// crosses 1/2: the result is then usually not closed, which the list does not say): the list does not say that the
        /// result is right. Empty with a WindingPredicate (not evaluated), when no input is open (so always with the default
        /// AllowOpenMeshes = false, which refuses such an input), when Compute() fails, and before it
        /// </summary>
        public IReadOnlyList<int> OpenInputsWithoutEffect { get { return openWithoutEffect; } }
        List<int> openWithoutEffect = new List<int>();
        // the list of the classification of the running Compute(), until it succeeds
        List<int> classifiedWithoutEffect = new List<int>();
        // for tests: use generalized winding numbers also for closed meshes
        internal bool ForceGeneralizedWinding = false;
        // open meshes with fewer boundary segments than this are classified by the Antipodal Method (an exact ray and a
        // sum over the boundary segments, Martens, Trettner, Bessmeltsev 2026), the others by fast winding numbers.
        // 20000 (owner 2026-11-12, option A, with the cap of the review of #766): with L2's carried threshold (T5, #675)
        // Antipodal was faster on 7 of the 10 slow open models (323 vs 595 s; at most 6007 segments) and right where fast
        // winding numbers were wrong (the reference check of #675: 117959 1818 pieces, 122796 43); its cost grows with the
        // boundary segments times the boundary sums, so a soup (every edge a boundary edge) of 75k triangles took 183 s
        // against 2.0 s with fast winding numbers (docs/OPERATIONS.md). The hierarchical boundary sum (lever 1,
        // docs/design/EXACT_BOOLEAN_ANTIPODAL_HIERARCHICAL.md) may lift it. Formerly 1000; for tests
        internal int AntipodalMaxBoundarySegments = 20000;
        // and only open meshes with fewer input triangles than this (the exact ray's cost grows with the mesh, the fast
        // winding number's about with its logarithm). No limit by default (option A, as above; the boundary cap bounds the
        // cost of the sums); formerly 100000, from the A/B of the 21 open models before T5 (benchmarks/BooleanComparison/perf,
        // #539); for tests
        internal int AntipodalMaxTriangles = int.MaxValue;
        // the early-out of Difference and Intersection (T3a; active zones, Rossignac and Voelcker 1989): their result lies
        // inside the first mesh (Intersection: inside every mesh), so where it is closed, triangles of the other meshes
        // wholly outside it are culled from the arrangement (ExactMeshArrangement.CullOutsideOf; the same exact solid);
        // for tests
        internal bool CullOutsideA = true;
        // for tests and benchmarks: per input mesh after Compute, the number of its boundary segments (BoundarySegments),
        // -1 for a mesh with exact winding numbers, -2 for an open mesh with AntipodalMaxTriangles triangles or more (not
        // counted: it goes to fast winding numbers whatever its boundary)
        internal int[] OpenBoundarySegments;
        // for tests and benchmarks: keep, per arrangement piece (Arrangement.Output), the thresholded winding numbers of the
        // open meshes in front of it (pairs mesh, value; null for a piece that is not a representative), in
        // OpenWindingPerPiece after Compute
        internal bool RecordOpenWinding = false;
        internal int[][] OpenWindingPerPiece;
        /// <summary>
        /// L1 of the tail case (docs/design/EXACT_BOOLEAN_TAIL_55928.md, section 2): the open meshes on the Antipodal path
        /// decided per patch where a certified bound on the winding number's variation over the patch keeps every piece's
        /// threshold that of the patch's first piece (the same thresholds as per piece; off: per piece, for A/B tests). Used
        /// only without L2 (TracedOpenWinding false): the bit-identical mode
        /// </summary>
        internal bool PerPatchOpenWinding = true;
        /// <summary> tests: evaluate the pieces of a patch decided per patch as well and count the differences (PerPatchMismatches, 0) </summary>
        internal bool VerifyPerPatchOpenWinding = false;
        internal long PerPatchMismatches;
        /// <summary>
        /// L2 of the tail case (docs/design/EXACT_BOOLEAN_TAIL_55928.md, section 3): within each input triangle, the open
        /// meshes on the Antipodal path are evaluated at one piece with its own ray and at the others with that ray's far
        /// point, their crossing counts carried from piece to piece by exact short-segment and boundary tests instead of a
        /// ray each (off: one ray per piece, for A/B tests)
        /// </summary>
        internal bool TracedOpenWinding = true;
        /// <summary>
        /// T5 (docs/design/EXACT_BOOLEAN_T5_CROSS_CARRY.md): L2's tracing over clusters of edge-adjacent input triangles of
        /// one mesh, the crossing count also carried between pieces of different input triangles (off: within each input
        /// triangle, for A/B tests)
        /// </summary>
        internal bool TracedAcrossEdges = true;
        /// <summary> T5: a cluster is closed once it holds this many pieces (the unit of parallel work) </summary>
        internal int TraceClusterPieces = 1 << 10;
        /// <summary> T5: a step across an edge only into a block of at most this many pieces (larger ones: their own reference) </summary>
        internal int TraceCrossMaxPieces = 4;
        // lever 1 (docs/design/EXACT_BOOLEAN_ANTIPODAL_HIERARCHICAL.md): the Antipodal boundary sum over a tree of the boundary
        // chains, far clusters by their chord and dipole, used only where its certified interval decides the threshold of
        // the full sum (the same result, bit for bit); its opening angle, and the smallest boundary that gets a tree; for tests
        internal bool AntipodalHierarchical = true;
        internal double AntipodalTheta = 0.25;
        internal int AntipodalTreeMinSegments = 1000;
        /// <summary> T5: blocks of few pieces share the frame of the triangle they are reached from (off: one per triangle, for tests) </summary>
        internal bool TraceShareFrames = true;
        /// <summary>
        /// #1047: the coplanar stacks test a piece only against the coplanar triangles whose boxes meet its box (off: against
        /// all of its source's coplanar triangles, for A/B tests; the same stacks)
        /// </summary>
        internal bool CoplanarBoxFilter = true;
        /// <summary>
        /// #1630: the coplanar stacks of the pieces of an input triangle with at least CoplanarWalkMinCoplanar coplanar triangles and CoplanarWalkMinPieces pieces
        /// are carried from piece to piece across the edges they share (one exact scan for the first piece, then only the coplanar triangles whose boundary the crossed
        /// edge lies on are tested again) instead of a scan per piece; the same stacks in the same order (docs/design/COPLANAR_FAN_DIAGNOSIS.md, COPLANAR_PROPAGATION.md).
        /// False: the scan of every piece, for A/B tests; 0 and 0 walk every source with coplanar triangles
        /// </summary>
        internal bool CoplanarWalk = true;
        internal int CoplanarWalkMinCoplanar = 16, CoplanarWalkMinPieces = 8;
        /// <summary> #1047: L2's exact sides of a piece's centroid, per triangle and piece, computed once per cluster (off: per test, for A/B tests) </summary>
        internal bool MemoTracedSides = true;
        /// <summary> tests: keep the coplanar stack of every piece (StacksPerPiece; null for a piece without one) </summary>
        internal bool RecordStacks = false;
        internal List<int>[] StacksPerPiece;
        /// <summary> tests: evaluate the traced pieces directly as well and count the different thresholds (TracedMismatches) </summary>
        internal bool VerifyTracedOpenWinding = false;
        internal long TracedMismatches;
        /// <summary> tests (VerifyTracedOpenWinding): per differing threshold, the direct value's distance to the nearest half-integer </summary>
        internal List<double> TracedMismatchMargins;
        // for tests: triangles per batch of the arrangement's candidate pair search
        internal long CandidateBatchSize = 1 << 24;
        // for tests: no floating-point filters in the arrangement
        internal bool DisableFilters = false;
        // for tests: all exact points of the arrangement as BigInteger (ExactMeshArrangement.FixedWidthPoints)
        internal bool FixedWidthPoints = true;
        // for tests: the triangulation's local filter (ExactMeshArrangement.LocalFilters; the same results without it)
        internal bool LocalTriangulationFilters = true;
        // 4A-1 (docs/design/EXACT_MESH_PARTITION.md §2): patch-level cell-graph DFS activation thresholds and diagnostics.
        // Defaults to >= 3 closed meshes and >= 64 patches so binary booleans stay untouched (0% overhead); tests can lower
        // both to exercise N >= 1 or set CellGraphMinMeshes = int.MaxValue to force per-patch ray casting.
        internal int CellGraphMinMeshes = 3;
        internal int CellGraphMinPatches = 64;
        internal bool CellGraphChainDedup = true;
        internal bool UsedCellGraph;
        internal int CellGraphPatches, CellGraphCells, CellGraphAnchorRays, CellGraphChainReused, CellGraphFastCase1, CellGraphFastCase2, CellGraphRadialFallbacks;
        // for tests: the arrangement of the last Compute
        internal ExactMeshArrangement Arrangement { get { return arr; } }
        // for tests (the certifying checker, tests/geometry3Sharp.Tests/Harness/BooleanCertificate.cs): keep what the
        // classification decided, per arrangement piece (Arrangement.Output): the winding numbers of all meshes in front of
        // each piece it classified (dense, one entry per mesh; null for the pieces it did not: coplanar copies output from
        // another triangle), keep and flip; and a copy of the result before SafeRounding (vertex ids as in Result then).
        // Recording only: it changes no decision
        internal bool RecordCertificate = false;
        internal int[][] CertificateFront;
        internal bool[] CertificateKeep, CertificateFlip;
        internal DMesh3 CertificateAssembled;
        /// <summary> time per phase, for diagnostics </summary>
        public Dictionary<string, long> PhaseMilliseconds = new Dictionary<string, long>();
        /// <summary> sizes of the intermediate results, for diagnostics </summary>
        public Dictionary<string, long> Counts = new Dictionary<string, long>();
        /// <summary> bytes allocated per phase (by all threads; 0 on netstandard2.0), for profiling </summary>
        internal Dictionary<string, long> PhaseAllocatedBytes = new Dictionary<string, long>();


        /// <summary> set up the boolean of meshes a and b; call Compute() to run it </summary>
        public ExactMeshBoolean(DMesh3 a, DMesh3 b, Operations op)
        {
            MeshA = a; MeshB = b; Operation = op;
        }

        /// <summary>
        /// set up an operation on any number of meshes in one arrangement: union (inside any), intersection
        /// (inside all) or difference (inside the first and none of the others); call Compute() to run it
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        public ExactMeshBoolean(IEnumerable<DMesh3> meshes, Operations op)
        {
            Meshes = new List<DMesh3>(meshes ?? new DMesh3[0]);
            Operation = op;
        }

        /// <summary>
        /// set up the solid of a winding number predicate over any number of meshes (see WindingPredicate), eg
        /// AtLeast(2) for the points inside at least two of the meshes; call Compute() to run it
        /// </summary>
        public ExactMeshBoolean(IEnumerable<DMesh3> meshes, Func<int[], bool> windingPredicate)
            : this(meshes, Operations.Union)
        {
            WindingPredicate = windingPredicate;
        }

        /// <summary>
        /// A ∩ B_i for every body B_i, each a separate boolean of a and bodies[i] (the same result, bit for bit, as
        /// new ExactMeshBoolean(a, bodies[i], Operations.Intersection).Compute() with the same configuration), computed in
        /// parallel over the bodies; a's input check and orientation are done once. Result i is null where that boolean
        /// fails (status[i], if given, says why; a null a fails every boolean with InvalidInput, as a separate boolean
        /// would). configure, if given, is applied to every boolean before it is computed (eg SafeRounding); it runs in
        /// parallel and must not depend on the order. An open a or body is refused with the defaults (status OpenInput, a null
        /// result; an open a fails every boolean): configure can set AllowOpenMeshes. For a closed terrain solid or part against many
        /// small bodies most of a lies outside each body and is left out of its arrangement (Counts["t3a_culled"]).
        /// </summary>
        /// <exception cref="ArgumentNullException">bodies is null</exception>
        /// <exception cref="ArgumentException">status is shorter than bodies</exception>
        /// <exception cref="Exception">an exception thrown by a boolean (or by configure) is rethrown after all booleans
        /// ran, the one of the lowest index; no results are returned then</exception>
        public static DMesh3[] IntersectEach(DMesh3 a, IReadOnlyList<DMesh3> bodies, Action<ExactMeshBoolean> configure = null,
            BooleanStatus[] status = null)
        {
            return each(a, bodies, Operations.Intersection, configure, status);
        }

        /// <summary>
        /// A − B_i for every body B_i, each a separate boolean of a and bodies[i] (the same result, bit for bit, as
        /// new ExactMeshBoolean(a, bodies[i], Operations.Difference).Compute() with the same configuration), computed in
        /// parallel over the bodies; a's input check and orientation are done once. Result i is null where that boolean
        /// fails (status[i], if given, says why); configure, a null a and exceptions as in IntersectEach. Each result holds
        /// all of a outside the body, so the work per body does not shrink with the body's size as it does for
        /// IntersectEach.
        /// </summary>
        /// <exception cref="ArgumentNullException">bodies is null</exception>
        /// <exception cref="ArgumentException">status is shorter than bodies</exception>
        /// <exception cref="Exception">an exception of a boolean (or of configure), rethrown as in IntersectEach</exception>
        public static DMesh3[] DifferenceEach(DMesh3 a, IReadOnlyList<DMesh3> bodies, Action<ExactMeshBoolean> configure = null,
            BooleanStatus[] status = null)
        {
            return each(a, bodies, Operations.Difference, configure, status);
        }

        // the booleans of IntersectEach / DifferenceEach: in parallel over the bodies, each with its loops serial when there
        // are at least as many bodies as cores (no nested parallelism), else one after the other with their parallel loops;
        // the results by index (no reduction; the booleans are independent and deterministic either way). An exception of
        // a boolean is rethrown after the loop, the one of the lowest index
        static DMesh3[] each(DMesh3 a, IReadOnlyList<DMesh3> bodies, Operations op, Action<ExactMeshBoolean> configure, BooleanStatus[] status)
        {
            if (bodies == null)
                throw new ArgumentNullException(nameof(bodies));
            if (status != null && status.Length < bodies.Count)
                throw new ArgumentException("status must have a slot per body", nameof(status));
            var results = new DMesh3[bodies.Count];
            var errors = new Exception[bodies.Count];
            PreparedInput first = a == null ? null : prepare_input(a);
            Action<int> one = (i) => {
                try {
                    var b = new ExactMeshBoolean(a, bodies[i], op) { PreparedFirst = first };
                    configure?.Invoke(b);
                    b.SkipMeshOutput = false;
                    b.Compute();
                    // (not kept on an instance that configure may have kept: a later Compute after a changed a must not
                    // use this preparation)
                    b.PreparedFirst = null;
                    results[i] = b.Result;
                    if (status != null)
                        status[i] = b.Status;
                } catch (Exception e) {
                    errors[i] = e;
                }
            };
            if (bodies.Count >= Environment.ProcessorCount && bodies.Count > 1)
                gParallel.ForRange(bodies.Count, (i) => {
                    bool serial = gParallel.SerialOnThisThread;
                    gParallel.SerialOnThisThread = true;
                    try {
                        one(i);
                    } finally {
                        gParallel.SerialOnThisThread = serial;
                    }
                });
            else
                for (int i = 0; i < bodies.Count; ++i)
                    one(i);
            foreach (Exception e in errors)
                if (e != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw();
            return results;
        }

        /// <summary>
        /// predicate for WindingPredicate: inside at least k of the meshes (winding number positive). k = 1 is the
        /// union, k = number of meshes the intersection, a larger k gives an empty result; k &lt;= 0 is true
        /// everywhere (no surface between inside and outside: an empty result).
        /// </summary>
        public static Func<int[], bool> AtLeast(int k)
        {
            return (w) => {
                int count = 0;
                for (int i = 0; i < w.Length; ++i)
                    if (w[i] > 0 && ++count >= k)
                        return true;
                return k <= 0;
            };
        }

        /// <summary>
        /// union of any number of meshes in one arrangement; null if Compute() fails, which with the defaults includes an open mesh
        /// (AllowOpenMeshes is false; use the constructor to set it)
        /// </summary>
        public static DMesh3 Union(IEnumerable<DMesh3> meshes)
        {
            var op = new ExactMeshBoolean(meshes, Operations.Union);
            return op.Compute() ? op.Result : null;
        }

        /// <summary>
        /// intersection of any number of meshes in one arrangement; null if Compute() fails, which with the defaults includes an open
        /// mesh (AllowOpenMeshes is false; use the constructor to set it)
        /// </summary>
        public static DMesh3 Intersection(IEnumerable<DMesh3> meshes)
        {
            var op = new ExactMeshBoolean(meshes, Operations.Intersection);
            return op.Compute() ? op.Result : null;
        }


        ExactMeshArrangement arr;

        /// <summary>
        /// #1630, stage 2 of docs/design/COPLANAR_REGION_CLIPPING.md (internal, off by default): region clipping. A flat edge of a region (a set of triangles
        /// of one mesh in one exact plane joined through edges that traverse in opposite directions) does not cut the coplanar triangles of the other
        /// meshes. A piece is output from the stack's first triangle as before: the members of a stack are triangles of other meshes, so the region of the lowest rank is that of the lowest mesh.
        /// The result is the same surface; the triangulation of coplanar clusters differs. The stack walk is not used with it.
        /// </summary>
        internal bool RegionClipping = true;

        // the arrangement of Compute() with this instance's settings (also the one-mesh arrangement of nest_input)
        ExactMeshArrangement new_arrangement(List<DMesh3> inputs)
        {
            return new ExactMeshArrangement(inputs) { SelfIntersections = true, DisableFilters = DisableFilters, CandidateBatchSize = CandidateBatchSize,
                FixedWidthPoints = FixedWidthPoints, MaxPieces = MaxPieces, Cancellation = Cancellation, LocalFilters = LocalTriangulationFilters,
                HashSalt = ArrangementHashSalt, SingleShard = ArrangementSingleShard, PreDecideCoplanar = ArrangementPreDecideCoplanar,
                LinearCoplanarPairs = ArrangementLinearCoplanarPairs,
                RecordEdgeLines = CoplanarWalk && RegionClipping == false, EdgeLinesMinCoplanar = CoplanarWalkMinCoplanar, RegionClipping = RegionClipping,
                PreserveTriangleGroups = PreserveTriangleGroups };
        }

        /// <summary>
        /// Compute the boolean into Result. Returns false (and sets Error and Status) if there is no input, an
        /// input is null, has non-finite coordinates, or is open while AllowOpenMeshes is false, if SkipMeshOutput is
        /// true without RetainClassification (Status InvalidInput), if the result is not
        /// clean with StrictRounding (Status RoundingNotClean), if the arrangement would have more than MaxPieces pieces
        /// (Status BudgetExceeded), or if Cancellation was cancelled (Status Cancelled); otherwise true
        /// (Status Success). An empty result (for example the intersection of disjoint meshes) is a success with
        /// an empty Result mesh. When SkipMeshOutput is true (with RetainClassification = true), Compute() stops after
        /// classification with Status Success and Result null.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        public bool Compute()
        {
            Result = null;
            Error = null;
            Status = BooleanStatus.NotComputed;
            Rounding = null;
            ResultExactVertices = null;
            ResultProvenance = null;
            RoundingProvenance = null;
            currentPrepared = null;
            // (the meshes or the operation may have changed since the last call)
            IntersectingPairs = SelfIntersectingPairs = NonManifoldEdges = NonManifoldTriangles = DroppedTriangles = SplitNonManifoldEdges = ConflictEdges = Patches = RemovedVertices = 0;
            UsedCellGraph = false;
            CellGraphPatches = CellGraphCells = CellGraphAnchorRays = CellGraphChainReused = CellGraphFastCase1 = CellGraphFastCase2 = CellGraphRadialFallbacks = 0;
            fullVertexCopies = null;
            SplitBowtieVertices = 0;
            ReorientedTriangles = Contacts = InsideOutCells = InsideOutUndecided = 0;
            InsideOutCellsOfInput = null;
            WindingOutsideZeroOneOfInput = null;
            NestingSelfIntersectingPairsOfInput = null;
            ExactWindingA = ExactWindingB = false;
            ExactWinding = null;
            openWithoutEffect = new List<int>();
            SheetReason = SheetRefusal.None;
            SheetError = null;
            SheetWitnessMesh = SheetWitnessTriangle = SheetWitnessTriangle2 = -1;
            SheetWitnessPoint = Vector3d.Zero;
            SheetConflictingCells = SheetUncutCells = 0;
            sheetRole = null;
            PhaseMilliseconds = new Dictionary<string, long>();
            PhaseAllocatedBytes = new Dictionary<string, long>();
            Counts = new Dictionary<string, long>();
            var inputClock = new PhaseClock(PhaseMilliseconds, PhaseAllocatedBytes);
            arr = null;
            bounds.Clear();
            windingTrees.Clear();
            antipodalWindingTrees.Clear();
            antipodalSegments.Clear();
            antipodalFar.Clear();
            segmentProjections.Clear();
            segmentL1.Clear();
            OpenWindingPerPiece = null;
            StacksPerPiece = null;
            CertificateFront = null;
            CertificateKeep = CertificateFlip = null;
            CertificateAssembled = null;
            antipodalUndecided = 0;
            antipodalWide = 0;
            antipodalUnresolved = 0;
            antipodalFastWinding = 0;
            antipodalSnapped = 0;
            hierUsed = hierFallbacks = 0;
            perPatchDecided = perPatchSaved = 0;
            PerPatchMismatches = 0;
            tracedCount = tracedDirect = tracedCarried = tracedExactCentroids = tracedCrossSteps = tracedCrossFallbacks = tracedCrossCandidates = tracedClusters = 0;
            coplanarTests = tracedExactSides = 0;
            planeLimbs = null;
            TracedMismatches = 0;
            TracedMismatchMargins = null;
            antipodalExact.Clear();
            OpenBoundarySegments = null;
            List<DMesh3> inputs = Meshes ?? new List<DMesh3>() { MeshA, MeshB };
            if (inputs.Count == 0)
                return fail(BooleanStatus.InvalidInput, "no input meshes");
            foreach (DMesh3 m in inputs)
                if (m == null)
                    return fail(BooleanStatus.InvalidInput, "input mesh is null");
            if (SkipMeshOutput && RetainClassification == false)
                return fail(BooleanStatus.InvalidInput, "SkipMeshOutput requires RetainClassification = true");
            // the roles (a sheet is used as given: it is not reoriented or repaired, and its winding is a cell label)
            bool[] sheet = null;
            if (Roles != null) {
                if (Roles.Count > inputs.Count)
                    return fail(BooleanStatus.InvalidInput, "more roles than input meshes");
                for (int m = 0; m < Roles.Count; ++m) {
                    if (Roles[m] != InputRole.Solid && Roles[m] != InputRole.Sheet)
                        return fail(BooleanStatus.InvalidInput, "an input role is not a defined value");
                    if (Roles[m] == InputRole.Sheet) {
                        if (sheet == null)
                            sheet = new bool[inputs.Count];
                        sheet[m] = true;
                    }
                }
            }
            sheetRole = sheet;
            if (sheet != null) {
                if (WindingPredicate is not null)
                    return refuse_sheet(SheetRefusal.WithWindingPredicate, "a sheet cannot be used with a WindingPredicate");
                if (Operation == Operations.Union)
                    return refuse_sheet(SheetRefusal.InUnion, "a sheet cannot be used in a Union");
                if (Operation == Operations.Intersection)
                    return refuse_sheet(SheetRefusal.InIntersection, "a sheet cannot be used in an Intersection");
                if (sheet[0])
                    return refuse_sheet(SheetRefusal.AsFirstOperand, "a sheet cannot be the first operand of a Difference");
            }
            // inconsistently oriented inputs (flipped triangles, as from broken files) are oriented consistently per
            // component first, on copies: their winding numbers are not meaningful otherwise (the generalized
            // winding number jumps the wrong way across a flipped triangle, so next to it the inside reads as outside)
            // (prepare_input; the first mesh's from PreparedFirst when it was prepared once for several booleans)
            PreparedInput[] prepared = prepare_inputs(inputs, sheet);
            for (int m = 0; m < inputs.Count; ++m)
                if (prepared[m].Finite == false)
                    return fail(BooleanStatus.InvalidInput, "input meshes have non-finite coordinates");
            for (int m = 0; m < inputs.Count; ++m)
                if (prepared[m].Refusal != SheetRefusal.None) {
                    SheetWitnessMesh = m;
                    SheetWitnessTriangle = prepared[m].RefusalTriangle;
                    return refuse_sheet(prepared[m].Refusal, "input " + m + " (a sheet): " + prepared[m].RefusalText);
                }
            if (Orientation == OrientationModes.ByNesting) {
                // (each input on its own: its nesting is that of its own triangles; the ray is exact, see nest_input)
                NestingSelfIntersectingPairsOfInput = new int[inputs.Count];
                for (int m = 0; m < inputs.Count; ++m) {
                    if (sheet != null && sheet[m])
                        continue;       // (a sheet is used as given: it is never oriented)
                    string nestError;
                    BooleanStatus nestStatus = nest_input(inputs[m], m, ref prepared[m], out nestError);
                    if (nestStatus == BooleanStatus.Cancelled)
                        return cancelled();
                    if (nestStatus != BooleanStatus.Success)
                        return fail(nestStatus, nestError);
                }
            }
            inputs = new List<DMesh3>(inputs);
            ExactWinding = new bool[inputs.Count];
            for (int m = 0; m < inputs.Count; ++m) {
                inputs[m] = prepared[m].Input;
                ReorientedTriangles += prepared[m].Reoriented;
                ExactWinding[m] = prepared[m].Closed && ForceGeneralizedWinding == false;
            }
            // a component that is closed by itself only after flipping some of its triangles: its own orientation does not say
            // which side is inside (decided per component: other, open components of the mesh do not switch this off)
            for (int m = 0; m < inputs.Count; ++m)
                if (Orientation == OrientationModes.Refuse && prepared[m].ReorientedInClosed > 0)
                    return fail(BooleanStatus.InconsistentOrientation, "input mesh " + m + " is inconsistently oriented: " + prepared[m].ReorientedInClosed + " of its " +
                        prepared[m].Source.TriangleCount + " triangles disagree with the orientation of the larger part of a closed component (Orientation = AreaMajority reorients by area)");
            ExactWindingA = ExactWinding[0];
            ExactWindingB = inputs.Count > 1 && ExactWinding[1];
            if (sheet != null && ExactWinding[0] == false)
                return refuse_sheet(SheetRefusal.WorkpieceNotClosed, "the first mesh (the workpiece of a sheet) must be closed (every edge used equally often in both directions)");
            if (AllowOpenMeshes == false && any_generalized())
                return fail(BooleanStatus.OpenInput, open_input_error());

            inputClock.Lap("input");
            if (Cancellation.IsCancellationRequested)
                return cancelled();
            arr = new_arrangement(inputs);
            arr.EnableEarlyPieceBudgetCheck = EnableEarlyPieceBudgetCheck;
            // (the built-in Difference and Intersection only: a WindingPredicate may keep points outside the first mesh;
            // the first mesh closed, so that the exact ray decides inside and outside)
            // (Difference: inside the first mesh; Intersection: inside every mesh, so against each closed one, in mesh order)
            if (CullOutsideA && WindingPredicate is null && (Operation == Operations.Difference || Operation == Operations.Intersection)
                && inputs.Count > 1) {
                var against = new List<int>();
                for (int m = 0; m < inputs.Count && (m == 0 || Operation == Operations.Intersection); ++m)
                    if (ExactWinding[m])
                        against.Add(m);
                if (against.Count > 0) {
                    arr.CullOutsideOf = against.ToArray();
                    arr.CullPrepare = () => { foreach (int m in against) { BigInteger[] min, max; mesh_bounds(m, out min, out max); } };
                    arr.CullTest = cull_outside;
                }
            }
            arr.Compute();
            ArrangementPreDecidedPairs = arr.PreDecidedPairs;
            IntersectingPairs = arr.IntersectingPairs - arr.SelfIntersectingPairs;
            SelfIntersectingPairs = arr.SelfIntersectingPairs;
            foreach (var kv in arr.PhaseMilliseconds)
                PhaseMilliseconds[kv.Key] = kv.Value;
            foreach (var kv in arr.PhaseAllocatedBytes)
                PhaseAllocatedBytes[kv.Key] = kv.Value;
            Counts["candidate_pairs"] = arr.CandidatePairs;
            Counts["t3a_culled"] = arr.CulledCount;
            Counts["t3a_cull_tests"] = arr.CullTests;
            Counts["intersecting_pairs"] = arr.IntersectingPairs;
            Counts["points"] = arr.PointCount;
            Counts["merged_points"] = arr.MergedPoints;
            if (!EnableEarlyPieceBudgetCheck || MaxPieces <= 0 || RegionClipping || arr.HasPiecePrediction)
                Counts["predicted_pieces"] = arr.PredictedPieces;
            if (arr.Stopped == ExactMeshArrangement.StopReason.Cancelled)
                return cancelled();
            if (arr.PieceLowerBound > 0) {
                Counts["piece_lower_bound"] = arr.PieceLowerBound;
                return fail(BooleanStatus.BudgetExceeded, string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "the arrangement has at least {0} pieces, more than MaxPieces = {1}", arr.PieceLowerBound, MaxPieces));
            }
            if (arr.Stopped == ExactMeshArrangement.StopReason.Budget)
                return fail(BooleanStatus.BudgetExceeded, string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "the arrangement would have {0} pieces, more than MaxPieces = {1}", arr.PredictedPieces, MaxPieces));
            Counts["pieces"] = arr.Output.Count;
            // (L3: the triangulation's local filter, points converted and exact stages decided)
            Counts["l3_local_points"] = arr.LocalFilterPoints;
            Counts["l3_local_decided"] = arr.LocalFilterDecided;
            Counts["l3_construction_zeros"] = arr.ConstructionZeros;

            var clock = new PhaseClock(PhaseMilliseconds, PhaseAllocatedBytes);
            bool[] keep, flip;
            windingSides = windingExactSides = 0;
            classify(out keep, out flip);
            if (SheetReason != SheetRefusal.None) {
                Result = null;
                return fail(BooleanStatus.SheetRefused, SheetError);
            }
            // (#1587: before the certificate takes the classification, so a failed run keeps none)
            if (Cancellation.IsCancellationRequested == false) {
                Counts["antipodal_undecided"] = antipodalUndecided;
                Counts["antipodal_wide"] = antipodalWide;
                Counts["antipodal_unresolved"] = antipodalUnresolved;
                Counts["antipodal_fast_winding"] = antipodalFastWinding;
                if (antipodalUnresolved > antipodalFastWinding) {
                    // (only with UnresolvedByFastWinding false: a piece whose generalized winding number nothing decided is
                    // not read as outside, silently)
                    Result = null;
                    arr.Trees = null;
                    return fail(BooleanStatus.OpenInput, unresolved_error());
                }
            }
            if (RecordCertificate || RetainClassification) {
                CertificateKeep = (bool[])keep.Clone();
                CertificateFlip = (bool[])flip.Clone();
            }
            clock.Lap("classification");
            if (Cancellation.IsCancellationRequested)
                return cancelled();
            if (CountInsideOutCells)
                InsideOutCells = count_inside_out(prepared);
            if (Cancellation.IsCancellationRequested)
                return cancelled();
            // (the box trees are read by the winding queries of the classification only: about 80 bytes per input
            // triangle that the simplification, assembly and rounding would otherwise carry)
            arr.Trees = null;
            Counts["winding_plane_sides"] = windingSides;
            Counts["winding_plane_sides_exact"] = windingExactSides;
            Counts["antipodal_meshes"] = antipodalSegments.Count;
            Counts["l1_patch_decided"] = perPatchDecided;
            Counts["l1_evaluations_saved"] = perPatchSaved;
            Counts["l2_traced"] = tracedCount;
            Counts["l2_direct"] = tracedDirect;
            Counts["l2_carried"] = tracedCarried;
            // (T5: the steps between pieces of different input triangles, those that fell back to the piece's own ray, the
            // box-tree candidates of those steps, and the clusters)
            Counts["l2_cross_steps"] = tracedCrossSteps;
            Counts["l2_cross_fallbacks"] = tracedCrossFallbacks;
            Counts["l2_cross_candidates"] = tracedCrossCandidates;
            Counts["l2_clusters"] = tracedClusters;
            // (L2: the pieces whose exact centroid was computed, where a filter failed or for the piece's own ray)
            Counts["l2_exact_centroids"] = tracedExactCentroids;
            // (#1047: the sides L2's steps took past the filter, computed where the memo did not have them, the trivial
            // zeros of a piece's own or a coplanar triangle included; the exact containment tests of the coplanar stacks)
            Counts["l2_exact_sides"] = tracedExactSides;
            Counts["coplanar_tests"] = coplanarTests;
            planeLimbs = null;       // (#1047: the planes' limbs are not needed after the classification)
            Counts["antipodal_snapped"] = antipodalSnapped;
            // (lever 1: the evaluations decided by the hierarchical sum, and those it handed to the full sum)
            Counts["antipodal_hierarchical"] = hierUsed;
            Counts["antipodal_hierarchical_fallbacks"] = hierFallbacks;
            if (UsedCellGraph) {
                Counts["cell_graph_patches"] = CellGraphPatches;
                Counts["cell_graph_cells"] = CellGraphCells;
                Counts["cell_graph_anchors"] = CellGraphAnchorRays;
                Counts["cell_graph_chain_reused"] = CellGraphChainReused;
                Counts["cell_graph_fast1"] = CellGraphFastCase1;
                Counts["cell_graph_fast2"] = CellGraphFastCase2;
                Counts["cell_graph_radial_fallbacks"] = CellGraphRadialFallbacks;
            }
            if (SkipMeshOutput) {
                openWithoutEffect = classifiedWithoutEffect;
                Status = BooleanStatus.Success;
                return true;
            }
            currentPrepared = prepared;
            Result = assemble(keep, flip);
            if (RecordCertificate)
                CertificateAssembled = new DMesh3(Result, false, MeshComponents.None);
            clock.Lap("assembly");
            if (Cancellation.IsCancellationRequested)
                return cancelled();
            Counts["removed_vertices"] = RemovedVertices;
            if (SafeRounding) {
                Index3i[] beforeTris = null;
                TriangleProvenance[] beforeProv = null;
                int[] beforeGroup = null;
                Vector3d[] beforeVerts = null;
                if (TrackFaceProvenance || PreserveTriangleGroups) {
                    int maxT = Result.MaxTriangleID;
                    beforeTris = new Index3i[maxT];
                    for (int tid = 0; tid < maxT; ++tid)
                        beforeTris[tid] = Result.IsTriangle(tid) ? Result.GetTriangle(tid) : new Index3i(-1, -1, -1);
                    if (TrackFaceProvenance) {
                        beforeProv = ResultProvenance;
                    } else {
                        beforeGroup = new int[maxT];
                        for (int tid = 0; tid < maxT; ++tid)
                            if (Result.IsTriangle(tid))
                                beforeGroup[tid] = Result.GetTriangleGroup(tid);
                        int maxV = Result.MaxVertexID;
                        beforeVerts = new Vector3d[maxV];
                        for (int vid = 0; vid < maxV; ++vid)
                            if (Result.IsVertex(vid))
                                beforeVerts[vid] = Result.GetVertex(vid);
                    }
                }
                bool[] fixedV = resultFixed;
                int[] pointId = resultPointId;
                Rounding = new MeshRoundingRepair(Result) {
                    SharedPositionsTouch = true, FixedVertexF = (v) => v < fixedV.Length && fixedV[v], FixedWhereCoarse = false,
                    PointIdF = (v) => v < pointId.Length ? pointId[v] : -1,
                    // (the input points are doubles, so the rounding leaves them where they are: the triangles with three
                    // of them are exact triangles of the arrangement)
                    ExactVertexF = (v) => v < fixedV.Length && fixedV[v],
                    UlpFactor = StrictRounding ? 0 : RoundingUlpFactor, AbsoluteTolerance = StrictRounding ? 0 : RoundingAbsoluteTolerance,
                    MaxDisplacement = RoundingMaxDisplacement, MaxPairTests = RoundingMaxPairTests, PairTestsDefectScale = RoundingPairTestsDefectScale, PairTestsMaxGrowth = RoundingPairTestsMaxGrowth,
                    // (#985: where an exact input is itself thin or tiny, a result of thin pieces only is that input's
                    // shape, not slivers of nearly coincident surfaces: it is kept, and counted)
                    KeepWhenEmptied = inputs.Exists(m => MeshRoundingRepair.IsThinOrTiny(m, RoundingMaxDisplacement, 1e-12))
                };
                Rounding.Apply();
                clock.Lap("rounding");
                if (Cancellation.IsCancellationRequested)
                    return cancelled();
                Counts["rounding_intersections"] = Rounding.InitialIntersections;
                Counts["rounding_degenerate"] = Rounding.InitialDegenerate;
                Counts["rounding_edits"] = Rounding.Collapses + Rounding.Flips + Rounding.Moves + Rounding.Zips + Rounding.VertexRemovals;
                Counts["rounding_removed_triangles"] = Rounding.RemovedTriangles;
                Counts["rounding_removed_components"] = Rounding.RemovedComponents;
                Counts["rounding_removed_resolvable"] = Rounding.RemovedResolvable;
                Counts["rounding_vertex_removals"] = Rounding.VertexRemovals;
                Counts["rounding_false_contacts"] = Rounding.InitialFalseContacts;
                Counts["rounding_scale_disparity"] = Rounding.ScaleDisparity;
                Counts["rounding_scale_not_finite"] = Rounding.ScaleNotFinite ? 1 : 0;
                Counts["rounding_outside_range"] = Rounding.OutsideRange ? 1 : 0;
                if (TrackFaceProvenance) {
                    rederive_provenance(prepared, beforeTris, beforeProv);
                    RoundingProvenance = ResultProvenance;
                } else if (PreserveTriangleGroups) {
                    rederive_groups(beforeTris, beforeVerts, beforeGroup);
                }
                if (StrictRounding && Rounding.IsClean == false) {
                    // (the head names a removed component that its coordinates resolve where nothing else remains, and the place of a defect is
                    // given where one is located: #1805)
                    Rounding.DescribeBlocker(out string head, out string at);
                    Error = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "rounding not clean within the bound {0:G3}: {1}{2} intersecting pairs, {3} degenerate triangles, {4} contacts made by the rounding left{5}; the smallest edit rejected by the bound needed {6:G3}; {7} components kept that the bound took as thin (scale disparity); {8} components removed that their coordinates resolve (still defective, or changed by the repair){9}",
                        new object[] { Rounding.MaxLength, head, Rounding.RemainingIntersections, Rounding.RemainingDegenerate, Rounding.RemainingFalseContacts, at, Rounding.SmallestRejectedDrift, Rounding.ScaleDisparity, Rounding.RemovedResolvable, (Rounding.ScaleNotFinite ? "; the scale is not finite (a diagonal overflows), every edit rejected" : "") + (Rounding.OutsideRange ? "; the coordinates are outside the supported range (2^-200 .. 2^200), the rounding did not run" : "") + (Rounding.EvaluationLimitReached ? "; the repair stopped at its effort limit: the smallest rejected edit is the smallest of those proposed before it" : "") });
                    Result = null;
                    ResultProvenance = null;
                    Status = BooleanStatus.RoundingNotClean;
                    return false;
                }
            }
            Contacts = count_contacts(Result);
            Counts["contacts"] = Contacts;
            openWithoutEffect = classifiedWithoutEffect;        // (every path to here has run classify to its end)
            Status = BooleanStatus.Success;
            return true;
        }

        //  <summary>
        //  The mesh with each component (triangles connected across edges with exactly two triangles, by vertex
        //  position, so unwelded copies of a vertex count as the same) oriented consistently, keeping the
        //  orientation of the larger part by area (ties within a relative 1e-9: of its first triangle); mesh itself if
        //  nothing changes.
        //  Components that cannot be oriented (Moebius strips) are left as they are.
        //  </summary>
        //  <param name="mesh">the mesh</param>
        //  <param name="flipped">the number of triangles flipped (0 when the mesh itself is returned)</param>
        //  <param name="flippedInClosed">of those, the triangles of components that are closed by themselves once oriented
        //  (winding-closed as a mesh of their own): there the flip decided which side is inside</param>
        [MethodImpl(JitHints.Optimize)]
        static DMesh3 oriented(DMesh3 mesh, int[] pos, out int flipped, out int flippedInClosed, NestingContext nest = null)
        {
            flipped = 0;
            flippedInClosed = 0;
            List<(List<int> component, int flips)> changed = null;
            // (vertices welded by position: pos; the triangles at each undirected edge, by welded vertices)
            EdgeTable edges = EdgeTable.Build(mesh, pos);
            // (ByNesting: a mesh that is closed modulo 2, by the parity of its triangles at each edge; any other is oriented
            // by area as before)
            if (nest != null && edges.Even) {
                nest.Begin();
                if (nest.Stopped)
                    return mesh;
            }
            else
                nest = null;
            Index3i[] wtri = edges.Welded;
            int[] nbr = edges.Neighbour;
            int maxT = mesh.MaxTriangleID;
            var flipT = new bool[maxT];
            var seen = new bool[maxT];
            var component = new List<int>();
            var stack = new Stack<int>();
            List<int> toFlip = null;
            foreach (int root in mesh.TriangleIndices()) {
                if (seen[root])
                    continue;
                component.Clear();
                bool orientable = true;
                seen[root] = true;
                stack.Push(root);
                while (stack.Count > 0) {
                    int t = stack.Pop();
                    component.Add(t);
                    Index3i f = wtri[t];
                    for (int k = 0; k < 3; ++k) {
                        int u = f[k], v = f[(k + 1) % 3];
                        if (u == v)
                            continue;
                        int o = nbr[3 * t + k];
                        if (o < 0 || o == t)
                            continue;
                        // the neighbour runs the edge u -> v the same way: one of the two is flipped
                        bool want = flipT[t] ^ runs(wtri[o], u, v);
                        if (seen[o]) {
                            if (flipT[o] != want)
                                orientable = false;
                            continue;
                        }
                        seen[o] = true;
                        flipT[o] = want;
                        stack.Push(o);
                    }
                }
                if (orientable == false) {
                    if (nest != null && nest.Embedded)
                        nest.Unorientable++;
                    continue;
                }
                double flippedArea = 0, keptArea = 0;
                foreach (int t in component) {
                    if (flipT[t]) flippedArea += mesh.GetTriArea(t); else keptArea += mesh.GetTriArea(t);
                }
                // (nearly equal areas: the first triangle keeps its orientation, so that the choice does not depend on
                // the rounding of the areas, eg under a rotation)
                bool invert = flippedArea - keptArea > 1e-9 * (flippedArea + keptArea);
                // (ByNesting of an embedded mesh: by the parity of the crossings of one ray, not by area; one that is not embedded
                // keeps the area rule, which is only used to count the triangles that disagree: it flips none of a component
                // that is oriented consistently, and nest.Inconsistent refuses the others)
                if (nest != null && nest.Embedded)
                    invert = nest.Invert(component, flipT);
                int flips = 0;
                foreach (int t in component)
                    if (flipT[t] != invert) {
                        (toFlip ?? (toFlip = new List<int>())).Add(t);
                        flips++;
                    }
                if (nest != null && nest.Embedded == false && flips > 0)
                    nest.Inconsistent += flips;
                // (not embedded, oriented consistently as given, and enclosing a negative volume: an inside-out solid, or the wall of a
                // cavity; which, is a question of nesting, which the parity of crossings cannot answer in a mesh that is not embedded)
                if (nest != null && nest.Embedded == false && flips == 0 && negative_volume(mesh, component))
                    nest.NegativeVolume++;
                if (flips > 0)
                    (changed ?? (changed = new List<(List<int>, int)>())).Add((new List<int>(component), flips));
            }
            if (toFlip == null)
                return mesh;
            var copy = new DMesh3(mesh, false, MeshComponents.None);
            foreach (int t in toFlip)
                copy.ReverseTriOrientation(t);
            flipped = toFlip.Count;
            // (a component closed by itself: its flips decided which side is inside, whatever else the mesh has, eg a stray
            // open triangle elsewhere)
            foreach (var (comp, flips) in changed)
                if (IsWindingClosed(new DSubmesh3(copy, comp.ToArray()).SubMesh))
                    flippedInClosed += flips;
            return copy;
        }

        // an input mesh as Compute prepares it: whether its coordinates are finite, and (if they are) the mesh it works on
        // (oriented consistently where needed, see oriented), whether that one is closed in the winding number sense,
        // and how many triangles were flipped. Computed once for the first mesh of IntersectEach / DifferenceEach and
        // handed to each boolean (PreparedFirst), so that every boolean does exactly what a separate one does.
        internal sealed class PreparedInput
        {
            public DMesh3 Source, Input;
            public bool Finite, Closed;
            public int Reoriented;
            // of Reoriented, the triangles of components that are closed by themselves (oriented)
            public int ReorientedInClosed;
            // the components of a closed input (triangles connected across edges with two triangles, by vertex position): the
            // triangle ids of component c are ComponentTriangles[ComponentStart[c] .. ComponentStart[c + 1]), in the order of a
            // traversal from the component's lowest id; null for an open input (InsideOutCells counts closed inputs only) and without CountInsideOutCells
            public int[] ComponentTriangles, ComponentStart;
            // a sheet: why it is not an oriented manifold surface, and a triangle of it
            public SheetRefusal Refusal;
            public int RefusalTriangle = -1;
            public string RefusalText;
        }

        // a sheet is used as given: finite coordinates, and an oriented manifold surface by position (every edge used once, or twice in
        // opposite directions; a free edge is the sheet's rim). Never reoriented or repaired: the orientation is the caller's statement
        [MethodImpl(JitHints.Optimize)]
        internal static PreparedInput prepare_sheet(DMesh3 mesh)
        {
            var p = new PreparedInput() { Source = mesh, Input = mesh, Finite = true, Closed = false };
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d v = mesh.GetVertex(vid);
                if (finite(v.x) == false || finite(v.y) == false || finite(v.z) == false) {
                    p.Finite = false;
                    return p;
                }
            }
            int[] pos = weld_vertices(mesh);
            int cap = 3 * mesh.TriangleCount, m = 0;
            var keys = new long[cap];
            var items = new long[cap];      // 2 (3 t + k) + 1 if the edge runs from the smaller welded vertex to the larger
            foreach (int t in mesh.TriangleIndices()) {
                Index3i f = mesh.GetTriangle(t);
                int[] w = { pos[f.a], pos[f.b], pos[f.c] };
                for (int k = 0; k < 3; ++k) {
                    int u = w[k], v = w[(k + 1) % 3];
                    if (u == v)
                        continue;
                    keys[m] = ExactMeshArrangement.EdgeKey(u, v);
                    items[m] = 2L * (3L * t + k) + (u < v ? 1 : 0);
                    ++m;
                }
            }
            Array.Resize(ref keys, m);
            Array.Resize(ref items, m);
            Array.Sort(keys, items);
            long nonManifold = long.MaxValue, inconsistent = long.MaxValue;
            for (int g0 = 0, g1; g0 < m; g0 = g1) {
                g1 = g0 + 1;
                while (g1 < m && keys[g1] == keys[g0]) g1++;
                long lowest = long.MaxValue;
                for (int g = g0; g < g1; ++g)
                    lowest = Math.Min(lowest, items[g] / 2 / 3);
                if (g1 - g0 > 2)
                    nonManifold = Math.Min(nonManifold, lowest);
                else if (g1 - g0 == 2 && (items[g0] & 1) == (items[g0 + 1] & 1))
                    inconsistent = Math.Min(inconsistent, lowest);
            }
            if (nonManifold != long.MaxValue) {
                p.Refusal = SheetRefusal.NotSurface;
                p.RefusalTriangle = (int)nonManifold;
                p.RefusalText = "an edge is used by more than two triangles, eg at triangle " + nonManifold;
            } else if (inconsistent != long.MaxValue) {
                p.Refusal = SheetRefusal.OrientationInconsistent;
                p.RefusalTriangle = (int)inconsistent;
                p.RefusalText = "two triangles run through an edge in the same direction, eg at triangle " + inconsistent;
            }
            return p;
        }

        internal static PreparedInput prepare_input(DMesh3 mesh, NestingContext nest = null, bool components = false)
        {
            var p = new PreparedInput() { Source = mesh, Finite = all_finite(mesh) };
            if (p.Finite == false)
                return p;
            p.Input = mesh;
            int[] pos = null;       // (the vertices welded by position, computed when needed and shared)
            p.Closed = windingClosed(mesh, ref pos);
            // (ByNesting: also a closed input goes through oriented, which decides by nesting if every edge has an even number of
            // triangles; a winding-closed input always does, as the directions at an edge cancel only in pairs, so no closed input
            // falls back to the area rule here)
            if (p.Closed == false || nest != null) {
                if (pos == null)
                    pos = weld_vertices(mesh);
                DMesh3 o = oriented(mesh, pos, out p.Reoriented, out p.ReorientedInClosed, nest);
                if (o != mesh) {
                    p.Input = o;
                    p.Closed = windingClosed(o, ref pos);
                }
            }
            if (p.Closed && components) {
                if (pos == null)
                    pos = weld_vertices(p.Input);
                edge_components(p.Input, EdgeTable.Build(p.Input, pos), out p.ComponentTriangles, out p.ComponentStart);
            }
            return p;
        }

        // The signed volume of the triangles of one component is certainly negative (as oriented).
        //
        // The volume is v6 / 6 with v6 = sum over the n triangles of the triple product (a - o) . ((b - o) x (c - o)), o a vertex of
        // the component (so that the terms are small far from the origin). It is computed in doubles; the sign is only used if
        // it is certain, by this bound on the rounding. u = 2^-53. Write x = a - o, y = b - o, z = c - o, and T = |x| |y| |z|
        // (Euclidean norms). Each coordinate of a difference has a relative error of at most u. A component of the cross
        // product y x z is a difference of two products, with a relative error of at most 3u on each (the two input
        // errors and the rounding of the product) and u for the subtraction, so its error is at most about 5u (|y_i z_j| + |y_j z_i|)
        // <= 5u |y| |z| (Cauchy-Schwarz), and the error of the vector at most 5 sqrt(3) u |y| |z| < 9u |y| |z|. The dot product with x
        // adds this error times |x| (<= 9u T), the rounding of x's own components (<= u T) and of three products and two
        // sums (<= 5u |x| |w| <= 5u T, with |w| <= |y| |z| up to the same error): at most 15u T for one term, so |term error| <= 32u T
        // holds with a margin of 2 (second-order terms included). The sum of n terms adds at most (n - 1) u times the sum of
        // the absolute terms, which is at most the sum of the T (Hadamard: |term| <= T). So |v6 computed - v6 true| <= (32 + n) u S,
        // S = the sum of the T. The sign is certain, and negative, if v6 < -(32 + n) u S. Below that the component is not refused:
        // its volume is zero within the rounding of its own size (a flat component, or a solid thinner than about (32 + n) u of
        // its extent), so it is used as given, by the winding rule, exactly as a mesh that is not embedded is used otherwise.
        // That is safe: such a solid has no volume to speak of in the result, and a flat one has none at all. S is computed in
        // doubles too; its relative error (a few u) is far inside the margin of 2. The count n and S are for the component,
        // not for the mesh.
        //
        // The underflow term (#1347). The relative bound assumes no product underflows. Where the differences are near 2^-358
        // the triple products are subnormal (and S = |x| |y| |z| rounds to 0, so the bound did too: every v6 < 0 was
        // "certainly negative"). A subnormal product has an absolute rounding error of at most 2^-1075 (half the spacing eps =
        // 2^-1074); the six products of the cross product err by at most 2^-1074 in each of its components, which the dot
        // product multiplies by |x_i| (|x|_1 in all), and its three products add 3 * 2^-1075: at most eps (|x|_1 + 1.5) for
        // one term (the sums of subnormals are exact, the differences of doubles too where subnormal). The term used is
        // ExactPredicates.UnderflowUnit = 256 eps = 2^-1066 times (|x|_1 + 1) per triangle, as VolumeSumWithBound, which is at
        // least eps (|x|_1 + 1.5) (256 (|x|_1 + 1) >= |x|_1 + 1.5 for every |x|_1 >= 0). It is also at least the relative
        // bound where S underflows: S below 2^-1022 means (32 + n) u S < (32 + n) 2^-1075 <= 256 n 2^-1074. The two parts are
        // added (two non-negative bounds of independent error sources) and the sum rounds once more, far inside the margin of
        // 2 of the relative part. In the normal range (|x|_1 + 1) 2^-1066 is below u S unless S < about 2^-1010: nothing
        // changes there. A component that small is not refused: its volume is zero within the rounding of its own size.
        internal static bool negative_volume(DMesh3 mesh, List<int> component)
        {
            Vector3d o = mesh.GetVertex(mesh.GetTriangle(component[0]).a);
            double v6 = 0, norms = 0, under = 0;
            foreach (int t in component) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                mesh.GetTriVertices(t, ref a, ref b, ref c);
                Vector3d x = a - o, y = b - o, z = c - o;
                v6 += x.Dot(y.Cross(z));
                norms += x.Length * y.Length * z.Length;
                under += Math.Abs(x.x) + Math.Abs(x.y) + Math.Abs(x.z) + 1;
            }
            return v6 < -((32.0 + component.Count) * 1.1102230246251565e-16 * norms + ExactPredicates.UnderflowUnit * under);
        }

        // every coordinate of the mesh is finite (per coordinate: the sum of finite coordinates can overflow)
        static bool all_finite(DMesh3 mesh)
        {
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d v = mesh.GetVertex(vid);
                if (finite(v.x) == false || finite(v.y) == false || finite(v.z) == false)
                    return false;
            }
            return true;
        }

        // the components of a mesh (orientation does not matter): triangles connected across edges with exactly two triangles
        // (by welded vertices), the same components as oriented finds; each is listed from its lowest triangle id in the order
        // of a breadth-first traversal
        [MethodImpl(JitHints.Optimize)]
        static void edge_components(DMesh3 mesh, EdgeTable edges, out int[] triangles, out int[] start)
        {
            Index3i[] wtri = edges.Welded;
            int[] nbr = edges.Neighbour;
            triangles = new int[mesh.TriangleCount];
            var starts = new List<int>();
            var seen = new bool[mesh.MaxTriangleID];
            int count = 0;
            foreach (int root in mesh.TriangleIndices()) {
                if (seen[root])
                    continue;
                starts.Add(count);
                int from = count;
                seen[root] = true;
                triangles[count++] = root;
                for (int head = from; head < count; ++head) {
                    int t = triangles[head];
                    Index3i f = wtri[t];
                    for (int k = 0; k < 3; ++k) {
                        if (f[k] == f[(k + 1) % 3])
                            continue;
                        int o = nbr[3 * t + k];
                        if (o < 0 || o == t || seen[o])
                            continue;
                        seen[o] = true;
                        triangles[count++] = o;
                    }
                }
            }
            starts.Add(count);
            start = starts.ToArray();
        }

        // ByNesting of one input (a mesh that is closed modulo 2 is oriented by the parity of crossings, see
        // OrientationModes.ByNesting): the input as Compute uses it, or the status that refuses it with the reason in error
        // (Cancelled, SelfIntersectingInconsistent, InconsistentOrientation); Success also for an input that is not closed
        // modulo 2 (oriented by area, as without nesting)
        [MethodImpl(JitHints.Optimize)]
        BooleanStatus nest_input(DMesh3 mesh, int m, ref PreparedInput prepared, out string error)
        {
            error = null;
            var nest = new NestingContext(this, mesh);
            PreparedInput p = prepare_input(mesh, nest, CountInsideOutCells);
            if (nest.Stopped)
                return BooleanStatus.Cancelled;
            if (NestingSelfIntersectingPairsOfInput != null)
                NestingSelfIntersectingPairsOfInput[m] = nest.Tested ? nest.SelfIntersectingPairs : -1;
            if (nest.Inconsistent > 0) {
                error = "input mesh " + m + " is closed modulo 2 but not embedded (" + nest.SelfIntersectingPairs + " pairs of its triangles meet beyond a common edge or vertex: " +
                    "self-intersections or coincident faces), and " + nest.Inconsistent + " of its triangles disagree with the orientation of the rest of their component: " +
                    "the orientation cannot be derived by nesting there (fix the intersections or the orientation)";
                return BooleanStatus.SelfIntersectingInconsistent;
            }
            if (nest.NegativeVolume > 0) {
                error = "input mesh " + m + " is closed modulo 2 but not embedded (" + nest.SelfIntersectingPairs + " pairs of its triangles meet beyond a common edge or vertex), and " +
                    nest.NegativeVolume + " of its components enclose a negative volume as given: inside-out solids, or the walls of cavities; which of the two is not decided " +
                    "by nesting in a mesh that is not embedded (fix the intersections, or orient the components)";
                return BooleanStatus.InconsistentOrientation;
            }
            if (nest.Unorientable > 0) {
                error = "input mesh " + m + " is closed modulo 2 and embedded, but " + nest.Unorientable + " of its components cannot be oriented consistently";
                return BooleanStatus.InconsistentOrientation;
            }
            prepared = p;
            return BooleanStatus.Success;
        }

        // The orientation of the components of one input by nesting (nest_input): its own one-mesh arrangement tells whether it is
        // embedded, and its box tree and front_crossings give, per component, one exact ray.
        //
        // Claim. Let M be closed modulo 2 (every edge, by position, has an even number of triangles) and embedded (no two
        // triangles meet except in a common edge or vertex; SelfIntersectingPairs of the arrangement is 0: it counts, exactly,
        // the pairs of triangles that meet beyond the corners they share, coincident faces and a vertex on another triangle
        // included). The complement of M falls into cells; the number n(p) of triangles a ray from a point p off M crosses,
        // taken mod 2, depends only on p: two rays differ by a closed mod-2 chain (the mod-2 sum of the two segments and an arc
        // at infinity) whose intersection number with the mod-2 cycle M is 0. Two cells that share a triangle have different
        // parity, as the triangle is crossed once. So the two sides of every triangle have different parity (also at an edge
        // with 2k triangles, whose wedges alternate), and orienting every triangle so that its front faces the even side gives
        // winding number n(p) mod 2 in {0, 1} (winding-closed). The parity is constant along a component, whose triangles
        // are joined across edges with exactly two triangles (the two sides of the edge are the same two cells), so one
        // triangle decides its component; the sign of the crossings is not used, only their parity (signed and unsigned counts
        // have the same parity). The ray starts at the centroid of the triangle t, which lies in no other triangle (embedded)
        // and is skipped itself, into the side that t's normal faces; a ray through an edge or vertex of another triangle (or in
        // its plane) is replaced by another one (front_crossings). If M is not embedded, the sides of a triangle crossed by
        // another alternate within it, no orientation of it is right, and nothing is derived (SelfIntersectingInconsistent where
        // the orientation is inconsistent, else the given orientation stays).
        internal sealed class NestingContext
        {
            readonly ExactMeshBoolean owner;
            readonly DMesh3 mesh;
            ExactMeshBoolean one;               // the instance whose arrangement is the one-mesh arrangement of mesh
            int[] triangleOf;                   // per triangle id of mesh: its index in that arrangement
            bool begun;
            /// <summary> the one-mesh arrangement was computed (the mesh is closed modulo 2); Embedded and SelfIntersectingPairs are meaningful only then </summary>
            public bool Tested => begun && !Stopped;
            /// <summary> the arrangement of the mesh has no pair of triangles that meet beyond a common edge or vertex </summary>
            public bool Embedded;
            /// <summary> cancelled while the arrangement was computed </summary>
            public bool Stopped;
            public int SelfIntersectingPairs;
            /// <summary> triangles of components of a mesh that is not embedded that disagree with their component's orientation </summary>
            public int Inconsistent;
            /// <summary> components of an embedded mesh that cannot be oriented consistently (a Moebius-like strip whose rim lies on edges with four triangles; not constructed in a test) </summary>
            public int Unorientable;
            /// <summary> components of a mesh that is not embedded, oriented consistently as given, that enclose a negative volume (an inside-out solid or the wall of a cavity: not decided there) </summary>
            public int NegativeVolume;

            public NestingContext(ExactMeshBoolean owner, DMesh3 mesh)
            {
                this.owner = owner;
                this.mesh = mesh;
            }

            // the one-mesh arrangement (not triangulated: nothing is split where the mesh is embedded, and where it is not, the
            // mesh is refused or keeps its orientation), once
            public void Begin()
            {
                if (begun)
                    return;
                begun = true;
                one = new ExactMeshBoolean(new List<DMesh3> { mesh }, Operations.Union) {
                    Seed = owner.Seed, DisableFilters = owner.DisableFilters, CandidateBatchSize = owner.CandidateBatchSize,
                    FixedWidthPoints = owner.FixedWidthPoints, LocalTriangulationFilters = owner.LocalTriangulationFilters,
                    ArrangementHashSalt = owner.ArrangementHashSalt, ArrangementSingleShard = owner.ArrangementSingleShard,
                    ArrangementPreDecideCoplanar = owner.ArrangementPreDecideCoplanar,
                    ArrangementLinearCoplanarPairs = owner.ArrangementLinearCoplanarPairs, Cancellation = owner.Cancellation };
                ExactMeshArrangement a = one.new_arrangement(one.Meshes);
                a.TriangulateMeshes = new[] { false };
                a.Compute();
                if (a.Stopped == ExactMeshArrangement.StopReason.Cancelled) {
                    Stopped = true;
                    return;
                }
                one.arr = a;
                SelfIntersectingPairs = a.SelfIntersectingPairs;
                Embedded = a.SelfIntersectingPairs == 0;
                if (Embedded) {
                    triangleOf = new int[mesh.MaxTriangleID];
                    for (int t = 0; t < triangleOf.Length; ++t)
                        triangleOf[t] = -1;
                    foreach (int ti in a.MeshTriangles[0])
                        triangleOf[a.Triangles[ti].Tid] = ti;
                }
            }

            // whether the component, oriented as propagated (flipT: the triangles that are flipped relative to the component's
            // first triangle, which is not), is flipped as a whole so that the fronts face the even side: the parity of the
            // crossings in front of one triangle t as given is P; its front as propagated is that side if t is not flipped,
            // the other side (parity P + 1) if it is; it has to face an even side
            public bool Invert(List<int> component, bool[] flipT)
            {
                foreach (int t in component) {
                    int ti = triangleOf[t];
                    if (one.arr.Triangles[ti].Degenerate)       // (no area: no side; the next one)
                        continue;
                    bool odd = (one.front_of_triangle(0, ti) & 1) != 0;
                    return odd != flipT[t];
                }
                return false;
            }
        }

        // The winding number of mesh m just in front of its input triangle ti (on the side its normal points to): the signed
        // crossings of a segment from the triangle's centroid to a far point on that side with the mesh's other triangles
        // (front_crossings, exact; a ray through an edge or vertex is replaced). Not for a degenerate triangle
        [MethodImpl(JitHints.Optimize)]
        int front_of_triangle(int m, int ti)
        {
            ExactMeshArrangement.InputTriangle u = arr.Triangles[ti];
            Index3i c = u.Corners;
            var ot = new ExactMeshArrangement.OutputTriangle() { Mesh = m, Source = ti, A = c.a, B = c.b, C = c.c };
            ExactPoint3 p = centroid_point(ot, true);
            var center = new Center(p);
            center.Input = arr.ToInputVector(p);
            var rng = new Random(unchecked(Seed + 1000003 * u.Tid + 7919 * m + 1));
            int far;
            return front_crossings(-1, m, arr.Trees[m], rng, null, center, true, null, out far, 0, ti);
        }

        // InsideOutCells: per component of each closed input, the winding number of the input in front of one of its triangles
        // with an area; the component is inside-out where that is odd and negative (see InsideOutCells). Before the box trees of
        // the arrangement are released.
        // The triangle is chosen by its geometry (#1464): the one with the smallest corner by ComparePoints, of those the one
        // whose next corners are smallest. In front of the triangles of a component that intersects itself the winding number
        // need not be the same, and the first triangle by id, as before, made the count, and with it the status of
        // SolidBooleanPipeline, depend on the order of the input's triangles
        [MethodImpl(JitHints.Optimize)]
        int count_inside_out(PreparedInput[] prepared)
        {
            int count = 0;
            InsideOutCellsOfInput = new int[prepared.Length];
            bool[] seen = null;
            for (int m = 0; m < prepared.Length; ++m) {
                PreparedInput p = prepared[m];
                if (p.ComponentStart == null)
                    continue;
                var triangleOf = new int[p.Input.MaxTriangleID];
                foreach (int ti in arr.MeshTriangles[m])
                    triangleOf[arr.Triangles[ti].Tid] = ti;
                if (seen == null)
                    seen = new bool[arr.PointCount];
                for (int c = 0; c + 1 < p.ComponentStart.Length; ++c) {
                    if (Cancellation.IsCancellationRequested)
                        return count;
                    int chosen = inside_out_triangle(p, c, triangleOf, seen);
                    if (chosen < 0)
                        continue;
                    int chi;
                    try {
                        CountRayObserverForTests?.Invoke(chosen);
                        chi = front_of_triangle(m, chosen);
                    } catch (InvalidOperationException) {
                        // (no ray found in 200 attempts: the report must not fail the boolean, but it must not hide the component
                        // either; InsideOutUndecided)
                        InsideOutUndecided++;
                        continue;
                    }
                    if (chi < 0 && (chi & 1) != 0) {
                        count++;
                        InsideOutCellsOfInput[m]++;
                    }
                }
            }
            return count;
        }

        // the triangle of component c of a prepared input that count_inside_out reads (an index into arr.Triangles), or -1 if
        // every triangle of the component is degenerate: first the smallest corner of its triangles with an area (each point
        // compared once: seen), then, of the triangles at that point, the one whose corners after it, in their order, are smallest
        [MethodImpl(JitHints.Optimize)]
        int inside_out_triangle(PreparedInput p, int c, int[] triangleOf, bool[] seen)
        {
            int least = -1;
            for (int k = p.ComponentStart[c]; k < p.ComponentStart[c + 1]; ++k) {
                ExactMeshArrangement.InputTriangle u = arr.Triangles[triangleOf[p.ComponentTriangles[k]]];
                if (u.Degenerate)
                    continue;
                for (int j = 0; j < 3; ++j) {
                    int q = arr.Canonical(u.Corners[j]);
                    if (seen[q])
                        continue;
                    seen[q] = true;
                    if (least < 0 || arr.ComparePoints(q, least) < 0)
                        least = q;
                }
            }
            int chosen = -1, second = -1, third = -1;
            for (int k = p.ComponentStart[c]; k < p.ComponentStart[c + 1]; ++k) {
                int ti = triangleOf[p.ComponentTriangles[k]];
                ExactMeshArrangement.InputTriangle u = arr.Triangles[ti];
                if (u.Degenerate)
                    continue;
                int a = arr.Canonical(u.Corners[0]), b = arr.Canonical(u.Corners[1]), d = arr.Canonical(u.Corners[2]);
                // (the marks of this component are cleared for the next one)
                seen[a] = seen[b] = seen[d] = false;
                int s, t;
                if (a == least) { s = b; t = d; }
                else if (b == least) { s = d; t = a; }
                else if (d == least) { s = a; t = b; }
                else continue;
                int cmp = chosen < 0 ? -1 : arr.ComparePoints(s, second);
                if (cmp == 0)
                    cmp = arr.ComparePoints(t, third);
                if (cmp < 0) {
                    chosen = ti;
                    second = s;
                    third = t;
                }
            }
            return chosen;
        }

        // prepare_input of every mesh (the first one from PreparedFirst where given); the meshes are independent and only
        // read, so they are prepared in parallel, each result into its own slot
        [MethodImpl(JitHints.Optimize)]
        internal PreparedInput[] prepare_inputs(List<DMesh3> inputs, bool[] sheet = null)
        {
            var prepared = new PreparedInput[inputs.Count];
            PreparedInput first = PreparedFirst;
            Action<int> observer = PrepareObserverForTests;
            gParallel.ForRange(inputs.Count, (m) => {
                if (observer is not null)
                    observer(m);
                // (a sheet is used as given, never oriented by nesting)
                if (sheet != null && sheet[m]) {
                    prepared[m] = prepare_sheet(inputs[m]);
                    return;
                }
                // (a shared first mesh prepared without components is prepared again when the count is asked for)
                // (ByNesting prepares each input in nest_input: here only the finiteness check)
                if (Orientation == OrientationModes.ByNesting) {
                    prepared[m] = new PreparedInput() { Source = inputs[m], Input = inputs[m], Finite = all_finite(inputs[m]) };
                    return;
                }
                bool shared = m == 0 && first != null && first.Source == inputs[0] && (CountInsideOutCells == false || first.Closed == false || first.ComponentStart != null);
                prepared[m] = shared ? first : prepare_input(inputs[m], null, CountInsideOutCells);
            });
            return prepared;
        }

        // tests: called with the index of each input as its preparation starts (on the thread that prepares it)
        internal Action<int> PrepareObserverForTests;

        // for IntersectEach / DifferenceEach: the prepared first mesh, used by Compute when the first input is its Source
        internal PreparedInput PreparedFirst;

        static bool finite(double x)
        {
            return double.IsNaN(x) == false && double.IsInfinity(x) == false;
        }

        [MethodImpl(JitHints.Optimize)]
        bool fail(BooleanStatus status, string error)
        {
            Status = status;
            Error = error;
            return false;
        }

        // the roles of the inputs of this Compute (null: no sheet)
        bool[] sheetRole;
        string SheetError;

        bool refuse_sheet(SheetRefusal reason, string text)
        {
            SheetReason = reason;
            SheetError = text;
            Result = null;
            return fail(BooleanStatus.SheetRefused, text);
        }

        // the text of Status OpenInput: the open inputs by index, and the ways to state what an open input is
        // #1587: the Error of Status OpenInput where an open mesh's generalized winding number is undecided (antipodalUnresolved)
        string unresolved_error()
        {
            const string text = "ExactMeshBoolean: the generalized winding number of an open input is undecided at {0} evaluations (Counts[\"antipodal_unresolved\"]): the piece's centroid lies within the rounding error of a boundary edge of the open mesh, or no ray gave a value whose error bound decides the threshold 1/2. Such a piece is not classified as outside; close the open mesh, or keep the other meshes away from its boundary edges";
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, text, new object[] { antipodalUnresolved });
        }

        string open_input_error()
        {
            var open = new List<string>();
            for (int m = 0; m < ExactWinding.Length; ++m)
                if (ExactWinding[m] == false && (sheetRole == null || sheetRole[m] == false))
                    open.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}", new object[] { m }));
            return (open.Count == 1 ? "input mesh " : "input meshes ") + string.Join(", ", open) + (open.Count == 1 ? " is" : " are") +
                " not closed (every edge used equally often in both directions). An open cutting surface used as the tool of a Difference: give it the role Sheet (Roles). " +
                "A mesh that is meant as a solid: repair it, or set AllowOpenMeshes for the generalized winding number rule (the solid is where it is above 1/2; see OpenInputsWithoutEffect)";
        }

        // some input is open and classified by generalized winding numbers (not a solid, not a sheet)
        bool any_generalized()
        {
            for (int m = 0; m < ExactWinding.Length; ++m)
                if (ExactWinding[m] == false && (sheetRole == null || sheetRole[m] == false))
                    return true;
            return false;
        }

        // Compute stopped by Cancellation: no result
        bool cancelled()
        {
            Result = null;
            ResultProvenance = null;
            return fail(BooleanStatus.Cancelled, "cancelled");
        }


        /// <summary>
        /// The boundary of the solid of a mesh (where its winding number is positive): self-intersections,
        /// nested shells and duplicated faces are resolved exactly, the result with SafeRounding (the default). A repair of one
        /// mesh: an open mesh is taken (AllowOpenMeshes is set here; its solid is where the generalized winding number is above 1/2,
        /// and the result is then generally open). Returns null if Compute() fails.
        /// </summary>
        public static DMesh3 Resolve(DMesh3 mesh)
        {
            return Resolve(mesh, true);
        }

        /// <summary> as Resolve(mesh), with SafeRounding of the result if safeRounding </summary>
        [MethodImpl(JitHints.Optimize)]
        public static DMesh3 Resolve(DMesh3 mesh, bool safeRounding)
        {
            // (a repair of one mesh: an inconsistently oriented one is oriented by area, as before #1210)
            var op = new ExactMeshBoolean(mesh, new DMesh3(), Operations.Union) { SafeRounding = safeRounding, Orientation = OrientationModes.AreaMajority, AllowOpenMeshes = true };
            return op.Compute() ? op.Result : null;
        }


        /// <summary>
        /// Every edge is used equally often in both directions (by vertex position, so unwelded copies of a
        /// vertex count as the same). Then the winding number is an integer, the same along every ray.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        public static bool IsWindingClosed(DMesh3 mesh)
        {
            int[] pos = null;
            return windingClosed(mesh, ref pos);
        }

        // IsWindingClosed; pos: the vertices welded by position (weld_vertices), computed here if null (for a mesh with
        // the same vertex ids it can be handed on, eg to the copy with flipped triangles)
        [MethodImpl(JitHints.Optimize)]
        static bool windingClosed(DMesh3 mesh, ref int[] pos)
        {
            // fast path: every edge of the mesh has two triangles that run through it in opposite directions
            // (then the edges are also balanced by position, merging vertices keeps the sums)
            bool byIds = true;
            foreach (int eid in mesh.EdgeIndices()) {
                Index2i et = mesh.GetEdgeT(eid);
                if (et.b == DMesh3.InvalidID) { byIds = false; break; }
                Index2i ev = mesh.GetEdgeV(eid);
                if (runs(mesh.GetTriangle(et.a), ev.a, ev.b) == runs(mesh.GetTriangle(et.b), ev.a, ev.b)) { byIds = false; break; }
            }
            if (byIds)
                return true;
            if (pos == null)
                pos = weld_vertices(mesh);
            return EdgeTable.Build(mesh, pos).Balanced;
        }

        // the vertices welded by exact position (-0 as 0; a NaN coordinate is equal to nothing), numbered in the order of
        // VertexIndices by their first vertex: open addressing over the coordinate bits
        [MethodImpl(JitHints.Optimize)]
        static int[] weld_vertices(DMesh3 mesh)
        {
            int maxV = mesh.MaxVertexID;
            var pos = new int[maxV];
            var xs = new double[maxV]; var ys = new double[maxV]; var zs = new double[maxV];
            int cap = 16;
            while (cap < 2 * mesh.VertexCount)
                cap <<= 1;
            int mask = cap - 1;
            var table = new int[cap];       // vertex id + 1; 0: empty
            int next = 0;
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d v = mesh.GetVertex(vid);
                double x = v.x == 0 ? 0 : v.x, y = v.y == 0 ? 0 : v.y, z = v.z == 0 ? 0 : v.z;
                xs[vid] = x; ys[vid] = y; zs[vid] = z;
                ulong h = mix(BitConverter.DoubleToInt64Bits(x));
                h = mix(h ^ (ulong)BitConverter.DoubleToInt64Bits(y));
                h = mix(h ^ (ulong)BitConverter.DoubleToInt64Bits(z));
                int j = (int)(h & (ulong)mask);
                while (true) {
                    int e = table[j];
                    if (e == 0) {
                        table[j] = vid + 1;
                        pos[vid] = next++;
                        break;
                    }
                    int o = e - 1;
                    if (xs[o] == x && ys[o] == y && zs[o] == z) {
                        pos[vid] = pos[o];
                        break;
                    }
                    j = (j + 1) & mask;
                }
            }
            return pos;
        }

        static ulong mix(long x) { return mix((ulong)x); }
        static ulong mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        // the triangles at each undirected edge of a mesh (edges by welded vertices pos; degenerate edges skipped): how many
        // there are and the sum of their directions (+1 running from the smaller vertex to the larger, -1 the other
        // way), and for an edge with exactly two triangles each one's neighbour. Welded: the triangles by welded vertices.
        sealed class EdgeTable
        {
            struct Entry { public long Key; public int First, Second, Count, Sum; }
            public Index3i[] Welded;
            public int[] Neighbour;     // per triangle t and edge k (3 t + k): the other triangle at the edge, or -1
            public bool Balanced;
            public bool Even;           // every edge has an even number of triangles (closed modulo 2)

            [MethodImpl(JitHints.Optimize)]
            public static EdgeTable Build(DMesh3 mesh, int[] pos)
            {
                var e = new EdgeTable();
                int maxT = mesh.MaxTriangleID;
                e.Welded = new Index3i[maxT];
                e.Neighbour = new int[3 * maxT];
                for (int i = 0; i < e.Neighbour.Length; ++i)
                    e.Neighbour[i] = -1;
                int cap = 16;
                while (cap < 4 * mesh.TriangleCount)
                    cap <<= 1;
                int mask = cap - 1;
                var table = new Entry[cap];
                foreach (int t in mesh.TriangleIndices()) {
                    Index3i f = mesh.GetTriangle(t);
                    Index3i w = new Index3i(pos[f.a], pos[f.b], pos[f.c]);
                    e.Welded[t] = w;
                    for (int k = 0; k < 3; ++k) {
                        int u = w[k], v = w[(k + 1) % 3];
                        if (u == v)
                            continue;
                        long key = ExactMeshArrangement.EdgeKey(u, v);
                        int j = (int)(mix(key) & (ulong)mask);
                        while (table[j].Count != 0 && table[j].Key != key)
                            j = (j + 1) & mask;
                        if (table[j].Count == 0) {
                            table[j].Key = key;
                            table[j].First = 3 * t + k;
                        }
                        else if (table[j].Count == 1)
                            table[j].Second = 3 * t + k;
                        table[j].Count++;
                        table[j].Sum += (u < v) ? 1 : -1;
                    }
                }
                e.Balanced = true;
                e.Even = true;
                for (int j = 0; j < cap; ++j) {
                    if (table[j].Sum != 0)
                        e.Balanced = false;
                    if ((table[j].Count & 1) != 0)
                        e.Even = false;
                    if (table[j].Count == 2) {
                        e.Neighbour[table[j].First] = table[j].Second / 3;
                        e.Neighbour[table[j].Second] = table[j].First / 3;
                    }
                }
                return e;
            }
        }

        // the winding numbers at a point: winding[m] for every mesh m, of which only the meshes in touched can
        // be nonzero (the others are 0)
        [MethodImpl(JitHints.Optimize)]
        bool inside(int[] winding, List<int> touched)
        {
            if (WindingPredicate is not null)
                return WindingPredicate(winding);
            int count = 0;
            foreach (int m in touched)
                if (winding[m] > 0)
                    count++;
            switch (Operation) {
                case Operations.Union: return count > 0;
                case Operations.Intersection: return count == winding.Length;
                default: return winding[0] > 0 && count == 1;
            }
        }

        /// <summary>
        /// the operation on a dense vector of winding numbers (one per mesh), as the classification decides it
        /// (BooleanVolumeGradient: also for the vectors of the other orders of a coplanar stack, which a WindingPredicate is
        /// then called with)
        /// </summary>
        internal bool InsideOf(int[] winding)
        {
            var all = new List<int>(winding.Length);
            for (int m = 0; m < winding.Length; ++m)
                all.Add(m);
            return inside(winding, all);
        }


        [MethodImpl(JitHints.Optimize)]
        void classify(out bool[] keep, out bool[] flip)
        {
            List<ExactMeshArrangement.OutputTriangle> output = arr.Output;
            int n = output.Count;
            keep = new bool[n];
            flip = new bool[n];

            // stacks: the input triangles that contain a piece (its source, and coplanar overlapping triangles);
            // the piece is output only from the stack's first triangle
            var steps = new PhaseClock(PhaseMilliseconds, PhaseAllocatedBytes);
            var stack = new List<int>[n];
            bool[] representative = new bool[n];
            double[] coplanarBoxes = coplanar_boxes();
            // (#1630: the sources that are walked; their pieces are not scanned one by one)
            List<int> walks = CoplanarWalk && RegionClipping == false ? walked_sources(output) : null;
            bool[] walked = null;
            if (walks != null && walks.Count > 0) {
                walked = new bool[n];
                for (int w = 0; w < walks.Count; w += 2)
                    for (int i = walks[w]; i < walks[w + 1]; ++i)
                        walked[i] = true;
            }
            gParallel.ForRange(n, (i) => { if (walked == null || walked[i] == false) representative[i] = coplanar_stack(output[i], coplanarBoxes, out stack[i]); });
            if (walked != null)
                gParallel.ForRange(walks.Count / 2, (w) => coplanar_walk(output, walks[2 * w], walks[2 * w + 1], coplanarBoxes, representative, stack));
            arr.ReleaseEdgeLines();       // (#1630: the edge planes are read by the walk only)
            StacksPerPiece = (RecordStacks || RetainClassification) ? stack : null;
            steps.LapMicroseconds("classification.stacks");

            // patches: pieces of one mesh connected across edges that are not on an intersection curve, with
            // exactly two pieces of that mesh (then they are oriented consistently, the meshes are winding
            // closed); the winding numbers of the closed meshes are the same on the front sides of all pieces of a patch,
            // except where the early-out culled triangles (cull): a patch can then run across a culled triangle of
            // another mesh without an intersection curve, but only outside the mesh it was culled against, where the
            // result's indicator is 0 on both sides whatever the other winding numbers are, so the patch's decision, from
            // the exact ray at one piece, is right for all of it
            long[] edgeKeys; int[] edgeTri;
            group_edges(n, (i) => new Index3i(output[i].A, output[i].B, output[i].C), out edgeKeys, out edgeTri);
            steps.LapMicroseconds("classification.edges");
            int[] parent = ExactMeshEdgeGroups.NewForest(n);
            // (L1: the pairs of pieces without stacks joined across an edge, the adjacency of the patches)
            List<long> joins = PerPatchOpenWinding && TracedOpenWinding == false && ExactWinding != null && any_generalized() ? new List<long>() : null;
            join_pieces(output, stack, edgeKeys, edgeTri, parent, joins);
            Func<int, int> find = (x) => find_root(parent, x);

            steps.LapMicroseconds("classification.patches");
            // winding numbers in front of each patch, sparse (the nonzero ones, as pairs mesh, winding number):
            // a closed mesh has winding number 0 outside its box, so only the meshes whose box contains the
            // piece are evaluated. Computed in parallel from the first representative piece of each patch (in the
            // order of the pieces), each with a random number generator of its own (the winding numbers are exact,
            // the random rays do not change them).
            int nm = arr.Meshes.Count;
            var closedBoxes = new List<AxisAlignedBox3d>();
            var openMeshes = new List<int>();
            for (int m = 0; m < nm; ++m) {
                closedBoxes.Add(ExactWinding[m] ? input_bounds(m) : AxisAlignedBox3d.Empty);
                // (a sheet has no winding number of its own: its entry is the label of a cell, label_sheets)
                if (ExactWinding[m] == false && (sheetRole == null || sheetRole[m] == false))
                    openMeshes.Add(m);
                // (the caches that the parallel evaluation reads)
                BigInteger[] bmin, bmax;
                if (ExactWinding[m])
                    mesh_bounds(m, out bmin, out bmax);
            }
            // the open meshes with few boundary segments and triangles are evaluated by the Antipodal Method (its segments and the box
            // the exact ray needs, computed here: the parallel evaluation only reads), the others by fast winding numbers
            OpenBoundarySegments = new int[nm];
            for (int m = 0; m < nm; ++m) {
                OpenBoundarySegments[m] = -1;
                if (ExactWinding[m] || (sheetRole != null && sheetRole[m]))
                    continue;
                if (arr.Meshes[m].TriangleCount >= AntipodalMaxTriangles) {
                    OpenBoundarySegments[m] = -2;
                    continue;
                }
                Vector3d[] segments = BoundarySegments(arr.Meshes[m]);
                OpenBoundarySegments[m] = segments.Length / 2;
                if (segments.Length / 2 < AntipodalMaxBoundarySegments) {
                    antipodalSegments[m] = antipodal_grid(segments);
                    antipodalExact[m] = antipodal_exact(segments);
                    antipodalFar[m] = far_points(m, 64);
                    antipodalFar[m].Segments = antipodalFar[m].Shift > 0 ? antipodal_grid(segments, antipodalFar[m].Shift) : antipodalSegments[m];
                    if (AntipodalHierarchical && segments.Length / 2 >= AntipodalTreeMinSegments)
                        antipodalFar[m].Tree = AntipodalTree.Build(antipodalFar[m].Segments);
                    // (#1587: the fast-winding tree of the rim's branch, built on first use; the dictionary is filled here,
                    // serially, and only read by the parallel evaluation)
                    antipodalWindingTrees[m] = new TreeSlot();
                }
            }
            // the fast-winding trees of the other open meshes, concurrently (each is independent, built from its own
            // mesh; the dictionary is filled serially afterwards, in mesh order)
            var built = new DMeshAABBTree3[openMeshes.Count];
            gParallel.ForRange(openMeshes.Count, (k) => {
                if (windingTrees.ContainsKey(openMeshes[k]) == false && antipodalSegments.ContainsKey(openMeshes[k]) == false)
                    built[k] = new_winding_tree(openMeshes[k]);
            });
            for (int k = 0; k < openMeshes.Count; ++k)
                if (built[k] != null)
                    windingTrees[openMeshes[k]] = built[k];
            steps.LapMicroseconds("classification.prep");
            var closedTree = new TriangleBoxTree(closedBoxes);
            var patchWinding = new int[n][];
            var firsts = new List<int>();
            for (int i = 0; i < n; ++i) {
                if (representative[i] == false)
                    continue;
                int root = find(i);
                if (patchWinding[root] == null) {
                    patchWinding[root] = noWinding;
                    firsts.Add(i);
                }
            }
            Patches = firsts.Count;
            steps.LapMicroseconds("classification.firsts");
            // (the closed meshes per patch: their winding numbers are integers, the same in front of every piece of a
            // patch)
            var noOpen = new List<int>();
            // (Cancellation: the loops skip their work, and classify returns before the winding numbers are read; Compute
            // then stops)
            if (nm >= CellGraphMinMeshes && firsts.Count >= CellGraphMinPatches && firsts.Count > 0
                && arr.CulledCount == 0 && openMeshes.Count == 0 && sheetRole == null) {
                UsedCellGraph = true;
                classify_cell_graph(output, stack, representative, edgeKeys, edgeTri, parent, firsts, patchWinding, closedTree, noOpen, nm);
            } else {
                gParallel.ForRange(firsts.Count, () => new List<int>(), (k, candidates) => {
                    if (Cancellation.IsCancellationRequested)
                        return;
                    int i = firsts[k];
                    patchWinding[find_const(parent, i)] = patch_winding(i, stack[i], closedTree, noOpen, candidates);
                });
            }
            steps.LapMicroseconds("classification.winding");
            if (Cancellation.IsCancellationRequested)
                return;
            // the open meshes per piece: their generalized winding numbers vary continuously, also within a patch (a
            // patch of one mesh can reach from inside an open mesh to outside it through a hole of that mesh, around the
            // end of an intersection curve that the hole cuts off), so the threshold at 1/2 is taken at every piece
            // (L1: the Antipodal meshes decided per patch where the bound allows it, open_winding_per_patch; the first
            // piece of each patch is evaluated there, its values reused)
            int[][] openWinding = null;
            if (openMeshes.Count > 0) {
                openWinding = new int[n][];
                // (L1 only without L2: with L2 every piece costs a boundary sum and short tests, and the direct evaluation of
                // each patch's first piece that L1 needs costs more than the sums it saves)
                PatchOpen po = PerPatchOpenWinding && TracedOpenWinding == false && antipodalSegments.Count > 0 ? open_winding_per_patch(firsts, stack, openMeshes, parent, representative, joins) : null;
                // (L2: the other pieces of the Antipodal meshes by carried rays, trace_open_winding)
                Traced tr = TracedOpenWinding && antipodalSegments.Count > 0 && Cancellation.IsCancellationRequested == false
                    ? trace_open_winding(openMeshes, stack, representative, po) : null;
                gParallel.ForRange(n, (i) => {
                    if (representative[i] && Cancellation.IsCancellationRequested == false)
                        openWinding[i] = (po == null && tr == null) ? open_winding(i, stack[i], openMeshes) : open_winding(i, stack[i], openMeshes, po, tr);
                });
                if (Cancellation.IsCancellationRequested)
                    return;
            }
            OpenWindingPerPiece = RecordOpenWinding ? openWinding : null;
            steps.LapMicroseconds("classification.open");
            // the sheets: the label of the cell in front of and behind each piece (the cells of the first mesh that the sheet cuts)
            sbyte[][] sheetFront = null, sheetBack = null;
            if (sheetRole != null) {
                label_sheets(output, stack, representative, find, patchWinding, out sheetFront, out sheetBack);
                steps.LapMicroseconds("classification.sheets");
                if (SheetReason != SheetRefusal.None)
                    return;
            }

            int[] winding = new int[nm];
            // (the closed inputs whose winding number leaves {0, 1} on a side of a piece, read from the numbers the classification has anyway)
            bool[] outsideZeroOne = new bool[nm];
            // (RetainClassification: only the pieces with a coplanar stack, for the contact regions of BooleanVolumeGradient)
            int[][] front = (RecordCertificate || RetainClassification) ? new int[n][] : null;
            bool[] isTouched = new bool[nm];
            var touched = new List<int>();
            Action<int, int> add = (m, d) => {
                if (isTouched[m] == false) {
                    isTouched[m] = true;
                    touched.Add(m);
                }
                winding[m] += d;
            };
            // OpenInputsWithoutEffect: the open inputs (not sheets), whether the result depends on each at one of its own pieces
            // (matters), and whether any decision changes when its winding number is taken as 0 (effect). The built-in
            // operations only read whether a winding number is positive, so a piece is evaluated again only where the
            // input's is; a WindingPredicate is not called with other vectors than the classification's
            var openInputs = new List<int>();
            if (WindingPredicate is null)
                for (int m = 0; m < nm; ++m)
                    if (ExactWinding[m] == false && (sheetRole == null || sheetRole[m] == false))
                        openInputs.Add(m);
            bool[] matters = new bool[nm], effect = new bool[nm], mine = new bool[nm], zeroFront = new bool[nm];
            // the operation with the winding number of m replaced by value
            Func<int, int, bool> insideWith = (m, value) => {
                add(m, 0);
                int saved = winding[m];
                winding[m] = value;
                bool result = inside(winding, touched);
                winding[m] = saved;
                return result;
            };
            for (int i = 0; i < n; ++i) {
                if (representative[i] == false)
                    continue;
                var ot = output[i];
                int[] w = patchWinding[find(i)];
                for (int k = 0; k < w.Length; k += 2)
                    add(w[k], w[k + 1]);
                if (openWinding != null) {
                    w = openWinding[i];
                    for (int k = 0; k < w.Length; k += 2)
                        add(w[k], w[k + 1]);
                }
                if (sheetFront != null)
                    for (int m = 0; m < nm; ++m)
                        if (sheetFront[m] != null && sheetFront[m][i] != 0)
                            add(m, sheetFront[m][i]);
                if (front != null && (RecordCertificate || stack[i] != null))
                    front[i] = (int[])winding.Clone();
                foreach (int m in touched)
                    if (ExactWinding[m] && (winding[m] < 0 || winding[m] > 1))
                        outsideZeroOne[m] = true;
                bool inFront = inside(winding, touched);
                foreach (int m in openInputs) {
                    mine[m] = ot.Mesh == m;
                    if (stack[i] != null)
                        foreach (int ti in stack[i])
                            mine[m] |= arr.Triangles[ti].Mesh == m;
                    zeroFront[m] = winding[m] > 0 ? insideWith(m, 0) : inFront;
                    if (mine[m] && matters[m] == false)
                        matters[m] = insideWith(m, 0) != insideWith(m, 1);
                }
                // back side: crossing the stack from the back to the front changes the winding number of a
                // mesh by -1 for each of its triangles oriented like the piece, +1 for opposite ones
                // (a sheet's entry is the label of the cell on each side, not a count of crossings)
                if (stack[i] == null) {
                    if (sheetRole == null || sheetRole[ot.Mesh] == false)
                        add(ot.Mesh, 1);
                } else {
                    var src = arr.Triangles[ot.Source];
                    foreach (int ti in stack[i]) {
                        var U = arr.Triangles[ti];
                        if (sheetRole != null && sheetRole[U.Mesh])
                            continue;
                        if (RegionClipping && region_listed_before(stack[i], ti))
                            continue;
                        int dot = ExactLimbSigns.Dot(src.NX, src.NY, src.NZ, U.NX, U.NY, U.NZ);
                        add(U.Mesh, (dot > 0) ? 1 : -1);
                    }
                }
                if (sheetFront != null)
                    for (int m = 0; m < nm; ++m)
                        if (sheetFront[m] != null && sheetFront[m][i] != sheetBack[m][i])
                            add(m, sheetBack[m][i] - sheetFront[m][i]);
                foreach (int m in touched)
                    if (ExactWinding[m] && (winding[m] < 0 || winding[m] > 1))
                        outsideZeroOne[m] = true;
                bool inBack = inside(winding, touched);
                keep[i] = inFront != inBack;
                flip[i] = inFront;
                foreach (int m in openInputs) {
                    bool zeroBack = winding[m] > 0 ? insideWith(m, 0) : inBack;
                    if (mine[m] && matters[m] == false)
                        matters[m] = insideWith(m, 0) != insideWith(m, 1);
                    // (with the input enclosing nothing the piece is kept where the two sides differ. Its facing cannot be the only
                    // change: each built-in operation is monotone in every winding number, so if the piece is kept both ways,
                    // taking m as 0 moves the two sides the same way and they cannot swap)
                    if ((zeroFront[m] != zeroBack) != keep[i])
                        effect[m] = true;
                }
                foreach (int m in touched) {
                    winding[m] = 0;
                    isTouched[m] = false;
                }
                touched.Clear();
            }
            // (published by Compute with Status Success only: a run that fails or throws after this leaves the list empty)
            classifiedWithoutEffect = new List<int>();
            foreach (int m in openInputs)
                if (matters[m] && effect[m] == false)
                    classifiedWithoutEffect.Add(m);
            CertificateFront = front;
            WindingOutsideZeroOneOfInput = outsideZeroOne;
            steps.LapMicroseconds("classification.decisions");
        }

        // The label of the cell in front of and behind every representative piece, per sheet (null for the other meshes): 0 outside the tool,
        // 1 inside it; 0 where the side is not in the first mesh's interior (the winding of the first mesh is 0 there and decides alone).
        // For each sheet its own pass (the other sheets' pieces are not walls of its cells): the pieces of the first mesh's boundary (where the
        // sign of its winding number changes) and the sheet's pieces that touch the first mesh's solid (a winding number above 0 on a side)
        // are the included pieces; ExactMeshCells joins their sides around the edges into local cells; the sheet's pieces mark the cell in front
        // of them 0 and the one behind them 1. Where that fails, SheetReason and the witness fields are set.
        [MethodImpl(JitHints.Optimize)]
        void label_sheets(List<ExactMeshArrangement.OutputTriangle> output, List<int>[] stack, bool[] representative, Func<int, int> find, int[][] patchWinding,
            out sbyte[][] front, out sbyte[][] back)
        {
            int n = output.Count, nm = arr.Meshes.Count;
            front = new sbyte[nm][];
            back = new sbyte[nm][];
            // the winding number of the first mesh on both sides of each representative piece (exact, the closed meshes' windings of classify)
            var wf = new int[n];
            var wb = new int[n];
            for (int i = 0; i < n; ++i) {
                if (representative[i] == false)
                    continue;
                int[] w = patchWinding[find(i)];
                int f = 0;
                for (int k = 0; k < w.Length; k += 2)
                    if (w[k] == 0)
                        f += w[k + 1];
                wf[i] = f;
                var ot = output[i];
                int b = f;
                if (stack[i] == null) {
                    if (ot.Mesh == 0)
                        b += 1;
                } else {
                    var src = arr.Triangles[ot.Source];
                    foreach (int ti in stack[i]) {
                        var U = arr.Triangles[ti];
                        if (U.Mesh != 0)
                            continue;
                        if (RegionClipping && region_listed_before(stack[i], ti))
                            continue;
                        int dot = ExactLimbSigns.Dot(src.NX, src.NY, src.NZ, U.NX, U.NY, U.NZ);
                        b += (dot > 0) ? 1 : -1;
                    }
                }
                wb[i] = b;
            }
            ExactMeshCells.Labelling bestLab = null;
            int bestPriority = 0, bestSheet = 0;
            List<int> bestPiece = null;
            List<Index3i> bestTris = null;
            ExactMeshCells bestCells = null;
            for (int s = 1; s < nm; ++s) {
                if (sheetRole[s] == false)
                    continue;
                var piece = new List<int>();            // the included pieces (output indices, ascending)
                var tris = new List<Index3i>();
                var boundary = new List<bool>();
                var transparent = new List<bool>();
                var onSheet = new List<List<int>>();    // per included piece, the sheet's input triangles in its stack
                for (int i = 0; i < n; ++i) {
                    if (representative[i] == false)
                        continue;
                    var ot = output[i];
                    List<int> sheetTris = null;
                    if (stack[i] == null) {
                        if (ot.Mesh == s)
                            sheetTris = new List<int>() { ot.Source };
                    } else {
                        foreach (int ti in stack[i])
                            if (arr.Triangles[ti].Mesh == s)
                                (sheetTris ?? (sheetTris = new List<int>())).Add(ti);
                    }
                    // (a piece with no side in the first mesh's interior is outside it and decided by the first mesh alone)
                    if (wf[i] <= 0 && wb[i] <= 0)
                        continue;
                    bool wall = (wf[i] > 0) != (wb[i] > 0);
                    piece.Add(i);
                    tris.Add(new Index3i(ot.A, ot.B, ot.C));
                    boundary.Add(wall);
                    onSheet.Add(sheetTris);
                    // (the others inside the first mesh, of other tools or other sheets or of its own overlaps, are no wall of this sheet's cells: their sides are one cell)
                    transparent.Add(wall == false && sheetTris == null);
                }
                int count = piece.Count;
                var interior = new bool[2 * count];
                var mark0 = new int[2 * count];
                var mark1 = new int[2 * count];
                for (int k = 0; k < count; ++k) {
                    int i = piece[k];
                    interior[2 * k] = wf[i] > 0;
                    interior[2 * k + 1] = wb[i] > 0;
                    mark0[2 * k] = mark1[2 * k] = mark0[2 * k + 1] = mark1[2 * k + 1] = -1;
                    if (onSheet[k] == null)
                        continue;
                    var src = arr.Triangles[output[i].Source];
                    foreach (int ti in onSheet[k]) {
                        var U = arr.Triangles[ti];
                        int dot = (ti == output[i].Source) ? 1 : ExactLimbSigns.Dot(src.NX, src.NY, src.NZ, U.NX, U.NY, U.NZ);
                        // the sheet's front is the piece's front for dot > 0: the front is outside the tool (0), the back inside (1)
                        int nf = dot > 0 ? 2 * k : 2 * k + 1, nb = dot > 0 ? 2 * k + 1 : 2 * k;
                        if (mark0[nf] < 0) mark0[nf] = ti;
                        if (mark1[nb] < 0) mark1[nb] = ti;
                    }
                }
                ExactMeshCells cells = ExactMeshCells.Build(arr, tris, boundary.ToArray(), transparent.ToArray());
                ExactMeshCells.Labelling lab = ExactMeshCells.Label(cells, interior, mark0, mark1, SheetUncutSide);
                Counts["sheet_pieces"] = count;
                Counts["sheet_cells"] = cells.CellCount;
                if (lab.Reason == SheetRefusal.None) {
                    // (a sheet that only touches the workpiece, every piece of it on the workpiece's surface (a patch on a face, a full coplanar sheet), has no
                    // piece inside: it separates nothing, its contact marks the whole cell it lies on, and the result would be the workpiece removed or untouched
                    // whatever the cut: refused as an uncut sheet, whatever UncutSide says (decision on #1211, 2026-11-22))
                    int touching = -1;
                    bool separates = false;
                    for (int k = 0; k < count; ++k) {
                        if (onSheet[k] == null)
                            continue;
                        if (boundary[k] == false)
                            separates = true;
                        else if (touching < 0)
                            touching = k;
                    }
                    if (separates == false && touching >= 0) {
                        var touch = new ExactMeshCells.Labelling { Reason = SheetRefusal.UncutComponents, Label = lab.Label, Piece = touching, MarkTriangle0 = onSheet[touching][0] };
                        for (int c = 0; c < cells.CellCount; ++c)
                            for (int node = 0; node < 2 * count; ++node)
                                if (cells.Cell[node] == c && interior[node]) {
                                    ++touch.UncutCells;
                                    break;
                                }
                        lab = touch;
                    }
                }
                if (lab.Reason != SheetRefusal.None) {
                    // (the refusal that names the sheet's own fault first: a free edge, then the two marks, then an unmarked part; a part that is
                    // unmarked in one sheet's pass may be another sheet's patch with a free edge, which its own pass names)
                    int priority = lab.Reason == SheetRefusal.RimInsideWorkpiece ? 0 : (lab.Reason == SheetRefusal.SidesInconsistent || lab.Reason == SheetRefusal.FloatingComponent) ? 1 : 2;
                    if (bestLab == null || priority < bestPriority) {
                        bestLab = lab; bestPriority = priority; bestSheet = s; bestPiece = piece; bestTris = tris; bestCells = cells;
                    }
                    if (priority == 0)
                        break;
                    continue;
                }
                front[s] = new sbyte[n];
                back[s] = new sbyte[n];
                for (int k = 0; k < count; ++k) {
                    front[s][piece[k]] = lab.Label[2 * k];
                    back[s][piece[k]] = lab.Label[2 * k + 1];
                }
            }
            if (bestLab != null) {
                ExactMeshCells.Labelling lab = bestLab;
                int s = bestSheet;
                SheetReason = lab.Reason;
                SheetWitnessMesh = s;
                SheetConflictingCells = lab.ConflictingCells;
                SheetUncutCells = lab.UncutCells;
                ExactMeshArrangement.OutputTriangle w = output[bestPiece[lab.Piece]];
                switch (lab.Reason) {
                    case SheetRefusal.RimInsideWorkpiece: {
                        Index3i t = bestTris[lab.Piece];
                        int e = lab.Corner;
                        int u = e == 0 ? t.a : e == 1 ? t.b : t.c;
                        SheetWitnessPoint = arr.ToInputVector(arr.Exact(u));
                        SheetWitnessTriangle = (w.Mesh == s) ? arr.Triangles[w.Source].Tid : -1;
                        SheetError = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "a free edge of sheet {0} lies inside the workpiece, near ({1:R}, {2:R}, {3:R}); it does not separate", new object[] { s, SheetWitnessPoint.x, SheetWitnessPoint.y, SheetWitnessPoint.z });
                        break;
                    }
                    case SheetRefusal.SidesInconsistent:
                        SheetWitnessTriangle = arr.Triangles[lab.MarkTriangle0].Tid;
                        SheetWitnessTriangle2 = arr.Triangles[lab.MarkTriangle1].Tid;
                        SheetError = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0} cell(s) of the workpiece are in front of one piece of sheet {1} and behind another, eg triangles {2} (in front of it) and {3} (behind it)", new object[] { lab.ConflictingCells, s, SheetWitnessTriangle, SheetWitnessTriangle2 });
                        break;
                    case SheetRefusal.FloatingComponent:
                        SheetWitnessTriangle = lab.MarkTriangle0 >= 0 ? arr.Triangles[lab.MarkTriangle0].Tid : arr.Triangles[lab.MarkTriangle1].Tid;
                        SheetConflictingCells = lab.FloatingCells;
                        SheetError = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0} part(s) of sheet {1} float inside the workpiece with no edge in common with its surface or with a part that has one, eg at triangle {2}: their side cannot be decided without the nesting of the shells", new object[] { lab.FloatingCells, s, SheetWitnessTriangle });
                        break;
                    case SheetRefusal.UncutComponents when lab.MarkTriangle0 >= 0:
                        SheetWitnessTriangle = arr.Triangles[lab.MarkTriangle0].Tid;
                        SheetError = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "sheet {0} only touches the surface of the workpiece (no piece of it lies inside, eg triangle {1} on a face): it separates nothing, whatever UncutSide says", new object[] { s, SheetWitnessTriangle });
                        break;
                    default:
                        SheetWitnessTriangle = (w.Mesh == 0) ? arr.Triangles[w.Source].Tid : -1;
                        SheetError = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0} cell(s) of the workpiece are not touched by sheet {1} (UncutSide: {2}, shells of the workpiece: {3}); a triangle of one: {4}", new object[] { lab.UncutCells, s, SheetUncutSide, bestCells.ShellCount, SheetWitnessTriangle });
                        break;
                }

            }
        }

        // the stack of piece ot (null if its source has no coplanar triangles that contain it), and whether the
        // piece is output from it (its source is the stack's first triangle); boxes: coplanar_boxes
        // (#1047: a coplanar triangle whose box misses the piece's box cannot contain the piece's centroid, which lies in
        // the piece; the exact test and the centroid only where a box meets it, the same stack in the same order)
        [MethodImpl(JitHints.Optimize)]
        bool coplanar_stack(ExactMeshArrangement.OutputTriangle ot, double[] boxes, out List<int> stack)
        {
            stack = null;
            var src = arr.Triangles[ot.Source];
            if (arr.IsOnActiveCoplanarPlane(ot.Source)) {
                double sx0, sy0, sz0, sx1, sy1, sz1;
                piece_box(ot, out sx0, out sy0, out sz0, out sx1, out sy1, out sz1);
                int sc = centroid(ot);
                var cands = new List<int>(8);
                arr.QueryActiveCoplanarPartners(ot.Source, sc, sx0, sy0, sz0, sx1, sy1, sz1, cands);
                bool sFilter = CoplanarBoxFilter && boxes != null;
                foreach (int ui in src.Coplanar) {
                    if (sFilter && boxes_meet(boxes, ui, sx0, sy0, sz0, sx1, sy1, sz1) == false)
                        continue;
                    cands.Add(ui);
                }
                if (cands.Count == 0)
                    return true;
                if (cands.Count > 1)
                    ExactMeshArrangement.MergeSortInts(cands, new int[cands.Count], 0, cands.Count);
                bool sRep = true;
                long sTests = 0;
                int prev = -1;
                for (int i = 0; i < cands.Count; ++i) {
                    int ui = cands[i];
                    if (ui == prev || ui == ot.Source)
                        continue;
                    prev = ui;
                    ++sTests;
                    if (inside_coplanar(src, arr.Triangles[ui], sc)) {
                        if (stack == null)
                            stack = new List<int>() { ot.Source };
                        stack.Add(ui);
                        if (ui < ot.Source)
                            sRep = false;
                    }
                }
                System.Threading.Interlocked.Add(ref coplanarTests, sTests);
                return sRep;
            }
            if (src.Coplanar.Count == 0)
                return true;
            double x0 = 0, y0 = 0, z0 = 0, x1 = 0, y1 = 0, z1 = 0;
            bool filter = CoplanarBoxFilter;
            if (filter) {
                piece_box(ot, out x0, out y0, out z0, out x1, out y1, out z1);
                bool any = false;
                foreach (int ui in src.Coplanar)
                    if (boxes_meet(boxes, ui, x0, y0, z0, x1, y1, z1)) {
                        any = true;
                        break;
                    }
                if (any == false)
                    return true;
            }
            bool representative = true;
            int c = centroid(ot);
            long tests = 0;
            foreach (int ui in src.Coplanar) {
                if (filter && boxes_meet(boxes, ui, x0, y0, z0, x1, y1, z1) == false)
                    continue;
                ++tests;
                if (inside_coplanar(src, arr.Triangles[ui], c)) {
                    if (stack == null)
                        stack = new List<int>() { ot.Source };
                    stack.Add(ui);
                    if (ui < ot.Source)
                        representative = false;
                }
            }
            System.Threading.Interlocked.Add(ref coplanarTests, tests);
            return representative;
        }

        // RegionClipping: the stack lists every input triangle that contains the piece's centroid; a centroid on a flat edge of a region is in two
        // triangles of it, which are one member (one crossing of the stack): true if an earlier entry of the stack is in the region of triangle ti
        // (the source, the first entry, stands for its own region)
        bool region_listed_before(List<int> stack, int ti)
        {
            int r = arr.RegionKey(ti);
            foreach (int x in stack) {
                if (x == ti)
                    return false;
                if (arr.RegionKey(x) == r)
                    return true;
            }
            return false;
        }

        // #1630: the runs of pieces (start, end, as pairs in the list) of the input triangles that are walked: the pieces of a source are consecutive in the output,
        // and the arrangement kept the edge planes of its edges (RecordEdgeLines: it has at least CoplanarWalkMinCoplanar coplanar triangles)
        List<int> walked_sources(List<ExactMeshArrangement.OutputTriangle> output)
        {
            var runs = new List<int>();
            int n = output.Count;
            for (int s = 0; s < n; ) {
                int e = s + 1, source = output[s].Source;
                while (e < n && output[e].Source == source)
                    ++e;
                var src = arr.Triangles[source];
                if (e - s >= CoplanarWalkMinPieces && src.Coplanar.Count >= CoplanarWalkMinCoplanar && src.Coplanar.Count > 0 && arr.EdgeLinesOf(source) != null) {
                    runs.Add(s);
                    runs.Add(e);
                }
                s = e;
            }
            return runs;
        }

        /// <summary>
        /// #1630: the coplanar stacks of the pieces output[s .. e) of one input triangle: the first piece by the scan (coplanar_stack), the others from a neighbour across a
        /// shared edge. A coplanar triangle u contains a piece's centroid or not; two pieces that share an edge are on the same side of the boundary of u unless the
        /// edge lies on that boundary (the interiors of the two pieces and the edge's relative interior do not meet it: every segment of the boundary of u inside the
        /// source is a constraint of the triangulation, and an edge of a piece is on it only if it is a part of a constraint segment, and then the arrangement has
        /// recorded the edge plane of u for the edge), so the stack of the neighbour is the stack of the piece with the triangles whose edge planes are recorded for
        /// the edge tested again at the new centroid. The lists are built in ascending order as the scan builds them.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        void coplanar_walk(List<ExactMeshArrangement.OutputTriangle> output, int s, int e, double[] boxes, bool[] representative, List<int>[] stack)
        {
            int count = e - s, source = output[s].Source;
            var src = arr.Triangles[source];
            Dictionary<long, int[]> lines = arr.EdgeLinesOf(source);
            // the neighbours of each piece across its three edges (-1: none), and the key of the edge
            var neighbour = new int[3 * count];
            var edgeKey = new long[3 * count];
            var open = new Dictionary<long, int>(3 * count, EdgeKeyComparer.Instance);
            for (int i = 0; i < count; ++i) {
                ExactMeshArrangement.OutputTriangle ot = output[s + i];
                for (int k = 0; k < 3; ++k) {
                    int a = k == 0 ? ot.A : k == 1 ? ot.B : ot.C, b = k == 0 ? ot.B : k == 1 ? ot.C : ot.A;
                    long key = ExactMeshArrangement.EdgeKey(a, b);
                    int slot = 3 * i + k, other;
                    neighbour[slot] = -1;
                    edgeKey[slot] = key;
                    if (open.TryGetValue(key, out other)) {
                        neighbour[slot] = other / 3;
                        neighbour[other] = i;
                    }
                    else
                        open[key] = slot;
                }
            }
            representative[s] = coplanar_stack(output[s], boxes, out stack[s]);
            var seen = new bool[count];
            var queue = new int[count];
            int head = 0, tail = 0;
            queue[tail++] = 0;
            seen[0] = true;
            long tests = 0;
            var members = new int[0];
            while (head < tail) {
                int p = queue[head++];
                for (int k = 0; k < 3; ++k) {
                    int q = neighbour[3 * p + k];
                    if (q < 0 || seen[q])
                        continue;
                    seen[q] = true;
                    queue[tail++] = q;
                    List<int> sp = stack[s + p];
                    int[] planes;
                    lines.TryGetValue(edgeKey[3 * p + k], out planes);
                    if (planes == null) {
                        // (no coplanar triangle has this edge on its boundary: the same side of every one of them)
                        List<int> copy = null;
                        if (sp != null) {
                            copy = new List<int>(sp.Count);
                            for (int m = 0; m < sp.Count; ++m)
                                copy.Add(sp[m]);
                        }
                        stack[s + q] = copy;
                        representative[s + q] = representative[s + p];
                        continue;
                    }
                    int c = centroid(output[s + q]);
                    // (the members of p's stack after the source, in ascending order, then the changes)
                    int size = sp == null ? 0 : sp.Count - 1;
                    if (members.Length < size + planes.Length)
                        members = new int[size + planes.Length];
                    for (int m = 0; m < size; ++m)
                        members[m] = sp[m + 1];
                    foreach (int ui in planes) {
                        // (a recorded plane is the edge plane of a clipped edge of u, so u is in src.Coplanar: clip_into adds it to the source's list whenever it adds a segment)
                        ++tests;
                        bool inside = inside_coplanar(src, arr.Triangles[ui], c);
                        int at = 0;
                        while (at < size && members[at] < ui)
                            ++at;
                        bool present = at < size && members[at] == ui;
                        if (inside && present == false) {
                            for (int m = size; m > at; --m)
                                members[m] = members[m - 1];
                            members[at] = ui;
                            ++size;
                        }
                        else if (inside == false && present) {
                            for (int m = at; m + 1 < size; ++m)
                                members[m] = members[m + 1];
                            --size;
                        }
                    }
                    if (size == 0) {
                        stack[s + q] = null;
                        representative[s + q] = true;
                    }
                    else {
                        var list = new List<int>(size + 1);
                        list.Add(source);
                        for (int m = 0; m < size; ++m)
                            list.Add(members[m]);
                        stack[s + q] = list;
                        representative[s + q] = members[0] > source;
                    }
                }
            }
            System.Threading.Interlocked.Add(ref coplanarTests, tests);
        }

        // #1047: per input triangle that has coplanar triangles (6 entries each: min x, y, z, max x, y, z; NaN for the others),
        // a box in grid coordinates that contains its exact corners, so the closed triangle; null where no triangle has
        // coplanar triangles (then coplanar_stack reads none). Serial: one pass over the triangles, cheap against the pieces
        [MethodImpl(JitHints.Optimize)]
        double[] coplanar_boxes()
        {
            int nt = arr.Triangles.Count;
            bool any = false;
            for (int t = 0; t < nt && any == false; ++t)
                any = arr.Triangles[t].Coplanar.Count > 0;
            if (any == false)
                return null;
            var boxes = new double[6 * nt];
            for (int t = 0; t < nt; ++t) {
                var T = arr.Triangles[t];
                if (T.Coplanar.Count == 0) {
                    for (int k = 0; k < 6; ++k)
                        boxes[6 * t + k] = double.NaN;
                    continue;
                }
                double x0, y0, z0, x1, y1, z1;
                points_box(T.Corners[0], T.Corners[1], T.Corners[2], out x0, out y0, out z0, out x1, out y1, out z1);
                boxes[6 * t] = x0; boxes[6 * t + 1] = y0; boxes[6 * t + 2] = z0;
                boxes[6 * t + 3] = x1; boxes[6 * t + 4] = y1; boxes[6 * t + 5] = z1;
            }
            return boxes;
        }

        // a box in grid coordinates that contains piece ot (its exact corners, so the closed triangle and its centroid)
        [MethodImpl(JitHints.Optimize)]
        void piece_box(ExactMeshArrangement.OutputTriangle ot, out double x0, out double y0, out double z0, out double x1, out double y1, out double z1)
        {
            points_box(ot.A, ot.B, ot.C, out x0, out y0, out z0, out x1, out y1, out z1);
        }

        // the box of the exact points a, b, c from their approximations and error bounds per coordinate (ApproxError), widened
        // so that the rounding of the bounds' sums cannot move them inside (a margin of 1e-9 of the error and 1e-14 of the
        // coordinate, far above the rounding of one subtraction, 2^-53 of the result); NaN coordinates (none in an
        // arrangement) make every comparison with the box false, which boxes_meet reads as meeting
        [MethodImpl(JitHints.Optimize)]
        void points_box(int a, int b, int c, out double x0, out double y0, out double z0, out double x1, out double y1, out double z1)
        {
            x0 = y0 = z0 = double.PositiveInfinity;
            x1 = y1 = z1 = double.NegativeInfinity;
            for (int k = 0; k < 3; ++k) {
                int id = k == 0 ? a : k == 1 ? b : c;
                Vector3d v = arr.Approx(id);
                double e = arr.ApproxError(id), lo, hi;
                widened(v.x, e, out lo, out hi); x0 = MathUtil.MinExact(x0, lo); x1 = MathUtil.MaxExact(x1, hi);
                widened(v.y, e, out lo, out hi); y0 = MathUtil.MinExact(y0, lo); y1 = MathUtil.MaxExact(y1, hi);
                widened(v.z, e, out lo, out hi); z0 = MathUtil.MinExact(z0, lo); z1 = MathUtil.MaxExact(z1, hi);
            }
        }

        // an interval [lo, hi] of doubles that contains [v - e, v + e] exactly (v a coordinate's approximation, e its error
        // bound): the bound and the coordinate widened by 1e-9 e + 1e-14 |v| + 1e-300, more than the rounding of the sums
        // (at most 2^-53 of their magnitude); NaN or infinite inputs give a NaN or infinite end (boxes_meet reads NaN as
        // meeting)
        [MethodImpl(JitHints.Optimize)]
        internal static void widened(double v, double e, out double lo, out double hi)
        {
            double m = e * (1 + 1e-9) + 1e-300 + 1e-14 * Math.Abs(v);
            lo = v - m;
            hi = v + m;
        }

        // whether the box of triangle u in boxes (coplanar_boxes) may meet the box (x0..z1): false only where they are
        // separated along an axis (a NaN anywhere gives true)
        [MethodImpl(JitHints.Optimize)]
        static bool boxes_meet(double[] boxes, int u, double x0, double y0, double z0, double x1, double y1, double z1)
        {
            int o = 6 * u;
            return !(boxes[o] > x1 || boxes[o + 3] < x0 || boxes[o + 1] > y1 || boxes[o + 4] < y0 || boxes[o + 2] > z1 || boxes[o + 5] < z0);
        }

        static readonly int[] noWinding = new int[0];

        // the root of x in the union-find forest parent, without changing it (thread-safe for reading)
        [MethodImpl(JitHints.Optimize)]
        static int find_const(int[] parent, int x)
        {
            while (parent[x] != x)
                x = parent[x];
            return x;
        }

        // the nonzero winding numbers (pairs mesh, winding number) in front of piece i (a patch's first
        // representative piece) with its stack; candidates: a buffer
        [MethodImpl(JitHints.Optimize)]
        int[] patch_winding(int i, List<int> stack, TriangleBoxTree closedTree, List<int> openMeshes, List<int> candidates)
        {
            var ot = arr.Output[i];
            int p = centroid(ot);
            // (no error bound needed: the box corners are input doubles, the map from grid to input
            // coordinates is exact and its rounding to double monotone, so a point in the exact box rounds
            // into the double box; the pad only widens the query, front_winding tests the box exactly)
            // (the exact point and its doubles once per patch, not per candidate mesh)
            var center = new Center(arr.Exact(p));
            center.Input = arr.ToInputVector(center.P);
            Vector3d pv = center.Input;
            double pad = 1e-9 * (Math.Abs(pv.x) + Math.Abs(pv.y) + Math.Abs(pv.z)) + 1e-300;
            candidates.Clear();
            closedTree.Query(new AxisAlignedBox3d(pv - pad * Vector3d.One, pv + pad * Vector3d.One), candidates);
            // (only the closed meshes from the tree: an open mesh's box there is empty, but an infinite pad (coordinates near
            // 1e308) meets it too; the open meshes are evaluated on their own path, per piece, or by the caller's list)
            for (int k = candidates.Count - 1; k >= 0; --k)
                if (ExactWinding[candidates[k]] == false)
                    candidates.RemoveAt(k);
            candidates.AddRange(openMeshes);
            candidates.Sort();
            // (a generator per patch: the patches are evaluated in parallel)
            var rng = new Random(unchecked(Seed + 1000003 * i));
            var sparse = new List<int>();
            foreach (int m in candidates) {
                int wm;
                if (ExactWinding[m]) {
                    wm = front_winding(i, m, arr.Trees[m], rng, stack, center);
                } else {
                    wm = threshold_generalized(front_generalized_winding(i, m, stack));
                }
                if (wm != 0) {
                    sparse.Add(m);
                    sparse.Add(wm);
                }
            }
            return sparse.ToArray();
        }

        // L1: per patch (in the order of firsts) and open mesh (in the order of openMeshes): the thresholded winding number
        // of the patch's first piece where it was evaluated (Antipodal meshes); per open mesh and piece whether that value
        // holds for the piece (Decided); Patch: the patch of each piece (an index into firsts, -1 for none)
        sealed class PatchOpen
        {
            public int[] Patch;
            public int[] First;
            public int[][] Value;
            public bool[][] Decided;
            public bool[] Evaluated;     // per open mesh: on the Antipodal path, so evaluated at the first piece
        }

        const int NotEvaluated = int.MinValue;

        // ---- the rounding of the Biot-Savart bounds (#1350) ----
        // Every bound below is a computed upper bound of a real number: each sum and product is followed by a factor
        // 1 + (n + c) u, with n the roundings of the chain that can make the computed value too small and c the roundings
        // of the factor itself (the product with it, 1 + k u): the derivations are at the factors. u = 2^-53, the unit
        // roundoff; E = 2^-52 bounds the relative error of (double)BigInteger (a truncation or a rounding: below 2^-52).
        const double U = 1.0 / 9007199254740992.0;
        const double E = 2 * U;

        /// <summary>
        /// 1 + k u as a double for an even k below 2^52 (exact: k u = (k / 2) 2^-52 is a multiple of the ulp of 1; an odd k
        /// would round, possibly down). A factor f multiplies a computed value x: fl(x f) &gt;= x f (1 - u), so a factor that
        /// is to bound a chain of n roundings (1 - u)^-n &lt;= 1 + (n + 1) u (+ O(u^2), below the unit of the last place of
        /// k) carries the extra u of its own product: k = n + 1 rounded up to even
        /// </summary>
        internal static double Factor(int k)
        {
            return 1 + k * U;
        }

        /// <summary> the most terms the sum lemma of SumTermsFactor covers </summary>
        internal const int MaxSumTerms = 1 << 26;

        /// <summary>
        /// The factor of a Biot-Savart sum of at most m terms (#1350). Each term is far_term(l, c, d) = min(l / (4 pi d^2),
        /// c / (2 pi d)) for a distance d that is at most the true one (the slack, below) and a length that is at least the
        /// true one (Lengths), so the true term is at most the computed one times 1 / (1 - u)^3 (the first quotient: q =
        /// ((4 pi) d) d rounds twice, fl(pi) &lt; pi only helps, l / q once; the second: (2 pi) d once, the quotient
        /// once; the minimum of the two is below both) =: 1 + 3u + O(u^2). A left-to-right sum of m non-negative computed
        /// values has at most m - 1 roundings, so S &lt;= S_c / (1 - u)^(m-1); for x = (m - 1) u / (1 - u) &lt;= 1 this is
        /// at most exp(x) &lt;= 1 + x + x^2, with x &lt;= (m - 1) u (1 + 2u) and x^2 &lt;= 2^-27 (m - 1) u (x &lt;= 2^-27, so first order in u), so &lt;= 1 + (m - 1) u (1 + 2u + 2^-27) &lt;= 1 + (m - 0.5) u for
        /// m &lt;= 2^26 (the lemma needs it: (m - 1) u / (1 - u) stays below 2^-27). With the terms: S_true &lt;= S_c (1 +
        /// (m + 2.5001) u); the product S_c f rounds down by at most u more: f = 1 + (m + 3.5002) u, rounded up to the even
        /// k = m + 4 + (m mod 2) (n = m + 3 roundings of the chain, c = 1 + 1 for the product and the odd-k case; the
        /// 0.0002 u stands for the second-order terms, at most 3 m u^2 = 2^-27 u). The sums over the segments of one
        /// boundary (the far part of a cluster and the near terms, or all terms, or the single Total term whose sum of
        /// lengths has m - 1 roundings) have at most m = the segment count terms, so one factor covers all of them. For
        /// m &gt; 2^26 the lemma does not hold: +infinity (every bound that uses it is then +infinity, the existing "not
        /// crossed" value: the patch is evaluated piece by piece)
        /// </summary>
        internal static double SumTermsFactor(long m)
        {
            if (m > MaxSumTerms)
                return double.PositiveInfinity;
            long k = m + 4 + (m & 1);
            return Factor((int)k);
        }

        // the sum bound g (raw: a sum of far terms) times the boundary's factor; +infinity (also for g = 0, where infinity * 0
        // would be NaN) where the factor is
        internal static double sum_bound(double g, BoundaryBound b)
        {
            // (a factor below 1, or NaN: not set by boundary_bound, never a bound; above double.MaxValue: infinite)
            return b.SumFactor >= 1 && b.SumFactor <= double.MaxValue ? g * b.SumFactor : double.PositiveInfinity;
        }

        // L1: the boundary of an Antipodal mesh for the bound (grid coordinates): segment boxes and lengths, their box,
        // the total length and the coordinates' size; SumFactor: the factor of the sums over its segments (SumTermsFactor)
        internal sealed class BoundaryBound
        {
            public double[] Boxes, Lengths, All;
            public double Total, Size, SumFactor;
        }

        /// <summary>
        /// L1 (docs/design/EXACT_BOOLEAN_TAIL_55928.md, section 2). For a patch (pieces of one mesh joined across edges
        /// that are not on intersection curves, without coplanar stacks) and an open mesh M on the Antipodal path:
        /// - off M, the gradient of M's generalized winding number w is the Biot-Savart field of M's boundary: at a point
        ///   at distance at least d from the box of a boundary segment s, the field of s is at most
        ///   min(|s| / (4 pi d^2), 1 / (2 pi d)); summed over the segments, G(p) bounds |grad w| on the box of piece p;
        /// - a path from the first piece's centroid runs through the pieces of the patch (a centroid, the midpoint of the
        ///   shared edge, the next centroid; just in front of the pieces, where no sheet of M crosses: the edges between
        ///   them are not on intersection curves), each part inside one piece; along it w changes by at most
        ///   acc(q) = the sum over the path's pieces p of G(p) diam(p), each piece counted on entering and on leaving
        ///   (shortest such sums by Dijkstra over the patch, from the first piece);
        /// - where the first piece's value w0 (bound e0, neither snapped nor undecided) is farther than
        ///   margin = |w0 - half| - e0 - 2e-6 > acc(q) from the nearest half-integer, the true w at q is farther than 2e-6
        ///   from every half-integer, and q's own evaluation (bound at most 1e-6) gives the same threshold as w0.
        /// A piece whose box comes within 1e-3 of the coordinates' size of a segment is not crossed (its evaluation there
        /// can be undecided); it is evaluated per piece. Deterministic: per patch independent and serial (the heap orders ties
        /// by piece index); the first piece's values are those open_winding computes for it.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        PatchOpen open_winding_per_patch(List<int> firsts, List<int>[] stack, List<int> openMeshes, int[] parent, bool[] representative, List<long> joins)
        {
            List<ExactMeshArrangement.OutputTriangle> output = arr.Output;
            int n = output.Count, np = firsts.Count, no = openMeshes.Count;
            var po = new PatchOpen() { Patch = new int[n], First = firsts.ToArray(), Value = new int[np][], Decided = new bool[no][], Evaluated = new bool[no] };
            var bb = new BoundaryBound[no];
            for (int j = 0; j < no; ++j) {
                po.Evaluated[j] = antipodalSegments.ContainsKey(openMeshes[j]);
                if (po.Evaluated[j]) {
                    po.Decided[j] = new bool[n];
                    bb[j] = boundary_bound(antipodalSegments[openMeshes[j]]);
                }
            }
            var index = new Dictionary<int, int>(np);
            for (int k = 0; k < np; ++k)
                index[find_const(parent, firsts[k])] = k;
            for (int i = 0; i < n; ++i) {
                int k;
                po.Patch[i] = (representative[i] && stack[i] == null && index.TryGetValue(find_const(parent, i), out k)) ? k : -1;
            }
            // the adjacency of the pieces (both directions, in the order of joins)
            var start = new int[n + 1];
            if (joins != null)
                foreach (long e in joins) {
                    start[(int)(e >> 32) + 1]++;
                    start[(int)(uint)e + 1]++;
                }
            for (int i = 0; i < n; ++i)
                start[i + 1] += start[i];
            var adj = new int[start[n]];
            var fill = new int[n];
            if (joins != null)
                foreach (long e in joins) {
                    int x = (int)(e >> 32), y = (int)(uint)e;
                    adj[start[x] + fill[x]++] = y;
                    adj[start[y] + fill[y]++] = x;
                }
            long decided = 0, saved = 0;
            gParallel.ForRange(np, () => new PatchSearch(), (k, ws) => {
                if (Cancellation.IsCancellationRequested)
                    return;
                int i = po.First[k];
                po.Value[k] = new int[no];
                Center center = null;
                for (int j = 0; j < no; ++j) {
                    po.Value[k][j] = NotEvaluated;
                    if (po.Evaluated[j] == false || po.Patch[i] != k)
                        continue;
                    if (center == null) {
                        center = new Center(centroid_point(output[i], false));
                        center.Input = arr.ToInputVector(center.P);
                    }
                    double bound;
                    double w = antipodal_front_winding(i, openMeshes[j], stack[i], antipodalSegments[openMeshes[j]], center, out bound);
                    po.Value[k][j] = threshold_generalized(w);
                    if (bound < 0)
                        continue;
                    double margin = Math.Abs(w - (Math.Floor(w) + 0.5)) - bound - 2e-6;
                    int got = search(ws, k, i, margin, po.Patch, start, adj, bb[j], po.Decided[j]);
                    if (got > 0) {
                        System.Threading.Interlocked.Increment(ref decided);
                        System.Threading.Interlocked.Add(ref saved, got);
                    }
                }
            });
            perPatchDecided = decided;
            perPatchSaved = saved;
            return po;
        }

        // the work space of one worker's searches: the heap and the sums of the pieces reached
        sealed class PatchSearch
        {
            public readonly List<long> Heap = new List<long>();
            public readonly List<double> HeapKey = new List<double>();
            public readonly Dictionary<int, double> Acc = new Dictionary<int, double>();
            public readonly Dictionary<int, double> Cost = new Dictionary<int, double>();
        }

        // L1: Dijkstra from the first piece i over the pieces of patch k by acc (each piece's G diam on entering and on
        // leaving), every piece reached with acc below margin decided (the first piece excluded: its value is its own);
        // returns how many
        [MethodImpl(JitHints.Optimize)]
        int search(PatchSearch ws, int k, int first, double margin, int[] patch, int[] start, int[] adj, BoundaryBound b, bool[] decided)
        {
            if (!(margin > 0))
                return 0;
            ws.Acc.Clear(); ws.Cost.Clear(); ws.Heap.Clear(); ws.HeapKey.Clear();
            double c0 = piece_cost(first, b, ws.Cost);
            if (double.IsInfinity(c0))
                return 0;
            ws.Acc[first] = 0;
            heap_push(ws, 0, first);
            int count = 0;
            while (ws.Heap.Count > 0) {
                double a; int p;
                heap_pop(ws, out a, out p);
                if (ws.Acc[p] < a)
                    continue;
                if (p != first && decided[p] == false) {
                    decided[p] = true;
                    count++;
                }
                double cp = piece_cost(p, b, ws.Cost);
                for (int e = start[p]; e < start[p + 1]; ++e) {
                    int q = adj[e];
                    if (patch[q] != k)
                        continue;
                    double cq = piece_cost(q, b, ws.Cost);
                    // (the sum of three non-negative values rounds twice, so the true sum is at most the computed one times
                    // (1 + 2.0001u) = 1 + 2.2e-16; the factor 1 + 1e-12 is 4500 times that and is kept, not derived: it also
                    // keeps the decisions as they were, #1350)
                    double aq = (a + cp + cq) * (1 + 1e-12);
                    if (!(aq < margin))
                        continue;
                    double old;
                    if (ws.Acc.TryGetValue(q, out old) && old <= aq)
                        continue;
                    ws.Acc[q] = aq;
                    heap_push(ws, aq, q);
                }
            }
            return count;
        }

        // G(p) diam(p) of piece p (grid coordinates; the corners' approximations widened by their error bounds), cached;
        // +infinity where p's box comes within 1e-3 of the coordinates' size of a segment
        [MethodImpl(JitHints.Optimize)]
        double piece_cost(int p, BoundaryBound b, Dictionary<int, double> cache)
        {
            double cost;
            if (cache.TryGetValue(p, out cost))
                return cost;
            var ot = arr.Output[p];
            var box = new double[6];
            double diam = 0;
            Vector3d pa = arr.Approx(ot.A), pb = arr.Approx(ot.B), pc = arr.Approx(ot.C);
            double err = arr.ApproxError(ot.A) + arr.ApproxError(ot.B) + arr.ApproxError(ot.C);
            for (int q = 0; q < 3; ++q) {
                box[q] = MathUtil.MinExact(pa[q], MathUtil.MinExact(pb[q], pc[q])) - err;
                box[q + 3] = MathUtil.MaxExact(pa[q], MathUtil.MaxExact(pb[q], pc[q])) + err;
            }
            diam = piece_diameter(pa, pb, pc, err);
            double s = b.Size;
            for (int q = 0; q < 6; ++q)
                s = MathUtil.MaxExact(s, 3 * Math.Abs(box[q]));
            double near = 1e-3 * s, slack = 1e-12 * s;
            double d = box_distance(box, 0, b.All, 0) - slack;
            double g;
            if (d >= near) {
                int ns = b.Lengths.Length;
                g = far_term(b.Total, ns, d);
            } else {
                g = 0;
                for (int t = 0; t < b.Lengths.Length && double.IsInfinity(g) == false; ++t) {
                    double dt = box_distance(box, 0, b.Boxes, 6 * t) - slack;
                    g = dt >= near ? g + far_term(b.Lengths[t], 1, dt) : double.PositiveInfinity;
                }
            }
            cost = sum_bound(g, b) * diam;
            cache[p] = cost;
            return cost;
        }

        /// <summary>
        /// An upper bound of the diameter of a piece (piece_cost): its corners lie within e_i per coordinate of the
        /// approximations pa, pb, pc (ApproxError), err = e_A + e_B + e_C. An edge of the true piece is at most its computed
        /// length (1 + 4u) (Distance, as boundary_bound: n = 4) plus sqrt(3) (e_i + e_j) (the Euclidean norm of two
        /// per-coordinate errors) &lt;= sqrt(3) err, since err &gt;= e_i + e_j (the two roundings of the sum leave err_c &gt;= (1 -
        /// u)^2 err). So 2 err_c &gt;= sqrt(3) (e_i + e_j) 2 / sqrt(3) (1 - u)^2: the margin 2 / sqrt(3) = 1.1547 absorbs the
        /// roundings of err and of the sum below. fl(M + 2 err_c) &gt;= (M + 2 err_c) (1 - u); the cost then takes a product
        /// with G and one more rounding: (1 - u)^3 f &gt;= 1 + 4u needs f &gt;= 1 + 7.0001u, so k = 8 (n = 4, c = 4). The corners
        /// of arr.Approx are not integers, and a subnormal product or difference is rounded by an absolute 0.5 eps: both are
        /// absorbed by the 2e-6 of the margin (a piece is decided only more than 2e-6 from every half-integer). Before: (1 +
        /// 1e-12)
        /// </summary>
        internal static double piece_diameter(Vector3d pa, Vector3d pb, Vector3d pc, double err)
        {
            return (MathUtil.MaxExact(pa.Distance(pb), MathUtil.MaxExact(pb.Distance(pc), pc.Distance(pa))) + 2 * err) * Factor(8);
        }

        internal static BoundaryBound boundary_bound(Vector3d[] g)
        {
            int ns = g.Length / 2;
            var b = new BoundaryBound() { Boxes = new double[6 * ns], Lengths = new double[ns],
                All = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity } };
            for (int t = 0; t < ns; ++t) {
                Vector3d x = g[2 * t], y = g[2 * t + 1];
                for (int q = 0; q < 3; ++q) {
                    b.Boxes[6 * t + q] = MathUtil.MinExact(x[q], y[q]);
                    b.Boxes[6 * t + q + 3] = MathUtil.MaxExact(x[q], y[q]);
                    b.All[q] = MathUtil.MinExact(b.All[q], b.Boxes[6 * t + q]);
                    b.All[q + 3] = MathUtil.MaxExact(b.All[q + 3], b.Boxes[6 * t + q + 3]);
                }
                // The length of the true segment, between the exact grid points X, Y of which x, y are the doubles
                // (antipodal_grid: (double)BigInteger, each coordinate off by less than 2^-52 relative, #1350):
                //   |X - Y| <= |x - y| + |X - x| + |Y - y|,  |X - x| <= E (1 + 3u) |x|_1  (|X_i| <= |x_i| / (1 - E)).
                // |x - y| from Distance: the grid values are integers, so a difference is 0 or at least 1 and its square does
                // not underflow; an overflow gives +infinity (a bound of any length, the term is then limited by the count).
                // The three differences, their squares and the two additions leave the computed square sum at least
                // (1 - u)^5 of the true one, so |x - y| <= D (1 - u)^-3.5 <= D (1 + 4u) (n = 4: the square root halves
                // the 5). R = |x|_1 + |y|_1 rounds 5 times (the deepest term 3): R_true <= R_c (1 + 4u); E R_c is exact
                // (a power of two). The endpoint term E (1 + 3u) R_true <= E R_c (1 + 7.0001u) and D (1 + 4u) are both at most
                // (D + E R_c) (1 + 7.0001u); the sum T = fl(D + E R_c) is at least (D + E R_c) (1 - u), so
                // |X - Y| <= T (1 + 8.0002u), and the product T f rounds down by at most u more: f >= 1 + 9.0003u, the
                // even k = 10 (n = 8, c = 2). Before: D (1 + 1e-15), without the endpoint term
                double dist = x.Distance(y);
                double r = (Math.Abs(x.x) + Math.Abs(x.y) + Math.Abs(x.z)) + (Math.Abs(y.x) + Math.Abs(y.y) + Math.Abs(y.z));
                b.Lengths[t] = (dist + E * r) * Factor(10);
                b.Total += b.Lengths[t];
                b.Size = MathUtil.MaxExact(b.Size, MathUtil.MaxExact(Math.Abs(x.x) + Math.Abs(x.y) + Math.Abs(x.z), Math.Abs(y.x) + Math.Abs(y.y) + Math.Abs(y.z)));
            }
            b.SumFactor = SumTermsFactor(ns);
            return b;
        }

        // a binary min-heap of (key, piece), ties by piece
        static bool heap_less(PatchSearch ws, int x, int y)
        {
            return ws.HeapKey[x] < ws.HeapKey[y] || (ws.HeapKey[x] == ws.HeapKey[y] && ws.Heap[x] < ws.Heap[y]);
        }

        static void heap_push(PatchSearch ws, double key, int p)
        {
            ws.Heap.Add(p); ws.HeapKey.Add(key);
            int c = ws.Heap.Count - 1;
            while (c > 0) {
                int up = (c - 1) / 2;
                if (heap_less(ws, c, up) == false)
                    break;
                heap_swap(ws, c, up);
                c = up;
            }
        }

        static void heap_pop(PatchSearch ws, out double key, out int p)
        {
            key = ws.HeapKey[0]; p = (int)ws.Heap[0];
            int last = ws.Heap.Count - 1;
            heap_swap(ws, 0, last);
            ws.Heap.RemoveAt(last); ws.HeapKey.RemoveAt(last);
            int c = 0;
            while (true) {
                int l = 2 * c + 1, r = l + 1, m = c;
                if (l < ws.Heap.Count && heap_less(ws, l, m)) m = l;
                if (r < ws.Heap.Count && heap_less(ws, r, m)) m = r;
                if (m == c)
                    break;
                heap_swap(ws, c, m);
                c = m;
            }
        }

        static void heap_swap(PatchSearch ws, int x, int y)
        {
            long t = ws.Heap[x]; ws.Heap[x] = ws.Heap[y]; ws.Heap[y] = t;
            double u = ws.HeapKey[x]; ws.HeapKey[x] = ws.HeapKey[y]; ws.HeapKey[y] = u;
        }

        // the distance of two boxes (min x, y, z, max x, y, z at offsets a and b), 0 where they overlap
        internal static double box_distance(double[] x, int a, double[] y, int b)
        {
            double sum = 0;
            for (int q = 0; q < 3; ++q) {
                double gap = MathUtil.MaxExact(0, MathUtil.MaxExact(x[a + q] - y[b + q + 3], y[b + q] - x[a + q + 3]));
                sum += gap * gap;
            }
            // (#719: an overflowed sum of squares would give an infinite distance and far_term a zero bound: then the norm
            // of the gaps without squaring them; an underflowed one gives a smaller distance, which only weakens the bound)
            return sum <= 1e300 ? Math.Sqrt(sum) : box_distance_scaled(x, a, y, b);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static double box_distance_scaled(double[] x, int a, double[] y, int b)
        {
            double g0 = MathUtil.MaxExact(0, MathUtil.MaxExact(x[a] - y[b + 3], y[b] - x[a + 3]));
            double g1 = MathUtil.MaxExact(0, MathUtil.MaxExact(x[a + 1] - y[b + 4], y[b + 1] - x[a + 4]));
            double g2 = MathUtil.MaxExact(0, MathUtil.MaxExact(x[a + 2] - y[b + 5], y[b + 2] - x[a + 5]));
            return scaled_norm(g0, g1, g2);
        }

        /// <summary>
        /// #719: the norm of (x, y, z) without the overflow or underflow of its squares: the vector scaled exactly by
        /// 2^-e, e the exponent of its largest component, the norm of that (rounded as the plain one) scaled back. 0 for
        /// the zero vector, +infinity for an infinite component, NaN for a NaN one. Only the out-of-range paths of the
        /// Antipodal sum and of box_distance call it (not inlined: the callers keep their vectors in registers)
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static double scaled_norm(double x, double y, double z)
        {
            double m = MathUtil.MaxExact(Math.Abs(x), MathUtil.MaxExact(Math.Abs(y), Math.Abs(z)));
            if (m == 0 || double.IsNaN(m) || double.IsInfinity(m))
                return m;           // (Math.Max propagates NaN on every target)
            int e = (int)((BitConverter.DoubleToInt64Bits(m) >> 52) & 0x7FF) - 1023;
            if (e == -1023)
                e = -1022;          // (subnormal: 2^1022 brings it to at least 2^-52)
            double u = ExactPoint3.ScaleB(x, -e), v = ExactPoint3.ScaleB(y, -e), w = ExactPoint3.ScaleB(z, -e);
            return ExactPoint3.ScaleB(Math.Sqrt(u * u + v * v + w * w), e);
        }

        /// <summary>
        /// the Biot-Savart terms of L1 and L2's gradient bounds: min(length / (4 pi d^2), count / (2 pi d)) for a set of
        /// segments of that total length and count at distance at least d. Where 4 pi d^2 is a finite double the old
        /// expression (bit-identical, except a subnormal result, which gets 2 eps added, #1350); where it overflowed (#719: the term became 0, an unsound bound of a gradient that is
        /// not zero) the quotients one at a time, at least the smallest positive double where that underflows (the true
        /// term is below it but not 0), and +infinity where it is not a number (an infinite length or a NaN distance)
        /// </summary>
        internal static double far_term(double length, double count, double d)
        {
            double q = 4 * Math.PI * d * d;
            if (q <= double.MaxValue) {
                double r = MathUtil.MinExact(length / q, count / (2 * Math.PI * d));
                // (#1350: a subnormal quotient is rounded to a multiple of 2^-1074, an absolute error of half of it per
                // division, not the relative u of the SumTermsFactor: the division leaves at most 0.5 eps, the two roundings
                // of q (relative u each, below 2^-1022: 2u 2^-1022 = 1 eps) at most 1 eps, and fl(pi) < pi takes back
                // 0.35u 2^-1022 = 0.18 eps: at most 0.5 + 1 - 0.18 = about 1.33 eps below 2^-1022 (a result of 1.026 eps above the
                // plain quotient is reached, so 1 eps would not do); 2 eps covers it, where the true term is positive, which
                // a quotient that underflowed to 0 would lose: length > 0 and count > 0)
                return r < 2.2250738585072014E-308 && length > 0 && count > 0 ? r + 2 * double.Epsilon : r;
            }
            return far_term_overflow(length, count, d);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static double far_term_overflow(double length, double count, double d)
        {
            double r = MathUtil.MinExact(length / d / d / (4 * Math.PI), count / d / (2 * Math.PI));
            if (double.IsNaN(r))
                return double.PositiveInfinity;
            // (rounded up, so that it bounds the true term: the three roundings of each quotient, relative 2^-53 each in the
            // normal range, absolute half a subnormal ulp each below it; and positive where the true term is, which an
            // underflow to 0 would lose; review of #759)
            // (the factor: the first quotient is three divisions, the second two, the minimum is below both, so the true term
            // is at most r (1 - u)^-3 <= r (1 + 3.0001u); fl(r f) >= r f (1 - u) needs f >= 1 + 4.0002u: k = 6 (n = 3, c = 3;
            // and 4 eps for the subnormal part, as above). Before: (1 + 1e-15))
            return length > 0 || count > 0 ? r * Factor(6) + 4 * double.Epsilon : r;
        }

        // open_winding with L1: the open meshes decided for piece i's patch take the patch's value, the first piece of a
        // patch its values evaluated there; the others as open_winding
        [MethodImpl(JitHints.Optimize)]
        int[] open_winding(int i, List<int> stack, List<int> openMeshes, PatchOpen po, Traced tr)
        {
            List<int> sparse = null;
            Center center = null;
            int k = po != null ? po.Patch[i] : -1;
            for (int j = 0; j < openMeshes.Count; ++j) {
                int m = openMeshes[j];
                int wm;
                if (k >= 0 && po.Value[k] != null && po.Value[k][j] != NotEvaluated && (po.First[k] == i || po.Decided[j][i])) {
                    wm = po.Value[k][j];
                    if (VerifyPerPatchOpenWinding && po.First[k] != i) {
                        int own = threshold_generalized(open_value(i, m, stack, ref center));
                        if (own != wm)
                            System.Threading.Interlocked.Increment(ref PerPatchMismatches);
                    }
                } else if (tr != null && tr.Has[j] != null && tr.Has[j][i]) {
                    wm = tr.Value[j][i];
                } else
                    wm = threshold_generalized(open_value(i, m, stack, ref center));
                if (wm != 0) {
                    if (sparse == null)
                        sparse = new List<int>();
                    sparse.Add(m);
                    sparse.Add(wm);
                }
            }
            return sparse == null ? noWinding : sparse.ToArray();
        }

        // the generalized winding number of open mesh m in front of piece i, as open_winding evaluates it (center: the
        // exact centroid, computed once per piece for the Antipodal meshes)
        double open_value(int i, int m, List<int> stack, ref Center center)
        {
            Vector3d[] segments;
            if (antipodalSegments.TryGetValue(m, out segments)) {
                if (center == null) {
                    center = new Center(centroid_point(arr.Output[i], false));
                    center.Input = arr.ToInputVector(center.P);
                }
                return antipodal_front_winding(i, m, stack, segments, center);
            }
            return front_generalized_winding(i, m, stack);
        }

        // the nonzero thresholded generalized winding numbers of the open meshes in front of piece i (pairs mesh,
        // winding number), as patch_winding takes them
        [MethodImpl(JitHints.Optimize)]
        int[] open_winding(int i, List<int> stack, List<int> openMeshes)
        {
            List<int> sparse = null;
            Center center = null;
            foreach (int m in openMeshes) {
                Vector3d[] segments;
                double w;
                if (antipodalSegments.TryGetValue(m, out segments)) {
                    // (the exact centroid once per piece, for all meshes on this path)
                    if (center == null) {
                        center = new Center(centroid_point(arr.Output[i], false));
                        center.Input = arr.ToInputVector(center.P);
                    }
                    w = antipodal_front_winding(i, m, stack, segments, center);
                } else
                    w = front_generalized_winding(i, m, stack);
                int wm = threshold_generalized(w);
                if (wm != 0) {
                    if (sparse == null)
                        sparse = new List<int>();
                    sparse.Add(m);
                    sparse.Add(wm);
                }
            }
            return sparse == null ? noWinding : sparse.ToArray();
        }

        // L2: per open mesh (in the order of openMeshes, Antipodal ones only) and piece: the thresholded winding number
        // where it was found by tracing (Has)
        sealed class Traced
        {
            public int[][] Value;
            public bool[][] Has;
        }

        // the boundary segments as exact grid points (the input coordinates are integers on the grid)
        ExactPoint3[] antipodal_exact(Vector3d[] segments)
        {
            var e = new ExactPoint3[segments.Length];
            for (int k = 0; k < segments.Length; ++k)
                e[k] = ExactPoint3.Create(arr.GridValue(segments[k].x, 0), arr.GridValue(segments[k].y, 1), arr.GridValue(segments[k].z, 2), BigInteger.One);
            return e;
        }

        /// <summary>
        /// L2 (docs/design/EXACT_BOOLEAN_TAIL_55928.md, section 3). For an open mesh M on the Antipodal path and a far
        /// point R outside the box of all meshes, the generalized winding number just in front of a piece is
        /// w = chi_R + Omega_R / (4 pi): chi_R the signed crossings of the segment from the point (displaced to the
        /// piece's front side) to R, Omega_R the boundary sum with x1 the direction away from R (antipodal_value). For two
        /// pieces p, q, the closed polygon p -> q -> R -> p crosses M as often (signed) as M's boundary pierces the triangle
        /// (p, q, R) (the linking number of the polygon with the boundary), so
        ///     chi_R(q) = chi_R(p) - I(p -> q) + N(p, q, R)
        /// with I the signed crossings of the short segment and N the signed pierces, both exact. Within each input
        /// triangle (its pieces are consecutive in the output and adjacent across their edges), the first piece is
        /// evaluated with its own ray (antipodal_front_winding) and the others, in breadth-first order across their
        /// edges, with the far point of the piece they are reached from: each value is that of an Antipodal evaluation
        /// with that ray, with the same error bound and snap. A degenerate test (a segment through an edge or vertex, a
        /// boundary segment touching the triangle) or a ray without a value within the bound falls back to the piece's
        /// own evaluation, which then carries its ray on. Pieces decided per patch (L1) are traced through but not
        /// evaluated. Deterministic: the input triangles are independent, each traced serially in a fixed order.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        Traced trace_open_winding(List<int> openMeshes, List<int>[] stack, bool[] representative, PatchOpen po)
        {
            List<ExactMeshArrangement.OutputTriangle> output = arr.Output;
            int n = output.Count, no = openMeshes.Count;
            var tr = new Traced() { Value = new int[no][], Has = new bool[no][] };
            for (int j = 0; j < no; ++j)
                if (antipodalSegments.ContainsKey(openMeshes[j])) {
                    tr.Value[j] = new int[n];
                    tr.Has[j] = new bool[n];
                }
            var blocks = new List<int>();
            for (int i = 0; i < n; ++i)
                if (i == 0 || output[i].Source != output[i - 1].Source)
                    blocks.Add(i);
            blocks.Add(n);
            // (the clusters of blocks, each traced serially; the pieces' indices within their cluster)
            List<int>[] clusters = trace_clusters(blocks);
            var loc = new int[n];
            var sizes = new int[clusters.Length];
            for (int c = 0; c < clusters.Length; ++c)
                foreach (int b in clusters[c])
                    for (int i = blocks[b]; i < blocks[b + 1]; ++i)
                        loc[i] = sizes[c]++;
            tracedClusters = clusters.Length;
            // (the largest clusters first: one is traced serially, so a large one started last would run alone)
            var order = new int[clusters.Length];
            for (int c = 0; c < order.Length; ++c) {
                order[c] = c;
                sizes[c] = -sizes[c];
            }
            Array.Sort(sizes, order);
            long traced = 0, direct = 0, carried = 0, mismatches = 0, crossSteps = 0, crossFallbacks = 0, crossCandidates = 0;
            var margins = VerifyTracedOpenWinding ? new List<double>() : null;
            var bb = new BoundaryBound[no];
            for (int j = 0; j < no; ++j)
                if (tr.Has[j] != null) {
                    bb[j] = boundary_bound(antipodalSegments[openMeshes[j]]);
                    if (TracedAcrossEdges)
                        prepare_projections(openMeshes[j]);
                }
            gParallel.ForRange(order.Length, (oc) => {
                List<int> cb = clusters[order[oc]];
                int len = -sizes[oc];
                if (len < 2 || Cancellation.IsCancellationRequested)
                    return;
                var pcs = new int[len];
                {
                    int x = 0;
                    foreach (int b in cb)
                        for (int i = blocks[b]; i < blocks[b + 1]; ++i)
                            pcs[x++] = i;
                }
                // the pieces' adjacency across their edges, in piece order (within the cluster, also across its blocks)
                var adj = new List<int>[len];
                var at = new Dictionary<long, int>(EdgeKeyComparer.Instance);
                foreach (int i in pcs) {
                    adj[loc[i]] = new List<int>(3);
                    var ot = output[i];
                    for (int k = 0; k < 3; ++k) {
                        long e = k == 0 ? ExactMeshArrangement.EdgeKey(ot.A, ot.B) : k == 1 ? ExactMeshArrangement.EdgeKey(ot.B, ot.C) : ExactMeshArrangement.EdgeKey(ot.C, ot.A);
                        int o;
                        if (at.TryGetValue(e, out o)) {
                            adj[loc[i]].Add(o);
                            adj[loc[o]].Add(i);
                        } else
                            at[e] = i;
                    }
                }
                var centers = new Center[len];
                // (one local frame per input triangle: its corners, far points and boundary ends cached)
                var frames = new Dictionary<int, LocalFrame>();
                Func<int, LocalFrame> frameOf = (i) => {
                    int src = output[i].Source;
                    LocalFrame fr;
                    if (frames.TryGetValue(src, out fr) == false)
                        frames[src] = fr = new LocalFrame(this, arr.Triangles[src]);
                    return fr;
                };
                Func<int, Center> center = (i) => centers[loc[i]] ?? (centers[loc[i]] = new Center(this, output[i], frameOf(i)));
                // (T5: a block of few pieces reached by a step from another input triangle takes that one's frame where its
                // corners lie near the origin, so that the step needs no second centroid and the corners are converted once;
                // the frame's origin only sets the filters' precision, which the error bounds carry; a heuristic)
                var blockSize = new Dictionary<int, int>();
                foreach (int b in cb)
                    blockSize[output[blocks[b]].Source] = blocks[b + 1] - blocks[b];
                Action<int, int> shareFrame = (p, q) => {
                    int sq = output[q].Source;
                    if (frames.ContainsKey(sq) || blockSize[sq] > TraceCrossMaxPieces)
                        return;
                    LocalFrame fp = frameOf(p);
                    var tq = arr.Triangles[sq];
                    double diam = 0, dist = 0;
                    for (int k = 0; k < 3; ++k) {
                        Vector3d a = corner_double(tq.Corners[k]), c = corner_double(tq.Corners[(k + 1) % 3]);
                        diam = MathUtil.MaxExact(diam, max_abs(a - c));
                        dist = MathUtil.MaxExact(dist, max_abs(a - fp.Origin));
                    }
                    if (dist <= 16 * diam)
                        frames[sq] = fp;
                };
                // (whether input triangle u lies exactly in input triangle t's plane, per pair, where a test needs it: T5's
                // zero of the pierce test, and a centroid's side of a plane its own triangle lies in)
                var sides = new Dictionary<long, int>(EdgeKeyComparer.Instance);
                Func<int, int, int> interiorSide = (t, u) => {
                    long key = ((long)t << 32) | (uint)u;
                    int c;
                    if (sides.TryGetValue(key, out c) == false)
                        sides[key] = c = interior_side(arr.Triangles[t], arr.Triangles[u], arr);
                    return c;
                };
                Func<int, int, bool> samePlane = (t, u) => interiorSide(t, u) == 0;
                // (#1047: local_side's sides where its filter fails, memoized per active BFS piece and recycled once
                // the piece leaves both queue and crossQueue: same hit/miss behavior as a cluster-wide dictionary with
                // L1-sized per-piece tables and O(frontier) memory instead of O(pieces * meshes))
                var pieceMemo = MemoTracedSides ? new PieceSideCache[len] : null;
                var memoPool = MemoTracedSides ? new Stack<PieceSideCache>() : null;
                var pending = MemoTracedSides ? new int[len] : null;
                var chi = new int[len];
                var far = new int[len];
                var thr = new int[len];         // the threshold of a piece where known (its own value, or carried)
                var rem = new double[len];      // its margin left for carrying the threshold on (<= 0: none)
                var seen = new bool[len];
                var queue = new Queue<int>();
                var crossQueue = new Queue<long>();
                var boxes = new double[6 * len];
                var hasBox = new bool[len];
                for (int j = 0; j < no; ++j) {
                    if (tr.Has[j] == null)
                        continue;
                    int m = openMeshes[j];
                    Vector3d[] segments = antipodalSegments[m];
                    Array.Clear(seen, 0, len);
                    // (the triangles of m that the segments between an input triangle's centroids can cross: those whose
                    // boxes meet the input triangle's, in a grid of those boxes in the triangle's plane)
                    var grids = new Dictionary<int, CrossingGrid>();
                    Func<int, CrossingGrid> grid = (i) => {
                        int src = output[i].Source;
                        CrossingGrid gr;
                        if (grids.TryGetValue(src, out gr) == false)
                            grids[src] = gr = new CrossingGrid(this, arr.Triangles[src], m);
                        return gr;
                    };
                    // (per far point: the boundary segments that can pierce a triangle of two of an input triangle's centroids
                    // and the far point, those meeting the tetrahedron of the input triangle and the far point; for a step
                    // between two input triangles, the hull of both and the far point)
                    // (per far point, keyed by the pair of input triangles)
                    var pierceCandidates = new Dictionary<long, int[]>[antipodalFar[m].R.Length];
                    Func<int, int, int, int[]> candidates = (p, q, f) => {
                        int sp = output[p].Source, sq = output[q].Source;
                        int lo = Math.Min(sp, sq), hi = Math.Max(sp, sq);
                        long key = ((long)lo << 32) | (uint)hi;
                        var byPair = pierceCandidates[f] ?? (pierceCandidates[f] = new Dictionary<long, int[]>(EdgeKeyComparer.Instance));
                        int[] c;
                        if (byPair.TryGetValue(key, out c) == false)
                            byPair[key] = c = sp == sq ? pierce_candidates(arr.Triangles[sp], m, f) : pierce_candidates(arr.Triangles[lo], arr.Triangles[hi], m, f);
                        return c;
                    };
                    // (T5: the boundary's terms split at the box of the cluster's pieces, when first needed)
                    ClusterBound cbj = null;
                    Func<ClusterBound> clusterBound = () => {
                        if (cbj == null && TracedAcrossEdges) {
                            var cbox = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
                                double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
                            foreach (int i in pcs) {
                                piece_box(i, boxes, hasBox, loc);
                                for (int k = 0; k < 3; ++k) {
                                    cbox[k] = MathUtil.MinExact(cbox[k], boxes[6 * loc[i] + k]);
                                    cbox[k + 3] = MathUtil.MaxExact(cbox[k + 3], boxes[6 * loc[i] + k + 3]);
                                }
                            }
                            cbj = cluster_bound(cbox, bb[j]);
                        }
                        return cbj;
                    };
                    for (int x = 0; x < len; ++x) {
                        int r = pcs[x];
                        if (seen[loc[r]])
                            continue;
                        // a reference: its own ray
                        seen[loc[r]] = true;
                        direct_reference(r, m, j, stack, segments, center(r), representative, po, tr, chi, far, thr, rem, loc, ref direct);
                        queue.Enqueue(r);
                        if (pending != null)
                            pending[loc[r]] = 1;
                        // (T5: the pieces of a block first, across its own edges, by its partners' grid; a step into another
                        // block only when the queue of the blocks entered so far is empty, in the order the steps were found)
                        while (queue.Count > 0 || crossQueue.Count > 0) {
                            int p, only = -1;
                            if (queue.Count > 0)
                                p = queue.Dequeue();
                            else {
                                long e = crossQueue.Dequeue();
                                p = (int)(e >> 32);
                                only = (int)(e & 0xFFFFFFFFL);
                                if (seen[loc[only]]) {
                                    if (pending != null && --pending[loc[p]] == 0)
                                        release_side_memo(pieceMemo, memoPool, loc[p]);
                                    continue;
                                }
                            }
                            List<int> neighbours = adj[loc[p]];
                            for (int ni = 0; ni < (only >= 0 ? 1 : neighbours.Count); ++ni) {
                                int q = only >= 0 ? only : neighbours[ni];
                                if (seen[loc[q]])
                                    continue;
                                if (only < 0 && output[q].Source != output[p].Source) {
                                    // (only into a block of few pieces: a larger one takes its own reference, whose ray
                                    // serves all its pieces, cheaper than a step's box-tree candidates in a dense region)
                                    if (blockSize[output[q].Source] <= TraceCrossMaxPieces) {
                                        crossQueue.Enqueue(((long)p << 32) | (uint)q);
                                        if (pending != null)
                                            pending[loc[p]]++;
                                    }
                                    continue;
                                }
                                seen[loc[q]] = true;
                                queue.Enqueue(q);
                                if (pending != null)
                                    pending[loc[q]] = 1;
                                bool wanted = representative[q] && decided_per_patch(po, q, j) == false;
                                int f = far[loc[p]], delta = 0, crossed = 0;
                                // (T5: a step into another input triangle, in p's frame with q's centroid from its corners there,
                                // M's crossing candidates from its box tree; design note section 4)
                                bool cross = output[q].Source != output[p].Source;
                                if (cross && TraceShareFrames)
                                    shareFrame(p, q);
                                Center cpq = cross && frameOf(q) != frameOf(p) ? new Center(this, output[q], frameOf(p), center(q)) : center(q);
                                PieceSideCache mp = pieceMemo != null ? pieceMemo[loc[p]] : null;
                                PieceSideCache mq = pieceMemo != null ? pieceMemo[loc[q]] : null;
                                bool stepped = f >= 0 && carried_crossings(p, q, m, f, center(p), cpq, cross ? null : grid(p), candidates(p, q, f), frameOf(p),
                                    cross == false || samePlane(output[p].Source, output[q].Source), interiorSide, ref mp, ref mq, memoPool, out delta, out crossed, ref crossCandidates);
                                if (pieceMemo != null) {
                                    pieceMemo[loc[p]] = mp;
                                    pieceMemo[loc[q]] = mq;
                                }
                                if (cross) {
                                    System.Threading.Interlocked.Increment(ref crossSteps);
                                    if (stepped == false)
                                        System.Threading.Interlocked.Increment(ref crossFallbacks);
                                }
                                if (stepped) {
                                    chi[loc[q]] = chi[loc[p]] + delta;
                                    far[loc[q]] = f;
                                    // the threshold carried from p where the bound of the change along the segment keeps it
                                    // within p's margin: w(q) = w(p) - crossed + (a continuous change at most the bound)
                                    if (rem[loc[p]] > 0) {
                                        double step = carry_bound(p, q, center(p), cpq, boxes, hasBox, loc, bb[j], clusterBound());
                                        if (rem[loc[p]] - step > 0) {
                                            rem[loc[q]] = rem[loc[p]] - step;
                                            thr[loc[q]] = thr[loc[p]] - crossed;
                                            if (wanted) {
                                                tr.Value[j][q] = thr[loc[q]];
                                                tr.Has[j][q] = true;
                                                System.Threading.Interlocked.Increment(ref carried);
                                                verify_traced(q, m, j, stack, segments, center(q), tr, ref mismatches, margins);
                                            }
                                            continue;
                                        }
                                    }
                                    rem[loc[q]] = -1;
                                    if (wanted == false)
                                        continue;
                                    double w = 0, bound = 0, ge;
                                    Center cq = center(q);
                                    // (the boundary sum at the centroid's approximation: its error, sqrt(3) times the bound
                                    // per coordinate, enters the terms' errors, and the direction to the far point's)
                                    Vector3d g = cq.Approx(out ge);
                                    // (#719: at the mesh's scale, exact: a power of two, and an approximation too large for
                                    // doubles is infinite at any scale, the evaluation then at the exact centroid)
                                    FarPoints farM = antipodalFar[m];
                                    Vector3d[] segs = segments;
                                    if (farM.Shift > 0) {
                                        g *= farM.Scale;
                                        ge *= farM.Scale;
                                        segs = farM.Segments;
                                    }
                                    double pm = Math.Abs(g.x) + Math.Abs(g.y) + Math.Abs(g.z);
                                    Vector3d toFar = farM.Scaled[f] - g;
                                    Vector3d x1 = -toFar.Normalized;
                                    double pointError = 1.7320508075688774 * ge * (1 + 1e-15);
                                    // (a value at the approximation, with a bound up to 1e-4, is taken only where it gives
                                    // what the evaluation at the exact centroid with this ray gives: that one's bound is
                                    // within a factor 1.001 of roundingBound, the bound without the approximation's error
                                    // (the displacement changes each distance and each term's conditioning by at most the
                                    // relative amounts the full bound's terms already carry, below pi 1e-4), so with
                                    // roundingBound <= 0.99e-6 it gives a value, w_ref, within 1.001 roundingBound of the true
                                    // one, and w is within bound of it. If |w - h| > bound + 2.002 roundingBound for the
                                    // nearest half-integer h, then |w_ref - h| exceeds w_ref's bound (it does not snap), w
                                    // does not snap either, and no half-integer lies between w and w_ref: the same
                                    // threshold. Else the exact centroid, rare)
                                    double roundingBound;
                                    // (lever 1: the hierarchical sum first, taken where its interval decides the threshold of the
                                    // full sum at the exact centroid, design note section 2; else as before)
                                    int status = -1;
                                    if (farM.Tree != null) {
                                        double wh, bh;
                                        double fb;
                                        if (antipodal_tree_value(g, pm, x1, chi[loc[q]], segs, farM.Tree, AntipodalTheta, pointError,
                                                2 * pointError / toFar.Length, out wh, out bh, out fb) == 0 && tree_decides(wh, bh, fb)) {
                                            w = wh;
                                            bound = bh;
                                            status = 0;
                                            System.Threading.Interlocked.Increment(ref hierUsed);
                                        } else
                                            System.Threading.Interlocked.Increment(ref hierFallbacks);
                                    }
                                    if (status < 0) {
                                    status = antipodal_value(g, pm, x1, chi[loc[q]], segs, out w, out bound, out roundingBound,
                                        pointError, 2 * pointError / toFar.Length, 1e-4);
                                    if (status == 0 && !(Math.Abs(w - (Math.Floor(w) + 0.5)) > bound + 2.002 * roundingBound && roundingBound <= 0.99e-6))
                                        status = 2;
                                    }
                                    if (status != 0) {
                                        // (no value within the bound at the approximation, or undecided there: at the exact
                                        // centroid, as an Antipodal evaluation with this ray computes it)
                                        g = cq.GridDouble(farM.Shift);
                                        pm = Math.Abs(g.x) + Math.Abs(g.y) + Math.Abs(g.z);
                                        x1 = -(farM.Scaled[f] - g).Normalized;
                                        status = antipodal_value(g, pm, x1, chi[loc[q]], segs, out w, out bound);
                                    }
                                    // (#1587: status 1, the exact centroid next to a segment, goes to the piece's own
                                    // evaluation below, which does not read it as outside)
                                    if (status == 0) {
                                        double value = snap_half(w, bound);
                                        if (value != w)
                                            System.Threading.Interlocked.Increment(ref antipodalSnapped);
                                        thr[loc[q]] = threshold_generalized(value);
                                        rem[loc[q]] = value == w ? Math.Abs(w - (Math.Floor(w) + 0.5)) - bound - 2e-6 : -1;
                                        tr.Value[j][q] = thr[loc[q]];
                                        tr.Has[j][q] = true;
                                        System.Threading.Interlocked.Increment(ref traced);
                                        verify_traced(q, m, j, stack, segments, cq, tr, ref mismatches, margins);
                                        continue;
                                    }
                                }
                                // (a degenerate test, or no value within the bound with this ray: the piece's own ray)
                                direct_reference(q, m, j, stack, segments, center(q), representative, po, tr, chi, far, thr, rem, loc, ref direct);
                            }
                            if (pending != null && --pending[loc[p]] == 0)
                                release_side_memo(pieceMemo, memoPool, loc[p]);
                        }
                    }
                }
            });
            tracedCount = traced;
            tracedDirect = direct;
            tracedCarried = carried;
            tracedCrossSteps = crossSteps;
            tracedCrossFallbacks = crossFallbacks;
            tracedCrossCandidates = crossCandidates;
            TracedMismatches = mismatches;
            TracedMismatchMargins = margins;
            return tr;
        }

        // #1047: return a retired BFS piece's side memo to the cluster pool (dropping oversized tables so they are not pinned)
        static void release_side_memo(PieceSideCache[] pieceMemo, Stack<PieceSideCache> memoPool, int lp)
        {
            PieceSideCache c = pieceMemo[lp];
            if (c != null) {
                pieceMemo[lp] = null;
                if (c.Capacity <= 1024) {
                    c.Clear();
                    memoPool.Push(c);
                }
            }
        }

        // whether L1 decided open mesh j for piece i (or i is its patch's first piece, evaluated there)
        static bool decided_per_patch(PatchOpen po, int i, int j)
        {
            if (po == null || po.Decided[j] == null)
                return false;
            int k = po.Patch[i];
            return po.Decided[j][i] || (k >= 0 && po.First[k] == i && po.Value[k] != null && po.Value[k][j] != NotEvaluated);
        }

        // L2: piece i evaluated with its own ray, its crossings and far point recorded for the pieces traced from it
        void direct_reference(int i, int m, int j, List<int>[] stack, Vector3d[] segments, Center c, bool[] representative, PatchOpen po,
            Traced tr, int[] chi, int[] far, int[] thr, double[] rem, int[] loc, ref long direct)
        {
            double bound;
            int x, f;
            double w = antipodal_front_winding(i, m, stack[i], segments, c, out bound, out x, out f);
            chi[loc[i]] = x;
            far[loc[i]] = f;
            thr[loc[i]] = threshold_generalized(w);
            rem[loc[i]] = bound >= 0 ? Math.Abs(w - (Math.Floor(w) + 0.5)) - bound - 2e-6 : -1;
            System.Threading.Interlocked.Increment(ref direct);
            if (representative[i] && decided_per_patch(po, i, j) == false) {
                tr.Value[j][i] = thr[loc[i]];
                tr.Has[j][i] = true;
            }
        }

        // tests (VerifyTracedOpenWinding): piece q's own evaluation against its traced threshold
        void verify_traced(int q, int m, int j, List<int>[] stack, Vector3d[] segments, Center c, Traced tr, ref long mismatches, List<double> margins)
        {
            if (VerifyTracedOpenWinding == false)
                return;
            double ownBound;
            double own = antipodal_front_winding(q, m, stack[q], segments, c, out ownBound);
            if (threshold_generalized(own) != tr.Value[j][q]) {
                System.Threading.Interlocked.Increment(ref mismatches);
                // (-1: the piece's own evaluation is undecided or snapped, so either threshold is the Antipodal Method's)
                lock (margins)
                    margins.Add(ownBound < 0 ? -1 : Math.Abs(own - (Math.Floor(own) + 0.5)));
            }
        }

        /// <summary>
        /// L2: a bound of the change of open mesh's winding number along the segment between the centroids of p and q,
        /// apart from its jumps where the segment crosses the mesh: the segment lies in the box of the two pieces (their
        /// corners' approximations widened by their error bounds), where |grad w| is at most G (the Biot-Savart bound of
        /// L1, piece_cost), times its length; +infinity where that box comes within 1e-3 of the coordinates' size of a
        /// boundary segment
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        double carry_bound(int p, int q, Center cp, Center cq, double[] boxes, bool[] hasBox, int[] loc, BoundaryBound b, ClusterBound cb = null)
        {
            // (lever 4: one box per thread, every entry written below; gradient_bound only reads it)
            double[] box = carryBox ?? (carryBox = new double[6]);
            piece_box(p, boxes, hasBox, loc);
            piece_box(q, boxes, hasBox, loc);
            for (int k = 0; k < 3; ++k) {
                box[k] = MathUtil.MinExact(boxes[6 * loc[p] + k], boxes[6 * loc[q] + k]);
                box[k + 3] = MathUtil.MaxExact(boxes[6 * loc[p] + k + 3], boxes[6 * loc[q] + k + 3]);
            }
            // (the distance in the local frame: its errors are relative to the input triangle, not to the model)
            double ep, eq;
            Vector3d gp = cp.Local(out ep), gq = cq.Local(out eq);
            double length = carry_length(gp, gq, ep, eq);
            if (double.IsNaN(length))
                return double.PositiveInfinity;
            return gradient_bound(box, b, cb) * length;
        }

        /// <summary>
        /// An upper bound of the distance of the exact points whose approximations are gp and gq, off by at most ep and eq per
        /// coordinate (carry_bound, #1350), times the product with G that the caller takes. Derivation: |c_p - c_q| &lt;= |gp -
        /// gq| + sqrt(3) (ep + eq), and the computed distance D_c has |gp - gq| &lt;= D_c (1 + 4u) (n = 4, as in boundary_bound),
        /// with D_c &lt;= K (1 + 4u), K = |gp|_1 + |gq|_1, so D_c (1 + 4u) &lt;= D_c + 4u K (1 + 4u); K_true &lt;= K_c (1 + 4u) (5
        /// roundings, the deepest term 3) and W = K_c 2^-51 is exact: 4u K (1 + 4u) &lt;= W (1 + 8u). Q = fl(sqrt3_c fl(ep + eq))
        /// with sqrt3_c = 1.7320508075688774 > sqrt(3): sqrt(3) (ep + eq) &lt;= Q (1 + 3u). Together |c_p - c_q| &lt;= (D_c + Q + W) (1
        /// + 8u), the sum S = fl(fl(D_c + Q) + W) >= (D_c + Q + W) (1 - u)^2, so |c_p - c_q| &lt;= S (1 + 10.0001u). The result
        /// fl(S f) and then the caller's fl(G * result) round down by u each: f (1 - u)^2 >= 1 + 10.0001u needs f >= 1 +
        /// 12.0002u, so k = 14 (n = 10, c = 4). Before: (D_c + sqrt3_c (ep + eq) + 1e-15 K_c) (1 + 1e-12). No underflow
        /// is assumed (the centroids of pieces of input triangles are far from 2^-1000 of the model)
        /// </summary>
        internal static double carry_length(Vector3d gp, Vector3d gq, double ep, double eq)
        {
            double k = (Math.Abs(gp.x) + Math.Abs(gp.y) + Math.Abs(gp.z)) + (Math.Abs(gq.x) + Math.Abs(gq.y) + Math.Abs(gq.z));
            return ((gp.Distance(gq) + 1.7320508075688774 * (ep + eq)) + k * (4 * U)) * Factor(14);
        }

        [ThreadStatic] static double[] carryBox;

        // the box of piece i (grid coordinates, the corners' approximations widened by their error bounds), cached
        void piece_box(int i, double[] boxes, bool[] hasBox, int[] loc)
        {
            if (hasBox[loc[i]])
                return;
            var ot = arr.Output[i];
            Vector3d pa = arr.Approx(ot.A), pb = arr.Approx(ot.B), pc = arr.Approx(ot.C);
            double err = arr.ApproxError(ot.A) + arr.ApproxError(ot.B) + arr.ApproxError(ot.C);
            for (int k = 0; k < 3; ++k) {
                boxes[6 * loc[i] + k] = MathUtil.MinExact(pa[k], MathUtil.MinExact(pb[k], pc[k])) - err;
                boxes[6 * loc[i] + k + 3] = MathUtil.MaxExact(pa[k], MathUtil.MaxExact(pb[k], pc[k])) + err;
            }
            hasBox[loc[i]] = true;
        }

        // G for a box (L1): the Biot-Savart bound of |grad w| on it; +infinity where it comes within 1e-3 of the
        // coordinates' size of a boundary segment
        [MethodImpl(JitHints.Optimize)]
        internal static double gradient_bound(double[] box, BoundaryBound b, ClusterBound c = null)
        {
            double s = b.Size;
            for (int q = 0; q < 6; ++q)
                s = MathUtil.MaxExact(s, 3 * Math.Abs(box[q]));
            double near = 1e-3 * s, slack = 1e-12 * s;
            double d = box_distance(box, 0, b.All, 0) - slack;
            double g;
            if (d >= near) {
                int ns = b.Lengths.Length;
                g = far_term(b.Total, ns, d);
            } else if (c == null) {
                g = 0;
                for (int t = 0; t < b.Lengths.Length && double.IsInfinity(g) == false; ++t) {
                    double dt = box_distance(box, 0, b.Boxes, 6 * t) - slack;
                    g = dt >= near ? g + far_term(b.Lengths[t], 1, dt) : double.PositiveInfinity;
                }
            } else {
                // (T5: the far segments' terms at the cluster's box, the near ones at this box)
                g = c.Far;
                foreach (int t in c.Near) {
                    double dt = box_distance(box, 0, b.Boxes, 6 * t) - slack;
                    g = dt >= near ? g + far_term(b.Lengths[t], 1, dt) : double.PositiveInfinity;
                    if (double.IsInfinity(g))
                        break;
                }
            }
            // g is a sum of at most ns terms (all, the far part of the cluster and the near ones, or the single term of the
            // total): the factor of SumTermsFactor covers its roundings and the terms' (it replaces (1 + 1e-12), which is
            // below ns u from ns = 9007 on)
            return sum_bound(g, b);
        }

        /// <summary>
        /// T5: gradient_bound for the boxes inside a cluster's box C, with the boundary segments split once per cluster. A
        /// segment at distance at least C's near (1e-3 s_C) from C contributes its term at that distance, which bounds its term
        /// at any box inside C: the distance there is at least as large, and that box's s, near and slack are at most C's
        /// (s grows with the box's coordinates, which lie within C's). Those terms are summed once (Far); the others (Near)
        /// per box, as in gradient_bound. The bound is larger than the per-segment sum, never smaller. Far is the raw sum
        /// (without the factor of SumTermsFactor): gradient_bound multiplies the whole chain, Far plus the near terms, once
        /// </summary>
        internal sealed class ClusterBound
        {
            public double Far;
            public int[] Near;
        }
        [MethodImpl(JitHints.Optimize)]
        internal static ClusterBound cluster_bound(double[] cbox, BoundaryBound b)
        {
            double s = b.Size;
            for (int q = 0; q < 6; ++q)
                s = MathUtil.MaxExact(s, 3 * Math.Abs(cbox[q]));
            double near = 1e-3 * s, slack = 1e-12 * s;
            var c = new ClusterBound();
            var list = new List<int>();
            for (int t = 0; t < b.Lengths.Length; ++t) {
                double dt = box_distance(cbox, 0, b.Boxes, 6 * t) - slack;
                if (dt >= near)
                    c.Far += far_term(b.Lengths[t], 1, dt);
                else
                    list.Add(t);
            }
            c.Near = list.ToArray();
            return c;
        }

        /// <summary>
        /// L2: the boundary segments of mesh m that can pierce a triangle of two points of input triangle t and far point f:
        /// those not wholly outside a face of the tetrahedron of t's corners and the far point (pierce_prefilter)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        // T5: for a step between the adjacent input triangles t1 and t2, the boundary segments not wholly outside a supporting
        // plane of the hull of both and the far point: the triangle of the two centroids and the far point lies in it
        int[] pierce_candidates(ExactMeshArrangement.InputTriangle t1, ExactMeshArrangement.InputTriangle t2, int m, int f)
        {
            var ids = new List<int>(6) { t1.Corners[0], t1.Corners[1], t1.Corners[2] };
            for (int k = 0; k < 3; ++k)
                if (ids.Contains(t2.Corners[k]) == false)
                    ids.Add(t2.Corners[k]);
            var v = new Vector3d[ids.Count + 1];
            for (int k = 0; k < ids.Count; ++k)
                v[k] = corner_double(ids[k]);
            v[ids.Count] = antipodalFar[m].Grid[f];
            return pierce_prefilter_projected(v, m, f);
        }

        // the prefilter on the segments whose projection from the far point meets that of the corners v[0 .. n - 2]
        // (SegmentProjection; v[n - 1] is the far point)
        int[] pierce_prefilter_projected(Vector3d[] v, int m, int f)
        {
            // (the tables are made per open mesh before the parallel tracing, prepare_projections; read only here)
            SegmentProjection[] all = segmentProjections[m];
            double[] gl = segmentL1[m];
            SegmentProjection pr = System.Threading.Volatile.Read(ref all[f]);
            if (pr == null) {
                // (two threads may build the same one, which is deterministic; the first stored is kept)
                System.Threading.Interlocked.CompareExchange(ref all[f], new SegmentProjection(antipodalSegments[m], antipodalFar[m].Grid[f]), null);
                pr = all[f];
            }
            // (the corners without the far point, v's last entry)
            return pierce_prefilter(v, antipodalSegments[m], gl, pr.Query(v, v.Length - 1));
        }
        void prepare_projections(int m)
        {
            if (segmentProjections.ContainsKey(m))
                return;
            segmentProjections[m] = new SegmentProjection[antipodalFar[m].R.Length];
            segmentL1[m] = SegmentProjection.L1(antipodalSegments[m]);
        }
        readonly Dictionary<int, SegmentProjection[]> segmentProjections = new Dictionary<int, SegmentProjection[]>();
        readonly Dictionary<int, double[]> segmentL1 = new Dictionary<int, double[]>();

        /// <summary>
        /// T5: the crossing of a step's segment with one of the pieces' own input triangles U (design note 4.5): a0, b0 the
        /// sides of U's plane of the step's ends (0 for the end in U, or an end whose triangle lies in U's plane), nP, nQ the
        /// signs of the dot products of the ends' own triangles' normals with U's. An end in the plane counts on the side
        /// its piece's normal points to, as in the general test of carried_crossings; both ends in the plane on different
        /// sides (a flap folded onto U with the opposite orientation, review of #675) is degenerate (2). Else the segment
        /// meets U's plane only at the end in U, an interior point of U: a crossing (+-1, the second end's side) exactly
        /// where the displaced ends lie on different sides, 0 where not
        /// </summary>
        internal static int own_triangle_crossing(int a0, int b0, int nP, int nQ)
        {
            int ae = a0 != 0 ? a0 : nP, be = b0 != 0 ? b0 : nQ;
            if (ae == 0 || be == 0 || (a0 == 0 && b0 == 0 && ae != be))
                return 2;
            return ae != be ? be : 0;
        }

        /// <summary>
        /// T5: the side of t1's plane (the sign of its plane equation, as the exact stage of local_side) on which every point
        /// of t2's relative interior lies, from the sides of t2's corners (input points): 0 if all lie in the plane, +1 or -1
        /// if none lies on the other side (an interior point is a combination of the corners with positive weights), 2 if
        /// they lie on both sides (a corner shared with t1 lies in its plane; the others by plane_side_filtered on the corner's
        /// exact double, else exactly). A piece's centroid lies in its input triangle's relative interior: pieces have positive
        /// area (ExactMeshArrangement outputs no zero-area triangles) and lie in the triangle
        /// </summary>
        internal static int interior_side(ExactMeshArrangement.InputTriangle t1, ExactMeshArrangement.InputTriangle t2, ExactMeshArrangement arr)
        {
            bool pos = false, neg = false;
            for (int k = 0; k < 3; ++k) {
                int c = t2.Corners[k];
                // (a shared corner lies in the plane; else the filter on the corner's exact double where there is one)
                if (c == t1.Corners[0] || c == t1.Corners[1] || c == t1.Corners[2])
                    continue;
                Vector3d xd;
                int sk = arr.TryExactDouble(c, out xd) ? plane_side_filtered(t1.PlaneApprox, xd.x, xd.y, xd.z) : 2;
                if (sk == 2) {
                    ExactPoint3 X = arr.Exact(c);
                    sk = ExactLimbSigns.PlaneSide(t1.P.A, t1.P.B, t1.P.C, t1.P.D, X.X, X.Y, X.Z, X.W);
                }
                pos |= sk > 0;
                neg |= sk < 0;
            }
            return pos && neg ? 2 : pos ? 1 : neg ? -1 : 0;
        }

        /// <summary>
        /// T5: the segment between two centroids in input coordinates, from their grid approximations g (absolute error e per
        /// coordinate), and a pad that covers the exact centroids (design note 4.1): input = (g + c) 2^s with c the grid's
        /// centre (an integer) and s ScaleExp. fl(g_k + fl(c_k)) is within e + 2^-52 |c_k| + u (|g_k| + |c_k|) (1 + 2^-52) of the
        /// exact g_k + c_k (c's conversion taken as relative 2^-52, the addition's rounding u = 2^-53), below e + 3.4e-16
        /// (|g_k| + |c_k|); the scaling by 2^s is exact outside the subnormal range, which 1e-300 covers. false for NaN or
        /// infinite values (tiny or huge coordinates)
        /// </summary>
        internal bool input_segment(Vector3d gp, double ep, Vector3d gq, double eq, out Vector3d ip, out Vector3d iq, out double pad)
        {
            double e = 0;
            ip = iq = Vector3d.Zero;
            for (int k = 0; k < 3; ++k) {
                double c = (double)arr.Center[k];
                ip[k] = ExactPoint3.ScaleB(gp[k] + c, arr.ScaleExp);
                iq[k] = ExactPoint3.ScaleB(gq[k] + c, arr.ScaleExp);
                e = MathUtil.MaxExact(e, MathUtil.MaxExact(ep + 3.4e-16 * (Math.Abs(gp[k]) + Math.Abs(c)), eq + 3.4e-16 * (Math.Abs(gq[k]) + Math.Abs(c))));
            }
            pad = 1.01 * ExactPoint3.ScaleB(e, arr.ScaleExp) + 1e-300;
            double all = ip.x + ip.y + ip.z + iq.x + iq.y + iq.z + pad;
            return double.IsNaN(all) == false && double.IsInfinity(all) == false;
        }

        /// <summary>
        /// T5: the blocks (the pieces of one input triangle) in clusters, each traced serially: a breadth-first search over
        /// the blocks' adjacency (input triangles of one mesh with an input edge in common), started at the lowest block not
        /// yet in a cluster, closed once the cluster holds TraceClusterPieces pieces (the blocks queued then are released).
        /// A serial pass over the output, so the clusters do not depend on threads. Without TracedAcrossEdges, one block
        /// per cluster
        /// </summary>
        List<int>[] trace_clusters(List<int> blocks)
        {
            int nb = blocks.Count - 1;
            var output = arr.Output;
            var result = new List<int>[TracedAcrossEdges ? 0 : nb];
            if (TracedAcrossEdges == false) {
                for (int b = 0; b < nb; ++b)
                    result[b] = new List<int>(1) { b };
                return result;
            }
            var adj = new List<int>[nb];
            var at = new Dictionary<long, int>(EdgeKeyComparer.Instance);
            for (int b = 0; b < nb; ++b) {
                adj[b] = new List<int>(3);
                var t = arr.Triangles[output[blocks[b]].Source];
                for (int e = 0; e < 3; ++e) {
                    long key = ExactMeshArrangement.EdgeKey(t.Corners[e], t.Corners[(e + 1) % 3]);
                    int o;
                    if (at.TryGetValue(key, out o)) {
                        if (output[blocks[o]].Mesh == output[blocks[b]].Mesh) {
                            adj[o].Add(b);
                            adj[b].Add(o);
                        }
                    } else
                        at[key] = b;
                }
            }
            var clusters = new List<List<int>>();
            var assigned = new bool[nb];
            var queue = new Queue<int>();
            for (int b0 = 0; b0 < nb; ++b0) {
                if (assigned[b0])
                    continue;
                var c = new List<int>();
                int size = 0;
                assigned[b0] = true;
                queue.Enqueue(b0);
                while (queue.Count > 0) {
                    int b = queue.Dequeue();
                    c.Add(b);
                    size += blocks[b + 1] - blocks[b];
                    if (size >= TraceClusterPieces)
                        break;
                    foreach (int o in adj[b])
                        if (assigned[o] == false) {
                            assigned[o] = true;
                            queue.Enqueue(o);
                        }
                }
                while (queue.Count > 0)
                    assigned[queue.Dequeue()] = false;
                clusters.Add(c);
            }
            return clusters.ToArray();
        }

        int[] pierce_candidates(ExactMeshArrangement.InputTriangle t, int m, int f)
        {
            Vector3d r = antipodalFar[m].Grid[f];
            Vector3d[] v = { corner_double(t.Corners[0]), corner_double(t.Corners[1]), corner_double(t.Corners[2]), r };
            return TracedAcrossEdges ? pierce_prefilter_projected(v, m, f) : pierce_prefilter(v, antipodalSegments[m]);
        }

        /// <summary>
        /// T5: the boundary segments of an open mesh seen from one of its far points R, for the candidates of the pierce
        /// test (design note 4.2): a segment that meets the hull of some triangles and R lies on rays from R through the hull
        /// of the triangles, so its central projection from R meets the projection of their corners' hull. The projection
        /// is onto the plane x_k = const for the axis k along which R is farthest from the box of all meshes (every point
        /// of the box then has x_k - R_k of one sign and far from 0, so the projection maps segments to segments and
        /// hulls to hulls): (x_i - R_i, x_j - R_j) / (x_k - R_k). Each point is a double within e_x = 2.3e-16 max_k |x_k| per
        /// coordinate of the exact one (R's too); a quotient n / d with n, d computed within dn = e_x + e_R + u |n|,
        /// dd = e_x + e_R + u |d| is within (dn + |n / d| dd) / (|d| - dd) + u |n / d| of the exact one, and the projected
        /// boxes are widened by 1.01 times that. A segment's box and the query's box then contain the exact projections,
        /// so a segment whose box misses the query's cannot meet the hull. Where |d| &lt;= 2 dd, it invalidates the
        /// projection (never in practice: R is 4000 extents away), and then every segment is a candidate
        /// </summary>
        internal sealed class SegmentProjection
        {
            const double u = 1.1102230246251565e-16;
            readonly int i, j, k;
            readonly int sk;                // the sign of x_k - R_k at the first segment end; every point must have it
            readonly Vector3d r;
            readonly double er;
            public readonly bool Valid = true;
            // the cells: a uniform grid over the projected boxes, each cell the segments (indices s) whose box meets it
            readonly double x0, y0, cw, ch;
            readonly int nx, ny;
            readonly int[] start, items;
            readonly double[] box;          // per segment its projected box (min x, y, max x, y), widened by the errors
            public readonly int Count;
            static readonly int[] None = new int[0];
            /// <summary> the axis k of the projection (tests) </summary>
            public int Axis { get { return k; } }

            public static double[] L1(Vector3d[] g)
            {
                // (|g[k]|_1, and their maximum last)
                var gl = new double[g.Length + 1];
                for (int q = 0; q < g.Length; ++q) {
                    gl[q] = l1(g[q]);
                    gl[g.Length] = MathUtil.MaxExact(gl[g.Length], gl[q]);
                }
                return gl;
            }

            public SegmentProjection(Vector3d[] g, Vector3d r)
            {
                this.r = r;
                er = 2.3e-16 * max_abs(r);
                k = Math.Abs(r.x) >= Math.Abs(r.y) && Math.Abs(r.x) >= Math.Abs(r.z) ? 0 : Math.Abs(r.y) >= Math.Abs(r.z) ? 1 : 2;
                i = (k + 1) % 3; j = (k + 2) % 3;
                Count = g.Length / 2;
                // (#719: sign, not Math.Sign, which throws on the NaN of an infinite grid double; the projection is then
                // invalid, every segment a candidate)
                sk = Count > 0 ? sign(g[0][k] - r[k]) : 0;
                box = new double[4 * Count];
                double bx0 = double.PositiveInfinity, by0 = double.PositiveInfinity, bx1 = double.NegativeInfinity, by1 = double.NegativeInfinity;
                for (int s = 0; s < Count && Valid; ++s) {
                    double ax, ay, ae, bxx, byy, be;
                    bool va = Project(g[2 * s], out ax, out ay, out ae), vb = Project(g[2 * s + 1], out bxx, out byy, out be);
                    Valid = va && vb;
                    box[4 * s] = MathUtil.MinExact(ax - ae, bxx - be);
                    box[4 * s + 1] = MathUtil.MinExact(ay - ae, byy - be);
                    box[4 * s + 2] = MathUtil.MaxExact(ax + ae, bxx + be);
                    box[4 * s + 3] = MathUtil.MaxExact(ay + ae, byy + be);
                    bx0 = MathUtil.MinExact(bx0, box[4 * s]); by0 = MathUtil.MinExact(by0, box[4 * s + 1]);
                    bx1 = MathUtil.MaxExact(bx1, box[4 * s + 2]); by1 = MathUtil.MaxExact(by1, box[4 * s + 3]);
                }
                if (Valid == false || Count == 0) {
                    Valid = false;
                    return;
                }
                int side = Math.Max(1, (int)Math.Sqrt(Count / 2.0));
                nx = ny = side;
                x0 = bx0; y0 = by0;
                cw = MathUtil.MaxExact((bx1 - bx0) / nx, 1e-300);
                ch = MathUtil.MaxExact((by1 - by0) / ny, 1e-300);
                var counts = new int[nx * ny + 1];
                for (int pass = 0; pass < 2; ++pass) {
                    if (pass == 1) {
                        start = new int[nx * ny + 1];
                        for (int c = 0; c < nx * ny; ++c)
                            start[c + 1] = start[c] + counts[c];
                        items = new int[start[nx * ny]];
                        Array.Clear(counts, 0, counts.Length);
                    }
                    for (int s = 0; s < Count; ++s) {
                        int cx0, cy0, cx1, cy1;
                        Cells(box[4 * s], box[4 * s + 1], box[4 * s + 2], box[4 * s + 3], out cx0, out cy0, out cx1, out cy1);
                        for (int cy = cy0; cy <= cy1; ++cy)
                            for (int cx = cx0; cx <= cx1; ++cx) {
                                int c = cy * nx + cx;
                                if (pass == 1)
                                    items[start[c] + counts[c]] = 2 * s;
                                counts[c]++;
                            }
                    }
                }
            }

            void Cells(double ax, double ay, double bx, double by, out int cx0, out int cy0, out int cx1, out int cy1)
            {
                cx0 = clamp((ax - x0) / cw, nx); cx1 = clamp((bx - x0) / cw, nx);
                cy0 = clamp((ay - y0) / ch, ny); cy1 = clamp((by - y0) / ch, ny);
            }
            // (a cell index; the cells only sort the boxes, so rounding here costs no soundness: every box is in every
            // cell its clamped range covers, and a query visits the cells of its own clamped range, with the exact box test)
            // (Math.Sign without its exception for NaN, which gives 0)
            static int sign(double v) { return v > 0 ? 1 : v < 0 ? -1 : 0; }
            static int clamp(double t, int n)
            {
                if (double.IsNaN(t) || t < 0) return 0;
                return t >= n - 1 ? n - 1 : (int)t;
            }

            // the projection of x with its error bound (false where x_k - R_k is not certainly away from 0)
            public bool Project(Vector3d x, out double px, out double py, out double pe)
            {
                double ex = 2.3e-16 * max_abs(x);
                double d = x[k] - r[k], ni = x[i] - r[i], nj = x[j] - r[j];
                double dd = ex + er + u * Math.Abs(d);
                px = ni / d; py = nj / d;
                double di = ex + er + u * Math.Abs(ni), dj = ex + er + u * Math.Abs(nj);
                double ad = Math.Abs(d) - dd;
                // (all points on one side of the plane x_k = R_k: else the projection does not map hulls to hulls)
                if (sign(d) != sk) {
                    pe = double.NaN;
                    return false;
                }
                pe = 1.01 * MathUtil.MaxExact((di + Math.Abs(px) * dd) / ad + u * Math.Abs(px), (dj + Math.Abs(py) * dd) / ad + u * Math.Abs(py)) + 1e-300;
                return Math.Abs(d) > 2 * dd && double.IsNaN(pe + px + py) == false && double.IsInfinity(pe + px + py) == false;
            }

            /// <summary> the segments (indices s, ascending) whose projected box meets that of the points v; null: all </summary>
            public int[] Query(Vector3d[] v) { return Query(v, v.Length); }
            // (the first count points of v: lever 4, the caller's array without a copy)
            public int[] Query(Vector3d[] v, int count)
            {
                if (Valid == false)
                    return null;
                double ax = double.PositiveInfinity, ay = double.PositiveInfinity, bx = double.NegativeInfinity, by = double.NegativeInfinity;
                for (int k = 0; k < count; ++k) {
                    double px, py, pe;
                    if (Project(v[k], out px, out py, out pe) == false)
                        return null;
                    ax = MathUtil.MinExact(ax, px - pe); ay = MathUtil.MinExact(ay, py - pe);
                    bx = MathUtil.MaxExact(bx, px + pe); by = MathUtil.MaxExact(by, py + pe);
                }
                int cx0, cy0, cx1, cy1;
                Cells(ax, ay, bx, by, out cx0, out cy0, out cx1, out cy1);
                List<int> found = null;
                for (int cy = cy0; cy <= cy1; ++cy)
                    for (int cx = cx0; cx <= cx1; ++cx) {
                        int c = cy * nx + cx;
                        for (int q = start[c]; q < start[c + 1]; ++q) {
                            int t = items[q] / 2;
                            if (box[4 * t] <= bx && box[4 * t + 2] >= ax && box[4 * t + 1] <= by && box[4 * t + 3] >= ay)
                                (found ?? (found = new List<int>())).Add(items[q]);
                        }
                    }
                if (found == null)
                    return None;
                found.Sort();
                var result = new List<int>(found.Count);
                for (int q = 0; q < found.Count; ++q)
                    if (q == 0 || found[q] != found[q - 1])
                        result.Add(found[q]);
                return result.ToArray();
            }
        }

        /// <summary>
        /// The segments g[s], g[s + 1] (s even) not wholly outside a supporting plane of the hull of v (the tetrahedron
        /// v[0..3], or for a cross step of T5 the hull of two input triangles and the far point), as the indices s: a
        /// segment with both ends strictly outside one such plane cannot meet the hull, nor a triangle in it. A plane
        /// through three points of v supports the hull where every other point is certified on one side of it (as the
        /// fourth vertex's guard below); for four points those are the tetrahedron's faces, in the former order.
        /// Every point is a double within e_x = 2.3e-16 max_k |x_k| per coordinate of the exact one (the exact value
        /// rounded once). A face a, b, c's test is certified against the exact points (u = 2^-53):
        /// - the rows d1 = b - a, d2 = c - a are within ε1 = e_a + e_b + u max_k (|a_k| + |b_k|) (and ε2) per coordinate
        ///   of the exact rows; m1 = max_k |d1_k|, M1 = m1 + ε1 bound the computed and the exact one;
        /// - a component of n = d1 x d2 is within dn = 2 (ε1 M2 + M1 ε2) + 7 u m1 m2 of the exact normal's: two products,
        ///   each within ε1 M2 + M1 ε2 of the exact one, and the roundings of the two products and the subtraction;
        /// - so for a point x, n . x - n . a is within err(x) = (|x|_1 + |a|_1) (dn + 7e-16 |n|_1) of N . (X - A): the
        ///   normal's error against |x - a|_1, the points' error on |N|_1 &lt;= |n|_1 + 3 dn (e_x + e_a &lt;=
        ///   2.3e-16 (|x|_1 + |a|_1)), and the roundings of the two dot products and their difference (at most 4.5e-16
        ///   |n|_1 (|x|_1 + |a|_1)); dn's own share of the points' term is in the factor 1.01.
        /// A point is outside a face if n . x - n . a exceeds 1.01 err(x) plus the margin 1e-9 S |n|_1 kept from before (S
        /// the largest |x|_1 of all points). This does not shrink with |n| for a sliver face (an angle below about 1e-10),
        /// where the margin alone left out segments that pierce (review of #633). A face whose fourth vertex is on its
        /// plane within the same bound is not used: its normal's orientation is not certain.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int[] pierce_prefilter(Vector3d[] v, Vector3d[] g)
        {
            return pierce_prefilter(v, g, SegmentProjection.L1(g), null);
        }

        // the same on the segments `subset` only (ascending, null: all), with gl[k] = |g[k]|_1 (and S still over all of g,
        // so that the margin, and the list, are those of the whole set)
        [MethodImpl(JitHints.Optimize)]
        internal static int[] pierce_prefilter(Vector3d[] v, Vector3d[] g, double[] gl, int[] subset)
        {
            const double u = 1.1102230246251565e-16;
            if (subset != null && subset.Length == 0)
                return subset;
            double size = gl[gl.Length - 1];
            foreach (Vector3d x in v)
                size = MathUtil.MaxExact(size, l1(x));
            // (the tetrahedron's faces in their former order, so that n = 4 gives the same planes bit for bit; else every
            // triple, each a supporting plane where all other points are certified on one side of it)
            var faces = new List<int[]>();
            if (v.Length == 4)
                faces.AddRange(new[] { new[] { 0, 1, 2 }, new[] { 0, 1, 3 }, new[] { 1, 2, 3 }, new[] { 2, 0, 3 } });
            else
                for (int i = 0; i < v.Length; ++i)
                    for (int j = i + 1; j < v.Length; ++j)
                        for (int k = j + 1; k < v.Length; ++k)
                            faces.Add(new[] { i, j, k });
            int nf = faces.Count;
            var normal = new Vector3d[nf];
            var offset = new double[nf];
            var slope = new double[nf];      // err(x) = slope (|x|_1 + |a|_1)
            var al = new double[nf];
            var margin = new double[nf];
            var usable = new bool[nf];
            for (int k = 0; k < nf; ++k) {
                int[] f = faces[k];
                Vector3d a = v[f[0]], b = v[f[1]], c = v[f[2]];
                Vector3d d1 = b - a, d2 = c - a;
                Vector3d n = d1.Cross(d2);
                double ea = 2.3e-16 * max_abs(a), eb = 2.3e-16 * max_abs(b), ec = 2.3e-16 * max_abs(c);
                double e1 = ea + eb + u * max_sum(a, b), e2 = ea + ec + u * max_sum(a, c);
                double m1 = max_abs(d1), m2 = max_abs(d2);
                double dn = 2 * (e1 * (m2 + e2) + (m1 + e1) * e2) + 7 * u * m1 * m2;
                double n1 = l1(n);
                slope[k] = 1.01 * (dn + 7e-16 * n1);
                al[k] = l1(a);
                margin[k] = 1e-9 * size * n1 + 1e-300;
                // (another point on the face's plane within the bound, or points on both sides: the plane does not support
                // the hull, or its normal's orientation is not certain)
                usable[k] = slope[k] < double.MaxValue && margin[k] < double.MaxValue;
                int sign = 0;
                for (int o = 0; o < v.Length && usable[k]; ++o) {
                    if (o == f[0] || o == f[1] || o == f[2])
                        continue;
                    double side = n.Dot(v[o]) - n.Dot(a);
                    int so = side > 0 ? 1 : -1;
                    usable[k] = Math.Abs(side) > slope[k] * (l1(v[o]) + al[k]) + margin[k] && (sign == 0 || so == sign);
                    sign = so;
                }
                if (sign > 0)
                    n = -n;
                normal[k] = n;
                offset[k] = n.Dot(a);
            }
            var list = new List<int>();
            int count = subset == null ? g.Length / 2 : subset.Length;
            for (int si = 0; si < count; ++si) {
                int s = subset == null ? 2 * si : subset[si];
                bool outside = false;
                for (int k = 0; k < nf && outside == false; ++k)
                    outside = usable[k] && normal[k].Dot(g[s]) - offset[k] > slope[k] * (gl[s] + al[k]) + margin[k]
                        && normal[k].Dot(g[s + 1]) - offset[k] > slope[k] * (gl[s + 1] + al[k]) + margin[k];
                if (outside == false)
                    list.Add(s);
            }
            return list.ToArray();
        }

        static double l1(Vector3d x) { return Math.Abs(x.x) + Math.Abs(x.y) + Math.Abs(x.z); }
        static double max_abs(Vector3d x) { return MathUtil.MaxExact(Math.Abs(x.x), MathUtil.MaxExact(Math.Abs(x.y), Math.Abs(x.z))); }
        static double max_sum(Vector3d x, Vector3d y) { return MathUtil.MaxExact(Math.Abs(x.x) + Math.Abs(y.x), MathUtil.MaxExact(Math.Abs(x.y) + Math.Abs(y.y), Math.Abs(x.z) + Math.Abs(y.z))); }

        /// <summary>
        /// L2: coordinates relative to an origin (an input triangle's first corner, an integer grid point), as doubles: each
        /// the exact difference rounded once (relative error at most 2^-53, or NaN below TinyCoordinate, grid_coord). The
        /// filters of orient3d are translation-invariant in exact arithmetic, so they decide on these the same signs as
        /// on the grid coordinates, but the pieces of a dense region, far smaller than the model, keep their relative
        /// precision. Cached per point id, far point and boundary segment end.
        /// </summary>
        internal sealed class LocalFrame
        {
            readonly ExactMeshBoolean b;
            BigInteger ox, oy, oz;
            bool hasOriginBig;
            readonly int originFixedRef;
            readonly Dictionary<int, Vector3d> corners = new Dictionary<int, Vector3d>();
            readonly Dictionary<long, Vector3d> others = new Dictionary<long, Vector3d>(EdgeKeyComparer.Instance);
            readonly Dictionary<long, bool> inPlane = new Dictionary<long, bool>(EdgeKeyComparer.Instance);
            readonly ExactMeshArrangement.InputTriangle triangle;

            readonly Vector3d od;           // the origin as doubles
            public Vector3d Origin { get { return od; } }
            readonly bool odIsExact;        // od is the origin exactly (lever 4: Corner's fast path)
            readonly double odError;        // their absolute error (0 where they are exact)

            public LocalFrame(ExactMeshBoolean b, ExactMeshArrangement.InputTriangle triangle)
            {
                this.b = b;
                this.triangle = triangle;
                int r = b.arr.ExactRef(triangle.Corners[0]);
                if (r > 0) {
                    ref FixedPoint3 fo = ref b.arr.FixedPoint(r);
                    // (an input point: an integer grid point)
                    if (fo.WIsOne == false)
                        throw new InvalidOperationException("ExactMeshBoolean: the origin of a local frame is not a grid point");
                    originFixedRef = r;
                    if (fo.IsDouble) {
                        od = fo.D;
                        odIsExact = true;
                    } else {
                        ExactPoint3 o = b.arr.Exact(triangle.Corners[0]);
                        ox = o.X; oy = o.Y; oz = o.Z;
                        hasOriginBig = true;
                        od = new Vector3d((double)ox, (double)oy, (double)oz);
                        odIsExact = false;
                    }
                } else {
                    originFixedRef = 0;
                    ExactPoint3 o = b.arr.Exact(triangle.Corners[0]);
                    // (an input point: an integer grid point)
                    if (o.W.IsOne == false)
                        throw new InvalidOperationException("ExactMeshBoolean: the origin of a local frame is not a grid point");
                    ox = o.X; oy = o.Y; oz = o.Z;
                    hasOriginBig = true;
                    od = new Vector3d((double)ox, (double)oy, (double)oz);
                    Vector3d oe;
                    odIsExact = FixedPoint3.DoubleOf(o, out oe) && oe.x == od.x && oe.y == od.y && oe.z == od.z;
                }
                odError = 0;
                for (int k = 0; k < 3; ++k)
                    odError = MathUtil.MaxExact(odError, 2.3e-16 * Math.Abs(od[k]));
            }

            /// <summary>
            /// a point given by local doubles with an absolute error bound per coordinate, in grid coordinates (+ the origin),
            /// and the bound of the result's error per coordinate: that one, the origin's rounding (relative 2^-52: the
            /// conversion from BigInteger is not guaranteed to round to nearest on every runtime) and the addition's
            /// (2^-53 of the magnitudes)
            /// </summary>
            public Vector3d ToGrid(Vector3d l, double error, out double gridError)
            {
                Vector3d g = l + od;
                double m = 0;
                for (int k = 0; k < 3; ++k)
                    m = MathUtil.MaxExact(m, Math.Abs(l[k]) + Math.Abs(od[k]));
                gridError = (error + odError) * (1 + 1e-15) + 1.2e-16 * m;
                return g;
            }

            /// <summary> the error bound per coordinate of a point given by Point (each the exact value rounded once) </summary>
            public static double PointError(Vector3d l)
            {
                return 2.3e-16 * MathUtil.MaxExact(Math.Abs(l.x), MathUtil.MaxExact(Math.Abs(l.y), Math.Abs(l.z)));
            }

            public Vector3d Point(ExactPoint3 p)
            {
                if (hasOriginBig == false) {
                    ExactPoint3 o = b.arr.Exact(triangle.Corners[0]);
                    ox = o.X; oy = o.Y; oz = o.Z;
                    hasOriginBig = true;
                }
                return new Vector3d(grid_coord(p.X - ox * p.W, p.W), grid_coord(p.Y - oy * p.W, p.W), grid_coord(p.Z - oz * p.W, p.W));
            }

            public Vector3d Corner(int id)
            {
                Vector3d v;
                if (corners.TryGetValue(id, out v) == false)
                    corners[id] = v = corner_point(id);
                return v;
            }

            // Point(Exact(id)), without the exact point where the point and the origin are integers with double
            // coordinates and each difference is a double (lever 4), or on stack limbs via FixedArith.LocalCoord
            // where both are fixed-width points (#1047, bit-identical to Point(Exact(id)) without BigInteger allocations)
            [MethodImpl(JitHints.Optimize)]
            internal Vector3d corner_point(int id)
            {
                int r = b.arr.ExactRef(id);
                if (r > 0) {
                    ref FixedPoint3 fp = ref b.arr.FixedPoint(r);
                    if (odIsExact && fp.IsDouble) {
                        double x, y, z;
                        if (exact_difference(fp.D.x, od.x, out x) && exact_difference(fp.D.y, od.y, out y) && exact_difference(fp.D.z, od.z, out z))
                            return new Vector3d(grid_coord_of(x), grid_coord_of(y), grid_coord_of(z));
                    }
                    if (originFixedRef > 0) {
                        double x, y, z;
                        FixedArith.LocalCoord(ref fp, ref b.arr.FixedPoint(originFixedRef), out x, out y, out z);
                        return new Vector3d(grid_coord_of(x), grid_coord_of(y), grid_coord_of(z));
                    }
                } else {
                    Vector3d d;
                    if (odIsExact && b.arr.TryExactDouble(id, out d)) {
                        double x, y, z;
                        if (exact_difference(d.x, od.x, out x) && exact_difference(d.y, od.y, out y) && exact_difference(d.z, od.z, out z))
                            return new Vector3d(grid_coord_of(x), grid_coord_of(y), grid_coord_of(z));
                    }
                }
                return Point(b.arr.Exact(id));
            }

            // a - b, true iff the double is the exact difference (TwoSum's error term is 0; a, b finite)
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static bool exact_difference(double a, double b, out double s)
            {
                s = a - b;
                double bv = a - s, av = s + bv;
                return double.IsInfinity(s) == false && (a - av) + (bv - b) == 0;
            }

            // grid_coord of an exact double: NaN for a nonzero value below TinyCoordinate
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static double grid_coord_of(double r)
            {
                return (r != 0 && !(Math.Abs(r) >= TinyCoordinate)) ? double.NaN : r;
            }

            // the far point f of mesh m (key 2 m + 1 + 4 f... as a long), the end k of a boundary segment of mesh m
            public Vector3d Far(int m, int f)
            {
                long key = ((long)m << 40) | ((long)1 << 39) | (uint)f;
                Vector3d v;
                if (others.TryGetValue(key, out v) == false)
                    others[key] = v = Point(b.antipodalFar[m].R[f]);
                return v;
            }

            /// <summary>
            /// both ends of boundary segment t of mesh m (ends t, t + 1) in the plane of the frame's triangle (or of tri), exactly: then
            /// orient3d of them with any two points of the triangle is 0 (all four in one plane), without arithmetic on
            /// those points. Cached
            /// </summary>
            public bool InPlane(int m, int t)
            {
                return InPlane(m, t, triangle, inPlane);
            }
            // (T5: a frame shared by several input triangles, for the plane of one of them, ti)
            readonly Dictionary<int, Dictionary<long, bool>> inPlaneOf = new Dictionary<int, Dictionary<long, bool>>();
            public bool InPlane(int m, int t, ExactMeshArrangement.InputTriangle tri, int ti)
            {
                Dictionary<long, bool> cache;
                if (inPlaneOf.TryGetValue(ti, out cache) == false)
                    inPlaneOf[ti] = cache = new Dictionary<long, bool>(EdgeKeyComparer.Instance);
                return InPlane(m, t, tri, cache);
            }
            bool InPlane(int m, int t, ExactMeshArrangement.InputTriangle tri, Dictionary<long, bool> cache)
            {
                long key = ((long)m << 40) | (uint)t;
                bool v;
                if (cache.TryGetValue(key, out v) == false) {
                    ExactPoint3[] e = b.antipodalExact[m];
                    var P = tri.P;
                    v = (P.A * e[t].X + P.B * e[t].Y + P.C * e[t].Z - P.D * e[t].W).IsZero
                        && (P.A * e[t + 1].X + P.B * e[t + 1].Y + P.C * e[t + 1].Z - P.D * e[t + 1].W).IsZero;
                    cache[key] = v;
                }
                return v;
            }

            public Vector3d BoundaryEnd(int m, int k)
            {
                long key = ((long)m << 40) | (uint)k;
                Vector3d v;
                if (others.TryGetValue(key, out v) == false)
                    others[key] = v = Point(b.antipodalExact[m][k]);
                return v;
            }
        }

        /// <summary>
        /// L2: the triangles of mesh m that a segment between two points of input triangle t can cross. A triangle crossed
        /// there meets t along a segment through the crossing point, so it is one of t's Partners (the triangles that met
        /// t along a segment in the arrangement; not the triangles named by t's Segments, which keep one of several equal
        /// segments), and the crossing point lies in its box and t's. The candidates are t's partners of mesh m, in a
        /// uniform grid of their boxes clipped to t's box, in the projection that drops t's axis; a query returns those
        /// whose clipped boxes meet the segment's box (widened by the rounding of its ends), each once.
        /// </summary>
        internal sealed class CrossingGrid
        {
            readonly int i, j;
            readonly double x0, y0, cw, ch;
            readonly int nx, ny;
            readonly List<int>[] cells;
            readonly int[] tri;
            readonly double[] box;      // per candidate: min i, min j, max i, max j
            readonly int[] stamp;
            int query;

            public CrossingGrid(ExactMeshBoolean b, ExactMeshArrangement.InputTriangle t, int m)
            {
                ExactMeshArrangement arr = b.arr;
                i = (t.Axis + 1) % 3; j = (t.Axis + 2) % 3;
                // (grid coordinates: the corners' approximations widened by their error bounds contain the exact corners)
                double[] tb = corner_box(arr, t);
                // (in a fixed order: the partners are found in parallel, sorted here)
                var partners = new List<int>(t.Partners);
                partners.Sort();
                var ids = new List<int>();
                var boxes = new List<double>();
                int last = -1;
                foreach (int u in partners) {
                    if (u == last)
                        continue;
                    last = u;
                    var U = arr.Triangles[u];
                    if (U.Degenerate || U.Mesh != m)
                        continue;
                    double[] ub = corner_box(arr, U);
                    ids.Add(u);
                    boxes.Add(MathUtil.MaxExact(ub[i], tb[i])); boxes.Add(MathUtil.MaxExact(ub[j], tb[j]));
                    boxes.Add(MathUtil.MinExact(ub[i + 3], tb[i + 3])); boxes.Add(MathUtil.MinExact(ub[j + 3], tb[j + 3]));
                }
                tri = ids.ToArray();
                box = boxes.ToArray();
                stamp = new int[tri.Length];
                int n = tri.Length;
                int side = Math.Max(1, (int)Math.Sqrt(n));
                nx = ny = side;
                x0 = tb[i]; y0 = tb[j];
                cw = (tb[i + 3] - tb[i]) / nx; ch = (tb[j + 3] - tb[j]) / ny;
                if (!(cw > 0) || !(ch > 0) || n == 0) {
                    nx = ny = 1;
                    cw = ch = double.PositiveInfinity;
                }
                cells = new List<int>[nx * ny];
                for (int k = 0; k < n; ++k)
                    for (int cx = cell(box[4 * k], x0, cw, nx); cx <= cell(box[4 * k + 2], x0, cw, nx); ++cx)
                        for (int cy = cell(box[4 * k + 1], y0, ch, ny); cy <= cell(box[4 * k + 3], y0, ch, ny); ++cy)
                            (cells[cx * ny + cy] ?? (cells[cx * ny + cy] = new List<int>())).Add(k);
            }

            // the box of a triangle's corners in grid coordinates (min x, y, z, max x, y, z), widened by their error bounds
            static double[] corner_box(ExactMeshArrangement arr, ExactMeshArrangement.InputTriangle t)
            {
                var r = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
                for (int k = 0; k < 3; ++k) {
                    Vector3d a = arr.Approx(t.Corners[k]);
                    double e = arr.ApproxError(t.Corners[k]) * (1 + 1e-15);
                    for (int q = 0; q < 3; ++q) {
                        r[q] = MathUtil.MinExact(r[q], a[q] - e);
                        r[q + 3] = MathUtil.MaxExact(r[q + 3], a[q] + e);
                    }
                }
                return r;
            }

            internal static int cell(double v, double v0, double w, int count)
            {
                if (double.IsInfinity(w))
                    return 0;
                double c = Math.Floor((v - v0) / w);
                return !(c >= 0) ? 0 : c >= count ? count - 1 : (int)c;      // (NaN: 0 on every runtime, #804)
            }

            // f(triangle) for each candidate of the segment p-q (grid coordinates, each within error of the exact point)
            public void Query<TV>(Vector3d p, Vector3d q, double error, ref TV f) where TV : struct, TriangleBoxTree.IIndexVisitor
            {
                if (tri.Length == 0)
                    return;
                double pad = error * (1 + 1e-12) + 1e-15 * (Math.Abs(p[i]) + Math.Abs(p[j]) + Math.Abs(q[i]) + Math.Abs(q[j])) + 1e-300;
                double ax = MathUtil.MinExact(p[i], q[i]) - pad, ay = MathUtil.MinExact(p[j], q[j]) - pad, bx = MathUtil.MaxExact(p[i], q[i]) + pad, by = MathUtil.MaxExact(p[j], q[j]) + pad;
                ++query;
                for (int cx = cell(ax, x0, cw, nx); cx <= cell(bx, x0, cw, nx); ++cx)
                    for (int cy = cell(ay, y0, ch, ny); cy <= cell(by, y0, ch, ny); ++cy) {
                        List<int> c = cells[cx * ny + cy];
                        if (c == null)
                            continue;
                        foreach (int k in c) {
                            if (stamp[k] == query || box[4 * k] > bx || box[4 * k + 2] < ax || box[4 * k + 1] > by || box[4 * k + 3] < ay)
                                continue;
                            stamp[k] = query;
                            f.Visit(tri[k]);
                        }
                    }
            }
        }

        /// <summary>
        /// Compact open-addressed per-piece memo of exact plane sides (ui -&gt; -1 / 0 / +1) for trace_open_winding (#1047).
        /// Each occupied slot packs ((ulong)(uint)(side + 2) &lt;&lt; 32) | (uint)ui; 0 denotes an empty slot (side + 2 is 1..3).
        /// Starts at 16 slots (128 bytes, two L1 cache lines) and is pooled per cluster as BFS pieces retire.
        /// </summary>
        internal sealed class PieceSideCache
        {
            ulong[] entries = new ulong[16];
            int count;

            public int Capacity { get { return entries.Length; } }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static int hash(uint k, int mask)
            {
                unchecked {
                    uint h = k * 0x9E3779B1u;
                    return (int)(h ^ (h >> 16)) & mask;
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool TryGet(int ui, out int side, out int slot)
            {
                ulong[] e = entries;
                int mask = e.Length - 1;
                uint k = (uint)ui;
                int s = hash(k, mask);
                while (true) {
                    ulong v = e[s];
                    if (v == 0) {
                        side = 0;
                        slot = s;
                        return false;
                    }
                    if ((uint)v == k) {
                        side = (int)(v >> 32) - 2;
                        slot = s;
                        return true;
                    }
                    s = (s + 1) & mask;
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void PutAt(int ui, int side, int slot)
            {
                ulong[] e = entries;
                if (count + 1 > e.Length - (e.Length >> 2)) {
                    grow_and_insert(ui, side);
                    return;
                }
                e[slot] = ((ulong)(uint)(side + 2) << 32) | (uint)ui;
                count++;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Put(int ui, int side)
            {
                ulong[] e = entries;
                if (count + 1 > e.Length - (e.Length >> 2)) {
                    grow_and_insert(ui, side);
                    return;
                }
                int mask = e.Length - 1;
                uint k = (uint)ui;
                int s = hash(k, mask);
                while (e[s] != 0)
                    s = (s + 1) & mask;
                e[s] = ((ulong)(uint)(side + 2) << 32) | k;
                count++;
            }

            [MethodImpl(JitHints.Optimize)]
            void grow_and_insert(int ui, int side)
            {
                ulong[] old = entries;
                int newCap = old.Length * 2;
                ulong[] next = new ulong[newCap];
                int mask = newCap - 1;
                for (int i = 0; i < old.Length; ++i) {
                    ulong v = old[i];
                    if (v == 0)
                        continue;
                    int s = hash((uint)v, mask);
                    while (next[s] != 0)
                        s = (s + 1) & mask;
                    next[s] = v;
                }
                uint k = (uint)ui;
                int ins = hash(k, mask);
                while (next[ins] != 0)
                    ins = (ins + 1) & mask;
                next[ins] = ((ulong)(uint)(side + 2) << 32) | k;
                entries = next;
                count++;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Clear()
            {
                if (count > 0) {
                    Array.Clear(entries, 0, entries.Length);
                    count = 0;
                }
            }
        }

        // carried_crossings' test of one candidate triangle (lever 4: a struct, so that a call allocates no closure and no
        // delegates; the same tests in the same order as the lambda it replaces)
        struct CrossVisit : TriangleBoxTree.IIndexVisitor
        {
            public ExactMeshBoolean B;
            public ExactMeshArrangement.InputTriangle Sp, Sq;
            public int SrcP, SrcQ;
            public Func<int, int, int> InteriorSide;
            public bool Prefilter;          // the box tree's candidates (no crossing grid): the plane prefilter first
            public Vector3d Xp, Xq, Gp, Gq;
            public double Ap, Aq, Lp, Lq;
            public LocalFrame Frame;
            public Center Cp, Cq;
            public PieceSideCache CacheP, CacheQ;   // per-piece local_side memos (null until first filter miss)
            public Stack<PieceSideCache> MemoPool;  // cluster pool (null when MemoTracedSides is false)
            public int Crossings;
            public bool Degenerate;
            // (the box tree's queries: k indexes Tris, degenerate triangles are skipped, Found counts the others)
            public List<int> Tris;
            public long Found;

            [MethodImpl(JitHints.Optimize)]
            public void Visit(int k)
            {
                if (Tris == null) {
                    visit(k);
                    return;
                }
                if (B.arr.Triangles[Tris[k]].Degenerate)
                    return;
                ++Found;
                visit(Tris[k]);
            }

            [MethodImpl(JitHints.Optimize)]
            void visit(int ui)
            {
                if (Degenerate) return;
                if (SrcP != SrcQ && (ui == SrcP || ui == SrcQ)) {
                    // (T5: the pieces' own input triangles, met by a step between them where they are triangles of M. The
                    // centroid in U lies in its plane; the other's side of that plane is that of its triangle's interior.
                    // Where that is decided, the segment meets U's plane only at the end in U, an interior point of U:
                    // a crossing exactly where the displaced ends lie on different sides, as the general test finds it)
                    int a0 = ui == SrcP ? 0 : InteriorSide(ui, SrcP), b0 = ui == SrcQ ? 0 : InteriorSide(ui, SrcQ);
                    if (a0 != 2 && b0 != 2) {
                        // (an end in U's plane: the side its own piece's normal points to, as in the general test; both
                        // in the plane on different sides, a flap folded onto U with the opposite orientation (review of
                        // #675): degenerate)
                        // (lever 4: each sign only where own_triangle_crossing reads it, an end in U's plane; on stack limbs)
                        var U0 = B.arr.Triangles[ui];
                        int own = own_triangle_crossing(a0, b0,
                            a0 != 0 ? 0 : ExactLimbSigns.Dot(Sp.NX, Sp.NY, Sp.NZ, U0.NX, U0.NY, U0.NZ),
                            b0 != 0 ? 0 : ExactLimbSigns.Dot(Sq.NX, Sq.NY, Sq.NZ, U0.NX, U0.NY, U0.NZ));
                        if (own == 2)
                            Degenerate = true;
                        else
                            Crossings += own;
                        return;
                    }
                }
                if (Prefilter) {
                    // (T5: the box tree's candidates around the step's corners, most with both centroids strictly on one
                    // side of their plane: no crossing and no degenerate case, decided on the grid approximations with
                    // their absolute errors before the corners are converted into the frame)
                    double[] pa = B.arr.Triangles[ui].PlaneApprox;
                    int sa = plane_side_abs(pa, Xp, Ap);
                    if (sa != 2 && sa == plane_side_abs(pa, Xq, Aq))
                        return;
                }
                var U = B.arr.Triangles[ui];
                int c0 = U.Corners[0], c1 = U.Corners[1], c2 = U.Corners[2];
                Vector3d d0 = Frame.Corner(c0), d1 = Frame.Corner(c1), d2 = Frame.Corner(c2);
                double e0 = LocalFrame.PointError(d0), e1 = LocalFrame.PointError(d1), e2 = LocalFrame.PointError(d2);
                int a = B.local_side(U, ui, SrcP, InteriorSide, Cp, ref d0, ref d1, ref d2, ref Gp, e0, e1, e2, Lp, ref CacheP, MemoPool),
                    b = B.local_side(U, ui, SrcQ, InteriorSide, Cq, ref d0, ref d1, ref d2, ref Gq, e0, e1, e2, Lq, ref CacheQ, MemoPool);
                // (a centroid in the plane: the side its piece's front points to)
                int ae = a != 0 ? a : ExactLimbSigns.Dot(Sp.NX, Sp.NY, Sp.NZ, U.NX, U.NY, U.NZ);
                int be = b != 0 ? b : ExactLimbSigns.Dot(Sq.NX, Sq.NY, Sq.NZ, U.NX, U.NY, U.NZ);
                if (ae == 0 || be == 0) { Degenerate = true; return; }
                if (ae == be) return;
                // (both centroids in the plane, on different sides of it: where the displaced segment crosses it is not
                // determined here)
                if (a == 0 && b == 0) { Degenerate = true; return; }
                int o0 = B.DisableFilters ? 2 : orient3d_filtered_err(ref Gp, ref Gq, ref d0, ref d1, Lp, Lq, e0, e1);
                int o1 = B.DisableFilters ? 2 : orient3d_filtered_err(ref Gp, ref Gq, ref d1, ref d2, Lp, Lq, e1, e2);
                int o2 = B.DisableFilters ? 2 : orient3d_filtered_err(ref Gp, ref Gq, ref d2, ref d0, Lp, Lq, e2, e0);
                if (o0 == 2 || o1 == 2 || o2 == 2) {
                    ExactPoint3 x0 = B.arr.Exact(c0), x1 = B.arr.Exact(c1), x2 = B.arr.Exact(c2);
                    if (o0 == 2) o0 = orient3d_exact(Cp.P, Cq.P, x0, x1);
                    if (o1 == 2) o1 = orient3d_exact(Cp.P, Cq.P, x1, x2);
                    if (o2 == 2) o2 = orient3d_exact(Cp.P, Cq.P, x2, x0);
                }
                if (o0 == 0 || o1 == 0 || o2 == 0) {
                    if ((o0 >= 0 && o1 >= 0 && o2 >= 0) || (o0 <= 0 && o1 <= 0 && o2 <= 0))
                        Degenerate = true;
                    return;
                }
                if (o0 == o1 && o1 == o2)
                    Crossings += be;
            }
        }

        /// <summary>
        /// L2: chi_R(q) - chi_R(p) = N(p, q, R) - I(p -> q) for the far point R = antipodalFar[m].R[f] (see
        /// trace_open_winding), exactly; false where a test is degenerate (the caller then evaluates q with its own ray).
        /// I counts the triangles of mesh m crossed by the segment from p's centroid to q's, each displaced to its piece's
        /// front side (a centroid in a triangle's plane is on the side its piece's normal points to there), +1 where the
        /// segment passes to the triangle's front side, as front_crossings counts; N counts the boundary segments of m
        /// that pierce the triangle (p, q, R), each with the sign -orient3d(p, q, R, b) of its end b (the linking number
        /// with the orientation of the boundary as the triangles run it; the verify mode of the tests checks it: with the
        /// opposite sign every traced piece behind a pierce differs from its own evaluation).
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        bool carried_crossings(int p, int q, int m, int f, Center cp, Center cq, CrossingGrid grid, int[] pierceCandidates, LocalFrame frame,
            bool inPlaneZero, Func<int, int, int> interiorSide, ref PieceSideCache cacheP, ref PieceSideCache cacheQ, Stack<PieceSideCache> memoPool,
            out int delta, out int crossed, ref long treeCandidates)
        {
            delta = 0;
            crossed = 0;
            var sp = arr.Triangles[arr.Output[p].Source];
            var sq = arr.Triangles[arr.Output[q].Source];
            // (the filters on the centroids' approximations in the input triangle's frame, with their error bounds; the
            // exact stages on the exact points, the centroids computed only then)
            double ap, aq, lp, lq;
            Vector3d gp = cp.Local(out lp), gq = cq.Local(out lq);
            Vector3d xp = cp.Approx(out ap), xq = cq.Approx(out aq);
            if (double.IsNaN(gp.x + gp.y + gp.z + gq.x + gq.y + gq.z))
                return false;
            int srcP = arr.Output[p].Source, srcQ = arr.Output[q].Source;
            var v = new CrossVisit {
                B = this, Sp = sp, Sq = sq, SrcP = srcP, SrcQ = srcQ, InteriorSide = interiorSide, Prefilter = grid == null,
                Xp = xp, Xq = xq, Ap = ap, Aq = aq, Gp = gp, Gq = gq, Lp = lp, Lq = lq, Frame = frame, Cp = cp, Cq = cq,
                CacheP = cacheP, CacheQ = cacheQ, MemoPool = memoPool
            };
            if (grid != null)
                grid.Query(xp, xq, MathUtil.MaxExact(ap, aq), ref v);
            else {
                // (T5, a step between two input triangles: every triangle of M that meets the segment, from M's box tree in
                // input coordinates; design note 4.1)
                Vector3d ip, iq;
                double pad;
                if (input_segment(xp, ap, xq, aq, out ip, out iq, out pad) == false)
                    return false;
                v.Tris = arr.MeshTriangles[m];
                arr.Trees[m].QuerySegment(ip, iq, pad, ref v);
                System.Threading.Interlocked.Add(ref treeCandidates, v.Found);
            }
            cacheP = v.CacheP;
            cacheQ = v.CacheQ;
            int crossings = v.Crossings;
            bool degenerate = v.Degenerate;
            if (degenerate)
                return false;
            // the boundary segments piercing the triangle (p, q, R)
            FarPoints far = antipodalFar[m];
            ExactPoint3 R = far.R[f];
            Vector3d gr = frame.Far(m, f);
            double er = LocalFrame.PointError(gr);
            ExactPoint3[] e = antipodalExact[m];
            int pierces = 0;
            foreach (int t in pierceCandidates) {
                Vector3d ga = frame.BoundaryEnd(m, t), gb = frame.BoundaryEnd(m, t + 1);
                double ea = LocalFrame.PointError(ga), eb = LocalFrame.PointError(gb);
                int sa = DisableFilters ? 2 : orient3d_filtered_err(ref gp, ref gq, ref gr, ref ga, lp, lq, er, ea);
                if (sa == 2) sa = orient3d_exact(cp.P, cq.P, R, e[t]);
                int sb = DisableFilters ? 2 : orient3d_filtered_err(ref gp, ref gq, ref gr, ref gb, lp, lq, er, eb);
                if (sb == 2) sb = orient3d_exact(cp.P, cq.P, R, e[t + 1]);
                if (sa == 0 || sb == 0)
                    return false;
                if (sa == sb)
                    continue;
                // (0 if a and b lie in the triangle's plane, which p and q are in: the boundary edges of the triangle and
                // of its coplanar neighbours; for a step into another input triangle only if that one lies exactly in this
                // one's plane (inPlaneZero), since q is in its own triangle's plane (design note 4.4); else orient3d(a, b, p, q) = orient3d(p, q, a, b), an even permutation, by the
                // filter for a short segment a-b far from p, q)
                int t0 = inPlaneZero && frame.InPlane(m, t, sp, srcP) ? 0 : DisableFilters ? 2 : orient3d_filtered_err_near(ref gp, ref gq, ref ga, ref gb, lp, lq, ea, eb);
                if (t0 == 2) t0 = orient3d_exact(e[t], e[t + 1], cp.P, cq.P);
                int t1 = DisableFilters ? 2 : orient3d_filtered_err(ref ga, ref gb, ref gq, ref gr, ea, eb, lq, er);
                if (t1 == 2) t1 = orient3d_exact(e[t], e[t + 1], cq.P, R);
                int t2 = DisableFilters ? 2 : orient3d_filtered_err(ref ga, ref gb, ref gr, ref gp, ea, eb, er, lp);
                if (t2 == 2) t2 = orient3d_exact(e[t], e[t + 1], R, cp.P);
                if (t0 == 0 || t1 == 0 || t2 == 0) {
                    if ((t0 >= 0 && t1 >= 0 && t2 >= 0) || (t0 <= 0 && t1 <= 0 && t2 <= 0))
                        return false;
                    continue;
                }
                if (t0 == t1 && t1 == t2)
                    pierces -= sb;
            }
            delta = pierces - crossings;
            crossed = crossings;
            return true;
        }

        // #1047: the plane of input triangle ui with its operands' limbs loaded (PreparedLimbs), built when its first exact side
        // needs it and shared by the threads: the cache holds immutable objects, and two threads that build one at once build
        // equal ones (one wins; the loser's is dropped)
        PreparedLimbs[] planeLimbs;

        PreparedLimbs plane_limbs(ExactMeshArrangement.InputTriangle U, int ui)
        {
            PreparedLimbs[] cache = System.Threading.Volatile.Read(ref planeLimbs);
            if (cache == null) {
                System.Threading.Interlocked.CompareExchange(ref planeLimbs, new PreparedLimbs[arr.Triangles.Count], null);
                cache = planeLimbs;
            }
            PreparedLimbs l = System.Threading.Volatile.Read(ref cache[ui]);
            if (l == null) {
                ExactMeshArrangement.Plane pl = U.P;
                l = new PreparedLimbs(pl.A, pl.B, pl.C, pl.D);
                System.Threading.Volatile.Write(ref cache[ui], l);
            }
            return l;
        }

        // the side of the piece centroid c of triangle U's plane: the filter of -orient3d(corners, c) on frame coordinates
        // with their error bounds (orient3d's sign is that of -(b - a) x (c - a) . (d - a), the plane's normal), else the
        // exact side of src's relative interior where interiorSide decides it (0, +1, or -1: every piece centroid lies in
        // src's strict relative interior), else exact PlaneSide on prepared limbs
        [MethodImpl(JitHints.Optimize)]
        int local_side(ExactMeshArrangement.InputTriangle U, int ui, int src, Func<int, int, int> interiorSide, Center c, ref Vector3d d0, ref Vector3d d1,
            ref Vector3d d2, ref Vector3d g, double e0, double e1, double e2, double eg, ref PieceSideCache memo, Stack<PieceSideCache> memoPool)
        {
            int o = DisableFilters ? 2 : orient3d_filtered_err(ref d0, ref d1, ref d2, ref g, e0, e1, e2, eg);
            if (o != 2)
                return -o;
            // (#1047: the side of the piece's exact centroid, which the filter certifies where it decides: one value per
            // triangle and piece, whatever frame the step evaluates it in)
            int r, slot = 0;
            if (memo != null && memo.TryGet(ui, out r, out slot))
                return r;
            System.Threading.Interlocked.Increment(ref tracedExactSides);
            int iside;
            if (ui == src)
                r = 0;
            else if ((iside = interiorSide(ui, src)) != 2)
                r = iside;
            else {
                // (#1047: the operands' limbs of the plane and of the centroid are loaded once, not on each of the up to
                // dozens of sides that share them; the same integers and FixedArith operations, so the same sign)
                r = PreparedLimbs.PlaneSide(plane_limbs(U, ui), c.Prepared);
            }
            if (memoPool != null) {
                if (memo == null) {
                    memo = memoPool.Count > 0 ? memoPool.Pop() : new PieceSideCache();
                    memo.Put(ui, r);
                } else
                    memo.PutAt(ui, r, slot);
            }
            return r;
        }

        // the side of the exact point P (grid doubles g) of triangle U's plane: filtered, else exact
        [MethodImpl(JitHints.Optimize)]
        int side(ExactMeshArrangement.InputTriangle U, ExactPoint3 P, Vector3d g)
        {
            int s = DisableFilters ? 2 : plane_side_filtered(U.PlaneApprox, g.x, g.y, g.z);
            if (s == 2)
                s = ExactLimbSigns.PlaneSide(U.P.A, U.P.B, U.P.C, U.P.D, P.X, P.Y, P.Z, P.W);
            return s;
        }

        // generalized winding numbers are thresholded at 1/2: ceil(w - 1/2) > 0 iff w > 1/2, and it commutes with adding
        // the integer changes across a piece (clamped, so that adding the changes cannot overflow; NaN gives 0)
        static int threshold_generalized(double w)
        {
            double g = Math.Ceiling(w - 0.5);
            return (g > 1e6) ? 1000000 : (g < -1e6) ? -1000000 : double.IsNaN(g) ? 0 : (int)g;
        }

        // the undirected edges of n triangles, sorted: edgeKeys[k] is the edge, edgeTri[k] the triangle; equal
        // edges are adjacent
        static void group_edges(int n, Func<int, Index3i> tri, out long[] edgeKeys, out int[] edgeTri)
        {
            ExactMeshEdgeGroups.GroupEdges(n, tri, out edgeKeys, out edgeTri);
        }

        // the root of x in the union-find forest parent, halving the path
        static int find_root(int[] parent, int x)
        {
            return ExactMeshEdgeGroups.Find(parent, x);
        }

        // the corner slot 3 t + k of point p in triangle t
        static int slot_of(List<Index3i> tris, int t, int p)
        {
            Index3i f = tris[t];
            return 3 * t + ((f.a == p) ? 0 : (f.b == p) ? 1 : 2);
        }

        /// <summary>
        /// sorts keys (non-negative) and items by the keys, stably (equal keys keep the order of their items): a radix
        /// sort by 11-bit digits, in parallel for long arrays (ExactMeshEdgeGroups.SortByKey; Array.Sort of two arrays is
        /// not stable, and the runtime's generic sort over these types starts as unoptimized code.)
        /// </summary>
        internal static void sort_by_key(long[] keysIn, int[] itemsIn)
        {
            ExactMeshEdgeGroups.SortByKey(keysIn, itemsIn);
        }

        [MethodImpl(JitHints.Optimize)]
        static bool same_stack(List<int> a, List<int> b)
        {
            if (a == null || b == null)
                return a == b;
            if (a.Count != b.Count)
                return false;
            var set = new HashSet<int>(a);
            foreach (int x in b)
                if (set.Contains(x) == false)
                    return false;
            return true;
        }


        [MethodImpl(JitHints.Optimize)]
        int centroid(ExactMeshArrangement.OutputTriangle ot)
        {
            return arr.AddPoint(centroid_point(ot, true));
        }

        // the exact centroid of a piece (not added to the arrangement); canonical (reduced by the gcd) only if asked for:
        // the ray of front_crossings needs only its value
        [MethodImpl(JitHints.Optimize)]
        ExactPoint3 centroid_point(ExactMeshArrangement.OutputTriangle ot, bool canonical)
        {
            ExactPoint3 a = arr.Exact(ot.A), b = arr.Exact(ot.B), c = arr.Exact(ot.C);
            BigInteger wbc = b.W * c.W, wac = a.W * c.W, wab = a.W * b.W;
            if (canonical == false)
                return ExactPoint3.CreateUnreduced(
                    a.X * wbc + b.X * wac + c.X * wab,
                    a.Y * wbc + b.Y * wac + c.Y * wab,
                    a.Z * wbc + b.Z * wac + c.Z * wab,
                    3 * a.W * wbc);
            return ExactPoint3.Create(
                a.X * wbc + b.X * wac + c.X * wab,
                a.Y * wbc + b.Y * wac + c.Y * wab,
                a.Z * wbc + b.Z * wac + c.Z * wab,
                3 * a.W * wbc);
        }

        // point p (in the common plane of t and u) is in the closed triangle u
        [MethodImpl(JitHints.Optimize)]
        bool inside_coplanar(ExactMeshArrangement.InputTriangle t, ExactMeshArrangement.InputTriangle u, int p)
        {
            int s = arr.Orient(t, u.Corners[0], u.Corners[1], u.Corners[2]);
            for (int k = 0; k < 3; ++k)
                if (arr.Orient(t, u.Corners[k], u.Corners[(k + 1) % 3], p) * s < 0)
                    return false;
            return true;
        }


        /// <summary>
        /// Winding number of the mesh just in front of output piece i (on the side its source triangle's normal
        /// points to): signed crossings of a segment from the piece's centroid to a far point in front, without
        /// the triangles of the piece's stack. Exact; a new random direction is used if the segment passes
        /// through an edge or vertex.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        int front_winding(int i, int mesh, TriangleBoxTree tree, Random rng, List<int> stack, Center center)
        {
            int farIndex;
            return front_crossings(i, mesh, tree, rng, stack, center, true, null, out farIndex);
        }

        /// <summary>
        /// front_winding's signed crossings of the segment from the piece's centroid to the far point in front, and the far
        /// point used (its index in far, -1 without far). outsideBoxIsZero: a point outside the mesh's box has
        /// winding number 0 (true for a closed mesh; an open mesh's crossings are counted wherever the point is)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        int front_crossings(int i, int mesh, TriangleBoxTree tree, Random rng, List<int> stack, Center center, bool outsideBoxIsZero,
            FarPoints far, out int farIndex, int firstAttempt = 0, int sourceTriangle = -1)
        {
            farIndex = -1;
            // (i < 0: the crossings at the point itself, a point on no triangle of the mesh: no source triangle to skip and
            // no front side, t3a_cull; or, with sourceTriangle, the point is on that input triangle, which is skipped, and
            // the ray starts into its front side: front_of_triangle)
            int source = i >= 0 ? arr.Output[i].Source : sourceTriangle;
            bool hasSrc = source >= 0;
            ExactMeshArrangement.InputTriangle src = hasSrc ? arr.Triangles[source] : default(ExactMeshArrangement.InputTriangle);
            List<int> tris = arr.MeshTriangles[mesh];

            BigInteger[] min, max;
            mesh_bounds(mesh, out min, out max);
            ExactPoint3 P = center.P;
            // outside the box of the mesh: winding number 0
            for (int k = 0; k < 3 && outsideBoxIsZero; ++k)
                if (P[k] < min[k] * P.W || P[k] > max[k] * P.W)
                    return 0;
            BigInteger ext = BigInteger.One;
            for (int k = 0; k < 3 && far == null; ++k)
                ext = BigInteger.Max(ext, max[k] - min[k] + 1);

            Vector3d pv = center.Input;
            // pad: the rounding of the point to double (relative 1e-16), with a wide margin
            double pad = 1e-9 * (Math.Abs(pv.x) + Math.Abs(pv.y) + Math.Abs(pv.z)) + 1e-300;
            // grid coordinates of the point as doubles, for the filtered plane sides
            Vector3d g = center.Grid();
            double gx = g.x, gy = g.y, gz = g.z;
            for (int attempt = firstAttempt; attempt < firstAttempt + 200; ++attempt) {
                ExactPoint3 Rp;
                double rx, ry, rz;
                Vector3d rv;
                int j = -1;
                if (far != null) {
                    // (one of the mesh's precomputed far points, FarPoints, chosen by a hash of the seed, the piece and the
                    // attempt: deterministic in any thread order, no generator per piece)
                    ulong h = unchecked((ulong)(uint)Seed * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)i * 0xBF58476D1CE4E5B9UL ^ (ulong)(uint)attempt * 0x94D049BB133111EBUL);
                    h = (h ^ (h >> 31)) * 0xD6E8FEB86659FD93UL;
                    h ^= h >> 32;
                    j = (int)(h % (ulong)far.R.Length);
                    Rp = far.R[j];
                    rx = far.Grid[j].x; ry = far.Grid[j].y; rz = far.Grid[j].z;
                    rv = far.Input[j];
                } else {
                    Rp = far_point(min, max, ext, rng);
                    rx = (double)Rp.X; ry = (double)Rp.Y; rz = (double)Rp.Z;
                    rv = Vector3d.Zero;
                }
                // the segment must start into the front side of the piece: the sign of n . (R - P), in doubles where the
                // error bound decides (R is far: almost always), else exact
                if (hasSrc) {
                    int frontSign = DisableFilters ? 2 : front_side_filtered(src.PlaneApprox, rx, ry, rz, gx, gy, gz);
                    if (frontSign == 2) {
                        BigInteger front = src.NX * (Rp.X * P.W - P.X) + src.NY * (Rp.Y * P.W - P.Y) + src.NZ * (Rp.Z * P.W - P.Z);
                        frontSign = front.Sign;
                    }
                    if (frontSign <= 0)
                        continue;
                }
                if (far == null)
                    rv = arr.ToInputVector(Rp);
                Vector3d gp = new Vector3d(gx, gy, gz), gr = new Vector3d(rx, ry, rz);

                int winding = 0;
                bool degenerate = false;
                long sides = 0, exactSides = 0;
                tree.QuerySegment(pv, rv, pad, (k) => {
                    if (degenerate) return;
                    int ti = tris[k];
                    var U = arr.Triangles[ti];
                    if (U.Degenerate || ti == source || (stack != null && stack.Contains(ti))) return;
                    // sides of the plane: in doubles where the error bound decides, else exact
                    sides++;
                    int sr = DisableFilters ? 2 : plane_side_filtered(U.PlaneApprox, rx, ry, rz);
                    if (sr == 2) {
                        sr = ExactLimbSigns.PlaneSide(U.P.A, U.P.B, U.P.C, U.P.D, Rp.X, Rp.Y, Rp.Z);
                        exactSides++;
                    }
                    if (sr == 0) { degenerate = true; return; }
                    sides++;
                    int sp = DisableFilters ? 2 : plane_side_filtered(U.PlaneApprox, gx, gy, gz);
                    if (sp == 2) {
                        sp = PreparedLimbs.PlaneSide(plane_limbs(U, ti), center.Prepared);
                        exactSides++;
                    }
                    // sp == 0: the point is in the plane but not in the triangle (it would be in the stack)
                    if (sp == 0 || sp == sr) return;
                    // (the corners' exact points only when a filter fails: most are integer points with double
                    // coordinates, whose doubles the arrangement keeps)
                    int c0 = U.Corners[0], c1 = U.Corners[1], c2 = U.Corners[2];
                    Vector3d d0 = corner_double(c0), d1 = corner_double(c1), d2 = corner_double(c2);
                    int o0 = orient3d_filter(ref gp, ref gr, ref d0, ref d1);
                    int o1 = orient3d_filter(ref gp, ref gr, ref d1, ref d2);
                    int o2 = orient3d_filter(ref gp, ref gr, ref d2, ref d0);
                    if (o0 == 2 || o1 == 2 || o2 == 2) {
                        // (the corners' exact points once, for the orientations the filter did not decide)
                        ExactPoint3 e0 = arr.Exact(c0), e1 = arr.Exact(c1), e2 = arr.Exact(c2);
                        if (o0 == 2) o0 = orient3d_exact(P, Rp, e0, e1);
                        if (o1 == 2) o1 = orient3d_exact(P, Rp, e1, e2);
                        if (o2 == 2) o2 = orient3d_exact(P, Rp, e2, e0);
                    }
                    if (o0 == 0 || o1 == 0 || o2 == 0) {
                        // the line passes through an edge or vertex: only a problem if it is the triangle's
                        if ((o0 >= 0 && o1 >= 0 && o2 >= 0) || (o0 <= 0 && o1 <= 0 && o2 <= 0))
                            degenerate = true;
                        return;
                    }
                    // leaving through the front side (towards the normal) counts +1, entering -1
                    if (o0 == o1 && o1 == o2)
                        winding += sr;
                });
                System.Threading.Interlocked.Add(ref windingSides, sides);
                System.Threading.Interlocked.Add(ref windingExactSides, exactSides);
                if (degenerate == false) {
                    farIndex = j;
                    return winding;
                }
            }
            throw new InvalidOperationException("ExactMeshBoolean: no non-degenerate ray found");
        }

        // the point a patch's winding numbers are evaluated at, with its doubles (computed once per patch)
        internal sealed class Center
        {
            ExactPoint3 p;
            bool hasP;
            readonly ExactMeshBoolean owner;
            readonly ExactMeshArrangement.OutputTriangle piece;
            Vector3d input;
            bool hasInput;
            Vector3d grid;
            bool hasGrid;
            public Center(ExactPoint3 p) { this.p = p; hasP = true; }
            readonly LocalFrame frame;
            // (L2: the exact centroid of a piece only when it is needed: a filter that fails, or the piece's own ray;
            // the filters take it from its corners in the frame of its input triangle)
            public Center(ExactMeshBoolean owner, ExactMeshArrangement.OutputTriangle piece, LocalFrame frame) { this.owner = owner; this.piece = piece; this.frame = frame; }
            // (T5: the same piece in another input triangle's frame; its exact centroid is the other's, computed once)
            readonly Center same;
            public Center(ExactMeshBoolean owner, ExactMeshArrangement.OutputTriangle piece, LocalFrame frame, Center same) : this(owner, piece, frame) { this.same = same; }
            PreparedLimbs prepared;
            bool countedExact;
            void count_exact()
            {
                if (frame != null && countedExact == false) {
                    countedExact = true;
                    System.Threading.Interlocked.Increment(ref owner.tracedExactCentroids);
                }
            }
            /// <summary> P's limbs, loaded once (#1047: a centroid meets the planes of many triangles) </summary>
            public PreparedLimbs Prepared
            {
                get {
                    if (same != null)
                        return same.Prepared;
                    PreparedLimbs l = System.Threading.Volatile.Read(ref prepared);
                    if (l == null) {
                        if (hasP == false && owner != null) {
                            ExactMeshArrangement a = owner.arr;
                            int ra = a.ExactRef(piece.A), rb = a.ExactRef(piece.B), rc = a.ExactRef(piece.C);
                            if (ra > 0 && rb > 0 && rc > 0) {
                                l = PreparedLimbs.FromCentroid(ref a.FixedPoint(ra), ref a.FixedPoint(rb), ref a.FixedPoint(rc));
                                if (l != null)
                                    count_exact();
                            }
                        }
                        if (l == null) {
                            ExactPoint3 q = P;
                            l = new PreparedLimbs(q.X, q.Y, q.Z, q.W);
                        }
                        System.Threading.Volatile.Write(ref prepared, l);
                    }
                    return l;
                }
            }
            public ExactPoint3 P
            {
                get {
                    if (same != null)
                        return same.P;
                    if (hasP == false) {
                        p = owner.centroid_point(piece, false);
                        count_exact();
                        hasP = true;
                    }
                    return p;
                }
            }
            /// <summary> ToInputVector(P) </summary>
            public Vector3d Input
            {
                get {
                    if (hasInput == false) {
                        input = owner.arr.ToInputVector(P);
                        hasInput = true;
                    }
                    return input;
                }
                set { input = value; hasInput = true; }
            }
            Vector3d gridDouble, approx;
            double approxError;
            bool hasGridDouble, hasApprox;
            // the grid coordinates as doubles, without the tiny-coordinate check of Grid (for the Antipodal boundary sum),
            // when first needed (L2 asks for them several times per piece)
            public Vector3d GridDouble()
            {
                if (hasGridDouble == false) {
                    gridDouble = new Vector3d(ExactPoint3.ToDouble(P.X, P.W, 0), ExactPoint3.ToDouble(P.Y, P.W, 0), ExactPoint3.ToDouble(P.Z, P.W, 0));
                    hasGridDouble = true;
                }
                return gridDouble;
            }
            // (#719: in grid units times 2^-shift, FarPoints.Shift; GridDouble for 0)
            public Vector3d GridDouble(int shift)
            {
                if (shift == 0)
                    return GridDouble();
                return new Vector3d(ExactPoint3.ToDouble(P.X, P.W, -shift), ExactPoint3.ToDouble(P.Y, P.W, -shift), ExactPoint3.ToDouble(P.Z, P.W, -shift));
            }
            Vector3d local;
            double localError;
            bool hasLocal;
            /// <summary>
            /// L2: the centroid in the frame of its input triangle, from its corners there (each the exact difference to the
            /// frame's origin, rounded once: error at most LocalFrame.PointError per coordinate), and a bound of its absolute
            /// error per coordinate: the exact centroid is (A + B + C) / 3 (centroid_point), so a third of the corners'
            /// bounds, plus the rounding of both sums and the division, at most 2 u m (1 + u) / 3 + u m (1 + 2u) / 3 &lt;=
            /// u m (1 + 3u) for m the sum of the corners' magnitudes (u = 2^-53), taken as 1.2e-16 m. NaN where a corner is
            /// (tiny coordinates)
            /// </summary>
            public Vector3d Local(out double error)
            {
                if (hasLocal == false) {
                    Vector3d a = frame.Corner(piece.A), b = frame.Corner(piece.B), c = frame.Corner(piece.C);
                    local = (a + b + c) / 3;
                    double m = 0;
                    for (int k = 0; k < 3; ++k)
                        m = MathUtil.MaxExact(m, Math.Abs(a[k]) + Math.Abs(b[k]) + Math.Abs(c[k]));
                    localError = (LocalFrame.PointError(a) + LocalFrame.PointError(b) + LocalFrame.PointError(c)) / 3 * (1 + 1e-15) + 1.2e-16 * m;
                    hasLocal = true;
                }
                error = localError;
                return local;
            }
            /// <summary>
            /// L2: the centroid in grid coordinates from Local and the frame's origin, and a bound of its absolute error per
            /// coordinate (LocalFrame.ToGrid)
            /// </summary>
            public Vector3d Approx(out double error)
            {
                double le;
                Vector3d l = Local(out le);
                return frame.ToGrid(l, le, out error);
            }
            // the grid coordinates as doubles (grid_coord), when first needed
            public Vector3d Grid()
            {
                if (hasGrid == false) {
                    grid = new Vector3d(grid_coord(P.X, P.W), grid_coord(P.Y, P.W), grid_coord(P.Z, P.W));
                    hasGrid = true;
                }
                return grid;
            }
        }

        // a far point for the ray of front_crossings: centre of the mesh's box plus a random direction (one axis at full length
        // 1000, the others in -1000..1000) times 4 times the box's extent, so the segment leaves the box
        static ExactPoint3 far_point(BigInteger[] min, BigInteger[] max, BigInteger ext, Random rng)
        {
            int axis = rng.Next(3);
            long[] dir = new long[3];
            for (int k = 0; k < 3; ++k)
                dir[k] = rng.Next(-1000, 1001);
            dir[axis] = (rng.Next(2) == 0) ? -1000 : 1000;
            BigInteger[] R = new BigInteger[3];
            for (int k = 0; k < 3; ++k)
                R[k] = (min[k] + max[k]) / 2 + dir[k] * ext * 4;
            return ExactPoint3.FromInteger(R[0], R[1], R[2]);
        }

        // far points of a mesh, computed once (exact, as doubles in grid units and in input coordinates): the per-piece rays of
        // the Antipodal Method pick one of them instead of constructing a new one per attempt (no exact arithmetic per ray)
        sealed class FarPoints
        {
            public ExactPoint3[] R;
            public Vector3d[] Grid, Input;
            // (#719: the Antipodal sums of the mesh in grid units times 2^-Shift, Shift > 0 only where a difference of two
            // points of the far points' box could exceed 2^500, so that no square overflows; Scaled the far points and
            // Segments the boundary segments at that scale, Grid and the mesh's antipodalSegments themselves for Shift 0)
            public int Shift;
            public double Scale = 1;
            public Vector3d[] Scaled, Segments;
            // (lever 1: the tree over Segments' chains, null for a short boundary or with AntipodalHierarchical off)
            public AntipodalTree Tree;
        }

        FarPoints far_points(int mesh, int count)
        {
            BigInteger[] min, max;
            mesh_bounds(mesh, out min, out max);
            // (the extent of the box of all meshes: every centroid lies within it, so the segment to a far point leaves the
            // mesh's box for good, whatever the direction; with the mesh's own extent, a piece of a much larger mesh far away
            // could see the line come back into the box beyond the far point)
            BigInteger ext = BigInteger.One;
            for (int m = 0; m < arr.Meshes.Count; ++m) {
                BigInteger[] mmin, mmax;
                mesh_bounds(m, out mmin, out mmax);
                for (int k = 0; k < 3; ++k)
                    ext = BigInteger.Max(ext, BigInteger.Max(mmax[k], max[k]) - BigInteger.Min(mmin[k], min[k]) + 1);
            }
            var rng = new Random(unchecked(Seed + 7919 * (mesh + 1)));
            var f = new FarPoints() { R = new ExactPoint3[count], Grid = new Vector3d[count], Input = new Vector3d[count] };
            for (int j = 0; j < count; ++j) {
                f.R[j] = far_point(min, max, ext, rng);
                f.Grid[j] = new Vector3d((double)f.R[j].X, (double)f.R[j].Y, (double)f.R[j].Z);
                f.Input[j] = arr.ToInputVector(f.R[j]);
            }
            // (#719: the far points lie within 4001 ext of the box's centre on each axis, so every difference of the
            // Antipodal sum, of a far point, a centroid or a segment end, has a norm below 2^13 ext; above 2^500 its square
            // could overflow, and the doubles of the grid themselves above 2^1024: the sums of this mesh are then evaluated
            // at the exact scale 2^-Shift, converted from the exact coordinates, which leaves every term's angle and the
            // ratios of its error bound as they are)
            f.Shift = Math.Max(0, (int)ExactPoint3.BitLength(ext) + 13 - 500);
            if (f.Shift > 0) {
                f.Scale = ExactPoint3.ScaleB(1, -f.Shift);
                f.Scaled = new Vector3d[count];
                for (int j = 0; j < count; ++j)
                    f.Scaled[j] = new Vector3d(ExactPoint3.ToDouble(f.R[j].X, BigInteger.One, -f.Shift),
                        ExactPoint3.ToDouble(f.R[j].Y, BigInteger.One, -f.Shift), ExactPoint3.ToDouble(f.R[j].Z, BigInteger.One, -f.Shift));
            } else
                f.Scaled = f.Grid;
            return f;
        }

        // plane sides evaluated by front_winding, and how many of them exactly (the filter could not decide)
        long windingSides, windingExactSides;

        /// <summary>
        /// sign of n . (r - g) for the normal n = pa[0..2] (doubles with relative error at most 2^-52 each,
        /// InputTriangle.PlaneApprox) and points r, g given by doubles with relative error at most 2^-52 each; 2 if the error
        /// bound does not decide (also for overflow or tiny values, and for coordinates below TinyCoordinate)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int front_side_filtered(double[] pa, double rx, double ry, double rz, double gx, double gy, double gz)
        {
            if (tiny(rx) || tiny(ry) || tiny(rz) || tiny(gx) || tiny(gy) || tiny(gz))
                return 2;
            double a = pa[0] * (rx - gx), b = pa[1] * (ry - gy), c = pa[2] * (rz - gz);
            double mag = Math.Abs(pa[0]) * (Math.Abs(rx) + Math.Abs(gx)) + Math.Abs(pa[1]) * (Math.Abs(ry) + Math.Abs(gy))
                + Math.Abs(pa[2]) * (Math.Abs(rz) + Math.Abs(gz));
            // per term: 2^-52 (coefficient) + 2^-52 (each coordinate) + 2^-53 (difference) + 2^-53 (product), of mag;
            // the sum adds 2 * 2^-53 of mag: below 6 * 2^-52 * mag, taken generously
            double bound = 1e-14 * mag;
            if (!(mag < double.MaxValue) || mag < 1e-290)
                return 2;
            double v = a + b + c;
            if (v > bound) return 1;
            if (v < -bound) return -1;
            return 2;
        }

        /// <summary>
        /// sign of A x + B y + C z - D for a plane given by doubles pa[0..3] (each with relative error at most
        /// 2^-52, ExactMeshArrangement.InputTriangle.PlaneApprox) at a point given by doubles (relative error at
        /// most 2^-52 each); 2 if the error bound does not decide (also for overflow or tiny values, and for
        /// coordinates below TinyCoordinate, where the relative error of the rounding is not bounded)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int plane_side_filtered(double[] pa, double x, double y, double z)
        {
            if (tiny(x) || tiny(y) || tiny(z))
                return 2;
            double a = pa[0] * x, b = pa[1] * y, c = pa[2] * z, d = pa[3];
            double mag = Math.Abs(a) + Math.Abs(b) + Math.Abs(c) + Math.Abs(d);
            // per term: 2^-52 (coefficient) + 2^-52 (coordinate) + 2^-53 (product); the sum adds 3 * 2^-53 of
            // mag: below 8 * 2^-52 * mag, taken generously
            double bound = 1e-14 * mag;
            if (!(mag < double.MaxValue) || mag < 1e-290)
                return 2;
            double v = a + b + c - d;
            if (v > bound) return 1;
            if (v < -bound) return -1;
            return 2;
        }

        /// <summary>
        /// T5: the sign of A x + B y + C z - D for a plane given by doubles pa[0..3] (each with relative error at most 2^-52,
        /// as plane_side_filtered) at a point given by doubles within e of the exact one per coordinate: the exact value at
        /// the exact point differs from the computed one by at most (|A| + |B| + |C|) e for the coordinates' errors (the
        /// coefficients |pa_k| (1 + 2^-52) bound |A| etc.) plus, as in plane_side_filtered, below 8 * 2^-52 of the terms'
        /// magnitudes for the coefficients' errors and the roundings (taken as 1e-14); 2 where that does not decide
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int plane_side_abs(double[] pa, Vector3d x, double e)
        {
            double a = pa[0] * x.x, b = pa[1] * x.y, c = pa[2] * x.z, d = pa[3];
            double mag = Math.Abs(a) + Math.Abs(b) + Math.Abs(c) + Math.Abs(d);
            if (!(mag < double.MaxValue) || mag < 1e-290)
                return 2;
            double bound = 1e-14 * mag + (Math.Abs(pa[0]) + Math.Abs(pa[1]) + Math.Abs(pa[2])) * e * (1 + 1e-15);
            double v = a + b + c - d;
            if (v > bound) return 1;
            if (v < -bound) return -1;
            return 2;
        }

        readonly Dictionary<int, DMeshAABBTree3> windingTrees = new Dictionary<int, DMeshAABBTree3>();
        // #1587: per Antipodal mesh, its fast-winding tree for the rim's branch of antipodal_front_winding, built on first use
        readonly Dictionary<int, TreeSlot> antipodalWindingTrees = new Dictionary<int, TreeSlot>();
        sealed class TreeSlot { public DMeshAABBTree3 Tree; }

        // the tree of an open mesh for its fast winding numbers: classify builds one for every open mesh off the Antipodal
        // path before its parallel loops, which only read here (#882: a lazy build inside them raced on the dictionary).
        // Asking for any other mesh's tree is a defect of the caller
        [MethodImpl(JitHints.Optimize)]
        DMeshAABBTree3 winding_tree(int mesh)
        {
            DMeshAABBTree3 tree;
            TreeSlot slot;
            // (#1587: an Antipodal mesh's tree, for the rim's branch: built on first use; two threads that ask at once may
            // both build it, from the mesh only, so the same tree, and the first one published is used by all)
            if (windingTrees.TryGetValue(mesh, out tree) == false && antipodalWindingTrees.TryGetValue(mesh, out slot)) {
                tree = System.Threading.Volatile.Read(ref slot.Tree);
                if (tree == null) {
                    System.Threading.Interlocked.CompareExchange(ref slot.Tree, new_winding_tree(mesh), null);
                    tree = System.Threading.Volatile.Read(ref slot.Tree);
                }
                return tree;
            }
            if (tree == null)
                throw new InvalidOperationException("ExactMeshBoolean: no fast-winding tree was built for open mesh " + mesh);
            return tree;
        }

        // the stored winding tree of an open mesh after Compute, null if none (FastWindingParallelBuildTests)
        internal DMeshAABBTree3 StoredWindingTree(int mesh)
        {
            return windingTrees.TryGetValue(mesh, out DMeshAABBTree3 tree) ? tree : null;
        }

        // a tree with its fast-winding cache built (reads only the mesh: safe to call concurrently for different meshes)
        DMeshAABBTree3 new_winding_tree(int mesh)
        {
            var tree = new DMeshAABBTree3(arr.Meshes[mesh], true);
            tree.FastWindingNumber(Vector3d.Zero);
            return tree;
        }

        /// <summary>
        /// Generalized winding number of an open mesh just in front of output piece i: the fast winding number at
        /// the piece's centroid without the triangles the centroid lies on (they are evaluated directly by the
        /// tree, so subtracting the same terms removes them), each of which adds -1/2 in front (+1/2 behind)
        /// if oriented like the piece, the opposite otherwise.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        double front_generalized_winding(int i, int mesh, List<int> stack)
        {
            var ot = arr.Output[i];
            var src = arr.Triangles[ot.Source];
            DMesh3 m = arr.Meshes[mesh];
            DMeshAABBTree3 tree = winding_tree(mesh);
            // (the generalized winding number is approximate: the centroid of the corners in doubles is enough)
            Vector3d pv = (arr.PointToVector(ot.A) + arr.PointToVector(ot.B) + arr.PointToVector(ot.C)) / 3;
            double w = tree.FastWindingNumber(pv);
            List<int> on = stack ?? new List<int>() { ot.Source };
            foreach (int ti in on) {
                var U = arr.Triangles[ti];
                if (U.Mesh != mesh || U.Degenerate)
                    continue;
                Index3i t = m.GetTriangle(U.Tid);
                w -= MathUtil.TriSolidAngle(m.GetVertex(t.a), m.GetVertex(t.b), m.GetVertex(t.c), ref pv) / MathUtil.FourPI;
                // (RegionClipping: a centroid on a flat edge of a region lies in two of its triangles: one sheet, one -1/2 or +1/2; the solid angles
                // above stay per triangle, the tree evaluates each of them)
                if (stack != null && RegionClipping && region_listed_before(stack, ti))
                    continue;
                int dot = ExactLimbSigns.Dot(src.NX, src.NY, src.NZ, U.NX, U.NY, U.NZ);
                w -= (dot > 0) ? 0.5 : -0.5;
            }
            return w;
        }

        // per open mesh evaluated by the Antipodal Method: its boundary segments (pairs of input points, BoundarySegments)
        readonly Dictionary<int, Vector3d[]> antipodalSegments = new Dictionary<int, Vector3d[]>();
        // and its far points for the rays (far_points)
        readonly Dictionary<int, FarPoints> antipodalFar = new Dictionary<int, FarPoints>();

        /// <summary>
        /// Generalized winding number of an open mesh just in front of output piece i by the Antipodal Method (Martens,
        /// Trettner, Bessmeltsev, The Antipodal Method, 2026, eq. 6 and 9): the exact signed crossings chi of a ray from the
        /// piece's centroid into its front side (front_crossings: the triangles of the piece's stack skipped, so chi is the
        /// count just in front of the piece), plus 1/(4 pi) times the sum over the mesh's boundary segments (a, b) of the
        /// signed area 2 atan2(A.(B x x1), 1 + A.B + A.x1 + B.x1) of the spherical triangle of A, B (the unit vectors from
        /// the centroid to a and b) and x1, the direction opposite to the ray (Van Oosterom and Strackee). The boundary sum
        /// is continuous across the mesh's own triangles, so no correction for the triangles the piece lies on is needed
        /// (unlike the fast winding number on the surface). Exact up to the rounding of the boundary sum; no far-field
        /// approximation. A ray whose opposite direction passes through a boundary segment (the term is undefined) is
        /// replaced by another. A value within the error bound of the sum of a half-integer is returned as that
        /// half-integer (in front of a flat part of an open sheet the value is exactly k + 1/2: the tie of the threshold is
        /// then decided by its rule, not by the rounding of the sum, so the same with every ray). A true value within the
        /// bound of k + 1/2 but not equal to it is read as k + 1/2 too (the threshold gives k): the one place where the
        /// result is not exact; the bound is about 1e-13 per boundary segment (1e-10 at 1000 segments), more for a
        /// centroid next to a segment, at most 1e-6 in all (a ray with a larger bound, or with an ill-conditioned term, is
        /// replaced). #1587: a value that no ray decides so is evaluated once more with the wide bound (WideBound), taken
        /// only where it decides the threshold, and a centroid that this does not decide either (within the rounding of a
        /// segment) gets the fast winding number (the rim's branch, counted). The bound depends on the ray: an exact tie is snapped with every
        /// ray, a value within the bound of a tie but not on it can be snapped with one ray and not with another (one Seed
        /// gives one result). The sum uses portable_atan2, so the value is the same bits on CoreCLR and .NET Framework.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        double antipodal_front_winding(int i, int mesh, List<int> stack, Vector3d[] segments, Center center)
        {
            double bound;
            return antipodal_front_winding(i, mesh, stack, segments, center, out bound);
        }

        // as above; bound: the error bound of the value, or -1 where it was snapped to a half-integer or is undecided
        [MethodImpl(JitHints.Optimize)]
        double antipodal_front_winding(int i, int mesh, List<int> stack, Vector3d[] segments, Center center, out double usedBound)
        {
            int chi, far;
            return antipodal_front_winding(i, mesh, stack, segments, center, out usedBound, out chi, out far);
        }

        // as above, also with the signed crossings chi of the ray that gave the value and the index of its far point (-1 where
        // the value is undecided)
        [MethodImpl(JitHints.Optimize)]
        double antipodal_front_winding(int i, int mesh, List<int> stack, Vector3d[] segments, Center center, out double usedBound,
            out int usedChi, out int usedFar)
        {
            usedBound = -1;
            usedChi = 0;
            usedFar = -1;
            // (in grid coordinates, relative to the arrangement's centre: their rounding is relative to the model's size,
            // not to its distance from the origin, eg UTM coordinates; the segments are converted once, antipodal_grid)
            FarPoints far = antipodalFar[mesh];
            // (#719: at the mesh's scale, the segments of that scale)
            Vector3d p = center.GridDouble(far.Shift);
            double pm = Math.Abs(p.x) + Math.Abs(p.y) + Math.Abs(p.z);
            if (far.Shift > 0)
                segments = far.Segments;
            // (#1587: the rays whose bound was too large, for the wide bound below)
            int[] rays = null;
            int tried = 0;
            bool onSegment = false;
            for (int attempt = 0; attempt < 20; ++attempt) {
                int j;
                // (attempts continue the hash sequence of front_crossings: a new far point each time)
                int chi = front_crossings(i, mesh, arr.Trees[mesh], null, stack, center, false, far, out j, 200 * attempt);
                Vector3d x1 = -(far.Scaled[j] - p).Normalized;
                double w, bound;
                // (lever 1: the hierarchical sum first, taken where its interval decides the threshold of the full sum,
                // which then does not snap: design note section 2)
                if (far.Tree != null) {
                    double wh, bh, fb;
                    if (antipodal_tree_value(p, pm, x1, chi, far.Segments, far.Tree, AntipodalTheta, 0, 0, out wh, out bh, out fb) == 0 && tree_decides(wh, bh, fb)) {
                        System.Threading.Interlocked.Increment(ref hierUsed);
                        usedBound = bh;
                        usedChi = chi;
                        usedFar = j;
                        return wh;
                    }
                    System.Threading.Interlocked.Increment(ref hierFallbacks);
                }
                int status = antipodal_value(p, pm, x1, chi, segments, out w, out bound);
                if (status == 1) {
                    // (the centroid on or next to a segment: undecided whatever the ray; #1587: within about 1.2 tol of
                    // the angle, no ray and no wider bound decides it: straight to the rim's branch below)
                    onSegment = true;
                    break;
                }
                if (status == 2) {
                    if (rays == null)
                        rays = new int[40];
                    rays[2 * tried] = chi;
                    rays[2 * tried + 1] = j;
                    tried++;
                    continue;
                }
                // a value within the error of a half-integer is that half-integer: just in front of a flat part of an
                // open sheet the winding number is exactly k + 1/2, and the rounding of the sum must not decide the
                // threshold (ceil(w - 1/2) reads k + 1/2 as k, whatever the ray)
                double snapped = snap_half(w, bound);
                if (snapped != w)
                    System.Threading.Interlocked.Increment(ref antipodalSnapped);
                else
                    usedBound = bound;
                usedChi = chi;
                usedFar = j;
                return snapped;
            }
            // (no usable ray: undecided. #1587: not read as outside. The same rays once more with the wide bound, taken
            // only where it decides the threshold: the value farther than its bound from every half-integer, so no snap;
            // a bound above 1e-6 is no more a guess there, it is a bound, and the threshold of the exact value is that of
            // w. Not used for the per-patch or traced margins (usedBound stays -1))
            System.Threading.Interlocked.Increment(ref antipodalUndecided);
            for (int k = 0; k < (onSegment ? 0 : tried); ++k) {
                int chi = rays[2 * k], j = rays[2 * k + 1];
                Vector3d x1 = -(far.Scaled[j] - p).Normalized;
                double w, bound, roundingBound;
                int status = antipodal_value(p, pm, x1, chi, segments, out w, out bound, out roundingBound, 0, 0, WideBound);
                if (status == 1)
                    break;
                if (status == 0 && Math.Abs(w - (Math.Floor(w) + 0.5)) > bound) {
                    System.Threading.Interlocked.Increment(ref antipodalWide);
                    return w;
                }
            }
            // (#1587, the rim's branch: nothing above decides it, the centroid is within the rounding error of a boundary
            // segment (or no ray's bound decides), where the winding number takes every value between its two sides.
            // Owner decision 2026-11-25: the fast winding number of the piece (front_generalized_winding, the route of an
            // open mesh above the cap of segments: no error bound, a value read as it is), counted in
            // Counts["antipodal_fast_winding"]; with UnresolvedByFastWinding false Compute() fails with Status OpenInput
            // instead. Never 0.5 read as outside. The fast value is deterministic on one runtime (its tree is built once,
            // from the mesh only, and read concurrently), but it uses Math.Atan2 (MathUtil.TriSolidAngle), whose last bit
            // may differ between runtimes, as on the fast-winding route)
            System.Threading.Interlocked.Increment(ref antipodalUnresolved);
            if (UnresolvedByFastWinding) {
                System.Threading.Interlocked.Increment(ref antipodalFastWinding);
                return front_generalized_winding(i, mesh, stack);
            }
            return 0.5;
        }

        // #1587: the rim's branch of antipodal_front_winding: true (owner decision 2026-11-25) takes the fast winding number
        // where nothing else decides, false makes Compute() fail with Status OpenInput (tests)
        internal bool UnresolvedByFastWinding = true;

        // #1587: the limit of the error bound of an undecided Antipodal value evaluated once more (antipodal_front_winding):
        // below 1/2, so a value farther than its bound from every half-integer is possible; each term then needs
        // tol <= 0.4 hypot (antipodal_sum)
        internal const double WideBound = 0.25;


        /// <summary>
        /// The Antipodal value chi + (the boundary sum) / (4 pi) at the point p (grid doubles, pm its L1 size) for the ray
        /// whose opposite direction is x1, chi that ray's signed crossings, and its error bound. Returns 0 (w, bound), 1 if
        /// the point is on or next to a segment (undecided whatever the ray), 2 if this ray does not give a value within
        /// the bound (the ray through a segment, an ill-conditioned term, or a bound above maxBound: another ray). maxBound
        /// is 1e-6, except where L2 evaluates at an approximated centroid and accepts a larger bound only for a value far
        /// enough from every half-integer.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        static int antipodal_value(Vector3d p, double pm, Vector3d x1, int chi, Vector3d[] segments, out double w, out double bound)
        {
            double roundingBound;
            return antipodal_value(p, pm, x1, chi, segments, out w, out bound, out roundingBound, 0, 0, 1e-6);
        }

        /// <summary>
        /// antipodal_value at a point with a further error (pointError as a distance, directionError of x1); roundingBound
        /// is the bound without them, as the evaluation at the exact point computes it (up to the change of the distances
        /// and of the terms' conditioning under the displacement, which the full bound's terms bound)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int antipodal_value(Vector3d p, double pm, Vector3d x1, int chi, Vector3d[] segments, out double w, out double bound,
            out double roundingBound, double pointError, double directionError, double maxBound)
        {
            // (#719: the sum with the plain norms; where a squared norm leaves [1e-200, 1e300], which the scale of the
            // mesh's sums (FarPoints.Shift) leaves only to differences next to the underflow range, once more with
            // scaled_norm out of it: no call and no further branch in the loop of the normal case)
            int status = antipodal_sum<PlainNorms>(p, pm, x1, chi, segments, out w, out bound, out roundingBound, pointError, directionError, maxBound);
            if (status == 3)
                status = antipodal_sum<SafeNorms>(p, pm, x1, chi, segments, out w, out bound, out roundingBound, pointError, directionError, maxBound);
            return status;
        }

        interface INormPolicy { bool Safe { get; } }
        struct PlainNorms : INormPolicy { public bool Safe { get { return false; } } }
        struct SafeNorms : INormPolicy { public bool Safe { get { return true; } } }

        // antipodal_value's sum; with PlainNorms 3 where a squared norm is out of range
        [MethodImpl(JitHints.Optimize)]
        static int antipodal_sum<T>(Vector3d p, double pm, Vector3d x1, int chi, Vector3d[] segments, out double w, out double bound,
            out double roundingBound, double pointError, double directionError, double maxBound) where T : struct, INormPolicy
        {
            w = 0.5;
            bound = 0;
            roundingBound = 0;
            double sum = 0, err = 0, abs = 0, errRounding = 0;
            for (int k = 0; k < segments.Length; k += 2) {
                Vector3d a = segments[k] - p, b = segments[k + 1] - p;
                // (#719: the squares in range, as Vector3d.Length computes the norm; out of it without them)
                double sa = a.x * a.x + a.y * a.y + a.z * a.z, sb = b.x * b.x + b.y * b.y + b.z * b.z;
                double la, lb;
                if (default(T).Safe) {
                    la = sa >= 1e-200 && sa <= 1e300 ? Math.Sqrt(sa) : scaled_norm(a.x, a.y, a.z);
                    lb = sb >= 1e-200 && sb <= 1e300 ? Math.Sqrt(sb) : scaled_norm(b.x, b.y, b.z);
                } else {
                    if (!(sa >= 1e-200 && sa <= 1e300 && sb >= 1e-200 && sb <= 1e300))
                        return 3;
                    la = Math.Sqrt(sa);
                    lb = Math.Sqrt(sb);
                }
                // the error of the unit vectors: the rounding of p and of the ends (relative 2^-52 of their L1 size, as
                // a distance), divided by the distance, plus the normalization; num and den are sums of a few products
                // of unit vectors, so their errors are a small multiple of it (taken generously: 16 times)
                // (pointError: a further error of p as a distance, directionError: of x1, both 0 for an exact point's
                // rounding alone, L2's approximated centroids give them)
                double ea = (2.3e-16 * (pm + Math.Abs(segments[k].x) + Math.Abs(segments[k].y) + Math.Abs(segments[k].z)) + pointError) / la;
                double eb = (2.3e-16 * (pm + Math.Abs(segments[k + 1].x) + Math.Abs(segments[k + 1].y) + Math.Abs(segments[k + 1].z)) + pointError) / lb;
                double tol = 16 * (ea + eb + 1e-15 + directionError);
                double tolRounding = pointError == 0 && directionError == 0 ? tol
                    : 16 * (2.3e-16 * (pm + Math.Abs(segments[k].x) + Math.Abs(segments[k].y) + Math.Abs(segments[k].z)) / la
                        + 2.3e-16 * (pm + Math.Abs(segments[k + 1].x) + Math.Abs(segments[k + 1].y) + Math.Abs(segments[k + 1].z)) / lb + 1e-15);
                // (no error bound: a NaN point or end, or an infinite one, as on a grid whose doubles overflowed; not "on
                // the segment", which would decide 1/2 for every ray: another ray, and undecided if none gives a value;
                // review of #759)
                if (double.IsNaN(tol))
                    return 2;
                // (the point on or next to an end of the segment)
                if (!(tol < 0.01))
                    return 1;
                a /= la;
                b /= lb;
                // (a and b opposite: the point on or next to the segment. #1587: |a + b|, linear in the angle between -a and
                // b, against tol: the computed norm is within 2.01 (ea + eb) + 10u of the exact |A + B| of the exact unit
                // vectors, so a point on the segment (A + B = 0) always gives 1, a point that gives 1 has |A + B| at most
                // 1.2 tol, an angle of about 1.2 tol (a distance of about 1.2 tol la lb / (la + lb) from the segment), and
                // whatever gives 1 here also gave 1 to the test before it, 1 + a.b <= tol, so a value that was decided is
                // the same bits (tools/Z3Pilot/antipodal_segment.py, S1-S3; its relative-error model fails where an
                // operation's result is subnormal, eg the square of one tiny coordinate of a + b or a tiny product in a.b:
                // that error is absolute, at most a few times 2^-1075, and the margins of the lemmas absorb it). The old
                // test was quadratic in the angle against
                // a linear tol: it fired up to about tol^(1/2) away, u^(1/3) of the segment's length for a far point)
                Vector3d ab = a + b;
                if (ab.Length <= tol)
                    return 1;
                double num = a.Dot(b.Cross(x1)), den = 1 + a.Dot(b) + a.Dot(x1) + b.Dot(x1);
                // the branch cut of 2 atan2(num, den) is num = 0, den < 0 (the ray passes through the segment, where the
                // exact crossing count and the rounded sum could disagree by 1), and both near 0 is the singular point:
                // within the error, another ray
                if (Math.Abs(num) <= tol && den <= tol)
                    return 2;
                // (portable_atan2, not Math.Atan2: the runtime's atan2 differs by an ulp between runtimes, and a value
                // next to the edge of the snap could then be decided differently)
                // the error of the term: a perturbation of (den, num) by at most sqrt(2) tol turns its angle by at most
                // arcsin(sqrt(2) tol / hypot), below 1.0001 sqrt(2) tol / hypot while that ratio is below 0.02, so
                // twice the angle stays below 4 tol / hypot (the limit maxBound, at most 1e-4, on the whole sum keeps every
                // tol / hypot below pi 1e-4); num and den both small, the ray nearly through an end of the segment, makes
                // the term ill-conditioned and the bound large, so another ray is taken there
                // (#1587, the wide bound of an undecided value, maxBound above 1e-4: there the sum's limit does not keep
                // the ratio small, so each term needs tol <= 0.4 hypot; 4 tol / hypot then still bounds twice the angle,
                // which is at most 2 arcsin(sqrt 2 tol / hypot): T1 of tools/Z3Pilot/antipodal_segment.py)
                double hypot = Math.Sqrt(num * num + den * den);
                if (maxBound > 1e-4 && !(tol <= 0.4 * hypot))
                    return 2;
                double termError = 4 * tol / hypot;
                errRounding += 4 * tolRounding / hypot + 2 * PortableAtan2Error;
                double theta = 2 * portable_atan2(num, den);
                sum += theta;
                abs += Math.Abs(theta);
                // plus twice the error of portable_atan2 (PortableAtan2Error)
                err += termError + 2 * PortableAtan2Error;
            }
            // (the recursive summation: at most n u times the sum of the absolute terms)
            err += 2.3e-16 * (segments.Length / 2) * abs;
            w = chi + sum / MathUtil.FourPI;
            // (and the roundings of the division by 4 pi (also of 4 pi itself) and of the addition of chi)
            bound = err / MathUtil.FourPI + 2.3e-16 * (abs / MathUtil.FourPI + Math.Abs(w));
            roundingBound = (errRounding + 2.3e-16 * (segments.Length / 2) * abs) / MathUtil.FourPI + 2.3e-16 * (abs / MathUtil.FourPI + Math.Abs(w));
            // (a bound above 1e-6 would make the snap a guess: another ray; the bound is about 1e-13 per segment for a
            // point not next to one)
            if (!(bound <= maxBound))
                return 2;
            return 0;
        }

        // w, or the half-integer nearest to w (floor(w) + 1/2, exact for |w| below 2^52) if it is within bound of it
        internal static double snap_half(double w, double bound)
        {
            double half = Math.Floor(w) + 0.5;
            return Math.Abs(w - half) <= bound ? half : w;
        }

        // the bound of the absolute error of portable_atan2 (its result is at most pi; measured below 1e-15 against
        // Math.Atan2, PortableAtan2Tests; taken with a wide margin)
        internal const double PortableAtan2Error = 4e-15;

        /// <summary>
        /// atan2(y, x) from +, -, *, / and the square root only (IEEE, correctly rounded; the CoreCLR and .NET Framework
        /// JITs do not contract them to FMA; x87 on 32-bit .NET Framework rounds to 53 bits and differs only in the
        /// subnormal range, which the caller does not reach), so the same bits on these runtimes, unlike Math.Atan2. Reduced to atan(t), t in [0, 1], halved
        /// twice by atan(t) = 2 atan(t / (1 + sqrt(1 + t^2))) to |v| at most tan(pi / 16) (v^2 below 0.04), then the
        /// Taylor series to v^25 (the rest below 1e-17 v). atan2(+-0, +-0) is 0; otherwise the signs and quadrants of Math.Atan2.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static double portable_atan2(double y, double x)
        {
            double ax = Math.Abs(x), ay = Math.Abs(y);
            if (ax == 0 && ay == 0)
                return 0;
            bool swap = ay > ax;
            double t = swap ? ax / ay : ay / ax;
            double u = t / (1 + Math.Sqrt(1 + t * t));
            double v = u / (1 + Math.Sqrt(1 + u * u));
            double v2 = v * v;
            // sum over k of (-1)^k v^(2k+1) / (2k+1), k = 0..12, by Horner in v^2
            double s = 1.0 / 25;
            s = s * -v2 + 1.0 / 23; s = s * -v2 + 1.0 / 21; s = s * -v2 + 1.0 / 19; s = s * -v2 + 1.0 / 17;
            s = s * -v2 + 1.0 / 15; s = s * -v2 + 1.0 / 13; s = s * -v2 + 1.0 / 11; s = s * -v2 + 1.0 / 9;
            s = s * -v2 + 1.0 / 7; s = s * -v2 + 1.0 / 5; s = s * -v2 + 1.0 / 3; s = s * -v2 + 1;
            double a = 4 * (v * s);
            if (swap)
                a = Math.PI / 2 - a;
            if (x < 0)
                a = Math.PI - a;
            // (the sign bit of y, as Math.Atan2: atan2(-0, -1) is -pi)
            return BitConverter.DoubleToInt64Bits(y) < 0 ? -a : a;
        }

        // the cull test of the early-out (ExactMeshArrangement.CullTest): input triangle ti, whose box meets no box of the
        // closed mesh m, is wholly outside it (winding number 0 or less: the predicates of Difference and Intersection need
        // it positive): the exact crossings of a ray from its first corner, which lies on no triangle of mesh m
        bool cull_outside(int m, int ti)
        {
            var center = new Center(arr.Exact(arr.Triangles[ti].Corners[0]));
            center.Input = arr.ToInputVector(center.P);
            var rng = new Random(unchecked(Seed + 1000003 * ti + 7919 * m + 7));
            int farIndex;
            return front_crossings(-1, m, arr.Trees[m], rng, null, center, true, null, out farIndex) <= 0;
        }

        // pieces whose Antipodal value could not be decided (the centroid on or next to a boundary segment, or no usable ray);
        // #1587: of them, those decided by the wide bound, and those that nothing decided (Compute() fails)
        long antipodalUndecided, antipodalWide, antipodalUnresolved, antipodalFastWinding;
        // L1: the (patch, open mesh) pairs decided per patch, and the per-piece evaluations they saved
        long perPatchDecided, perPatchSaved;
        // L2: the evaluations by a carried ray, and the direct ones of the traced input triangles (references and fallbacks)
        long tracedCount, tracedDirect, tracedCarried, tracedExactCentroids, tracedCrossSteps, tracedCrossFallbacks, tracedCrossCandidates, tracedClusters;
        long coplanarTests, tracedExactSides;
        // L2: the boundary segments of the Antipodal meshes as exact grid points (antipodalSegments as doubles)
        readonly Dictionary<int, ExactPoint3[]> antipodalExact = new Dictionary<int, ExactPoint3[]>();
        // values the Antipodal Method snapped to a half-integer (snap_half)
        long antipodalSnapped;
        long hierUsed, hierFallbacks;

        /// <summary>
        /// Lever 1 (docs/design/EXACT_BOOLEAN_ANTIPODAL_HIERARCHICAL.md): the boundary chains of an Antipodal mesh and a
        /// binary tree over each chain. A chain runs head to tail; every segment keeps its a -> b direction, and a vertex
        /// with several outgoing segments starts another chain. A node is a run of consecutive segments of a chain. It
        /// stores, in the units of the segments it was built from (FarPoints.Segments, the mesh's scale):
        /// - its centre c, the mean of its points, and its radius r about it (rounded up);
        /// - the vector area va and the unsigned area AAbs about c of the closed polygon of the run and its chord;
        /// - the length Len of that polygon (rounded up) and the largest L1 norm M1 of its points.
        /// Built once per mesh, serially; the queries only read it.
        /// </summary>
        internal sealed class AntipodalTree
        {
            internal const int LeafSegments = 4;
            // per chain position, the segment's first index k in the segment array (its ends k and k + 1)
            public int[] Seg;
            public int[] Roots, Lo, Hi, Left, Right;
            public double[] Cx, Cy, Cz, R, Vx, Vy, Vz, AAbs, Len, M1, VaErr;
            readonly List<double> vaErr = new List<double>();
            readonly List<double> cx = new List<double>(), cy = new List<double>(), cz = new List<double>(), rr = new List<double>(),
                vx = new List<double>(), vy = new List<double>(), vz = new List<double>(), aa = new List<double>(), len = new List<double>(), m1 = new List<double>();
            readonly List<int> lo = new List<int>(), hi = new List<int>(), left = new List<int>(), right = new List<int>();

            public static AntipodalTree Build(Vector3d[] g)
            {
                int n = g.Length / 2;
                var starts = new Dictionary<Vector3d, List<int>>();
                var indegree = new Dictionary<Vector3d, int>();
                for (int s = 0; s < n; ++s) {
                    List<int> list;
                    if (starts.TryGetValue(g[2 * s], out list) == false)
                        starts[g[2 * s]] = list = new List<int>();
                    list.Add(s);
                    int c;
                    indegree.TryGetValue(g[2 * s + 1], out c);
                    indegree[g[2 * s + 1]] = c + 1;
                }
                var t = new AntipodalTree();
                var used = new bool[n];
                var order = new List<int>(n);
                var chains = new List<int>();
                // (chains from the segments whose start no segment ends at, then the loops)
                for (int pass = 0; pass < 2; ++pass)
                    for (int s0 = 0; s0 < n; ++s0) {
                        if (used[s0] || (pass == 0 && indegree.ContainsKey(g[2 * s0])))
                            continue;
                        chains.Add(order.Count);
                        int s = s0;
                        while (s >= 0) {
                            used[s] = true;
                            order.Add(2 * s);
                            int next = -1;
                            List<int> list;
                            if (starts.TryGetValue(g[2 * s + 1], out list))
                                foreach (int q in list)
                                    if (used[q] == false) {
                                        next = q;
                                        break;
                                    }
                            s = next;
                        }
                    }
                chains.Add(order.Count);
                t.Seg = order.ToArray();
                var roots = new int[chains.Count - 1];
                for (int c = 0; c + 1 < chains.Count; ++c)
                    roots[c] = t.node(g, chains[c], chains[c + 1]);
                t.Roots = roots;
                t.Lo = t.lo.ToArray(); t.Hi = t.hi.ToArray(); t.Left = t.left.ToArray(); t.Right = t.right.ToArray();
                t.Cx = t.cx.ToArray(); t.Cy = t.cy.ToArray(); t.Cz = t.cz.ToArray(); t.R = t.rr.ToArray();
                t.Vx = t.vx.ToArray(); t.Vy = t.vy.ToArray(); t.Vz = t.vz.ToArray(); t.AAbs = t.aa.ToArray(); t.Len = t.len.ToArray(); t.M1 = t.m1.ToArray(); t.VaErr = t.vaErr.ToArray();
                return t;
            }

            // the node of the chain positions lo .. hi - 1 and its subtree
            int node(Vector3d[] g, int a, int b)
            {
                int k = lo.Count;
                lo.Add(a); hi.Add(b); left.Add(-1); right.Add(-1);
                // the points: the start of every segment and the end of the last
                int count = b - a + 1;
                Vector3d sum = Vector3d.Zero;
                for (int q = a; q < b; ++q)
                    sum += g[Seg[q]];
                Vector3d last = g[Seg[b - 1] + 1];
                sum += last;
                Vector3d c = sum / count;
                double r = 0, l1 = 0, length = 0, abs = 0, prods = 0;
                Vector3d va = Vector3d.Zero;
                for (int q = a; q <= b; ++q) {
                    Vector3d v = q < b ? g[Seg[q]] : last, w = q + 1 < b ? g[Seg[q + 1]] : (q + 1 == b ? last : g[Seg[a]]);
                    r = MathUtil.MaxExact(r, (v - c).Length);
                    l1 = MathUtil.MaxExact(l1, Math.Abs(v.x) + Math.Abs(v.y) + Math.Abs(v.z));
                    length += (w - v).Length;
                    Vector3d cr = (v - c).Cross(w - c);
                    va += cr;
                    abs += cr.Length;
                    prods += (v - c).Length * (w - c).Length;
                }
                cx.Add(c.x); cy.Add(c.y); cz.Add(c.z);
                // (rounded up: the roundings of the differences, the squares and the root, relative a few ulps)
                rr.Add(r * (1 + 1e-14));
                vx.Add(0.5 * va.x); vy.Add(0.5 * va.y); vz.Add(0.5 * va.z);
                // (the error of va per component, review of #813: a cross product of two rounded differences errs by a few
                // u times |v - c| |w - c|, not times its own size, which can be about 0 on a nearly straight run; the sum
                // of count + 1 of them adds (count + 1) u of the sum of their sizes: (count + 8) 4.5e-16 times the sum
                // of |v - c| |w - c|, as an absolute bound; AAbs, rounded up by the same absolute amount, bounds the true
                // unsigned area)
                double vaError = 0.5 * prods * (count + 8) * 4.5e-16;
                vaErr.Add(vaError);
                aa.Add(0.5 * abs + vaError);
                len.Add(length * (1 + (count + 4) * 4.5e-16));
                m1.Add(l1);
                if (b - a > LeafSegments) {
                    int mid = (a + b) / 2;
                    int l = node(g, a, mid), rt = node(g, mid, b);
                    left[k] = l;
                    right[k] = rt;
                }
                return k;
            }
        }

        [ThreadStatic] static int[] antipodalTreeStack;

        /// <summary>
        /// test hook for the four platform-libm calls of antipodal_tree_value (Acos, Asin, two Cos), which differ by an ulp between
        /// C libraries: 0 = off; n &gt; 0 moves each result n ulps up, n &lt; 0 down (LibmPerturbRandomForTests: the direction
        /// by the low bit of the value). They enter only the bound fullBound, which tree_decides compares with 0.999e-6, 0.1% below
        /// the limit 1e-6 of the full sum, so a perturbation that flips the decision hands the piece to the full sum, which
        /// decides the same threshold (the slack argument of DETERMINISM_CROSS_RUNTIME_2026-11.md, F2; ExactMeshBooleanTestsAntipodalTree)
        /// </summary>
        internal static int LibmPerturbForTests;
        internal static bool LibmPerturbRandomForTests;
        /// <summary> which of the four calls the hook moves, one bit each: 1 Acos, 2 Asin, 4 Cos(2 alpha), 8 Cos(beta) </summary>
        internal static int LibmPerturbMaskForTests = 15;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static double libm_value(double v, int call)
        {
            int n = LibmPerturbForTests;
            if (n == 0)
                return v;
            return (LibmPerturbMaskForTests & call) == 0 ? v : libm_moved(v, n, LibmPerturbRandomForTests);
        }

        // (a value that the move would take to zero, a subnormal below it, infinity or NaN stays: not reached with the
        // arguments of the four calls, which are gated; the test hook only)
        static double libm_moved(double v, int n, bool byLowBit)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            bool up = n > 0;
            if (byLowBit && (bits & 1) != 0)
                up = !up;
            long k = Math.Abs((long)n);
            if (v == 0)
                return up ? k * double.Epsilon : -k * double.Epsilon;
            // (the bit pattern of a double is monotone in |v|: away from zero adds, towards zero subtracts)
            long magnitude = bits & long.MaxValue, moved = (v > 0) == up ? magnitude + k : magnitude - k;
            if (moved <= 0 || moved >= 0x7FF0000000000000L)
                return v;
            return BitConverter.Int64BitsToDouble(v < 0 ? moved | long.MinValue : moved);
        }

        /// <summary>
        /// lever 1: whether the tree's value w (bound, and fullBound, the upper bound of the full sum's bound with the same
        /// ray) decides: the full sum then gives a value with this ray (fullBound below its limit 1e-6), the same threshold,
        /// and does not snap (design note section 2). Else the full sum runs as before
        /// </summary>
        internal static bool tree_decides(double w, double bound, double fullBound)
        {
            return Math.Abs(w - (Math.Floor(w) + 0.5)) > bound + 2e-6 && fullBound <= 0.999e-6;
        }

        /// <summary>
        /// Lever 1: the Antipodal value at p (as antipodal_value: grid doubles at the mesh's scale, pm its L1 size, x1, chi,
        /// pointError and directionError) by the tree. A node is taken whole where r &lt; theta d and the cone test passes:
        /// -x1 (the ray's direction) outside the cap of the node's ball seen from p, with the margin eps of the design note.
        /// Its sum is then the chord term S(A_0, A_k) plus the dipole va . (c - p) / d^3 of the closed polygon, with the
        /// remainder AAbs 2r / (d - r)^3 and the roundings in the error. A leaf block's segments are today's terms. 0 with
        /// (w, bound), bound covering |w - w*| with every rounding, or 3 where a term fails a test or a norm is out of range:
        /// the full sum then decides. The caller takes w only where |w - h| &gt; bound + 2e-6 (design note section 2)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int antipodal_tree_value(Vector3d p, double pm, Vector3d x1, int chi, Vector3d[] segments, AntipodalTree t,
            double theta, double pointError, double directionError, out double w, out double bound)
        {
            double fullBound;
            return antipodal_tree_value(p, pm, x1, chi, segments, t, theta, pointError, directionError, out w, out bound, out fullBound);
        }

        /// <summary>
        /// as above, and fullBound, an upper bound of the bound the full sum (antipodal_sum) gets with this ray at the exact
        /// point: the leaves' terms with their hypot lowered by twice their tol (the displacement to the exact point), the
        /// node's segments with hypot at least sqrt(2 (1 + cos 2 alpha)) (1 - cos beta) (num^2 + den^2 = 2 (1 + A.B)
        /// (1 + A.x1) (1 + B.x1), beta the smallest angle between -x1 and the cap) and |theta| at most 2 pi per
        /// segment (a principal value of 2 atan2). Where it is at most 1e-6 the full sum gives a value with this ray, so a value of the tree that
        /// decides the threshold decides the full sum's: the caller requires it, so that a piece the full sum leaves
        /// undecided (every ray above its bound) stays undecided (bit-identical)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int antipodal_tree_value(Vector3d p, double pm, Vector3d x1, int chi, Vector3d[] segments, AntipodalTree t,
            double theta, double pointError, double directionError, out double w, out double bound, out double fullBound)
        {
            w = 0.5;
            bound = double.PositiveInfinity;
            fullBound = double.PositiveInfinity;
            double errU = 0, absU = 0;
            int[] stack = antipodalTreeStack ?? (antipodalTreeStack = new int[256]);
            double sum = 0, err = 0, abs = 0, th, te;
            long terms = 0;
            // (the displacement of p: its rounding and pointError, as a distance)
            double delta = 2.3e-16 * pm + pointError;
            foreach (int root in t.Roots) {
                int sp = 0;
                stack[sp++] = root;
                while (sp > 0) {
                    int k = stack[--sp];
                    double dx = t.Cx[k] - p.x, dy = t.Cy[k] - p.y, dz = t.Cz[k] - p.z;
                    double dd = dx * dx + dy * dy + dz * dz;
                    if (!(dd >= 1e-200 && dd <= 1e300))
                        return 3;
                    double dn = Math.Sqrt(dd), d = dn * (1 - 1e-15), r = t.R[k];
                    if (r < theta * d) {
                        // (r rounded up, d down; the margin covers the roundings of u and of x1 . u, the displacement of p and of
                        // the points, and exceeds sqrt(2 tol), the angle at which the full sum's "ray through the segment"
                        // test can fire for a segment of the node, with tol bounded for the node)
                        double dr = d - r;
                        double tolNode = 16 * (2 * (2.3e-16 * (pm + t.M1[k]) + pointError) / dr + 1e-15 + directionError);
                        double eps = 1e-12 + 2 * Math.Sqrt(2 * tolNode) + 4 * (2.3e-16 * t.M1[k] + delta) / dr + 2 * directionError;
                        double rd = r / d, cosA = Math.Sqrt(1 - rd * rd);
                        double minusX1U = -(x1.x * dx + x1.y * dy + x1.z * dz) / dn;
                        if (minusX1U < cosA - eps) {
                            Vector3d a0 = segments[t.Seg[t.Lo[k]]], ak = segments[t.Seg[t.Hi[k] - 1] + 1];
                            if (tree_term(a0, ak, p, pm, x1, pointError, directionError, out th, out te) != 0)
                                return 3;
                            // (the full sum's terms of the node's segments: beta, the smallest angle between -x1 and a point
                            // of the cap, with the margin; hypot from below; |theta| of a term at most pi times its side's
                            // angle, at most its length over d - r)
                            double gamma = libm_value(Math.Acos(MathUtil.MinExact(1, minusX1U)), 1), alpha = libm_value(Math.Asin(MathUtil.MinExact(1, rd)), 2);
                            double beta = gamma - alpha - 1e-9 - eps;
                            int nk = t.Hi[k] - t.Lo[k];
                            if (beta > 0) {
                                double hmin = Math.Sqrt(2 * (1 + libm_value(Math.Cos(2 * alpha), 4))) * (1 - libm_value(Math.Cos(beta), 8)) * (1 - 1e-12);
                                double tolU = tolNode * 1.01;
                                // (at the exact point hypot is at least hmin - 2 tol: (num, den) move by at most sqrt 2 tol; the term's
                                // error derivation needs hypot above 2 sqrt 2 tol, so at least 3 tolU here, whatever the gate's
                                // constant; review of #813)
                                errU += hmin > 3 * tolU ? nk * (4 * tolU / (hmin - 2 * tolU) + 2 * PortableAtan2Error) : double.PositiveInfinity;
                            } else
                                errU = double.PositiveInfinity;
                            // (|theta| of any term is at most 2 pi: a principal value of 2 atan2)
                            absU += 2 * Math.PI * nk;
                            double omega = (t.Vx[k] * dx + t.Vy[k] * dy + t.Vz[k] * dz) / (dd * dn);
                            double dr2 = dr * dr;
                            // (the dipole's remainder, the displacement of p and of the points by the Biot-Savart bound of a
                            // closed curve's solid angle, Len / (d - r)^2 per unit, and the roundings of the dipole term)
                            // (va's error times |f| <= 1 / dr^2 per component, sqrt 3 of them; the dipole's roundings: three
                            // products and two sums over dd dn, within 8 u of the sum of their sizes)
                            double e = (t.AAbs[k] * 2 * r / (dr2 * dr) + (2 * 2.3e-16 * t.M1[k] + delta) * t.Len[k] / dr2
                                + 1.7320508075688774 * t.VaErr[k] / dr2
                                + (Math.Abs(t.Vx[k] * dx) + Math.Abs(t.Vy[k] * dy) + Math.Abs(t.Vz[k] * dz)) / (dd * dn) * 2e-15) * 1.01;
                            sum += th + omega;
                            abs += Math.Abs(th) + Math.Abs(omega);
                            err += te + 2 * PortableAtan2Error + e;
                            terms += 2;
                            continue;
                        }
                    }
                    if (t.Left[k] >= 0) {
                        stack[sp++] = t.Right[k];
                        stack[sp++] = t.Left[k];
                        continue;
                    }
                    for (int q = t.Lo[k]; q < t.Hi[k]; ++q) {
                        int s = t.Seg[q];
                        double tt, hy;
                        if (tree_term(segments[s], segments[s + 1], p, pm, x1, pointError, directionError, out th, out te, out tt, out hy) != 0)
                            return 3;
                        // (the full sum's term at the exact point: its tol is at most tt, having no pointError or
                        // directionError, and its hypot is within sqrt 2 tt < 2 tt of hy)
                        errU += hy > 3 * tt ? 4 * tt / (hy - 2 * tt) + 2 * PortableAtan2Error : double.PositiveInfinity;
                        absU += Math.Abs(th) + te;
                        sum += th;
                        abs += Math.Abs(th);
                        err += te + 2 * PortableAtan2Error;
                        terms++;
                    }
                }
            }
            err += 2.3e-16 * terms * abs;
            w = chi + sum / MathUtil.FourPI;
            bound = err / MathUtil.FourPI + 2.3e-16 * (abs / MathUtil.FourPI + Math.Abs(w));
            int all = segments.Length / 2;
            fullBound = ((errU + 2.3e-16 * all * absU) / MathUtil.FourPI + 2.3e-16 * (absU / MathUtil.FourPI + Math.Abs(w) + bound)) * 1.01;
            return 0;
        }

        // lever 1: one term of the boundary sum with its error, as antipodal_sum computes it; 3 where any of its tests fails,
        // a norm is out of range or the term is ill-conditioned (tol above 0.005 of hypot): the full sum then decides
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int tree_term(Vector3d sa0, Vector3d sb0, Vector3d p, double pm, Vector3d x1, double pointError, double directionError,
            out double theta, out double termError)
        {
            double tol, hypot;
            return tree_term(sa0, sb0, p, pm, x1, pointError, directionError, out theta, out termError, out tol, out hypot);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int tree_term(Vector3d sa0, Vector3d sb0, Vector3d p, double pm, Vector3d x1, double pointError, double directionError,
            out double theta, out double termError, out double tol, out double hypot)
        {
            theta = 0;
            termError = double.PositiveInfinity;
            tol = hypot = 0;
            Vector3d a = sa0 - p, b = sb0 - p;
            double sa = a.x * a.x + a.y * a.y + a.z * a.z, sb = b.x * b.x + b.y * b.y + b.z * b.z;
            if (!(sa >= 1e-200 && sa <= 1e300 && sb >= 1e-200 && sb <= 1e300))
                return 3;
            double la = Math.Sqrt(sa), lb = Math.Sqrt(sb);
            double ea = (2.3e-16 * (pm + Math.Abs(sa0.x) + Math.Abs(sa0.y) + Math.Abs(sa0.z)) + pointError) / la;
            double eb = (2.3e-16 * (pm + Math.Abs(sb0.x) + Math.Abs(sb0.y) + Math.Abs(sb0.z)) + pointError) / lb;
            tol = 16 * (ea + eb + 1e-15 + directionError);
            if (!(tol < 0.01))
                return 3;
            a /= la;
            b /= lb;
            // (at a displaced point, L2's approximated centroid, the full sum at the exact one must not take its status-1
            // test there either: 1 + a.b moves by at most about tol between the two, so twice tol; review of #813. Since
            // #1587 the full sum's test is |a + b| <= tol, which implies 1 + a.b <= tol (S3 of
            // tools/Z3Pilot/antipodal_segment.py), so this test, kept as it was (the tree's values keep their bits), still
            // refuses wherever the full sum's test fires)
            if (1 + a.Dot(b) <= ((pointError > 0 || directionError > 0) ? 2 * tol : tol))
                return 3;
            double num = a.Dot(b.Cross(x1)), den = 1 + a.Dot(b) + a.Dot(x1) + b.Dot(x1);
            if (Math.Abs(num) <= tol && den <= tol)
                return 3;
            hypot = Math.Sqrt(num * num + den * den);
            if (!(tol <= 0.005 * hypot))
                return 3;
            termError = 4 * tol / hypot;
            theta = 2 * portable_atan2(num, den);
            return 0;
        }

        // the boundary segments of a mesh in grid coordinates (relative to the arrangement's centre, as doubles)
        Vector3d[] antipodal_grid(Vector3d[] segments)
        {
            var g = new Vector3d[segments.Length];
            for (int k = 0; k < segments.Length; ++k)
                g[k] = new Vector3d((double)arr.GridValue(segments[k].x, 0), (double)arr.GridValue(segments[k].y, 1), (double)arr.GridValue(segments[k].z, 2));
            return g;
        }

        // (#719: the same in grid units times 2^-shift, each coordinate rounded once from its exact value)
        Vector3d[] antipodal_grid(Vector3d[] segments, int shift)
        {
            var g = new Vector3d[segments.Length];
            for (int k = 0; k < segments.Length; ++k)
                g[k] = new Vector3d(ExactPoint3.ToDouble(arr.GridValue(segments[k].x, 0), BigInteger.One, -shift),
                    ExactPoint3.ToDouble(arr.GridValue(segments[k].y, 1), BigInteger.One, -shift),
                    ExactPoint3.ToDouble(arr.GridValue(segments[k].z, 2), BigInteger.One, -shift));
            return g;
        }

        /// <summary>
        /// The boundary of a mesh as an oriented 1-chain: its vertices welded by exact position (-0 as 0), each edge
        /// counted +1 for every triangle that runs it from the smaller to the larger welded id and -1 the other way, and
        /// every edge with a nonzero count returned that many times, oriented by its sign (pairs a, b of input
        /// points, in the order the edges first appear). Opposite half-edges cancel; a same-orientation duplicate
        /// triangle doubles its edges, a non-manifold fan leaves its odd ones. Linear in the triangles (hash maps),
        /// deterministic. Empty for a mesh that is closed in the winding number sense.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static Vector3d[] BoundarySegments(DMesh3 mesh)
        {
            var ids = new Dictionary<Vector3d, int>();
            var pos = new List<Vector3d>();
            var net = new Dictionary<long, int>(EdgeKeyComparer.Instance);
            var order = new List<long>();
            var welded = new int[3];
            foreach (int tid in mesh.TriangleIndices()) {
                Index3i t = mesh.GetTriangle(tid);
                for (int c = 0; c < 3; ++c) {
                    Vector3d v = mesh.GetVertex(t[c]);
                    if (v.x == 0) v.x = 0;      // -0.0
                    if (v.y == 0) v.y = 0;
                    if (v.z == 0) v.z = 0;
                    int k;
                    if (ids.TryGetValue(v, out k) == false) {
                        k = pos.Count;
                        ids[v] = k;
                        pos.Add(v);
                    }
                    welded[c] = k;
                }
                for (int e = 0; e < 3; ++e) {
                    int u = welded[e], w = welded[(e + 1) % 3];
                    if (u == w)
                        continue;
                    long key = ((long)Math.Min(u, w) << 32) | (uint)Math.Max(u, w);
                    int count;
                    if (net.TryGetValue(key, out count) == false) {
                        count = 0;
                        order.Add(key);
                    }
                    net[key] = count + ((u < w) ? 1 : -1);
                }
            }
            var segments = new List<Vector3d>();
            foreach (long key in order) {
                int count = net[key];
                int lo = (int)(key >> 32), hi = (int)(key & 0xFFFFFFFF);
                for (int r = 0; r < Math.Abs(count); ++r) {
                    segments.Add(pos[count > 0 ? lo : hi]);
                    segments.Add(pos[count > 0 ? hi : lo]);
                }
            }
            return segments.ToArray();
        }

        readonly Dictionary<int, BigInteger[][]> bounds = new Dictionary<int, BigInteger[][]>();

        // box of the input coordinates of a mesh (Empty for a mesh without vertices)
        [MethodImpl(JitHints.Optimize)]
        AxisAlignedBox3d input_bounds(int mesh)
        {
            AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
            foreach (int vid in arr.Meshes[mesh].VertexIndices())
                box.Contain(arr.Meshes[mesh].GetVertex(vid));
            return box;
        }

        [MethodImpl(JitHints.Optimize)]
        void mesh_bounds(int mesh, out BigInteger[] min, out BigInteger[] max)
        {
            BigInteger[][] b;
            if (bounds.TryGetValue(mesh, out b) == false) {
                b = new[] { new BigInteger[3], new BigInteger[3] };
                bool first = true;
                // (from the extreme doubles: the grid map is monotone)
                Vector3d lo = Vector3d.Zero, hi = Vector3d.Zero;
                foreach (int vid in arr.Meshes[mesh].VertexIndices()) {
                    Vector3d v = arr.Meshes[mesh].GetVertex(vid);
                    for (int k = 0; k < 3; ++k) {
                        if (first || v[k] < lo[k]) lo[k] = v[k];
                        if (first || v[k] > hi[k]) hi[k] = v[k];
                    }
                    first = false;
                }
                for (int k = 0; k < 3 && first == false; ++k) {
                    b[0][k] = arr.GridValue(lo[k], k);
                    b[1][k] = arr.GridValue(hi[k], k);
                }
                bounds[mesh] = b;
            }
            min = b[0]; max = b[1];
        }

        // grid_double of the exact point of id, without computing it as BigIntegers where it is an integer point with
        // double coordinates (the same doubles: grid_double converts W = 1 points exactly then)
        [MethodImpl(JitHints.Optimize)]
        Vector3d corner_double(int id)
        {
            Vector3d d;
            return arr.TryExactDouble(id, out d) ? d : grid_double(arr.Exact(id));
        }

        // the grid coordinates of the point as doubles (each with relative error at most 2^-52, or NaN, see grid_coord)
        [MethodImpl(JitHints.Optimize)]
        static Vector3d grid_double(ExactPoint3 p)
        {
            if (p.W.IsOne)
                return new Vector3d((double)p.X, (double)p.Y, (double)p.Z);
            return new Vector3d(grid_coord(p.X, p.W), grid_coord(p.Y, p.W), grid_coord(p.Z, p.W));
        }

        /// <summary>
        /// Nonzero coordinates smaller than this are not used by the filters: near the subnormal range the
        /// rounding to double has no relative error bound (it can even flush to 0), and squares in the bounds
        /// underflow. Above it every nonzero difference of two coordinates is at least 2^-352 and its square normal.
        /// </summary>
        internal const double TinyCoordinate = 4.909093465297727e-91;     // 2^-300

        // num / den (den > 0) as double, NaN if it is nonzero but below TinyCoordinate (the filters then decline)
        [MethodImpl(JitHints.Optimize)]
        internal static double grid_coord(BigInteger num, BigInteger den)
        {
            double r = ExactPoint3.ToDouble(num, den, 0);
            return (num.IsZero == false && !(Math.Abs(r) >= TinyCoordinate)) ? double.NaN : r;
        }

        static bool tiny(double v) { return v != 0 && !(Math.Abs(v) >= TinyCoordinate); }

        /// <summary>
        /// the floating-point filter of orient3d(a, b, c, d): the doubles da..dd approximate the points (relative
        /// error at most 2^-52 per coordinate); 2 if the error bound does not decide (or DisableFilters), then
        /// orient3d_exact decides
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        int orient3d_filter(ref Vector3d da, ref Vector3d db, ref Vector3d dc, ref Vector3d dd)
        {
            PredicateStats.Call(PredicateStats.Kind.WindingOrient3d);
            return DisableFilters ? 2 : orient3d_filtered(ref da, ref db, ref dc, ref dd);
        }

        // the exact stage of orient3d_filter (when it gave 2)
        [MethodImpl(JitHints.Optimize)]
        static int orient3d_exact(ExactPoint3 a, ExactPoint3 b, ExactPoint3 c, ExactPoint3 d)
        {
            PredicateStats.ExactStage(PredicateStats.Kind.WindingOrient3d);
            return orient3d(a, b, c, d);
        }

        /// <summary>
        /// sign of the homogeneous 4x4 determinant of orient3d for points given approximately by doubles (relative
        /// error at most 2^-52 per coordinate, positive weights), or 2 if the error bound does not decide (also for
        /// coordinates below TinyCoordinate, NaN or infinite ones).
        /// det4 [a 1; b 1; c 1; d 1] = -det3 [b-a; c-a; d-a]; the rows u, v, w of the 3x3 determinant are
        /// computed with absolute errors eu, ev, ew (inputs and subtraction), which change the determinant by at
        /// most (|u|+eu)(|v|+ev)(|w|+ew) - |u||v||w| (expanding it multilinearly, Hadamard's inequality for
        /// each term); the evaluation adds at most 1e-15 times the permanent (Shewchuk's orient3d bound).
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int orient3d_filtered(ref Vector3d a, ref Vector3d b, ref Vector3d c, ref Vector3d d)
        {
            if (tiny(a.x) || tiny(a.y) || tiny(a.z) || tiny(b.x) || tiny(b.y) || tiny(b.z)
                || tiny(c.x) || tiny(c.y) || tiny(c.z) || tiny(d.x) || tiny(d.y) || tiny(d.z))
                return 2;
            double ux = b.x - a.x, uy = b.y - a.y, uz = b.z - a.z;
            double vx = c.x - a.x, vy = c.y - a.y, vz = c.z - a.z;
            double wx = d.x - a.x, wy = d.y - a.y, wz = d.z - a.z;
            double uyvz = uy * vz, uzvy = uz * vy, uzvx = uz * vx, uxvz = ux * vz, uxvy = ux * vy, uyvx = uy * vx;
            double det = wx * (uyvz - uzvy) + wy * (uzvx - uxvz) + wz * (uxvy - uyvx);
            double permanent = Math.Abs(wx) * (Math.Abs(uyvz) + Math.Abs(uzvy)) + Math.Abs(wy) * (Math.Abs(uzvx) + Math.Abs(uxvz))
                + Math.Abs(wz) * (Math.Abs(uxvy) + Math.Abs(uyvx));
            // per coordinate: 2^-52 of each input (relative) and 2^-53 of the difference, taken as 3 * 2^-52 of
            // the sum of the inputs' magnitudes
            const double rel = 3 * 2.220446049250313e-16;
            double ax = Math.Abs(a.x), ay = Math.Abs(a.y), az = Math.Abs(a.z);
            double eu = rel * norm(Math.Abs(b.x) + ax, Math.Abs(b.y) + ay, Math.Abs(b.z) + az);
            double ev = rel * norm(Math.Abs(c.x) + ax, Math.Abs(c.y) + ay, Math.Abs(c.z) + az);
            double ew = rel * norm(Math.Abs(d.x) + ax, Math.Abs(d.y) + ay, Math.Abs(d.z) + az);
            double nu = norm(ux, uy, uz), nv = norm(vx, vy, vz), nw = norm(wx, wy, wz);
            // (nu+eu)(nv+ev)(nw+ew) - nu nv nw, expanded (positive terms, no cancellation)
            double perturb = eu * nv * nw + nu * ev * nw + nu * nv * ew + eu * ev * nw + eu * nv * ew + nu * ev * ew + eu * ev * ew;
            double bound = 1.01 * (perturb + 1e-15 * permanent);
            if (!(bound < double.MaxValue) || !(Math.Abs(det) < double.MaxValue) || permanent < 1e-280)
                return 2;
            if (det > bound) return -1;
            if (det < -bound) return 1;
            return 2;
        }

        /// <summary>
        /// orient3d_filtered for points given by doubles with absolute error bounds per coordinate (ea..ed): the rows
        /// u = b - a, v = c - a, w = d - a carry the errors sqrt(3) (ea + eb) etc. as vectors, plus the subtraction's rounding
        /// (2^-53 of the magnitudes, per coordinate), and the determinant changes by at most
        /// (|u| + eu)(|v| + ev)(|w| + ew) - |u||v||w| (multilinear expansion and Hadamard's inequality, as orient3d_filtered),
        /// plus 1e-15 times the permanent for the evaluation; 2 if that does not decide (or for NaN, infinite or tiny values)
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int orient3d_filtered_err(ref Vector3d a, ref Vector3d b, ref Vector3d c, ref Vector3d d, double ea, double eb, double ec, double ed)
        {
            if (tiny(a.x) || tiny(a.y) || tiny(a.z) || tiny(b.x) || tiny(b.y) || tiny(b.z)
                || tiny(c.x) || tiny(c.y) || tiny(c.z) || tiny(d.x) || tiny(d.y) || tiny(d.z))
                return 2;
            if (!(ea >= 0 && eb >= 0 && ec >= 0 && ed >= 0))
                return 2;
            const double half = 1.1102230246251565e-16, root3 = 1.7320508075688774;
            double ax = Math.Abs(a.x), ay = Math.Abs(a.y), az = Math.Abs(a.z);
            double eu = root3 * (ea + eb) * (1 + 1e-15) + half * norm(Math.Abs(b.x) + ax, Math.Abs(b.y) + ay, Math.Abs(b.z) + az);
            double ev = root3 * (ea + ec) * (1 + 1e-15) + half * norm(Math.Abs(c.x) + ax, Math.Abs(c.y) + ay, Math.Abs(c.z) + az);
            double ew = root3 * (ea + ed) * (1 + 1e-15) + half * norm(Math.Abs(d.x) + ax, Math.Abs(d.y) + ay, Math.Abs(d.z) + az);
            return orient3d_rows_filtered(b.x - a.x, b.y - a.y, b.z - a.z, c.x - a.x, c.y - a.y, c.z - a.z, d.x - a.x, d.y - a.y, d.z - a.z, eu, ev, ew);
        }

        /// <summary>
        /// orient3d_filtered_err(p, q, a, b) with the rows u = q - p, v = a - p, w = b - a instead of b - p: the same
        /// determinant (det(u, v, w) = det(u, v, w + v) = det(q - p, a - p, b - p), adding a row to another), so the same
        /// sign and convention. The bound scales with |u| |v| |w|: for a short segment a-b far from the near points p, q
        /// it is |b - a| / |b - p| of the other form's, which fails there (L2's pierce test of a boundary segment against
        /// the edge p-q). Row errors as there: w has sqrt(3) (ea + eb) plus the subtraction's 2^-53 of |b| + |a|
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int orient3d_filtered_err_near(ref Vector3d p, ref Vector3d q, ref Vector3d a, ref Vector3d b, double ep, double eq, double ea, double eb)
        {
            if (tiny(p.x) || tiny(p.y) || tiny(p.z) || tiny(q.x) || tiny(q.y) || tiny(q.z)
                || tiny(a.x) || tiny(a.y) || tiny(a.z) || tiny(b.x) || tiny(b.y) || tiny(b.z))
                return 2;
            if (!(ep >= 0 && eq >= 0 && ea >= 0 && eb >= 0))
                return 2;
            const double half = 1.1102230246251565e-16, root3 = 1.7320508075688774;
            double px = Math.Abs(p.x), py = Math.Abs(p.y), pz = Math.Abs(p.z), ax = Math.Abs(a.x), ay = Math.Abs(a.y), az = Math.Abs(a.z);
            double eu = root3 * (ep + eq) * (1 + 1e-15) + half * norm(Math.Abs(q.x) + px, Math.Abs(q.y) + py, Math.Abs(q.z) + pz);
            double ev = root3 * (ep + ea) * (1 + 1e-15) + half * norm(ax + px, ay + py, az + pz);
            double ew = root3 * (ea + eb) * (1 + 1e-15) + half * norm(Math.Abs(b.x) + ax, Math.Abs(b.y) + ay, Math.Abs(b.z) + az);
            return orient3d_rows_filtered(q.x - p.x, q.y - p.y, q.z - p.z, a.x - p.x, a.y - p.y, a.z - p.z, b.x - a.x, b.y - a.y, b.z - a.z, eu, ev, ew);
        }

        /// <summary>
        /// the sign of det(u, v, w) (rows, as differences already rounded) whose exact rows lie within Euclidean distances
        /// eu, ev, ew of these: -1 if the determinant is certified positive, 1 if negative (orient3d's convention), 2 if
        /// not decided. The determinant changes by at most (|u| + eu)(|v| + ev)(|w| + ew) - |u||v||w| (multilinear
        /// expansion and Hadamard's inequality), the evaluation adds at most 1e-15 times the permanent
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        static int orient3d_rows_filtered(double ux, double uy, double uz, double vx, double vy, double vz, double wx, double wy, double wz,
            double eu, double ev, double ew)
        {
            double uyvz = uy * vz, uzvy = uz * vy, uzvx = uz * vx, uxvz = ux * vz, uxvy = ux * vy, uyvx = uy * vx;
            double det = wx * (uyvz - uzvy) + wy * (uzvx - uxvz) + wz * (uxvy - uyvx);
            double permanent = Math.Abs(wx) * (Math.Abs(uyvz) + Math.Abs(uzvy)) + Math.Abs(wy) * (Math.Abs(uzvx) + Math.Abs(uxvz))
                + Math.Abs(wz) * (Math.Abs(uxvy) + Math.Abs(uyvx));
            double nu = norm(ux, uy, uz), nv = norm(vx, vy, vz), nw = norm(wx, wy, wz);
            double perturb = eu * nv * nw + nu * ev * nw + nu * nv * ew + eu * ev * nw + eu * nv * ew + nu * ev * ew + eu * ev * ew;
            double bound = 1.01 * (perturb + 1e-15 * permanent);
            if (!(bound < double.MaxValue) || !(Math.Abs(det) < double.MaxValue) || permanent < 1e-280)
                return 2;
            if (det > bound) return -1;
            if (det < -bound) return 1;
            return 2;
        }

        // Euclidean norm, rounded up (relative 1e-15)
        static double norm(double x, double y, double z)
        {
            return Math.Sqrt(x * x + y * y + z * z) * (1 + 1e-15);
        }

        // sign of the 4x4 determinant of homogeneous points (consistent orientation, used for crossing tests); on stack
        // limbs (ExactLimbSigns: the same determinant as ExactMeshArrangement.Det4 of the rows, without its temporaries)
        [MethodImpl(JitHints.Optimize)]
        static int orient3d(ExactPoint3 a, ExactPoint3 b, ExactPoint3 c, ExactPoint3 d)
        {
            return ExactLimbSigns.Det4(a, b, c, d);
        }


        /// <summary>
        /// The kept pieces as a mesh. Where more than two pieces meet at an edge (solids touching along the edge),
        /// each piece is paired with its neighbour around the edge on its solid side, and the edge vertices are
        /// duplicated per pair, so that the result is closed and manifold. Likewise vertices where solids touch.
        /// </summary>
        PreparedInput[] currentPrepared;

        [MethodImpl(JitHints.Optimize)]
        DMesh3 assemble(bool[] keep, bool[] flip)
        {
            PreparedInput[] prepared = currentPrepared;
            // (sub-steps in microseconds, "assembly.<step>_us" in PhaseMilliseconds)
            var steps = new PhaseClock(PhaseMilliseconds, PhaseAllocatedBytes);
            var tris = new List<Index3i>(arr.Output.Count);
            var source = new List<int>(arr.Output.Count);
            var flipped = new List<bool>(arr.Output.Count);
            for (int i = 0; i < arr.Output.Count; ++i) {
                if (keep[i] == false)
                    continue;
                var ot = arr.Output[i];
                tris.Add(flip[i] ? new Index3i(ot.A, ot.C, ot.B) : new Index3i(ot.A, ot.B, ot.C));
                source.Add(ot.Source);
                flipped.Add(flip[i]);
            }
            // (per point id; the points of the pieces are below PointCount)
            var inputPoints = new bool[arr.PointCount];
            for (int m = 0; m < arr.VertexPoints.Length; ++m)
                foreach (int vid in arr.Meshes[m].VertexIndices())
                    inputPoints[arr.Canonical(arr.VertexPoints[m][vid])] = true;
            steps.LapMicroseconds("assembly.gather");
            order_pieces(tris, source, flipped);
            steps.LapMicroseconds("assembly.order");
            List<int> triGroups = null;
            SimplifyParallelComponents = 0;
            if (SimplifyFlatRegions) {
                // new points inside flat regions and on straight edges between them are not needed
                var clock = new PhaseClock(PhaseMilliseconds, PhaseAllocatedBytes);
                if (TrackFaceProvenance) {
                    var simplify = new ExactPlanarSimplify(arr, tris, source, flipped);
                    simplify.EnablePreserveSources();
                    simplify.Run(inputPoints);
                    tris = simplify.Result(out source, out flipped);
                    RemovedVertices = simplify.Removed;
                    SimplifyParallelComponents = simplify.ParallelComponents;
                } else if (PreserveTriangleGroups) {
                    var triGroupKeys = new int[arr.Triangles.Count];
                    for (int ti = 0; ti < arr.Triangles.Count; ++ti) {
                        var it = arr.Triangles[ti];
                        triGroupKeys[ti] = output_group_of(prepared, it.Mesh, it.Tid);
                    }
                    var simplify = new ExactPlanarSimplify(arr, tris, source, flipped);
                    simplify.SetGroupKeys(triGroupKeys);
                    simplify.Run(inputPoints);
                    tris = simplify.Result(out triGroups);
                    RemovedVertices = simplify.Removed;
                    SimplifyParallelComponents = simplify.ParallelComponents;
                } else {
                    var simplify = new ExactPlanarSimplify(arr, tris, source, flipped);
                    simplify.Run(inputPoints);
                    tris = simplify.Result();
                    RemovedVertices = simplify.Removed;
                    SimplifyParallelComponents = simplify.ParallelComponents;
                }
                clock.Lap("simplify");
                steps.LapMicroseconds("assembly.simplify");
            } else if (PreserveTriangleGroups && TrackFaceProvenance == false) {
                triGroups = new List<int>(tris.Count);
                for (int t = 0; t < tris.Count; ++t) {
                    var it = arr.Triangles[source[t]];
                    triGroups.Add(output_group_of(prepared, it.Mesh, it.Tid));
                }
            }

            // corner slots (3 per triangle) joined across the edges where the triangles are neighbours (a forest whose roots
            // are the smallest slots of their classes, whatever the order of the unions)
            int[] parent = ExactMeshEdgeGroups.NewForest(3 * tris.Count);
            // slot of point p in triangle t
            Func<int, int, int> slot = (t, p) => slot_of(tris, t, p);

            long[] edgeKeys; int[] edgeTri;
            ExactMeshEdgeGroups.GroupEdges(tris.Count, (t) => tris[t], out edgeKeys, out edgeTri);
            steps.LapMicroseconds("assembly.edges");
            // the pairs at the edges with more than two pieces
            var nonManifold = new List<KeyValuePair<long, List<KeyValuePair<int, int>>>>();
            join_slots(tris, parent, edgeKeys, edgeTri, nonManifold);
            steps.LapMicroseconds("assembly.pairing");

            // coordinates of the points used (rounded from the exact points, in parallel)
            int[] usedIndex;
            List<int> used = ExactMeshEdgeGroups.UsedPoints(tris, inputPoints.Length, out usedIndex);
            steps.LapMicroseconds("assembly.used");
            Vector3d[] coords = arr.PointsToVectors(used);
            steps.LapMicroseconds("assembly.coords");

            // vertices: one per class of corner slots, numbered in the order of their smallest slots
            // per vertex: its point, or for the split vertices -2 - their index into splitPoints (the edge's ends)
            int[] vids, rootSlot;
            int vertexCount = ExactMeshEdgeGroups.NumberClasses(parent, out vids, out rootSlot);
            var vertexPoint = new List<int>(vertexCount);
            var splitPoints = new List<Index2i>();
            for (int vid = 0; vid < vertexCount; ++vid)
                vertexPoint.Add(tris[rootSlot[vid] / 3][rootSlot[vid] % 3]);
            // Without edges of more than two pieces and without two pieces running an edge the same way, no triangle runs
            // an edge of the mesh the same way as the triangle already there (the vertices of an edge are those of
            // one pair of pieces), so append_triangle's checks before AppendTriangle cannot fail: skipped
            bool simple = NonManifoldEdges == 0 && ConflictEdges == 0;
            // (then the mesh is built in one go, with the ids that the appends below give)
            DMesh3 result = simple ? ExactMeshResultBuilder.TryBuild(tris, vids, vertexPoint, coords, usedIndex, edgeKeys, edgeTri) : null;
            bool built = result != null;
            if (built == false) {
                result = new DMesh3();
                for (int vid = 0; vid < vertexCount; ++vid)
                    result.AppendVertex(coords[usedIndex[vertexPoint[vid]]]);
            }
            if (PreserveTriangleGroups)
                result.EnableTriangleGroups(0);

            steps.LapMicroseconds("assembly.vertices");
            // where the solid touches itself along an edge and its surface is connected around both ends, the pairs
            // at the edge get the same two vertices (the ends cannot be duplicated), which would give an edge with
            // more than two triangles: then the edge is split for each pair at a new vertex of its own (at the
            // midpoint, the same position for all pairs, like other contacts), so that every edge has two triangles
            var splitAt = new Dictionary<int, int>();       // slot 3 t + k (edge from corner k to k + 1) -> vertex
            // in a deterministic order (the new vertices are numbered in it): the edges and their pairs were found in
            // the order of point ids, which depends on the thread schedule; by the slot of the edge in its first
            // triangle, the pairs by their first triangle
            var nmOrder = new List<KeyValuePair<int, int>>();      // (sort key, index into nonManifold)
            for (int i = 0; i < nonManifold.Count; ++i) {
                if (nonManifold[i].Value.Count == 0)
                    continue;       // (no pairs: all pieces run the same way, nothing to split)
                int u = (int)(nonManifold[i].Key >> 32), v = (int)(nonManifold[i].Key & 0xFFFFFFFF);
                int t0 = int.MaxValue;
                foreach (var pair in nonManifold[i].Value)
                    t0 = Math.Min(t0, Math.Min(pair.Key, pair.Value));
                int ku = slot(t0, u) - 3 * t0, kv = slot(t0, v) - 3 * t0;
                nmOrder.Add(new KeyValuePair<int, int>(3 * t0 + (((ku + 1) % 3 == kv) ? ku : kv), i));
                nonManifold[i].Value.Sort((x, y) => Math.Min(x.Key, x.Value).CompareTo(Math.Min(y.Key, y.Value)));
            }
            nmOrder.Sort((x, y) => x.Key.CompareTo(y.Key));
            foreach (var ord in nmOrder) {
                var nm = nonManifold[ord.Value];
                int u = (int)(nm.Key >> 32), v = (int)(nm.Key & 0xFFFFFFFF);
                var byVertices = new Dictionary<long, List<KeyValuePair<int, int>>>(EdgeKeyComparer.Instance);
                var groups = new List<List<KeyValuePair<int, int>>>();      // (in the order of their first pair)
                foreach (var pair in nm.Value) {
                    long key = ExactMeshArrangement.EdgeKey(vids[slot(pair.Key, u)], vids[slot(pair.Key, v)]);
                    List<KeyValuePair<int, int>> group;
                    if (byVertices.TryGetValue(key, out group) == false) {
                        byVertices[key] = group = new List<KeyValuePair<int, int>>();
                        groups.Add(group);
                    }
                    group.Add(pair);
                }
                foreach (var group in groups) {
                    if (group.Count < 2)
                        continue;
                    SplitNonManifoldEdges++;
                    foreach (var pair in group) {
                        Vector3d mid = 0.5 * (coords[usedIndex[u]] + coords[usedIndex[v]]);
                        int m = result.AppendVertex(mid);
                        vertexPoint.Add(-2 - splitPoints.Count);
                        splitPoints.Add(new Index2i(u, v));
                        foreach (int t in new[] { pair.Key, pair.Value }) {
                            int ku = slot(t, u) - 3 * t, kv = slot(t, v) - 3 * t;
                            int k = ((ku + 1) % 3 == kv) ? ku : kv;     // the edge (u, v) or (v, u) of t
                            splitAt[3 * t + k] = m;
                        }
                    }
                }
            }

            steps.LapMicroseconds("assembly.split");
            if (built) {
                if (TrackFaceProvenance) {
                    var prov = new TriangleProvenance[result.MaxTriangleID];
                    for (int i = 0; i < prov.Length; ++i)
                        prov[i] = TriangleProvenance.None;
                    for (int t = 0; t < tris.Count; ++t) {
                        TriangleProvenance p = provenance_of(prepared, source[t], flipped[t]);
                        prov[t] = p;
                        if (PreserveTriangleGroups)
                            result.SetTriangleGroup(t, output_group_of(prepared, p.MeshIndex, p.SourceTriangle));
                    }
                    ResultProvenance = prov;
                } else if (PreserveTriangleGroups) {
                    for (int t = 0; t < tris.Count; ++t)
                        result.SetTriangleGroup(t, triGroups[t]);
                }
            } else {
                List<TriangleProvenance> provList = TrackFaceProvenance ? new List<TriangleProvenance>(tris.Count) : null;
                var poly = new List<int>();
                for (int t = 0; t < tris.Count; ++t) {
                    TriangleProvenance tp = TrackFaceProvenance ? provenance_of(prepared, source[t], flipped[t]) : TriangleProvenance.None;
                    int gid = PreserveTriangleGroups
                        ? (TrackFaceProvenance ? output_group_of(prepared, tp.MeshIndex, tp.SourceTriangle) : triGroups[t])
                        : 0;
                    poly.Clear();
                    int first = -1;
                    for (int k = 0; k < 3; ++k) {
                        poly.Add(vids[3 * t + k]);
                        int m;
                        if (splitAt.TryGetValue(3 * t + k, out m)) {
                            if (first < 0) first = poly.Count;
                            poly.Add(m);
                        }
                    }
                    if (first < 0) {
                        int tid = simple ? result.AppendTriangle(poly[0], poly[1], poly[2]) : DMesh3.InvalidID;
                        if (tid < 0)
                            tid = append_triangle(result, poly[0], poly[1], poly[2], vertexPoint);
                        if (tid >= 0) {
                            if (PreserveTriangleGroups) result.SetTriangleGroup(tid, gid);
                            if (provList != null) {
                                while (provList.Count <= tid) provList.Add(TriangleProvenance.None);
                                provList[tid] = tp;
                            }
                        }
                        continue;
                    }
                    // fan from a split vertex: it is on one edge, so no fan triangle is degenerate
                    int n = poly.Count;
                    for (int j = 1; j + 1 < n; ++j) {
                        int tid = append_triangle(result, poly[first], poly[(first + j) % n], poly[(first + j + 1) % n], vertexPoint);
                        if (tid >= 0) {
                            if (PreserveTriangleGroups) result.SetTriangleGroup(tid, gid);
                            if (provList != null) {
                                while (provList.Count <= tid) provList.Add(TriangleProvenance.None);
                                provList[tid] = tp;
                            }
                        }
                    }
                }
                if (provList != null) {
                    var prov = new TriangleProvenance[result.MaxTriangleID];
                    for (int i = 0; i < prov.Length; ++i)
                        prov[i] = i < provList.Count ? provList[i] : TriangleProvenance.None;
                    ResultProvenance = prov;
                }
            }

            steps.LapMicroseconds("assembly.triangles");
            // with an open input, the per-piece classification (front_generalized_winding) can keep pieces whose fans
            // around a vertex meet only at the vertex (the kept region's boundary, {w = 1/2}, does not run along mesh
            // edges): each such vertex gets one copy per fan, so that the result is a valid mesh without bowties
            if (any_generalized())
                SplitBowtieVertices = split_bowties(result, vertexPoint);

            // input vertices (kept by SafeRounding where possible) and exact coordinates
            resultFixed = new bool[vertexPoint.Count];
            for (int vid = 0; vid < vertexPoint.Count; ++vid)
                resultFixed[vid] = vertexPoint[vid] >= 0 && inputPoints[vertexPoint[vid]];
            // the exact point of each vertex, as an id: the arrangement's point id (equal exact points have one id), and
            // for a split vertex the midpoint of its edge, one id per edge beyond the point ids (copies at one edge share
            // it). Vertices at one double position with different ids are a contact the rounding made (SafeRounding)
            resultPointId = new int[vertexPoint.Count];
            var midpointId = new Dictionary<Index2i, int>();
            for (int vid = 0; vid < vertexPoint.Count; ++vid) {
                if (vertexPoint[vid] >= 0) {
                    resultPointId[vid] = vertexPoint[vid];
                } else {
                    Index2i uv = splitPoints[-2 - vertexPoint[vid]];
                    var key = new Index2i(Math.Min(uv.a, uv.b), Math.Max(uv.a, uv.b));
                    int id;
                    if (midpointId.TryGetValue(key, out id) == false)
                        midpointId[key] = id = arr.PointCount + midpointId.Count;
                    resultPointId[vid] = id;
                }
            }
            ResultExactVertices = null;
            if (ComputeExactVertices) {
                var exact = new ExactPoint3[vertexPoint.Count];
                for (int vid = 0; vid < vertexPoint.Count; ++vid) {
                    if (vertexPoint[vid] >= 0) {
                        exact[vid] = arr.ToInputExact(arr.Exact(vertexPoint[vid]));
                    } else {
                        Index2i uv = splitPoints[-2 - vertexPoint[vid]];
                        ExactPoint3 pu = arr.ToInputExact(arr.Exact(uv.a)), pv = arr.ToInputExact(arr.Exact(uv.b));
                        exact[vid] = ExactPoint3.Create(pu.X * pv.W + pv.X * pu.W, pu.Y * pv.W + pv.Y * pu.W, pu.Z * pv.W + pv.Z * pu.W, 2 * pu.W * pv.W);
                    }
                }
                ResultExactVertices = exact;
            }
            steps.LapMicroseconds("assembly.rest");
            return result;
        }

        // The kept pieces in an order that only their geometry gives (#1464): each piece with its corners rotated to start
        // at its smallest point, the pieces sorted by their three points; the points compared by
        // ExactMeshArrangement.ComparePoints (exact, a total order of the points, whatever their ids). Everything after it
        // follows the order of the pieces: the start of the holes and the flips of ExactPlanarSimplify, the numbers of
        // the result's vertices (the classes of corner slots, numbered by their smallest slot) and triangles, the splits of
        // edges where the result touches itself, and with them every choice MeshRoundingRepair makes by id. Before, the
        // pieces came in the order of the input triangles, so the same triangles with other ids or in another order gave
        // another mesh after the repair, and sometimes another verdict. Pieces with the same three points in the same
        // direction (two triangles of the result on one another) keep their order.
        // Why that order cannot change the output: nothing after this sort reads source and flipped apart from
        // ExactPlanarSimplify.group_of, which sorts a piece into the group of its oriented plane (the plane of its source triangle
        // with the orientation of its corners). Two pieces with the same three points in the same direction have the same
        // oriented plane, so they are in the same group, whichever source triangle each has. The group takes the source triangle
        // t and the sign (flipped) of the first piece met, and its decisions are groupSign * InCircle(t, ...): the exact
        // determinant in the projection that drops t's axis (the largest normal component, a tie broken the same way for every
        // triangle of one plane), times t.Sign, which undoes the mirroring of that projection, times the flipped sign. That is
        // the in-circle sign with respect to the oriented normal of the group, whichever of its triangles supplies t; the
        // filter, where it decides, returns the exact sign. Result() hands on the points only, not source or flipped.
        [MethodImpl(JitHints.Optimize)]
        void order_pieces(List<Index3i> tris, List<int> source, List<bool> flipped)
        {
            int n = tris.Count;
            if (n < 2)
                return;
            // the points of the pieces, ranked
            var rank = new int[arr.PointCount];
            var points = new List<int>();
            for (int i = 0; i < n; ++i) {
                Index3i f = tris[i];
                for (int k = 0; k < 3; ++k)
                    if (rank[f[k]] == 0) {
                        rank[f[k]] = 1;
                        points.Add(f[k]);
                    }
            }
            arr.SortPoints(points);
            for (int i = 0; i < points.Count; ++i)
                rank[points[i]] = i;
            // by the first two points as one integer (a sort of integers), then the pieces that share them by the third
            // point and their place in the list (in a manifold result no two pieces share a directed edge)
            var third = new int[n];
            var key = new long[n];
            var order = new int[n];
            for (int i = 0; i < n; ++i) {
                Index3i f = tris[i];
                int ra = rank[f.a], rb = rank[f.b], rc = rank[f.c];
                if (rb < ra && rb < rc) {
                    tris[i] = new Index3i(f.b, f.c, f.a);
                    key[i] = ((long)rb << 32) | (uint)rc;
                    third[i] = ra;
                } else if (rc < ra && rc < rb) {
                    tris[i] = new Index3i(f.c, f.a, f.b);
                    key[i] = ((long)rc << 32) | (uint)ra;
                    third[i] = rb;
                } else {
                    key[i] = ((long)ra << 32) | (uint)rb;
                    third[i] = rc;
                }
                order[i] = i;
            }
            Array.Sort(key, order);
            for (int i0 = 0, i1; i0 < n; i0 = i1) {
                i1 = i0 + 1;
                while (i1 < n && key[i1] == key[i0]) i1++;
                // (an insertion sort of the run: Array.Sort left its pieces in an unspecified order)
                for (int i = i0 + 1; i < i1; ++i) {
                    int x = order[i], j = i;
                    while (j > i0 && (third[order[j - 1]] > third[x] || (third[order[j - 1]] == third[x] && order[j - 1] > x))) {
                        order[j] = order[j - 1];
                        j--;
                    }
                    order[j] = x;
                }
            }
            var t2 = new Index3i[n];
            var s2 = new int[n];
            var f2 = new bool[n];
            for (int i = 0; i < n; ++i) {
                t2[i] = tris[order[i]];
                s2[i] = source[order[i]];
                f2[i] = flipped[order[i]];
            }
            for (int i = 0; i < n; ++i) {
                tris[i] = t2[i];
                source[i] = s2[i];
                flipped[i] = f2[i];
            }
        }

        // Joins the corner slots of the kept pieces across the edges where they are neighbours (assemble). The edges with two
        // pieces are decided in parallel, by blocks of the sorted edge list (a group belongs to the block it starts in): the union
        // of corner slots is an order-independent forest (ExactMeshEdgeGroups.Union), and the count of conflicts is summed per
        // block. The edges with more pieces (solids touching along an edge) are paired serially afterwards, in the order of the
        // sorted edges, which gives their list as before.
        [MethodImpl(JitHints.Optimize)]
        void join_slots(List<Index3i> tris, int[] parent, long[] edgeKeys, int[] edgeTri, List<KeyValuePair<long, List<KeyValuePair<int, int>>>> nonManifold)
        {
            int m = edgeKeys.Length;
            int blocks = ExactMeshEdgeGroups.Blocks(m), per = ExactMeshEdgeGroups.Per(m, blocks);
            bool atomic = blocks > 1;
            var conflicts = new int[blocks];
            var large = new List<int>[blocks];      // per block: the first entries of its groups with more than two pieces
            ExactMeshEdgeGroups.ForBlocks(blocks, [MethodImpl(JitHints.Optimize)] (int b) => {
                int hi = Math.Min(m, (b + 1) * per), g0 = b * per;
                // (the group that began in the block before is its)
                while (g0 > 0 && g0 < hi && edgeKeys[g0] == edgeKeys[g0 - 1])
                    g0++;
                for (int g1; g0 < hi; g0 = g1) {
                    g1 = g0 + 1;
                    while (g1 < m && edgeKeys[g1] == edgeKeys[g0]) g1++;
                    if (g1 - g0 == 2) {
                        int u = (int)(edgeKeys[g0] >> 32), v = (int)(edgeKeys[g0] & 0xFFFFFFFF);
                        // two pieces that run the edge the same way are not neighbours there (see ConflictEdges)
                        if (runs(tris[edgeTri[g0]], u, v) != runs(tris[edgeTri[g0 + 1]], u, v)) {
                            ExactMeshEdgeGroups.Union(parent, slot_of(tris, edgeTri[g0], u), slot_of(tris, edgeTri[g0 + 1], u), atomic);
                            ExactMeshEdgeGroups.Union(parent, slot_of(tris, edgeTri[g0], v), slot_of(tris, edgeTri[g0 + 1], v), atomic);
                        } else {
                            conflicts[b]++;
                        }
                    } else if (g1 - g0 > 2) {
                        if (large[b] == null)
                            large[b] = new List<int>();
                        large[b].Add(g0);
                    }
                }
            });
            var list = new List<int>();
            for (int b = 0; b < blocks; ++b) {
                ConflictEdges += conflicts[b];
                if (large[b] == null)
                    continue;
                foreach (int g0 in large[b]) {
                    int g1 = g0 + 1;
                    while (g1 < m && edgeKeys[g1] == edgeKeys[g0]) g1++;
                    int u = (int)(edgeKeys[g0] >> 32), v = (int)(edgeKeys[g0] & 0xFFFFFFFF);
                    list.Clear();
                    for (int g = g0; g < g1; ++g)
                        list.Add(edgeTri[g]);
                    list.Sort();        // (the first triangle is the reference half-plane; sort_by_key keeps them in order already)
                    var pairs = pair_around_edge(tris, list, u, v);
                    foreach (var pair in pairs) {
                        ExactMeshEdgeGroups.Union(parent, slot_of(tris, pair.Key, u), slot_of(tris, pair.Value, u), false);
                        ExactMeshEdgeGroups.Union(parent, slot_of(tris, pair.Key, v), slot_of(tris, pair.Value, v), false);
                    }
                    // (pieces left without a neighbour: an odd number, or more running one way than the other)
                    if (2 * pairs.Count < g1 - g0)
                        ConflictEdges++;
                    NonManifoldEdges++;
                    nonManifold.Add(new KeyValuePair<long, List<KeyValuePair<int, int>>>(edgeKeys[g0], pairs));
                }
            }
        }

        // The patches of classify: pieces of one mesh joined across the edges that are not on an intersection curve and have exactly
        // two pieces of that mesh with the same stack. Each group of equal edges is decided on its own, so the groups run in parallel
        // by blocks of the sorted edge list (a group belongs to the block it starts in), the pieces joined in an order-independent
        // forest (ExactMeshEdgeGroups.Union: the classes and their roots do not depend on the order); the joins of the L1 list are
        // collected per block and appended in block order, the order of the sorted edges as before.
        [MethodImpl(JitHints.Optimize)]
        void join_pieces(List<ExactMeshArrangement.OutputTriangle> output, List<int>[] stack, long[] edgeKeys, int[] edgeTri, int[] parent, List<long> joins)
        {
            int m = edgeKeys.Length;
            int blocks = ExactMeshEdgeGroups.Blocks(m), per = ExactMeshEdgeGroups.Per(m, blocks);
            bool atomic = blocks > 1;
            var blockJoins = new List<long>[blocks];
            ExactMeshEdgeGroups.ForBlocks(blocks, [MethodImpl(JitHints.Optimize)] (int b) => {
                int hi = Math.Min(m, (b + 1) * per), g0 = b * per;
                // (the group that began in the block before is its)
                while (g0 > 0 && g0 < hi && edgeKeys[g0] == edgeKeys[g0 - 1])
                    g0++;
                var atEdge = new List<int>();
                List<long> myJoins = null;
                for (int g1; g0 < hi; g0 = g1) {
                    g1 = g0 + 1;
                    while (g1 < m && edgeKeys[g1] == edgeKeys[g0]) g1++;
                    if (arr.ConstraintEdges.Contains(edgeKeys[g0]))
                        continue;
                    // the pieces at the edge by mesh (stable insertion sort, the groups are small)
                    atEdge.Clear();
                    for (int g = g0; g < g1; ++g) {
                        int t = edgeTri[g], k = atEdge.Count;
                        atEdge.Add(t);
                        while (k > 0 && output[atEdge[k - 1]].Mesh > output[t].Mesh) {
                            atEdge[k] = atEdge[k - 1];
                            k--;
                        }
                        atEdge[k] = t;
                    }
                    for (int s0 = 0, s1 = 0; s0 < atEdge.Count; s0 = s1) {
                        s1 = s0 + 1;
                        while (s1 < atEdge.Count && output[atEdge[s1]].Mesh == output[atEdge[s0]].Mesh) s1++;
                        if (s1 - s0 != 2)
                            continue;
                        int a = atEdge[s0], bb = atEdge[s0 + 1];
                        if (same_stack(stack[a], stack[bb]) == false)
                            continue;
                        if (joins != null && stack[a] == null) {
                            if (myJoins == null)
                                myJoins = new List<long>();
                            myJoins.Add(((long)a << 32) | (uint)bb);
                        }
                        ExactMeshEdgeGroups.Union(parent, a, bb, atomic);
                    }
                }
                blockJoins[b] = myJoins;
            });
            if (joins != null)
                for (int b = 0; b < blocks; ++b)
                    if (blockJoins[b] != null)
                        joins.AddRange(blockJoins[b]);
        }

        // vertices with an open input whose fans were split (assemble): for tests
        internal int SplitBowtieVertices;

        // every bowtie vertex of mesh (in vertex order) keeps the fan with its smallest triangle id; each other fan, in
        // the order of its smallest triangle id, gets a new vertex at the same position (vertexPoint extended): the same
        // result on every run. Splitting the fans at one vertex makes no new bowtie at another. Returns the vertices split
        [MethodImpl(JitHints.Optimize)]
        internal static int split_bowties(DMesh3 mesh, List<int> vertexPoint)
        {
            int split = 0, nv = mesh.MaxVertexID;
            var parent = new Dictionary<int, int>();
            var fans = new SortedDictionary<int, List<int>>();
            for (int vid = 0; vid < nv; ++vid) {
                if (mesh.IsVertex(vid) == false || mesh.IsBowtieVertex(vid) == false)
                    continue;
                // the fans: the triangles at vid joined across the edges at vid with two triangles
                parent.Clear();
                foreach (int tid in mesh.VtxTrianglesItr(vid))
                    parent[tid] = tid;
                foreach (int eid in mesh.VtxEdgesItr(vid)) {
                    Index2i et = mesh.GetEdgeT(eid);
                    if (et.b != DMesh3.InvalidID) {
                        int ra = root_of(parent, et.a), rb = root_of(parent, et.b);
                        if (ra != rb)
                            parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
                    }
                }
                // (each root is the smallest triangle id of its fan: roots only ever point to smaller ids)
                fans.Clear();
                foreach (int tid in new List<int>(parent.Keys)) {
                    int r = root_of(parent, tid);
                    if (fans.TryGetValue(r, out List<int> fan) == false)
                        fans[r] = fan = new List<int>();
                    fan.Add(tid);
                }
                if (fans.Count < 2)
                    continue;
                split++;
                bool first = true;
                foreach (List<int> fan in fans.Values) {
                    if (first) {
                        first = false;
                        continue;
                    }
                    int copy = mesh.AppendVertex(mesh.GetVertex(vid));
                    vertexPoint.Add(vertexPoint[vid]);
                    fan.Sort();
                    foreach (int tid in fan) {
                        Index3i t = mesh.GetTriangle(tid);
                        if (t.a == vid) t.a = copy;
                        else if (t.b == vid) t.b = copy;
                        else t.c = copy;
                        mesh.SetTriangle(tid, t, false);
                    }
                }
            }
            return split;
        }

        static int root_of(Dictionary<int, int> parent, int x)
        {
            while (parent[x] != x)
                x = parent[x];
            return x;
        }

        // positions with two or more vertices (Contacts)
        static int count_contacts(DMesh3 mesh)
        {
            var seen = new Dictionary<Vector3d, int>();
            int contacts = 0;
            foreach (int v in mesh.VertexIndices()) {
                Vector3d p = mesh.GetVertex(v);
                // (-0.0 and 0.0 are one position: Vector3d's equality compares with ==, and double's hash is the same
                // for both, on .NET Framework as on .NET)
                int n;
                seen.TryGetValue(p, out n);
                if (n == 1)
                    contacts++;
                seen[p] = n + 1;
            }
            return contacts;
        }

        // per vertex of the last assembled result: is it an input vertex; the id of its exact point
        bool[] resultFixed;
        int[] resultPointId;

        [MethodImpl(JitHints.Optimize)]
        internal int append_triangle(DMesh3 result, int a, int b, int c, List<int> vertexPoint)
        {
            // (a triangle that would run an edge of the mesh the same way as the triangle there is not added there
            // either: the pieces' corners can be joined around both ends of an edge where they are not neighbours)
            if (runs_existing(result, a, b) == false && runs_existing(result, b, c) == false && runs_existing(result, c, a) == false) {
                int tid0 = result.AppendTriangle(a, b, c);
                if (tid0 >= 0)
                    return tid0;
            }
            // (an edge with more than two triangles that could not be split, or one that the triangle would run the
            // same way as the triangle there: kept, with copies of as few of its vertices as possible, so that it keeps
            // the neighbours it can have and no vertex is left without triangles)
            NonManifoldTriangles++;
            int[] f = { a, b, c };
            foreach (int mask in new[] { 1, 2, 4, 3, 5, 6, 7 }) {
                bool ok = true;
                for (int k = 0; k < 3 && ok; ++k) {
                    int k1 = (k + 1) % 3;
                    if ((mask & (1 << k)) == 0 && (mask & (1 << k1)) == 0) {
                        // (two corners that are the same vertex and both keep it: AppendTriangle refuses the triangle, so a mask that copies the third one only would lose it)
                        ok = f[k] != f[k1] && can_add_edge(result, f[k], f[k1]);
                    }
                    // (a vertex that keeps its place gets one more triangle: not past the 32,766 of a short count, #1693; AppendTriangle would refuse the triangle
                    // and it would be lost. The vertex that is full gets a copy, like those at an edge that cannot be added; the mask 7 copies all three)
                    if (ok && (mask & (1 << k)) == 0)
                        ok = result.vertex_refs_fit(f[k], 1);
                }
                if (ok == false)
                    continue;
                int[] g = new int[3];
                for (int k = 0; k < 3; ++k) {
                    g[k] = f[k];
                    if ((mask & (1 << k)) != 0) {
                        // (a vertex that is full: the triangles after this one that cannot stay at it go to the same copy while it has room, so that they share one seam,
                        // not one flap each; any other vertex gets a copy of its own for each triangle, as before)
                        bool full = result.vertex_refs_fit(f[k], 1) == false;
                        int copy;
                        if (full && fullVertexCopies != null && fullVertexCopiesOf == result && fullVertexCopies.TryGetValue(f[k], out copy) && result.vertex_refs_fit(copy, 1)) {
                            g[k] = copy;
                            continue;
                        }
                        g[k] = result.AppendVertex(result.GetVertex(f[k]));
                        vertexPoint.Add(vertexPoint[f[k]]);
                        if (full) {
                            if (fullVertexCopies == null || fullVertexCopiesOf != result) {
                                fullVertexCopies = new Dictionary<int, int>();
                                fullVertexCopiesOf = result;
                            }
                            fullVertexCopies[f[k]] = g[k];
                        }
                    }
                }
                int tid = result.AppendTriangle(g[0], g[1], g[2]);
                if (tid < 0)
                    DroppedTriangles++;       // (no known input: the copies are new vertices, so it cannot be refused for a count; counted, not hidden)
                return tid;
            }
            DroppedTriangles++;
            return DMesh3.InvalidID;
        }

        // output TriangleGroup id for input triangle (meshIndex, tid), preserving the input mesh's group (0 if ungrouped)
        // plus GroupOffsets[meshIndex] when configured
        int output_group_of(PreparedInput[] prepared, int meshIndex, int tid)
        {
            int offset = (GroupOffsets != null && meshIndex < GroupOffsets.Length) ? GroupOffsets[meshIndex] : 0;
            DMesh3 src = prepared[meshIndex].Source;
            int raw = src.HasTriangleGroups ? src.GetTriangleGroup(tid) : 0;
            return offset + raw;
        }

        // exact input provenance of arrangement input triangle arrTriIdx with assembly orientation flip isFlipped
        TriangleProvenance provenance_of(PreparedInput[] prepared, int arrTriIdx, bool isFlipped)
        {
            ExactMeshArrangement.InputTriangle it = arr.Triangles[arrTriIdx];
            int m = it.Mesh, tid = it.Tid;
            bool inputFlipped = false;
            if (prepared[m].Input != prepared[m].Source) {
                Index3i orig = prepared[m].Source.GetTriangle(tid);
                Index3i used = prepared[m].Input.GetTriangle(tid);
                inputFlipped = orig.a != used.a || orig.b != used.b || orig.c != used.c;
            }
            return new TriangleProvenance { MeshIndex = m, SourceTriangle = tid, Reversed = isFlipped ^ inputFlipped };
        }

        // ResultProvenance after SafeRounding: untouched triangles keep their exact pre-rounding provenance directly
        // (and restore their group if try_zip rolled back without a group id); triangles edited or created by
        // MeshRoundingRepair pick the candidate pre-rounding provenance at their vertices whose input triangle is
        // nearest to the edited triangle's centroid (computed per-candidate in a local frame shifted to tv.a and scaled
        // by an exact power of two, preferring consistently oriented candidates on near-coincident opposite-facing faces).
        internal void rederive_provenance(PreparedInput[] prepared, Index3i[] beforeTris, TriangleProvenance[] beforeProv)
        {
            var sources = new DMesh3[prepared.Length];
            for (int i = 0; i < prepared.Length; ++i)
                sources[i] = prepared[i].Source;
            ResultProvenance = RederiveProvenance(Result, sources, beforeTris, beforeProv,
                Rounding != null ? Rounding.MaxLength : 0.0, PreserveTriangleGroups, GroupOffsets);
        }

        static int rederive_group_of(IReadOnlyList<DMesh3> sources, int[] groupOffsets, int meshIndex, int tid)
        {
            int offset = (groupOffsets != null && meshIndex < groupOffsets.Length) ? groupOffsets[meshIndex] : 0;
            DMesh3 src = sources[meshIndex];
            int raw = src.HasTriangleGroups ? src.GetTriangleGroup(tid) : 0;
            return offset + raw;
        }

        // Shared static provenance re-derivation after rounding (used by ExactMeshBoolean and ExactMeshPartition).
        internal static TriangleProvenance[] RederiveProvenance(DMesh3 mesh, IReadOnlyList<DMesh3> sources,
            Index3i[] beforeTris, TriangleProvenance[] beforeProv, double roundingMaxLength,
            bool preserveTriangleGroups = false, int[] groupOffsets = null)
        {
            int maxT = mesh.MaxTriangleID;
            int nBefore = beforeTris.Length < beforeProv.Length ? beforeTris.Length : beforeProv.Length;
            var prov = new TriangleProvenance[maxT];
            for (int i = 0; i < maxT; ++i)
                prov[i] = TriangleProvenance.None;
            Dictionary<int, List<TriangleProvenance>> atVertex = null;
            List<TriangleProvenance> allUniqueBefore = null;
            var cands = new List<TriangleProvenance>();
            for (int tid = 0; tid < maxT; ++tid) {
                if (mesh.IsTriangle(tid) == false)
                    continue;
                Index3i tv = mesh.GetTriangle(tid);
                if (tid < nBefore && beforeProv[tid].IsValid) {
                    Index3i bt = beforeTris[tid];
                    if (bt.a == tv.a && bt.b == tv.b && bt.c == tv.c) {
                        prov[tid] = beforeProv[tid];
                        if (preserveTriangleGroups)
                            mesh.SetTriangleGroup(tid, rederive_group_of(sources, groupOffsets, beforeProv[tid].MeshIndex, beforeProv[tid].SourceTriangle));
                        continue;
                    }
                }
                if (atVertex == null) {
                    atVertex = new Dictionary<int, List<TriangleProvenance>>();
                    for (int b = 0; b < nBefore; ++b) {
                        TriangleProvenance bp = beforeProv[b];
                        if (bp.IsValid == false || beforeTris[b].a < 0)
                            continue;
                        Index3i bt = beforeTris[b];
                        for (int k = 0; k < 3; ++k) {
                            int v = k == 0 ? bt.a : (k == 1 ? bt.b : bt.c);
                            List<TriangleProvenance> list;
                            if (atVertex.TryGetValue(v, out list) == false)
                                atVertex[v] = list = new List<TriangleProvenance>();
                            add_unique_prov(list, bp);
                        }
                    }
                }
                cands.Clear();
                for (int k = 0; k < 3; ++k) {
                    int v = k == 0 ? tv.a : (k == 1 ? tv.b : tv.c);
                    List<TriangleProvenance> list;
                    if (atVertex.TryGetValue(v, out list))
                        for (int j = 0; j < list.Count; ++j)
                            add_unique_prov(cands, list[j]);
                }
                if (cands.Count == 0) {
                    if (allUniqueBefore == null) {
                        allUniqueBefore = new List<TriangleProvenance>();
                        var seen = new HashSet<TriangleProvenance>();
                        for (int b = 0; b < beforeProv.Length; ++b)
                            if (beforeProv[b].IsValid && seen.Add(beforeProv[b]))
                                allUniqueBefore.Add(beforeProv[b]);
                    }
                    for (int i = 0; i < allUniqueBefore.Count; ++i)
                        cands.Add(allUniqueBefore[i]);
                }
                if (cands.Count == 0)
                    continue;

                Vector3d p0 = mesh.GetVertex(tv.a), p1 = mesh.GetVertex(tv.b), p2 = mesh.GetVertex(tv.c);
                Vector3d e1 = new Vector3d(p1.x - p0.x, p1.y - p0.y, p1.z - p0.z);
                Vector3d e2 = new Vector3d(p2.x - p0.x, p2.y - p0.y, p2.z - p0.z);
                Vector3d cRel = new Vector3d((e1.x + e2.x) / 3.0, (e1.y + e2.y) / 3.0, (e1.z + e2.z) / 3.0);
                double triScale = max_abs_vec(e1);
                double e2Scale = max_abs_vec(e2);
                if (e2Scale > triScale) triScale = e2Scale;
                Vector3d rn = scaled_cross(e1, e2);

                double[] dists = new double[cands.Count];
                bool[] aligned = new bool[cands.Count];
                double minDist = double.PositiveInfinity;
                for (int i = 0; i < cands.Count; ++i) {
                    Vector3d va = Vector3d.Zero, vb = Vector3d.Zero, vc = Vector3d.Zero;
                    sources[cands[i].MeshIndex].GetTriVertices(cands[i].SourceTriangle, ref va, ref vb, ref vc);
                    Vector3d sa = new Vector3d(va.x - p0.x, va.y - p0.y, va.z - p0.z);
                    Vector3d sb = new Vector3d(vb.x - p0.x, vb.y - p0.y, vb.z - p0.z);
                    Vector3d sc = new Vector3d(vc.x - p0.x, vc.y - p0.y, vc.z - p0.z);
                    double d = cand_point_triangle_dist(cRel, sa, sb, sc);
                    dists[i] = d;
                    if (d < minDist)
                        minDist = d;
                    Vector3d sn = scaled_cross(new Vector3d(vb.x - va.x, vb.y - va.y, vb.z - va.z), new Vector3d(vc.x - va.x, vc.y - va.y, vc.z - va.z));
                    if (cands[i].Reversed)
                        sn = new Vector3d(-sn.x, -sn.y, -sn.z);
                    aligned[i] = (rn.x * sn.x + rn.y * sn.y + rn.z * sn.z) >= 0;
                }

                // Prefer candidates with matching orientation when near-coincident opposite-facing faces tie within rounding drift.
                double orientTol = roundingMaxLength;
                double scaleTol = (triScale > 0 && double.IsInfinity(triScale) == false) ? ldexp_exact(triScale, -40) : 0.0;
                if (scaleTol > orientTol) orientTol = scaleTol;
                double alignCeiling = double.IsInfinity(minDist) ? double.PositiveInfinity : minDist + orientTol;
                bool hasAlignedNear = false;
                for (int i = 0; i < cands.Count; ++i)
                    if (aligned[i] && double.IsNaN(dists[i]) == false && dists[i] <= alignCeiling) {
                        hasAlignedNear = true;
                        break;
                    }

                TriangleProvenance best = TriangleProvenance.None;
                double bestD = double.PositiveInfinity;
                for (int i = 0; i < cands.Count; ++i) {
                    if (hasAlignedNear && aligned[i] == false)
                        continue;
                    double d = dists[i];
                    if (double.IsNaN(d))
                        continue;
                    if (best.IsValid == false || d < bestD || (d == bestD && compare_prov(cands[i], best) < 0)) {
                        bestD = d;
                        best = cands[i];
                    }
                }
                if (best.IsValid == false)
                    best = cands[0];
                prov[tid] = best;
                if (preserveTriangleGroups)
                    mesh.SetTriangleGroup(tid, rederive_group_of(sources, groupOffsets, best.MeshIndex, best.SourceTriangle));
            }
            return prov;
        }

        // TriangleGroups after SafeRounding when PreserveTriangleGroups is true and TrackFaceProvenance is false:
        // restores exact groups for any triangle edited or zipped by MeshRoundingRepair (for example try_zip appends
        // without a group id). Untouched triangles keep their pre-rounding group in O(1).
        internal void rederive_groups(Index3i[] beforeTris, Vector3d[] beforeVerts, int[] beforeGroup)
        {
            int maxT = Result.MaxTriangleID;
            Dictionary<int, List<int>> atVertex = null;
            var cands = new List<int>();
            for (int tid = 0; tid < maxT; ++tid) {
                if (Result.IsTriangle(tid) == false)
                    continue;
                Index3i tv = Result.GetTriangle(tid);
                if (tid < beforeTris.Length) {
                    Index3i bt = beforeTris[tid];
                    if (bt.a == tv.a && bt.b == tv.b && bt.c == tv.c) {
                        Result.SetTriangleGroup(tid, beforeGroup[tid]);
                        continue;
                    }
                }
                if (atVertex == null) {
                    atVertex = new Dictionary<int, List<int>>();
                    for (int b = 0; b < beforeTris.Length; ++b) {
                        Index3i bt = beforeTris[b];
                        if (bt.a < 0)
                            continue;
                        for (int k = 0; k < 3; ++k) {
                            int v = k == 0 ? bt.a : (k == 1 ? bt.b : bt.c);
                            List<int> list;
                            if (atVertex.TryGetValue(v, out list) == false)
                                atVertex[v] = list = new List<int>();
                            list.Add(b);
                        }
                    }
                }
                cands.Clear();
                for (int k = 0; k < 3; ++k) {
                    int v = k == 0 ? tv.a : (k == 1 ? tv.b : tv.c);
                    List<int> list;
                    if (atVertex.TryGetValue(v, out list))
                        for (int j = 0; j < list.Count; ++j)
                            add_unique_int(cands, list[j]);
                }
                if (cands.Count == 0) {
                    for (int b = 0; b < beforeTris.Length; ++b)
                        if (beforeTris[b].a >= 0)
                            cands.Add(b);
                }
                if (cands.Count == 0)
                    continue;
                Vector3d p0 = Result.GetVertex(tv.a), p1 = Result.GetVertex(tv.b), p2 = Result.GetVertex(tv.c);
                Vector3d cRel = new Vector3d(((p1.x - p0.x) + (p2.x - p0.x)) / 3.0, ((p1.y - p0.y) + (p2.y - p0.y)) / 3.0, ((p1.z - p0.z) + (p2.z - p0.z)) / 3.0);
                int bestIdx = -1;
                double bestD = double.PositiveInfinity;
                for (int i = 0; i < cands.Count; ++i) {
                    Index3i bt = beforeTris[cands[i]];
                    Vector3d va = beforeVerts[bt.a], vb = beforeVerts[bt.b], vc = beforeVerts[bt.c];
                    Vector3d sa = new Vector3d(va.x - p0.x, va.y - p0.y, va.z - p0.z);
                    Vector3d sb = new Vector3d(vb.x - p0.x, vb.y - p0.y, vb.z - p0.z);
                    Vector3d sc = new Vector3d(vc.x - p0.x, vc.y - p0.y, vc.z - p0.z);
                    double d = cand_point_triangle_dist(cRel, sa, sb, sc);
                    if (double.IsNaN(d))
                        continue;
                    if (bestIdx < 0 || d < bestD || (d == bestD && (beforeGroup[cands[i]] < beforeGroup[bestIdx] || (beforeGroup[cands[i]] == beforeGroup[bestIdx] && cands[i] < bestIdx)))) {
                        bestD = d;
                        bestIdx = cands[i];
                    }
                }
                if (bestIdx < 0)
                    bestIdx = cands[0];
                Result.SetTriangleGroup(tid, beforeGroup[bestIdx]);
            }
        }

        static void add_unique_prov(List<TriangleProvenance> list, TriangleProvenance p)
        {
            for (int i = 0; i < list.Count; ++i)
                if (list[i].Equals(p))
                    return;
            list.Add(p);
        }

        static void add_unique_int(List<int> list, int x)
        {
            for (int i = 0; i < list.Count; ++i)
                if (list[i] == x)
                    return;
            list.Add(x);
        }

        internal static int compare_prov(TriangleProvenance a, TriangleProvenance b)
        {
            if (a.MeshIndex != b.MeshIndex) return a.MeshIndex < b.MeshIndex ? -1 : 1;
            if (a.SourceTriangle != b.SourceTriangle) return a.SourceTriangle < b.SourceTriangle ? -1 : 1;
            if (a.Reversed != b.Reversed) return a.Reversed ? 1 : -1;
            return 0;
        }

        static double max_abs_vec(Vector3d v)
        {
            if (double.IsNaN(v.x) || double.IsNaN(v.y) || double.IsNaN(v.z))
                return double.NaN;
            double ax = v.x < 0 ? -v.x : v.x;
            double ay = v.y < 0 ? -v.y : v.y;
            double az = v.z < 0 ? -v.z : v.z;
            double m = ax > ay ? ax : ay;
            return az > m ? az : m;
        }

        // Exact unbiased binary exponent e so that 2^e <= m < 2^(e+1) for positive finite m (including subnormals).
        internal static int ilogb_pos(double m)
        {
            long bits = BitConverter.DoubleToInt64Bits(m);
            int exp = (int)((bits >> 52) & 0x7FFL);
            if (exp == 0) {
                bits = BitConverter.DoubleToInt64Bits(m * 18014398509481984.0); // 2^54
                exp = (int)((bits >> 52) & 0x7FFL);
                return exp - 1023 - 54;
            }
            return exp - 1023;
        }

        // Exact power-of-two scaling across the full double exponent range (including subnormals).
        internal static double ldexp_exact(double x, int shift)
        {
            if (x == 0 || shift == 0)
                return x;
            while (shift > 512) {
                x *= BitConverter.Int64BitsToDouble((long)(1023 + 512) << 52);
                shift -= 512;
            }
            while (shift < -512) {
                x *= BitConverter.Int64BitsToDouble((long)(1023 - 512) << 52);
                shift += 512;
            }
            return x * BitConverter.Int64BitsToDouble((long)(shift + 1023) << 52);
        }

        static Vector3d scale_vec_pow2(Vector3d v, int shift)
        {
            return new Vector3d(ldexp_exact(v.x, shift), ldexp_exact(v.y, shift), ldexp_exact(v.z, shift));
        }

        // Power-of-two scaled cross product (immune to overflow/underflow across full double range).
        internal static Vector3d scaled_cross(Vector3d u, Vector3d v)
        {
            double mu = max_abs_vec(u), mv = max_abs_vec(v);
            if (mu <= 0 || mv <= 0 || double.IsNaN(mu) || double.IsNaN(mv) || double.IsInfinity(mu) || double.IsInfinity(mv))
                return Vector3d.Zero;
            Vector3d su = scale_vec_pow2(u, -ilogb_pos(mu));
            Vector3d sv = scale_vec_pow2(v, -ilogb_pos(mv));
            return new Vector3d(su.y * sv.z - su.z * sv.y, su.z * sv.x - su.x * sv.z, su.x * sv.y - su.y * sv.x);
        }

        // Euclidean distance from p to closed triangle (a, b, c) with per-candidate exact power-of-two scaling
        // (exact under 2^k scaling, immune to subnormal/mixed-scale underflow and overflow).
        internal static double cand_point_triangle_dist(Vector3d p, Vector3d a, Vector3d b, Vector3d c)
        {
            double m = max_abs_vec(p);
            double ma = max_abs_vec(a); if (ma > m) m = ma;
            double mb = max_abs_vec(b); if (mb > m) m = mb;
            double mc = max_abs_vec(c); if (mc > m) m = mc;
            if (double.IsNaN(m + ma + mb + mc) || double.IsInfinity(m))
                return double.PositiveInfinity;
            if (m == 0)
                return 0.0;
            int e = ilogb_pos(m);
            double dsq = point_triangle_dist_sq(scale_vec_pow2(p, -e), scale_vec_pow2(a, -e), scale_vec_pow2(b, -e), scale_vec_pow2(c, -e));
            if (double.IsNaN(dsq))
                return double.PositiveInfinity;
            return dsq <= 0 ? 0.0 : ldexp_exact(Math.Sqrt(dsq), e);
        }

        internal static double min_vertex_dist_sq(Vector3d p, Vector3d a, Vector3d b, Vector3d c)
        {
            double dax = p.x - a.x, day = p.y - a.y, daz = p.z - a.z;
            double da = dax * dax + day * day + daz * daz;
            double dbx = p.x - b.x, dby = p.y - b.y, dbz = p.z - b.z;
            double db = dbx * dbx + dby * dby + dbz * dbz;
            double dcx = p.x - c.x, dcy = p.y - c.y, dcz = p.z - c.z;
            double dc = dcx * dcx + dcy * dcy + dcz * dcz;
            double m = da < db ? da : db;
            return dc < m ? dc : m;
        }

        // squared distance from point p to closed triangle (a, b, c) (Ericson, Real-Time Collision Detection §5.1.5)
        // with every denominator guarded so degenerate/coincident/collinear triangles never divide 0/0.
        internal static double point_triangle_dist_sq(Vector3d p, Vector3d a, Vector3d b, Vector3d c)
        {
            double abx = b.x - a.x, aby = b.y - a.y, abz = b.z - a.z;
            double acx = c.x - a.x, acy = c.y - a.y, acz = c.z - a.z;
            double apx = p.x - a.x, apy = p.y - a.y, apz = p.z - a.z;
            double d1 = abx * apx + aby * apy + abz * apz;
            double d2 = acx * apx + acy * apy + acz * apz;
            if (d1 <= 0 && d2 <= 0)
                return apx * apx + apy * apy + apz * apz;

            double bpx = p.x - b.x, bpy = p.y - b.y, bpz = p.z - b.z;
            double d3 = abx * bpx + aby * bpy + abz * bpz;
            double d4 = acx * bpx + acy * bpy + acz * bpz;
            if (d3 >= 0 && d4 <= d3)
                return bpx * bpx + bpy * bpy + bpz * bpz;

            double vc = d1 * d4 - d3 * d2;
            double denom1 = d1 - d3;
            if (vc <= 0 && d1 >= 0 && d3 <= 0 && denom1 > 0) {
                double v = d1 / denom1;
                double dx = apx - v * abx, dy = apy - v * aby, dz = apz - v * abz;
                return dx * dx + dy * dy + dz * dz;
            }

            double cpx = p.x - c.x, cpy = p.y - c.y, cpz = p.z - c.z;
            double d5 = abx * cpx + aby * cpy + abz * cpz;
            double d6 = acx * cpx + acy * cpy + acz * cpz;
            if (d6 >= 0 && d5 <= d6)
                return cpx * cpx + cpy * cpy + cpz * cpz;

            double vb = d5 * d2 - d1 * d6;
            // (denom2 = |ac|^2 and denom3 = |bc|^2 in exact arithmetic, so a guard that fails means c == a or c == b: for c == a, ac is exactly the zero vector,
            // d2 = d4 = d6 = 0 and the vertex a / b regions and the edge ab region above have returned; for c == b, ac equals ab bit for bit, so d2 == d1, d4 == d3, d6 == d5 and vc == 0 and the same regions return: the guards only keep the
            // division safe and removing them changes no result)
            double denom2 = d2 - d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0 && denom2 > 0) {
                double w = d2 / denom2;
                double dx = apx - w * acx, dy = apy - w * acy, dz = apz - w * acz;
                return dx * dx + dy * dy + dz * dz;
            }

            double va = d3 * d6 - d5 * d4;
            double denom3 = (d4 - d3) + (d5 - d6);
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0 && denom3 > 0) {
                double w = (d4 - d3) / denom3;
                double dx = bpx - w * (c.x - b.x), dy = bpy - w * (c.y - b.y), dz = bpz - w * (c.z - b.z);
                return dx * dx + dy * dy + dz * dz;
            }

            double sum = va + vb + vc;
            if (sum <= 0)
                return min_vertex_dist_sq(p, a, b, c);
            double denom = 1.0 / sum;
            double fv = vb * denom;
            double fw = vc * denom;
            double fx = apx - fv * abx - fw * acx;
            double fy = apy - fv * aby - fw * acy;
            double fz = apz - fv * abz - fw * acz;
            return fx * fx + fy * fy + fz * fz;
        }

        // (append_triangle) the copy that takes the triangles of a full vertex of the result being built, per vertex; reset by Compute
        Dictionary<int, int> fullVertexCopies;
        DMesh3 fullVertexCopiesOf;

        // a triangle can run a -> b: no edge (a, b) yet, or one with one triangle that runs it b -> a
        [MethodImpl(JitHints.Optimize)]
        static bool can_add_edge(DMesh3 mesh, int a, int b)
        {
            int eid = mesh.FindEdge(a, b);
            return eid == DMesh3.InvalidID || (mesh.IsBoundaryEdge(eid) && runs_existing(mesh, a, b) == false);
        }

        // the edge (a, b) of the mesh exists and a triangle at it runs a -> b
        [MethodImpl(JitHints.Optimize)]
        static bool runs_existing(DMesh3 mesh, int a, int b)
        {
            int eid = mesh.FindEdge(a, b);
            if (eid == DMesh3.InvalidID)
                return false;
            Index2i et = mesh.GetEdgeT(eid);
            return runs(mesh.GetTriangle(et.a), a, b) || (et.b != DMesh3.InvalidID && runs(mesh.GetTriangle(et.b), a, b));
        }

        // pairs of triangles that are neighbours across edge (u, v): for two triangles the pair, for more each
        // triangle with the next one around the edge on its back (solid) side, which runs the other way
        [MethodImpl(JitHints.Optimize)]
        internal List<KeyValuePair<int, int>> pair_around_edge(List<Index3i> tris, List<int> list, int u, int v)
        {
            var pairs = new List<KeyValuePair<int, int>>();
            if (list.Count < 2)
                return pairs;
            if (list.Count == 2) {
                pairs.Add(new KeyValuePair<int, int>(list[0], list[1]));
                return pairs;
            }
            RadialOrder order = radial_order(arr, tris, list, u, v, false);
            // a triangle running u -> v has its normal towards increasing angle: its solid is at decreasing angle
            // (Direction is relative to the axis from the smaller to the larger point; the pairs do not depend on which end is u)
            var used = new HashSet<int>();
            int n = order.Pieces.Length;
            for (int k = 0; k < n; ++k) {
                int t = order.Pieces[k];
                if (order.Direction[k] <= 0 || used.Contains(t))
                    continue;
                int prev = (k - 1 + n) % n;
                int next = order.Pieces[prev];
                if (order.Direction[prev] < 0 && used.Contains(next) == false) {
                    pairs.Add(new KeyValuePair<int, int>(t, next));
                    used.Add(t); used.Add(next);
                }
            }
            return pairs;
        }

        /// <summary>
        /// The exact cyclic order of pieces around an edge, from <see cref="radial_order"/>.
        /// </summary>
        internal sealed class RadialOrder
        {
            /// <summary> the point ids of the axis, Low smaller than High by <see cref="ExactMeshArrangement.ComparePoints"/> (not by id) </summary>
            public int Low, High;
            /// <summary> the pieces (the triangle ids of the input list) in the order of increasing angle around the axis Low -> High; the
            /// first angle is the half-plane of the first piece of the input list (the piece at position 0 if no other piece of the list
            /// lies in that half-plane with a smaller id; the input list is expected in ascending order of ids, as the assembly gives it) </summary>
            public int[] Pieces;
            /// <summary> per position: 1 if the piece runs Low -> High, -1 if it runs High -> Low (the piece's solid is then at the
            /// decreasing, respectively increasing, angle side: a piece running Low -> High has its normal towards increasing angle) </summary>
            public int[] Direction;
            /// <summary> per position k, only if asked for: true if the piece at k lies in the same half-plane as the piece at k - 1
            /// (never at 0, never across the wrap-around; such pieces are ordered by id); null if not asked for </summary>
            public bool[] SameHalfPlane;
        }

        /// <summary>
        /// The pieces (triangles that have the edge u, v as a side) sorted by their exact angle around the axis of the edge. Exact:
        /// half-planes can differ by less than the rounding of the points; a half-plane class (0: the first piece's half-plane,
        /// 1: angle in (0, pi), 2: pi, 3: (pi, 2 pi)) by the signs of two exact dot products, pieces of one open class by the
        /// sign of a cross product, pieces of one half-plane (angle equal, also for coincident ones) by the triangle id. No error
        /// bound and no floating-point decision; the same signs the assembly's pairing uses.
        /// </summary>
        /// <param name="arr">the arrangement whose points the ids in <paramref name="tris"/> name</param>
        /// <param name="tris">the pieces by id: three point ids per piece, wound as the piece; every piece in <paramref name="list"/> has u and v among them</param>
        /// <param name="list">the ids of the pieces at the edge, no duplicates (any number: for one or two pieces the result is the same
        /// computation, so a caller that needs no order for them skips the call and saves the exact points); the first one is the reference of angle 0</param>
        /// <param name="u">one end of the edge; the order does not depend on which one is u and which is v (the axis goes from the smaller point to the larger one by ComparePoints, not by id: ids depend on the thread schedule)</param>
        /// <param name="v">the other end</param>
        /// <param name="reportTies">fill <see cref="RadialOrder.SameHalfPlane"/> (one more sign per neighbouring pair in an open class); the result order is the same either way</param>
        /// <returns>the order, increasing angle seen as the right-hand turn around Low -> High; pieces in one half-plane are neighbours in the order of ascending id</returns>
        internal static RadialOrder radial_order(ExactMeshArrangement arr, List<Index3i> tris, List<int> list, int u, int v, bool reportTies)
        {
            if (arr.ComparePoints(u, v) > 0) { int tmp = u; u = v; v = tmp; }
            ExactPoint3 U = arr.Exact(u), V = arr.Exact(v);
            BigInteger[] axis = scaled_difference(V, U);
            var dir = new Dictionary<int, BigInteger[]>();
            var half = new Dictionary<int, int>();
            BigInteger[] r = null, y = null;
            foreach (int t in list) {
                Index3i f = tris[t];
                BigInteger[] d = scaled_difference(arr.Exact(f.a + f.b + f.c - u - v), U);
                if (r == null) {
                    r = d;
                    y = cross(axis, r);
                }
                dir[t] = d;
                // 0: the first half-plane, 1: angle in (0, pi), 2: pi, 3: (pi, 2 pi)
                int s = dot(y, d).Sign;
                half[t] = (s > 0) ? 1 : (s < 0) ? 3 : (dot(cross(axis, d), y).Sign > 0) ? 0 : 2;
            }
            // the order of a and b without the final tie by id
            Func<int, int, int> angle_compare = (a, b) => {
                int c = half[a].CompareTo(half[b]);
                if (c == 0 && (half[a] & 1) == 1)
                    c = -dot(cross(axis, dir[a]), dir[b]).Sign;      // b at a larger angle than a: positive
                return c;
            };
            var sorted = new List<int>(list);
            sorted.Sort((a, b) => {
                int c = angle_compare(a, b);
                return (c != 0) ? c : a.CompareTo(b);
            });
            int n = sorted.Count;
            var order = new RadialOrder { Low = u, High = v, Pieces = sorted.ToArray(), Direction = new int[n] };
            for (int k = 0; k < n; ++k)
                order.Direction[k] = runs(tris[sorted[k]], u, v) ? 1 : runs(tris[sorted[k]], v, u) ? -1 : 0;
            if (reportTies) {
                order.SameHalfPlane = new bool[n];
                for (int k = 1; k < n; ++k)
                    order.SameHalfPlane[k] = angle_compare(sorted[k - 1], sorted[k]) == 0;
            }
            return order;
        }

        // p - q times the positive factor p.W q.W
        static BigInteger[] scaled_difference(ExactPoint3 p, ExactPoint3 q)
        {
            return new[] { p.X * q.W - q.X * p.W, p.Y * q.W - q.Y * p.W, p.Z * q.W - q.Z * p.W };
        }

        static BigInteger[] cross(BigInteger[] a, BigInteger[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        static BigInteger dot(BigInteger[] a, BigInteger[] b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        static bool runs(Index3i t, int u, int v)
        {
            return (t.a == u && t.b == v) || (t.b == u && t.c == v) || (t.c == u && t.a == v);
        }

        // -----------------------------------------------------------------------------------------------------------------
        // Stage 3A (4A-1, docs/design/EXACT_MESH_PARTITION.md §2): Patch-Level Cell-Graph DFS for dense closed-solid
        // arrangements. Populates patchWinding[find_const(parent, r)] for every join_pieces root r in firsts with the exact
        // same sparse [m0, w0, ...] contents as patch_winding(r, ...), using 1 exact anchor ray per connected cell-graph
        // component instead of O(Patches) rays.
        // -----------------------------------------------------------------------------------------------------------------

        struct CellDfsFrame
        {
            public int AdjPos, AdjEnd, UndoPatch, UndoSign;
        }

        static bool runs_piece(ExactMeshArrangement.OutputTriangle ot, int u, int v)
        {
            return (ot.A == u && ot.B == v) || (ot.B == u && ot.C == v) || (ot.C == u && ot.A == v);
        }

        static int cg_find(int[] p, int x)
        {
            while (p[x] != x) {
                p[x] = p[p[x]];
                x = p[x];
            }
            return x;
        }

        static void cg_union(int[] p, int a, int b)
        {
            a = cg_find(p, a);
            b = cg_find(p, b);
            if (a == b)
                return;
            if (a < b) p[b] = a; else p[a] = b;
        }

        static int cg_after(int pid, int dir) { return dir > 0 ? 2 * pid : 2 * pid + 1; }
        static int cg_before(int pid, int dir) { return dir > 0 ? 2 * pid + 1 : 2 * pid; }

        // Canonical sorted sparse wall delta for representative piece i:
        // null represents the common single-entry [(output[i].Mesh, +1)];
        // noWinding (length 0) represents an empty net delta (e.g. two opposite coplanar faces of one mesh cancelling);
        // otherwise alternating [m0, d0, m1, d1, ...] in strictly ascending mesh order with d_k != 0.
        [MethodImpl(JitHints.Optimize)]
        int[] cg_canonical_delta(List<ExactMeshArrangement.OutputTriangle> output, List<int>[] stack, int i, List<int> scratchM, List<int> scratchD)
        {
            List<int> st = stack[i];
            if (st == null)
                return null;
            scratchM.Clear();
            scratchD.Clear();
            var src = arr.Triangles[output[i].Source];
            for (int k = 0; k < st.Count; ++k) {
                int ti = st[k];
                if (RegionClipping && region_listed_before(st, ti))
                    continue;
                var U = arr.Triangles[ti];
                int s = ExactLimbSigns.Dot(src.NX, src.NY, src.NZ, U.NX, U.NY, U.NZ) > 0 ? 1 : -1;
                int m = U.Mesh;
                // Representative stacks list ot.Source followed by Coplanar in ascending triangle-index (hence non-decreasing Mesh) order.
                int last = scratchM.Count - 1;
                if (last >= 0 && scratchM[last] == m) {
                    scratchD[last] += s;
                } else {
                    scratchM.Add(m);
                    scratchD.Add(s);
                }
            }
            int nz = 0;
            for (int k = 0; k < scratchM.Count; ++k) {
                if (scratchD[k] != 0) {
                    scratchM[nz] = scratchM[k];
                    scratchD[nz] = scratchD[k];
                    nz++;
                }
            }
            if (nz == 0)
                return noWinding;
            if (nz == 1 && scratchM[0] == output[i].Mesh && scratchD[0] == 1)
                return null;
            var res = new int[2 * nz];
            for (int k = 0; k < nz; ++k) {
                res[2 * k] = scratchM[k];
                res[2 * k + 1] = scratchD[k];
            }
            return res;
        }

        [MethodImpl(JitHints.Optimize)]
        static bool cg_same_delta(List<ExactMeshArrangement.OutputTriangle> output, int[][] deltas, int a, int b)
        {
            int[] da = deltas[a], db = deltas[b];
            if (da == null && db == null)
                return output[a].Mesh == output[b].Mesh;
            if (da == null)
                return db.Length == 2 && db[0] == output[a].Mesh && db[1] == 1;
            if (db == null)
                return da.Length == 2 && da[0] == output[b].Mesh && da[1] == 1;
            if (da.Length != db.Length)
                return false;
            for (int k = 0; k < da.Length; ++k)
                if (da[k] != db[k])
                    return false;
            return true;
        }

        [MethodImpl(JitHints.Optimize)]
        bool cg_opposite_half_planes(List<ExactMeshArrangement.OutputTriangle> output, int ti, int di, int cpi, int tj, int dj, int cpj)
        {
            if (cpi != cpj)
                return false;
            var Ti = arr.Triangles[output[ti].Source];
            var Tj = arr.Triangles[output[tj].Source];
            int ndot = ExactLimbSigns.Dot(Ti.NX, Ti.NY, Ti.NZ, Tj.NX, Tj.NY, Tj.NZ);
            return ndot * (di * dj) < 0;
        }

        // Seed comparison for Fast Case 2 (double arithmetic only — zero libm/trig/sqrt, purely a hint verified by 4 exact filtered Orient3d calls).
        [MethodImpl(JitHints.Optimize)]
        static int cg_seed_compare(int a, int b, int ha, int hb, ref Vector3d ax, ref Vector3d va, ref Vector3d vb)
        {
            int c = ha.CompareTo(hb);
            if (c != 0)
                return c;
            if ((ha & 1) == 1) {
                // cross(ax, va) . vb > 0 means vb is at a larger angle than va, so a comes before b (-1).
                double cx = ax.y * va.z - ax.z * va.y;
                double cy = ax.z * va.x - ax.x * va.z;
                double cz = ax.x * va.y - ax.y * va.x;
                double d = cx * vb.x + cy * vb.y + cz * vb.z;
                if (d > 0) return -1;
                if (d < 0) return 1;
            }
            return a.CompareTo(b);
        }

        // Filtered degree-4 Orient3d fast path (§2.4): Fast Case 1 (1 Orient3d on opposite half-plane pairs) and Fast Case 2
        // (4 consecutive strict positive Orient3d turns). Returns false to fall back unconditionally to ExactMeshBoolean.radial_order.
        [MethodImpl(JitHints.Optimize)]
        bool cg_try_deg4_fast(List<ExactMeshArrangement.OutputTriangle> output, int u, int v,
            int t0, int t1, int t2, int t3, out int o0, out int o1, out int o2, out int o3)
        {
            o0 = o1 = o2 = o3 = -1;
            if (DisableFilters)
                return false;

            var ot0 = output[t0]; var ot1 = output[t1]; var ot2 = output[t2]; var ot3 = output[t3];
            int p0 = ot0.A ^ ot0.B ^ ot0.C ^ u ^ v;
            int p1 = ot1.A ^ ot1.B ^ ot1.C ^ u ^ v;
            int p2 = ot2.A ^ ot2.B ^ ot2.C ^ u ^ v;
            int p3 = ot3.A ^ ot3.B ^ ot3.C ^ u ^ v;

            Vector3d uPos = arr.Approx(u), vPos = arr.Approx(v);
            double eu = arr.ApproxError(u), ev = arr.ApproxError(v);
            Vector3d q0 = arr.Approx(p0), q1 = arr.Approx(p1), q2 = arr.Approx(p2), q3 = arr.Approx(p3);
            double e0 = arr.ApproxError(p0), e1 = arr.ApproxError(p1), e2 = arr.ApproxError(p2), e3 = arr.ApproxError(p3);

            int d0 = runs_piece(ot0, u, v) ? 1 : -1;
            int d1 = runs_piece(ot1, u, v) ? 1 : -1;
            int d2 = runs_piece(ot2, u, v) ? 1 : -1;
            int d3 = runs_piece(ot3, u, v) ? 1 : -1;
            int cp0 = arr.CanonicalPlane(4 * ot0.Source);
            int cp1 = arr.CanonicalPlane(4 * ot1.Source);
            int cp2 = arr.CanonicalPlane(4 * ot2.Source);
            int cp3 = arr.CanonicalPlane(4 * ot3.Source);

            // Fast Case 1: two opposite half-plane pairs -> 1 certified Orient3d decides cyclic orientation.
            int fc1A1 = -1, fc1A2 = -1, fc1A3 = -1;
            if (cg_opposite_half_planes(output, t0, d0, cp0, t1, d1, cp1) && cg_opposite_half_planes(output, t2, d2, cp2, t3, d3, cp3)) {
                fc1A1 = 2; fc1A2 = 1; fc1A3 = 3;
            } else if (cg_opposite_half_planes(output, t0, d0, cp0, t2, d2, cp2) && cg_opposite_half_planes(output, t1, d1, cp1, t3, d3, cp3)) {
                fc1A1 = 1; fc1A2 = 2; fc1A3 = 3;
            } else if (cg_opposite_half_planes(output, t0, d0, cp0, t3, d3, cp3) && cg_opposite_half_planes(output, t1, d1, cp1, t2, d2, cp2)) {
                fc1A1 = 1; fc1A2 = 3; fc1A3 = 2;
            }
            if (fc1A1 >= 0) {
                Vector3d qa1 = fc1A1 == 1 ? q1 : q2;
                double ea1 = fc1A1 == 1 ? e1 : e2;
                int turn = -orient3d_filtered_err(ref uPos, ref vPos, ref q0, ref qa1, eu, ev, e0, ea1);
                if (turn == 1 || turn == -1) {
                    int ta1 = fc1A1 == 1 ? t1 : t2;
                    int ta2 = fc1A2 == 1 ? t1 : (fc1A2 == 2 ? t2 : t3);
                    int ta3 = fc1A3 == 2 ? t2 : t3;
                    if (turn == 1) {
                        o0 = t0; o1 = ta1; o2 = ta2; o3 = ta3;
                    } else {
                        o0 = t0; o1 = ta3; o2 = ta2; o3 = ta1;
                    }
                    CellGraphFastCase1++;
                    return true;
                }
                return false;
            }

            // Fast Case 2: general convex transverse crease -> seed candidate cyclic order and verify all 4 strict turns.
            Vector3d ax = new Vector3d(vPos.x - uPos.x, vPos.y - uPos.y, vPos.z - uPos.z);
            Vector3d r0 = new Vector3d(q0.x - uPos.x, q0.y - uPos.y, q0.z - uPos.z);
            Vector3d r1 = new Vector3d(q1.x - uPos.x, q1.y - uPos.y, q1.z - uPos.z);
            Vector3d r2 = new Vector3d(q2.x - uPos.x, q2.y - uPos.y, q2.z - uPos.z);
            Vector3d r3 = new Vector3d(q3.x - uPos.x, q3.y - uPos.y, q3.z - uPos.z);
            Vector3d y = ax.Cross(r0);

            int h1 = cg_half_class(ref ax, ref y, ref r1);
            int h2 = cg_half_class(ref ax, ref y, ref r2);
            int h3 = cg_half_class(ref ax, ref y, ref r3);

            int i1 = 1, i2 = 2, i3 = 3;
            int hi1 = h1, hi2 = h2, hi3 = h3;
            Vector3d vi1 = r1, vi2 = r2, vi3 = r3;
            if (cg_seed_compare(i1, i2, hi1, hi2, ref ax, ref vi1, ref vi2) > 0) {
                int ti = i1; i1 = i2; i2 = ti;
                int th = hi1; hi1 = hi2; hi2 = th;
                Vector3d tv = vi1; vi1 = vi2; vi2 = tv;
            }
            if (cg_seed_compare(i2, i3, hi2, hi3, ref ax, ref vi2, ref vi3) > 0) {
                int ti = i2; i2 = i3; i3 = ti;
                int th = hi2; hi2 = hi3; hi3 = th;
                Vector3d tv = vi2; vi2 = vi3; vi3 = tv;
            }
            if (cg_seed_compare(i1, i2, hi1, hi2, ref ax, ref vi1, ref vi2) > 0) {
                int ti = i1; i1 = i2; i2 = ti;
            }

            Vector3d pA = i1 == 1 ? q1 : (i1 == 2 ? q2 : q3);
            Vector3d pB = i2 == 1 ? q1 : (i2 == 2 ? q2 : q3);
            Vector3d pC = i3 == 1 ? q1 : (i3 == 2 ? q2 : q3);
            double eA = i1 == 1 ? e1 : (i1 == 2 ? e2 : e3);
            double eB = i2 == 1 ? e1 : (i2 == 2 ? e2 : e3);
            double eC = i3 == 1 ? e1 : (i3 == 2 ? e2 : e3);

            if (-orient3d_filtered_err(ref uPos, ref vPos, ref q0, ref pA, eu, ev, e0, eA) == 1
                && -orient3d_filtered_err(ref uPos, ref vPos, ref pA, ref pB, eu, ev, eA, eB) == 1
                && -orient3d_filtered_err(ref uPos, ref vPos, ref pB, ref pC, eu, ev, eB, eC) == 1
                && -orient3d_filtered_err(ref uPos, ref vPos, ref pC, ref q0, eu, ev, eC, e0) == 1) {
                o0 = t0;
                o1 = i1 == 1 ? t1 : (i1 == 2 ? t2 : t3);
                o2 = i2 == 1 ? t1 : (i2 == 2 ? t2 : t3);
                o3 = i3 == 1 ? t1 : (i3 == 2 ? t2 : t3);
                CellGraphFastCase2++;
                return true;
            }
            return false;
        }

        [MethodImpl(JitHints.Optimize)]
        static int cg_half_class(ref Vector3d ax, ref Vector3d y, ref Vector3d d)
        {
            double s = y.x * d.x + y.y * d.y + y.z * d.z;
            if (s > 0) return 1;
            if (s < 0) return 3;
            double cx = ax.y * d.z - ax.z * d.y;
            double cy = ax.z * d.x - ax.x * d.z;
            double cz = ax.x * d.y - ax.y * d.x;
            return (cx * y.x + cy * y.y + cz * y.z > 0) ? 0 : 2;
        }

        [MethodImpl(JitHints.Optimize)]
        void cg_order_deg4(List<ExactMeshArrangement.OutputTriangle> output, int u, int v,
            int t0, int t1, int t2, int t3, List<Index3i> localTris, List<int> localIdx,
            out int o0, out int o1, out int o2, out int o3)
        {
            if (cg_try_deg4_fast(output, u, v, t0, t1, t2, t3, out o0, out o1, out o2, out o3))
                return;
            CellGraphRadialFallbacks++;
            localTris.Clear();
            localIdx.Clear();
            var a0 = output[t0]; localTris.Add(new Index3i(a0.A, a0.B, a0.C)); localIdx.Add(0);
            var a1 = output[t1]; localTris.Add(new Index3i(a1.A, a1.B, a1.C)); localIdx.Add(1);
            var a2 = output[t2]; localTris.Add(new Index3i(a2.A, a2.B, a2.C)); localIdx.Add(2);
            var a3 = output[t3]; localTris.Add(new Index3i(a3.A, a3.B, a3.C)); localIdx.Add(3);
            RadialOrder ro = radial_order(arr, localTris, localIdx, u, v, false);
            int[] map = { t0, t1, t2, t3 };
            o0 = map[ro.Pieces[0]];
            o1 = map[ro.Pieces[1]];
            o2 = map[ro.Pieces[2]];
            o3 = map[ro.Pieces[3]];
        }

        [MethodImpl(JitHints.Optimize)]
        static void cg_glue_deg4(List<ExactMeshArrangement.OutputTriangle> output, int[] cgPatch, int[] cellParent,
            int u, int v, int o0, int o1, int o2, int o3)
        {
            int p0 = cgPatch[o0], p1 = cgPatch[o1], p2 = cgPatch[o2], p3 = cgPatch[o3];
            int d0 = runs_piece(output[o0], u, v) ? 1 : -1;
            int d1 = runs_piece(output[o1], u, v) ? 1 : -1;
            int d2 = runs_piece(output[o2], u, v) ? 1 : -1;
            int d3 = runs_piece(output[o3], u, v) ? 1 : -1;
            cg_union(cellParent, cg_after(p0, d0), cg_before(p1, d1));
            cg_union(cellParent, cg_after(p1, d1), cg_before(p2, d2));
            cg_union(cellParent, cg_after(p2, d2), cg_before(p3, d3));
            cg_union(cellParent, cg_after(p3, d3), cg_before(p0, d0));
        }

        [MethodImpl(JitHints.Optimize)]
        static void cg_sort4(ref int a, ref int b, ref int c, ref int d)
        {
            int t;
            if (a > b) { t = a; a = b; b = t; }
            if (c > d) { t = c; c = d; d = t; }
            if (a > c) { t = a; a = c; c = t; }
            if (b > d) { t = b; b = d; d = t; }
            if (b > c) { t = b; b = c; c = t; }
        }

        [MethodImpl(JitHints.Optimize)]
        int cg_compare_edge(List<int> beU, List<int> beV, int eA, int eB)
        {
            int c = arr.ComparePoints(beU[eA], beU[eB]);
            return c != 0 ? c : arr.ComparePoints(beV[eA], beV[eB]);
        }

        [MethodImpl(JitHints.Optimize)]
        static void cg_apply_delta(List<ExactMeshArrangement.OutputTriangle> output, int[] firstPiece, int[][] deltas,
            int[] w, ref int nonZeroCount, int pid, int sign)
        {
            int fp = firstPiece[pid];
            int[] d = deltas[fp];
            if (d == null) {
                int m = output[fp].Mesh;
                int oldV = w[m];
                int newV = oldV + sign;
                w[m] = newV;
                if (oldV == 0 && newV != 0) nonZeroCount++;
                else if (oldV != 0 && newV == 0) nonZeroCount--;
                return;
            }
            for (int k = 0; k < d.Length; k += 2) {
                int m = d[k];
                int dv = d[k + 1] * sign;
                int oldV = w[m];
                int newV = oldV + dv;
                w[m] = newV;
                if (oldV == 0 && newV != 0) nonZeroCount++;
                else if (oldV != 0 && newV == 0) nonZeroCount--;
            }
        }

        [MethodImpl(JitHints.Optimize)]
        static void cg_emit_cell(int cell, int[] w, int nonZeroCount, int nm,
            int[] cellRootOff, int[] cellRootIds, int[][] patchWinding)
        {
            int r0 = cellRootOff[cell], r1 = cellRootOff[cell + 1];
            if (r0 == r1)
                return;
            int[] sparse;
            if (nonZeroCount == 0) {
                sparse = noWinding;
            } else {
                sparse = new int[2 * nonZeroCount];
                int pos = 0;
                for (int m = 0; m < nm; ++m) {
                    int val = w[m];
                    if (val != 0) {
                        sparse[pos++] = m;
                        sparse[pos++] = val;
                    }
                }
            }
            for (int k = r0; k < r1; ++k)
                patchWinding[cellRootIds[k]] = sparse;
        }

        [MethodImpl(JitHints.Optimize)]
        void classify_cell_graph(List<ExactMeshArrangement.OutputTriangle> output, List<int>[] stack, bool[] representative,
            long[] edgeKeys, int[] edgeTri, int[] parent, List<int> firsts, int[][] patchWinding,
            TriangleBoxTree closedTree, List<int> noOpen, int nm)
        {
            int n = output.Count;
            // 1. Canonical stack deltas for representative pieces (§2.3).
            var deltas = new int[n][];
            var scratchM = new List<int>();
            var scratchD = new List<int>();
            for (int i = 0; i < n; ++i)
                if (representative[i] && stack[i] != null)
                    deltas[i] = cg_canonical_delta(output, stack, i, scratchM, scratchD);

            // 2. Build cell-graph patches (cgPatch) by merging across degree-2 representative-piece edges with
            //    opposite half-edge directions and identical canonical stack deltas; record all remaining edges as
            //    patch-boundary edges (§2.3).
            var cgParent = new int[n];
            for (int i = 0; i < n; ++i)
                cgParent[i] = i;

            int numPoints = arr.PointCount;
            var bndVertDeg = new int[numPoints];
            var bndVertEdge0 = new int[numPoints];
            var bndVertEdge1 = new int[numPoints];
            var beU = new List<int>();
            var beV = new List<int>();
            var beStart = new List<int>();
            var beLen = new List<int>();
            var bePieces = new List<int>();
            var repAtEdge = new List<int>();

            int mEdges = edgeKeys.Length;
            for (int g0 = 0, g1; g0 < mEdges; g0 = g1) {
                long key = edgeKeys[g0];
                g1 = g0 + 1;
                while (g1 < mEdges && edgeKeys[g1] == key) g1++;

                repAtEdge.Clear();
                int prev = -1;
                for (int g = g0; g < g1; ++g) {
                    int t = edgeTri[g];
                    if (representative[t] && t != prev) {
                        repAtEdge.Add(t);
                        prev = t;
                    }
                }
                int deg = repAtEdge.Count;
                if (deg == 0)
                    continue;
                int u = (int)(key >> 32), v = (int)(key & 0xFFFFFFFFL);
                if (deg == 2) {
                    int a = repAtEdge[0], b = repAtEdge[1];
                    // (the direction guard: a and b are the only walls at the edge, so a turn around it gives
                    // d_a * delta(a) + d_b * delta(b) = 0 (d = +-1 the half-edge direction); with equal directions and equal
                    // deltas both deltas are zero (two zero-net stacks, e.g. a zero-thickness input whose stacks have
                    // representatives of opposite orientation). Merging them would change no winding number, but the merged
                    // patch would have no consistent front side and would glue the cells on both sides of the wall into one;
                    // the guard keeps every cell-graph patch oriented (EXACT_MESH_PARTITION.md section 2.3,
                    // ExactBooleanCellGraphTests.DegreeTwoSameDirection_ZeroNetStacks_StayApartAndMatchPerPatch))
                    if (runs_piece(output[a], u, v) != runs_piece(output[b], u, v) && cg_same_delta(output, deltas, a, b)) {
                        cg_union(cgParent, a, b);
                        continue;
                    }
                }
                if (arr.ComparePoints(u, v) > 0) {
                    int tmp = u; u = v; v = tmp;
                }
                int eIdx = beU.Count;
                beU.Add(u);
                beV.Add(v);
                beStart.Add(bePieces.Count);
                beLen.Add(deg);
                for (int k = 0; k < deg; ++k)
                    bePieces.Add(repAtEdge[k]);

                int du = bndVertDeg[u];
                if (du == 0) bndVertEdge0[u] = eIdx;
                else if (du == 1) bndVertEdge1[u] = eIdx;
                bndVertDeg[u] = du + 1;

                int dv = bndVertDeg[v];
                if (dv == 0) bndVertEdge0[v] = eIdx;
                else if (dv == 1) bndVertEdge1[v] = eIdx;
                bndVertDeg[v] = dv + 1;
            }

            // Compact cgPatch ids deterministically by lowest representative piece index.
            var rootToPatch = new int[n];
            var cgPatch = new int[n];
            for (int i = 0; i < n; ++i) {
                rootToPatch[i] = -1;
                cgPatch[i] = -1;
            }
            var firstPieceList = new List<int>();
            for (int i = 0; i < n; ++i) {
                if (representative[i] == false)
                    continue;
                int r = cg_find(cgParent, i);
                int pid = rootToPatch[r];
                if (pid < 0) {
                    pid = firstPieceList.Count;
                    rootToPatch[r] = pid;
                    firstPieceList.Add(i);
                }
                cgPatch[i] = pid;
            }
            int numCgPatches = firstPieceList.Count;
            CellGraphPatches = numCgPatches;
            int[] firstPiece = firstPieceList.ToArray();

            // 3. Patch-boundary radial sort, connected-chain dedup, and cell union-find (§2.4, §2.6).
            var cellParent = new int[2 * numCgPatches];
            for (int s = 0; s < cellParent.Length; ++s)
                cellParent[s] = s;

            int numBnd = beU.Count;
            var isChainable = new bool[numBnd];
            var chainKey0 = new int[numBnd];
            var chainKey1 = new int[numBnd];
            var chainKey2 = new int[numBnd];
            var chainKey3 = new int[numBnd];
            if (CellGraphChainDedup) {
                for (int eIdx = 0; eIdx < numBnd; ++eIdx) {
                    if (beLen[eIdx] != 4)
                        continue;
                    int st = beStart[eIdx];
                    int p0 = cgPatch[bePieces[st]], p1 = cgPatch[bePieces[st + 1]], p2 = cgPatch[bePieces[st + 2]], p3 = cgPatch[bePieces[st + 3]];
                    cg_sort4(ref p0, ref p1, ref p2, ref p3);
                    if (p0 != p1 && p1 != p2 && p2 != p3) {
                        isChainable[eIdx] = true;
                        chainKey0[eIdx] = p0; chainKey1[eIdx] = p1; chainKey2[eIdx] = p2; chainKey3[eIdx] = p3;
                    }
                }
            }

            var edgeHandled = new bool[numBnd];
            var localTris = new List<Index3i>(8);
            var localIdx = new List<int>(8);
            var fwdEdges = new List<int>();
            var fwdVerts = new List<int>();
            var bwdEdges = new List<int>();
            var bwdVerts = new List<int>();
            var chainEdges = new List<int>();
            var chainVerts = new List<int>();

            for (int eIdx = 0; eIdx < numBnd; ++eIdx) {
                if (edgeHandled[eIdx])
                    continue;
                if (Cancellation.IsCancellationRequested)
                    return;
                int deg = beLen[eIdx];
                if (deg < 2) {
                    edgeHandled[eIdx] = true;
                    continue;
                }
                int u = beU[eIdx], v = beV[eIdx], st = beStart[eIdx];
                if (deg == 2) {
                    edgeHandled[eIdx] = true;
                    int a = bePieces[st], b = bePieces[st + 1];
                    int da = runs_piece(output[a], u, v) ? 1 : -1;
                    int db = runs_piece(output[b], u, v) ? 1 : -1;
                    int pa = cgPatch[a], pb = cgPatch[b];
                    cg_union(cellParent, cg_after(pa, da), cg_before(pb, db));
                    cg_union(cellParent, cg_after(pb, db), cg_before(pa, da));
                    continue;
                }
                if (deg == 4) {
                    if (isChainable[eIdx]) {
                        int k0 = chainKey0[eIdx], k1 = chainKey1[eIdx], k2 = chainKey2[eIdx], k3 = chainKey3[eIdx];
                        fwdEdges.Clear();
                        fwdVerts.Clear();
                        fwdEdges.Add(eIdx);
                        fwdVerts.Add(u);
                        fwdVerts.Add(v);
                        bool isLoop = false;
                        int curE = eIdx, curV = v;
                        // (only through vertices of boundary degree 2: at a junction the edge with the same 4 patches
                        // need not keep the cyclic order (section 2.4), and bndVertEdge0 / 1 hold only two of its edges;
                        // ExactBooleanCellGraphTests.ChainWalk_StopsAtJunctions_SameKeyThroughDegreeFourVertex)
                        while (bndVertDeg[curV] == 2) {
                            int nextE = (bndVertEdge0[curV] == curE) ? bndVertEdge1[curV] : bndVertEdge0[curV];
                            if (isChainable[nextE] == false
                                || chainKey0[nextE] != k0 || chainKey1[nextE] != k1
                                || chainKey2[nextE] != k2 || chainKey3[nextE] != k3)
                                break;
                            if (nextE == eIdx) {
                                isLoop = true;
                                break;
                            }
                            int nextV = (beU[nextE] == curV) ? beV[nextE] : beU[nextE];
                            fwdEdges.Add(nextE);
                            fwdVerts.Add(nextV);
                            curE = nextE;
                            curV = nextV;
                        }

                        chainEdges.Clear();
                        chainVerts.Clear();
                        if (isLoop) {
                            int L = fwdEdges.Count;
                            int bestIdx = 0;
                            for (int k = 1; k < L; ++k)
                                if (cg_compare_edge(beU, beV, fwdEdges[k], fwdEdges[bestIdx]) < 0)
                                    bestIdx = k;
                            int e0 = fwdEdges[bestIdx];
                            bool fwdAtBest = (beU[e0] == fwdVerts[bestIdx] && beV[e0] == fwdVerts[bestIdx + 1]);
                            if (fwdAtBest) {
                                for (int s = 0; s < L; ++s) {
                                    int idx = (bestIdx + s) % L;
                                    chainEdges.Add(fwdEdges[idx]);
                                    chainVerts.Add(fwdVerts[idx]);
                                }
                                chainVerts.Add(fwdVerts[bestIdx]);
                            } else {
                                for (int s = 0; s < L; ++s) {
                                    int idx = (bestIdx - s + L) % L;
                                    chainEdges.Add(fwdEdges[idx]);
                                    chainVerts.Add(fwdVerts[idx + 1]);
                                }
                                chainVerts.Add(fwdVerts[bestIdx + 1]);
                            }
                        } else {
                            bwdEdges.Clear();
                            bwdVerts.Clear();
                            curE = eIdx; curV = u;
                            while (bndVertDeg[curV] == 2) {
                                int prevE = (bndVertEdge0[curV] == curE) ? bndVertEdge1[curV] : bndVertEdge0[curV];
                                if (isChainable[prevE] == false
                                    || chainKey0[prevE] != k0 || chainKey1[prevE] != k1
                                    || chainKey2[prevE] != k2 || chainKey3[prevE] != k3)
                                    break;
                                int prevV = (beU[prevE] == curV) ? beV[prevE] : beU[prevE];
                                bwdEdges.Add(prevE);
                                bwdVerts.Add(prevV);
                                curE = prevE;
                                curV = prevV;
                            }
                            for (int k = bwdEdges.Count - 1; k >= 0; --k)
                                chainEdges.Add(bwdEdges[k]);
                            for (int k = 0; k < fwdEdges.Count; ++k)
                                chainEdges.Add(fwdEdges[k]);
                            for (int k = bwdVerts.Count - 1; k >= 0; --k)
                                chainVerts.Add(bwdVerts[k]);
                            for (int k = 0; k < fwdVerts.Count; ++k)
                                chainVerts.Add(fwdVerts[k]);

                            int L = chainEdges.Count;
                            if (L >= 2 && cg_compare_edge(beU, beV, chainEdges[L - 1], chainEdges[0]) < 0) {
                                chainEdges.Reverse();
                                chainVerts.Reverse();
                            }
                        }

                        int chainLen = chainEdges.Count;
                        for (int k = 0; k < chainLen; ++k)
                            edgeHandled[chainEdges[k]] = true;

                        int headE = chainEdges[0];
                        int hu = beU[headE], hv = beV[headE], hst = beStart[headE];
                        int o0, o1, o2, o3;
                        cg_order_deg4(output, hu, hv,
                            bePieces[hst], bePieces[hst + 1], bePieces[hst + 2], bePieces[hst + 3],
                            localTris, localIdx, out o0, out o1, out o2, out o3);
                        cg_glue_deg4(output, cgPatch, cellParent, hu, hv, o0, o1, o2, o3);

                        if (chainLen > 1) {
                            int c0 = cgPatch[o0], c1 = cgPatch[o1], c2 = cgPatch[o2], c3 = cgPatch[o3];
                            bool headForward = (hu == chainVerts[0] && hv == chainVerts[1]);
                            int dp0 = c0, dp1 = headForward ? c1 : c3, dp2 = c2, dp3 = headForward ? c3 : c1;
                            for (int k = 1; k < chainLen; ++k) {
                                int ek = chainEdges[k];
                                int ku = beU[ek], kv = beV[ek], kst = beStart[ek];
                                bool sameDir = (ku == chainVerts[k] && kv == chainVerts[k + 1]);
                                int wp0 = dp0, wp1 = sameDir ? dp1 : dp3, wp2 = dp2, wp3 = sameDir ? dp3 : dp1;
                                int tA = bePieces[kst], tB = bePieces[kst + 1], tC = bePieces[kst + 2], tD = bePieces[kst + 3];
                                int pA = cgPatch[tA], pB = cgPatch[tB], pC = cgPatch[tC];
                                int k0t = (pA == wp0) ? tA : (pB == wp0) ? tB : (pC == wp0) ? tC : tD;
                                int k1t = (pA == wp1) ? tA : (pB == wp1) ? tB : (pC == wp1) ? tC : tD;
                                int k2t = (pA == wp2) ? tA : (pB == wp2) ? tB : (pC == wp2) ? tC : tD;
                                int k3t = (pA == wp3) ? tA : (pB == wp3) ? tB : (pC == wp3) ? tC : tD;
                                cg_glue_deg4(output, cgPatch, cellParent, ku, kv, k0t, k1t, k2t, k3t);
                                CellGraphChainReused++;
                            }
                        }
                        continue;
                    }

                    edgeHandled[eIdx] = true;
                    int u0, u1, u2, u3;
                    cg_order_deg4(output, u, v,
                        bePieces[st], bePieces[st + 1], bePieces[st + 2], bePieces[st + 3],
                        localTris, localIdx, out u0, out u1, out u2, out u3);
                    cg_glue_deg4(output, cgPatch, cellParent, u, v, u0, u1, u2, u3);
                    continue;
                }

                // Degree 3 or >= 5: exact BigInteger radial_order fallback.
                edgeHandled[eIdx] = true;
                CellGraphRadialFallbacks++;
                localTris.Clear();
                localIdx.Clear();
                for (int k = 0; k < deg; ++k) {
                    var ot = output[bePieces[st + k]];
                    localTris.Add(new Index3i(ot.A, ot.B, ot.C));
                    localIdx.Add(k);
                }
                RadialOrder ro = radial_order(arr, localTris, localIdx, u, v, false);
                int cLen = ro.Pieces.Length;
                for (int j = 0; j < cLen; ++j) {
                    int p = bePieces[st + ro.Pieces[j]];
                    int q = bePieces[st + ro.Pieces[(j + 1) % cLen]];
                    int dp = ro.Direction[j], dq = ro.Direction[(j + 1) % cLen];
                    if (dp == 0 || dq == 0)
                        continue;
                    cg_union(cellParent, cg_after(cgPatch[p], dp), cg_before(cgPatch[q], dq));
                }
            }

            // 4. Compact cells deterministically by lowest side index (§2.6).
            var sideCell = new int[2 * numCgPatches];
            var rootToCell = new int[2 * numCgPatches];
            for (int s = 0; s < rootToCell.Length; ++s)
                rootToCell[s] = -1;
            int numCells = 0;
            for (int s = 0; s < sideCell.Length; ++s) {
                int r = cg_find(cellParent, s);
                int cid = rootToCell[r];
                if (cid < 0) {
                    cid = numCells++;
                    rootToCell[r] = cid;
                }
                sideCell[s] = cid;
            }
            CellGraphCells = numCells;

            // 5. Build deterministic per-cell CSR adjacency sorted by (patchId, side) and lowest-index front anchor patch (§2.6).
            // Because every patch pid connects its front side (2*pid) and back side (2*pid+1) in the same connected component
            // and cells are numbered in ascending side order, the first unvisited cell startCell of any component always has an
            // even minimum side 2*pid (so startCell is always on the front side of its lowest-indexed incident patch).
            var anchorPatch = new int[numCells];
            var adjDeg = new int[numCells];
            for (int c = 0; c < numCells; ++c)
                anchorPatch[c] = -1;
            for (int pid = 0; pid < numCgPatches; ++pid) {
                int cf = sideCell[2 * pid], cb = sideCell[2 * pid + 1];
                if (anchorPatch[cf] < 0)
                    anchorPatch[cf] = pid;
                if (cf != cb) {
                    adjDeg[cf]++;
                    adjDeg[cb]++;
                }
            }
            var adjOff = new int[numCells + 1];
            for (int c = 0; c < numCells; ++c)
                adjOff[c + 1] = adjOff[c] + adjDeg[c];
            int totalAdj = adjOff[numCells];
            var adjTo = new int[totalAdj];
            var adjPatch = new int[totalAdj];
            var adjSign = new int[totalAdj];
            var adjWrite = new int[numCells];
            for (int c = 0; c < numCells; ++c)
                adjWrite[c] = adjOff[c];
            for (int pid = 0; pid < numCgPatches; ++pid) {
                int cf = sideCell[2 * pid], cb = sideCell[2 * pid + 1];
                if (cf != cb) {
                    int pf = adjWrite[cf]++;
                    adjTo[pf] = cb; adjPatch[pf] = pid; adjSign[pf] = 1;
                    int pb = adjWrite[cb]++;
                    adjTo[pb] = cf; adjPatch[pb] = pid; adjSign[pb] = -1;
                }
            }

            // Map every join_pieces root in firsts to the cell containing its front side (2 * cgPatch[r]).
            var cellRootDeg = new int[numCells];
            for (int k = 0; k < firsts.Count; ++k) {
                int r = firsts[k];
                cellRootDeg[sideCell[2 * cgPatch[r]]]++;
            }
            var cellRootOff = new int[numCells + 1];
            for (int c = 0; c < numCells; ++c)
                cellRootOff[c + 1] = cellRootOff[c] + cellRootDeg[c];
            var cellRootIds = new int[firsts.Count];
            var cellRootWrite = new int[numCells];
            for (int c = 0; c < numCells; ++c)
                cellRootWrite[c] = cellRootOff[c];
            for (int k = 0; k < firsts.Count; ++k) {
                int r = firsts[k];
                int c = sideCell[2 * cgPatch[r]];
                cellRootIds[cellRootWrite[c]++] = find_const(parent, r);
            }

            // 6. Exact per-component anchoring (1 patch_winding ray per connected cell-graph component) + iterative DFS (§2.6).
            //    6a. The components and their start cells (the lowest cell of each), serially; integers only.
            var visited = new bool[numCells];
            var compStart = new List<int>();
            var reach = new int[numCells];
            for (int startCell = 0; startCell < numCells; ++startCell) {
                if (visited[startCell])
                    continue;
                compStart.Add(startCell);
                visited[startCell] = true;
                int rp = 0;
                reach[rp++] = startCell;
                while (rp > 0) {
                    int c = reach[--rp];
                    for (int pos = adjOff[c]; pos < adjOff[c + 1]; ++pos) {
                        int nc = adjTo[pos];
                        if (visited[nc] == false) {
                            visited[nc] = true;
                            reach[rp++] = nc;
                        }
                    }
                }
            }
            //    6b. One exact anchor ray per component, the components in parallel (as the per-patch path casts its rays).
            int[][] anchorWinding = cg_anchor_rays(compStart, anchorPatch, firstPiece, stack, closedTree, noOpen);
            if (Cancellation.IsCancellationRequested)
                return;
            CellGraphAnchorRays = compStart.Count;

            //    6c. The DFS from each start cell in ascending order, serially.
            Array.Clear(visited, 0, numCells);
            var w = new int[nm];
            int nonZeroCount = 0;
            var dfsStack = new CellDfsFrame[numCells];

            for (int comp = 0; comp < compStart.Count; ++comp) {
                int startCell = compStart[comp];
                if (Cancellation.IsCancellationRequested)
                    return;
                int[] anchorSparse = anchorWinding[comp];

                for (int k = 0; k < anchorSparse.Length; k += 2) {
                    int m = anchorSparse[k], val = anchorSparse[k + 1];
                    if (val != 0) {
                        w[m] = val;
                        nonZeroCount++;
                    }
                }

                visited[startCell] = true;
                cg_emit_cell(startCell, w, nonZeroCount, nm, cellRootOff, cellRootIds, patchWinding);
                int sp = 0;
                dfsStack[sp++] = new CellDfsFrame {
                    AdjPos = adjOff[startCell],
                    AdjEnd = adjOff[startCell + 1],
                    UndoPatch = -1,
                    UndoSign = 0
                };
                while (sp > 0) {
                    int idx = sp - 1;
                    int pos = dfsStack[idx].AdjPos;
                    if (pos < dfsStack[idx].AdjEnd) {
                        dfsStack[idx].AdjPos = pos + 1;
                        int nextCell = adjTo[pos];
                        if (visited[nextCell])
                            continue;
                        int crossPatch = adjPatch[pos];
                        int crossSign = adjSign[pos];
                        cg_apply_delta(output, firstPiece, deltas, w, ref nonZeroCount, crossPatch, crossSign);
                        visited[nextCell] = true;
                        cg_emit_cell(nextCell, w, nonZeroCount, nm, cellRootOff, cellRootIds, patchWinding);
                        dfsStack[sp++] = new CellDfsFrame {
                            AdjPos = adjOff[nextCell],
                            AdjEnd = adjOff[nextCell + 1],
                            UndoPatch = crossPatch,
                            UndoSign = -crossSign
                        };
                    } else {
                        int undoP = dfsStack[idx].UndoPatch;
                        if (undoP >= 0)
                            cg_apply_delta(output, firstPiece, deltas, w, ref nonZeroCount, undoP, dfsStack[idx].UndoSign);
                        sp--;
                    }
                }

                for (int k = 0; k < anchorSparse.Length; k += 2) {
                    int m = anchorSparse[k], val = anchorSparse[k + 1];
                    if (val != 0) {
                        w[m] = 0;
                        nonZeroCount--;
                    }
                }
            }
        }

        // The exact winding numbers in front of each component's anchor patch (the lowest patch on the front side of
        // the component's start cell): one patch_winding ray per component, each independent of the others and written
        // to its own slot (exact integers, no reduction across threads), with a candidate list per worker; the same
        // evaluation the per-patch path runs in parallel, one per patch. Many disjoint components (one anchor each) would
        // otherwise cast their rays serially.
        int[][] cg_anchor_rays(List<int> compStart, int[] anchorPatch, int[] firstPiece, List<int>[] stack,
            TriangleBoxTree closedTree, List<int> noOpen)
        {
            var anchorWinding = new int[compStart.Count][];
            gParallel.ForRange(compStart.Count, () => new List<int>(), (k, candidates) => {
                if (Cancellation.IsCancellationRequested)
                    return;
                int fp = firstPiece[anchorPatch[compStart[k]]];
                anchorWinding[k] = patch_winding(fp, stack[fp], closedTree, noOpen, candidates);
            });
            return anchorWinding;
        }

        /// <summary> internal diagnostic: parallel components merged by ExactPlanarSimplify in the last Compute </summary>
        internal int SimplifyParallelComponents;
    }
}
