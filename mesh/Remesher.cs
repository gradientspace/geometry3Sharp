using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;


namespace g3 {
	
	/// <summary>
	/// Isotropic remeshing in place (Botsch and Kobbelt style): each BasicRemeshPass() splits edges longer than
	/// MaxEdgeLength, collapses edges shorter than MinEdgeLength, flips edges to improve vertex valence, then
	/// applies tangential-ish Laplacian smoothing and (optionally) projects the vertices onto a target surface.
	/// Call SetTargetEdgeLength() and then BasicRemeshPass() several times (typically 5-20 passes;
	/// ModifiedEdgesLastPass gives a convergence hint). There is no return value; the mesh (passed to the
	/// constructor) is modified directly, vertex and triangle ids are not preserved. A pass that would turn a closed
	/// component inside out (a target edge length far above the wall thickness) is rolled back and counted in
	/// InvertingPassesRejected (RejectInvertingPasses).
	///
	/// Important behaviour: without a projection target the smoothing shrinks and rounds the surface, so for
	/// shape-preserving remeshing call SetProjectionTarget(MeshProjectionTarget.Auto(originalMesh)). Boundary
	/// edges and vertices are split, collapsed and smoothed like interior ones unless constrained, use
	/// <see cref="MeshConstraintUtil"/> (FixAllBoundaryEdges, PreserveBoundaryLoops, PreserveBoundaryAndFeatures)
	/// or SetExternalConstraints(). PreventNormalFlips is off by default. The default (buffered) parallel smoothing
	/// gives the same result as the serial one; only EnableSmoothInPlace with parallel smoothing depends on the
	/// thread timing.
	///
	/// See <see cref="gs.RemesherPro"/> for a faster variant (queue-based passes and a FastestRemesh/SharpEdgeReprojectionRemesh
	/// driver), <see cref="RegionRemesher"/> to remesh only part of a mesh, and <see cref="Reducer"/> for
	/// simplification to a triangle count or error (Remesher only targets edge lengths).
	///
	/// Supported input range (docs/QA.md 2.5a): every nonzero coordinate has a magnitude in [2^-200, 2^200]. Measured (sphere):
	/// works from 2^-250 to 2^500, the mesh turns invalid at 2^700.
	/// </summary>
	public class Remesher : MeshRefinerBase
    {
        IProjectionTarget target = null;

		/// <summary> allow edge flips (to improve valence; boundary edges are never flipped) </summary>
		public bool EnableFlips = true;
		/// <summary> allow collapses of edges shorter than MinEdgeLength </summary>
		public bool EnableCollapses = true;
		/// <summary> allow splits of edges longer than MaxEdgeLength </summary>
		public bool EnableSplits = true;
		/// <summary> run a smoothing pass after the edge operations of each pass </summary>
		public bool EnableSmoothing = true;

        /// <summary>
        /// Reject collapses and flips that would flip a triangle normal (see EdgeFlipTolerance), and collapses and
        /// valence flips that turn a triangle more than 70 degrees away from the triangles around the edge (see
        /// MinTriangleQuality, which includes both). Also refuses a collapse that leaves a flat triangle, and a smoothing or
        /// projection move that turns a triangle inside out (issue #1578). Default false
        /// </summary>
        /// <remarks>
        /// A flat triangle (quality below 1e-6) has a normal that is rounding noise: it passes a test of a triangle against itself. A
        /// smoothing or projection move is checked against the positions of its neighbours: in the buffered passes the moves are
        /// reverted per triangle in triangle order (so the result does not depend on the thread timing), a projection takes the largest
        /// of the half, quarter and eighth of its step that flips nothing, in place (EnableSmoothInPlace) a move is checked as it is
        /// made, and RemesherPro's tracked projection pass is guarded alike. A box of 12 triangles refined to 1 % of its diagonal held
        /// 944 triangles facing against the input after 11 passes (and self-intersections), none now.
        /// Not guarded: the projection of a new vertex of a split, and the flips of a triangle that is flat before. On curved coarse
        /// inputs (a sphere of 96 triangles, a cylinder) a few triangles can still face against the input during the refinement (up to
        /// 25 of some thousand triangles in the cases measured).
        /// </remarks>
        public bool PreventNormalFlips = false;

		/// <summary> edges shorter than this are collapsed. Usually set with SetTargetEdgeLength() </summary>
		public double MinEdgeLength = 0.001f;
		/// <summary> edges longer than this are split. Usually set with SetTargetEdgeLength() </summary>
		public double MaxEdgeLength = 0.1f;

        /// <summary>
        /// Opt-in quality safeguards, 0 = off (default, the original behaviour; `g3cli remesh` uses 0.2, chosen with the
        /// fidelity measures of benchmarks/RemeshQualityBenchmark). If &gt; 0 (eg 0.2), with quality
        /// 4*sqrt(3)*area / sum of squared edge lengths (1 equilateral, 0 degenerate):
        ///  - vertices on constraint curves are smoothed along their curve (towards their two neighbours across edges
        ///    constrained to the same target; junctions and curve ends stay) instead of with the surface smoothing,
        ///    so the projection onto the curve keeps them in place along it (otherwise they could land on another part
        ///    of the curve, on a corner or on an edge);
        ///  - a smoothing move is rejected if it flips an incident (not flat) triangle, or leaves one below this
        ///    quality and worse than before; a projection move that would flip one is shortened to a half, quarter or
        ///    eighth step, or rejected (the next pass gets closer);
        ///  - the buffered smoothing and projection passes revert the moves of every triangle the moves together
        ///    would still flip; the projection pass is then buffered too, so the result does not depend on the order
        ///    or thread timing (not with EnableSmoothInPlace, whose parallel pass reads positions being written);
        ///  - an edge whose triangle pair contains a triangle below this quality is flipped if that at least doubles
        ///    the pair's minimum quality and keeps the orientation;
        ///  - an edge with a flat neighbouring triangle (its opposite vertex on the edge) is not split, which would
        ///    put the new vertex onto that vertex;
        ///  - collapses and flips that would flip a triangle normal are rejected (as with PreventNormalFlips);
        ///  - and the collapses and valence flips that turn a triangle away from the surface around the edge (as with
        ///    PreventNormalFlips; not the flips for a degenerate or poor triangle, and not a collapse with more than 128
        ///    triangles around its edge): a new
        ///    triangle more than 70 degrees from the summed normals of the triangles around the edge's two vertices
        ///    (each weighted with the cosine to its old normal, 0 if it faces against it), and farther from them than
        ///    before. The flip test compares a triangle with
        ///    its own old normal only, and thin triangles stand tilted to a curved surface, so their turns added up
        ///    until triangles faced into a smooth sphere (issue #1441). A triangle that does not turn (a collapse
        ///    along a crease) is not rejected;
        ///  - a collapse that would create a flat triangle (eg two vertices of a straight feature curve joined over
        ///    a third one on it) is rejected. Other collapses are not restricted: blocking poor but not flat results
        ///    (eg with MinCollapseTriangleQuality) keeps short edges that the splits around them multiply.
        /// Not guarded: the projection of a new vertex after a split; and folds between neighbours. The checks of a
        /// collapse or flip bound the turn of each changed triangle against the triangles around the edge (70 degrees
        /// from their summed normals, 90 from its own old normal), not the angle between two neighbours, so a collapse
        /// can still fold two adjacent triangles (normals more than 90 degrees apart), and a later projection can push
        /// the fold through: self-intersections can occur even on smooth, well-resolved inputs (a clean torus,
        /// issue #790). The smoothing and projection moves compare a triangle with its own normal before the move
        /// (a turn of up to 90 degrees passes). On jittered spheres no triangle was left facing inward after a pass in
        /// 501 of 503 inputs (issue #1441; before: 51), which is a measurement, not a guarantee. This option makes no
        /// promise of an intersection-free result; PreventSelfIntersections does. Together, on 20 Thingi10K meshes remeshed with
        /// creases kept, 28% of the poor (q &lt; 0.1) and 13% of the flat (q &lt; 1e-3) triangles and 16% of the
        /// self-intersecting pairs remain (benchmarks/RemeshQualityBenchmark). RemesherPro queues the edges of a
        /// vertex whose move was rejected. With a target edge length far above the wall thickness the result is
        /// undefined with and without this option: the walls are folded through each other (self-intersections);
        /// passes that turn a closed component inside out are rolled back (RejectInvertingPasses).
        /// </summary>
        public double MinTriangleQuality = 0;

        /// <summary>
        /// Roll back a pass (BasicRemeshPass, RemesherPro.RemeshIteration) that turns a closed component of the mesh
        /// inside out (an outer surface or a cavity): after it, the number of closed components with a positive or
        /// with a negative signed volume differs from before, or a component has another sign than most of its
        /// vertices had before, by vertex id (a volume within 1e-9 area^1.5 of zero counts as neither, so a component flattened to
        /// zero volume is rolled back too). This happens when the target edge length
        /// is far above the wall thickness (the walls are folded through each other), with or without
        /// MinTriangleQuality. The mesh and the constraints are restored to their state before the pass and
        /// InvertingPassesRejected is incremented; the next pass starts from there again (and is usually rolled back
        /// too, so the result stays at the last pass that kept the orientation). Costs a copy of the mesh and the
        /// constraints per pass if the mesh has a closed component. The rollback is for the whole mesh: one small part
        /// that keeps inverting (eg a coarse cone among finer parts) stops the remeshing of all other parts too. In
        /// RemesherPro.FastestRemesh a rolled-back last iteration leaves the state after an iteration without
        /// projection. Not guarded: the other passes (FullSmoothPass, FullProjectionPass,
        /// RemesherPro.FastSplitIteration, TrackedFaceProjectionPass) and a cancelled pass. The ids of the vertices that a
        /// collapse of the pass removed do not vote, since the mesh can reuse them for new vertices of another component (#1801);
        /// a subclass that collapses edges itself (an override of ProcessEdge calling DMesh3.CollapseEdge) is not tracked, so
        /// its reused ids still vote with their old sign. Default true (false in EdgeLoopRemesher).
        /// </summary>
        public bool RejectInvertingPasses = true;

        /// <summary> status: the number of passes rolled back by RejectInvertingPasses so far </summary>
        public int InvertingPassesRejected = 0;

        /// <summary>
        /// Opt-in (default false): reject the edge operations and vertex moves that would make a triangle intersect
        /// another one (exactly, ExactTriangleIntersection.IntersectsBeyondShared, the test of
        /// MeshRepairMetrics.SelfIntersections): a collapse, flip or split whose new triangles intersect a triangle
        /// outside the changed ones (or each other; a split too: its rounded midpoint is not exactly on the edge, and
        /// a pair that shared a vertex before need not share one after), the projection of a vertex created by a split
        /// onto its constraint curve (it stays at the edge midpoint), and in the buffered smoothing and projection
        /// passes (also RemesherPro's tracked and face-aligned passes) the moves of every triangle pair that
        /// intersects after the pass (reverted until no pair with a moved vertex intersects, and with
        /// MinTriangleQuality until no triangle at a reverted vertex flips; the first round in parallel when the pass
        /// is, each round as a set, so the result does not depend on the thread timing). The inline projection of a
        /// collapse or smoothing move is part of the checked position. Triangles kept in a hash grid that is rebuilt
        /// when the mesh was changed outside the remesher. A mesh without self-intersections stays without them;
        /// intersections the mesh already has are not removed, and the operations and moves near them are blocked.
        /// Not guarded: EnableSmoothInPlace, and in RegionRemesher the rest of the base mesh (only the region is
        /// checked). The first round of the move check finds candidates with DMeshAABBTree3, whose boxes are padded
        /// by an absolute 6e-6: for coordinates beyond about 1e10 a touching pair can be missed there (the later
        /// rounds use the exact grid boxes). Rejections are counted in SelfIntersectionsRejected. Expensive: with the g3cli remesh settings about 17x the time on Thingi10K
        /// (11.3 -> 195.7 s for 20 meshes; mostly the exact tests of neighbouring triangles), see
        /// benchmarks/RemeshQualityBenchmark, measured before TriangleTriangleFilter in front of those tests (2 to 4 times
        /// faster on flat and axis-flat meshes, same results: benchmarks/SelfIntersectionBenchmark). Thin walls far below the edge length stay intersection-free but end
        /// far from the input (the folds are blocked, not avoided).
        /// </summary>
        public bool PreventSelfIntersections = false;

        /// <summary> The MinTriangleQuality that ApplySafePreset sets. </summary>
        public const double SafePresetMinTriangleQuality = 0.2;

        /// <summary>
        /// Opt-in "safe" preset (the library defaults stay unchanged): sets MinTriangleQuality to
        /// SafePresetMinTriangleQuality (0.2) and PreventSelfIntersections to true, nothing else. Call it before the
        /// passes; a later assignment of either option overrides it. The measured combination of
        /// docs/perf/REMESHER_PHASE2_MEASURED.md (20 Thingi10K meshes, the g3cli remesh settings: 20 passes,
        /// smoothing 0.5, projection, 30 degree creases): the only combination of the two options with no new
        /// self-intersecting pair and few flat triangles (PreventSelfIntersections alone also adds no pair, but leaves 7 times as many
        /// flat triangles and costs 42 times the default; the default left 19768 pairs, the preset 1108, all of them
        /// inherited from 5 inputs that already had pairs: intersections of the input are not removed, see
        /// PreventSelfIntersections), at about 19 times the time of the default (4.3 s -> 82.8 s; about 12 times on
        /// simple primitives; PreventSelfIntersections alone 42 times). Folded thin walls stay unfolded but end far
        /// from the input (see PreventSelfIntersections); the sizing (TargetEdgeLengthF) keeps them. Works for
        /// RemesherPro too (inherited; not measured there).
        /// </summary>
        public void ApplySafePreset()
        {
            MinTriangleQuality = SafePresetMinTriangleQuality;
            PreventSelfIntersections = true;
        }

        /// <summary>
        /// Opt-in local sizing (default null): the target edge length at a point (eg the midpoint of an edge). An edge
        /// is split if it is longer than 1.33 times the target at its midpoint and collapsed if shorter than 0.66 times
        /// it, as SetTargetEdgeLength does globally; the field is capped by MinEdgeLength / MaxEdgeLength, so it can only
        /// make edges shorter than the global target (eg below the local wall thickness: RemeshSizing.FromWallThickness).
        /// A non-finite or non-positive value means the global target. RemesherPro queues edges by these local lengths
        /// too; its tracked passes call the field in parallel, so it must be thread-safe (RemeshSizing's fields are).
        /// Called once per processed edge (and per queued edge in RemesherPro): its cost adds to every pass.
        /// </summary>
        public Func<Vector3d, double> TargetEdgeLengthF = null;

        // the collapse and split lengths of edge [vA,vB]: the global ones, or the field at its midpoint (capped by them)
        protected void local_edge_lengths(ref Vector3d vA, ref Vector3d vB, out double minLen, out double maxLen)
        {
            minLen = MinEdgeLength; maxLen = MaxEdgeLength;
            if (TargetEdgeLengthF == null)
                return;
            double t = TargetEdgeLengthF(0.5 * (vA + vB));
            if (!(t > 0) || double.IsInfinity(t))
                return;
            minLen = Math.Min(minLen, 0.66 * t);
            maxLen = Math.Min(maxLen, 1.33 * t);
        }

        /// <summary> status: edge operations and vertex moves rejected by PreventSelfIntersections so far </summary>
        public int SelfIntersectionsRejected = 0;

        /// <summary>
        /// Opt-in band (default 0 = off, docs/design/CERTIFIED_REMESHING.md section 10): if positive, every triangle a
        /// collapse, flip or split creates, and every triangle a smoothing or projection move changes, must lie within
        /// MaxDeviation of the deviation reference (TriangleDeviationBounds.IsWithin, as Reducer.MaxDeviation; floating
        /// point, no explicit rounding term), else the operation is refused (a split's new vertex stays at the edge
        /// midpoint, a move is reverted). Triangles the remesher does not touch are the reference's own (with the default
        /// reference), so the result is within MaxDeviation of it (one-sided: mesh to reference; a feature thinner than
        /// the band can still be cut off). The reference is the mesh at the first pass with MaxDeviation set, or the one
        /// given to SetDeviationReference. Refusals are counted in DeviationRejected. With MaxDeviation set, smoothing and
        /// projection are buffered (EnableSmoothInPlace is ignored) so that every move is checked; not guarded: vertex moves
        /// made outside ProcessEdge and ApplyVertexBuffer (eg by a subclass; RemesherPro's passes go through both).
        /// Cost: about 8.4 times the time of MinTriangleQuality alone at a band of 0.5 % of the diagonal (20 Thingi10K meshes,
        /// benchmarks/RemeshQualityBenchmark). RemeshCertificate checks a result afterwards, both ways.
        /// </summary>
        public double MaxDeviation = 0;

        /// <summary> status: edge operations and vertex moves refused by MaxDeviation so far </summary>
        public int DeviationRejected = 0;

        // MaxDeviation: the reference (a copy), its tree and bounds
        DMesh3 deviationReference;
        DMeshAABBTree3 deviationTree;
        TriangleDeviationBounds deviationBounds;

        /// <summary> the surface MaxDeviation is measured from (a copy is kept); default: the mesh at the first pass with MaxDeviation set </summary>
        public void SetDeviationReference(DMesh3 reference)
        {
            deviationReference = reference == null ? null : new DMesh3(reference);
            deviationTree = null; deviationBounds = null;
        }

        void ensure_deviation_reference()
        {
            if (deviationReference == null) deviationReference = new DMesh3(mesh);
            if (deviationTree == null) {
                deviationTree = new DMeshAABBTree3(deviationReference, true);
                deviationBounds = new TriangleDeviationBounds(deviationReference);
            }
        }

        // MaxDeviation: is every triangle within the band of the reference?
        bool within_band(List<Triangle3d> tris)
        {
            ensure_deviation_reference();
            foreach (Triangle3d t in tris)
                if (!triangle_within_band(t.V0, t.V1, t.V2))
                    return false;
            return true;
        }

        // MaxDeviation: IsWithin of one triangle (thread-safe: the buffered moves test in parallel). (A cache of the answers by
        // the corners was measured and dropped: 3 % hits on the 20 Thingi10K meshes, slower than certifying again)
        bool triangle_within_band(Vector3d a, Vector3d b, Vector3d c)
        {
            return deviationBounds.IsWithin(deviationTree, a, b, c, MaxDeviation);
        }

        List<Triangle3d> bandTrisList;
        List<Triangle3d> bandTris { get { if (bandTrisList == null) bandTrisList = new List<Triangle3d>(); return bandTrisList; } }

        // MaxDeviation: the triangles around a and b after collapsing edge [a,b] to newPos (those of the edge removed)
        bool collapse_leaves_band(int a, int b, Vector3d newPos)
        {
            bandTris.Clear();
            var seen = new HashSet<int>();
            foreach (int v in new[] { a, b })
                foreach (int tid in mesh.VtxTrianglesItr(v)) {
                    if (!seen.Add(tid)) continue;
                    Index3i t = mesh.GetTriangle(tid);
                    bool hasA = t.a == a || t.b == a || t.c == a, hasB = t.a == b || t.b == b || t.c == b;
                    if (hasA && hasB) continue;
                    Vector3d p0 = (t.a == a || t.a == b) ? newPos : mesh.GetVertex(t.a);
                    Vector3d p1 = (t.b == a || t.b == b) ? newPos : mesh.GetVertex(t.b);
                    Vector3d p2 = (t.c == a || t.c == b) ? newPos : mesh.GetVertex(t.c);
                    bandTris.Add(new Triangle3d(p0, p1, p2));
                }
            return !within_band(bandTris);
        }

        // MaxDeviation: the triangles [c,d,b] and [d,c,a] after flipping edge [a,b]
        bool flip_leaves_band(int a, int b, int c, int d)
        {
            bandTris.Clear();
            bandTris.Add(new Triangle3d(mesh.GetVertex(c), mesh.GetVertex(d), mesh.GetVertex(b)));
            bandTris.Add(new Triangle3d(mesh.GetVertex(d), mesh.GetVertex(c), mesh.GetVertex(a)));
            return !within_band(bandTris);
        }

        // MaxDeviation: after a split, vNew (created at vMid) may have been projected; back to vMid if its triangles leave the band.
        // A vertex with a constraint Target then stays at vMid, off its Target (as check_split_vertex leaves it for a crossing)
        internal void check_split_vertex_band(int vNew, Vector3d vMid)
        {
            if (mesh.GetVertex(vNew) == vMid)
                return;
            bandTris.Clear();
            foreach (int tid in mesh.VtxTrianglesItr(vNew)) {
                Index3i t = mesh.GetTriangle(tid);
                bandTris.Add(new Triangle3d(mesh.GetVertex(t.a), mesh.GetVertex(t.b), mesh.GetVertex(t.c)));
            }
            if (!within_band(bandTris)) {
                DeviationRejected++;
                mesh.SetVertex(vNew, vMid);
                if (PreventSelfIntersections)
                    update_triangle_grid_around(vNew);
            }
        }

        // MaxDeviation, buffered passes: the moves (vModifiedV, vBufferV) of every triangle that would leave the band are
        // reverted (vModifiedV cleared) until every triangle with a moved vertex is within it. Each round tests a set of
        // triangles and reverts a set of vertices (the first round in parallel when the pass is): the result does not depend
        // on the order or the thread timing. The mesh is not changed here
        int count_moved()
        {
            int n = 0;
            foreach (int vid in mesh.VertexIndices()) if (vModifiedV[vid]) n++;
            return n;
        }

        int revert_band_leaving_moves(bool bParallel)
        {
            int reverted = 0;
            ensure_deviation_reference();
            var dirty = new SortedSet<int>();
            foreach (int vid in mesh.VertexIndices())
                if (vModifiedV[vid])
                    foreach (int tid in mesh.VtxTrianglesItr(vid))
                        dirty.Add(tid);
            Vector3d pos(int v) { return vModifiedV[v] ? vBufferV[v] : mesh.GetVertex(v); }
            bool first = true;
            while (dirty.Count > 0) {
                int[] tris = new int[dirty.Count];
                dirty.CopyTo(tris);
                bool[] fails = new bool[tris.Length];
                Action<int> test = (k) => {
                    Index3i t = mesh.GetTriangle(tris[k]);
                    if (!(vModifiedV[t.a] || vModifiedV[t.b] || vModifiedV[t.c]))
                        return;
                    fails[k] = !triangle_within_band(pos(t.a), pos(t.b), pos(t.c));
                };
                if (bParallel && first)
                    gParallel.ForEach(Interval1i.Range(tris.Length), test);
                else
                    for (int k = 0; k < tris.Length; ++k) test(k);
                first = false;
                var revert = new SortedSet<int>();
                for (int k = 0; k < tris.Length; ++k) {
                    if (!fails[k]) continue;
                    Index3i t = mesh.GetTriangle(tris[k]);
                    if (vModifiedV[t.a]) revert.Add(t.a);
                    if (vModifiedV[t.b]) revert.Add(t.b);
                    if (vModifiedV[t.c]) revert.Add(t.c);
                }
                dirty.Clear();
                foreach (int vid in revert) {
                    vModifiedV[vid] = false;
                    DeviationRejected++;
                    reverted++;
                    OnVertexMoveRejected(vid);
                }
                foreach (int vid in revert)
                    foreach (int tid in mesh.VtxTrianglesItr(vid))
                        dirty.Add(tid);
            }
            return reverted;
        }

        // MaxDeviation in the later rounds of apply_moves_without_intersections: triangle tid (some vertex still moved, the
        // mesh at the current mix) leaves the band
        bool leaves_band_now(int tid)
        {
            Index3i t = mesh.GetTriangle(tid);
            return !triangle_within_band(mesh.GetVertex(t.a), mesh.GetVertex(t.b), mesh.GetVertex(t.c));
        }

        /// <summary>
        /// status: the number of vertices with a NaN or infinite coordinate at the start of the last pass
        /// (BasicRemeshPass, RemesherPro.RemeshIteration, RemesherPro.FastSplitIteration). Such a pass does nothing:
        /// smoothing, splits and projection would spread the value to the neighbouring vertices.
        /// </summary>
        public int NonFiniteVertices = 0;

        /// <summary> sets NonFiniteVertices; true if there are any (the pass is skipped) </summary>
        protected bool has_non_finite_vertices()
        {
            DVector<double> verts = mesh.VerticesBuffer;
            RefCountVector refs = mesh.VerticesRefCounts;
            int n = 0, NV = mesh.MaxVertexID;
            for (int vid = 0; vid < NV; ++vid) {
                if (refs.isValidUnsafe(vid) && (MathUtil.IsFinite(verts[3 * vid]) && MathUtil.IsFinite(verts[3 * vid + 1]) && MathUtil.IsFinite(verts[3 * vid + 2])) == false)
                    n++;
            }
            NonFiniteVertices = n;
            return n > 0;
        }

		/// <summary> smoothing step per pass, in [0,1]: each vertex moves this fraction towards its smoothed position </summary>
		public double SmoothSpeedT = 0.1f;
		/// <summary> weights of the smoothing: uniform (one-ring centroid), cotangent or mean-value </summary>
		public enum SmoothTypes {
			Uniform, Cotan, MeanValue
		};
		/// <summary> smoothing weights used if CustomSmoothF is not set </summary>
		public SmoothTypes SmoothType = SmoothTypes.Uniform;

        /// <summary> this overrides default smoothing if provided: (mesh, vertex id, SmoothSpeedT) -> new position </summary>
        public Func<DMesh3, int, double, Vector3d> CustomSmoothF;

        
        // Sometimes we need to have very granular control over what happens to
        // specific vertices. This function allows client to specify such behavior.
        // Somewhat redundant w/ VertexConstraints, but simpler to code.
        /// <summary> per-vertex overrides returned by VertexControlF </summary>
        [Flags] public enum VertexControl
        {
            AllowAll = 0,
            NoSmooth = 1,
            NoProject = 2,
            NoMovement = NoSmooth | NoProject
        }
        /// <summary> optional per-vertex control (vertex id -> allowed movement); null = allow all </summary>
        public Func<int, VertexControl> VertexControlF;


        // other options

        // [RMS] this is a debugging aid, will break to debugger if these edges are touched, in debug builds
        public List<int> DebugEdges = new List<int>();

        /// <summary> if a projection target is set, we can project onto it in different ways </summary>
        public enum TargetProjectionMode
        {
            NoProjection,           // disable projection
            AfterRefinement,        // do all projection after the refine/smooth pass
            Inline                  // project after each vertex update. Better results but more
                                    // expensive because eg we might create a vertex with
                                    // split, then project, then smooth, then project again.
        }
        /// <summary> when vertices are projected onto the projection target. Default AfterRefinement </summary>
        public TargetProjectionMode ProjectionMode = TargetProjectionMode.AfterRefinement;

        // this just lets us write more concise tests below
        bool EnableInlineProjection { get { return ProjectionMode == TargetProjectionMode.Inline; } }

        /// <summary> enable parallel projection. Only applied in AfterRefinement mode </summary>
        public bool EnableParallelProjection = true;

        /// <summary>
        /// Enable parallel smoothing (default true). With EnableSmoothInPlace this produces slightly different
        /// results across runs (order side-effects); with the default buffered smoothing the positions are
        /// computed from the previous pass.
        /// </summary>
        public bool EnableParallelSmooth = true;

        /// <summary>
        /// if smoothing is done in-place, we don't need an extra buffer, but also 
        /// there will some randomness introduced in results. Probably worse. Default false
        /// </summary>
        public bool EnableSmoothInPlace = false;

		/// <summary> remesh mesh m in place </summary>
		public Remesher(DMesh3 m) : base(m)
        {
		}
        protected Remesher()        // for subclasses that extend our behavior
        {
        }



        /// <summary> the surface vertices are projected onto, or null </summary>
        public IProjectionTarget ProjectionTarget {
            get { return this.target; }
        }
        /// <summary>
        /// Set the surface the vertices are projected onto (see ProjectionMode), typically
        /// MeshProjectionTarget.Auto(copy of the input mesh) to stay on the original shape. Null disables projection.
        /// </summary>
        public void SetProjectionTarget(IProjectionTarget target)
        {
            this.target = target;
        }

        
        /// <summary>
        /// Set min/max edge-lengths to sane values for given target edge length:
        /// MinEdgeLength = 0.66 * fLength, MaxEdgeLength = 1.33 * fLength
        /// </summary>
        public void SetTargetEdgeLength(double fLength)
        {
            // from Botsch paper
            //MinEdgeLength = fLength * (4.0/5.0);
            //MaxEdgeLength = fLength * (4.0/3.0);
            // much nicer!! makes sense as when we split, edges are both > min !
            MinEdgeLength = fLength * 0.66;
            MaxEdgeLength = fLength * 1.33;
        }


        public bool ENABLE_PROFILING = false;


        // glboal mesh info that, if known, lets us avoid work in remesh
        bool MeshIsClosed = false;

        /// <summary>
        /// we can vastly speed things up if we precompute some invariants. 
        /// You need to re-run this if you are changing the mesh externally
        /// between remesh passes, otherwise you will get weird results.
        /// But you will probably still come out ahead, computation-time-wise.
        /// Optional: BasicRemeshPass() detects a closed mesh (no boundary edges, which skips boundary-vertex checks in
        /// the flip test) at the start of each pass by itself, so calling this changes no result.
        /// </summary>
        public virtual void Precompute()
        {
            detect_closed_mesh();
        }

        // if we know mesh is closed, we can skip is-boundary checks, which makes
        // the flip-valence tests much faster! (The result is the same either way: no vertex of a closed mesh is a
        // boundary vertex, and splits, flips and collapses keep it closed.)
        protected void detect_closed_mesh()
        {
            MeshIsClosed = true;
            foreach (int eid in mesh.EdgeIndices()) {
                if (mesh.IsBoundaryEdge(eid)) {
                    MeshIsClosed = false;
                    break;
                }
            }
        }



        /// <summary>
        /// Number of edges that were modified in previous Remesh pass.
        /// If this number gets small relative to edge count, you have probably converged (ish)
        /// </summary>
        public int ModifiedEdgesLastPass = 0;





        /// <summary>
        /// Linear edge-refinement pass, followed by smoothing and projection
        /// - Edges are processed in prime-modulo-order to break symmetry
        /// - smoothing is done in parallel if EnableParallelSmooth = true
        /// - Projection pass if ProjectionMode == AfterRefinement
        /// - number of modified edges returned in ModifiedEdgesLastPass
        /// Modifies the mesh in place; returns early (leaving a valid mesh) if Progress is cancelled,
        /// and does nothing for an empty mesh.
        /// </summary>
		public virtual void BasicRemeshPass() {
            if (mesh.TriangleCount == 0)    // badness if we don't catch this...
                return;
            if (has_non_finite_vertices())
                return;

            begin_pass();
            if (MaxDeviation > 0)
                ensure_deviation_reference();       // the default reference: the mesh before the pass changes it
            detect_closed_mesh();       // (the mesh may have been changed since the last pass)
            object inversionGuard = begin_inversion_guard();

            // Iterate over all edges in the mesh at start of pass.
            // Some may be removed, so we skip those.
            // However, some old eid's may also be re-used, so we will touch
            // some new edges. Can't see how we could efficiently prevent this.
            //
            begin_ops();

            int cur_eid = start_edges();
            bool done = false;
            ModifiedEdgesLastPass = 0;
            do {
                if (mesh.IsEdge(cur_eid)) {
                    ProcessResult result = ProcessEdge(cur_eid);
                    if (result == ProcessResult.Ok_Collapsed || result == ProcessResult.Ok_Flipped || result == ProcessResult.Ok_Split)
                        ModifiedEdgesLastPass++;
                }
                if (Cancelled())        // expensive to check every iter?
                    return;
                cur_eid = next_edge(cur_eid, out done);
            } while (done == false);
            end_ops();

            if (Cancelled())
                return;

            begin_smooth();
            if (EnableSmoothing && SmoothSpeedT > 0) {
                if (EnableSmoothInPlace && !(MaxDeviation > 0))     // (MaxDeviation: buffered, so the moves are checked)
                    FullSmoothPass_InPlace(EnableParallelSmooth);
                else
                    FullSmoothPass_Buffer(EnableParallelSmooth);
                DoDebugChecks();
            }
            end_smooth();

            if (Cancelled())
                return;

            begin_project();
            if (target != null && ProjectionMode == TargetProjectionMode.AfterRefinement) {
                FullProjectionPass();
                DoDebugChecks();
            }
            end_project();

            if (Cancelled())
                return;

            end_inversion_guard(inversionGuard);
            end_pass();
		}



        // RejectInvertingPasses: the closed components of a mesh by the sign of their signed volume
        sealed class ComponentSigns
        {
            public Index2i Counts;          // components with a positive (a) and a negative (b) volume
            public sbyte[] VertexSign;      // per vertex id: the sign of its closed component (0: open, no volume, no vertex)
        }

        // the state before the pass
        sealed class InversionSnapshot
        {
            public DMesh3 Mesh;
            public MeshConstraints Constraints;
            public ComponentSigns Signs;
        }

        // the signs after the last guarded pass, valid while mesh.Timestamp is unchanged (saves one count per pass)
        ComponentSigns signsCached;
        int signsTimestamp = -1;

        // during a guarded pass: the vertex ids that a collapse removed (by id, up to the MaxVertexID before the pass). The
        // mesh reuses a removed id for a vertex that a later split makes, possibly on another component, so such an id no
        // longer stands for the vertex it was before the pass and does not vote in end_inversion_guard (#1801). Null outside one
        bool[] guardRemovedVertices;

        /// <summary> RejectInvertingPasses: snapshot of the mesh before a pass, or null (off, or no closed component with a volume) </summary>
        protected object begin_inversion_guard()
        {
            guardRemovedVertices = null;
            if (RejectInvertingPasses == false)
                return null;
            if (signsCached == null || mesh.Timestamp != signsTimestamp) {
                signsCached = compute_component_signs(mesh, null, null, out _);
                signsTimestamp = mesh.Timestamp;
            }
            if (signsCached.Counts.a == 0 && signsCached.Counts.b == 0)
                return null;
            guardRemovedVertices = new bool[mesh.MaxVertexID];
            return new InversionSnapshot() {
                Mesh = new DMesh3(mesh), Constraints = constraints?.Copy(), Signs = signsCached
            };
        }

        /// <summary> RejectInvertingPasses: restore the snapshot if the pass turned a closed component inside out. Returns true if it did </summary>
        protected bool end_inversion_guard(object guard)
        {
            var snapshot = guard as InversionSnapshot;
            bool[] removed = guardRemovedVertices;
            guardRemovedVertices = null;
            if (snapshot == null)
                return false;
            ComponentSigns signs = compute_component_signs(mesh, snapshot.Signs.VertexSign, removed, out bool componentChanged);
            if (componentChanged == false && signs.Counts.a == snapshot.Signs.Counts.a && signs.Counts.b == snapshot.Signs.Counts.b) {
                signsCached = signs;
                signsTimestamp = mesh.Timestamp;
                return false;
            }
            mesh.Copy(snapshot.Mesh);
            signsCached = snapshot.Signs;
            signsTimestamp = mesh.Timestamp;
            if (constraints != null)
                constraints.CopyFrom(snapshot.Constraints);
            ModifiedEdgesLastPass = 0;
            InvertingPassesRejected++;
            OnPassRolledBack();
            return true;
        }

        /// <summary> called after RejectInvertingPasses restored the mesh (subclasses reset their state that refers to ids) </summary>
        protected virtual void OnPassRolledBack()
        {
        }

        /// <summary>
        /// The number of closed components (connected through edges, without a boundary edge) of mesh with a positive
        /// (a) and a negative (b) signed volume; a volume within 1e-9 area^1.5 of zero counts as neither.
        /// </summary>
        internal static Index2i ClosedComponentSigns(DMesh3 mesh)
        {
            return compute_component_signs(mesh, null, null, out _).Counts;
        }

        // The signs of the closed components. With before (VertexSign of an earlier state), componentChanged is true
        // if a closed component has another sign than most of its vertices had before (by id): catches two components that
        // change sign in opposite directions in the same pass, which leaves the counts unchanged. The ids in removed (true:
        // removed since that state, so possibly reused by a new vertex elsewhere) do not vote; without removed a reused id
        // votes with its old sign, which outvoted a coarse component whose new vertices took the ids of a dense one (#1801)
        static ComponentSigns compute_component_signs(DMesh3 mesh, sbyte[] before, bool[] removed, out bool componentChanged)
        {
            // the buffers directly: this runs twice per pass
            DVector<int> edges = mesh.EdgesBuffer, tris = mesh.TrianglesBuffer;
            DVector<double> verts = mesh.VerticesBuffer;
            RefCountVector edgesRef = mesh.EdgesRefCounts, trisRef = mesh.TrianglesRefCounts;
            int NT = mesh.MaxTriangleID, NE = mesh.MaxEdgeID;
            int[] parent = new int[NT];
            for (int t = 0; t < NT; ++t)
                parent[t] = t;
            int find(int t) {
                while (parent[t] != t) {
                    parent[t] = parent[parent[t]];
                    t = parent[t];
                }
                return t;
            }
            var open = new List<int>();
            for (int eid = 0; eid < NE; ++eid) {
                if (edgesRef.isValidUnsafe(eid) == false)
                    continue;
                int ta = edges[4 * eid + 2], tb = edges[4 * eid + 3];
                if (tb == DMesh3.InvalidID) {
                    open.Add(ta);
                } else {
                    int ra = find(ta), rb = find(tb);
                    if (ra != rb)
                        parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
                }
            }
            bool[] isOpen = new bool[NT];
            foreach (int t in open)
                isOpen[find(t)] = true;

            // relative to a vertex of the component (the lowest triangle's first one), so a translation of the
            // mesh changes the volume only by rounding
            int[] origin = new int[NT];
            double[] volume = new double[NT], area = new double[NT];
            long[] votes = (before != null) ? new long[NT] : null;
            for (int t = 0; t < NT; ++t)
                origin[t] = -1;
            for (int t = 0; t < NT; ++t) {
                if (trisRef.isValidUnsafe(t) == false)
                    continue;
                int r = find(t);
                if (isOpen[r])
                    continue;
                int va = tris[3 * t], vb = tris[3 * t + 1], vc = tris[3 * t + 2];
                if (origin[r] < 0)
                    origin[r] = va;
                int o = 3 * origin[r];
                double ox = verts[o], oy = verts[o + 1], oz = verts[o + 2];
                Vector3d a = new Vector3d(verts[3 * va] - ox, verts[3 * va + 1] - oy, verts[3 * va + 2] - oz);
                Vector3d b = new Vector3d(verts[3 * vb] - ox, verts[3 * vb + 1] - oy, verts[3 * vb + 2] - oz);
                Vector3d c = new Vector3d(verts[3 * vc] - ox, verts[3 * vc + 1] - oy, verts[3 * vc + 2] - oz);
                volume[r] += a.Dot(b.Cross(c));
                area[r] += (b - a).Cross(c - a).Length;
                if (votes != null) {
                    if (va < before.Length && (removed == null || va >= removed.Length || removed[va] == false)) votes[r] += before[va];
                    if (vb < before.Length && (removed == null || vb >= removed.Length || removed[vb] == false)) votes[r] += before[vb];
                    if (vc < before.Length && (removed == null || vc >= removed.Length || removed[vc] == false)) votes[r] += before[vc];
                }
            }
            int nPositive = 0, nNegative = 0;
            sbyte[] sign = new sbyte[NT];
            componentChanged = false;
            for (int r = 0; r < NT; ++r) {
                if (origin[r] < 0)
                    continue;
                double V = volume[r] / 6, A = area[r] / 2, tol = 1e-9 * A * Math.Sqrt(A);
                if (V > tol) { nPositive++; sign[r] = 1; }
                else if (V < -tol) { nNegative++; sign[r] = -1; }
                if (votes != null && votes[r] != 0 && Math.Sign(votes[r]) != sign[r])
                    componentChanged = true;
            }
            var result = new ComponentSigns() { Counts = new Index2i(nPositive, nNegative), VertexSign = new sbyte[mesh.MaxVertexID] };
            for (int t = 0; t < NT; ++t) {
                if (trisRef.isValidUnsafe(t) == false)
                    continue;
                int r = find(t);
                if (isOpen[r])
                    continue;
                result.VertexSign[tris[3 * t]] = result.VertexSign[tris[3 * t + 1]] = result.VertexSign[tris[3 * t + 2]] = sign[r];
            }
            return result;
        }


        // subclasses can override these to implement custom behavior...

        protected virtual void OnEdgeSplit(int edgeID, int va, int vb, DMesh3.EdgeSplitInfo splitInfo)
        {
            // this is for subclasses...
        }

        protected virtual void OnEdgeCollapse(int edgeID, int va, int vb, DMesh3.EdgeCollapseInfo collapseInfo)
        {
            // this is for subclasses...
        }




        // start_edges() and next_edge() control the iteration over edges that will be refined.
        // Default here is to iterate over entire mesh.
        // Subclasses can override these two functions to restrict the affected edges (eg EdgeLoopRemesher)


        // We are using a modulo-index loop to break symmetry/pathological conditions. 
        // For example in a highly tessellated minimal cylinder, if the top/bottom loops have
        // sequential edge IDs, and all edges are < min edge length, then we can easily end
        // up successively collapsing each tiny edge, and eroding away the entire mesh!
        // By using modulo-index loop we jump around and hence this is unlikely to happen.
        int nPrime = 31337;     // any prime coprime to MaxEdgeID will do...
        int nMaxEdgeID;
        protected virtual int start_edges()
        {
            nMaxEdgeID = mesh.MaxEdgeID;
            nPrime = MathUtil.ModuloIterationStep(nMaxEdgeID);
            return 0;
        }

        protected virtual int next_edge(int cur_eid, out bool bDone)
        {
            int new_eid = (cur_eid + nPrime) % nMaxEdgeID;
            bDone = (new_eid == 0);
            return new_eid;
        }


        protected virtual IEnumerable<int> smooth_vertices()
        {
            return mesh.VertexIndices();
        }
        protected virtual IEnumerable<int> project_vertices()
        {
            return mesh.VertexIndices();
        }




		protected enum ProcessResult {
			Ok_Collapsed,
			Ok_Flipped,
			Ok_Split,
			Ignored_EdgeIsFine,
            Ignored_EdgeIsFullyConstrained,
			Failed_OpNotSuccessful,
			Failed_NotAnEdge
		};

		protected virtual ProcessResult ProcessEdge(int edgeID) 
		{
            RuntimeDebugCheck(edgeID);
            if (MaxDeviation > 0)
                ensure_deviation_reference();       // (the default reference: the mesh before this edge's operations)

            EdgeConstraint constraint =
                (constraints == null) ? EdgeConstraint.Unconstrained : constraints.GetEdgeConstraint(edgeID);
            if (constraint.NoModifications)
                return ProcessResult.Ignored_EdgeIsFullyConstrained;

			// look up verts and tris for this edge
			int a = 0, b = 0, t0 = 0, t1 = 0;
			if ( mesh.GetEdge(edgeID, ref a, ref b, ref t0, ref t1) == false )
				return ProcessResult.Failed_NotAnEdge;
			bool bIsBoundaryEdge = (t1 == DMesh3.InvalidID);
            if (PreventSelfIntersections)
                ensure_triangle_grid();

            // look up 'other' verts c (from t0) and d (from t1, if it exists)
            Index2i ov = mesh.GetEdgeOpposingV(edgeID);
            int c = ov.a, d = ov.b;

			Vector3d vA = mesh.GetVertex(a);
			Vector3d vB = mesh.GetVertex(b);
            double edge_len_sqr = vA.DistanceSquared(vB);
            double minEdgeLen, maxEdgeLen;
            local_edge_lengths(ref vA, ref vB, out minEdgeLen, out maxEdgeLen);

            begin_collapse();

            // check if we should collapse, and also find which vertex we should collapse to,
            // in cases where we have constraints/etc
            int collapse_to = -1;
            bool bCanCollapse = EnableCollapses
                                && constraint.CanCollapse
                                && edge_len_sqr < minEdgeLen*minEdgeLen
                                && can_collapse_constraints(edgeID, a, b, c, d, t0, t1, out collapse_to);

			// optimization: if edge cd exists, we cannot collapse or flip. look that up here?
			//  funcs will do it internally...
			//  (or maybe we can collapse if cd exists? edge-collapse doesn't check for it explicitly...)

			// if edge length is too short, we want to collapse it
			bool bTriedCollapse = false;
			if ( bCanCollapse ) {

                int iKeep = b, iCollapse = a;
                Vector3d vNewPos = (vA + vB) * 0.5;

                // if either vtx is fixed, collapse to that position
                if ( collapse_to == b ) {
                    vNewPos = vB;
                } else if ( collapse_to == a ) {
                    iKeep = a; iCollapse = b;
                    vNewPos = vA;
                } else
                    vNewPos = get_projected_collapse_position(iKeep, vNewPos);

                // a collapse must not create a flat triangle (eg two vertices of a straight feature curve joined
                // over a third one on it)
                if ((PreventNormalFlips || MinTriangleQuality > 0) && collapse_creates_flat(a, b, ref vNewPos, t0, t1))
                    goto abort_collapse;

                // if new position would flip normal of one of the existing triangles
                // either one-ring, don't allow it
                if (PreventNormalFlips || MinTriangleQuality > 0) {
                    if (collapse_creates_flip_or_invalid(a, b, ref vNewPos, t0, t1) || collapse_creates_flip_or_invalid(b, a, ref vNewPos, t0, t1)) {
                        goto abort_collapse;
                    }
                }

                // ... or would turn one away from the surface around the edge (the test above compares a triangle
                // only with itself, so turns add up over operations, issue #1441)
                if ((PreventNormalFlips || MinTriangleQuality > 0) && collapse_turns_from_ring(a, b, ref vNewPos, t0, t1))
                    goto abort_collapse;

                if (MinTriangleQuality > 0 && collapse_creates_feature_fold(a, b, iKeep, vNewPos, t0, t1))
                    goto abort_collapse;

                if (PreventSelfIntersections && collapse_creates_intersection(a, b, iKeep, vNewPos)) {
                    SelfIntersectionsRejected++;
                    goto abort_collapse;
                }

                if (MaxDeviation > 0 && collapse_leaves_band(a, b, vNewPos)) {
                    DeviationRejected++;
                    goto abort_collapse;
                }

                // TODO be smart about picking b (keep vtx). 
                //    - swap if one is bdry vtx, for example?
                // lots of cases where we cannot collapse, but we should just let
                // mesh sort that out, right?
                COUNT_COLLAPSES++;
				DMesh3.EdgeCollapseInfo collapseInfo;
				MeshResult result = mesh.CollapseEdge(iKeep, iCollapse, out collapseInfo);
				if ( result == MeshResult.Ok ) {
					mesh.SetVertex(iKeep, vNewPos);
                    if (guardRemovedVertices != null && iCollapse < guardRemovedVertices.Length)
                        guardRemovedVertices[iCollapse] = true;
                    if (PreventSelfIntersections)
                        update_triangle_grid_after_collapse(iKeep);
                    if (constraints != null) {
                        constraints.ClearEdgeConstraint(edgeID);
                        constraints.ClearEdgeConstraint(collapseInfo.eRemoved0);
                        if ( collapseInfo.eRemoved1 != DMesh3.InvalidID )
                            constraints.ClearEdgeConstraint(collapseInfo.eRemoved1);
                        constraints.ClearVertexConstraint(iCollapse);
                    }
                    OnEdgeCollapse(edgeID, iKeep, iCollapse, collapseInfo);
                    DoDebugChecks();

					return ProcessResult.Ok_Collapsed;
				} else 
					bTriedCollapse = true;
			}
            abort_collapse:

            end_collapse();
            begin_flip();

			// if this is not a boundary edge, maybe we want to flip
			bool bTriedFlip = false;
			if ( EnableFlips && constraint.CanFlip && bIsBoundaryEdge == false ) {

                // can we do this more efficiently somehow?
                bool a_is_boundary_vtx = (MeshIsClosed) ? false : (bIsBoundaryEdge || mesh.IsBoundaryVertex(a));
				bool b_is_boundary_vtx = (MeshIsClosed) ? false : (bIsBoundaryEdge || mesh.IsBoundaryVertex(b));
				bool c_is_boundary_vtx = (MeshIsClosed) ? false : mesh.IsBoundaryVertex(c);
				bool d_is_boundary_vtx = (MeshIsClosed) ? false :  mesh.IsBoundaryVertex(d);
				int valence_a = mesh.GetVtxEdgeCount(a), valence_b = mesh.GetVtxEdgeCount(b);
				int valence_c = mesh.GetVtxEdgeCount(c), valence_d = mesh.GetVtxEdgeCount(d);
				int valence_a_target = (a_is_boundary_vtx) ? valence_a : 6;
				int valence_b_target = (b_is_boundary_vtx) ? valence_b : 6;
				int valence_c_target = (c_is_boundary_vtx) ? valence_c : 6;
				int valence_d_target = (d_is_boundary_vtx) ? valence_d : 6;


				// if total valence error improves by flip, we want to do it
				int curr_err = Math.Abs(valence_a-valence_a_target) + Math.Abs(valence_b-valence_b_target)
				                   + Math.Abs(valence_c-valence_c_target) + Math.Abs(valence_d-valence_d_target);
				int flip_err = Math.Abs((valence_a-1)-valence_a_target) + Math.Abs((valence_b-1)-valence_b_target)
				                   + Math.Abs((valence_c+1)-valence_c_target) + Math.Abs((valence_d+1)-valence_d_target);

                bool bTryFlip = flip_err < curr_err;
                if (bTryFlip && (PreventNormalFlips || MinTriangleQuality > 0) && flip_inverts_normals(a, b, c, d, t0))
                    bTryFlip = false;
                // ... or if a new triangle turns away from the surface around the edge (issue #1441). The flips below, for a
                // degenerate or poor triangle, keep their own tests against the better old triangle: with the ring check
                // on them too the spheres of the issue gave the same counts and 20 Thingi10K meshes 2272 instead of 1962
                // self-intersecting pairs (benchmarks/RemeshQualityBenchmark)
                if (bTryFlip && (PreventNormalFlips || MinTriangleQuality > 0) && flip_turns_from_ring(a, b, c, d, t0))
                    bTryFlip = false;
                // not for the valence if it creates a degenerate triangle (it would undo the flip below)
                if (bTryFlip && flip_creates_degenerate(ref vA, ref vB, c, d))
                    bTryFlip = false;
                // a degenerate triangle on this edge (eg c or d slid onto it along a constrained curve, where
                // no edge is short enough to collapse): flip it away if that gives two proper triangles
                if (bTryFlip == false && flip_removes_degenerate(ref vA, ref vB, c, d))
                    bTryFlip = true;
                // a poor triangle on this edge (eg a cap with its obtuse corner opposite it)
                if (bTryFlip == false && MinTriangleQuality > 0 && flip_improves_poor(ref vA, ref vB, c, d))
                    bTryFlip = true;

                if (bTryFlip && MinTriangleQuality > 0 && flip_creates_feature_fold(a, b, c, d, t0, t1, maxEdgeLen))
                    bTryFlip = false;

                if (bTryFlip && PreventSelfIntersections && flip_creates_intersection(a, b, c, d, t0, t1)) {
                    SelfIntersectionsRejected++;
                    bTryFlip = false;
                }

                if (bTryFlip && MaxDeviation > 0 && flip_leaves_band(a, b, c, d)) {
                    DeviationRejected++;
                    bTryFlip = false;
                }

                if (bTryFlip) {
                    DMesh3.EdgeFlipInfo flipInfo;
                    COUNT_FLIPS++;
					MeshResult result = mesh.FlipEdge(edgeID, out flipInfo);
					if ( result == MeshResult.Ok ) {
                        if (PreventSelfIntersections)
                            update_triangle_grid(t0, t1);
                        DoDebugChecks();
						return ProcessResult.Ok_Flipped;
					} else 
						bTriedFlip = true;

				}
			}

            end_flip();
            begin_split();

			// if edge length is too long, we want to split it
			bool bTriedSplit = false;
			if ( EnableSplits && constraint.CanSplit && edge_len_sqr > maxEdgeLen*maxEdgeLen
                    && (PreventCoincidentSplits == false || split_midpoint_is_new(ref vA, ref vB, c, d))
                    && (!(MinTriangleQuality > 0) || has_flat_neighbour(ref vA, ref vB, c, d) == false)
                    && (PreventSelfIntersections == false || split_creates_intersection_counted(a, b, c, d, t0, t1) == false) ) {
                // (MaxDeviation: the split itself needs no check: its halves lie in the old triangles, up to the rounding of
                // the midpoint, so they are within the band wherever those are; the projection of the new vertex is checked)

				DMesh3.EdgeSplitInfo splitInfo;
                COUNT_SPLITS++;
				MeshResult result = mesh.SplitEdge(edgeID, out splitInfo);
				if ( result == MeshResult.Ok ) {
                    Vector3d vMid = mesh.GetVertex(splitInfo.vNew);
                    update_after_split(edgeID, a, b, ref splitInfo);
                    if (PreventSelfIntersections)
                        check_split_vertex(splitInfo.vNew, vMid);
                    if (MaxDeviation > 0)
                        check_split_vertex_band(splitInfo.vNew, vMid);
                    OnEdgeSplit(edgeID, a, b, splitInfo);
                    DoDebugChecks();
					return ProcessResult.Ok_Split;
				} else
					bTriedSplit = true;
			}

            end_split();


			if ( bTriedFlip || bTriedSplit || bTriedCollapse )
				return ProcessResult.Failed_OpNotSuccessful;
			else
				return ProcessResult.Ignored_EdgeIsFine;
		}



        // After we split an edge, we have created a new edge and a new vertex.
        // The edge needs to inherit the constraint on the other pre-existing edge that we kept.
        // In addition, if the edge vertices were both constrained, then we /might/
        // want to also constrain this new vertex, possibly project to constraint target. 
        /// <summary>
        /// Refuse a split whose midpoint, in doubles, is the position of an end of the edge or of an opposite vertex (default false: the split
        /// is made, as in 1.0.324, and leaves a zero-length edge that later collapses may or may not remove). Near a cap (the opposite vertex
        /// within rounding of the middle of the edge, eg 1e-3 m edges at coordinates of 5.7e6 m, an ulp of 1e-9) the midpoint rounds onto it,
        /// and the split leaves a zero-length interior edge and two triangles of zero area that no later pass removes (#1921). The refused
        /// edge is tried again in the next pass, after flips and collapses. TerrainSafetyLines sets it.
        /// </summary>
        public bool PreventCoincidentSplits = false;

        // (#1921) the midpoint of the edge, in doubles (as DMesh3.SplitEdge), is the position of a vertex that the split would put an edge to:
        // an end of the edge or an opposite vertex. Near a cap (the opposite vertex c within rounding of the midpoint, eg 1e-3 long edges at
        // coordinates of 5.7e6, where an ulp is 1e-9) it rounds onto c, and the split would leave a zero-length edge and two triangles of zero
        // area that no later pass removes. The split is refused then (the edge is tried again in the next pass, after flips and collapses)
        bool split_midpoint_is_new(ref Vector3d vA, ref Vector3d vB, int c, int d)
        {
            Vector3d vM = Vector3d.Lerp(vA, vB, 0.5);
            if (vM == vA || vM == vB)
                return false;
            if (c != DMesh3.InvalidID && mesh.GetVertex(c) == vM)
                return false;
            if (d != DMesh3.InvalidID && mesh.GetVertex(d) == vM)
                return false;
            return true;
        }

        protected virtual void update_after_split(int edgeID, int va, int vb, ref DMesh3.EdgeSplitInfo splitInfo)
        {
            bool bPositionFixed = false;
            if (constraints != null && constraints.HasEdgeConstraint(edgeID)) {
                // inherit edge constraint
                constraints.SetOrUpdateEdgeConstraint(splitInfo.eNewBN, constraints.GetEdgeConstraint(edgeID));

                // [RMS] update vertex constraints. Note that there is some ambiguity here.
                //   Both verts being constrained doesn't inherently mean that the edge is on
                //   a constraint, that's why these checks are only applied if edge is constrained.
                //   But constrained edge doesn't necessarily mean we want to inherit vert constraints!!
                //
                //   although, pretty safe to assume that we would at least disable flips
                //   if both vertices are constrained to same line/curve. So, maybe this makes sense...
                //
                //   (perhaps edge constraint should be explicitly tagged to resolve this ambiguity??)

                // vert inherits Fixed if both orig edge verts Fixed, and both tagged with same SetID
                VertexConstraint ca = constraints.GetVertexConstraint(va);
                VertexConstraint cb = constraints.GetVertexConstraint(vb);
                if (ca.Fixed && cb.Fixed) {
                    int nSetID = (ca.FixedSetID >= 0 && ca.FixedSetID == cb.FixedSetID) ?      // set ids start at 0, as in MeshRefinerBase
                        ca.FixedSetID : VertexConstraint.InvalidSetID;
                    constraints.SetOrUpdateVertexConstraint(splitInfo.vNew,
                        new VertexConstraint(true, nSetID));
                    bPositionFixed = true;
                }

                // vert inherits Target if:
                //  1) both source verts and edge have same Target, and is same as edge target
                //  2) either vert has same target as edge, and other vert is fixed
                if ( ca.Target != null || cb.Target != null ) {
                    IProjectionTarget edge_target = constraints.GetEdgeConstraint(edgeID).Target;
                    IProjectionTarget set_target = null;
                    if (ca.Target == cb.Target && ca.Target == edge_target)
                        set_target = edge_target;
                    else if (ca.Target == edge_target && cb.Fixed)
                        set_target = edge_target;
                    else if (cb.Target == edge_target && ca.Fixed)
                        set_target = edge_target;
                    if ( set_target != null ) {
                        constraints.SetOrUpdateVertexConstraint(splitInfo.vNew,
                            new VertexConstraint(set_target));
                        project_vertex(splitInfo.vNew, set_target);
                        bPositionFixed = true;
                    }
                }
            }

            if ( EnableInlineProjection && bPositionFixed == false && target != null ) {
                project_vertex(splitInfo.vNew, target);
            }
        }


        protected virtual void project_vertex(int vID, IProjectionTarget targetIn)
        {
            Vector3d curpos = mesh.GetVertex(vID);
            Vector3d projected = targetIn.Project(curpos, vID);
            mesh.SetVertex(vID, projected);
        }

        // PreventNormalFlips / MinTriangleQuality, issue #1441. flip_inverts_normals and collapse_creates_flip_or_invalid
        // compare a changed triangle with its own normal before the operation and pass a turn of up to 90 degrees. The
        // normal of a thin triangle is not a reference for the surface: on a curved surface it stands tilted (on a unit
        // sphere at an edge length of 0.23, triangles of quality 0.17 at 40 degrees, by the sagitta of their long edge
        // and by edge midpoints not yet projected), and one collapse turns it by another 55 degrees, to face into the
        // surface, without the test seeing more than those 55. So a collapse or valence flip is also rejected if a new triangle
        //  - ends more than 70 degrees from the ring normal: the sum of the normals (cross products, so area weighted:
        //    thin triangles count little) before the operation of the triangles around the edge's two vertices, each
        //    weighted with the cosine of its angle to the triangle's old normal, 0 if it faces against it (for a flip:
        //    to the sum of the two old normals), and
        //  - is farther from it than the old triangle was (for a flip: than that sum).
        // The ring normal is taken from the mesh as it is, so the check has no state and holds in every pass of every
        // subclass; the weight leaves out the triangles that face against the old normal, so across a sharp crease or
        // the rim of a thin plate the reference is the triangle's own side, and it is continuous: a face at right
        // angles (the cap at the rim of a cylinder) has the weight 0, not a share that depends on the rounding of a dot
        // product near 0 (with a 0 / 1 weight the result changed with a rotation of the input). A triangle that does not
        // turn (a collapse along a crease, in a plane) is never rejected, however far its side is from the ring normal. (Reducer.PreventFoldOver
        // is the same idea with the input normals each vertex has absorbed, which a remesher's moving vertices do not
        // have.) Measured on the jittered spheres of the issue (503 inputs, 6 passes): inputs with an inward facing
        // triangle after some pass 452 -> 2, after the last 105 -> 0; a bound of 90 degrees leaves 152 and 15, of 80
        // degrees 27 and 1, of 60 degrees 1 and 0 (benchmarks/RemeshQualityBenchmark/README.md).
        const double RingTurnCos = 0.3420201433256687;      // cos 70 degrees
        // (cosines equal up to rounding are not a turn)
        const double RingTurnSlack = 1e-9;
        // A collapse is checked for every triangle around the edge against all of them: quadratic in their number. Above
        // this number (a vertex of a valence above about 60, eg the pole of a fan with thousands of triangles, where
        // one collapse would take millions of products) the collapse keeps the tests it had.
        const int RingMaxTriangles = 128;

        // (scratch of the ring checks, which run in ProcessEdge, serially: the triangles around the edge's two vertices
        // with their corners and normals before the operation)
        struct RingTriangle { public int tid; public Index3i t; public Vector3d a, b, c, n, unit; }
        RingTriangle[] ringTriangles = new RingTriangle[32];
        int ringCount = 0;

        // the triangles around a and b (each once), their normals from edges scaled by f
        void collect_ring(int a, int b, double f)
        {
            ringCount = 0;
            for (int k = 0; k < 2; ++k)
                foreach (int tid in mesh.VtxTrianglesItr(k == 0 ? a : b)) {
                    Index3i t = mesh.GetTriangle(tid);
                    if (k == 1 && (t.a == a || t.b == a || t.c == a))
                        continue;
                    if (ringCount == ringTriangles.Length)
                        Array.Resize(ref ringTriangles, 2 * ringCount);
                    ref RingTriangle r = ref ringTriangles[ringCount++];
                    r.tid = tid; r.t = t;
                    mesh.GetTriVertices(tid, ref r.a, ref r.b, ref r.c);
                    r.n = ((r.b - r.a) * f).Cross((r.c - r.a) * f);
                    // (a triangle without an area, or with one too small for the length of its normal, has no weight)
                    double length = r.n.Length;
                    r.unit = (length > 0) ? r.n / length : Vector3d.Zero;
                }
        }

        // The sum of the collected normals, each weighted with the cosine of its angle to o (0 if it faces against o).
        // The cosines come from unit vectors, so the sum has the size of a normal (an edge length squared) and the
        // products in ring_cos that of two: no underflow or overflow where the flip tests have none.
        Vector3d facing_ring_normal(ref Vector3d o)
        {
            Vector3d sum = Vector3d.Zero;
            double length = o.Length;
            if (!(length > 0))
                return sum;
            Vector3d unit = o / length;
            for (int i = 0; i < ringCount; ++i) {
                double w = ringTriangles[i].unit.Dot(unit);
                if (w > 0)
                    sum += w * ringTriangles[i].n;
            }
            return sum;
        }

        // the cosine between n and ring; false if one of them has no length
        static bool ring_cos(ref Vector3d n, ref Vector3d ring, out double cos)
        {
            double l = n.Length * ring.Length;
            cos = n.Dot(ring) / l;
            return l > 0 && !double.IsNaN(cos) && !double.IsInfinity(cos);
        }

        // a new triangle (normal nNew) is beyond the bound from the ring normal and farther than cosOld
        static bool turns_from_ring(ref Vector3d nNew, ref Vector3d ring, double cosOld)
        {
            double cosNew;
            if (ring_cos(ref nNew, ref ring, out cosNew) == false)
                return false;       // (a flat new triangle: collapse_creates_flat, flip_creates_degenerate)
            return cosNew <= RingTurnCos && cosNew < cosOld - RingTurnSlack;
        }

        // collapsing edge [a,b] (triangles t0, t1) to newPos turns a triangle of either one-ring away from its ring normal
        internal bool collapse_turns_from_ring(int a, int b, ref Vector3d newPos, int t0, int t1)
        {
            Vector3d pa = mesh.GetVertex(a), pb = mesh.GetVertex(b);
            Vector3d pc = mesh.GetVertex(IndexUtil.find_tri_other_vtx(a, b, mesh.GetTriangle(t0)));
            // (one factor for all normals, 1 for ordinary sizes: see collapse_creates_flip_or_invalid)
            double f = flip_edge_scale(ref pa, ref pb, ref pc);
            collect_ring(a, b, f);
            if (ringCount > RingMaxTriangles)
                return false;
            for (int i = 0; i < ringCount; ++i) {
                if (ringTriangles[i].tid == t0 || ringTriangles[i].tid == t1)
                    continue;
                Vector3d nOld = ringTriangles[i].n;
                Vector3d ring = facing_ring_normal(ref nOld);
                double cosOld;
                if (ring_cos(ref nOld, ref ring, out cosOld) == false)
                    continue;       // a flat triangle has no side
                Index3i t = ringTriangles[i].t;
                pa = (t.a == a || t.a == b) ? newPos : ringTriangles[i].a;
                pb = (t.b == a || t.b == b) ? newPos : ringTriangles[i].b;
                pc = (t.c == a || t.c == b) ? newPos : ringTriangles[i].c;
                Vector3d nNew = ((pb - pa) * f).Cross((pc - pa) * f);
                if (turns_from_ring(ref nNew, ref ring, cosOld))
                    return true;
            }
            return false;
        }

        // the flip of edge [a,b] (opposite vertices c, d; t0 the triangle with c) turns a new triangle away from the ring
        // normal of the old pair (the sum of its two normals takes the place of the old normal)
        internal bool flip_turns_from_ring(int a, int b, int c, int d, int t0)
        {
            Index3i tri = mesh.GetTriangle(t0);
            int oa = a, ob = b;
            IndexUtil.orient_tri_edge(ref oa, ref ob, ref tri);
            Vector3d vA = mesh.GetVertex(oa), vB = mesh.GetVertex(ob), vC = mesh.GetVertex(c), vD = mesh.GetVertex(d);
            double f = flip_edge_scale(ref vA, ref vB, ref vC);
            Vector3d nOld = ((vB - vA) * f).Cross((vC - vA) * f) + ((vA - vB) * f).Cross((vD - vB) * f);
            collect_ring(a, b, f);
            Vector3d ring = facing_ring_normal(ref nOld);
            double cosOld;
            if (ring_cos(ref nOld, ref ring, out cosOld) == false)
                return false;       // a flat pair has no side
            Vector3d f0 = ((vD - vC) * f).Cross((vB - vC) * f), f1 = ((vC - vD) * f).Cross((vA - vD) * f);
            return turns_from_ring(ref f0, ref ring, cosOld) || turns_from_ring(ref f1, ref ring, cosOld);
        }

        // quality (MeshRefinerBase.TriangleQuality) below which a triangle counts as degenerate for flips
        const double DegenerateFlipQuality = 1e-6;

        // edge [a,b] with opposite vertices c and d: one of the triangles after the flip would be degenerate
        bool flip_creates_degenerate(ref Vector3d vA, ref Vector3d vB, int c, int d)
        {
            Vector3d vC = mesh.GetVertex(c), vD = mesh.GetVertex(d);
            return Math.Min(TriangleQuality(ref vC, ref vD, ref vB), TriangleQuality(ref vD, ref vC, ref vA)) < DegenerateFlipQuality;
        }

        // edge [a,b] with opposite vertices c and d: true if one of its triangles is degenerate, both
        // triangles after the flip are not, and the flip keeps the orientation (cd crosses ab)
        bool flip_removes_degenerate(ref Vector3d vA, ref Vector3d vB, int c, int d)
        {
            Vector3d vC = mesh.GetVertex(c), vD = mesh.GetVertex(d);
            double q0 = TriangleQuality(ref vA, ref vB, ref vC), q1 = TriangleQuality(ref vB, ref vA, ref vD);
            if (Math.Min(q0, q1) >= DegenerateFlipQuality)
                return false;
            double n0 = TriangleQuality(ref vC, ref vD, ref vB), n1 = TriangleQuality(ref vD, ref vC, ref vA);
            if (Math.Min(n0, n1) < 100 * DegenerateFlipQuality)
                return false;
            // the new triangles must face the same way as the non-degenerate old one
            Vector3d nOld = (q0 >= q1) ? MathUtil.Normal(ref vA, ref vB, ref vC) : MathUtil.Normal(ref vB, ref vA, ref vD);
            Vector3d nn0 = MathUtil.Normal(ref vC, ref vD, ref vB), nn1 = MathUtil.Normal(ref vD, ref vC, ref vA);
            return nOld.Dot(nn0) > 0 && nOld.Dot(nn1) > 0;
        }


        // edge [a,b] with opposite vertices c and d: one of its triangles is below MinTriangleQuality, the flip at
        // least doubles the minimum quality of the pair, and the new triangles face within 60 degrees of the better
        // old one (no flips across a ridge). Cosines from the unnormalized cross products: no absolute thresholds.
        bool flip_improves_poor(ref Vector3d vA, ref Vector3d vB, int c, int d)
        {
            Vector3d vC = mesh.GetVertex(c), vD = mesh.GetVertex(d);
            double q0 = TriangleQuality(ref vA, ref vB, ref vC), q1 = TriangleQuality(ref vB, ref vA, ref vD);
            double qmin = Math.Min(q0, q1);
            if (qmin >= MinTriangleQuality)
                return false;
            double n0 = TriangleQuality(ref vC, ref vD, ref vB), n1 = TriangleQuality(ref vD, ref vC, ref vA);
            if (!(Math.Min(n0, n1) > 2 * qmin))
                return false;
            Vector3d nOld = (q0 >= q1) ? (vB - vA).Cross(vC - vA) : (vA - vB).Cross(vD - vB);
            Vector3d nn0 = (vD - vC).Cross(vB - vC), nn1 = (vC - vD).Cross(vA - vD);
            return cos_above(ref nOld, ref nn0, 0.5) && cos_above(ref nOld, ref nn1, 0.5);
        }

        // collapsing edge [a,b] (triangles t0, t1) to newPos leaves a triangle of either one-ring flat that was not
        bool collapse_creates_flat(int a, int b, ref Vector3d newPos, int t0, int t1)
        {
            for (int k = 0; k < 2; ++k)
                foreach (int tid in mesh.VtxTrianglesItr(k == 0 ? a : b)) {
                    if (tid == t0 || tid == t1)
                        continue;
                    Index3i t = mesh.GetTriangle(tid);
                    Vector3d pa = mesh.GetVertex(t.a), pb = mesh.GetVertex(t.b), pc = mesh.GetVertex(t.c);
                    if (TriangleQuality(ref pa, ref pb, ref pc) < DegenerateFlipQuality)
                        continue;       // already flat
                    if (t.a == a || t.a == b) pa = newPos;
                    if (t.b == a || t.b == b) pb = newPos;
                    if (t.c == a || t.c == b) pc = newPos;
                    if (TriangleQuality(ref pa, ref pb, ref pc) < DegenerateFlipQuality)
                        return true;
                }
            return false;
        }

        // the cosine of the angle between the (unnormalized) vectors is above c
        static bool cos_above(ref Vector3d u, ref Vector3d v, double c)
        {
            double dot = u.Dot(v);
            return dot > 0 && dot * dot > c * c * u.LengthSquared * v.LengthSquared;
        }

        // MinTriangleQuality, issue #621. At the rim of a flat cap (the rim a feature curve) a flip or collapse can create a
        // side triangle with its corners on the rim (or two on it and one on the cap): it lies in the cap's plane, folded
        // onto the cap, and overlaps the cap's triangles there without flipping a normal (the side faces sideways, the
        // fold upwards, the cap downwards), so the normal checks pass it; a side triangle with a rim chord as an edge (two
        // rim vertices with a third between them) crosses the cap along it. Such a triangle has two or more feature
        // vertices (constrained to a curve or fixed), and the triangles it crosses lie around its feature corners, facing
        // away from it. So the new triangles with two or more feature vertices are tested exactly (pair_intersects) against
        // the triangles around their feature corners that face away (by more than 90 degrees), after the operation. The operation
        // is rejected if it gives more such intersections than its old triangles had (an operation at an existing
        // intersection, which the passes may still repair, is not blocked for it). The filters keep the exact tests to
        // operations at feature curves.

        bool is_feature_vertex(int vid) => vertex_is_constrained(vid);

        // the flip of edge [a,b] (triangles t0, t1, opposite vertices c, d) creates a feature fold
        internal bool flip_creates_feature_fold(int a, int b, int c, int d, int t0, int t1, double maxEdgeLen)
        {
            // not where the mesh is still far coarser than the target (an edge longer than 3 x the split length, as on
            // the input of a coarse cone, where the edges from the rim to the apex are flipped into rim chords): a fold
            // there is split up and repaired in the next passes, and rejecting those flips sends the passes elsewhere
            // (with PinSharpVertices on cone12 into hundreds of crossings at the cap). RemesherPro revisits only queued
            // edges, so a fold let through there can stay: 3 x, not less. Edges of the target size are split above 4/3
            // of it, so the passes that end the remesh are always checked
            if (mesh.GetVertex(a).DistanceSquared(mesh.GetVertex(b)) > 9 * maxEdgeLen * maxEdgeLen)
                return false;
            int nFeature = (is_feature_vertex(c) ? 1 : 0) + (is_feature_vertex(d) ? 1 : 0);
            if (nFeature == 0)
                return false;       // both new triangles have fewer than two feature vertices
            Index3i tri = mesh.GetTriangle(t0);
            int oa = a, ob = b;
            IndexUtil.orient_tri_edge(ref oa, ref ob, ref tri);
            var n0 = new Index3i(c, d, ob);
            var n1 = new Index3i(d, c, oa);
            int after = 0;
            if (nFeature + (is_feature_vertex(ob) ? 1 : 0) >= 2)
                after += fold_count(n0, n1, t0, t1, -1, -1, -1, Vector3d.Zero);
            if (nFeature + (is_feature_vertex(oa) ? 1 : 0) >= 2)
                after += fold_count(n1, n0, t0, t1, -1, -1, -1, Vector3d.Zero);
            if (after == 0)
                return false;
            // the old triangles, counted the same way (two or more feature vertices, at their feature corners)
            Index3i o0 = mesh.GetTriangle(t0), o1 = mesh.GetTriangle(t1);
            int before = 0;
            if (feature_count(o0) >= 2)
                before += fold_count(o0, o1, t0, t1, -1, -1, -1, Vector3d.Zero);
            if (feature_count(o1) >= 2)
                before += fold_count(o1, o0, t0, t1, -1, -1, -1, Vector3d.Zero);
            return after > before;
        }

        // collapsing edge [a,b] (triangles t0, t1) to vKeep at newPos creates a feature fold. Only a collapse of a vertex
        // that is not on a feature onto one that is (or onto a point of its curve): its triangles gain a feature vertex,
        // the way a side triangle next to the rim gets all its corners on the rim. (A collapse along a curve or away from
        // the curves leaves the number of feature vertices of each triangle as it was.)
        internal bool collapse_creates_feature_fold(int a, int b, int vKeep, Vector3d newPos, int t0, int t1)
        {
            bool fa = is_feature_vertex(a), fb = is_feature_vertex(b);
            if (fa == fb)
                return false;
            int v = fa ? b : a;         // the vertex that joins the feature
            foldRing.Clear();
            mesh.GetVtxTriangles(v, foldRing, true);
            int after = 0;
            foreach (int tid in foldRing) {
                if (tid == t0 || tid == t1)
                    continue;
                Index3i t = mesh.GetTriangle(tid);
                int nFeature = 1;       // vKeep
                for (int i = 0; i < 3; ++i)
                    if (t[i] != v && is_feature_vertex(t[i])) nFeature++;
                if (nFeature >= 2) {
                    Index3i mt = map_collapsed(t, a, b, vKeep);
                    after += fold_count(mt, mt, t0, t1, a, b, vKeep, newPos);
                }
            }
            if (after == 0)
                return false;
            // the same triangles before the collapse, counted the same way: the same filter, and v (which becomes
            // vKeep) as a feature corner
            int before = 0;
            Vector3d vPos = mesh.GetVertex(v);
            foreach (int tid in foldRing) {
                if (tid == t0 || tid == t1)
                    continue;
                Index3i t = mesh.GetTriangle(tid);
                if (feature_count(t) + 1 >= 2)
                    before += fold_count(t, t, -1, -1, -1, -1, v, vPos);
            }
            return after > before;
        }

        // (scratch lists of the fold checks, which run in ProcessEdge, serially)
        readonly List<int> foldRing = new List<int>(), foldNbrs = new List<int>(), foldSeen = new List<int>();

        int feature_count(Index3i t) => (is_feature_vertex(t.a) ? 1 : 0) + (is_feature_vertex(t.b) ? 1 : 0) + (is_feature_vertex(t.c) ? 1 : 0);

        static Index3i map_collapsed(Index3i t, int a, int b, int vKeep)
        {
            if (a < 0)
                return t;
            if (t.a == a || t.a == b) t.a = vKeep;
            if (t.b == a || t.b == b) t.b = vKeep;
            if (t.c == a || t.c == b) t.c = vKeep;
            return t;
        }

        Vector3d mapped_vertex(int v, int vKeep, Vector3d newPos) => (v == vKeep) ? newPos : mesh.GetVertex(v);

        // the number of triangles that triangle nt (vertex ids after the operation) intersects and that face away from it
        // (faces_against): the other new triangle other (a flip; nt itself otherwise), and the current triangles around
        // the feature corners of nt other than nt, r0 and r1. vKeep is at newPos and counts as a feature corner; with
        // a >= 0, a and b are collapsed to it (its triangles are those of a and b), with a < 0 it is a vertex of the mesh
        int fold_count(Index3i nt, Index3i other, int r0, int r1, int a, int b, int vKeep, Vector3d newPos)
        {
            var T = new Triangle3d(mapped_vertex(nt.a, vKeep, newPos), mapped_vertex(nt.b, vKeep, newPos), mapped_vertex(nt.c, vKeep, newPos));
            if (ExactTriangleIntersection.IsDegenerate(ref T))
                return 0;       // (no orientation, and the metric skips it; collapse_creates_flat rejects new ones)
            Vector3d nT = (T.V1 - T.V0).Cross(T.V2 - T.V0);
            int count = 0;
            if (other != nt) {
                var O = new Triangle3d(mapped_vertex(other.a, vKeep, newPos), mapped_vertex(other.b, vKeep, newPos), mapped_vertex(other.c, vKeep, newPos));
                if (faces_against(ref nT, ref O) && ExactTriangleIntersection.IsDegenerate(ref O) == false && pair_intersects(nt, ref T, other, ref O))
                    count++;
            }
            foldSeen.Clear();
            for (int i = 0; i < 3; ++i) {
                int w = nt[i];
                if (w != vKeep && is_feature_vertex(w) == false)
                    continue;       // (the triangles a fold overlaps lie at its feature corners)
                for (int k = 0; k < 2; ++k) {
                    int src = (w == vKeep && a >= 0) ? (k == 0 ? a : b) : (k == 0 ? w : -1);
                    if (src < 0)
                        continue;
                    foldNbrs.Clear();
                    mesh.GetVtxTriangles(src, foldNbrs, true);
                    foreach (int tid in foldNbrs) {
                        if (tid == r0 || tid == r1 || foldSeen.Contains(tid))
                            continue;
                        foldSeen.Add(tid);
                        Index3i u = map_collapsed(mesh.GetTriangle(tid), a, b, vKeep);
                        if (u == nt)
                            continue;
                        var U = new Triangle3d(mapped_vertex(u.a, vKeep, newPos), mapped_vertex(u.b, vKeep, newPos), mapped_vertex(u.c, vKeep, newPos));
                        if (faces_against(ref nT, ref U) == false || ExactTriangleIntersection.IsDegenerate(ref U))
                            continue;
                        if (pair_intersects(nt, ref T, u, ref U))
                            count++;
                    }
                }
            }
            return count;
        }

        // the triangle U faces more than 90 degrees away from the (unnormalized) normal nT: a fold lies on the cap facing
        // against it (180 degrees), a side triangle crossing the cap along a rim chord 100..125 degrees for these cones
        // and tapers (with 120 degrees, RemesherPro, which does not revisit them, kept such crossings). The sign of a dot
        // product of cross products, in floating point: no absolute threshold, the same decision under 2^k scaling, but
        // not exact near 90 degrees (a pair there may be tested or not; it only filters which pairs get the exact test)
        static bool faces_against(ref Vector3d nT, ref Triangle3d U)
        {
            Vector3d nU = (U.V1 - U.V0).Cross(U.V2 - U.V0);
            double dot = nT.Dot(nU);
            return dot < 0;
        }

        // edge [a,b] with opposite vertices c and d (d may be invalid): a neighbouring triangle is flat
        bool has_flat_neighbour(ref Vector3d vA, ref Vector3d vB, int c, int d)
        {
            Vector3d vC = mesh.GetVertex(c);
            if (TriangleQuality(ref vA, ref vB, ref vC) < DegenerateFlipQuality)
                return true;
            if (d == DMesh3.InvalidID)
                return false;
            Vector3d vD = mesh.GetVertex(d);
            return TriangleQuality(ref vB, ref vA, ref vD) < DegenerateFlipQuality;
        }

        // PreventSelfIntersections: the current triangles by grid cell, valid while mesh.Timestamp == gridTimestamp
        TriangleHashGrid triangleGrid;
        int gridTimestamp = -1;
        readonly HashSet<int> gridChangedTris = new HashSet<int>();
        readonly List<Index3i> gridNewIds = new List<Index3i>();
        readonly List<Triangle3d> gridNewTris = new List<Triangle3d>();

        /// <summary> PreventSelfIntersections: (re)build the triangle grid if the mesh changed since it was updated </summary>
        protected void ensure_triangle_grid()
        {
            if (triangleGrid != null && gridTimestamp == mesh.Timestamp)
                return;
            // cells of about the target edge length (the triangles the remesher creates), but not below the mean edge
            // of the mesh and not above twice it (relative values only: scale invariant). A cell far above the
            // triangles holds hundreds of them that every query visits (a thin tube with a wall-thickness sizing
            // field, target 0.8 but edges of 0.05: 3.6 s to 2.1 s); the queries' answers do not depend on the cell
            // size, and a triangle larger than 16 cells goes to a coarser level of the grid.
            double sum = 0; int n = 0;
            foreach (int eid in mesh.EdgeIndices()) {
                Index2i ev = mesh.GetEdgeV(eid);
                sum += mesh.GetVertex(ev.a).Distance(mesh.GetVertex(ev.b)); n++;
            }
            double mean = sum / Math.Max(1, n);
            double cell = Math.Max(mean, Math.Min(MaxEdgeLength, 2 * mean));
            if (!(cell > 0) || double.IsInfinity(cell))
                cell = Math.Max(mesh.CachedBounds.MaxDim, double.Epsilon);
            triangleGrid = new TriangleHashGrid(mesh.CachedBounds.Min, cell);
            foreach (int tid in mesh.TriangleIndices())
                triangleGrid.Insert(tid, triangle_box(tid));
            gridTimestamp = mesh.Timestamp;
        }

        AxisAlignedBox3d triangle_box(int tid)
        {
            Vector3d p0 = Vector3d.Zero, p1 = Vector3d.Zero, p2 = Vector3d.Zero;
            mesh.GetTriVertices(tid, ref p0, ref p1, ref p2);
            var box = new AxisAlignedBox3d(p0); box.Contain(p1); box.Contain(p2);
            return box;
        }

        // re-insert the triangles (their boxes changed), and the grid is up to date again
        void update_triangle_grid(int t0, int t1 = DMesh3.InvalidID)
        {
            foreach (int tid in new[] { t0, t1 }) {
                if (tid == DMesh3.InvalidID) continue;
                triangleGrid.Remove(tid);
                if (mesh.IsTriangle(tid))
                    triangleGrid.Insert(tid, triangle_box(tid));
            }
            gridTimestamp = mesh.Timestamp;
        }

        void update_triangle_grid_around(int vID)
        {
            foreach (int tid in mesh.VtxTrianglesItr(vID)) {
                triangleGrid.Remove(tid);
                triangleGrid.Insert(tid, triangle_box(tid));
            }
            gridTimestamp = mesh.Timestamp;
        }

        // after a collapse to vKeep: the triangles of the old one-rings (in gridChangedTris) are gone or changed
        void update_triangle_grid_after_collapse(int vKeep)
        {
            foreach (int tid in gridChangedTris)
                triangleGrid.Remove(tid);
            update_triangle_grid_around(vKeep);
        }

        // triangle A (vertex ids ia) intersects a triangle of the grid that is not in exclude (beyond shared vertices
        // or edges). Calls hit for each one if given, else stops at the first; skips the triangles for which skip is true
        bool intersects_grid(Index3i ia, ref Triangle3d A, HashSet<int> exclude, Action<int> hit = null, Func<int, bool> skip = null)
        {
            AxisAlignedBox3d box = new AxisAlignedBox3d(A.V0); box.Contain(A.V1); box.Contain(A.V2);
            bool found = false;
            Triangle3d tri = A;
            triangleGrid.Query(box, (tc) => {
                // (Query compares closed boxes; AxisAlignedBox3d.Intersects is open and misses the flat boxes of
                // coplanar triangles on an axis plane)
                if ((found && hit == null) || (exclude != null && exclude.Contains(tc)) || mesh.IsTriangle(tc) == false)
                    return;
                if (skip != null && skip(tc))
                    return;
                Index3i ic = mesh.GetTriangle(tc);
                Triangle3d C = new Triangle3d(mesh.GetVertex(ic.a), mesh.GetVertex(ic.b), mesh.GetVertex(ic.c));
                if (ExactTriangleIntersection.IsDegenerate(ref C))
                    return;
                if (pair_intersects(ia, ref tri, ic, ref C)) {
                    found = true;
                    hit?.Invoke(tc);
                }
            });
            return found;
        }

        // ExactTriangleIntersection.IntersectsBeyondShared (the same answer). First TriangleTriangleFilter (with the plane
        // sides of neighbours in Orient3d's filter, BeyondSharedNeighbours, which decide most neighbours on curved surfaces), which decides
        // the pairs a projection onto an axis plane settles (nearly coplanar neighbours, triangles in one axis plane)
        // with Orient2d alone; then an exact shortcut for the common case of neighbours that share one vertex s: if the
        // other two corners of one triangle lie strictly on the same side of the other's plane, it meets that plane only
        // at s, so the pair meets only at s
        internal static bool pair_intersects(Index3i ia, ref Triangle3d A, Index3i ib, ref Triangle3d B)
        {
            // (neighbours on a curved surface: the plane sides in Orient3d's filter decide most of them first)
            int filtered = TriangleTriangleFilter.BeyondSharedNeighbours(ia, ref A, ib, ref B);
            if (filtered != TriangleTriangleFilter.Undecided)
                return filtered == TriangleTriangleFilter.Intersecting;
            int nShared = 0, sa = -1, sb = -1;
            for (int i = 0; i < 3; ++i)
                for (int j = 0; j < 3; ++j)
                    if (ia[i] == ib[j]) { nShared++; sa = i; sb = j; }
            if (nShared == 1) {
                if (beyond_plane(ref A, sa, B[(sb + 1) % 3], B[(sb + 2) % 3]) || beyond_plane(ref B, sb, A[(sa + 1) % 3], A[(sa + 2) % 3]))
                    return false;
            }
            return ExactTriangleIntersection.IntersectsBeyondShared(ia, ref A, ib, ref B);
        }

        // u and w strictly on the same side of the plane of T (s: the index of the shared corner, the plane's origin)
        static bool beyond_plane(ref Triangle3d T, int s, Vector3d u, Vector3d w)
        {
            Vector3d o = T[s], p = T[(s + 1) % 3], q = T[(s + 2) % 3];
            int su = ExactPredicates.Orient3d(o, p, q, u);
            if (su == 0)
                return false;
            int sw = ExactPredicates.Orient3d(o, p, q, w);
            return su * sw > 0;
        }

        // the new triangles (gridNewIds, gridNewTris) intersect each other or a triangle outside gridChangedTris
        bool new_triangles_intersect()
        {
            for (int i = 0; i < gridNewTris.Count; ++i) {
                Triangle3d A = gridNewTris[i];
                Index3i ia = gridNewIds[i];
                for (int j = i + 1; j < gridNewTris.Count; ++j) {
                    Triangle3d B = gridNewTris[j];
                    if (pair_intersects(ia, ref A, gridNewIds[j], ref B))
                        return true;
                }
                if (intersects_grid(ia, ref A, gridChangedTris))
                    return true;
            }
            return false;
        }

        void add_new_triangle(Index3i ids, Vector3d p0, Vector3d p1, Vector3d p2)
        {
            var tri = new Triangle3d(p0, p1, p2);
            if (ExactTriangleIntersection.IsDegenerate(ref tri))
                return;         // touches nothing beyond its edges (skipped by the metric too)
            gridNewIds.Add(ids); gridNewTris.Add(tri);
        }

        /// <summary>
        /// PreventSelfIntersections: the triangles around a and b after collapsing edge [a,b] to vKeep at newPos
        /// intersect each other or a triangle outside the two one-rings
        /// </summary>
        protected bool collapse_creates_intersection(int a, int b, int vKeep, Vector3d newPos)
        {
            gridChangedTris.Clear(); gridNewIds.Clear(); gridNewTris.Clear();
            foreach (int tid in mesh.VtxTrianglesItr(a)) gridChangedTris.Add(tid);
            foreach (int tid in mesh.VtxTrianglesItr(b)) gridChangedTris.Add(tid);
            foreach (int tid in gridChangedTris) {
                Index3i t = mesh.GetTriangle(tid);
                bool hasA = t.a == a || t.b == a || t.c == a, hasB = t.a == b || t.b == b || t.c == b;
                if (hasA && hasB)
                    continue;       // removed by the collapse
                Index3i nt = t;
                for (int k = 0; k < 3; ++k)
                    if (nt[k] == a || nt[k] == b) nt[k] = vKeep;
                add_new_triangle(nt, nt.a == vKeep ? newPos : mesh.GetVertex(nt.a), nt.b == vKeep ? newPos : mesh.GetVertex(nt.b),
                    nt.c == vKeep ? newPos : mesh.GetVertex(nt.c));
            }
            return new_triangles_intersect();
        }

        /// <summary>
        /// PreventSelfIntersections: the triangles [c,d,b] and [d,c,a] after flipping edge [a,b] (triangles t0, t1)
        /// intersect each other or another triangle
        /// </summary>
        protected bool flip_creates_intersection(int a, int b, int c, int d, int t0, int t1)
        {
            gridChangedTris.Clear(); gridNewIds.Clear(); gridNewTris.Clear();
            gridChangedTris.Add(t0); gridChangedTris.Add(t1);
            add_new_triangle(new Index3i(c, d, b), mesh.GetVertex(c), mesh.GetVertex(d), mesh.GetVertex(b));
            add_new_triangle(new Index3i(d, c, a), mesh.GetVertex(d), mesh.GetVertex(c), mesh.GetVertex(a));
            return new_triangles_intersect();
        }

        bool split_creates_intersection_counted(int a, int b, int c, int d, int t0, int t1)
        {
            if (split_creates_intersection(a, b, c, d, t0, t1) == false)
                return false;
            SelfIntersectionsRejected++;
            return true;
        }

        /// <summary>
        /// PreventSelfIntersections: the triangles after splitting edge [a,b] (triangles t0, t1, opposite vertices c,
        /// d; d invalid at the boundary) at its midpoint intersect each other or another triangle. They lie in the
        /// old ones, but a triangle that touched an old one only at a or b (allowed: a shared vertex) can meet a new
        /// one elsewhere (eg one folded onto the edge near a), and the rounded midpoint is not exactly on the edge.
        /// </summary>
        protected bool split_creates_intersection(int a, int b, int c, int d, int t0, int t1)
        {
            gridChangedTris.Clear(); gridNewIds.Clear(); gridNewTris.Clear();
            gridChangedTris.Add(t0);
            if (t1 != DMesh3.InvalidID) gridChangedTris.Add(t1);
            Vector3d vA = mesh.GetVertex(a), vB = mesh.GetVertex(b), vC = mesh.GetVertex(c);
            Vector3d vM = Vector3d.Lerp(vA, vB, 0.5);      // as DMesh3.SplitEdge
            const int m = -2;       // the new vertex: an id no triangle has
            add_new_triangle(new Index3i(a, m, c), vA, vM, vC);
            add_new_triangle(new Index3i(m, b, c), vM, vB, vC);
            if (d != DMesh3.InvalidID) {
                Vector3d vD = mesh.GetVertex(d);
                add_new_triangle(new Index3i(b, m, d), vB, vM, vD);
                add_new_triangle(new Index3i(m, a, d), vM, vA, vD);
            }
            return new_triangles_intersect();
        }

        // PreventSelfIntersections: after a split, vNew (created at vMid) may have been projected onto its constraint
        // target; it goes back to vMid if its triangles then intersect another one
        void check_split_vertex(int vNew, Vector3d vMid)
        {
            update_triangle_grid_around(vNew);
            if (mesh.GetVertex(vNew) == vMid)
                return;     // the new triangles lie in the old ones
            gridChangedTris.Clear(); gridNewIds.Clear(); gridNewTris.Clear();
            foreach (int tid in mesh.VtxTrianglesItr(vNew)) {
                gridChangedTris.Add(tid);
                Index3i t = mesh.GetTriangle(tid);
                add_new_triangle(t, mesh.GetVertex(t.a), mesh.GetVertex(t.b), mesh.GetVertex(t.c));
            }
            if (new_triangles_intersect()) {
                SelfIntersectionsRejected++;
                mesh.SetVertex(vNew, vMid);
                update_triangle_grid_around(vNew);
            }
        }

        // PreventSelfIntersections, buffered passes: apply the moves (vModifiedV, vBufferV), then revert the moves of
        // both triangles of every intersecting pair with a moved vertex until there is none. The first round (all
        // triangles at a moved vertex) runs in parallel over an AABB tree, the later ones (around the reverted
        // vertices) over the grid; each round collects a set of vertices to revert, so the result does not depend on
        // the order or the thread timing. The grid is up to date afterwards.
        void apply_moves_without_intersections(bool bParallel)
        {
            int NV = mesh.MaxVertexID;
            var oldPos = new Dictionary<int, Vector3d>();
            for (int vid = 0; vid < NV; ++vid) {
                if (vModifiedV[vid] && mesh.IsVertex(vid)) {
                    oldPos[vid] = mesh.GetVertex(vid);
                    mesh.SetVertex(vid, vBufferV[vid]);
                }
            }
            if (oldPos.Count == 0)
                return;
            triangleGrid = null;
            var dirty = new SortedSet<int>();
            foreach (int vid in oldPos.Keys)
                foreach (int tid in mesh.VtxTrianglesItr(vid))
                    dirty.Add(tid);
            var revert = new SortedSet<int>();
            bool is_moved(int vid) { return vModifiedV[vid]; }
            void revert_moved_of(int tid) {
                Index3i t = mesh.GetTriangle(tid);
                if (is_moved(t.a)) revert.Add(t.a);
                if (is_moved(t.b)) revert.Add(t.b);
                if (is_moved(t.c)) revert.Add(t.c);
            }
            first_round_reverts(dirty, revert, bParallel);
            dirty.Clear();
            foreach (int vid in revert) {
                vModifiedV[vid] = false;
                mesh.SetVertex(vid, oldPos[vid]);
                SelfIntersectionsRejected++;
                OnVertexMoveRejected(vid);
            }
            ensure_triangle_grid();     // after the first reverts: the later rounds use it
            foreach (int vid in revert)
                foreach (int tid in mesh.VtxTrianglesItr(vid))
                    dirty.Add(tid);
            while (dirty.Count > 0) {
                revert.Clear();
                foreach (int tid in dirty) {
                    if (mesh.IsTriangle(tid) == false)
                        continue;
                    Index3i t = mesh.GetTriangle(tid);
                    Triangle3d A = new Triangle3d(mesh.GetVertex(t.a), mesh.GetVertex(t.b), mesh.GetVertex(t.c));
                    bool aMoved = is_moved(t.a) || is_moved(t.b) || is_moved(t.c);
                    int self = tid;
                    // MaxDeviation: the band, checked by revert_band_leaving_moves on the moves before these reverts (before
                    // the degenerate skip: a degenerate triangle can still leave the band)
                    if (aMoved && MaxDeviation > 0 && leaves_band_now(tid)) {
                        revert_moved_of(self);
                        continue;
                    }
                    if (ExactTriangleIntersection.IsDegenerate(ref A))
                        continue;
                    // PreventNormalFlips / MinTriangleQuality: revert_flipping_moves checked all moves together; with some of
                    // them reverted the mix around a reverted vertex was not checked (a triangle with one move kept and one reverted)
                    if (aMoved && (PreventNormalFlips || MinTriangleQuality > 0) && flipped_against_before(tid, oldPos)) {
                        revert_moved_of(self);
                        continue;
                    }
                    // a pair of two dirty triangles is tested once, from the lower id (the positions do not change
                    // within the round)
                    intersects_grid(t, ref A, null, (tc) => {
                        if (tc == self)
                            return;
                        Index3i u = mesh.GetTriangle(tc);
                        bool uMoved = is_moved(u.a) || is_moved(u.b) || is_moved(u.c);
                        if (aMoved == false && uMoved == false)
                            return;     // both as before the pass
                        revert_moved_of(self);
                        revert_moved_of(tc);
                    }, (tc) => tc < self && dirty.Contains(tc));
                }
                dirty.Clear();
                foreach (int vid in revert) {
                    vModifiedV[vid] = false;
                    mesh.SetVertex(vid, oldPos[vid]);
                    SelfIntersectionsRejected++;
                    OnVertexMoveRejected(vid);
                }
                foreach (int vid in revert) {
                    update_triangle_grid_around(vid);
                    foreach (int tid in mesh.VtxTrianglesItr(vid))
                        dirty.Add(tid);
                }
            }
            gridTimestamp = mesh.Timestamp;
        }

        // apply_moves_without_intersections with MinTriangleQuality: triangle tid (some vertex still moved) faces against
        // its orientation before the pass (positions in before for the moved vertices), as revert_flipping_moves
        // decides it: a triangle that was not flat must not flip, a flat one that is no longer flat must face the way its
        // (not flat) neighbours did
        bool flipped_against_before(int tid, Dictionary<int, Vector3d> before)
        {
            Vector3d pos_before(int v) { Vector3d p; return before.TryGetValue(v, out p) ? p : mesh.GetVertex(v); }
            Index3i t = mesh.GetTriangle(tid);
            Vector3d a = pos_before(t.a), b = pos_before(t.b), c = pos_before(t.c);
            Vector3d na = mesh.GetVertex(t.a), nb = mesh.GetVertex(t.b), nc = mesh.GetVertex(t.c);
            Vector3d n0 = (b - a).Cross(c - a);
            if (TriangleQuality(ref a, ref b, ref c) < DegenerateFlipQuality) {
                if (TriangleQuality(ref na, ref nb, ref nc) < DegenerateFlipQuality)
                    return false;
                n0 = Vector3d.Zero;
                Index3i nbrs = mesh.GetTriNeighbourTris(tid);
                for (int k = 0; k < 3; ++k) {
                    if (nbrs[k] == DMesh3.InvalidID) continue;
                    Index3i u = mesh.GetTriangle(nbrs[k]);
                    Vector3d p = pos_before(u.a), q = pos_before(u.b), r = pos_before(u.c);
                    if (TriangleQuality(ref p, ref q, ref r) >= DegenerateFlipQuality)
                        n0 += (q - p).Cross(r - p);
                }
            }
            return !((nb - na).Cross(nc - na).Dot(n0) > 0);
        }

        // the first round of apply_moves_without_intersections: the moved vertices of both triangles of every
        // intersecting pair of a triangle in dirty with any other one, where one of the two has a moved vertex
        void first_round_reverts(SortedSet<int> dirty, SortedSet<int> revert, bool bParallel)
        {
            var tree = new DMeshAABBTree3(mesh, true);
            int[] tris = new int[dirty.Count];
            dirty.CopyTo(tris);
            bool[] isDirty = new bool[mesh.MaxTriangleID];
            foreach (int tid in tris)
                isDirty[tid] = true;
            bool moved(Index3i t) { return vModifiedV[t.a] || vModifiedV[t.b] || vModifiedV[t.c]; }
            var hits = new List<int>[tris.Length];
            Action<int> test = (k) => {
                int ta = tris[k];
                if (mesh.IsTriangle(ta) == false)
                    return;
                Index3i ia = mesh.GetTriangle(ta);
                Triangle3d A = new Triangle3d(mesh.GetVertex(ia.a), mesh.GetVertex(ia.b), mesh.GetVertex(ia.c));
                if (ExactTriangleIntersection.IsDegenerate(ref A))
                    return;
                bool aMoved = moved(ia);
                AxisAlignedBox3d box = new AxisAlignedBox3d(A.V0); box.Contain(A.V1); box.Contain(A.V2);
                List<int> local = null;
                tree.DoTraversal(new DMeshAABBTree3.TreeTraversal() {
                    // closed boxes (AxisAlignedBox3d.Intersects is open: flat boxes of axis-plane triangles)
                    NextBoxDF = (b, depth) => !(b.Max.x < box.Min.x || b.Min.x > box.Max.x || b.Max.y < box.Min.y || b.Min.y > box.Max.y
                        || b.Max.z < box.Min.z || b.Min.z > box.Max.z),
                    NextTriangleF = (tb) => {
                        if (tb == ta || (tb < ta && isDirty[tb]))
                            return;         // a pair of two dirty triangles once, from the lower id
                        Index3i ib = mesh.GetTriangle(tb);
                        if (aMoved == false && moved(ib) == false)
                            return;         // both as before the pass
                        Triangle3d B = new Triangle3d(mesh.GetVertex(ib.a), mesh.GetVertex(ib.b), mesh.GetVertex(ib.c));
                        if (ExactTriangleIntersection.IsDegenerate(ref B))
                            return;
                        if (pair_intersects(ia, ref A, ib, ref B)) {
                            if (local == null) local = new List<int>();
                            local.Add(tb);
                        }
                    }
                });
                hits[k] = local;
            };
            if (bParallel)
                gParallel.ForEach(Interval1i.Range(tris.Length), test);
            else
                for (int k = 0; k < tris.Length; ++k) test(k);
            void revert_moved(int tid) {
                Index3i t = mesh.GetTriangle(tid);
                if (vModifiedV[t.a]) revert.Add(t.a);
                if (vModifiedV[t.b]) revert.Add(t.b);
                if (vModifiedV[t.c]) revert.Add(t.c);
            }
            for (int k = 0; k < tris.Length; ++k) {
                if (hits[k] == null)
                    continue;
                revert_moved(tris[k]);
                foreach (int tb in hits[k])
                    revert_moved(tb);
            }
        }

        /// <summary>
        /// True if moving vertex vID to newPos flips one of its (not flat) triangles, or leaves one below
        /// MinTriangleQuality and below the worst quality around vID before the move.
        /// </summary>
        protected bool move_degrades(int vID, Vector3d newPos, bool flipsOnly = false)
        {
            double qOld = double.MaxValue, qNew = double.MaxValue;
            Vector3d ring = Vector3d.Zero;      // the summed normals of the triangles that are not flat
            bool anyFlat = false;
            foreach (int tid in mesh.VtxTrianglesItr(vID)) {
                Index3i t = mesh.GetTriangle(tid);
                Vector3d a = mesh.GetVertex(t.a), b = mesh.GetVertex(t.b), c = mesh.GetVertex(t.c);
                Vector3d n0 = (b - a).Cross(c - a);
                double q0 = TriangleQuality(ref a, ref b, ref c);
                qOld = Math.Min(qOld, q0);
                if (t.a == vID) a = newPos; else if (t.b == vID) b = newPos; else c = newPos;
                Vector3d n1 = (b - a).Cross(c - a);
                if (q0 >= DegenerateFlipQuality) {
                    if (!(n0.Dot(n1) > 0))
                        return true;
                    ring += n0;
                } else
                    anyFlat = true;
                qNew = Math.Min(qNew, TriangleQuality(ref a, ref b, ref c));
            }
            // a flat triangle has no orientation to keep (the move may be the one that repairs it), but if it does not
            // stay flat it must face the way its neighbours around vID did, not fold over
            if (anyFlat && folds_flat_triangle(vID, newPos, ref ring))
                return true;
            return flipsOnly == false && qNew < MinTriangleQuality && qNew < qOld;
        }

        // moving vID to newPos turns one of its flat triangles into one facing against ring
        bool folds_flat_triangle(int vID, Vector3d newPos, ref Vector3d ring)
        {
            foreach (int tid in mesh.VtxTrianglesItr(vID)) {
                Index3i t = mesh.GetTriangle(tid);
                Vector3d a = mesh.GetVertex(t.a), b = mesh.GetVertex(t.b), c = mesh.GetVertex(t.c);
                if (TriangleQuality(ref a, ref b, ref c) >= DegenerateFlipQuality)
                    continue;
                if (t.a == vID) a = newPos; else if (t.b == vID) b = newPos; else c = newPos;
                if (TriangleQuality(ref a, ref b, ref c) < DegenerateFlipQuality)
                    continue;       // still flat: not worse
                if (!((b - a).Cross(c - a).Dot(ring) > 0))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// MinTriangleQuality: the projection of vertex vID from cur towards projected, or the largest of the half,
        /// quarter and eighth of that step that flips none of its triangles (the next pass gets closer); cur if none
        /// does (then OnVertexMoveRejected).
        /// </summary>
        protected Vector3d guarded_projection(int vID, Vector3d cur, Vector3d projected)
        {
            double t = 1;
            for (int k = 0; k < 4; ++k, t *= 0.5) {
                Vector3d p = (k == 0) ? projected : Vector3d.Lerp(cur, projected, t);
                if (move_degrades(vID, p, true) == false)
                    return p;
            }
            OnVertexMoveRejected(vID);
            return cur;
        }

        /// <summary> called (possibly in parallel) when MinTriangleQuality rejects a smoothing or projection move of vID </summary>
        protected virtual void OnVertexMoveRejected(int vID)
        {
        }

        // used by collapse-edge to get projected position for new vertex
        protected virtual Vector3d get_projected_collapse_position(int vid, Vector3d vNewPos)
        {
            if (constraints != null) {
                VertexConstraint vc = constraints.GetVertexConstraint(vid);
                if (vc.Target != null) 
                    return vc.Target.Project(vNewPos, vid);
                if (vc.Fixed)
                    return vNewPos;
            }
            // no constraint applied, so if we have a target surface, project to that
            if ( EnableInlineProjection && target != null ) {
                if (VertexControlF == null || (VertexControlF(vid) & VertexControl.NoProject) == 0)
                    return target.Project(vNewPos, vid);
            }
            return vNewPos;
        }







		protected virtual void FullSmoothPass_InPlace(bool bParallel) {
            Func<DMesh3, int, double, Vector3d> smoothFunc = MeshUtil.UniformSmooth;
            if (CustomSmoothF != null) {
                smoothFunc = CustomSmoothF;
            } else {
                if (SmoothType == SmoothTypes.MeanValue)
                    smoothFunc = MeshUtil.MeanValueSmooth;
                else if (SmoothType == SmoothTypes.Cotan)
                    smoothFunc = MeshUtil.CotanSmooth;
            }

            Action<int> smooth = (vID) => {
                bool bModified = false;
                Vector3d vSmoothed = ComputeSmoothedVertexPos(vID, smoothFunc, out bModified);
                if ( bModified )
                    mesh.SetVertex(vID, vSmoothed);
            };

            if (bParallel) {
                gParallel.ForEachSmall<int>(smooth_vertices(), smooth);
            } else {
                foreach ( int vID in smooth_vertices() )
                    smooth(vID);
            }
		}




        protected virtual void FullSmoothPass_Buffer(bool bParallel)
        {
            InitializeVertexBufferForPass();

            Func<DMesh3, int, double, Vector3d> smoothFunc = MeshUtil.UniformSmooth;
            if (CustomSmoothF != null) {
                smoothFunc = CustomSmoothF;
            } else {
                if (SmoothType == SmoothTypes.MeanValue)
                    smoothFunc = MeshUtil.MeanValueSmooth;
                else if (SmoothType == SmoothTypes.Cotan)
                    smoothFunc = MeshUtil.CotanSmooth;
            }

            Action<int> smooth = (vID) => {
                bool bModified = false;
                Vector3d vSmoothed = ComputeSmoothedVertexPos(vID, smoothFunc, out bModified);
                if (bModified) {
                    vModifiedV[vID] = true;
                    vBufferV[vID] = vSmoothed;
                }
            };

            if (bParallel) {
                gParallel.ForEachSmall<int>(smooth_vertices(), smooth);
            } else {
                foreach (int vID in smooth_vertices())
                    smooth(vID);
            }

            ApplyVertexBuffer(bParallel);
        }



        protected DVector<Vector3d> vBufferV = new DVector<Vector3d>();
        // bool[], not BitArray: the parallel passes set flags of different vertices concurrently, and a
        // BitArray packs 32 flags into one int, so those writes race (read-modify-write) and lose flags
        protected bool[] vModifiedV = new bool[4096];

        // MinTriangleQuality: each buffered move was checked against the old positions of its neighbours, but neighbours
        // move together: revert the moves of every (not flat) triangle that the buffered positions flip, until none
        // does. In triangle id order, so the result does not depend on the thread timing.
        void revert_flipping_moves()
        {
            bool changed = true;
            while (changed) {
                changed = false;
                foreach (int tid in mesh.TriangleIndices()) {
                    Index3i t = mesh.GetTriangle(tid);
                    if (!(vModifiedV[t.a] || vModifiedV[t.b] || vModifiedV[t.c]))
                        continue;
                    Vector3d a = mesh.GetVertex(t.a), b = mesh.GetVertex(t.b), c = mesh.GetVertex(t.c);
                    Vector3d na = vModifiedV[t.a] ? vBufferV[t.a] : a, nb = vModifiedV[t.b] ? vBufferV[t.b] : b, nc = vModifiedV[t.c] ? vBufferV[t.c] : c;
                    Vector3d n0 = (b - a).Cross(c - a);
                    if (TriangleQuality(ref a, ref b, ref c) < DegenerateFlipQuality) {
                        // flat before: if it does not stay flat, it must face the way its (not flat) neighbours did
                        if (TriangleQuality(ref na, ref nb, ref nc) < DegenerateFlipQuality)
                            continue;
                        n0 = Vector3d.Zero;
                        Index3i nbrs = mesh.GetTriNeighbourTris(tid);
                        for (int k = 0; k < 3; ++k) {
                            if (nbrs[k] == DMesh3.InvalidID) continue;
                            Vector3d p = Vector3d.Zero, q = Vector3d.Zero, r = Vector3d.Zero;
                            mesh.GetTriVertices(nbrs[k], ref p, ref q, ref r);
                            if (TriangleQuality(ref p, ref q, ref r) >= DegenerateFlipQuality)
                                n0 += (q - p).Cross(r - p);
                        }
                    }
                    if ((nb - na).Cross(nc - na).Dot(n0) > 0)
                        continue;
                    foreach (int v in new[] { t.a, t.b, t.c })
                        if (vModifiedV[v]) {
                            vModifiedV[v] = false;
                            OnVertexMoveRejected(v);
                        }
                    changed = true;
                }
            }
        }

        protected virtual void InitializeVertexBufferForPass()
        {
            if (vBufferV.size < mesh.MaxVertexID)
                vBufferV.resize(mesh.MaxVertexID + mesh.MaxVertexID / 5);
            if (vModifiedV.Length < mesh.MaxVertexID) {
                vModifiedV = new bool[2 * mesh.MaxVertexID];
            } else {
                Array.Clear(vModifiedV, 0, vModifiedV.Length);
            }
        }

        protected virtual void ApplyVertexBuffer(bool bParallel)
        {
            if (MaxDeviation > 0)
                ensure_deviation_reference();
            if (PreventNormalFlips || MinTriangleQuality > 0)
                revert_flipping_moves();
            if (MaxDeviation > 0) {
                // (reverts only: the two checks alternate until neither reverts, each on the mix the other left)
                while (revert_band_leaving_moves(bParallel) > 0 && (PreventNormalFlips || MinTriangleQuality > 0)) {
                    int before = count_moved();
                    revert_flipping_moves();
                    if (count_moved() == before) break;
                }
            }
            if (PreventSelfIntersections) {
                apply_moves_without_intersections(bParallel);
                return;
            }
            // [TODO] can probably use block-parallel here...
            if (bParallel) {
                gParallel.BlockStartEndSmall(0, mesh.MaxVertexID-1, (a,b) => {
                    for (int vid = a; vid <= b; vid++) {
                        if (vModifiedV[vid])
                            Mesh.SetVertex(vid, vBufferV[vid]);
                    }
                });
            } else {
                foreach (int vid in mesh.VertexIndices()) {
                    if (vModifiedV[vid])
                        Mesh.SetVertex(vid, vBufferV[vid]);
                }
            }
        }




        /// <summary>
        /// This computes smoothed positions w/ proper constraints/etc.
        /// Does not modify mesh.
        /// </summary>
        protected virtual Vector3d ComputeSmoothedVertexPos(int vID, Func<DMesh3, int, double, Vector3d> smoothFunc, out bool bModified)
        {
            bModified = false;
            VertexConstraint vConstraint = VertexConstraint.Unconstrained;
            get_vertex_constraint(vID, ref vConstraint);
            if (vConstraint.Fixed)
                return Mesh.GetVertex(vID);
            VertexControl vControl = (VertexControlF == null) ? VertexControl.AllowAll : VertexControlF(vID);
            if ( (vControl & VertexControl.NoSmooth) != 0 )
                return Mesh.GetVertex(vID);

            Vector3d vSmoothed;
            int nCurve = 0;
            Vector3d curveSum = Vector3d.Zero;
            if (MinTriangleQuality > 0 && vConstraint.Target != null && constraints != null) {
                // along the curve: towards the neighbours across the edges constrained to the same target
                foreach (int eid in mesh.VtxEdgesItr(vID)) {
                    if (constraints.GetEdgeConstraint(eid).Target != vConstraint.Target)
                        continue;
                    Index2i ev = mesh.GetEdgeV(eid);
                    curveSum += mesh.GetVertex(ev.a == vID ? ev.b : ev.a);
                    nCurve++;
                }
            }
            if (nCurve == 2)
                vSmoothed = Vector3d.Lerp(Mesh.GetVertex(vID), 0.5 * curveSum, SmoothSpeedT);
            else if (nCurve > 2 || (nCurve == 1 && MinTriangleQuality > 0))
                return Mesh.GetVertex(vID);         // a junction or the end of a curve
            else
                vSmoothed = smoothFunc(mesh, vID, SmoothSpeedT);
            Debug.Assert(vSmoothed.IsFinite);     // this will really catch a lot of bugs...

            // project onto either vtx constraint target, or surface target
            if (vConstraint.Target != null) {
                vSmoothed = vConstraint.Target.Project(vSmoothed, vID);
            } else if (EnableInlineProjection && target != null) {
                if ( (vControl & VertexControl.NoProject) == 0)
                    vSmoothed = target.Project(vSmoothed, vID);
            }

            // (MinTriangleQuality: flips and quality; PreventNormalFlips alone: flips only)
            if ((MinTriangleQuality > 0 || PreventNormalFlips) && move_degrades(vID, vSmoothed, flipsOnly: !(MinTriangleQuality > 0))) {
                OnVertexMoveRejected(vID);
                return Mesh.GetVertex(vID);
            }
            bModified = true;
            return vSmoothed;
        }





        // Project vertices onto projection target. 
        // We can do projection in parallel if we have .net 
        protected virtual void FullProjectionPass()
        {
            if (PreventNormalFlips || MinTriangleQuality > 0 || PreventSelfIntersections || MaxDeviation > 0) {
                // each move is checked against the positions before the pass: buffered, so the result does not
                // depend on the order (or thread timing) in which the vertices are projected
                InitializeVertexBufferForPass();
                Action<int> projectBuffered = (vID) => {
                    if (vertex_is_constrained(vID))
                        return;
                    if (VertexControlF != null && (VertexControlF(vID) & VertexControl.NoProject) != 0)
                        return;
                    Vector3d cur = mesh.GetVertex(vID);
                    Vector3d projected = target.Project(cur, vID);
                    if (PreventNormalFlips || MinTriangleQuality > 0)
                        projected = guarded_projection(vID, cur, projected);
                    if (projected == cur)
                        return;
                    vModifiedV[vID] = true;
                    vBufferV[vID] = projected;
                };
                if (EnableParallelProjection)
                    gParallel.ForEachSmall<int>(project_vertices(), projectBuffered);
                else
                    foreach (int vid in project_vertices())
                        projectBuffered(vid);
                ApplyVertexBuffer(EnableParallelProjection);
                return;
            }
            Action<int> project = (vID) => {
                if (vertex_is_constrained(vID))
                    return;
                if (VertexControlF != null && (VertexControlF(vID) & VertexControl.NoProject) != 0)
                    return;
                Vector3d curpos = mesh.GetVertex(vID);
                Vector3d projected = target.Project(curpos, vID);
                mesh.SetVertex(vID, projected);
            };

            if (EnableParallelProjection) {
                gParallel.ForEachSmall<int>(project_vertices(), project);
            } else {
                foreach (int vid in project_vertices())
                    project(vid);
            }
        }


        [Conditional("DEBUG")] 
        void RuntimeDebugCheck(int eid)
        {
            if (DebugEdges.Contains(eid))
                System.Diagnostics.Debugger.Break();
        }


        public bool ENABLE_DEBUG_CHECKS = false;
        protected virtual void DoDebugChecks()
        {
            if (ENABLE_DEBUG_CHECKS == false)
                return;

            DebugCheckVertexConstraints();

            // [RMS] keeping this for now, is useful in testing that we are preserving group boundaries
            //foreach ( int eid in mesh.EdgeIndices() ) {
            //    if (mesh.IsGroupBoundaryEdge(eid))
            //        if (constraints.GetEdgeConstraint(eid).CanFlip) {
            //            Util.gBreakToDebugger();
            //            throw new Exception("fuck");
            //        }
            //}
            //foreach ( int vid in mesh.VertexIndices() ) {
            //    if (mesh.IsGroupBoundaryVertex(vid))
            //        if (constraints.GetVertexConstraint(vid).Target == null)
            //            Util.gBreakToDebugger();
            //}
        }

        void DebugCheckVertexConstraints()
        {
            if (constraints == null)
                return;

            foreach ( KeyValuePair<int,VertexConstraint> vc in constraints.VertexConstraintsItr() ) {
                int vid = vc.Key;
                if (vc.Value.Target != null) {
                    Vector3d curpos = mesh.GetVertex(vid);
                    Vector3d projected = vc.Value.Target.Project(curpos, vid);
                    if (curpos.DistanceSquared(projected) > 0.0001f)
                        Util.gBreakToDebugger();
                }
            }
        }




        //
        // profiling functions, turn on ENABLE_PROFILING to see output in console
        // 
        int COUNT_SPLITS, COUNT_COLLAPSES, COUNT_FLIPS;
        Stopwatch AllOpsW, SmoothW, ProjectW, FlipW, SplitW, CollapseW;

        protected virtual void begin_pass() {
            if ( ENABLE_PROFILING ) {
                COUNT_SPLITS = COUNT_COLLAPSES = COUNT_FLIPS = 0;
                AllOpsW = new Stopwatch();
                SmoothW = new Stopwatch();
                ProjectW = new Stopwatch();
                FlipW = new Stopwatch();
                SplitW = new Stopwatch();
                CollapseW = new Stopwatch();
            }
        }

        protected virtual void end_pass() {
            if ( ENABLE_PROFILING ) {
                System.Console.WriteLine(string.Format(
                    "RemeshPass: T {0} V {1} splits {2} flips {3} collapses {4}", mesh.TriangleCount, mesh.VertexCount, COUNT_SPLITS, COUNT_FLIPS, COUNT_COLLAPSES
                    ));
                System.Console.WriteLine(string.Format(
                    "           Timing1:  ops {0} smooth {1} project {2}", Util.ToSecMilli(AllOpsW.Elapsed), Util.ToSecMilli(SmoothW.Elapsed), Util.ToSecMilli(ProjectW.Elapsed)
                    ));
                System.Console.WriteLine(string.Format(
                    "           Timing2:  collapse {0} flip {1} split {2}", Util.ToSecMilli(CollapseW.Elapsed), Util.ToSecMilli(FlipW.Elapsed), Util.ToSecMilli(SplitW.Elapsed)
                    ));
            }
        }

        protected virtual void begin_ops() {
            if ( ENABLE_PROFILING ) AllOpsW.Start();
        }
        protected virtual void end_ops() {
            if ( ENABLE_PROFILING ) AllOpsW.Stop();
        }
        protected virtual void begin_smooth() {
            if ( ENABLE_PROFILING ) SmoothW.Start();
        }
        protected virtual void end_smooth() {
            if ( ENABLE_PROFILING ) SmoothW.Stop();
        }
        protected virtual void begin_project() {
            if ( ENABLE_PROFILING ) ProjectW.Start();
        }
        protected virtual void end_project() {
            if ( ENABLE_PROFILING ) ProjectW.Stop();
        }

        protected virtual void begin_collapse() {
            if ( ENABLE_PROFILING ) CollapseW.Start();
        }
        protected virtual void end_collapse() {
            if ( ENABLE_PROFILING ) CollapseW.Stop();
        }
        protected virtual void begin_flip() {
            if ( ENABLE_PROFILING ) FlipW.Start();
        }
        protected virtual void end_flip() {
            if ( ENABLE_PROFILING ) FlipW.Stop();
        }
        protected virtual void begin_split() {
            if ( ENABLE_PROFILING ) SplitW.Start();
        }
        protected virtual void end_split() {
            if ( ENABLE_PROFILING ) SplitW.Stop();
        }

	}







}
