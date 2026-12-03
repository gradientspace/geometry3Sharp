// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace g3
{
    /// <summary>
    /// Repairs what rounding exact vertex coordinates to double leaves behind (eg the output of
    /// ExactMeshBoolean, whose intersection points are rational): self-intersections, and degenerate
    /// triangles (needles and caps where intersection points nearly coincide), by local edits whose result
    /// is checked with exact predicates on the doubles. Only edits that create neither a new intersection nor
    /// a new degenerate triangle in their neighbourhood and remove at least one are applied, so the counts
    /// never grow and the repair terminates.
    ///
    /// The edits follow the modification stage of Milenkovic and Sacks ("Geometric rounding and feature
    /// separation in meshes", CAD 2019), applied after rounding: contract a short edge (length at most
    /// MaxDisplacement times the diagonal; the kept vertex at one of the two ends, which keeps the
    /// coordinates as they are, or at the midpoint), flip an edge (caps), and, beyond the paper, move a single
    /// vertex by a tiny amount (along the normal of the triangle it intersects or away from the base of a
    /// cap), which separates intersections that no contraction can (sheets that come within a rounding unit
    /// of each other), and zip two caps on both sides of an edge whose apexes lie on it (a flip would give two
    /// caps again: both are removed and the neighbouring edges along the segment split at the apexes), and,
    /// generalizing the zip, zip a strip: degenerate triangles and slivers connected across edges along a line (eg
    /// fans of nearly collinear points in degenerate input, where every flip gives slivers again), a disk whose
    /// boundary runs strictly monotone along the segment between its two farthest boundary vertices on both sides and
    /// all of whose vertices, the inner ones too, lie between them along it, is removed, and the triangles outside it
    /// along both sides (distinct, their third corners outside the strip) are split at the vertices of the other side,
    /// so that both share one chain (StripZips). Where the coordinates are coarse (far from the origin compared to the
    /// mesh's size, see UlpFactor), a vertex of valence 3 that the rounding put onto the position of another vertex is
    /// removed, its three triangles replaced by the one of its neighbours (VertexRemovals), and FixedVertexF is not used if
    /// FixedWhereCoarse is false (the fixed vertices carry rounding errors of the size of the bound there themselves). The
    /// contractions keep the mesh manifold (link condition, DMesh3.CollapseEdge). Edits at the boundary of open
    /// meshes stay on the boundary curve: a boundary vertex keeps its coordinates in a contraction and is
    /// removed only by contracting a boundary edge into its other end (an interior edge between two boundary
    /// vertices, which would pinch the mesh, is not contracted; an interior vertex may be contracted into a
    /// boundary vertex), and it moves only along one of its boundary edges of the input whose other end has not
    /// moved (not past that end, and over several moves towards the same end); flips and zips do not change
    /// boundary edges. So the boundary keeps its loops, every boundary vertex left stays where it was or on the
    /// input curve, and the curve moves by at most the length of a contracted edge or a move. Bowtie vertices on
    /// the boundary are not edited. No triangle may turn over in an edit (a fold, which is not an intersection),
    /// except slivers
    /// (below 100 times the degenerate area) and triangles not higher than twice the distance a vertex moves
    /// (a move cannot turn over a triangle higher than the move, so the rule matters for flips and zips: tiny
    /// triangles may turn over, they are only checked for intersections and degeneracy). Closed components that keep a
    /// degenerate triangle or were edited, and are tiny (below 1e4 times the degenerate area, eg a flat tetrahedron
    /// between intersection points that nearly coincide) or thinner than MaxDisplacement times the diagonal
    /// (eg the slivers that are the difference of two nearly coincident solids), are removed if
    /// RemoveTinyComponents, as Milenkovic and Sacks do, but (#1216, owner 2026-11-22) only where the coordinates do not
    /// resolve them or the repair could not leave them as they were: a component that before the edits was thinner than 4
    /// units in the last place of its largest coordinate (exact, for the computed area), one that keeps a defect (a
    /// degenerate triangle, an intersecting pair, a contact the rounding made), one whose volume the edits changed by more
    /// than a factor 2 or turned over (exact), and one that was not measured before the edits (neither tiny nor thin then,
    /// within a factor 2). A thin solid that the edits left as it was stays (docs/research/ROUNDING_THIN_SOLIDS_2026-11.md:
    /// before, one contraction of 1e-10 anywhere in a sheet removed the sheet). Every removed component is listed
    /// (RemovedComponentInfos: triangles, area, volume, thickness, reason). A removed component that was at least 256 units
    /// in the last place and 1e-3 of the bound thick before the edits and went for one of the other reasons (or, edited, for a
    /// numerically zero volume after the edits) is a solid of
    /// the exact result that matters at the scale of the mesh (RemovedResolvable), and the repair is not clean; thinner
    /// removals leave it clean. Nothing is removed
    /// if the rule before #1216 would leave nothing of a mesh whose input is itself
    /// thin or tiny: KeepWhenEmptied, set by ExactMeshBoolean, #985. Open components are kept (they may close the rest of the
    /// mesh by position), so an isolated sliver that no edit can repair is left and counted in RemainingDegenerate.
    ///
    /// The degenerate test is the one of MeshRobustRepair.NotCleanReason (area below DegenerateArea times the
    /// squared diagonal, or exactly collinear corners); intersections are those of
    /// MeshRepairMetrics.SelfIntersections (exact, also between neighbours that overlap). With
    /// SharedPositionsTouch, vertices at the same position count as shared, so that sheets which touch at
    /// duplicated vertices (ExactMeshBoolean splits where solids touch) do not count as intersecting there; then
    /// no edit moves a vertex onto a position where other vertices are (which would make a new, uncounted
    /// contact), and a contraction keeps the contact points as they are (the kept vertex at its own position). Where the
    /// caller knows the exact point of each vertex (ExactMeshBoolean), vertices of different exact points that the
    /// rounding put at one position are not a contact of the solid but a defect: after the passes, the vertices of the
    /// other points are moved off the position, one at a time (towards its neighbours or along its normal, a few units in
    /// the last place first), checked like every edit, so that they then meet the other sheet nowhere; the point with the
    /// most vertices there stays, and a point with several vertices there is not moved apart, so a contact of one exact
    /// point is kept (InitialFalseContacts, RemainingFalseContacts; IsClean requires none left).
    /// What the passes leave (a degenerate triangle or an intersecting pair that no edit above repairs) is searched for a
    /// vertex position that does: one corner of the defect (of an intersecting pair: of its first triangle; corners kept
    /// by FixedVertexF last, no boundary vertex and no bowtie) is moved along one of the 26 directions with components
    /// -1, 0, 1 by its room over 2^j, j = 7 down to 0 (the smallest size first; the room: the bound minus the largest
    /// bound of the triangles and ghosts at the vertex), to the first position that is accepted like every edit: within the bound,
    /// no new intersection or degenerate triangle, one defect fewer. Then the passes run again, and the search, until it
    /// accepts nothing (PositionSearchMoves; docs/design/SAFE_ROUNDING.md section 9). Not with MaxPasses 0. Its
    /// candidates are evaluated within the effort limits like the edits of the passes, so on a result with many defects
    /// that no position repairs the search can be what reaches the limit (EvaluationLimitReached).
    /// The last resort, after everything else (the removal of tiny components included) and only for a degenerate triangle that is
    /// still left (JointSearch, JointMoves; docs/research/ROUNDING_DEGENERATE_LEFT_2026-11.md): two of its free corners move together,
    /// each by its room over 2^j (the same j, the smallest first) along one of the 26 directions, in the order of their positions. A
    /// triangle with an edge of 1e-10 cannot be lifted above the degenerate area by one corner within the bound, by two it can. The pair
    /// is one edit for improves (the triangles of both are removed and added again; no defect more, fewer in all, the orientation rule
    /// of every edit with the displacement of each triangle's own moved corners) and for the drift (the bound of the triangles and ghosts at both, at their new positions; each vertex moves by at most its
    /// room, so the bound holds). A result that has no degenerate triangle without it is the same with it, bit for bit. The stage has its
    /// own evaluation budget (JointStageEvaluationsPerDefect) and never sets EvaluationLimitReached; it skips a closed component that is
    /// inside out. Where the rounds of the free pairs make no move and a degenerate triangle is left, the extension of the stage (JointExtension,
    /// JointMovesWithFixedCorner; docs/design/SAFE_ROUNDING.md section 9.1.1) goes on: the pairs that include a corner that FixedVertexF marks
    /// (a preference; never one that FixedHard keeps), then the free pairs with two levels j that differ (by at most 3), each round with
    /// a budget of its own; a corner that FixedVertexF marks can be moved by it, within the bound like every other. The work of its searches
    /// that make no move is capped for the stage (JointExtensionWastedProposals, JointExtensionWastedProbes: about 32 triangles it cannot repair).
    ///
    /// Usage: construct with the mesh (modified in place), optionally set FixedVertexF to the vertices whose
    /// position should be kept where possible (eg input vertices), call Apply(). Apply() returns IsClean:
    /// RemainingDegenerate is counted again at the end, RemainingIntersections too if there were any (no
    /// edit adds one: each is checked exactly against all triangles near it), so a clean result is free of
    /// self-intersections and degenerate triangles (Milenkovic and Sacks get the same guarantee by separating
    /// the features before rounding; this works on the rounded mesh and has no guarantee that every case can
    /// be repaired).
    ///
    /// Bounded displacement (the reference rule, docs/design/SAFE_ROUNDING_D1_DRIFT.md): every triangle has three anchors,
    /// where its corners were when its bound was last certified, and a carried bound c; at the start the anchors are its
    /// corners and c = 0. Its bound is c plus the largest distance of a corner from its anchor. A triangle that a
    /// contraction collapses becomes a ghost with the same record, on the vertex or edge it collapsed onto (the ghosts of
    /// the vanishing vertex go to the kept one). Every edit has a bound on how far it moves the surface: the distance a
    /// vertex moves (moves, slides, contractions: the kept vertex's new position from both ends), for a flip the
    /// smallest of twice the distance between the flipped edge and the new one, a bound from the distances of the
    /// corners to the other side's triangles (each bounded by the distance to the nearest edge), and 0 for a convex
    /// quad in one plane (exact), for a
    /// zip twice the distance of the apexes to the edge, for a vertex removal the distance of the vertex to the new
    /// triangle (with the vertex moved to its nearest point there, its three triangles tile the new one), for a strip zip twice the largest distance of the strip's
    /// vertices to the line through its ends (with them moved onto it, in their order along it, the old and the new
    /// triangles cover the same set). A move or a contraction changes no anchor: its drift is the largest bound, at the
    /// new positions, of the triangles and ghosts at the moved and the vanishing vertex. Any other edit has the drift
    /// N = the largest bound of the triangles it removes and of the ghosts it loses (on a vertex or edge that is gone
    /// after it), plus its own bound; its added triangles get their corners as anchors and c = N. An edit whose drift
    /// would exceed maxLength (MaxDisplacement times the diagonal, or the ulp or the absolute term, see UlpFactor) is not
    /// applied. By induction over the edits, every point of the anchors' triangle of a triangle lies within its c of the
    /// surface at the start, and every point of that surface within c of the anchors' triangle of some triangle or ghost;
    /// a point of a triangle (or of a ghost's vertex or edge) is within the largest distance of a corner from its anchor
    /// of the point with the same barycentric coordinates there. Each edit other than a move or a contraction moves every
    /// point of the triangles it removes to within its bound of the triangles it adds, and back. Edits stay within one
    /// connected component. So the Hausdorff distance between the
    /// repaired surface and the surface at the start (the rounded mesh), both without the components removed as tiny
    /// or thin, is at most MaxDrift &lt;= maxLength, up to the rounding of the distance computations: an absolute
    /// error of a few units in the last place of the largest coordinate per edit, negligible against maxLength unless
    /// the mesh lies far from the origin compared to its size. The volume of a closed solid changes in a move or a
    /// contraction by at most the edit's bound times the area of the triangles it removes (the change is a third of
    /// the move times the area vector of the link); flips and zips change it by the volume between the old and the
    /// new triangles (a tetrahedron for a flip), measured at most a third of the same product (strip zips at most 0.18 of it, over 9039 strip
    /// zips of poked-sphere clusters with w >= 1e-13, at most 0.07 with the offsets in the surface). Removed components
    /// add their volume (thin ones: below maxLength times half their area; tiny ones: area below 1e4 times the
    /// degenerate area).
    /// Cost: one global exact self-intersection check (two or more if there are intersections), plus local
    /// work per defect.
    /// Supported input range (docs/QA.md 2.5a): the largest coordinate magnitude of the triangles is in [2^-200, 2^200] (about 6e-61 to
    /// 2e60) and no coordinate is subnormal. A single coordinate far smaller than the largest (a result coordinate that cancels toward 0) is in range.
    /// Components far apart in size are not a range matter (remove_tiny_components, ScaleDisparity). ExactMeshBoolean judges its result, not its inputs.
    /// Outside, Apply() returns false with OutsideRange and the mesh is not touched.
    /// Implemented from the paper, no code taken over (docs/SOURCES.md).
    /// </summary>
    public class MeshRoundingRepair
    {
        /// <summary> the mesh, repaired in place </summary>
        public DMesh3 Mesh;
        /// <summary>
        /// a triangle is degenerate below this area, relative to the squared diagonal of the box of all triangles, as
        /// MeshRobustRepair.NotCleanReason, unless the components lie far apart (that diagonal above 100 times the largest
        /// connected component's): then relative to the largest component's diagonal (a part far from the rest would
        /// make every triangle of the rest degenerate), and NotCleanReason may still call the result degenerate
        /// </summary>
        public double DegenerateArea = 1e-12;
        /// <summary>
        /// longest edge contracted and farthest vertex move, relative to the diagonal of the largest connected component
        /// (see DegenerateArea); also the bound on how far the surface moves in all edits together (see the class comment,
        /// MaxDrift)
        /// </summary>
        public double MaxDisplacement = 1e-5;
        /// <summary> vertices at the same position count as shared vertices (touching sheets, see class comment) </summary>
        public bool SharedPositionsTouch = false;
        /// <summary> vertices whose position is kept where possible (tried last as the moved vertex; a strip zip removes the inner vertices of its strip, fixed or not); null = none </summary>
        public Func<int, bool> FixedVertexF = null;
        /// <summary>
        /// FixedVertexF as a hard constraint (the exact imprint, docs/design/EXACT_IMPRINT.md 4.2): a fixed vertex is never moved
        /// and never removed (in no edit: a contraction keeps it at its position, a strip zip, a vertex removal and the separation
        /// of false contacts leave it alone), also where the coordinates are coarse. Tiny components are not removed: set
        /// RemoveTinyComponents to false with it (Apply does not remove any while FixedVertexF would lose a vertex). Without it
        /// FixedVertexF is a preference. More defects can remain than without it (counted as usual).
        /// </summary>
        public bool FixedHard = false;
        /// <summary>
        /// edges that no edit removes or changes (undirected vertex pairs, key LockedKey): a flip, a zip and a strip zip leave their
        /// triangles alone, a vertex removal does not remove a vertex at one. A contraction of a locked edge is made only with
        /// AllowLockedContraction, and a contraction of another edge moves the lock of an edge at the vanishing vertex to the kept
        /// one. Changed by Apply. null: none.
        /// </summary>
        public HashSet<long> LockedEdges = null;
        /// <summary> edges that are locked by a rule, asked for every edit (eg the edges of the input between fixed vertices); null: none </summary>
        public Func<int, int, bool> LockedEdgeF = null;
        /// <summary> a locked edge may be contracted if the edit is within the bound (counted in LockedContractions) </summary>
        public bool AllowLockedContraction = false;
        /// <summary> edges of LockedEdges contracted by Apply </summary>
        public int LockedContractions;
        /// <summary> edges locked by LockedEdgeF or RuleLockedEdges (not LockedEdges) that were contracted by Apply </summary>
        public int RuleLockedContractions;
        /// <summary> the key of the undirected edge (a, b) in LockedEdges </summary>
        public static long LockedKey(int a, int b) { return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a; }
        /// <summary>
        /// edges locked by a rule, kept as a set (the exact imprint: the parts of the target's split edges, docs/design/IMPRINT_SLIVER_CLEANUP.md).
        /// Locked as by LockedEdgeF while the passes and the position search run; a contraction at a vertex with such a lock
        /// to a vertex without one is refused, as for LockedEdgeF. If RuleLocksFollow and they leave a defect, the passes and the
        /// search run once more (before RemoveTinyComponents: with FixedHard, which keeps it off, only where the result is not clean without
        /// the stage) with these locks following a contraction, as LockedEdges do (the lock of an edge at the vanishing vertex moves
        /// to the kept one; a contracted one is gone, counted in RuleLockedContractions). Changed by Apply in that stage only. null: none.
        /// </summary>
        internal HashSet<long> RuleLockedEdges = null;
        /// <summary> see RuleLockedEdges: the final stage where its locks follow the contractions; it runs where the passes and the search leave a defect </summary>
        internal bool RuleLocksFollow = false;
        /// <summary> the final stage of RuleLocksFollow ran (the passes and the search left a defect) </summary>
        internal bool FollowStageRan;
        /// <summary>
        /// in the final stage of RuleLocksFollow only: a contraction that keeps the counts (no more degenerate triangles, no more
        /// intersecting pairs than before, and no fewer) is accepted as well. Some slivers can be removed only by two contractions,
        /// of which the first changes no count (#1489: a valence-3 vertex inside a needle that blocks, by the link condition, the
        /// contraction of its neighbour into the target vertex; alone, each is refused as "no gain"). Termination: a contraction removes
        /// a vertex and an edit that is not a contraction improves the counts, so (defects, vertices) falls lexicographically with every
        /// edit and the stage ends. Every other rule of the edit (drift bound, no triangle turned over, no new degenerate triangle or
        /// intersection, locks, link condition) is unchanged. Where the stage does not run, the result is bit for bit the same.
        /// Differs from the plateau variant of SNAP_ROUNDING_3D.md section 10 (no-go, owner 2026-11-15): contractions, not random position
        /// steps; no rollback, since a neutral contraction is kept and never leaves the mesh worse by the counts; deterministic
        /// </summary>
        internal bool AcceptNeutralContractionsInStage = false;
        /// <summary> the contractions of the stage that were accepted only because they keep the counts (AcceptNeutralContractionsInStage) </summary>
        internal int NeutralContractions;
        bool lastAcceptWasNeutral;
        /// <summary>
        /// in that stage, the contractions that moved a lock of RuleLockedEdges to a kept vertex off its edge (the contracted edge is not
        /// one of the set: the chain of parts now passes through that vertex), by whether the kept vertex is fixed (a target vertex);
        /// counted per contraction (an edge rerouted twice counts twice)
        /// </summary>
        internal int RuleLocksReroutedThroughFixed, RuleLocksReroutedThroughOther;
        // (during the final stage of RuleLocksFollow)
        bool followRuleLocks;
        bool locked(int a, int b)
        {
            return (LockedEdges != null && LockedEdges.Contains(LockedKey(a, b))) || rule_locked(a, b);
        }
        bool rule_locked(int a, int b)
        {
            return (LockedEdgeF != null && LockedEdgeF(a, b)) || (RuleLockedEdges != null && RuleLockedEdges.Contains(LockedKey(a, b)));
        }
        bool has_locks { get { return (LockedEdges != null && LockedEdges.Count > 0) || LockedEdgeF != null || (RuleLockedEdges != null && RuleLockedEdges.Count > 0); } }
        bool hard_fixed(int v) { return FixedHard && FixedVertexF != null && FixedVertexF(v); }
        // a triangle with a locked edge
        bool triangle_locked(int t)
        {
            if (has_locks == false) return false;
            Index3i tv = Mesh.GetTriangle(t);
            return locked(tv.a, tv.b) || locked(tv.b, tv.c) || locked(tv.c, tv.a);
        }
        /// <summary>
        /// whether FixedVertexF applies also where the coordinates are coarse (see UlpFactor). True by default. There the
        /// fixed vertices carry rounding errors of the size of the bound themselves, and keeping them can make the edits
        /// on the others cascade beyond it; ExactMeshBoolean, whose fixed vertices are the rounded input vertices, sets
        /// it to false
        /// </summary>
        public bool FixedWhereCoarse = true;
        /// <summary> passes over the defects (0: no pass and no position search; the defects are counted, and what does not depend on the passes still runs: the contact steps and the removal of tiny components) </summary>
        public int MaxPasses = 4;
        /// <summary>
        /// bounds the time on meshes with many defects that cannot be repaired: proposed edits evaluated at most, per
        /// defect found at the start (plus 10000), and exact triangle pair tests in the evaluations at most
        /// (EvaluationLimitReached tells; the result is valid, the defects left are counted). The candidates of the
        /// position search count like the edits of the passes
        /// </summary>
        public int MaxEvaluationsPerDefect = 50;
        /// <summary>
        /// the final stage of RuleLocksFollow only: the evaluations per defect that the whole run may use once the stage starts, if larger than
        /// MaxEvaluationsPerDefect (the limit is then 10000 plus this value per initial defect; 0: no change). The position search of the stage
        /// proposes 26 x 8 moves per corner, which used up the limit on clusters of 23 slivers (#1489). Raised when the stage starts, so a run
        /// that does not reach the stage, or whose limit is reached before it, is as before; only a result that is not clean without the stage can differ
        /// </summary>
        internal int StageMaxEvaluationsPerDefect = 0;
        /// <summary>
        /// effort budget for hopeless inputs: no edit is evaluated once the exact triangle pair tests of the evaluations
        /// exceed it, grown with the initial defects by up to PairTestsMaxGrowth times (PairTestsDefectScale) (the last evaluation may pass it by its own tests; 0 stops once one pair test was made; see
        /// MaxEvaluationsPerDefect). Measured (November 2026, after #327): 5M instead of 20M lost and gained no clean result
        /// (generated families 1340 of 1512 clean, Thingi10K self-unions 336 of 799, six rotated Thingi10K booleans 0 of
        /// 18 at 5M to 80M) and cut the time of the cases that reach it (rounding of the rotated cases 193 to 96 s).
        /// ExactMeshBoolean.RoundingMaxPairTests and MeshRobustRepair.RoundingMaxPairTests pass it through
        /// </summary>
        public long MaxPairTests = 5000000;
        /// <summary>
        /// the budget grows with the work (RC4a, owner 2026-11-17): the effective budget is MaxPairTests times
        /// min(max(1, D / PairTestsDefectScale), PairTestsMaxGrowth), D the initial defects (intersecting pairs, degenerate
        /// triangles, contacts the rounding made). With the defaults: min(max(5M, 100 D), 20M). A repair that finished within
        /// MaxPairTests is unchanged, bit for bit (the budget is only compared with the count). Measured on the abc-chained
        /// cases that reached 5M: unions and intersections of a model with its 1-ulp copy needed 64 to 83 pair tests per
        /// defect and at most 12.7M to finish clean (docs/research/BOOLEAN_TRIAGE_2026-11.md, RC4a). The ceiling bounds the time
        /// where more pair tests buy nothing: unlimited, a difference that ends empty and clean at any budget took 112M pair
        /// tests and 60 s. 0 or less: no growth
        /// </summary>
        public double PairTestsDefectScale = 50000;
        /// <summary> the most the budget grows with the defects, as a factor of MaxPairTests (PairTestsDefectScale); 4: 20M </summary>
        public double PairTestsMaxGrowth = 4;
        // the effective budget of the last Apply
        long pairBudget;
        internal long PairBudget { get { return pairBudget; } }
        /// <summary> the repair stopped at MaxEvaluationsPerDefect or MaxPairTests: from there on no edit is proposed (see SmallestRejectedDrift) </summary>
        public bool EvaluationLimitReached;
        /// <summary>
        /// remove closed components that are tiny or thin and keep a degenerate triangle or were edited, where their coordinates do not
        /// resolve them, a defect is left in them or the edits changed their volume by more than a factor 2 (see class comment)
        /// </summary>
        public bool RemoveTinyComponents = true;

        /// <summary> intersecting triangle pairs and degenerate triangles before the repair </summary>
        public int InitialIntersections, InitialDegenerate;
        /// <summary> intersecting triangle pairs and degenerate triangles after the repair (exact, see class comment) </summary>
        public int RemainingIntersections, RemainingDegenerate;
        /// <summary> edits applied (see class comment) </summary>
        public int Collapses, Flips, Moves, Zips;
        /// <summary> of the Zips: strips of degenerate triangles zipped at once (see class comment) </summary>
        public int StripZips;
        /// <summary>
        /// of the Moves: those of the position search after the passes (see class comment): a corner of a defect that is
        /// left, moved to one of a fixed set of positions within the drift that is left at it
        /// </summary>
        public int PositionSearchMoves;
        /// <summary> the joint moves of two vertices (search_pairs, the last resort for a degenerate triangle that no other edit removes); also counted in Moves, not in PositionSearchMoves </summary>
        public int JointMoves;
        /// <summary>
        /// of the JointMoves: those that moved a corner that the repair holds fixed (FixedVertexF, where it applies: not in a coarse component with
        /// FixedWhereCoarse false; a preference, FixedHard false; never a hard-fixed one), after the free corners found no pair (the extension of the joint stage, see class comment). Reset by every Apply
        /// </summary>
        public int JointMovesWithFixedCorner;
        // for tests: the moves the position search proposed in the last Apply
        internal long PositionSearchProposals;
        // for tests: the joint moves proposed (to improves) in the last Apply
        internal long JointSearchProposals;
        // for tests: the cheap probes (pair_removes_bad) of the joint stage in the last Apply
        internal long JointProbes;
        // for tests: the passes are left out, so that the position search is the only repair
        internal bool SearchWithoutPasses;
        // for tests: the rounds of search and passes at most (to show what the later rounds repair)
        internal int MaxSearchRounds = int.MaxValue;
        /// <summary>
        /// the tolerance in units in the last place of the largest coordinate: the bound maxLength is the largest of
        /// MaxDisplacement times the diagonal (of the largest component), UlpFactor times ulp(largest absolute coordinate
        /// of the vertex's own connected component: a part far from the origin gets its coarser bound without the others)
        /// and AbsoluteTolerance.
        /// Far from the origin compared to its size (eg UTM coordinates), a mesh's rounding errors exceed the relative
        /// bound; there the ulp term lets the edits remove what the rounding broke (owner decision of 2026-11-02, 256:
        /// 0.24 micrometres at 5.7e6). It changes nothing unless the largest coordinate exceeds about 1.75e8 times the
        /// diagonal (docs/design/SAFE_ROUNDING.md section 5). 0 turns it off.
        /// </summary>
        public double UlpFactor = 256;
        /// <summary>
        /// an absolute tolerance the caller sets (eg 1e-6 for metres in GIS), see UlpFactor; 0 = none. Like the other
        /// terms it also bounds the edges contracted and the thickness of the closed components removed as thin. Unlike
        /// the ulp term it does not switch on what applies where the coordinates are coarse (vertex removals, fixed
        /// vertices not kept)
        /// </summary>
        public double AbsoluteTolerance = 0;
        /// <summary>
        /// of the edits: vertices of valence 3 removed where the rounding put them onto the position of another
        /// vertex (only with SharedPositionsTouch, and only where the ulp term of the bound is active, see UlpFactor)
        /// </summary>
        public int VertexRemovals;
        /// <summary>
        /// the bound on the drift, the largest of the three terms (see UlpFactor), per connected component from its own
        /// bounds; this is the largest over the components
        /// </summary>
        public double MaxLength { get { return maxLength; } }
        /// <summary>
        /// the smallest drift that a proposed edit rejected by the bound would have needed (infinity if none was
        /// rejected): how large the bound would have to be for that edit (StrictRounding of ExactMeshBoolean reports it).
        /// Edits that are not proposed (contractions of edges longer than the bound, longer moves) are not counted, nor are
        /// the candidates of the position search (they are within the bound by their size, up to rounding). Where
        /// the repair stopped at its effort limit (EvaluationLimitReached), no edit is proposed after the limit: the
        /// value is then the smallest over the edits proposed before it, at least the smallest a rejected edit of a
        /// repair without the limit would have needed (before, the passes went on proposing past the limit only to
        /// find that value, most of the time of such a repair; the mesh is the same)
        /// </summary>
        public double SmallestRejectedDrift;
        /// <summary>
        /// a location of a defect left after the repair, in the coordinates of the mesh the repair was given, by the first that applies:
        /// the centroid of a degenerate triangle, else of an intersecting one; the first vertex of a contact made by the rounding; the
        /// centre of the box of the first component kept for ScaleDisparity; the centre of the box of the first removed component that
        /// counts in RemovedResolvable (RemovedComponentInfo.Bounds, when it was removed; #1805). Vector3d.Zero where no defect is
        /// located (a defect may also lie at the origin)
        /// </summary>
        public Vector3d RemainingDefectAt;
        /// <summary> true where RemainingDefectAt holds a location (it is Vector3d.Zero otherwise) </summary>
        internal bool RemainingDefectLocated;
        /// <summary>
        /// the two parts of the text of a strict rounding that is not clean (ExactMeshBoolean, RoundingNotClean) that depend on what blocked it
        /// (#1805). head: where nothing but removed components that their coordinates resolve (RemovedResolvable) blocks the rounding, it names
        /// the first of them (reason, triangles, thickness, the centre of its box), else empty. at: ", eg at x y z" where RemainingDefectAt is
        /// located (RemainingDefectLocated), else empty (no location is claimed)
        /// </summary>
        internal void DescribeBlocker(out string head, out string at)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            head = "";
            at = RemainingDefectLocated ? string.Format(inv, ", eg at {0:R} {1:R} {2:R}", new object[] { RemainingDefectAt.x, RemainingDefectAt.y, RemainingDefectAt.z }) : "";
            if (RemovedResolvable == 0 || RemainingIntersections != 0 || RemainingDegenerate != 0 || RemainingFalseContacts != 0
                || ScaleDisparity != 0 || ScaleNotFinite || OutsideRange)
                return;
            foreach (RemovedComponentInfo info in RemovedComponentInfos) {
                if (info.Resolvable == false)
                    continue;
                Vector3d c = info.Bounds.Center;
                string what = string.Format(inv, "({0}, {1} triangles, thickness {2:G3}) at {3:R} {4:R} {5:R}", new object[] { info.Reason, info.Triangles, info.Thickness, c.x, c.y, c.z });
                head = RemovedResolvable == 1
                    ? string.Format(inv, "1 resolvable component removed {0}: ", new object[] { what })
                    : string.Format(inv, "{0} resolvable components removed, the first {1}: ", new object[] { RemovedResolvable, what });
                return;
            }
        }
        // the centre of the box of the first component kept for ScaleDisparity in this Apply (#1805)
        bool scaleDisparityLocated;
        Vector3d scaleDisparityAt;
        /// <summary> the most triangles of a strip that is zipped at once </summary>
        public int MaxStripTriangles = 64;
        // strips proposed at most per degenerate triangle (see try_strip)
        const int MaxStripProposals = 32;
        /// <summary> components, and their triangles, removed as tiny or thin (RemoveTinyComponents) </summary>
        public int RemovedComponents, RemovedTriangles;
        /// <summary> why a closed component was removed (RemovedComponentInfo.Reason; see the class comment and remove_tiny_components) </summary>
        public enum RemovalReasons
        {
            /// <summary> edited by the repair, and thinner than ResolutionUlps units in the last place of its largest coordinate before the edits: its coordinates do not resolve it </summary>
            BelowResolution,
            /// <summary> of numerically zero volume (thinner than one unit in the last place, #1067): not edited, or edited and of zero volume after the edits </summary>
            ZeroVolume,
            /// <summary> not edited, tiny, inside out and enclosed by nothing (a residue, #1067) </summary>
            InsideOutResidue,
            /// <summary> edited, tiny or thin by the bound, and a degenerate triangle, an intersection or a contact made by the rounding is left in it </summary>
            StillDefective,
            /// <summary> edited, tiny or thin by the bound, and the edits changed its volume by more than a factor 2 (or its sign) </summary>
            VolumeChanged,
            /// <summary> edited, tiny or thin by the bound, and not measured before the edits (it was neither then): removed as before #1216 </summary>
            NotMeasured
        }
        /// <summary> one closed component that the repair removed (RemovedComponentInfos) </summary>
        public sealed class RemovedComponentInfo
        {
            /// <summary> its triangles when it was removed </summary>
            public int Triangles;
            /// <summary>
            /// area and volume (signed) before the edits where it was measured then (every Reason but ZeroVolume, InsideOutResidue and
            /// NotMeasured: there as removed); in the coordinates of the mesh the repair was given
            /// </summary>
            public double Area, Volume;
            /// <summary> 2 |Volume| / Area (the thickness of a slab), and the same in units in the last place of its largest coordinate </summary>
            public double Thickness, ThicknessUlps;
            /// <summary> its box when it was removed </summary>
            public AxisAlignedBox3d Bounds;
            /// <summary> why it was removed </summary>
            public RemovalReasons Reason;
            /// <summary>
            /// counted in RemovedResolvable: removed as StillDefective, VolumeChanged or (edited) ZeroVolume and, before the edits, at
            /// least 256 units in the last place of its largest coordinate and at least 1e-3 of the bound thick, or removed as NotMeasured.
            /// Never: BelowResolution, InsideOutResidue and the ZeroVolume of a component no edit touched
            /// </summary>
            public bool Resolvable;
        }
        /// <summary> the removed components (RemovedComponents of them), in the order of their removal </summary>
        public List<RemovedComponentInfo> RemovedComponentInfos = new List<RemovedComponentInfo>();
        /// <summary>
        /// of the removed components: those removed as StillDefective or VolumeChanged (or, edited, as ZeroVolume) that were, before the edits, at least 256 units in
        /// the last place of their largest coordinate thick (the multiple of the bound's ulp term, UlpFactor's default) and at least 1e-3
        /// of the bound (MaxLength of the component: 1e-8 of the diagonal by default), and those removed as NotMeasured: solids of the
        /// exact result that matter at the scale of the mesh (#1216). With any, the repair is not clean (IsClean; owner 2026-11-22). A
        /// thinner one is listed and leaves the repair clean: the slivers between copies a few ulps apart (4 to some tens of ulps where
        /// they lie near a coordinate plane), and the residues between a result that an earlier rounding repaired and the surface it came
        /// from, which are as thick as that repair's drift (a chain of booleans)
        /// </summary>
        public int RemovedResolvable;
        /// <summary> an edited component thinner than this many units in the last place of its largest coordinate is not resolved by its coordinates and goes (owner 2026-11-22, #1216) </summary>
        internal const double ResolutionUlps = 4;
        /// <summary>
        /// a removed component makes the repair not clean if it is at least this many units in the last place of its largest coordinate
        /// thick and at least ReportBoundFraction of the bound (owner 2026-11-22, #1216)
        /// </summary>
        internal const double ReportUlps = 256;
        /// <summary>
        /// the second condition of ReportUlps: at least this fraction of the bound maxLength of the component (1e-8 of the diagonal with the
        /// default MaxDisplacement). The residue between a result that an earlier rounding repaired and the surface it came from is as
        /// thick as that repair's drift, whatever its ulps: in a chain of booleans such residues are the normal case, not a lost solid
        /// </summary>
        internal const double ReportBoundFraction = 1e-3;
        /// <summary>
        /// the largest drift of an applied edit, absolute: a bound on the Hausdorff distance between the repaired surface
        /// and the surface at the start, without the removed components (see the class comment; up to an absolute
        /// rounding error of a few ulps of the largest coordinate per edit); at most MaxDisplacement times the diagonal
        /// </summary>
        public double MaxDrift;
        /// <summary>
        /// the signed volume of the mesh when Apply() started (the rounded mesh, before any edit) and when it returned (after the edits and
        /// without the components removed as tiny or thin, whose volumes are in RemovedComponentInfos). For a closed, outward oriented mesh
        /// the volume it encloses; for an open mesh the same sum over its triangles, which is not a volume. Both are computed in doubles
        /// about the centre of the box of the mesh's triangles at the start, so the difference is not lost far from the origin. Equal, bit
        /// for bit, when the repair changed nothing. Not a number or infinite, both, where a coordinate of a triangle is not finite, and
        /// also with finite coordinates outside the supported range (OutsideRange: Apply returns early, the volumes are computed all the
        /// same), where the products of the sum overflow (coordinates towards 1e308). The repair bounds the distance the surface moves (MaxDrift), not the volume: on a thin solid a
        /// small move of a vertex whose triangles cover a large face can change the volume by a share that matters
        /// (docs/research/ROUNDING_THIN_VOLUME_2026-11.md)
        /// </summary>
        public double VolumeBefore, VolumeAfter;
        /// <summary>
        /// with SharedPositionsTouch and the exact points of the vertices known (ExactMeshBoolean): positions where the
        /// rounding put vertices of different exact points, before and after the repair. Unlike vertices of one exact
        /// point (where solids touch), these are contacts the exact solid does not have; the repair separates them by
        /// tiny moves of a vertex, checked exactly like every edit. 0 when the exact points are not known
        /// </summary>
        public int InitialFalseContacts, RemainingFalseContacts;

        // the id of the exact point of a vertex (vertices of one exact point have the same id), -1 if not known;
        // ExactMeshBoolean sets it (see InitialFalseContacts)
        internal Func<int, int> PointIdF = null;
        /// <summary>
        /// closed components that would have been removed as thin (thinner than the bound, which is relative to the largest
        /// component's diagonal) but hold real volume for their area (|V| at least 1e-3 times area^1.5): kept, and the
        /// result is not clean. Components removed as tiny (area below 1e4 DegenerateArea times the square of that
        /// diagonal) are not counted: they go, as SAFE_ROUNDING.md section 1 decides, also where a long thin component
        /// sets the diagonal (eg a rod of length 1e8 makes a unit part tiny). Also counted: the components kept because their
        /// removal would have emptied a mesh whose input is itself thin or tiny (KeepWhenEmptied, #985)
        /// </summary>
        public int ScaleDisparity;
        /// <summary>
        /// set by ExactMeshBoolean where an exact input is itself thin or tiny by the tests of the component removal
        /// (IsThinOrTiny): if the removal would leave nothing of a non-empty mesh, nothing is removed (#985, owner 2026-11-17)
        /// </summary>
        internal bool KeepWhenEmptied;
        /// <summary> the components kept by KeepWhenEmptied (also counted in ScaleDisparity) </summary>
        internal int KeptWhenEmptied;

        /// <summary>
        /// whether the mesh would be removed as tiny or thin by remove_tiny_components, judged as that judges it: by its
        /// largest connected component (the largest diagonal of a component's triangle box, which sets the scale) against
        /// that diagonal and maxDisplacement of it: area below 1e4 degenerateArea diagonal^2, or closed with 2 |V| below
        /// maxDisplacement diagonal area and |V| below 1e-3 area^1.5 (a flattened or needle-like solid). Without the ulp and
        /// absolute terms of the removal's bound: where they would widen it, this says false, which keeps the removal as it was
        /// </summary>
        internal static bool IsThinOrTiny(DMesh3 mesh, double maxDisplacement, double degenerateArea)
        {
            if (mesh == null || mesh.TriangleCount == 0)
                return false;
            double bestDiag = -1, bestArea = 0, bestVolume = 0;
            bool bestClosed = false;
            foreach (List<int> comp in connected_components(mesh)) {
                AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
                double area = 0, volume = 0;
                bool closed = true;
                // (the volume relative to a point of the component, against cancellation far from the origin)
                Vector3d o = mesh.GetVertex(mesh.GetTriangle(comp[0]).a);
                foreach (int t in comp) {
                    Index3i tv = mesh.GetTriangle(t);
                    Vector3d a = mesh.GetVertex(tv.a), b = mesh.GetVertex(tv.b), c = mesh.GetVertex(tv.c);
                    box.Contain(a); box.Contain(b); box.Contain(c);
                    area += 0.5 * (b - a).Cross(c - a).Length;
                    volume += (a - o).Dot((b - o).Cross(c - o)) / 6;
                    Index3i te = mesh.GetTriEdges(t);
                    closed &= mesh.IsBoundaryEdge(te.a) == false && mesh.IsBoundaryEdge(te.b) == false && mesh.IsBoundaryEdge(te.c) == false;
                }
                double diag = box.DiagonalLength;
                if (diag > bestDiag) {
                    bestDiag = diag; bestArea = area; bestVolume = volume; bestClosed = closed;
                }
            }
            if (!(bestDiag > 0) || double.IsInfinity(bestDiag) || double.IsNaN(bestArea))
                return false;
            if (bestArea < 1e4 * degenerateArea * bestDiag * bestDiag)
                return true;
            return bestClosed && 2 * Math.Abs(bestVolume) < maxDisplacement * bestDiag * bestArea
                && Math.Abs(bestVolume) < 1e-3 * bestArea * Math.Sqrt(bestArea);
        }
        /// <summary>
        /// a component's diagonal is not finite (coordinates that are not finite, or finite ones whose extent overflows,
        /// beyond about 1e154): the tolerances are NaN, every edit is rejected, nothing is removed, degenerate triangles are
        /// found only by the exact test, and the repair is not clean
        /// </summary>
        public bool ScaleNotFinite;
        /// <summary>
        /// a coordinate of a triangle is outside the supported range (class comment): nonzero with a magnitude outside
        /// [2^-200, 2^200], subnormal numbers included. Apply() returns false at once and leaves the mesh as it is; the repair is
        /// not clean (before, the rounding removed whole meshes below 2^-280 as tiny and reported them clean)
        /// </summary>
        public bool OutsideRange;
        /// <summary>
        /// no self-intersections, no degenerate triangles and no contacts made by the rounding remain, no component was
        /// kept for ScaleDisparity, the scale is finite (ScaleNotFinite), the coordinates are in the supported range (OutsideRange)
        /// and no component was removed that its coordinates resolve (RemovedResolvable, #1216)
        /// </summary>
        public bool IsClean { get { return RemainingIntersections == 0 && RemainingDegenerate == 0 && RemainingFalseContacts == 0 && ScaleDisparity == 0 && ScaleNotFinite == false && OutsideRange == false && RemovedResolvable == 0; } }

        public MeshRoundingRepair(DMesh3 mesh)
        {
            Mesh = mesh;
        }

        // the scale of the tolerances: the largest connected component's diagonal (vertices joined by triangles), and
        // the ulp term per component: a component far from the rest does not make the others' triangles degenerate or
        // their bound coarse. Per vertex its component; per component the degenerate area, the drift bound and whether
        // the ulp term of the bound is active (see UlpFactor). maxLength is the largest bound, for MaxLength
        int[] componentOf;
        double[] areaEpsC, sizeAreaC, maxLengthC;
        bool[] coarseC;
        double maxLength;
        bool anyCoarse;
        double areaEps_of(int v) { return areaEpsC[componentOf[v]]; }
        // DegenerateArea times the largest component's diagonal squared: the scale of the guards that are not the
        // degenerate test (tiny components, triangles that may turn over in an edit), which a box of components side by
        // side must not make coarser
        double sizeArea_of(int v) { return sizeAreaC[componentOf[v]]; }
        double maxLength_of(int v) { return maxLengthC[componentOf[v]]; }
        bool coarse_at(int v) { return coarseC[componentOf[v]]; }
        // the drift (see the class comment; docs/design/SAFE_ROUNDING_D1_DRIFT.md section 3). Per triangle id: its reference
        // corners (anchors, three per id in the order of its corners: where its corners were when its bound was last
        // certified) and its carried bound; the bound of a triangle is the carried bound plus the largest distance of a
        // corner to its anchor
        Vector3d[] refAnchor;
        double[] refCarry;
        // a triangle that a contraction collapsed: its anchors and carried bound, and per corner the vertex it collapsed
        // onto (two or three of them the same); its points lie on that vertex or edge of the mesh. Listed at each of
        // these vertices; lost: a later edit removed that vertex or edge and took the ghost's bound over
        sealed class Ghost
        {
            public Index3i at;
            public Vector3d a0, a1, a2;
            public double carry;
            public bool lost;
        }
        Dictionary<int, List<Ghost>> ghostsAt;
        // for the proposed edit: the bound it was accepted with, whether it is a displacement edit (a move or a
        // contraction: the same triangles with a corner moved or renamed) and then its kept and vanishing vertex, the
        // ghosts it makes and the ghosts it loses
        double editDrift;
        bool editMoves, editKeptMoved;
        int editKept, editGone;
        // the second moved vertex of a joint move, or -1
        int editKept2 = -1;
        readonly List<Ghost> editGhosts = new List<Ghost>();
        readonly List<Ghost> editLost = new List<Ghost>();
        // the ids of the triangles the applied edit added, in the order of added (set by the edit before commit_drift)
        readonly List<int> addedIds = new List<int>();
        // (reused by proposed_drift) the removed triangles, the corners of the removed triangles, the removed triangles
        // an added one keeps the reference of
        readonly HashSet<int> editRemovedSet = new HashSet<int>();
        readonly HashSet<int> editCorners = new HashSet<int>();
        readonly List<bool> editKeptRef = new List<bool>();
        // for tests: the ghosts made and lost in the last Apply
        internal int GhostsMade, GhostsLost;
        // for tests: edits that Apply makes in this order instead of the repair, each checked by the drift bound only
        // (not by the defects), then it returns; ScriptAccepted says which were applied. Kind: Collapse (A into B, B
        // kept at P), Move (A to P), MovePair (A to P and B to Q), Flip (the edge A-B), RemoveVertex (A, of valence 3)
        internal enum ScriptKind { Collapse, Move, Flip, RemoveVertex, MovePair }
        internal struct ScriptEdit
        {
            public ScriptKind Kind;
            public int A, B;
            public Vector3d P, Q;
        }
        internal List<ScriptEdit> Script;
        internal readonly List<bool> ScriptAccepted = new List<bool>();
        // components whose box (all triangles) has a diagonal above this many times the largest component's are far
        // apart: the degenerate area is then relative to the largest component, not to the box (component_scales)
        const double FarApart = 100;
        // triangles above this many times the degenerate area must not turn over in an edit
        const double OrientedArea = 100;
        // vertices per position (SharedPositionsTouch)
        Dictionary<Vector3d, List<int>> atPosition;
        // per vertex: the smallest id at its position (in atPosition; kept with it by position_add, position_remove)
        int[] canonId;
        // spatial index over the triangles at the last build; triangles changed since are in dirty, with an index
        // of their own (dirtyTree, rebuilt after 256 more changes, see pending)
        TriangleBoxTree tree, dirtyTree;
        List<int> treeTids, dirtyTids;
        // the triangles changed since dirtyTree was built (searched linearly; their boxes in dirtyTree are stale): the
        // tree of the changed triangles is rebuilt when more than 256 of them are pending, not after every edit (the
        // changed triangles stay below max(1024, n / 16) until the main tree is rebuilt, so the rebuilds of the small
        // tree cost about n^2 / 2^17 box operations per main rebuild of n log n)
        readonly List<int> pending = new List<int>();
        readonly HashSet<int> pendingSet = new HashSet<int>();
        // the boxes of the pending triangles (6 doubles each, in the order of pending; nothing meaningful for an entry
        // that is no triangle), kept from query to query: near compared 100 and more of them per query, each computed
        // from the mesh again, although the mesh changes only once per accepted edit and a query is asked 8 to 36 times
        // per edit (docs/research/ROUNDING_COST_2026-11.md section 6). They are those of the mesh as long as version is
        // the one of their computation: every change of a triangle's corners or positions, and every entry added to
        // pending, comes with a mark_dirty before the next query (set_vertex's callers, the flip, every appended
        // triangle), which raises version. A triangle that is only removed raises nothing: the query asks IsTriangle
        // itself, as before. Where near clears pending (the rebuild of dirtyTree) version stays, and the boxes are not
        // read while pending is empty. version never goes back, also not from one Apply to the next
        double[] pendingBox = new double[0];
        long pendingBoxVersion = -1;
        // for tests: the computations of pendingBox and the queries that read it in the last Apply
        internal long PendingBoxRefreshes, PendingBoxQueries;
        // for tests: near on this thread computes the boxes of the pending triangles from the mesh in every query (the
        // reference of pendingBox: the results must be the same)
        [ThreadStatic] internal static bool PendingBoxesFromMeshOnThisThread;
        bool pendingFromMesh;
        // the box tree's hits of a query in near (reused)
        readonly List<int> hits = new List<int>();
        // for tests: the pairs of the full pair searches of the last Apply that the separating axes took from the pair test
        internal long AxisApartPairs;
        // for tests: Apply on this thread tests every box pair of a full pair search (no separating axes: the reference,
        // the results must be the same)
        [ThreadStatic] internal static bool NoSeparatingAxesOnThisThread;
        bool useAxes = true;
        // a full pair search over more triangles than this takes no separating axes (20 doubles per triangle in one
        // array; the search then tests every box pair, as before). The limit keeps the array at 1 GiB (int.MaxValue / 16
        // doubles), below every runtime's limit for one object (2 GB on .NET Framework, Array.MaxLength on .NET Core) and
        // below int offsets, so that above it the search is the same on all runtimes. For tests: set lower
        internal const int DefaultMaxAxesTriangles = (int.MaxValue / 16) / TriangleSeparatingAxes.Stride;
        internal static volatile int MaxAxesTriangles = DefaultMaxAxesTriangles;
        // for tests: the queries of near compared with a scan (CheckOnThisThread)
        internal long NearChecks;
        // for tests: the builds of the tree of the changed triangles in the last Apply
        internal int DirtyTreeBuilds;
        // for tests: the most triangles near scanned linearly in one query (the rebuild threshold, 256)
        internal int MaxPendingScanned;
        HashSet<int> dirty = new HashSet<int>();
        // the intersecting pairs of the last intersecting_pairs, and the triangles changed or removed since (null:
        // not computed for the current mesh)
        List<Index2i> lastPairs;
        HashSet<int> pairsStale = new HashSet<int>();

        // for tests: Apply on this thread checks the incremental intersecting pairs against a full search, and the
        // canonical ids against the dictionary (InvalidOperationException if they differ), and compares every
        // decision of the projection filter in intersects with the exact test
        [ThreadStatic] internal static bool CheckOnThisThread;
        // for tests: no joint search on this thread (JointSearch of the instances made by the boolean, which a test cannot set)
        [ThreadStatic] internal static bool NoJointSearchOnThisThread;
        // for tests: the rounds of the joint stage that are left out on this thread, bit r for round r (search_pairs; 6: the extension, 2: the pairs with
        // a fixed corner, 4: the free pairs with two levels)
        [ThreadStatic] internal static int SkipJointRoundsOnThisThread;
        bool check;
        // the vertices at their exact position (ExactMeshBoolean: the input points of the result), or null: the full search
        // skips the pairs of two triangles that existed at the start with three such vertices and have not changed since
        // (the exact arrangement already resolved them, docs/design/ROUNDING_EXACT_PAIRS.md); used with
        // SharedPositionsTouch only, and by the next Apply only (it is cleared there). The caller's promise holds
        // at the start of that Apply: such a vertex is at its exact point (an input point at its input double, not rounded
        // or snapped); a vertex the repair moves (set_vertex, the one place that writes positions) takes its triangles
        // out of the set
        internal Func<int, bool> ExactVertexF = null;
        // per triangle id: its vertices at the start if it is such a triangle (else -1), cleared by mark_dirty
        Index3i[] exactAtStart;
        // for tests: the triangles whose queries the last full searches skipped
        internal long SkippedExactQueries;
        // for tests: the searches of intersecting_pairs in the last Apply (full, incremental, none: the mesh unchanged)
        internal int FullPairSearches, IncrementalPairSearches, UnchangedPairSearches;
        // for tests: the passes go on proposing edits past the effort limit, as before the stop (every one is rejected at
        // the limit, so the mesh is the same; only SmallestRejectedDrift can be smaller)
        internal bool ProposePastTheLimit;
        // for tests: the proposals within the bound that reached improves after the limit, in the last Apply (0 with the stop)
        internal long ProposalsPastTheLimit;
        // the effort limit is reached: improves rejects every edit from here on (evaluations and pairTests only grow), so
        // no edit is proposed any more (the proposals, 20 to 26 million moves on rotated Thingi10K results that reach the
        // limit, were up to three quarters of the rounding time, docs/design/SNAP_ROUNDING_3D.md section 5.5)
        bool stopped { get { return EvaluationLimitReached && ProposePastTheLimit == false; } }
        // for tests (with CheckOnThisThread): the pair tests of the last Apply, and those the projection filter decided
        // (each compared with the exact test), and the threads they ran on
        internal long PairTestsChecked, FilterDecisions;
        System.Collections.Concurrent.ConcurrentDictionary<int, bool> checkedThreads = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
        internal int CheckedThreads { get { return checkedThreads.Count; } }
        // applied edits so far (a version of the mesh)
        long version;
        // vertices of applied edits
        HashSet<int> touched = new HashSet<int>();
        // vertices of the triangles changed in the current pass
        HashSet<int> changed = new HashSet<int>();
        // boundary vertices at the start and their positions, the boundary edges at the start (as vertex pairs,
        // the smaller id first), and the vertex a slid vertex was moved towards
        Dictionary<int, Vector3d> inputBoundary = new Dictionary<int, Vector3d>();
        HashSet<Index2i> inputBoundaryEdges = new HashSet<Index2i>();
        Dictionary<int, int> slidTowards = new Dictionary<int, int>();

        // the supported range (class comment): the largest coordinate magnitude in [2^-200, 2^200] (about 6e-61 to 2e60), no subnormal coordinate
        static bool coordinates_in_range(DMesh3 mesh)
        {
            // (per block of triangle ids: a subnormal coordinate, and the largest magnitude; the largest of the blocks'
            // is the largest of all, exact in any order, so the answer is that of a serial scan)
            int blocks = triangle_blocks(mesh);
            var maxOf = new double[blocks];
            var subnormalIn = new bool[blocks];
            gParallel.ForRange(blocks, (b) => {
                double max = 0;
                int end = Math.Min(mesh.MaxTriangleID, (b + 1) * TriangleBlock);
                for (int tid = b * TriangleBlock; tid < end; ++tid) {
                    if (mesh.IsTriangle(tid) == false)
                        continue;
                    Index3i tv = mesh.GetTriangle(tid);
                    for (int k = 0; k < 3; ++k) {
                        Vector3d p = mesh.GetVertex(tv[k]);
                        for (int c = 0; c < 3; ++c) {
                            double a = Math.Abs(p[c]);
                            if (a != 0 && a < 2.2250738585072014e-308) {
                                subnormalIn[b] = true;
                                return;
                            }
                            if (a > max) max = a;
                        }
                    }
                }
                maxOf[b] = max;
            });
            double most = 0;
            for (int b = 0; b < blocks; ++b) {
                if (subnormalIn[b])
                    return false;
                if (maxOf[b] > most) most = maxOf[b];
            }
            return most == 0 || (most >= 6.2230152778611417e-61 && most <= 1.6069380442589903e60);       // (all zero: degenerate, not a range matter)
        }

        // the per-triangle scans run over blocks of this many triangle ids in parallel; each block writes only its own
        // ids' slots or its own entry, and the results are combined serially in block order (no floating-point
        // reduction across threads: the combined values are flags and a largest magnitude, exact in any order)
        const int TriangleBlock = 4096;

        static int triangle_blocks(DMesh3 mesh)
        {
            return (mesh.MaxTriangleID + TriangleBlock - 1) / TriangleBlock;
        }

        // body(tid) for every triangle id of the mesh, in parallel over blocks of ids; body may write only the slots of
        // its own id
        static void for_triangles(DMesh3 mesh, Action<int> body)
        {
            // (one block: in this thread, without starting a parallel loop)
            if (triangle_blocks(mesh) <= 1) {
                for (int tid = 0; tid < mesh.MaxTriangleID; ++tid)
                    if (mesh.IsTriangle(tid))
                        body(tid);
                return;
            }
            gParallel.ForRange(triangle_blocks(mesh), (b) => {
                int end = Math.Min(mesh.MaxTriangleID, (b + 1) * TriangleBlock);
                for (int tid = b * TriangleBlock; tid < end; ++tid)
                    if (mesh.IsTriangle(tid))
                        body(tid);
            });
        }

        /// <summary> one component of the mesh as Apply found it, see RecordComponents </summary>
        internal sealed class ComponentRecord
        {
            /// <summary> no boundary edge </summary>
            public bool Closed;
            /// <summary> its signed volume (about its first vertex), its area, the diagonal of its box and its largest absolute coordinate </summary>
            public double Volume, Area, Diagonal, Largest;
        }
        /// <summary>
        /// Off by default (nothing is recorded: Apply is as without it). On: Apply records, before the first edit, every component of the mesh
        /// (ComponentsBefore, in the order of connected_components) and per vertex the index of the component it was in (ComponentOfVertexBefore: -1 none,
        /// -2 more than one, where two components touch). The edits add no vertex and stay within a component, so a component after the repair is named
        /// by its vertices; SolidBooleanPipeline RoundingVolume compares the volume of each part before and after
        /// </summary>
        internal bool RecordComponents = RecordComponentsOfNewRepairs;
        // (set by SolidBooleanPipeline around the boolean that it runs on this thread, which creates its repair itself: the repairs created on this thread record)
        [ThreadStatic] internal static bool RecordComponentsOfNewRepairs;
        internal List<ComponentRecord> ComponentsBefore;
        internal int[] ComponentOfVertexBefore;

        void record_components()
        {
            ComponentOfVertexBefore = new int[Mesh.MaxVertexID];
            for (int v = 0; v < ComponentOfVertexBefore.Length; ++v)
                ComponentOfVertexBefore[v] = -1;
            ComponentsBefore = new List<ComponentRecord>();
            foreach (List<int> comp in connected_components(Mesh)) {
                Vector3d o = Mesh.GetVertex(Mesh.GetTriangle(comp[0]).a);
                var r = new ComponentRecord() { Closed = true };
                var box = AxisAlignedBox3d.Empty;
                double v6 = 0, a2 = 0;
                int id = ComponentsBefore.Count;
                foreach (int t in comp) {
                    Index3i tv = Mesh.GetTriangle(t), te = Mesh.GetTriEdges(t);
                    Vector3d pa = Mesh.GetVertex(tv.a), pb = Mesh.GetVertex(tv.b), pc = Mesh.GetVertex(tv.c);
                    v6 += (pa - o).Dot((pb - o).Cross(pc - o));
                    a2 += (pb - pa).Cross(pc - pa).Length;
                    box.Contain(pa); box.Contain(pb); box.Contain(pc);
                    r.Largest = Math.Max(r.Largest, Math.Max(pa.MaxAbs, Math.Max(pb.MaxAbs, pc.MaxAbs)));
                    r.Closed &= Mesh.IsBoundaryEdge(te.a) == false && Mesh.IsBoundaryEdge(te.b) == false && Mesh.IsBoundaryEdge(te.c) == false;
                    for (int k = 0; k < 3; ++k)
                        ComponentOfVertexBefore[tv[k]] = (ComponentOfVertexBefore[tv[k]] == -1 || ComponentOfVertexBefore[tv[k]] == id) ? id : -2;
                }
                r.Volume = v6 / 6; r.Area = a2 / 2; r.Diagonal = box.DiagonalLength;
                ComponentsBefore.Add(r);
            }
        }

        /// <summary> repair (see class comment); returns IsClean </summary>
        public bool Apply()
        {
            // (about the centre of the box of the triangles at the start: the sum over the triangles cancels far from the origin
            // otherwise, and the difference of the two volumes is what the caller reads; with coordinates that are not finite the
            // volumes are not either. The volume after is that of the mesh as Apply leaves it, also where a check throws)
            Vector3d centre = gs.MeshRepairMetrics.TriangleBounds(Mesh).Center;
            VolumeBefore = signed_volume(centre);
            ComponentsBefore = null;
            ComponentOfVertexBefore = null;
            if (RecordComponents)
                record_components();
            try {
                return apply();
            } finally {
                VolumeAfter = signed_volume(centre);
            }
        }

        // the signed volume of the mesh about c (the volume enclosed, for a closed, outward oriented mesh), in the order of the triangle ids
        double signed_volume(Vector3d c)
        {
            return MeshMeasurements.VolumeArea(Mesh, Mesh.TriangleIndices(), (v) => Mesh.GetVertex(v) - c).x;
        }

        [MethodImpl(JitHints.Optimize)]
        bool apply()
        {
            Collapses = Flips = Moves = Zips = StripZips = VertexRemovals = RemovedComponents = RemovedTriangles = KeptWhenEmptied = 0;
            RemovedComponentInfos = new List<RemovedComponentInfo>();
            RemovedResolvable = 0;
            MeasuredBefore = -1;
            beforeOfVertex = null;
            befores = null;
            MeasurementDue = measureDue = false;
            drop_snapshot();
            checkBefores = null;
            checkBeforeOfVertex = null;
            eagerSetup = EagerSetupOnThisThread;
            LockedContractions = RuleLockedContractions = 0;
            FollowStageRan = followRuleLocks = false;
            NeutralContractions = 0;
            lastAcceptWasNeutral = false;
            RuleLocksReroutedThroughFixed = RuleLocksReroutedThroughOther = 0;
            PositionSearchMoves = 0;
            JointMoves = 0;
            JointMovesWithFixedCorner = 0;
            JointSearchProposals = 0;
            JointProbes = 0;
            PositionSearchProposals = 0;
            MaxDrift = 0;
            refAnchor = new Vector3d[3 * Mesh.MaxTriangleID];
            refCarry = new double[Mesh.MaxTriangleID];
            for_triangles(Mesh, (t) => {
                Index3i tv = Mesh.GetTriangle(t);
                refAnchor[3 * t] = Mesh.GetVertex(tv.a); refAnchor[3 * t + 1] = Mesh.GetVertex(tv.b); refAnchor[3 * t + 2] = Mesh.GetVertex(tv.c);
            });
            ghostsAt = new Dictionary<int, List<Ghost>>();
            GhostsMade = GhostsLost = 0;
            touched.Clear();
            inputBoundary.Clear();
            inputBoundaryEdges.Clear();
            slidTowards.Clear();
            foreach (int eid in Mesh.BoundaryEdgeIndices()) {
                Index2i ev = Mesh.GetEdgeV(eid);
                inputBoundaryEdges.Add(new Index2i(Math.Min(ev.a, ev.b), Math.Max(ev.a, ev.b)));
                inputBoundary[ev.a] = Mesh.GetVertex(ev.a);
                inputBoundary[ev.b] = Mesh.GetVertex(ev.b);
            }
            changed.Clear();
            SmallestRejectedDrift = double.PositiveInfinity;
            RemainingDefectAt = Vector3d.Zero;
            RemainingDefectLocated = false;
            scaleDisparityLocated = false;
            anyCoarse = false;
            ScaleDisparity = 0;
            ScaleNotFinite = false;
            OutsideRange = false;
            InitialFalseContacts = RemainingFalseContacts = 0;
            EvaluationLimitReached = false;
            StoppedByPairTests = false;
            pairBudget = MaxPairTests;      // (until the defects are counted; also where Apply returns before)
            evaluations = pairTests = maxEvaluations = 0;      // (maxEvaluations too: an early return below leaves no limit of an earlier Apply, #1489)
            if (SharedPositionsTouch == false)
                atPosition = null;
            // the exact vertices: read once and cleared, also where this Apply returns early (the promise holds for the
            // mesh as the caller handed it over: this Apply may move such vertices, and the mesh may be changed before
            // another Apply, which then searches every pair); only with SharedPositionsTouch (without it the full search
            // reports vertices of one exact point at one position, duplicated where the solid touches itself, as
            // intersecting, which the lemma does not cover)
            Func<int, bool> exactF = SharedPositionsTouch ? ExactVertexF : null;
            ExactVertexF = null;
            exactAtStart = null;
            if (Mesh.TriangleCount == 0) {
                InitialIntersections = InitialDegenerate = RemainingIntersections = RemainingDegenerate = 0;
                return true;
            }
            component_scales();
            // a vertex of a triangle that is not finite (NaN or infinite): nothing to repair or to certify; the exact
            // filters would throw an ArgumentException (or an AggregateException of it), so report ScaleNotFinite, as
            // for an extent that overflows (component_scales has set it and the size) (QA 2.0 T1 finding R27)
            // (per block: one flag)
            var notFiniteIn = new bool[triangle_blocks(Mesh)];
            for_triangles(Mesh, (tid) => {
                Index3i tv = Mesh.GetTriangle(tid);
                if (Mesh.GetVertex(tv.a).IsFinite == false || Mesh.GetVertex(tv.b).IsFinite == false || Mesh.GetVertex(tv.c).IsFinite == false)
                    notFiniteIn[tid / TriangleBlock] = true;
            });
            if (Array.IndexOf(notFiniteIn, true) >= 0) {
                InitialIntersections = InitialDegenerate = RemainingIntersections = RemainingDegenerate = 0;
                ScaleNotFinite = true;
                return false;
            }
            // the supported range (class comment): outside it the tolerances (absolute parts, squares of tiny lengths) are meaningless
            if (coordinates_in_range(Mesh) == false) {
                InitialIntersections = InitialDegenerate = RemainingIntersections = RemainingDegenerate = 0;
                OutsideRange = true;
                return false;
            }
            if (SharedPositionsTouch) {
                // (sized for the vertices: no rehash while it fills; the capacity does not change the order of its entries)
                atPosition = new Dictionary<Vector3d, List<int>>(Mesh.VertexCount);
                canonId = new int[Mesh.MaxVertexID];
                foreach (int vid in Mesh.VertexIndices())
                    position_add(vid, Mesh.GetVertex(vid));
            }
            SkippedExactQueries = 0;
            if (exactF != null) {
                exactAtStart = new Index3i[Mesh.MaxTriangleID];
                foreach (int tid in Mesh.TriangleIndices()) {
                    Index3i tv = Mesh.GetTriangle(tid);
                    exactAtStart[tid] = (exactF(tv.a) && exactF(tv.b) && exactF(tv.c)) ? tv : new Index3i(-1, -1, -1);
                }
            }
            rebuild_tree();
            lastPairs = null;
            check = CheckOnThisThread;
            useAxes = NoSeparatingAxesOnThisThread == false;
            NearChecks = 0;
            AxisApartPairs = 0;
            PendingBoxRefreshes = PendingBoxQueries = 0;
            pendingFromMesh = PendingBoxesFromMeshOnThisThread;
            DirtyTreeBuilds = 0;
            MaxPendingScanned = 0;
            FullPairSearches = IncrementalPairSearches = UnchangedPairSearches = 0;
            ProposalsPastTheLimit = 0;
            PairTestsChecked = FilterDecisions = 0;
            checkedThreads.Clear();
            if (Script != null) {
                // (the defects are not counted: the result is not claimed clean)
                run_script();
                return false;
            }

            List<Index2i> pairs = intersecting_pairs();
            List<int> bad = degenerate_triangles();
            InitialIntersections = pairs.Count;
            InitialDegenerate = bad.Count;
            evaluations = pairTests = 0;
            if (PointIdF != null && atPosition != null)
                InitialFalseContacts = false_contacts().Count;
            // (the contacts the rounding made are defects of their own: they count into the budget)
            maxEvaluations = 10000 + (long)MaxEvaluationsPerDefect * (pairs.Count + bad.Count + InitialFalseContacts);
            long initialDefects = pairs.Count + bad.Count + InitialFalseContacts;
            pairBudget = pair_budget(MaxPairTests, PairTestsDefectScale, PairTestsMaxGrowth, pairs.Count + bad.Count + InitialFalseContacts);
            // (#1216) the closed components that may be removed as tiny or thin, measured before the first edit; only where an
            // edit can follow (a defect, or coarse coordinates: remove_contact_vertices)
            if (RemoveTinyComponents && FixedHard == false && (pairs.Count > 0 || bad.Count > 0 || InitialFalseContacts > 0 || anyCoarse))
                measure_due();
            repair_passes(ref pairs, ref bad);
            // contacts the rounding made: separated where a tiny move of one of their vertices adds no defect (and the
            // passes again where the moves changed the mesh)
            if (InitialFalseContacts > 0 && EvaluationLimitReached == false && separate_false_contacts() > 0) {
                bad = degenerate_triangles();
                pairs = intersecting_pairs();
                repair_passes(ref pairs, ref bad);
            }
            // vertices that the rounding put onto the position of another (they touch: SharedPositionsTouch takes them as
            // shared, MeshRobustRepair.NotCleanReason as intersecting): a vertex of valence 3 there is removed, if the
            // result improves. Only where the coordinates are coarse (the ulp term of the bound is active): elsewhere
            // such contacts are where solids touch (ExactMeshBoolean)
            if (anyCoarse && atPosition != null && EvaluationLimitReached == false && remove_contact_vertices() > 0) {
                // (and the passes again where the removals changed the mesh)
                bad = degenerate_triangles();
                pairs = intersecting_pairs();
                repair_passes(ref pairs, ref bad);
            }
            // what the passes leave: for each defect, a corner moved to one of a fixed set of positions within the drift
            // that is left at it (position_search), and the passes again where the moves changed the mesh; until a
            // search accepts nothing. It ends: every accepted move lowers the number of defects (improves), and no edit
            // of the passes raises it
            // (not with MaxPasses 0, which repairs nothing)
            for (int round = 0; round < MaxSearchRounds && MaxPasses > 0 && (bad.Count > 0 || pairs.Count > 0) && stopped == false && position_search(bad, pairs) > 0; ++round) {
                bad = degenerate_triangles();
                pairs = intersecting_pairs();
                repair_passes(ref pairs, ref bad);
            }
            // RuleLocksFollow: what is left, once more with the rule locks following the contractions (only here, so that a
            // result that is clean without it is the same as without it)
            if (RuleLocksFollow && RuleLockedEdges != null && MaxPasses > 0 && (bad.Count > 0 || pairs.Count > 0) && stopped == false) {
                FollowStageRan = followRuleLocks = true;
                if (StageMaxEvaluationsPerDefect > MaxEvaluationsPerDefect)
                    maxEvaluations = 10000 + (long)StageMaxEvaluationsPerDefect * initialDefects;
                repair_passes(ref pairs, ref bad);
                for (int round = 0; round < MaxSearchRounds && (bad.Count > 0 || pairs.Count > 0) && stopped == false && position_search(bad, pairs) > 0; ++round) {
                    bad = degenerate_triangles();
                    pairs = intersecting_pairs();
                    repair_passes(ref pairs, ref bad);
                }
                followRuleLocks = false;
            }
            if (check)
                check_all_bounds();
            if (RemoveTinyComponents && FixedHard == false && (bad.Count > 0 || touched.Count > 0) && remove_tiny_components(bad, pairs) > 0) {
                bad = degenerate_triangles();
                if (pairs.Count > 0)
                    pairs = intersecting_pairs();
            }
            // the last resort: what is still degenerate, by a joint move of two corners
            if (JointSearch && NoJointSearchOnThisThread == false && MaxPasses > 0 && bad.Count > 0 && stopped == false) {
                // (no check_all_bounds here: the ghosts of the components removed above are not taken off their lists; every edit of the stage is
                // checked in commit_drift)
                joint_stage(ref pairs, ref bad);
            }
            // (a measurement never asked for: dropped with its copy; with CheckOnThisThread taken now and compared)
            if (check)
                measure_now();
            measureDue = false;
            drop_snapshot();
            RemainingIntersections = pairs.Count;
            RemainingDegenerate = bad.Count;
            List<List<int>> contactsLeft = PointIdF != null && atPosition != null ? false_contacts() : null;
            RemainingFalseContacts = contactsLeft != null ? contactsLeft.Count : 0;
            int at = FirstDefectTriangle(bad, pairs);
            if (at >= 0) {
                RemainingDefectAt = Mesh.GetTriCentroid(at);
                RemainingDefectLocated = true;
            } else if (RemainingFalseContacts > 0) {
                RemainingDefectAt = Mesh.GetVertex(contactsLeft[0][0]);
                RemainingDefectLocated = true;
            } else if (scaleDisparityLocated) {
                RemainingDefectAt = scaleDisparityAt;
                RemainingDefectLocated = true;
            } else if (RemovedResolvable > 0) {
                foreach (RemovedComponentInfo info in RemovedComponentInfos)
                    if (info.Resolvable) {
                        RemainingDefectAt = info.Bounds.Center;
                        RemainingDefectLocated = true;
                        break;
                    }
            }
            return IsClean;
        }


        /// <summary>
        /// the first triangle that is still one among the degenerate triangles, else among the first triangles of the intersecting pairs
        /// (the lists may name a triangle that a later stage removed), or -1: where RemainingDefectAt is taken (#1805)
        /// </summary>
        internal int FirstDefectTriangle(List<int> bad, List<Index2i> pairs)
        {
            foreach (int t in bad)
                if (Mesh.IsTriangle(t))
                    return t;
            foreach (Index2i pr in pairs)
                if (Mesh.IsTriangle(pr.a))
                    return pr.a;
            return -1;
        }

        // the passes over the defects (see Apply), until one changes nothing
        [MethodImpl(JitHints.Optimize)]
        void repair_passes(ref List<Index2i> pairs, ref List<int> bad)
        {
            for (int pass = 0; pass < MaxPasses && SearchWithoutPasses == false && (pairs.Count > 0 || bad.Count > 0); ++pass) {
                int edits = Collapses + Flips + Moves + Zips;
                // after the first pass, only where the mesh changed since (elsewhere the same edits would fail again)
                HashSet<int> retry = (pass > 0) ? changed : null;
                changed = new HashSet<int>();
                // smallest first: their contraction often fixes the larger neighbours too
                bad.Sort((x, y) => area(x).CompareTo(area(y)));
                foreach (int t in bad) {
                    if (Mesh.IsTriangle(t) == false || is_bad(t) == false)
                        continue;
                    Index3i tv = Mesh.GetTriangle(t);
                    // (at the effort limit no edit is accepted any more, see stopped)
                    if (stopped)
                        break;
                    if ((retry == null || retry.Contains(tv.a) || retry.Contains(tv.b) || retry.Contains(tv.c)))
                        fix_degenerate(t);
                }
                // (no edit adds an intersecting pair: without pairs there are none to find)
                if (pairs.Count > 0) {
                    if (Collapses + Flips + Moves + Zips > edits)
                        pairs = intersecting_pairs();
                    foreach (Index2i p in pairs) {
                        if (stopped)
                            break;
                        if (Mesh.IsTriangle(p.a) && Mesh.IsTriangle(p.b) && intersects(p.a, p.b))
                            fix_intersection(p.a, p.b);
                    }
                    pairs = intersecting_pairs();
                }
                bad = degenerate_triangles();
                if (Collapses + Flips + Moves + Zips == edits || EvaluationLimitReached)
                    break;
            }
        }

        // ---- geometry of the current mesh, or of a proposed edit (one vertex at another position) ----

        int movedV = -1;
        Vector3d movedPos;
        // a second vertex at another position, only for a joint move (try_move_pair): both are the vertices of one edit
        int movedV2 = -1;
        Vector3d movedPos2;
        // the vertex a proposed contraction removes, or -1
        int vanishing = -1;

        Vector3d pos(int v)
        {
            return (v == movedV) ? movedPos : (v == movedV2) ? movedPos2 : Mesh.GetVertex(v);
        }

        Triangle3d triangle(Index3i t)
        {
            return new Triangle3d(pos(t.a), pos(t.b), pos(t.c));
        }

        AxisAlignedBox3d box(Index3i t)
        {
            var b = new AxisAlignedBox3d(pos(t.a));
            b.Contain(pos(t.b)); b.Contain(pos(t.c));
            return b;
        }

        double area(int tid)
        {
            Index3i t = Mesh.GetTriangle(tid);
            return area(t);
        }

        double area(Index3i t)
        {
            Vector3d a = pos(t.a);
            return 0.5 * (pos(t.b) - a).Cross(pos(t.c) - a).Length;
        }

        // the components (union-find over the triangles' vertices) and their tolerances: degenerate area DegenerateArea
        // box^2 (box: the diagonal of all triangles, the largest component's if they are far apart; for the degenerate
        // test and the steps that aim at it), the area of the other guards DegenerateArea size^2 (tiny components,
        // triangles that may turn over) and bound
        // max(MaxDisplacement size, UlpFactor ulp(largest coordinate of the component), AbsoluteTolerance), with size the
        // largest component's diagonal, the same for all; only the ulp term is per component. Edits stay
        // within one component (see the class comment), so the drift bound, and the proof of the Hausdorff bound, are per
        // component
        void component_scales()
        {
            List<AxisAlignedBox3d> boxes = gs.MeshRepairMetrics.ComponentBoxes(Mesh, out componentOf);
            int n = Math.Max(boxes.Count, 1);
            areaEpsC = new double[n]; sizeAreaC = new double[n]; maxLengthC = new double[n]; coarseC = new bool[n];
            maxLength = 0;
            // the size: the largest component's diagonal (not the box of all: components far apart would inflate it).
            // A diagonal that is not finite (NaN or infinite: coordinates that are not finite, or finite ones whose extent
            // overflows) makes the size NaN, whatever the order of the components: every edit is rejected (the bound is
            // NaN), no component is removed as tiny or thin (an infinite size would remove every closed component as tiny),
            // and the repair is not clean (ScaleNotFinite: by area nothing is degenerate)
            double size = gs.MeshRepairMetrics.LargestDiagonal(boxes);
            ScaleNotFinite = double.IsNaN(size);
            // the degenerate area: relative to the diagonal of all triangles, as MeshRobustRepair.NotCleanReason, while
            // the components lie close together (that box at most FarApart times the largest component's diagonal):
            // the repair then never calls clean what the evaluator calls degenerate. With the largest component's
            // diagonal, components side by side (eg the pieces of an intersection, box / largest 1.6, or the 29 to 785
            // fragments of a Thingi10K intersection or difference, up to 16) made the test
            // weaker by (box / largest)^2 and the slivers between the two areas stayed. Components far apart (a part
            // 1e4 to 1e12 away) keep the largest component's: with the box's, every triangle of the parts is
            // "degenerate", and the edits that try to fix them deform the far part within its ulp bound (a radius 0.1
            // sphere 1e12 away lost 7e-5 of volume) and cost seconds, while the result stays degenerate by the box
            // anyway (MeshRobustRepair's ScaleDisparity). Not finite (an overflowing box): the largest component's
            var all = AxisAlignedBox3d.Empty;
            foreach (AxisAlignedBox3d bx in boxes)
                all.Contain(bx);
            double areaSize = all.DiagonalLength;
            if (boxes.Count == 0 || double.IsNaN(size) || !(areaSize <= FarApart * size))
                areaSize = size;
            for (int c = 0; c < boxes.Count; ++c) {
                AxisAlignedBox3d bounds = boxes[c];
                double diag = size;
                areaEpsC[c] = DegenerateArea * areaSize * areaSize;
                sizeAreaC[c] = DegenerateArea * diag * diag;
                // (ulp of the largest absolute coordinate, a power of two: 2^k scales keep the same result, bit for bit;
                // a bound that is not finite has no ulp term)
                double largest = Math.Max(bounds.Min.MaxAbs, bounds.Max.MaxAbs);
                double ulpTerm = UlpFactor * ulp(largest);
                if (!(ulpTerm >= 0 && ulpTerm < double.PositiveInfinity))
                    ulpTerm = 0;
                double ml = Math.Max(MaxDisplacement * diag, Math.Max(ulpTerm, AbsoluteTolerance));
                // (a bound that is not finite, from coordinates that are not or a diagonal that overflows, rejects every
                // edit in the component)
                if (!(ml < double.PositiveInfinity))
                    ml = double.NaN;
                maxLengthC[c] = ml;
                coarseC[c] = ulpTerm > MaxDisplacement * diag;
                anyCoarse |= coarseC[c];
                if (!(ml <= maxLength))
                    maxLength = (ml >= 0) ? ml : (maxLength > 0 ? maxLength : ml);
            }
        }

        bool is_bad(int tid)
        {
            return is_bad(Mesh.GetTriangle(tid));
        }

        bool is_bad(Index3i t)
        {
            if (area(t) < areaEps_of(t.a))
                return true;
            Triangle3d tri = triangle(t);
            return ExactTriangleIntersection.IsDegenerate(ref tri);
        }

        static Vector3d key(Vector3d p)
        {
            // -0.0 and 0.0 are the same position
            return new Vector3d(p.x + 0.0, p.y + 0.0, p.z + 0.0);
        }

        void position_add(int v, Vector3d p)
        {
            List<int> list;
            if (atPosition.TryGetValue(key(p), out list) == false)
                atPosition[key(p)] = list = new List<int>(1);
            list.Add(v);
            int least = list.Count > 1 ? Math.Min(canonId[list[0]], v) : v;
            foreach (int u in list)
                canonId[u] = least;
        }

        void position_remove(int v, Vector3d p)
        {
            List<int> list;
            if (atPosition.TryGetValue(key(p), out list) && list.Remove(v)) {
                if (list.Count == 0)
                    atPosition.Remove(key(p));
                else if (canonId[list[0]] == v) {
                    int least = list[0];
                    foreach (int u in list)
                        least = Math.Min(least, u);
                    foreach (int u in list)
                        canonId[u] = least;
                }
            }
        }

        // the vertex id that stands for all vertices at v's position (SharedPositionsTouch), else v
        [MethodImpl(JitHints.Optimize)]
        int canonical(int v)
        {
            if (atPosition == null)
                return v;
            if (check) {
                int fast = canonical_of(v, true), slow = canonical_of(v, false);
                if (fast != slow)
                    throw new InvalidOperationException("MeshRoundingRepair: canonical id differs from the dictionary");
                return fast;
            }
            return canonical_of(v, true);
        }

        [MethodImpl(JitHints.Optimize)]
        int canonical_of(int v, bool cached)
        {
            // (v is at its position in the mesh, with the smallest id there in canonId: that one, or the moved vertex
            // if it is proposed there with a smaller id; the dictionary only if the moved vertex is the smallest one
            // at v's position, which it leaves, or v is the moved vertex)
            if (cached && v != movedV && movedV2 < 0) {
                int least = canonId[v];
                if (least != movedV) {
                    if (movedV >= 0 && movedV < least && key(movedPos) == key(Mesh.GetVertex(v)))
                        return movedV;
                    return least;
                }
            }
            // the smallest id at v's position: the vertices there, the moved one at its proposed position
            Vector3d p = key(pos(v));
            int best = v;
            List<int> list;
            if (atPosition.TryGetValue(p, out list))
                foreach (int u in list)
                    if (u != movedV && u != movedV2 && u < best)
                        best = u;
            if (movedV >= 0 && movedV < best && key(movedPos) == p)
                best = movedV;
            if (movedV2 >= 0 && movedV2 < best && key(movedPos2) == p)
                best = movedV2;
            return best;
        }

        Index3i canonical(Index3i t)
        {
            return new Index3i(canonical(t.a), canonical(t.b), canonical(t.c));
        }

        // do the non-degenerate triangles t and u intersect beyond what they share (MeshRepairMetrics). The projection
        // filter TriangleTriangleFilter decides first where a projection settles the pair with exact Orient2d and
        // comparisons only (along a common axis plane, along the dominant axis of the first triangle's normal, or with one
        // triangle in an axis plane: coplanar neighbours, caps and walls of CAD parts touching at a rim, whose Orient3d is
        // exactly 0 and slow in its exact stage), else the exact test decides: the same answer either way, so the repair
        // is unchanged bit for bit. (A vertex id shared by both triangles means the same position, as the filter requires: the canonical
        // ids are equal exactly at equal positions)
        [MethodImpl(JitHints.Optimize)]
        bool intersects(Index3i t, ref Triangle3d T, Index3i u, ref Triangle3d U)
        {
            Index3i ct = canonical(t), cu = canonical(u);
            if (check) {
                int decision = TriangleTriangleFilter.BeyondShared(ct, ref T, cu, ref U);
                bool exact = ExactTriangleIntersection.IntersectsBeyondShared(ct, ref T, cu, ref U);
                if (decision != TriangleTriangleFilter.Undecided) {
                    if (exact != (decision == TriangleTriangleFilter.Intersecting))
                        throw new InvalidOperationException("MeshRoundingRepair: the projection filter differs from the exact test");
                    System.Threading.Interlocked.Increment(ref FilterDecisions);
                }
                System.Threading.Interlocked.Increment(ref PairTestsChecked);
                checkedThreads.TryAdd(Environment.CurrentManagedThreadId, true);
                return exact;
            }
            return TriangleTriangleFilter.IntersectsBeyondShared(ct, ref T, cu, ref U);
        }

        bool intersects(int ta, int tb)
        {
            Index3i a = Mesh.GetTriangle(ta), b = Mesh.GetTriangle(tb);
            Triangle3d A = triangle(a), B = triangle(b);
            if (ExactTriangleIntersection.IsDegenerate(ref A) || ExactTriangleIntersection.IsDegenerate(ref B))
                return false;
            return intersects(a, ref A, b, ref B);
        }


        // ---- spatial queries ----

        [MethodImpl(JitHints.Optimize)]
        void rebuild_tree()
        {
            treeTids = new List<int>(Mesh.TriangleCount);
            foreach (int tid in Mesh.TriangleIndices())
                treeTids.Add(tid);
            // (the boxes per triangle in parallel, each into its own slot: min / max, exact; no edit is pending)
            var boxAt = new AxisAlignedBox3d[treeTids.Count];
            gParallel.ForRange((treeTids.Count + TriangleBlock - 1) / TriangleBlock, (b) => {
                int end = Math.Min(treeTids.Count, (b + 1) * TriangleBlock);
                for (int i = b * TriangleBlock; i < end; ++i)
                    boxAt[i] = box(Mesh.GetTriangle(treeTids[i]));
            });
            tree = new TriangleBoxTree(new List<AxisAlignedBox3d>(boxAt));
            dirty.Clear();
            dirtyTree = null;
            pending.Clear();
            pendingSet.Clear();
            version++;
        }

        void mark_dirty(int tid)
        {
            if (exactAtStart != null && tid >= 0 && tid < exactAtStart.Length)
                exactAtStart[tid] = new Index3i(-1, -1, -1);
            dirty.Add(tid);
            pairsStale.Add(tid);
            if (dirtyTree != null && pendingSet.Add(tid))
                pending.Add(tid);
            version++;
            if (Mesh.IsTriangle(tid)) {
                Index3i tv = Mesh.GetTriangle(tid);
                changed.Add(tv.a); changed.Add(tv.b); changed.Add(tv.c);
            }
            // (the changed triangles are searched linearly)
            if (dirty.Count > Math.Max(1024, Mesh.TriangleCount / 16))
                rebuild_tree();
        }

        // the current triangles whose box overlaps query (each once)
        [MethodImpl(JitHints.Optimize)]
        void near(AxisAlignedBox3d query, List<int> result)
        {
            result.Clear();
            // (the list overload: no list and no closure per query)
            hits.Clear();
            tree.Query(query, hits);
            foreach (int i in hits) {
                int t = treeTids[i];
                if (dirty.Contains(t) == false && Mesh.IsTriangle(t))
                    result.Add(t);
            }
            if (dirty.Count == 0)
                return;
            int save = movedV, save2 = movedV2;
            movedV = movedV2 = -1;
            if (dirtyTree == null || pending.Count > 256) {
                dirtyTids = new List<int>();
                var boxes = new List<AxisAlignedBox3d>();
                foreach (int t in dirty) {
                    if (Mesh.IsTriangle(t) == false)
                        continue;
                    dirtyTids.Add(t);
                    boxes.Add(box(Mesh.GetTriangle(t)));
                }
                dirtyTree = new TriangleBoxTree(boxes);
                DirtyTreeBuilds++;
                pending.Clear();
                pendingSet.Clear();
            }
            // (a triangle in the tree that changed since is in pending, with its current box; one removed since is skipped)
            hits.Clear();
            dirtyTree.Query(query, hits);
            foreach (int i in hits) {
                int t = dirtyTids[i];
                if (pendingSet.Contains(t) == false && Mesh.IsTriangle(t))
                    result.Add(t);
            }
            if (pending.Count > MaxPendingScanned)
                MaxPendingScanned = pending.Count;
            if (pendingFromMesh) {
                foreach (int t in pending)
                    if (Mesh.IsTriangle(t) && closed_overlap(box(Mesh.GetTriangle(t)), query))
                        result.Add(t);
            } else if (pending.Count > 0) {
                if (pendingBoxVersion != version)
                    refresh_pending_boxes();
                PendingBoxQueries++;
                double x0 = query.Min.x, y0 = query.Min.y, z0 = query.Min.z, x1 = query.Max.x, y1 = query.Max.y, z1 = query.Max.z;
                double[] pb = pendingBox;
                for (int i = 0, o = 0; i < pending.Count; ++i, o += 6) {
                    int t = pending[i];
                    // (the closed boxes overlap, as closed_overlap)
                    if (Mesh.IsTriangle(t) && !(pb[o + 3] < x0 || pb[o] > x1 || pb[o + 4] < y0 || pb[o + 1] > y1 || pb[o + 5] < z0 || pb[o + 2] > z1))
                        result.Add(t);
                }
            }
            if (check)
                check_near(query, result);
            movedV = save;
            movedV2 = save2;
        }

        // the boxes of the pending triangles from the current mesh (called in near with no proposed position: movedV -1)
        [MethodImpl(JitHints.Optimize)]
        void refresh_pending_boxes()
        {
            if (pendingBox.Length < 6 * pending.Count)
                pendingBox = new double[6 * Math.Max(pending.Count, 256)];
            for (int i = 0, o = 0; i < pending.Count; ++i, o += 6) {
                int t = pending[i];
                // (an entry that is no triangle is skipped by the query; it becomes one again only through mark_dirty)
                if (Mesh.IsTriangle(t) == false)
                    continue;
                AxisAlignedBox3d b = box(Mesh.GetTriangle(t));
                pendingBox[o] = b.Min.x; pendingBox[o + 1] = b.Min.y; pendingBox[o + 2] = b.Min.z;
                pendingBox[o + 3] = b.Max.x; pendingBox[o + 4] = b.Max.y; pendingBox[o + 5] = b.Max.z;
            }
            pendingBoxVersion = version;
            PendingBoxRefreshes++;
        }

        // (CheckOnThisThread) the result of near is the set of current triangles whose current box overlaps query, each
        // once: compared with a scan of all triangles
        void check_near(AxisAlignedBox3d query, List<int> result)
        {
            // (the boxes of the current geometry, from the mesh itself: not through pos, so that a proposed position
            // that leaked into near would show)
            var expected = new List<int>();
            foreach (int t in Mesh.TriangleIndices()) {
                Index3i tv = Mesh.GetTriangle(t);
                var b = new AxisAlignedBox3d(Mesh.GetVertex(tv.a));
                b.Contain(Mesh.GetVertex(tv.b)); b.Contain(Mesh.GetVertex(tv.c));
                if (closed_overlap(b, query))
                    expected.Add(t);
            }
            var got = new List<int>(result);
            got.Sort();
            bool same = got.Count == expected.Count;
            for (int i = 0; same && i < got.Count; ++i)
                same = got[i] == expected[i];
            if (same == false)
                throw new InvalidOperationException($"MeshRoundingRepair: near found {got.Count} triangles, a scan {expected.Count}");
            NearChecks++;
        }

        // the closed boxes overlap (as TriangleBoxTree.Query tests; AxisAlignedBox3d.Intersects excludes touching boxes)
        static bool closed_overlap(AxisAlignedBox3d a, AxisAlignedBox3d b)
        {
            return !(a.Max.x < b.Min.x || a.Min.x > b.Max.x || a.Max.y < b.Min.y || a.Min.y > b.Max.y || a.Max.z < b.Min.z || a.Min.z > b.Max.z);
        }

        void remove_triangle(int tid, bool removeIsolatedVertices = false)
        {
            snapshot_before_edit();
            pairsStale.Add(tid);
            Mesh.RemoveTriangle(tid, removeIsolatedVertices, false);
        }

        // the intersecting pairs of the current mesh (ta < tb, sorted). Incremental: the pairs of the last call whose
        // triangles are unchanged, and the pairs of the changed triangles (the same set as a full search: the
        // intersection test of two unchanged triangles sees the same positions, and their shared vertices are the
        // same, as canonical ids are equal exactly at equal positions)
        [MethodImpl(JitHints.Optimize)]
        List<Index2i> intersecting_pairs()
        {
            if (dirty.Count > 0)
                rebuild_tree();
            List<Index2i> pairs;
            if (lastPairs != null && pairsStale.Count == 0) {
                pairs = new List<Index2i>(lastPairs);
                UnchangedPairSearches++;
            } else if (lastPairs != null && pairsStale.Count <= treeTids.Count / 4) {
                pairs = intersecting_pairs_of_changed();
                IncrementalPairSearches++;
            } else {
                pairs = intersecting_pairs_all();
                FullPairSearches++;
            }
            if (check) {
                // (also the full search with the exact pairs skipped, against one that tests every pair)
                List<Index2i> full = intersecting_pairs_all(skipExact: false);
                bool same = full.Count == pairs.Count;
                for (int i = 0; same && i < full.Count; ++i)
                    same = full[i] == pairs[i];
                if (same == false)
                    throw new InvalidOperationException("MeshRoundingRepair: incremental or skipping intersecting pairs differ from a full search");
            }
            pairsStale.Clear();
            lastPairs = new List<Index2i>(pairs);
            return pairs;
        }

        // a triangle of the start with its vertices at their exact positions, unchanged since (its id may have been reused
        // by an edit for another triangle: then its vertices differ)
        bool exact_triangle(int tid)
        {
            if (exactAtStart == null || tid >= exactAtStart.Length || exactAtStart[tid].a < 0)
                return false;
            return Mesh.IsTriangle(tid) && Mesh.GetTriangle(tid) == exactAtStart[tid];
        }

        // the intersecting pairs of the whole mesh (ta < tb, sorted); with skipExact, the pairs of two exact triangles of
        // the start are not tested: they do not intersect beyond what they share (docs/design/ROUNDING_EXACT_PAIRS.md),
        // so the result is the same
        [MethodImpl(JitHints.Optimize)]
        List<Index2i> intersecting_pairs_all(bool skipExact = true)
        {
            int[] tris = treeTids.ToArray();
            bool skip = skipExact && exactAtStart != null;
            // The separating axes of every triangle of the tree, once (TriangleSeparatingAxes: a pair that is apart
            // along one of them has no common point, so its pair test would say "not intersecting"): on results with
            // long thin triangles on tilted faces a query has hundreds of box neighbours and none of them intersects
            // (docs/research/ROUNDING_COST_2026-11.md section 5). Not for the full search of the check, which tests
            // every pair. The mesh does not change during the search (no edit is pending: the tree is the mesh)
            double[] axes = null;
            if (skipExact && useAxes && tris.Length <= MaxAxesTriangles) {
                axes = new double[TriangleSeparatingAxes.Stride * tris.Length];
                gParallel.ForRange((tris.Length + TriangleBlock - 1) / TriangleBlock, (b) => {
                    int end = Math.Min(tris.Length, (b + 1) * TriangleBlock);
                    for (int i = b * TriangleBlock; i < end; ++i) {
                        // (the corners the pair test sees)
                        Triangle3d T = triangle(Mesh.GetTriangle(tris[i]));
                        TriangleSeparatingAxes.Compute(T.V0, T.V1, T.V2, axes, TriangleSeparatingAxes.Stride * i);
                    }
                });
            }
            // (per triangle, in triangle order: deterministic without a lock; the skipped triangles and the pairs the axes
            // took are marked or counted per slot and summed afterwards, so the threads share no counter)
            var found = new List<Index2i>[tris.Length];
            bool[] skippedAt = skip ? new bool[tris.Length] : null;
            int[] apartAt = axes != null ? new int[tris.Length] : null;
            gParallel.ForRangeSmall(tris.Length, (k) => {
                int ta = tris[k];
                // (an exact triangle's pairs with the others are found from those)
                if (skip && exact_triangle(ta)) {
                    skippedAt[k] = true;
                    return;
                }
                Index3i ia = Mesh.GetTriangle(ta);
                Triangle3d A = triangle(ia);
                if (ExactTriangleIntersection.IsDegenerate(ref A))
                    return;
                List<Index2i> local = null;
                int apartHere = 0;
                tree.Query(box(ia), (i) => {
                    int tb = tris[i];
                    // (a pair of two triangles that are not skipped once, from the smaller id; one with a skipped
                    // triangle from the other)
                    if (tb == ta || (tb < ta && (skip == false || exact_triangle(tb) == false))) return;
                    Index3i ib = Mesh.GetTriangle(tb);
                    Triangle3d B = triangle(ib);
                    if (axes != null && (TriangleSeparatingAxes.Apart(axes, TriangleSeparatingAxes.Stride * k, B.V0, B.V1, B.V2)
                        || TriangleSeparatingAxes.Apart(axes, TriangleSeparatingAxes.Stride * i, A.V0, A.V1, A.V2))) {
                        apartHere++;
                        // (CheckOnThisThread: the pair test must agree; the counts of the check stay those without the axes)
                        if (check && ExactTriangleIntersection.IsDegenerate(ref B) == false && (ta < tb ? intersects(ia, ref A, ib, ref B) : intersects(ib, ref B, ia, ref A)))
                            throw new InvalidOperationException("MeshRoundingRepair: two triangles apart along a separating axis intersect");
                        return;
                    }
                    if (ExactTriangleIntersection.IsDegenerate(ref B)) return;
                    // (the smaller id first, as without the skip)
                    bool hit = ta < tb ? intersects(ia, ref A, ib, ref B) : intersects(ib, ref B, ia, ref A);
                    if (hit) {
                        if (local == null) local = new List<Index2i>();
                        local.Add(new Index2i(Math.Min(ta, tb), Math.Max(ta, tb)));
                    }
                });
                found[k] = local;
                if (apartAt != null)
                    apartAt[k] = apartHere;
            });
            if (apartAt != null) {
                long apart = 0;
                foreach (int n in apartAt)
                    apart += n;
                AxisApartPairs += apart;
            }
            if (skip) {
                long skipped = 0;
                foreach (bool b in skippedAt)
                    if (b) ++skipped;
                SkippedExactQueries += skipped;
            }
            var pairs = new List<Index2i>();
            foreach (List<Index2i> local in found)
                if (local != null)
                    pairs.AddRange(local);
            pairs.Sort((x, y) => x.a != y.a ? x.a.CompareTo(y.a) : x.b.CompareTo(y.b));
            return pairs;
        }

        [MethodImpl(JitHints.Optimize)]
        List<Index2i> intersecting_pairs_of_changed()
        {
            var pairs = new List<Index2i>();
            foreach (Index2i p in lastPairs)
                if (pairsStale.Contains(p.a) == false && pairsStale.Contains(p.b) == false)
                    pairs.Add(p);
            var changedTris = new List<int>();
            foreach (int t in pairsStale)
                if (Mesh.IsTriangle(t))
                    changedTris.Add(t);
            changedTris.Sort();
            int[] tris = treeTids.ToArray();
            var found = new List<Index2i>[changedTris.Count];
            gParallel.ForRangeSmall(changedTris.Count, (k) => {
                int ta = changedTris[k];
                Index3i ia = Mesh.GetTriangle(ta);
                Triangle3d A = triangle(ia);
                if (ExactTriangleIntersection.IsDegenerate(ref A))
                    return;
                List<Index2i> local = null;
                tree.Query(box(ia), (i) => {
                    int tb = tris[i];
                    // (a pair of two changed triangles once, from the smaller one)
                    if (tb == ta || (tb < ta && pairsStale.Contains(tb))) return;
                    Index3i ib = Mesh.GetTriangle(tb);
                    Triangle3d B = triangle(ib);
                    if (ExactTriangleIntersection.IsDegenerate(ref B)) return;
                    // (the smaller id first, as in intersecting_pairs_all)
                    bool hit = ta < tb ? intersects(ia, ref A, ib, ref B) : intersects(ib, ref B, ia, ref A);
                    if (hit) {
                        if (local == null) local = new List<Index2i>();
                        local.Add(new Index2i(Math.Min(ta, tb), Math.Max(ta, tb)));
                    }
                });
                found[k] = local;
            });
            foreach (List<Index2i> local in found)
                if (local != null)
                    pairs.AddRange(local);
            pairs.Sort((x, y) => x.a != y.a ? x.a.CompareTo(y.a) : x.b.CompareTo(y.b));
            return pairs;
        }

        [MethodImpl(JitHints.Optimize)]
        List<int> degenerate_triangles()
        {
            // (one block: a serial scan, without the marks)
            if (triangle_blocks(Mesh) <= 1) {
                var few = new List<int>();
                foreach (int tid in Mesh.TriangleIndices())
                    if (is_bad(tid))
                        few.Add(tid);
                return few;
            }
            // (the test per triangle in parallel, read only: no proposed edit is pending, movedV = -1; the list in id
            // order, as a serial scan)
            var isBad = new bool[Mesh.MaxTriangleID];
            for_triangles(Mesh, (tid) => isBad[tid] = is_bad(tid));
            var list = new List<int>();
            for (int tid = 0; tid < isBad.Length; ++tid)
                if (isBad[tid])
                    list.Add(tid);
            return list;
        }


        // ---- edits: proposed as triangles removed and triangles added (and one moved vertex) ----

        readonly List<int> removed = new List<int>();
        readonly List<Index3i> added = new List<Index3i>();
        readonly List<int> addedFrom = new List<int>();     // the removed triangle an added one replaces, or -1
        readonly List<int> scratch = new List<int>();

        void begin_edit()
        {
            snapshot_before_edit();
            removed.Clear(); added.Clear(); addedFrom.Clear(); addedIds.Clear();
            movedV = movedV2 = -1;
            vanishing = -1;
        }

        // intersecting pairs and degenerate triangles among the removed triangles and their neighbours, with
        // the current geometry, against the same for the added triangles with the proposed geometry: true if
        // neither count grows and their sum drops, and no added triangle turns over
        long cacheVersion = -1;
        int cacheOldI;
        readonly List<int> cacheRemoved = new List<int>();

        long evaluations, maxEvaluations, pairTests;
        // (diagnostics of the effort limit, RC4a of docs/research/BOOLEAN_TRIAGE_2026-11.md: the evaluations and exact pair
        // tests of the last Apply, the evaluation cap, and which of the two limits stopped the repair)
        internal long Evaluations { get { return evaluations; } }

        // MaxPairTests times min(max(1, defects / scale), maxGrowth), at most long.MaxValue; MaxPairTests where scale is not
        // positive or maxGrowth not above 1
        internal static long pair_budget(long maxPairTests, double scale, double maxGrowth, long defects)
        {
            if (!(scale > 0) || !(maxGrowth > 1) || defects <= scale || maxPairTests <= 0)
                return maxPairTests;
            double b = maxPairTests * Math.Min(defects / scale, maxGrowth);
            return b >= long.MaxValue ? long.MaxValue : Math.Max(maxPairTests, (long)b);
        }
        internal long MaxEvaluations { get { return maxEvaluations; } }
        internal long PairTests { get { return pairTests; } }
        internal bool StoppedByPairTests;
        // editDrift = drift; false (and the smallest rejected drift updated) if it is beyond the bound or not a number
        bool within_bound(double drift, double bound)
        {
            editDrift = drift;
            if (!(drift <= bound)) {
                if (drift < SmallestRejectedDrift)
                    SmallestRejectedDrift = drift;
                return false;
            }
            return true;
        }

        // the bound of triangle t with its corners at the given positions
        double triangle_bound(int t, Vector3d p0, Vector3d p1, Vector3d p2)
        {
            double far = Math.Max(p0.Distance(refAnchor[3 * t]), Math.Max(p1.Distance(refAnchor[3 * t + 1]), p2.Distance(refAnchor[3 * t + 2])));
            return refCarry[t] + far;
        }

        // the bound of a ghost with v (and gone, a vertex vanishing into v, or -1) at p
        double ghost_bound(Ghost g, int v, int gone, Vector3d p)
        {
            // (the second moved vertex of a joint move at its proposed position as well: movedV2 is -1 for every other edit)
            Vector3d p0 = (g.at.a == v || g.at.a == gone) ? p : (g.at.a == movedV2) ? movedPos2 : Mesh.GetVertex(g.at.a);
            Vector3d p1 = (g.at.b == v || g.at.b == gone) ? p : (g.at.b == movedV2) ? movedPos2 : Mesh.GetVertex(g.at.b);
            Vector3d p2 = (g.at.c == v || g.at.c == gone) ? p : (g.at.c == movedV2) ? movedPos2 : Mesh.GetVertex(g.at.c);
            return g.carry + Math.Max(p0.Distance(g.a0), Math.Max(p1.Distance(g.a1), p2.Distance(g.a2)));
        }

        // the largest bound of the ghosts at u with v (and gone) at p; 0 without ghosts
        double ghosts_bound(int u, int v, int gone, Vector3d p)
        {
            double most = 0;
            List<Ghost> list;
            if (u >= 0 && ghostsAt.TryGetValue(u, out list))
                foreach (Ghost g in list)
                    if (g.lost == false)
                        most = Math.Max(most, ghost_bound(g, v, gone, p));
            return most;
        }

        // the drift of the proposed edit (removed, added; movedV, movedPos, vanishing), see the class comment. A
        // displacement edit (a vertex is moved: try_move, try_collapse): the largest bound of the triangles that keep
        // their reference (each added triangle is the removed one it comes from, corner for corner), of the triangles
        // that collapse (they become ghosts) and of the ghosts at the moved and the vanishing vertex, all at the new
        // position. Any other edit: the largest bound of the removed triangles and of the ghosts it loses (those on a
        // vertex or an edge that is none of the mesh afterwards), plus the edit's own bound, step
        double proposed_drift(double step)
        {
            editGhosts.Clear(); editLost.Clear();
            editMoves = movedV >= 0;
            editKept = movedV; editGone = vanishing; editKept2 = movedV2;
            editKeptMoved = editMoves && movedPos != Mesh.GetVertex(movedV);
            double most = 0;
            if (editMoves) {
                editKeptRef.Clear();
                for (int i = 0; i < removed.Count; ++i)
                    editKeptRef.Add(false);
                for (int i = 0; i < added.Count; ++i) {
                    Index3i tv = added[i];
                    editKeptRef[addedFrom[i]] = true;
                    most = Math.Max(most, triangle_bound(removed[addedFrom[i]], pos(tv.a), pos(tv.b), pos(tv.c)));
                }
                for (int i = 0; i < removed.Count; ++i) {
                    if (editKeptRef[i])
                        continue;
                    int t = removed[i];
                    Index3i tv = Mesh.GetTriangle(t);
                    var g = new Ghost {
                        at = new Index3i(tv.a == vanishing ? movedV : tv.a, tv.b == vanishing ? movedV : tv.b, tv.c == vanishing ? movedV : tv.c),
                        a0 = refAnchor[3 * t], a1 = refAnchor[3 * t + 1], a2 = refAnchor[3 * t + 2], carry = refCarry[t] };
                    editGhosts.Add(g);
                    most = Math.Max(most, ghost_bound(g, movedV, -1, movedPos));
                }
                most = Math.Max(most, Math.Max(ghosts_bound(movedV, movedV, vanishing, movedPos), ghosts_bound(vanishing, movedV, vanishing, movedPos)));
                // (a joint move: the ghosts at the second vertex as well)
                if (movedV2 >= 0)
                    most = Math.Max(most, ghosts_bound(movedV2, movedV, vanishing, movedPos));
                // (a step that is not a number, eg from a position that is not finite, rejects the edit)
                return (step >= 0) ? most : double.NaN;
            }
            editRemovedSet.Clear(); editCorners.Clear();
            foreach (int t in removed) {
                Index3i tv = Mesh.GetTriangle(t);
                editRemovedSet.Add(t);
                editCorners.Add(tv.a); editCorners.Add(tv.b); editCorners.Add(tv.c);
                most = Math.Max(most, triangle_bound(t, Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c)));
            }
            foreach (int v in editCorners) {
                List<Ghost> list;
                if (ghostsAt.TryGetValue(v, out list) == false)
                    continue;
                foreach (Ghost g in list) {
                    if (g.lost || editLost.Contains(g) || stays(g, editRemovedSet))
                        continue;
                    editLost.Add(g);
                    most = Math.Max(most, ghost_bound(g, -1, -1, Vector3d.Zero));
                }
            }
            return most + step;
        }

        // is the vertex or edge that ghost g lies on still one of the mesh after the proposed edit: its vertices in an
        // added triangle or in a triangle that is not removed, and for an edge both in one such triangle
        bool stays(Ghost g, HashSet<int> removedSet)
        {
            int u = g.at.a, v = (g.at.b != u) ? g.at.b : g.at.c;
            if (v == u)
                return vertex_stays(u, removedSet);
            foreach (Index3i tv in added)
                if ((tv.a == u || tv.b == u || tv.c == u) && (tv.a == v || tv.b == v || tv.c == v))
                    return true;
            int eid = Mesh.FindEdge(u, v);
            if (eid < 0)
                return false;
            Index2i et = Mesh.GetEdgeT(eid);
            return removedSet.Contains(et.a) == false || (et.b != DMesh3.InvalidID && removedSet.Contains(et.b) == false);
        }

        bool vertex_stays(int u, HashSet<int> removedSet)
        {
            foreach (Index3i tv in added)
                if (tv.a == u || tv.b == u || tv.c == u)
                    return true;
            foreach (int t in Mesh.VtxTrianglesItr(u))
                if (removedSet.Contains(t) == false)
                    return true;
            return false;
        }

        // (displacement: how far a vertex moves; surface, if hasSurface: a bound on how far the surface moves, for flips
        // and zips)
        [MethodImpl(JitHints.Optimize)]
        bool improves(double displacement = 0, double surface = 0, bool hasSurface = false, bool removesContact = false)
        {
            // the drift bound first (it does not count as an evaluation)
            // (a bound that is NaN, eg from distances that overflow, rejects the edit)
            double step = hasSurface ? surface : displacement;
            // (the bound of the edit's component: edits stay within one; every edit removes a triangle, an edit without
            // one would get a NaN bound and be rejected)
            double bound = removed.Count > 0 ? maxLength_of(Mesh.GetTriangle(removed[0]).a) : double.NaN;
            if (within_bound(proposed_drift(step), bound) == false)
                return false;
            // (read by try_collapse after an accept only: every path that returns true below sets it or has just cleared it, the Script one included)
            lastAcceptWasNeutral = false;
            if (Script != null)
                return true;
            // (for tests: a proposal within the bound that arrives after the limit; none with the stop)
            if (EvaluationLimitReached)
                ProposalsPastTheLimit++;
            if (++evaluations > maxEvaluations || pairTests > pairBudget) {
                if (EvaluationLimitReached == false)
                    StoppedByPairTests = pairTests > pairBudget;
                EvaluationLimitReached = true;
                return false;
            }
            int saveV = movedV, saveV2 = movedV2;
            Vector3d savePos = movedPos, savePos2 = movedPos2;
            // (SharedPositionsTouch: a vertex moved onto other vertices would touch them uncounted; the two vertices of a joint move
            // onto one position would touch each other)
            List<int> there;
            if (atPosition != null && saveV >= 0 && savePos != Mesh.GetVertex(saveV) && atPosition.TryGetValue(key(savePos), out there))
                foreach (int u in there)
                    if (u != saveV && u != saveV2 && u != vanishing)
                        return false;
            if (atPosition != null && saveV2 >= 0 && savePos2 != Mesh.GetVertex(saveV2) && atPosition.TryGetValue(key(savePos2), out there))
                foreach (int u in there)
                    if (u != saveV && u != saveV2)
                        return false;
            if (saveV2 >= 0 && key(savePos) == key(savePos2))
                return false;
            // the cheap tests first: degenerate triangles and orientation, then the intersections
            movedV = movedV2 = -1;
            int oldI = 0, oldB = 0;
            var oldCross = new Vector3d[removed.Count];
            Vector3d crossSum = Vector3d.Zero;
            for (int i = 0; i < removed.Count; ++i) {
                Index3i t = Mesh.GetTriangle(removed[i]);
                Triangle3d T = triangle(t);
                oldCross[i] = (T.V1 - T.V0).Cross(T.V2 - T.V0);
                if (is_bad(t))
                    oldB++;
                // (slivers just above the degenerate area, and triangles not higher than twice the displacement
                // of the edit, may turn over: tiny folds, intersections are checked)
                double longest = Math.Max(T.V0.Distance(T.V1), Math.Max(T.V1.Distance(T.V2), T.V2.Distance(T.V0)));
                // (a joint move: the displacement of this triangle is that of its own moved corners, not the larger of the two moves)
                double own = saveV2 < 0 ? displacement : own_displacement(t, saveV, savePos, saveV2, savePos2);
                if (oldCross[i].Length < 2 * OrientedArea * sizeArea_of(t.a) || oldCross[i].Length <= 2 * own * longest)
                    oldCross[i] = Vector3d.Zero;
                else
                    crossSum += oldCross[i];
            }
            movedV = saveV; movedPos = savePos; movedV2 = saveV2; movedPos2 = savePos2;
            int newI = 0, newB = 0;
            var tris = new Triangle3d[added.Count];
            var degen = new bool[added.Count];
            for (int i = 0; i < added.Count; ++i) {
                Index3i t = added[i];
                tris[i] = triangle(t);
                Vector3d cross = (tris[i].V1 - tris[i].V0).Cross(tris[i].V2 - tris[i].V0);
                // the replaced triangle's orientation (unless it is a sliver), for flips that of both
                Vector3d reference = (addedFrom[i] >= 0) ? oldCross[addedFrom[i]] : crossSum;
                if (cross.Dot(reference) <= 0 && reference != Vector3d.Zero)
                    return false;
                if (is_bad(t))
                    newB++;
                degen[i] = ExactTriangleIntersection.IsDegenerate(ref tris[i]);
                if (newB > oldB)
                    return false;
            }

            movedV = movedV2 = -1;
            var removedSet = new HashSet<int>(removed);
            // (the same triangles were evaluated for the last proposal, eg a move by another distance: the same count)
            bool cached = version == cacheVersion && removed.Count == cacheRemoved.Count;
            for (int i = 0; cached && i < removed.Count; ++i)
                cached = removed[i] == cacheRemoved[i];
            if (cached)
                oldI = cacheOldI;
            for (int i = 0; cached == false && i < removed.Count; ++i) {
                int r = removed[i];
                Index3i t = Mesh.GetTriangle(r);
                Triangle3d T = triangle(t);
                if (ExactTriangleIntersection.IsDegenerate(ref T))
                    continue;
                near(box(t), scratch);
                pairTests += scratch.Count;
                foreach (int x in scratch) {
                    if (x == r || (removedSet.Contains(x) && x < r))
                        continue;
                    Index3i u = Mesh.GetTriangle(x);
                    Triangle3d U = triangle(u);
                    if (ExactTriangleIntersection.IsDegenerate(ref U) == false && intersects(t, ref T, u, ref U))
                        oldI++;
                }
            }
            cacheVersion = version; cacheOldI = oldI;
            cacheRemoved.Clear(); cacheRemoved.AddRange(removed);
            movedV = saveV; movedPos = savePos; movedV2 = saveV2; movedPos2 = savePos2;
            // (with as many degenerate triangles as before, it must remove an intersection)
            // (the final stage: a contraction that keeps the counts, AcceptNeutralContractionsInStage; the checks above and below already
            // reject every edit with more degenerate triangles or more intersections than before)
            bool neutral = AcceptNeutralContractionsInStage && followRuleLocks && vanishing >= 0;
            if (newB == oldB && oldI == 0 && removesContact == false && neutral == false)
                return false;
            for (int i = 0; i < added.Count; ++i) {
                if (degen[i])
                    continue;
                Index3i t = added[i];
                near(box(t), scratch);
                pairTests += scratch.Count;
                foreach (int x in scratch) {
                    if (removedSet.Contains(x))
                        continue;
                    Index3i u = Mesh.GetTriangle(x);
                    // (the moved vertex's triangles are all removed: u has the current geometry)
                    Triangle3d U = triangle(u);
                    if (ExactTriangleIntersection.IsDegenerate(ref U) == false && intersects(t, ref tris[i], u, ref U))
                        if (++newI > oldI) return false;
                }
                for (int j = i + 1; j < added.Count; ++j)
                    if (degen[j] == false && intersects(t, ref tris[i], added[j], ref tris[j]))
                        if (++newI > oldI) return false;
            }
            // (an edit that removes a contact may keep the counts)
            bool better = newI + newB < oldI + oldB;
            lastAcceptWasNeutral = better == false && neutral && removesContact == false && newI + newB <= oldI + oldB;
            return better || ((removesContact || neutral) && newI + newB <= oldI + oldB);
        }

        // how far the corners of triangle t that are u (to pu) or w (to pw) move: a joint move turns a triangle over only as far as its own
        // corners move
        internal double own_displacement(Index3i t, int u, Vector3d pu, int w, Vector3d pw)
        {
            double d = 0;
            for (int k = 0; k < 3; ++k) {
                if (t[k] == u) d = Math.Max(d, pu.Distance(Mesh.GetVertex(u)));
                if (t[k] == w) d = Math.Max(d, pw.Distance(Mesh.GetVertex(w)));
            }
            return d;
        }

        // the edits of Script (for tests), then the check of every bound in check mode
        void run_script()
        {
            ScriptAccepted.Clear();
            foreach (ScriptEdit e in Script) {
                bool ok;
                switch (e.Kind) {
                    case ScriptKind.Collapse: ok = try_collapse(e.A, e.B, e.P); break;
                    case ScriptKind.Move: ok = try_move(e.A, e.P); break;
                    case ScriptKind.MovePair: ok = try_move_pair(e.A, e.P, e.B, e.Q); break;
                    case ScriptKind.Flip: ok = try_flip(Mesh.FindEdge(e.A, e.B)); break;
                    default: ok = try_remove_vertex(e.A); break;
                }
                ScriptAccepted.Add(ok);
            }
            if (check)
                check_all_bounds();
        }

        // list ghost g at v (a ghost is listed once at each distinct vertex it lies on)
        void ghost_add(int v, Ghost g)
        {
            List<Ghost> list;
            if (ghostsAt.TryGetValue(v, out list) == false)
                ghostsAt[v] = list = new List<Ghost>();
            list.Add(g);
        }

        // list a new ghost at each distinct vertex it lies on
        void ghost_list(Ghost g)
        {
            ghost_add(g.at.a, g);
            if (g.at.b != g.at.a)
                ghost_add(g.at.b, g);
            if (g.at.c != g.at.a && g.at.c != g.at.b)
                ghost_add(g.at.c, g);
        }

        // take a lost ghost off the lists of its vertices
        void ghost_unlist(Ghost g)
        {
            List<Ghost> list;
            for (int k = 0; k < 3; ++k)
                if (ghostsAt.TryGetValue(g.at[k], out list))
                    list.Remove(g);
        }

        // the record of triangle t: its corners now, with the carried bound carry
        void set_reference(int t, double carry)
        {
            if (t >= refCarry.Length) {
                int n = Math.Max(2 * refCarry.Length, t + 1);
                Array.Resize(ref refCarry, n);
                Array.Resize(ref refAnchor, 3 * n);
            }
            Index3i tv = Mesh.GetTriangle(t);
            refAnchor[3 * t] = Mesh.GetVertex(tv.a); refAnchor[3 * t + 1] = Mesh.GetVertex(tv.b); refAnchor[3 * t + 2] = Mesh.GetVertex(tv.c);
            refCarry[t] = carry;
        }

        // the records of the triangles (anchors and carried bounds), to put back if an edit is undone
        KeyValuePair<Vector3d[], double>[] save_references(List<int> tids)
        {
            var saved = new KeyValuePair<Vector3d[], double>[tids.Count];
            for (int i = 0; i < tids.Count; ++i) {
                int t = tids[i];
                saved[i] = new KeyValuePair<Vector3d[], double>(new[] { refAnchor[3 * t], refAnchor[3 * t + 1], refAnchor[3 * t + 2] }, refCarry[t]);
            }
            return saved;
        }

        // triangle t, appended again with its old corners in their old order, gets its record back
        void restore_reference(int t, KeyValuePair<Vector3d[], double> saved)
        {
            set_reference(t, saved.Value);
            refAnchor[3 * t] = saved.Key[0]; refAnchor[3 * t + 1] = saved.Key[1]; refAnchor[3 * t + 2] = saved.Key[2];
        }

        // the proposed edit (improves) was applied. A displacement edit keeps every reference: the triangles keep their
        // ids and the order of their corners through the contraction; the collapsed triangles become ghosts, and the
        // ghosts of the vanishing vertex are now at the kept one. Any other edit: the added triangles (their ids in
        // addedIds, set by the edit) get their corners now as anchors and the edit's drift as carried bound, and the
        // lost ghosts are dropped (their bound is part of that drift)
        void commit_drift()
        {
            if (editMoves) {
                if (check) {
                    for (int i = 0; i < added.Count; ++i) {
                        int t = removed[addedFrom[i]];
                        if (Mesh.IsTriangle(t) == false || Mesh.GetTriangle(t) != added[i])
                            throw new InvalidOperationException("MeshRoundingRepair check: triangle " + t + " did not keep its corners' order, " + added[i]);
                    }
                }
                List<Ghost> list;
                if (editGone >= 0 && ghostsAt.TryGetValue(editGone, out list)) {
                    // (the ghosts at both vertices are listed at both; the shorter list goes into the longer one)
                    var shared = new HashSet<Ghost>();
                    foreach (Ghost g in list) {
                        if (g.at.a == editKept || g.at.b == editKept || g.at.c == editKept)
                            shared.Add(g);
                        g.at = new Index3i(g.at.a == editGone ? editKept : g.at.a, g.at.b == editGone ? editKept : g.at.b, g.at.c == editGone ? editKept : g.at.c);
                    }
                    List<Ghost> keptList;
                    if (ghostsAt.TryGetValue(editKept, out keptList) == false)
                        ghostsAt[editKept] = list;
                    else if (list.Count > keptList.Count) {
                        foreach (Ghost g in keptList)
                            if (shared.Contains(g) == false)
                                list.Add(g);
                        ghostsAt[editKept] = list;
                    } else
                        foreach (Ghost g in list)
                            if (shared.Contains(g) == false)
                                keptList.Add(g);
                    ghostsAt.Remove(editGone);
                }
                foreach (Ghost g in editGhosts) {
                    ghost_list(g);
                    GhostsMade++;
                }
                if (check) {
                    check_bounds(editKeptMoved);
                    check_ghosts(editKept);
                    if (editKept2 >= 0)
                        check_ghosts(editKept2);
                    if (editGone >= 0 && ghostsAt.ContainsKey(editGone))
                        throw new InvalidOperationException("MeshRoundingRepair check: ghosts left at the vanished vertex " + editGone);
                }
            } else {
                if (addedIds.Count != added.Count)
                    throw new InvalidOperationException("MeshRoundingRepair: the ids of the added triangles are not known");
                foreach (Ghost g in editLost) {
                    g.lost = true;
                    ghost_unlist(g);
                    GhostsLost++;
                }
                for (int i = 0; i < added.Count; ++i) {
                    int t = addedIds[i];
                    if (check && (Mesh.IsTriangle(t) == false || Mesh.GetTriangle(t) != added[i]))
                        throw new InvalidOperationException("MeshRoundingRepair check: the added triangle " + added[i] + " is not triangle " + t + " after the edit");
                    set_reference(t, editDrift);
                }
                if (check) {
                    // (every ghost at a vertex of the edit is still on a vertex or an edge of the mesh: a lost one
                    // that the proposal missed is caught here, also at a vertex the edit removed)
                    foreach (int v in editCorners)
                        check_ghosts(v);
                    foreach (Index3i tv in added)
                        for (int k = 0; k < 3; ++k)
                            check_ghosts(tv[k]);
                }
            }
            MaxDrift = Math.Max(MaxDrift, editDrift);
        }

        // (check mode) after a displacement edit: the bounds it changed, computed from the mesh, do not exceed its
        // drift: the triangles that kept their reference, and every triangle at the kept vertex if it moved, and every
        // ghost at the kept vertex
        void check_bounds(bool keptMoved)
        {
            var tids = new List<int>();
            for (int i = 0; i < added.Count; ++i)
                tids.Add(removed[addedFrom[i]]);
            if (keptMoved)
                tids.AddRange(Mesh.VtxTrianglesItr(editKept));
            if (keptMoved && editKept2 >= 0)
                tids.AddRange(Mesh.VtxTrianglesItr(editKept2));
            foreach (int t in tids) {
                Index3i tv = Mesh.GetTriangle(t);
                double b = triangle_bound(t, Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c));
                if (!(b <= editDrift))
                    throw new InvalidOperationException("MeshRoundingRepair check: the bound " + b + " of triangle " + t + " exceeds the edit's drift " + editDrift);
            }
            List<Ghost> list;
            foreach (int kept in new[] { editKept, editKept2 })
                if (kept >= 0 && ghostsAt.TryGetValue(kept, out list))
                    foreach (Ghost g in list)
                        if (!(ghost_bound(g, -1, -1, Vector3d.Zero) <= editDrift))
                            throw new InvalidOperationException("MeshRoundingRepair check: the bound of the ghost at " + g.at + " exceeds the edit's drift " + editDrift);
        }

        // (check mode) every ghost at v lies on a vertex or an edge of the mesh, v among its vertices, and is not lost
        void check_ghosts(int v)
        {
            List<Ghost> list;
            if (ghostsAt.TryGetValue(v, out list) == false)
                return;
            foreach (Ghost g in list) {
                int u = g.at.a, w = (g.at.b != u) ? g.at.b : g.at.c;
                if (g.lost || (u != v && w != v) || (g.at.c != u && g.at.c != w) || Mesh.IsVertex(u) == false || Mesh.IsVertex(w) == false
                    || (u != w && Mesh.FindEdge(u, w) < 0))
                    throw new InvalidOperationException("MeshRoundingRepair check: the ghost at " + g.at + " is not on a vertex or an edge of the mesh");
            }
        }

        // (check mode, after the edits) every bound of a triangle and of a ghost, recomputed from the mesh, is at most
        // MaxDrift, and every ghost lies on a vertex or an edge of the mesh
        void check_all_bounds()
        {
            foreach (int t in Mesh.TriangleIndices()) {
                Index3i tv = Mesh.GetTriangle(t);
                double b = triangle_bound(t, Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c));
                if (!(b <= MaxDrift))
                    throw new InvalidOperationException("MeshRoundingRepair check: the bound " + b + " of triangle " + t + " exceeds MaxDrift " + MaxDrift);
            }
            foreach (KeyValuePair<int, List<Ghost>> e in ghostsAt) {
                check_ghosts(e.Key);
                foreach (Ghost g in e.Value)
                    if (!(ghost_bound(g, -1, -1, Vector3d.Zero) <= MaxDrift))
                        throw new InvalidOperationException("MeshRoundingRepair check: the bound of the ghost at " + g.at + " exceeds MaxDrift " + MaxDrift);
            }
        }

        // are a, b, c, d in one plane with the segments a-b and c-d crossing properly (exact): then (a, b, c), (b, a, d)
        // and (c, d, b), (d, c, a) cover the same convex quad
        static bool flat_convex(Vector3d a, Vector3d b, Vector3d c, Vector3d d)
        {
            if (ExactPredicates.Orient3d(a, b, c, d) != 0)
                return false;
            for (int k = 0; k < 3; ++k) {
                Vector2d a2 = drop(a, k), b2 = drop(b, k), c2 = drop(c, k), d2 = drop(d, k);
                int o1 = ExactPredicates.Orient2d(a2, b2, c2), o2 = ExactPredicates.Orient2d(a2, b2, d2);
                int o3 = ExactPredicates.Orient2d(c2, d2, a2), o4 = ExactPredicates.Orient2d(c2, d2, b2);
                if (o1 == 0 && o2 == 0 && o3 == 0 && o4 == 0)
                    continue;       // (this projection maps the plane to a line)
                return o1 * o2 < 0 && o3 * o4 < 0;
            }
            return false;
        }

        static Vector2d drop(Vector3d v, int axis)
        {
            return (axis == 0) ? new Vector2d(v.y, v.z) : (axis == 1) ? new Vector2d(v.z, v.x) : new Vector2d(v.x, v.y);
        }

        // distance of the segments p0-p1 and q0-q1 (Ericson, Real-Time Collision Detection, 5.1.9; either may have zero
        // length)
        static double segments_distance(Vector3d p0, Vector3d p1, Vector3d q0, Vector3d q1)
        {
            Vector3d d1 = p1 - p0, d2 = q1 - q0, r = p0 - q0;
            double a = d1.LengthSquared, e = d2.LengthSquared, f = d2.Dot(r);
            double s, t;
            if (a <= 0 && e <= 0) {
                s = t = 0;
            } else if (a <= 0) {
                s = 0;
                t = MathUtil.Clamp(f / e, 0, 1);
            } else {
                double c = d1.Dot(r);
                if (e <= 0) {
                    t = 0;
                    s = MathUtil.Clamp(-c / a, 0, 1);
                } else {
                    double b = d1.Dot(d2), denom = a * e - b * b;
                    s = (denom > 0) ? MathUtil.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                    t = (b * s + f) / e;
                    if (t < 0) {
                        t = 0;
                        s = MathUtil.Clamp(-c / a, 0, 1);
                    } else if (t > 1) {
                        t = 1;
                        s = MathUtil.Clamp((b - c) / a, 0, 1);
                    }
                }
            }
            // (any pair of points on the segments bounds the distance from above; these are the nearest up to rounding)
            return (p0 + s * d1).Distance(q0 + t * d2);
        }

        // distance of p to the segment a-b
        static double segment_distance(Vector3d p, Vector3d a, Vector3d b)
        {
            Vector3d ab = b - a;
            double l2 = ab.LengthSquared;
            double t = (l2 > 0) ? MathUtil.Clamp((p - a).Dot(ab) / l2, 0, 1) : 0;
            return p.Distance(a + t * ab);
        }

        // an upper bound of the distance of p to the triangle (a, b, c): to its nearest edge
        static double triangle_distance_bound(Vector3d p, Vector3d a, Vector3d b, Vector3d c)
        {
            return Math.Min(segment_distance(p, a, b), Math.Min(segment_distance(p, b, c), segment_distance(p, c, a)));
        }

        // (where the coordinates are coarse only with FixedWhereCoarse)
        bool is_fixed(int v)
        {
            return (coarse_at(v) == false || FixedWhereCoarse) && FixedVertexF != null && FixedVertexF(v);
        }

        // contracting edge eid = (a, b), b kept at p, keeps the boundary curve (see class comment): a boundary
        // vertex keeps its coordinates and vanishes only along a boundary edge, no edge between two boundary
        // vertices across the interior, no bowties
        bool collapse_keeps_boundary(int a, int b, int eid, Vector3d p)
        {
            if (Mesh.IsBowtieVertex(a) || Mesh.IsBowtieVertex(b))
                return false;
            if (Mesh.IsBoundaryVertex(b) && p != Mesh.GetVertex(b))
                return false;
            return Mesh.IsBoundaryEdge(eid) || Mesh.IsBoundaryVertex(a) == false;
        }

        // contract edge (a, b): b is kept, at position p
        [MethodImpl(JitHints.Optimize)]
        bool try_collapse(int a, int b, Vector3d p)
        {
            int eid = Mesh.FindEdge(a, b);
            if (stopped || eid < 0 || collapse_keeps_boundary(a, b, eid, p) == false)
                return false;
            if (FixedHard && (hard_fixed(a) || (hard_fixed(b) && p != Mesh.GetVertex(b))))
                return false;
            bool lockedEdge = has_locks && locked(a, b);
            if (lockedEdge && AllowLockedContraction == false)
                return false;
            // (a rule-locked edge at a moves with the contraction to b: it must be locked there as well, else it would be lost;
            // in the final stage of RuleLocksFollow a lock of RuleLockedEdges moves with it instead)
            if (LockedEdgeF != null || RuleLockedEdges != null) {
                foreach (int x in Mesh.VtxVerticesItr(a)) {
                    if (x == b || rule_locked(a, x) == false)
                        continue;
                    bool follows = followRuleLocks && RuleLockedEdges.Contains(LockedKey(a, x)) && (LockedEdgeF == null || LockedEdgeF(a, x) == false);
                    if (follows == false && rule_locked(b, x) == false && (LockedEdges == null || LockedEdges.Contains(LockedKey(b, x)) == false))
                        return false;
                }
            }
            bool setLocked = LockedEdges != null && LockedEdges.Contains(LockedKey(a, b));
            begin_edit();
            foreach (int t in Mesh.VtxTrianglesItr(a)) {
                removed.Add(t);
                Index3i tv = Mesh.GetTriangle(t);
                if (tv.a == b || tv.b == b || tv.c == b)
                    continue;
                added.Add(new Index3i(tv.a == a ? b : tv.a, tv.b == a ? b : tv.b, tv.c == a ? b : tv.c));
                addedFrom.Add(removed.Count - 1);
            }
            if (p != Mesh.GetVertex(b)) {
                foreach (int t in Mesh.VtxTrianglesItr(b)) {
                    Index3i tv = Mesh.GetTriangle(t);
                    if (tv.a == a || tv.b == a || tv.c == a)
                        continue;
                    removed.Add(t);
                    added.Add(tv);
                    addedFrom.Add(removed.Count - 1);
                }
            }
            movedV = b; movedPos = p; vanishing = a;
            bool ok = improves(Math.Max(p.Distance(Mesh.GetVertex(a)), p.Distance(Mesh.GetVertex(b))));
            movedV = -1;
            if (ok == false)
                return false;
            Vector3d pa = Mesh.GetVertex(a);
            DMesh3.EdgeCollapseInfo info;
            // (the triangles of a: removed or moved to b)
            foreach (int t in Mesh.VtxTrianglesItr(a))
                pairsStale.Add(t);
            // (the locks at a move to b; a locked edge that is contracted is gone)
            List<int> lockedAtA = null;
            if (LockedEdges != null && LockedEdges.Count > 0) {
                foreach (int x in Mesh.VtxVerticesItr(a))
                    if (x != b && LockedEdges.Contains(LockedKey(a, x))) (lockedAtA ?? (lockedAtA = new List<int>())).Add(x);
            }
            List<int> ruleLockedAtA = null;
            if (followRuleLocks) {
                foreach (int x in Mesh.VtxVerticesItr(a))
                    if (x != b && RuleLockedEdges.Contains(LockedKey(a, x))) (ruleLockedAtA ?? (ruleLockedAtA = new List<int>())).Add(x);
            }
            if (Mesh.CollapseEdge(b, a, out info) != MeshResult.Ok)
                return false;
            if (ruleLockedAtA != null) {
                if (RuleLockedEdges.Contains(LockedKey(a, b)) == false) {
                    if (FixedVertexF != null && FixedVertexF(b)) RuleLocksReroutedThroughFixed++;
                    else RuleLocksReroutedThroughOther++;
                }
                foreach (int x in ruleLockedAtA) {
                    RuleLockedEdges.Remove(LockedKey(a, x));
                    RuleLockedEdges.Add(LockedKey(b, x));
                }
            }
            if (lockedAtA != null) {
                foreach (int x in lockedAtA) {
                    LockedEdges.Remove(LockedKey(a, x));
                    LockedEdges.Add(LockedKey(b, x));
                }
            }
            if (lockedEdge) {
                LockedEdges?.Remove(LockedKey(a, b));
                if (followRuleLocks) RuleLockedEdges.Remove(LockedKey(a, b));
                if (setLocked) LockedContractions++;
                else RuleLockedContractions++;
            }
            if (atPosition != null)
                position_remove(a, pa);
            set_vertex(b, p);
            foreach (int t in Mesh.VtxTrianglesItr(b))
                mark_dirty(t);
            touched.Add(b);
            commit_drift();
            Collapses++;
            if (lastAcceptWasNeutral)
                NeutralContractions++;
            return true;
        }

        bool try_flip(int eid)
        {
            if (stopped || Mesh.IsEdge(eid) == false || Mesh.IsBoundaryEdge(eid))
                return false;
            // as DMesh3.FlipEdge: edge a -> b in t0 = (a, b, c), t1 has d; afterwards t0 = (c, d, b), t1 = (d, c, a)
            Index2i ev = Mesh.GetEdgeV(eid), et = Mesh.GetEdgeT(eid);
            int a = ev.a, b = ev.b;
            int[] t0v = Mesh.GetTriangle(et.a).array, t1v = Mesh.GetTriangle(et.b).array;
            int c = IndexUtil.orient_tri_edge_and_find_other_vtx(ref a, ref b, t0v);
            int d = IndexUtil.find_tri_other_vtx(a, b, t1v);
            if (c < 0 || d < 0 || Mesh.FindEdge(c, d) >= 0)
                return false;
            if (has_locks && locked(a, b))
                return false;
            begin_edit();
            removed.Add(et.a); removed.Add(et.b);
            added.Add(new Index3i(c, d, b)); addedFrom.Add(-1);
            added.Add(new Index3i(d, c, a)); addedFrom.Add(-1);
            // how far the surface moves, the smallest of three bounds. (1) Let p on a-b and q on c-d be their nearest
            // points; with c and d moved by p - q, the segment c-d meets a-b at p (on both closed segments), so the
            // four points lie in one plane and both pairs of triangles cover the same convex quad (or triangle): twice
            // the distance of the segments. (2) A point of (c, d, b) or (d, c, a) with c replaced by its nearest point
            // in (a, b, d) lies in it: the new triangles are within the distance of c to (a, b, d) of the old ones; the
            // old ones within the distance of a to (c, d, b) or of b to (d, c, a) of the new ones, by the same
            // argument. (3) A convex quad in one plane (exact: coplanar, the diagonals cross properly): the same set, 0
            Vector3d pa = pos(a), pb = pos(b), pc = pos(c), pd = pos(d);
            double crossing = 2 * segments_distance(pa, pb, pc, pd);
            double general = Math.Max(Math.Min(triangle_distance_bound(pc, pa, pb, pd), triangle_distance_bound(pd, pa, pb, pc)),
                Math.Min(triangle_distance_bound(pa, pc, pd, pb), triangle_distance_bound(pb, pd, pc, pa)));
            double surface = Math.Min(crossing, general);
            if (surface > 0 && flat_convex(pa, pb, pc, pd))
                surface = 0;
            if (improves(0, surface, true) == false)
                return false;
            DMesh3.EdgeFlipInfo info;
            if (Mesh.FlipEdge(eid, out info) != MeshResult.Ok)
                return false;
            mark_dirty(et.a); mark_dirty(et.b);
            touched.Add(a); touched.Add(b);
            // (FlipEdge keeps the two ids: t0 = (c, d, b), t1 = (d, c, a))
            addedIds.Add(et.a); addedIds.Add(et.b);
            commit_drift();
            Flips++;
            return true;
        }

        // the triangle across edge (u, v) from t, or -1
        int across(int t, int u, int v)
        {
            int eid = Mesh.FindEdge(u, v);
            if (eid < 0) return -1;
            Index2i et = Mesh.GetEdgeT(eid);
            return (et.a == t) ? et.b : (et.b == t) ? et.a : -1;
        }

        // two caps on both sides of edge (a, b), T = (a, b, c) and U = (b, a, d), whose apexes lie between a and b
        // (a flip gives two caps again): T and U removed, and the edges of their neighbours that run along
        // the segment split at the other apex, so that the two sides are zipped together. With the order a, c,
        // d, b along the edge: N1 = (c, b, x) across (b, c) becomes (c, d, x), (d, b, x); N2 = (d, a, y) across
        // (a, d) becomes (d, c, y), (c, a, y).
        [MethodImpl(JitHints.Optimize)]
        bool try_zip(int eid)
        {
            if (stopped || Mesh.IsEdge(eid) == false || Mesh.IsBoundaryEdge(eid))
                return false;
            Index2i ev = Mesh.GetEdgeV(eid), et = Mesh.GetEdgeT(eid);
            int a = ev.a, b = ev.b;
            int tT = et.a, tU = et.b;
            int c = IndexUtil.orient_tri_edge_and_find_other_vtx(ref a, ref b, Mesh.GetTriangle(tT).array);
            int d = IndexUtil.find_tri_other_vtx(a, b, Mesh.GetTriangle(tU).array);
            if (c < 0 || d < 0 || c == d || Mesh.FindEdge(c, d) >= 0)
                return false;
            if (has_locks && (triangle_locked(tT) || triangle_locked(tU)))
                return false;
            Vector3d pa = pos(a), ab = pos(b) - pa;
            double sc = (pos(c) - pa).Dot(ab) / ab.LengthSquared, sd = (pos(d) - pa).Dot(ab) / ab.LengthSquared;
            if (!(sc > 0 && sc < 1 && sd > 0 && sd < 1) || sc == sd)
                return false;
            int n1, n2, x, y;
            begin_edit();
            removed.Add(tT); removed.Add(tU);
            if (sc < sd) {
                n1 = across(tT, b, c); n2 = across(tU, a, d);
                if (n1 < 0 || n2 < 0) return false;
                x = IndexUtil.find_tri_other_vtx(b, c, Mesh.GetTriangle(n1).array);
                y = IndexUtil.find_tri_other_vtx(a, d, Mesh.GetTriangle(n2).array);
                added.Add(new Index3i(c, d, x)); added.Add(new Index3i(d, b, x));
                added.Add(new Index3i(d, c, y)); added.Add(new Index3i(c, a, y));
            } else {
                // order a, d, c, b: N1 = (a, c, x) across (c, a) becomes (a, d, x), (d, c, x); N2 = (b, d, y) across
                // (d, b) becomes (b, c, y), (c, d, y)
                n1 = across(tT, c, a); n2 = across(tU, d, b);
                if (n1 < 0 || n2 < 0) return false;
                x = IndexUtil.find_tri_other_vtx(c, a, Mesh.GetTriangle(n1).array);
                y = IndexUtil.find_tri_other_vtx(d, b, Mesh.GetTriangle(n2).array);
                added.Add(new Index3i(a, d, x)); added.Add(new Index3i(d, c, x));
                added.Add(new Index3i(b, c, y)); added.Add(new Index3i(c, d, y));
            }
            if (n1 == n2 || n1 == tU || n2 == tT || x < 0 || y < 0 || x == d || y == c || x == y)
                return false;
            removed.Add(n1); removed.Add(n2);
            for (int k = 0; k < 4; ++k)
                addedFrom.Add(k < 2 ? 2 : 3);
            // (the new edges must not exist yet: (d, x), (c, y))
            if (Mesh.FindEdge(d, x) >= 0 || Mesh.FindEdge(c, y) >= 0)
                return false;
            // how far the surface moves: with c and d moved onto the segment a-b, the old and the new triangles cover
            // the same set, so at most twice the larger distance of c, d to the segment
            double surface = 2 * Math.Max(segment_distance(pos(c), pa, pos(b)), segment_distance(pos(d), pa, pos(b)));
            if (improves(0, surface, true) == false)
                return false;
            var old = new List<Index3i>();
            var references = save_references(removed);
            foreach (int t in removed) {
                old.Add(Mesh.GetTriangle(t));
                remove_triangle(t);
            }
            var tids = new List<int>();
            foreach (Index3i t in added) {
                int tid = Mesh.AppendTriangle(t.a, t.b, t.c);
                if (tid < 0) {
                    // (not expected: the checks above keep the mesh manifold) undone, the old triangles with their
                    // references
                    foreach (int u in tids)
                        remove_triangle(u);
                    for (int j = 0; j < old.Count; ++j) {
                        int back = Mesh.AppendTriangle(old[j].a, old[j].b, old[j].c);
                        mark_dirty(back);
                        if (back >= 0)
                            restore_reference(back, references[j]);
                    }
                    return false;
                }
                tids.Add(tid);
                mark_dirty(tid);
            }
            touched.Add(c); touched.Add(d);
            addedIds.AddRange(tids);
            commit_drift();
            Zips++;
            return true;
        }

        // a strip: the degenerate triangles and slivers (below OrientedArea times the degenerate area) connected to t0
        // across edges (at most MaxStripTriangles; or a part of them, see below), a disk whose
        // boundary is one simple loop, all of its vertices between the two loop vertices farthest apart (e0, e1) along
        // the segment between them, and the loop strictly monotone along it on both sides (the two chains from e0 to
        // e1). A flip gives slivers again, as for the zip of two caps, which this generalizes: the strip is removed and
        // the triangles outside it along both chains are split at the vertices of the other chain, so that both sides
        // share one chain, the vertices of both in their order along the segment; the strip's inner vertices are
        // removed. Each outer triangle (r, p, x) across the loop edge (p, r) becomes (s1, p, x), (s2, s1, x), ...,
        // (r, sm, x), with s1..sm the merged chain's vertices between p and r.
        [MethodImpl(JitHints.Optimize)]
        bool try_strip(int t0)
        {
            // first along the line of t0's longest edge (its vertices within maxLength / 2 of it: a strip that branches
            // is no disk with a monotone boundary, its branches are), then in all directions
            Index3i tv = Mesh.GetTriangle(t0);
            int kl = 0;
            for (int k = 1; k < 3; ++k)
                if (pos(tv[k]).DistanceSquared(pos(tv[(k + 1) % 3])) > pos(tv[kl]).DistanceSquared(pos(tv[(kl + 1) % 3])))
                    kl = k;
            Vector3d l0 = pos(tv[kl]), l1 = pos(tv[(kl + 1) % 3]);
            // (every proposal counts, also those that fail before they are evaluated: at most MaxStripProposals per
            // degenerate triangle, so the cost stays linear in MaxStripTriangles)
            int tried = 0;
            if (EvaluationLimitReached)
                return false;
            foreach (bool alongLine in new[] { true, false }) {
                List<int> strip = strip_around(t0, alongLine ? l0 : Vector3d.Zero, alongLine ? l1 : Vector3d.Zero, alongLine);
                if (strip == null)
                    return false;
                // the largest part of it (in breadth first order) that can be zipped
                for (int m = strip.Count; m >= 2 && tried < MaxStripProposals; --m) {
                    tried++;
                    if (zip_strip(strip.GetRange(0, m), out bool undone))
                        return true;
                    // (an undone edit gives the restored triangles new ids: the strip's ids are stale)
                    if (undone || EvaluationLimitReached)
                        return false;
                }
            }
            return false;
        }

        // the degenerate triangles and slivers connected to t0 across edges, breadth first (at most MaxStripTriangles;
        // alongLine: only those with their vertices within maxLength / 2 of the line through l0 and l1); null if one is
        // at the boundary
        [MethodImpl(JitHints.Optimize)]
        List<int> strip_around(int t0, Vector3d l0, Vector3d l1, bool alongLine)
        {
            // (the direction not normalized: Normalized has an absolute threshold, which would depend on the scale)
            Vector3d dir = l1 - l0;
            double len2 = dir.LengthSquared;
            Index3i t0v = Mesh.GetTriangle(t0);
            double half = 0.5 * maxLength_of(t0v.a), eps = areaEps_of(t0v.a);
            Func<int, bool> near = (v) => {
                Vector3d d = pos(v) - l0;
                return len2 > 0 && (d - (d.Dot(dir) / len2) * dir).Length <= half;
            };
            var strip = new List<int> { t0 };
            var inStrip = new HashSet<int> { t0 };
            for (int i = 0; i < strip.Count && strip.Count < MaxStripTriangles; ++i) {
                Index3i te = Mesh.GetTriEdges(strip[i]);
                for (int k = 0; k < 3 && strip.Count < MaxStripTriangles; ++k) {
                    Index2i et = Mesh.GetEdgeT(te[k]);
                    if (et.b == DMesh3.InvalidID)
                        return null;
                    int nb = (et.a == strip[i]) ? et.b : et.a;
                    // (slivers just above the degenerate area too: a flip of a cap onto one gives a degenerate triangle)
                    if (inStrip.Contains(nb) || (area(nb) >= OrientedArea * eps && is_bad(nb) == false))
                        continue;
                    if (alongLine) {
                        Index3i nv = Mesh.GetTriangle(nb);
                        if (near(nv.a) == false || near(nv.b) == false || near(nv.c) == false)
                            continue;
                    }
                    strip.Add(nb); inStrip.Add(nb);
                }
            }
            return strip;
        }

        // zip the strip (see try_strip) if it is a disk with a monotone boundary and the edit improves
        [MethodImpl(JitHints.Optimize)]
        bool zip_strip(List<int> strip, out bool undone)
        {
            undone = false;
            // (a strip zip removes vertices and edges of its triangles: not where one is fixed hard or locked)
            if (FixedHard || has_locks) {
                foreach (int t in strip) {
                    Index3i stv = Mesh.GetTriangle(t);
                    if (triangle_locked(t) || hard_fixed(stv.a) || hard_fixed(stv.b) || hard_fixed(stv.c))
                        return false;
                }
            }
            var inStrip = new HashSet<int>(strip);
            // its boundary: the directed edges of the strip's triangles whose other side is outside it
            var next = new Dictionary<int, int>();
            var outer = new Dictionary<int, int>();     // the triangle across the loop edge from v to next[v]
            var verts = new HashSet<int>();
            int innerSides = 0;
            foreach (int t in strip) {
                Index3i tv = Mesh.GetTriangle(t);
                for (int k = 0; k < 3; ++k) {
                    int u = tv[k], v = tv[(k + 1) % 3];
                    verts.Add(u);
                    int nb = across(t, u, v);
                    if (nb < 0)
                        return false;
                    if (inStrip.Contains(nb)) {
                        innerSides++;
                        continue;
                    }
                    if (next.ContainsKey(u))
                        return false;   // (the boundary passes u twice)
                    next[u] = v;
                    outer[u] = nb;
                }
            }
            // a disk: one loop through all boundary vertices, and Euler characteristic 1
            int n = next.Count, start = int.MaxValue, steps = 0;
            foreach (int v in next.Keys)
                start = Math.Min(start, v);
            for (int v = start; ; ) {
                int nv;
                if (next.TryGetValue(v, out nv) == false || ++steps > n)
                    return false;
                v = nv;
                if (v == start)
                    break;
            }
            if (steps != n || verts.Count - (innerSides / 2 + n) + strip.Count != 1)
                return false;
            var loop = new List<int>(n);
            for (int v = start; loop.Count < n; v = next[v])
                loop.Add(v);
            // the ends: the loop vertices farthest apart
            int i0 = 0, i1 = 0;
            double far = -1;
            for (int i = 0; i < n; ++i)
                for (int j = i + 1; j < n; ++j) {
                    double dd = pos(loop[i]).DistanceSquared(pos(loop[j]));
                    if (dd > far) { far = dd; i0 = i; i1 = j; }
                }
            Vector3d e0 = pos(loop[i0]), dir = pos(loop[i1]) - e0;
            double len2 = dir.LengthSquared;
            if (!(len2 > 0))
                return false;
            var param = new Dictionary<int, double>();
            // every vertex between the ends along the segment; w: the largest distance to the line through them
            double w = 0;
            // (relative to e0, which is exact for nearby points: e0 + s dir would carry the rounding error of the
            // coordinates' size into w)
            foreach (int v in verts) {
                Vector3d dv = pos(v) - e0;
                double s = dv.Dot(dir) / len2;
                if (!(s >= 0 && s <= 1))
                    return false;
                param[v] = s;
                w = Math.Max(w, (dv - s * dir).Length);
            }
            // both chains strictly monotone: from e0 to e1 along the loop, and against it
            var chainA = new List<int>();
            for (int i = i0; ; i = (i + 1) % n) {
                chainA.Add(loop[i]);
                if (i == i1) break;
            }
            var chainB = new List<int>();
            for (int i = i0; ; i = (i + n - 1) % n) {
                chainB.Add(loop[i]);
                if (i == i1) break;
            }
            for (int i = 1; i < chainA.Count; ++i)
                if (!(param[chainA[i]] > param[chainA[i - 1]]))
                    return false;
            for (int i = 1; i < chainB.Count; ++i)
                if (!(param[chainB[i]] > param[chainB[i - 1]]))
                    return false;
            // the merged chain, in the order along the segment (ties by id, so that it is deterministic)
            var merged = new List<int>(chainA);
            merged.AddRange(chainB.GetRange(1, chainB.Count - 2));
            merged.Sort((x, y) => { int c = param[x].CompareTo(param[y]); return c != 0 ? c : x.CompareTo(y); });
            var rank = new Dictionary<int, int>();
            for (int i = 0; i < merged.Count; ++i)
                rank[merged[i]] = i;
            // the edit: the strip and the outer triangles removed, the outer triangles split along the merged chain
            begin_edit();
            removed.AddRange(strip);
            var outerSet = new HashSet<int>();
            foreach (int p in loop) {
                int r = next[p], o = outer[p];
                int x = IndexUtil.find_tri_other_vtx(p, r, Mesh.GetTriangle(o).array);
                if (x < 0 || verts.Contains(x) || outerSet.Add(o) == false)
                    return false;
                removed.Add(o);
                int from = removed.Count - 1;
                int ip = rank[p], ir = rank[r], step = (ir > ip) ? 1 : -1;
                for (int i = ip; i != ir; i += step) {
                    added.Add(new Index3i(merged[i + step], merged[i], x));
                    addedFrom.Add(from);
                }
            }
            // manifold afterwards: every directed edge of the added triangles once, on an edge that no kept triangle
            // runs through in the same direction and at most one kept triangle uses
            var removedSet = new HashSet<int>(removed);
            var directed = new HashSet<Index2i>();
            foreach (Index3i t in added)
                for (int k = 0; k < 3; ++k) {
                    int u = t[k], v = t[(k + 1) % 3];
                    if (directed.Add(new Index2i(u, v)) == false)
                        return false;
                    int eid = Mesh.FindEdge(u, v);
                    if (eid < 0)
                        continue;
                    Index2i et = Mesh.GetEdgeT(eid);
                    int kept = 0;
                    foreach (int kt in new[] { et.a, et.b }) {
                        if (kt == DMesh3.InvalidID || removedSet.Contains(kt))
                            continue;
                        kept++;
                        if (runs(Mesh.GetTriangle(kt), u, v))
                            return false;
                    }
                    if (kept > 1)
                        return false;
                }
            // how far the surface moves: with every vertex of the strip moved onto the line through e0 and e1 (by at
            // most w, in their order along it), the strip is a segment covered by the merged chain, and each outer
            // triangle and its split cover the same set; so do the old and the new triangles: at most 2 w
            if (improves(0, 2 * w, true) == false)
                return false;
            // (the split triangles keep the group of the outer triangle they replace)
            var old = new List<Index3i>();
            var groups = new List<int>();
            var references = save_references(removed);
            foreach (int t in removed) {
                old.Add(Mesh.GetTriangle(t));
                groups.Add(Mesh.HasTriangleGroups ? Mesh.GetTriangleGroup(t) : -1);
                remove_triangle(t);
            }
            var tids = new List<int>();
            for (int i = 0; i < added.Count; ++i) {
                Index3i t = added[i];
                int tid = Mesh.AppendTriangle(t.a, t.b, t.c, groups[addedFrom[i]]);
                if (tid < 0) {
                    // (not expected: the checks above keep the mesh manifold) undone
                    foreach (int u in tids)
                        remove_triangle(u);
                    for (int j = 0; j < old.Count; ++j) {
                        int back = Mesh.AppendTriangle(old[j].a, old[j].b, old[j].c, groups[j]);
                        if (back >= 0) {
                            mark_dirty(back);
                            restore_reference(back, references[j]);
                        }
                    }
                    undone = true;
                    return false;
                }
                tids.Add(tid);
                mark_dirty(tid);
            }
            // the strip's inner vertices are left without triangles
            foreach (int v in verts)
                if (rank.ContainsKey(v) == false && Mesh.IsVertex(v) && Mesh.GetVtxEdgeCount(v) == 0) {
                    if (atPosition != null)
                        position_remove(v, Mesh.GetVertex(v));
                    Mesh.RemoveVertex(v, false, false);
                }
            foreach (int v in verts)
                touched.Add(v);
            addedIds.AddRange(tids);
            commit_drift();
            Zips++;
            StripZips++;
            return true;
        }

        // v / |v|, or 0 if v is 0 or not finite, computed as Vector3d.Normalize does (times 1 / |v|, so the bits are the
        // same where that one is above its threshold) but without the threshold: Normalized returns 0 below the absolute
        // MathUtil.Epsilon, which made the edits depend on the scale. Components below 1e-150 or above 1e150, whose
        // squares would underflow or overflow, are first scaled by an exact power of two. So 2^k v gives the same unit
        // vector as v, bit for bit
        internal static Vector3d unit(Vector3d v)
        {
            double m = Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)));
            if (!(m > 0 && m < double.PositiveInfinity))
                return Vector3d.Zero;
            if (m < 1e-150)
                v *= 4.149515568880993E+180;        // 2^600
            else if (m > 1e150)
                v *= 2.409919865102884E-181;        // 2^-600
            double l = v.Length;
            double inv = 1.0 / l;
            return new Vector3d(v.x * inv, v.y * inv, v.z * inv);
        }

        // the unit normal of a triangle as DMesh3.GetTriNormal computes it (MathUtil.Normal: the unit edges a-b and b-c,
        // their cross product made unit), with unit() instead of Normalize: the same bits where both are longer than
        // MathUtil.Epsilon, and no threshold below it
        Vector3d tri_normal(int tid)
        {
            Index3i t = Mesh.GetTriangle(tid);
            Vector3d a = Mesh.GetVertex(t.a), b = Mesh.GetVertex(t.b), c = Mesh.GetVertex(t.c);
            return unit(unit(b - a).Cross(unit(c - b)));
        }

        // the unit in the last place of x >= 0 (a power of two; the smallest subnormal for 0 and subnormals; NaN if not
        // finite)
        static double ulp(double x)
        {
            if (!(x < double.PositiveInfinity))
                return double.NaN;
            long bits = BitConverter.DoubleToInt64Bits(x);
            int e = (int)((bits >> 52) & 0x7FF);
            // (2^(e - 1075): a normal number for e > 52, else the subnormal with that one bit)
            return e > 52 ? BitConverter.Int64BitsToDouble((long)(e - 52) << 52)
                : e > 0 ? BitConverter.Int64BitsToDouble(1L << (e - 1)) : double.Epsilon;
        }

        // the positions with vertices of different exact points (PointIdF), each as its vertices in id order; in order
        // of their smallest vertex id (deterministic)
        List<List<int>> false_contacts()
        {
            var groups = new List<List<int>>();
            foreach (List<int> list in atPosition.Values) {
                if (list.Count < 2)
                    continue;
                int first = -1;
                bool differ = false;
                foreach (int v in list) {
                    int id = PointIdF(v);
                    if (id < 0) continue;
                    if (first < 0) first = id;
                    else if (id != first) differ = true;
                }
                if (differ) {
                    var g = new List<int>(list);
                    g.Sort();
                    groups.Add(g);
                }
            }
            groups.Sort((x, y) => x[0].CompareTo(y[0]));
            return groups;
        }

        // separate the contacts the rounding made: move one vertex of a contact off its position, towards the centroid
        // of its neighbours or along its normal (both ways), from a few units in the last place up to maxLength; a move
        // is applied if it adds neither an intersection nor a degenerate triangle (improves, as every edit), so the
        // vertex then meets the other sheet nowhere. Vertices that are not fixed first; a fixed vertex (FixedVertexF,
        // eg an input point) is moved only as a fallback, where no vertex of the contact that is not fixed could be
        // moved (its double is then no longer its exact point, by a few units in the last place: a contact counts as a
        // defect, a moved input point does not). Returns the moves applied
        int separate_false_contacts()
        {
            int moved = 0;
            // a vertex whose moves all failed is not tried again (a later move elsewhere rarely frees it, and each try
            // costs up to three directions per step)
            var failed = new HashSet<int>();
            for (bool again = true; again && EvaluationLimitReached == false; ) {
                again = false;
                foreach (List<int> g in false_contacts()) {
                    // the exact point with the most vertices here stays (where the solid touches itself, its vertices
                    // must keep sharing the position; ties: the point of the smallest vertex); of the others only a
                    // point with a single vertex here is moved, so no contact of one exact point is broken up (a point
                    // with several vertices here stays, and the position is counted as left)
                    var count = new Dictionary<int, int>();
                    foreach (int v in g) {
                        int c;
                        count.TryGetValue(PointIdF(v), out c);
                        count[PointIdF(v)] = c + 1;
                    }
                    int keep = PointIdF(g[0]);
                    foreach (int v in g)
                        if (count[PointIdF(v)] > count[keep]) keep = PointIdF(v);
                    var movable = new List<int>();
                    foreach (int v in g)
                        if (PointIdF(v) != keep && count[PointIdF(v)] == 1) movable.Add(v);
                    var order = new List<int>();
                    foreach (int v in movable) if (FixedVertexF == null || FixedVertexF(v) == false) order.Add(v);
                    foreach (int v in movable) if (FixedVertexF != null && FixedVertexF(v)) order.Add(v);
                    foreach (int v in order) {
                        if (failed.Contains(v) || Mesh.IsVertex(v) == false || Mesh.IsBoundaryVertex(v) || Mesh.GetVtxEdgeCount(v) == 0)
                            continue;
                        if (try_separate(v)) {
                            moved++;
                            again = true;
                            break;
                        }
                        failed.Add(v);
                    }
                }
            }
            return moved;
        }

        bool try_separate(int v)
        {
            Vector3d c = Mesh.GetVertex(v), ctr = Vector3d.Zero, n = Vector3d.Zero;
            int k = 0;
            foreach (int u in Mesh.VtxVerticesItr(v)) { ctr += Mesh.GetVertex(u); k++; }
            foreach (int t in Mesh.VtxTrianglesItr(v)) {
                Index3i tv = Mesh.GetTriangle(t);
                Vector3d a = Mesh.GetVertex(tv.a);
                n += (Mesh.GetVertex(tv.b) - a).Cross(Mesh.GetVertex(tv.c) - a);
            }
            var dirs = new List<Vector3d>();
            if (k > 0) dirs.Add(unit(ctr / k - c));
            dirs.Add(unit(n));
            dirs.Add(-unit(n));
            double largest = Math.Max(Math.Abs(c.x), Math.Max(Math.Abs(c.y), Math.Abs(c.z)));
            // the first step: a few units in the last place of the position; at the origin (no such unit) the unit of
            // the bound of v's component, as in fix_intersection (so the steps do not start in the subnormals)
            double bound = maxLength_of(v);
            double s0 = largest > 0 ? 4 * ulp(largest) : ulp(bound);
            if (!(s0 > 0 && s0 < double.PositiveInfinity))
                return false;
            for (double s = s0; s <= bound; s *= 4)
                foreach (Vector3d d in dirs) {
                    if (d == Vector3d.Zero)
                        continue;
                    if (try_move(v, c + s * d, removesContact: true))
                        return true;
                    if (EvaluationLimitReached)
                        return false;
                }
            return false;
        }

        // the contact pass (see Apply): per group of vertices at one position (in the order of their smallest id), the
        // first vertex of valence 3 whose removal improves; repeated while it removes some (at most once per vertex)
        [MethodImpl(JitHints.Optimize)]
        int remove_contact_vertices()
        {
            int removedNow = 0;
            for (bool again = true; again; ) {
                again = false;
                var groups = new List<List<int>>();
                foreach (List<int> list in atPosition.Values)
                    if (list.Count > 1) {
                        var g = new List<int>(list);
                        g.Sort();
                        groups.Add(g);
                    }
                groups.Sort((x, y) => x[0].CompareTo(y[0]));
                foreach (List<int> g in groups)
                    foreach (int u in g)
                        if (Mesh.IsVertex(u) && coarse_at(u) && try_remove_vertex(u)) {
                            removedNow++;
                            again = true;
                            break;
                        }
            }
            return removedNow;
        }

        // remove u, a vertex of valence 3 with the triangles (u, a, b), (u, b, c), (u, c, a), by the triangle (a, b, c).
        // How far the surface moves: with u moved to its nearest point q in (a, b, c), the three triangles tile (a, b, c)
        // (q in the closed triangle), so the old and the new triangles are within dist(u, (a, b, c)) of each other
        [MethodImpl(JitHints.Optimize)]
        bool try_remove_vertex(int u)
        {
            if (Mesh.GetVtxEdgeCount(u) != 3 || Mesh.IsBoundaryVertex(u) || EvaluationLimitReached)
                return false;
            if (hard_fixed(u))
                return false;
            if (has_locks) {
                foreach (int x in Mesh.VtxVerticesItr(u))
                    if (locked(u, x)) return false;
            }
            int[] fan = new int[3];
            int nf = 0;
            foreach (int t in Mesh.VtxTrianglesItr(u)) {
                if (nf == 3) return false;
                fan[nf++] = t;
            }
            if (nf != 3)
                return false;
            // the ring a, b, c in the orientation of the fan
            Index3i t0 = Mesh.GetTriangle(fan[0]);
            int k0 = t0.a == u ? 0 : t0.b == u ? 1 : 2;
            int a = t0[(k0 + 1) % 3], b = t0[(k0 + 2) % 3], c = -1;
            foreach (int t in fan) {
                Index3i tv = Mesh.GetTriangle(t);
                for (int k = 0; k < 3; ++k)
                    if (tv[k] != u && tv[k] != a && tv[k] != b)
                        c = tv[k];
            }
            if (c < 0 || runs3(fan, u, b, c) == false || runs3(fan, u, c, a) == false
                || Mesh.FindTriangle(a, b, c) != DMesh3.InvalidID)
                return false;
            begin_edit();
            removed.Add(fan[0]); removed.Add(fan[1]); removed.Add(fan[2]);
            added.Add(new Index3i(a, b, c)); addedFrom.Add(-1);
            var tri = new Triangle3d(pos(a), pos(b), pos(c));
            // (the distance to the nearest point, not DistPoint3Triangle3.Get: its closed form subtracts terms of the
            // triangle's squared size and loses the distance below about 1e-8 of that size)
            var dist = new DistPoint3Triangle3(pos(u), tri);
            dist.GetSquared();
            double surface = Math.Max(pos(u).Distance(dist.TriangleClosest), dist.Get());
            if (improves(0, surface, true, true) == false)
                return false;
            int gid = Mesh.HasTriangleGroups ? Mesh.GetTriangleGroup(fan[0]) : -1;
            var old = new Index3i[3];
            var oldGid = new int[3];
            var references = save_references(removed);
            for (int i = 0; i < 3; ++i) {
                old[i] = Mesh.GetTriangle(fan[i]);
                oldGid[i] = Mesh.HasTriangleGroups ? Mesh.GetTriangleGroup(fan[i]) : -1;
                remove_triangle(fan[i]);
            }
            int tid = Mesh.AppendTriangle(a, b, c, gid);
            if (tid < 0) {
                // (not expected: (a, b, c) does not exist and each of its edges loses a fan triangle) undone
                for (int i = 0; i < 3; ++i) {
                    int back = Mesh.AppendTriangle(old[i].a, old[i].b, old[i].c, oldGid[i]);
                    if (back >= 0) {
                        mark_dirty(back);
                        restore_reference(back, references[i]);
                    }
                }
                return false;
            }
            mark_dirty(tid);
            position_remove(u, Mesh.GetVertex(u));
            Mesh.RemoveVertex(u, false, false);
            touched.Add(a); touched.Add(b); touched.Add(c);
            addedIds.Add(tid);
            commit_drift();
            VertexRemovals++;
            return true;
        }

        // does one of the triangles run through u, v, w (in this cyclic order)
        bool runs3(int[] tris, int u, int v, int w)
        {
            foreach (int t in tris) {
                Index3i tv = Mesh.GetTriangle(t);
                if (runs(tv, u, v) && runs(tv, v, w))
                    return true;
            }
            return false;
        }

        // does triangle t run through u then v
        static bool runs(Index3i t, int u, int v)
        {
            return (t.a == u && t.b == v) || (t.b == u && t.c == v) || (t.c == u && t.a == v);
        }

        // move the boundary vertex v to s from its input position along one of its two boundary edges (not to or
        // past their other ends). So that it stays on the input curve over several edits: only along an edge of the
        // input boundary whose other end u is where it was, and towards the same u as before if v was slid already
        [MethodImpl(JitHints.Optimize)]
        bool try_slide(int v, double s)
        {
            Vector3d p;
            if (stopped || Mesh.IsBowtieVertex(v) || inputBoundary.TryGetValue(v, out p) == false)
                return false;
            int before;
            bool slid = slidTowards.TryGetValue(v, out before);
            foreach (int eid in Mesh.VtxEdgesItr(v)) {
                if (Mesh.IsBoundaryEdge(eid) == false)
                    continue;
                Index2i ev = Mesh.GetEdgeV(eid);
                int u = (ev.a == v) ? ev.b : ev.a;
                Vector3d pu;
                if ((slid && u != before) || inputBoundaryEdges.Contains(new Index2i(Math.Min(v, u), Math.Max(v, u))) == false
                    || inputBoundary.TryGetValue(u, out pu) == false || Mesh.GetVertex(u) != pu)
                    continue;
                Vector3d d = pu - p;
                double len = d.Length;
                if (s < len && try_move(v, p + (s / len) * d)) {
                    slidTowards[v] = u;
                    return true;
                }
            }
            return false;
        }

        // move v to p (a boundary vertex only by try_slide)
        [MethodImpl(JitHints.Optimize)]
        bool try_move(int v, Vector3d p, bool removesContact = false)
        {
            if (p == Mesh.GetVertex(v) || double.IsNaN(p.x + p.y + p.z) || hard_fixed(v))
                return false;
            if (stopped)
                return false;
            begin_edit();
            foreach (int t in Mesh.VtxTrianglesItr(v)) {
                removed.Add(t);
                added.Add(Mesh.GetTriangle(t));
                addedFrom.Add(removed.Count - 1);
            }
            movedV = v; movedPos = p;
            bool ok = improves(p.Distance(Mesh.GetVertex(v)), removesContact: removesContact);
            movedV = -1;
            if (ok == false)
                return false;
            set_vertex(v, p);
            foreach (int t in Mesh.VtxTrianglesItr(v))
                mark_dirty(t);
            touched.Add(v);
            commit_drift();
            Moves++;
            return true;
        }

        // move u to pu and w to pw as one edit (a joint move): the triangles of both are removed and added again with their corners
        // in the order they have, the edit is accepted by improves like every other (the counts of the two stars together: no
        // defect more, fewer in all, the orientation rule with the displacement of each triangle's own corners), and its drift is the largest bound of those triangles and of the
        // ghosts at u and w at the new positions. Neither is a boundary vertex or a bowtie, both are in one component (callers: search_pairs)
        [MethodImpl(JitHints.Optimize)]
        internal bool try_move_pair(int u, Vector3d pu, int w, Vector3d pw)
        {
            // (the bound of an edit is that of the component of its first removed triangle, see improves: both vertices must be in it. The
            // callers pass two corners of one triangle; a pair of two components is refused)
            if (u != w && componentOf != null && u < componentOf.Length && w < componentOf.Length && componentOf[u] != componentOf[w])
                return false;
            if (u == w || pu == Mesh.GetVertex(u) || pw == Mesh.GetVertex(w) || double.IsNaN(pu.x + pu.y + pu.z) || double.IsNaN(pw.x + pw.y + pw.z)
                || hard_fixed(u) || hard_fixed(w))
                return false;
            if (stopped)
                return false;
            begin_edit();
            foreach (int t in Mesh.VtxTrianglesItr(u)) {
                removed.Add(t);
                added.Add(Mesh.GetTriangle(t));
                addedFrom.Add(removed.Count - 1);
            }
            int fromU = removed.Count;
            foreach (int t in Mesh.VtxTrianglesItr(w)) {
                // (a triangle at both: once)
                if (removed.IndexOf(t, 0, fromU) >= 0)
                    continue;
                removed.Add(t);
                added.Add(Mesh.GetTriangle(t));
                addedFrom.Add(removed.Count - 1);
            }
            movedV = u; movedPos = pu; movedV2 = w; movedPos2 = pw;
            bool ok = improves(Math.Max(pu.Distance(Mesh.GetVertex(u)), pw.Distance(Mesh.GetVertex(w))));
            movedV = movedV2 = -1;
            if (ok == false)
                return false;
            set_vertex(u, pu);
            set_vertex(w, pw);
            foreach (int t in removed)
                mark_dirty(t);
            touched.Add(u);
            touched.Add(w);
            commit_drift();
            Moves++;
            JointMoves++;
            if (is_fixed(u) || is_fixed(w))
                JointMovesWithFixedCorner++;
            return true;
        }

        void set_vertex(int v, Vector3d p)
        {
            snapshot_before_edit();
            if (atPosition != null) {
                position_remove(v, Mesh.GetVertex(v));
                position_add(v, p);
            }
            Mesh.SetVertex(v, p);
            // (the callers mark the triangles dirty as well; here so that no position change keeps a triangle exact)
            if (exactAtStart != null)
                foreach (int t in Mesh.VtxTrianglesItr(v))
                    if (t < exactAtStart.Length)
                        exactAtStart[t] = new Index3i(-1, -1, -1);
        }

        // contract one of the edges of the triangles (shortest first, at most maxLength), the kept vertex at
        // a fixed end, else at either end or the midpoint
        [MethodImpl(JitHints.Optimize)]
        bool collapse_any(params int[] tids)
        {
            var edges = new List<KeyValuePair<double, int>>();
            foreach (int t in tids) {
                Index3i te = Mesh.GetTriEdges(t);
                for (int k = 0; k < 3; ++k) {
                    Index2i ev = Mesh.GetEdgeV(te[k]);
                    double len = Mesh.GetVertex(ev.a).Distance(Mesh.GetVertex(ev.b));
                    if (len <= maxLength_of(ev.a))
                        edges.Add(new KeyValuePair<double, int>(len, te[k]));
                }
            }
            edges.Sort((x, y) => x.Key.CompareTo(y.Key));
            foreach (var e in edges) {
                if (Mesh.IsEdge(e.Value) == false)
                    continue;
                Index2i ev = Mesh.GetEdgeV(e.Value);
                int a = ev.a, b = ev.b;
                Vector3d pa = Mesh.GetVertex(a), pb = Mesh.GetVertex(b);
                bool fa = is_fixed(a), fb = is_fixed(b);
                // (keep b at p)
                if (fa && fb == false) {
                    if (try_collapse(b, a, pa)) return true;
                } else if (fb && fa == false) {
                    if (try_collapse(a, b, pb)) return true;
                } else {
                    if (try_collapse(a, b, pb) || try_collapse(b, a, pa)) return true;
                    if (fa == false && try_collapse(a, b, 0.5 * (pa + pb))) return true;
                }
            }
            return false;
        }

        // the limit of a cap, as a ratio (owner decision 2026-11-23): half the product of the shortest and the longest edge over the degenerate
        // area. For a degenerate triangle (area below that area) the ratio is at most 1 / sin of the angle between the two edges, so a cap
        // has a sine below 1 / CapRatio. A ratio and not the distance of the apex from the longest edge (that test breaks an existing
        // test). The value is the owner's decision, not derived: it is backed by the tilted-lens test of RoundingThinVolumeTests (at 4 and
        // 1 the lens is flipped, not contracted) and by the measurement before #1464, where at 4 FoldedCluster 52 8 4 was not clean and
        // at 1 also ShortEdge and DensePatch (on top of #1464 those no longer fail). With 1024 a cap with a ratio of a few hundred was
        // still contracted (a step with a long edge of 4e-5 to 4e-4: 2 contractions, +0.21 % volume); at 32 it is flipped; a cap below
        // 32 (a ratio of 19 in the same step) is still contracted. See docs/research/ROUNDING_THIN_VOLUME_2026-11.md, "Caps first"
        // A cap needs a nonzero shortest edge and a positive area threshold: with a threshold of 0 (DegenerateArea 0, or an underflow)
        // the test 0 >= 0 would make every bad triangle a cap, also one with a zero-length edge, which a contraction removes
        const double CapRatio = 32;

        [MethodImpl(JitHints.Optimize)]
        void fix_degenerate(int t)
        {
            Index3i tv = Mesh.GetTriangle(t), te = Mesh.GetTriEdges(t);
            int[] order = { 0, 1, 2 };
            double[] len = new double[3];
            for (int k = 0; k < 3; ++k)
                len[k] = -pos(tv[k]).Distance(pos(tv[(k + 1) % 3]));
            Array.Sort(len, order);
            // a cap first: a triangle that is degenerate by its angle, not by a short edge (its shortest and longest edge span CapRatio
            // times the degenerate area at a right angle: the sine of the angle between them is below 1 / CapRatio). A flip of its longest edge
            // removes it and moves no vertex; a contraction of its short edge moves a vertex by the edge's length and with it every
            // triangle of that vertex, which on a short edge across a thin strip changes the volume
            // (docs/research/ROUNDING_THIN_VOLUME_2026-11.md, "Caps first")
            double capArea = areaEps_of(tv.a);
            bool cap = len[2] < 0 && capArea > 0 && 0.5 * len[2] * len[0] >= CapRatio * capArea;
            if (cap && try_flip(te[order[0]]))
                return;
            if (collapse_any(t))
                return;
            // caps: flip the longest edge first; else move the corner opposite the longest edge away from it
            // (the flip of a cap's longest edge was refused above and nothing changed since: not evaluated a second time)
            foreach (int k in order)
                if ((cap && k == order[0]) ? try_zip(te[k]) : (try_flip(te[k]) || try_zip(te[k])))
                    return;
            if (try_strip(t))
                return;
            int kl = order[0];
            int apex = tv[(kl + 2) % 3];
            if (-len[0] <= 0)
                return;
            // height for the degenerate area, and more
            double h = 2 * areaEps_of(apex) / -len[0], bound = maxLength_of(apex);
            // the first step: twice that height; where it underflows to 0 (a component of about 2^-537 to 2^-517: its
            // degenerate area is 0 while its edges are not, and an exactly degenerate triangle is left; before, s stayed
            // 0 and the loop never ended), a few units in the last place of the apex, or at the origin the unit of the
            // bound, as the contact separation does
            double s0 = 2 * h;
            if (!(s0 > 0)) {
                Vector3d ca = pos(apex);
                double largest = Math.Max(Math.Abs(ca.x), Math.Max(Math.Abs(ca.y), Math.Abs(ca.z)));
                s0 = largest > 0 ? 4 * ulp(largest) : ulp(bound);
                if (!(s0 > 0))
                    return;
            }
            if (Mesh.IsBoundaryVertex(apex)) {
                // along the boundary
                for (double s = s0; s <= bound; s *= 4)
                    if (try_slide(apex, s))
                        return;
                return;
            }
            Vector3d e0 = pos(tv[kl]), e1 = pos(tv[(kl + 1) % 3]), c = pos(apex);
            // (unit vectors without a threshold: Normalized returns zero below the absolute MathUtil.Epsilon, which made
            // the moves depend on the scale)
            Vector3d dir = unit(e1 - e0);
            Vector3d off = (c - e0) - (c - e0).Dot(dir) * dir;
            if (unit(off) == Vector3d.Zero) {
                // on the line: towards the centroid of the apex's other neighbours
                Vector3d ctr = Vector3d.Zero;
                int n = 0;
                foreach (int u in Mesh.VtxVerticesItr(apex)) { ctr += pos(u); n++; }
                off = ctr / Math.Max(n, 1) - c;
                off -= off.Dot(dir) * dir;
            }
            off = unit(off);
            if (off == Vector3d.Zero)
                return;
            for (double s = s0; s <= bound; s *= 4)
                if (try_move(apex, c + s * off))
                    return;
        }

        // ---- the position search (docs/design/SAFE_ROUNDING.md section 9) ----

        // the sizes of the search: the room of the vertex over 2^j, j < SearchSizes, the smallest first (as the moves of
        // the passes: the surface moves no farther than the defect needs)
        const int SearchSizes = 8;

        // the 26 directions of the search: the unit vectors along (a, b, c) with a, b, c in -1, 0, 1, not all 0, in the
        // order of a, then b, then c. Fixed axes, no frame of the defect: a 2^k scale keeps them, bit for bit
        internal static readonly Vector3d[] SearchDirections = search_directions();

        static Vector3d[] search_directions()
        {
            var list = new List<Vector3d>();
            for (int a = -1; a <= 1; ++a)
                for (int b = -1; b <= 1; ++b)
                    for (int c = -1; c <= 1; ++c)
                        if (a != 0 || b != 0 || c != 0)
                            list.Add(unit(new Vector3d(a, b, c)));
            return list.ToArray();
        }

        // how far v can still move within the bound: the bound of its component minus the largest bound of its triangles
        // and ghosts where it is now. Only the sizes of the search come from it: the drift of every move it proposes is
        // computed and checked by improves (proposed_drift), as for every edit
        internal double room_at(int v)
        {
            Vector3d p = Mesh.GetVertex(v);
            double most = ghosts_bound(v, v, -1, p);
            foreach (int t in Mesh.VtxTrianglesItr(v)) {
                Index3i tv = Mesh.GetTriangle(t);
                most = Math.Max(most, triangle_bound(t, Mesh.GetVertex(tv.a), Mesh.GetVertex(tv.b), Mesh.GetVertex(tv.c)));
            }
            return maxLength_of(v) - most;
        }

        // the vertices whose search found no move in this round: each is searched once per round (a corner of several
        // defects, eg of the pairs of one triangle, would fail again on the same mesh; after a move of the search the
        // next round searches them again, so the set is not cleared at a move: clearing it there would be as valid
        // and give another result)
        readonly HashSet<int> searchFailed = new HashSet<int>();

        // after the passes: for each defect that is left (the degenerate triangles by id, then the intersecting pairs in
        // their order, each at its first triangle), the search at its corners; returns the moves made. A move is
        // accepted by improves like every edit, so it removes a defect and adds none
        [MethodImpl(JitHints.Optimize)]
        int position_search(List<int> bad, List<Index2i> pairs)
        {
            int before = PositionSearchMoves;
            searchFailed.Clear();
            // (bad is in id order: it comes from degenerate_triangles)
            foreach (int t in bad) {
                if (stopped)
                    break;
                if (Mesh.IsTriangle(t) && is_bad(t))
                    search_corners(t);
            }
            foreach (Index2i p in pairs) {
                if (stopped)
                    break;
                if (Mesh.IsTriangle(p.a) && Mesh.IsTriangle(p.b) && intersects(p.a, p.b))
                    search_corners(p.a);
            }
            return PositionSearchMoves - before;
        }

        /// <summary>
        /// the last resort for a degenerate triangle that is left after everything else, the removal of tiny components included: the
        /// joint move of two of its corners (search_pairs); true by default. A result that is without a degenerate triangle without it is
        /// the same with it, bit for bit
        /// </summary>
        public bool JointSearch = true;

        /// <summary>
        /// the evaluations the joint stage may use per degenerate triangle it starts with (the proposals that reach improves; the
        /// evaluations that succeeded took at most 301 in the sample of docs/research/ROUNDING_DEGENERATE_LEFT_2026-11.md section 10, a
        /// pair that failed took 1 872 in the samples: a measurement, not a bound). The stage has its own budget so that it does not use up the one of the repair: it
        /// stops at it, or before the repair's effort limit, without setting EvaluationLimitReached
        /// </summary>
        internal int JointStageEvaluationsPerDefect = 1024;

        // the same for the rounds after the first (JointExtension): a triangle that no round repairs takes about 4 000 to 5 000 proposals in
        // them, the repairs of the sample took at most 3 100 (docs/design/SAFE_ROUNDING.md section 9.1.1)
        internal int JointExtensionEvaluationsPerDefect = 4096;

        // the work of the searches that make no move once the extension has been reached (its own rounds, and the rounds 0 after one of its moves,
        // which have its budget) is capped for the whole stage, in proposals that reach improves and in cheap probes: when it is spent, the stage
        // ends. The budget per triangle above is linear in the number of triangles, and so is the cost of the ones the stage cannot repair (about
        // 4 100 proposals and 27 000 probes, 35 to 85 ms each), which a mesh with a few hundred of them would turn into many seconds; with the cap it
        // is the work of about 32 of them. A search that makes a move does not count, so the repairs of any number of triangles go on
        // (docs/design/SAFE_ROUNDING.md section 9.1.1)
        internal const long JointExtensionWastedProposals = 32 * 4096;
        internal const long JointExtensionWastedProbes = 1 << 20;
        // for tests: the caps of this thread are the constants divided by these (0 or 1: the constants; at least 1 remains), so that a test with a
        // divisor reaches the constants themselves (the repair of a Boolean is made inside the thread)
        [ThreadStatic] internal static long WastedProposalsDivisorOnThisThread, WastedProbesDivisorOnThisThread;
        long wastedProposals, wastedProbes;

        bool extension_exhausted()
        {
            return wastedProposals >= Math.Max(1, JointExtensionWastedProposals / Math.Max(1, WastedProposalsDivisorOnThisThread))
                || wastedProbes >= Math.Max(1, JointExtensionWastedProbes / Math.Max(1, WastedProbesDivisorOnThisThread));
        }

        // the largest difference of the two levels (j) of a pair of free corners in the last round of the joint stage (the difference of 3 is
        // the largest an accepted move of the sample of the exact oracle needed); the pairs with a fixed corner have the same level for both
        internal const int JointLevelSpread = 3;

        // the evaluation count and the pair test count at which the joint stage ends (set by joint_stage)
        long jointEvaluationsEnd, jointPairTestsEnd;

        bool joint_stage_over()
        {
            return evaluations >= jointEvaluationsEnd || pairTests >= jointPairTestsEnd;
        }

        // the joint search at the degenerate triangles that are left: rounds of search_pairs at each, until a round makes no move (every
        // move lowers the number of defects, as every edit: improves). The pairs that failed are not tried again unless a vertex of
        // their stars changed (search_pairs); no component that is closed and inside out is searched (a move there makes it no better)
        void joint_stage(ref List<Index2i> pairs, ref List<int> bad)
        {
            // (its own budget, and not past the repair's: no evaluation of the stage sets EvaluationLimitReached)
            jointEvaluationsEnd = Math.Min(maxEvaluations, evaluations + (long)JointStageEvaluationsPerDefect * bad.Count);
            jointPairTestsEnd = pairBudget - (pairBudget >> 4);
            wastedProposals = wastedProbes = 0;
            for (int i = 0; i < pairFailed.Length; ++i)
                pairFailed[i].Clear();
            var insideOut = new Dictionary<int, bool>();
            // (the rounds: 0 the free pairs with one level for both, as before the extension; when a round of 0 makes no move, the rounds of the
            // extension in their order, each only when the earlier ones made none, and after a move of one the stage starts at 0 again. So an input
            // whose degenerate triangles all go in the rounds of 0 has its result as without the extension. The extension has a budget of its own,
            // set where it is first reached, after the one of the rounds of 0 is spent)
            int round = 0;
            bool extended = false;
            int rounds = JointExtension ? JointRounds : 1;
            int skipped = SkipJointRoundsOnThisThread;
            while (bad.Count > 0 && stopped == false) {
                if (round > 0 && extended == false) {
                    extended = true;
                    // (per triangle the stage works on: not those of a closed component that is inside out)
                    int working = 0;
                    foreach (int t in bad)
                        if (Mesh.IsTriangle(t) && in_inside_out_component(t, insideOut) == false)
                            working++;
                    jointEvaluationsEnd = Math.Min(maxEvaluations, evaluations + (long)JointExtensionEvaluationsPerDefect * working);
                }
                int before = JointMoves;
                foreach (int t in bad) {
                    if (stopped || joint_stage_over())
                        break;
                    if (extended && extension_exhausted())
                        break;
                    if (Mesh.IsTriangle(t) && is_bad(t) && in_inside_out_component(t, insideOut) == false) {
                        long proposals = JointSearchProposals, probes = JointProbes;
                        if (search_pairs(t, round) == false && extended) {
                            // (the work of a search that made no move, once the extension has been reached; a round 0 after a move included)
                            wastedProposals += JointSearchProposals - proposals;
                            wastedProbes += JointProbes - probes;
                        }
                    }
                }
                if (JointMoves == before) {
                    do
                        ++round;
                    while (round < rounds && (skipped >> round & 1) != 0);
                    if (round >= rounds)
                        break;
                    continue;
                }
                // (back to round 0 after a move of any round: round 2 leaves out the pairs of one level, so a free pair of one level whose star a
                // move of the extension changed would never be tried again without it. No test covers the restart: in the 29 states of the
                // oracle sample and in 5 500 search cases (seeds 2 and 3) the result is the same without it)
                round = 0;
                // (also where the budget ended the round: the lists are those of the mesh as the moves left it)
                bad = degenerate_triangles();
                if (pairs.Count > 0)
                    pairs = intersecting_pairs();
                // (the budget of the rounds of 0 spent: the extension has one of its own)
                if (joint_stage_over() && (extended || rounds == 1))
                    break;
            }
        }

        // is triangle t in a closed component of negative volume (the memo: one answer for every triangle of a component; a joint move
        // does not change the connectivity, and the sign of an inside out component is not changed by the stage, which skips it)
        bool in_inside_out_component(int t, Dictionary<int, bool> memo)
        {
            bool known;
            if (memo.TryGetValue(t, out known))
                return known;
            var comp = new List<int> { t };
            var seen = new HashSet<int> { t };
            bool closed = true;
            for (int i = 0; i < comp.Count; ++i) {
                Index3i nb = Mesh.GetTriNeighbourTris(comp[i]);
                for (int k = 0; k < 3; ++k) {
                    if (nb[k] == DMesh3.InvalidID) { closed = false; continue; }
                    if (seen.Add(nb[k]))
                        comp.Add(nb[k]);
                }
            }
            bool negative = false;
            if (closed) {
                Vector3d o = Mesh.GetVertex(Mesh.GetTriangle(t).a);
                double volume = 0;
                foreach (int x in comp) {
                    Index3i tv = Mesh.GetTriangle(x);
                    volume += (Mesh.GetVertex(tv.a) - o).Dot((Mesh.GetVertex(tv.b) - o).Cross(Mesh.GetVertex(tv.c) - o)) / 6;
                }
                negative = volume < 0;
            }
            foreach (int x in comp)
                memo[x] = negative;
            return negative;
        }

        // the pairs of vertices whose joint search found no move (as searchFailed): kept for the whole stage, and dropped where a move
        // changes the stars of a vertex of the pair
        // (one set per round of the joint stage: the pairs of a round are other proposals than those of another)
        const int JointRounds = 3;
        internal readonly HashSet<long>[] pairFailed = { new HashSet<long>(), new HashSet<long>(), new HashSet<long>(), new HashSet<long>(), new HashSet<long>(), new HashSet<long>() };

        /// <summary>
        /// whether the joint stage goes on, where the free pairs with one level for both found no move, first with pairs that include a
        /// corner that is_fixed marks (FixedVertexF, where it applies: JointMovesWithFixedCorner; never a hard-fixed one), then with pairs of free corners with two levels.
        /// True by default; false is the stage of before: the result of an input that has no degenerate triangle left without the
        /// extension is the same with it, bit for bit
        /// </summary>
        public bool JointExtension = true;

        // after a joint move of u and w: the pairs that failed and have a vertex of the stars of u or w (whose triangles and positions the
        // move changed) are searched again. A pair elsewhere whose proposals now meet the moved triangles is not (it only loses a repair)
        internal void forget_failed_pairs(int u, int w)
        {
            bool any = false;
            foreach (HashSet<long> failed in pairFailed)
                any |= failed.Count > 0;
            if (any == false)
                return;
            var changed = new HashSet<int> { u, w };
            foreach (int v in new[] { u, w })
                foreach (int t in Mesh.VtxTrianglesItr(v)) {
                    Index3i tv = Mesh.GetTriangle(t);
                    changed.Add(tv.a); changed.Add(tv.b); changed.Add(tv.c);
                }
            foreach (HashSet<long> failed in pairFailed)
                failed.RemoveWhere(k => changed.Contains((int)(k >> 32)) || changed.Contains((int)(k & 0xFFFFFFFFL)));
        }

        // are there fewer bad triangles at the stars of u and w with u at pu and w at pw than oldBad: the cheap test that
        // improves would apply first (it does not count as an evaluation); with atLeast, also not fewer than that many (the second tier of
        // search_pairs leaves out the proposals that leave none: the first tier had them, and improves refused them)
        internal bool pair_removes_bad(int u, Vector3d pu, int w, Vector3d pw, List<int> star, int oldBad, int atLeast = 0)
        {
            movedV = u; movedPos = pu; movedV2 = w; movedPos2 = pw;
            int n = 0;
            // (stops at the oldBad-th bad triangle: the answer is no)
            foreach (int t in star)
                if (is_bad(Mesh.GetTriangle(t)) && ++n >= oldBad)
                    break;
            movedV = movedV2 = -1;
            return n < oldBad && n >= atLeast;
        }

        // the last resort for degenerate triangle t, where no single corner can move (search_corners found nothing): two of its
        // corners (no boundary vertex, no bowtie) move together, each by its room over 2^j along one of the 26 directions each, the smallest
        // size first. The pairs go in the order of their positions (x, then y, then z), not of their ids; of the proposals only those that
        // leave fewer degenerate triangles at the two stars are given to improves (try_move_pair); the first that improves is made. The
        // rounds of the joint stage (joint_stage) differ in the pairs and the levels j of the two corners:
        //   round 0: the pairs of free corners (not fixed), the same j for both
        //   round 1: the pairs with a fixed corner (FixedVertexF, a preference, never a hard-fixed one: a free corner with a fixed one, then
        //            two fixed ones), the same j for both
        //   round 2: the pairs of free corners with two levels that differ by at most JointLevelSpread (j in the order of their sum)
        // The rounds 1 and 2 go twice over the pairs: first for the proposals that leave no degenerate triangle at the two stars where
        // they have several, then for those that leave fewer but not none (a move that removes one of two triangles that share a corner can
        // make the other one unrepairable; the proposals that leave none were evaluated in the first tier). Proposals probed per pair and tier
        // (the cheap test, no evaluation: with pairFailed once per pair, round and tier until a move changes its stars): 26 * 26 * 8 = 5 408 in
        // rounds 0 and 1, 26 * 26 * 36 = 24 336 in round 2 (the 36 pairs of levels that differ by 1 to 3: 14 + 12 + 10). Per triangle, at most
        // 76 000 with one fixed corner (one free pair, two pairs of round 1, one of round 2, two tiers each in the rounds 1 and 2), 162 000 with three
        // free corners (three pairs, round 2 twice each), against 16 000 for the free pairs alone; the proposals
        // that reach improves are evaluations, bounded by the stage's own budget (JointStageEvaluationsPerDefect, in the rounds after the
        // first JointExtensionEvaluationsPerDefect)
        [MethodImpl(JitHints.Optimize)]
        bool search_pairs(int t, int round = 0)
        {
            Index3i tv = Mesh.GetTriangle(t);
            var free = new List<int>(3);
            var soft = new List<int>(3);
            for (int k = 0; k < 3; ++k) {
                int v = tv[k];
                if (Mesh.IsBoundaryVertex(v) || Mesh.IsBowtieVertex(v))
                    continue;
                // (a hard-fixed corner is in no pair: try_move_pair refuses it; with FixedWhereCoarse false it is not is_fixed in a coarse component)
                if (hard_fixed(v))
                    continue;
                if (is_fixed(v) == false)
                    free.Add(v);
                else
                    soft.Add(v);
            }
            Comparison<int> byPosition = (a, b) => {
                Vector3d pa = Mesh.GetVertex(a), pb = Mesh.GetVertex(b);
                int c = pa.x.CompareTo(pb.x);
                if (c == 0) c = pa.y.CompareTo(pb.y);
                if (c == 0) c = pa.z.CompareTo(pb.z);
                return c != 0 ? c : a.CompareTo(b);
            };
            free.Sort(byPosition);
            soft.Sort(byPosition);
            var candidates = new List<Index2i>(3);
            if (round != 1) {
                for (int i = 0; i < free.Count; ++i)
                    for (int j = i + 1; j < free.Count; ++j)
                        candidates.Add(new Index2i(free[i], free[j]));
            } else {
                foreach (int f in free)
                    foreach (int x in soft)
                        candidates.Add(new Index2i(f, x));
                for (int i = 0; i < soft.Count; ++i)
                    for (int j = i + 1; j < soft.Count; ++j)
                        candidates.Add(new Index2i(soft[i], soft[j]));
            }
            int spread = round == 2 ? JointLevelSpread : 0;
            var star = new List<int>();
            for (int tier = round == 0 ? 1 : 0; tier < 2; ++tier)
                foreach (Index2i pair in candidates) {
                    int u = pair.a, w = pair.b;
                    long pairKey = LockedKey(u, w);
                    if (pairFailed[2 * round + tier].Contains(pairKey))
                        continue;
                    double ru = room_at(u), rw = room_at(w);
                    if (!(ru > 0) || !(rw > 0))
                        continue;
                    star.Clear();
                    foreach (int x in Mesh.VtxTrianglesItr(u))
                        star.Add(x);
                    foreach (int x in Mesh.VtxTrianglesItr(w))
                        if (star.Contains(x) == false)
                            star.Add(x);
                    int oldBad = 0;
                    foreach (int x in star)
                        if (is_bad(x))
                            oldBad++;
                    if (tier == 0 && oldBad < 2)
                        continue;
                    int need = tier == 0 ? 1 : oldBad;
                    // (the first tier ran for this pair, where it had two or more bad triangles: a proposal that leaves none is the same edit,
                    // which improves refused there)
                    int atLeast = tier == 1 && round > 0 && oldBad >= 2 ? 1 : 0;
                    Vector3d cu = Mesh.GetVertex(u), cw = Mesh.GetVertex(w);
                    double rejected = SmallestRejectedDrift;
                    // (the levels in the order of their sum: for the same level the smallest first, 2 * level; the size is the room over
                    // 2^(SearchSizes - 1 - level), a power of two: the same values as the room over 128, doubled, in the order of before the rounds)
                    for (int sum = 0; sum <= 2 * (SearchSizes - 1); ++sum)
                        for (int lu = Math.Max(0, sum - (SearchSizes - 1)); lu <= Math.Min(SearchSizes - 1, sum); ++lu) {
                            int lw = sum - lu;
                            if (round == 2 ? lu == lw : lu != lw)
                                continue;
                            if (Math.Abs(lu - lw) > spread)
                                continue;
                            double su = ru / (1 << (SearchSizes - 1 - lu)), sw = rw / (1 << (SearchSizes - 1 - lw));
                            foreach (Vector3d du in SearchDirections) {
                                Vector3d pu = cu + su * du;
                                foreach (Vector3d dw in SearchDirections) {
                                    Vector3d pw = cw + sw * dw;
                                    JointProbes++;
                                    if (pair_removes_bad(u, pu, w, pw, star, need, atLeast) == false)
                                        continue;
                                    if (joint_stage_over())
                                        return false;
                                    JointSearchProposals++;
                                    if (try_move_pair(u, pu, w, pw)) {
                                        forget_failed_pairs(u, w);
                                        return true;
                                    }
                                    // (as in search_corners: only the rounding of the positions can put a candidate beyond the bound)
                                    SmallestRejectedDrift = rejected;
                                    if (stopped)
                                        return false;
                                }
                            }
                        }
                    pairFailed[2 * round + tier].Add(pairKey);
                }
            return false;
        }

        // move one corner of triangle t (the fixed ones last; no boundary vertex, which moves only along the boundary,
        // and no bowtie) by its room over 2^j, the smallest first, along one of the 26 directions: the first move that
        // improves. At most 26 SearchSizes proposals per corner (at the effort limit try_move returns at once, and
        // position_search goes to no further defect)
        [MethodImpl(JitHints.Optimize)]
        bool search_corners(int t)
        {
            Index3i tv = Mesh.GetTriangle(t);
            for (int pass = 0; pass < 2; ++pass)
                for (int k = 0; k < 3; ++k) {
                    int v = tv[k];
                    if (is_fixed(v) == (pass == 0) || Mesh.IsBoundaryVertex(v) || Mesh.IsBowtieVertex(v) || searchFailed.Contains(v))
                        continue;
                    Vector3d c = Mesh.GetVertex(v);
                    double room = room_at(v);
                    // (a room that is 0, negative or not a number: nothing to try)
                    if (!(room > 0))
                        continue;
                    // (room / 2^(SearchSizes - 1), doubled up to the room itself: exact powers of two)
                    double s = room / (1 << (SearchSizes - 1));
                    double rejected = SmallestRejectedDrift;
                    for (int j = 0; j < SearchSizes; ++j, s *= 2)
                        foreach (Vector3d d in SearchDirections) {
                            PositionSearchProposals++;
                            if (try_move(v, c + s * d)) {
                                PositionSearchMoves++;
                                return true;
                            }
                            // (a candidate is within the bound by its size, so only the rounding of its position, a
                            // few ulps of the coordinates, can put it beyond: that is no edit the bound stood against)
                            SmallestRejectedDrift = rejected;
                        }
                    searchFailed.Add(v);
                }
            return false;
        }

        [MethodImpl(JitHints.Optimize)]
        void fix_intersection(int ta, int tb)
        {
            if (collapse_any(ta, tb))
                return;
            Index3i a = Mesh.GetTriangle(ta), b = Mesh.GetTriangle(tb);
            // (the normals without a threshold: GetTriNormal normalizes with the absolute MathUtil.Epsilon)
            Vector3d na = tri_normal(ta), nb = tri_normal(tb);
            // movable vertices first; each along the other triangle's normal (both ways) or towards the centroid
            // of its neighbours, from a few units in the last place up to maxLength
            var verts = new List<KeyValuePair<int, Vector3d>>();
            for (int pass = 0; pass < 2; ++pass)
                for (int k = 0; k < 6; ++k) {
                    int v = (k < 3) ? a[k] : b[k - 3];
                    if (is_fixed(v) == (pass == 0))
                        continue;
                    verts.Add(new KeyValuePair<int, Vector3d>(v, (k < 3) ? nb : na));
                }
            foreach (var vn in verts) {
                int v = vn.Key;
                if (Mesh.IsVertex(v) == false)
                    continue;
                Vector3d p = Mesh.GetVertex(v);
                Vector3d ctr = Vector3d.Zero;
                int n = 0;
                foreach (int u in Mesh.VtxVerticesItr(v)) { ctr += Mesh.GetVertex(u); n++; }
                Vector3d toCtr = (n > 0) ? unit(ctr / n - p) : Vector3d.Zero;
                // (the first step a few units in the last place of p; for p at the origin, of maxLength: an absolute
                // constant would make the steps depend on the scale)
                double bound = maxLength_of(v);
                double ulp = 8 * 2.220446049250313e-16 * Math.Max(Math.Abs(p.x), Math.Max(Math.Abs(p.y), Math.Abs(p.z)));
                if (!(ulp > 0))
                    ulp = MeshRoundingRepair.ulp(bound);
                if (Mesh.IsBoundaryVertex(v)) {
                    for (double s = ulp; s <= bound; s *= 16)
                        if (try_slide(v, s))
                            return;
                    continue;
                }
                for (double s = ulp; s <= bound; s *= 16) {
                    if (vn.Value.LengthSquared > 0.5 && (try_move(v, p + s * vn.Value) || try_move(v, p - s * vn.Value)))
                        return;
                    if (toCtr.LengthSquared > 0.5 && try_move(v, p + s * toCtr))
                        return;
                }
            }
            Index3i ea = Mesh.GetTriEdges(ta), eb = Mesh.GetTriEdges(tb);
            for (int k = 0; k < 3; ++k)
                if (try_flip(ea[k]) || (Mesh.IsTriangle(tb) && try_flip(eb[k])))
                    return;
        }

        // the connected components of the triangles (across edges), in the order of MeshConnectedComponents.FindConnectedT
        // and each in its order: by increasing smallest triangle id, depth first from it with the neighbours pushed in
        // edge order (the same lists, without its filter delegates and range enumerator). The list is reused: read it
        // before the next component is asked for. Triangles removed while a component is read are not visited again
        internal static IEnumerable<List<int>> connected_components(DMesh3 mesh)
        {
            int n = mesh.MaxTriangleID;
            // 0 not visited, 1 on the stack, 2 done
            var state = new byte[n];
            var stack = new List<int>();
            var comp = new List<int>();
            for (int seed = 0; seed < n; ++seed) {
                if (state[seed] != 0 || mesh.IsTriangle(seed) == false)
                    continue;
                stack.Add(seed);
                state[seed] = 1;
                while (stack.Count > 0) {
                    int t = stack[stack.Count - 1];
                    stack.RemoveAt(stack.Count - 1);
                    state[t] = 2;
                    comp.Add(t);
                    Index3i nbrs = mesh.GetTriNeighbourTris(t);
                    for (int j = 0; j < 3; ++j) {
                        int u = nbrs[j];
                        if (u != DMesh3.InvalidID && state[u] == 0) {
                            stack.Add(u);
                            state[u] = 1;
                        }
                    }
                }
                yield return comp;
                comp.Clear();
            }
        }

        // a closed component as it was before the first edit (#1216): what the removal compares the repaired component with
        sealed class Before
        {
            public double Area, Volume, Largest;
            // six times the volume, exact: Total 2^Exponent (ExactPredicates.TryVolumeSum6Exact)
            public System.Numerics.BigInteger Total;
            public int Exponent;
            // BelowResolution: thinner than ResolutionUlps ulps, or of exactly zero volume; BelowReport: thinner than ReportUlps ulps
            // or than ReportBoundFraction of the bound (what does not make the repair not clean when it is removed)
            public bool Exact, BelowResolution, BelowReport;
        }
        // which components are measured before the edits: those within this factor of the two thresholds of the removal. (A
        // field for the tests only: no edit of the repair is known to take a component from outside twice the thresholds to
        // inside them, none of the 3474 procedural results of the study did, so the branch NotMeasured is reached there
        // with 0: nothing is measured)
        internal double MeasureWindow = 2;
        // how many components the last Apply measured before its edits; -1: it did not measure (nothing to repair and no
        // coarse coordinates, so no edit can follow: the pass over the components is saved)
        internal int MeasuredBefore = -1;
        // per vertex: the index in befores of the measured component it was in, -1 none, -2 more than one (a vertex where two
        // closed components touch)
        int[] beforeOfVertex;
        List<Before> befores;
        // The measurement is lazy (lever 1a, step 2, docs/research/EXACT_BOOLEAN_SPEED_LEVERS_2026-11.md): where it is due (an
        // edit can follow), Apply does not measure at once but only marks it due; the first change of the mesh records the mesh
        // as it is then (snapshot_before_edit, from begin_edit, set_vertex and remove_triangle: every change of the mesh goes
        // through one of them before it is made), and the first before_of measures that mesh: the mesh itself if nothing changed
        // it, else one rebuilt from the record with the same ids (snapshot_mesh). The measurement reads only the triangles' ids
        // and corners, the vertices' ids and positions, and the adjacency across edges (the depth-first order of
        // connected_components, the boundary edges), and in a DMesh3 the adjacency follows from the corners (an edge has at most
        // two triangles, AppendTriangle refuses a third), so the rebuilt mesh gives the measurement of the mesh before the first
        // change, bit for bit, and the removal decides the same. The record is two flat arrays (corners per triangle id,
        // positions per vertex id): a copy of the DMesh3 (thousands of blocks) cost as much in collections as the measurement it
        // saves. The measurement (the connected components and four sums per triangle, on one thread) is saved where the
        // removal never asks: a mesh whose edited components are neither tiny nor thin, as the large results of a boolean
        bool measureDue, snapshotTaken;
        // (the record: per triangle id its corners, -1 for no triangle; per vertex id its position and whether it is a vertex)
        int[] snapTriangles;
        double[] snapPositions;
        bool[] snapIsVertex;
        // for tests: whether the last Apply's measurement was due (where an edit can follow); MeasuredBefore stays -1 where it
        // was due but never asked for (with CheckOnThisThread it is always taken, and compared with one taken at once)
        internal bool MeasurementDue;
        // for tests: Apply on this thread takes the measurement at once where it is due (the reference of the lazy one): the
        // results must be the same
        [ThreadStatic] internal static bool EagerSetupOnThisThread;
        bool eagerSetup;
        // (with CheckOnThisThread: the measurement taken at once, compared with the lazy one)
        int[] checkBeforeOfVertex;
        List<Before> checkBefores;

        // the coordinates and corners of a component's triangles, as the exact volume routines take them
        static void component_arrays(DMesh3 mesh, List<int> comp, out double[] xyz, out int[] corners)
        {
            var index = new Dictionary<int, int>();
            var list = new List<double>();
            corners = new int[3 * comp.Count];
            for (int i = 0; i < comp.Count; ++i) {
                Index3i tv = mesh.GetTriangle(comp[i]);
                for (int k = 0; k < 3; ++k) {
                    if (index.TryGetValue(tv[k], out int id) == false) {
                        index[tv[k]] = id = list.Count / 3;
                        Vector3d p = mesh.GetVertex(tv[k]);
                        list.Add(p.x); list.Add(p.y); list.Add(p.z);
                    }
                    corners[3 * i + k] = id;
                }
            }
            xyz = list.ToArray();
        }

        // measures, before the first edit, the closed components that the removal may meet as tiny or thin: those within twice
        // its two thresholds (a component that is neither then and is tiny or thin after the edits is removed as before #1216,
        // RemovalReasons.NotMeasured: its thickness has halved or its area has). Per component: area, volume, largest coordinate,
        // the exact volume sum, and whether it is thinner than ResolutionUlps units in the last place of its largest coordinate
        // (the test of numerically_zero_volume with that factor: exact for the computed area)
        // (maxVertexID: the largest vertex id of the mesh measured, plus one; a rebuilt record may end at a smaller one, see snapshot_mesh)
        static void measure_components_before(MeshRoundingRepair r, DMesh3 mesh, int maxVertexID, out int[] beforeOfVertex, out List<Before> befores)
        {
            beforeOfVertex = new int[maxVertexID];
            for (int v = 0; v < beforeOfVertex.Length; ++v)
                beforeOfVertex[v] = -1;
            befores = new List<Before>();
            foreach (List<int> comp in connected_components(mesh)) {
                double sum = 0, volume = 0, largest = 0, tripleNorms = 0;
                bool closed = true;
                Vector3d o = mesh.GetVertex(mesh.GetTriangle(comp[0]).a);
                foreach (int t in comp) {
                    Index3i tv = mesh.GetTriangle(t), te = mesh.GetTriEdges(t);
                    Vector3d pa = mesh.GetVertex(tv.a), pb = mesh.GetVertex(tv.b), pc = mesh.GetVertex(tv.c);
                    sum += 0.5 * (pb - pa).Cross(pc - pa).Length;
                    volume += (pa - o).Dot((pb - o).Cross(pc - o)) / 6;
                    tripleNorms += (pa - o).Length * (pb - o).Length * (pc - o).Length;
                    largest = Math.Max(largest, Math.Max(pa.MaxAbs, Math.Max(pb.MaxAbs, pc.MaxAbs)));
                    closed &= mesh.IsBoundaryEdge(te.a) == false && mesh.IsBoundaryEdge(te.b) == false && mesh.IsBoundaryEdge(te.c) == false;
                }
                int v0 = mesh.GetTriangle(comp[0]).a;
                // (twice the thresholds of remove_tiny_components; a sum that is not finite is not below them)
                if (closed == false || !(sum < r.MeasureWindow * 1e4 * r.sizeArea_of(v0) || 2 * Math.Abs(volume) < r.MeasureWindow * r.maxLength_of(v0) * sum))
                    continue;
                var b = new Before() { Area = sum, Volume = volume, Largest = largest };
                component_arrays(mesh, comp, out double[] xyz, out int[] corners);
                b.Exact = ExactPredicates.TryVolumeSum6Exact(xyz, corners, out b.Total, out b.Exponent);
                // (an exact volume of zero is below every resolution: the test of numerically_zero_volume does not decide where the
                // area is so small that its threshold underflows)
                bool zero = b.Exact && b.Total.IsZero;
                b.BelowResolution = zero || numerically_zero_volume(mesh, comp, volume, sum, largest, tripleNorms, ResolutionUlps);
                // (the fraction of the bound: two products in doubles, the fraction times the bound and that times the area in
                // thinner_than, each rounded once; the bound and the area scale exactly with 2^k, so both products and the test
                // do too)
                b.BelowReport = b.BelowResolution || numerically_zero_volume(mesh, comp, volume, sum, largest, tripleNorms, ReportUlps)
                    || thinner_than(mesh, comp, volume, sum, tripleNorms, ReportBoundFraction * r.maxLength_of(v0));
                foreach (int t in comp) {
                    Index3i tv = mesh.GetTriangle(t);
                    for (int k = 0; k < 3; ++k)
                        beforeOfVertex[tv[k]] = (beforeOfVertex[tv[k]] == -1 || beforeOfVertex[tv[k]] == befores.Count) ? befores.Count : -2;
                }
                befores.Add(b);
            }
        }

        // the measurement where it is due: taken at once (EagerSetupOnThisThread), else marked due (see measureDue); with
        // CheckOnThisThread also taken at once, to compare
        void measure_due()
        {
            MeasurementDue = true;
            if (eagerSetup) {
                measure_components_before(this, Mesh, Mesh.MaxVertexID, out beforeOfVertex, out befores);
                MeasuredBefore = befores.Count;
                return;
            }
            measureDue = true;
            if (check)
                measure_components_before(this, Mesh, Mesh.MaxVertexID, out checkBeforeOfVertex, out checkBefores);
        }

        // before a change of the mesh while the measurement is due: the record it is taken from (see measureDue; in parallel over
        // blocks of ids, each id its own slots)
        void snapshot_before_edit()
        {
            if (measureDue == false || snapshotTaken)
                return;
            snapshotTaken = true;
            int nt = Mesh.MaxTriangleID, nv = Mesh.MaxVertexID;
            var tris = new int[3 * nt];
            gParallel.ForRange((nt + TriangleBlock - 1) / TriangleBlock, (b) => {
                int end = Math.Min(nt, (b + 1) * TriangleBlock);
                for (int t = b * TriangleBlock; t < end; ++t) {
                    Index3i tv = Mesh.IsTriangle(t) ? Mesh.GetTriangle(t) : new Index3i(-1, -1, -1);
                    tris[3 * t] = tv.a; tris[3 * t + 1] = tv.b; tris[3 * t + 2] = tv.c;
                }
            });
            var positions = new double[3 * nv];
            var isVertex = new bool[nv];
            gParallel.ForRange((nv + TriangleBlock - 1) / TriangleBlock, (b) => {
                int end = Math.Min(nv, (b + 1) * TriangleBlock);
                for (int v = b * TriangleBlock; v < end; ++v) {
                    if (Mesh.IsVertex(v) == false)
                        continue;
                    isVertex[v] = true;
                    Vector3d p = Mesh.GetVertex(v);
                    positions[3 * v] = p.x; positions[3 * v + 1] = p.y; positions[3 * v + 2] = p.z;
                }
            });
            snapTriangles = tris;
            snapPositions = positions;
            snapIsVertex = isVertex;
        }

        // the mesh of the record, with its ids: the vertices and then the triangles inserted in id order (the adjacency is that of
        // the corners, see measureDue). Its MaxVertexID and MaxTriangleID can be smaller than the record's: a DMesh3 keeps them
        // where the last ids were removed, the rebuild ends at the last live one; the measurement reads no id beyond those and
        // takes the record's vertex count for beforeOfVertex
        DMesh3 snapshot_mesh()
        {
            var m = new DMesh3(false);
            int nv = snapIsVertex.Length, nt = snapTriangles.Length / 3;
            m.BeginUnsafeVerticesInsert();
            for (int v = 0; v < nv; ++v)
                if (snapIsVertex[v] && m.InsertVertex(v, new NewVertexInfo(new Vector3d(snapPositions[3 * v], snapPositions[3 * v + 1], snapPositions[3 * v + 2]))) != MeshResult.Ok)
                    throw new InvalidOperationException("MeshRoundingRepair: the record of the mesh before the edits does not rebuild");
            m.EndUnsafeVerticesInsert();
            m.BeginUnsafeTrianglesInsert();
            for (int t = 0; t < nt; ++t)
                if (snapTriangles[3 * t] >= 0 && m.InsertTriangle(t, new Index3i(snapTriangles[3 * t], snapTriangles[3 * t + 1], snapTriangles[3 * t + 2])) != MeshResult.Ok)
                    throw new InvalidOperationException("MeshRoundingRepair: the record of the mesh before the edits does not rebuild");
            m.EndUnsafeTrianglesInsert();
            if (m.MaxVertexID > nv || m.MaxTriangleID > nt)
                throw new InvalidOperationException("MeshRoundingRepair: the record of the mesh before the edits does not rebuild");
            return m;
        }

        void drop_snapshot()
        {
            snapshotTaken = false;
            snapTriangles = null;
            snapPositions = null;
            snapIsVertex = null;
        }

        // the due measurement, on the mesh before its first change
        void measure_now()
        {
            if (measureDue == false)
                return;
            if (snapshotTaken)
                measure_components_before(this, snapshot_mesh(), snapIsVertex.Length, out beforeOfVertex, out befores);
            else
                measure_components_before(this, Mesh, Mesh.MaxVertexID, out beforeOfVertex, out befores);
            MeasuredBefore = befores.Count;
            measureDue = false;
            drop_snapshot();
            if (checkBefores != null) {
                bool same = checkBefores.Count == befores.Count && checkBeforeOfVertex.Length == beforeOfVertex.Length;
                for (int i = 0; same && i < befores.Count; ++i) {
                    Before x = befores[i], y = checkBefores[i];
                    same = x.Area.Equals(y.Area) && x.Volume.Equals(y.Volume) && x.Largest.Equals(y.Largest) && x.Total == y.Total
                        && x.Exponent == y.Exponent && x.Exact == y.Exact && x.BelowResolution == y.BelowResolution && x.BelowReport == y.BelowReport;
                }
                for (int v = 0; same && v < beforeOfVertex.Length; ++v)
                    same = beforeOfVertex[v] == checkBeforeOfVertex[v];
                checkBefores = null;
                checkBeforeOfVertex = null;
                if (same == false)
                    throw new InvalidOperationException("MeshRoundingRepair: the lazy measurement before the edits differs from one taken at once");
            }
        }

        // the measurement of the component before the edits, or null: not measured, or its vertices do not name one
        // measured component (the edits add no vertex and stay within a component, so every vertex of the component was in
        // it then; a vertex shared with another measured component names none)
        Before before_of(List<int> comp)
        {
            measure_now();
            if (beforeOfVertex == null)
                return null;
            int found = -1;
            foreach (int t in comp) {
                Index3i tv = Mesh.GetTriangle(t);
                for (int k = 0; k < 3; ++k) {
                    int b = tv[k] < beforeOfVertex.Length ? beforeOfVertex[tv[k]] : -1;
                    if (b == -2)
                        continue;
                    if (b == -1 || (found >= 0 && b != found))
                        return null;
                    found = b;
                }
            }
            return found >= 0 ? befores[found] : null;
        }

        // Closed components that the repair edited (or that keep a degenerate triangle) and that are tiny or thin by the bound
        // go if (#1216, owner 2026-11-22)
        // - they were thinner than ResolutionUlps units in the last place of their largest coordinate before the edits (their
        //   coordinates do not resolve them: the slivers between nearly coincident surfaces), or
        // - a defect is left in them (a degenerate triangle, an intersecting pair, a contact the rounding made), or
        // - the edits changed their volume by more than a factor 2 or turned it over (the repair has mangled them: their own
        //   triangles were below the degenerate area), or
        // - they were not measured before the edits (neither tiny nor thin then, within a factor 2).
        // Otherwise they stay: a thin solid of the exact result that the repair left as it was (before #1216 every such
        // component went, whatever the size of the edit and whatever it left). Of the last three kinds, those that were at least
        // ReportUlps ulps and ReportBoundFraction of the bound thick before the edits (and the unmeasured ones) are solids that
        // matter at the scale of the mesh: they are counted in RemovedResolvable and the repair is not clean; thinner ones are
        // listed only (the slivers between copies a few ulps apart reach some tens of ulps of their own largest coordinate where
        // they lie near a coordinate plane; the residues of an earlier rounding in a chain are as thick as its drift). Untouched components go as before (#1067):
        // those of numerically zero volume (thickness 2 |V| / area below the ulp of the largest coordinate, any orientation,
        // whatever encloses them) and tiny ones that are inside out and enclosed by nothing (a residue). Called only when the
        // repair edited or found something: a mesh with nothing to repair keeps such components (reported by NotCleanReason).
        // Every removed component is listed in RemovedComponentInfos
        [MethodImpl(JitHints.Optimize)]
        int remove_tiny_components(List<int> bad, List<Index2i> pairs)
        {
            // (marks instead of hash sets; the components in the order of MeshConnectedComponents.FindConnectedT, each
            // in its order, so the sums below are the same, bit for bit)
            var isBad = new bool[Mesh.MaxTriangleID];
            foreach (int t in bad)
                isBad[t] = true;
            var isTouched = new bool[Mesh.MaxVertexID];
            // (the edits add no vertices: every touched id is below MaxVertexID)
            foreach (int v in touched)
                isTouched[v] = true;
            // what else counts as a defect left in a component: the triangles of an intersecting pair, the vertices of a
            // contact the rounding made
            var inPair = new bool[Mesh.MaxTriangleID];
            foreach (Index2i pr in pairs) {
                if (pr.a >= 0 && pr.a < inPair.Length) inPair[pr.a] = true;
                if (pr.b >= 0 && pr.b < inPair.Length) inPair[pr.b] = true;
            }
            bool[] inContact = null;
            if (PointIdF != null && atPosition != null) {
                foreach (List<int> group in false_contacts()) {
                    if (inContact == null)
                        inContact = new bool[Mesh.MaxVertexID];
                    foreach (int v in group)
                        inContact[v] = true;
                }
            }
            int count = 0;
            // the components to remove, decided first and removed after the loop: removing a closed component changes no
            // other component, so the decisions are the same as when removing on the way (and in the same order).
            // before1216: what the rule before #1216 would remove (every edited tiny or thin component), for KeepWhenEmptied
            var remove = new List<int[]>();
            var infos = new List<RemovedComponentInfo>();
            var before1216 = new List<int[]>();
            List<int[]> inverted = null;
            List<RemovedComponentInfo> invertedInfos = null;
            foreach (List<int> comp in connected_components(Mesh)) {
                bool hasBad = false, defect = false;
                double sum = 0, volume = 0, largest = 0, tripleNorms = 0;
                AxisAlignedBox3d bounds = AxisAlignedBox3d.Empty;
                // (the volume relative to a point of the component, against cancellation far from the origin)
                Vector3d o = pos(Mesh.GetTriangle(comp[0]).a);
                foreach (int t in comp) {
                    Index3i tv = Mesh.GetTriangle(t);
                    hasBad |= isBad[t] || isTouched[tv.a] || isTouched[tv.b] || isTouched[tv.c];
                    defect |= isBad[t] || inPair[t] || (inContact != null && (inContact[tv.a] || inContact[tv.b] || inContact[tv.c]));
                    sum += area(t);
                    Vector3d pa = pos(tv.a), pb = pos(tv.b), pc = pos(tv.c);
                    bounds.Contain(pa); bounds.Contain(pb); bounds.Contain(pc);
                    double term = (pa - o).Dot((pb - o).Cross(pc - o)) / 6;
                    volume += term;
                    tripleNorms += (pa - o).Length * (pb - o).Length * (pc - o).Length;
                    largest = Math.Max(largest, Math.Max(pa.MaxAbs, Math.Max(pb.MaxAbs, pc.MaxAbs)));
                }
                // tiny, or (closed) thinner than maxLength: a slab of thickness h has about volume = h area / 2
                int v0 = Mesh.GetTriangle(comp[0]).a;
                bool tiny = sum < 1e4 * sizeArea_of(v0), thin = 2 * Math.Abs(volume) < maxLength_of(v0) * sum;
                // numerically zero volume (#1067): see numerically_zero_volume
                // (closed first: the exact test is for closed components only, and costs a pass over the component)
                bool closed = true;
                foreach (int t in comp) {
                    Index3i te = Mesh.GetTriEdges(t);
                    closed &= Mesh.IsBoundaryEdge(te.a) == false && Mesh.IsBoundaryEdge(te.b) == false && Mesh.IsBoundaryEdge(te.c) == false;
                }
                bool zeroVolume = closed && numerically_zero_volume(Mesh, comp, volume, sum, largest, tripleNorms);
                if (tiny == false && thin == false && zeroVolume == false)
                    continue;
                // (only closed ones: an open component may close the rest by position, eg sheets that touch along an
                // edge with their own vertices; removing it would leave holes)
                if (closed == false)
                    continue;
                if (hasBad == false) {
                    // untouched by the edits (#1067): kept as it is, unless
                    // - its volume is numerically zero: a closed sheet whose thickness 2 |V| / area is below the unit in the last place
                    //   of its largest coordinate has no thickness that its coordinates can tell from zero (the p0008 residue: a
                    //   double-sided sheet of thickness 2e-18 at coordinates of 0.3, whatever its orientation, whatever encloses it;
                    //   the solid it was cut from is gone). A sheet with a thickness of a few ulps is a solid that its coordinates
                    //   can resolve, and stays; or
                    // - it is tiny, inside out and enclosed by nothing (below): a residue that NotCleanReason reports as inside out.
                    //   Only tiny ones: a thin one may be a real foil that merely has the wrong orientation, which is reported,
                    //   not deleted. A cavity (enclosed) is a legitimate result and stays. (The exact sign of the volume is a
                    //   pre-filter: the nesting test flags only inside-out components, but builds trees)
                    if (zeroVolume) {
                        int[] ids = comp.ToArray();
                        remove.Add(ids);
                        before1216.Add(ids);
                        infos.Add(removed_info(comp.Count, sum, volume, largest, bounds, RemovalReasons.ZeroVolume));
                        continue;
                    }
                    if (tiny) {
                        int[] ids = comp.ToArray();
                        if (gs.MeshPostRepairCleanup.volume_sign(Mesh, ids) < 0) {
                            (inverted ?? (inverted = new List<int[]>())).Add(ids);
                            (invertedInfos ?? (invertedInfos = new List<RemovedComponentInfo>())).Add(removed_info(comp.Count, sum, volume, largest, bounds, RemovalReasons.InsideOutResidue));
                        }
                    }
                    continue;
                }
                // never as thin a component that holds real volume for its area (a sphere has |V| = 0.094 A^1.5, a slab
                // of thickness h about h A / 2): thin by the bound but not by its shape, it is kept and counted
                // (ScaleDisparity, not clean). Tiny components go, as decided (SAFE_ROUNDING.md section 1). (Before the
                // rule of #1216, so that such a component is counted as it was)
                if (tiny == false && Math.Abs(volume) >= 1e-3 * sum * Math.Sqrt(sum)) {
                    ScaleDisparity++;
                    if (scaleDisparityLocated == false) {
                        scaleDisparityAt = bounds.Center;
                        scaleDisparityLocated = true;
                    }
                    continue;
                }
                int[] edited = comp.ToArray();
                before1216.Add(edited);
                // the rule of #1216
                Before b = before_of(comp);
                RemovalReasons reason;
                if (b == null || b.Exact == false)
                    reason = RemovalReasons.NotMeasured;
                else if (b.BelowResolution)
                    reason = RemovalReasons.BelowResolution;
                else if (defect)
                    reason = RemovalReasons.StillDefective;
                else if (volume_changed(b, comp))
                    reason = RemovalReasons.VolumeChanged;
                else if (zeroVolume)
                    // (numerically zero after the edits, though neither below the resolution before nor changed by a factor 2:
                    // its area has grown; no thickness is left that its coordinates can tell from zero, #1067)
                    reason = RemovalReasons.ZeroVolume;
                else
                    continue;
                remove.Add(edited);
                RemovedComponentInfo info = reason == RemovalReasons.NotMeasured ? removed_info(comp.Count, sum, volume, largest, bounds, reason)
                    : removed_info(comp.Count, b.Area, b.Volume, b.Largest, bounds, reason);
                // (what makes the repair not clean: a solid of ReportUlps ulps and ReportBoundFraction of the bound or more that did
                // not survive the repair)
                info.Resolvable = reason == RemovalReasons.NotMeasured || (reason != RemovalReasons.BelowResolution && b.BelowReport == false);
                if (reason == RemovalReasons.ZeroVolume) {
                    // (as it is now: what the report says of a zero volume)
                    bool resolvable = info.Resolvable;
                    info = removed_info(comp.Count, sum, volume, largest, bounds, reason);
                    info.Resolvable = resolvable;
                }
                infos.Add(info);
            }
            // never all of a non-empty mesh whose input was itself thin or tiny (#985, KeepWhenEmptied): the scale is that
            // of the largest component, so a flattened or long thin solid is thin or tiny by its own diagonal. Then nothing
            // is removed (every component stays, so that no cavity is lost) and each is counted as ScaleDisparity: the
            // repair is not clean. Without KeepWhenEmptied a result of thin pieces only goes (the slivers of A - A',
            // owner 2026-11-16). Judged on what the rule before #1216 would remove, so that the result and its verdict are
            // those of before where that rule would have emptied the mesh
            if (KeepWhenEmptied && before1216.Count > 0) {
                var all = new List<int[]>(before1216);
                if (inverted != null)
                    all.AddRange(flagged_inverted(inverted, before1216));
                int triangles = 0;
                foreach (int[] comp in all)
                    triangles += comp.Length;
                if (triangles == Mesh.TriangleCount) {
                    // (the first guard is equivalent: a component kept in the loop for its volume has triangles that are not in all, so it never gets here)
                    if (scaleDisparityLocated == false && all.Count > 0 && all[0].Length > 0) {
                        AxisAlignedBox3d first = AxisAlignedBox3d.Empty;
                        foreach (int t in all[0]) {
                            Index3i tv = Mesh.GetTriangle(t);
                            first.Contain(pos(tv.a)); first.Contain(pos(tv.b)); first.Contain(pos(tv.c));
                        }
                        scaleDisparityAt = first.Center;
                        scaleDisparityLocated = true;
                    }
                    ScaleDisparity += all.Count;
                    KeptWhenEmptied += all.Count;
                    return 0;
                }
            }
            if (inverted != null) {
                // (the nesting is judged on the mesh without the edited components that go, as they are removed before: a
                // tiny solid that encloses a residue does not make it a cavity; a copy with the same ids. Only the
                // components it flags as inside out go. Since #1216 fewer edited components go, which changes the nesting
                // depth of what they enclose: a residue goes only if it is inside out both without the components that go
                // now and without those the rule before #1216 removed, so that nothing goes that stayed before)
                bool same = remove.Count == before1216.Count;
                var old = new HashSet<int[]>(same ? new List<int[]>() : flagged_inverted(inverted, before1216));
                var flaggedInfos = new List<RemovedComponentInfo>();
                foreach (int[] comp in flagged_inverted(inverted, remove))
                    if (same || old.Contains(comp)) {
                        remove.Add(comp);
                        flaggedInfos.Add(invertedInfos[inverted.IndexOf(comp)]);
                    }
                infos.AddRange(flaggedInfos);
            }
            for (int i = 0; i < remove.Count; ++i) {
                foreach (int t in remove[i])
                    remove_triangle(t, true);
                count += remove[i].Length;
                RemovedComponents++;
                RemovedComponentInfos.Add(infos[i]);
                if (infos[i].Resolvable)
                    RemovedResolvable++;
            }
            if (count > 0) {
                RemovedTriangles += count;
                if (atPosition != null) {
                    atPosition.Clear();
                    foreach (int vid in Mesh.VertexIndices())
                        position_add(vid, Mesh.GetVertex(vid));
                }
                rebuild_tree();
            }
            return count;
        }

        // of the tiny inside-out candidates, those that are inside out in the mesh without the components of gone (in the
        // order of the candidates)
        List<int[]> flagged_inverted(List<int[]> candidates, List<int[]> gone)
        {
            var rest = new DMesh3(Mesh);
            foreach (int[] comp in gone)
                foreach (int t in comp)
                    rest.RemoveTriangle(t);
            var flagged = new bool[Mesh.MaxTriangleID];
            foreach (int[] fc in gs.MeshPostRepairCleanup.FindInvertedComponents(rest))
                foreach (int t in fc)
                    flagged[t] = true;
            var result = new List<int[]>();
            for (int i = 0; i < candidates.Count; ++i)
                if (flagged[candidates[i][0]])
                    result.Add(candidates[i]);
            return result;
        }

        static RemovedComponentInfo removed_info(int triangles, double area, double volume, double largest, AxisAlignedBox3d bounds, RemovalReasons reason)
        {
            double thickness = area > 0 ? 2 * Math.Abs(volume) / area : 0;
            return new RemovedComponentInfo() { Triangles = triangles, Area = area, Volume = volume, Thickness = thickness, ThicknessUlps = thickness / ulp(largest), Bounds = bounds, Reason = reason };
        }

        // whether the edits changed the volume of the component by more than a factor 2, or its sign: exact, the volume sum of
        // the component now against the one measured before the edits (ExactPredicates.VolumeSumsDifferByMoreThan). A sum that
        // cannot be formed now (a coordinate not finite) counts as changed. The two sums are taken relative to different corners,
        // which does not matter: the component is closed, and DMesh3 keeps the triangles across every edge consistently
        // oriented, so the sum is the same for every reference point
        bool volume_changed(Before b, List<int> comp)
        {
            component_arrays(Mesh, comp, out double[] xyz, out int[] corners);
            if (ExactPredicates.TryVolumeSum6Exact(xyz, corners, out System.Numerics.BigInteger total, out int exponent) == false)
                return true;
            return ExactPredicates.VolumeSumsDifferByMoreThan(b.Total, b.Exponent, total, exponent, 1);
        }

        /// <summary>
        /// Whether a closed sheet has a numerically zero volume (#1067, #1191): its thickness 2 |V| / area is below the unit in the
        /// last place of its largest coordinate, decided exactly for the computed area. The rule is 2 |V| &lt; t with
        /// t = ulp(largest) * area, area the floating-point sum of the triangle areas (an exact area is a sum of square roots; the
        /// rule is defined with the computed one, so the same input gives the same answer, and the 2^k scales give it bit for bit),
        /// and |V| exact: 6 |V| = |S|, S the sum of the determinants relative to the first vertex of the component, exact
        /// (ExactPredicates.TryCompareAbsVolume6, whose filter is the proven bound of VolumeSign and which evaluates in integers
        /// where the filter cannot decide; |S| &lt; 3 t is compared exactly). The unproven floating-point margin
        /// (n + 16) u sum |pa-o||pb-o||pc-o| no longer decides a removal; it serves a keep shortcut only: a component whose
        /// computed volume exceeds the threshold by 8 times that margin is kept without the exact test (a speed measure for the
        /// many thick components; where it were wrong the sheet is kept, as before #1191). volume = the sum of the triple
        /// products (relative to a point of the component) over 6; tripleNorms = the sum of |pa-o| |pb-o| |pc-o| over the
        /// triangles. Not decided (a coordinate or t not finite, t zero or subnormal): false, the sheet stays. (The floor on t breaks the
        /// 2^k invariance only below t of 2^-1022, coordinates of about 1e-100 and smaller; such components are tiny and go as such.)
        /// </summary>
        internal static bool numerically_zero_volume(DMesh3 mesh, List<int> comp, double volume, double area, double largest, double tripleNorms, double ulps = 1)
        {
            // (ulps: a power of two, so ulps * ulp(largest) is exact; 1 for the rule of #1067, ResolutionUlps and ReportUlps for
            // those of #1216)
            return volume_below(mesh, comp, volume, tripleNorms, ulps * ulp(largest) * area);
        }

        /// <summary>
        /// whether a closed sheet is thinner than length: 2 |V| &lt; length * area, as numerically_zero_volume decides it (exact for the
        /// computed threshold; the 2^k scales give the same answer where length scales with them)
        /// </summary>
        internal static bool thinner_than(DMesh3 mesh, List<int> comp, double volume, double area, double tripleNorms, double length)
        {
            return volume_below(mesh, comp, volume, tripleNorms, length * area);
        }

        // 2 |V| < t, exactly for the given t (see numerically_zero_volume). The keep shortcut is a floating-point margin: the
        // computed volume is the sum of n terms a . (b x c) / 6 with a, b, c the corners minus a point of the component. To
        // first order in u = 2^-53: the three differences are off by u each (3 u |a||b||c|), the cross product by at most
        // 2 u (|b_i c_j| + |b_j c_i|) per component (below 4 u |b||c| in length), the dot product by 3 u |a||b x c|, the
        // division by u: below 11 u |a||b||c| / 6 per term; the sum of the n terms adds at most (n - 1) u times the sum of
        // their absolute values. Together below (n / 6 + 2) u sum |a||b||c| (the review of #1216 counted more coarsely:
        // (0.87 n + 8.7) u sum). The shortcut asks for 8 (n + 16) u sum, 9 times the coarser count or more. A first-order
        // count, not a formal proof; where it were wrong the answer is "not below": the sheet of #1067 stays, with
        // ResolutionUlps the component is judged by its defects and its volume, with the report thresholds a removal counts
        // as resolvable. All err to the side of keeping and of reporting
        static bool volume_below(DMesh3 mesh, List<int> comp, double volume, double tripleNorms, double t)
        {
            return volume_below(comp.Count, () => { component_arrays(mesh, comp, out double[] xyz, out int[] corners); return (xyz, corners); },
                volume, tripleNorms, t);
        }

        // volume_below for triangleCount triangles given as arrays (xyz: the positions, each once, in the order of their first corner;
        // corners: three indices into them per triangle, the first triangle's first corner the reference point), built only where the
        // floating-point filter does not decide
        static bool volume_below(int triangleCount, Func<(double[] xyz, int[] corners)> arrays, double volume, double tripleNorms, double t)
        {
            if (!(t >= ExactPredicates.MinNormal) || double.IsInfinity(t) || double.IsNaN(volume))
                return false;
            double margin = (triangleCount + 16) * 1.1102230246251565e-16 * tripleNorms;
            if (2 * (Math.Abs(volume) - 8 * margin) >= t)
                return false;
            var (xyz, corners) = arrays();
            return ExactPredicates.TryCompareAbsVolume6(xyz, corners, t, out int sign) && sign < 0;
        }

        /// <summary>
        /// numerically_zero_volume for a closed surface given as triangles over arrays (see volume_below): the same rule, the same sums
        /// (volume, area, largest, tripleNorms relative to the first corner of the first triangle), for a surface that is no component of a mesh
        /// (eg an open component of a mesh with its boundary loops capped, MeshRobustRepair.ProvenancePositions)
        /// </summary>
        internal static bool numerically_zero_volume(int triangleCount, Func<(double[] xyz, int[] corners)> arrays, double volume, double area,
            double largest, double tripleNorms, double ulps = 1)
        {
            return volume_below(triangleCount, arrays, volume, tripleNorms, ulps * ulp(largest) * area);
        }
    }
}
