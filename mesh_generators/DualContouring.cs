// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace g3
{
    /// <summary>
    /// Dual Contouring (Ju et al. 2002) of an implicit function on a uniform grid.
    /// One vertex per cell, placed by minimizing a QEF built from the surface points and normals
    /// ("Hermite data") on the cell's sign-changing edges, which reproduces sharp edges and corners.
    /// On the same grid it makes about as many triangles as MarchingCubes (two per sign-changing grid edge); because
    /// it keeps sharp edges and corners, a coarser grid reaches the same accuracy there, so fewer triangles are needed
    /// for a given accuracy on sharp features.
    ///
    /// Hermite data comes from HermiteF if it is set (eg project the edge crossing onto an input mesh).
    /// Otherwise, if Implicit is set and ExactHermite is true (the default), each sign-changing edge is bisected on
    /// Implicit to the true crossing and the normal is the central-difference gradient of Implicit at that point,
    /// so the normals of the two faces of a crease do not blend (the QEF then finds the crease, QEFEigenTolerance
    /// can be low). With ExactHermite = false, or where Implicit disagrees with the sign of a grid value at an end of
    /// the edge (float rounding, imposed signs), the crossing is the linear interpolation of the grid values and the
    /// normal the gradient at it (with ExactHermite = false exactly as before 2026-11, see the notes). Without HermiteF the normals always come from Implicit, so it is
    /// needed in sparse mode too (the exact crossing then also uses it; the grid values only decide which edges cross).
    ///
    /// Each cell gets one vertex per surface patch (the patches marching cubes would create in it), as in
    /// manifold dual contouring (Schaefer et al. 2007), so thin walls and gaps do not create non-manifold edges.
    ///
    /// Sparse mode: if CandidateCells is set, only those cells (and the cells around their sign-changing
    /// edges) are contoured, and grid node values come from NodeValueF instead of sampling Implicit on the
    /// whole grid. Cell (i,j,k) spans Bounds.Min + CellSize * [i,i+1] x [j,j+1] x [k,k+1].
    ///
    /// Local refinement (sparse mode, see SetRefinement): a set of cells is replaced by cells RefineFactor
    /// times smaller. Where refined cells meet unrefined ones, the fine grid nodes on the shared faces and
    /// edges get signs topologically equivalent to the coarse face (see edge_decision / face_decision): the
    /// real field signs if they are, otherwise imposed ones. Each fine sign change on such a face then
    /// belongs to one surface patch of the coarse cell, and the polygons of fine edges on the faces of
    /// coarse cells (triangles for edges inside a coarse face) connect to that patch's vertex, as in octree
    /// dual contouring. The result stays closed and manifold.
    ///
    /// Notes:
    ///   - inside is where the field is greater than IsoValue (eg winding number); set InsideIsLess for SDFs
    ///   - Supported input range (ExactHermite, the default; dense mode, ie Implicit sampled on the whole grid): neither the
    ///     size of the values of Implicit nor the size of the geometry is part of the result. The normals of Implicit, the
    ///     crossing tests and the normals of the quad diagonal choice are relative, so a level set whose gradient is far
    ///     below 2.2e-16 is contoured, and 2^k scales give the same bits: tested for the values times 2^-100 .. 2^100
    ///     (IsoValue 0), the geometry times 2^-60 .. 2^200 with values of order 1, and both together times 2^-100 .. 2^200
    ///     (a smooth field: to 2^400). A factor that is not a power of two gives the same contour up to rounding. Limits:
    ///     the grid stores the node values as float; a dense grid with a value that is not a normal float (nonzero below 2^-126 or
    ///     above about 2^127, eg +inf outside the domain or a Gaussian's tail) is stored times a power of two taken from the values at the
    ///     sign-changing edges, so the bits are the same for the values times any power of two, down to an iso value of 1e-100 and
    ///     below. A grid of normal floats is not touched, and a field whose values at the surface are normal floats gives the output it
    ///     gave before (pinned for a Gaussian tail); the output can differ from before only where values at the surface were
    ///     subnormal or clamped. Cost: one more double per node in the slabs that hold such a value. The values of one surface that
    ///     differ by more than 2^126 from each other still lose the smaller ones, far-away values that are not floats keep their sign;
    ///     the degenerate-triangle rules of creased shapes (quad splitting, the cluster test of the simplification) compare on
    ///     vectors scaled by a power of two where the fourth power of an edge would overflow or underflow (tested for a box at
    ///     2^-300 and 2^300). Sparse mode (CandidateCells, NodeValueF) and local refinement (SetRefinement) hold the same: a node
    ///     value is kept as a double with the 24 bit mantissa of a float (what a float holds is unchanged: the output of an ordinary
    ///     field keeps its bits, apart from the imposed values below) at its own exponent, so a value below 2^-126 or above 2^127 is neither lost nor clamped (infinite
    ///     values are clamped to a float as before, NaN stays NaN), and the value of an imposed sign is 1e-3 of the largest distance from
    ///     the iso value in its edge or face, not an absolute 1e-3 (tested for the values times 2^-300 .. 2^300, issue #1376). Before, an
    ///     imposed value was the float of iso -+ 1e-3: the output differs where a crossing goes through an imposed node (the interpolated point
    ///     moves; the signs, and so the topology, do not), for ordinary fields as well. With ExactHermite = false every test is absolute as before 2026-11 (a node difference,
    ///     a gradient or a quad edge below 2.2e-16 gives the middle of the edge, no normal, or the first diagonal): that
    ///     mode keeps its output bit for bit and is for fields and geometry of ordinary size.
    ///   - an ambiguous face between two single-patch cells (where the dual quads would share a non-manifold
    ///     edge) and a face between cells of different size get face vertices, so that their polygons become
    ///     fans that stay inside one cell each (Ju and Udeshi 2006, see FaceVertices): no quad is left out
    ///   - a polygon that could still not be added (no face vertex could be placed: a non-manifold edge) is left
    ///     out and counted in NonManifoldTriangles, the result then has a small hole there; this was not seen
    ///     in the measured runs (NonManifoldTriangles 0), see NonManifoldCells for refining around it
    ///   - ResolveSelfIntersections (default on) checks the result exactly and moves the vertices of intersecting
    ///     triangle pairs until none is left (SelfIntersectionFree says whether it succeeded)
    /// </summary>
    public class DualContouring
    {
        public ImplicitFunction3d Implicit;
        public double IsoValue = 0;
        public bool InsideIsLess = false;

        /// <summary> region to contour, should be large enough that the surface does not touch its border </summary>
        public AxisAlignedBox3d Bounds;
        public double CellSize = 0.1;

        /// <summary>
        /// Optional Hermite data for a sign-changing grid edge from edgeA to edgeB (edgeA is inside), with
        /// the interpolated crossing point. Return true and the surface point and normal to use, or false
        /// to fall back to the interpolated point and field gradient.
        /// Must be thread-safe if ParallelCompute is true.
        /// </summary>
        public delegate bool HermiteFunc(Vector3d edgeA, Vector3d edgeB, Vector3d crossing, out Vector3d point, out Vector3d normal);
        public HermiteFunc HermiteF = null;

        /// <summary>
        /// With HermiteF null and Implicit set: take the edge crossing by bisection of Implicit (a fixed number of
        /// halvings, so the result is scale invariant) and the normal from the central-difference gradient of Implicit
        /// there, instead of the interpolated crossing and the gradient at it. Same triangle count, sharper creases on
        /// sharp shapes, slightly less accurate on smooth ones; about 66 instead of 6 evaluations of Implicit per
        /// sign-changing edge (0 to 100% more time on cheap fields, more on expensive ones; see
        /// benchmarks/DualContouringHermite). false gives the former behaviour (interpolation).
        /// When HermiteF is set, no bisection is made (also where it returns false: the fallback stays the interpolation);
        /// ExactHermite then still selects the relative tests of the class comment ("Supported input range") for the
        /// interpolated crossing and the fallback normal. A normal returned by HermiteF is normalized with the absolute
        /// threshold 2.2e-16 in both modes.
        /// </summary>
        public bool ExactHermite = true;

        /// <summary>
        /// QEF eigenvalues below this fraction of the largest are ignored (feature sensitivity). The default 0.02
        /// (0.1 before 2026-11) suits ExactHermite; with interpolated Hermite data, whose normals blend at a crease,
        /// 0.1 was the better value, so set it when ExactHermite is false and the old output is wanted.
        /// </summary>
        public double QEFEigenTolerance = 0.02;
        internal const double LegacyQEFEigenTolerance = 0.1;
        /// <summary> vertices stay this far (relative to the cell size) inside their cell; the vertex of a block of cells merged by Simplify stays this far (relative to the size of ONE cell) inside the block, so that a feature on the block's boundary (a box face on a grid plane) keeps its place within 1 % of a cell </summary>
        public double QEFCellMargin = 0.01;

        /// <summary> sparse mode: cells to contour, in grid cell coordinates (see class comment) </summary>
        public IEnumerable<Vector3i> CandidateCells = null;
        /// <summary> sparse mode: field value at grid node (i,j,k). Called once per node. Must be thread-safe if ParallelCompute. </summary>
        public Func<Vector3i, double> NodeValueF = null;

        /// <summary>
        /// Sparse mode, optional: called for grid edges whose ends are both inside; return true if the surface
        /// leaves and re-enters along the edge (a gap narrower than a cell, invisible to the node signs).
        /// The cells there merge both sides of the gap, which can make the surfaces intersect.
        /// Counted in HiddenGapEdges; refining the grid until there are none avoids this.
        /// Called at most once per grid edge (results are kept across FindCrossings calls).
        /// </summary>
        public Func<Vector3d, Vector3d, bool> HiddenGapF = null;
        /// <summary>
        /// Sparse mode, optional: the same for grid edges whose ends are both outside: true if the edge
        /// crosses material thinner than a cell (a thin wall, lost or broken up by the contour). Counted in
        /// HiddenWallEdges.
        /// </summary>
        public Func<Vector3d, Vector3d, bool> HiddenWallF = null;

        public bool ParallelCompute = true;
        public Func<bool> CancelF = () => { return false; };

        // outputs
        public DMesh3 Mesh;
        /// <summary> polygons that could not be added because they would create a non-manifold edge (0 where the face vertices could be placed; the result has a small hole at each) </summary>
        public int NonManifoldTriangles;
        public int HiddenGapEdges;
        public int HiddenWallEdges;
        /// <summary> the hidden gap / wall edges of the last FindCrossings (end points as passed to HiddenGapF / HiddenWallF) </summary>
        public List<HiddenEdge> HiddenEdges = new List<HiddenEdge>();
        public Vector3i CornerDimensions;
        /// <summary> time per phase of Generate (ms): sample, crossings, gaps, hermite, vertices, intersections, mesh </summary>
        public Dictionary<string, long> PhaseMilliseconds = new Dictionary<string, long>();

        /// <summary> local refinement diagnostics: interface edges / faces whose fine node signs were imposed </summary>
        public int ImposedEdges, ImposedFaces;
        /// <summary>
        /// local refinement: the unrefined cells at imposed edges / faces (grid cell coordinates). The coarse
        /// grid misses something of the field there (eg a gap or wall continues), refining them as well avoids
        /// the imposed signs.
        /// </summary>
        public List<Vector3i> ImposedCells = new List<Vector3i>();
        /// <summary>
        /// unrefined cells (grid cell coordinates) around polygons left out because they would create a
        /// non-manifold edge (see NonManifoldTriangles; empty while the face vertices of ambiguous faces can be placed).
        /// At an ambiguous face, both cells have one patch through
        /// both of its surface segments. Refining there (SetRefinement) resolves it where the field separates the
        /// segments at the finer sampling (as in Zint, Grosso, Guertler, "Resolving non-manifoldness on meshes
        /// from dual marching cubes", 2022, who refine on the trilinear interpolant).
        /// </summary>
        public List<Vector3i> NonManifoldCells = new List<Vector3i>();
        /// <summary> local refinement: fine crossings that could not be assigned to a patch of a coarse cell (should be 0) </summary>
        public int TransitionErrors;

        public struct HiddenEdge
        {
            public Vector3d A, B;
            public bool Wall;
        }


        /// <summary> largest dense grid (nodes); larger ones throw an ArgumentException </summary>
        public static long MaxGridNodes = 1L << 30;


        /// <summary>
        /// Sparse mode: replace the given cells (grid cell coordinates) by factor^3 cells each (factor a power of
        /// two). fineCandidateCells are cells of the fine grid (cell (i,j,k) spans Bounds.Min + CellSize / factor
        /// * [i,i+1] x ...) inside the refined cells where the surface may pass, fineNodeValueF the field at
        /// fine grid nodes (it is not called at nodes of the coarse grid, those come from NodeValueF). Call
        /// FindCrossings or Generate afterwards. Replaces an earlier refinement.
        /// </summary>
        public void SetRefinement(int factor, IEnumerable<Vector3i> refinedCells, IEnumerable<Vector3i> fineCandidateCells, Func<Vector3i, double> fineNodeValueF)
        {
            if (CandidateCells == null)
                throw new Exception("DualContouring: refinement requires sparse mode");
            if (factor < 2 || (factor & (factor - 1)) != 0)
                throw new ArgumentException("DualContouring: refine factor must be a power of two");
            F = factor;
            refined = new HashSet<long>(EdgeKeyComparer.Instance);
            foreach (Vector3i c in refinedCells)
                refined.Add(node_key(c));
            fineCandidates = new List<Vector3i>(fineCandidateCells);
            FineNodeValueF = fineNodeValueF;
            crossings = null;
        }
        Func<Vector3i, double> FineNodeValueF;
        List<Vector3i> fineCandidates;


        /// <summary>
        /// Finds the sign-changing grid edges (and in sparse mode the hidden gap / wall edges), the first part
        /// of Generate. Can be called again after SetRefinement.
        /// </summary>
        // Sparse mode (with or without refinement): the nodes the cells can reach must be finite, as those of a dense grid (see below).
        // Node indices are in units of h = CellSize / F: a coarse candidate cell c has the nodes F c .. F (c + 1), a fine one c .. c + 1,
        // and the cells around a crossing add one cell (at most F nodes) on each side. The position is monotonic in the index, so the
        // extremes of each axis decide.
        void check_sparse_nodes_finite()
        {
            double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
            void Extend(Vector3i c, double scale, double pad)
            {
                for (int a = 0; a < 3; ++a) {
                    lo[a] = Math.Min(lo[a], scale * c[a] - pad);
                    hi[a] = Math.Max(hi[a], scale * (c[a] + 1) + pad);
                }
            }
            if (CandidateCells != null)
                foreach (Vector3i c in CandidateCells) Extend(c, F, F);
            if (F > 1 && fineCandidates != null)
                foreach (Vector3i c in fineCandidates) Extend(c, 1, F);
            for (int a = 0; a < 3; ++a) {
                if (lo[a] > hi[a]) continue;      // no cells
                double first = origin[a] + h * lo[a], last = origin[a] + h * hi[a];
                if (double.IsNaN(first) || double.IsInfinity(first) || double.IsNaN(last) || double.IsInfinity(last))
                    throw new ArgumentException("DualContouring: the cells reach a node that is not a finite number (Bounds, CellSize and the cell indices near the largest double)");
            }
        }

        static bool IsFiniteNode(double origin, double h, double n) { double last = origin + h * (n - 1); return !(double.IsNaN(last) || double.IsInfinity(last)); }

        public void FindCrossings()
        {
            CertificateRun = null;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            origin = Bounds.Min;
            h = CellSize / F;
            sparse = (CandidateCells != null);
            if (sparse) {
                if (NodeValueF == null)
                    throw new Exception("DualContouring: sparse mode requires NodeValueF");
                sparseValues = new ConcurrentDictionary<long, double>(EdgeKeyComparer.Instance);
                edgeDecisions = new ConcurrentDictionary<EdgeKey, EdgeDecision>();
                faceDecisions = new ConcurrentDictionary<EdgeKey, FaceDecision>();
                ImposedEdges = ImposedFaces = 0;
                imposedCells = new ConcurrentDictionary<long, Vector3i>(EdgeKeyComparer.Instance);
                check_sparse_nodes_finite();
            } else {
                Vector3d size = Bounds.Diagonal;
                double ni = Math.Ceiling(size.x / CellSize) + 1, nj = Math.Ceiling(size.y / CellSize) + 1, nk = Math.Ceiling(size.z / CellSize) + 1;
                if (!(ni * nj * nk <= MaxGridNodes) || ni < 1 || nj < 1 || nk < 1)
                    throw new ArgumentException("DualContouring: grid of " + ni + " x " + nj + " x " + nk + " nodes is too large (or invalid)");
                // the last node of each axis (origin + h (N - 1), up to one cell beyond Bounds.Max) must be finite: a grid whose corner
                // overflows has no exact predicates (ExactPredicates.Orient2d of the face vertices throws on a non-finite corner)
                if (!IsFiniteNode(origin.x, h, ni) || !IsFiniteNode(origin.y, h, nj) || !IsFiniteNode(origin.z, h, nk))
                    throw new ArgumentException("DualContouring: the grid has a node that is not a finite number (Bounds and CellSize near the largest double)");
                NI = (int)ni; NJ = (int)nj; NK = (int)nk;
                CornerDimensions = new Vector3i(NI, NJ, NK);
                sample_grid();
            }
            add_phase("sample", timer.ElapsedMilliseconds); timer.Restart();
            if (CancelF()) return;

            gapMilliseconds = 0;
            crossings = find_crossings();
            if (sparse) {
                var ic = new List<KeyValuePair<long, Vector3i>>(imposedCells);
                ic.Sort((x, y) => x.Key.CompareTo(y.Key));
                ImposedCells = new List<Vector3i>();
                foreach (var kv in ic) ImposedCells.Add(kv.Value);
            }
            add_phase("crossings", timer.ElapsedMilliseconds - gapMilliseconds);
            add_phase("gaps", gapMilliseconds);
        }

        void add_phase(string name, long ms)
        {
            long cur;
            PhaseMilliseconds[name] = PhaseMilliseconds.TryGetValue(name, out cur) ? cur + ms : ms;
        }


        /// <summary>
        /// Adaptive simplification (default on, opt-out): where one vertex still fits the Hermite data of a block of 2^L
        /// cells within SimplifyTolerance finest cells, the block's vertices merge, so flat and smooth regions get large
        /// triangles (see AdaptiveDualContouring and docs/design/DC_ADAPTIVE_SIMPLIFICATION.md; the result stays closed,
        /// manifold and, with ResolveSelfIntersections, free of self-intersections). Applies only to the dense mode with
        /// Implicit, ExactHermite and ResolveSelfIntersections, no HermiteF, no sparse mode, refinement, hidden gap / wall
        /// functions or recording; otherwise, and with Simplify false, Generate gives the uniform contour as before. The
        /// internal inspection members (ContourCells and the like) describe the uniform contour only if it is not simplified.
        /// </summary>
        public bool Simplify = true;
        /// <summary> Simplify: largest distance of a merged vertex to the Hermite planes of its cells, in finest cells (relative, so scale invariant) </summary>
        public double SimplifyTolerance = 0.25;
        /// <summary> Simplify: the largest merged block is 2^SimplifyMaxLevel cells wide </summary>
        public int SimplifyMaxLevel = 6;

        bool simplify_applies()
        {
            return Simplify && SimplifyTolerance > 0 && SimplifyMaxLevel >= 1 && Implicit != null && HermiteF == null && ExactHermite
                && ResolveSelfIntersections && CandidateCells == null && NodeValueF == null && F == 1 && refined == null && crossings == null
                && HiddenGapF == null && HiddenWallF == null && !RecordCertificateData && !CollectDiagnostics && GenerateFinished == null
                && !RecordVertexCrossings && !SkipResolveForTests;
        }

        public void Generate()
        {
            if (simplify_applies()) generate_simplified();
            else generate_uniform();
        }

        void generate_simplified()
        {
            var ad = new AdaptiveDualContouring() {
                Implicit = Implicit, IsoValue = IsoValue, InsideIsLess = InsideIsLess, Bounds = Bounds, CellSize = CellSize,
                Tolerance = SimplifyTolerance, MaxLevel = SimplifyMaxLevel, QEFEigenTolerance = QEFEigenTolerance, QEFCellMargin = QEFCellMargin,
                ParallelCompute = ParallelCompute, CancelF = CancelF
            };
            ad.Generate();
            Mesh = ad.Mesh;
            NonManifoldTriangles = ad.NonManifoldTriangles;
            SelfIntersectionFree = ad.SelfIntersectionFree;
            PhaseMilliseconds = new Dictionary<string, long>(ad.BasePhaseMilliseconds);
            if (ad.PhaseMilliseconds.ContainsKey("simplify")) PhaseMilliseconds["simplify"] = ad.PhaseMilliseconds["simplify"];
            DualContouring b = ad.BaseContour;
            if (b != null) {
                CornerDimensions = b.CornerDimensions;
                FaceVertices = b.FaceVertices; ClampedFaceVertices = b.ClampedFaceVertices; EdgeVertices = b.EdgeVertices;
                ForcedDiagonals = b.ForcedDiagonals; DegenerateSplitsAvoided = b.DegenerateSplitsAvoided;
                SelfIntersectionsFound = b.SelfIntersectionsFound; SelfIntersectionsLeft = b.SelfIntersectionsLeft;
                CoveredTriangles = b.CoveredTriangles; CheckedTriangles = b.CheckedTriangles; TransitionErrors = b.TransitionErrors;
                NonManifoldCells = b.NonManifoldCells; ResolveMilliseconds = b.ResolveMilliseconds;
            }
        }

        void generate_uniform()
        {
            SelfIntersectionFree = false;
            Diagnostics = CollectDiagnostics ? new DiagnosticCounts() : null;
            ResolveMilliseconds = 0;
            CoveredTriangles = CheckedTriangles = ForcedDiagonals = EdgeVertices = 0;
            DegenerateSplitsAvoided = 0;
            coveredTriangles = new HashSet<int>();
            edgeVertexIds = new HashSet<int>();
            faceVertexIds = new HashSet<int>();
            FaceVertices = ClampedFaceVertices = 0;
            certificate = RecordCertificateData ? new CertificateRecord() : null;
            CertificateRun = null;
            if (crossings == null)
                FindCrossings();
            if (CancelF() || crossings == null) return;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Action<string> phase = (name) => { add_phase(name, timer.ElapsedMilliseconds); timer.Restart(); };

            // Hermite data per crossing
            int NC = crossings.Count;
            Vector3d[] hpoints = new Vector3d[NC];
            Vector3d[] hnormals = new Vector3d[NC];
            Action<int> compute_hermite = (ci) => {
                GridEdge e = crossings[ci];
                Vector3i nb = e.End(F);
                Vector3d pa = node_pos(e.Start), pb = node_pos(nb);
                double fa = node_value(e.Start), fb = node_value(nb);
                double t = values_differ(fa, fb) ? MathUtil.Clamp((IsoValue - fa) / (fb - fa), 0, 1) : 0.5;
                Vector3d p = Vector3d.Lerp(pa, pb, t);
                Vector3d hp, hn;
                bool aInside = is_inside(fa);
                if (HermiteF != null && HermiteF(aInside ? pa : pb, aInside ? pb : pa, p, out hp, out hn)) {
                    hpoints[ci] = hp; hnormals[ci] = hn.Normalized;
                } else if (ExactHermite && HermiteF == null && Implicit != null && bracketed(pa, pb, aInside)) {
                    // bisection in the parameter t of the edge (scale free: only powers of two and sign tests)
                    double lo = 0, hi = 1;
                    for (int it = 0; it < ExactBisectionSteps; ++it) {
                        double mid = 0.5 * (lo + hi);
                        Vector3d pm = Vector3d.Lerp(pa, pb, mid);
                        if (is_inside(Implicit.Value(ref pm)) == aInside) lo = mid; else hi = mid;
                    }
                    Vector3d pe = Vector3d.Lerp(pa, pb, 0.5 * (lo + hi));
                    hpoints[ci] = pe; hnormals[ci] = unit_normal(exact_gradient(pe));
                } else {
                    // (ExactHermite = false keeps its output from before 2026-11, the absolute threshold of Normalized included)
                    hpoints[ci] = p; hnormals[ci] = ExactHermite ? unit_normal(gradient(p)) : gradient(p).Normalized;
                }
            };
            if (ParallelCompute)
                gParallel.ForEach(Interval1i.Range(NC), compute_hermite);
            else
                for (int ci = 0; ci < NC; ++ci) compute_hermite(ci);
            phase("hermite");
            if (CancelF()) return;

            // gather crossings per cell, by local cube edge (each crossing edge touches 4 cells). Fine
            // crossings inside a face of a coarse cell are kept in a separate list of that cell.
            Dictionary<long, CellCrossings> cellCrossings = new Dictionary<long, CellCrossings>(EdgeKeyComparer.Instance);
            TransitionErrors = 0;
            for (int ci = 0; ci < NC; ++ci) {
                GridEdge e = crossings[ci];
                for (int q = 0; q < 4; ++q) {
                    Cell cell;
                    if (quadrant_cell(e, q, out cell) == false) continue;
                    long key = cell_key(cell);
                    CellCrossings cc;
                    if (cellCrossings.TryGetValue(key, out cc) == false) {
                        cc = new CellCrossings() { Cell = cell, Edges = new int[] { -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1 } };
                        cellCrossings[key] = cc;
                    }
                    int le = cell_edge_slot(cell, e, q);
                    if (le >= 0) {
                        if (cc.Edges[le] >= 0 && cc.Edges[le] != ci)
                            TransitionErrors++;
                        else
                            cc.Edges[le] = ci;
                    } else {
                        if (cc.FaceCrossings == null)
                            cc.FaceCrossings = new List<int>();
                        if (cc.FaceCrossings.Count == 0 || cc.FaceCrossings[cc.FaceCrossings.Count - 1] != ci)
                            cc.FaceCrossings.Add(ci);
                    }
                }
            }

            // vertices: one per surface patch in each cell (manifold dual contouring). The patches are the
            // ones marching cubes would create in the cell; each gets its own QEF vertex, so thin walls
            // and gaps inside a cell do not collapse into one vertex and create non-manifold edges.
            long[] cellList = new long[cellCrossings.Count];
            cellCrossings.Keys.CopyTo(cellList, 0);
            Array.Sort(cellList);       // deterministic vertex order
            lastCellKeys = cellList;
            lastCells = new Dictionary<long, Cell>(cellList.Length, EdgeKeyComparer.Instance);
            foreach (var kv in cellCrossings) lastCells[kv.Key] = kv.Value.Cell;
            int[][] cellEdgeGroup = new int[cellList.Length][];
            int[][] cellFaceGroup = new int[cellList.Length][];
            Vector3d[][] cellGroupPos = new Vector3d[cellList.Length][];
            Vector3d[][] cellGroupMass = new Vector3d[cellList.Length][];
            Vector3d[][] cellGroupPlane = new Vector3d[cellList.Length][];
            Vector3d[][] cellGroupCentroid = new Vector3d[cellList.Length][];
            int[][][] cellGroupCrossings = RecordVertexCrossings ? new int[cellList.Length][][] : null;
            bool[][] cellGroupFeature = new bool[cellList.Length][];
            int transitionErrors = 0;
            Action<int, SymmetricEigenSolver> place_vertices = (idx, qefSolver) => {
                CellCrossings cc = cellCrossings[cellList[idx]];
                int[] groups, parent;
                List<int> keys;
                int nGroups = cell_patches(cc.Cell, cc.Edges, out groups, out parent, out keys);
                int[] faceGroups = null;
                if (cc.FaceCrossings != null) {
                    faceGroups = new int[cc.FaceCrossings.Count];
                    for (int i = 0; i < faceGroups.Length; ++i) {
                        int key = face_crossing_key(cc.Cell, crossings[cc.FaceCrossings[i]], parent);
                        int g = keys.IndexOf(key);
                        if (g < 0) {
                            // should not happen (the fine signs on the face are equivalent to the coarse ones);
                            // keep the mesh closed with a vertex of its own
                            System.Threading.Interlocked.Increment(ref transitionErrors);
                            g = nGroups++;
                            keys.Add(key);
                        }
                        faceGroups[i] = g;
                    }
                }
                Vector3d cmin = node_pos(cc.Cell.Min);
                double csize = h * cell_size(cc.Cell);
                Vector3d[] pos = new Vector3d[nGroups], mass = new Vector3d[nGroups], plane = new Vector3d[nGroups], centroid = new Vector3d[nGroups];
                bool[] feature = new bool[nGroups];
                List<int> edges = new List<int>(12);
                for (int g = 0; g < nGroups; ++g) {
                    edges.Clear();
                    for (int le = 0; le < 12; ++le)
                        if (cc.Edges[le] >= 0 && groups[le] == g)
                            edges.Add(cc.Edges[le]);
                    if (faceGroups != null)
                        for (int i = 0; i < faceGroups.Length; ++i)
                            if (faceGroups[i] == g)
                                edges.Add(cc.FaceCrossings[i]);
                    pos[g] = solve_qef(qefSolver, cmin, csize, edges, hpoints, hnormals, out mass[g], out plane[g], out feature[g]);
                    foreach (int ci in edges)
                        centroid[g] += hpoints[ci];
                    centroid[g] /= Math.Max(edges.Count, 1);
                }
                if (cellGroupCrossings != null) {
                    var lists = new int[nGroups][];
                    for (int g = 0; g < nGroups; ++g) {
                        var l = new List<int>();
                        for (int le = 0; le < 12; ++le)
                            if (cc.Edges[le] >= 0 && groups[le] == g) l.Add(cc.Edges[le]);
                        if (faceGroups != null)
                            for (int i = 0; i < faceGroups.Length; ++i)
                                if (faceGroups[i] == g) l.Add(cc.FaceCrossings[i]);
                        lists[g] = l.ToArray();
                    }
                    cellGroupCrossings[idx] = lists;
                }
                cellEdgeGroup[idx] = groups;
                cellFaceGroup[idx] = faceGroups;
                cellGroupPos[idx] = pos;
                cellGroupMass[idx] = mass;
                cellGroupPlane[idx] = plane;
                cellGroupCentroid[idx] = centroid;
                cellGroupFeature[idx] = feature;
            };
            if (ParallelCompute)
                gParallel.ForRange(cellList.Length, () => new SymmetricEigenSolver(3, 64), place_vertices);
            else {
                var qefSolver = new SymmetricEigenSolver(3, 64);   // (one solver for all cells: Solve resets its state)
                for (int idx = 0; idx < cellList.Length; ++idx) place_vertices(idx, qefSolver);
            }
            TransitionErrors += transitionErrors;
            phase("vertices");
            if (CancelF()) return;

            Mesh = new DMesh3();
            var vertexMass = new List<Vector3d>();
            var vertexPlane = new List<Vector3d>();
            var vertexCell = new List<Cell>();
            var vertexLast = new List<Vector3d>();
            var vertexPatches = new List<int>();
            VertexCrossings = RecordVertexCrossings ? new List<int[]>() : null;
            Dictionary<long, int[]> cellEdgeVertex = new Dictionary<long, int[]>(cellList.Length, EdgeKeyComparer.Instance);
            Dictionary<long, Dictionary<int, int>> cellFaceVertex = new Dictionary<long, Dictionary<int, int>>(EdgeKeyComparer.Instance);
            for (int idx = 0; idx < cellList.Length; ++idx) {
                int[] groupVertex = new int[cellGroupPos[idx].Length];
                for (int g = 0; g < groupVertex.Length; ++g) {
                    groupVertex[g] = Mesh.AppendVertex(cellGroupPos[idx][g]);
                    vertexMass.Add(cellGroupMass[idx][g]);
                    if (VertexCrossings != null) VertexCrossings.Add(cellGroupCrossings[idx][g]);
                    vertexPlane.Add(cellGroupPlane[idx][g]);
                    vertexCell.Add(cellCrossings[cellList[idx]].Cell);
                    vertexPatches.Add(groupVertex.Length);
                    // last resort for resolving self-intersections: the cell center if it is a fine cell with
                    // one patch (the polygons are then squares between cell centers), else halfway between the
                    // patch's crossing centroid and the cell center; in a coarse cell (its center can be far
                    // from the surface) the crossing centroid
                    Cell vc = cellCrossings[cellList[idx]].Cell;
                    Vector3d vcenter = node_pos(vc.Min) + 0.5 * h * cell_size(vc) * Vector3d.One;
                    vertexLast.Add(vc.Coarse ? cellGroupCentroid[idx][g]
                        : groupVertex.Length == 1 ? vcenter : Vector3d.Lerp(cellGroupCentroid[idx][g], vcenter, 0.5));
                }
                int[] edgeVertex = new int[12];
                for (int le = 0; le < 12; ++le)
                    edgeVertex[le] = (cellEdgeGroup[idx][le] >= 0) ? groupVertex[cellEdgeGroup[idx][le]] : -1;
                cellEdgeVertex[cellList[idx]] = edgeVertex;
                if (cellFaceGroup[idx] != null) {
                    List<int> fc = cellCrossings[cellList[idx]].FaceCrossings;
                    var map = new Dictionary<int, int>();
                    for (int i = 0; i < fc.Count; ++i)
                        map[fc[i]] = groupVertex[cellFaceGroup[idx][i]];
                    cellFaceVertex[cellList[idx]] = map;
                }
            }

            // one polygon per crossing edge, connecting the vertices of its patches in the cells around it:
            // a quad, or a triangle for a fine edge inside a face of a coarse cell
            NonManifoldTriangles = 0;
            var nonManifoldCells = new Dictionary<long, Vector3i>(EdgeKeyComparer.Instance);
            Cell[] polyCells = new Cell[4];
            int[] poly = new int[4];
            HashSet<int> transitionVertices = new HashSet<int>();
            genMass = vertexMass; genPlane = vertexPlane; genCell = vertexCell; genLast = vertexLast; genPatches = vertexPatches;
            faceVertices = new Dictionary<EdgeKey, int>();
            crossingIndex = new Dictionary<EdgeKey, int>(NC);
            for (int c = 0; c < NC; ++c) crossingIndex[edge_key(crossings[c])] = c;
            genPoints = hpoints; genNormals = hnormals;
            for (int ci = 0; ci < NC; ++ci) {
                GridEdge e = crossings[ci];
                bool valid = true, anyFine = false, anyCoarse = false;
                for (int q = 0; q < 4 && valid; ++q) {
                    Cell cell;
                    if (quadrant_cell(e, q, out cell) == false) { valid = false; break; }
                    polyCells[q] = cell;
                    long key = cell_key(cell);
                    int le = cell_edge_slot(cell, e, q);
                    poly[q] = (le >= 0) ? cellEdgeVertex[key][le] : cellFaceVertex[key][ci];
                    if (poly[q] < 0) valid = false;
                    if (cell.Coarse) anyCoarse = true; else anyFine = true;
                }
                if (valid == false) {
                    if (certificate != null) certificate.Refuse(polyCells, this);
                    continue;
                }
                if (Diagnostics != null)
                    diagnose_polygon(e, poly, polyCells, anyFine && anyCoarse, vertexPatches);
                // faces around e that need a face vertex (between cells of different size or with several patches,
                // or ambiguous): the polygon becomes a fan around an edge vertex on e (Ju & Udeshi 2006)
                bool fanCovered = false;
                List<int> cycle = polygon_cycle(e, poly, polyCells, out fanCovered);
                if (cycle != null) {
                    if (anyFine && anyCoarse)
                        for (int q = 0; q < 4; ++q) transitionVertices.Add(poly[q]);
                    if (emit_fan(e, ci, cycle, fanCovered, hpoints, polyCells[0]) == false)
                        add_non_manifold_cells(nonManifoldCells, polyCells);
                    else if (certificate != null)
                        certificate.Fan(e, ci, cycle, polyCells, lastFanOnEdge, lastCycleFaces, this);
                    continue;
                }
                // a polygon without face vertices: a dual polygon of four cells of one size (Theorem 2). Where a face vertex
                // it needed failed, a dual side crosses that face next to the fans of its other segment (fact (i)); at a
                // transition that is the only way here (a face between cells of two sizes always asks for one), and the
                // proof needs a fan there (fact (ii))
                if (certificate != null && lastCycleFailed)
                    certificate.Refuse(polyCells, this);
                // Wang's envelope criterion on a quad of four single-patch cells of one size, before the
                // orientation swap (it needs the counter-clockwise order): which triangulation stays inside the
                // envelope of e, so that no other covered triangle can intersect it
                int envelope = (anyFine && anyCoarse) ? EnvelopeNone : envelope_case(e, poly, polyCells, vertexPatches);
                if (envelope >= 0 && envelope < 4)
                    forcedVertex = poly[envelope];
                // cells are ordered counter-clockwise around the +axis direction. The polygon normal must point
                // from inside to outside, ie along +axis if the edge start corner is inside.
                if (is_inside(node_value(e.Start)) == false) {
                    int tmp = poly[1]; poly[1] = poly[3]; poly[3] = tmp;
                }
                if (anyFine && anyCoarse) {
                    for (int q = 0; q < 4; ++q)
                        transitionVertices.Add(poly[q]);
                    // two cells around the edge can be the same coarse cell: a triangle
                    int n = 0;
                    int[] tri = new int[4];
                    for (int q = 0; q < 4; ++q)
                        if (poly[q] != poly[(q + 3) % 4])
                            tri[n++] = poly[q];
                    if (n == 3) {
                        if (Mesh.AppendTriangle(tri[0], tri[1], tri[2]) < 0) {
                            NonManifoldTriangles++;
                            add_non_manifold_cells(nonManifoldCells, polyCells);
                        }
                        continue;
                    } else if (n != 4)
                        continue;
                }
                if (emit_quad(e, ci, envelope, poly, hpoints, vertexMass, vertexPlane, vertexCell, vertexLast, vertexPatches, polyCells[0]) == false)
                    add_non_manifold_cells(nonManifoldCells, polyCells);
            }
            CoveredTriangles = coveredTriangles.Count;
            var nmc = new List<KeyValuePair<long, Vector3i>>(nonManifoldCells);
            nmc.Sort((x, y) => x.Key.CompareTo(y.Key));
            NonManifoldCells = new List<Vector3i>();
            foreach (var kv in nmc) NonManifoldCells.Add(kv.Value);
            // face vertices left without triangles (their only fans failed): removed, not counted
            foreach (int v in new List<int>(faceVertexIds)) {
                if (Mesh.IsVertex(v) && Mesh.GetVtxEdgeCount(v) == 0) {
                    Mesh.RemoveVertex(v, false, false);
                    faceVertexIds.Remove(v);
                    FaceVertices--;
                }
            }

            Vector3d[] qefPositions = null;
            if (Diagnostics != null) {
                qefPositions = new Vector3d[Mesh.MaxVertexID];
                for (int v = 0; v < qefPositions.Length; ++v) {
                    if (Mesh.IsVertex(v) == false) continue;   // (an edge vertex rolled back)
                    qefPositions[v] = Mesh.GetVertex(v);
                    Cell c = vertexCell[v];
                    Vector3d lo = node_pos(c.Min), hi = node_pos(c.Min + cell_size(c) * Vector3i.One);
                    bool strict = true;
                    for (int k = 0; k < 3; ++k)
                        strict &= qefPositions[v][k] > lo[k] && qefPositions[v][k] < hi[k];
                    if (!strict && vertexPatches[v] > 0) Diagnostics.VerticesNotStrictlyInCell++;
                    if (vertexPatches[v] > 1) Diagnostics.MultiPatchVertices++;
                }
                Diagnostics.Vertices = qefPositions.Length;
            }
            SelfIntersectionsFound = SelfIntersectionsLeft = 0;
            Func<int, Vector3d> fallback = (v) => vertexMass[v];
            if (ResolveSelfIntersections && !SkipResolveForTests) {
                // Polygons where fine and coarse cells meet can fold (the coarse cell spans more than a quadrant
                // around a fine edge inside its face). Fallback for their vertices: the centroid of their
                // neighbours (recomputed in each round), on their dominant plane (so they stay on the
                // surface), in their cell.
                Func<int, Vector3d> ring_target = (v) => {
                    Vector3d c = Vector3d.Zero;
                    int n = 0;
                    foreach (int nb in Mesh.VtxVerticesItr(v)) { c += Mesh.GetVertex(nb); n++; }
                    if (n == 0)
                        return vertexMass[v];
                    c /= n;
                    Vector3d pn = vertexPlane[v];
                    c -= (c - vertexMass[v]).Dot(pn) * pn;
                    Cell cell = vertexCell[v];
                    double size = h * cell_size(cell);
                    Vector3d cmin = node_pos(cell.Min) + QEFCellMargin * size * Vector3d.One, cmax = node_pos(cell.Min) + (1 - QEFCellMargin) * size * Vector3d.One;
                    for (int k = 0; k < 3; ++k)
                        c[k] = MathUtil.Clamp(c[k], cmin[k], cmax[k]);
                    return c;
                };
                fallback = (v) => transitionVertices.Contains(v) ? ring_target(v) : vertexMass[v];
                var resolveTimer = System.Diagnostics.Stopwatch.StartNew();
                long diagnosticMs = resolve_self_intersections(fallback, (v) => vertexLast[v]);
                ResolveMilliseconds = resolveTimer.ElapsedMilliseconds - diagnosticMs;
            }
            phase("intersections");
            if (certificate != null) {
                certificate.Finish(this);
                CertificateRun = new CertificateRunInfo { Dense = !sparse, IsoValue = IsoValue, InsideIsLess = InsideIsLess,
                    Origin = origin, CellSize = h, Corners = sparse ? Vector3i.Zero : new Vector3i(NI, NJ, NK) };
            }
            if (qefPositions != null) {
                for (int v = 0; v < qefPositions.Length; ++v)
                    if (Mesh.IsVertex(v) && Mesh.GetVertex(v) != qefPositions[v]) Diagnostics.ResolveMovedVertices++;
            }

            // safety net: closed results must have positive volume (relative to the center: results with
            // holes are not closed)
            Vector3d center = Bounds.Center;
            if (Mesh.TriangleCount > 0 && MeshMeasurements.VolumeArea(Mesh, Mesh.TriangleIndices(), (vid) => Mesh.GetVertex(vid) - center).x < 0)
                Mesh.ReverseOrientation(false);
            phase("mesh");
            if (GenerateFinished != null)
                GenerateFinished(this);
        }
        long gapMilliseconds;

        // Measurement only (benchmarks/DualContouringIntersections, design note DC_INTERSECTION_FREE.md): off by
        // default, no effect on the result. Counts, per dual polygon, the "concave envelope vertices" of Wang's
        // intersection-free criterion (C.C.L. Wang, Intersection-free dual contouring on uniform grids: an
        // approach based on convex/concave analysis, CUHK tech. report): the envelope of a grid edge e is the
        // union of the tetrahedra (v_i, v_i+1, e+, e-) of the cell vertices around it; the polygon's triangles
        // lie in it if no vertex is concave, with one concave vertex for the diagonal through it, with two an
        // edge vertex is needed.
        // (mutable statics: a test that sets them must run in a non-parallel collection)
        internal static bool CollectDiagnostics = false;
        /// called at the end of every Generate (also with CollectDiagnostics off, for timings)
        internal static Action<DualContouring> GenerateFinished = null;
        /// time of the self-intersection check and repair of the last Generate (ms), without the diagnostics
        internal long ResolveMilliseconds;
        internal class DiagnosticCounts
        {
            public int Polygons, TransitionPolygons, MultiPatchPolygons, DegeneratePolygons;
            public int[] Concave = new int[5];     // uniform single-patch quads by number of concave vertices
            public int OnPlane;                    // of those, quads with an exactly coplanar envelope test
            public int Vertices, MultiPatchVertices, VerticesNotStrictlyInCell, ResolveMovedVertices;
            // class of the polygon a triangle comes from (by its sorted vertex ids): 1 uniform single-patch quad,
            // triangle inside the envelope; 2 the same, outside it (wrong diagonal or two concave vertices);
            // 3 multi-patch; 4 transition; 5 degenerate quad
            public Dictionary<long, byte> TriangleClass = new Dictionary<long, byte>(EdgeKeyComparer.Instance);
            // triangles of the intersecting pairs found in the first resolve round, by class (index 0: unknown)
            public int[] IntersectingByClass = new int[6];
            // intersecting pairs of the first resolve round (each once), and those with both triangles inside
            // their envelopes (the criterion says: none)
            public int Pairs, CoveredPairs;
        }
        static long tri_key(int a, int b, int c)
        {
            System.Diagnostics.Debug.Assert(a >= 0 && b >= 0 && c >= 0 && a < (1 << 21) && b < (1 << 21) && c < (1 << 21));
            if (a > b) { int t = a; a = b; b = t; }
            if (b > c) { int t = b; b = c; c = t; }
            if (a > b) { int t = a; a = b; b = t; }
            return (long)a | ((long)b << 21) | ((long)c << 42);
        }
        void classify_all(int[] poly, byte cls)
        {
            for (int m = 0; m < 4; ++m)
                Diagnostics.TriangleClass[tri_key(poly[(m + 1) % 4], poly[(m + 2) % 4], poly[(m + 3) % 4])] = cls;
        }
        internal DiagnosticCounts Diagnostics;

        void diagnose_polygon(GridEdge e, int[] poly, Cell[] cells, bool transition, List<int> vertexPatches)
        {
            Diagnostics.Polygons++;
            if (transition) { Diagnostics.TransitionPolygons++; classify_all(poly, 4); return; }
            for (int q = 0; q < 4; ++q)
                for (int r = q + 1; r < 4; ++r)
                    if (poly[q] == poly[r]) { Diagnostics.DegeneratePolygons++; classify_all(poly, 5); return; }
            bool multi = false;
            for (int q = 0; q < 4; ++q) multi |= vertexPatches[poly[q]] > 1;
            if (multi) { Diagnostics.MultiPatchPolygons++; classify_all(poly, 3); return; }
            Vector3d[] v = { Mesh.GetVertex(poly[0]), Mesh.GetVertex(poly[1]), Mesh.GetVertex(poly[2]), Mesh.GetVertex(poly[3]) };
            int concaveAt;
            bool onPlane;
            int concave = ConcaveEnvelopeVertices(v, node_pos(e.Start), node_pos(e.End(F)), out concaveAt, out onPlane);
            Diagnostics.Concave[concave]++;
            // the triangle without vertex m has the diagonal (m+1, m+3)
            for (int m = 0; m < 4; ++m) {
                bool inside = concave == 0 || (concave == 1 && (concaveAt == (m + 1) % 4 || concaveAt == (m + 3) % 4));
                Diagnostics.TriangleClass[tri_key(poly[(m + 1) % 4], poly[(m + 2) % 4], poly[(m + 3) % 4])] = (byte)(inside ? 1 : 2);
            }
            if (onPlane) Diagnostics.OnPlane++;
        }
        /// <summary>
        /// Wang's test: the number of concave envelope vertices of the cell vertices v[0..3] around the grid edge
        /// from eMinus to ePlus (cells counter-clockwise around the direction eMinus to ePlus). v[i] is concave
        /// if it is not strictly above the oriented triangles (v[i-1], v[i+1], ePlus) and (v[i+1], v[i-1], eMinus);
        /// an exactly coplanar test counts as concave and sets onPlane. concaveAt: the last concave vertex.
        /// </summary>
        internal static int ConcaveEnvelopeVertices(Vector3d[] v, Vector3d eMinus, Vector3d ePlus, out int concaveAt, out bool onPlane)
        {
            int concave = 0;
            concaveAt = -1;
            onPlane = false;
            for (int i = 0; i < 4; ++i) {
                Vector3d p = v[i], s = v[(i + 3) % 4], n = v[(i + 1) % 4];
                int a = ExactPredicates.Orient3d(s, n, ePlus, p), b = ExactPredicates.Orient3d(n, s, eMinus, p);
                if (a == 0 || b == 0) onPlane = true;
                if (a != ConvexSign || b != ConvexSign) { concave++; concaveAt = i; }
            }
            return concave;
        }
        static readonly int ConvexSign = ExactPredicates.Orient3d(new Vector3d(1, -1, 0), new Vector3d(-1, 1, 0), new Vector3d(0, 0, 1), new Vector3d(1, 1, 0));

        class CellCrossings
        {
            public Cell Cell;
            public int[] Edges;
            public List<int> FaceCrossings;
        }


        // Grid nodes and cells are in fine grid coordinates (node n is at Bounds.Min + h * n, h = CellSize / F).
        // Without refinement F = 1. A coarse cell spans F x F x F fine cells from Min.
        struct Cell
        {
            public Vector3i Min;
            public bool Coarse;
            public Cell(Vector3i min, bool coarse) { Min = min; Coarse = coarse; }
        }
        int cell_size(Cell c) { return c.Coarse ? F : 1; }
        static long cell_key(Cell c) { return c.Coarse ? (node_key(c.Min) | long.MinValue) : node_key(c.Min); }

        // grid edge from node Start along +Axis, of length F (an edge of the coarse grid) or 1 (fine grid)
        struct GridEdge
        {
            public Vector3i Start;
            public int Axis;
            public bool Coarse;
            public GridEdge(Vector3i start, int axis, bool coarse) { Start = start; Axis = axis; Coarse = coarse; }
            public Vector3i End(int F) { Vector3i e = Start; e[Axis] += Coarse ? F : 1; return e; }
        }
        struct EdgeKey : IEquatable<EdgeKey>
        {
            public long Node;
            public int Code;
            public bool Equals(EdgeKey o) { return Node == o.Node && Code == o.Code; }
            public override bool Equals(object o) { return o is EdgeKey && Equals((EdgeKey)o); }
            public override int GetHashCode() { unchecked { return Node.GetHashCode() * 31 + Code; } }
        }
        EdgeKey edge_key(GridEdge e) { return new EdgeKey() { Node = node_key(e.Start), Code = e.Axis * 2 + (e.Coarse ? 1 : 0) }; }
        // key that stays the same for a coarse edge when F changes (for the hidden gap results)
        EdgeKey stable_edge_key(GridEdge e) {
            if (e.Coarse)
                return new EdgeKey() { Node = node_key(e.Start / F), Code = e.Axis };
            return new EdgeKey() { Node = node_key(e.Start), Code = e.Axis + 9 * F };
        }

        Vector3d origin;
        double h;
        int F = 1;
        HashSet<long> refined = null;
        int NI, NJ, NK;
        float[] values;
        bool sparse;
        ConcurrentDictionary<long, double> sparseValues;
        List<GridEdge> crossings;
        ConcurrentDictionary<EdgeKey, HiddenEdge?> hiddenResults = new ConcurrentDictionary<EdgeKey, HiddenEdge?>();

        // node keys support coordinates in [-2^20, 2^20)
        const int KeyBias = 1 << 20;
        static long node_key(Vector3i n) {
            return (long)(n.x + KeyBias) | ((long)(n.y + KeyBias) << 21) | ((long)(n.z + KeyBias) << 42);
        }

        Vector3d node_pos(Vector3i n) { return origin + h * new Vector3d(n.x, n.y, n.z); }
        // v times the power of two that brings its largest component into [1, 2). The scaling is exact for every component within
        // 2^1022 of the largest (a smaller one becomes subnormal and may round), so for vectors without such a spread the direction
        // of v and the sign of a dot product of two scaled vectors are those of the unscaled ones, without overflow of the products.
        internal static Vector3d pow2_scaled(Vector3d v)
        {
            double m = Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)));
            if (!(m > 0) || double.IsInfinity(m)) return v;
            long bits = BitConverter.DoubleToInt64Bits(m);
            int k = (int)((bits >> 52) & 0x7FF) - 1023;
            if (k == -1023) {
                // subnormal: its exponent after an exact scaling by 2^64
                bits = BitConverter.DoubleToInt64Bits(m * 18446744073709551616.0);
                k = (int)((bits >> 52) & 0x7FF) - 1023 - 64;
            }
            return new Vector3d(ExactPoint3.ScaleB(v.x, -k), ExactPoint3.ScaleB(v.y, -k), ExactPoint3.ScaleB(v.z, -k));
        }

        // The unit vector of a gradient of any magnitude. The size of a gradient is the scale of the field's values over the scale of
        // the geometry, and neither is part of the level set. Where Vector3d.Normalized applies (a length above its absolute
        // threshold, squares that do not overflow) it is used, so those normals keep their bits; otherwise the gradient is scaled
        // by a power of two first.
        internal static Vector3d unit_normal(Vector3d g)
        {
            double len = g.Length;
            if (len > MathUtil.Epsilon && !double.IsInfinity(len)) return g.Normalized;
            Vector3d w = pow2_scaled(g);
            double wl = w.Length;
            if (!(wl > 0) || double.IsInfinity(wl)) return Vector3d.Zero;      // a zero, NaN or infinite gradient: no normal
            double inv = 1.0 / wl;
            return new Vector3d(w.x * inv, w.y * inv, w.z * inv);
        }

        // MathUtil.Normal with edges of any length: the unit edge vectors come from unit_normal, so an edge below the absolute
        // threshold of Vector3d.Normalize (2.2e-16, a contour of very small geometry) still has a direction. The cross product of the
        // two unit vectors is normalized as there, so the normal of every other triangle keeps its bits.
        internal static Vector3d triangle_normal(Vector3d v1, Vector3d v2, Vector3d v3)
        {
            Vector3d n = unit_normal(v2 - v1).Cross(unit_normal(v3 - v2));
            n.Normalize();
            return n;
        }

        // Do two node values differ enough to interpolate the crossing between them? With ExactHermite any difference counts (the
        // size of the values is not part of the level set). With ExactHermite = false the test is the absolute one from before
        // 2026-11, as that path's documented output: a smaller difference puts the crossing at the middle of the edge.
        // A NaN value or two infinite ones do not differ in either mode (the middle of the edge, as before).
        bool values_differ(double fa, double fb) { return values_differ(fa, fb, ExactHermite); }
        internal static bool values_differ(double fa, double fb, bool relative)
        {
            return Math.Abs(fb - fa) > (relative ? 0 : MathUtil.Epsilon);
        }

        bool is_inside(double f) { return InsideIsLess ? f < IsoValue : f > IsoValue; }

        static int fdiv(int a, int b) { return a >= 0 ? a / b : -((-a + b - 1) / b); }
        static int fmod(int a, int b) { int m = a % b; return m < 0 ? m + b : m; }
        static Vector3i fdiv(Vector3i a, int b) { return new Vector3i(fdiv(a.x, b), fdiv(a.y, b), fdiv(a.z, b)); }
        static Vector3i axis_vec(int axis, int len) { Vector3i v = Vector3i.Zero; v[axis] = len; return v; }

        // is the coarse cell (coarse grid coordinates) refined
        bool is_refined(Vector3i coarseCell) { return refined != null && refined.Contains(node_key(coarseCell)); }

        double node_value(Vector3i n)
        {
            if (sparse == false)
                return grid_value(n.x + NI * (n.y + NJ * n.z));
            long key = node_key(n);
            double value;
            if (sparseValues.TryGetValue(key, out value) == false) {
                value = (F == 1) ? store_value(NodeValueF(n)) : mixed_node_value(n);
                sparseValues[key] = value;
            }
            return value;
        }

        // The value of a sparse node as it is kept. What a float holds, as before (the value rounded to a float: the output of an ordinary
        // field does not change by a bit); a finite value outside the normal floats (below 2^-126, or above 2^127, where it was a subnormal
        // float or clamped to 1.7e38: the surface of c f for c = 2^-100 gone, or its values merged) is rounded to the same 24 bit mantissa at
        // its own exponent, so that the value of 2^k f is 2^k times the value of f for every k. An infinite value is clamped to the largest
        // float / 2 as before (far away, outside the domain: only its sign counts); NaN stays NaN (MathUtil.Clamp keeps it).
        internal static double store_value(double f)
        {
            if (double.IsNaN(f) || double.IsInfinity(f))
                return (float)MathUtil.Clamp(f, -float.MaxValue / 2, float.MaxValue / 2);
            double a = Math.Abs(f);
            if (a >= 1.1754943508222875E-38 && a < 1.7014118346046923E+38)
                return (float)f;
            if (a == 0)
                return (float)f;
            int e = exponent_of(f);
            return ExactPoint3.ScaleB((float)ExactPoint3.ScaleB(f, -e), e);
        }

        // with refinement: coarse nodes from NodeValueF; fine nodes on faces / edges between refined and
        // unrefined cells from the edge / face decisions; all others from FineNodeValueF
        double mixed_node_value(Vector3i n)
        {
            int nDiv = 0, freeAxis = -1, divAxis = -1;
            for (int a = 0; a < 3; ++a) {
                if (fmod(n[a], F) == 0) { nDiv++; divAxis = a; } else freeAxis = a;
            }
            if (nDiv == 3)
                return store_value(NodeValueF(n / F));
            if (nDiv == 2) {
                // on the coarse edge along freeAxis
                Vector3i E = fdiv(n, F);
                if (is_interface_edge(E, freeAxis))
                    return edge_decision(E, freeAxis).Values[fmod(n[freeAxis], F)];
            } else if (nDiv == 1) {
                // on the coarse face normal to divAxis, between the coarse cells P and P - e_divAxis
                Vector3i P = fdiv(n, F);
                Vector3i below = P; below[divAxis] -= 1;
                if (is_refined(P) != is_refined(below)) {
                    int fu = (divAxis + 1) % 3, fv = (divAxis + 2) % 3;
                    return face_decision(P, divAxis).Values[fmod(n[fu], F) + (F + 1) * fmod(n[fv], F)];
                }
            }
            return real_fine_value(n);
        }
        double real_fine_value(Vector3i n) { return store_value(FineNodeValueF(n)); }

        // the 4 coarse cells around the coarse edge from coarse node E along axis
        bool is_interface_edge(Vector3i E, int axis)
        {
            int nRefined = 0;
            for (int q = 0; q < 4; ++q)
                if (is_refined(coarse_edge_cell(E, axis, q))) nRefined++;
            return nRefined > 0 && nRefined < 4;
        }
        static Vector3i coarse_edge_cell(Vector3i E, int axis, int q)
        {
            Vector3i c = E;
            c[(axis + 1) % 3] += edge_du[q]; c[(axis + 2) % 3] += edge_dv[q];
            return c;
        }
        bool is_subdivided_edge(Vector3i E, int axis)
        {
            for (int q = 0; q < 4; ++q)
                if (is_refined(coarse_edge_cell(E, axis, q))) return true;
            return false;
        }


        // Signs of the fine nodes along a coarse edge between refined and unrefined cells (F + 1 nodes, the
        // ends are the coarse nodes): the real ones if they change sign exactly as often as the coarse edge
        // does (0 or 1 times), otherwise one change at the first real one.
        class EdgeDecision
        {
            public double[] Values;
            public bool[] Inside;
        }
        ConcurrentDictionary<EdgeKey, EdgeDecision> edgeDecisions;

        EdgeDecision edge_decision(Vector3i E, int axis)
        {
            EdgeKey key = new EdgeKey() { Node = node_key(E), Code = axis };
            EdgeDecision d;
            if (edgeDecisions.TryGetValue(key, out d))
                return d;
            d = new EdgeDecision() { Values = new double[F + 1], Inside = new bool[F + 1] };
            Vector3i n0 = F * E;
            for (int i = 0; i <= F; ++i) {
                Vector3i n = n0 + axis_vec(axis, i);
                d.Values[i] = (i == 0 || i == F) ? node_value(n) : real_fine_value(n);
                d.Inside[i] = is_inside(d.Values[i]);
            }
            bool s0 = d.Inside[0], sF = d.Inside[F];
            int changes = 0, first = -1;
            for (int i = 1; i <= F; ++i) {
                if (d.Inside[i] != d.Inside[i - 1]) changes++;
                if (first < 0 && d.Inside[i] != s0) first = i;
            }
            if (changes != (s0 != sF ? 1 : 0)) {
                double step = impose_step(d.Values);
                for (int i = 1; i < F; ++i)
                    set_sign(d.Values, d.Inside, i, (s0 == sF || i < first) ? s0 : sF, step);
                System.Threading.Interlocked.Increment(ref ImposedEdges);
                for (int q = 0; q < 4; ++q)
                    add_imposed_cell(coarse_edge_cell(E, axis, q));
            }
            return edgeDecisions.GetOrAdd(key, d);
        }

        ConcurrentDictionary<long, Vector3i> imposedCells;
        void add_imposed_cell(Vector3i c)
        {
            if (is_refined(c) == false)
                imposedCells[node_key(c)] = c;
        }

        internal void set_sign(double[] values, bool[] inside, int i, bool sign, double step)
        {
            if (inside[i] == sign)
                return;
            inside[i] = sign;
            // a value just on the requested side (only used for interpolating the crossing point)
            bool below = sign == InsideIsLess;
            double v = below ? IsoValue - step : IsoValue + step;
            // (a step below the spacing of the iso value, or 0 for subnormal values, gives the iso value itself, which is on neither side)
            if (below ? !(v < IsoValue) : !(v > IsoValue))
                v = next_double(IsoValue, !below);
            values[i] = v;
        }

        // the next double above (up) or below x, for finite x
        static double next_double(double x, bool up)
        {
            if (x == 0) return up ? double.Epsilon : -double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble((x > 0) == up ? bits + 1 : bits - 1);
        }

        // The distance from the iso value of an imposed value: 1e-3 of the size of the values the decision has, the largest distance of a
        // finite one (an absolute 1e-3 was larger than every value of c f for c below 1e-3, and smaller than the field's steps above 1e3: the
        // crossing of an imposed edge went to its end or to its middle depending on the scale of the field)
        internal double impose_step(double[] values)
        {
            double m = 0;
            foreach (double v in values) {
                double d = Math.Abs(v - IsoValue);
                if (d > m && !double.IsInfinity(d)) m = d;
            }
            return 1e-3 * (m > 0 ? m : 1.0);
        }


        // Signs of the fine nodes on a coarse face between a refined and an unrefined cell ((F + 1)^2 nodes,
        // the border from the edge decisions): the real ones if the fine face is topologically equivalent to
        // the coarse face, otherwise imposed (inside nodes only along the border, see impose). Equivalent
        // means: each connected component of the fine nodes (inside nodes connected along fine edges, outside
        // nodes also across the diagonal of ambiguous fine faces, as in cell_patches) contains a coarse
        // corner, and two corners are in the same fine component iff they are in the same coarse one. As every
        // component reaches the border, where the signs change once per coarse sign change, the fine contour
        // curves on the face then correspond one to one to the coarse ones. Corner[node] is a coarse corner
        // (cu + 2 cv) in the fine component of each node.
        class FaceDecision
        {
            public double[] Values;
            public bool[] Inside;
            public int[] Corner;
        }
        ConcurrentDictionary<EdgeKey, FaceDecision> faceDecisions;

        FaceDecision face_decision(Vector3i P, int axis)
        {
            EdgeKey key = new EdgeKey() { Node = node_key(P), Code = axis };
            FaceDecision d;
            if (faceDecisions.TryGetValue(key, out d))
                return d;
            int fu = (axis + 1) % 3, fv = (axis + 2) % 3, N = F + 1;
            d = new FaceDecision() { Values = new double[N * N], Inside = new bool[N * N], Corner = new int[N * N] };
            EdgeDecision e0 = edge_decision(P, fu), e1 = edge_decision(P + axis_vec(fv, 1), fu);
            EdgeDecision e2 = edge_decision(P, fv), e3 = edge_decision(P + axis_vec(fu, 1), fv);
            for (int i = 0; i <= F; ++i) {
                d.Values[i] = e0.Values[i]; d.Values[i + N * F] = e1.Values[i];
                d.Values[N * i] = e2.Values[i]; d.Values[F + N * i] = e3.Values[i];
            }
            Vector3i n0 = F * P;
            for (int j = 1; j < F; ++j)
                for (int i = 1; i < F; ++i)
                    d.Values[i + N * j] = real_fine_value(n0 + axis_vec(fu, i) + axis_vec(fv, j));
            for (int k = 0; k < N * N; ++k)
                d.Inside[k] = is_inside(d.Values[k]);

            int[] corners = { 0, F, N * F, F + N * F };     // (cu, cv) = (0,0), (1,0), (0,1), (1,1)
            bool[] cs = new bool[4];
            for (int c = 0; c < 4; ++c) cs[c] = d.Inside[corners[c]];
            int[] cp = { 0, 1, 2, 3 };
            if (cs[0] == cs[1]) union(cp, 0, 1);
            if (cs[2] == cs[3]) union(cp, 2, 3);
            if (cs[0] == cs[2]) union(cp, 0, 2);
            if (cs[1] == cs[3]) union(cp, 1, 3);
            if (cs[0] == cs[3] && cs[1] == cs[2] && cs[0] != cs[1]) {
                if (cs[0]) union(cp, 1, 2); else union(cp, 0, 3);
            }

            int[] parent = label_face(d.Inside, N);
            bool equivalent = true;
            for (int a = 0; a < 4 && equivalent; ++a)
                for (int b = a + 1; b < 4 && equivalent; ++b)
                    if ((find(parent, corners[a]) == find(parent, corners[b])) != (find(cp, a) == find(cp, b)))
                        equivalent = false;
            if (equivalent) {
                var cornerRoots = new HashSet<int>();
                for (int c = 0; c < 4; ++c) cornerRoots.Add(find(parent, corners[c]));
                for (int k = 0; k < N * N && equivalent; ++k)
                    if (cornerRoots.Contains(find(parent, k)) == false)
                        equivalent = false;
            }
            if (equivalent == false) {
                // interior nodes outside, unless the whole coarse face is inside: the inside components are
                // then the runs along the border around the inside corners, the outside one component
                bool allInside = cs[0] && cs[1] && cs[2] && cs[3];
                double step = impose_step(d.Values);
                for (int j = 1; j < F; ++j)
                    for (int i = 1; i < F; ++i)
                        set_sign(d.Values, d.Inside, i + N * j, allInside, step);
                parent = label_face(d.Inside, N);
                System.Threading.Interlocked.Increment(ref ImposedFaces);
                Vector3i below = P; below[axis] -= 1;
                add_imposed_cell(P); add_imposed_cell(below);
            }
            int[] rootCorner = new int[N * N];
            for (int k = 0; k < N * N; ++k) rootCorner[k] = -1;
            for (int c = 3; c >= 0; --c) rootCorner[find(parent, corners[c])] = c;
            for (int k = 0; k < N * N; ++k)
                d.Corner[k] = rootCorner[find(parent, k)];
            return faceDecisions.GetOrAdd(key, d);
        }

        // components of the fine nodes of a face (see face_decision)
        static int[] label_face(bool[] inside, int N)
        {
            int[] parent = new int[N * N];
            for (int k = 0; k < N * N; ++k) parent[k] = k;
            for (int j = 0; j < N; ++j) {
                for (int i = 0; i < N; ++i) {
                    int k = i + N * j;
                    if (i + 1 < N && inside[k] == inside[k + 1]) union(parent, k, k + 1);
                    if (j + 1 < N && inside[k] == inside[k + N]) union(parent, k, k + N);
                    if (i + 1 < N && j + 1 < N) {
                        int a = k, b = k + 1, c = k + 1 + N, dd = k + N;
                        if (inside[a] == inside[c] && inside[b] == inside[dd] && inside[a] != inside[b]) {
                            if (inside[a]) union(parent, b, dd); else union(parent, a, c);
                        }
                    }
                }
            }
            return parent;
        }

        // patch key (as in cell_patches) of a fine crossing inside a face of the coarse cell
        int face_crossing_key(Cell cell, GridEdge e, int[] parent)
        {
            Vector3i a = e.Start, b = e.End(F);
            bool aInside = is_inside(node_value(a));
            Vector3i nin = aInside ? a : b, nout = aInside ? b : a;
            Vector3i rel = e.Start - cell.Min;
            int u = (e.Axis + 1) % 3, v = (e.Axis + 2) % 3;
            int axis = (fmod(rel[u], F) == 0) ? u : v;
            Vector3i P = cell.Min / F;
            P[axis] += rel[axis] / F;
            FaceDecision d = face_decision(P, axis);
            int fu = (axis + 1) % 3, fv = (axis + 2) % 3, N = F + 1;
            Vector3i n0 = F * P;
            int cin = d.Corner[(nin[fu] - n0[fu]) + N * (nin[fv] - n0[fv])];
            int cout = d.Corner[(nout[fu] - n0[fu]) + N * (nout[fv] - n0[fv])];
            if (cin < 0 || cout < 0)
                return -1;
            return find(parent, face_corner_local(P, axis, cin, cell)) * 8 + find(parent, face_corner_local(P, axis, cout, cell));
        }
        // local corner index (x + 2y + 4z) in the cell of face corner c (cu + 2 cv) of the face at P normal to axis
        int face_corner_local(Vector3i P, int axis, int c, Cell cell)
        {
            Vector3i corner = P;
            corner[(axis + 1) % 3] += c & 1;
            corner[(axis + 2) % 3] += c >> 1;
            Vector3i l = corner - cell.Min / F;
            return l.x + 2 * l.y + 4 * l.z;
        }


        // does cell (i,j,k) exist: dense mode inside the grid, sparse mode always
        bool cell_exists(Vector3i c) {
            if (sparse)
                return true;
            return c.x >= 0 && c.y >= 0 && c.z >= 0 && c.x < NI - 1 && c.y < NJ - 1 && c.z < NK - 1;
        }

        // the edges a cell owns for the crossing search: its 12 edges; with refinement, the edges of a coarse
        // cell along refined cells are split into fine edges, and its faces shared with refined cells add the
        // fine edges inside them
        void cell_edges(Cell cell, List<GridEdge> edges)
        {
            edges.Clear();
            int s = cell_size(cell);
            for (int le = 0; le < 12; ++le) {
                Index2i ce = cube_edge_corners[le];
                Vector3i a = cell.Min + s * local_offset(ce.a);
                int axis = le / 4;
                if (cell.Coarse == false)
                    edges.Add(new GridEdge(a, axis, false));
                else if (F == 1 || is_subdivided_edge(a / F, axis) == false)
                    edges.Add(new GridEdge(a, axis, true));
                else
                    for (int t = 0; t < F; ++t)
                        edges.Add(new GridEdge(a + axis_vec(axis, t), axis, false));
            }
            if (cell.Coarse == false || F == 1)
                return;
            Vector3i C = cell.Min / F;
            for (int axis = 0; axis < 3; ++axis) {
                for (int side = 0; side < 2; ++side) {
                    Vector3i nb = C; nb[axis] += side == 0 ? -1 : 1;
                    if (is_refined(nb) == false)
                        continue;
                    Vector3i fmin = cell.Min + axis_vec(axis, side * F);
                    int fu = (axis + 1) % 3, fv = (axis + 2) % 3;
                    for (int j = 1; j < F; ++j) {
                        for (int t = 0; t < F; ++t) {
                            edges.Add(new GridEdge(fmin + axis_vec(fv, j) + axis_vec(fu, t), fu, false));
                            edges.Add(new GridEdge(fmin + axis_vec(fu, j) + axis_vec(fv, t), fv, false));
                        }
                    }
                }
            }
        }


        List<GridEdge> find_crossings()
        {
            List<GridEdge> crossings = new List<GridEdge>();
            HiddenEdges = new List<HiddenEdge>();
            HiddenGapEdges = HiddenWallEdges = 0;
            if (sparse == false) {
                for (int k = 0; k < NK; ++k) {
                    for (int j = 0; j < NJ; ++j) {
                        for (int i = 0; i < NI; ++i) {
                            int c = i + NI * (j + NJ * k);
                            bool inside = is_inside(grid_value(c));
                            if (i + 1 < NI && inside != is_inside(grid_value(c + 1))) crossings.Add(new GridEdge(new Vector3i(i, j, k), 0, true));
                            if (j + 1 < NJ && inside != is_inside(grid_value(c + NI))) crossings.Add(new GridEdge(new Vector3i(i, j, k), 1, true));
                            if (k + 1 < NK && inside != is_inside(grid_value(c + NI * NJ))) crossings.Add(new GridEdge(new Vector3i(i, j, k), 2, true));
                        }
                    }
                }
                return crossings;
            }

            // sparse: the edges of each candidate cell, then of every cell around a crossing edge that was
            // not a candidate (its other edges can cross too; without them the surface would have holes),
            // until no new cells come up. Corners of each batch of cells are evaluated in parallel first.
            // With refinement, candidates inside refined cells are replaced by the fine candidates.
            List<Cell> cells = new List<Cell>();
            HashSet<long> visited = new HashSet<long>(EdgeKeyComparer.Instance);
            foreach (Vector3i c in CandidateCells) {
                if (is_refined(c))
                    continue;
                Cell cell = new Cell(F * c, true);
                if (visited.Add(cell_key(cell)))
                    cells.Add(cell);
            }
            if (F > 1 && fineCandidates != null) {
                foreach (Vector3i c in fineCandidates) {
                    if (is_refined(fdiv(c, F)) == false)
                        continue;
                    Cell cell = new Cell(c, false);
                    if (visited.Add(cell_key(cell)))
                        cells.Add(cell);
                }
            }
            HashSet<EdgeKey> seen = new HashSet<EdgeKey>();
            List<GridEdge> insideEdges = new List<GridEdge>(), outsideEdges = new List<GridEdge>();
            List<Cell> allCells = new List<Cell>(cells);
            List<GridEdge> edges = new List<GridEdge>(12);
            while (cells.Count > 0) {
                List<Cell> batch = cells;
                Action<int> eval_corners = (idx) => {
                    Cell cell = batch[idx];
                    int s = cell_size(cell);
                    for (int lc = 0; lc < 8; ++lc)
                        node_value(cell.Min + s * local_offset(lc));
                    if (cell.Coarse && F > 1) {
                        List<GridEdge> ce = new List<GridEdge>();
                        cell_edges(cell, ce);
                        foreach (GridEdge e in ce) {
                            node_value(e.Start); node_value(e.End(F));
                        }
                    }
                };
                if (ParallelCompute)
                    gParallel.ForEach(Interval1i.Range(batch.Count), eval_corners);
                else
                    for (int idx = 0; idx < batch.Count; ++idx) eval_corners(idx);

                cells = new List<Cell>();
                foreach (Cell cell in batch) {
                    cell_edges(cell, edges);
                    foreach (GridEdge e in edges) {
                        if (seen.Add(edge_key(e)) == false)
                            continue;
                        bool aInside = is_inside(node_value(e.Start));
                        if (aInside != is_inside(node_value(e.End(F)))) {
                            crossings.Add(e);
                            for (int q = 0; q < 4; ++q) {
                                Cell nc;
                                if (quadrant_cell(e, q, out nc) && visited.Add(cell_key(nc))) {
                                    cells.Add(nc);
                                    allCells.Add(nc);
                                }
                            }
                        } else if (aInside && HiddenGapF != null)
                            insideEdges.Add(e);
                        else if (!aInside && HiddenWallF != null)
                            outsideEdges.Add(e);
                    }
                }
            }
            var gapTimer = System.Diagnostics.Stopwatch.StartNew();
            // the outside diagonal of ambiguous faces (diagonal sign pattern): the face rule connects the
            // outside corners and separates the inside ones; material crossing the diagonal (a wall along the
            // other diagonal) is a hidden wall too
            List<GridEdge> diagonals = new List<GridEdge>();
            List<Vector3i> diagonalEnds = new List<Vector3i>();
            if (HiddenWallF != null) {
                HashSet<EdgeKey> seenFaces = new HashSet<EdgeKey>();
                foreach (Cell cell in allCells) {
                    int sz = cell_size(cell);
                    for (int f = 0; f < 6; ++f) {
                        int axis = f / 2, side = f % 2;
                        if (cell.Coarse && F > 1) {
                            Vector3i nb = cell.Min / F; nb[axis] += side == 0 ? -1 : 1;
                            if (is_refined(nb)) continue;       // split into fine faces
                        }
                        Vector3i fmin = cell.Min + axis_vec(axis, side * sz);
                        if (seenFaces.Add(new EdgeKey() { Node = node_key(fmin), Code = axis * 2 + (cell.Coarse ? 1 : 0) }) == false)
                            continue;
                        Index4i fc = cube_faces[f];
                        Vector3i[] corner = { cell.Min + sz * local_offset(fc.a), cell.Min + sz * local_offset(fc.b),
                                              cell.Min + sz * local_offset(fc.c), cell.Min + sz * local_offset(fc.d) };
                        bool ia = is_inside(node_value(corner[0])), ib = is_inside(node_value(corner[1]));
                        if (ia != is_inside(node_value(corner[2])) || ib != is_inside(node_value(corner[3])) || ia == ib)
                            continue;
                        int d0 = ia ? 1 : 0;        // outside diagonal: corners d0, d0 + 2
                        // as an edge: Axis encodes the face axis and diagonal, for the result cache
                        diagonals.Add(new GridEdge(corner[d0], 3 + axis * 2 + d0, cell.Coarse));
                        diagonalEnds.Add(corner[d0 + 2]);
                    }
                }
            }
            var hidden = new ConcurrentBag<KeyValuePair<long, HiddenEdge>>();
            for (int pass = 0; pass < 3; ++pass) {
                bool wall = pass >= 1;
                List<GridEdge> list = (pass == 0) ? insideEdges : (pass == 1) ? outsideEdges : diagonals;
                if (list.Count == 0)
                    continue;
                Action<int> test = (i) => {
                    GridEdge e = list[i];
                    // results (with the end points they were computed for) are kept for later searches
                    EdgeKey key = stable_edge_key(e);
                    HiddenEdge? result;
                    if (hiddenResults.TryGetValue(key, out result) == false) {
                        Vector3d a = node_pos(e.Start), b = node_pos(pass == 2 ? diagonalEnds[i] : e.End(F));
                        bool isHidden = wall ? HiddenWallF(a, b) : HiddenGapF(a, b);
                        result = isHidden ? new HiddenEdge() { A = a, B = b, Wall = wall } : (HiddenEdge?)null;
                        hiddenResults[key] = result;
                    }
                    if (result.HasValue) {
                        if (wall) System.Threading.Interlocked.Increment(ref HiddenWallEdges);
                        else System.Threading.Interlocked.Increment(ref HiddenGapEdges);
                        hidden.Add(new KeyValuePair<long, HiddenEdge>(node_key(e.Start) * 20 + e.Axis * 2 + (wall ? 1 : 0), result.Value));
                    }
                };
                if (ParallelCompute)
                    gParallel.ForEach(Interval1i.Range(list.Count), test);
                else
                    for (int i = 0; i < list.Count; ++i) test(i);
            }
            var hiddenList = new List<KeyValuePair<long, HiddenEdge>>(hidden);
            hiddenList.Sort((x, y) => x.Key.CompareTo(y.Key));
            foreach (var kv in hiddenList)
                HiddenEdges.Add(kv.Value);
            gapMilliseconds = gapTimer.ElapsedMilliseconds;
            // deterministic order
            crossings.Sort((x, y) => {
                int c = node_key(x.Start).CompareTo(node_key(y.Start));
                if (c != 0) return c;
                c = x.Axis.CompareTo(y.Axis);
                return c != 0 ? c : x.Coarse.CompareTo(y.Coarse);
            });
            return crossings;
        }


        // the 4 cells around a grid edge, counter-clockwise around the +axis direction (q = 0..3)
        static readonly int[] edge_du = { -1, 0, 0, -1 }, edge_dv = { -1, -1, 0, 0 };
        bool quadrant_cell(GridEdge e, int q, out Cell cell) {
            int u = (e.Axis + 1) % 3, v = (e.Axis + 2) % 3;
            Vector3i p = e.Start;
            if (e.Coarse) {
                p[u] += F * edge_du[q]; p[v] += F * edge_dv[q];
                cell = new Cell(p, true);
                return cell_exists(p / F);
            }
            p[u] += edge_du[q]; p[v] += edge_dv[q];
            Vector3i blk = fdiv(p, F);
            cell = is_refined(blk) ? new Cell(p, false) : new Cell(F * blk, true);
            return true;
        }
        // index (0..11) of the grid edge inside the q'th cell around it: axis*4 + lu + 2*lv, where (lu,lv)
        // are the edge's local coordinates along the other two axes (u = axis+1, v = axis+2)
        static int edge_local_index(int axis, int q) {
            return axis * 4 + (-edge_du[q]) + 2 * (-edge_dv[q]);
        }
        // the local edge (0..11) of the cell that the crossing edge e (q'th cell around it) lies on, or -1 for
        // a fine edge inside a face of a coarse cell
        int cell_edge_slot(Cell cell, GridEdge e, int q) {
            if (cell.Coarse == false || e.Coarse)
                return edge_local_index(e.Axis, q);
            Vector3i rel = e.Start - cell.Min;
            int u = (e.Axis + 1) % 3, v = (e.Axis + 2) % 3;
            if (fmod(rel[u], F) == 0 && fmod(rel[v], F) == 0)
                return edge_local_index(e.Axis, q);
            return -1;
        }
        static Vector3i local_offset(int lc) {
            return new Vector3i(lc & 1, (lc >> 1) & 1, (lc >> 2) & 1);
        }

        // local cube corners are numbered x + 2y + 4z
        static int local_corner(int axis, int ca, int cu, int cv) {
            int[] c = new int[3];
            c[axis] = ca; c[(axis + 1) % 3] = cu; c[(axis + 2) % 3] = cv;
            return c[0] + 2 * c[1] + 4 * c[2];
        }
        static readonly Index2i[] cube_edge_corners = make_cube_edges();
        static Index2i[] make_cube_edges() {
            Index2i[] edges = new Index2i[12];
            for (int axis = 0; axis < 3; ++axis)
                for (int lv = 0; lv < 2; ++lv)
                    for (int lu = 0; lu < 2; ++lu)
                        edges[axis * 4 + lu + 2 * lv] = new Index2i(local_corner(axis, 0, lu, lv), local_corner(axis, 1, lu, lv));
            return edges;
        }
        // 6 faces, corners in cyclic order
        static readonly Index4i[] cube_faces = make_cube_faces();
        static Index4i[] make_cube_faces() {
            Index4i[] faces = new Index4i[6];
            for (int axis = 0; axis < 3; ++axis)
                for (int side = 0; side < 2; ++side)
                    faces[2 * axis + side] = new Index4i(local_corner(axis, side, 0, 0), local_corner(axis, side, 1, 0),
                                                         local_corner(axis, side, 1, 1), local_corner(axis, side, 0, 1));
            return faces;
        }

        // Group the crossing edges of a cell into surface patches. Inside corners are connected along cube
        // edges, outside corners along cube edges and across ambiguous faces (diagonal sign pattern), which
        // is the standard face rule and only depends on the face, so neighbouring cells agree. A patch is
        // a pair (inside component, outside component), keys[g] = root(inside) * 8 + root(outside). Returns
        // the patch count; groups[le] is the patch of local edge le, or -1 if it has no crossing.
        int cell_patches(Cell cell, int[] edgeCrossing, out int[] groups, out int[] parent, out List<int> keys)
        {
            bool[] inside = new bool[8];
            parent = new int[8];
            int s = cell_size(cell);
            for (int lc = 0; lc < 8; ++lc) {
                inside[lc] = is_inside(node_value(cell.Min + s * local_offset(lc)));
                parent[lc] = lc;
            }
            for (int le = 0; le < 12; ++le) {
                Index2i ce = cube_edge_corners[le];
                if (inside[ce.a] == inside[ce.b])
                    union(parent, ce.a, ce.b);
            }
            for (int f = 0; f < 6; ++f) {
                Index4i fc = cube_faces[f];
                if (inside[fc.a] == inside[fc.c] && inside[fc.b] == inside[fc.d] && inside[fc.a] != inside[fc.b]) {
                    if (inside[fc.a]) union(parent, fc.b, fc.d);
                    else union(parent, fc.a, fc.c);
                }
            }
            groups = new int[12];
            keys = new List<int>(4);
            for (int le = 0; le < 12; ++le) {
                groups[le] = -1;
                if (edgeCrossing[le] < 0)
                    continue;
                Index2i ce = cube_edge_corners[le];
                int cin = inside[ce.a] ? ce.a : ce.b, cout = inside[ce.a] ? ce.b : ce.a;
                int key = find(parent, cin) * 8 + find(parent, cout);
                int g = keys.IndexOf(key);
                if (g < 0) {
                    g = keys.Count;
                    keys.Add(key);
                }
                groups[le] = g;
            }
            return keys.Count;
        }
        static int find(int[] parent, int i) {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        static void union(int[] parent, int a, int b) {
            parent[find(parent, a)] = find(parent, b);
        }


        // The grid stores float. A value that is not a normal float (nonzero below 2^-126, or above the clamp of about 2^127) is damaged.
        const double FloatNormalMin = 1.1754943508222875e-38;      // 2^-126
        const double FloatClamp = float.MaxValue / 2;

        // dense mode: node value of grid index c, as stored times 2^valueShift (an exact scaling)
        double grid_value(int c) { return valueShift == 0 ? values[c] : ExactPoint3.ScaleB(values[c], valueShift); }

        // floor(log2 |x|) of a finite nonzero double
        internal static int exponent_of(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(Math.Abs(x));
            int e = (int)((bits >> 52) & 0x7FF);
            if (e == 0) {
                bits = BitConverter.DoubleToInt64Bits(Math.Abs(x) * 18446744073709551616.0);
                return (int)((bits >> 52) & 0x7FF) - 1023 - 64;
            }
            return e - 1023;
        }

        void sample_grid()
        {
            values = new float[NI * NJ * NK];
            valueShift = 0;
            // the doubles of the slabs that hold a damaged value (null for the others): the only second copy, and no second evaluation
            double[][] exactSlabs = new double[NK][];
            Action<int> sample_slab = (k) => {
                double[] slab = new double[NI * NJ];
                bool bad = false;
                for (int j = 0; j < NJ; ++j) {
                    for (int i = 0; i < NI; ++i) {
                        Vector3d pos = origin + CellSize * new Vector3d(i, j, k);
                        double f = Implicit.Value(ref pos);
                        double a = Math.Abs(f);
                        if ((a < FloatNormalMin && a != 0) || a > FloatClamp) bad = true;
                        slab[i + NI * j] = f;
                        // keep values finite, a float overflow would turn edge interpolation into NaN
                        values[i + NI * (j + NJ * k)] = (float)MathUtil.Clamp(f, -FloatClamp, FloatClamp);
                    }
                }
                if (bad && ExactHermite) exactSlabs[k] = slab;
            };
            if (ParallelCompute)
                gParallel.ForEach(Interval1i.Range(NK), sample_slab);
            else
                for (int k = 0; k < NK; ++k) sample_slab(k);
            // ExactHermite: the size of the values is not part of the level set, so a grid that the float range damages is
            // stored times a power of two (below). ExactHermite = false keeps the clamped floats, its output as before 2026-11.
            if (Array.Exists(exactSlabs, x => x != null))
                rescale_grid(exactSlabs);
        }

        // The values at the ends of the sign-changing grid edges (the only ones the crossings and the Hermite data read) are
        // brought into [1, 2) at their largest, by a power of two taken from that largest value: 2^k times a field gives
        // k shifted by exactly that factor, so the stored floats (and the mesh) have the same bits. Values far from the surface that
        // are still not floats (a Gaussian's tail) are 0 or clamped, as before: they have the sign they had, which is all
        // that is read of them. Cost: one more double per node in the slabs that hold a damaged value (a Gaussian's tail
        // damages most of them), and one pass over the grid; Implicit is not evaluated again, so an impure Implicit stays consistent.
        void rescale_grid(double[][] exactSlabs)
        {
            // the value of node (i, j, k) as sampled: the double where the slab was kept, the stored float elsewhere (a normal float
            // whose scaling is exact, so it rounds to the same float as the double would)
            Func<int, int, int, double> at = (i, j, k) => exactSlabs[k] != null ? exactSlabs[k][i + NI * j] : values[i + NI * (j + NJ * k)];
            double largest = 0;
            for (int k = 0; k < NK; ++k)
                for (int j = 0; j < NJ; ++j)
                    for (int i = 0; i < NI; ++i) {
                        double f = at(i, j, k);
                        if (double.IsNaN(f) || double.IsInfinity(f)) continue;
                        bool ins = is_inside(f);
                        for (int a = 0; a < 3; ++a) {
                            int ni = i + (a == 0 ? 1 : 0), nj = j + (a == 1 ? 1 : 0), nk = k + (a == 2 ? 1 : 0);
                            if (ni >= NI || nj >= NJ || nk >= NK) continue;
                            double g = at(ni, nj, nk);
                            if (double.IsNaN(g) || double.IsInfinity(g) || is_inside(g) == ins) continue;
                            largest = Math.Max(largest, Math.Max(Math.Abs(f), Math.Abs(g)));
                        }
                    }
            if (largest == 0) return;       // no sign change (or only zeros): nothing is read of the values
            int shift = exponent_of(largest);
            for (int k = 0; k < NK; ++k)
                for (int j = 0; j < NJ; ++j)
                    for (int i = 0; i < NI; ++i)
                        values[i + NI * (j + NJ * k)] = (float)MathUtil.Clamp(ExactPoint3.ScaleB(at(i, j, k), -shift), -FloatClamp, FloatClamp);
            valueShift = shift;
        }
        int valueShift;


        // halvings of an edge: 2^-60 of its length, below double precision of any point on it
        const int ExactBisectionSteps = 60;
        // central-difference step of the exact normal: a power of two (1/32) of the grid edge, so it scales exactly
        const double ExactGradientStep = 1.0 / 32;

        // Implicit has the signs of the stored node values at the ends of the edge (they are floats, or signs imposed on a
        // transition face): otherwise the edge keeps the interpolated crossing
        bool bracketed(Vector3d pa, Vector3d pb, bool aInside)
        {
            return is_inside(Implicit.Value(ref pa)) == aInside && is_inside(Implicit.Value(ref pb)) != aInside;
        }

        // central difference divided by its step 2s: about |grad| (unit_normal normalizes it at any magnitude)
        Vector3d exact_gradient(Vector3d p)
        {
            double s = h * ExactGradientStep;
            Vector3d g = Vector3d.Zero;
            for (int c = 0; c < 3; ++c) {
                Vector3d d = Vector3d.Zero; d[c] = s;
                Vector3d p0 = p + d, p1 = p - d;
                g[c] = (Implicit.Value(ref p0) - Implicit.Value(ref p1)) / (2 * s);
            }
            return g;
        }

        Vector3d gradient(Vector3d p)
        {
            double h = CellSize * 0.25;
            Vector3d g = Vector3d.Zero;
            for (int c = 0; c < 3; ++c) {
                Vector3d d = Vector3d.Zero; d[c] = h;
                Vector3d p0 = p + d, p1 = p - d;
                g[c] = Implicit.Value(ref p0) - Implicit.Value(ref p1);
            }
            return g;
        }


        // minimize sum_i (n_i . (x - p_i))^2 around the mass point, with truncated pseudo-inverse,
        // and keep the result inside the cell
        /// <summary>
        /// Neighbouring polygons can fold through each other: around vertices on sharp features (QEF of
        /// rank 2 or 3: edges, corners), where fine and coarse cells meet, and where several thin sheets pass
        /// through few cells (eg a winding number field of a non-orientable input). If set, intersecting
        /// triangles are found with exact predicates and their vertices moved until none are left: halfway
        /// to a fallback position four times, then onto it (the QEF solution on the dominant plane only, which
        /// stays on one input surface), then onto a last resort (the center of a fine cell with one patch,
        /// where polygons between such cells become non-intersecting squares between cell centers; else
        /// halfway between the patch's crossing centroid and the cell center, or in a coarse cell the
        /// crossing centroid).
        /// </summary>
        public bool ResolveSelfIntersections = true;
        /// <summary>
        /// intersecting triangle pairs found before / left after resolving. Only pairs with a triangle that is not
        /// covered are looked for (see CoveredTriangles); two covered triangles cannot intersect.
        /// </summary>
        public int SelfIntersectionsFound, SelfIntersectionsLeft;
        /// <summary>
        /// true if the last Generate() checked its result for intersecting triangle pairs (exactly, as
        /// MeshRepairMetrics.SelfIntersections) and found none; false if some are left or nothing was checked
        /// (ResolveSelfIntersections false)
        /// </summary>
        public bool SelfIntersectionFree;
        /// <summary> rounds of the self-intersection resolve (each moves the vertices of the intersecting pairs) </summary>
        internal int MaxResolveRounds = 10;

        // returns the time spent in the diagnostics (ms)
        long resolve_self_intersections(Func<int, Vector3d> fallback, Func<int, Vector3d> lastResort)
        {
            long diagnosticMs = 0;
            var tree = new DMeshAABBTree3(Mesh, true);
            // only triangles the envelope criterion does not cover can intersect (a covered triangle lies in the
            // envelope of its grid edge, and the envelopes of different edges are disjoint): check those against all
            HashSet<int> candidates = new HashSet<int>();
            foreach (int t in Mesh.TriangleIndices())
                if (coveredTriangles.Contains(t) == false)
                    candidates.Add(t);
            CheckedTriangles = candidates.Count;
            var moves = new Dictionary<int, int>();
            for (int round = 0; round < MaxResolveRounds; ++round) {
                var moving = new HashSet<int>();
                int pairs = 0;
                object lockObj = new object();
                int[] cand = new int[candidates.Count];
                candidates.CopyTo(cand);
                gParallel.ForEach(Interval1i.Range(cand.Length), (k) => {
                    int ta = cand[k];
                    Index3i ia = Mesh.GetTriangle(ta);
                    Triangle3d A = new Triangle3d(Mesh.GetVertex(ia.a), Mesh.GetVertex(ia.b), Mesh.GetVertex(ia.c));
                    if (ExactTriangleIntersection.IsDegenerate(ref A)) return;
                    AxisAlignedBox3d box = new AxisAlignedBox3d(A.V0); box.Contain(A.V1); box.Contain(A.V2);
                    var hits = new List<int>();
                    tree.DoTraversal(new DMeshAABBTree3.TreeTraversal() {
                        NextBoxDF = (b, depth) => b.Intersects(box),
                        NextTriangleF = (tb) => {
                            if (tb == ta || (tb < ta && candidates.Contains(tb))) return;
                            Index3i ib = Mesh.GetTriangle(tb);
                            Triangle3d B = new Triangle3d(Mesh.GetVertex(ib.a), Mesh.GetVertex(ib.b), Mesh.GetVertex(ib.c));
                            if (ExactTriangleIntersection.IsDegenerate(ref B) == false && ExactTriangleIntersection.IntersectsBeyondShared(ia, ref A, ib, ref B))
                                hits.Add(tb);
                        }
                    });
                    if (hits.Count > 0) {
                        lock (lockObj) {
                            pairs += hits.Count;
                            moving.Add(ia.a); moving.Add(ia.b); moving.Add(ia.c);
                            foreach (int tb in hits) {
                                Index3i ib = Mesh.GetTriangle(tb);
                                moving.Add(ib.a); moving.Add(ib.b); moving.Add(ib.c);
                            }
                        }
                    }
                });
                if (round == 0) SelfIntersectionsFound = pairs;
                if (round == 0 && Diagnostics != null) {
                    // (serial again, all pairs of all triangles, covered ones included, each once: classify the
                    // triangles of the intersecting pairs)
                    var diagTimer = System.Diagnostics.Stopwatch.StartNew();
                    var hitTris = new HashSet<int>();
                    foreach (int ta in Mesh.TriangleIndices()) {
                        Index3i ia = Mesh.GetTriangle(ta);
                        Triangle3d A = new Triangle3d(Mesh.GetVertex(ia.a), Mesh.GetVertex(ia.b), Mesh.GetVertex(ia.c));
                        if (ExactTriangleIntersection.IsDegenerate(ref A)) continue;
                        AxisAlignedBox3d box = new AxisAlignedBox3d(A.V0); box.Contain(A.V1); box.Contain(A.V2);
                        byte clsA;
                        Diagnostics.TriangleClass.TryGetValue(tri_key(ia.a, ia.b, ia.c), out clsA);
                        tree.DoTraversal(new DMeshAABBTree3.TreeTraversal() {
                            NextBoxDF = (bx, depth) => bx.Intersects(box),
                            NextTriangleF = (tb) => {
                                if (tb <= ta) return;
                                Index3i ib = Mesh.GetTriangle(tb);
                                Triangle3d B = new Triangle3d(Mesh.GetVertex(ib.a), Mesh.GetVertex(ib.b), Mesh.GetVertex(ib.c));
                                if (ExactTriangleIntersection.IsDegenerate(ref B) == false && ExactTriangleIntersection.IntersectsBeyondShared(ia, ref A, ib, ref B)) {
                                    byte clsB;
                                    Diagnostics.TriangleClass.TryGetValue(tri_key(ib.a, ib.b, ib.c), out clsB);
                                    Diagnostics.Pairs++;
                                    if (clsA == 1 && clsB == 1) Diagnostics.CoveredPairs++;
                                    hitTris.Add(ta); hitTris.Add(tb);
                                }
                            }
                        });
                    }
                    foreach (int t in hitTris) {
                        Index3i it = Mesh.GetTriangle(t);
                        byte cls;
                        Diagnostics.TriangleClass.TryGetValue(tri_key(it.a, it.b, it.c), out cls);
                        Diagnostics.IntersectingByClass[cls]++;
                    }
                    diagnosticMs += diagTimer.ElapsedMilliseconds;
                }
                SelfIntersectionsLeft = pairs;
                if (pairs == 0) {
                    SelfIntersectionFree = true;
                    return diagnosticMs;
                }
                var targets = new List<KeyValuePair<int, Vector3d>>();
                foreach (int v in moving) {
                    int n;
                    moves.TryGetValue(v, out n);
                    moves[v] = n + 1;
                    Vector3d p = Mesh.GetVertex(v);
                    targets.Add(new KeyValuePair<int, Vector3d>(v,
                        (n < 4) ? Vector3d.Lerp(p, fallback(v), 0.5) : (n < 6) ? fallback(v) : lastResort(v)));
                }
                foreach (var kv in targets)
                    Mesh.SetVertex(kv.Key, kv.Value);
                tree = new DMeshAABBTree3(Mesh, true);
                candidates.Clear();
                foreach (int v in moving)
                    foreach (int tt in Mesh.VtxTrianglesItr(v))
                        candidates.Add(tt);
            }
            return diagnosticMs;
        }

        /// <summary> recording for AdaptiveDualContouring: the crossing indices (into the Hermite arrays) of each cell vertex, by vertex id (face and edge vertices have no entry) </summary>
        internal bool RecordVertexCrossings;
        internal List<int[]> VertexCrossings;
        internal Vector3d[] HermitePoints { get { return genPoints; } }
        internal Vector3d[] HermiteNormals { get { return genNormals; } }
        internal Vector3i VertexCellMin(int vid) { return genCell[vid].Min; }

        /// <summary> solve the QEF of one cell with the eigen solver of the caller (a 3x3 solver with 64 iterations, used by one thread at a time; Solve resets it, so it can serve any number of calls) </summary>
        internal Vector3d solve_qef(SymmetricEigenSolver solver, Vector3d cellMin, double cellSize, List<int> edges, Vector3d[] points, Vector3d[] normals, out Vector3d massPoint, out Vector3d planeNormal, out bool isFeature, double marginSize = -1)
        {
            // marginSize: the length QEFCellMargin is relative to (default the cell size). A block of merged cells passes the size of one
            // cell, so a feature on the block's boundary (a box face on a grid plane) is not pushed 1 % of the block inside (#1598).
            double marginBase = marginSize >= 0 ? marginSize : cellSize;
            Vector3d mass = Vector3d.Zero;
            foreach (int ci in edges)
                mass += points[ci];
            mass /= edges.Count;

            double[] A = new double[9];
            Vector3d b = Vector3d.Zero;
            foreach (int ci in edges) {
                Vector3d n = normals[ci];
                double d = n.Dot(points[ci] - mass);
                for (int r = 0; r < 3; ++r)
                    for (int c = 0; c < 3; ++c)
                        A[3 * r + c] += n[r] * n[c];
                b += d * n;
            }

            solver.Solve(A, SymmetricEigenSolver.SortType.Decreasing);
            double[] evals = solver.GetEigenvalues();
            Vector3d x = Vector3d.Zero;
            double maxEval = Math.Max(evals[0], MathUtil.Epsilon);
            for (int c = 0; c < 3; ++c) {
                if (evals[c] < QEFEigenTolerance * maxEval)
                    continue;
                double[] ev = solver.GetEigenvector(c);
                Vector3d e = new Vector3d(ev[0], ev[1], ev[2]);
                x += (e.Dot(b) / evals[c]) * e;
            }
            // the fallback for resolving self-intersections: on the dominant plane only (rank 1), so the
            // vertex stays on one of the input surfaces
            {
                double[] ev0 = solver.GetEigenvector(0);
                Vector3d e0 = new Vector3d(ev0[0], ev0[1], ev0[2]);
                Vector3d x1 = (evals[0] > MathUtil.Epsilon) ? (e0.Dot(b) / evals[0]) * e0 : Vector3d.Zero;
                Vector3d cmin = cellMin + QEFCellMargin * marginBase * Vector3d.One, cmax = marginSize >= 0 ? cellMin + cellSize * Vector3d.One - QEFCellMargin * marginBase * Vector3d.One : cellMin + (1 - QEFCellMargin) * cellSize * Vector3d.One;
                massPoint = mass + x1;
                planeNormal = (evals[0] > MathUtil.Epsilon) ? e0.Normalized : Vector3d.Zero;
                for (int c = 0; c < 3; ++c)
                    massPoint[c] = MathUtil.Clamp(massPoint[c], cmin[c], cmax[c]);
            }
            int rank = 0;
            for (int c = 0; c < 3; ++c)
                if (evals[c] >= QEFEigenTolerance * maxEval) rank++;
            isFeature = rank >= 2;

            // the vertex must stay in the cell, otherwise faces can fold over. Clamping the solution per
            // coordinate moves it off the planes (a corner of the input outside the cell would pull the
            // vertex off the edge leading to it): minimize the QEF over the cell instead. It is convex, so
            // the minimum is the best feasible one of the unconstrained solution and the solutions with
            // 1, 2 or 3 coordinates fixed at the cell bounds (faces, edges, corners of the cell).
            // (slightly inside: vertices of neighbouring cells on their common face would coincide)
            double margin = QEFCellMargin * marginBase;
            Vector3d lo = cellMin - mass + margin * Vector3d.One, hi = lo + (cellSize - 2 * margin) * Vector3d.One;
            double eps = 1e-9 * cellSize;
            if (inside(x, lo, hi, eps))
                return mass + x;
            double[] Am = A;
            double evalTol = QEFEigenTolerance * maxEval;
            Vector3d best = Vector3d.Zero;
            double bestErr = double.MaxValue;
            // fixed[c]: -1 free, 0 at lo, 1 at hi
            int[] fixedState = new int[3];
            for (int code = 1; code < 27; ++code) {
                int t = code;
                for (int c = 0; c < 3; ++c) { fixedState[c] = (t % 3) - 1; t /= 3; }
                Vector3d y;
                if (solve_restricted(Am, b, fixedState, lo, hi, evalTol, out y) == false || inside(y, lo, hi, eps) == false)
                    continue;
                double err = qef_error(Am, b, y);
                // ties within rounding (err is a squared length: relative to the cell, not absolute, so that
                // the choice does not depend on the scale of the input; its terms reach about cellSize^2 per
                // plane, so the window lies clearly above their rounding)
                double tie = 1e-12 * (cellSize * cellSize * edges.Count + Math.Abs(err));
                if (err < bestErr - tie || (Math.Abs(err - bestErr) <= tie && y.LengthSquared < best.LengthSquared)) {
                    bestErr = err; best = y;
                }
            }
            if (bestErr == double.MaxValue) {
                for (int c = 0; c < 3; ++c)
                    best[c] = MathUtil.Clamp(x[c], lo[c], hi[c]);
            }
            return mass + best;
        }

        static bool inside(Vector3d y, Vector3d lo, Vector3d hi, double eps)
        {
            return y.x >= lo.x - eps && y.x <= hi.x + eps && y.y >= lo.y - eps && y.y <= hi.y + eps && y.z >= lo.z - eps && y.z <= hi.z + eps;
        }

        // y^T A y - 2 b.y (the QEF up to a constant)
        static double qef_error(double[] A, Vector3d b, Vector3d y)
        {
            double e = 0;
            for (int r = 0; r < 3; ++r)
                for (int c = 0; c < 3; ++c)
                    e += y[r] * A[3 * r + c] * y[c];
            return e - 2 * b.Dot(y);
        }

        // minimize the QEF with the coordinates in fixedState (0 = lo, 1 = hi) fixed: A_FF y_F = b_F - A_FX y_X,
        // solved with a truncated eigen decomposition (directions the planes do not constrain stay at the
        // mass point, ie 0)
        static bool solve_restricted(double[] A, Vector3d b, int[] fixedState, Vector3d lo, Vector3d hi, double evalTol, out Vector3d y)
        {
            y = Vector3d.Zero;
            int[] free = new int[3];
            int nf = 0;
            for (int c = 0; c < 3; ++c) {
                if (fixedState[c] < 0) free[nf++] = c;
                else y[c] = (fixedState[c] == 0) ? lo[c] : hi[c];
            }
            if (nf == 0)
                return true;
            double[] r = new double[nf];
            for (int i = 0; i < nf; ++i) {
                int fi = free[i];
                double v = b[fi];
                for (int c = 0; c < 3; ++c)
                    if (fixedState[c] >= 0) v -= A[3 * fi + c] * y[c];
                r[i] = v;
            }
            if (nf == 1) {
                double a = A[3 * free[0] + free[0]];
                y[free[0]] = (a > evalTol) ? r[0] / a : 0;
                return true;
            }
            if (nf == 2) {
                double a = A[3 * free[0] + free[0]], c2 = A[3 * free[1] + free[1]], bb = A[3 * free[0] + free[1]];
                // eigen decomposition of [[a, bb], [bb, c2]]
                double tr = 0.5 * (a + c2), det = Math.Sqrt(Math.Max(0, 0.25 * (a - c2) * (a - c2) + bb * bb));
                double l1 = tr + det, l2 = tr - det;
                Vector2d e1 = (Math.Abs(bb) > 1e-300) ? new Vector2d(l1 - c2, bb).Normalized : (a >= c2 ? Vector2d.AxisX : Vector2d.AxisY);
                Vector2d e2 = new Vector2d(-e1.y, e1.x);
                Vector2d rv = new Vector2d(r[0], r[1]), sol = Vector2d.Zero;
                if (l1 > evalTol) sol += (e1.Dot(rv) / l1) * e1;
                if (l2 > evalTol) sol += (e2.Dot(rv) / l2) * e2;
                y[free[0]] = sol.x; y[free[1]] = sol.y;
                return true;
            }
            return false;       // all free: the unconstrained solution, handled by the caller
        }


        // split along the diagonal whose two triangles have the more similar normals; if that split
        // is rejected (would create a non-manifold edge), try the other diagonal
        void add_non_manifold_cells(Dictionary<long, Vector3i> cells, Cell[] polyCells)
        {
            foreach (Cell c in polyCells) {
                Vector3i coarse = fdiv(c.Min, F);
                if (F == 1 || c.Coarse)
                    cells[node_key(coarse)] = coarse;
            }
        }

        /// <summary>
        /// Triangles of the last Generate() that lie, by construction, inside the envelope of their grid edge
        /// (C.C.L. Wang's convex/concave criterion, decided with exact orient3d predicates): quads of four
        /// single-patch cells of one size whose vertices are strictly inside their cells. Envelopes of different
        /// grid edges are disjoint, so these cannot intersect each other; only the other triangles (CheckedTriangles)
        /// are checked for self-intersections.
        /// </summary>
        public int CoveredTriangles;
        /// <summary> triangles the self-intersection check of the last Generate() started from (not covered; 0 if ResolveSelfIntersections is off) </summary>
        public int CheckedTriangles;
        /// <summary> quads split along the diagonal the envelope criterion requires (one concave envelope vertex) </summary>
        public int ForcedDiagonals;
        /// <summary>
        /// vertices inserted on grid edges (at the edge's surface point): quads with two concave envelope vertices
        /// (or an exactly coplanar test), split into four triangles that stay inside the envelope
        /// </summary>
        public int EdgeVertices;
        /// <summary>
        /// quads of the last Generate() whose split by normal agreement alone would have kept a degenerate triangle (area at most
        /// 1e-12 times its squared longest edge, eg three vertices on a crease line) and that were split along the other
        /// diagonal, which has none (#800). Quads with both splits degenerate keep the agreement's choice and are not counted;
        /// the forced diagonals of the envelope criterion (ForcedDiagonals) do not use this rule
        /// </summary>
        public int DegenerateSplitsAvoided;
        internal HashSet<int> coveredTriangles = new HashSet<int>();
        internal HashSet<int> edgeVertexIds = new HashSet<int>();

        const int EnvelopeNone = -2, EnvelopeAny = -1, EnvelopeEdgeVertex = 4;

        // EnvelopeNone: the criterion does not apply (multi-patch, refinement transition, degenerate, a vertex not
        // strictly in its cell); EnvelopeAny: both diagonals are covered; 0..3: only the diagonal through poly[k]
        // (in the counter-clockwise order) is; EnvelopeEdgeVertex: neither is, an edge vertex is needed
        int envelope_case(GridEdge e, int[] poly, Cell[] cells, List<int> vertexPatches)
        {
            for (int q = 0; q < 4; ++q) {
                if (vertexPatches[poly[q]] != 1) return EnvelopeNone;
                for (int r = q + 1; r < 4; ++r)
                    if (poly[q] == poly[r]) return EnvelopeNone;
                Vector3d lo = node_pos(cells[q].Min), hi = node_pos(cells[q].Min + cell_size(cells[q]) * Vector3i.One);
                Vector3d p = Mesh.GetVertex(poly[q]);
                for (int k = 0; k < 3; ++k)
                    if (!(p[k] > lo[k] && p[k] < hi[k])) return EnvelopeNone;
            }
            Vector3d[] v = { Mesh.GetVertex(poly[0]), Mesh.GetVertex(poly[1]), Mesh.GetVertex(poly[2]), Mesh.GetVertex(poly[3]) };
            int concaveAt;
            bool onPlane;
            int concave = ConcaveEnvelopeVertices(v, node_pos(e.Start), node_pos(e.End(F)), out concaveAt, out onPlane);
            if (onPlane || concave >= 2) return EnvelopeEdgeVertex;
            return concave == 0 ? EnvelopeAny : concaveAt;
        }

        // appends the polygon (in output orientation) as triangles; covered ones are recorded. forcedAt is the
        // case from envelope_case, with the diagonal given by a vertex id when forced.
        bool emit_quad(GridEdge e, int ci, int envelope, int[] poly, Vector3d[] hpoints, List<Vector3d> vertexMass, List<Vector3d> vertexPlane,
            List<Cell> vertexCell, List<Vector3d> vertexLast, List<int> vertexPatches, Cell cell)
        {
            if (envelope == EnvelopeNone)
                return append_quad(poly[0], poly[1], poly[2], poly[3]);
            int before = Mesh.MaxTriangleID;
            if (envelope == EnvelopeAny) {
                if (append_quad(poly[0], poly[1], poly[2], poly[3]) == false)
                    return false;
                mark_covered(before);
                return true;
            }
            if (envelope != EnvelopeEdgeVertex) {
                // the vertex the diagonal must pass through (by id: the orientation swap kept the diagonals)
                int j = Array.IndexOf(poly, forcedVertex);
                if (try_split(poly[j], poly[(j + 1) % 4], poly[(j + 2) % 4], poly[(j + 3) % 4])) {
                    mark_covered(before);
                    ForcedDiagonals++;
                    return true;
                }
            }
            // edge vertex: on the grid edge (the coordinates across the edge are the nodes', so it is exactly on
            // the segment), at the surface point along it, strictly between the end nodes
            Vector3d ve;
            if (edge_point(e, edge_surface_t(e, hpoints[ci], genNormals != null ? genNormals[ci] : Vector3d.Zero), out ve) == false)
                return append_quad(poly[0], poly[1], poly[2], poly[3]);   // (the edge is too short to split in double)
            int vid = Mesh.AppendVertex(ve);
            if (certificate != null) certificate.EdgeVertex(vid, e);
            // (per-vertex lists are indexed by vertex id; a rolled back edge vertex can leave its id free for reuse)
            while (vertexMass.Count <= vid) {
                vertexMass.Add(ve); vertexPlane.Add(Vector3d.Zero); vertexCell.Add(cell); vertexLast.Add(ve); vertexPatches.Add(0);
            }
            vertexMass[vid] = ve; vertexPlane[vid] = Vector3d.Zero; vertexCell[vid] = cell; vertexLast[vid] = ve; vertexPatches[vid] = 0;
            int[] tris = new int[4];
            for (int i = 0; i < 4; ++i) {
                tris[i] = Mesh.AppendTriangle(poly[i], poly[(i + 1) % 4], vid);
                if (tris[i] < 0) {
                    for (int k = 0; k < i; ++k) Mesh.RemoveTriangle(tris[k], false, false);
                    Mesh.RemoveVertex(vid, false, false);
                    return append_quad(poly[0], poly[1], poly[2], poly[3]);
                }
            }
            mark_covered(before);
            EdgeVertices++;
            edgeVertexIds.Add(vid);
            return true;
        }
        int forcedVertex;

        // where along e (its axis coordinate) the surface crosses it: the edge line cut with the tangent plane of
        // the Hermite data (exact for a planar surface; the Hermite point can lie off the edge, eg projected onto
        // an input mesh), or the Hermite point's coordinate if the plane is nearly parallel to the edge
        double edge_surface_t(GridEdge e, Vector3d hp, Vector3d hn)
        {
            Vector3d a = node_pos(e.Start);
            if (Math.Abs(hn[e.Axis]) > 0.1 * hn.Length) {
                double t = a[e.Axis] + hn.Dot(hp - a) / hn[e.Axis];
                if (double.IsNaN(t) == false && double.IsInfinity(t) == false) return t;
            }
            return hp[e.Axis];
        }

        // a point on the grid edge e: the coordinates across it are the nodes' (exactly on the segment), along it t
        // clamped to the edge shrunk by the cell margin (the midpoint if t is not finite); false if that is not
        // strictly inside the edge
        bool edge_point(GridEdge e, double t, out Vector3d p)
        {
            Vector3d a = node_pos(e.Start), b = node_pos(e.End(F));
            p = a;
            double lo = a[e.Axis], hi = b[e.Axis];
            double margin = Math.Max(QEFCellMargin, 0.01) * (hi - lo);
            p[e.Axis] = double.IsNaN(t) || double.IsInfinity(t) ? 0.5 * (lo + hi) : MathUtil.Clamp(t, lo + margin, hi - margin);
            if (!(p[e.Axis] > lo && p[e.Axis] < hi))
                p[e.Axis] = 0.5 * (lo + hi);
            return p[e.Axis] > lo && p[e.Axis] < hi;
        }

        // ---- the topology certificate (docs/design/CONTOURING_TOPOLOGY.md, Theorem 2) ----

        /// <summary>
        /// (WindingContouring's topology certificate) record during Generate what Theorem 2 needs of the contour: off by
        /// default, no effect on the result
        /// </summary>
        internal bool RecordCertificateData;
        CertificateRecord certificate;

        /// <summary> what a recorded run was: its grid and its inside rule, as they were when the mesh was made </summary>
        internal struct CertificateRunInfo
        {
            /// <summary> a dense grid (no CandidateCells, hence no refinement: one cell size) </summary>
            public bool Dense;
            public double IsoValue;
            public bool InsideIsLess;
            /// <summary> node n is at Origin + CellSize * n (CellSize is the fine cell size) </summary>
            public Vector3d Origin;
            public double CellSize;
            /// <summary> nodes per axis of a dense grid; zero for a sparse run </summary>
            public Vector3i Corners;
        }
        /// <summary>
        /// Set when a Generate with RecordCertificateData has run through the mesh side of the certificate, null
        /// otherwise (no run yet, a run without the record, a cancelled run, or FindCrossings called again since; a
        /// simplified run happens only on an instance without the record and without samples, where this is null
        /// already): a certificate that reads this contour later checks it, and that the public fields still say
        /// what they said then.
        /// </summary>
        internal CertificateRunInfo? CertificateRun;
        /// test seam (the thread that calls Generate): true makes the face vertex asked for fail (as if none could be placed)
        [ThreadStatic] internal static Func<bool> FailFaceVertexForTests;
        /// (tests) the mesh side of the certificate again, on the mesh as it is now (eg after a test moved a vertex)
        internal void CheckCertificateMeshSideForTests() { if (certificate != null) certificate.Finish(this); }

        /// <summary>
        /// The mesh side of the certificate after Generate (RecordCertificateData): the cells where the contour is not
        /// known to be what Theorem 2 proves, as (min node, size): around a polygon of a kind the proof does not cover (at a
        /// refinement transition without face vertices, fact (ii); a face vertex that could not be placed, where facts (i)
        /// and (iii) fail; a fan without its edge vertex; a polygon left out of the grid), and around a face vertex outside
        /// its face (H1). And whether the whole contour
        /// fails: a vertex not strictly inside its cell or edge (H1), a triangle of no area or a left-out polygon (H2),
        /// self-intersections (H3), transition errors.
        /// </summary>
        internal bool CertificateMeshFails { get { return CertificateMeshFailures != MeshFailures.None; } }
        /// <summary> why the whole contour fails the mesh side (flags) </summary>
        [Flags] internal enum MeshFailures { None = 0, VertexPlacement = 1, NoArea = 2, LeftOut = 4, SelfIntersections = 8, Transitions = 16 }
        internal MeshFailures CertificateMeshFailures;
        internal List<KeyValuePair<Vector3i, int>> CertificateMeshCells = new List<KeyValuePair<Vector3i, int>>();

        /// <summary> the cells of the last Generate (min node in fine units, size in nodes), sorted </summary>
        internal List<KeyValuePair<Vector3i, int>> ContourCells()
        {
            var keys = new List<long>(lastCellKeys);
            var list = new List<KeyValuePair<Vector3i, int>>(keys.Count);
            foreach (long k in keys) {
                Cell c = lastCells[k];
                list.Add(new KeyValuePair<Vector3i, int>(c.Min, cell_size(c)));
            }
            return list;
        }
        long[] lastCellKeys = new long[0];
        Dictionary<long, Cell> lastCells = new Dictionary<long, Cell>(EdgeKeyComparer.Instance);

        /// <summary> (tests) the cell vertices (one per patch) of the last Generate's mesh, per cell (min node, size in nodes) </summary>
        internal Dictionary<(Vector3i, int), int> CellVertexCountsForTests()
        {
            var d = new Dictionary<(Vector3i, int), int>();
            foreach (int v in Mesh.VertexIndices()) {
                if (genPatches[v] < 1) continue;
                var key = (genCell[v].Min, cell_size(genCell[v]));
                int c;
                d.TryGetValue(key, out c);
                d[key] = c + 1;
            }
            return d;
        }

        /// <summary> (tests) the size (in fine nodes) of the cell of a vertex of the last Generate's mesh </summary>
        internal int VertexCellSize(int vid) { return cell_size(genCell[vid]); }

        /// <summary> (tests) the number of crossed grid edges of the last Generate </summary>
        internal int CrossingCount { get { return crossings == null ? 0 : crossings.Count; } }

        /// <summary> is the coarse cell (coarse grid coordinates) refined (SetRefinement) </summary>
        internal bool IsRefinedCell(Vector3i coarseCell) { return is_refined(coarseCell); }

        /// <summary> the two-level grid of the last Generate, its pattern and its face rule, for the certificate </summary>
        internal CertificateGrid ContourGrid() { return new ContourCertificateGrid(this); }

        sealed class ContourCertificateGrid : CertificateGrid
        {
            readonly DualContouring dc;
            public ContourCertificateGrid(DualContouring dc) { this.dc = dc; }
            public override double Coord(int axis, int i) { return dc.origin[axis] + dc.h * i; }
            public override int BinSize { get { return dc.F; } }
            public override void CellFaces(Vector3i min, int size, List<GridFace> faces)
            {
                int F = dc.F;
                for (int a = 0; a < 3; ++a)
                    for (int side = 0; side < 2; ++side) {
                        Vector3i fmin = min; fmin[a] += side * size;
                        bool split = false;
                        if (size == F && F > 1) {
                            // a coarse cell's side next to a refined cell: the fine faces it is made of
                            Vector3i nb = fdiv(min, F); nb[a] += side == 0 ? -1 : 1;
                            split = dc.is_refined(nb);
                        }
                        if (!split) { faces.Add(new GridFace(fmin, a, size)); continue; }
                        int u = (a + 1) % 3, v = (a + 2) % 3;
                        for (int j = 0; j < F; ++j)
                            for (int i = 0; i < F; ++i)
                                faces.Add(new GridFace(fmin + axis_vec(u, i) + axis_vec(v, j), a, 1));
                    }
            }
            public override void FaceEdges(GridFace f, List<GridSegment> edges)
            {
                int F = dc.F;
                for (int k = 0; k < 4; ++k) {
                    Vector3i c0 = f.Corner(k), c1 = f.Corner((k + 1) % 4), d = c1 - c0;
                    int axis = d.x != 0 ? 0 : d.y != 0 ? 1 : 2;
                    Vector3i start = d[axis] > 0 ? c0 : c1;
                    // a coarse face's side next to a refined cell: the fine edges it is made of (as cell_edges)
                    if (f.Size == F && F > 1 && dc.is_subdivided_edge(fdiv(start, F), axis))
                        for (int t = 0; t < F; ++t) edges.Add(new GridSegment(start + axis_vec(axis, t), axis, 1));
                    else
                        edges.Add(new GridSegment(start, axis, f.Size));
                }
            }
            public override bool Crossed(GridSegment e)
            {
                return dc.crossingIndex.ContainsKey(dc.edge_key(new GridEdge(e.Start, e.Axis, e.Length == dc.F)));
            }
            public override bool NodeInside(Vector3i n) { return dc.is_inside(dc.node_value(n)); }
        }

        sealed class CertificateRecord
        {
            public readonly HashSet<long> Refused = new HashSet<long>(EdgeKeyComparer.Instance);
            public readonly Dictionary<long, Cell> RefusedCells = new Dictionary<long, Cell>(EdgeKeyComparer.Instance);
            // per face vertex its face, per edge vertex its grid edge
            readonly Dictionary<int, FaceVertexRecord> faceVertices = new Dictionary<int, FaceVertexRecord>();
            readonly Dictionary<int, GridEdge> edgeVertices = new Dictionary<int, GridEdge>();
            class FaceVertexRecord { public Vector3i Min; public int Normal, Size; }

            public void Refuse(Cell c) { long k = cell_key(c); if (Refused.Add(k)) RefusedCells[k] = c; }
            // a vertex that breaks H1 moves every polygon of its cell's edges: the whole contour is refused
            public MeshFailures Fails;
            // the cells around the four edges of a face (every polygon that crosses the face is one of those edges')
            public void RefuseAroundFace(Vector3i fmin, int normal, int size, DualContouring dc)
            {
                GridFace f = new GridFace(fmin, normal, size);
                for (int k = 0; k < 4; ++k) {
                    Vector3i c0 = f.Corner(k), c1 = f.Corner((k + 1) % 4), d = c1 - c0;
                    int axis = d.x != 0 ? 0 : d.y != 0 ? 1 : 2;
                    GridEdge e = new GridEdge(d[axis] > 0 ? c0 : c1, axis, size == dc.F);
                    for (int q = 0; q < 4; ++q) { Cell c; if (dc.quadrant_cell(e, q, out c)) Refuse(c); }
                }
            }
            public void Refuse(Cell[] cells, DualContouring dc) { foreach (Cell c in cells) Refuse(c); }

            public void FaceVertex(int vid, Vector3i fmin, int normal, int size, Cell A, Cell B)
            {
                if (vid < 0) return;     // (no face vertex could be placed: the polygons that asked are refused in Fan)
                faceVertices[vid] = new FaceVertexRecord() { Min = fmin, Normal = normal, Size = size };
            }
            public void EdgeVertex(int vid, GridEdge e) { edgeVertices[vid] = e; }

            public void Fan(GridEdge e, int ci, List<int> cycle, Cell[] cells, bool onEdge, List<CycleFace> faces, DualContouring dc)
            {
                // a fan around its edge vertex (Theorem 2, face vertices). Facts (i) and (iii) hold by construction: every
                // polygon through a face asks face_vertex with the same two cells, whose decision (dual or a vertex) depends
                // only on the face and the cells' patch counts, and a face vertex is keyed by the face and its segment, so
                // the two polygons of a segment share it and no other polygon uses it. They fail where no face vertex could
                // be placed (refused here), and fact (ii) where a transition polygon got no face vertex at all (refused in
                // Generate: it is not a fan then). A fan
                // without its edge vertex (the edge too short in double) is not covered either.
                if (!onEdge) { Refuse(cells, dc); return; }
                // (a face between cells of two sizes always asks for a face vertex: face_vertex never calls it dual)
                foreach (CycleFace cf in faces)
                    if (cf.Vertex == FaceVertexFailed) { Refuse(cells, dc); return; }
            }

            public void Finish(DualContouring dc)
            {
                DMesh3 mesh = dc.Mesh;
                Fails = MeshFailures.None;
                // H1 for a face vertex: in the face's plane, strictly inside the face (else the cells around the face's edges,
                // whose polygons are the fans through it)
                foreach (var kv in faceVertices) {
                    FaceVertexRecord r = kv.Value;
                    if (!mesh.IsVertex(kv.Key)) continue;
                    Vector3d p = mesh.GetVertex(kv.Key);
                    int a1 = (r.Normal + 1) % 3, a2 = (r.Normal + 2) % 3;
                    Vector3d lo = dc.node_pos(r.Min), hi = dc.node_pos(r.Min + axis_vec(a1, r.Size) + axis_vec(a2, r.Size));
                    if (!(p[r.Normal] == lo[r.Normal] && p[a1] > lo[a1] && p[a1] < hi[a1] && p[a2] > lo[a2] && p[a2] < hi[a2]))
                        RefuseAroundFace(r.Min, r.Normal, r.Size, dc);
                }
                // H1 for an edge vertex: on its grid edge, strictly between the end nodes
                foreach (var kv in edgeVertices) {
                    if (!mesh.IsVertex(kv.Key)) continue;
                    GridEdge e = kv.Value;
                    Vector3d p = mesh.GetVertex(kv.Key), a = dc.node_pos(e.Start), b = dc.node_pos(e.End(dc.F));
                    int u = (e.Axis + 1) % 3, v = (e.Axis + 2) % 3;
                    if (!(p[u] == a[u] && p[v] == a[v] && p[e.Axis] > a[e.Axis] && p[e.Axis] < b[e.Axis])) Fails |= MeshFailures.VertexPlacement;
                }
                // H1 for a cell vertex: strictly inside its cell
                foreach (int v in mesh.VertexIndices()) {
                    if (dc.genPatches[v] < 1) continue;
                    if (!dc.strictly_in_cell(v, dc.genCell[v])) Fails |= MeshFailures.VertexPlacement;
                }
                // H2: no triangle of no area (refused at its cell vertices' cells)
                foreach (int t in mesh.TriangleIndices()) {
                    Index3i tv = mesh.GetTriangle(t);
                    var T = new Triangle3d(mesh.GetVertex(tv.a), mesh.GetVertex(tv.b), mesh.GetVertex(tv.c));
                    if (ExactTriangleIntersection.IsDegenerate(ref T)) Fails |= MeshFailures.NoArea;
                }
                // H2 (no polygon left out), H3 (no self-intersections), the transitions: of the whole contour
                if (dc.NonManifoldTriangles > 0) Fails |= MeshFailures.LeftOut;
                if (dc.TransitionErrors > 0) Fails |= MeshFailures.Transitions;
                if (!dc.SelfIntersectionFree) Fails |= MeshFailures.SelfIntersections;
                dc.CertificateMeshFailures = Fails;
                var keys = new List<long>(Refused);
                keys.Sort();
                dc.CertificateMeshCells = new List<KeyValuePair<Vector3i, int>>(keys.Count);
                foreach (long k in keys) dc.CertificateMeshCells.Add(new KeyValuePair<Vector3i, int>(RefusedCells[k].Min, dc.cell_size(RefusedCells[k])));
            }
        }

        // ---- face vertices (option B of docs/design/DC_INTERSECTION_FREE.md) ----
        List<Vector3d> genMass, genPlane, genLast;
        List<Cell> genCell;
        internal List<int> genPatches;
        Dictionary<EdgeKey, int> crossingIndex;
        Vector3d[] genPoints, genNormals;
        // per (face, segment): the face vertex, or -1 if none could be placed (the face then stays dual)
        Dictionary<EdgeKey, int> faceVertices = new Dictionary<EdgeKey, int>();
        /// <summary>
        /// face vertices of the last Generate(): on faces between cells of different size (refinement transitions)
        /// and on ambiguous faces between two single-patch cells, where the dual quads would leave out a
        /// non-manifold quad. With an edge vertex on the grid edge, their polygons become fans whose triangles stay
        /// inside one cell each (Ju and Udeshi 2006)
        /// </summary>
        public int FaceVertices;
        /// <summary>
        /// face vertices not placed at the in-face QEF point of their segment (it was outside the region that keeps
        /// the fans of the face apart, or the Hermite data was missing): the sharpness there is not kept
        /// </summary>
        public int ClampedFaceVertices;

        internal HashSet<int> faceVertexIds = new HashSet<int>();
        /// test seam (the thread that calls Generate): skip the self-intersection repair, for tests that need a
        /// contour that still intersects (eg the not-clean paths of MeshRobustRepair)
        [ThreadStatic] internal static bool SkipResolveForTests;

        int append_aux_vertex(Vector3d p, Cell cell)
        {
            int vid = Mesh.AppendVertex(p);
            while (genMass.Count <= vid) {
                genMass.Add(p); genPlane.Add(Vector3d.Zero); genCell.Add(cell); genLast.Add(p); genPatches.Add(0);
            }
            genMass[vid] = p; genPlane[vid] = Vector3d.Zero; genCell[vid] = cell; genLast[vid] = p; genPatches[vid] = 0;
            return vid;
        }

        // the face between the consecutive cells A and B around e: the face of the smaller cell (it lies in the
        // other's face), as its min corner, normal axis and size
        bool shared_face(Cell A, Cell B, GridEdge e, out Vector3i fmin, out int normal, out int fsize)
        {
            int sa = cell_size(A), sb = cell_size(B);
            Cell small = sa <= sb ? A : B;
            fsize = Math.Min(sa, sb);
            fmin = small.Min;
            normal = -1;
            for (int k = 0; k < 3; ++k) {
                if (k == e.Axis) continue;
                if (A.Min[k] + sa == B.Min[k]) { normal = k; fmin[k] = B.Min[k]; break; }
                if (B.Min[k] + sb == A.Min[k]) { normal = k; fmin[k] = A.Min[k]; break; }
            }
            return normal >= 0;
        }

        // the cycle of vertices around e (counter-clockwise around +axis): the cell vertices, each once, with the
        // face vertex between two cells where their face needs one. null if no face needs one (a plain dual
        // polygon). covered: every cell vertex has one patch and is strictly inside its cell, so each fan triangle
        // lies in its tetrahedron (cell vertex, face point, e) inside one cell (or Wang's (v_p, v_q, e) for a
        // dual face)
        List<int> polygon_cycle(GridEdge e, int[] poly, Cell[] cells, out bool covered)
        {
            covered = true;
            lastCycleFailed = false;
            // fast path (no allocation): most polygons need no face vertex
            bool any = false;
            for (int q = 0; q < 4 && !any; ++q) {
                Cell A = cells[q], B = cells[(q + 1) % 4];
                if (cell_key(A) != cell_key(B) && face_may_need_vertex(e, A, B, poly[q], poly[(q + 1) % 4]))
                    any = true;
            }
            if (!any)
                return null;
            // the distinct cells around e in order (a coarse cell can fill two neighbouring quadrants)
            var cq = new List<int>(4);
            for (int q = 0; q < 4; ++q)
                if (cq.Count == 0 || cell_key(cells[cq[cq.Count - 1]]) != cell_key(cells[q]))
                    cq.Add(q);
            if (cq.Count > 1 && cell_key(cells[cq[cq.Count - 1]]) == cell_key(cells[cq[0]]))
                cq.RemoveAt(cq.Count - 1);
            if (cq.Count < 2)
                return null;
            var cycle = new List<int>(8);
            bool anyFace = false;
            lastCycleFaces.Clear();
            for (int i = 0; i < cq.Count; ++i) {
                int qa = cq[i], qb = cq[(i + 1) % cq.Count];
                cycle.Add(poly[qa]);
                if (genPatches[poly[qa]] != 1 || strictly_in_cell(poly[qa], cells[qa]) == false) covered = false;
                int fv = face_vertex(e, cells[qa], cells[qb], poly[qa], poly[qb]);
                if (fv >= 0) { cycle.Add(fv); anyFace = true; }
                else if (fv == FaceVertexFailed) { covered = false; lastCycleFailed = true; }
                lastCycleFaces.Add(new CycleFace() { A = cells[qa], B = cells[qb], Vertex = fv });
            }
            return anyFace ? cycle : null;
        }
        const int FaceDual = -1, FaceVertexFailed = -2;
        // the faces between consecutive cells of the last polygon_cycle, and whether the last emit_fan had its edge vertex
        struct CycleFace { public Cell A, B; public int Vertex; }
        readonly List<CycleFace> lastCycleFaces = new List<CycleFace>();
        bool lastFanOnEdge, lastCycleFailed;

        // the crossing on the grid edge between two face corners: the edge itself, or one of its fine sub-edges
        // (a coarse edge subdivided between refined and unrefined cells)
        bool face_edge_crossing(Vector3i c0, Vector3i c1, out int ci)
        {
            Vector3i d = c1 - c0;
            int axis = d.x != 0 ? 0 : d.y != 0 ? 1 : 2;
            Vector3i start = d[axis] > 0 ? c0 : c1;
            int len = Math.Abs(d[axis]);
            if (len == F && F > 1 && crossingIndex.TryGetValue(edge_key(new GridEdge(start, axis, true)), out ci)) return true;
            for (int k = 0; k < len; ++k)
                if (crossingIndex.TryGetValue(edge_key(new GridEdge(start + axis_vec(axis, k), axis, false)), out ci)) return true;
            ci = -1;
            return false;
        }
        // is the grid node n on the axis-parallel segment from a to b
        static bool on_segment(Vector3i n, Vector3i a, Vector3i b)
        {
            for (int k = 0; k < 3; ++k)
                if (n[k] < Math.Min(a[k], b[k]) || n[k] > Math.Max(a[k], b[k])) return false;
            return true;
        }

        // false if the face between A and B around e is certainly dual (the same size, and a multi-patch cell or
        // not ambiguous); e's end nodes have different signs, so the face is ambiguous only if the two corners
        // across it continue the alternation
        bool face_may_need_vertex(GridEdge e, Cell A, Cell B, int vA, int vB)
        {
            int sa = cell_size(A), sb = cell_size(B);
            if (sa != sb) return true;
            if (genPatches[vA] != 1 || genPatches[vB] != 1) return false;
            if ((e.Coarse ? F : 1) != sa) return true;     // a fine edge on a coarse face: the full test
            // the in-plane axis across the face from e: the one along which A and B are not separated
            int w = -1;
            for (int k = 0; k < 3; ++k) {
                if (k == e.Axis) continue;
                if (A.Min[k] == B.Min[k]) { w = k; break; }
            }
            if (w < 0) return true;
            int d = (A.Min[w] < e.Start[w]) ? -sa : sa;
            Vector3i s0 = e.Start, s1 = e.End(F), t1 = s1, t0 = s0;
            t1[w] += d; t0[w] += d;
            bool i1 = is_inside(node_value(s1)), j1 = is_inside(node_value(t1)), j0 = is_inside(node_value(t0)), i0 = is_inside(node_value(s0));
            return i1 != j1 && j1 != j0 && j0 != i0;
        }

        bool strictly_in_cell(int vid, Cell c)
        {
            Vector3d lo = node_pos(c.Min), hi = node_pos(c.Min + cell_size(c) * Vector3i.One);
            Vector3d p = Mesh.GetVertex(vid);
            for (int k = 0; k < 3; ++k)
                if (!(p[k] > lo[k] && p[k] < hi[k])) return false;
            return true;
        }

        // the face vertex of the segment of e on the face between A and B, or -1 if the face is dual (two cells
        // of one size with one patch each, a face that is not ambiguous) or no face vertex could be placed
        int face_vertex(GridEdge e, Cell A, Cell B, int vA, int vB)
        {
            Vector3i fmin; int normal, fsize;
            if (shared_face(A, B, e, out fmin, out normal, out fsize) == false)
                return FaceVertexFailed;
            int a1 = (normal + 1) % 3, a2 = (normal + 2) % 3;
            Vector3i[] corner = { fmin, fmin + axis_vec(a1, fsize), fmin + axis_vec(a1, fsize) + axis_vec(a2, fsize), fmin + axis_vec(a2, fsize) };
            bool[] inside = new bool[4];
            int changes = 0;
            for (int i = 0; i < 4; ++i) inside[i] = is_inside(node_value(corner[i]));
            for (int i = 0; i < 4; ++i) if (inside[i] != inside[(i + 1) % 4]) changes++;
            bool ambiguous = changes == 4;
            // a face vertex where the dual polygons cannot stay manifold (an ambiguous face between two single-patch
            // cells: both segments would join the same two vertices) or cannot be covered (cells of different
            // size). Not next to multi-patch cells: they already have a vertex per segment, and face vertices
            // there cost sharpness (the in-face QEF point is often outside the allowed region) for no guarantee,
            // since the fans of different patches in one cell are checked anyway
            bool singleA = genPatches[vA] == 1, singleB = genPatches[vB] == 1;
            bool dual = cell_size(A) == cell_size(B) && (!ambiguous || !(singleA && singleB));
            if (dual)
                return FaceDual;
            // the segment of e: on an ambiguous face, each segment cuts off one inside corner (the face rule of
            // cell_patches: inside corners stay apart), the one at e's inside end
            int seg = 0;
            if (ambiguous) {
                // e is on the face edge from corner i to i+1 (a fine edge on a subdivided coarse face edge, whose
                // signs are equivalent to the coarse ones, or the face edge itself): the segment is the one
                // around that face edge's inside corner
                seg = -1;
                for (int i = 0; i < 4 && seg < 0; ++i) {
                    int j = (i + 1) % 4;
                    if (on_segment(e.Start, corner[i], corner[j]) && on_segment(e.End(F), corner[i], corner[j]))
                        seg = inside[i] ? i : inside[j] ? j : -1;
                }
                if (seg < 0) return FaceVertexFailed;
            }
            EdgeKey key = new EdgeKey() { Node = node_key(fmin), Code = (normal * 2 + (fsize > 1 ? 1 : 0)) * 8 + seg };
            int vid;
            if (faceVertices.TryGetValue(key, out vid))
                return vid;
            Vector3d p;
            bool atQef = false;
            vid = (FailFaceVertexForTests == null || !FailFaceVertexForTests())
                && place_face_vertex(corner, inside, normal, ambiguous, seg, Mesh.GetVertex(vA), Mesh.GetVertex(vB), out p, out atQef)
                ? append_aux_vertex(p, A) : FaceVertexFailed;
            if (vid >= 0) { FaceVertices++; faceVertexIds.Add(vid); if (!atQef) ClampedFaceVertices++; }
            if (certificate != null) certificate.FaceVertex(vid, fmin, normal, fsize, A, B);
            faceVertices[key] = vid;
            return vid;
        }

        // strictly inside the face, and on an ambiguous face strictly on the side of its segment's corner of the
        // diagonal through the two neighbouring corners, so the fans of the two segments are disjoint: the point
        // where the segment pA-pB crosses the face (as dual contouring would place it) if that is allowed, else the
        // midpoint of the segment's two edge points, else the centroid of the allowed triangle / the face center
        bool place_face_vertex(Vector3i[] corner, bool[] inside, int normal, bool ambiguous, int seg, Vector3d pA, Vector3d pB, out Vector3d p, out bool atQef)
        {
            atQef = false;
            int a1 = (normal + 1) % 3, a2 = (normal + 2) % 3;
            Vector3d[] c = new Vector3d[4];
            for (int i = 0; i < 4; ++i) c[i] = node_pos(corner[i]);
            double plane = c[0][normal];
            Func<Vector3d, bool> allowed = (x) => {
                if (!(x[a1] > c[0][a1] && x[a1] < c[2][a1] && x[a2] > c[0][a2] && x[a2] < c[2][a2])) return false;
                if (!ambiguous) return true;
                Vector3d b = c[(seg + 1) % 4], d = c[(seg + 3) % 4];
                // ExactPredicates checks the range of AdaptivePredicates (Expansion.InRange) and falls back to the exact
                // integer kernels outside it, so the sign is right for every finite coordinate (issue #1589)
                Vector2d vb = new Vector2d(b[a1], b[a2]), vd = new Vector2d(d[a1], d[a2]);
                int sx = ExactPredicates.Orient2d(vb, vd, new Vector2d(x[a1], x[a2]));
                int sc = ExactPredicates.Orient2d(vb, vd, new Vector2d(c[seg][a1], c[seg][a2]));
                return sx != 0 && sx == sc;
            };
            // the segment's edges: around the corner seg (ambiguous), else the two edges with a sign change
            var segEdges = new List<int>(2);
            for (int i = 0; i < 4; ++i) {
                int j = (i + 1) % 4;
                if (inside[i] == inside[j]) continue;
                if (ambiguous && i != seg && j != seg) continue;
                segEdges.Add(i);
            }
            // 1. dual contouring in the face: the point of the face plane closest (least squares) to the tangent
            // lines of the Hermite data of the segment's edges, projected into the plane (on the surface at a
            // crease through the face)
            {
                var pts2 = new List<Vector2d>(2); var nrm2 = new List<Vector2d>(2);
                foreach (int i in segEdges) {
                    int ci;
                    if (face_edge_crossing(corner[i], corner[(i + 1) % 4], out ci) == false) continue;
                    Vector3d hp = genPoints[ci], hn = genNormals[ci];
                    Vector2d n2 = new Vector2d(hn[a1], hn[a2]);
                    if (n2.Length < 1e-6) continue;
                    pts2.Add(new Vector2d(hp[a1], hp[a2])); nrm2.Add(n2.Normalized);
                }
                if (pts2.Count == 2) {
                    Vector2d m = 0.5 * (pts2[0] + pts2[1]);
                    double det = nrm2[0].x * nrm2[1].y - nrm2[0].y * nrm2[1].x;
                    Vector2d x = m;
                    if (Math.Abs(det) > 0.1) {
                        // the two tangent lines meet: n_k . x = n_k . p_k
                        double r0 = nrm2[0].Dot(pts2[0] - m), r1 = nrm2[1].Dot(pts2[1] - m);
                        x = m + new Vector2d((r0 * nrm2[1].y - r1 * nrm2[0].y) / det, (nrm2[0].x * r1 - nrm2[1].x * r0) / det);
                    } else {
                        // nearly parallel: the mean line through the mass point
                        Vector2d n = (nrm2[0].Dot(nrm2[1]) >= 0 ? nrm2[0] + nrm2[1] : nrm2[0] - nrm2[1]).Normalized;
                        x = m + (0.5 * (n.Dot(pts2[0] - m) + n.Dot(pts2[1] - m))) * n;
                    }
                    p = Vector3d.Zero;
                    p[normal] = plane; p[a1] = x.x; p[a2] = x.y;
                    if (allowed(p)) { atQef = true; return true; }
                    // the QEF point clamped into the face (shrunk by the cell margin); if that is still not
                    // allowed, the allowed point closest to it on the way to the mass point of the segment's
                    // surface points (bisection), so the vertex stays near the crease
                    Vector3d mp = Vector3d.Zero;
                    mp[normal] = plane; mp[a1] = m.x; mp[a2] = m.y;
                    double m1 = Math.Max(QEFCellMargin, 0.01) * (c[2][a1] - c[0][a1]), m2 = Math.Max(QEFCellMargin, 0.01) * (c[2][a2] - c[0][a2]);
                    Vector3d q = p;
                    q[a1] = MathUtil.Clamp(q[a1], c[0][a1] + m1, c[2][a1] - m1);
                    q[a2] = MathUtil.Clamp(q[a2], c[0][a2] + m2, c[2][a2] - m2);
                    if (allowed(q)) { p = q; return true; }
                    // on an ambiguous face: the QEF minimum on the diagonal that bounds the allowed triangle, moved
                    // into it by the cell margin (the constrained minimum lies on that boundary for a convex QEF)
                    if (ambiguous) {
                        Vector2d cs = new Vector2d(c[seg][a1], c[seg][a2]);
                        Vector2d b2 = new Vector2d(c[(seg + 1) % 4][a1], c[(seg + 1) % 4][a2]), d2 = new Vector2d(c[(seg + 3) % 4][a1], c[(seg + 3) % 4][a2]);
                        double w = Math.Max(QEFCellMargin, 0.01);
                        Vector2d P0 = b2 + w * (cs - 0.5 * (b2 + d2)), D = d2 - b2;
                        double num = 0, den = 0;
                        for (int k = 0; k < 2; ++k) {
                            double nd = nrm2[k].Dot(D);
                            num += nd * nrm2[k].Dot(P0 - pts2[k]);
                            den += nd * nd;
                        }
                        double t = den > 1e-20 * D.LengthSquared ? MathUtil.Clamp(-num / den, w, 1 - w) : 0.5;
                        Vector2d y = P0 + t * D;
                        Vector3d r = Vector3d.Zero;
                        r[normal] = plane; r[a1] = y.x; r[a2] = y.y;
                        if (allowed(r)) { p = r; return true; }
                    }
                    if (allowed(mp)) {
                        double lo = 0, hi = 1;   // q + t (mp - q): t = hi is allowed
                        for (int it = 0; it < 30; ++it) {
                            double mid = 0.5 * (lo + hi);
                            Vector3d r = Vector3d.Lerp(q, mp, mid);
                            r[normal] = plane;
                            if (allowed(r)) hi = mid; else lo = mid;
                        }
                        p = Vector3d.Lerp(q, mp, hi);
                        p[normal] = plane;
                        if (allowed(p)) return true;
                        p = mp;
                        return true;
                    }
                }
            }
            double da = pA[normal] - plane, db = pB[normal] - plane;
            if ((da < 0 && db > 0) || (da > 0 && db < 0)) {
                double t = da / (da - db);
                p = pA + t * (pB - pA);
                p[normal] = plane;
                if (allowed(p)) return true;
            }
            var pts = new List<Vector3d>(2);
            foreach (int i in segEdges) {
                int j = (i + 1) % 4;
                double fi = node_value(corner[i]), fj = node_value(corner[j]);
                double t = values_differ(fi, fj) ? MathUtil.Clamp((IsoValue - fi) / (fj - fi), 0.25, 0.75) : 0.5;
                pts.Add(Vector3d.Lerp(c[i], c[j], t));
            }
            if (pts.Count == 2) {
                p = 0.5 * (pts[0] + pts[1]);
                p[normal] = plane;
                if (allowed(p)) return true;
            }
            p = ambiguous ? (c[seg] + c[(seg + 1) % 4] + c[(seg + 3) % 4]) / 3 : 0.25 * (c[0] + c[1] + c[2] + c[3]);
            p[normal] = plane;
            return allowed(p);
        }

        // the cycle as a fan around an edge vertex on e (in output orientation); covered if the cycle is
        bool emit_fan(GridEdge e, int ci, List<int> cycle, bool covered, Vector3d[] hpoints, Cell cell)
        {
            if (is_inside(node_value(e.Start)) == false)
                cycle.Reverse();
            int before = Mesh.MaxTriangleID;
            Vector3d ve;
            int n = cycle.Count;
            var tris = new List<int>(n);
            int center;
            bool onEdge = edge_point(e, edge_surface_t(e, hpoints[ci], genNormals != null ? genNormals[ci] : Vector3d.Zero), out ve);
            lastFanOnEdge = onEdge;
            if (onEdge) {
                center = append_aux_vertex(ve, cell);
                if (certificate != null) certificate.EdgeVertex(center, e);
                for (int i = 0; i < n; ++i) {
                    int t = Mesh.AppendTriangle(cycle[i], cycle[(i + 1) % n], center);
                    if (t < 0) {
                        foreach (int r in tris) Mesh.RemoveTriangle(r, false, false);
                        Mesh.RemoveVertex(center, false, false);
                        NonManifoldTriangles += n;
                        return false;
                    }
                    tris.Add(t);
                }
                EdgeVertices++;
                edgeVertexIds.Add(center);
                if (covered) mark_covered(before);
                return true;
            }
            // (the edge too short to split in double) a fan from the first vertex, not covered
            for (int i = 1; i + 1 < n; ++i) {
                int t = Mesh.AppendTriangle(cycle[0], cycle[i], cycle[i + 1]);
                if (t < 0) {
                    foreach (int r in tris) Mesh.RemoveTriangle(r, false, false);
                    NonManifoldTriangles += n - 2;
                    return false;
                }
                tris.Add(t);
            }
            return true;
        }

        void mark_covered(int fromTid)
        {
            for (int t = fromTid; t < Mesh.MaxTriangleID; ++t)
                if (Mesh.IsTriangle(t)) coveredTriangles.Add(t);
        }

        bool append_quad(int v0, int v1, int v2, int v3)
        {
            Vector3d p0 = Mesh.GetVertex(v0), p1 = Mesh.GetVertex(v1), p2 = Mesh.GetVertex(v2), p3 = Mesh.GetVertex(v3);
            // the diagonal whose two triangles' normals agree best; a split with a degenerate triangle (eg three vertices on a
            // crease line, #800) loses against one without: its normal is rounding noise, and the triangle has no area. With both
            // splits degenerate (or neither) the agreement decides, as before
            bool degA = degenerate(p0, p1, p2) || degenerate(p0, p2, p3), degB = degenerate(p1, p2, p3) || degenerate(p1, p3, p0);
            // (ExactHermite = false keeps MathUtil.Normal, whose edge vectors below 2.2e-16 are zero: its output from before 2026-11)
            double splitA = ExactHermite ? triangle_normal(p0, p1, p2).Dot(triangle_normal(p0, p2, p3)) : MathUtil.Normal(p0, p1, p2).Dot(MathUtil.Normal(p0, p2, p3));
            double splitB = ExactHermite ? triangle_normal(p1, p2, p3).Dot(triangle_normal(p1, p3, p0)) : MathUtil.Normal(p1, p2, p3).Dot(MathUtil.Normal(p1, p3, p0));
            bool byAgreement = splitA >= splitB;
            bool preferA = (degA != degB) ? degB : byAgreement;
            if (try_split(preferA ? v0 : v1, preferA ? v1 : v2, preferA ? v2 : v3, preferA ? v3 : v0)) {
                if (preferA != byAgreement) DegenerateSplitsAvoided++;   // the rule changed the choice, and that split was taken
                return true;
            }
            if (try_split(preferA ? v1 : v0, preferA ? v2 : v1, preferA ? v3 : v2, preferA ? v0 : v3))
                return true;
            NonManifoldTriangles += 2;
            return false;
        }
        // area below 1e-12 times the squared longest edge (relative, so scale-free; the threshold of NotCleanReason, which is
        // relative to the bounding box, is coarser for every triangle smaller than the box)
        internal static bool degenerate(Vector3d a, Vector3d b, Vector3d c)
        {
            Vector3d ab = b - a, bc = c - b, ca = a - c;
            double lab = ab.LengthSquared, lbc = bc.LengthSquared, lca = ca.LengthSquared;
            Vector3d longest = lab >= lbc && lab >= lca ? ab : lbc >= lca ? bc : ca;
            return !cross_exceeds(ab, -ca, longest, 2e-12);
        }

        // |u x v| > factor * |r|^2, for vectors of any magnitude. The length of a cross product is a second power of the vectors, and the
        // comparison with |r|^2 a fourth power of their scale: it overflows to infinity above about 2^256 and underflows to zero below
        // about 2^-256 (a triangle of such edges was then never or always degenerate). Where |r|^2 is in 1e-100 .. 1e100 the squares
        // are the ones the unscaled test always took (same bits); otherwise the three vectors are scaled by the same power of two, which
        // is exact, and the comparison is the same one on numbers of order 1.
        internal static bool cross_exceeds(Vector3d u, Vector3d v, Vector3d r, double factor)
        {
            double r2 = r.LengthSquared;
            if (r2 > 1e-100 && r2 < 1e100)
                return u.Cross(v).Length > factor * r2;
            double m = Math.Max(Math.Max(Math.Abs(r.x), Math.Max(Math.Abs(r.y), Math.Abs(r.z))),
                Math.Max(Math.Max(Math.Abs(u.x), Math.Max(Math.Abs(u.y), Math.Abs(u.z))), Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)))));
            if (!(m > 0) || double.IsInfinity(m))
                return u.Cross(v).Length > factor * r2;
            int k = -exponent_of(m);
            Vector3d us = new Vector3d(ExactPoint3.ScaleB(u.x, k), ExactPoint3.ScaleB(u.y, k), ExactPoint3.ScaleB(u.z, k));
            Vector3d vs = new Vector3d(ExactPoint3.ScaleB(v.x, k), ExactPoint3.ScaleB(v.y, k), ExactPoint3.ScaleB(v.z, k));
            Vector3d rs = new Vector3d(ExactPoint3.ScaleB(r.x, k), ExactPoint3.ScaleB(r.y, k), ExactPoint3.ScaleB(r.z, k));
            return us.Cross(vs).Length > factor * rs.LengthSquared;
        }

        bool try_split(int a, int b, int c, int d)
        {
            int t0 = Mesh.AppendTriangle(a, b, c);
            if (t0 < 0)
                return false;
            int t1 = Mesh.AppendTriangle(a, c, d);
            if (t1 < 0) {
                Mesh.RemoveTriangle(t0, false, false);
                return false;
            }
            return true;
        }
    }
}
