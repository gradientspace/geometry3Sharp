// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using g3;

namespace gs
{
    /// <summary>
    /// Tetrahedral mesh of any input (docs/design/TET_MESHING.md section 14, stage 1): the alpha wrap (MeshAlphaWrap), whose inside
    /// cells are already a valid tet mesh of the wrap surface, refined inside by Delaunay refinement (Shewchuk, "Tetrahedral mesh
    /// generation by Delaunay refinement", SoCG 1998; Cheng, Dey, Shewchuk, "Delaunay Mesh Generation", 2012): a bad inside tet
    /// (radius-edge ratio above MaxRadiusEdgeRatio, or circumradius above MaxCircumradius) gets its circumcentre.
    ///
    /// The surface is fixed during the refinement: a point is kept only if every cell its insertion removes is inside, otherwise the
    /// insertion is undone (Delaunay3.UndoLastInsert) and counted (refused_surface). Then no surface facet lies inside the cavity, so
    /// every surface facet stays a facet, and the new cells are inside; the test is on exact labels. With PeelBoundarySlivers = false
    /// the boundary is therefore the wrap surface exactly (same vertices, same triangles). With peeling (the default) it is the wrap
    /// surface after 2-2 flips of peeled boundary slivers: the same vertices (all the wrap's), still closed, 2-manifold and
    /// intersection-free, touching no input triangle (exact), moved inwards by at most the heights of the peeled slivers.
    /// Stage 2 (Improve, the default; TetMeshImprover) then flips and smooths; with BoundarySlideFactor > 0 it also moves boundary
    /// vertices, each by at most BoundarySlideFactor offsets from its wrap position (cumulative), every move checked exactly: all
    /// tets stay positive, the boundary stays free of self-intersections and the input strictly inside it (TET_MESHING.md 15).
    /// Every tet is exactly positively oriented (Delaunay3). The price: a bad tet whose circumcentre lies beyond the surface, or
    /// whose cavity would reach it, stays (counted in unrefined_bad_tets); the surface's own quality bounds those tets.
    ///
    /// Termination: no point is inserted closer than MinFeatureFactor * min(Offset, Alpha - Offset) to a vertex (the floor, in units
    /// of the wrap's own vertex separation), so the vertices are a packing of a bounded region and the number of insertions is
    /// finite whatever the input's angles; tets whose point the floor refuses are counted (refused_floor, unrefined_bad_tets).
    ///
    /// The refinement has a work bound (MaxTrialInsertionsPerWrapVertex): below a radius-edge bound of 2 termination is not proven, and near 1 it does
    /// not end in practice; the run then stops with status PointLimitReached and Targets says what was reached (TET_MESHING.md 17.10).
    ///
    /// Enclosed cavities (#2081): the wrap sees the outer surface only, so a hollow solid (a closed inward shell inside an outward one) would be
    /// filled; such an input is refused with TetStatus.CavityInput (Error names the components) unless FillEnclosedCavities is true. Meshing the
    /// cavity as a hole is a roadmap item (docs/roadmap/alpha-wrap-and-repair.md).
    ///
    /// Deterministic (bit-identical across MaxThreads); relative parameters only, so scaling the input by 2^k gives the scaled result bit for bit.
    /// </summary>
    public class MeshTetrahedralization
    {
        public DMesh3 Mesh;
        /// <summary> the wrap's parameters (MeshAlphaWrap.RelativeAlpha / RelativeOffset: the bounding box diagonal over alpha / offset).
        /// The default alpha is diagonal / 40, finer than the wrap's own default of / 20 (docs/design/TET_MESHING.md section 17.8, 500-mesh
        /// Thingi10K sample: every tet >= 10 degrees on 494 instead of 461 meshes, the input-to-boundary distance 0.77x, 1.3x the time, 1.7x the
        /// tets). Larger values follow the input more closely at more tets (17.2). </summary>
        public double RelativeAlpha = 40, RelativeOffset = 600;
        /// <summary>
        /// Surface fidelity target, absolute, in the input's units (docs/design/TET_MESHING.md section 17.13); 0, a negative value, NaN or infinity = off
        /// (the default: the uniform alpha, the output as before bit for bit). With a value above 0 the wrap is refined only where the input is farther
        /// than this from the wrap's boundary: the wrap at RelativeAlpha measures the distance of area-weighted input samples to its boundary
        /// (concave detail and thin gaps are bridged there, and that is where the distance is, 17.2), and the next wrap uses a local alpha
        /// (MeshAlphaWrap.AlphaField) of alpha * MaxSurfaceDeviation / distance, between alpha / 4 and alpha, graded with a slope of 0.25. One
        /// pass costs one more wrap, and the tets stay below those of a uniform alpha with the same deviation (on 39 Thingi10K meshes about 0.6x
        /// the tets of the uniform alpha / 80 for its maximum distance, 17.13). The distance cannot go below about 2 offsets (the offset surface
        /// is the least distance of the wrap): the tolerance is raised to that, and the alpha floor of alpha / 4 bounds what is reachable;
        /// Counts["local_alpha_fine_samples"] says how many samples got a finer alpha. The wrap's surface angle refinement (SurfaceMinAngleDegrees) is not used
        /// with it (the short edges it adds where alpha changes cost the dihedral floor, 17.13). Only for an input with triangles; without,
        /// the option does nothing. Combines with every other option; the local alpha is for the wrap's boundary, the tets inside follow it.
        /// </summary>
        public double MaxSurfaceDeviation = 0;
        /// <summary>
        /// the passes of the local alpha (MaxSurfaceDeviation), 1 to 3 (other values count as 1): every pass measures the distance of the wrap before it and refines
        /// its alpha where it is still above the tolerance, at one more wrap. Two passes reach about 0.87x the maximum distance of one at 1.1x the tets (17.13)
        /// </summary>
        public int LocalAlphaPasses = 1;
        /// <summary>
        /// Sharp creases in the boundary (docs/design/TET_MESHING.md 17.14, P4(b), S1-F); 0, a negative value, NaN or infinity = off (the default: the
        /// boundary is the alpha wrap's rounded surface, S1-R, the output as before bit for bit). With a value above 0 (30 is suggested) the wrap's
        /// surface gets the sharp-feature pass (vertices onto the offset surface's planes and creases, edges split and flipped along input edges whose
        /// faces turn by more than this many degrees), is made Delaunay conforming (surface edge flips, then Steiner points on missing edges and
        /// triangles) and is meshed as the boundary. Concave creases, which the wrap bridges at the scale of alpha, come out 3 to 6 times closer on CAD-like solids (much less on scanned meshes); convex
        /// creases are within one offset either way. If the recovery does not finish (budget, floor, acute creases) the rounded wrap is meshed instead and
        /// Counts["crease_recovery_failed"] = 1 (Status is not changed). Counts: crease_recovered, crease_flips, crease_steiner, crease_missing_triangles /
        /// _edges (before the recovery). An input without creases above the angle gives the S1-R output. Targets says whether a crease below about 20 degrees
        /// kept every tet above the minimum dihedral angle (it cannot: tets at a crease are bounded by its angle).
        /// </summary>
        public double CreaseAngleDegrees = 0;
        /// <summary> (tests) the Steiner points the crease recovery may insert; negative = the default budget </summary>
        internal int CreaseSteinerLimit = -1;
        /// <summary>
        /// radius-edge bound rho (> 2 for the termination argument without the floor). Not checked (#1786): NaN, 0 or a negative value
        /// marks every tet bad, so the refinement runs until the work bound (PointLimitReached; with a size bound until MaxSteinerPoints)
        /// </summary>
        public double MaxRadiusEdgeRatio = 2;
        /// <summary> size bound: tets whose circumradius is larger than this are refined; 0, a negative value, NaN or +infinity = none (the mesh is graded by the surface) </summary>
        public double MaxCircumradius = 0;
        /// <summary>
        /// size control, interior only (docs/design/TET_MESHING.md 17.12): a uniform target edge length h (absolute, in the input's units);
        /// 0, a negative value, NaN or infinity = off. A tet is refined while its circumradius exceeds 0.75 h (h at the
        /// tet's centroid), so the mean edge is about h and the mesh has about volume / (0.12 h^3) tets. Combines with SizeFunction and GradingFactor (the smallest size at a point wins).
        /// The boundary keeps the wrap's spacing (RelativeAlpha): tets at the fixed surface are not refined below its triangles
        /// (counted in unrefined_bad_tets), and a size below MinSizeFactor * alpha is clamped.
        /// </summary>
        public double TargetEdgeLength = 0;
        /// <summary>
        /// size control: the wanted edge length at a point (absolute), evaluated at the centroid of each tet, serially, so it need not be thread-safe;
        /// null = off. A result that is NaN, not positive or infinite is invalid and means "no size here" (not the finest mesh: a buggy function must not turn into a
        /// run of minutes): the other size options still apply there, and the samples are counted in InvalidSizeSamples. A valid size below MinSizeFactor * alpha is clamped
        /// to it and counted in Counts["size_clamped_tets"]. It must be deterministic for a deterministic result.
        /// </summary>
        public Func<Vector3d, double> SizeFunction = null;
        /// <summary>
        /// size control, automatic: the wanted edge length grows with the distance d to the wrap's boundary, h(p) = (mean edge length of the
        /// wrap's surface) + GradingFactor * d (a scale-free rule: 0.5 roughly doubles the size every 2 boundary spacings away from the surface); 0, a negative value or NaN = off
        /// </summary>
        public double GradingFactor = 0;
        /// <summary>
        /// size control, opt-in (docs/research/TET_RADIUS_EDGE_AT_SURFACE_2026-11.md, option B): the wrap's surface follows the size options
        /// TargetEdgeLength and SizeFunction, so that the fixed boundary is not coarser than the wanted interior size next to it. The surface is
        /// never split by the refinement, so a boundary coarser than the size leaves tets above MaxRadiusEdgeRatio at it (unrefined_bad_tets;
        /// measured with benchmarks/TetMeshBenchmark surfprobe: 419 of 76k tets on a sphere at h = diagonal / 40 and the default alpha, 2 of 79k with this option). With the option the wrap is
        /// made once more with a local alpha (MeshAlphaWrap.AlphaField, the field of MaxSurfaceDeviation): BoundaryAlphaPerSize * h at
        /// area-weighted input samples (h the size at the sample), graded with a slope of 0.25, never above the uniform alpha and never below
        /// max(alpha / 4, 3 offsets), so sizes below about 0.4 alpha are not followed. Costs one more wrap and more boundary triangles (measured on
        /// four procedural shapes at h = diagonal / 40 and / 60: 1.1-2.2x the time, 1.03-1.14x the tets). Counts["boundary_size_fine_samples"] says how many samples got a finer alpha;
        /// Counts["boundary_size_wrap_failed"] = 1 if that wrap failed (the uniform wrap is then meshed, and MaxSurfaceDeviation starts from it as without
        /// this option). The wrap keeps the surface angle refinement (SurfaceMinAngleDegrees; without it the boundary triangles get worse and with them the
        /// tets on them). If the result misses the dihedral target, Compute() runs once more with half the gradation, as for MaxSurfaceDeviation
        /// (Counts["local_alpha_retry"]). Combines with MaxSurfaceDeviation: its passes start from these alphas (the smaller alpha wins), and
        /// Counts["local_alpha_fine_samples"] then counts only the samples it refined beyond them. Off (the default) or without TargetEdgeLength / SizeFunction (GradingFactor already starts at the
        /// wrap's own spacing) or without input triangles: the output as before, bit for bit.
        /// </summary>
        public bool BoundaryFollowsSize = false;
        /// <summary> the wrap's local alpha per unit of wanted size h with BoundaryFollowsSize (calibrated on the four procedural shapes of the research note) </summary>
        internal const double BoundaryAlphaPerSize = 0.6;
        /// <summary> size control: sizes below this many alpha (UsedAlpha) are clamped and counted (a cost guard, 17.12); 0, a negative value or NaN = 0.25 </summary>
        public double MinSizeFactor = 0.25;
        /// <summary> size control: the tets of the refinement (before stage 2) at whose centroid SizeFunction gave an invalid value (NaN, not positive or infinite): the function applied no size there (other size options still do). 0 if no size option is set; reset by Compute() </summary>
        public long InvalidSizeSamples;
        /// <summary>
        /// sliver step (Li and Teng 2001): tets with a smallest dihedral angle below this (degrees) are refined too, and a new point
        /// is chosen among candidates near the circumcentre so that its new tets have no dihedral angle below it; 0 = off
        /// (plain circumcentres)
        /// </summary>
        public double SliverDihedralDegrees = 10;
        /// <summary>
        /// the wrap's surface quality refinement (MeshAlphaWrap.RefineMinAngleDegrees: points on the offset surface for facets with a
        /// smaller angle, Chew 1993, Boissonnat and Oudot 2005). The surface is fixed during the tet refinement, so its triangles
        /// bound the tets on it: a larger value gives better boundary tets.
        /// </summary>
        public double SurfaceMinAngleDegrees = 15;
        /// <summary>
        /// peel boundary slivers: a bad inside tet with exactly two surface facets is moved outside (a 2-2 flip of the surface onto
        /// its other two facets) if the new surface edge is not a surface edge yet and the tet touches no input triangle (exact).
        /// The surface stays closed, 2-manifold, intersection-free and around the input; it moves inwards by the sliver's height.
        /// </summary>
        public bool PeelBoundarySlivers = true;
        /// <summary> threads of the wrap's carving, sharp-feature pass and Stage-1 refinement (MeshAlphaWrap.MaxThreads: 0 = all cores, 1 = one thread); the result is bit-identical for every value </summary>
        public int MaxThreads = 0;
        /// <summary>
        /// stage 2: improve the refined mesh by flips and smoothing (TetMeshImprover, Klingner and Shewchuk 2007): every tet with a
        /// smallest dihedral angle below SliverDihedralDegrees is worked on. Flips never change the boundary triangles; with
        /// BoundarySlideFactor > 0 (the default) boundary vertices move, see there
        /// </summary>
        public bool Improve = true;
        /// <summary>
        /// stage 2 (TET_MESHING.md section 16): edge splits for tets the flips and smoothing leave below SliverDihedralDegrees. An
        /// edge of the tet is split at its midpoint (a boundary edge in place, so the boundary's two triangles become four in their
        /// planes, up to the midpoint's rounding, checked exactly), the new vertex is smoothed, and the split is undone unless the
        /// smallest dihedral angle of the tets around it then strictly increases (Klingner and Shewchuk 2007's insertion with roll-back)
        /// </summary>
        public bool SplitEdges = true;
        /// <summary>
        /// stage 2: contraction of an edge of a bad tet with an interior end into its other end (the boundary does not change), under
        /// the link condition and only if the smallest dihedral angle of the changed tets strictly increases
        /// </summary>
        public bool ContractEdges = true;
        /// <summary>
        /// stage 2, opt-in objective on both ends (B. M. Klingner's thesis, ch. 3-5): with a value from 70.6 to below 180, the improver also
        /// works on tets with a largest dihedral angle above it (degrees). The quality of a tet becomes min(smallest dihedral,
        /// SliverDihedralDegrees + MaxDihedralDegrees - largest dihedral), so a tet meets the target exactly when its smallest dihedral
        /// is at least SliverDihedralDegrees and its largest at most MaxDihedralDegrees. The improver first runs on the smallest dihedral
        /// alone (as without the option), then with the objective; there no operation may leave a tet with a smallest dihedral below
        /// min(SliverDihedralDegrees, that of the tets it replaces). So the worst smallest dihedral never ends below
        /// min(SliverDihedralDegrees, the first phase's worst) (measured: no mesh of 500 lost on the min side); single tets can trade
        /// places within that. A target, not a guarantee: tets can be left above it (Targets does not report the largest dihedral;
        /// TetMeshQuality.Measure does). Off (the stage is as without the option): 0 (the default), a negative value, NaN, a value
        /// below 70.6 (no tet has a largest dihedral below 70.53 degrees, so every tet would miss it) and 180 or more (none can).
        /// A target that the shape cannot meet keeps many tets bad and costs time: the second phase stops when passes stall (4 passes that neither lower the number of bad tets nor raise the worst quality by 0.1 degrees, while more than 1 % of the tets are bad; deterministic, Counts["improve_maxdih_stall_stop"] = 1, the result is still a valid mesh with the guard's min-side bound). 4.4k-tet sphere, alpha 40: G = 130 takes 1.5 s, 110 10 s, 100 9 s, 90 and 80 13 s. Needs Improve and a positive SliverDihedralDegrees; the refinement
        /// of stage 1 is unchanged
        /// </summary>
        public double MaxDihedralDegrees = 0;
        internal bool MaxDihedralGuard = true, MaxDihedralStaged = true;
        /// <summary> stage 2: passes over the bad tets, at most (the improvement stops earlier when a pass changes nothing) </summary>
        public int ImprovePasses = 50;
        /// <summary>
        /// stage 2 (TET_MESHING.md section 17): if tets below SliverDihedralDegrees are left after ImprovePasses, up to this many more
        /// passes with smoothing also along the active-set direction (Freitag, Jones, Plassmann 1995); a mesh that reached the target
        /// is not changed by it. 0: none
        /// </summary>
        public int RescuePasses = 150;
        /// <summary>
        /// stage 2: an opt-in stop for passes that do not converge (#1154: SliverDihedralDegrees 20 to 30 can run all ImprovePasses and RescuePasses,
        /// 78 to 195 s on Thingi10K meshes, while the tets below the target shrink by well under 1 % per pass): end the main passes, and
        /// separately the rescue passes, when this many passes in a row neither lowered the number of tets below SliverDihedralDegrees by 1 % nor
        /// raised the worst smallest dihedral by 0.1 degrees. Counted, never wall-clock, so the result is deterministic and the same for every 2^k scale.
        /// 0 or less: off (the default; the result is bit for bit as without the option). A time/quality trade: it leaves the tets below the target that
        /// were still being worked off (a 10 x 10 x 0.1 plate at floor 30: 10 takes the improver from 130 to 48 s at the same worst angle and 6 % more tets below
        /// the floor; Thingi10K meshes at floor 20 to 30: 1 to 36 % more; small inputs barely gain and can lose 0.01 degrees of the worst angle; TET_MESHING.md 17.17),
        /// so it is not the default: use it for slow plate-like inputs where the time matters more than the last slivers. The pass that judges is counted in Counts["improve_passes"] and does not run its operations; Counts["improve_stall_stop"] counts the phases it ended (only then the key exists).
        /// </summary>
        public int StallStopPasses = 0;
        /// <summary>
        /// stage 2: an opt-in work cap over all improvement operations (TET_MESHING.md 17.16): at most this many visits of a bad tet (each tries edge
        /// and face removal, contraction, split, smoothing and boundary moves on it) per vertex of the stage-1 mesh, main and rescue passes together.
        /// Counted, never wall-clock, so the result is deterministic and the same for every 2^k scale. When spent the improvement ends (the worst tets are
        /// visited first in each pass) and Counts["improve_work_cap_reached"] = 1 says so (only then the key exists); the run does not fail.
        /// 0, a negative value, NaN or infinity: no cap (the default; the result is bit for bit as before the option). A time/quality trade: it saves time
        /// where the improvement does not converge and leaves more tets below SliverDihedralDegrees there; see TET_MESHING.md 17.16 for the measured effect of 5 and the other levels.
        /// </summary>
        public double MaxImproveVisitsPerVertex = 0;
        /// <summary> (diagnosis, docs/design/TET_MESHING.md section 16) after stage 2, classify the tets left below the target: "diag_*" counts and DiagnosticLines </summary>
        internal bool DiagnoseImprovement = false;
        internal List<string> DiagnosticLines;
        /// <summary>
        /// stage 2: boundary vertices may move by at most this many offsets from their place on the wrap (each move checked exactly:
        /// no input triangle in the swept region, no boundary self-intersection, all tets positive); 0 = the boundary is fixed.
        /// The result's boundary then lies within this band around the wrap surface, and strictly around the input.
        /// </summary>
        public double BoundarySlideFactor = 0.5;
        /// <summary> stage 2: boundary moves only in the tangent plane of the vertex's boundary fan (TET_MESHING.md 15: 39 of 40 instead of 40 of 40 on the subset) </summary>
        public bool BoundaryMovesTangentOnly = false;
        /// <summary>
        /// the floor in units of the wrap's vertex separation min(Offset, Alpha - Offset). Not checked (#1786): NaN, 0 or a negative value
        /// turns the floor off (the termination argument below a radius-edge bound of 2 needs it; the work bound still holds), +infinity
        /// refuses every insertion (Success without refinement)
        /// </summary>
        public double MinFeatureFactor = 0.125;
        /// <summary> stop (status PointLimitReached, result still valid) after this many inserted points </summary>
        public int MaxSteinerPoints = 2000000;
        /// <summary>
        /// work bound of the refinement (docs/design/TET_MESHING.md section 17.10): stop (status PointLimitReached, result still valid, the
        /// count "work_limit_reached" = 1) after this many trial insertions (the count "trial_insertions", the refinement's unit of work,
        /// kept points and undone ones) per vertex of the wrap, plus 2000. Delaunay refinement is proven to end only for a radius-edge
        /// bound above 2; below about 1.3 it can cascade without end (measured: 370 to 1400 trial insertions per wrap vertex within 25 s and rising,
        /// against at most 2.5 on the default path and 7.2 for the slowest terminating runs, at radius-edge 1.1 to 1.3; measured at the default
        /// sliver and floor settings: more candidate points per split (a larger SliverDihedralDegrees) cost up to 30 trials per split, so such a run can reach the bound
        /// sooner and then reports it; raise this value or set it to 0 for it). Not used with a size
        /// bound (MaxCircumradius positive and finite: the point count then follows the volume, not the wrap); 0, a negative value or NaN turns it off. Targets says what was reached.
        /// </summary>
        public double MaxTrialInsertionsPerWrapVertex = 48;
        public Func<bool> CancelF = () => false;

        public enum TetStatus
        {
            Success = 0,
            /// <summary> the alpha wrap did not give a result (WrapStatus says why) </summary>
            WrapFailed = 1,
            /// <summary> MaxSteinerPoints or the work bound (MaxTrialInsertionsPerWrapVertex, Counts "work_limit_reached") reached: Result is valid but not fully refined </summary>
            PointLimitReached = 2,
            Cancelled = 3,
            /// <summary>
            /// the input has an enclosed cavity (#2081): a closed shell nested inside another with the opposite orientation (a hollow solid). The
            /// wrap would fill it (one boundary shell around the outer one), so it is refused unless FillEnclosedCavities is true; Error names the
            /// components, Result is null (the wrap does not run: Wrap is null, WrapStatus says nothing). Checked before the wrap on a finite
            /// input (non-finite coordinates stay the wrap's InvalidInput), so it takes precedence over the wrap's other refusals (eg an input
            /// outside its coordinate range). A cancel (CancelF) during the check gives Cancelled. Meshing the cavity as a hole is a roadmap item
            /// </summary>
            CavityInput = 4
        }

        public TetStatus Status;
        /// <summary> the reason of a refusal (CavityInput: which component encloses which); null otherwise </summary>
        public string Error;
        /// <summary>
        /// an input with an enclosed cavity (a closed inward shell inside an outward one, MeshPostRepairCleanup's nesting test) is refused with
        /// CavityInput by default (#2081): the alpha wrap sees only the outer surface, so the tets would fill the cavity. true: it is meshed as
        /// before, the cavity filled (the result is the solid of the outer shell)
        /// </summary>
        public bool FillEnclosedCavities = false;
        public MeshAlphaWrap.WrapStatus WrapStatus;
        /// <summary>
        /// the wrap of the last Compute(); its Result is the boundary of Result triangle by triangle if PeelBoundarySlivers is false
        /// (with peeling: the same vertices, some triangles flipped; see the class summary)
        /// </summary>
        public MeshAlphaWrap Wrap;
        public TetMesh3 Result;
        /// <summary>
        /// the quality targets checked on Result (TET_MESHING.md section 17.3, P5(a)): the minimum dihedral angle target is
        /// SliverDihedralDegrees (0 = off), the radius-edge target MaxRadiusEdgeRatio. Counts and flags are measured on the output
        /// (TetMeshQuality.CheckTargets), not assumed from the method: stage 1 leaves tets whose circumcentre lies beyond the fixed
        /// surface (unrefined_bad_tets) and stage 2 is hill climbing, so the flags can be false. null if Compute() gave no Result.
        /// </summary>
        public TetTargetReport Targets;
        /// <summary> tet_splits (inserted points), refused_floor, refused_surface (undone: the cavity reached the surface), unrefined_bad_tets </summary>
        public Dictionary<string, long> Counts = new Dictionary<string, long>();
        /// <summary> the alpha, offset and feature floor of the wrap the tets were built on; 0 when the wrap failed or was cancelled </summary>
        public double UsedAlpha, UsedOffset, UsedFloor;

        public MeshTetrahedralization(DMesh3 mesh)
        {
            Mesh = mesh;
        }

        MeshAlphaWrap MakeWrap(Func<Vector3d, double> alphaField, double surfaceAngle)
        {
            return new MeshAlphaWrap(Mesh) { RelativeAlpha = RelativeAlpha, RelativeOffset = RelativeOffset, CancelF = CancelF, MaxThreads = MaxThreads,
                RefineMinAngleDegrees = surfaceAngle, AlphaField = alphaField };
        }

        const int DeviationSamples = 20000;
        const double LocalAlphaGradation = 0.25, LocalAlphaMaxRefinement = 4;
        double gradation = LocalAlphaGradation;

        /// <summary>
        /// The passes of MaxSurfaceDeviation: starting from the uniform wrap (wrap), measure the distance d_j of fixed area-weighted input samples
        /// to the wrap's surface, give the samples farther than the tolerance T the alpha alpha_j = alpha * T / d_j (at least alpha / 4; with the
        /// next pass the smaller of the old alpha_j and the rule on the new distance), and wrap again with the graded field. false: a wrap failed or
        /// was cancelled (wrap is then that wrap).
        /// </summary>
        bool RefineAlpha(ref MeshAlphaWrap wrap, double surfaceAngle)
        {
            double a0 = wrap.UsedAlpha, tol = Math.Max(MaxSurfaceDeviation, 2 * wrap.UsedOffset);
            // (the wrap clamps a local alpha to 3 offsets: nothing to refine if alpha is not above that)
            double aMin = Math.Max(a0 / LocalAlphaMaxRefinement, MeshAlphaWrap.AlphaFieldFloorOffsets * wrap.UsedOffset);
            Vector3d[] pos = AlphaSizeField.Samples(Mesh, DeviationSamples);
            int passes = LocalAlphaPasses >= 1 && LocalAlphaPasses <= 3 ? LocalAlphaPasses : 1;
            if (pos.Length == 0 || !(aMin > 0) || !(aMin < a0))
                return true;
            var aj = new double[pos.Length];
            // BoundaryFollowsSize: start from its alphas (the wrap measured first is the size's); then only samples refined beyond them count, and a
            // pass that refines none does not wrap again (its field would be the one already wrapped)
            bool seeded = sizeAlphas != null && sizeAlphas.Length == aj.Length;
            for (int i = 0; i < aj.Length; ++i) aj[i] = seeded ? Math.Min(a0, Math.Max(aMin, sizeAlphas[i])) : a0;
            AlphaSizeField field = null;
            int executed = 0;
            long refined = 0;
            for (int pass = 0; pass < passes; ++pass) {
                var tree = new DMeshAABBTree3(wrap.Result, true);
                long changed = 0;
                for (int i = 0; i < pos.Length; ++i) {
                    if ((i & 255) == 0 && CancelF()) { localCancelled = true; return false; }
                    tree.FindNearestTriangle(pos[i], out double d2);
                    double next0 = NextAlpha(aj[i], Math.Sqrt(d2), tol, aMin);
                    if (next0 < aj[i]) changed++;
                    aj[i] = next0;
                }
                if (seeded) {
                    if (changed == 0) break;
                    // the samples refined beyond the size alphas, thinned as AlphaSizeField.FineSamples (the unit of the count without the size)
                    var beyond = new double[aj.Length];
                    for (int i = 0; i < aj.Length; ++i) beyond[i] = aj[i] < Math.Min(a0, Math.Max(aMin, sizeAlphas[i])) ? aj[i] : a0;
                    refined = new AlphaSizeField(pos, beyond, a0, aMin, gradation).FineSamples;
                }
                field = new AlphaSizeField(pos, aj, a0, aMin, gradation);
                if (field.FineSamples == 0)
                    break;
                MeshAlphaWrap next = MakeWrap(field.At, surfaceAngle);
                if (LocalWrapMaxSteinerPoints > 0) next.MaxSteinerPoints = LocalWrapMaxSteinerPoints;
                bool ok = next.Compute();
                if (next.Status == MeshAlphaWrap.WrapStatus.Cancelled) { wrap = next; return false; }
                if (!ok || next.Status != MeshAlphaWrap.WrapStatus.Success) {
                    // a refined wrap that failed (eg its point limit): the last successful wrap is the result, and the run says so (the same call without
                    // the option succeeds, so it must not fail with it)
                    localWrapFailedStatus = (long)next.Status;
                    break;
                }
                wrap = next;
                executed++;
            }
            localAlphaPasses = executed; localFineSamples = seeded ? refined : field == null ? 0 : field.FineSamples;
            return true;
        }
        // BoundaryFollowsSize: the alphas of the input samples (BoundaryAlphaPerSize * size, clamped), also the start of RefineAlpha; null = none
        double[] sizeAlphas;
        long sizeFineSamples;
        bool sizeWrapFailed, sizeRan;

        /// <summary>
        /// BoundaryFollowsSize: the wrap once more with a local alpha of BoundaryAlphaPerSize times the wanted size at the input samples (the
        /// samples of MaxSurfaceDeviation, the field AlphaSizeField). The size is TargetEdgeLength and SizeFunction (the smaller; an invalid
        /// function value gives none), as the refinement uses them. false: cancelled (wrap is then that wrap); a failed wrap keeps the uniform one.
        /// </summary>
        bool FollowSize(ref MeshAlphaWrap wrap, double surfaceAngle)
        {
            double a0 = wrap.UsedAlpha;
            double aMin = Math.Max(a0 / LocalAlphaMaxRefinement, MeshAlphaWrap.AlphaFieldFloorOffsets * wrap.UsedOffset);
            if (!(aMin > 0) || !(aMin < a0)) return true;
            Vector3d[] pos = AlphaSizeField.Samples(Mesh, DeviationSamples);
            if (pos.Length == 0) return true;
            double h = TargetEdgeLength > 0 && !double.IsInfinity(TargetEdgeLength) ? TargetEdgeLength : double.PositiveInfinity;
            var aj = new double[pos.Length];
            for (int i = 0; i < pos.Length; ++i) {
                if ((i & 255) == 0 && CancelF()) return false;
                double s = h;
                if (SizeFunction != null) {
                    double u = SizeFunction(pos[i]);
                    if (u > 0 && !double.IsInfinity(u)) s = Math.Min(s, u);     // NaN, not positive, infinite: no size from the function here
                }
                double a = BoundaryAlphaPerSize * s;                             // infinity (no size) stays infinity: a0 below
                aj[i] = a < a0 ? Math.Max(aMin, a) : a0;
            }
            sizeAlphas = aj;
            var field = new AlphaSizeField(pos, aj, a0, aMin, gradation);
            sizeFineSamples = field.FineSamples;
            if (field.FineSamples == 0) return true;
            // (with the surface angle refinement, unlike MaxSurfaceDeviation: without it the boundary triangles of the box and the twisted bar of the
            // research note reach a radius-edge of 4 and the tets above the bound rise 4-5x; the field is constant on the surface for a uniform size,
            // and a dihedral miss from the steps of a graded one gets the retry of Compute())
            MeshAlphaWrap next = MakeWrap(field.At, surfaceAngle);
            int cap = SizeWrapMaxSteinerPoints > 0 ? SizeWrapMaxSteinerPoints : LocalWrapMaxSteinerPoints;
            if (cap > 0) next.MaxSteinerPoints = cap;
            bool ok = next.Compute();
            if (next.Status == MeshAlphaWrap.WrapStatus.Cancelled) { wrap = next; return false; }
            if (!ok || next.Status != MeshAlphaWrap.WrapStatus.Success) { sizeWrapFailed = true; sizeAlphas = null; return true; }   // the uniform wrap, also for MaxSurfaceDeviation
            wrap = next;
            return true;
        }

        /// <summary>
        /// the alpha of a sample after a pass (tests): unchanged if the wrap is within the tolerance of it, else alphaJ * tol / d (the alpha it was wrapped with, scaled
        /// by how far the distance is above the tolerance; alphaJ is alpha at the first pass), at least aMin, and never above the old alphaJ, so a later pass never
        /// makes a sample coarser, also where the pass before got it within the tolerance. Written as alphaJ * (tol / d): no overflow of the product at extreme scales.
        /// </summary>
        internal static double NextAlpha(double alphaJ, double d, double tol, double aMin)
        {
            return d > tol ? Math.Min(alphaJ, Math.Max(aMin, alphaJ * (tol / d))) : alphaJ;
        }
        long localAlphaPasses, localFineSamples;
        bool localRan;
        long localWrapFailedStatus;
        /// <summary> (tests) a point limit for every refined wrap (the passes of MaxSurfaceDeviation and the wrap of BoundaryFollowsSize), to force their
        /// failure; 0 = the wrap's default. SizeWrapMaxSteinerPoints, if above 0, replaces it for the BoundaryFollowsSize wrap alone </summary>
        internal int LocalWrapMaxSteinerPoints;
        /// <summary> (tests) a point limit for the BoundaryFollowsSize wrap alone (0 = LocalWrapMaxSteinerPoints) </summary>
        internal int SizeWrapMaxSteinerPoints;
        /// <summary> (tests) the gradation slope of the first run and of the retry (0 if there was none) </summary>
        internal double GradationFirst, GradationRetry;
        bool localCancelled;

        /// <summary>
        /// Runs the pipeline. With a local alpha (MaxSurfaceDeviation, or BoundaryFollowsSize when its wrap was refined), if the result misses the dihedral target (Targets.MinDihedralMet is false: the size jumps of
        /// the local alpha can cost the floor on a few meshes, 17.13), (and Improve is on: the target is about the improved mesh) it runs once more with half the gradation slope (0.125, a smoother field) and keeps
        /// the result that meets the target, else the one with the larger smallest dihedral angle (Counts["local_alpha_retry"] = 1, and "local_alpha_retry_kept" = 1 if the
        /// second was kept); the target is checked on the output as ever, so a miss is reported in Targets, never silent.
        /// </summary>
        public bool Compute()
        {
            Error = null;
            // (non-finite coordinates are the wrap's InvalidInput, as before: the detection runs on a finite input only)
            if (!FillEnclosedCavities && Mesh != null && Mesh.TriangleCount > 0 && Mesh.VertexIndices().All(v => Mesh.GetVertex(v).IsFinite)) {
                List<(int[] Cavity, int[] Encloser)> cavities = MeshPostRepairCleanup.FindEnclosedCavities(Mesh);
                // (the detection costs about 2.5 s on a hollow sphere of 2.1M triangles and grows with the square of the nested shells, as
                // FindInvertedComponents: a cancel set meanwhile is honoured before the wrap starts)
                if (CancelF()) {
                    ResetNotStarted();
                    Status = TetStatus.Cancelled;
                    return false;
                }
                if (cavities.Count > 0) {
                    ResetNotStarted();
                    Counts = new Dictionary<string, long> { ["enclosed_cavities"] = cavities.Count };
                    var (cav, enc) = cavities[0];
                    Error = cavities.Count + " enclosed cavit" + (cavities.Count == 1 ? "y" : "ies") + ": the closed component of " + cav.Length
                        + " triangles (first triangle " + cav.Min() + ", box " + Box(Mesh, cav) + ") is a cavity of the one of " + enc.Length
                        + " triangles (first triangle " + enc.Min() + ", box " + Box(Mesh, enc) + "); the tets would fill it (FillEnclosedCavities)";
                    Status = TetStatus.CavityInput;
                    return false;
                }
            }
            gradation = LocalAlphaGradation;
            RetryFirstWorstMinDihedral = double.NaN; GradationFirst = gradation; GradationRetry = 0;
            bool ok = ComputeOnce();
            bool graded = (localRan && localFineSamples > 0) || (sizeRan && sizeFineSamples > 0 && !sizeWrapFailed);
            if (!graded || !Improve || Result == null || Targets == null || Targets.MinDihedralMet)
                return ok;
            // keep the first run, try the smoother field
            var first = (Result, Targets, Counts, Status, WrapStatus, Wrap, UsedAlpha, UsedOffset, UsedFloor, InvalidSizeSamples, DiagnosticLines, LastWorkStats, localAlphaPasses, localFineSamples, localRan, ok);
            RetryFirstWorstMinDihedral = Targets.WorstMinDihedral;
            gradation = LocalAlphaGradation / 2;
            GradationRetry = gradation;
            bool ok2 = ComputeOnce();
            if (Status == TetStatus.Cancelled) return ok2;        // cancelled during the retry: cancelled, not the first result
            bool keepSecond = Result != null && Targets != null && (Status == TetStatus.Success || Status == first.Item4)
                && (Targets.MinDihedralMet || Targets.WorstMinDihedral > first.Item2.WorstMinDihedral);
            if (keepSecond) {
                Counts["local_alpha_retry"] = 1; Counts["local_alpha_retry_kept"] = 1;
                return ok2;
            }
            (Result, Targets, Counts, Status, WrapStatus, Wrap, UsedAlpha, UsedOffset, UsedFloor, InvalidSizeSamples, DiagnosticLines, LastWorkStats, localAlphaPasses, localFineSamples, localRan, ok) = first;
            Counts["local_alpha_retry"] = 1;
            return ok;
        }
        // the state of a run that did not start (a refusal or a cancel before the wrap): none of an earlier run is kept
        void ResetNotStarted()
        {
            Result = null; Targets = null; Wrap = null; WrapStatus = MeshAlphaWrap.WrapStatus.Success;
            UsedAlpha = UsedOffset = UsedFloor = 0; InvalidSizeSamples = 0; DiagnosticLines = null;
            RetryFirstWorstMinDihedral = double.NaN; GradationFirst = GradationRetry = 0;
            Counts = new Dictionary<string, long>();
            LastWorkStats = default;
        }

        static string Box(DMesh3 m, int[] tris)
        {
            var b = AxisAlignedBox3d.Empty;
            foreach (int t in tris) b.Contain(m.GetTriBounds(t));
            System.Globalization.CultureInfo ic = System.Globalization.CultureInfo.InvariantCulture;
            return "[" + b.Min.x.ToString("G6", ic) + ", " + b.Min.y.ToString("G6", ic) + ", " + b.Min.z.ToString("G6", ic) + "] to ["
                + b.Max.x.ToString("G6", ic) + ", " + b.Max.y.ToString("G6", ic) + ", " + b.Max.z.ToString("G6", ic) + "]";
        }

        /// <summary> (tests) the smallest dihedral angle of the first run, when Compute() ran a second time with a smoother field </summary>
        internal double RetryFirstWorstMinDihedral;

        bool ComputeOnce()
        {
            creaseCounts = new Dictionary<string, long>();
            localAlphaPasses = 0; localFineSamples = 0; localCancelled = false; localRan = false; localWrapFailedStatus = 0;
            Result = null;
            UsedAlpha = UsedOffset = UsedFloor = 0;     // set once the wrap succeeded: a failed run keeps none of an earlier one (#1786)
            Targets = null;
            InvalidSizeSamples = 0;
            DiagnosticLines = null;
            Counts = new Dictionary<string, long>();
            LastWorkStats = default;
            bool local = MaxSurfaceDeviation > 0 && !double.IsInfinity(MaxSurfaceDeviation) && Mesh != null && Mesh.TriangleCount > 0;
            // (the surface angle refinement adds short edges where alpha changes: not with a local alpha, section 17.13)
            double surfaceAngle = local ? 0 : SurfaceMinAngleDegrees;
            MeshAlphaWrap wrap = MakeWrap(null, surfaceAngle);
            bool ok = wrap.Compute();
            Wrap = wrap;
            WrapStatus = wrap.Status;
            if (!ok || wrap.Status != MeshAlphaWrap.WrapStatus.Success) {
                Status = wrap.Status == MeshAlphaWrap.WrapStatus.Cancelled ? TetStatus.Cancelled : TetStatus.WrapFailed;
                return false;
            }
            sizeAlphas = null; sizeFineSamples = 0; sizeWrapFailed = false; sizeRan = false;
            if (BoundaryFollowsSize && Mesh != null && Mesh.TriangleCount > 0 && ((TargetEdgeLength > 0 && !double.IsInfinity(TargetEdgeLength)) || SizeFunction != null)) {
                sizeRan = true;
                if (!FollowSize(ref wrap, surfaceAngle)) {
                    Wrap = wrap;
                    WrapStatus = wrap.Status;
                    Status = TetStatus.Cancelled;
                    return false;
                }
            }
            localRan = local;
            if (local && !RefineAlpha(ref wrap, surfaceAngle)) {
                Wrap = wrap;
                WrapStatus = wrap.Status;
                Status = wrap.Status == MeshAlphaWrap.WrapStatus.Cancelled || localCancelled ? TetStatus.Cancelled : TetStatus.WrapFailed;
                return false;
            }
            Wrap = wrap;
            WrapStatus = wrap.Status;
            UsedAlpha = wrap.UsedAlpha; UsedOffset = wrap.UsedOffset;
            UsedFloor = MinFeatureFactor * Math.Min(UsedOffset, UsedAlpha - UsedOffset);
            Delaunay3 dt = null;
            bool creaseOn = CreaseAngleDegrees > 0 && !double.IsInfinity(CreaseAngleDegrees) && Mesh != null && Mesh.TriangleCount > 0;
            if (creaseOn) {
                dt = FeaturedTriangulation(wrap);
                if (CancelF()) { Status = TetStatus.Cancelled; return false; }
            }
            if (dt == null) {
                dt = wrap.Triangulation.Clone();
                dt.RefinementSupport = true;
                foreach (int c in dt.CellIndices())
                    dt.SetCellLabel(c, wrap.IsInsideCell(c) ? 1 : 0);
            }
            // the work bound is off only with an active size bound; NaN or +infinity is no size bound (the Refiner never refines for it), so
            // the bound stays on (it was off for them, and a radius-edge bound below 1.3 then ran to MaxSteinerPoints, #1786)
            bool sizeBound = MaxCircumradius > 0 && !double.IsInfinity(MaxCircumradius);
            double workLimit = MaxTrialInsertionsPerWrapVertex > 0 && !sizeBound ? MaxTrialInsertionsPerWrapVertex * dt.VertexCount + 2000 : double.PositiveInfinity;
            var r = new Refiner(dt, UsedFloor, MaxRadiusEdgeRatio, MaxCircumradius, SliverDihedralDegrees, MaxSteinerPoints, CancelF) {
                TrialLimit = workLimit,
                Input = PeelBoundarySlivers ? Mesh : null,
                UseFastPreview = UseFastRefiner,
                MaxThreads = MaxThreads };
            if (BuildSizeField(wrap, out SizeField field)) {
                r.SizeAt = field;
                r.MinSize = (MinSizeFactor > 0 ? MinSizeFactor : 0.25) * UsedAlpha;
                if (workLimit < double.PositiveInfinity) r.TrialsPerSizeSplit = MaxTrialInsertionsPerWrapVertex;   // a point inserted for the size counts like a wrap vertex
            }
            TetStatus st = r.Run();
            LastWorkStats = r.WorkStats;
            Status = st;
            if (st == TetStatus.Cancelled) {
                foreach (var kv in r.Counts) Counts[kv.Key] = kv.Value;
                return false;
            }
            Result = r.Extract();
            Counts["unrefined_bad_tets"] = r.CountBadInside();
            if (sizeRan) { Counts["boundary_size_fine_samples"] = sizeFineSamples; if (sizeWrapFailed) Counts["boundary_size_wrap_failed"] = 1; }   // only with the option
            if (localRan) { Counts["local_alpha_passes"] = localAlphaPasses; Counts["local_alpha_fine_samples"] = localFineSamples; if (localWrapFailedStatus != 0) { Counts["local_alpha_wrap_failed"] = 1; Counts["local_alpha_wrap_failed_status"] = localWrapFailedStatus; } }   // only then: the default counts do not change
            if (r.SizeAt != null) { r.CountClamped(); InvalidSizeSamples = r.InvalidTets; }
            foreach (var kv in r.Counts) Counts[kv.Key] = kv.Value;
            foreach (var kv in creaseCounts) Counts[kv.Key] = kv.Value;
            if (r.WorkLimitHit) Counts["work_limit_reached"] = 1;                  // only then: the default path's counts do not change
            if (Improve && SliverDihedralDegrees > 0) {
                var imp = new TetMeshImprover(Result) { TargetDegrees = SliverDihedralDegrees, CancelF = CancelF };
                if (TetMeshImprover.ObjectiveActive(MaxDihedralDegrees)) { imp.MaxDihedralDegrees = MaxDihedralDegrees; imp.MaxDihedralGuard = MaxDihedralGuard; imp.MaxDihedralStaged = MaxDihedralStaged; }
                if (BoundarySlideFactor > 0 && Mesh.TriangleCount > 0) {
                    imp.InputTree = new DMeshAABBTree3(Mesh, true);
                    imp.BoundarySlideLimit = BoundarySlideFactor * UsedOffset;
                    imp.TangentOnly = BoundaryMovesTangentOnly;
                }
                imp.MaxPasses = ImprovePasses;
                imp.RescuePasses = RescuePasses;
                imp.StallStopPasses = StallStopPasses;
                imp.Contraction = ContractEdges;
                imp.Insertion = SplitEdges;
                if (MaxImproveVisitsPerVertex > 0 && !double.IsInfinity(MaxImproveVisitsPerVertex))
                    imp.MaxVisits = (long)Math.Min(Math.Ceiling(MaxImproveVisitsPerVertex * Result.Vertices.Count), long.MaxValue / 2);
                imp.Run();
                if (DiagnoseImprovement) { imp.Diagnose(); DiagnosticLines = imp.DiagnosticLines; }
                Result = imp.Result();
                foreach (var kv in imp.Counts) Counts["improve_" + kv.Key] = kv.Value;
                if (CancelF()) { Status = TetStatus.Cancelled; Result = null; return false; }
            }
            Targets = TetMeshQuality.CheckTargets(Result, SliverDihedralDegrees, MaxRadiusEdgeRatio);
            return st == TetStatus.Success;
        }

        /// <summary> (tests/diagnostics) fast read-only DFS preview + branch-and-bound + parallel ring evaluation; false runs the legacy Insert/UndoLastInsert path </summary>
        internal bool UseFastRefiner = true;
        /// <summary>
        /// (tests/diagnostics) internal Stage-1 refinement work counters from the last Compute().
        /// Under parallel execution (MaxThreads != 1), Pass 2 CavityCalls / CavitySizeTotal / InSphereCallsTotal
        /// can vary slightly with thread scheduling because lock-free sharedBestBits pruning is timing-dependent
        /// (the resulting TetMesh3 and Counts remain bit-for-bit deterministic).
        /// </summary>
        internal RefinerWorkStats LastWorkStats;

        internal struct RefinerWorkStats
        {
            public long QueuePushesInit, QueuePushesAccept, QueuePops, QueueStale, QueueNotBad, QueueSplits;
            public long TryInsertCalls, TryInsertNaN;
            public long InsertOutside, InsertTooClose, InsertFailed, InsertInserted;
            public long UndosSurface, UndosSliver, UndoCalls, ReinsertBestCalls;
            public long AcceptedCenter, AcceptedRing, CenterTrials, RingTrials;
            public long LocateCalls, LocateStepsTotal, LocateStepsMax, LocateFallbackScans;
            public long CavityCalls, CavitySizeTotal, CavitySizeMax, CavityStarGrows, BoundaryFacetsTotal, InSphereCallsTotal;
            public long CavSizeSurface, CavSizeSliverUndo, CavSizeAccepted, CavSizeOther;
            public long PeelCalls, PeelSweepPasses, PeelSweepCellsVisited;
        }

        // counts of the crease option, merged into Counts after the reset of the run
        Dictionary<string, long> creaseCounts = new Dictionary<string, long>();
        const double CreaseSteinerPerVertex = 0.25;

        // S1-F: the feature pass on a copy of the wrap's surface, recovered into a labelled Delaunay3; null (S1-R) if the pass changes nothing or the recovery fails
        Delaunay3 FeaturedTriangulation(MeshAlphaWrap wrap)
        {
            creaseCounts = new Dictionary<string, long>();
            var fp = new AlphaWrapFeaturePass(new DMesh3(wrap.Result, true), Mesh, wrap.UsedAlpha, wrap.UsedOffset) {
                CancelF = CancelF, CreaseAngleDegrees = CreaseAngleDegrees, MaxThreads = MaxThreads };
            if (!fp.Compute() || CancelF()) return null;
            if (fp.TotalChanges == 0) return null;
            double floor = MinFeatureFactor * Math.Min(wrap.UsedOffset, wrap.UsedAlpha - wrap.UsedOffset);
            TetFeatureSurface r = TetFeatureSurface.Recover(fp.Mesh, floor, CreaseSteinerLimit >= 0 ? CreaseSteinerLimit : 100 + (int)(CreaseSteinerPerVertex * fp.Mesh.VertexCount), CancelF, Mesh);
            if (r == null) { creaseCounts["crease_recovery_failed"] = 1; return null; }
            creaseCounts["crease_recovered"] = 1;
            creaseCounts["crease_flips"] = r.Flips; creaseCounts["crease_steiner"] = r.Steiner;
            creaseCounts["crease_missing_triangles"] = r.MissingTrianglesBefore; creaseCounts["crease_missing_edges"] = r.MissingEdgesBefore;
            return r.Dt;
        }

        internal delegate double SizeField(Vector3d p, out bool invalid);

        // the size field of the options set (the smallest size at a point), or false if none is; sizes are not clamped here (the refiner does)
        bool BuildSizeField(MeshAlphaWrap wrap, out SizeField field)
        {
            field = null;
            double h = TargetEdgeLength;
            bool uniform = h > 0 && !double.IsInfinity(h);
            bool user = SizeFunction != null;
            bool graded = GradingFactor > 0 && !double.IsInfinity(GradingFactor);
            if (!uniform && !user && !graded) return false;
            DMesh3 surface = wrap.Result;
            DMeshAABBTree3 tree = null;
            double h0 = 0, g = GradingFactor;
            if (graded) {
                double sum = 0; int n = 0;
                foreach (int e in surface.EdgeIndices()) { Index2i v = surface.GetEdgeV(e); sum += surface.GetVertex(v.a).Distance(surface.GetVertex(v.b)); n++; }
                h0 = n > 0 ? sum / n : wrap.UsedAlpha;
                tree = new DMeshAABBTree3(surface, true);
            }
            Func<Vector3d, double> f = SizeFunction;
            field = (Vector3d p, out bool invalid) => {
                invalid = false;
                double s = double.PositiveInfinity;
                if (uniform) s = h;
                if (graded) {
                    int tid = tree.FindNearestTriangle(p);
                    double d = tid < 0 ? 0 : Math.Sqrt(MeshQueries.TriDistanceSqr(surface, tid, p));
                    s = Math.Min(s, h0 + g * d);
                }
                if (user) {
                    double u = f(p);
                    if (double.IsNaN(u) || u <= 0 || double.IsInfinity(u)) invalid = true;     // no size from the function here; the other sources stay
                    else s = Math.Min(s, u);
                }
                return s;
            };
            return true;
        }

        /// <summary>
        /// The refinement of the inside cells (label 1) of a Delaunay3 whose inside / outside facets are the surface. The surface is
        /// never changed: a point is kept only if every cell its insertion removes is inside (then no surface facet is in the
        /// cavity's interior, so all of them stay facets, and the new cells are inside); otherwise the insertion is undone.
        /// Labels are exact, so this test is exact.
        /// </summary>
        internal sealed class Refiner
        {
            readonly Delaunay3 dt;
            readonly double floor, rho, size, sliver;
            readonly int maxPoints;
            readonly Func<bool> cancel;
            readonly Queue<(int cell, int stamp)> tetQueue = new Queue<(int, int)>();
            internal readonly Dictionary<string, long> Counts = new Dictionary<string, long>();
            readonly List<int> removed = new List<int>(), added = new List<int>();
            int inserted;
            readonly int firstSteiner;
            /// <summary> stop after this many trial insertions (the work bound); infinity = none </summary>
            internal double TrialLimit = double.PositiveInfinity;
            internal bool WorkLimitHit;
            /// <summary> size control: the wanted edge length at a point (null = none), its lower clamp MinSize; see MeshTetrahedralization.SizeFunction </summary>
            internal SizeField SizeAt;
            internal double MinSize;
            internal long InvalidTets;
            /// <summary> trial insertions a point inserted for the size alone adds to the work bound (like a wrap vertex); 0 = none </summary>
            internal double TrialsPerSizeSplit;
            // the trials of points inserted for the size alone follow the volume (bounded by the packing, the floor, and MaxSteinerPoints); each such point
            // raises the work bound by TrialsPerSizeSplit, as a wrap vertex does (measured: at most 10 trials per such point)
            long sizeSplits;
            bool sizeCause;
            // a tet is too large if its circumradius exceeds 0.75 h. The regular tet of edge h has circumradius 0.612 h, but the refined tets are not regular:
            // measured (17.12) the mean edge of the result is 0.81 h with 0.612 and about h with 0.75, which gives the count volume / (0.12 h^3) within a factor 1.5
            const double RegularCircumradius = 0.75;

            internal bool UseFastPreview = true;
            internal int MaxThreads = 0;
            internal RefinerWorkStats WorkStats { get { return stats; } }
            RefinerWorkStats stats;
            FloorVertexGrid floorGrid;
            WorkerTeam workerTeam;
            Delaunay3.PreviewScratch[] workerScratches;
            RingEvalResult[] ringResults;
            List<int>[] ringCavities;

            struct RingEvalResult
            {
                public bool IsNaN;
                public Delaunay3.PreviewStatus Status;
                public double MinDihedral;
                public int C0;
                public uint RngAfter;
                public int WalkSteps, CavitySize, BoundarySize, StarGrows, InSphereCalls;
                public bool LocateFallback;
            }

            sealed class FloorVertexGrid
            {
                struct Slot { public int X, Y, Z, Head; }
                readonly Delaunay3 dt;
                readonly Vector3d origin;
                readonly int exp;
                Slot[] slots;
                int mask;
                int occupied;
                int[] nextVertex;

                FloorVertexGrid(Delaunay3 dt, Vector3d origin, int exp, int initialVertices)
                {
                    this.dt = dt;
                    this.origin = origin;
                    this.exp = exp;
                    int cap = 64;
                    while (cap < 2 * initialVertices) cap <<= 1;
                    slots = new Slot[cap];
                    for (int i = 0; i < cap; ++i) slots[i].Head = -1;
                    mask = cap - 1;
                    nextVertex = new int[Math.Max(64, initialVertices * 2)];
                }

                static int Pow2Exp(double v)
                {
                    long bits = BitConverter.DoubleToInt64Bits(v);
                    int biased = (int)((bits >> 52) & 0x7FFL);
                    if (biased != 0) return biased - 1023;
                    long sbits = BitConverter.DoubleToInt64Bits(v * 18014398509481984.0); // 2^54
                    return (int)((sbits >> 52) & 0x7FFL) - 1023 - 54;
                }

                public static FloorVertexGrid TryCreate(Delaunay3 dt, double floor)
                {
                    if (!(floor > 0) || double.IsInfinity(floor)) return null;
                    Vector3d origin = dt.Box.Min;
                    Vector3d span = dt.Box.Max - origin;
                    if (!span.IsFinite) return null;
                    int exp = Pow2Exp(floor) + 2;
                    double maxCells = ExactPoint3.ScaleB(span.MaxAbs, -exp);
                    if (!(maxCells >= 0 && maxCells < 5e8)) return null;
                    int nv = dt.VertexCount;
                    var g = new FloorVertexGrid(dt, origin, exp, nv);
                    for (int v = 0; v < nv; ++v) g.Add(v, dt.GetVertex(v));
                    return g;
                }

                static int Hash(int x, int y, int z)
                {
                    unchecked { return (x * 73856093) ^ (y * 19349663) ^ (z * 83492791); }
                }

                void CellOf(Vector3d p, out int gx, out int gy, out int gz)
                {
                    gx = (int)Math.Floor(ExactPoint3.ScaleB(p.x - origin.x, -exp));
                    gy = (int)Math.Floor(ExactPoint3.ScaleB(p.y - origin.y, -exp));
                    gz = (int)Math.Floor(ExactPoint3.ScaleB(p.z - origin.z, -exp));
                }

                void Grow()
                {
                    Slot[] old = slots;
                    int cap = old.Length * 2;
                    slots = new Slot[cap];
                    for (int i = 0; i < cap; ++i) slots[i].Head = -1;
                    mask = cap - 1;
                    for (int i = 0; i < old.Length; ++i) {
                        if (old[i].Head < 0) continue;
                        int idx = Hash(old[i].X, old[i].Y, old[i].Z) & mask;
                        while (slots[idx].Head >= 0) idx = (idx + 1) & mask;
                        slots[idx] = old[i];
                    }
                }

                public void Add(int vid, Vector3d p)
                {
                    if (vid >= nextVertex.Length) Array.Resize(ref nextVertex, Math.Max(vid + 1, nextVertex.Length * 2));
                    CellOf(p, out int gx, out int gy, out int gz);
                    if (2 * (occupied + 1) > slots.Length) Grow();
                    int idx = Hash(gx, gy, gz) & mask;
                    while (true) {
                        int head = slots[idx].Head;
                        if (head < 0) {
                            slots[idx].X = gx; slots[idx].Y = gy; slots[idx].Z = gz; slots[idx].Head = vid;
                            nextVertex[vid] = -1;
                            occupied++;
                            return;
                        }
                        if (slots[idx].X == gx && slots[idx].Y == gy && slots[idx].Z == gz) {
                            nextVertex[vid] = head;
                            slots[idx].Head = vid;
                            return;
                        }
                        idx = (idx + 1) & mask;
                    }
                }

                public bool HasVertexWithin(Vector3d p, double minSep)
                {
                    if (!(p.x > dt.Box.Min.x && p.x < dt.Box.Max.x && p.y > dt.Box.Min.y && p.y < dt.Box.Max.y && p.z > dt.Box.Min.z && p.z < dt.Box.Max.z))
                        return false;
                    CellOf(p, out int gx, out int gy, out int gz);
                    for (int dx = -1; dx <= 1; ++dx) {
                        int cx = gx + dx;
                        for (int dy = -1; dy <= 1; ++dy) {
                            int cy = gy + dy;
                            for (int dz = -1; dz <= 1; ++dz) {
                                int cz = gz + dz;
                                int idx = Hash(cx, cy, cz) & mask;
                                while (true) {
                                    int head = slots[idx].Head;
                                    if (head < 0) break;
                                    if (slots[idx].X == cx && slots[idx].Y == cy && slots[idx].Z == cz) {
                                        for (int v = head; v >= 0; v = nextVertex[v])
                                            if (Delaunay3.WithinSeparation(dt.GetVertex(v), p, minSep))
                                                return true;
                                        break;
                                    }
                                    idx = (idx + 1) & mask;
                                }
                            }
                        }
                    }
                    return false;
                }
            }

            internal Refiner(Delaunay3 dt, double floor, double rho, double size, double sliver, int maxPoints, Func<bool> cancel)
            {
                this.dt = dt; this.floor = floor; this.rho = rho; this.size = size; this.sliver = sliver; this.maxPoints = maxPoints;
                this.cancel = cancel ?? (() => false);
                firstSteiner = dt.VertexCount;
                foreach (string k in new[] { "tet_splits", "refused_floor", "refused_surface", "trial_insertions", "sliver_free_choice", "peeled", "peeled_in_sweep", "peel_refused_input", "peel_refused_edge" })
                    Counts[k] = 0;
                foreach (int c in dt.CellIndices())
                    if (dt.CellLabel(c) == 1) { tetQueue.Enqueue((c, dt.CellStamp(c))); stats.QueuePushesInit++; }
            }

            void inc(string k) { Counts[k] = Counts[k] + 1; }

            internal TetStatus Run()
            {
                if (UseFastPreview && dt.SymbolicPerturbation)
                    UseFastPreview = false;
                if (UseFastPreview) {
                    if (floor > 0 && !double.IsInfinity(floor))
                        floorGrid = FloorVertexGrid.TryCreate(dt, floor);
                    int ringCount = Rings.Length * Directions.Length;
                    int threads = (sliver > 0 && tetQueue.Count > 0)
                        ? Math.Min(AlphaWrapVertexRounds.ResolveThreads(MaxThreads), ringCount)
                        : 1;
                    workerScratches = new Delaunay3.PreviewScratch[threads];
                    for (int i = 0; i < threads; ++i)
                        workerScratches[i] = new Delaunay3.PreviewScratch();
                    if (threads > 1) {
                        ringResults = new RingEvalResult[ringCount];
                        ringCavities = new List<int>[ringCount];
                        for (int i = 0; i < ringCount; ++i)
                            ringCavities[i] = new List<int>(128);
                        workerTeam = new WorkerTeam(threads);
                    }
                }
                try {
                    while (tetQueue.Count > 0) {
                        if (cancel()) return TetStatus.Cancelled;
                        if (inserted >= maxPoints) return TetStatus.PointLimitReached;
                        if (Counts["trial_insertions"] >= TrialLimit + TrialsPerSizeSplit * sizeSplits) { WorkLimitHit = true; return TetStatus.PointLimitReached; }
                        var (c, st) = tetQueue.Dequeue();
                        stats.QueuePops++;
                        if (!dt.IsCell(c) || dt.CellStamp(c) != st || dt.CellLabel(c) != 1) { stats.QueueStale++; continue; }
                        if (!is_bad(c)) { stats.QueueNotBad++; continue; }
                        stats.QueueSplits++;
                        split_tet(c);
                    }
                    if (Input != null)
                        peel_sweep();
                    return cancel() ? TetStatus.Cancelled : TetStatus.Success;
                } finally {
                    workerTeam?.Dispose();
                    workerTeam = null;
                }
            }

            internal bool is_bad(int c) { return shape_bad(c) || field_bad(c); }

            // the wanted size at point p: false = no size here (no valid source); clamped = raised to MinSize
            bool wanted_size(Vector3d p, out double h, out bool clamped, out bool invalid)
            {
                h = SizeAt(p, out invalid);                  // invalid: SizeFunction gave no usable value here (counted even if another source gives a size)
                clamped = false;
                if (!(h > 0) || double.IsPositiveInfinity(h)) return false;       // no valid source
                if (h < MinSize) { clamped = true; h = MinSize; }
                return true;
            }

            // the circumradius of the tet exceeds 0.75 times the wanted edge length at its centroid
            bool field_bad(int c)
            {
                if (SizeAt == null) return false;
                Index4i t = dt.GetCell(c);
                Vector3d a = dt.GetVertex(t.a), b = dt.GetVertex(t.b), d = dt.GetVertex(t.c), e = dt.GetVertex(t.d);
                if (!wanted_size((a + b + d + e) * 0.25, out double h, out _, out _)) return false;
                double R = Delaunay3.Circumcenter(a, b, d, e).Distance(a);       // not squared: lim * lim would underflow for inputs of 1e-160 and below
                return !(R <= RegularCircumradius * h);
            }

            internal void CountClamped()
            {
                long n = 0, bad = 0;
                foreach (int c in dt.CellIndices()) {
                    if (dt.CellLabel(c) != 1) continue;
                    Index4i t = dt.GetCell(c);
                    wanted_size((dt.GetVertex(t.a) + dt.GetVertex(t.b) + dt.GetVertex(t.c) + dt.GetVertex(t.d)) * 0.25, out _, out bool clamped, out bool invalid);
                    if (clamped) n++;
                    if (invalid) bad++;
                }
                if (n > 0) Counts["size_clamped_tets"] = n;          // only then: a size that never applied leaves the counts as they are
                InvalidTets = bad;
            }

            // the shape criteria (radius-edge, dihedral, degenerate) and the fixed circumradius bound
            internal bool shape_bad(int c)
            {
                Index4i t = dt.GetCell(c);
                Vector3d a = dt.GetVertex(t.a), b = dt.GetVertex(t.b), d = dt.GetVertex(t.c), e = dt.GetVertex(t.d);
                if (!TetMeshQuality.Measure(a, b, d, e, out double re, out double mind, out _)) return true;   // degenerate
                if (!(re <= rho)) return true;
                if (sliver > 0 && mind < sliver) return true;
                if (size > 0) {
                    Vector3d cc = Delaunay3.Circumcenter(a, b, d, e);
                    if (!(cc.DistanceSquared(a) <= size * size)) return true;
                }
                return false;
            }

            // fixed candidate directions (6 axes, 8 diagonals): no random numbers, so the result is deterministic and scales by 2^k
            static readonly Vector3d[] Directions = make_directions();
            static Vector3d[] make_directions()
            {
                var l = new List<Vector3d>();
                for (int i = 0; i < 3; ++i) for (int sgn = -1; sgn <= 1; sgn += 2) { var v = Vector3d.Zero; v[i] = sgn; l.Add(v); }
                double k = 1 / Math.Sqrt(3);
                for (int m = 0; m < 8; ++m) l.Add(new Vector3d((m & 1) != 0 ? k : -k, (m & 2) != 0 ? k : -k, (m & 4) != 0 ? k : -k));
                return l.ToArray();
            }
            static readonly double[] Rings = { 0.3, 0.6 };

            readonly List<Vector3d> candidates = new List<Vector3d>();

            // the smallest dihedral angle of the cells added by the last insertion
            double added_min_dihedral()
            {
                double q = 180;
                foreach (int nc in added) {
                    Index4i t = dt.GetCell(nc);
                    if (!TetMeshQuality.Measure(dt.GetVertex(t.a), dt.GetVertex(t.b), dt.GetVertex(t.c), dt.GetVertex(t.d), out _, out double mind, out _))
                        return 0;
                    q = Math.Min(q, mind);
                }
                return q;
            }

            // tentative insertion (legacy path): Inserted and every removed cell inside (else undone); the new cells stay
            bool try_insert(Vector3d p, int hint, out bool surface, bool isRing, out int cavSize)
            {
                surface = false;
                cavSize = 0;
                stats.TryInsertCalls++;
                if (isRing) stats.RingTrials++; else stats.CenterTrials++;
                if (double.IsNaN(p.x) || double.IsNaN(p.y) || double.IsNaN(p.z)) { stats.TryInsertNaN++; return false; }
                removed.Clear(); added.Clear();
                Delaunay3.InsertResult res = dt.Insert(p, hint, floor, out _, removed, added);
                int walkSteps = dt.LastWalkSteps;
                cavSize = dt.LastCavitySize;
                if (walkSteps > 0) {
                    stats.LocateCalls++;
                    stats.LocateStepsTotal += walkSteps;
                    if (walkSteps > stats.LocateStepsMax) stats.LocateStepsMax = walkSteps;
                    if (dt.LastLocateFallback) stats.LocateFallbackScans++;
                }
                if (cavSize > 0) {
                    stats.CavityCalls++;
                    stats.CavitySizeTotal += cavSize;
                    if (cavSize > stats.CavitySizeMax) stats.CavitySizeMax = cavSize;
                    stats.CavityStarGrows += dt.LastStarGrows;
                    stats.BoundaryFacetsTotal += dt.LastBoundarySize;
                }
                stats.InSphereCallsTotal += dt.LastInSphereCalls;
                if (res != Delaunay3.InsertResult.Inserted) {
                    stats.CavSizeOther += cavSize;
                    if (res == Delaunay3.InsertResult.Outside) stats.InsertOutside++;
                    else if (res == Delaunay3.InsertResult.TooClose) stats.InsertTooClose++;
                    else stats.InsertFailed++;
                    return false;
                }
                stats.InsertInserted++;
                Counts["trial_insertions"]++;
                foreach (int k in removed)        // dead, but their labels stay until the ids are reused
                    if (dt.CellLabel(k) != 1) {
                        dt.UndoLastInsert();
                        stats.UndoCalls++;
                        stats.UndosSurface++;
                        stats.CavSizeSurface += cavSize;
                        surface = true;
                        return false;
                    }
                return true;
            }

            void record_preview_stats(Delaunay3.PreviewStatus res, int walkSteps, int cavSize, int bndSize, int starGrows, int inSphereCalls, bool locateFallback)
            {
                if (walkSteps > 0) {
                    stats.LocateCalls++;
                    stats.LocateStepsTotal += walkSteps;
                    if (walkSteps > stats.LocateStepsMax) stats.LocateStepsMax = walkSteps;
                    if (locateFallback) stats.LocateFallbackScans++;
                }
                if (cavSize > 0) {
                    stats.CavityCalls++;
                    stats.CavitySizeTotal += cavSize;
                    if (cavSize > stats.CavitySizeMax) stats.CavitySizeMax = cavSize;
                    stats.CavityStarGrows += starGrows;
                    stats.BoundaryFacetsTotal += bndSize;
                }
                stats.InSphereCallsTotal += inSphereCalls;
                if (res == Delaunay3.PreviewStatus.Outside) {
                    stats.InsertOutside++;
                    stats.CavSizeOther += cavSize;
                } else if (res == Delaunay3.PreviewStatus.TooClose) {
                    stats.InsertTooClose++;
                    stats.CavSizeOther += cavSize;
                } else if (res == Delaunay3.PreviewStatus.Failed) {
                    stats.InsertFailed++;
                    stats.CavSizeOther += cavSize;
                } else {
                    stats.InsertInserted++;
                    Counts["trial_insertions"]++;
                    if (res == Delaunay3.PreviewStatus.SurfaceEncroached) {
                        stats.UndosSurface++;
                        stats.CavSizeSurface += cavSize;
                    } else if (res == Delaunay3.PreviewStatus.DihedralBelowAbort) {
                        stats.UndosSliver++;
                        stats.CavSizeSliverUndo += cavSize;
                    }
                }
            }

            bool allow_early_abort(Vector3d p)
            {
                if (floorGrid != null) return !floorGrid.HasVertexWithin(p, floor);
                return !(floor > 0);
            }

            readonly List<(int k, double ub, int c0)> pass2 = new List<(int, double, int)>(32);
            readonly List<int> bestCavity = new List<int>(256);

            void save_best_cavity(List<int> src)
            {
                bestCavity.Clear();
                bestCavity.AddRange(src);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static bool Pass2CanSkipSerial(int best, double bestQ, int k, double ub)
                => best >= 0 && (ub < bestQ || (ub == bestQ && k > best));

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static bool Pass2SerialAbortStrictLess(int best, int k)
                => best >= 0 && k < best;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static bool Pass2CanSkipParallel(double curBest, double ub)
                => ub < curBest;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static bool Pass2BeatsBest(int best, double bestQ, int k, double q)
                => best < 0 || q > bestQ || (q == bestQ && k < best);

            internal static int Pass2SortCompare((int k, double ub, int c0) a, (int k, double ub, int c0) b)
            {
                int cmp = b.ub.CompareTo(a.ub);
                return cmp != 0 ? cmp : a.k.CompareTo(b.k);
            }

            void split_tet_fast(int c)
            {
                sizeCause = SizeAt != null && !shape_bad(c);
                Index4i t = dt.GetCell(c);
                Vector3d cc = dt.Circumcenter(c);
                double R = cc.Distance(dt.GetVertex(t.a));
                int best = -1; double bestQ = -1; bool anySurface = false;
                candidates.Clear();
                candidates.Add(cc);
                pass2.Clear();
                bestCavity.Clear();

                // k == 0 (circumcentre): evaluate serially without dihedral abort so surface encroachment is decided
                // exactly and bestQ is initialized.
                Delaunay3.PreviewScratch sc0 = workerScratches[0];
                int noStop = int.MaxValue;
                long noSharedBest = BitConverter.DoubleToInt64Bits(-1.0);
                {
                    stats.TryInsertCalls++;
                    stats.CenterTrials++;
                    bool surface = false;
                    Delaunay3.PreviewStatus res;
                    if (double.IsNaN(cc.x) || double.IsNaN(cc.y) || double.IsNaN(cc.z)) {
                        stats.TryInsertNaN++;
                        res = Delaunay3.PreviewStatus.Outside;
                    } else {
                        bool canAbort = allow_early_abort(cc);
                        uint baseRng = dt.RngState;
                        res = dt.TryPreviewRefinementInsertReadOnly(cc, c, floor, 1, canAbort, sliver, -1.0, false, baseRng, sc0, ref noStop, 0, ref noSharedBest);
                        record_preview_stats(res, sc0.WalkSteps, sc0.CavitySize, sc0.BoundarySize, sc0.StarGrows, sc0.InSphereCalls, sc0.LocateFallback);
                        surface = res == Delaunay3.PreviewStatus.SurfaceEncroached;
                        if (res == Delaunay3.PreviewStatus.Outside || res == Delaunay3.PreviewStatus.TooClose || res == Delaunay3.PreviewStatus.Failed)
                            dt.RngState = sc0.RngAfter;
                    }
                    anySurface |= surface;
                    if (res == Delaunay3.PreviewStatus.Ready) {
                        double q = sc0.MinDihedral;
                        if (sliver <= 0 || q >= sliver) {
                            removed.Clear(); added.Clear();
                            dt.CommitPreviewFromCavity(cc, sc0.C0, sc0.Cavity, sc0.RngAfter, out int vid, removed, added);
                            floorGrid?.Add(vid, cc);
                            stats.CavSizeAccepted += sc0.CavitySize;
                            accept(false);
                            return;
                        }
                        bestQ = q; best = 0;
                        save_best_cavity(sc0.Cavity);
                        stats.UndosSliver++;
                        stats.CavSizeSliverUndo += sc0.CavitySize;
                    }
                    if (sliver > 0 && !surface)
                        foreach (double ring in Rings) foreach (Vector3d u in Directions) candidates.Add(cc + (ring * R) * u);
                }

                // Pass 1 for ring candidates (k = 1..28): abort immediately on any permanent boundary facet with dihedral < sliver,
                // recording its dihedral as an upper bound for Pass 2 if no candidate meets sliver.
                // When workerTeam != null, try the first two ring candidates serially (avoiding thread wakeup and speculative waste
                // on the common fast early-stop splits) and evaluate the remaining candidates in parallel with deterministic
                // ascending-k selection and atomic stopAt early-stop (bit-identical to serial and to the legacy path).
                if (candidates.Count > 1) {
                    int totalCand = candidates.Count;
                    int serialEnd = workerTeam == null ? totalCand : Math.Min(totalCand, 3);
                    for (int k = 1; k < serialEnd; ++k) {
                        Vector3d p = candidates[k];
                        stats.TryInsertCalls++;
                        stats.RingTrials++;
                        if (double.IsNaN(p.x) || double.IsNaN(p.y) || double.IsNaN(p.z)) {
                            stats.TryInsertNaN++;
                            continue;
                        }
                        bool canAbort = allow_early_abort(p);
                        uint baseRng = dt.RngState;
                        Delaunay3.PreviewStatus res = dt.TryPreviewRefinementInsertReadOnly(p, c, floor, 1, canAbort, sliver, sliver, true, baseRng, sc0, ref noStop, 0, ref noSharedBest);
                        record_preview_stats(res, sc0.WalkSteps, sc0.CavitySize, sc0.BoundarySize, sc0.StarGrows, sc0.InSphereCalls, sc0.LocateFallback);
                        if (res == Delaunay3.PreviewStatus.SurfaceEncroached) {
                            anySurface = true;
                            continue;
                        }
                        if (res == Delaunay3.PreviewStatus.DihedralBelowAbort) {
                            pass2.Add((k, sc0.MinDihedral, sc0.C0));
                            continue;
                        }
                        if (res != Delaunay3.PreviewStatus.Ready) {
                            dt.RngState = sc0.RngAfter;
                            continue;
                        }
                        double q = sc0.MinDihedral;
                        if (sliver <= 0 || q >= sliver) {
                            removed.Clear(); added.Clear();
                            dt.CommitPreviewFromCavity(p, sc0.C0, sc0.Cavity, sc0.RngAfter, out int vid, removed, added);
                            floorGrid?.Add(vid, p);
                            stats.CavSizeAccepted += sc0.CavitySize;
                            accept(true);
                            return;
                        }
                        if (Pass2BeatsBest(best, bestQ, k, q)) {
                            bestQ = q; best = k;
                            save_best_cavity(sc0.Cavity);
                        }
                        stats.UndosSliver++;
                        stats.CavSizeSliverUndo += sc0.CavitySize;
                    }

                    if (workerTeam != null && serialEnd < totalCand) {
                        int nextK = serialEnd;
                        while (nextK < totalCand) {
                            int batchCount = totalCand - nextK;
                            uint baseRng = dt.RngState;
                            int stopAt = batchCount;
                            int startK = nextK;
                            workerTeam.For(batchCount, (idx, workerId) => {
                                if (idx > Volatile.Read(ref stopAt)) return;
                                int k = startK + idx;
                                Vector3d p = candidates[k];
                                if (double.IsNaN(p.x) || double.IsNaN(p.y) || double.IsNaN(p.z)) {
                                    ringResults[idx] = new RingEvalResult { IsNaN = true, Status = Delaunay3.PreviewStatus.Outside, RngAfter = baseRng };
                                    return;
                                }
                                var sc = workerScratches[workerId];
                                bool canAbort = allow_early_abort(p);
                                long localNoShared = BitConverter.DoubleToInt64Bits(-1.0);
                                Delaunay3.PreviewStatus res = dt.TryPreviewRefinementInsertReadOnly(
                                    p, c, floor, 1, canAbort, sliver, sliver, true, baseRng, sc, ref stopAt, idx, ref localNoShared);
                                if (res == Delaunay3.PreviewStatus.Aborted) return;
                                bool isWinner = res == Delaunay3.PreviewStatus.Ready && (sliver <= 0 || sc.MinDihedral >= sliver);
                                bool rngMutated = (res == Delaunay3.PreviewStatus.Outside || res == Delaunay3.PreviewStatus.TooClose || res == Delaunay3.PreviewStatus.Failed)
                                    && sc.RngAfter != baseRng;
                                ringResults[idx] = new RingEvalResult {
                                    Status = res,
                                    MinDihedral = sc.MinDihedral,
                                    C0 = sc.C0,
                                    RngAfter = sc.RngAfter,
                                    WalkSteps = sc.WalkSteps,
                                    CavitySize = sc.CavitySize,
                                    BoundarySize = sc.BoundarySize,
                                    StarGrows = sc.StarGrows,
                                    InSphereCalls = sc.InSphereCalls,
                                    LocateFallback = sc.LocateFallback
                                };
                                if (res == Delaunay3.PreviewStatus.Ready) {
                                    var cavCopy = ringCavities[idx];
                                    cavCopy.Clear();
                                    cavCopy.AddRange(sc.Cavity);
                                }
                                if (isWinner || rngMutated) {
                                    int cur = Volatile.Read(ref stopAt);
                                    while (idx < cur) {
                                        int prev = Interlocked.CompareExchange(ref stopAt, idx, cur);
                                        if (prev == cur) break;
                                        cur = prev;
                                    }
                                }
                            });

                            int limit = Math.Min(batchCount, stopAt + 1);
                            bool restartBatch = false;
                            for (int idx = 0; idx < limit; ++idx) {
                                int k = startK + idx;
                                ref RingEvalResult r = ref ringResults[idx];
                                stats.TryInsertCalls++;
                                stats.RingTrials++;
                                if (r.IsNaN) {
                                    stats.TryInsertNaN++;
                                    continue;
                                }
                                record_preview_stats(r.Status, r.WalkSteps, r.CavitySize, r.BoundarySize, r.StarGrows, r.InSphereCalls, r.LocateFallback);
                                if (r.Status == Delaunay3.PreviewStatus.SurfaceEncroached) {
                                    anySurface = true;
                                    continue;
                                }
                                if (r.Status == Delaunay3.PreviewStatus.DihedralBelowAbort) {
                                    pass2.Add((k, r.MinDihedral, r.C0));
                                    continue;
                                }
                                if (r.Status != Delaunay3.PreviewStatus.Ready) {
                                    if (r.RngAfter != baseRng) {
                                        dt.RngState = r.RngAfter;
                                        nextK = k + 1;
                                        restartBatch = true;
                                        break;
                                    }
                                    continue;
                                }
                                if (sliver <= 0 || r.MinDihedral >= sliver) {
                                    removed.Clear(); added.Clear();
                                    dt.CommitPreviewFromCavity(candidates[k], r.C0, ringCavities[idx], r.RngAfter, out int vid, removed, added);
                                    floorGrid?.Add(vid, candidates[k]);
                                    stats.CavSizeAccepted += r.CavitySize;
                                    accept(true);
                                    return;
                                }
                                if (Pass2BeatsBest(best, bestQ, k, r.MinDihedral)) {
                                    bestQ = r.MinDihedral; best = k;
                                    save_best_cavity(ringCavities[idx]);
                                }
                                stats.UndosSliver++;
                                stats.CavSizeSliverUndo += r.CavitySize;
                            }
                            if (!restartBatch) break;
                        }
                    }
                }

                // Pass 2 (only reached when no candidate reached sliver): branch-and-bound over Pass-1 dihedral-aborted ring candidates
                // in descending upper-bound order (tie-broken by ascending k), pruning any candidate whose UB cannot beat (bestQ, best).
                if (pass2.Count > 0) {
                    pass2.Sort(Pass2SortCompare);
                    // Count active prefix whose upper bound can still beat or tie (bestQ, best).
                    int active = 0;
                    for (int pi = 0; pi < pass2.Count; ++pi) {
                        var (k, ub, _) = pass2[pi];
                        if (Pass2CanSkipSerial(best, bestQ, k, ub)) break;
                        active = pi + 1;
                    }
                    if (workerTeam == null || active < 2) {
                        for (int pi = 0; pi < active; ++pi) {
                            var (k, ub, hintC0) = pass2[pi];
                            if (Pass2CanSkipSerial(best, bestQ, k, ub))
                                continue;
                            Vector3d p = candidates[k];
                            bool canAbort = allow_early_abort(p);
                            bool strictLess = Pass2SerialAbortStrictLess(best, k);
                            double abortThr = best >= 0 ? bestQ : -1.0;
                            // Pass 2 does not double-count trial_insertions (already counted in Pass 1) and never mutates dt.RngState.
                            Delaunay3.PreviewStatus res = dt.TryPreviewRefinementInsertReadOnly(
                                p, hintC0, floor, 1, canAbort, sliver, abortThr, strictLess, dt.RngState, sc0, ref noStop, 0, ref noSharedBest);
                            if (sc0.CavitySize > 0) {
                                stats.CavityCalls++;
                                stats.CavitySizeTotal += sc0.CavitySize;
                                stats.CavSizeSliverUndo += sc0.CavitySize;
                                stats.InSphereCallsTotal += sc0.InSphereCalls;
                            }
                            if (res == Delaunay3.PreviewStatus.SurfaceEncroached) {
                                anySurface = true;
                            } else if (res == Delaunay3.PreviewStatus.Ready) {
                                double q = sc0.MinDihedral;
                                if (Pass2BeatsBest(best, bestQ, k, q)) {
                                    bestQ = q; best = k;
                                    save_best_cavity(sc0.Cavity);
                                }
                            }
                        }
                    } else {
                        // Parallel Pass 2: monotonic lower-bound pruning via sharedBestBits with strict '<' abort
                        // so the true maximum (and any tie with smaller k) can never be pruned; deterministic reduction after For().
                        long sharedBestBits = BitConverter.DoubleToInt64Bits(best >= 0 ? bestQ : -1.0);
                        uint p2Rng = dt.RngState;
                        workerTeam.For(active, (pi, workerId) => {
                            var (k, ub, hintC0) = pass2[pi];
                            double curBest = BitConverter.Int64BitsToDouble(Volatile.Read(ref sharedBestBits));
                            if (Pass2CanSkipParallel(curBest, ub)) {
                                ringResults[pi] = new RingEvalResult { Status = Delaunay3.PreviewStatus.Aborted };
                                return;
                            }
                            Vector3d p = candidates[k];
                            var sc = workerScratches[workerId];
                            bool canAbort = allow_early_abort(p);
                            int localNoStop = int.MaxValue;
                            Delaunay3.PreviewStatus res = dt.TryPreviewRefinementInsertReadOnly(
                                p, hintC0, floor, 1, canAbort, sliver, curBest, true, p2Rng, sc, ref localNoStop, 0, ref sharedBestBits);
                            ringResults[pi] = new RingEvalResult {
                                Status = res,
                                MinDihedral = sc.MinDihedral,
                                CavitySize = sc.CavitySize,
                                InSphereCalls = sc.InSphereCalls
                            };
                            if (res == Delaunay3.PreviewStatus.Ready) {
                                double q = sc.MinDihedral;
                                var cavCopy = ringCavities[pi];
                                cavCopy.Clear();
                                cavCopy.AddRange(sc.Cavity);
                                long qBits = BitConverter.DoubleToInt64Bits(q);
                                long curBits = Volatile.Read(ref sharedBestBits);
                                while (q > BitConverter.Int64BitsToDouble(curBits)) {
                                    long prev = Interlocked.CompareExchange(ref sharedBestBits, qBits, curBits);
                                    if (prev == curBits) break;
                                    curBits = prev;
                                }
                            }
                        });

                        for (int pi = 0; pi < active; ++pi) {
                            ref RingEvalResult r = ref ringResults[pi];
                            if (r.Status == Delaunay3.PreviewStatus.Aborted) continue;
                            if (r.CavitySize > 0) {
                                stats.CavityCalls++;
                                stats.CavitySizeTotal += r.CavitySize;
                                stats.CavSizeSliverUndo += r.CavitySize;
                                stats.InSphereCallsTotal += r.InSphereCalls;
                            }
                            if (r.Status == Delaunay3.PreviewStatus.SurfaceEncroached) {
                                anySurface = true;
                            } else if (r.Status == Delaunay3.PreviewStatus.Ready) {
                                int k = pass2[pi].k;
                                if (Pass2BeatsBest(best, bestQ, k, r.MinDihedral)) {
                                    bestQ = r.MinDihedral; best = k;
                                    save_best_cavity(ringCavities[pi]);
                                }
                            }
                        }
                    }
                }

                if (best >= 0) {
                    stats.ReinsertBestCalls++;
                    Vector3d bp = candidates[best];
                    bool isRing = best > 0;
                    stats.TryInsertCalls++;
                    if (isRing) stats.RingTrials++; else stats.CenterTrials++;
                    if (!(double.IsNaN(bp.x) || double.IsNaN(bp.y) || double.IsNaN(bp.z))) {
                        int c0 = dt.LocatePreview(bp, c, dt.RngState, out uint rngAfter, out int walkSteps, out bool locateFallback);
                        if (c0 >= 0 && bestCavity.Count > 0) {
                            if (walkSteps > 0) {
                                stats.LocateCalls++;
                                stats.LocateStepsTotal += walkSteps;
                                if (walkSteps > stats.LocateStepsMax) stats.LocateStepsMax = walkSteps;
                                if (locateFallback) stats.LocateFallbackScans++;
                            }
                            stats.InsertInserted++;
                            Counts["trial_insertions"]++;
                            removed.Clear(); added.Clear();
                            dt.CommitPreviewFromCavity(bp, c0, bestCavity, rngAfter, out int vid, removed, added);
                            floorGrid?.Add(vid, bp);
                            stats.CavSizeAccepted += bestCavity.Count;
                            accept(isRing);
                            return;
                        }
                        // Defensive fallback (should not be reached since bp already passed PreviewStatus.Ready).
                        bool canAbort = allow_early_abort(bp);
                        Delaunay3.PreviewStatus res = dt.TryPreviewRefinementInsertReadOnly(
                            bp, c, floor, 1, canAbort, 0, -1, false, dt.RngState, sc0, ref noStop, 0, ref noSharedBest);
                        record_preview_stats(res, sc0.WalkSteps, sc0.CavitySize, sc0.BoundarySize, sc0.StarGrows, sc0.InSphereCalls, sc0.LocateFallback);
                        if (res == Delaunay3.PreviewStatus.Ready) {
                            removed.Clear(); added.Clear();
                            dt.CommitPreviewFromCavity(bp, sc0.C0, sc0.Cavity, sc0.RngAfter, out int vid, removed, added);
                            floorGrid?.Add(vid, bp);
                            stats.CavSizeAccepted += sc0.CavitySize;
                            accept(isRing);
                            return;
                        }
                        if (res == Delaunay3.PreviewStatus.Outside || res == Delaunay3.PreviewStatus.TooClose || res == Delaunay3.PreviewStatus.Failed)
                            dt.RngState = sc0.RngAfter;
                    }
                }
                if (Input != null && !sizeCause && try_peel(c)) return;   // a tet too large is not peeled away
                inc(anySurface ? "refused_surface" : "refused_floor");
            }

            void split_tet(int c)
            {
                if (UseFastPreview) { split_tet_fast(c); return; }
                sizeCause = SizeAt != null && !shape_bad(c);
                Index4i t = dt.GetCell(c);
                Vector3d cc = dt.Circumcenter(c);
                double R = cc.Distance(dt.GetVertex(t.a));
                // the circumcentre first; if it is refused by the floor or its new tets have a sliver: the rings around it (points
                // towards the centroid were tried for tets refused at the surface and made the result worse on the procedural set)
                int best = -1; double bestQ = -1; bool anySurface = false;
                candidates.Clear();
                candidates.Add(cc);
                for (int k = 0; k < candidates.Count; ++k) {
                    bool ok = try_insert(candidates[k], c, out bool surface, k > 0, out int cavSize);
                    anySurface |= surface;
                    if (k == 0) {
                        if (sliver > 0 && !surface)
                            foreach (double ring in Rings) foreach (Vector3d u in Directions) candidates.Add(cc + (ring * R) * u);
                    }
                    if (!ok) continue;
                    double q = sliver > 0 ? added_min_dihedral() : 180;
                    if (q >= sliver) {
                        stats.CavSizeAccepted += cavSize;
                        accept(k > 0); return;
                    }
                    if (q > bestQ) { bestQ = q; best = k; }
                    dt.UndoLastInsert();
                    stats.UndoCalls++;
                    stats.UndosSliver++;
                    stats.CavSizeSliverUndo += cavSize;
                }
                if (best >= 0) {
                    stats.ReinsertBestCalls++;
                    if (try_insert(candidates[best], c, out _, best > 0, out int bestCav)) {
                        stats.CavSizeAccepted += bestCav;
                        accept(best > 0); return;
                    }
                }
                if (Input != null && !sizeCause && try_peel(c)) return;   // a tet too large is not peeled away
                inc(anySurface ? "refused_surface" : "refused_floor");
            }

            /// <summary> (peeling) the input the surface must keep enclosing; null = no peeling </summary>
            internal DMesh3 Input;
            DMeshAABBTree3 inputTree;

            /// <summary> (tests) TryPeel of cell c: true if it was moved outside </summary>
            internal bool TryPeel(int c) { return try_peel(c); }

            // after the queue: peel the remaining bad inside tets with two surface facets until none can be (a peel exposes
            // neighbours, which can become peelable in turn)
            void peel_sweep()
            {
                bool changed = true;
                while (changed && !cancel()) {
                    changed = false;
                    stats.PeelSweepPasses++;
                    foreach (int c in dt.CellIndices()) {
                        stats.PeelSweepCellsVisited++;
                        if (dt.CellLabel(c) == 1 && shape_bad(c) && try_peel(c)) { changed = true; inc("peeled_in_sweep"); }
                    }
                }
            }

            bool try_peel(int c)
            {
                stats.PeelCalls++;
                int i1 = -1, i2 = -1, nsurf = 0;
                for (int i = 0; i < 4; ++i) {
                    int nb = dt.Neighbour(c, i);
                    if (nb < 0 || dt.CellLabel(nb) != 1) { nsurf++; if (i1 < 0) i1 = i; else i2 = i; }
                }
                if (nsurf != 2) return false;
                int p = dt.CellVertex(c, i1), q = dt.CellVertex(c, i2);
                // the new surface edge (p, q) must not be on the surface already (else three or four surface facets around it)
                dt.IncidentCells(p, peelStar);
                foreach (int k in peelStar) {
                    if (dt.VertexIndexIn(k, q) < 0) continue;
                    for (int i = 0; i < 4; ++i) {
                        int w = dt.CellVertex(k, i);
                        if (w == p || w == q) continue;          // facet opposite w contains p and q
                        int nb = dt.Neighbour(k, i);
                        int lk = k == c ? 0 : dt.CellLabel(k), ln = nb < 0 ? 0 : nb == c ? 0 : dt.CellLabel(nb);
                        if (k == c || nb == c) continue;         // c's own facets around (p, q) become surface or vanish
                        if (lk != ln) { inc("peel_refused_edge"); return false; }
                    }
                }
                Index4i t = dt.GetCell(c);
                if (Input.TriangleCount > 0 && inputTree == null) inputTree = new DMeshAABBTree3(Input, true);
                if (inputTree != null && TetTouchesMesh(inputTree, dt.GetVertex(t.a), dt.GetVertex(t.b), dt.GetVertex(t.c), dt.GetVertex(t.d))) {
                    inc("peel_refused_input");
                    return false;
                }
                dt.SetCellLabel(c, 0);
                inc("peeled");
                return true;
            }
            readonly List<int> peelStar = new List<int>();

            /// <summary>
            /// does the closed tet (a, b, c, d) share a point with a triangle of the tree's mesh? Exact: a triangle meets one of the
            /// four faces (ExactTriangleIntersection, degenerate triangles as segments), or, meeting none, lies inside (one vertex in
            /// the closed tet). Only reads the tree.
            /// </summary>
            internal static bool TetTouchesMesh(DMeshAABBTree3 tree, Vector3d a, Vector3d b, Vector3d c, Vector3d d)
            {
                DMesh3 mesh = tree.Mesh;
                var box = new AxisAlignedBox3d(a); box.Contain(b); box.Contain(c); box.Contain(d);
                Triangle3d[] faces = { new Triangle3d(b, c, d), new Triangle3d(a, d, c), new Triangle3d(a, b, d), new Triangle3d(a, c, b) };
                bool hit = false;
                Func<AxisAlignedBox3d, bool> touch = (bx) => bx.Min.x <= box.Max.x && bx.Max.x >= box.Min.x && bx.Min.y <= box.Max.y && bx.Max.y >= box.Min.y
                    && bx.Min.z <= box.Max.z && bx.Max.z >= box.Min.z;
                int o = ExactPredicates.Orient3d(a, b, c, d);
                tree.DoTraversal(new DMeshAABBTree3.TreeTraversal() {
                    NextBoxDF = (bx, depth) => !hit && touch(bx),
                    NextTriangleF = (tid) => {
                        if (hit) return;
                        Index3i it = mesh.GetTriangle(tid);
                        var T = new Triangle3d(mesh.GetVertex(it.a), mesh.GetVertex(it.b), mesh.GetVertex(it.c));
                        var tb = new AxisAlignedBox3d(T.V0); tb.Contain(T.V1); tb.Contain(T.V2);
                        if (!touch(tb)) return;
                        for (int k = 0; k < 4 && !hit; ++k)
                            if (ExactTriangleIntersection.Intersects(ref faces[k], ref T)) hit = true;
                        // inside: on the side of each face where its opposite vertex is (Orient3d(face, opposite) = -o)
                        if (!hit && o != 0 && ExactPredicates.Orient3d(b, c, d, T.V0) * o <= 0 && ExactPredicates.Orient3d(a, d, c, T.V0) * o <= 0
                            && ExactPredicates.Orient3d(a, b, d, T.V0) * o <= 0 && ExactPredicates.Orient3d(a, c, b, T.V0) * o <= 0) hit = true;
                    }
                });
                return hit;
            }

            void accept(bool moved)
            {
                inserted++;
                if (sizeCause) sizeSplits++;
                inc("tet_splits");
                if (moved) { inc("sliver_free_choice"); stats.AcceptedRing++; }
                else stats.AcceptedCenter++;
                foreach (int nc in added) { tetQueue.Enqueue((nc, dt.CellStamp(nc))); stats.QueuePushesAccept++; }
            }

            internal long CountBadInside()
            {
                long n = 0;
                var byWrapVertices = new long[5];
                foreach (int c in dt.CellIndices())
                    if (dt.CellLabel(c) == 1 && is_bad(c)) {
                        n++;
                        int k = 0;
                        for (int i = 0; i < 4; ++i) if (dt.CellVertex(c, i) < firstSteiner) k++;
                        byWrapVertices[k]++;
                        int f = 0;
                        for (int i = 0; i < 4; ++i) { int nb = dt.Neighbour(c, i); if (nb < 0 || dt.CellLabel(nb) != 1) f++; }
                        string key = "bad_with_" + f + "_surface_facets";
                        Counts[key] = (Counts.TryGetValue(key, out long x) ? x : 0) + 1;
                    }
                for (int k = 0; k <= 4; ++k) Counts["bad_with_" + k + "_wrap_vertices"] = byWrapVertices[k];
                return n;
            }

            internal TetMesh3 Extract()
            {
                var tm = new TetMesh3();
                var map = new Dictionary<int, int>();
                Func<int, int> vid = (v) => {
                    if (!map.TryGetValue(v, out int id)) { id = tm.Vertices.Count; tm.Vertices.Add(dt.GetVertex(v)); map[v] = id; }
                    return id;
                };
                foreach (int c in dt.CellIndices()) {
                    if (dt.CellLabel(c) != 1) continue;
                    Index4i q = dt.GetCell(c);
                    tm.Tets.Add(new Index4i(vid(q.a), vid(q.b), vid(q.c), vid(q.d)));
                    for (int i = 0; i < 4; ++i) {
                        int n = dt.Neighbour(c, i);
                        if (n >= 0 && dt.CellLabel(n) == 1) continue;
                        Index3i f = dt.FacetVertices(c, i);
                        tm.BoundaryTriangles.Add(new Index3i(vid(f.a), vid(f.b), vid(f.c)));
                    }
                }
                return tm;
            }
        }
    }
}
