// Copyright (c) geometry3Sharp contributors. Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1.0.txt
using System;
using System.Collections.Generic;
using System.Threading;
using g3;

namespace gs
{
    /// <summary>
    /// Feature-preserving mitered (point-to-plane) offsetting and open-sheet thickening based on the explicit
    /// per-element offset polyhedra and exact arrangement/winding-number union framework of Cao et al.
    /// (arXiv:2412.15564 / ACM TOG, SIGGRAPH 2026, "Feature-Preserving Offset Meshing").
    ///
    /// Unlike Euclidean offsetting (<see cref="MeshOffset"/>) or alpha wrapping (<see cref="MeshAlphaWrap"/>),
    /// which round convex edges and corners by a sphere of radius Distance, a mitered offset keeps planar faces
    /// planar and extends convex creases and corners to the exact intersection of the shifted face planes
    /// (clamped by <see cref="MiterLimit"/> to prevent unbounded spikes at acute angles).
    ///
    /// Modes (<see cref="OffsetModes"/>):
    ///   - <see cref="OffsetModes.Outward"/>: outward mitered offset of a closed, positively oriented solid by Distance &gt; 0
    ///     (exact union of the input, per-face outward prisms, convex edge miter wedges, and convex corner polyhedra).
    ///   - <see cref="OffsetModes.Inward"/>: inward mitered inset of a closed, positively oriented solid by Distance &gt; 0
    ///     (exact difference of the input minus inward face prisms, reflex edge miter wedges, and reflex corner polyhedra).
    ///   - <see cref="OffsetModes.DoubleSided"/>: symmetric thickening of an open CAD sheet, shell, or arbitrary triangle
    ///     soup by +/-Distance (total wall thickness 2 * Distance) into a closed, 2-manifold solid with crisp planar faces
    ///     and sharp mitered convex and concave creases.
    ///
    /// Input vertices are welded by exact position so unwelded soups (e.g. STL) are handled identically to welded meshes.
    /// Closed inputs with overlapping or nested same-orientation shells (winding &gt;= 2) are resolved once via exact
    /// self-union before offsetting; negative-winding (inside-out) regions are refused with <see cref="OffsetStatus.InsideOut"/>.
    /// Uncancelled degenerate/sliver triangles are refused with <see cref="OffsetStatus.InvalidInput"/> across all modes.
    /// Scale invariance: the input is processed in a power-of-two normalized frame centered on the triangle bounding box,
    /// so 2^k scalings of the mesh and Distance produce 2^k times the result bit for bit.
    /// Output verification: when <see cref="SafeRounding"/> is true, the boolean runs with strict rounding tied to Distance
    /// (`min(1e-5, 0.05 * Distance / diag)`), every result vertex distance to the input is verified within
    /// `[0.90 * Distance, MiterLimit * sqrt(3) * 1.05 * Distance]` (with DoubleSided flat rim vertices exempted along
    /// open boundary edges), and the returned world-coordinate mesh is verified closed, 2-manifold, positively oriented,
    /// and free of degenerate triangles and crossing self-intersections (exact touching contacts where offset shells meet
    /// are split into manifold pairs and counted in <see cref="Contacts"/>).
    /// Cost: all offset polyhedra enter one exact arrangement. Where Distance exceeds the local thickness of a finely
    /// tessellated sharp feature (eg Inward on a needle-like cone tip), all n polyhedra around it overlap and the time grows
    /// as n^3 (#1806); <see cref="MaxPieces"/> refuses such inputs early with <see cref="OffsetStatus.BudgetExceeded"/>.
    /// Exception: an Inward inset of a convex solid is computed directly, in linear time, as the intersection of its face
    /// planes moved inward by Distance (see "The convex Inward inset" in the source for the proof and the tolerance): a needle cone of 32 slices
    /// takes milliseconds instead of 50 s. The result is the same solid with another triangulation (one face per plane, a fan of triangles); a
    /// non-convex needle stays n^3 (#1806, known general fix: exact intermediate results in the arrangement).
    /// Usage: set the fields, call <see cref="Compute"/>, and read <see cref="Result"/> and <see cref="Status"/>.
    /// <see cref="Compute"/> can be called repeatedly on the same instance after changing parameters.
    /// </summary>
    public class MeshMiteredOffset
    {
        /// <summary> Offset direction / shell mode. </summary>
        public enum OffsetModes
        {
            /// <summary> Outward mitered offset of a closed solid by +Distance. </summary>
            Outward = 0,
            /// <summary> Inward mitered inset of a closed solid by Distance. </summary>
            Inward = 1,
            /// <summary> Symmetric double-sided thickening of an open sheet/shell or soup by +/-Distance (thickness 2 * Distance). </summary>
            DoubleSided = 2
        }

        /// <summary> Result status of <see cref="Compute"/>. </summary>
        public enum OffsetStatus
        {
            /// <summary>
            /// <see cref="Result"/> is set: closed, 2-manifold, positively oriented solid free of crossing self-intersections
            /// and degenerate triangles (when <see cref="SafeRounding"/> is true; exact touching contacts are counted in <see cref="Contacts"/>).
            /// </summary>
            Success = 0,
            /// <summary> Null or empty mesh, all degenerate triangles, uncancelled sliver triangles, unresolvable self-overlapping input, non-finite coordinates, or extent outside [2^-900, 2^900]. </summary>
            InvalidInput = 1,
            /// <summary> Outward or Inward mode was requested on a mesh that is not closed in the winding sense (open or inconsistently oriented). </summary>
            NotClosed = 2,
            /// <summary> Outward or Inward mode was requested on a closed mesh with an inside-out shell. </summary>
            InsideOut = 3,
            /// <summary> Invalid Mode, Distance &lt;= 0 or below world floating-point resolution / outside [1e-12, 1e6/MiterLimit] of extent, MiterLimit outside [1, 1e4], or negative MaxPieces. </summary>
            InvalidParameters = 4,
            /// <summary> Inward inset consumed the entire solid cleanly (empty result); Compute() returns true for it (unlike MeshOffset.Status.Empty) </summary>
            Empty = 5,
            /// <summary> Exact arrangement / boolean, strict safe rounding, or world-coordinate cleanliness verification failed (see <see cref="Error"/>). The offset of a thin blade (at a rim vertex, not on a straight tip; Outward, and Inward and DoubleSided for a thin slit or cavity of that shape: two faces of an edge antiparallel within 1e-4, one of them a patch of nearly coplanar faces, a tip thinner than about 1.8e-6 of its length) fails with the message of <c>ThinBladeRefusal</c> (#2062) where its rim corners cannot be built and the offset has a notch there (the verification of the result finds it). </summary>
            Failed = 6,
            /// <summary> Cancelled via <see cref="Cancellation"/>. </summary>
            Cancelled = 7,
            /// <summary>
            /// <see cref="MaxPieces"/> is positive and the exact boolean of the offset polyhedra would have more pieces than
            /// that (found before its triangulation; <see cref="Error"/> names the predicted count). <see cref="Result"/> is null.
            /// </summary>
            BudgetExceeded = 8
        }

        /// <summary> Input mesh (never modified). Isolated vertices are ignored; coincident vertices are welded by exact position. </summary>
        public DMesh3 Mesh;
        /// <summary> Offset mode (default <see cref="OffsetModes.Outward"/>). </summary>
        public OffsetModes Mode = OffsetModes.Outward;
        /// <summary> Positive offset distance (half-thickness in <see cref="OffsetModes.DoubleSided"/> mode). </summary>
        public double Distance;
        /// <summary>
        /// Maximum miter extrusion ratio relative to <see cref="Distance"/> (must be in [1, 1e4], default 4.0).
        /// Acute convex creases and corners whose exact miter distance exceeds MiterLimit * Distance are bevel-clamped.
        /// </summary>
        public double MiterLimit = 4.0;
        /// <summary> Strict safe rounding and world-coordinate cleanliness verification (default true). </summary>
        public bool SafeRounding = true;
        /// <summary>
        /// Optional budget of the exact boolean of the offset polyhedra: the largest number of arrangement pieces
        /// (<see cref="ExactMeshBoolean.MaxPieces"/>) it takes on. With more, <see cref="Compute"/> stops before the
        /// triangulation and returns <see cref="OffsetStatus.BudgetExceeded"/> (no partial result). 0 (the default): no limit,
        /// the result is the same as without this option. Must not be negative.
        /// The cost of the boolean grows with the pieces. For most inputs they grow about linearly with the triangle count, but
        /// where <see cref="Distance"/> exceeds the local thickness of a finely tessellated sharp feature (an <see cref="OffsetModes.Inward"/>
        /// inset of a needle-like cone tip), every face polyhedron around it overlaps every other and the pieces grow as n^3:
        /// for a cone of radius 1 and tip radius 0.01, inset by 0.05, 8 / 16 / 24 / 32 slices give about 25 thousand / 190
        /// thousand / 640 thousand / 1.5 million pieces and 0.75 / 6 / 21 / 50 s (#1806). A budget of a few hundred thousand
        /// pieces refuses such inputs within about a second.
        /// </summary>
        public long MaxPieces = 0;
        /// <summary> Optional cancellation token propagated through polyhedron generation and <see cref="ExactMeshBoolean"/>, and checked around world-space rounding repair. </summary>
        public CancellationToken Cancellation = CancellationToken.None;

        // (#1806) the convex fast path's constants. All are relative to Distance (d) or to the ulp of the world coordinates, so every one is 2^k invariant.
        // Convexity tolerance tau, the depth by which a vertex may lie on the outer side of a face for the solid still to count as convex:
        //   tau = min(1e-2 d, max(1e-6 d, 64 ulp)), ulp the ulp of the largest world coordinate in the work frame (the rounding of the input's own coordinates).
        // 1e-6 d is the floor for an input at the origin (a rotated box: 1e-16 relative). The ulp term follows the input's precision: rounding to nearest moves a
        // coordinate by at most half an ulp, a vertex by at most sqrt(3)/2 ulp; the plane of a face through three such corners moves at a vertex of the face's
        // diameter L and smallest altitude w by at most (1 + 2 L / w) times that, so a face of L / w up to 36 (the cone of #1806 has 16, a measured 7.3 ulp in the
        // rotated, scale 1e-3, UTM frame: 6.8e-9 at coordinates of 5.6e6) is covered by 64 ulp, a power of two; slenderer faces take the general path, which is never wrong.
        // The convexity test checks every vertex against every face, so the length that matters is not the face's own diameter but the distance from the face to the tested
        // vertex, up to the extent of the patch or the solid: the plane's error grows with that lever arm, and a large gridded patch far from the origin (a UTM terrain top) has
        // an outer distance above 64 ulp and takes the general path, which is slow there but correct.
        // The cap 1e-2 d: Compute accepts Distance down to 1024 ulp, where 64 ulp would be 6 % d, as large as the 5 % of d the rounding repair may move vertices.
        internal const double ConvexInsetToleranceFactor = 1e-6;
        internal const double ConvexInsetUlpMultiplier = 64;
        internal const double ConvexInsetMaxToleranceFactor = 1e-2;
        // vertices of the clipped polytope this close (1e-3 d) are one vertex: the points where n nearly concurrent planes meet scatter by the input's noise, up to 4e-8 of an extent
        internal const double ConvexInsetWeldFactor = 1e-3;
        // an inset is called empty only if it is empty with the planes moved by this much less, 1e-3 d or tau if that is larger (the vertices of the clipped polytope are only
        // as exact as the input's planes are concurrent); between empty and not, the general path decides
        internal const double ConvexInsetEmptyMarginFactor = 1e-3;
        // (#2040) The patch-level cell-graph classification of the exact boolean (ExactMeshBoolean: one exact anchor ray per connected component of the cell graph instead of one
        // winding ray per patch) is on from 2 meshes here (its own default is 3, chosen only so that binary booleans stay untouched at no cost, docs/design/EXACT_MESH_PARTITION.md 2.2:
        // its results are the per-patch classification's bit for bit, 2.2 "bit-identity contract", and its tests run it on two meshes). The offset's boolean always has two meshes (the
        // input and the union of the polyhedra) and tens of thousands of patches on a smooth non-convex solid, where the per-patch rays are half of the time. The patch gate stays at the
        // boolean's own 64: below it the per-patch path is cheaper.
        internal int CellGraphMinMeshes = 2;
        internal int CellGraphMinPatches = 64;
        /// <summary> (tests) set after <see cref="Compute"/>: the exact boolean classified with the cell graph (<see cref="CellGraphMinMeshes"/>), and its number of patches. </summary>
        internal bool UsedCellGraph;
        internal int BooleanPatches;
        /// <summary> (tests) false: the convex fast path of <see cref="OffsetModes.Inward"/> (#1806) is not taken, the general path computes every input. </summary>
        internal bool ConvexInsetEnabled = true;
        /// <summary> (tests) the most face-by-vertex tests (faces times vertices) the convexity test of the fast path makes; a larger input takes the general path. </summary>
        internal long ConvexInsetCheckBudget = 1L << 22;
        /// <summary> (tests) how far, in units of Distance, a vertex may lie on the outer side of a face for the solid still to count as convex (default <see cref="ConvexInsetToleranceFactor"/>, the floor of the tolerance). </summary>
        internal double ConvexInsetTolerance = ConvexInsetToleranceFactor;
        /// <summary> (tests) the ulp multiplier of the convexity tolerance (default <see cref="ConvexInsetUlpMultiplier"/>; 0 with ConvexInsetTolerance 0: the exact test). </summary>
        internal double ConvexInsetUlps = ConvexInsetUlpMultiplier;
        /// <summary> (tests) true: every coplanar patch gets one plane even where it bulges (the flatness test of the fast path is skipped), so that the plane check of the result is what must catch the bulge. </summary>
        internal bool ConvexInsetForcePatchPlanes;
        double convexNoiseWork;      // the ulp of the largest world coordinate in the work frame (set by Compute)
        /// <summary> (tests) set after <see cref="Compute"/>: the result came from the convex fast path. </summary>
        internal bool UsedConvexInset;
        /// <summary> (tests) set after <see cref="Compute"/>: the fast path was tried and its result failed the verification (the general path then ran). </summary>
        internal bool ConvexInsetFellBack;
        /// <summary> (tests) the number of the plane at which the clipping of the fast path reports a numerical failure (not an empty polytope); -1: never. </summary>
        internal int ConvexInsetFailClipAt = -1;
        /// <summary> (tests) called with the fast path's result before its verification; may return another mesh (eg a corrupted one) to exercise the fallback. </summary>
        internal Func<DMesh3, DMesh3> ConvexInsetResultHook;

        /// <summary> Result mesh on <see cref="OffsetStatus.Success"/> (empty mesh on <see cref="OffsetStatus.Empty"/>, null on failure). </summary>
        public DMesh3 Result { get; private set; }
        /// <summary> Status of the last <see cref="Compute"/> call. </summary>
        public OffsetStatus Status { get; private set; } = OffsetStatus.InvalidInput;
        /// <summary> Diagnostic message when <see cref="Status"/> is not <see cref="OffsetStatus.Success"/>. </summary>
        public string Error { get; private set; } = "";
        /// <summary> Number of convex offset polyhedra (face prisms, edge wedges, corner polyhedra) assembled before the exact boolean. </summary>
        public int PolyhedraCount { get; private set; }
        /// <summary> Number of world-coordinate positions with duplicated vertices in <see cref="Result"/> (exact touching contacts). </summary>
        public int Contacts { get; private set; }
        /// <summary> True when <see cref="SafeRounding"/> verified the result free of rounding defects. </summary>
        public bool RoundingClean { get; private set; }

        const double MinExtent = 1.1832913578315177e-271; // 2^-900
        const double MaxExtent = 8.4527124981706439e270;  // 2^900
        const double MinRelativeDistance = 1e-12;
        const double MaxRelativeMiterDistance = 1e6;
        const double MaxMiterLimit = 1e4;
        internal const double CoplanarDotThreshold = 1.0 - 1e-10;

        bool is_cancelled()
        {
            return Cancellation.IsCancellationRequested;
        }

        OffsetStatus fail(OffsetStatus status, string error)
        {
            Result = null;
            Status = status;
            Error = error ?? "";
            return status;
        }

        /// <summary>
        /// Computes the mitered offset or thickened shell. Returns true on Success, and also on Empty (Inward only: the inset consumed the
        /// whole solid, Result is an empty mesh), so Compute() is not Status == Success here. MeshOffset differs: its Empty returns false.
        /// </summary>
        public bool Compute()
        {
            Result = null;
            Status = OffsetStatus.Failed;
            Error = "";
            PolyhedraCount = 0;
            Contacts = 0;
            RoundingClean = false;
            UsedConvexInset = false;
            UsedCellGraph = false;
            BooleanPatches = 0;
            ConvexInsetFellBack = false;

            if (is_cancelled()) {
                fail(OffsetStatus.Cancelled, "cancelled");
                return false;
            }
            if (Mode != OffsetModes.Outward && Mode != OffsetModes.Inward && Mode != OffsetModes.DoubleSided) {
                fail(OffsetStatus.InvalidParameters, "Mode is not a defined OffsetModes value");
                return false;
            }
            if (Mesh == null || Mesh.TriangleCount == 0) {
                fail(OffsetStatus.InvalidInput, "mesh is null or empty");
                return false;
            }
            if (!MathUtil.IsFinite(Distance) || !(Distance > 0)) {
                fail(OffsetStatus.InvalidParameters, "Distance must be finite and positive");
                return false;
            }
            if (!MathUtil.IsFinite(MiterLimit) || !(MiterLimit >= 1.0) || MiterLimit > MaxMiterLimit) {
                fail(OffsetStatus.InvalidParameters, "MiterLimit must be finite and in [1, 1e4]");
                return false;
            }
            if (MaxPieces < 0) {
                fail(OffsetStatus.InvalidParameters, "MaxPieces must not be negative");
                return false;
            }

            // Collect non-degenerate triangles welded by exact position (so unwelded STL soups work identically).
            // Skip coincident-vertex triangles BEFORE updating box so stray degenerate points cannot inflate extent.
            AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
            var posToIdx = new Dictionary<Vector3d, int>();
            var vertsOrig = new List<Vector3d>();
            var tris = new List<Index3i>(Mesh.TriangleCount);
            foreach (int tid in Mesh.TriangleIndices()) {
                Index3i t = Mesh.GetTriangle(tid);
                Vector3d a = Mesh.GetVertex(t.a), b = Mesh.GetVertex(t.b), c = Mesh.GetVertex(t.c);
                if (!a.IsFinite || !b.IsFinite || !c.IsFinite) {
                    fail(OffsetStatus.InvalidInput, "mesh contains non-finite vertex coordinates");
                    return false;
                }
                if (a == b || b == c || c == a)
                    continue;
                int ia = map_vert_pos(a, posToIdx, vertsOrig, ref box);
                int ib = map_vert_pos(b, posToIdx, vertsOrig, ref box);
                int ic = map_vert_pos(c, posToIdx, vertsOrig, ref box);
                tris.Add(new Index3i(ia, ib, ic));
            }
            if (tris.Count == 0) {
                fail(OffsetStatus.InvalidInput, "mesh has no non-degenerate triangles");
                return false;
            }

            double extent = Math.Max(box.Width, Math.Max(box.Height, box.Depth));
            if (!MathUtil.IsFinite(extent) || extent < MinExtent || extent > MaxExtent) {
                fail(OffsetStatus.InvalidInput, "mesh extent is zero or outside supported range [2^-900, 2^900]");
                return false;
            }

            // Reject offsets below floating-point resolution at world coordinates (e.g. sub-ulp Distance at UTM origin)
            // so unscaling can never silently quantize the offset back to zero.
            double maxCoord = max_abs_coord(box);
            if (maxCoord > 0 && MathUtil.IsFinite(maxCoord)) {
                double minWorldOffset = ExactPoint3.ScaleB(1.0, pow2_exp(maxCoord) - 42); // 1024 * ulp(maxCoord)
                if (Distance < minWorldOffset) {
                    fail(OffsetStatus.InvalidParameters, "Distance is below floating-point resolution at mesh world coordinates");
                    return false;
                }
            }

            // Normalize by a power of two centered on box midpoint for exact 2^k scale invariance and UTM accuracy.
            int scaleExp = pow2_exp(extent);
            convexNoiseWork = maxCoord > 0 && MathUtil.IsFinite(maxCoord) ? ExactPoint3.ScaleB(ExactPoint3.ScaleB(1.0, pow2_exp(maxCoord) - 52), -scaleExp) : 0;     // ulp(maxCoord) in the work frame
            Vector3d origin = new Vector3d(
                0.5 * box.Min.x + 0.5 * box.Max.x,
                0.5 * box.Min.y + 0.5 * box.Max.y,
                0.5 * box.Min.z + 0.5 * box.Max.z);
            if (!origin.IsFinite) {
                fail(OffsetStatus.InvalidInput, "mesh center is not finite");
                return false;
            }
            double dWork = ExactPoint3.ScaleB(Distance, -scaleExp);
            if (!MathUtil.IsFinite(dWork) || !(dWork >= MinRelativeDistance) || dWork * MiterLimit > MaxRelativeMiterDistance) {
                fail(OffsetStatus.InvalidParameters, "Distance is outside supported working scale relative to mesh extent");
                return false;
            }

            int nv = vertsOrig.Count;
            var workVerts = new Vector3d[nv];
            for (int i = 0; i < nv; ++i)
                workVerts[i] = scale_vec(vertsOrig[i] - origin, -scaleExp);

            if (!compute_in_work_frame(workVerts, tris, dWork, resolvedSelfOverlap: false,
                out DMesh3 res, out bool booleanRoundingClean, out DMesh3 refWorkMesh, out List<(Vector3d a, Vector3d b)> refBoundaryEdges))
                return false;

            if (res == null || res.TriangleCount == 0) {
                if (Mode == OffsetModes.Inward) {
                    Result = new DMesh3();
                    Status = OffsetStatus.Empty;
                    RoundingClean = SafeRounding && booleanRoundingClean;
                    return true;
                }
                fail(OffsetStatus.Failed, "exact boolean returned an empty mesh");
                return false;
            }

            // 5. Cleanliness verification & unscaling.
            //    - When origin == 0, unscaling is an exact power-of-two ScaleB: verify in normalized coordinates so
            //      extreme scales in [2^-900, 2^900] never underflow/overflow volume/area inside NotCleanReason.
            //    - When origin != 0 (e.g. UTM), record exact pre-unscale point IDs so newly snapped UTM false contacts
            //      are caught and repaired with SharedPositionsTouch = true and strict tolerances.
            if (origin == Vector3d.Zero) {
                if (SafeRounding) {
                    string reason = MeshRobustRepair.NotCleanReason(res, checkSelfIntersections: true);
                    bool pureContacts = is_pure_contacts_only(res, reason);
                    if (reason != "" && !pureContacts) {
                        fail(OffsetStatus.Failed, "output failed cleanliness verification: " + reason);
                        return false;
                    }
                    Contacts = count_contacts(res);
                    RoundingClean = booleanRoundingClean && (reason == "" || pureContacts);
                } else {
                    Contacts = count_contacts(res);
                    RoundingClean = false;
                }
                if (!unscale_mesh(res, origin, scaleExp)) {
                    fail(OffsetStatus.Failed, "unscaled coordinates overflowed double range");
                    return false;
                }
            } else {
                Dictionary<int, int> prePointIds = null;
                if (SafeRounding)
                    prePointIds = build_point_ids(res);

                if (!unscale_mesh(res, origin, scaleExp)) {
                    fail(OffsetStatus.Failed, "unscaled coordinates overflowed double range");
                    return false;
                }

                if (SafeRounding) {
                    // When world coordinates exceed [2^-100, 2^100], check cleanliness on an exponent-shifted copy
                    // so clean meshes are never mutated in-place (avoiding subnormal underflow on near-zero orthogonal axes).
                    int checkShift = extreme_world_shift(res);
                    DMesh3 checkMesh = checkShift != 0 ? new DMesh3(res) : res;
                    if (checkShift != 0 && !scale_mesh_inplace(checkMesh, -checkShift)) {
                        fail(OffsetStatus.Failed, "world-coordinate cleanliness check shift overflowed double range");
                        return false;
                    }

                    bool hasNewFalseContact = has_new_false_contact(res, prePointIds);
                    string reason = MeshRobustRepair.NotCleanReason(checkMesh, checkSelfIntersections: true);
                    bool pureContacts = !hasNewFalseContact && is_pure_contacts_only(checkMesh, reason);
                    bool worldRepairOk = true;
                    bool didWorldRepair = false;

                    if (hasNewFalseContact || (reason != "" && !pureContacts)) {
                        if (is_cancelled()) {
                            fail(OffsetStatus.Cancelled, "cancelled before world-coordinate rounding repair");
                            return false;
                        }
                        double dCheck = checkShift != 0 ? ExactPoint3.ScaleB(Distance, -checkShift) : Distance;
                        double checkDiag = safe_diag(checkMesh.CachedBounds);
                        double worldMaxDisp = Math.Min(1e-5, 0.05 * dCheck / Math.Max(1e-300, checkDiag));
                        var repair = new MeshRoundingRepair(checkMesh) {
                            SharedPositionsTouch = true,
                            UlpFactor = 0,
                            AbsoluteTolerance = 0,
                            MaxDisplacement = worldMaxDisp,
                            PointIdF = vid => prePointIds.TryGetValue(vid, out int pid) ? pid : -1
                        };
                        worldRepairOk = repair.Apply();
                        didWorldRepair = true;
                        if (is_cancelled()) {
                            fail(OffsetStatus.Cancelled, "cancelled during world-coordinate rounding repair");
                            return false;
                        }
                        reason = checkMesh.TriangleCount > 0 ? MeshRobustRepair.NotCleanReason(checkMesh, checkSelfIntersections: true) : "";
                        pureContacts = is_pure_contacts_only(checkMesh, reason);
                    }

                    if (didWorldRepair && checkShift != 0) {
                        if (!scale_mesh_inplace(checkMesh, checkShift)) {
                            fail(OffsetStatus.Failed, "world-coordinate rounding repair overflowed double range");
                            return false;
                        }
                        res = checkMesh;
                    }

                    if (res.TriangleCount == 0) {
                        if (Mode == OffsetModes.Inward && worldRepairOk) {
                            Result = new DMesh3();
                            Status = OffsetStatus.Empty;
                            RoundingClean = booleanRoundingClean;       // (as the other Empty path; it was true whatever the boolean's rounding, #1786)
                            return true;
                        }
                        fail(OffsetStatus.Failed, "rounding repair left an empty mesh");
                        return false;
                    }
                    if (!worldRepairOk || (reason != "" && !pureContacts)) {
                        fail(OffsetStatus.Failed, "output failed world-coordinate cleanliness verification: " + (reason != "" ? reason : "rounding repair left defects"));
                        return false;
                    }
                    if (didWorldRepair) {
                        // Re-verify vertex distances in normalized work frame after world-coordinate repair moved vertices.
                        DMesh3 resWork = new DMesh3(res);
                        foreach (int vid in resWork.VertexIndices())
                            resWork.SetVertex(vid, scale_vec(resWork.GetVertex(vid) - origin, -scaleExp));
                        if (!verify_result_distances(resWork, refWorkMesh, refBoundaryEdges, dWork))
                            return false;
                    }
                    Contacts = count_contacts(res);
                    RoundingClean = booleanRoundingClean && worldRepairOk && (reason == "" || pureContacts);
                } else {
                    Contacts = count_contacts(res);
                    RoundingClean = false;
                }
            }

            Result = res;
            Status = OffsetStatus.Success;
            return true;
        }

        bool compute_in_work_frame(Vector3d[] workVerts, List<Index3i> tris, double dWork, bool resolvedSelfOverlap,
            out DMesh3 res, out bool booleanRoundingClean, out DMesh3 refWorkMesh, out List<(Vector3d a, Vector3d b)> refBoundaryEdges)
        {
            res = null;
            booleanRoundingClean = false;
            refWorkMesh = null;
            refBoundaryEdges = null;

            int nv = workVerts.Length;
            int nt = tris.Count;
            bool doPos = Mode == OffsetModes.Outward || Mode == OffsetModes.DoubleSided;
            bool doNeg = Mode == OffsetModes.Inward || Mode == OffsetModes.DoubleSided;

            // Validate triangles against collinearity/slivers and exact prism orientation before building topology.
            // Rescale edge vectors by a power of two per triangle so tiny valid components do not underflow.
            var faceValid = new bool[nt];
            var faceNormal = new Vector3d[nt];
            int validFaces = 0;
            for (int t = 0; t < nt; ++t) {
                Index3i f = tris[t];
                Vector3d a = workVerts[f.a], b = workVerts[f.b], c = workVerts[f.c];
                Vector3d e1 = b - a, e2 = c - a, e3 = c - b;
                double maxEdgeComp = Math.Max(max_abs(e1), Math.Max(max_abs(e2), max_abs(e3)));
                if (!(maxEdgeComp > 0)) continue;
                int eExp = pow2_exp(maxEdgeComp);
                Vector3d se1 = scale_vec(e1, -eExp), se2 = scale_vec(e2, -eExp), se3 = scale_vec(e3, -eExp);
                double maxEdgeSq = Math.Max(se1.LengthSquared, Math.Max(se2.LengthSquared, se3.LengthSquared));
                Vector3d n = se1.Cross(se2);
                double len = n.Length;
                if (!MathUtil.IsFinite(len) || !(len > 1e-12 * maxEdgeSq))
                    continue;
                Vector3d unitN = n / len;
                Vector3d off = dWork * unitN;
                if (doPos && ExactPredicates.Orient3d(a, b, c, a + off) <= 0)
                    continue;
                if (doNeg && ExactPredicates.Orient3d(a - off, b - off, c - off, a) <= 0)
                    continue;
                faceNormal[t] = unitN;
                faceValid[t] = true;
                validFaces++;
            }
            if (validFaces == 0) {
                fail(OffsetStatus.InvalidInput, "all triangles are degenerate or too thin for the requested offset");
                return false;
            }

            // For DoubleSided thickening, consistently orient each edge-connected manifold sheet component over
            // valid triangles only so slivers cannot block orientation propagation across creases.
            if (Mode == OffsetModes.DoubleSided)
                orient_manifold_components_deterministically(tris, faceValid, faceNormal);

            // Build workMesh preserving ALL triangles (duplicating vertices on non-manifold edges or >32,766 valence
            // so DMesh3.AppendTriangle never silently drops triangles; ExactMeshBoolean welds by exact position).
            var workMesh = new DMesh3();
            for (int i = 0; i < nv; ++i) workMesh.AppendVertex(workVerts[i]);
            for (int i = 0; i < nt; ++i)
                append_triangle_preserve_all(workMesh, workVerts, tris[i]);

            if (Mode == OffsetModes.Outward || Mode == OffsetModes.Inward) {
                if (!ExactMeshBoolean.IsWindingClosed(workMesh)) {
                    fail(OffsetStatus.NotClosed, "Outward and Inward modes require a mesh closed in the winding sense");
                    return false;
                }
                double vol = anchored_signed_volume(workVerts, tris);
                if (vol < 0) {
                    fail(OffsetStatus.InsideOut, "closed mesh has negative signed volume");
                    return false;
                }
            }

            // Build undirected edge adjacency over valid triangles (deterministic ascending triangle order).
            var edgeInc = new Dictionary<long, List<HalfEdgeInc>>();
            var vertTris = new List<int>[nv];
            for (int i = 0; i < nv; ++i) vertTris[i] = new List<int>();
            for (int t = 0; t < nt; ++t) {
                if (!faceValid[t]) continue;
                Index3i f = tris[t];
                vertTris[f.a].Add(t);
                vertTris[f.b].Add(t);
                vertTris[f.c].Add(t);
                add_edge_inc(edgeInc, f.a, f.b, f.c, t);
                add_edge_inc(edgeInc, f.b, f.c, f.a, t);
                add_edge_inc(edgeInc, f.c, f.a, f.b, t);
            }

            var edgeKeys = new List<long>(edgeInc.Keys);
            edgeKeys.Sort();

            // In Outward/Inward modes, if degenerate/sliver triangles were filtered out, verify that:
            //   (a) remaining valid faces are still winding-balanced (no broken edge adjacency), AND
            //   (b) all filtered invalid faces cancel in exact opposite-winding pairs (no broken crease or closed sliver shell).
            if ((Mode == OffsetModes.Outward || Mode == OffsetModes.Inward) && validFaces < nt) {
                if (!edges_are_winding_balanced(edgeKeys, edgeInc) || has_uncancelled_invalid_faces(tris, faceValid)) {
                    fail(OffsetStatus.InvalidInput, "closed mesh contains degenerate or sliver triangles that break surface adjacency or drop a component");
                    return false;
                }
            }

            // In DoubleSided mode, refuse any uncancelled degenerate/sliver triangle (adjacent, bowtie-connected, or disjoint;
            // isolated coincident-vertex triangles were already skipped during input collection).
            if (Mode == OffsetModes.DoubleSided && validFaces < nt) {
                if (has_uncancelled_invalid_faces(tris, faceValid)) {
                    fail(OffsetStatus.InvalidInput, "open sheet contains uncancelled degenerate or sliver triangles");
                    return false;
                }
            }

            // Canonicalize face normals across coplanar consistently-oriented manifold patches so rotated flat quads
            // share bit-identical offset planes and exact diagonal walls (avoiding 1-ulp coplanar normal drift).
            var patchId = canonicalize_coplanar_normals(nt, workVerts, tris, faceValid, faceNormal, edgeKeys, edgeInc);
            // the number of faces of the patch of each face (once, O(faces); #2062)
            var patchFaces = patch_face_counts(patchId);

            // #1806: the Inward inset of an exactly convex solid is a convex polytope, computed directly; the general path below would build n
            // overlapping prisms and an arrangement that grows as n^3 at a needle tip.
            if (Mode == OffsetModes.Inward && ConvexInsetEnabled && validFaces == nt
                && try_convex_inset(workVerts, tris, faceNormal, patchId, edgeKeys, edgeInc, vertTris, workMesh, dWork, out DMesh3 convexRes, out bool convexEmpty)) {
                UsedConvexInset = true;
                PolyhedraCount = nt;
                res = convexEmpty ? null : convexRes;
                booleanRoundingClean = true;
                refWorkMesh = workMesh;
                refBoundaryEdges = null;
                return true;
            }

            // Pre-build vertex umbrella links & boundary rim edges BEFORE emitting edge wedges so asymmetric convex
            // edge wedges can clip against adjacent endpoint faces (preventing protrusions on hip roofs / asymmetric vertices).
            var vertTriAdj = new Dictionary<long, List<int>>();
            var vertBoundaryEdges = Mode == OffsetModes.DoubleSided ? new List<(int tri, int otherVert, int oppVert)>[nv] : null;
            var boundaryEdgeSegs = Mode == OffsetModes.DoubleSided ? new List<(Vector3d a, Vector3d b)>() : null;
            var nonManifoldSectors = new List<NonManifoldSector>();

            foreach (long key in edgeKeys) {
                var inc = edgeInc[key];
                if (inc.Count == 1 && vertBoundaryEdges != null) {
                    var e = inc[0];
                    add_boundary_edge(vertBoundaryEdges, e.u, e.tri, e.v, e.opp);
                    add_boundary_edge(vertBoundaryEdges, e.v, e.tri, e.u, e.opp);
                    boundaryEdgeSegs.Add((workVerts[e.u], workVerts[e.v]));
                } else if (inc.Count == 2) {
                    var e0 = inc[0];
                    var e1 = inc[1];
                    if (e0.u == e1.v && e0.v == e1.u) {
                        link_umbrella_tris(vertTriAdj, e0.u, e0.tri, e1.tri);
                        link_umbrella_tris(vertTriAdj, e0.v, e0.tri, e1.tri);
                    }
                } else if (inc.Count >= 4 && (inc.Count % 2) == 0) {
                    int uRef = inc[0].u < inc[0].v ? inc[0].u : inc[0].v;
                    int vRef = inc[0].u < inc[0].v ? inc[0].v : inc[0].u;
                    collect_nonmanifold_sectors(workVerts, faceNormal, uRef, vRef, inc, vertTriAdj, nonManifoldSectors);
                }
            }

            // Partition each vertex into edge-connected umbrellas and map (v, tri) -> umbrella index.
            var vertUmbrellas = new List<List<int>>[nv];
            var vertTriToUmb = new Dictionary<long, int>();
            for (int v = 0; v < nv; ++v) {
                if (vertTris[v].Count == 0) continue;
                var umbs = partition_vertex_umbrellas(v, vertTris[v], vertTriAdj);
                vertUmbrellas[v] = umbs;
                for (int ui = 0; ui < umbs.Count; ++ui) {
                    var umb = umbs[ui];
                    for (int j = 0; j < umb.Count; ++j)
                        vertTriToUmb[vt_key(v, umb[j])] = ui;
                }
            }

            var combined = new DMesh3();
            int polyCount = 0;

            // 1. Per-triangle offset prisms with canonical per-edge diagonals so shared walls cancel exactly.
            for (int t = 0; t < nt; ++t) {
                if (is_cancelled()) { fail(OffsetStatus.Cancelled, "cancelled"); return false; }
                if (!faceValid[t]) continue;
                Index3i f = tris[t];
                Vector3d a = workVerts[f.a], b = workVerts[f.b], c = workVerts[f.c];
                Vector3d off = dWork * faceNormal[t];
                if (doPos) {
                    if (!append_prism(combined, a, b, c, a + off, b + off, c + off, f.a, f.b, f.c)) {
                        fail(OffsetStatus.Failed, "failed to emit outward offset prism for a valid face");
                        return false;
                    }
                    polyCount++;
                }
                if (doNeg) {
                    if (!append_prism(combined, a - off, b - off, c - off, a, b, c, f.a, f.b, f.c)) {
                        fail(OffsetStatus.Failed, "failed to emit inward offset prism for a valid face");
                        return false;
                    }
                    polyCount++;
                }
            }

            var vertPosConvexEdges = doPos ? new List<ConvexEdgeInfo>[nv] : null;
            var vertNegConvexEdges = doNeg ? new List<ConvexEdgeInfo>[nv] : null;

            // 2a. Manifold convex edge wedges (clipped against endpoint umbrella faces if an asymmetric corner would protrude).
            foreach (long key in edgeKeys) {
                if (is_cancelled()) { fail(OffsetStatus.Cancelled, "cancelled"); return false; }
                var inc = edgeInc[key];
                if (inc.Count != 2)
                    continue;
                var e0 = inc[0];
                var e1 = inc[1];
                if (!(e0.u == e1.v && e0.v == e1.u))
                    continue;
                if (patchId[e0.tri] == patchId[e1.tri])
                    continue;

                Vector3d pa = workVerts[e0.u], pb = workVerts[e0.v], pc0 = workVerts[e0.opp], pc1 = workVerts[e1.opp];
                int orient = ExactPredicates.Orient3d(pa, pb, pc0, pc1);
                if (orient == 0) {
                    // Exact 180-degree razor fold (opposing coplanar faces sharing a crease edge).
                    if (faceNormal[e0.tri].Dot(faceNormal[e1.tri]) < -0.5) {
                        if (doPos && emit_edge_wedge(combined, pa, pb, e0.u, e0.v, pc0, faceNormal[e0.tri], faceNormal[e1.tri],
                            dWork, MiterLimit, isNegSide: false, e0.tri, e1.tri, vertUmbrellas, vertTriToUmb, faceNormal, out var bevelPos)) {
                            polyCount++;
                            record_vertex_convex_edge(vertPosConvexEdges, e0.u, e0.v, e0.tri, e1.tri, bevelPos, partnerNormal: null);
                        } else if (!doPos && doNeg && emit_edge_wedge(combined, pb, pa, e0.v, e0.u, pc0, -faceNormal[e0.tri], -faceNormal[e1.tri],
                            dWork, MiterLimit, isNegSide: true, e0.tri, e1.tri, vertUmbrellas, vertTriToUmb, faceNormal, out var bevelNeg)) {
                            polyCount++;
                            record_vertex_convex_edge(vertNegConvexEdges, e0.u, e0.v, e0.tri, e1.tri, bevelNeg, partnerNormal: null);
                        }
                    }
                    continue;
                }

                if (orient < 0 && doPos) {
                    if (emit_edge_wedge(combined, pa, pb, e0.u, e0.v, pc0, faceNormal[e0.tri], faceNormal[e1.tri],
                        dWork, MiterLimit, isNegSide: false, e0.tri, e1.tri, vertUmbrellas, vertTriToUmb, faceNormal, out var bevelPlane)) {
                        polyCount++;
                        record_vertex_convex_edge(vertPosConvexEdges, e0.u, e0.v, e0.tri, e1.tri, bevelPlane, partnerNormal: null);
                    }
                } else if (orient > 0 && doNeg) {
                    if (emit_edge_wedge(combined, pb, pa, e0.v, e0.u, pc0, -faceNormal[e0.tri], -faceNormal[e1.tri],
                        dWork, MiterLimit, isNegSide: true, e0.tri, e1.tri, vertUmbrellas, vertTriToUmb, faceNormal, out var bevelPlane)) {
                        polyCount++;
                        record_vertex_convex_edge(vertNegConvexEdges, e0.u, e0.v, e0.tri, e1.tri, bevelPlane, partnerNormal: null);
                    }
                }
            }

            // 2b. Non-manifold edge sectors: > pi interior on -n (Inward), > pi exterior on +n (DoubleSided), and in Outward mode the material sectors < pi, each the
            // convex edge of its own solid (#1956: the union of the offsets of the solids; no wedge across a gap between two solids).
            for (int si = 0; si < nonManifoldSectors.Count; ++si) {
                if (is_cancelled()) { fail(OffsetStatus.Cancelled, "cancelled"); return false; }
                var s = nonManifoldSectors[si];
                if (patchId[s.triA] == patchId[s.triB])
                    continue;
                if (s.ownConvex) {
                    // Outward: the offset of the input is the union of the offsets of its solids (also where solids touch along an edge): each
                    // material sector of less than pi has the miter wedge of its own two faces, as a manifold convex edge
                    if (Mode == OffsetModes.Outward && doPos
                        && emit_edge_wedge(combined, workVerts[s.uRef], workVerts[s.vRef], s.uRef, s.vRef, workVerts[s.oppA],
                            faceNormal[s.triA], faceNormal[s.triB], dWork, MiterLimit, isNegSide: false, s.triA, s.triB,
                            vertUmbrellas, vertTriToUmb, faceNormal, out var ownBevel)) {
                        polyCount++;
                        record_vertex_convex_edge(vertPosConvexEdges, s.uRef, s.vRef, s.triA, s.triB, ownBevel, partnerNormal: null);
                    }
                    continue;
                }
                // (Outward: no wedge across the gap between two solids, that is the offset of the solids merged, not their union)
                if (s.isExterior && doPos && Mode != OffsetModes.Outward) {
                    if (emit_edge_wedge(combined, workVerts[s.uRef], workVerts[s.vRef], s.uRef, s.vRef, workVerts[s.oppA],
                        faceNormal[s.triA], faceNormal[s.triB], dWork, MiterLimit, isNegSide: false, s.triA, s.triB,
                        vertUmbrellas, vertTriToUmb, faceNormal, out var bevelPlane)) {
                        polyCount++;
                        // Record partner face normals so neither touching shell's corner overshoots the cross-shell wedge.
                        record_vertex_convex_edge(vertPosConvexEdges, s.uRef, s.vRef, s.triA, s.triB, bevelPlane,
                            partnerNormal: (faceNormal[s.triA], faceNormal[s.triB]));
                    }
                } else if (!s.isExterior && doNeg) {
                    if (emit_edge_wedge(combined, workVerts[s.vRef], workVerts[s.uRef], s.vRef, s.uRef, workVerts[s.oppA],
                        -faceNormal[s.triA], -faceNormal[s.triB], dWork, MiterLimit, isNegSide: true, s.triA, s.triB,
                        vertUmbrellas, vertTriToUmb, faceNormal, out var bevelPlane)) {
                        polyCount++;
                        record_vertex_convex_edge(vertNegConvexEdges, s.uRef, s.vRef, s.triA, s.triB, bevelPlane,
                            partnerNormal: (-faceNormal[s.triA], -faceNormal[s.triB]));
                    }
                }
            }

            thinRimCornerLost = false;
            // 3. Per-(vertex, umbrella) mitered convex corner polyhedra via exact indexed half-space clipping.
            for (int v = 0; v < nv; ++v) {
                if (is_cancelled()) { fail(OffsetStatus.Cancelled, "cancelled"); return false; }
                var umbrellas = vertUmbrellas[v];
                if (umbrellas == null)
                    continue;

                var bndAtV = vertBoundaryEdges != null ? vertBoundaryEdges[v] : null;
                for (int u = 0; u < umbrellas.Count; ++u) {
                    var umb = umbrellas[u];
                    if (umb.Count < 3)
                        continue;

                    var umbSet = new HashSet<int>(umb);
                    if (doPos && collect_umbrella_convex_edges(vertPosConvexEdges[v], umbSet, out var posExtraPlanes) >= 2) {
                        if (emit_vertex_corner_clipped(combined, v, umb, umbSet, workVerts, tris, faceNormal, +1.0,
                            posExtraPlanes, bndAtV, dWork, MiterLimit))
                            polyCount++;
                        else if (thin_rim_corner_lost(vertPosConvexEdges[v], v, umbSet, workVerts, faceNormal, patchFaces))
                            thinRimCornerLost = true;
                    }
                    if (doNeg && collect_umbrella_convex_edges(vertNegConvexEdges[v], umbSet, out var negExtraPlanes) >= 2) {
                        if (emit_vertex_corner_clipped(combined, v, umb, umbSet, workVerts, tris, faceNormal, -1.0,
                            negExtraPlanes, bndAtV, dWork, MiterLimit))
                            polyCount++;
                        else if (thin_rim_corner_lost(vertNegConvexEdges[v], v, umbSet, workVerts, faceNormal, patchFaces))
                            thinRimCornerLost = true;
                    }
                }
            }

            PolyhedraCount = polyCount;
            if (combined.TriangleCount == 0) {
                fail(OffsetStatus.Failed, "no valid offset polyhedra were produced");
                return false;
            }

            // Tie SafeRounding's maximum displacement to dWork (<= 5% of dWork, capped at default 1e-5 of diagonal)
            // so rounding repair at small d can never move the surface by multiples of d.
            AxisAlignedBox3d boolBounds = combined.CachedBounds;
            if (Mode != OffsetModes.DoubleSided)
                boolBounds.Contain(workMesh.CachedBounds);
            double diagWork = safe_diag(boolBounds);
            double roundingMaxDisp = Math.Min(1e-5, 0.05 * dWork / Math.Max(1.0, diagWork));

            // 4. Exact arrangement + winding-number boolean via ExactMeshBoolean.
            ExactMeshBoolean booleanOp;
            if (Mode == OffsetModes.Outward) {
                booleanOp = new ExactMeshBoolean(workMesh, combined, ExactMeshBoolean.Operations.Union) {
                    SafeRounding = SafeRounding,
                    StrictRounding = SafeRounding,
                    RoundingMaxDisplacement = roundingMaxDisp,
                    AllowOpenMeshes = false,
                    CountInsideOutCells = true,
                    MaxPieces = MaxPieces,
                    CellGraphMinMeshes = CellGraphMinMeshes,
                    CellGraphMinPatches = CellGraphMinPatches,
                    Cancellation = Cancellation
                };
            } else if (Mode == OffsetModes.Inward) {
                booleanOp = new ExactMeshBoolean(workMesh, combined, ExactMeshBoolean.Operations.Difference) {
                    SafeRounding = SafeRounding,
                    StrictRounding = SafeRounding,
                    RoundingMaxDisplacement = roundingMaxDisp,
                    AllowOpenMeshes = false,
                    CountInsideOutCells = true,
                    MaxPieces = MaxPieces,
                    CellGraphMinMeshes = CellGraphMinMeshes,
                    CellGraphMinPatches = CellGraphMinPatches,
                    Cancellation = Cancellation
                };
            } else {
                booleanOp = new ExactMeshBoolean(combined, new DMesh3(), ExactMeshBoolean.Operations.Union) {
                    SafeRounding = SafeRounding,
                    StrictRounding = SafeRounding,
                    RoundingMaxDisplacement = roundingMaxDisp,
                    AllowOpenMeshes = false,
                    MaxPieces = MaxPieces,
                    CellGraphMinMeshes = CellGraphMinMeshes,
                    CellGraphMinPatches = CellGraphMinPatches,
                    Cancellation = Cancellation
                };
            }

            bool booleanOk = booleanOp.Compute();
            UsedCellGraph = booleanOp.UsedCellGraph;
            BooleanPatches = booleanOp.Patches;
            if (!booleanOk && booleanOp.Status == ExactMeshBoolean.BooleanStatus.Cancelled) {
                fail(OffsetStatus.Cancelled, "cancelled during exact boolean");
                return false;
            }
            if (!booleanOk && booleanOp.Status == ExactMeshBoolean.BooleanStatus.BudgetExceeded) {
                fail(OffsetStatus.BudgetExceeded, "the exact boolean of the offset polyhedra would have "
                    + (booleanOp.Counts.TryGetValue("predicted_pieces", out long predicted) ? predicted.ToString(System.Globalization.CultureInfo.InvariantCulture) : "more")
                    + " pieces, more than MaxPieces = " + MaxPieces.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return false;
            }

            if ((Mode == OffsetModes.Outward || Mode == OffsetModes.Inward)
                && ((booleanOp.InsideOutCellsOfInput != null && booleanOp.InsideOutCellsOfInput[0] > 0)
                    || booleanOp.InsideOutUndecided > 0)) {
                fail(OffsetStatus.InsideOut, "closed input mesh contains an inside-out shell");
                return false;
            }

            // If a closed input has winding outside {0, 1}:
            //   1) First check whether any cell has negative winding (e.g. a partially overlapping reversed shell
            //      or two coincident reversed shells whose parity is even): always refuse as InsideOut.
            //   2) Otherwise all non-zero cells have winding >= 1 (overlapping or nested same-orientation shells):
            //      resolve once via exact self-union (cells with winding >= 1 become the solid) and re-offset.
            if ((Mode == OffsetModes.Inward || Mode == OffsetModes.Outward)
                && booleanOp.WindingOutsideZeroOneOfInput != null
                && booleanOp.WindingOutsideZeroOneOfInput[0]) {
                if (resolvedSelfOverlap) {
                    fail(OffsetStatus.InvalidInput, "closed input mesh still contains cells with winding number above 1 after self-union");
                    return false;
                }
                var negCheck = new ExactMeshBoolean(new[] { workMesh, new DMesh3() }, w => w[0] < 0) {
                    SafeRounding = false,
                    AllowOpenMeshes = false,
                    Cancellation = Cancellation
                };
                if (!negCheck.Compute()) {
                    if (negCheck.Status == ExactMeshBoolean.BooleanStatus.Cancelled) {
                        fail(OffsetStatus.Cancelled, "cancelled during negative-winding check");
                        return false;
                    }
                    fail(OffsetStatus.InvalidInput, "failed to verify winding sign of closed input (" + negCheck.Status + "): " + negCheck.Error);
                    return false;
                }
                if (negCheck.Result != null && negCheck.Result.TriangleCount > 0) {
                    fail(OffsetStatus.InsideOut, "closed input mesh contains a negative-winding (inside-out) region");
                    return false;
                }

                var selfUnion = new ExactMeshBoolean(workMesh, new DMesh3(), ExactMeshBoolean.Operations.Union) {
                    SafeRounding = SafeRounding,
                    StrictRounding = SafeRounding,
                    RoundingMaxDisplacement = roundingMaxDisp,
                    AllowOpenMeshes = false,
                    CountInsideOutCells = true,
                    Cancellation = Cancellation
                };
                if (!selfUnion.Compute()) {
                    if (selfUnion.Status == ExactMeshBoolean.BooleanStatus.Cancelled) {
                        fail(OffsetStatus.Cancelled, "cancelled during self-overlap resolution");
                        return false;
                    }
                    fail(OffsetStatus.InvalidInput, "failed to resolve self-overlapping closed input (" + selfUnion.Status + "): " + selfUnion.Error);
                    return false;
                }
                if ((selfUnion.InsideOutCellsOfInput != null && selfUnion.InsideOutCellsOfInput[0] > 0)
                    || selfUnion.InsideOutUndecided > 0) {
                    fail(OffsetStatus.InsideOut, "closed input mesh contains an inside-out shell");
                    return false;
                }
                if (selfUnion.Result == null || selfUnion.Result.TriangleCount == 0) {
                    fail(OffsetStatus.InvalidInput, "self-union of closed input produced an empty mesh");
                    return false;
                }
                extract_welded_work_mesh(selfUnion.Result, out Vector3d[] resolvedVerts, out List<Index3i> resolvedTris);
                if (resolvedTris.Count == 0) {
                    fail(OffsetStatus.InvalidInput, "self-union of closed input produced no valid triangles");
                    return false;
                }
                return compute_in_work_frame(resolvedVerts, resolvedTris, dWork, resolvedSelfOverlap: true,
                    out res, out booleanRoundingClean, out refWorkMesh, out refBoundaryEdges);
            }

            if (!booleanOk) {
                fail(OffsetStatus.Failed, "exact boolean failed (" + booleanOp.Status + "): " + booleanOp.Error);
                return false;
            }

            res = booleanOp.Result;
            booleanRoundingClean = booleanOp.RoundingClean;
            refWorkMesh = workMesh;
            refBoundaryEdges = boundaryEdgeSegs;

            if (res != null && res.TriangleCount > 0) {
                if (!verify_result_distances(res, workMesh, boundaryEdgeSegs, dWork))
                    return false;
            }
            return true;
        }

        // ---- The convex Inward inset (#1806) ----
        //
        // For a closed solid S that is convex, the inward mitered offset by d is S intersected with the half-spaces of its face planes moved inward by d:
        //   inset(S) = S  \  (union of the inward face prisms) = intersection over the faces f of { x : n_f . x <= c_f - d }.
        // Proof. A point x of S has min_f dist(x, plane f) = dist(x, boundary of S): the ball of that radius around x lies inside every half-space of S, hence in S
        // (a convex S is the intersection of its face half-spaces). Let f be the face with the least plane distance r. The ball touches plane f at the projection p of
        // x, and p lies in S, so in S intersected with plane f, which is the (planar) face f, whose triangles' prisms cover p's column: x is in the prism of one
        // triangle of f if its depth r is at most d. Conversely a point in a prism of f has plane distance at most d. So the shell, the union of the prisms, is exactly
        // { x in S : min_f dist(x, plane f) <= d }, and S minus it is { x in S : n_f . x < c_f - d for all f }, the open polytope whose closure is the intersection above.
        // A convex solid has no reflex edge and no wedge or corner polyhedron is emitted for it in Inward mode (only the reflex edges of S have them), so the prisms
        // are all that the general path puts into its arrangement; the miter limit does not act. The fast path therefore computes the same solid.
        //
        // Convexity is decided by exact Orient3d with a tolerance tau (see the constants): the mesh is a closed connected manifold with V - E + F = 2 (a sphere) all of whose
        // faces have every vertex on their inner side or on their plane, or on the outer side by at most tau (exact Orient3d first; the distance, with its own rounding
        // added so that a true value above tau is never accepted, only for the outer-side hits). With tau = 0 every face lies in the boundary of P, the intersection of the
        // face half-spaces, and a closed connected surface inside the sphere that is the boundary of P is all of it, so S = P is convex. The tolerance is there because a convex
        // input from a generator is not exactly convex: the cone of #1806 (float radii) has quads that are planar only up to 1e-14, a rotated or UTM-shifted box up to the
        // ulp of its coordinates, and an exact test would send every such input to the general path. A solid convex within tau has reflex edges of depth at most tau; the
        // general path would add wedges of that size to an otherwise identical shell, so the inset differs by O(tau), far below the 5 % of d that the rounding repair may move
        // vertices and the 10 % of d of the distance check that every fast result passes. The test costs faces times vertices exact predicates, bounded by
        // ConvexInsetCheckBudget (about 4 million, 0.2 s); a larger solid takes the general path. Coplanar neighbouring faces are allowed.
        //
        // Soundness of the tolerance, in one place: the general path's shell for such an input is the fast path's plus wedges at the reflex edges (depth <= tau = 1e-3 d), so
        // the exact insets differ by O(tau); the welds move a vertex by at most 1e-3 d; both are far below the 5 % of d that the rounding repair of the general path may
        // move vertices and the 10 % of d of the distance window that the fast result must pass as well. A nearly convex input can therefore get another triangulation
        // than the general path would give (one fan per plane against the arrangement's), the same solid within those bounds.
        //
        // The result is the polytope clipped from a box by the shifted planes (one per patch of coplanar faces), emitted as fans. It goes through the checks of the
        // general path's result (closed, manifold, no self-intersection, the vertex distances to the input); if one fails, or the polytope is degenerate, the general
        // path runs as if the fast path did not exist (ConvexInsetFellBack). An empty inset is decided with a margin: empty also with the planes moved by ConvexInsetEmptyMarginFactor d less;
        // an empty inset only within that margin takes the general path. The polytope's vertices within 1e-3 d of each other are welded (ConvexInsetWeldFactor d) after every plane (where n shifted planes
        // meet in an apex, as at a needle tip, the input's own noise scatters their rounded intersection points; as separate vertices they make slivers and failing cap loops).
        bool try_convex_inset(Vector3d[] workVerts, List<Index3i> tris, Vector3d[] faceNormal, int[] patchId, List<long> edgeKeys,
            Dictionary<long, List<HalfEdgeInc>> edgeInc, List<int>[] vertTris, DMesh3 workMesh, double dWork, out DMesh3 res, out bool empty)
        {
            res = null;
            empty = false;
            int nt = tris.Count;
            // tau: see the constants
            double tau = Math.Min(ConvexInsetMaxToleranceFactor * dWork, Math.Max(ConvexInsetTolerance * dWork, ConvexInsetUlps * convexNoiseWork));
            if (!is_convex_sphere(workVerts, tris, edgeKeys, edgeInc, vertTris, ConvexInsetCheckBudget, tau))
                return false;
            if (anchored_signed_volume(workVerts, tris) <= 0)
                return false;

            // the planes: one per patch of coplanar faces (the canonical normal of the general path, through the least n . v of the patch's corners) where the patch is flat within
            // tau, which is every patch of a generator's mesh or a rotated box: faces coplanar up to rounding give planes 1e-10 apart, whose clipping leaves slivers.
            // A patch whose corners lie more than tau above that plane bulges (CoplanarDotThreshold merges faces whose normals differ by up to 1.4e-5 rad, a tent of
            // that slope over a face of 2 is 1e-5 high): one plane for it would cut it at its deepest corner, up to the sag deeper than the true inset, so each of its
            // faces gets its own plane, with its own unit normal through its own least corner, as the general path extrudes every triangle from its own position
            var planeNormal = new List<Vector3d>();
            var planeBase = new List<double>();
            var planeSrc = new List<int[]>();      // the input vertices each plane stands for
            var patchTris = new Dictionary<int, List<int>>();
            var patchOrder = new List<int>();
            double maxCoord = 0;
            for (int t = 0; t < nt; ++t) {
                if (!patchTris.TryGetValue(patchId[t], out List<int> list)) {
                    patchTris[patchId[t]] = list = new List<int>();
                    patchOrder.Add(patchId[t]);
                }
                list.Add(t);
                Index3i f = tris[t];
                maxCoord = Math.Max(maxCoord, Math.Max(max_abs(workVerts[f.a]), Math.Max(max_abs(workVerts[f.b]), max_abs(workVerts[f.c]))));
            }
            foreach (int pid in patchOrder) {
                var list = patchTris[pid];
                Vector3d n = faceNormal[list[0]];
                double least = double.MaxValue, most = double.MinValue;
                var srcVerts = new HashSet<int>();
                foreach (int t in list) {
                    Index3i f = tris[t];
                    foreach (int v in new[] { f.a, f.b, f.c }) {
                        srcVerts.Add(v);
                        double h = n.Dot(workVerts[v]);
                        least = Math.Min(least, h);
                        most = Math.Max(most, h);
                    }
                }
                if (ConvexInsetForcePatchPlanes || most - least <= tau) {
                    planeNormal.Add(n);
                    planeBase.Add(least);
                    { var sa = new int[srcVerts.Count]; srcVerts.CopyTo(sa); planeSrc.Add(sa); }
                    continue;
                }
                foreach (int t in list) {
                    Index3i f = tris[t];
                    Vector3d a = workVerts[f.a], b = workVerts[f.b], c = workVerts[f.c];
                    Vector3d nt1 = (b - a).Cross(c - a).Normalized;
                    planeNormal.Add(nt1);
                    planeBase.Add(Math.Min(nt1.Dot(a), Math.Min(nt1.Dot(b), nt1.Dot(c))));
                    planeSrc.Add(new[] { f.a, f.b, f.c });
                }
            }
            var normals = planeNormal.ToArray();
            var bases = planeBase.ToArray();
            double eps = 1e-9 * dWork;
            // the margin of the emptiness decision: 1e-3 d, or tau if that is larger (a polytope of a nearly convex input is only as exact as its planes)
            double margin = Math.Max(ConvexInsetEmptyMarginFactor * dWork, tau);

            DMesh3 candidate = clip_inset(normals, bases, dWork, maxCoord, eps, out bool clipEmpty);
            if (clipEmpty) {
                // empty: also with the planes moved by the margin less, else the boundary case is the general path's
                clip_inset(normals, bases, dWork - margin, maxCoord, eps, out bool lessEmpty);
                if (is_cancelled())
                    return false;
                if (lessEmpty) {
                    empty = true;
                    return true;
                }
                ConvexInsetFellBack = true;
                return false;
            }
            if (candidate == null || candidate.TriangleCount == 0) {
                ConvexInsetFellBack = true;
                return false;
            }
            if (ConvexInsetResultHook != null)
                candidate = ConvexInsetResultHook(candidate);
            // the checks of the general path's result (also with SafeRounding off: the fast path has no other judge), and the one it promises besides: no vertex deeper than d
            // by more than the tolerance and the weld (a vertex of the inset of a convex solid is at the distance d from the input; the lower bound 0.9 d is in the core check)
            if (candidate == null || candidate.TriangleCount == 0
                || MeshRobustRepair.NotCleanReason(candidate, checkSelfIntersections: true) != ""
                || !verify_result_distances_core(candidate, workMesh, null, dWork, Mode, MiterLimit, Cancellation, out _, out _)
                || !convex_result_distances_ok(candidate, workMesh, dWork, tau + ConvexInsetWeldFactor * dWork)
                || !convex_planes_not_too_deep(workVerts, normals, bases, planeSrc, dWork, tau + ConvexInsetWeldFactor * dWork)) {
                if (is_cancelled())
                    return false;
                ConvexInsetFellBack = true;
                return false;
            }
            res = candidate;
            return true;
        }

        // the vertices of the fast result are at the distance d from the input, within slack (tau and the weld) and the rounding of the distance (64 ulp of the coordinate size):
        // not deeper than d + slack (nearest triangle) and not shallower than d - slack. The distance from a point of a convex solid to its boundary is concave, so its minimum
        // over a facet is at the facet's vertices and this lower bound is sufficient; the maximum can lie inside a facet, which convex_planes_not_too_deep covers.
        static bool convex_result_distances_ok(DMesh3 resWork, DMesh3 inputWork, double dWork, double slack)
        {
            var tree = new DMeshAABBTree3(inputWork, autoBuild: true);
            foreach (int vid in resWork.VertexIndices()) {
                Vector3d v = resWork.GetVertex(vid);
                tree.FindNearestTriangleByClosestPoint(v, out double dist);
                double ulpSlack = ExactPoint3.ScaleB(1.0, pow2_exp(Math.Max(1.0, max_abs(v))) - 46);
                if (!(dist <= dWork + slack + ulpSlack) || !(dist >= dWork - slack - ulpSlack))
                    return false;
            }
            return true;
        }

        // the facet of a plane is the inset of the faces it was made from, so every input vertex of those faces must lie within d + slack of the shifted plane (signed distance
        // along the facet's normal): a patch that bulges above its plane by the sag s is cut s too deep, and only an interior point of the facet, not its vertices, sees it
        static bool convex_planes_not_too_deep(Vector3d[] workVerts, Vector3d[] normals, double[] bases, List<int[]> planeSrc, double dWork, double slack)
        {
            for (int k = 0; k < normals.Length; ++k) {
                foreach (int v in planeSrc[k]) {
                    Vector3d p = workVerts[v];
                    double ulpSlack = ExactPoint3.ScaleB(1.0, pow2_exp(Math.Max(1.0, max_abs(p))) - 46);
                    // signed distance of p inside the shifted plane n . x = base - d
                    if (!(normals[k].Dot(p) - (bases[k] - dWork) <= dWork + slack + ulpSlack))
                        return false;
                }
            }
            return true;
        }

        // the polytope of the shifted face planes inside a box, as a mesh; clipEmpty if a plane left nothing
        DMesh3 clip_inset(Vector3d[] normals, double[] bases, double d, double maxCoord, double eps, out bool clipEmpty)
        {
            clipEmpty = false;
            var poly = ConvexPolyhedron.CreateBox(2 * maxCoord + 4 * d + 1);
            for (int step = 0; step < normals.Length; ++step) {
                if (is_cancelled())
                    return null;
                bool ok = poly.Clip(normals[step], bases[step] - d, eps);
                if (step == ConvexInsetFailClipAt) {
                    // (tests: a numerical failure of the cap loops, as Clip reports it: false with the faces gone, but not because every vertex was outside)
                    poly.Faces.Clear();
                    poly.LastClipAllOutside = false;
                    ok = false;
                }
                if (!ok) {
                    clipEmpty = poly.LastClipAllOutside;      // (else the cap loops failed numerically: not an empty inset)
                    return null;
                }
                // (welded after every plane: near an apex the rounded points of many planes differ by the noise of the input, and clipping them as distinct
                // vertices makes the cap loops inconsistent)
                weld_close_vertices(poly, ConvexInsetWeldFactor * d);
            }
            var dst = new DMesh3();
            if (!poly.EmitScaled(dst, Vector3d.Zero, 1.0, 0.0))
                return null;
            return dst;
        }

        // merges the used vertices of poly that lie within rho of an earlier one (a grid of cells of size rho, first come first served in index order) and drops the
        // faces that then have fewer than three distinct vertices
        static void weld_close_vertices(ConvexPolyhedron poly, double rho)
        {
            var used = poly.CollectUsedVertexIndices();
            var remap = new int[poly.Verts.Count];
            for (int i = 0; i < remap.Length; ++i) remap[i] = i;
            var grid = new Dictionary<(long, long, long), List<int>>();
            foreach (int v in used) {
                Vector3d p = poly.Verts[v];
                long cx = (long)Math.Floor(p.x / rho), cy = (long)Math.Floor(p.y / rho), cz = (long)Math.Floor(p.z / rho);
                int found = -1;
                for (int dx = -1; dx <= 1 && found < 0; ++dx)
                    for (int dy = -1; dy <= 1 && found < 0; ++dy)
                        for (int dz = -1; dz <= 1 && found < 0; ++dz)
                            if (grid.TryGetValue((cx + dx, cy + dy, cz + dz), out List<int> reps))
                                foreach (int r in reps)
                                    if ((poly.Verts[r] - p).LengthSquared <= rho * rho) { found = r; break; }
                if (found >= 0) {
                    remap[v] = found;
                } else {
                    if (!grid.TryGetValue((cx, cy, cz), out List<int> own))
                        grid[(cx, cy, cz)] = own = new List<int>();
                    own.Add(v);
                }
            }
            var faces = new List<List<int>>(poly.Faces.Count);
            foreach (var face in poly.Faces) {
                var f = new List<int>(face.Count);
                foreach (int v in face) {
                    int r = remap[v];
                    if (f.Count == 0 || f[f.Count - 1] != r)
                        f.Add(r);
                }
                while (f.Count > 1 && f[f.Count - 1] == f[0])
                    f.RemoveAt(f.Count - 1);
                if (f.Count >= 3)
                    faces.Add(f);
            }
            poly.Faces = faces;
        }

        // closed connected manifold sphere (V - E + F = 2) whose every face has all vertices on its inner side or its plane, by exact Orient3d; false if the test
        // would need more than budget (faces times vertices) predicates
        static bool is_convex_sphere(Vector3d[] workVerts, List<Index3i> tris, List<long> edgeKeys, Dictionary<long, List<HalfEdgeInc>> edgeInc,
            List<int>[] vertTris, long budget, double tolerance)
        {
            int nt = tris.Count, nv = workVerts.Length;
            int usedVerts = 0;
            for (int v = 0; v < nv; ++v)
                if (vertTris[v].Count > 0)
                    usedVerts++;
            if (usedVerts < 4 || (long)nt * usedVerts > budget)
                return false;
            // manifold: every edge has two faces that run opposite ways
            foreach (long key in edgeKeys) {
                var inc = edgeInc[key];
                if (inc.Count != 2 || !(inc[0].u == inc[1].v && inc[0].v == inc[1].u))
                    return false;
            }
            if (usedVerts - edgeKeys.Count + nt != 2)
                return false;
            // connected, over the edges
            var parent = new int[nt];
            for (int i = 0; i < nt; ++i) parent[i] = i;
            foreach (long key in edgeKeys)
                dsu_union(parent, edgeInc[key][0].tri, edgeInc[key][1].tri);
            int root = dsu_find(parent, 0);
            for (int i = 1; i < nt; ++i)
                if (dsu_find(parent, i) != root)
                    return false;
            // exact convexity: no vertex on the outer side of any face
            var used = new List<int>(usedVerts);
            for (int v = 0; v < nv; ++v)
                if (vertTris[v].Count > 0)
                    used.Add(v);
            for (int t = 0; t < nt; ++t) {
                Index3i f = tris[t];
                Vector3d a = workVerts[f.a], b = workVerts[f.b], c = workVerts[f.c];
                foreach (int v in used) {
                    if (v == f.a || v == f.b || v == f.c)
                        continue;
                    if (ExactPredicates.Orient3d(a, b, c, workVerts[v]) > 0) {
                        if (!(tolerance > 0))
                            return false;
                        // the distance of the vertex outside the face plane, from the unit normal; its rounding is at most 8 u |v - a| (the cross product, the length and the
                        // quotient, each a few ulps of the sizes involved, u = 2^-53), added to it so that a true distance above the tolerance is never accepted
                        Vector3d nn = (b - a).Cross(c - a);
                        double len = nn.Length;
                        Vector3d va = workVerts[v] - a;
                        if (!(len > 0) || nn.Dot(va) / len + 8 * 1.1102230246251565e-16 * va.Length > tolerance)
                            return false;
                    }
                }
            }
            return true;
        }

        // (#2062) set while the corner polyhedra are built: a rim vertex of a thin blade lost its corner (thin_rim_corner_lost). It does not refuse by itself (the neighbouring wedges
        // can cover the dropped corner, a slightly bent tip gives a clean result); it names the cause when the verification of the result fails
        bool thinRimCornerLost;

        bool verify_result_distances(DMesh3 resWork, DMesh3 inputWork, List<(Vector3d a, Vector3d b)> boundaryEdges, double dWork)
        {
            if (verify_result_distances_core(resWork, inputWork, boundaryEdges, dWork, Mode, MiterLimit, Cancellation, out OffsetStatus errStatus, out string errMsg))
                return true;
            // a result vertex too near to or too far from the input, after a rim corner was lost: the notch of a thin blade, refused with the documented reason instead of the opaque one
            if (thinRimCornerLost && errStatus == OffsetStatus.Failed && errMsg.StartsWith("result vertex distance", StringComparison.Ordinal))
                errMsg = ThinBladeRefusal;
            fail(errStatus, errMsg);
            return false;
        }

        internal static bool verify_result_distances_core(DMesh3 resWork, DMesh3 inputWork, List<(Vector3d a, Vector3d b)> boundaryEdges,
            double dWork, OffsetModes mode, double miterLimit, CancellationToken cancellation, out OffsetStatus errStatus, out string errMsg)
        {
            errStatus = OffsetStatus.Success;
            errMsg = "";
            var inputTree = new DMeshAABBTree3(inputWork, autoBuild: true);
            SegmentBvh bndBvh = (mode == OffsetModes.DoubleSided && boundaryEdges != null && boundaryEdges.Count > 0)
                ? new SegmentBvh(boundaryEdges)
                : null;
            double maxFactor = miterLimit * Math.Sqrt(3.0) * 1.05;
            double minFactor = 0.90;
            double rimFactor = 1.10;

            foreach (int vid in resWork.VertexIndices()) {
                if (cancellation.IsCancellationRequested) {
                    errStatus = OffsetStatus.Cancelled;
                    errMsg = "cancelled during result distance verification";
                    return false;
                }
                Vector3d v = resWork.GetVertex(vid);
                if (!v.IsFinite) {
                    errStatus = OffsetStatus.Failed;
                    errMsg = "result contains a non-finite vertex coordinate";
                    return false;
                }
                double coordScale = Math.Max(1.0, max_abs(v));
                double ulpSlack = ExactPoint3.ScaleB(1.0, pow2_exp(coordScale) - 46); // 64 * ulp(coordScale)
                double maxAllowed = maxFactor * dWork + ulpSlack;
                double minAllowed = minFactor * dWork - ulpSlack;

                int nearestTid = inputTree.FindNearestTriangleByClosestPoint(v, out double dist);
                if (nearestTid == DMesh3.InvalidID || !MathUtil.IsFinite(dist) || dist == double.MaxValue) {
                    errStatus = OffsetStatus.Failed;
                    errMsg = "failed to verify result vertex distance against input";
                    return false;
                }
                if (dist > maxAllowed) {
                    errStatus = OffsetStatus.Failed;
                    errMsg = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "result vertex distance ({0:G4}*d) exceeds mitered offset bound ({1:G4}*d)",
                        dist / dWork, maxFactor);
                    return false;
                }
                if (dist < minAllowed) {
                    // In DoubleSided mode, flat boundary-rim cap walls legitimately contain vertices at distance [0, d]
                    // from the sheet along its open boundary edges.
                    if (bndBvh != null) {
                        double bndDist = Math.Sqrt(Math.Max(0.0, bndBvh.MinDistanceSquared(v)));
                        if (bndDist <= rimFactor * dWork + ulpSlack)
                            continue;
                    }
                    errStatus = OffsetStatus.Failed;
                    errMsg = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "result vertex distance ({0:G4}*d) is below offset distance bound ({1:G4}*d)",
                        dist / dWork, minFactor);
                    return false;
                }
            }
            return true;
        }

        // ---- Geometry & topology helpers ----

        struct HalfEdgeInc
        {
            public int tri, u, v, opp;
        }

        struct NonManifoldSector
        {
            public int uRef, vRef, triA, triB, oppA;
            public bool isExterior;
            // a material sector of less than pi between two faces of one solid (Outward mode): the convex edge of that solid alone
            public bool ownConvex;
        }

        internal struct ConvexEdgeInfo
        {
            public int triA, triB;
            public int endU, endV;       // (the two vertices of the edge)
            public (Vector3d n, double rhs)? bevel;
            public (Vector3d nA, Vector3d nB)? partnerNormals;
        }

        static Vector3d canon_pos(Vector3d p)
        {
            return new Vector3d(p.x + 0.0, p.y + 0.0, p.z + 0.0);
        }

        static double max_abs(Vector3d v)
        {
            return Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)));
        }

        static double max_abs_coord(AxisAlignedBox3d b)
        {
            return Math.Max(max_abs(b.Min), max_abs(b.Max));
        }

        static int extreme_world_shift(DMesh3 mesh)
        {
            double maxC = 0;
            foreach (int vid in mesh.VertexIndices())
                maxC = Math.Max(maxC, max_abs(mesh.GetVertex(vid)));
            if (!(maxC > 0) || !MathUtil.IsFinite(maxC))
                return 0;
            int e = pow2_exp(maxC);
            return Math.Abs(e) > 100 ? e : 0;
        }

        static bool scale_mesh_inplace(DMesh3 mesh, int exp)
        {
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d p = scale_vec(mesh.GetVertex(vid), exp);
                if (!MathUtil.IsFinite(p.x) || !MathUtil.IsFinite(p.y) || !MathUtil.IsFinite(p.z))
                    return false;
                mesh.SetVertex(vid, p);
            }
            return true;
        }

        static Dictionary<int, int> build_point_ids(DMesh3 mesh)
        {
            var posToId = new Dictionary<Vector3d, int>(mesh.VertexCount);
            var vidToPid = new Dictionary<int, int>(mesh.VertexCount);
            int nextPid = 0;
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d p = canon_pos(mesh.GetVertex(vid));
                if (!posToId.TryGetValue(p, out int pid)) {
                    pid = nextPid++;
                    posToId[p] = pid;
                }
                vidToPid[vid] = pid;
            }
            return vidToPid;
        }

        static bool has_new_false_contact(DMesh3 mesh, Dictionary<int, int> prePointIds)
        {
            var posToPid = new Dictionary<Vector3d, int>(mesh.VertexCount);
            foreach (int vid in mesh.VertexIndices()) {
                if (!prePointIds.TryGetValue(vid, out int pid))
                    continue;
                Vector3d p = canon_pos(mesh.GetVertex(vid));
                if (posToPid.TryGetValue(p, out int firstPid)) {
                    if (firstPid != pid)
                        return true;
                } else {
                    posToPid[p] = pid;
                }
            }
            return false;
        }

        internal static bool is_pure_contacts_only(DMesh3 mesh, string reason, int pairCap = SolidBooleanPipeline.FinalCheckPairCap)
        {
            if (reason != "self-intersections")
                return false;
            if (!ExactMeshBoolean.IsWindingClosed(mesh))
                return false;
            if (MeshRepairMetrics.SelfIntersectionsAtMost(mesh, pairCap) > pairCap)
                return false;
            return SolidBooleanPipeline.CrossingTrianglesOfAll(mesh).Count == 0;
        }

        static double safe_diag(AxisAlignedBox3d b)
        {
            double wx = b.Width, wy = b.Height, wz = b.Depth;
            double m = Math.Max(wx, Math.Max(wy, wz));
            if (!(m > 0) || !MathUtil.IsFinite(m))
                return 0.0;
            double rx = wx / m, ry = wy / m, rz = wz / m;
            return m * Math.Sqrt(rx * rx + ry * ry + rz * rz);
        }

        static void extract_welded_work_mesh(DMesh3 mesh, out Vector3d[] verts, out List<Index3i> tris)
        {
            var posToIdx = new Dictionary<Vector3d, int>(mesh.VertexCount);
            var vertList = new List<Vector3d>(mesh.VertexCount);
            tris = new List<Index3i>(mesh.TriangleCount);
            AxisAlignedBox3d dummy = AxisAlignedBox3d.Empty;
            foreach (int tid in mesh.TriangleIndices()) {
                Index3i t = mesh.GetTriangle(tid);
                Vector3d a = mesh.GetVertex(t.a), b = mesh.GetVertex(t.b), c = mesh.GetVertex(t.c);
                if (!a.IsFinite || !b.IsFinite || !c.IsFinite)
                    continue;
                if (a == b || b == c || c == a)
                    continue;
                int ia = map_vert_pos(a, posToIdx, vertList, ref dummy);
                int ib = map_vert_pos(b, posToIdx, vertList, ref dummy);
                int ic = map_vert_pos(c, posToIdx, vertList, ref dummy);
                if (ia != ib && ib != ic && ic != ia)
                    tris.Add(new Index3i(ia, ib, ic));
            }
            verts = vertList.ToArray();
        }

        /// <summary>
        /// Splits an input mesh into its winding-closed edge-connected components (kept as solid) and its open
        /// components (to be thickened by DoubleSided MeshMiteredOffset). Welds by exact canonical position so
        /// unwelded STL soups separate cleanly.
        /// </summary>
        internal static void SplitClosedAndOpenComponents(DMesh3 input, out DMesh3 closedPart, out DMesh3 openPart)
        {
            closedPart = new DMesh3();
            openPart = new DMesh3();
            if (input == null || input.TriangleCount == 0)
                return;

            var posToIdx = new Dictionary<Vector3d, int>(input.VertexCount);
            var verts = new List<Vector3d>(input.VertexCount);
            var triVerts = new List<Index3i>(input.TriangleCount);
            var edgeTris = new Dictionary<long, List<int>>();
            AxisAlignedBox3d dummy = AxisAlignedBox3d.Empty;

            foreach (int tid in input.TriangleIndices()) {
                Index3i t = input.GetTriangle(tid);
                Vector3d a = input.GetVertex(t.a), b = input.GetVertex(t.b), c = input.GetVertex(t.c);
                if (!a.IsFinite || !b.IsFinite || !c.IsFinite || a == b || b == c || c == a) {
                    append_raw_triangle(openPart, a, b, c);
                    continue;
                }
                int ia = map_vert_pos(a, posToIdx, verts, ref dummy);
                int ib = map_vert_pos(b, posToIdx, verts, ref dummy);
                int ic = map_vert_pos(c, posToIdx, verts, ref dummy);
                if (ia == ib || ib == ic || ic == ia) {
                    append_raw_triangle(openPart, a, b, c);
                    continue;
                }
                int idx = triVerts.Count;
                triVerts.Add(new Index3i(ia, ib, ic));
                add_edge_tri(edgeTris, ia, ib, idx);
                add_edge_tri(edgeTris, ib, ic, idx);
                add_edge_tri(edgeTris, ic, ia, idx);
            }

            int nt = triVerts.Count;
            if (nt == 0)
                return;

            var vertArr = verts.ToArray();
            var visited = new bool[nt];
            var queue = new Queue<int>();
            var comp = new List<int>();

            for (int seed = 0; seed < nt; ++seed) {
                if (visited[seed]) continue;
                comp.Clear();
                visited[seed] = true;
                queue.Enqueue(seed);
                while (queue.Count > 0) {
                    int cur = queue.Dequeue();
                    comp.Add(cur);
                    Index3i f = triVerts[cur];
                    enqueue_edge_neighbors(edgeTris, f.a, f.b, visited, queue);
                    enqueue_edge_neighbors(edgeTris, f.b, f.c, visited, queue);
                    enqueue_edge_neighbors(edgeTris, f.c, f.a, visited, queue);
                }

                var compMesh = new DMesh3();
                var localMap = new Dictionary<int, int>();
                for (int k = 0; k < comp.Count; ++k) {
                    Index3i f = triVerts[comp[k]];
                    int la = map_local_vert(compMesh, localMap, f.a, vertArr[f.a]);
                    int lb = map_local_vert(compMesh, localMap, f.b, vertArr[f.b]);
                    int lc = map_local_vert(compMesh, localMap, f.c, vertArr[f.c]);
                    if (compMesh.AppendTriangle(la, lb, lc) < 0)
                        append_raw_triangle(compMesh, vertArr[f.a], vertArr[f.b], vertArr[f.c]);
                }

                DMesh3 target = ExactMeshBoolean.IsWindingClosed(compMesh) ? closedPart : openPart;
                append_mesh_preserving_all(target, compMesh);
            }
        }

        internal static DMesh3 CombinePreservingAll(DMesh3 a, DMesh3 b)
        {
            var res = new DMesh3();
            if (a != null && a.TriangleCount > 0)
                append_mesh_preserving_all(res, a);
            if (b != null && b.TriangleCount > 0)
                append_mesh_preserving_all(res, b);
            return res;
        }

        static void add_edge_tri(Dictionary<long, List<int>> edgeTris, int u, int v, int tri)
        {
            long key = edge_key(u, v);
            if (!edgeTris.TryGetValue(key, out var list)) {
                list = new List<int>(2);
                edgeTris[key] = list;
            }
            list.Add(tri);
        }

        static void enqueue_edge_neighbors(Dictionary<long, List<int>> edgeTris, int u, int v, bool[] visited, Queue<int> queue)
        {
            if (!edgeTris.TryGetValue(edge_key(u, v), out var list))
                return;
            for (int i = 0; i < list.Count; ++i) {
                int nb = list[i];
                if (!visited[nb]) {
                    visited[nb] = true;
                    queue.Enqueue(nb);
                }
            }
        }

        static int map_local_vert(DMesh3 dst, Dictionary<int, int> map, int key, Vector3d pos)
        {
            if (!map.TryGetValue(key, out int id)) {
                id = dst.AppendVertex(pos);
                map[key] = id;
            }
            return id;
        }

        static void append_raw_triangle(DMesh3 dst, Vector3d a, Vector3d b, Vector3d c)
        {
            int va = dst.AppendVertex(a);
            int vb = dst.AppendVertex(b);
            int vc = dst.AppendVertex(c);
            dst.AppendTriangle(va, vb, vc);
        }

        static void append_mesh_preserving_all(DMesh3 dst, DMesh3 src)
        {
            var vmap = new Dictionary<int, int>(src.VertexCount);
            foreach (int vid in src.VertexIndices())
                vmap[vid] = dst.AppendVertex(src.GetVertex(vid));
            foreach (int tid in src.TriangleIndices()) {
                Index3i t = src.GetTriangle(tid);
                if (dst.AppendTriangle(vmap[t.a], vmap[t.b], vmap[t.c]) < 0)
                    append_raw_triangle(dst, src.GetVertex(t.a), src.GetVertex(t.b), src.GetVertex(t.c));
            }
        }

        sealed class SegmentBvh
        {
            struct Node
            {
                public AxisAlignedBox3d Bounds;
                public int Left, Right, Start, Count;
            }

            readonly (Vector3d a, Vector3d b)[] segs;
            readonly List<Node> nodes;

            public SegmentBvh(List<(Vector3d a, Vector3d b)> segments)
            {
                segs = segments.ToArray();
                nodes = new List<Node>(Math.Max(1, segs.Length * 2));
                if (segs.Length > 0)
                    build(0, segs.Length);
            }

            int build(int start, int count)
            {
                AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
                for (int i = start; i < start + count; ++i) {
                    box.Contain(segs[i].a);
                    box.Contain(segs[i].b);
                }
                int idx = nodes.Count;
                nodes.Add(new Node { Bounds = box, Left = -1, Right = -1, Start = start, Count = count });
                if (count <= 8)
                    return idx;

                int axis = 0;
                double wx = box.Width, wy = box.Height, wz = box.Depth;
                if (wy > wx && wy >= wz) axis = 1;
                else if (wz > wx && wz > wy) axis = 2;

                Array.Sort(segs, start, count, Comparer<(Vector3d a, Vector3d b)>.Create((s1, s2) => {
                    double m1 = axis == 0 ? s1.a.x + s1.b.x : (axis == 1 ? s1.a.y + s1.b.y : s1.a.z + s1.b.z);
                    double m2 = axis == 0 ? s2.a.x + s2.b.x : (axis == 1 ? s2.a.y + s2.b.y : s2.a.z + s2.b.z);
                    int cmp = m1.CompareTo(m2);
                    if (cmp != 0) return cmp;
                    cmp = s1.a.x.CompareTo(s2.a.x); if (cmp != 0) return cmp;
                    cmp = s1.a.y.CompareTo(s2.a.y); if (cmp != 0) return cmp;
                    cmp = s1.a.z.CompareTo(s2.a.z); if (cmp != 0) return cmp;
                    cmp = s1.b.x.CompareTo(s2.b.x); if (cmp != 0) return cmp;
                    cmp = s1.b.y.CompareTo(s2.b.y); if (cmp != 0) return cmp;
                    return s1.b.z.CompareTo(s2.b.z);
                }));
                int mid = count / 2;
                int left = build(start, mid);
                int right = build(start + mid, count - mid);
                nodes[idx] = new Node { Bounds = box, Left = left, Right = right, Start = start, Count = 0 };
                return idx;
            }

            public double MinDistanceSquared(Vector3d p)
            {
                if (nodes.Count == 0)
                    return double.PositiveInfinity;
                double best = double.PositiveInfinity;
                query(0, p, ref best);
                return best;
            }

            void query(int nodeIdx, Vector3d p, ref double best)
            {
                Node n = nodes[nodeIdx];
                if (box_dist_sq(n.Bounds, p) >= best)
                    return;
                if (n.Count > 0) {
                    for (int i = n.Start; i < n.Start + n.Count; ++i) {
                        double d2 = seg_dist_sq(segs[i].a, segs[i].b, p);
                        if (d2 < best) best = d2;
                    }
                    return;
                }
                double dL = box_dist_sq(nodes[n.Left].Bounds, p);
                double dR = box_dist_sq(nodes[n.Right].Bounds, p);
                if (dL <= dR) {
                    if (dL < best) query(n.Left, p, ref best);
                    if (dR < best) query(n.Right, p, ref best);
                } else {
                    if (dR < best) query(n.Right, p, ref best);
                    if (dL < best) query(n.Left, p, ref best);
                }
            }

            static double box_dist_sq(AxisAlignedBox3d b, Vector3d p)
            {
                double dx = p.x < b.Min.x ? b.Min.x - p.x : (p.x > b.Max.x ? p.x - b.Max.x : 0.0);
                double dy = p.y < b.Min.y ? b.Min.y - p.y : (p.y > b.Max.y ? p.y - b.Max.y : 0.0);
                double dz = p.z < b.Min.z ? b.Min.z - p.z : (p.z > b.Max.z ? p.z - b.Max.z : 0.0);
                return dx * dx + dy * dy + dz * dz;
            }

            static double seg_dist_sq(Vector3d a, Vector3d b, Vector3d p)
            {
                Vector3d ab = b - a;
                double ab2 = ab.LengthSquared;
                if (!(ab2 > 0))
                    return (p - a).LengthSquared;
                double t = MathUtil.Clamp((p - a).Dot(ab) / ab2, 0.0, 1.0);
                Vector3d proj = a + t * ab;
                return (p - proj).LengthSquared;
            }
        }

        static int count_contacts(DMesh3 mesh)
        {
            var seen = new Dictionary<Vector3d, int>(mesh.VertexCount);
            int contacts = 0;
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d p = canon_pos(mesh.GetVertex(vid));
                if (seen.TryGetValue(p, out int c)) {
                    if (c == 1) contacts++;
                    seen[p] = c + 1;
                } else {
                    seen[p] = 1;
                }
            }
            return contacts;
        }

        static void append_triangle_preserve_all(DMesh3 dst, Vector3d[] verts, Index3i f)
        {
            if (dst.AppendTriangle(f) >= 0)
                return;
            int a = dst.AppendVertex(verts[f.a]);
            int b = dst.AppendVertex(verts[f.b]);
            int c = dst.AppendVertex(verts[f.c]);
            dst.AppendTriangle(a, b, c);
        }

        static int map_vert_pos(Vector3d pos, Dictionary<Vector3d, int> posToIdx, List<Vector3d> verts, ref AxisAlignedBox3d box)
        {
            Vector3d key = canon_pos(pos);
            if (posToIdx.TryGetValue(key, out int idx))
                return idx;
            idx = verts.Count;
            posToIdx[key] = idx;
            verts.Add(key);
            box.Contain(key);
            return idx;
        }

        static long edge_key(int u, int v)
        {
            return u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
        }

        static void add_edge_inc(Dictionary<long, List<HalfEdgeInc>> edgeInc, int u, int v, int opp, int tri)
        {
            long key = edge_key(u, v);
            if (!edgeInc.TryGetValue(key, out var list)) {
                list = new List<HalfEdgeInc>(2);
                edgeInc[key] = list;
            }
            list.Add(new HalfEdgeInc { tri = tri, u = u, v = v, opp = opp });
        }

        static void add_boundary_edge(List<(int tri, int otherVert, int oppVert)>[] perVert, int v, int tri, int other, int opp)
        {
            if (perVert[v] == null) perVert[v] = new List<(int, int, int)>(2);
            perVert[v].Add((tri, other, opp));
        }

        static bool edges_are_winding_balanced(List<long> edgeKeys, Dictionary<long, List<HalfEdgeInc>> edgeInc)
        {
            for (int i = 0; i < edgeKeys.Count; ++i) {
                var inc = edgeInc[edgeKeys[i]];
                if (inc.Count == 0) continue;
                int u0 = inc[0].u < inc[0].v ? inc[0].u : inc[0].v;
                int v0 = inc[0].u < inc[0].v ? inc[0].v : inc[0].u;
                int balance = 0;
                for (int j = 0; j < inc.Count; ++j) {
                    if (inc[j].u == u0 && inc[j].v == v0) balance++;
                    else if (inc[j].u == v0 && inc[j].v == u0) balance--;
                }
                if (balance != 0)
                    return false;
            }
            return true;
        }

        static bool has_uncancelled_invalid_faces(List<Index3i> tris, bool[] faceValid)
        {
            // Check whether invalid triangles are purely exact opposite-winding canceling pairs on identical vertex triples;
            // any uncancelled invalid triangle in a winding-closed solid belongs to a broken crease or closed sliver shell
            // (even if sharing a bowtie vertex or non-manifold edge with a valid solid).
            var invalidTripleNet = new Dictionary<(int, int, int), int>();
            for (int t = 0; t < tris.Count; ++t) {
                if (faceValid[t]) continue;
                Index3i f = tris[t];
                int a = f.a, b = f.b, c = f.c;
                int sign = 1;
                if (a > b) { int tmp = a; a = b; b = tmp; sign = -sign; }
                if (b > c) { int tmp = b; b = c; c = tmp; sign = -sign; }
                if (a > b) { int tmp = a; a = b; b = tmp; sign = -sign; }
                var key = (a, b, c);
                invalidTripleNet.TryGetValue(key, out int cur);
                invalidTripleNet[key] = cur + sign;
            }
            foreach (var kv in invalidTripleNet) {
                if (kv.Value != 0)
                    return true;
            }
            return false;
        }

        static bool safe_normalize(Vector3d v, out Vector3d unit, out double len)
        {
            double maxC = max_abs(v);
            if (!(maxC > 0) || !MathUtil.IsFinite(maxC)) {
                unit = Vector3d.Zero;
                len = 0;
                return false;
            }
            int e = pow2_exp(maxC);
            Vector3d sv = scale_vec(v, -e);
            double slen = sv.Length;
            if (!(slen > 0) || !MathUtil.IsFinite(slen)) {
                unit = Vector3d.Zero;
                len = 0;
                return false;
            }
            unit = sv / slen;
            len = ExactPoint3.ScaleB(slen, e);
            return MathUtil.IsFinite(len) && len > 0;
        }

        /// <summary>
        /// Deterministically orients each manifold edge-connected component of valid triangles consistently so that
        /// DoubleSided thickening treats creases identically regardless of per-triangle winding flips or nearby slivers.
        /// </summary>
        static void orient_manifold_components_deterministically(List<Index3i> tris, bool[] faceValid, Vector3d[] faceNormal)
        {
            int nt = tris.Count;
            var edgeInc = new Dictionary<long, List<(int tri, int u, int v)>>(nt * 2);
            for (int t = 0; t < nt; ++t) {
                if (!faceValid[t]) continue;
                Index3i f = tris[t];
                add_orient_edge(edgeInc, f.a, f.b, t);
                add_orient_edge(edgeInc, f.b, f.c, t);
                add_orient_edge(edgeInc, f.c, f.a, t);
            }

            var adj = new List<(int nb, bool sameDir)>[nt];
            for (int t = 0; t < nt; ++t) adj[t] = new List<(int, bool)>(3);
            var keys = new List<long>(edgeInc.Keys);
            keys.Sort();
            foreach (long key in keys) {
                var list = edgeInc[key];
                if (list.Count != 2) continue;
                var a = list[0];
                var b = list[1];
                bool sameDir = a.u == b.u && a.v == b.v;
                adj[a.tri].Add((b.tri, sameDir));
                adj[b.tri].Add((a.tri, sameDir));
            }

            var visited = new bool[nt];
            var flipped = new bool[nt];
            var queue = new Queue<int>();
            for (int seed = 0; seed < nt; ++seed) {
                if (!faceValid[seed] || visited[seed]) continue;
                visited[seed] = true;
                queue.Enqueue(seed);
                while (queue.Count > 0) {
                    int cur = queue.Dequeue();
                    bool curFlip = flipped[cur];
                    var nbrs = adj[cur];
                    for (int i = 0; i < nbrs.Count; ++i) {
                        int nb = nbrs[i].nb;
                        if (visited[nb]) continue;
                        visited[nb] = true;
                        flipped[nb] = nbrs[i].sameDir ? !curFlip : curFlip;
                        queue.Enqueue(nb);
                    }
                }
            }

            for (int t = 0; t < nt; ++t) {
                if (flipped[t]) {
                    Index3i f = tris[t];
                    tris[t] = new Index3i(f.a, f.c, f.b);
                    faceNormal[t] = -faceNormal[t];
                }
            }
        }

        static void add_orient_edge(Dictionary<long, List<(int tri, int u, int v)>> map, int u, int v, int tri)
        {
            long key = u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
            if (!map.TryGetValue(key, out var list)) {
                list = new List<(int, int, int)>(2);
                map[key] = list;
            }
            list.Add((tri, u, v));
        }

        static int[] canonicalize_coplanar_normals(int nt, Vector3d[] verts, List<Index3i> tris,
            bool[] faceValid, Vector3d[] faceNormal,
            List<long> edgeKeys, Dictionary<long, List<HalfEdgeInc>> edgeInc)
        {
            var adj = new List<int>[nt];
            for (int t = 0; t < nt; ++t) adj[t] = new List<int>(3);

            foreach (long key in edgeKeys) {
                var inc = edgeInc[key];
                if (inc.Count != 2) continue;
                var e0 = inc[0];
                var e1 = inc[1];
                if (!(e0.u == e1.v && e0.v == e1.u)) continue;
                if (faceNormal[e0.tri].Dot(faceNormal[e1.tri]) > CoplanarDotThreshold) {
                    adj[e0.tri].Add(e1.tri);
                    adj[e1.tri].Add(e0.tri);
                }
            }

            var patchId = new int[nt];
            for (int t = 0; t < nt; ++t) patchId[t] = -1;
            int nextPatch = 0;
            var queue = new Queue<int>();
            var members = new List<int>();

            for (int seed = 0; seed < nt; ++seed) {
                if (!faceValid[seed] || patchId[seed] >= 0) continue;
                int pid = nextPatch++;
                Vector3d seedNormal = faceNormal[seed];
                patchId[seed] = pid;
                members.Clear();
                queue.Clear();
                queue.Enqueue(seed);
                while (queue.Count > 0) {
                    int cur = queue.Dequeue();
                    members.Add(cur);
                    var nbrs = adj[cur];
                    for (int i = 0; i < nbrs.Count; ++i) {
                        int nb = nbrs[i];
                        if (patchId[nb] >= 0) continue;
                        if (seedNormal.Dot(faceNormal[nb]) > CoplanarDotThreshold) {
                            patchId[nb] = pid;
                            queue.Enqueue(nb);
                        }
                    }
                }
                if (members.Count > 1) {
                    members.Sort();
                    double maxPatchComp = 0;
                    for (int i = 0; i < members.Count; ++i) {
                        Index3i f = tris[members[i]];
                        maxPatchComp = Math.Max(maxPatchComp, Math.Max(max_abs(verts[f.b] - verts[f.a]), max_abs(verts[f.c] - verts[f.a])));
                    }
                    if (maxPatchComp > 0 && MathUtil.IsFinite(maxPatchComp)) {
                        int pExp = pow2_exp(maxPatchComp);
                        Vector3d weighted = Vector3d.Zero;
                        for (int i = 0; i < members.Count; ++i) {
                            Index3i f = tris[members[i]];
                            Vector3d se1 = scale_vec(verts[f.b] - verts[f.a], -pExp);
                            Vector3d se2 = scale_vec(verts[f.c] - verts[f.a], -pExp);
                            weighted += se1.Cross(se2);
                        }
                        double len = weighted.Length;
                        if (len > 0 && MathUtil.IsFinite(len)) {
                            Vector3d canon = weighted / len;
                            for (int i = 0; i < members.Count; ++i)
                                faceNormal[members[i]] = canon;
                        }
                    }
                }
            }
            return patchId;
        }

        static void link_umbrella_tris(Dictionary<long, List<int>> vertTriAdj, int v, int t0, int t1)
        {
            add_vt_link(vertTriAdj, vt_key(v, t0), t1);
            add_vt_link(vertTriAdj, vt_key(v, t1), t0);
        }

        static void add_vt_link(Dictionary<long, List<int>> map, long key, int nbTri)
        {
            if (!map.TryGetValue(key, out var list)) {
                list = new List<int>(2);
                map[key] = list;
            }
            if (!list.Contains(nbTri))
                list.Add(nbTri);
        }

        static long vt_key(int v, int tri)
        {
            return ((long)v << 32) | (uint)tri;
        }

        static void record_vertex_convex_edge(List<ConvexEdgeInfo>[] perVert, int u, int v, int t0, int t1,
            (Vector3d n, double rhs)? bevelPlane, (Vector3d nA, Vector3d nB)? partnerNormal)
        {
            var info = new ConvexEdgeInfo { triA = t0, triB = t1, endU = u, endV = v, bevel = bevelPlane, partnerNormals = partnerNormal };
            if (perVert[u] == null) perVert[u] = new List<ConvexEdgeInfo>(4);
            if (perVert[v] == null) perVert[v] = new List<ConvexEdgeInfo>(4);
            perVert[u].Add(info);
            perVert[v].Add(info);
        }

        /// <summary> (#2062) the tip of a thin blade is refused: see <see cref="thin_rim_corner_lost"/> </summary>
        internal const string ThinBladeRefusal = "the offset of a thin blade is not supported: two faces that meet at an edge are antiparallel within 1e-4 (a tip dihedral below 1e-4 rad) and one of them is a patch of nearly coplanar faces (within CoplanarDotThreshold, 1.4e-5 rad), so the rim corner of the blade (at a vertex that is not in the middle of a straight tip) has no polyhedron and the offset would have a notch at its vertex; give the tip faces whose normals differ by more than 1.4e-5 rad (a tip thicker than about 1.8e-6 of its length), or merge the nearly coplanar faces of the tip into one beforehand";

        /// <summary> (#2062) |n1 + n2| up to which two face normals count as antiparallel (a blade tip): 2 / this exceeds every allowed MiterLimit (1e4 at most), so the wedge between them is a bevel </summary>
        const double NearRazorSumLength = 1e-4;

        /// <summary>
        /// (#2062) True where the corner polyhedron of a vertex could not be built (emit_vertex_corner_clipped returned false) and the vertex is a rim vertex of a thin blade:
        /// among its convex edges at least two join faces whose normals are antiparallel within <see cref="NearRazorSumLength"/>, and one of the two faces belongs to a patch of
        /// several coplanar faces. Derivation: the normal of such a patch is the mean of its faces' normals, up to acos(CoplanarDotThreshold) = 1.4e-5 rad off the crease planes of the
        /// faces; for a pair of normals with |n1 + n2| of the same order, the bevel direction u = (n1 + n2) / |n1 + n2| of the wedge is set by that tilt, not by the rim, the corners of the
        /// rim vertices have fewer than three distinct normals (or no strict cone axis) and are dropped, and the offset has a notch at each of them, a result vertex on the input surface.
        /// A vertex in the middle of a straight tip (the two near-antiparallel edges are collinear, a subdivided knife edge) is not a rim vertex: its missing corner is correct, the two collinear wedges share their cap (#2051).
        /// </summary>
        /// <summary> (#2062) per face, the number of faces of its patch (the faces with the same patch id; -1, the patch id of an invalid face, counts its own group) </summary>
        internal static int[] patch_face_counts(int[] patchId)
        {
            var count = new Dictionary<int, int>();
            foreach (int pid in patchId) { count.TryGetValue(pid, out int c); count[pid] = c + 1; }
            var result = new int[patchId.Length];
            for (int t = 0; t < patchId.Length; ++t) result[t] = count[patchId[t]];
            return result;
        }

        internal static bool thin_rim_corner_lost(List<ConvexEdgeInfo> edgesAtV, int v, HashSet<int> umbSet, Vector3d[] workVerts, Vector3d[] faceNormal, int[] patchFaces)
        {
            if (edgesAtV == null)
                return false;
            var nearDirs = new List<Vector3d>(2);
            bool merged = false;
            for (int i = 0; i < edgesAtV.Count; ++i) {
                var e = edgesAtV[i];
                if (!umbSet.Contains(e.triA) && !umbSet.Contains(e.triB))
                    continue;
                if ((faceNormal[e.triA] + faceNormal[e.triB]).Length > NearRazorSumLength)
                    continue;
                // (the direction of the edge away from the vertex)
                Vector3d d = workVerts[e.endU == v ? e.endV : e.endU] - workVerts[v];
                double len = d.Length;
                if (!(len > 0))
                    continue;
                nearDirs.Add(d / len);
                // (a merged patch: the canonical normal was written over the normals of its faces, so it differs from the face's own normal by rounding or more)
                merged |= patchFaces[e.triA] > 1 || patchFaces[e.triB] > 1;
            }
            if (!merged)
                return false;
            // a rim vertex has two such edges that are not the two halves of one straight tip: their directions away from the vertex are not opposite (the vertex of a straight tip, a
            // subdivided knife edge, needs no corner: the two collinear wedges share their cap, #2051)
            for (int i = 0; i < nearDirs.Count; ++i)
                for (int j = i + 1; j < nearDirs.Count; ++j)
                    if (-nearDirs[i].Dot(nearDirs[j]) <= CoplanarDotThreshold)
                        return true;
            return false;
        }

        static int collect_umbrella_convex_edges(List<ConvexEdgeInfo> edgesAtV, HashSet<int> umbSet,
            out List<(Vector3d n, double rhs)> extraPlanes)
        {
            extraPlanes = null;
            if (edgesAtV == null || edgesAtV.Count == 0)
                return 0;
            int count = 0;
            for (int i = 0; i < edgesAtV.Count; ++i) {
                var e = edgesAtV[i];
                bool inA = umbSet.Contains(e.triA);
                bool inB = umbSet.Contains(e.triB);
                if (!inA && !inB)
                    continue;
                count++;
                if (e.bevel.HasValue) {
                    if (extraPlanes == null) extraPlanes = new List<(Vector3d, double)>(2);
                    extraPlanes.Add(e.bevel.Value);
                }
                if (!(inA && inB) && e.partnerNormals.HasValue) {
                    // Cross-shell non-manifold convex sector: include the partner face plane (rhs = 1.0 in d-normalized coords)
                    // so neither shell's single-umbrella corner overshoots the cross-shell wedge.
                    if (extraPlanes == null) extraPlanes = new List<(Vector3d, double)>(2);
                    Vector3d partnerN = inA ? e.partnerNormals.Value.nB : e.partnerNormals.Value.nA;
                    extraPlanes.Add((partnerN, double.NaN)); // NaN sentinel signals unit face plane (rhs = d)
                }
            }
            return count;
        }

        /// <summary>
        /// Sorts an even-valence non-manifold edge cyclically using exact Orient3d radial order, arranges same-ray
        /// coplanar opposite-winding ties to alternate cleanly with their cyclic neighbors (handling both touching
        /// exterior solids and cavity-touching-wall edges), links interior umbrella pairs, and collects the &gt; pi sectors and the material sectors &lt; pi (own convex edges, #1956).
        /// </summary>
        static void collect_nonmanifold_sectors(Vector3d[] workVerts, Vector3d[] faceNormals, int uRef, int vRef,
            List<HalfEdgeInc> inc, Dictionary<long, List<int>> vertTriAdj, List<NonManifoldSector> sectorsOut)
        {
            int fwd = 0, rev = 0;
            for (int i = 0; i < inc.Count; ++i) {
                if (inc[i].u == uRef && inc[i].v == vRef) fwd++;
                else if (inc[i].u == vRef && inc[i].v == uRef) rev++;
            }
            if (fwd != rev || fwd == 0)
                return;

            Vector3d pa = workVerts[uRef], pb = workVerts[vRef];
            Vector3d refOpp = workVerts[inc[0].opp];
            // Oriented unit half-plane normal of inc[0]: (pb - pa) x (opp - pa) normalized, immune to cancellation/underflow.
            Vector3d refNormal = (inc[0].u == uRef ? 1.0 : -1.0) * faceNormals[inc[0].tri];

            var sorted = new List<HalfEdgeInc>(inc);
            sorted.Sort((a, b) => compare_radial_exact(pa, pb, refOpp, refNormal, uRef, workVerts, faceNormals, a, b));

            // Adjust same-ray coplanar groups (where Orient3d == 0 and same half-plane) so their internal fwd/rev
            // order alternates cleanly with the preceding distinct-ray face (handles both exterior touch & cavity touch).
            // Start traversal from an unbalanced group (e.g. a singleton ray) when one exists so every balanced group
            // inspects an already-finalized predecessor regardless of which ray inc[0] landed on.
            int m = sorted.Count;
            var groupStart = new List<int>();
            for (int i = 0; i < m; ++i) {
                if (i == 0 || !same_radial_ray(pa, pb, refOpp, refNormal, uRef, workVerts, faceNormals, sorted[i - 1], sorted[i]))
                    groupStart.Add(i);
            }
            int ng = groupStart.Count;
            if (ng > 1) {
                int startG = 0;
                for (int g = 0; g < ng; ++g) {
                    int sIdx = groupStart[g];
                    int eIdx = g + 1 < ng ? groupStart[g + 1] : m;
                    int gf = 0, gr = 0;
                    for (int j = sIdx; j < eIdx; ++j) {
                        if (sorted[j].u == uRef) gf++;
                        else gr++;
                    }
                    if (gf != gr) {
                        startG = g;
                        break;
                    }
                }
                for (int step = 0; step < ng; ++step) {
                    int g = (startG + step) % ng;
                    int sIdx = groupStart[g];
                    int eIdx = g + 1 < ng ? groupStart[g + 1] : m;
                    if (eIdx - sIdx < 2) continue;
                    int prevIdx = (sIdx - 1 + m) % m;
                    bool prevIsFwd = sorted[prevIdx].u == uRef;
                    var fwdList = new List<HalfEdgeInc>();
                    var revList = new List<HalfEdgeInc>();
                    for (int j = sIdx; j < eIdx; ++j) {
                        if (sorted[j].u == uRef) fwdList.Add(sorted[j]);
                        else revList.Add(sorted[j]);
                    }
                    bool wantFwd = !prevIsFwd;
                    int fi = 0, ri = 0;
                    for (int j = sIdx; j < eIdx; ++j) {
                        if ((wantFwd && fi < fwdList.Count) || ri >= revList.Count)
                            sorted[j] = fwdList[fi++];
                        else
                            sorted[j] = revList[ri++];
                        wantFwd = !wantFwd;
                    }
                }
            }

            for (int i = 0; i < m; ++i) {
                var cur = sorted[i];
                var nxt = sorted[(i + 1) % m];
                bool curFwd = cur.u == uRef;
                bool nxtFwd = nxt.u == uRef;
                if (curFwd == nxtFwd)
                    continue;

                int sectorOrient = ExactPredicates.Orient3d(pa, pb, workVerts[cur.opp], workVerts[nxt.opp]);
                bool sectorOverPi = sectorOrient < 0;

                if (!curFwd && nxtFwd) {
                    link_umbrella_tris(vertTriAdj, uRef, cur.tri, nxt.tri);
                    link_umbrella_tris(vertTriAdj, vRef, cur.tri, nxt.tri);
                    if (sectorOverPi) {
                        sectorsOut.Add(new NonManifoldSector {
                            uRef = uRef, vRef = vRef, triA = nxt.tri, triB = cur.tri, oppA = nxt.opp, isExterior = false
                        });
                    } else if (sectorOrient > 0) {
                        // (#1956) a material sector of less than pi: a convex edge of its own solid, as a manifold edge of two faces
                        sectorsOut.Add(new NonManifoldSector {
                            uRef = uRef, vRef = vRef, triA = nxt.tri, triB = cur.tri, oppA = nxt.opp, isExterior = false, ownConvex = true
                        });
                    }
                } else if (curFwd && !nxtFwd) {
                    if (sectorOverPi) {
                        sectorsOut.Add(new NonManifoldSector {
                            uRef = uRef, vRef = vRef, triA = cur.tri, triB = nxt.tri, oppA = cur.opp, isExterior = true
                        });
                    }
                }
            }
        }

        static bool same_radial_ray(Vector3d pa, Vector3d pb, Vector3d refOpp, Vector3d refNormal, int uRef,
            Vector3d[] workVerts, Vector3d[] faceNormals, HalfEdgeInc a, HalfEdgeInc b)
        {
            Vector3d oa = workVerts[a.opp], ob = workVerts[b.opp];
            return radial_half(pa, pb, refOpp, refNormal, uRef, workVerts, faceNormals, a)
                == radial_half(pa, pb, refOpp, refNormal, uRef, workVerts, faceNormals, b)
                && ExactPredicates.Orient3d(pa, pb, oa, ob) == 0;
        }

        static int compare_radial_exact(Vector3d pa, Vector3d pb, Vector3d refOpp, Vector3d refNormal, int uRef,
            Vector3d[] workVerts, Vector3d[] faceNormals, HalfEdgeInc a, HalfEdgeInc b)
        {
            if (a.tri == b.tri) return 0;
            Vector3d oa = workVerts[a.opp], ob = workVerts[b.opp];
            int ha = radial_half(pa, pb, refOpp, refNormal, uRef, workVerts, faceNormals, a);
            int hb = radial_half(pa, pb, refOpp, refNormal, uRef, workVerts, faceNormals, b);
            if (ha != hb) return ha.CompareTo(hb);
            int o = ExactPredicates.Orient3d(pa, pb, oa, ob);
            if (o != 0) return o > 0 ? -1 : 1;
            bool aFwd = a.u == uRef;
            bool bFwd = b.u == uRef;
            if (aFwd != bFwd) return aFwd ? -1 : 1;
            return a.tri.CompareTo(b.tri);
        }

        static int radial_half(Vector3d pa, Vector3d pb, Vector3d refOpp, Vector3d refNormal, int uRef,
            Vector3d[] workVerts, Vector3d[] faceNormals, HalfEdgeInc e)
        {
            int o = ExactPredicates.Orient3d(pa, pb, refOpp, workVerts[e.opp]);
            if (o > 0) return 0;
            if (o < 0) return 1;
            Vector3d eNormal = (e.u == uRef ? 1.0 : -1.0) * faceNormals[e.tri];
            return eNormal.Dot(refNormal) >= 0 ? 0 : 1;
        }

        static List<List<int>> partition_vertex_umbrellas(int v, List<int> incTris, Dictionary<long, List<int>> vertTriAdj)
        {
            var result = new List<List<int>>(1);
            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            for (int i = 0; i < incTris.Count; ++i) {
                int seed = incTris[i];
                if (!visited.Add(seed)) continue;
                var comp = new List<int>();
                queue.Enqueue(seed);
                while (queue.Count > 0) {
                    int cur = queue.Dequeue();
                    comp.Add(cur);
                    if (vertTriAdj.TryGetValue(vt_key(v, cur), out var nbrs)) {
                        for (int j = 0; j < nbrs.Count; ++j) {
                            int nb = nbrs[j];
                            if (visited.Add(nb))
                                queue.Enqueue(nb);
                        }
                    }
                }
                comp.Sort();
                result.Add(comp);
            }
            return result;
        }

        static double anchored_signed_volume(Vector3d[] verts, List<Index3i> tris)
        {
            int nv = verts.Length;
            var parent = new int[nv];
            for (int i = 0; i < nv; ++i) parent[i] = i;
            for (int i = 0; i < tris.Count; ++i) {
                Index3i f = tris[i];
                dsu_union(parent, f.a, f.b);
                dsu_union(parent, f.b, f.c);
            }
            var compAnchor = new int[nv];
            for (int i = 0; i < nv; ++i) compAnchor[i] = -1;
            double sum = 0;
            for (int i = 0; i < tris.Count; ++i) {
                Index3i f = tris[i];
                int root = dsu_find(parent, f.a);
                if (compAnchor[root] < 0) compAnchor[root] = f.a;
                Vector3d o = verts[compAnchor[root]];
                Vector3d a = verts[f.a] - o;
                Vector3d b = verts[f.b] - o;
                Vector3d c = verts[f.c] - o;
                sum += a.Cross(b).Dot(c);
            }
            return sum / 6.0;
        }

        static int dsu_find(int[] parent, int x)
        {
            while (parent[x] != x) {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        static void dsu_union(int[] parent, int a, int b)
        {
            int ra = dsu_find(parent, a), rb = dsu_find(parent, b);
            if (ra != rb) parent[rb] = ra;
        }

        static void append_canonical_quad(DMesh3 dst, int a0, int b0, int b1, int a1, int aId, int bId)
        {
            if (aId < bId) {
                dst.AppendTriangle(a0, b0, b1);
                dst.AppendTriangle(a0, b1, a1);
            } else {
                dst.AppendTriangle(a0, b0, a1);
                dst.AppendTriangle(b0, b1, a1);
            }
        }

        static bool append_prism(DMesh3 dst, Vector3d a0, Vector3d b0, Vector3d c0,
            Vector3d a1, Vector3d b1, Vector3d c1, int idA, int idB, int idC)
        {
            if (ExactPredicates.Orient3d(a0, b0, c0, a1) <= 0)
                return false;
            int ia0 = dst.AppendVertex(a0), ib0 = dst.AppendVertex(b0), ic0 = dst.AppendVertex(c0);
            int ia1 = dst.AppendVertex(a1), ib1 = dst.AppendVertex(b1), ic1 = dst.AppendVertex(c1);
            dst.AppendTriangle(ia0, ic0, ib0);
            dst.AppendTriangle(ia1, ib1, ic1);
            append_canonical_quad(dst, ia0, ib0, ib1, ia1, idA, idB);
            append_canonical_quad(dst, ib0, ic0, ic1, ib1, idB, idC);
            append_canonical_quad(dst, ic0, ia0, ia1, ic1, idC, idA);
            return true;
        }

        /// <summary>
        /// Emits the closed convex mitered (or bevel-clamped) wedge along a convex dihedral edge (pa -> pb).
        /// Fast path emits an explicit extruded convex prism matching the adjacent face prisms bit-for-bit on their
        /// canonical diagonals; when an asymmetric endpoint face plane would be protruded by the miter (e.g. a hip
        /// roof ridge meeting a shallower hip face), the wedge is clipped cleanly against the violating endpoint plane(s).
        /// </summary>
        static bool emit_edge_wedge(DMesh3 dst, Vector3d pa, Vector3d pb, int idA, int idB, Vector3d pc0,
            Vector3d n1, Vector3d n2, double d, double miterLimit, bool isNegSide, int refTriA, int refTriB,
            List<List<int>>[] vertUmbrellas, Dictionary<long, int> vertTriToUmb, Vector3d[] faceNormals,
            out (Vector3d n, double rhs)? bevelPlane)
        {
            bevelPlane = null;

            // Cross-section polygon in cyclic order around (pb - pa): [0, d*n1, miter/bevel..., d*n2].
            var profile = new List<Vector3d>(5) { Vector3d.Zero, d * n1 };

            Vector3d sum = n1 + n2;
            double sumLen = sum.Length;
            if (sumLen > 1e-12) {
                Vector3d u = sum / sumLen;
                // (#2051) the miter and bevel points are computed from the two normals in a fixed order (the lexicographically smaller one first), whichever of them the caller
                // lists first: the wedges of two collinear edges that meet at a vertex (a straight crease of two coplanar patches with a vertex in its middle) list the faces in
                // either order, and u . n1 and u . n2 differ in the last bit; the cap they share at that vertex then differed by an ulp, and the exact union kept the
                // hair-thin membrane between the two caps, a result vertex on the input surface
                bool swapped = n2.x < n1.x || (n2.x == n1.x && (n2.y < n1.y || (n2.y == n1.y && n2.z < n1.z)));
                Vector3d m1 = swapped ? n2 : n1;
                double cosAlpha = MathUtil.Clamp(u.Dot(m1), 1e-15, 1.0);
                double miterRatio = 1.0 / cosAlpha;
                if (miterRatio <= miterLimit) {
                    profile.Add((d * miterRatio) * u);
                } else {
                    double sinAlpha = Math.Sqrt(Math.Max(0.0, 1.0 - cosAlpha * cosAlpha));
                    Vector3d w = m1 - cosAlpha * u;
                    double wLen = w.Length;
                    double s = sinAlpha > 1e-12 ? (1.0 - miterLimit * cosAlpha) / sinAlpha : 0.0;
                    if (sinAlpha > 1e-12 && wLen > 1e-12 && s > Math.Min(1e-7 * miterLimit, 1e-6)) {
                        w /= wLen;
                        // (b1 is near the smaller normal, b2 near the other: the profile lists the one near n1 first)
                        Vector3d bSmall = d * (miterLimit * u + s * w);
                        Vector3d bLarge = d * (miterLimit * u - s * w);
                        Vector3d b1 = swapped ? bLarge : bSmall;
                        Vector3d b2 = swapped ? bSmall : bLarge;
                        // Guard against double-precision rounding collapse at either endpoint (pa or pb) when d is near
                        // MinRelativeDistance: check all three fan triangles at both pa and pb symmetrically, falling back
                        // to the single-vertex bevel apex (d * miterLimit) * u instead of dropping the edge wedge.
                        Vector3d a0Chk = pa + profile[0], b0Chk = pb + profile[0];
                        int s0 = ExactPredicates.Orient3d(a0Chk, pa + profile[1], pa + b1, b0Chk);
                        int s1 = ExactPredicates.Orient3d(a0Chk, pa + b1, pa + b2, b0Chk);
                        int s2 = ExactPredicates.Orient3d(a0Chk, pa + b2, pa + d * n2, b0Chk);
                        int s0b = ExactPredicates.Orient3d(b0Chk, pb + b1, pb + profile[1], a0Chk);
                        int s1b = ExactPredicates.Orient3d(b0Chk, pb + b2, pb + b1, a0Chk);
                        int s2b = ExactPredicates.Orient3d(b0Chk, pb + d * n2, pb + b2, a0Chk);
                        bevelPlane = (u, miterLimit * d);
                        if (s0 != 0 && s1 == s0 && s2 == s0 && s0b == s0 && s1b == s0 && s2b == s0) {
                            profile.Add(b1);
                            profile.Add(b2);
                        } else {
                            profile.Add((d * miterLimit) * u);
                        }
                    } else {
                        bevelPlane = (u, miterLimit * d);
                        profile.Add((d * miterLimit) * u);
                    }
                }
            } else {
                // Exact or near-180-degree razor fold (n1 ~ -n2): emit orthogonal bevel cap at MiterLimit * d.
                if (!safe_normalize(pb - pa, out Vector3d edgeUnit, out _))
                    return false;
                // (the same normal whichever of the two the caller lists first, #2051: two collinear wedges share their cap at the vertex between them)
                Vector3d outDir = (n2.x < n1.x || (n2.x == n1.x && (n2.y < n1.y || (n2.y == n1.y && n2.z < n1.z))) ? n2 : n1).Cross(edgeUnit);
                double oLen = outDir.Length;
                if (!(oLen > 1e-12))
                    return false;
                Vector3d u = outDir / oLen;
                if (u.Dot(pc0 - pa) > 0)
                    u = -u;
                Vector3d b1 = d * (n1 + miterLimit * u);
                Vector3d b2 = d * (n2 + miterLimit * u);
                bevelPlane = (u, miterLimit * d);
                profile.Add(b1);
                profile.Add(b2);
            }

            profile.Add(d * n2);

            // Verify consistent strictly non-zero orientation across every fan triangle of the cross-section at both pa and pb.
            int k = profile.Count;
            Vector3d a0 = pa + profile[0], b0 = pb + profile[0];
            int firstSign = ExactPredicates.Orient3d(a0, pa + profile[1], pa + profile[2], b0);
            if (firstSign == 0 || ExactPredicates.Orient3d(b0, pb + profile[2], pb + profile[1], a0) != firstSign)
                return false;
            for (int i = 2; i < k - 1; ++i) {
                if (ExactPredicates.Orient3d(a0, pa + profile[i], pa + profile[i + 1], b0) != firstSign
                    || ExactPredicates.Orient3d(b0, pb + profile[i + 1], pb + profile[i], a0) != firstSign)
                    return false;
            }
            if (firstSign < 0) {
                Vector3d tmpP = pa; pa = pb; pb = tmpP;
                int tmpId = idA; idA = idB; idB = tmpId;
            }

            // Check whether any convex capping face plane (distinct from n1, n2, with n . (other - vPos) < 0)
            // in idA's or idB's umbrella(s) is violated by the unclipped wedge miter.
            double sideSign = isNegSide ? -1.0 : +1.0;
            List<(Vector3d n, Vector3d origin, double offset)> clipPlanes = null;
            collect_violated_endpoint_planes(idA, refTriA, refTriB, pa, pb, profile, n1, n2, d, sideSign, vertUmbrellas, vertTriToUmb, faceNormals, ref clipPlanes);
            collect_violated_endpoint_planes(idB, refTriA, refTriB, pb, pa, profile, n1, n2, d, sideSign, vertUmbrellas, vertTriToUmb, faceNormals, ref clipPlanes);

            if (clipPlanes != null) {
                // Asymmetric convex corner (e.g. hip roof ridge): clip wedge polyhedron directly in work coordinates
                // using origin-shifted plane evaluations so unclipped vertices stay bit-identical to adjacent face prisms
                // while clipEps remains tiny relative to d even at MinRelativeDistance (1e-12).
                var poly = ConvexPolyhedron.CreateExtrudedPrism(pa, pb, profile, idA, idB, isNegSide);
                double clipEps = Math.Max(1e-11 * d, 1e-15 * Math.Max(max_abs(pa), max_abs(pb)));
                for (int i = 0; i < clipPlanes.Count; ++i) {
                    if (!poly.Clip(clipPlanes[i].n, clipPlanes[i].origin, clipPlanes[i].offset, clipEps))
                        return false;
                }
                return poly.EmitScaled(dst, Vector3d.Zero, 1.0, minVol6: 1e-12 * d * d * d);
            }

            var va = new int[k];
            var vb = new int[k];
            for (int i = 0; i < k; ++i) {
                va[i] = dst.AppendVertex(pa + profile[i]);
                vb[i] = dst.AppendVertex(pb + profile[i]);
            }

            // End caps at pa (outward -edgeDir) and pb (outward +edgeDir)
            for (int i = 1; i < k - 1; ++i) {
                dst.AppendTriangle(va[0], va[i + 1], va[i]);
                dst.AppendTriangle(vb[0], vb[i], vb[i + 1]);
            }

            // Side quads with exact canonical diagonals matching both +n and -n face prisms
            for (int i = 0; i < k; ++i) {
                int j = (i + 1) % k;
                if (i == 0 && isNegSide) {
                    append_canonical_quad(dst, va[1], vb[1], vb[0], va[0], idA, idB);
                } else if (i == k - 1) {
                    if (isNegSide)
                        append_canonical_quad(dst, vb[k - 1], va[k - 1], va[0], vb[0], idB, idA);
                    else
                        append_canonical_quad(dst, va[0], vb[0], vb[k - 1], va[k - 1], idA, idB);
                } else {
                    append_canonical_quad(dst, vb[i], va[i], va[j], vb[j], idB, idA);
                }
            }
            return true;
        }

        static void collect_violated_endpoint_planes(int vId, int refTriA, int refTriB, Vector3d vPos, Vector3d otherPos,
            List<Vector3d> profile, Vector3d n1, Vector3d n2, double d, double sideSign, List<List<int>>[] vertUmbrellas,
            Dictionary<long, int> vertTriToUmb, Vector3d[] faceNormals,
            ref List<(Vector3d n, Vector3d origin, double offset)> clipPlanes)
        {
            if (vertUmbrellas[vId] == null)
                return;
            if (!safe_normalize(otherPos - vPos, out Vector3d edgeUnit, out _))
                return;

            int uiA = vertTriToUmb.TryGetValue(vt_key(vId, refTriA), out int aIdx) ? aIdx : -1;
            int uiB = (refTriB != refTriA && vertTriToUmb.TryGetValue(vt_key(vId, refTriB), out int bIdx)) ? bIdx : -1;
            if (uiA >= 0)
                collect_violated_umbrella_planes(vertUmbrellas[vId][uiA], vPos, edgeUnit, profile, n1, n2, d, sideSign, faceNormals, ref clipPlanes);
            if (uiB >= 0 && uiB != uiA)
                collect_violated_umbrella_planes(vertUmbrellas[vId][uiB], vPos, edgeUnit, profile, n1, n2, d, sideSign, faceNormals, ref clipPlanes);
        }

        static void collect_violated_umbrella_planes(List<int> umb, Vector3d vPos, Vector3d edgeUnit,
            List<Vector3d> profile, Vector3d n1, Vector3d n2, double d, double sideSign, Vector3d[] faceNormals,
            ref List<(Vector3d n, Vector3d origin, double offset)> clipPlanes)
        {
            // Trigger clipping only for convex endpoint capping planes (n . edgeUnit < 0) that the unclipped
            // miter genuinely protrudes past (> 0.1% of d). Never clip against concave walls rising along the edge.
            double tol = d * (1.0 + 1e-3);
            for (int i = 0; i < umb.Count; ++i) {
                Vector3d n = sideSign * faceNormals[umb[i]];
                if (n.Dot(n1) > CoplanarDotThreshold || n.Dot(n2) > CoplanarDotThreshold)
                    continue;
                if (n.Dot(edgeUnit) >= -1e-6)
                    continue;
                bool violated = false;
                for (int p = 1; p < profile.Count; ++p) {
                    if (n.Dot(profile[p]) > tol) {
                        violated = true;
                        // Stryker disable once Statement: violated is already true, so the remaining profile points cannot change it
                        break;
                    }
                }
                if (violated) {
                    if (clipPlanes == null) clipPlanes = new List<(Vector3d, Vector3d, double)>(2);
                    bool dup = false;
                    for (int c = 0; c < clipPlanes.Count; ++c) {
                        if (clipPlanes[c].n.Dot(n) > CoplanarDotThreshold
                            && Math.Abs(n.Dot(vPos - clipPlanes[c].origin) + (d - clipPlanes[c].offset)) <= 1e-9 * d) {
                            dup = true;
                            // Stryker disable once Statement: dup is already true; the remaining planes cannot unset it
                            break;
                        }
                    }
                    if (!dup) clipPlanes.Add((n, vPos, d));
                }
            }
        }

        /// <summary>
        /// Emits the closed convex mitered corner polyhedron for a vertex umbrella via exact indexed half-space
        /// clipping in normalized local offset coordinates (delta / d). Handles arbitrary vertex valences, sharp
        /// bevel-clamped acute apices, asymmetric convex corners (hip roofs), gently curved surfaces, and open rims.
        /// </summary>
        static bool emit_vertex_corner_clipped(DMesh3 dst, int v, List<int> umbrella, HashSet<int> umbSet,
            Vector3d[] workVerts, List<Index3i> tris, Vector3d[] faceNormals, double side,
            List<(Vector3d n, double rhs)> extraPlanes, List<(int tri, int otherVert, int oppVert)> bndAtV,
            double d, double miterLimit)
        {
            // 1. Collect deduplicated face normals and extra bevel/partner planes for this umbrella.
            var normals = new List<Vector3d>(umbrella.Count);
            // Stryker disable once Arithmetic: initial capacity only
            var planes = new List<(Vector3d n, double rhs)>(umbrella.Count * 2 + 4);
            Vector3d vPos = workVerts[v];
            Vector3d normalSum = Vector3d.Zero;

            for (int i = 0; i < umbrella.Count; ++i) {
                int tid = umbrella[i];
                Vector3d n = side * faceNormals[tid];
                bool dup = false;
                for (int j = 0; j < normals.Count; ++j) {
                    if (normals[j].Dot(n) > CoplanarDotThreshold) { dup = true; break; }
                }
                if (!dup) {
                    normals.Add(n);
                    planes.Add((n, 1.0));
                    normalSum += n;
                }
            }
            if (normals.Count < 3)
                return false;

            // Collect incident edge directions first so they can also supply a strict supporting axis for acute corners.
            // Stryker disable once Arithmetic: initial capacity only
            var rawEdgePlanes = new List<(Vector3d dir, double rhs, double maxLenNorm)>(umbrella.Count + 2);
            for (int i = 0; i < umbrella.Count; ++i) {
                Index3i f = tris[umbrella[i]];
                add_unique_edge_plane(rawEdgePlanes, vPos, f.a == v ? workVerts[f.b] : workVerts[f.a], d, 0.02);
                add_unique_edge_plane(rawEdgePlanes, vPos, f.c == v ? workVerts[f.b] : workVerts[f.c], d, 0.02);
            }

            // Find a strict supporting axis nAvg of the normal cone (nAvg . n_i > 1e-9 for all i):
            //   1) Try normalized sum of face normals (balanced/curved corners).
            //   2) Fallback to normalized negative sum of incident edge directions (acute asymmetric base corners).
            //   3) Fallback to dual-cone half-space intersection of [-1,1]^3 clipped by (-n_i . x <= 0) and its centroid
            //      (avoids O(k^4) combinatorial search on high-valence non-convex/saddle stars).
            bool hasBackStop = try_strict_cone_axis(normals, normalSum, out Vector3d nAvg);
            if (!hasBackStop) {
                Vector3d negEdgeSum = Vector3d.Zero;
                for (int i = 0; i < rawEdgePlanes.Count; ++i) negEdgeSum -= rawEdgePlanes[i].dir;
                hasBackStop = try_strict_cone_axis(normals, negEdgeSum, out nAvg);
            }
            if (!hasBackStop) {
                var dualCone = ConvexPolyhedron.CreateBox(1.0);
                bool feasible = true;
                for (int i = 0; i < normals.Count; ++i) {
                    if (!dualCone.Clip(-normals[i], 0.0, 1e-12)) {
                        feasible = false;
                        break;
                    }
                }
                if (feasible) {
                    var coneUsed = dualCone.CollectUsedVertexIndices();
                    Vector3d centroid = Vector3d.Zero;
                    for (int i = 0; i < coneUsed.Count; ++i)
                        centroid += dualCone.Verts[coneUsed[i]];
                    hasBackStop = try_strict_cone_axis(normals, centroid, out nAvg);
                }
            }

            var edgePlanes = rawEdgePlanes;
            if (!hasBackStop) {
                for (int i = 0; i < edgePlanes.Count; ++i)
                    edgePlanes[i] = (edgePlanes[i].dir, 0.0, edgePlanes[i].maxLenNorm);
            }

            if (extraPlanes != null) {
                for (int i = 0; i < extraPlanes.Count; ++i) {
                    double normRhs = double.IsNaN(extraPlanes[i].rhs) ? 1.0 : extraPlanes[i].rhs / d;
                    add_unique_plane_norm(planes, extraPlanes[i].n, normRhs);
                }
            }

            // Collect outward boundary-rim clipping planes for open-sheet umbrellas so convex/curved rims stay flush.
            // Skip any rim plane that cuts into another vertex of the same umbrella (reflex boundary corner).
            List<Vector3d> rimPlanes = null;
            if (bndAtV != null) {
                for (int i = 0; i < bndAtV.Count; ++i) {
                    var be = bndAtV[i];
                    if (!umbSet.Contains(be.tri)) continue;
                    if (!safe_normalize(workVerts[be.otherVert] - vPos, out Vector3d edgeUnit, out _)) continue;
                    Vector3d nFace = side * faceNormals[be.tri];
                    if (!safe_normalize(nFace.Cross(edgeUnit), out Vector3d rimOut, out _)) continue;
                    if (rimOut.Dot(workVerts[be.oppVert] - vPos) > 0)
                        rimOut = -rimOut;
                    if (rim_cuts_umbrella(rimOut, v, vPos, umbrella, workVerts, tris))
                        continue;
                    if (rimPlanes == null) rimPlanes = new List<Vector3d>(2);
                    bool dup = false;
                    for (int j = 0; j < rimPlanes.Count; ++j) {
                        if (rimPlanes[j].Dot(rimOut) > CoplanarDotThreshold) { dup = true; break; }
                    }
                    if (!dup) rimPlanes.Add(rimOut);
                }
            }

            // 2. Build initial box [-B, +B]^3 and clip by face planes, bevel/partner planes, back-stop, and rim planes.
            double B = 16.0;
            while (B < 4.0 * miterLimit) B *= 2.0;
            double clipEps = Math.Max(1e-11, 1e-13 * B);
            double boundLimit = 0.5 * B;

            var poly = ConvexPolyhedron.CreateBox(B);
            for (int i = 0; i < planes.Count; ++i) {
                if (!poly.Clip(planes[i].n, planes[i].rhs, clipEps))
                    return false;
            }
            if (hasBackStop) {
                double backStopRhs = 0.01;
                for (int i = 0; i < edgePlanes.Count; ++i)
                    backStopRhs = Math.Min(backStopRhs, 0.25 * edgePlanes[i].maxLenNorm);
                if (!poly.Clip(-nAvg, backStopRhs, clipEps))
                    return false;
            }
            if (rimPlanes != null) {
                for (int i = 0; i < rimPlanes.Count; ++i) {
                    if (!poly.Clip(rimPlanes[i], 0.0, clipEps))
                        return false;
                }
            }

            // 3. On strictly pointed cones (hasBackStop):
            //    (a) Pre-clamp symmetrically along +nAvg at MiterLimit BEFORE edgePlanes/boundLimit rejection.
            //        When the symmetric nAvg bevel cap is applied, do NOT apply an asymmetric single-vertex oblique cut
            //        to its tied rim corners (preserving exact symmetry and permutation/rotation invariance).
            //    (b) Otherwise, if oblique true outer apices exceed MiterLimit (e.g. asymmetric hip roof with
            //        nAvg . p <= MiterLimit < |p|), clip ALL oblique true outer apices exceeding MiterLimit simultaneously.
            //    (c) Relax edgePlanes ONLY for true outer shifted-face / bevel-cap apices (strictly in the positive
            //        dual cone n_i . p > 0 for all face normals, with >= 3 active planes), never for sideways pancakes.
            bool appliedBevelCap = false;
            if (hasBackStop) {
                var preUsed = poly.CollectUsedVertexIndices();
                bool exceedsAlongAxis = false;
                for (int i = 0; i < preUsed.Count; ++i) {
                    Vector3d p = poly.Verts[preUsed[i]];
                    if (nAvg.Dot(p) > miterLimit * (1.0 + 1e-5)) {
                        exceedsAlongAxis = true;
                        // Stryker disable once Statement: exceedsAlongAxis is already true; the remaining vertices cannot unset it
                        break;
                    }
                }
                if (exceedsAlongAxis) {
                    if (!poly.Clip(nAvg, miterLimit, clipEps))
                        return false;
                    add_unique_plane_norm(planes, nAvg, miterLimit);
                    appliedBevelCap = true;
                    preUsed = poly.CollectUsedVertexIndices();
                } else {
                    // Clip all oblique true outer apices exceeding MiterLimit simultaneously (symmetric, no secondary spike).
                    double clampThresh = miterLimit * (1.0 + 1e-5);
                    var clipDirs = new List<Vector3d>(4);
                    for (int i = 0; i < preUsed.Count; ++i) {
                        Vector3d p = poly.Verts[preUsed[i]];
                        if (Math.Abs(p.x) >= boundLimit || Math.Abs(p.y) >= boundLimit || Math.Abs(p.z) >= boundLimit)
                            continue;
                        if (!is_true_outer_apex(normals, planes, p))
                            continue;
                        double plen = p.Length;
                        if (plen > clampThresh)
                            add_unique_dir(clipDirs, p / plen);
                    }
                    if (clipDirs.Count > 0) {
                        for (int i = 0; i < clipDirs.Count; ++i) {
                            if (!poly.Clip(clipDirs[i], miterLimit, clipEps))
                                return false;
                            add_unique_plane_norm(planes, clipDirs[i], miterLimit);
                        }
                        appliedBevelCap = true;
                        preUsed = poly.CollectUsedVertexIndices();
                    }
                }

                for (int i = 0; i < preUsed.Count; ++i) {
                    Vector3d p = poly.Verts[preUsed[i]];
                    if (Math.Abs(p.x) >= boundLimit || Math.Abs(p.y) >= boundLimit || Math.Abs(p.z) >= boundLimit)
                        continue;
                    if (!is_true_outer_apex(normals, planes, p))
                        continue;
                    for (int e = 0; e < edgePlanes.Count; ++e) {
                        double proj = edgePlanes[e].dir.Dot(p);
                        if (proj > edgePlanes[e].rhs) {
                            double relaxed = Math.Min(edgePlanes[e].maxLenNorm, proj + 0.02);
                            if (relaxed > edgePlanes[e].rhs)
                                edgePlanes[e] = (edgePlanes[e].dir, relaxed, edgePlanes[e].maxLenNorm);
                        }
                    }
                }
            }

            // 4. Clip by incident edge half-spaces.
            for (int i = 0; i < edgePlanes.Count; ++i) {
                if (!poly.Clip(edgePlanes[i].dir, edgePlanes[i].rhs, clipEps))
                    return false;
            }

            // 5. Reject unbounded saddle corners (any surviving vertex reaching the artificial box boundary).
            var used = poly.CollectUsedVertexIndices();
            if (used.Count < 4)
                return false;
            for (int i = 0; i < used.Count; ++i) {
                Vector3d p = poly.Verts[used[i]];
                if (Math.Abs(p.x) >= boundLimit || Math.Abs(p.y) >= boundLimit || Math.Abs(p.z) >= boundLimit)
                    return false;
            }

            // 6. Final symmetric bevel clamp for corners that did not already receive a bevel cap in Step 3:
            //    clip all protruding directions exceeding MiterLimit simultaneously.
            if (!appliedBevelCap) {
                double clampThresh = miterLimit * (1.0 + 1e-5);
                var clipDirs = new List<Vector3d>(4);
                for (int i = 0; i < used.Count; ++i) {
                    Vector3d p = poly.Verts[used[i]];
                    double plen = p.Length;
                    if (plen > clampThresh)
                        add_unique_dir(clipDirs, p / plen);
                }
                for (int i = 0; i < clipDirs.Count; ++i) {
                    if (!poly.Clip(clipDirs[i], miterLimit, clipEps))
                        return false;
                }
            }

            return poly.EmitScaled(dst, vPos, d);
        }

        static void add_unique_dir(List<Vector3d> dirs, Vector3d u)
        {
            for (int i = 0; i < dirs.Count; ++i) {
                if (dirs[i].Dot(u) > CoplanarDotThreshold)
                    return;
            }
            dirs.Add(u);
        }

        static bool rim_cuts_umbrella(Vector3d rimOut, int v, Vector3d vPos, List<int> umbrella,
            Vector3d[] workVerts, List<Index3i> tris)
        {
            for (int i = 0; i < umbrella.Count; ++i) {
                Index3i f = tris[umbrella[i]];
                for (int k = 0; k < 3; ++k) {
                    int w = f[k];
                    // Stryker disable once Statement: for w == v the difference is zero, safe_normalize fails and the condition below is false
                    if (w == v) continue;
                    if (safe_normalize(workVerts[w] - vPos, out Vector3d diffUnit, out _) && rimOut.Dot(diffUnit) > 1e-6)
                        return true;
                }
            }
            return false;
        }

        static bool is_true_outer_apex(List<Vector3d> normals, List<(Vector3d n, double rhs)> planes, Vector3d p)
        {
            for (int i = 0; i < normals.Count; ++i) {
                if (normals[i].Dot(p) <= 1e-9)
                    return false;
            }
            int active = 0;
            for (int i = 0; i < planes.Count; ++i) {
                if (Math.Abs(planes[i].n.Dot(p) - planes[i].rhs) <= 1e-4) {
                    if (++active >= 3)
                        return true;
                }
            }
            return false;
        }

        static bool try_strict_cone_axis(List<Vector3d> normals, Vector3d candidate, out Vector3d axis)
        {
            axis = Vector3d.Zero;
            double len = candidate.Length;
            if (!(len > 1e-9) || !MathUtil.IsFinite(len))
                return false;
            Vector3d u = candidate / len;
            for (int i = 0; i < normals.Count; ++i) {
                if (u.Dot(normals[i]) <= 1e-9)
                    return false;
            }
            axis = u;
            return true;
        }

        static void add_unique_edge_plane(List<(Vector3d dir, double rhs, double maxLenNorm)> edgePlanes,
            Vector3d vPos, Vector3d otherPos, double d, double maxOverlap)
        {
            if (!safe_normalize(otherPos - vPos, out Vector3d dir, out double len))
                return;
            double lenNorm = len / d;
            double overlap = maxOverlap > 0 ? Math.Min(maxOverlap, 0.25 * lenNorm) : 0.0;
            for (int i = 0; i < edgePlanes.Count; ++i) {
                if (edgePlanes[i].dir.Dot(dir) > CoplanarDotThreshold) {
                    double rhs = Math.Min(edgePlanes[i].rhs, overlap);
                    double ml = Math.Min(edgePlanes[i].maxLenNorm, lenNorm);
                    edgePlanes[i] = (edgePlanes[i].dir, rhs, ml);
                    return;
                }
            }
            edgePlanes.Add((dir, overlap, lenNorm));
        }

        static void add_unique_plane_norm(List<(Vector3d n, double rhs)> planes, Vector3d n, double rhs)
        {
            for (int i = 0; i < planes.Count; ++i) {
                if (planes[i].n.Dot(n) > CoplanarDotThreshold && Math.Abs(planes[i].rhs - rhs) <= 1e-9)
                    return;
            }
            planes.Add((n, rhs));
        }

        /// <summary>
        /// Indexed convex polyhedron with watertight Sutherland-Hodgman half-space clipping.
        /// Every edge cut is cached by canonical undirected vertex-index pair (min(u,v), max(u,v)), the cap
        /// face chains exact unmatched reversed half-edges, and EmitScaled verifies exact closed edge balance
        /// before appending to dst.
        /// </summary>
        sealed class ConvexPolyhedron
        {
            public readonly List<Vector3d> Verts;
            public List<List<int>> Faces;
            /// <summary> after a Clip that returned false: every vertex was outside the plane (the polyhedron is empty), not a numerical failure of the cap loops </summary>
            public bool LastClipAllOutside;

            ConvexPolyhedron(List<Vector3d> verts, List<List<int>> faces)
            {
                Verts = verts;
                Faces = faces;
            }

            public static ConvexPolyhedron CreateBox(double b)
            {
                var v = new List<Vector3d>(16) {
                    new Vector3d(-b, -b, -b), // 0
                    new Vector3d( b, -b, -b), // 1
                    new Vector3d( b,  b, -b), // 2
                    new Vector3d(-b,  b, -b), // 3
                    new Vector3d(-b, -b,  b), // 4
                    new Vector3d( b, -b,  b), // 5
                    new Vector3d( b,  b,  b), // 6
                    new Vector3d(-b,  b,  b)  // 7
                };
                var f = new List<List<int>>(12) {
                    new List<int> { 0, 3, 2, 1 }, // -z
                    new List<int> { 4, 5, 6, 7 }, // +z
                    new List<int> { 0, 1, 5, 4 }, // -y
                    new List<int> { 3, 7, 6, 2 }, // +y
                    new List<int> { 0, 4, 7, 3 }, // -x
                    new List<int> { 1, 2, 6, 5 }  // +x
                };
                return new ConvexPolyhedron(v, f);
            }

            /// <summary>
            /// Builds an indexed closed convex prism directly in work coordinates along (pa -> pb), orienting
            /// side-quad starting vertices so fan triangulation from face[0] matches append_canonical_quad.
            /// </summary>
            public static ConvexPolyhedron CreateExtrudedPrism(Vector3d pa, Vector3d pb, List<Vector3d> profile,
                int idA, int idB, bool isNegSide)
            {
                int k = profile.Count;
                var v = new List<Vector3d>(2 * k + 8);
                for (int i = 0; i < k; ++i) v.Add(pa + profile[i]);
                for (int i = 0; i < k; ++i) v.Add(pb + profile[i]);

                var f = new List<List<int>>(k + 2);
                // Start cap at pa (clockwise around +edgeDir => outward -edgeDir)
                var capA = new List<int>(k);
                for (int i = k - 1; i >= 0; --i) capA.Add(i);
                f.Add(capA);
                // End cap at pb (CCW around +edgeDir => outward +edgeDir)
                var capB = new List<int>(k);
                for (int i = 0; i < k; ++i) capB.Add(k + i);
                f.Add(capB);
                // Side quads (outward), rotated so fan from face[0] uses the exact canonical diagonal of append_canonical_quad:
                //   append_canonical_quad(a0, b0, b1, a1, aId, bId) uses diagonal (a0, b1) if aId < bId else (b0, a1).
                for (int i = 0; i < k; ++i) {
                    int j = (i + 1) % k;
                    if (i == 0 && isNegSide) {
                        // Matches append_canonical_quad(va[1], vb[1], vb[0], va[0], idA, idB)
                        f.Add(idA < idB ? new List<int> { 1, k + 1, k, 0 } : new List<int> { 0, 1, k + 1, k });
                    } else if (i == k - 1) {
                        if (isNegSide) {
                            // Matches append_canonical_quad(vb[k-1], va[k-1], va[0], vb[0], idB, idA)
                            f.Add(idB < idA ? new List<int> { 0, k, 2 * k - 1, k - 1 } : new List<int> { k - 1, 0, k, 2 * k - 1 });
                        } else {
                            // Matches append_canonical_quad(va[0], vb[0], vb[k-1], va[k-1], idA, idB)
                            f.Add(idA < idB ? new List<int> { 0, k, 2 * k - 1, k - 1 } : new List<int> { k, 2 * k - 1, k - 1, 0 });
                        }
                    } else {
                        // Matches append_canonical_quad(vb[i], va[i], va[j], vb[j], idB, idA)
                        f.Add(idB < idA ? new List<int> { k + i, i, j, k + j } : new List<int> { i, j, k + j, k + i });
                    }
                }
                return new ConvexPolyhedron(v, f);
            }

            public bool Clip(Vector3d n, double rhs, double eps)
            {
                return Clip(n, Vector3d.Zero, rhs, eps);
            }

            public bool Clip(Vector3d n, Vector3d planeOrigin, double planeOffset, double eps)
            {
                int nv = Verts.Count;
                var dist = new double[nv];
                var side = new sbyte[nv]; // -1 inside, 0 on plane, +1 outside
                bool anyOutside = false, anyInside = false;
                bool hasOrigin = planeOrigin != Vector3d.Zero;
                double rhs = hasOrigin ? n.Dot(planeOrigin) + planeOffset : planeOffset;

                var used = new bool[nv];
                for (int fi = 0; fi < Faces.Count; ++fi) {
                    var face = Faces[fi];
                    for (int i = 0; i < face.Count; ++i)
                        used[face[i]] = true;
                }
                for (int i = 0; i < nv; ++i) {
                    if (!used[i]) continue;
                    double d = hasOrigin ? n.Dot(Verts[i] - planeOrigin) - planeOffset : n.Dot(Verts[i]) - planeOffset;
                    dist[i] = d;
                    if (d > eps) { side[i] = 1; anyOutside = true; }
                    else if (d < -eps) { side[i] = -1; anyInside = true; }
                    else { side[i] = 0; }
                }

                LastClipAllOutside = false;
                if (!anyOutside)
                    return true;
                if (!anyInside) {
                    Faces.Clear();
                    LastClipAllOutside = true;
                    return false;
                }

                var edgeSplit = new Dictionary<long, int>();
                var nextFaces = new List<List<int>>(Faces.Count + 1);
                var planeEdges = new HashSet<long>();
                var planeEdgeList = new List<(int a, int b)>();

                for (int fi = 0; fi < Faces.Count; ++fi) {
                    var face = Faces[fi];
                    int m = face.Count;
                    var clipped = new List<int>(m + 1);
                    bool hasStrictlyInside = false;
                    for (int i = 0; i < m; ++i) {
                        int u = face[i];
                        int v = face[(i + 1) % m];
                        sbyte su = side[u];
                        sbyte sv = side[v];
                        if (su <= 0) {
                            clipped.Add(u);
                            if (su < 0) hasStrictlyInside = true;
                        }
                        if ((su < 0 && sv > 0) || (su > 0 && sv < 0)) {
                            int mid = get_or_create_split(u, v, n, rhs, dist, edgeSplit);
                            clipped.Add(mid);
                        }
                    }

                    int write = 0;
                    for (int i = 0; i < clipped.Count; ++i) {
                        if (write == 0 || clipped[i] != clipped[write - 1])
                            clipped[write++] = clipped[i];
                    }
                    if (write > 1 && clipped[write - 1] == clipped[0])
                        write--;
                    if (write < clipped.Count)
                        clipped.RemoveRange(write, clipped.Count - write);

                    if (clipped.Count < 3 || !hasStrictlyInside)
                        continue;

                    nextFaces.Add(clipped);
                    for (int i = 0; i < clipped.Count; ++i) {
                        int a = clipped[i];
                        int b = clipped[(i + 1) % clipped.Count];
                        bool aOn = a >= nv || side[a] == 0;
                        bool bOn = b >= nv || side[b] == 0;
                        if (aOn && bOn) {
                            long dk = dir_edge_key(a, b);
                            if (planeEdges.Add(dk))
                                planeEdgeList.Add((a, b));
                        }
                    }
                }

                var capNext = new Dictionary<int, int>();
                var capStarts = new List<int>();
                for (int i = 0; i < planeEdgeList.Count; ++i) {
                    int a = planeEdgeList[i].a;
                    int b = planeEdgeList[i].b;
                    if (!planeEdges.Contains(dir_edge_key(b, a))) {
                        if (capNext.ContainsKey(b)) {
                            Faces.Clear();
                            return false;
                        }
                        capNext[b] = a;
                        capStarts.Add(b);
                    }
                }

                if (capStarts.Count < 3) {
                    Faces.Clear();
                    return false;
                }

                capStarts.Sort();
                var usedCap = new HashSet<int>();
                for (int i = 0; i < capStarts.Count; ++i) {
                    int start = capStarts[i];
                    if (usedCap.Contains(start)) continue;
                    var loop = new List<int>(capStarts.Count);
                    int cur = start;
                    int guard = capStarts.Count + 2;
                    while (guard-- > 0 && !usedCap.Contains(cur) && capNext.TryGetValue(cur, out int nxt)) {
                        usedCap.Add(cur);
                        loop.Add(cur);
                        cur = nxt;
                        if (cur == start)
                            break;
                    }
                    if (cur != start || loop.Count < 3) {
                        Faces.Clear();
                        return false;
                    }
                    nextFaces.Add(loop);
                }
                if (usedCap.Count != capStarts.Count) {
                    Faces.Clear();
                    return false;
                }

                Faces = nextFaces;
                return Faces.Count >= 4;
            }

            int get_or_create_split(int u, int v, Vector3d n, double rhs, double[] dist, Dictionary<long, int> edgeSplit)
            {
                int lo = u < v ? u : v;
                int hi = u < v ? v : u;
                long key = ((long)lo << 32) | (uint)hi;
                if (edgeSplit.TryGetValue(key, out int existing))
                    return existing;
                double dLo = dist[lo];
                double dHi = dist[hi];
                double denom = dLo - dHi;
                Vector3d p;
                if (Math.Abs(dLo) <= Math.Abs(dHi)) {
                    double t = denom != 0 ? MathUtil.Clamp(dLo / denom, 0.0, 1.0) : 0.5;
                    p = Verts[lo] + t * (Verts[hi] - Verts[lo]);
                } else {
                    double t = denom != 0 ? MathUtil.Clamp(-dHi / denom, 0.0, 1.0) : 0.5;
                    p = Verts[hi] + t * (Verts[lo] - Verts[hi]);
                }
                if (Math.Abs(n.x) == 1.0 && n.y == 0.0 && n.z == 0.0) p.x = rhs * n.x;
                else if (Math.Abs(n.y) == 1.0 && n.x == 0.0 && n.z == 0.0) p.y = rhs * n.y;
                else if (Math.Abs(n.z) == 1.0 && n.x == 0.0 && n.y == 0.0) p.z = rhs * n.z;
                int id = Verts.Count;
                Verts.Add(p);
                edgeSplit[key] = id;
                return id;
            }

            public List<int> CollectUsedVertexIndices()
            {
                var set = new HashSet<int>();
                for (int fi = 0; fi < Faces.Count; ++fi) {
                    var face = Faces[fi];
                    for (int i = 0; i < face.Count; ++i)
                        set.Add(face[i]);
                }
                var list = new List<int>(set);
                list.Sort();
                return list;
            }

            public bool EmitScaled(DMesh3 dst, Vector3d origin, double scale, double minVol6 = 1e-12)
            {
                if (Faces.Count < 4)
                    return false;

                var edgeBalance = new Dictionary<long, int>(Faces.Count * 4);
                for (int fi = 0; fi < Faces.Count; ++fi) {
                    var face = Faces[fi];
                    for (int i = 0; i < face.Count; ++i) {
                        int a = face[i], b = face[(i + 1) % face.Count];
                        long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                        edgeBalance.TryGetValue(key, out int bal);
                        edgeBalance[key] = bal + (a < b ? 1 : -1);
                    }
                }
                foreach (var kv in edgeBalance) {
                    if (kv.Value != 0)
                        return false;
                }

                double vol6 = 0;
                Vector3d anchor = Verts[Faces[0][0]];
                for (int fi = 0; fi < Faces.Count; ++fi) {
                    var face = Faces[fi];
                    Vector3d a = Verts[face[0]] - anchor;
                    for (int i = 1; i < face.Count - 1; ++i)
                        vol6 += a.Cross(Verts[face[i]] - anchor).Dot(Verts[face[i + 1]] - anchor);
                }
                if (!(vol6 > minVol6))
                    return false;

                var vmap = new int[Verts.Count];
                for (int i = 0; i < vmap.Length; ++i) vmap[i] = -1;
                for (int fi = 0; fi < Faces.Count; ++fi) {
                    var face = Faces[fi];
                    int v0 = get_dst_vert(dst, vmap, face[0], origin, scale);
                    for (int i = 1; i < face.Count - 1; ++i) {
                        int v1 = get_dst_vert(dst, vmap, face[i], origin, scale);
                        int v2 = get_dst_vert(dst, vmap, face[i + 1], origin, scale);
                        dst.AppendTriangle(v0, v1, v2);
                    }
                }
                return true;
            }

            int get_dst_vert(DMesh3 dst, int[] vmap, int idx, Vector3d origin, double scale)
            {
                if (vmap[idx] >= 0) return vmap[idx];
                int vid = dst.AppendVertex(scale == 1.0 && origin == Vector3d.Zero ? Verts[idx] : origin + scale * Verts[idx]);
                vmap[idx] = vid;
                return vid;
            }
        }

        static long dir_edge_key(int u, int v)
        {
            return ((long)u << 32) | (uint)v;
        }

        static bool unscale_mesh(DMesh3 mesh, Vector3d origin, int scaleExp)
        {
            foreach (int vid in mesh.VertexIndices()) {
                Vector3d p = origin + scale_vec(mesh.GetVertex(vid), scaleExp);
                if (!p.IsFinite)
                    return false;
                mesh.SetVertex(vid, p);
            }
            return true;
        }

        static Vector3d scale_vec(Vector3d v, int exp)
        {
            return new Vector3d(
                ExactPoint3.ScaleB(v.x, exp),
                ExactPoint3.ScaleB(v.y, exp),
                ExactPoint3.ScaleB(v.z, exp));
        }

        static int pow2_exp(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int biased = (int)((bits >> 52) & 0x7FFL);
            if (biased != 0)
                return biased - 1023;
            long sbits = BitConverter.DoubleToInt64Bits(v * 18014398509481984.0); // 2^54
            return (int)((sbits >> 52) & 0x7FFL) - 1023 - 54;
        }
    }
}
