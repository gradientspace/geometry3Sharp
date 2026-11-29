// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Diagnostics;
using g3;

namespace gs
{
    /// <summary>
    /// Volumetric boolean of two meshes: the winding numbers of the inputs are combined into one field
    /// (union = max, intersection = min, difference = min(wA, 1 - wB)) and its 0.5 iso-surface is extracted
    /// with dual contouring on an adaptive octree (see MeshWindingNumberSolidify).
    ///
    /// Works for any input - open meshes, triangle soups, self-intersecting or overlapping shells - and
    /// always gives a closed result. Hermite data comes from exact intersections of the grid edges with the
    /// input meshes, so faces and the sharp edges where the inputs intersect are reproduced; coplanar faces
    /// need no special handling.
    ///
    /// The result is a new mesh (the input triangulation and attributes are not kept), and features smaller
    /// than CellSize (thin walls, narrow gaps) are lost, and an empty Result is not an error here (the Intersection of disjoint solids is
    /// empty): Compute() is true with an empty Result also when the grid is too coarse for a thin overlap or a thin input (unlike
    /// MeshWindingNumberSolidify, whose empty result for a closed input with volume is false with ResultReason EmptyResult, #1831); a caller that
    /// expects a non-empty result checks Result.TriangleCount and uses a smaller CellSize. For exact booleans that keep the input geometry,
    /// use ExactMeshBoolean (mesh arrangement) instead. The inputs are not modified.
    ///
    /// Each input is read as its oriented copy (WindingContouring.OrientedCopy), which takes the nesting of closed shells by parity: a shell inside an
    /// odd number of others is a cavity, so an outward shell inside another (an insert in a housing) is reversed and hollow. ComponentsFlippedByNestingA
    /// and B count them per input; MinVolumeIoU refuses an input where that reading and the plain union of its shells differ (#1609). The judgement is per
    /// input (an input whose own two readings differ), not per result: the combined result of the operation is not compared with anything.
    /// The mirrored case is a limit of the parity reading: an insert in a housing with both shells inside-out (inward) is not seen, because only the housing is flagged by FindInvertedComponents (the count is 0, the reading is the hollow one and nothing is refused; the same limit as MeshRobustRepair, #1566).
    /// </summary>
    public class MeshWindingNumberBoolean
    {
        /// <summary> boolean operation; Difference is A minus B </summary>
        public enum Operations { Union = 0, Intersection = 1, Difference = 2 }

        /// <summary> input meshes (not modified) </summary>
        public DMesh3 MeshA, MeshB;
        /// <summary> the operation to compute </summary>
        public Operations Operation;

        /// <summary> grid cell size, in the units of the inputs at every scale. If zero, uses bounding box diagonal of both inputs / GridResolution; NaN or infinite: Compute fails </summary>
        public double CellSize = 0;
        /// <summary> number of cells along the bounding box diagonal (of both inputs), used if CellSize is zero </summary>
        public int GridResolution = 128;

        /// <summary> run MeshPostRepairCleanup on the result </summary>
        public bool CleanupResult = true;
        /// <summary> simplify the result as long as the error stays below about ReduceTolerance * CellSize (0 = off) </summary>
        public double ReduceTolerance = 0.05;
        /// <summary> accuracy of the fast winding number (DMeshAABBTree3.FWNBeta) </summary>
        public double FastWindingBeta = 1.5;

        /// <summary>
        /// If true, evaluate the exact ray-plus-boundary winding number (DMeshAABBTree3.WindingNumber) instead of
        /// FastWindingNumber. Faster and exact (zero dipole error) on closed meshes (including unwelded closed soups)
        /// and open meshes with small boundaries; FastWindingNumber remains faster on disconnected triangle soups.
        /// </summary>
        public bool UseExactWinding = false;


        /// <summary>
        /// If the result has hidden gaps or walls (gaps or material narrower than a cell, see
        /// DualContouring.HiddenGapF / HiddenWallF), the cell size is halved until the narrowest is about two
        /// cells wide (see WindingContouring.ContourRefined); at most this many halvings. Hidden gaps make the
        /// surfaces on both sides intersect, thin walls vanish or break up. With LocalRefinement only the
        /// cells around them are refined; otherwise each level roughly quadruples the work (the octree work
        /// scales with the surface). Adaptive (octree) mode only.
        /// </summary>
        public int MaxRefineLevels = 2;
        /// <summary>
        /// refine only for at least this many hidden gap / wall edges (fewer are reported in HiddenGapEdges /
        /// HiddenWallEdges)
        /// </summary>
        public int MinRefineEdges = 8;
        /// <summary>
        /// refine only the cells around hidden gaps / walls (the rest keeps the cell size, see
        /// WindingContouring.ContourRefined); false: refine the whole grid
        /// </summary>
        public bool LocalRefinement = true;

        /// <summary>
        /// Each input is its oriented copy (WindingContouring.OrientedCopy), which reads the nesting of closed shells by parity (#1609). If an input has
        /// outward shells inside others (ComponentsFlippedByNestingA / B above 0) and the solid of that reading differs in volume from the plain union of
        /// its shells (the nonzero winding number) by more than 1 - MinVolumeIoU, Compute() is false with ResultReason NestingAmbiguous; below that
        /// difference it only reports the counts. 0 or less: no refusal (the counts are still reported). Default 0.99, as MeshRobustRepair.MinVolumeIoU.
        /// An input without a nested outward shell is not affected. An input that the operation does not read (the other one is empty) is not checked.
        /// Above 1 every input with a nested outward shell is refused (no two readings have an IoU above 1); NaN is taken as "0 or less": no refusal.
        /// MeshA and MeshB the same instance: checked once
        /// </summary>
        public double MinVolumeIoU = 0.99;

        /// <summary> (tests) false: no nesting check at all (no counts, no refusal), what Compute() did before #1609 </summary>
        internal bool NestingCheck = true;
        /// <summary> (tests) the number of nesting checks of inputs the last Compute() ran (2 for two inputs, 1 if MeshA and MeshB are the same instance) </summary>
        internal int NestingChecksRun { get; private set; }

        /// <summary> the number of closed components of MeshA that its oriented copy reverses although they are outward by their own volume, in the last Compute(); see MinVolumeIoU </summary>
        public int ComponentsFlippedByNestingA { get; private set; }
        /// <summary> the same for MeshB </summary>
        public int ComponentsFlippedByNestingB { get; private set; }

        /// <summary> ResultReason of a Compute() that is false because an input has outward shells inside others that its oriented copy takes for cavities (see MinVolumeIoU) </summary>
        public const string NestingAmbiguous = "nesting ambiguous: inner shells taken as cavities";

        /// <summary> "" or NestingAmbiguous after the last Compute(); the other failures (see Compute()) leave it empty </summary>
        public string ResultReason { get; private set; } = "";

        /// <summary> return true to cancel; Compute() then returns false and Result is null (also when the cancel is first seen after the post-processing, #1818); it is polled until it returns true once, and that is remembered for the Compute(). A null CancelF counts as never cancelled (it used to throw a NullReferenceException) </summary>
        public Func<bool> CancelF = () => { return false; };

        // outputs
        /// <summary> the boolean result computed by Compute() (a new mesh; empty if the result is empty) </summary>
        public DMesh3 Result;
        public int NonManifoldTriangles;
        public int WindingEvaluations;
        /// <summary> hidden gap edges in the final result (0 = none), and the cell size it was computed with </summary>
        public int HiddenGapEdges;
        /// <summary> grid edges through material thinner than a cell in the final result (0 = none) </summary>
        public int HiddenWallEdges;
        /// <summary> some hidden gaps / walls of the final result (center, width), for diagnostics </summary>
        public List<KeyValuePair<Vector3d, double>> HiddenSamples = new List<KeyValuePair<Vector3d, double>>();
        /// <summary> hidden gap edges at each refinement level </summary>
        public List<int> GapEdgesPerLevel = new List<int>();
        /// <summary> finest cell size used (CellSize unless refined) </summary>
        public double UsedCellSize;
        /// <summary> local refinement: number of cells (of CellSize) refined, and the refinement factor (CellSize / UsedCellSize) </summary>
        public int RefinedCells, RefineFactor = 1;
        /// <summary> the milliseconds per phase of the last Compute(); "nesting" (#1609) only if the check found an outward shell inside another input shell </summary>
        public Dictionary<string, long> PhaseMilliseconds = new Dictionary<string, long>();


        public MeshWindingNumberBoolean(DMesh3 a, DMesh3 b, Operations op)
        {
            MeshA = a; MeshB = b; Operation = op;
        }


        /// <summary>
        /// Compute the boolean into Result. Outside an extent of [2^-32, 2^32] (of the triangles of both inputs) it runs on copies scaled by
        /// a power of two to an extent in [1, 2) and maps the result back (exact; CellSize and UsedCellSize stay in the units of the inputs), so
        /// a 2^k scaled input gives the scaled result at every size.
        /// </summary>
        /// <returns>
        /// false if both inputs are empty, CellSize is NaN or infinite, the cell size is not positive or too small
        /// for the octree, the nesting of an input is ambiguous (MinVolumeIoU, ResultReason NestingAmbiguous), the extent is outside the band and the scale is not exact (a used coordinate that would be subnormal after it,
        /// or above 1e300, or an extent that cannot be brought into the band, or a CellSize that does not exist in the scaled frame), or the
        /// computation was cancelled, with Result null (also after an earlier success);
        /// true otherwise (Result may be an empty mesh, eg an intersection with an empty input).
        /// </returns>
        public bool Compute()
        {
            // Outside an extent of [2^-32, 2^32] the computation runs on copies scaled by a power of two to an extent in [1, 2) (exact), as
            // MeshWindingNumberSolidify does: the winding-number field overflows (the extent to the 4th power: no surface was found from about
            // 1e79 to 1e103 and above 1e153, and Compute() succeeded with an empty mesh) and its float and absolute tolerances degrade below
            // about 1e-12. A 2^k scale then gives the unit-scale result times 2^k. Inside the band nothing changes.
            reset_outputs();      // (also if the scaled run below throws)
            double s = unit_scale();
            NormalizationScale = s;
            if (s == 0) {
                // the extent is outside the band, but the scale is not exact for these inputs (a used coordinate that would be subnormal
                // after it, one above 1e300): the field would overflow or degrade, so report it instead of an empty or wrong mesh
                return false;
            }
            if (s == 1 || MathUtil.IsFinite(CellSize) == false)
                return compute_unit();
            double scaledCell = CellSize > 0 ? CellSize * s : CellSize;
            if (CellSize > 0 && (!(scaledCell > 0) || double.IsInfinity(scaledCell))) {
                return false;           // a cell size that does not exist in the scaled frame (as a cell too small for the octree)
            }
            // (the same instance as both inputs stays one instance in the scaled copies, so that its nesting is checked once)
            bool same = ReferenceEquals(MeshA, MeshB);
            DMesh3 a = new DMesh3(MeshA), b = same ? a : new DMesh3(MeshB);
            MeshRepairMetrics.ScaleVertices(a, s);
            if (!same)
                MeshRepairMetrics.ScaleVertices(b, s);
            var inner = new MeshWindingNumberBoolean(a, b, Operation) {
                CellSize = scaledCell, GridResolution = GridResolution, CleanupResult = CleanupResult, ReduceTolerance = ReduceTolerance,
                FastWindingBeta = FastWindingBeta, UseExactWinding = UseExactWinding, MaxRefineLevels = MaxRefineLevels,
                MinRefineEdges = MinRefineEdges, LocalRefinement = LocalRefinement, CancelF = Cancelled, MinVolumeIoU = MinVolumeIoU, NestingCheck = NestingCheck
            };
            bool ok = inner.compute_unit();
            ComponentsFlippedByNestingA = inner.ComponentsFlippedByNestingA; ComponentsFlippedByNestingB = inner.ComponentsFlippedByNestingB;
            NestingChecksRun = inner.NestingChecksRun;
            ResultReason = inner.ResultReason;
            Result = inner.Result;
            if (Result != null)
                MeshRepairMetrics.ScaleVertices(Result, 1 / s);
            NonManifoldTriangles = inner.NonManifoldTriangles;
            WindingEvaluations = inner.WindingEvaluations;
            HiddenGapEdges = inner.HiddenGapEdges; HiddenWallEdges = inner.HiddenWallEdges;
            HiddenSamples = new List<KeyValuePair<Vector3d, double>>();
            foreach (var kv in inner.HiddenSamples)
                HiddenSamples.Add(new KeyValuePair<Vector3d, double>(kv.Key * (1 / s), kv.Value / s));
            GapEdgesPerLevel = inner.GapEdgesPerLevel;
            UsedCellSize = inner.UsedCellSize / s;
            RefinedCells = inner.RefinedCells; RefineFactor = inner.RefineFactor;
            PhaseMilliseconds = inner.PhaseMilliseconds;
            return ok;
        }

        // The power of two that brings the extent of both inputs' triangles to [1, 2) if it is outside [2^-32, 2^32], else 1; 0 if it
        // is outside but the scaling is not exact for a used vertex (a coordinate that would be subnormal after it) or a coordinate
        // would exceed 1e300.
        double unit_scale()
        {
            AxisAlignedBox3d box = AxisAlignedBox3d.Empty;
            if (MeshA.TriangleCount > 0) box.Contain(MeshRepairMetrics.TriangleBounds(MeshA));
            if (MeshB.TriangleCount > 0) box.Contain(MeshRepairMetrics.TriangleBounds(MeshB));
            double s = MeshRepairMetrics.unit_scale(box, -32, 32);
            if (s == 1)
                return 1;
            // (a scale is limited to 2^+-1023: an extent below 2^-1055 is not brought into the band)
            double scaledExtent = box.MaxDim * s;
            if (!(scaledExtent >= 2.3283064365386963e-10 && scaledExtent <= 4294967296.0))
                return 0;
            foreach (DMesh3 mesh in new DMesh3[] { MeshA, MeshB }) {
                foreach (int v in mesh.VertexIndices()) {
                    Vector3d p = mesh.GetVertex(v);
                    bool used = mesh.GetVtxEdgeCount(v) > 0;
                    for (int k = 0; k < 3; ++k) {
                        double x = Math.Abs(p[k]);
                        if (!(x * s <= 1e300))
                            return 0;
                        if (used && x != 0 && x * s < 2.2250738585072014e-308)
                            return 0;
                    }
                }
            }
            return s;
        }

        // CancelF read through a latch: true from the first time it was true until the next Compute() (a one-shot CancelF is consumed by whoever polls it first)
        bool cancelSeen;
        bool Cancelled()
        {
            if (cancelSeen == false && CancelF != null && CancelF())
                cancelSeen = true;
            return cancelSeen;
        }

        void reset_outputs()
        {
            cancelSeen = false;
            Result = null;      // set only on success, below
            UsedCellSize = 0;
            NonManifoldTriangles = 0;
            WindingEvaluations = 0;
            HiddenGapEdges = 0;
            HiddenWallEdges = 0;
            HiddenSamples = new List<KeyValuePair<Vector3d, double>>();
            GapEdgesPerLevel = new List<int>();
            RefinedCells = 0;
            RefineFactor = 1;
            PhaseMilliseconds.Clear();
            ComponentsFlippedByNestingA = ComponentsFlippedByNestingB = 0;
            NestingChecksRun = 0;
            ResultReason = "";
        }

        /// <summary> (tests) the power of two the last Compute() scaled the inputs by (1: it ran on them as they are; 0: it reported that the scale is not possible) </summary>
        internal double NormalizationScale { get; private set; } = 1;

        /// <summary> (tests) the computation itself, on the inputs as they are (what Compute() runs inside the band) </summary>
        internal bool ComputeUnscaled() { return compute_unit(); }

        bool compute_unit()
        {
            reset_outputs();
            // (checked here: a NaN would pass as "automatic" below, +infinity as a valid size)
            if (MathUtil.IsFinite(CellSize) == false)
                return false;
            if (MeshA.TriangleCount == 0 && MeshB.TriangleCount == 0)
                return false;
            // empty inputs do not count (their bounds would drag in the origin)
            AxisAlignedBox3d bounds = WindingNumberOctree.Bounds(new DMesh3[] { MeshA, MeshB });
            double cellSize = (CellSize > 0) ? CellSize : bounds.DiagonalLength / GridResolution;
            if (!(cellSize > 0) || WindingNumberOctree.RequiredDepth(bounds, cellSize) > WindingNumberOctree.MaxSupportedDepth)
                return false;

            timer.Restart();
            // an empty input has winding number 0 everywhere: A u 0 = A - 0 = A, 0 u B = B, the rest is empty
            DMesh3[] inputs = new DMesh3[] { MeshA, MeshB };
            Func<double[], double> combine = CombineF(Operation);
            bool emptyA = MeshA.TriangleCount == 0, emptyB = MeshB.TriangleCount == 0;
            if (emptyA || emptyB) {
                combine = null;
                if (emptyB && Operation != Operations.Intersection)
                    inputs = new DMesh3[] { MeshA };
                else if (emptyA && Operation == Operations.Union)
                    inputs = new DMesh3[] { MeshB };
                else {
                    Result = new DMesh3();
                    UsedCellSize = cellSize;
                    return true;
                }
            }
            // (#1609) outward shells inside others: the oriented copy of an input takes them for cavities
            bool ambiguous = false, nestedInput = false;
            DMesh3 checkedInput = null;
            int checkedNested = 0;
            foreach (DMesh3 input in NestingCheck ? inputs : new DMesh3[0]) {
                int nested;
                if (input == checkedInput)
                    nested = checkedNested;         // (the same instance as both inputs: its result is reused)
                else {
                    ++NestingChecksRun;
                    if (MeshRepairMetrics.NestingAmbiguous(input, MinVolumeIoU, out nested, Cancelled))
                        ambiguous = true;
                    checkedInput = input; checkedNested = nested;
                }
                if (nested > 0) nestedInput = true;
                if (input == MeshA) ComponentsFlippedByNestingA = nested;
                if (input == MeshB) ComponentsFlippedByNestingB = nested;
            }
            if (nestedInput)
                end_phase("nesting");
            else
                timer.Restart();        // (the check's time is not the next phase's: a real cavity runs the check with count 0)
            if (Cancelled())
                return false;
            if (ambiguous) {
                ResultReason = NestingAmbiguous;
                return false;
            }
            WindingContouring wc = new WindingContouring(inputs, combine, FastWindingBeta, UseExactWinding) {
                CancelF = Cancelled, LocalRefinement = LocalRefinement
            };
            DMesh3 contour = wc.ContourRefined(ref cellSize, MaxRefineLevels, MinRefineEdges);
            WindingEvaluations = wc.WindingEvaluations;
            NonManifoldTriangles = wc.NonManifoldTriangles;
            HiddenGapEdges = wc.HiddenGapEdges;
            HiddenWallEdges = wc.HiddenWallEdges;
            HiddenSamples = wc.HiddenSamples;
            GapEdgesPerLevel = new List<int>(wc.GapEdgesPerLevel);
            RefinedCells = wc.RefinedCells; RefineFactor = wc.RefineFactor;
            foreach (var kv in wc.PhaseMilliseconds) PhaseMilliseconds["contour." + kv.Key] = kv.Value;
            UsedCellSize = cellSize;
            end_phase("contour");
            if (Cancelled() || contour == null)
                return false;

            DMesh3 processed = WindingContouring.PostProcess(contour, CleanupResult, ReduceTolerance, cellSize, Cancelled, end_phase);
            // a cancel first seen during the post-processing skipped (part of) it: the mesh is not the result (#1818); the latch keeps a
            // cancel that CancelF reports once (and that the post-processing consumed) seen. Result is set after this last poll, so a
            // CancelF that throws there leaves no result either
            if (Cancelled())
                return false;
            Result = processed;
            return true;
        }


        /// <summary> the field combination for an operation, on the winding numbers (wA, wB) </summary>
        public static Func<double[], double> CombineF(Operations op)
        {
            switch (op) {
                case Operations.Union: return (w) => Math.Max(w[0], w[1]);
                case Operations.Intersection: return (w) => Math.Min(w[0], w[1]);
                default: return (w) => Math.Min(w[0], 1 - w[1]);
            }
        }


        Stopwatch timer = new Stopwatch();
        void end_phase(string name)
        {
            PhaseMilliseconds[name] = timer.ElapsedMilliseconds;
            timer.Restart();
        }
    }
}
