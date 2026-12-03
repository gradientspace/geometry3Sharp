// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using g3;

namespace gs
{
    /// <summary>
    /// Alpha wrapping with an offset (Portaneri, Rouxel-Labbé, Hemmer, Cohen-Steiner, Alliez, "Alpha Wrapping
    /// with an Offset", ACM TOG 2022): a closed, oriented, 2-manifold surface without self-intersections that
    /// strictly encloses any input: triangle soups, open or non-manifold meshes, degenerate triangles, point
    /// clouds. The result is computed, not repaired, so it does not depend on the input being valid.
    ///
    /// The method refines and carves a 3D Delaunay triangulation (Delaunay3), starting from a box around the
    /// input. A ball of radius Alpha "flows" in from outside through Delaunay facets it fits through (the smallest
    /// empty ball through the facet's vertices, the paper's Phi(f), larger than Alpha; TraverseByEmptyBall); a cell it
    /// reaches is carved (marked outside), unless
    ///   1. the Voronoi edge dual to the facet crosses the offset surface (the points at distance Offset from
    ///      the input): its first crossing, coming from outside, is inserted as a Steiner point;
    ///   2. the cell intersects the input: the projection of its circumcenter onto the offset surface is
    ///      inserted.
    /// The result is the boundary between the outside and the remaining cells, made manifold by moving
    /// outside cells around non-manifold edges and vertices to the inside.
    ///
    /// Guarantees (with the exact predicates of Delaunay3; the result vertices are the triangulation vertices,
    /// no rounding):
    ///   - closed, consistently oriented (outwards), 2-manifold, no self-intersections;
    ///   - the input is strictly inside: no outside cell comes closer than 1e-6 * Offset to it (the margin of
    ///     the floating-point distance tests);
    ///   - no triangle of the result touches or crosses a triangle of the input (exact tests; measured: 0 of 2.67M triangles
    ///     on 20 Thingi10K meshes), and the vertices keep the Offset from it (minimum 1.000 Offset measured);
    ///     MeshRobustRepair's simplification (SimplifyAlphaWrap) and quality pass keep the first part (they skip an operation
    ///     whose new triangles touch the input), their vertices stay at least about 0.35 Offset away (measured);
    ///   - the vertices lie on the offset surface (up to rounding; with the opt-in PullPinchPoints between Offset and 2 Offset
    ///     from the input), so between them the result can come closer
    ///     to the input than Offset (by the sagitta of the triangles); it stays within about Offset + Alpha (2 Offset + Alpha
    ///     with PullPinchPoints) where the facets come from carving. Where the manifold step moved cells inside it can reach farther (measured
    ///     up to 8.8 (Offset + Alpha) without RefineNonManifold, 1.1 with it, on an 800 mesh Thingi10K sample).
    /// Alpha controls the detail: cavities and gaps narrower than about 2 * Alpha are not entered (they are
    /// wrapped over), and the result has triangles with a circumradius of at most about Alpha. Smaller Alpha =
    /// more detail, more triangles, more time (about 1 / Alpha^2). Offset keeps the result away from the input.
    /// Typical values: Alpha 1/100 to 1/20 of the bounding box diagonal, Offset 1/30 of Alpha.
    ///
    /// Triangle shape (derived here, not a claim of the paper; up to rounding and the contact margin, with Offset
    /// below Alpha / 2): every Steiner point is at least min(Offset, Alpha - Offset) from every other vertex (a rule 1
    /// point is the center of an empty ball larger than Alpha, unless a circumcenter on its dual edge is not finite and
    /// the edge is replaced by a long normal segment, see clamp_center; a rule 2 point lies that deep inside an empty
    /// circumsphere, see rule_projection). So a result triangle with a circumradius of at most Alpha has a min angle of
    /// at least asin(min(Offset, Alpha - Offset) / (2 Alpha)) = asin(Offset / (2 Alpha)) (0.95 degrees at the defaults, 2.9 degrees at Alpha = 10 Offset) and a max
    /// angle of at most 180 degrees minus twice that. Larger triangles, without an angle bound, come from the manifold
    /// step (outside cells moved inside, up to 179 degrees), from rejected Steiner points (Counts["rejected_points"]) and
    /// from PointLimitReached. RefineNonManifold refines at the spots where the manifold step would move cells first, which
    /// removes most of them (an 800 mesh Thingi10K sample at Alpha = 10 Offset: triangles below 0.5 degrees 28 -> 5, above
    /// 170 degrees 327 -> 40). Rule 2 points projected from the clamped dual edge (Counts["projection_fallbacks"], none
    /// measured) have no separation bound.
    ///
    /// Exception to the separation: on the retry after box corners on the result, a pinch point for an outside cell with a box corner (Counts["pinch_corner_points"], flat
    /// input: the huge cells above and below a plane of Steiner points) only lies strictly inside the cell's circumsphere, so
    /// it can be closer to a vertex than that and the triangles around it have no angle bound. The retry of Compute() after box
    /// corners on the result refines at non-manifold spots even with RefineNonManifold off.
    ///
    /// Not covered by the guarantees: with MaxSteinerPoints reached (PointLimitReached) the box corners can be
    /// vertices of the result.
    ///
    /// Supported input range (docs/QA.md 2.5a): the largest coordinate magnitude lies in [2^-128, 2^128] (about 3e-39
    /// to 3e38), no coordinate is subnormal (below 2^-1022, about 2.2e-308), and the extent of the input is zero (a single point)
    /// or at least 2^-40 of the largest magnitude; otherwise Compute() returns false with InvalidInput. Measured (sphere, relative
    /// alpha 5, relative offset 100): usable between 2^-160 and 2^160; at 2^+-180 and 2^+-200 the wrap degrades or runs for minutes.
    ///
    /// Implemented from the paper, no code taken over (docs/SOURCES.md).
    /// </summary>
    public class MeshAlphaWrap
    {
        public enum WrapStatus
        {
            Success = 0,
            /// <summary> no triangles and no points </summary>
            EmptyInput = 1,
            /// <summary> non-finite coordinates, finite ones whose box (with its margin) does not fit doubles, or coordinates outside the supported range (class comment) </summary>
            InvalidInput = 2,
            /// <summary> Alpha / Offset not positive (eg relative values for an input of zero size) </summary>
            InvalidParameters = 3,
            Cancelled = 4,
            /// <summary>
            /// MaxSteinerPoints reached: the refinement stopped early. Result is set and has all the guarantees
            /// (closed, manifold, encloses the input), but has less detail than requested.
            /// </summary>
            PointLimitReached = 5,
            /// <summary>
            /// internal failure (should not happen), see Error; also if the result misses the guarantees (not closed,
            /// bowtie vertices; for a Success result also box corners on it or rejected rule 1 Steiner points): Result
            /// is then kept for diagnostics
            /// </summary>
            Failed = 6
        }

        /// <summary> input triangles (any mesh: soup, open, non-manifold); vertices without triangles are used as points </summary>
        public DMesh3 Mesh;
        /// <summary> additional input points (point cloud) </summary>
        public List<Vector3d> Points = new List<Vector3d>();

        /// <summary> ball radius (detail). If not positive: bounding box diagonal / RelativeAlpha </summary>
        public double Alpha = 0;
        public double RelativeAlpha = 20;
        /// <summary> distance of the result to the input. If not positive: bounding box diagonal / RelativeOffset </summary>
        public double Offset = 0;
        public double RelativeOffset = 600;

        /// <summary> stop refining after this many Steiner points (status PointLimitReached) </summary>
        public int MaxSteinerPoints = 2000000;
        /// <summary>
        /// Raw-size budget (0 or less = off, the default): if EstimatedTriangles, the size of the result estimated from the input before
        /// the refinement, is above this, Alpha and Offset are both scaled by sqrt(EstimatedTriangles / MaxEstimatedTriangles) (the size
        /// goes with 1 / Alpha^2; the ratio Offset / Alpha, and with it the angle bound of the class doc, stays), and AlphaCoarsening
        /// reports the factor (UsedAlpha and UsedOffset are the coarsened values). Unlike MaxSteinerPoints, which stops a refinement under
        /// way (PointLimitReached, the box corners can be on the result), the coarsened wrap is a complete wrap with all the guarantees, at
        /// the larger alpha: cavities and gaps up to about 2 * UsedAlpha are wrapped over. The wrap's time and its simplification's go with
        /// its size, not with the input's triangle count (issue #694: a closed sphere of 260 triangles flattened onto a plane gave 211,614
        /// triangles at diagonal / 300). The budget is on the estimate, not a bound on the result. Measured (EstimateDensity): the estimate
        /// is about twice the size of a closed solid and about the size of a closed surface of zero volume, so the result is about half the
        /// budget or the budget. An open input is wrapped on both sides of every sheet, so the area of its open components counts twice
        /// (issue #1113; a component is open if a chain of its boundary edges has a bounding box diagonal above 4 * alpha, see
        /// AlphaWrapEstimate): the result is about the budget there too, where it was twice the budget before. Vertices are welded
        /// by the cells of Alpha / 8, so corners that differ by rounding are one vertex, and a crack wider than a cell is an opening of its own. The area counts every input triangle, also
        /// duplicated faces, nested shells and interior walls that the wrap does not follow: their estimate is higher still, and the wrap
        /// coarser than the budget needs. Input points and segments have no area: an input of only points or segments is not coarsened.
        /// A budget far below the input's detail gives an alpha up to the size of the input (MaxEstimatedTriangles = 1: about the
        /// bounding box diagonal), a wrap of a few triangles around it; there is no lower bound.
        /// The estimate has an offset band (issue #1593; EstimatedRimTriangles, RimDensity, SharpDensity, SheetOffsetDensity): the rim of an open
        /// sheet or thin plate, the sharp edges of a solid and a sheet at a small Offset need triangles of the offset's size, which no density of
        /// Alpha has. Measured at the defaults: result / EstimatedTriangles 0.79 for an open curved sheet (7.8 before the band), 0.84 for a plate
        /// 1 x 1 x 1e-4 (4.0), 0.96 for two cubes with a gap of 1e-2 at relative alpha 5 (6.7), 0.82 at alpha / offset = 50 (4.8 at 25); closed
        /// solids 0.5 to 1.3. Alpha and Offset are coarsened together until the estimate with the band is the budget. A closed solid without sharp
        /// edges, at the size of its Alpha, has no band and the estimate it had. A part thin in two directions (a rod, a wire) counts as a plate
        /// (the estimate is then too high, a coarser wrap than needed, never too low); the thin test needs a consistently oriented surface.
        /// </summary>
        public int MaxEstimatedTriangles = 0;
        /// <summary>
        /// Upper limit of the coarsening that MaxEstimatedTriangles applies (0 or less = no limit, the default; a value below 1 counts as 1,
        /// no coarsening): AlphaCoarsening is at most this, so alpha and offset are at most this many times the requested ones, and the
        /// result can be above the budget. Without it a small budget can multiply alpha by any factor, and the coarser wrap closes every
        /// cavity whose opening is narrower than about 2 * UsedAlpha: a hollow part behind a narrow neck is filled once alpha passes the
        /// neck (mesh 40118 of the 800 sample: coarsening 1.22 keeps the neck, 1.5 and above fill 34 % of the volume). Only with a budget.
        /// </summary>
        public double MaxAlphaCoarsening = 0;
        /// <summary>
        /// Density of the size estimate: EstimatedTriangles = EstimateDensity * (area of the input triangles, open components twice) / Alpha^2 + EstimatedRimTriangles. Measured (issue #694;
        /// relative alpha 50 to 200): closed solids (sphere, boxes, a plate of 1/100 thickness) 1.35 to 1.7 triangles per area / Alpha^2, so
        /// the estimate is about twice their size; a closed surface of zero volume (a sphere flattened onto a plane: the wrap covers both
        /// sheets, at the double density of zero thickness, see TraverseByEmptyBall) 3.0 to 3.3, about the estimate; an open sheet (a disc:
        /// the wrap covers its two sides, twice its area) 6.0 to 6.6, which EstimatedTriangles counts for open components (twice the area).
        /// </summary>
        public const double EstimateDensity = 3.0;
        /// <summary>
        /// Triangles per unit of rim length / Offset (issue #1593): the wrap goes around the boundary of an open sheet (and the rim of a thin
        /// plate) at the radius of the offset, with triangles of the offset's size. Measured on a curved sheet at alpha 0.012 to 0.12 and
        /// alpha / offset 4 to 50: 0.7 to 1.0 (the fit result = a / alpha^2 + b / alpha, b = 1.0 L / offset at ratio 50); 1.2 is above it.
        /// </summary>
        public static readonly double RimDensity = 1.2;
        /// <summary>
        /// Triangles per unit of sharp edge length / Offset of a closed solid (dihedral turn above 45 degrees): the empty ball touches a
        /// convex edge from outside. Measured: two cubes with a gap of 1e-2 at alpha 0.28 and offset 1.2e-3: 986 triangles, 12 of edge length, 0.14; cubes
        /// at smaller alpha (alpha / offset up to 50) show no rim term at all (result about 0.5 of the bulk estimate), so this only covers the first case.
        /// </summary>
        public static readonly double SharpDensity = 0.15;
        /// <summary>
        /// A sheet (open component, or half the area of a thin closed one) needs, beyond the bulk, SheetOffsetDensity * area / alpha^2 *
        /// (alpha / offset - SheetOffsetRatio) triangles: the wrap at the distance of the offset from a flat sheet follows it with triangles of
        /// about alpha * offset size. Measured on the curved sheet (area 1.04; 512 and 2048 triangles give the same): the sheet part of the
        /// result is (1.3 + 0.51 alpha / offset) * area / alpha^2 at alpha / offset 4 to 50, the bulk estimate (both sides) 6 area / alpha^2.
        /// </summary>
        public static readonly double SheetOffsetDensity = 0.6;
        /// <summary> see SheetOffsetDensity </summary>
        public static readonly double SheetOffsetRatio = 8.0;
        /// <summary> the ratio Alpha / Offset the estimate's offset band is computed with at most (a tiny offset would make the band infinite or, for an input with no sheet, 0 times infinite) </summary>
        public static readonly double MaxOffsetRatio = 1e6;
        /// <summary>
        /// Refine at the non-manifold spots of the carved surface before the manifold step (default true): the outside
        /// cells that the manifold step would move inside get a Steiner point on the offset surface, and the refinement
        /// continues (up to 10 rounds). The facets of moved cells were never gates (circumradius above Alpha, caps up to
        /// 179 degrees, the result up to several Offset + Alpha from the input); with the refinement most spots become
        /// manifold by carving, which keeps the bounds of the class doc there; the spots that remain are made manifold as
        /// before, without a bound. Costs about 20 % more time at Alpha = 10 Offset. The extra points count against
        /// MaxSteinerPoints: a wrap that reaches it here ends with PointLimitReached (the guarantees of that status), where
        /// it had Success without the refinement. A rule 1 point rejected during the refinement fails the result check as
        /// any other (Failed, then the retry with the other box).
        /// false: the manifold step alone, as before (the order of its candidates differs only where the old score rounded
        /// two volumes to the same value). Default on: owner decision 2026-11-02, with the time cost above.
        /// </summary>
        public bool RefineNonManifold = true;
        const int MaxNonManifoldRounds = 10;

        /// <summary>
        /// Opt-in (default false): a third kind of Steiner point for the refinement at non-manifold spots (RefineNonManifold), for the
        /// outside cells for which neither point on the offset surface keeps the separation of the class doc. The projection of the
        /// cell's circumcenter onto the offset surface is moved back along the line to the circumcenter until it lies
        /// min(Offset, Alpha - Offset) inside the circumsphere. Such a point keeps the separation, but it is not on the offset surface:
        /// it is used only if it is at most 2 Offset from the input.
        /// With it, most spots become manifold by carving instead of being left to the manifold step. The manifold step put large
        /// facets on the result there, with no angle bound and far from the input: those were the result triangles below the angle
        /// bound (docs/design/ALPHA_WRAP_MANIFOLD_QUALITY.md; 480 procedural wraps: 78 such triangles on 43 wraps, 0 on those with
        /// the option, +0.55 % triangles, about the same time). This is a measurement, not a bound: the remaining flips can still
        /// expose such facets (section 4 of the note: 1 triangle in one rotated frame, 0 there without the option).
        /// Counts["pinch_pulled_points"]: the pulled points inserted.
        /// <para>Relaxed promise: with this option the result vertices lie between Offset and 2 Offset from the input (up to
        /// rounding), not on the offset surface. All other guarantees of the class doc are the same: closed, manifold, the input
        /// strictly inside, the separation and the angle bound on triangles with a circumradius of at most Alpha. The facets the
        /// manifold step still moves have no bound, as without the option. Without RefineNonManifold (and outside the retry after
        /// box corners) it does nothing. Whether it becomes the default is an owner decision (800-run gate in the PR).</para>
        /// </summary>
        public bool PullPinchPoints = false;
        /// <summary> the band of PullPinchPoints: a pulled point at most this many offsets from the input </summary>
        internal const double PullMaxOffsets = 2.0;

        /// <summary>
        /// Refine result facets whose smallest angle is below this (degrees; 0 = off) before the manifold step: such a
        /// facet gets the center of its surface Delaunay ball as a Steiner point (where its dual Voronoi edge crosses the
        /// offset surface, as rule 1), otherwise the projection of its inside cell's circumcenter onto the offset surface
        /// (as rule 2), and the refinement continues, up to 10 rounds. This is the quality rule of Delaunay refinement on
        /// surfaces (Chew 1993; Boissonnat and Oudot 2005), with the separation of the class doc as the guard: a point is
        /// used only if it is at least min(Offset, Alpha - Offset) from every vertex (the center of an empty ball of that
        /// radius, or that deep inside an empty circumsphere), so the refinement terminates and the angle bound of the class
        /// doc holds. Facets that get no such point stay. It runs after RefineNonManifold, which then runs once more (the
        /// new points can make new pinches). Costs a few percent of triangles (docs/design/ALPHA_WRAP_PAPER_NOTES.md
        /// section 7: the 1 %-worst angle 17.8 -> 20.4 degrees on Thingi10K meshes, with TraverseByEmptyBall). The extra
        /// points count against MaxSteinerPoints (PointLimitReached, as RefineNonManifold). 15 is a measured choice
        /// (section 7: 20 degrees gives more triangles, +6.8 %, and larger largest angles), not a derived bound (Chew's surface bound is 30 degrees); at 60 and
        /// above every facet counts as poor and the rounds run to their limit; NaN or a value &lt;= 0 turns it off.
        /// </summary>
        public double RefineMinAngleDegrees = 15;
        const int MaxQualityRounds = 10;

        /// <summary>
        /// Threads of the carving (0 = all cores, or one thread when Compute runs on a thread-pool thread, ie inside a caller
        /// that is parallel already; 1 = one thread). The result is the same for every value: the carving processes its queue in
        /// rounds of gates whose cells do not overlap, chosen and committed in a fixed order (docs/design/ALPHA_WRAP_ROUNDS.md),
        /// so only the time depends on it. The same threads run the trial passes of the pinch refinement and the manifold step
        /// (the same result as one thread, bit for bit). They live for one Compute(); between parallel loops they spin for at
        /// most about a millisecond, then block.
        /// </summary>
        public int MaxThreads = 0;
        /// <summary> (tests) the threads the last main carving used (from MaxThreads) </summary>
        internal int UsedThreads { get; private set; }
        /// <summary>
        /// (tests) gates per round of the carving (Alpha Wrap 3.0 lever (B), docs/design/ALPHA_WRAP_ROUNDS.md); 0 = one gate at
        /// a time: the order, and the result bit for bit, of the serial loop before the rounds
        /// </summary>
        internal int RoundWindow = 256;
        /// <summary> (tests) a round takes at most the queue's size divided by this (at least 1, at most RoundWindow) gates </summary>
        internal int RoundQueueDivisor = 64;

        /// <summary>
        /// (tests) gates by the paper's Phi(f) (Definition 2: the smallest empty ball through the facet's vertices, along
        /// its dual Voronoi edge) instead of the facet's circumradius (false: the circumradius, as before). Phi(f) is at
        /// least the circumradius, so more facets are gates: the obtuse facets whose circumcircle is smaller than alpha
        /// but whose empty balls are not. It removes most result triangles above 150 degrees, and the quality refinement
        /// needs it (with the circumradius, its points leave such caps, up to 178 degrees). Costs triangles on thin sheets,
        /// as the paper's wrap does (a plate of thickness 0 at Alpha = diagonal / 300: twice the triangles, like CGAL's
        /// alpha wrap there; a plate of 1e-3: +24 %)
        /// </summary>
        internal bool TraverseByEmptyBall = true;

        /// <summary> make the result 2-manifold (otherwise it can have non-manifold edges and vertices, which DMesh3 rejects; for tests) </summary>
        internal bool MakeManifold = true;
        /// <summary> if the result misses the guarantees, wrap once more with a different box margin (off: for tests of the result check) </summary>
        internal bool RetryWithOtherBox = true;
        /// <summary> for tests: the first wrap with the box of the retry (different margins on each side), no retry </summary>
        internal bool StartWithOtherBox = false;
        /// <summary> for tests: rejects the insertion of a Steiner point of the given rule (1 or 2) when it returns true </summary>
        internal Func<int, bool> RejectInsertF;
        /// <summary> for tests: rule 2 always projects the clamped end of the dual edge (the fallback path) </summary>
        internal bool ForceProjectionFallback = false;
        bool asymmetricBox;
        // the retry after a result with box corners: the refinement at non-manifold spots runs even if RefineNonManifold is off
        // (without it the manifold step moves the cells with box corners inside, which is what failed)
        bool forceRefineNonManifold;

        /// <summary>
        /// Opt-in (default false; off, Compute() is the one before, bit for bit): snap the result back onto the input (issue #1478). After a
        /// successful wrap, every result vertex moves to its nearest point on the input triangles, as far as an exact check of its one ring
        /// allows: no degenerate triangle (the threshold of MeshRobustRepair.NotCleanReason), no flipped triangle, no self-intersection
        /// (exact). A refused move is tried at 1/2, 1/4 and 1/8 of the way, up to four rounds, in deterministic independent-set sub-rounds
        /// evaluated in parallel (MaxThreads), so the result does not depend on MaxThreads. The result stays closed, 2-manifold,
        /// consistently oriented and free of self-intersections (by induction over the checked moves) and keeps the wrap's topology.
        /// <para>What it gives up: the input is no longer strictly inside, the result no longer keeps the Offset from the input and it
        /// touches the input at every moved vertex (the guarantees of the class doc on the input, the offset band and the separation do
        /// not hold for the snapped result). The triangle shape is not kept either: at sharp convex edges of the input the wrap's rounding
        /// strip is flattened onto the edge, into slivers (measured on 66 procedural configurations, median: triangles with a smallest angle
        /// below 5 degrees 0.5 % -> 4.2 %, with a largest above 170 degrees 0.2 % -> 2.9 %, the smallest angle down to about 0); the angle
        /// bound of the class doc does not hold. SnapReport measures the result's angles.</para>
        /// <para>What it gains: the offset error leaves most of the surface (median 98 % of the vertices on the input; accuracy spikes: the
        /// median sample distance from 1e-3 to about 1e-9 of the diagonal at Alpha = diagonal / 100, Offset 1e-3). What it does not change:
        /// the worst point; concavities and gaps the ball did not enter stay bridged (the Alpha floor), and at sharp convex edges a share of
        /// the Offset remains. The replacement guarantee is SnapReport: a certified two-sided Hausdorff interval between the snapped result
        /// and the input triangles. Input points without triangles are not snap targets (an input of points only is not moved). The
        /// tetrahedra of ExtractTetMesh() are those of the wrap before the snap. The snap pass follows MaxThreads; the Hausdorff report runs
        /// MeshHausdorffDistance's own parallel loops whatever MaxThreads is (neither result depends on the threads). Guide:
        /// docs/guides/repair-and-wrapping.md.</para>
        /// </summary>
        public bool SnapToInput = false;

        /// <summary> the report of SnapToInput (null unless the snap ran in the last Compute()) </summary>
        public sealed class SnapToInputReport
        {
            /// <summary> vertices of the result; those that reached their nearest input point, moved part of the way, or stayed </summary>
            public int Vertices, MovedFully, MovedPartly, NotMoved;
            /// <summary> trial moves refused, by the first check that refused them (a vertex has up to four trials per round) </summary>
            public int RefusedDegenerate, RefusedFlip, RefusedIntersection;
            /// <summary>
            /// two-sided Hausdorff distance between the snapped result and the input triangles (MeshHausdorffDistance, Symmetric, with
            /// CertifiedUpper: the interval contains the exact distance, rounding included). HausdorffConverged: the interval is narrower
            /// than HausdorffTolerance; if not (the subdivision budget ran out: min(64 T, 2^19) subdivisions for T triangles of both meshes, a
            /// ceiling that bounds the report's time, so on large wraps the interval is not narrowed and HausdorffConverged is false),
            /// HausdorffUpper is still a certified upper bound, only looser; it can be double.MaxValue where a triangle's bound could not be
            /// resolved before the budget ran out (rounding in a degenerate triangle). NaN if the distance could not be computed (no input
            /// triangles). The report's parallel loops (MeshHausdorffDistance) do not follow MaxThreads; its result does not depend on the threads.
            /// </summary>
            public double HausdorffLower = double.NaN, HausdorffUpper = double.NaN;
            /// <summary> the tolerance of the Hausdorff interval (0.1 UsedOffset) </summary>
            public double HausdorffTolerance;
            public bool HausdorffConverged;
            /// <summary> the smallest and the largest angle of the result's triangles (degrees), measured, no bound </summary>
            public double MinAngleDegrees = double.NaN, MaxAngleDegrees = double.NaN;
            /// <summary> the shares of the result's triangles with a smallest angle below 5 degrees, and with a largest angle above 170 degrees </summary>
            public double ShareBelow5Degrees = double.NaN, ShareAbove170Degrees = double.NaN;
            /// <summary> MovedFully / Vertices (1 for a result without vertices) </summary>
            public double MovedFullyShare { get { return Vertices > 0 ? (double)MovedFully / Vertices : 1; } }
        }

        /// <summary> output of SnapToInput (null if it did not run) </summary>
        public SnapToInputReport SnapReport;

        /// <summary> (tests) set up the snap pass before it runs </summary>
        internal Action<AlphaWrapSnapPass> ConfigureSnap;
        /// <summary>
        /// the ceiling of the snap's Hausdorff report: SnapHausdorffBudget(T, this) subdivisions for T triangles of both meshes (tests lower it).
        /// Measured (net10.0, cloud container, CertifiedUpper): about 15 to 25 us per subdivision, so 2^19 take about 7 to 13 s; the report's own
        /// pass before the subdivisions (a distance query per vertex and a bound per triangle, in parallel) took 0.25 s for 191k triangles. The
        /// thin plate of 1e-4 of the diagonal at Alpha = diagonal / 100, Offset 1e-4 (191k triangles) needs 1.36M subdivisions to converge (31 s);
        /// with the ceiling it gives a certified upper bound of about ten offsets in 8.7 s (benchmarks/WrapAccuracyProbe README)
        /// </summary>
        internal int SnapHausdorffMaxSubdivisions = 1 << 19;

        /// <summary> the subdivision budget of the snap's Hausdorff report: min(64 T, ceiling) for T triangles of both meshes </summary>
        internal static int SnapHausdorffBudget(long triangles, int ceiling)
        {
            return (int)Math.Max(1, Math.Min(64 * Math.Max(0, triangles), Math.Max(1, ceiling)));
        }

        /// <summary> return true to cancel (checked during the refinement and the manifold step); null = never </summary>
        public Func<bool> CancelF = () => { return false; };

        bool cancelled() { return CancelF != null && CancelF(); }

        // outputs
        public DMesh3 Result;
        public WrapStatus Status;
        /// <summary> why Compute() failed, otherwise null </summary>
        public string Error;
        /// <summary> the alpha and offset used (absolute) </summary>
        public double UsedAlpha, UsedOffset;
        /// <summary>
        /// the estimated size of the result at the requested alpha, set by Compute() whether or not MaxEstimatedTriangles is on (since #1593 it
        /// does not depend on it); 0 before, and for an input Compute() rejects before the alpha is known. It is EstimateDensity * area of the input
        /// triangles, open components counted twice / alpha^2, plus EstimatedRimTriangles. The open components are looked for always, which costs
        /// time in proportion to the input's triangle count (benchmarks/OpenSoupWrapBenchmark). Input segments and points are not counted. An upper
        /// bound on the procedural sheets, plates and cubes of issue #1593 (result / estimate 0.5 to 1.3 on closed solids, 0.4 to 1.0 on those), see MaxEstimatedTriangles
        /// </summary>
        public double EstimatedTriangles;
        /// <summary>
        /// the part of EstimatedTriangles that is the offset band (issue #1593): the sheets close to the input and the rims and sharp edges, set
        /// by Compute() together with it; 0 for a closed solid without sharp edges and for a thick one at a small alpha / Offset
        /// </summary>
        public double EstimatedRimTriangles;
        /// <summary>
        /// the factor by which MaxEstimatedTriangles scaled alpha and offset (1: not coarsened).
        /// The factor can overflow to positive infinity even when UsedAlpha and UsedOffset are finite.
        /// </summary>
        public double AlphaCoarsening = 1;
        /// <summary> time per phase, for diagnostics </summary>
        public Dictionary<string, long> PhaseMilliseconds = new Dictionary<string, long>();
        /// <summary> Steiner points, carved cells etc, for diagnostics </summary>
        /// <summary>
        /// Number of Steiner points of the exception to the separation bound (class comment: pinch points for cells with a box corner on
        /// the retry); 0 for a result without it. Those points can have no min-angle bound around them
        /// </summary>
        public int CornerPinchPoints { get; private set; }
        public Dictionary<string, long> Counts = new Dictionary<string, long>();
        /// <summary> the triangulation of the last Compute() (for tests) </summary>
        internal Delaunay3 Triangulation { get { return dt; } }
        /// <summary> (tet meshing) true if cell c of Triangulation is inside the wrap after the last successful Compute() </summary>
        internal bool IsInsideCell(int c) { return label_of(c) == Inside; }

        public MeshAlphaWrap(DMesh3 mesh)
        {
            Mesh = mesh;
        }

        public MeshAlphaWrap(IEnumerable<Vector3d> points)
        {
            Points = new List<Vector3d>(points);
        }


        const byte Inside = 0, Outside = 1;
        // cells closer than ContactTolerance * Offset to the input count as intersecting it (margin for the
        // floating-point distances): the result keeps at least that distance
        const double ContactTolerance = 1e-6;

        AlphaWrapOracle oracle;
        Delaunay3 dt;
        byte[] label = new byte[0];
        double alpha, offset, contact;
        /// <summary>
        /// A local alpha (default null = the uniform Alpha): the alpha at a point, absolute, in the input's units. The gate test of the carving
        /// (an alpha ball passes a facet if Phi(f) is larger than alpha) uses the value at the centroid of the facet, clamped to
        /// [AlphaFieldFloorOffsets * offset, alpha]: the field can only make the wrap finer than the (used) uniform alpha, never coarser, and
        /// not finer than 3 offsets, which keeps the Steiner separation of the class doc (min(offset, alpha - offset), with the floor value
        /// as alpha) and with it the termination. NaN counts as "no value here" (the uniform alpha). Nothing else of the wrap reads alpha, so
        /// the guarantees that do not depend on it stay as they are: the input is strictly inside (rules 1 and 2 decide on every carving, whatever the
        /// alpha), closed, consistently oriented, 2-manifold, no self-intersections. What changes is the detail: where the field is below the
        /// uniform alpha, cavities and gaps wider than about 2 * the local alpha are entered; the circumradius and angle bounds of the class doc
        /// hold with the local alpha (a facet whose radius is above the local alpha at its centroid is a gate). Where the field changes faster
        /// than the facets are large (a slope above about 0.5) a facet can be a gate for one of its neighbours and not for itself: the result is
        /// still a valid wrap, only less regular; MeshTetrahedralization grades its field with a slope of 0.25.
        /// The function is called from several threads (MaxThreads) and must be pure and thread-safe; for a deterministic result it must be a
        /// function of the point only. Not applied to the wrap's other passes (simplification, quality, feature pass): they take the uniform alpha.
        /// </summary>
        public Func<Vector3d, double> AlphaField;
        /// <summary> the smallest local alpha, in offsets (see AlphaField) </summary>
        public static readonly double AlphaFieldFloorOffsets = 3.0;
        double alpha_at(int c, int i)
        {
            if (AlphaField == null) return alpha;
            Index3i f = dt.FacetVertices(c, i);
            // (summed in the order of the vertex ids, so the two cells that share a facet get the same centroid to the last bit)
            int lo = Math.Min(f.a, Math.Min(f.b, f.c)), hi = Math.Max(f.a, Math.Max(f.b, f.c)), mid = f.a + f.b + f.c - lo - hi;
            Vector3d p = (dt.GetVertex(lo) + dt.GetVertex(mid) + dt.GetVertex(hi)) / 3.0;
            double a = AlphaField(p);
            return a < alpha ? Math.Min(alpha, Math.Max(a, AlphaFieldFloorOffsets * offset)) : alpha;
        }
        double diag;
        // distance of each triangulation vertex to the input (NaN = not computed)
        List<double> vertexDistance = new List<double>();
        GateQueue gates = new GateQueue();
        Stopwatch phaseTimer = new Stopwatch();

        // the parts of each refinement phase (wrap, wrap.pinches, wrap.quality, wrap.pinches2) as "<phase>/<part>": the
        // time in that phase only (the wrap.intersection / .touch / .insert keys are the totals over all of them)
        static readonly string[] splitParts = { "intersection", "touch", "insert", "carve", "trial" };
        readonly long[] splitLast = new long[5];
        long ticksCarve, ticksTrial;

        void split_phase(string name)
        {
            long[] now = { ticksIntersection, ticksTouch, ticksInsert, ticksCarve, ticksTrial };
            for (int k = 0; k < now.Length; ++k) {
                if (name != null) PhaseMilliseconds[name + "/" + splitParts[k]] = (now[k] - splitLast[k]) * 1000 / Stopwatch.Frequency;
                splitLast[k] = now[k];
            }
        }

        void end_phase(string name)
        {
            if (name == "wrap" || name == "wrap.pinches" || name == "wrap.quality" || name == "wrap.pinches2")
                split_phase(name);
            PhaseMilliseconds[name] = phaseTimer.ElapsedMilliseconds;
            phaseTimer.Restart();
        }

        /// <summary> computes Result; true on Success (see Status; Result is also set for PointLimitReached) </summary>
        public bool Compute()
        {
            // (the threads of the carving rounds and the trial passes, for this call)
            int threads = MaxThreads > 0 ? MaxThreads
                : System.Threading.Thread.CurrentThread.IsThreadPoolThread ? 1 : Environment.ProcessorCount;
            UsedThreads = threads;
            team = threads > 1 ? new WorkerTeam(threads) : null;
            try {
                SnapReport = null;
                bool ok = compute_with_retry();
                if (ok && SnapToInput)
                    ok = snap_to_input();
                return ok;
            } finally {
                team?.Dispose();
                team = null;
            }
        }

        bool compute_with_retry()
        {
            asymmetricBox = StartWithOtherBox;
            forceRefineNonManifold = false;
            bool ok = compute_once();
            // a result that misses the guarantees (box corners on it, from cells that stayed inside up to the box,
            // or a non-manifold remainder): once more with a slightly different margin on each side of the box. With
            // the same margin on all sides, symmetric inputs (eg a unit sphere, alpha = diagonal / 10) make nearly flat
            // cells of box corners and Steiner points; their Steiner points can be rejected, and the cells stay inside.
            if (Status == WrapStatus.Failed && Result != null && RetryWithOtherBox && !StartWithOtherBox) {
                asymmetricBox = true;
                forceRefineNonManifold = true;
                ok = compute_once();
                Counts["box_retries"] = 1;
            }
            return ok;
        }

        bool compute_once()
        {
            Result = null;
            Error = null;
            PhaseMilliseconds.Clear();
            Counts.Clear(); manifoldWork = 0;
            CornerPinchPoints = 0;
            phaseTimer.Restart();
            Status = setup();
            if (Status != WrapStatus.Success)
                return false;
            end_phase("setup");

            reset_refinement_counts();
            labelsManifold = false;
            skippedConfirm = false;
            changedSinceTrial = null;
            lastTrialVertices.Clear();
            localTrials = localFound = confirmTrials = confirmFound = 0;
            Status = refine_and_carve(RoundWindow > 0);
            end_phase("wrap");
            if (Status != WrapStatus.Success && Status != WrapStatus.PointLimitReached)
                return false;
            if (MakeManifold && (RefineNonManifold || forceRefineNonManifold) && Status == WrapStatus.Success) {
                // (the confirming full trial of this pass is left to the pass after the quality refinement, which runs then)
                skippedConfirm = false;
                Status = refine_non_manifold(!(SkipFirstConfirm && RefineMinAngleDegrees > 0));
                end_phase("wrap.pinches");
                if (Status != WrapStatus.Success && Status != WrapStatus.PointLimitReached)
                    return false;
            }
            // the quality refinement after the pinches: its points can make new pinches (they are many, and on the offset
            // surface near the spots the pinch refinement just resolved), so the pinch refinement runs once more after it
            // (on random soups the manifold step otherwise moved up to 4 times more cells, and the result reached 1.12
            // (offset + alpha) from the input)
            if (RefineMinAngleDegrees > 0 && Status == WrapStatus.Success) {
                Status = refine_quality();
                end_phase("wrap.quality");
                if (Status != WrapStatus.Success && Status != WrapStatus.PointLimitReached)
                    return false;
                if (MakeManifold && (RefineNonManifold || forceRefineNonManifold) && Status == WrapStatus.Success && (Counts["quality_points"] > 0 || skippedConfirm)) {
                    Status = refine_non_manifold();
                    end_phase("wrap.pinches2");
                    if (Status != WrapStatus.Success && Status != WrapStatus.PointLimitReached)
                        return false;
                }
            }

            // (the last trial run of the refinement at non-manifold spots found nothing to move and kept its labels: they
            // are what remove_pockets and make_manifold would give, see cells_moved_by_manifold_step)
            WrapStatus manifold = WrapStatus.Success;
            if (!(labelsManifold && MakeManifold)) {
                remove_pockets();
                manifold = MakeManifold ? make_manifold() : WrapStatus.Success;
            } else {
                Counts["manifold_reused"] = 1;
            }
            if (manifold != WrapStatus.Success) {
                Status = manifold;
                Error = manifold == WrapStatus.Cancelled ? null : "could not make the result manifold";
                return false;
            }
            end_phase("manifold");
            if (LocalPinchTrials) {
                Counts["local_trials"] = localTrials;
                Counts["local_trials_found"] = localFound;
                Counts["local_trials_confirmed"] = confirmTrials;
                Counts["local_trials_missed"] = confirmFound;
            }
            if (cancelled()) {
                Status = WrapStatus.Cancelled;
                return false;
            }
            Result = extract();
            end_phase("extract");
            if (Result == null) {
                Status = WrapStatus.Failed;
                return false;
            }
            Counts["result_triangles"] = Result.TriangleCount;
            CornerPinchPoints = Counts.TryGetValue("pinch_corner_points", out long cpp) ? (int)cpp : 0;
            Counts["result_box_corners"] = boxCornersInResult;
            // the guarantees, checked (topology only, cheap): a result that misses them is not reported as one that
            // has them (Result is kept for diagnostics)
            // (a rejected rule 1 point leaves a facet whose dual edge crosses the offset surface on the result: it can
            // come closer to the input than the offset, so the offset is not guaranteed)
            string violated = !Result.IsClosed() ? "not closed" : MeshIterators.BowtieVertices(Result).Any() ? "bowtie vertices"
                : (Status == WrapStatus.Success && boxCornersInResult > 0) ? "box corners on the result"
                : (Status == WrapStatus.Success && Counts["rejected_rule1"] > 0) ? "rule 1 Steiner points rejected (offset not guaranteed)" : null;
            if (violated != null) {
                Status = WrapStatus.Failed;
                Error = "result " + violated;
                return false;
            }
            return Status == WrapStatus.Success;
        }


        // SnapToInput: the angle quality of the snapped result (measured, no bound)
        static void snap_angles(DMesh3 m, SnapToInputReport report)
        {
            if (m.TriangleCount == 0)
                return;
            double lo = 180, hi = 0;
            int below = 0, above = 0;
            foreach (int t in m.TriangleIndices()) {
                Index3i tv = m.GetTriangle(t);
                var tri = new Triangle3d(m.GetVertex(tv.a), m.GetVertex(tv.b), m.GetVertex(tv.c));
                double a = AlphaWrapFeaturePass.MinAngle(tri), b = AlphaWrapFeaturePass.MaxAngle(tri);
                lo = Math.Min(lo, a); hi = Math.Max(hi, b);
                if (a < 5) below++;
                if (b > 170) above++;
            }
            report.MinAngleDegrees = lo; report.MaxAngleDegrees = hi;
            report.ShareBelow5Degrees = (double)below / m.TriangleCount;
            report.ShareAbove170Degrees = (double)above / m.TriangleCount;
        }

        // SnapToInput: the snap pass on Result, then the certified Hausdorff report (Status Cancelled and Result null if cancelled)
        bool snap_to_input()
        {
            phaseTimer.Restart();
            var report = new SnapToInputReport();
            DMesh3 snapped = new DMesh3(Result, true);
            // (a cancel seen once stays seen: CancelF need not latch, and a run whose Hausdorff report stopped on it must not read as Success)
            bool cancelSeen = false;
            Func<bool> cancel = () => cancelSeen || (cancelSeen = cancelled());
            var pass = new AlphaWrapSnapPass(snapped, Mesh) { CancelF = cancel, MaxThreads = MaxThreads, Team = team };
            ConfigureSnap?.Invoke(pass);
            if (!pass.Compute() || cancelSeen) {
                Result = null;
                Status = WrapStatus.Cancelled;
                return false;
            }
            end_phase("snap");
            report.Vertices = pass.Vertices; report.MovedFully = pass.MovedFully; report.MovedPartly = pass.MovedPartly; report.NotMoved = pass.NotMoved;
            report.RefusedDegenerate = pass.RefusedDegenerate; report.RefusedFlip = pass.RefusedFlip;
            report.RefusedIntersection = pass.RefusedIntersection;
            snap_angles(snapped, report);
            report.HausdorffTolerance = 0.1 * UsedOffset;
            if (Mesh != null && Mesh.TriangleCount > 0 && snapped.TriangleCount > 0) {
                int budget = SnapHausdorffBudget((long)snapped.TriangleCount + Mesh.TriangleCount, SnapHausdorffMaxSubdivisions);
                var hd = new MeshHausdorffDistance(snapped, Mesh) {
                    Symmetric = true, CertifiedUpper = true, Tolerance = report.HausdorffTolerance,
                    MaxSubdivisions = budget, CancelF = cancel };
                bool computed = hd.Compute();
                if (cancelSeen) {
                    Result = null;
                    Status = WrapStatus.Cancelled;
                    return false;
                }
                if (computed) {
                    report.HausdorffLower = hd.LowerBound;
                    report.HausdorffUpper = hd.UpperBound;
                    report.HausdorffConverged = hd.Converged;
                }
            }
            end_phase("snap.hausdorff");
            Counts["snap_moved_fully"] = report.MovedFully;
            Result = snapped;
            SnapReport = report;
            return true;
        }

        const double RangeMin = 2.9387358770557188e-39, RangeMax = 3.402823669209385e38;   // 2^-128, 2^128

        /// <summary> null if no coordinate is subnormal, the largest coordinate magnitude is zero or in [2^-128, 2^128], and the extent is zero or at least 2^-40 of the largest one, otherwise why not </summary>
        static string outside_range(List<Vector3d> tris, List<Vector3d> pts)
        {
            Vector3d lo = new Vector3d(double.MaxValue, double.MaxValue, double.MaxValue), hi = -lo;
            double biggest = 0;
            foreach (var list in new[] { tris, pts })
                foreach (Vector3d p in list)
                    for (int c = 0; c < 3; ++c) {
                        double a = Math.Abs(p[c]);
                        if (a != 0 && a < MinNormal)
                            return "outside the supported range: a coordinate is subnormal (below 2^-1022)";
                        biggest = Math.Max(biggest, a);
                        lo[c] = Math.Min(lo[c], p[c]);
                        hi[c] = Math.Max(hi[c], p[c]);
                    }
            if (biggest > 0 && (biggest < RangeMin || biggest > RangeMax))
                return "outside the supported range: the largest coordinate magnitude is outside [2^-128, 2^128]";
            double extent = Math.Max(hi.x - lo.x, Math.Max(hi.y - lo.y, hi.z - lo.z));
            if (extent > 0 && extent < biggest * 9.094947017729282e-13)
                return "outside the supported range: the extent of the input is below 2^-40 of the largest coordinate magnitude";
            return null;
        }

        WrapStatus setup()
        {
            EstimatedTriangles = 0; EstimatedRimTriangles = 0;
            AlphaCoarsening = 1;
            var tris = new List<Vector3d>();
            var pts = new List<Vector3d>();
            if (Mesh != null) {
                foreach (int tid in Mesh.TriangleIndices()) {
                    Index3i t = Mesh.GetTriangle(tid);
                    tris.Add(Mesh.GetVertex(t.a)); tris.Add(Mesh.GetVertex(t.b)); tris.Add(Mesh.GetVertex(t.c));
                }
                foreach (int vid in Mesh.VertexIndices())
                    if (Mesh.GetVtxEdgeCount(vid) == 0) pts.Add(Mesh.GetVertex(vid));
            }
            if (Points != null)
                pts.AddRange(Points);
            if (tris.Count == 0 && pts.Count == 0) {
                Error = "input has no triangles and no points";
                return WrapStatus.EmptyInput;
            }
            foreach (var list in new[] { tris, pts })
                foreach (Vector3d v in list)
                    if (!MathUtil.IsFinite(v.x) || !MathUtil.IsFinite(v.y) || !MathUtil.IsFinite(v.z)) {
                        Error = "input has non-finite coordinates";
                        return WrapStatus.InvalidInput;
                    }
            // the supported range (class comment, docs/QA.md 2.5a): outside it the wrap ran for minutes (beyond 2^+-180),
            // subnormals break exact 2^k scaling, and clusters far from the origin lose precision (extent < 2^-40 * max)
            string outside = outside_range(tris, pts);
            if (outside != null) {
                Error = outside;
                return WrapStatus.InvalidInput;
            }
            oracle = new AlphaWrapOracle(tris, pts);
            Counts["input_triangles"] = oracle.Triangles;
            Counts["input_segments"] = oracle.Segments;
            Counts["input_points"] = oracle.Points;

            AxisAlignedBox3d bounds = oracle.Bounds;
            diag = bounds.DiagonalLength;
            alpha = Alpha > 0 ? Alpha : (RelativeAlpha > 0 ? diag / RelativeAlpha : 0);
            offset = Offset > 0 ? Offset : (RelativeOffset > 0 ? diag / RelativeOffset : 0);
            // the raw-size budget: from the area of the input triangles, before anything is inserted
            double area = 0;
            for (int i = 0; i + 2 < tris.Count; i += 3)
                area += 0.5 * (tris[i + 1] - tris[i]).Cross(tris[i + 2] - tris[i]).Length;
            // an open input is wrapped on both sides (issue #1113): the area of its open components counts twice. The offset band (issue
            // #1593): where the wrap goes around a rim or a sharp edge at the radius of the offset, and over a sheet at a distance of the
            // offset, it needs triangles of the offset's size, which no density of alpha has. EstimatedTriangles is
            //   EstimateDensity * (area + open area) / alpha^2                                                        (the bulk)
            // + SheetOffsetDensity * sheet area * max(0, alpha / offset - SheetOffsetRatio) / alpha^2                  (flat sheets close to the input)
            // + (RimDensity * (open boundary + rim of the thin components) + SharpDensity * other sharp edges) / offset      (the rims)
            // with the sheet area the open area and half the area of the thin closed components (plates). The analysis costs time in proportion to the
            // input's triangle count (benchmarks/OpenSoupWrapBenchmark), so the wrap itself does not depend on it. A closed solid without sharp edges
            // adds 0.0 for each term: bit for bit the estimate of before.
            // (divided twice: alpha^2 underflows below about 1e-162, and an infinite estimate must still be coarsened)
            AlphaWrapEstimate.EstimateTerms terms = alpha > 0 ? AlphaWrapEstimate.Terms(tris, alpha) : new AlphaWrapEstimate.EstimateTerms();
            double effectiveArea = area + terms.OpenArea;
            double sheetArea = terms.OpenArea + 0.5 * terms.ThinArea;
            // (the ratio alpha / offset, which MaxEstimatedTriangles keeps, at most MaxOffsetRatio: a tiny or subnormal offset makes it infinite, and
            // 0 * infinity is NaN, which silently switches the budget off; a rim and a band need a positive offset)
            double ratio = offset > 0 && alpha > 0 ? Math.Min(alpha / offset, MaxOffsetRatio) : 0;
            double bandArea = sheetArea > 0 ? sheetArea * Math.Max(0.0, ratio - SheetOffsetRatio) * SheetOffsetDensity : 0;
            double rimLength = ratio > 0 ? RimDensity * (terms.OpenBoundary + terms.ThinRim) + SharpDensity * terms.ThickSharp : 0;
            double rim = rimLength > 0 ? rimLength * ratio / alpha : 0;
            EstimatedTriangles = alpha > 0 ? EstimateDensity * effectiveArea / alpha / alpha + bandArea / alpha / alpha + rim : 0;
            EstimatedRimTriangles = alpha > 0 ? bandArea / alpha / alpha + rim : 0;
            if (MaxEstimatedTriangles > 0 && EstimatedTriangles > MaxEstimatedTriangles) {
                // the alpha whose estimate is the budget: the bulk and the band go with 1 / alpha^2 and the rims with 1 / alpha (alpha
                // and offset are scaled together), P / k^2 + R / k = budget for the factor k on the requested alpha; without a rim
                // or band term the old sqrt(density * area / budget), bit for bit
                double coarse;
                if (EstimatedRimTriangles > 0) {
                    // (c = alpha * k: c^2 budget - rim alpha c - (density area + band) = 0, without a division by alpha^2)
                    double budget = MaxEstimatedTriangles, rimAlpha = rimLength * ratio, bulkArea = EstimateDensity * effectiveArea + bandArea;
                    coarse = (rimAlpha + Math.Sqrt(rimAlpha * rimAlpha + 4 * budget * bulkArea)) / (2 * budget);
                } else {
                    coarse = Math.Sqrt(EstimateDensity * effectiveArea / MaxEstimatedTriangles);
                }
                double cap = MaxAlphaCoarsening > 0 ? Math.Max(1.0, MaxAlphaCoarsening) : double.PositiveInfinity;
                if (coarse / alpha > cap) {
                    // (limited: the requested alpha times the cap, so the result follows the requested alpha, not only the area)
                    AlphaCoarsening = cap;
                    alpha *= cap;
                    offset *= AlphaCoarsening;
                } else {
                    AlphaCoarsening = coarse / alpha;
                    if (offset > 0) {
                        if (double.IsPositiveInfinity(AlphaCoarsening) &&
                            alpha > 0 && MathUtil.IsFinite(alpha) && MathUtil.IsFinite(offset) &&
                            coarse > 0 && MathUtil.IsFinite(coarse)) {
                            // Round the scaled offset once, even when the intermediate scale exceeds binary64 range.
                            ExactPoint3.Decompose(offset, out var offsetMantissa, out int offsetExponent);
                            ExactPoint3.Decompose(coarse, out var coarseMantissa, out int coarseExponent);
                            ExactPoint3.Decompose(alpha, out var alphaMantissa, out int alphaExponent);
                            offset = ExactPoint3.ToDouble(offsetMantissa * coarseMantissa, alphaMantissa,
                                offsetExponent + coarseExponent - alphaExponent);
                        } else {
                            offset *= AlphaCoarsening;
                        }
                    }
                    alpha = coarse;
                }
            }
            UsedAlpha = alpha; UsedOffset = offset;
            if (!(alpha > 0) || !(offset > 0) || double.IsInfinity(alpha) || double.IsInfinity(offset)) {
                Error = "alpha and offset must be positive (relative values need an input of nonzero size)";
                return WrapStatus.InvalidParameters;
            }
            contact = ContactTolerance * offset;

            // the box keeps the offset surface strictly inside, with room for alpha balls around it
            AxisAlignedBox3d box = bounds;
            double margin = 2 * (offset + alpha) + 1e-3 * Math.Max(diag, offset);
            // (the retry of Compute: a slightly different margin on each side, so the box is not symmetric to the input)
            if (asymmetricBox) {
                box.Min -= margin * new Vector3d(1.0137, 1.0291, 1.0413);
                box.Max += margin * new Vector3d(1.0371, 1.0173, 1.0239);
            } else {
                box.Expand(margin);
            }
            // a margin below the units in the last place of the coordinates is lost (a flat input far from the origin gives
            // a box of no extent), and a box that overflows has corners that are not finite
            if (!(box.Min.IsFinite && box.Max.IsFinite && box.Max.x > box.Min.x && box.Max.y > box.Min.y && box.Max.z > box.Min.z)) {
                Error = "the extent of the input (with the margin of the box) does not fit double coordinates";
                return WrapStatus.InvalidInput;
            }
            dt = new Delaunay3(box);
            // the cell stamps of the new triangulation start again: entries of an earlier Compute() would match
            Array.Clear(centerStamp, 0, centerStamp.Length);
            Array.Clear(touchStamp, 0, touchStamp.Length);
            vertexDistance.Clear();
            for (int v = 0; v < dt.VertexCount; ++v)
                vertexDistance.Add(double.NaN);
            ensure_labels();
            foreach (int c in dt.CellIndices())
                label[c] = Inside;
            gates.Clear();
            foreach (int c in dt.CellIndices())
                for (int i = 0; i < 4; ++i)
                    if (dt.Neighbour(c, i) < 0) push_gate(c, i);
            return WrapStatus.Success;
        }

        // per cell (valid while the cell's stamp matches): circumcenter, and whether it touches the input
        Vector3d[] centerCache = new Vector3d[0];
        int[] centerStamp = new int[0];
        sbyte[] touchCache = new sbyte[0];
        int[] touchStamp = new int[0];

        void ensure_labels()
        {
            if (label.Length < dt.MaxCellID) {
                int n = Math.Max(dt.MaxCellID, 2 * label.Length);
                Array.Resize(ref label, n);
                Array.Resize(ref centerCache, n); Array.Resize(ref centerStamp, n);
                Array.Resize(ref touchCache, n); Array.Resize(ref touchStamp, n);
            }
        }

        Vector3d circumcenter(int c, RoundGate g = null)
        {
            int st = dt.CellStamp(c);
            if (g != null) {
                // (a parallel phase: read the cache, never write it; the value is written back in a serial pass)
                if (centerStamp[c] == st) return centerCache[c];
                Vector3d x = dt.Circumcenter(c);
                g.Centers.Add((c, st, x));
                return x;
            }
            if (centerStamp[c] != st) {
                centerCache[c] = dt.Circumcenter(c);
                centerStamp[c] = st;
            }
            return centerCache[c];
        }

        byte label_of(int c) { return c < 0 ? Outside : label[c]; }


        // ---- refinement and carving ----

        // (totals over all calls of refine_and_carve in one Compute(): the pinch refinement continues the refinement)
        long ticksIntersection, ticksTouch, ticksInsert, projectionFallbacks;
        long rule1, rule2, carved, rejected, rejected1, rejected2, popped;
        // successful insertions into this triangulation (the stars of the manifold step follow it)
        long insertions;
        int steiner;
        readonly List<int> removedCells = new List<int>(), addedCells = new List<int>();

        void reset_refinement_counts()
        {
            ticksIntersection = ticksTouch = ticksInsert = projectionFallbacks = 0;
            ticksCarve = ticksTrial = 0;
            split_phase(null);
            rule1 = rule2 = carved = rejected = rejected1 = rejected2 = popped = 0;
            insertions = 0;
            staleGates = requeuedGates = 0;
            steiner = 0;
        }

        // gates whose Phi(f) changed after they were queued (see refine_and_carve): dropped, queued again
        long staleGates, requeuedGates;

        // rounds: the main carving (most of the wrap's time); the carving after the pinch and quality points stays serial
        WrapStatus refine_and_carve(bool rounds = false)
        {
            long carveStart = Stopwatch.GetTimestamp();
            WrapStatus status = refine_and_carve_loop(rounds);
            ticksCarve += Stopwatch.GetTimestamp() - carveStart;
            return status;
        }

        WrapStatus refine_and_carve_loop(bool rounds)
        {
            WrapStatus status = rounds ? carve_rounds() : carve_serial();
            // (as before the rounds: a cancelled carving leaves the counts of the last completed one)
            if (status != WrapStatus.Cancelled)
                report_carve_counts();
            return status;
        }

        WrapStatus carve_serial()
        {
            WrapStatus status = WrapStatus.Success;
            while (gates.Count > 0) {
                if ((++popped & 1023) == 0 && cancelled())
                    return WrapStatus.Cancelled;
                gates.Pop(out double key, out int c, out int i, out int stampC);
                if (!dt.IsCell(c) || dt.CellStamp(c) != stampC || label[c] != Inside)
                    continue;
                int n = dt.Neighbour(c, i);
                if (label_of(n) != Outside)
                    continue;
                // (traversable: only such gates are queued. Phi(f) also depends on the outside cell's circumcenter, and that
                // cell can have been replaced since the push while c was not: compute it again; a gate that is no longer
                // traversable is dropped, one whose radius changed goes back into the queue under its new key)
                if (TraverseByEmptyBall) {
                    double r = facet_empty_ball(c, i);
                    if (!(r > alpha_at(c, i))) { staleGates++; continue; }
                    if (r != key) { requeuedGates++; gates.Push(r, c, i, stampC); continue; }
                }
                Vector3d from, to;
                dual_edge(c, i, out from, out to);

                Vector3d steinerPoint;
                bool insert = false;
                int which = 0;
                long t0 = Stopwatch.GetTimestamp();
                bool crossing = rule_intersection(from, to, out steinerPoint);
                long t1 = Stopwatch.GetTimestamp();
                ticksIntersection += t1 - t0;
                bool touching = !crossing && cell_touches_input(c);
                ticksTouch += Stopwatch.GetTimestamp() - t1;
                if (crossing) {
                    insert = true; which = 1;
                } else if (touching) {
                    insert = rule_projection(c, i, to, out steinerPoint);
                    which = 2;
                    if (!insert) {
                        rejected++; rejected2++;
                        continue;       // keep the cell: the facet stays on the result
                    }
                }
                if (insert) {
                    if (steiner >= MaxSteinerPoints) {
                        status = WrapStatus.PointLimitReached;
                        break;
                    }
                    // (rejected: too close to a vertex, or outside the box; see the result check)
                    if (!insert_steiner(steinerPoint, c, which)) {
                        rejected++;
                        if (which == 1) rejected1++; else rejected2++;
                        continue;       // keep the cell: the facet stays on the result
                    }
                    if (which == 1) rule1++; else rule2++;
                    continue;
                }
                // carve
                labelsManifold = false;
                label[c] = Outside;
                carved++;
                changedSinceTrial?.Add(c);
                touched?.Add(c);
                for (int j = 0; j < 4; ++j) {
                    int m = dt.Neighbour(c, j);
                    if (m >= 0 && label[m] == Inside)
                        push_gate(m, dt.FacetTo(m, c));
                }
            }
            return status;
        }

        void report_carve_counts()
        {
            Counts["steiner_points"] = steiner;
            if (staleGates > 0) Counts["gates_stale"] = staleGates;
            if (requeuedGates > 0) Counts["gates_requeued"] = requeuedGates;
            Counts["steiner_intersection"] = rule1;
            Counts["steiner_projection"] = rule2;
            // rule 2 points projected from the clamped end of the dual edge (the cell's circumcenter gave no point strictly
            // inside its circumsphere): no separation bound for these
            Counts["projection_fallbacks"] = projectionFallbacks;
            // rejected: their cells stay inside with the gate facet on the result, which can then come closer to the
            // input than the offset (a rule 1 rejection; never crossing it, the outside cell was checked) or reach the
            // box (then caught by the result check)
            Counts["rejected_points"] = rejected;
            Counts["rejected_rule1"] = rejected1;
            Counts["rejected_rule2"] = rejected2;
            Counts["carved_cells"] = carved;
            Counts["gates_popped"] = popped;
            Counts["cells"] = dt.CellCount;
            PhaseMilliseconds["wrap.intersection"] = ticksIntersection * 1000 / Stopwatch.Frequency;
            PhaseMilliseconds["wrap.touch"] = ticksTouch * 1000 / Stopwatch.Frequency;
            PhaseMilliseconds["wrap.insert"] = ticksInsert * 1000 / Stopwatch.Frequency;
        }

        // ---- round-based carving (Alpha Wrap 3.0 lever (B), docs/design/ALPHA_WRAP_ROUNDS.md) ----
        //
        // A round: pop up to min(RoundWindow, queue / RoundQueueDivisor) gates in heap order; evaluate them in parallel
        // against the triangulation at the start of the round (read only: no cache, counter or triangulation field is
        // written); keep in heap order each gate whose read set misses the write sets of the gates kept before it (the
        // others go back into the queue); assign the vertex and cell ids of the kept insertions serially in heap order and
        // apply them in parallel (disjoint cells); compute the new gates in parallel from the state after the round and push
        // them serially in heap order. The kept gates of a round give the state that the serial loop gives when it pops them
        // one after the other (the note's lemma), so the wrap's guarantees hold; the schedule and every write depend on the
        // state only, so the result is the same for every MaxThreads.

        const int GateDrop = 0, GateRequeue = 1, GateRejected = 2, GateInsert = 3, GateCarve = 4;
        // rounds smaller than this run in a plain loop (a constant: the result does not depend on it)
        const int MinParallelRound = 16;

        /// <summary> one gate of a round: its evaluation (read only), then what the round did with it </summary>
        internal sealed class RoundGate
        {
            public double Key; public int C, I, Stamp, N;
            public int Kind, Which;
            public double NewKey;
            public Vector3d P;
            public uint Seed;
            public bool Fallback;
            public long TicksIntersection, TicksTouch, TicksEval;
            public readonly Delaunay3.InsertPlan Plan = new Delaunay3.InsertPlan();
            // cache values computed in a parallel phase, written back serially
            public readonly List<(int cell, int stamp, Vector3d center)> Centers = new List<(int, int, Vector3d)>();
            public readonly List<(int cell, int stamp, bool touches)> Touches = new List<(int, int, bool)>();
            public readonly List<(int vertex, double distance)> Distances = new List<(int, double)>();
            // the new gates after the round
            public readonly List<(double key, int c, int i)> Pushes = new List<(double, int, int)>();
            public void Reset(double key, int c, int i, int stamp, int n)
            {
                Key = key; C = c; I = i; Stamp = stamp; N = n;
                Kind = GateDrop; Which = 0; NewKey = 0; P = Vector3d.Zero; Fallback = false;
                TicksIntersection = TicksTouch = TicksEval = 0;
                Centers.Clear(); Touches.Clear(); Distances.Clear(); Pushes.Clear();
            }
        }

        readonly List<RoundGate> roundPool = new List<RoundGate>();
        readonly List<RoundGate> roundGates = new List<RoundGate>(), roundKept = new List<RoundGate>(), roundDeferred = new List<RoundGate>();
        // per cell: written by a kept gate of this round (roundMark), the outside cell of a kept carving (roundOutside), the
        // inside cell of a gate of this round (roundInner)
        int[] roundMark = new int[0], roundOutside = new int[0], roundInner = new int[0];
        int roundMarkValue = 0;
        WorkerTeam team;
        Action<int> evaluateBody, applyBody, pushBody;
        double roundMinSeparation;

        bool round_marked(int c) { return c >= 0 && roundMark[c] == roundMarkValue; }
        void round_mark(int c) { if (c >= 0) roundMark[c] = roundMarkValue; }

        // body(k) for k in [0, count): on the team unless one thread or a small round (the result is the same)
        void round_for(int count, Action<int> body)
        {
            if (team == null || count < MinParallelRound) {
                for (int k = 0; k < count; ++k) body(k);
                return;
            }
            team.For(count, body);
        }

        WrapStatus carve_rounds()
        {
            if (evaluateBody == null) {
                evaluateBody = k => {
                    RoundGate g = roundGates[k];
                    g.Seed = unchecked(2463534242u ^ (uint)(k + 1) * 2654435761u);
                    evaluate_gate(g, g.Seed);
                };
                applyBody = k => apply_gate(roundKept[k]);
                pushBody = k => compute_pushes(roundKept[k]);
            }
            return carve_rounds_loop();
        }

        WrapStatus carve_rounds_loop()
        {
            WrapStatus status = WrapStatus.Success;
            roundMinSeparation = 1e-9 * alpha;
            long rounds = 0, largeRounds = 0, kept = 0, deferred = 0, sharedOutside = 0, limitMidRound = 0;
            while (gates.Count > 0 && status == WrapStatus.Success) {
                if (cancelled())
                    return WrapStatus.Cancelled;
                if (roundMark.Length < dt.MaxCellID) {
                    int len = Math.Max(dt.MaxCellID, 2 * roundMark.Length);
                    Array.Resize(ref roundMark, len); Array.Resize(ref roundOutside, len); Array.Resize(ref roundInner, len);
                }
                if (++roundMarkValue == int.MaxValue) {
                    Array.Clear(roundMark, 0, roundMark.Length); Array.Clear(roundOutside, 0, roundOutside.Length);
                    Array.Clear(roundInner, 0, roundInner.Length);
                    roundMarkValue = 1;
                }
                roundKept.Clear(); roundDeferred.Clear();
                // 1. pop (the stale test of the serial loop, against the state at the start of the round). A gate whose inside
                // cell already has a gate in this round is deferred unevaluated: after that gate the cell is carved or
                // replaced in almost every case, and the deferred gate is then dropped as stale when it is popped again
                roundGates.Clear();
                int window = Math.Max(1, Math.Min(RoundWindow, gates.Count / Math.Max(1, RoundQueueDivisor)));
                for (int k = 0; k < window && gates.Count > 0; ++k) {
                    gates.Pop(out double key, out int c, out int i, out int stampC);
                    ++popped;
                    if (!dt.IsCell(c) || dt.CellStamp(c) != stampC || label[c] != Inside)
                        continue;
                    int n = dt.Neighbour(c, i);
                    if (label_of(n) != Outside)
                        continue;
                    if (roundPool.Count <= roundGates.Count + roundDeferred.Count) roundPool.Add(new RoundGate());
                    RoundGate g = roundPool[roundGates.Count + roundDeferred.Count];
                    g.Reset(key, c, i, stampC, n);
                    if (roundInner[c] == roundMarkValue) {
                        roundDeferred.Add(g);
                        continue;
                    }
                    roundInner[c] = roundMarkValue;
                    roundGates.Add(g);
                }
                if (roundGates.Count == 0) {
                    // (only stale gates and none deferred: the first gate of a cell is never deferred at the pop)
                    continue;
                }
                rounds++;
                if (roundGates.Count >= MinParallelRound) largeRounds++;
                // 2. evaluate (read only)
                long te = Stopwatch.GetTimestamp();
                round_for(roundGates.Count, evaluateBody);
                te = Stopwatch.GetTimestamp() - te;
                // 3. select in heap order
                int keptInsertions = 0;
                bool rejectedInRound = false;
                long cpuEval = 0, cpuIntersection = 0, cpuTouch = 0;
                for (int k = 0; k < roundGates.Count; ++k) {
                    RoundGate g = roundGates[k];
                    cpuEval += g.TicksEval; cpuIntersection += g.TicksIntersection; cpuTouch += g.TicksTouch;
                    bool clash = round_marked(g.C) || round_marked(g.N);
                    if (!clash && g.Kind == GateInsert)
                        foreach (int q in g.Plan.Reads)
                            if (round_marked(q)) { clash = true; break; }
                    if (clash) { roundDeferred.Add(g); continue; }
                    write_back_caches(g);
                    if (g.Fallback) projectionFallbacks++;
                    if (g.Kind == GateDrop) { staleGates++; continue; }
                    if (g.Kind == GateRequeue) { requeuedGates++; roundKept.Add(g); continue; }
                    if (g.Kind == GateRejected) { rejected++; rejected2++; continue; }
                    if (g.Kind == GateInsert) {
                        // (as the serial loop: the limit is checked when the rule decides to insert, before the triangulation
                        // can reject the point; this gate is consumed, the ones after it were not popped there)
                        if (steiner + keptInsertions >= MaxSteinerPoints) {
                            status = WrapStatus.PointLimitReached;
                            if (rejectedInRound && roundKept.Count > 0) limitMidRound++;
                            for (int j = k + 1; j < roundGates.Count; ++j)
                                roundDeferred.Add(roundGates[j]);
                            break;
                        }
                        if ((RejectInsertF != null && RejectInsertF(g.Which)) || g.Plan.Result != Delaunay3.InsertResult.Inserted) {
                            rejectedInRound = true;
                            rejected++;
                            if (g.Which == 1) rejected1++; else rejected2++;
                            continue;
                        }
                        keptInsertions++;
                        round_mark(g.C); round_mark(g.N);
                        foreach (int q in g.Plan.Reads) round_mark(q);
                        roundKept.Add(g);
                        continue;
                    }
                    // carve: writes label[c] only (n is read: it can be the outside cell of other gates of the round)
                    round_mark(g.C);
                    if (g.N >= 0) {
                        if (roundOutside[g.N] == roundMarkValue) sharedOutside++;
                        roundOutside[g.N] = roundMarkValue;
                    }
                    roundKept.Add(g);
                }
                // (the evaluation's wall time, split by its CPU time, so that the parts add up to the phase as in the serial loop)
                if (cpuEval > 0) {
                    ticksIntersection += MathUtil.ToLongSaturating((double)te * cpuIntersection / cpuEval);
                    ticksTouch += MathUtil.ToLongSaturating((double)te * cpuTouch / cpuEval);
                }
                // 4. assign ids (serial, heap order), apply (parallel, disjoint)
                long t2 = Stopwatch.GetTimestamp();
                bool anyWrite = false;
                if (ValidateRounds) {
                    anyWrite = replay_round();
                } else {
                    foreach (RoundGate g in roundKept)
                        anyWrite |= assign_gate(g);
                    if (anyWrite) {
                        ensure_labels();
                        round_for(roundKept.Count, applyBody);
                    }
                }
                if (anyWrite) {
                    foreach (RoundGate g in roundKept) {
                        if (g.Kind == GateInsert) {
                            changedSinceTrial?.AddRange(g.Plan.NewIds);
                            touched?.AddRange(g.Plan.NewIds);
                        } else if (g.Kind == GateCarve) {
                            changedSinceTrial?.Add(g.C);
                            touched?.Add(g.C);
                        }
                    }
                }
                ticksInsert += Stopwatch.GetTimestamp() - t2;
                // 5. the new gates (computed in parallel from the state after the round, pushed in heap order), then the deferred
                round_for(roundKept.Count, pushBody);
                foreach (RoundGate g in roundKept) {
                    write_back_caches(g);
                    if (g.Kind == GateRequeue) {
                        gates.Push(g.NewKey, g.C, g.I, g.Stamp);
                        continue;
                    }
                    foreach (var (r, c, i) in g.Pushes)
                        gates.Push(r, c, i, dt.CellStamp(c));
                }
                foreach (RoundGate g in roundDeferred)
                    gates.Push(g.Key, g.C, g.I, g.Stamp);
                kept += roundKept.Count;
                deferred += roundDeferred.Count;
            }
            // (diagnostics: rounds, kept and deferred gates, kept carvings sharing their outside cell with an earlier one of
            // their round, point limits reached in the middle of a round after a rejected insertion of that round)
            add_count("rounds", rounds);
            // (rounds large enough for the parallel phases, whatever the thread count)
            add_count("round_parallel", largeRounds);
            add_count("round_kept", kept);
            add_count("round_deferred", deferred);
            if (sharedOutside > 0) add_count("round_shared_outside", sharedOutside);
            if (limitMidRound > 0) add_count("round_limit_mid_round", limitMidRound);
            return status;
        }

        // the serial part of a kept gate's commit (ids, counters); true if it writes
        bool assign_gate(RoundGate g)
        {
            if (g.Kind == GateInsert) {
                dt.AssignInsertIds(g.Plan);
                labelsManifold = false;
                steiner++;
                insertions++;
                vertexDistance.Add(offset);
                if (g.Which == 1) rule1++; else rule2++;
                return true;
            }
            if (g.Kind == GateCarve) {
                labelsManifold = false;
                carved++;
                return true;
            }
            return false;
        }

        /// <summary>
        /// (tests) checks the note's lemma in every round: the kept gates are committed one after the other, and before each,
        /// its evaluation is repeated against the state after the gates kept before it (its stale test, decision, key, point
        /// and plan must be those of the evaluation against the state at the start of the round). The result is the same as
        /// without the check (the ids are assigned in the same order). Counts round_checked, round_checked_shared_outside
        /// (carvings whose outside cell an earlier kept carving of the round had), round_check_mismatches.
        /// </summary>
        internal bool ValidateRounds = false;
        readonly RoundGate replayGate = new RoundGate();
        readonly HashSet<(int, int, int, int, int)> replayCells = new HashSet<(int, int, int, int, int)>();

        bool replay_round()
        {
            bool anyWrite = false;
            long checkedGates = 0, shared = 0, mismatches = 0;
            var outsideOfKept = new HashSet<int>();
            for (int j = 0; j < roundKept.Count; ++j) {
                RoundGate g = roundKept[j];
                if (j > 0) {
                    checkedGates++;
                    if (g.Kind == GateCarve && outsideOfKept.Contains(g.N)) shared++;
                    if (!replay_matches(g)) mismatches++;
                }
                if (g.Kind == GateCarve && g.N >= 0) outsideOfKept.Add(g.N);
                if (assign_gate(g)) {
                    anyWrite = true;
                    ensure_labels();
                    apply_gate(g);
                }
            }
            add_count("round_checked", checkedGates);
            add_count("round_checked_shared_outside", shared);
            add_count("round_check_mismatches", mismatches);
            return anyWrite;
        }

        // the gate evaluated again against the current state: the same as its evaluation at the start of the round?
        bool replay_matches(RoundGate g)
        {
            int c = g.C, i = g.I;
            if (!dt.IsCell(c) || dt.CellStamp(c) != g.Stamp || label[c] != Inside || dt.Neighbour(c, i) != g.N || label_of(g.N) != Outside)
                return false;
            RoundGate r = replayGate;
            r.Reset(g.Key, c, i, g.Stamp, g.N);
            evaluate(r, g.Seed);
            if (r.Kind != g.Kind || r.Which != g.Which || r.Fallback != g.Fallback)
                return false;
            if (g.Kind == GateRequeue && BitConverter.DoubleToInt64Bits(r.NewKey) != BitConverter.DoubleToInt64Bits(g.NewKey))
                return false;
            if (g.Kind != GateInsert)
                return true;
            if (r.P != g.P || r.Plan.Result != g.Plan.Result || r.Plan.Cells.Count != g.Plan.Cells.Count)
                return false;
            // (the cavity as a set of new cells: its order follows the walk, which may pass other cells now)
            replayCells.Clear();
            foreach (var x in g.Plan.Cells) replayCells.Add((x.A, x.B, x.C, x.Outer, x.OuterFacet));
            foreach (var x in r.Plan.Cells)
                if (!replayCells.Contains((x.A, x.B, x.C, x.Outer, x.OuterFacet))) return false;
            return true;
        }

        // the serial loop's evaluation of a gate, against the current state, writing nothing shared
        void evaluate_gate(RoundGate g, uint walkSeed)
        {
            long t = Stopwatch.GetTimestamp();
            evaluate(g, walkSeed);
            g.TicksEval = Stopwatch.GetTimestamp() - t;
        }

        void evaluate(RoundGate g, uint walkSeed)
        {
            int c = g.C, i = g.I;
            if (TraverseByEmptyBall) {
                double r = facet_empty_ball(c, i, g);
                if (!(r > alpha_at(c, i))) { g.Kind = GateDrop; return; }
                if (r != g.Key) { g.Kind = GateRequeue; g.NewKey = r; return; }
            }
            dual_edge(c, i, out Vector3d from, out Vector3d to, g);
            long t0 = Stopwatch.GetTimestamp();
            bool crossing = rule_intersection(from, to, out Vector3d p);
            long t1 = Stopwatch.GetTimestamp();
            g.TicksIntersection = t1 - t0;
            bool touching = !crossing && cell_touches_input(c, g);
            g.TicksTouch = Stopwatch.GetTimestamp() - t1;
            if (crossing) {
                g.Kind = GateInsert; g.Which = 1;
            } else if (touching) {
                g.Which = 2;
                if (!rule_projection(c, i, to, out p, g)) { g.Kind = GateRejected; return; }
                g.Kind = GateInsert;
            } else {
                g.Kind = GateCarve;
                return;
            }
            g.P = p;
            dt.PlanInsert(p, c, roundMinSeparation, g.Plan, walkSeed);
        }

        // the writes of a kept gate (disjoint from those of the other kept gates of its round)
        void apply_gate(RoundGate g)
        {
            if (g.Kind == GateInsert) {
                dt.ApplyInsert(g.Plan);
                foreach (int nc in g.Plan.NewIds) label[nc] = Inside;
            } else if (g.Kind == GateCarve) {
                label[g.C] = Outside;
            }
        }

        // the gates the serial loop pushes after the gate, from the state after the round (read only)
        void compute_pushes(RoundGate g)
        {
            if (g.Kind == GateInsert) {
                foreach (int nc in g.Plan.NewIds)
                    for (int j = 0; j < 4; ++j)
                        if (label_of(dt.Neighbour(nc, j)) == Outside) add_push(g, nc, j);
            } else if (g.Kind == GateCarve) {
                for (int j = 0; j < 4; ++j) {
                    int m = dt.Neighbour(g.C, j);
                    if (m >= 0 && label[m] == Inside)
                        add_push(g, m, dt.FacetTo(m, g.C));
                }
            }
        }

        void add_push(RoundGate g, int c, int i)
        {
            double r = TraverseByEmptyBall ? facet_empty_ball(c, i, g) : facet_radius(c, i);
            if (r > alpha_at(c, i))
                g.Pushes.Add((r, c, i));
        }

        // the cache values a parallel phase computed (the values a serial fill writes), each with the stamp of the cell it was
        // computed for (an entry whose cell has changed since is not used, as any other)
        void write_back_caches(RoundGate g)
        {
            foreach (var (c, st, x) in g.Centers) { centerCache[c] = x; centerStamp[c] = st; }
            foreach (var (c, st, x) in g.Touches) { touchCache[c] = (sbyte)(x ? 1 : 0); touchStamp[c] = st; }
            foreach (var (v, d) in g.Distances)
                vertexDistance[v] = d;
            g.Centers.Clear(); g.Touches.Clear(); g.Distances.Clear();
        }

        // inserts a Steiner point on the offset surface (from cell hint); its new cells are inside, and their facets
        // towards outside cells are queued as gates. False if the triangulation rejects it (unchanged then)
        bool insert_steiner(Vector3d p, int hint, int which)
        {
            removedCells.Clear(); addedCells.Clear();
            // (no separation needed for correctness; tiny separations would only make slivers)
            long t2 = Stopwatch.GetTimestamp();
            var res = RejectInsertF != null && RejectInsertF(which) ? Delaunay3.InsertResult.Failed
                : dt.Insert(p, hint, 1e-9 * alpha, out int vid, removedCells, addedCells);
            ticksInsert += Stopwatch.GetTimestamp() - t2;
            if (res != Delaunay3.InsertResult.Inserted)
                return false;
            labelsManifold = false;
            steiner++;
            insertions++;
            vertexDistance.Add(offset);
            ensure_labels();
            foreach (int nc in addedCells)
                label[nc] = Inside;
            changedSinceTrial?.AddRange(addedCells);
            touched?.AddRange(addedCells);
            foreach (int nc in addedCells)
                for (int j = 0; j < 4; ++j)
                    if (label_of(dt.Neighbour(nc, j)) == Outside) push_gate(nc, j);
            return true;
        }

        void push_gate(int c, int i)
        {
            double r = TraverseByEmptyBall ? facet_empty_ball(c, i) : facet_radius(c, i);
            if (r > alpha_at(c, i))
                gates.Push(r, c, i, dt.CellStamp(c));
        }

        /// <summary>
        /// The paper's Phi(f) (Definition 2, Fig. 23): the radius of the smallest empty ball through the vertices of facet i
        /// of cell c. The balls through the vertices have their centers on the facet's normal line through its
        /// circumcenter; the empty ones are those with the center on the dual Voronoi edge. So Phi(f) is the facet's
        /// circumradius if the edge passes through the facet's plane, otherwise the radius at the edge's end nearer to
        /// it. An alpha ball can pass through the facet if Phi(f) is larger than alpha. At least the circumradius.
        /// </summary>
        double facet_empty_ball(int c, int i, RoundGate g = null)
        {
            Index3i f = dt.FacetVertices(c, i);
            dual_edge(c, i, out Vector3d from, out Vector3d to, g);
            return EmptyBallRadius(dt.GetVertex(f.a), dt.GetVertex(f.b), dt.GetVertex(f.c), from, to);
        }

        const double MinNormal = 2.2250738585072014e-308; // 2^-1022
        const double FastFacetMin = 7.888609052210118e-31; // 2^-100: s^5 >= 2^-500 >> MinNormal
        const double FastFacetMax = 1.2676506002282294e30; // 2^100:  s^5 <= 2^500 << MaxValue
        const double FastW2Min = 1.1830521861667747e-271;  // 2^-900: FastFacetMin * FastW2Min = 2^-1000 >> MinNormal

        static int Pow2Exp(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int biased = (int)((bits >> 52) & 0x7FFL);
            if (biased != 0)
                return biased - 1023;
            long sbits = BitConverter.DoubleToInt64Bits(v * 18014398509481984.0); // 2^54
            return (int)((sbits >> 52) & 0x7FFL) - 1023 - 54;
        }

        static Vector3d ScaleVec(Vector3d v, int n)
        {
            return new Vector3d(ExactPoint3.ScaleB(v.x, n), ExactPoint3.ScaleB(v.y, n), ExactPoint3.ScaleB(v.z, n));
        }

        static double SafeLength(Vector3d d)
        {
            double d2 = d.LengthSquared;
            if (d2 >= 4 * MinNormal && !double.IsInfinity(d2))
                return Math.Sqrt(d2);
            double m = Math.Max(Math.Abs(d.x), Math.Max(Math.Abs(d.y), Math.Abs(d.z)));
            if (double.IsNaN(m))
                return double.NaN;
            if (m == 0)
                return 0;
            if (double.IsInfinity(m))
                return double.PositiveInfinity;
            int e = Pow2Exp(m);
            Vector3d ds = ScaleVec(d, -e);
            return ExactPoint3.ScaleB(Math.Sqrt(ds.LengthSquared), e);
        }

        static double SafeHypot(double a, double b)
        {
            double a2 = a * a, b2 = b * b, sum = a2 + b2;
            if (!double.IsInfinity(sum) && (a == 0 || a2 >= 4 * MinNormal) && (b == 0 || b2 >= 4 * MinNormal))
                return Math.Sqrt(sum);
            double m = Math.Max(Math.Abs(a), Math.Abs(b));
            if (double.IsNaN(m))
                return double.NaN;
            if (m == 0)
                return 0;
            if (double.IsInfinity(m))
                return double.PositiveInfinity;
            int e = Pow2Exp(m);
            double sa = ExactPoint3.ScaleB(a, -e), sb = ExactPoint3.ScaleB(b, -e);
            return ExactPoint3.ScaleB(Math.Sqrt(sa * sa + sb * sb), e);
        }

        // Circumcenter offset x = fc - a and outward unit normal nrm of facet (a, b, d).
        // Ordinary scales execute the exact unscaled formula bit-for-bit; extreme scales, mixed exponents, and slivers rescale by exact powers of two.
        static bool FacetCircumcenter(Vector3d a, Vector3d b, Vector3d d, out Vector3d x, out Vector3d nrm)
        {
            Vector3d u = b - a, v = d - a;
            double s = Math.Max(u.MaxAbs, v.MaxAbs);
            if (s >= FastFacetMin && s <= FastFacetMax) {
                Vector3d w = u.Cross(v);
                double w2 = w.LengthSquared;
                if (w2 >= FastW2Min && !double.IsInfinity(w2)) {
                    Vector3d xf = (u.LengthSquared * v.Cross(w) + v.LengthSquared * w.Cross(u)) / (2 * w2);
                    if (xf.IsFinite) {
                        x = xf;
                        nrm = w / Math.Sqrt(w2);
                        return true;
                    }
                }
            }
            if (!a.IsFinite || !b.IsFinite || !d.IsFinite) {
                x = new Vector3d(double.NaN); nrm = new Vector3d(double.NaN);
                return false;
            }
            int preShift = 0;
            if (!u.IsFinite || !v.IsFinite) {
                u = 0.5 * b - 0.5 * a;
                v = 0.5 * d - 0.5 * a;
                preShift = 1;
            }
            double su = u.MaxAbs, sv = v.MaxAbs;
            if (!(su > 0) || !(sv > 0)) {
                x = new Vector3d(double.NaN); nrm = new Vector3d(double.NaN);
                return false;
            }
            int eu = Pow2Exp(su), ev = Pow2Exp(sv);
            Vector3d us = ScaleVec(u, -eu), vs = ScaleVec(v, -ev);
            Vector3d ws = us.Cross(vs);
            double wm = ws.MaxAbs;
            if (!(wm > 0)) {
                x = new Vector3d(double.NaN); nrm = new Vector3d(double.NaN);
                return false;
            }
            int wExp = Pow2Exp(wm);
            Vector3d wn = ScaleVec(ws, -wExp);
            double wn2 = wn.LengthSquared;
            double denom = 2 * wn2;
            Vector3d n1 = us.LengthSquared * vs.Cross(wn);
            Vector3d n2 = vs.LengthSquared * wn.Cross(us);
            int shift1 = eu + preShift - wExp, shift2 = ev + preShift - wExp;
            if (Math.Abs(eu - ev) > 60 && Math.Max(shift1, shift2) <= 1000) {
                x = ScaleVec(n1 / denom, shift1) + ScaleVec(n2 / denom, shift2);
            } else if (eu >= ev) {
                x = ScaleVec((n1 + ScaleVec(n2, ev - eu)) / denom, shift1);
            } else {
                x = ScaleVec((ScaleVec(n1, eu - ev) + n2) / denom, shift2);
            }
            nrm = wn / Math.Sqrt(wn2);
            return true;
        }

        static double SafePlaneSignedOffset(Vector3d p, Vector3d a, Vector3d x, Vector3d fc, Vector3d nrm)
        {
            if (fc.IsFinite) {
                Vector3d diff = p - fc;
                if (diff.IsFinite) {
                    double t = diff.Dot(nrm);
                    if (!double.IsInfinity(t))
                        return t;
                }
            }
            if (!p.IsFinite || !a.IsFinite || !x.IsFinite)
                return double.NaN;
            return 4.0 * ((0.25 * p - 0.25 * a) - 0.25 * x).Dot(nrm);
        }

        /// <summary>
        /// (tests) the smallest radius of the balls through a, b, d whose centers lie on the segment [from, to] of the
        /// triangle's normal line through its circumcenter (Phi(f) of facet_empty_ball)
        /// </summary>
        internal static double EmptyBallRadius(Vector3d a, Vector3d b, Vector3d d, Vector3d from, Vector3d to)
        {
            if (!FacetCircumcenter(a, b, d, out Vector3d x, out Vector3d nrm))
                return double.NaN;
            double R = SafeLength(x);
            if (double.IsInfinity(R) || double.IsNaN(R))
                return R;
            Vector3d fc = a + x;
            double t0 = SafePlaneSignedOffset(from, a, x, fc, nrm);
            double t1 = SafePlaneSignedOffset(to, a, x, fc, nrm);
            // (a flat facet: no finite normal; NaN compares false and gives the circumradius, as before)
            if (!(Math.Min(t0, t1) > 0) && !(Math.Max(t0, t1) < 0))
                return R;
            double t = Math.Min(Math.Abs(t0), Math.Abs(t1));
            return SafeHypot(R, t);
        }

        /// <summary>
        /// Circumradius of facet i of cell c
        /// </summary>
        double facet_radius(int c, int i)
        {
            Index3i f = dt.FacetVertices(c, i);
            Vector3d a = dt.GetVertex(f.a), b = dt.GetVertex(f.b), d = dt.GetVertex(f.c);
            if (!FacetCircumcenter(a, b, d, out Vector3d x, out _))
                return double.NaN;
            return SafeLength(x);
        }

        /// <summary>
        /// The Voronoi edge dual to facet i of the inside cell c, from the circumcenter of the outside cell to
        /// that of c (centers of the empty balls through the facet; a ray for a facet on the box)
        /// </summary>
        void dual_edge(int c, int i, out Vector3d from, out Vector3d to, RoundGate g = null)
        {
            Index3i f = dt.FacetVertices(c, i);
            Vector3d a = dt.GetVertex(f.a), b = dt.GetVertex(f.b), d = dt.GetVertex(f.c);
            FacetCircumcenter(a, b, d, out Vector3d x, out Vector3d nrm); // nrm outwards of c
            Vector3d fc = a + x;
            to = clamp_center(circumcenter(c, g), fc, nrm, -1);
            int n = dt.Neighbour(c, i);
            if (n < 0)
                from = fc + (Math.Max((to - fc).Dot(nrm), 0) + 4 * dt.Box.DiagonalLength) * nrm;
            else
                from = clamp_center(circumcenter(n, g), fc, nrm, 1);
        }

        // circumcenters of flat cells can be far away or not finite: keep them on the facet's normal line,
        // within a few box diagonals (beyond that, they are outside the box either way)
        Vector3d clamp_center(Vector3d cc, Vector3d fc, Vector3d nrm, int side)
        {
            double lim = 4 * dt.Box.DiagonalLength;
            if (!cc.IsFinite)
                return fc + side * lim * nrm;
            double t = (cc - fc).Dot(nrm);
            // (a difference that overflows can make t NaN: then the centre is not trusted either)
            if (double.IsNaN(t))
                return fc + side * lim * nrm;
            if (Math.Abs(t) > lim)
                return fc + Math.Sign(t) * lim * nrm;
            return cc;
        }

        // Rule 1: first crossing of the Voronoi edge from -> to with the offset surface
        bool rule_intersection(Vector3d from, Vector3d to, out Vector3d p)
        {
            p = Vector3d.Zero;
            double t = oracle.FirstEntry(from, to, offset);
            if (t < 0)
                return false;
            if (t > 0) {
                p = from + t * (to - from);
                return true;
            }
            // from is already within the offset: the edge crosses the surface if it leaves (bisection)
            double dto = oracle.Distance(to) - offset;
            if (!(dto > 0))
                return false;
            double lo = 0, hi = 1;
            for (int k = 0; k < 60; ++k) {
                double mid = 0.5 * (lo + hi);
                if (oracle.Distance(from + mid * (to - from)) > offset) hi = mid; else lo = mid;
            }
            p = from + hi * (to - from);
            return true;
        }

        double vertex_distance(int v, RoundGate g = null)
        {
            double d = vertexDistance[v];
            if (double.IsNaN(d)) {
                d = oracle.Distance(dt.GetVertex(v));
                if (g != null) g.Distances.Add((v, d));
                else vertexDistance[v] = d;
            }
            return d;
        }

        // does cell c intersect the input (come closer than the contact tolerance)?
        bool cell_touches_input(int c, RoundGate g = null)
        {
            int st = dt.CellStamp(c);
            if (g != null) {
                if (touchStamp[c] == st) return touchCache[c] == 1;
                bool x = touches_input(c, g);
                g.Touches.Add((c, st, x));
                return x;
            }
            if (touchStamp[c] != st) {
                touchCache[c] = (sbyte)(touches_input(c) ? 1 : 0);
                touchStamp[c] = st;
            }
            return touchCache[c] == 1;
        }

        bool touches_input(int c, RoundGate g = null)
        {
            Index4i t = dt.GetCell(c);
            for (int j = 0; j < 4; ++j)
                if (vertex_distance(t[j], g) < contact) return true;
            Vector3d a = dt.GetVertex(t.a), b = dt.GetVertex(t.b), d = dt.GetVertex(t.c), e = dt.GetVertex(t.d);
            // the cell is within (longest edge at v) of each vertex v: far enough from the input if a vertex is
            // farther from it than that (distance is 1-Lipschitz). (A closest point query at the centroid rejects
            // almost nothing either: near the result the cells are larger than their distance to the input.)
            double ab = a.Distance(b), ad = a.Distance(d), ae = a.Distance(e), bd = b.Distance(d), be = b.Distance(e), de = d.Distance(e);
            if (vertex_distance(t.a, g) - Math.Max(ab, Math.Max(ad, ae)) > contact || vertex_distance(t.b, g) - Math.Max(ab, Math.Max(bd, be)) > contact
                || vertex_distance(t.c, g) - Math.Max(ad, Math.Max(bd, de)) > contact || vertex_distance(t.d, g) - Math.Max(ae, Math.Max(be, de)) > contact)
                return false;
            return oracle.TetrahedronTouches(a, b, d, e, contact);
        }

        // Rule 2: projection of the circumcenter of c onto the offset surface. The projected center is the cell's own,
        // not the end of the dual edge (clamped for flat cells: dual_edge): with the true center, the point lies deep
        // inside the empty circumsphere (c touches the input, so the center is closer than the radius R to it, and
        // |center - p| = |distance - offset| <= R - min(offset, R - offset) + contact), so it removes the cell and is at
        // least min(offset, alpha - offset) - contact from every vertex (R > alpha: the gate facet is larger). The projection of the
        // clamped center of a flat cell with a box corner (circumradius above 4 box diagonals, at small alpha) missed
        // the circumsphere: the cell stayed, and the points of neighbouring flat cells landed next to each other,
        // down to 1e-6 alpha apart, which made needles on the result. If the point does not lie strictly inside the
        // circumsphere after all (center not finite, rounding), the clamped end of the dual edge is projected as before
        // (counted, see Counts["projection_fallbacks"]). The guard proves that the cell is removed, not the depth: with
        // a rounded circumcenter the separation holds up to that rounding.
        bool rule_projection(int c, int i, Vector3d to, out Vector3d p, RoundGate g = null)
        {
            Vector3d cc = circumcenter(c, g);
            if (ForceProjectionFallback == false && MathUtil.IsFinite(cc.x) && MathUtil.IsFinite(cc.y) && MathUtil.IsFinite(cc.z)
                && project_to_offset(c, i, cc, out p) && dt.InCircumsphere(c, p) > 0)
                return true;
            if (g != null) g.Fallback = true;
            else projectionFallbacks++;
            return project_to_offset(c, i, to, out p);
        }

        // the point of the offset surface closest to cc (the closest input point moved by offset towards cc)
        bool project_to_offset(int c, int i, Vector3d cc, out Vector3d p)
        {
            Vector3d q;
            double d2 = oracle.DistanceSquared(cc, out q);
            // (a distance that overflows (a circumcenter beyond 1e154) gives no direction: p would be q, on the input)
            if (!MathUtil.IsFinite(d2)) {
                p = Vector3d.Zero;
                return false;
            }
            double dist = Math.Sqrt(d2);
            Vector3d dir;
            if (dist > 1e-12 * diag) {
                dir = (cc - q) / dist;
            } else {
                // circumcenter on the input: go towards the outside cell
                Index3i f = dt.FacetVertices(c, i);
                dir = AlphaWrapOracle.Unit((dt.GetVertex(f.b) - dt.GetVertex(f.a)).Cross(dt.GetVertex(f.c) - dt.GetVertex(f.a)));
            }
            p = q + offset * dir;
            return double.IsNaN(p.x + p.y + p.z) == false;
        }


        // ---- post-processing ----

        // ---- refinement at non-manifold spots ----

        // The paper's carving gives an immersed, not an embedded, surface: it can pinch at edges and vertices (Section 8).
        // The manifold step (make_manifold) moves outside cells inside until the surface is a 2-manifold, which puts
        // their facets on the result. These were never gates: circumradius above alpha (they were carved through such
        // facets), so no angle bound, and the result moves farther out (MeshRepair-400 wrap cases and an 800 mesh
        // Thingi10K sample: every result triangle below the angle bound came from them). Here, each outside cell the
        // manifold step would move inside (found by a trial run on a copy of the labels) gets a Steiner point on the offset
        // surface, and the refinement continues; its new cells are carved through gates as usual. Most pinches disappear
        // within a few rounds; the manifold step handles the rest. The points keep the separation of the class doc:
        //   - the projection of the cell's circumcenter onto the offset surface, if it lies at least
        //     min(offset, alpha - offset) inside the circumsphere (depth in floating point, inside exactly);
        //   - otherwise the first crossing of the offset surface on the dual edge of a facet towards an inside cell, if that
        //     facet's circumradius is at least that much: the point is the center of an empty ball through the facet's
        //     vertices, at least as large as the facet's circumcircle.
        // Terminates: at most MaxNonManifoldRounds rounds, each inserts at least one point or ends the loop.
        /// <summary>
        /// (tests) the pinch refinement before the quality refinement ends without the full trial that confirms a local trial
        /// which found nothing (Alpha Wrap 3.0 lever 4): the pinch refinement after the quality refinement runs then (also
        /// without quality points) and confirms with a full trial, whose labels the manifold step reuses as before. The result
        /// differs from the confirmed run only where that skipped trial would have found a spot the local trials missed
        /// (Counts confirm_skipped; a spot found later is refined after the quality points instead of before). If the quality
        /// refinement ends at MaxSteinerPoints (PointLimitReached), the second pass does not run: such a spot is then left to
        /// the final manifold step, as every spot is after the point limit (no point could be inserted for it); where the
        /// skipped trial would have found nothing, the final manifold step gives the labels it would have kept
        /// </summary>
        internal bool SkipFirstConfirm = true;
        bool skippedConfirm;

        WrapStatus refine_non_manifold(bool confirm = true)
        {
            long rounds = 0, points = 0, cells = 0, skipped = 0, pulled = 0;
            var pinch = new List<int>();
            var stamps = new List<int>();
            WrapStatus status = WrapStatus.Success;
            for (int round = 0; round < MaxNonManifoldRounds && status == WrapStatus.Success; ++round) {
                if (cancelled())
                    return WrapStatus.Cancelled;
                long tt = Stopwatch.GetTimestamp();
                WrapStatus trial = cells_moved_by_manifold_step(pinch, out bool local);
                ticksTrial += Stopwatch.GetTimestamp() - tt;
                if (trial == WrapStatus.Cancelled)
                    return trial;
                if (trial == WrapStatus.Success && pinch.Count > 0 && local) localFound++;
                // (a local trial that found nothing is confirmed by a full one: a local trial can miss a spot, see
                // LocalPinchTrials, and the refinement would stop with it left to the manifold step. If the full trial moves
                // nothing either, its labels are kept as usual)
                if (trial == WrapStatus.Success && pinch.Count == 0 && local && !confirm) {
                    // (the labels the confirming trial would have kept when it moved nothing: the pockets removed, see
                    // cells_moved_by_manifold_step; the quality refinement sees those)
                    skippedConfirm = true;
                    add_count("confirm_skipped", 1);
                    remove_pockets();
                } else if (trial == WrapStatus.Success && pinch.Count == 0 && local) {
                    confirmTrials++;
                    tt = Stopwatch.GetTimestamp();
                    trial = cells_moved_by_manifold_step(pinch, out local, true);
                    ticksTrial += Stopwatch.GetTimestamp() - tt;
                    if (trial == WrapStatus.Cancelled)
                        return trial;
                    if (pinch.Count > 0) confirmFound++;
                }
                // (a failing manifold step fails again after the refinement and reports it)
                if (trial != WrapStatus.Success || pinch.Count == 0)
                    break;
                cells += pinch.Count;
                stamps.Clear();
                foreach (int c in pinch)
                    stamps.Add(dt.CellStamp(c));
                int inserted = 0;
                for (int k = 0; k < pinch.Count; ++k) {
                    int c = pinch[k];
                    // (an earlier point of this round can have replaced the cell, or carving relabelled it)
                    if (!dt.IsCell(c) || dt.CellStamp(c) != stamps[k] || label[c] != Outside)
                        continue;
                    if (steiner >= MaxSteinerPoints) {
                        status = WrapStatus.PointLimitReached;
                        break;
                    }
                    if (pinch_point(c, out Vector3d p) && insert_steiner(p, c, 3)) {
                        inserted++;
                        if (lastPinchPulled) pulled++;
                    }
                    else
                        skipped++;
                }
                points += inserted;
                if (inserted == 0)
                    break;
                rounds++;
                WrapStatus refined = refine_and_carve();
                if (refined != WrapStatus.Success)
                    status = refined;
                if (status != WrapStatus.Success)
                    break;
            }
            // (totals: the pinch refinement runs again after the quality refinement)
            add_count("pinch_rounds", rounds);
            add_count("pinch_points", points);
            add_count("pinch_cells", cells);
            // cells without a qualifying point (or whose point the triangulation rejected): left to the manifold step
            add_count("pinch_skipped", skipped);
            // (PullPinchPoints: the inserted points of those, not on the offset surface)
            if (PullPinchPoints) add_count("pinch_pulled_points", pulled);
            return status;
        }

        void add_count(string name, long value)
        {
            Counts.TryGetValue(name, out long before);
            Counts[name] = before + value;
        }

        // ---- quality refinement of the result facets (RefineMinAngleDegrees) ----

        // cells created or carved since the last round (null: not tracked)
        List<int> touched;

        // is the smallest angle of facet i of cell c below RefineMinAngleDegrees? sin(min angle) = shortest edge / (2 R)
        // (scale free; a degenerate facet, R infinite or NaN, counts as bad)
        bool poor_facet(int c, int i, double sinMin)
        {
            Index3i f = dt.FacetVertices(c, i);
            Vector3d a = dt.GetVertex(f.a), b = dt.GetVertex(f.b), d = dt.GetVertex(f.c);
            double e = Math.Min(a.Distance(b), Math.Min(b.Distance(d), d.Distance(a)));
            return !(e >= 2 * facet_radius(c, i) * sinMin);
        }

        // the result facets (inside cell, facet to an outside cell) of the cells in `cells` (all cells if null) that are poor
        void poor_facets(List<int> cells, double sinMin, List<int> outCells, List<int> outFacets)
        {
            outCells.Clear(); outFacets.Clear();
            // (a facet is reached from its inside and its outside cell, and a cell can be in the list twice: each facet
            // once, in the order first reached)
            var seen = new HashSet<long>();
            Action<int, int> add = (m, i) => {
                if (seen.Add(4L * m + i) && poor_facet(m, i, sinMin)) { outCells.Add(m); outFacets.Add(i); }
            };
            Action<int> visit = (c) => {
                if (!dt.IsCell(c)) return;
                if (label[c] == Inside) {
                    for (int i = 0; i < 4; ++i)
                        if (label_of(dt.Neighbour(c, i)) == Outside) add(c, i);
                } else {
                    for (int j = 0; j < 4; ++j) {
                        int m = dt.Neighbour(c, j);
                        if (m < 0 || label[m] != Inside) continue;
                        add(m, dt.FacetTo(m, c));
                    }
                }
            };
            if (cells == null) {
                foreach (int c in dt.CellIndices())
                    if (label[c] == Inside) visit(c);
            } else {
                foreach (int c in cells) visit(c);
            }
        }

        // Rounds of: the poor result facets get a Steiner point (quality_point), then the refinement and carving continue.
        // The first round looks at every result facet, the later ones at the facets of the cells created or carved since.
        // Terminates: at most MaxQualityRounds rounds; each inserts a point or ends the loop.
        WrapStatus refine_quality()
        {
            double sinMin = Math.Sin(RefineMinAngleDegrees * MathUtil.Deg2Rad);
            long rounds = 0, points = 0, facets = 0, skipped = 0;
            var cs = new List<int>(); var fs = new List<int>(); var stamps = new List<int>();
            List<int> scan = null;
            WrapStatus status = WrapStatus.Success;
            for (int round = 0; round < MaxQualityRounds; ++round) {
                if (cancelled()) { status = WrapStatus.Cancelled; break; }
                poor_facets(scan, sinMin, cs, fs);
                if (cs.Count == 0) break;
                facets += cs.Count;
                stamps.Clear();
                foreach (int c in cs) stamps.Add(dt.CellStamp(c));
                touched = new List<int>();
                int inserted = 0;
                for (int k = 0; k < cs.Count && status == WrapStatus.Success; ++k) {
                    int c = cs[k], i = fs[k];
                    // (an earlier point of this round can have replaced the cell)
                    if (!dt.IsCell(c) || dt.CellStamp(c) != stamps[k] || label[c] != Inside || label_of(dt.Neighbour(c, i)) != Outside)
                        continue;
                    if (steiner >= MaxSteinerPoints) { status = WrapStatus.PointLimitReached; break; }
                    if (quality_point(c, i, out Vector3d p) && insert_steiner(p, c, 4)) inserted++;
                    else skipped++;
                }
                points += inserted;
                if (inserted > 0) rounds++;
                // (also after the point limit: the cells of this round's points are carved as far as no further point is
                // needed, as refine_non_manifold does; the status stays PointLimitReached unless cancelled)
                if (inserted > 0 && (status == WrapStatus.Success || status == WrapStatus.PointLimitReached)) {
                    WrapStatus carve = refine_and_carve();
                    if (status == WrapStatus.Success || carve == WrapStatus.Cancelled) status = carve;
                }
                scan = touched;
                touched = null;
                if (inserted == 0 || status != WrapStatus.Success) break;
            }
            touched = null;
            // (refine_and_carve sets it; a limit reached in this loop ends it before)
            Counts["steiner_points"] = steiner;
            Counts["quality_rounds"] = rounds;
            Counts["quality_points"] = points;
            Counts["quality_facets"] = facets;
            // poor facets without a qualifying point (or whose point the triangulation rejected): they stay
            Counts["quality_skipped"] = skipped;
            return status;
        }

        // a Steiner point for the poor result facet i of the inside cell c, false if none keeps the separation:
        //   - the first crossing of its dual Voronoi edge with the offset surface (the center of its surface Delaunay ball:
        //     an empty ball through its vertices), if that ball's radius is at least min(offset, alpha - offset);
        //   - otherwise the projection of c's circumcenter onto the offset surface, if it lies at least that deep inside
        //     c's circumsphere (depth in floating point, inside exactly; as pinch_point).
        bool quality_point(int c, int i, out Vector3d p)
        {
            double sep = Math.Min(offset, alpha - offset);
            dual_edge(c, i, out Vector3d from, out Vector3d to);
            // (the ball's radius is at least the facet's circumradius R, and a facet below 30 degrees has R > its shortest
            // edge >= the separation: implied for RefineMinAngleDegrees up to 30, checked for larger values)
            if (rule_intersection(from, to, out p))
                return p.Distance(dt.GetVertex(dt.FacetVertices(c, i).a)) >= sep;
            Vector3d cc = circumcenter(c);
            if (!(MathUtil.IsFinite(cc.x) && MathUtil.IsFinite(cc.y) && MathUtil.IsFinite(cc.z)))
                return false;
            double r = cc.Distance(dt.GetVertex(dt.CellVertex(c, 0)));
            return project_to_offset(c, i, cc, out p) && cc.Distance(p) <= r - sep && dt.InCircumsphere(c, p) > 0;
        }

        // true while the labels are those of a successful make_manifold run without changes since (see
        // cells_moved_by_manifold_step); cleared by every insertion and carving: refine_non_manifold stops after such a
        // trial, but the quality refinement (RefineMinAngleDegrees) inserts and carves after it)
        bool labelsManifold;

        /// <summary>
        /// (Alpha Wrap 2.0 WP3 lever 4b) the trial runs of the manifold step after the first one start only from the vertices
        /// whose star changed since the last trial (the cells inserted or carved since; an insertion's new cells have every
        /// vertex of the cells it replaced) and those that trial found non-manifold, instead of every vertex on the result.
        /// The step processes them in another order, so it can pick other cells, and the refinement other points: not
        /// bit-identical (T1, 100 Thingi10K meshes: 6 differ, by at most 0.2 % triangles and 0.06 degrees of p01). A local
        /// trial can also miss a spot (the outer remove_pockets of a trial fills or reopens pockets, which changes stars away
        /// from the changed cells), so its labels are never kept, and a local trial that finds nothing is confirmed by a full
        /// trial before the refinement stops (Counts local_trials_confirmed, and local_trials_missed when the full one found
        /// something). The labels of that full trial are reused when it moved nothing (ReuseTrialLabels); otherwise the
        /// final manifold step is the full one. The guarantees come from that final step, as before
        /// </summary>
        internal bool LocalPinchTrials = true;
        // cells created or carved since the last trial (null before the first trial of a Compute), the vertices of the cells
        // the last trial moved, the number of local trials
        List<int> changedSinceTrial;
        readonly List<int> lastTrialVertices = new List<int>();
        long localTrials, localFound, confirmTrials, confirmFound;
        /// <summary> (tests) false: the manifold step runs again after a trial that moved nothing (the same result) </summary>
        internal bool ReuseTrialLabels = true;

        // the outside cells that remove_pockets and make_manifold would move inside, without the pockets (enclosed outside
        // regions, whose facets do not reach the result); the labels and counts are restored
        WrapStatus cells_moved_by_manifold_step(List<int> moved, out bool local, bool full = false)
        {
            moved.Clear();
            int n = dt.MaxCellID;
            byte[] saved = new byte[n];
            Array.Copy(label, saved, n);
            var savedCounts = new Dictionary<string, long>(Counts);
            remove_pockets();
            byte[] afterPockets = new byte[n];
            Array.Copy(label, afterPockets, n);
            // (LocalPinchTrials, after a first trial: only the vertices whose star changed since the last trial, or that the
            // last trial found non-manifold, can be non-manifold: the other ones were manifold there and kept their stars)
            List<int> seeds = null;
            if (LocalPinchTrials && changedSinceTrial != null && !full) {
                seeds = new List<int>(lastTrialVertices);
                foreach (int c in changedSinceTrial)
                    if (dt.IsCell(c))
                        for (int j = 0; j < 4; ++j) seeds.Add(dt.CellVertex(c, j));
                localTrials++;
            }
            local = seeds != null;
            WrapStatus status = make_manifold(seeds);
            foreach (int c in dt.CellIndices())
                if (afterPockets[c] == Outside && label[c] == Inside) moved.Add(c);
            lastTrialVertices.Clear();
            foreach (int c in moved)
                for (int j = 0; j < 4; ++j) lastTrialVertices.Add(dt.CellVertex(c, j));
            changedSinceTrial = new List<int>();
            // nothing moved in a full trial: make_manifold changed no label, so the labels and counts are those that
            // remove_pockets and make_manifold give after the refinement: kept (labelsManifold, until a later insertion or
            // carving)
            // (only a full trial: a local one need not have seen every vertex)
            if (status == WrapStatus.Success && moved.Count == 0 && ReuseTrialLabels && seeds == null) {
                labelsManifold = true;
                return status;
            }
            Array.Copy(saved, label, n);
            Counts.Clear();
            foreach (var kv in savedCounts)
                Counts[kv.Key] = kv.Value;
            return status;
        }

        // a Steiner point for the outside cell c at a pinch (see refine_non_manifold), false if neither candidate qualifies
        // (the last pinch_point returned a pulled point: refine_non_manifold counts it once it is inserted)
        bool lastPinchPulled;

        bool pinch_point(int c, out Vector3d p)
        {
            lastPinchPulled = false;
            double depth = Math.Min(offset, alpha - offset);
            Vector3d cc = circumcenter(c);
            if (MathUtil.IsFinite(cc.x) && MathUtil.IsFinite(cc.y) && MathUtil.IsFinite(cc.z)) {
                double r = cc.Distance(dt.GetVertex(dt.CellVertex(c, 0)));
                if (project_to_offset(c, 0, cc, out p) && cc.Distance(p) <= r - depth && dt.InCircumsphere(c, p) > 0)
                    return true;
            }
            for (int j = 0; j < 4; ++j) {
                int m = dt.Neighbour(c, j);
                if (m < 0 || label[m] != Inside)
                    continue;
                int f = dt.FacetTo(m, c);
                if (!(facet_radius(m, f) >= depth))
                    continue;
                dual_edge(m, f, out Vector3d from, out Vector3d to);
                if (rule_intersection(from, to, out p))
                    return true;
            }
            // PullPinchPoints: the projected center pulled back towards the center until it lies the depth inside the
            // circumsphere, if that point is at most PullMaxOffsets offsets from the input (see the option)
            if (PullPinchPoints && pulled_pinch_point(c, cc, depth, out p)) {
                lastPinchPulled = true;
                return true;
            }
            // on the retry only, a cell with a box corner (flat input: the huge cells above and below a plane of Steiner points) that neither
            // candidate qualifies for: the projected center only has to lie strictly inside the circumsphere (exactly), without
            // the depth. The point can be closer to a vertex than the separation, but the manifold step would move the
            // cell inside and put the box corner on the result, which fails the wrap
            if (forceRefineNonManifold && has_corner(c) && MathUtil.IsFinite(cc.x) && MathUtil.IsFinite(cc.y) && MathUtil.IsFinite(cc.z)
                && project_to_offset(c, 0, cc, out p) && dt.InCircumsphere(c, p) > 0) {
                add_count("pinch_corner_points", 1);
                return true;
            }
            p = Vector3d.Zero;
            return false;
        }


        // the point x = cc + (q - cc) (r - depth) / |q - cc| on the segment from the circumcenter cc of the outside cell c (radius r)
        // to the point q of the offset surface closest to cc, used where q lies less than the depth inside the circumsphere:
        //   - separation: the circumsphere is empty, so every vertex is at least r from cc, and at least r - |x - cc| = depth
        //     from x (in floating point, as the depth test of the first candidate: cc is rounded, for a sliver by more than an
        //     ulp, so r is the smallest distance from cc to the cell's four vertices; x inside the sphere exactly);
        //   - offset: where d(cc) > offset (an outside cell's circumcenter normally is: a gate whose dual edge crosses the offset
        //     surface gets a rule 1 point instead), the distance to the input falls linearly along the segment towards the closest
        //     input point, so d(x) = d(cc) - (r - depth) > d(q) = offset. Not assumed: d(x) is checked;
        //   - band: x is used only if offset <= d(x) <= PullMaxOffsets * offset.
        bool pulled_pinch_point(int c, Vector3d cc, double depth, out Vector3d p)
        {
            p = Vector3d.Zero;
            if (!(MathUtil.IsFinite(cc.x) && MathUtil.IsFinite(cc.y) && MathUtil.IsFinite(cc.z)))
                return false;
            double r = double.MaxValue;
            for (int j = 0; j < 4; ++j)
                r = Math.Min(r, cc.Distance(dt.GetVertex(dt.CellVertex(c, j))));
            if (!(r > depth) || !project_to_offset(c, 0, cc, out Vector3d q))
                return false;
            double len = cc.Distance(q);
            // (len <= r - depth: q itself qualified, the first candidate; that test failed when it gets here, unless InCircumsphere
            // rejected q, and then x would be q)
            if (!(len > r - depth))
                return false;
            Vector3d x = cc + (q - cc) * ((r - depth) / len);
            if (!(dt.InCircumsphere(c, x) > 0))
                return false;
            double dx = oracle.Distance(x);
            if (!(dx >= offset && dx <= PullMaxOffsets * offset))
                return false;
            p = x;
            return true;
        }

        // outside cells not connected to the box boundary (enclosed by an insertion) become inside
        // (reached: pocketStamp[c] == pocketStampValue; the arrays are kept between the calls)
        int[] pocketStamp = new int[0];
        int pocketStampValue;
        readonly Stack<int> pocketStack = new Stack<int>();

        int remove_pockets(List<int> flipped = null)
        {
            if (pocketStamp.Length < dt.MaxCellID) {
                pocketStamp = new int[Math.Max(dt.MaxCellID, 2 * pocketStamp.Length)];
                pocketStampValue = 0;
            }
            if (++pocketStampValue == int.MaxValue) { Array.Clear(pocketStamp, 0, pocketStamp.Length); pocketStampValue = 1; }
            int[] reachedAt = pocketStamp;
            int mark = pocketStampValue;
            if (parallel_trials(dt.MaxCellID))
                return remove_pockets_parallel(reachedAt, mark, flipped);
            var stack = pocketStack;
            stack.Clear();
            foreach (int c in dt.CellIndices()) {
                if (label[c] != Outside) continue;
                for (int i = 0; i < 4; ++i)
                    if (dt.Neighbour(c, i) < 0) { reachedAt[c] = mark; stack.Push(c); break; }
            }
            while (stack.Count > 0) {
                int c = stack.Pop();
                for (int i = 0; i < 4; ++i) {
                    int n = dt.Neighbour(c, i);
                    if (n >= 0 && reachedAt[n] != mark && label[n] == Outside) { reachedAt[n] = mark; stack.Push(n); }
                }
            }
            int count = 0;
            foreach (int c in dt.CellIndices())
                if (label[c] == Outside && reachedAt[c] != mark) {
                    label[c] = Inside;
                    flipped?.Add(c);
                    count++;
                }
            Counts["pocket_cells"] = (Counts.TryGetValue("pocket_cells", out long pc) ? pc : 0) + count;
            return count;
        }

        /// <summary> (tests) the stars of the last triangulation (offsets, cells), built in parallel or not, with `threads` threads </summary>
        internal (int[] start, int[] cells) StarsForTests(bool parallel, int threads)
        {
            bool saved = ParallelTrials;
            int savedMin = MinParallelTrialCells;
            ParallelTrials = parallel;
            MinParallelTrialCells = 0;
            if (team != null) throw new InvalidOperationException("a test hook inside Compute");
            team = threads > 1 ? new WorkerTeam(threads) : null;
            try {
                starsOf = null;
                build_stars();
                int nv = dt.VertexCount;
                var start = new int[nv + 1];
                Array.Copy(starStart, start, nv + 1);
                var cells = new int[start[nv]];
                Array.Copy(starCells, cells, start[nv]);
                return (start, cells);
            } finally {
                team?.Dispose();
                team = null;
                ParallelTrials = saved;
                MinParallelTrialCells = savedMin;
            }
        }

        /// <summary>
        /// (tests) labels every cell of the last triangulation by outside(cell) and returns the vertices whose manifold-step
        /// check the parallel precheck finds to change nothing (all vertices checked, `threads` threads); the labels stay changed
        /// </summary>
        internal List<int> UnchangedByCheckForTests(Func<int, bool> outside, int threads)
        {
            foreach (int c in dt.CellIndices()) label[c] = outside(c) ? Outside : Inside;
            int savedMin = MinParallelTrialCells;
            MinParallelTrialCells = 0;
            if (team != null) throw new InvalidOperationException("a test hook inside Compute");
            team = new WorkerTeam(Math.Max(2, threads));
            try {
                starsOf = null;
                build_stars();
                var work = new Queue<int>();
                for (int v = 0; v < dt.VertexCount; ++v) work.Enqueue(v);
                precheck_stars(work);
                var res = new List<int>();
                for (int v = 0; v < dt.VertexCount; ++v)
                    if (starTrivial[v] == starMark) res.Add(v);
                return res;
            } finally {
                team.Dispose();
                team = null;
                MinParallelTrialCells = savedMin;
            }
        }

        /// <summary>
        /// (tests) labels every cell of the last triangulation by outside(cell), runs the pocket search (in parallel if
        /// parallel, with `threads` threads) and returns the cells it moved inside, in its order; the labels stay changed
        /// </summary>
        internal List<int> PocketsForTests(Func<int, bool> outside, bool parallel, int threads)
        {
            foreach (int c in dt.CellIndices()) label[c] = outside(c) ? Outside : Inside;
            var flipped = new List<int>();
            bool saved = ParallelTrials;
            int savedMin = MinParallelTrialCells;
            ParallelTrials = parallel;
            MinParallelTrialCells = 0;
            if (team != null) throw new InvalidOperationException("a test hook inside Compute");
            team = threads > 1 ? new WorkerTeam(threads) : null;
            try {
                remove_pockets(flipped);
            } finally {
                team?.Dispose();
                team = null;
                ParallelTrials = saved;
                MinParallelTrialCells = savedMin;
            }
            return flipped;
        }

        // remove_pockets with a level-synchronous search: the reached set is the outside region connected to the box boundary,
        // whatever the order; the flipped cells are collected per block of ids and joined in block order, which is the order of
        // the serial scan (increasing id)
        readonly List<List<int>> blockLists = new List<List<int>>();
        int remove_pockets_parallel(int[] reachedAt, int mark, List<int> flipped)
        {
            int nc = dt.MaxCellID;
            int blocks = (nc + TrialBlock - 1) / TrialBlock;
            while (blockLists.Count < Math.Max(blocks, 64)) blockLists.Add(new List<int>());
            // the outside cells on the box
            for_cell_blocks(nc, (b, c0, c1) => {
                var list = blockLists[b];
                list.Clear();
                for (int c = c0; c < c1; ++c) {
                    if (!dt.IsCell(c) || label[c] != Outside) continue;
                    for (int i = 0; i < 4; ++i)
                        if (dt.Neighbour(c, i) < 0) { reachedAt[c] = mark; list.Add(c); break; }
                }
            });
            var frontier = new List<int>();
            for (int b = 0; b < blocks; ++b) frontier.AddRange(blockLists[b]);
            var next = new List<int>();
            while (frontier.Count > 0) {
                int chunks = Math.Min(blockLists.Count, Math.Max(1, frontier.Count / 256));
                List<int> f = frontier;
                team.For(chunks, k => {
                    var list = blockLists[k];
                    list.Clear();
                    int i0 = (int)((long)f.Count * k / chunks), i1 = (int)((long)f.Count * (k + 1) / chunks);
                    for (int q = i0; q < i1; ++q) {
                        int c = f[q];
                        for (int i = 0; i < 4; ++i) {
                            int n = dt.Neighbour(c, i);
                            if (n < 0 || label[n] != Outside) continue;
                            int was = System.Threading.Volatile.Read(ref reachedAt[n]);
                            if (was != mark && System.Threading.Interlocked.CompareExchange(ref reachedAt[n], mark, was) == was)
                                list.Add(n);
                        }
                    }
                });
                next.Clear();
                for (int k = 0; k < chunks; ++k) next.AddRange(blockLists[k]);
                var t = frontier; frontier = next; next = t;
            }
            // the outside cells not reached become inside (if a worker throws here, some blocks are flipped and others not;
            // the exception ends Compute, nothing reads these labels again before the next setup)
            for_cell_blocks(nc, (b, c0, c1) => {
                var list = blockLists[b];
                list.Clear();
                for (int c = c0; c < c1; ++c)
                    if (dt.IsCell(c) && label[c] == Outside && reachedAt[c] != mark) {
                        label[c] = Inside;
                        list.Add(c);
                    }
            });
            int count = 0;
            for (int b = 0; b < blocks; ++b) {
                count += blockLists[b].Count;
                flipped?.AddRange(blockLists[b]);
            }
            Counts["pocket_cells"] = (Counts.TryGetValue("pocket_cells", out long pc) ? pc : 0) + count;
            return count;
        }

        // cells incident to each vertex (CSR), built for the triangulation starsOf after starsInsertions successful insertions
        // into it (only insertions change it: the manifold step changes labels)
        int[] starStart = new int[0], starCells = new int[0], starFill = new int[0];
        long starsInsertions = -1;
        Delaunay3 starsOf;
        void build_stars()
        {
            if (starsOf == dt && starsInsertions == insertions)
                return;
            starsOf = dt;
            starsInsertions = insertions;
            if (parallel_trials(dt.MaxCellID)) {
                build_stars_parallel();
                return;
            }
            int nv = dt.VertexCount;
            if (starStart.Length < nv + 1) starStart = new int[Math.Max(nv + 1, 2 * starStart.Length)];
            else Array.Clear(starStart, 0, nv + 1);
            foreach (int c in dt.CellIndices())
                for (int j = 0; j < 4; ++j) starStart[dt.CellVertex(c, j) + 1]++;
            for (int v = 0; v < nv; ++v) starStart[v + 1] += starStart[v];
            if (starCells.Length < starStart[nv]) starCells = new int[Math.Max(starStart[nv], 2 * starCells.Length)];
            if (starFill.Length < nv) starFill = new int[Math.Max(nv, 2 * starFill.Length)];
            else Array.Clear(starFill, 0, nv);
            int[] fill = starFill;
            foreach (int c in dt.CellIndices())
                for (int j = 0; j < 4; ++j) {
                    int v = dt.CellVertex(c, j);
                    starCells[starStart[v] + fill[v]++] = c;
                }
        }

        // ---- the trial passes in parallel (Alpha Wrap 3.0 lever (B), second part): the same results bit for bit ----

        /// <summary> (tests) false: the trial passes (stars, pockets, the vertex checks of the manifold step) in one thread </summary>
        internal bool ParallelTrials = true;
        // cells per block of a parallel pass over the cells (a constant: the result does not depend on it)
        const int TrialBlock = 4096;
        /// <summary> (tests) the size (cells; 4 per queued vertex) from which a trial pass runs in parallel; the result does not depend on it </summary>
        internal int MinParallelTrialCells = 4 * TrialBlock;

        bool parallel_trials(int cells) { return ParallelTrials && team != null && cells >= MinParallelTrialCells; }

        // body(c0, c1) for the blocks [c0, c1) of [0, n), on the team
        void for_cell_blocks(int n, Action<int, int, int> body)
        {
            int blocks = (n + TrialBlock - 1) / TrialBlock;
            team.For(blocks, b => body(b, b * TrialBlock, Math.Min(n, (b + 1) * TrialBlock)));
        }

        // the stars as build_stars makes them, in two partitions: the cells are split into T blocks, and each block sorts its
        // cells into T buckets by the vertex ranges they touch (a cell once per range); then part r counts and fills the stars
        // of range r from the buckets (r, block 0..T-1), in increasing cell id as the serial fill. Every part reads 1/T of the
        // cells and its own buckets; no atomics, no shared writes
        readonly List<List<int>> starBuckets = new List<List<int>>();

        void build_stars_parallel()
        {
            int nv = dt.VertexCount, nc = dt.MaxCellID;
            if (starStart.Length < nv + 1) starStart = new int[Math.Max(nv + 1, 2 * starStart.Length)];
            else Array.Clear(starStart, 0, nv + 1);
            int[] start = starStart;
            int parts = team.Threads;
            int range = Math.Max(1, (nv + parts - 1) / parts);      // vertex range r: [r * range, (r + 1) * range)
            while (starBuckets.Count < parts * parts) starBuckets.Add(new List<int>());
            team.For(parts, k => {
                int c0 = (int)((long)nc * k / parts), c1 = (int)((long)nc * (k + 1) / parts);
                for (int r = 0; r < parts; ++r) starBuckets[k * parts + r].Clear();
                for (int c = c0; c < c1; ++c) {
                    if (!dt.IsCell(c)) continue;
                    int r0 = dt.CellVertex(c, 0) / range, r1 = dt.CellVertex(c, 1) / range,
                        r2 = dt.CellVertex(c, 2) / range, r3 = dt.CellVertex(c, 3) / range;
                    starBuckets[k * parts + r0].Add(c);
                    if (r1 != r0) starBuckets[k * parts + r1].Add(c);
                    if (r2 != r0 && r2 != r1) starBuckets[k * parts + r2].Add(c);
                    if (r3 != r0 && r3 != r1 && r3 != r2) starBuckets[k * parts + r3].Add(c);
                }
            });
            team.For(parts, r => {
                int v0 = r * range, v1 = v0 + range;
                for (int k = 0; k < parts; ++k)
                    foreach (int c in starBuckets[k * parts + r])
                        for (int j = 0; j < 4; ++j) {
                            int v = dt.CellVertex(c, j);
                            if (v >= v0 && v < v1) start[v + 1]++;
                        }
            });
            for (int v = 0; v < nv; ++v) start[v + 1] += start[v];
            if (starCells.Length < start[nv]) starCells = new int[Math.Max(start[nv], 2 * starCells.Length)];
            if (starFill.Length < nv) starFill = new int[Math.Max(nv, 2 * starFill.Length)];
            else Array.Clear(starFill, 0, nv);
            int[] fill = starFill, cells = starCells;
            team.For(parts, r => {
                int v0 = r * range, v1 = v0 + range;
                for (int k = 0; k < parts; ++k)
                    foreach (int c in starBuckets[k * parts + r])
                        for (int j = 0; j < 4; ++j) {
                            int v = dt.CellVertex(c, j);
                            if (v >= v0 && v < v1) cells[start[v] + fill[v]++] = c;
                        }
            });
        }

        /// <summary>
        /// Moves outside cells to the inside until every edge has at most two result facets and the result
        /// facets around every vertex form one disk: around a non-manifold edge or vertex, the outside cells are
        /// grouped into connected runs (through facets containing the edge / vertex); the run connected to the
        /// box boundary, otherwise the largest one, stays outside. If the inside cells around a vertex are not
        /// connected, outside cells move inside one at a time (cells joining inside components, small cells and
        /// cells without a box corner first). Only inside is added, so the input stays enclosed;
        /// every flip moves a cell inside for good, so this terminates. Vertices are checked from a work list (the
        /// vertices on the result, then those of flipped cells).
        /// </summary>
        // Success, Failed (no manifold result within the step limit) or Cancelled
        WrapStatus make_manifold(List<int> seedVertices = null)
        {
            build_stars();      // (the triangulation does not change here, only labels)
            long flips = 0, processed = 0;
            var queued = new bool[dt.VertexCount];
            var work = new Queue<int>();
            Action<int> enqueue_cell = (c) => {
                for (int j = 0; j < 4; ++j) {
                    int v = dt.CellVertex(c, j);
                    if (!queued[v]) { queued[v] = true; work.Enqueue(v); }
                }
            };
            // start with the vertices on the result (or the given ones: a local trial); a flip queues the vertices of the
            // flipped cell again
            if (seedVertices != null) {
                foreach (int v in seedVertices)
                    if (v >= 0 && v < queued.Length && !queued[v]) { queued[v] = true; work.Enqueue(v); }
            } else {
                foreach (int c in dt.CellIndices()) {
                    if (label[c] != Inside) continue;
                    for (int i = 0; i < 4; ++i)
                        if (label_of(dt.Neighbour(c, i)) == Outside) { enqueue_cell(c); break; }
                }
            }
            // (the edges v-x of the result facets around v and their facet counts, in the order first reached: the order the
            // dictionary of before enumerated them in; edgeSlot[x] is x's entry while edgeStamp[x] is the current check's)
            if (edgeSlot.Length < dt.VertexCount) {
                edgeSlot = new int[Math.Max(dt.VertexCount, 2 * edgeSlot.Length)];
                edgeStamp = new int[edgeSlot.Length];
                edgeStampValue = 0;
            }
            long limit = 100L * dt.VertexCount + 1000;
            // (in parallel, before the loop: the queued vertices whose check changes nothing; such a result stays valid while
            // no cell of the vertex's star is flipped, as the check reads only the labels of its star)
            bool pre = precheck_stars(work);
            while (true) {
                while (work.Count > 0) {
                    if (++processed > limit)
                        return WrapStatus.Failed;
                    if ((processed & 1023) == 0 && cancelled())
                        return WrapStatus.Cancelled;
                    int v = work.Dequeue();
                    queued[v] = false;
                    flippedCells.Clear();
                    if (pre && starTrivial[v] == starMark && starDirty[v] != starMark)
                        continue;
                    // edges v-x: result facets around them (all contain v, so they are facets of the star of v)
                    edgeX.Clear(); edgeN.Clear();
                    if (++edgeStampValue == int.MaxValue) { Array.Clear(edgeStamp, 0, edgeStamp.Length); edgeStampValue = 1; }
                    // (and the result facets' link edges x-y, for the disk test below; hull: a facet through v on the box)
                    bool hull = false;
                    linkA.Clear(); linkB.Clear();
                    for (int k = starStart[v]; k < starStart[v + 1]; ++k) {
                        int c = starCells[k];
                        for (int i = 0; i < 4; ++i) {
                            if (dt.CellVertex(c, i) == v) continue;
                            int nb = dt.Neighbour(c, i);
                            if (nb < 0) hull = true;
                            if (label[c] != Inside || label_of(nb) != Outside) continue;
                            int first = -1;
                            for (int j = 0; j < 4; ++j) {
                                int x = dt.CellVertex(c, j);
                                if (j == i || x == v) continue;
                                if (edgeStamp[x] != edgeStampValue) {
                                    edgeStamp[x] = edgeStampValue;
                                    edgeSlot[x] = edgeX.Count;
                                    edgeX.Add(x); edgeN.Add(0);
                                }
                                edgeN[edgeSlot[x]]++;
                                if (first < 0) first = edgeSlot[x];
                                else { linkA.Add(first); linkB.Add(edgeSlot[x]); }
                            }
                        }
                    }
                    for (int e = 0; e < edgeX.Count; ++e)
                        if (edgeN[e] > 2) fix_star(v, edgeX[e]);
                    // the vertex (once its edges are manifold; otherwise it is queued again by the flips), unless its result
                    // facets form one disk (link_is_one_cycle): then the star has one inside and one outside component and
                    // fix_star would change nothing. (The hull guard is for the 8 box corners, the only vertices on the box:
                    // their link is a disk, not a sphere; their stars carry no result facets in practice, see the PR #670 review)
                    if (flippedCells.Count == 0 && !(edgeX.Count == 0 || !hull && link_is_one_cycle()))
                        fix_star(v, -1);
                    flips += flippedCells.Count;
                    foreach (int c in flippedCells) {
                        enqueue_cell(c);
                        if (pre) mark_dirty(c);
                    }
                }
                flippedCells.Clear();
                remove_pockets(flippedCells);
                if (flippedCells.Count == 0)
                    break;
                foreach (int c in flippedCells) {
                    enqueue_cell(c);
                    if (pre) mark_dirty(c);
                }
            }
            Counts["manifold_flips"] = flips;
            Counts["manifold_star_work"] = manifoldWork;
            Counts["manifold_vertex_checks"] = processed;
            return WrapStatus.Success;
        }

        readonly List<int> flippedCells = new List<int>();

        // per vertex: its check changes nothing (starTrivial == starMark), a cell of its star was flipped since (starDirty == starMark)
        int[] starTrivial = new int[0], starDirty = new int[0];
        int starMark;
        sealed class StarScratch
        {
            public readonly List<int> X = new List<int>(), N = new List<int>(), A = new List<int>(), B = new List<int>(), P = new List<int>();
        }
        readonly List<StarScratch> starScratch = new List<StarScratch>();

        void mark_dirty(int c)
        {
            for (int j = 0; j < 4; ++j) starDirty[dt.CellVertex(c, j)] = starMark;
        }

        bool precheck_stars(Queue<int> work)
        {
            if (!parallel_trials(4 * work.Count))
                return false;
            int nv = dt.VertexCount;
            if (starTrivial.Length < nv) {
                starTrivial = new int[Math.Max(nv, 2 * starTrivial.Length)];
                starDirty = new int[starTrivial.Length];
                starMark = 0;
            }
            if (++starMark == int.MaxValue) { Array.Clear(starTrivial, 0, starTrivial.Length); Array.Clear(starDirty, 0, starDirty.Length); starMark = 1; }
            int[] vs = work.ToArray();
            int chunks = Math.Min(64, Math.Max(1, vs.Length / 256));
            while (starScratch.Count < chunks) starScratch.Add(new StarScratch());
            int mark = starMark;
            team.For(chunks, k => {
                StarScratch sc = starScratch[k];
                int i0 = (int)((long)vs.Length * k / chunks), i1 = (int)((long)vs.Length * (k + 1) / chunks);
                for (int q = i0; q < i1; ++q)
                    if (check_changes_nothing(vs[q], sc)) starTrivial[vs[q]] = mark;
            });
            return true;
        }

        // (read only) true if the manifold step's check of v changes nothing: no result facet around v, or (away from the box)
        // every edge v-x on two result facets and those facets forming one cycle around v, as in make_manifold
        bool check_changes_nothing(int v, StarScratch sc)
        {
            sc.X.Clear(); sc.N.Clear(); sc.A.Clear(); sc.B.Clear();
            bool hull = false;
            for (int k = starStart[v]; k < starStart[v + 1]; ++k) {
                int c = starCells[k];
                for (int i = 0; i < 4; ++i) {
                    if (dt.CellVertex(c, i) == v) continue;
                    int nb = dt.Neighbour(c, i);
                    if (nb < 0) hull = true;
                    if (label[c] != Inside || label_of(nb) != Outside) continue;
                    int first = -1;
                    for (int j = 0; j < 4; ++j) {
                        int x = dt.CellVertex(c, j);
                        if (j == i || x == v) continue;
                        int slot = sc.X.IndexOf(x);
                        if (slot < 0) { slot = sc.X.Count; sc.X.Add(x); sc.N.Add(0); }
                        sc.N[slot]++;
                        if (first < 0) first = slot;
                        else { sc.A.Add(first); sc.B.Add(slot); }
                    }
                }
            }
            int n = sc.X.Count;
            if (n == 0) return true;
            if (hull) return false;
            for (int e = 0; e < n; ++e)
                if (sc.N[e] != 2) return false;
            var parent = sc.P;
            parent.Clear();
            for (int e = 0; e < n; ++e) parent.Add(e);
            int parts = n;
            for (int k = 0; k < sc.A.Count; ++k) {
                int a = sc.A[k], b = sc.B[k];
                while (parent[a] != a) a = parent[a];
                while (parent[b] != b) b = parent[b];
                if (a != b) { parent[a] = b; parts--; }
            }
            return parts == 1;
        }
        // the link of a vertex v away from the box: a triangulated sphere, whose triangles are the cells of the star and whose
        // edges are their facets through v. The result facets through v are link edges between an inside and an outside
        // triangle. If every link vertex x has exactly two of them (edge v-x on two result facets) and they are connected,
        // they form one simple closed curve, which cuts the sphere into two connected regions (Jordan): one inside and one
        // outside component of the star, so the vertex is manifold
        readonly List<int> linkA = new List<int>(), linkB = new List<int>(), linkParent = new List<int>();
        bool link_is_one_cycle()
        {
            int n = edgeX.Count;
            for (int e = 0; e < n; ++e)
                if (edgeN[e] != 2) return false;
            linkParent.Clear();
            for (int e = 0; e < n; ++e) linkParent.Add(e);
            int parts = n;
            for (int k = 0; k < linkA.Count; ++k) {
                int a = link_root(linkA[k]), b = link_root(linkB[k]);
                if (a != b) { linkParent[a] = b; parts--; }
            }
            return parts == 1;
        }
        int link_root(int e)
        {
            while (linkParent[e] != e) { linkParent[e] = linkParent[linkParent[e]]; e = linkParent[e]; }
            return e;
        }
        int[] edgeSlot = new int[0], edgeStamp = new int[0];
        int edgeStampValue;
        readonly List<int> edgeX = new List<int>(), edgeN = new List<int>();

        static long edge_key(int a, int b)
        {
            return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
        }

        // star of vertex v (w < 0) or of edge v-w: cells containing it, connected through facets containing it
        readonly List<int> local = new List<int>();
        // the position of cell c in local while localStamp[c] is the current star's (localStampValue)
        int[] localPos = new int[0], localStamp = new int[0];
        int localStampValue;
        bool local_index(int c, out int k)
        {
            if (c < localStamp.Length && localStamp[c] == localStampValue) { k = localPos[c]; return true; }
            k = -1;
            return false;
        }
        readonly List<int> comp = new List<int>();
        readonly List<byte> compLabel = new List<byte>();
        readonly List<bool> compExterior = new List<bool>();
        // (the volume of a component only when the choice needs it: the sum of its cells' volumes in the order the search
        // reached them, compOrder[compBegin[id] ..], as it was summed during the search before; NaN until computed)
        readonly List<double> compVolume = new List<double>();
        readonly List<int> compOrder = new List<int>(), compBegin = new List<int>();
        double comp_volume(int id)
        {
            if (double.IsNaN(compVolume[id])) {
                double sum = 0;
                int end = id + 1 < compBegin.Count ? compBegin[id + 1] : compOrder.Count;
                for (int j = compBegin[id]; j < end; ++j) sum += dt.CellVolume(local[compOrder[j]]);
                compVolume[id] = sum;
            }
            return compVolume[id];
        }
        readonly List<bool> compCorner = new List<bool>();
        readonly Stack<int> compStack = new Stack<int>();

        int fix_star(int v, int w)
        {
            local.Clear();
            if (localStamp.Length < dt.MaxCellID) {
                localStamp = new int[Math.Max(dt.MaxCellID, 2 * localStamp.Length)];
                localPos = new int[localStamp.Length];
                localStampValue = 0;
            }
            if (++localStampValue == int.MaxValue) { Array.Clear(localStamp, 0, localStamp.Length); localStampValue = 1; }
            for (int k = starStart[v]; k < starStart[v + 1]; ++k) {
                int c = starCells[k];
                if (w >= 0 && dt.VertexIndexIn(c, w) < 0) continue;
                localStamp[c] = localStampValue;
                localPos[c] = local.Count;
                local.Add(c);
            }
            int n = local.Count;
            if (n == 0) return 0;
            int flipped = 0;
            for (int iter = 0; iter <= n; ++iter) {
                star_components(v, w);
                // the box boundary is outside: outside components touching it are one component (with it), and
                // an inside component touching it has the box boundary as outside neighbour
                int nIn = 0, nOut = 0;
                bool exterior = false;
                for (int k = 0; k < compLabel.Count; ++k) {
                    if (compExterior[k]) exterior = true;
                    if (compLabel[k] == Inside) nIn++;
                    else if (!compExterior[k]) nOut++;
                }
                if (exterior) nOut++;
                if (nIn == 0 || nOut == 0 || (nIn == 1 && nOut == 1))
                    return flipped;       // not on the result, or manifold
                if (nOut > 1) {
                    // keep the outside connected to the box boundary, otherwise the outside component with a box corner
                    // (moving it inside would put the corner on the result), otherwise the largest one
                    int keep = -1;
                    for (int k = 0; k < compLabel.Count; ++k) {
                        if (compLabel[k] != Outside || exterior) continue;
                        if (keep < 0 || compCorner[k] && !compCorner[keep] || compCorner[k] == compCorner[keep] && comp_volume(k) > comp_volume(keep)) keep = k;
                    }
                    for (int k = 0; k < n; ++k) {
                        int ck = comp[k];
                        if (compLabel[ck] != Outside) continue;
                        bool stays = exterior ? compExterior[ck] : ck == keep;
                        if (!stays) { label[local[k]] = Inside; flippedCells.Add(local[k]); flipped++; }
                    }
                    continue;
                }
                // several inside components, one outside: move one outside cell inside, preferring one that
                // joins inside components, then small cells and cells without a box corner (which would put
                // the corner on the result)
                int outsideComps = 0;
                bool allExterior = true;
                for (int k = 0; k < compLabel.Count; ++k)
                    if (compLabel[k] == Outside) { outsideComps++; if (!compExterior[k]) allExterior = false; }
                manifoldWork += n;
                if (nIn > 1 && !ReferenceFixStar && (outsideComps == 1 || allExterior)) {
                    // the same moves, one cell at a time, without recomputing the components of the star for each (issue #1607)
                    int r = join_inside_components(v, w, nIn, allExterior, ref flipped);
                    if (r >= 0) return flipped;
                    continue;       // the outside may have split: the general step again, on the labels as they are
                }
                int best = -1;
                bool bestCorner = false, bestJoins = false;
                double bestVolume = 0;
                for (int k = 0; k < n; ++k) {
                    int c = local[k];
                    if (label[c] != Outside) continue;
                    int firstIn = -1, joins = 0, touches = 0;
                    for (int i = 0; i < 4; ++i) {
                        int cvx = dt.CellVertex(c, i);
                        if (cvx == v || cvx == w) continue;
                        int m = dt.Neighbour(c, i);
                        if (m < 0 || label[m] != Inside || !local_index(m, out int mk)) continue;
                        touches = 1;
                        if (firstIn < 0) firstIn = comp[mk];
                        else if (comp[mk] != firstIn) joins = 1;
                    }
                    if (touches == 0) continue;
                    bool corner = false;
                    for (int i = 0; i < 4; ++i) if (dt.CellVertex(c, i) < 8) corner = true;
                    double volume = dt.CellVolume(c);
                    if (best < 0 || preferred_flip(corner, joins == 1, volume, bestCorner, bestJoins, bestVolume)) {
                        best = k; bestCorner = corner; bestJoins = joins == 1; bestVolume = volume;
                    }
                }
                if (best < 0)
                    return flipped;
                label[local[best]] = Inside;
                flippedCells.Add(local[best]);
                flipped++;
            }
            return flipped;
        }

        // scratch of join_inside_components
        readonly List<int> ufParent = new List<int>();
        readonly List<JoinCandidate> joinHeap = new List<JoinCandidate>();
        int[] joinVersion = new int[0], visStamp = new int[0], visOwner = new int[0];
        int visStampValue;
        readonly List<int> bfsQueue = new List<int>();

        internal struct JoinCandidate
        {
            public bool Corner, Joins;
            public double Volume;
            public int K, Version;
        }

        // a before b in the order of preferred_flip, the local index breaking ties (the first cell wins, as in a scan in local order)
        internal static bool before(in JoinCandidate a, in JoinCandidate b)
        {
            if (a.Corner != b.Corner) return !a.Corner;
            if (a.Joins != b.Joins) return a.Joins;
            if (a.Volume != b.Volume) return a.Volume < b.Volume;
            return a.K < b.K;
        }

        void heap_push(JoinCandidate c)
        {
            var h = joinHeap;
            h.Add(c);
            int i = h.Count - 1;
            while (i > 0) {
                int parent = (i - 1) / 2;
                if (!before(h[i], h[parent])) break;
                (h[i], h[parent]) = (h[parent], h[i]);
                i = parent;
            }
        }

        JoinCandidate heap_pop()
        {
            var h = joinHeap;
            JoinCandidate top = h[0];
            int last = h.Count - 1;
            h[0] = h[last];
            h.RemoveAt(last);
            int i = 0;
            while (true) {
                int l = 2 * i + 1, r = l + 1, m = i;
                if (l < h.Count && before(h[l], h[m])) m = l;
                if (r < h.Count && before(h[r], h[m])) m = r;
                if (m == i) break;
                (h[i], h[m]) = (h[m], h[i]);
                i = m;
            }
            return top;
        }

        int uf_find(int a)
        {
            while (ufParent[a] != a) { ufParent[a] = ufParent[ufParent[a]]; a = ufParent[a]; }
            return a;
        }

        // the key of the outside cell local[k] as a candidate to move inside (the loop of fix_star scanned all cells for it); false if it has
        // no inside neighbour in the star. The inside components are the union-find sets of comp[]
        bool join_candidate(int k, int v, int w, out JoinCandidate cand)
        {
            int c = local[k];
            int firstIn = -1, joins = 0, touches = 0;
            for (int i = 0; i < 4; ++i) {
                int cvx = dt.CellVertex(c, i);
                if (cvx == v || cvx == w) continue;
                int m = dt.Neighbour(c, i);
                if (m < 0 || label[m] != Inside || !local_index(m, out int mk)) continue;
                touches = 1;
                int root = uf_find(comp[mk]);
                if (firstIn < 0) firstIn = root;
                else if (root != firstIn) joins = 1;
            }
            cand = new JoinCandidate { K = k };
            if (touches == 0) return false;
            cand.Corner = has_corner(c);
            cand.Joins = joins == 1;
            cand.Volume = dt.CellVolume(c);
            return true;
        }

        /// <summary>
        /// The branch of fix_star for several inside components and one outside component, in one pass: moves the outside cell that
        /// preferred_flip picks inside, again and again, until the inside is one component. The same moves in the same order as
        /// recomputing star_components and scanning every cell after each move (which made the step quadratic in the size of the star,
        /// issue #1607), by a union-find over the inside components and a heap of the candidates. Keys only get worse by a merge of
        /// inside components (joins goes from true to false), so a popped entry is checked against its current key and pushed again
        /// if it changed; the keys of the neighbours of a moved cell are renewed. After every move the outside must still be one
        /// component (a search from the moved cell's outside neighbours), otherwise it returns -1 and fix_star continues with the
        /// general step on the labels. Returns 0 when done (the step of fix_star returns).
        /// </summary>
        int join_inside_components(int v, int w, int nIn, bool allExterior, ref int flipped)
        {
            int n = local.Count;
            manifoldWork += n;
            ufParent.Clear();
            for (int k = 0; k < compLabel.Count; ++k) ufParent.Add(k);
            if (joinVersion.Length < n) { joinVersion = new int[Math.Max(n, 2 * joinVersion.Length)]; visStamp = new int[joinVersion.Length]; visOwner = new int[joinVersion.Length]; visStampValue = 0; }
            Array.Clear(joinVersion, 0, n);
            joinHeap.Clear();
            int outsideCount = 0;
            for (int k = 0; k < n; ++k) {
                if (label[local[k]] != Outside) continue;
                outsideCount++;
                if (join_candidate(k, v, w, out JoinCandidate cand)) heap_push(cand);
            }
            var nbrs = new int[3];
            if (allExterior) build_outside_tree(v, w);
            while (true) {
                int best = -1;
                while (joinHeap.Count > 0) {
                    JoinCandidate top = heap_pop();
                    if (top.Version != joinVersion[top.K] || label[local[top.K]] != Outside) continue;
                    if (!join_candidate(top.K, v, w, out JoinCandidate now)) continue;
                    if (now.Corner != top.Corner || now.Joins != top.Joins) { now.Version = top.Version; heap_push(now); continue; }
                    best = top.K;
                    break;
                }
                if (best < 0)
                    return 0;
                int nn = join_flip(best, v, w, ref nIn, nbrs, ref flipped);
                outsideCount--;
                joinVersion[best]++;
                if (outsideCount == 0)
                    return 0;
                if (allExterior) {
                    // the outside components all touch the box boundary and count as one; a piece cut off from it by the move would be
                    // a component of its own, and fix_star would move all of it inside (the other outside components stay). The pieces in
                    // the order of the local cells, as that step moves them
                    deadCells.Clear();
                    outside_pieces_cut_off(best, v, w, deadCells);
                    if (deadCells.Count > 0) {
                        if (deadCells.Count == outsideCount)
                            return -1;      // no outside component left that touches the boundary: the general step
                        deadCells.Sort();
                        var none = new int[3];
                        foreach (int dk in deadCells) {
                            join_flip(dk, v, w, ref nIn, none, ref flipped);
                            joinVersion[dk]++;
                            outsideCount--;
                        }
                    }
                } else if (!outside_stays_connected(v, w, nbrs, nn))
                    return -1;
                if (nIn == 1)
                    return 0;
                // the keys of the outside neighbours changed (a new inside neighbour)
                for (int j = 0; j < nn; ++j) {
                    int k = nbrs[j];
                    if (label[local[k]] != Outside) continue;
                    joinVersion[k]++;
                    if (join_candidate(k, v, w, out JoinCandidate cand)) { cand.Version = joinVersion[k]; heap_push(cand); }
                }
            }
        }

        readonly List<int> deadCells = new List<int>();

        // moves the outside cell local[k] inside: its inside neighbours' components and it become one component (nIn is updated), its
        // outside neighbours (local indices) are returned in nbrs, their number as the result
        int join_flip(int k, int v, int w, ref int nIn, int[] nbrs, ref int flipped)
        {
            int c = local[k];
            label[c] = Inside;
            flippedCells.Add(c);
            flipped++;
            int distinct = 0, rootIn = -1, nn = 0;
            for (int i = 0; i < 4; ++i) {
                int cvx = dt.CellVertex(c, i);
                if (cvx == v || cvx == w) continue;
                int m = dt.Neighbour(c, i);
                if (m < 0 || !local_index(m, out int mk)) continue;
                if (label[m] == Inside) {
                    int root = uf_find(comp[mk]);
                    if (rootIn < 0) { rootIn = root; distinct = 1; }
                    else if (root != rootIn) { ufParent[root] = rootIn; distinct++; }
                } else if (nn < nbrs.Length) {
                    nbrs[nn++] = mk;
                }
            }
            if (rootIn < 0) { rootIn = ufParent.Count; ufParent.Add(rootIn); }
            comp[k] = rootIn;
            nIn = nIn + 1 - distinct;
            return nn;
        }

        // a spanning forest of the outside cells of the star, rooted at the cells with a facet on the box boundary (treeParent[k] is -1 for such a
        // root, else the local index of the neighbour towards a root): while it exists, every outside cell is in a component that touches the boundary
        int[] treeParent = new int[0], treeMark = new int[0];
        int treeMarkValue;

        void build_outside_tree(int v, int w)
        {
            int n = local.Count;
            if (treeParent.Length < n) { treeParent = new int[Math.Max(n, 2 * treeParent.Length)]; treeMark = new int[treeParent.Length]; treeMarkValue = 0; }
            if (++treeMarkValue >= int.MaxValue - 2) { Array.Clear(treeMark, 0, treeMark.Length); treeMarkValue = 1; }
            var q = bfsQueue;
            q.Clear();
            for (int k = 0; k < n; ++k) {
                int c = local[k];
                if (label[c] != Outside) continue;
                for (int i = 0; i < 4; ++i) {
                    int cvx = dt.CellVertex(c, i);
                    if (cvx == v || cvx == w) continue;
                    if (dt.Neighbour(c, i) < 0) { treeParent[k] = -1; treeMark[k] = treeMarkValue; q.Add(k); break; }
                }
            }
            for (int h = 0; h < q.Count; ++h) {
                int u = q[h], c = local[u];
                for (int i = 0; i < 4; ++i) {
                    int cvx = dt.CellVertex(c, i);
                    if (cvx == v || cvx == w) continue;
                    int m = dt.Neighbour(c, i);
                    if (m < 0 || label[m] != Outside || !local_index(m, out int mk) || treeMark[mk] == treeMarkValue) continue;
                    treeMark[mk] = treeMarkValue; treeParent[mk] = u;
                    q.Add(mk);
                }
            }
            manifoldWork += q.Count;
        }

        /// <summary>
        /// Test hook: fix_star moves the cells of the one-outside-component case one at a time with a full recomputation of the star's
        /// components each (the step before issue #1607) instead of join_inside_components; the result is the same
        /// </summary>
        internal bool ReferenceFixStar;
        // the cells visited by fix_star: the components of its stars, and in join_inside_components its set up, the forest's construction, the
        // re-attachment after a move and the searches that decide whether the outside stays connected: Counts["manifold_star_work"].
        // There is no bound that is linear in the moves for every input: a move cuts a subtree of the forest (or, with one non-exterior
        // outside component, searches until the pieces meet or run out), and a fallback to the general step recomputes the star. Measured:
        // 4.7, 7.5 and 9.5 cells per move on the point-limit sphere at 20000, 40000 and 80000 points (3.2 at 5000, 20 at 160000 with few moves), 20 to 85 on small stars of random soups, 4 to 13
        // times less than the old step's visits on those
        long manifoldWork;

        readonly List<int> detached = new List<int>(), reattach = new List<int>();

        // the outside cell local[xk] was moved inside: the cells whose way to the boundary led through it (its subtree of the forest) look
        // for another one, from the cells next to the rest of the forest outward; those without one are the pieces that the move cut
        // off from the boundary (all the cells of such a component were in the subtree), added to dead (local indices)
        void outside_pieces_cut_off(int xk, int v, int w, List<int> dead)
        {
            var det = detached;
            det.Clear();
            int cx = local[xk];
            for (int i = 0; i < 4; ++i) {
                int cvx = dt.CellVertex(cx, i);
                if (cvx == v || cvx == w) continue;
                int m = dt.Neighbour(cx, i);
                if (m < 0 || label[m] != Outside || !local_index(m, out int mk)) continue;
                if (treeParent[mk] == xk) det.Add(mk);
            }
            if (det.Count == 0) return;
            manifoldWork += det.Count;
            for (int h = 0; h < det.Count; ++h) {
                int u = det[h], c = local[u];
                for (int i = 0; i < 4; ++i) {
                    int cvx = dt.CellVertex(c, i);
                    if (cvx == v || cvx == w) continue;
                    int m = dt.Neighbour(c, i);
                    if (m < 0 || label[m] != Outside || !local_index(m, out int mk)) continue;
                    if (treeParent[mk] == u) det.Add(mk);
                }
            }
            // (mark the detached cells with treeMarkValue + 1, those attached again with + 2)
            int detMark = treeMarkValue + 1, attMark = treeMarkValue + 2;
            foreach (int u in det) treeMark[u] = detMark;
            var q = reattach;
            q.Clear();
            foreach (int u in det) {
                int c = local[u];
                for (int i = 0; i < 4; ++i) {
                    int cvx = dt.CellVertex(c, i);
                    if (cvx == v || cvx == w) continue;
                    int m = dt.Neighbour(c, i);
                    if (m < 0 || label[m] != Outside || !local_index(m, out int mk)) continue;
                    if (treeMark[mk] == detMark || treeMark[mk] == attMark) continue;
                    treeParent[u] = mk; treeMark[u] = attMark; q.Add(u);
                    break;
                }
            }
            for (int h = 0; h < q.Count; ++h) {
                int u = q[h], c = local[u];
                for (int i = 0; i < 4; ++i) {
                    int cvx = dt.CellVertex(c, i);
                    if (cvx == v || cvx == w) continue;
                    int m = dt.Neighbour(c, i);
                    if (m < 0 || label[m] != Outside || !local_index(m, out int mk)) continue;
                    if (treeMark[mk] != detMark) continue;
                    treeParent[mk] = u; treeMark[mk] = attMark; q.Add(mk);
                }
            }
            manifoldWork += q.Count;
            foreach (int u in det)
                if (treeMark[u] == detMark) dead.Add(u);
            // (back to the value of the forest's cells: the marks above are values above it)
            foreach (int u in det) treeMark[u] = treeMarkValue;
        }

        // after the move of a cell: are its outside neighbours nbrs[0..nn) in one component of the outside cells of the star (which was
        // one component with the cell)? Searches from each of them in turn (one cell per search and round); if the search of a group of
        // them is exhausted while another group is not reached, it is no longer one component
        bool outside_stays_connected(int v, int w, int[] nbrs, int nn)
        {
            if (nn == 1) return true;
            if (nn == 0) return false;
            if (++visStampValue == int.MaxValue) { Array.Clear(visStamp, 0, visStamp.Length); visStampValue = 1; }
            var queues = new List<int>[nn];
            var heads = new int[nn];
            var group = new int[nn];
            for (int j = 0; j < nn; ++j) {
                queues[j] = new List<int> { nbrs[j] };
                group[j] = j;
                visStamp[nbrs[j]] = visStampValue; visOwner[nbrs[j]] = j;
            }
            Func<int, int> find = null;
            find = (a) => group[a] == a ? a : (group[a] = find(group[a]));
            int groups = nn;
            while (groups > 1) {
                bool progressed = false;
                for (int j = 0; j < nn && groups > 1; ++j) {
                    if (heads[j] >= queues[j].Count) continue;
                    progressed = true;
                    int kk = queues[j][heads[j]++];
                    int c = local[kk];
                    for (int i = 0; i < 4; ++i) {
                        int cvx = dt.CellVertex(c, i);
                        if (cvx == v || cvx == w) continue;
                        int m = dt.Neighbour(c, i);
                        if (m < 0 || label[m] != Outside || !local_index(m, out int mk)) continue;
                        if (visStamp[mk] == visStampValue) {
                            int a = find(visOwner[mk]), b = find(j);
                            if (a != b) { group[a] = b; groups--; }
                        } else {
                            visStamp[mk] = visStampValue; visOwner[mk] = j;
                            queues[j].Add(mk);
                        }
                    }
                }
                if (groups == 1) break;
                if (!progressed) { for (int j = 0; j < nn; ++j) manifoldWork += queues[j].Count; return false; }
                // a group with all its searches exhausted while another exists: split
                for (int g = 0; g < nn; ++g) {
                    if (find(g) != g) continue;
                    bool alive = false;
                    for (int j = 0; j < nn && !alive; ++j)
                        if (find(j) == g && heads[j] < queues[j].Count) alive = true;
                    if (!alive) { for (int j = 0; j < nn; ++j) manifoldWork += queues[j].Count; return false; }
                }
            }
            for (int j = 0; j < nn; ++j) manifoldWork += queues[j].Count;
            return true;
        }

        /// <summary>
        /// The order of the manifold step's candidates for a move inside (a before b): no box corner first, then one that
        /// joins inside components, then the smaller volume. Compared as a key, not as a sum with volume / (1 + volume),
        /// which rounded to 1 for volumes above about 2^53 (large coordinates) and then tied, and depended on the unit
        /// </summary>
        internal static bool preferred_flip(bool cornerA, bool joinsA, double volumeA, bool cornerB, bool joinsB, double volumeB)
        {
            if (cornerA != cornerB) return !cornerA;
            if (joinsA != joinsB) return joinsA;
            return volumeA < volumeB;
        }

        // connected components of equal labels in the star (local), and whether they touch the box boundary
        void star_components(int v, int w)
        {
            int n = local.Count;
            comp.Clear();
            for (int k = 0; k < n; ++k) comp.Add(-1);
            compLabel.Clear(); compExterior.Clear(); compVolume.Clear(); compCorner.Clear();
            compOrder.Clear(); compBegin.Clear();
            var stack = compStack;
            for (int k = 0; k < n; ++k) {
                if (comp[k] >= 0) continue;
                int id = compLabel.Count;
                byte lab = label[local[k]];
                compLabel.Add(lab); compExterior.Add(false); compVolume.Add(double.NaN); compCorner.Add(false);
                compBegin.Add(compOrder.Count);
                comp[k] = id;
                stack.Push(k);
                while (stack.Count > 0) {
                    int kk = stack.Pop();
                    int c = local[kk];
                    compOrder.Add(kk);
                    if (has_corner(c)) compCorner[id] = true;
                    for (int i = 0; i < 4; ++i) {
                        int cvx = dt.CellVertex(c, i);
                        if (cvx == v || cvx == w) continue;     // facet i does not contain the vertex / edge
                        int m = dt.Neighbour(c, i);
                        if (m < 0) { compExterior[id] = true; continue; }
                        if (local_index(m, out int mk) && comp[mk] < 0 && label[m] == lab) {
                            comp[mk] = id;
                            stack.Push(mk);
                        }
                    }
                }
            }
        }

        // does cell c have a box corner (vertices 0 to 7) as a vertex?
        bool has_corner(int c)
        {
            for (int i = 0; i < 4; ++i)
                if (dt.CellVertex(c, i) < 8) return true;
            return false;
        }
        int boxCornersInResult;

        DMesh3 extract()
        {
            DMesh3 mesh = new DMesh3();
            boxCornersInResult = 0;
            var map = new Dictionary<int, int>();
            int failed = 0;
            foreach (int c in dt.CellIndices()) {
                if (label[c] != Inside) continue;
                for (int i = 0; i < 4; ++i) {
                    if (label_of(dt.Neighbour(c, i)) != Outside) continue;
                    Index3i f = dt.FacetVertices(c, i);
                    Index3i t = Index3i.Zero;
                    for (int j = 0; j < 3; ++j) {
                        if (!map.TryGetValue(f[j], out int vid)) {
                            vid = mesh.AppendVertex(dt.GetVertex(f[j]));
                            map[f[j]] = vid;
                            if (f[j] < 8) boxCornersInResult++;
                        }
                        t[j] = vid;
                    }
                    if (mesh.AppendTriangle(t) < 0) failed++;
                }
            }
            if (failed > 0 && MakeManifold) {
                Error = failed + " result triangles could not be added (non-manifold)";
                return null;
            }
            return mesh;
        }


        /// <summary>
        /// The inside cells of the last successful Compute() as a tetrahedral mesh (docs/design/TET_MESHING.md, stage 0).
        /// The wrap surface is a union of facets of the triangulation, so the inside cells are a valid tetrahedral mesh of the
        /// wrapped volume whose boundary is exactly Result (same vertex positions, no rounding; with SnapToInput the boundary is the wrap
        /// before the snap, not the snapped Result). Delaunay, positive
        /// volumes exactly, but without any quality bound in the interior. Null if there is no successful Result.
        /// </summary>
        public TetMesh3 ExtractTetMesh()
        {
            if (Result == null || Status != WrapStatus.Success || dt == null)
                return null;
            var tm = new TetMesh3();
            var map = new Dictionary<int, int>();
            Func<int, int> vid = (v) => {
                if (!map.TryGetValue(v, out int id)) { id = tm.Vertices.Count; tm.Vertices.Add(dt.GetVertex(v)); map[v] = id; }
                return id;
            };
            foreach (int c in dt.CellIndices()) {
                if (label[c] != Inside) continue;
                Index4i cv = dt.GetCell(c);
                tm.Tets.Add(new Index4i(vid(cv.a), vid(cv.b), vid(cv.c), vid(cv.d)));
                for (int i = 0; i < 4; ++i) {
                    if (label_of(dt.Neighbour(c, i)) != Outside) continue;
                    Index3i f = dt.FacetVertices(c, i);
                    tm.BoundaryTriangles.Add(new Index3i(vid(f.a), vid(f.b), vid(f.c)));
                }
            }
            return tm;
        }

        /// <summary> max-heap of gates (facet i of inside cell c, with the cell's stamp), by facet radius </summary>
        class GateQueue
        {
            double[] key = new double[256];
            int[] cell = new int[256], facet = new int[256], stamp = new int[256];
            int count = 0;
            public int Count { get { return count; } }
            public void Clear() { count = 0; }

            public void Push(double k, int c, int f, int s)
            {
                if (count == key.Length) {
                    int n = 2 * count;
                    Array.Resize(ref key, n); Array.Resize(ref cell, n); Array.Resize(ref facet, n); Array.Resize(ref stamp, n);
                }
                int i = count++;
                while (i > 0) {
                    int p = (i - 1) / 2;
                    if (key[p] >= k) break;
                    move(p, i);
                    i = p;
                }
                key[i] = k; cell[i] = c; facet[i] = f; stamp[i] = s;
            }

            public void Pop(out double k0, out int c, out int f, out int s)
            {
                k0 = key[0]; c = cell[0]; f = facet[0]; s = stamp[0];
                count--;
                if (count == 0) return;
                double k = key[count];
                int lc = cell[count], lf = facet[count], ls = stamp[count];
                int i = 0;
                while (true) {
                    int l = 2 * i + 1;
                    if (l >= count) break;
                    int r = l + 1;
                    int m = (r < count && key[r] > key[l]) ? r : l;
                    if (key[m] <= k) break;
                    move(m, i);
                    i = m;
                }
                key[i] = k; cell[i] = lc; facet[i] = lf; stamp[i] = ls;
            }

            void move(int from, int to)
            {
                key[to] = key[from]; cell[to] = cell[from]; facet[to] = facet[from]; stamp[to] = stamp[from];
            }
        }
    }
}
