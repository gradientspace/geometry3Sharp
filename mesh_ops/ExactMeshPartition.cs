using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace g3
{
    /// <summary>
    /// Rule mapping each 3D arrangement cell's integer winding vector <c>w[0..N-1]</c> to a non-negative material ID
    /// (<c>0</c> = void/exterior, <c>&gt; 0</c> = solid material).
    /// </summary>
    public enum PartitionMaterialRule
    {
        /// <summary>Lowest input index <c>i</c> with <c>w[i] &gt; 0</c> maps to material ID <c>i + 1</c>, else <c>0</c> (void).</summary>
        LowestIndexWins = 0,
        /// <summary>Highest input index <c>i</c> with <c>w[i] &gt; 0</c> maps to material ID <c>i + 1</c>, else <c>0</c> (void).</summary>
        HighestIndexWins = 1,
        /// <summary>Each distinct non-zero occupancy tuple <c>(w[i] &gt; 0)</c> gets a deterministic material ID <c>1..K</c> in lexicographic order.</summary>
        ExactOccupancyMask = 2,
        /// <summary>Caller supplies <see cref="ExactMeshPartition.MaterialOf"/> (<c>0</c> = void, <c>&gt; 0</c> = material ID; <c>MaterialOf(0..0)</c> must return <c>0</c>).</summary>
        Custom = 3
    }

    /// <summary>
    /// Execution status of <see cref="ExactMeshPartition.Compute"/>.
    /// </summary>
    public enum PartitionStatus
    {
        /// <summary>Partition completed cleanly (or with non-strict rounding diagnostics when <see cref="ExactMeshPartition.StrictRounding"/> is false).</summary>
        Success = 0,
        /// <summary>Invalid inputs or configuration (null/empty inputs, non-finite vertex, invalid budget/tolerance, or invalid custom rule).</summary>
        InvalidInput = 1,
        /// <summary>One or more input meshes are not closed in the winding-number sense.</summary>
        OpenInput = 2,
        /// <summary>Initial status before <see cref="ExactMeshPartition.Compute"/> has been called.</summary>
        NotComputed = 3,
        /// <summary><see cref="ExactMeshPartition.StrictRounding"/> is true and global exact audit found remaining degeneracies, crossings, or unabsorbed shared-3 double faces.</summary>
        RoundingNotClean = 4,
        /// <summary>Exact arrangement piece count exceeded <see cref="ExactMeshPartition.MaxPieces"/>.</summary>
        BudgetExceeded = 5,
        /// <summary><see cref="ExactMeshPartition.Cancellation"/> was requested during computation.</summary>
        Cancelled = 6,
        /// <summary>Input has inconsistent triangle orientation under <see cref="ExactMeshBoolean.OrientationModes.Refuse"/> or a negative-volume non-embedded component under <see cref="ExactMeshBoolean.OrientationModes.ByNesting"/>.</summary>
        InconsistentOrientation = 7,
        /// <summary>Self-intersecting input has inconsistently oriented components under <see cref="ExactMeshBoolean.OrientationModes.ByNesting"/>.</summary>
        SelfIntersectingInconsistent = 8
    }

    /// <summary>
    /// Certified double enclosure <c>[Lo, Hi]</c> of an exact unrounded material volume, outward-rounded from
    /// interval arithmetic (<c>Lo &lt;= V_exact &lt;= Hi</c>). <see cref="Mid"/> and <see cref="HalfWidth"/> are
    /// uncertified double convenience helpers; callers needing certified bounds should read <see cref="Lo"/> and <see cref="Hi"/> directly.
    /// </summary>
    public readonly struct MaterialVolumeInterval
    {
        /// <summary>Certified lower bound of the exact unrounded material volume.</summary>
        public double Lo { get; }
        /// <summary>Certified upper bound of the exact unrounded material volume.</summary>
        public double Hi { get; }

        /// <summary>Creates a certified volume enclosure <c>[lo, hi]</c>.</summary>
        public MaterialVolumeInterval(double lo, double hi) { Lo = lo; Hi = hi; }

        /// <summary>Uncertified midpoint convenience helper (<c>0.5 * Lo + 0.5 * Hi</c>).</summary>
        public double Mid { get { return 0.5 * Lo + 0.5 * Hi; } }

        /// <summary>Uncertified half-width convenience helper (<c>0.5 * Hi - 0.5 * Lo</c>).</summary>
        public double HalfWidth { get { return 0.5 * Hi - 0.5 * Lo; } }
    }

    /// <summary>
    /// Self-contained 3D witness for an unresolvable <c>shared = 3</c> collapsed double face where two distinct
    /// interface sheets share all three rounded vertex IDs. Valid even when <see cref="ExactMeshPartition.StrictRounding"/>
    /// fails and <see cref="ExactMeshPartition.Complex"/> is null.
    /// </summary>
    public readonly struct SharedThreeWitness
    {
        /// <summary>First rounded vertex position of the colliding face.</summary>
        public Vector3d A { get; }
        /// <summary>Second rounded vertex position of the colliding face.</summary>
        public Vector3d B { get; }
        /// <summary>Third rounded vertex position of the colliding face.</summary>
        public Vector3d C { get; }
        /// <summary><c>(BackMaterial, FrontMaterial)</c> of the first colliding sheet.</summary>
        public Index2i SheetA { get; }
        /// <summary><c>(BackMaterial, FrontMaterial)</c> of the second colliding sheet.</summary>
        public Index2i SheetB { get; }

        /// <summary>Creates a <see cref="SharedThreeWitness"/> with rounded 3D vertex positions and colliding sheet keys.</summary>
        public SharedThreeWitness(Vector3d a, Vector3d b, Vector3d c, Index2i sheetA, Index2i sheetB)
        {
            A = a; B = b; C = c; SheetA = sheetA; SheetB = sheetB;
        }
    }

    /// <summary>
    /// Computes conformal multi-material cellular complexes from <c>N</c> closed solid meshes and a winding-vector
    /// material rule (Stage 3B / <c>docs/design/EXACT_MESH_PARTITION.md</c> §3). Exposes certified unrounded per-material
    /// volume enclosures (<see cref="ExactMaterialVolumes"/>), a conformal non-manifold <see cref="NTMesh3"/> complex
    /// (<see cref="Complex"/>), and closed 2-manifold per-material <see cref="DMesh3"/> extractions
    /// (<see cref="ExtractMaterial"/>) with bit-identical shared interfaces.
    /// </summary>
    public sealed class ExactMeshPartition
    {
        /// <summary>Input closed solid meshes.</summary>
        public IReadOnlyList<DMesh3> Inputs { get; }

        /// <summary>Material assignment rule mapping winding vectors to material IDs (default <see cref="PartitionMaterialRule.LowestIndexWins"/>).</summary>
        public PartitionMaterialRule Rule { get; set; } = PartitionMaterialRule.LowestIndexWins;

        /// <summary>Custom material callback required iff <see cref="Rule"/> is <see cref="PartitionMaterialRule.Custom"/>; must return <c>&gt;= 0</c> and <c>MaterialOf(0..0) == 0</c>.</summary>
        public Func<int[], int> MaterialOf { get; set; }

        /// <summary>Input orientation handling mode (default <see cref="ExactMeshBoolean.OrientationModes.Refuse"/>).</summary>
        public ExactMeshBoolean.OrientationModes Orientation { get; set; } = ExactMeshBoolean.OrientationModes.Refuse;

        /// <summary>Maximum allowed exact arrangement piece count (<c>0</c> = unlimited).</summary>
        public long MaxPieces { get; set; } = 0;

        /// <summary>When true (default), simplifies coplanar flat regions independently per interface sheet while preserving all junction curves.</summary>
        public bool SimplifyFlatRegions { get; set; } = true;

        /// <summary>Internal toggle matching <see cref="ExactMeshBoolean.RegionClipping"/>.</summary>
        internal bool RegionClipping { get; set; } = true;

        /// <summary>Internal toggle matching <see cref="ExactMeshBoolean.ArrangementLinearCoplanarPairs"/>.</summary>
        internal bool ArrangementLinearCoplanarPairs { get; set; } = false;

        /// <summary>
        /// When true (default), applies Sheet-Decomposed Coupled Rounding (Policy R2) to eliminate rounding degeneracies and crossings.
        /// Stage 1 (<see cref="MeshRoundingRepair"/>) supports coordinates in <c>[2^-200, 2^200]</c>; outside this range Stage 1
        /// does not run and <see cref="RoundingClean"/> is set to false. When <c>SafeRounding = false</c>, Stage 1 and its
        /// range gate are skipped while the exact global and orientation audits still run on the raw rounded vertices.
        /// </summary>
        public bool SafeRounding { get; set; } = true;

        /// <summary>
        /// When true, fails with <see cref="PartitionStatus.RoundingNotClean"/> and <see cref="Complex"/> = null if global exact audit
        /// finds any remaining degeneracy, crossing, inverted/zero-volume shell, out-of-range coordinate, or unabsorbed <c>shared = 3</c> double face.
        /// Default is false (matches <see cref="ExactMeshBoolean.StrictRounding"/>); callers requiring certified clean geometry should
        /// set <c>StrictRounding = true</c> or check <see cref="RoundingClean"/>.
        /// </summary>
        public bool StrictRounding { get; set; } = false;

        /// <summary>When true (default), absorbs sub-resolution defect cells (<c>shared = 3</c>, inverted shells, or when <see cref="SafeRounding"/> is true, remaining degenerate/crossing sheets) with certified exact thickness <c>&lt;= 4 * ulp(cellMaxAbs)</c>.</summary>
        public bool AbsorbThinCells { get; set; } = true;

        /// <summary>Maximum allowed rounding displacement as a fraction of each connected component's diagonal (default <c>1e-5</c>).</summary>
        public double RoundingMaxDisplacement { get; set; } = 1e-5;

        /// <summary>
        /// Optional deterministic counted work cap on Policy R2 candidate vertex evaluations per defect vertex per pass
        /// (<c>0</c> = unlimited, default; must be <c>&gt;= 0</c>). Never wall-clock timed; cap hits are reported in
        /// <see cref="Counts"/> under <c>"partition_r2_work_cap_hits"</c>, and total evaluated candidates under
        /// <c>"partition_r2_candidates"</c>.
        /// </summary>
        public int MaxRoundingCandidatesPerVertex { get; set; } = 0;

        /// <summary>When true, populates <see cref="ResultProvenance"/> aligned with <see cref="Complex"/> triangle IDs.</summary>
        public bool TrackFaceProvenance { get; set; } = false;

        /// <summary>Optional cancellation token observed during arrangement, classification, and rounding.</summary>
        public CancellationToken Cancellation { get; set; }

        /// <summary>Status of the last <see cref="Compute"/> call (initially <see cref="PartitionStatus.NotComputed"/>).</summary>
        public PartitionStatus Status { get; private set; } = PartitionStatus.NotComputed;

        /// <summary>Human-readable error message when <see cref="Status"/> is not <see cref="PartitionStatus.Success"/> (or when rounding failed in non-strict mode).</summary>
        public string Error { get; private set; }

        /// <summary>True when global exact audit found zero degeneracies, zero crossings, zero inverted/zero-volume shells, in-range Stage 1 repair, and zero unabsorbed <c>shared = 3</c> double faces.</summary>
        public bool RoundingClean { get; private set; }

        /// <summary>Sorted distinct non-zero material IDs present in the partition.</summary>
        public int[] MaterialIds { get; private set; } = new int[0];

        /// <summary>Cell IDs absorbed because a <c>shared = 3</c> face collapsed, a rounded shell inverted, or a sheet retained degenerate/crossing triangles and exact thickness was <c>&lt;= 4 * ulp(cellMaxAbs)</c>.</summary>
        public IReadOnlyList<int> AbsorbedCells { get; private set; } = new int[0];

        /// <summary>3D rounded-coordinate witnesses for unresolvable <c>shared = 3</c> double faces when <see cref="RoundingClean"/> is false.</summary>
        public IReadOnlyList<SharedThreeWitness> SharedThreeWitnesses { get; private set; } = new SharedThreeWitness[0];

        /// <summary>Diagnostic counts from the last <see cref="Compute"/> call.</summary>
        public Dictionary<string, long> Counts { get; private set; } = new Dictionary<string, long>();

        /// <summary>Phase wall times in milliseconds from the last <see cref="Compute"/> call.</summary>
        public Dictionary<string, long> PhaseMilliseconds { get; private set; } = new Dictionary<string, long>();

        /// <summary>Conformal non-manifold complex with one shared vertex per junction and sheet IDs stored in triangle groups.</summary>
        public NTMesh3 Complex { get; private set; }

        /// <summary>Per-<see cref="Complex"/> triangle ID material pair <c>(BackMaterial, FrontMaterial)</c> with <c>BackMaterial &gt; FrontMaterial &gt;= 0</c>.</summary>
        public Index2i[] InterfaceMaterials { get; private set; }

        /// <summary>Per-<see cref="Complex"/> triangle provenance when <see cref="TrackFaceProvenance"/> is true; null otherwise.</summary>
        public TriangleProvenance[] ResultProvenance { get; private set; }

        /// <summary>Certified outward-rounded exact unrounded material volume enclosures (recomputed if thin cells are absorbed).</summary>
        public Dictionary<int, MaterialVolumeInterval> ExactMaterialVolumes { get; private set; } = new Dictionary<int, MaterialVolumeInterval>();

        /// <summary>Populated when <see cref="Rule"/> is <see cref="PartitionMaterialRule.ExactOccupancyMask"/>: boolean occupancy mask for each material ID.</summary>
        public Dictionary<int, bool[]> OccupancyMaskOfMaterial { get; private set; } = new Dictionary<int, bool[]>();

        // Internal hooks for tests and oracle verification (§5.2)
        internal ExactMeshArrangement Arrangement { get; private set; }
        internal int[] UnroundedPieceBackMat { get; private set; }
        internal int[] UnroundedPieceFrontMat { get; private set; }
        internal bool[] UnroundedPieceFlipped { get; private set; }
        internal double MaxRoundingBound { get; private set; }
        internal bool DisableFilters { get; set; } = false;
        internal bool ArrangementSingleShard { get; set; } = false;

        // Per-iteration rounding audit diagnostics (cleared in reset_state and at the start of run_rounding_pipeline).
        string lastStage1FailureReason;
        List<int> lastInvertedMaterials;
        List<AxisAlignedBox3d> lastInvertedShellBoxes;
        Dictionary<int, double> lastExactPtBound;
        List<DefectSheetBox> lastDefectSheetBoxes;

        /// <summary>Creates a partition over a list of closed solid meshes.</summary>
        public ExactMeshPartition(IReadOnlyList<DMesh3> inputs)
        {
            if (inputs != null) {
                var list = new List<DMesh3>(inputs.Count);
                for (int i = 0; i < inputs.Count; ++i)
                    list.Add(inputs[i]);
                Inputs = list;
            }
        }

        /// <summary>Convenience constructor for partitioning three closed solid meshes.</summary>
        public ExactMeshPartition(DMesh3 a, DMesh3 b, DMesh3 c)
            : this(new[] { a, b, c })
        {
        }

        struct KeptPiece
        {
            public int OrigPieceIdx;
            public Index3i Tri;
            public int SourceArrTri;
            public bool Flipped;
            public int BackMat;
            public int FrontMat;
        }

        struct ExactInterval3
        {
            public readonly ExactInterval X, Y, Z;
            public ExactInterval3(ExactInterval x, ExactInterval y, ExactInterval z) { X = x; Y = y; Z = z; }
            public static ExactInterval3 operator -(ExactInterval3 a, ExactInterval3 b) => new ExactInterval3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public ExactInterval3 Cross(ExactInterval3 b) => new ExactInterval3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
            public ExactInterval Dot(ExactInterval3 b) => X * b.X + Y * b.Y + Z * b.Z;
        }

        struct TriTripleEntry : IComparable<TriTripleEntry>
        {
            public int A, B, C;
            public int TriIdx;
            public int CompareTo(TriTripleEntry o)
            {
                int c = A.CompareTo(o.A); if (c != 0) return c;
                c = B.CompareTo(o.B); if (c != 0) return c;
                c = C.CompareTo(o.C); if (c != 0) return c;
                return TriIdx.CompareTo(o.TriIdx);
            }
        }

        struct SharedThreeHit
        {
            public int A, B, C;
            public int Tri1, Tri2;
            public Index2i SheetA, SheetB;
        }

        struct DefectSheetBox
        {
            public Index2i Sheet;
            public AxisAlignedBox3d Box;
        }

        struct MaskEntry : IComparable<MaskEntry>
        {
            public bool[] Mask;
            public int CompareTo(MaskEntry other)
            {
                int n = Mask.Length;
                for (int i = 0; i < n; ++i) {
                    if (Mask[i] != other.Mask[i])
                        return Mask[i] ? 1 : -1;
                }
                return 0;
            }
        }

        // Fixed deterministic 26-direction grid table for Policy R2 coupled seam moves (matches MeshRoundingRepair).
        static readonly Vector3d[] Directions26 = build_directions_26();
        static Vector3d[] build_directions_26()
        {
            var dirs = new Vector3d[26];
            int k = 0;
            for (int dx = -1; dx <= 1; ++dx)
                for (int dy = -1; dy <= 1; ++dy)
                    for (int dz = -1; dz <= 1; ++dz) {
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        dirs[k++] = new Vector3d(dx, dy, dz);
                    }
            return dirs;
        }

        static double ulp_exact(double x)
        {
            double ax = Math.Abs(x);
            if (ax == 0 || double.IsNaN(ax) || double.IsInfinity(ax) || ax < 2.2250738585072014e-308)
                return double.Epsilon;
            return ExactMeshBoolean.ldexp_exact(1.0, ExactMeshBoolean.ilogb_pos(ax) - 52);
        }

        static double box_diag(AxisAlignedBox3d b)
        {
            if (b.Min.x > b.Max.x) return 0;
            double dx = b.Max.x - b.Min.x;
            double dy = b.Max.y - b.Min.y;
            double dz = b.Max.z - b.Min.z;
            if (!is_finite(dx) || !is_finite(dy) || !is_finite(dz)) {
                double hdx = 0.5 * b.Max.x - 0.5 * b.Min.x;
                double hdy = 0.5 * b.Max.y - 0.5 * b.Min.y;
                double hdz = 0.5 * b.Max.z - 0.5 * b.Min.z;
                return ExactMeshBoolean.ldexp_exact(norm3_safe(hdx, hdy, hdz), 1);
            }
            return norm3_safe(dx, dy, dz);
        }

        static double dist_safe(Vector3d a, Vector3d b)
        {
            return norm3_safe(a.x - b.x, a.y - b.y, a.z - b.z);
        }

        static double norm3_safe(double dx, double dy, double dz)
        {
            double ax = Math.Abs(dx), ay = Math.Abs(dy), az = Math.Abs(dz);
            double m = MathUtil.MaxExact(ax, MathUtil.MaxExact(ay, az));
            if (m == 0) return 0;
            if (!is_finite(m)) return double.PositiveInfinity;
            int s = -ExactMeshBoolean.ilogb_pos(m);
            double sx = ExactMeshBoolean.ldexp_exact(ax, s);
            double sy = ExactMeshBoolean.ldexp_exact(ay, s);
            double sz = ExactMeshBoolean.ldexp_exact(az, s);
            return ExactMeshBoolean.ldexp_exact(Math.Sqrt(sx * sx + sy * sy + sz * sz), -s);
        }

        static bool is_finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        static bool is_finite_vec(Vector3d v) { return is_finite(v.x) && is_finite(v.y) && is_finite(v.z); }

        static int uf_find(int[] p, int x)
        {
            while (p[x] != x) {
                p[x] = p[p[x]];
                x = p[x];
            }
            return x;
        }

        static void uf_union(int[] p, int a, int b)
        {
            a = uf_find(p, a);
            b = uf_find(p, b);
            if (a == b) return;
            if (a < b) p[b] = a; else p[a] = b;
        }

        static int clamp_exp(long e) { return e < -4096 ? -4096 : (e > 4096 ? 4096 : (int)e); }

        internal static ExactInterval scale_iv(ExactInterval x, int k)
        {
            if (k == 0 || (x.Lo == 0 && x.Hi == 0))
                return x;
            if (k >= -1022 && k <= 1023) {
                double f = BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);
                double lo = x.Lo * f, hi = x.Hi * f;
                bool loOk = x.Lo == 0 || (Math.Abs(lo) > 2.2250738585072014e-308 && !double.IsInfinity(lo));
                bool hiOk = x.Hi == 0 || (Math.Abs(hi) > 2.2250738585072014e-308 && !double.IsInfinity(hi));
                if (loOk && hiOk)
                    return new ExactInterval(lo, hi);
            }
            double slo = ExactPoint3.ScaleB(x.Lo, k), shi = ExactPoint3.ScaleB(x.Hi, k);
            if (ExactPoint3.ScaleB(slo, -k) == x.Lo && ExactPoint3.ScaleB(shi, -k) == x.Hi)
                return new ExactInterval(slo, shi);
            return new ExactInterval(ExactInterval.Down(slo), ExactInterval.Up(shi));
        }

        internal static ExactInterval enclose_rational(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero)
                return ExactInterval.Of(0);
            double x = ExactPoint3.ToDouble(num, den, e);
            if (double.IsInfinity(x))
                return x > 0 ? new ExactInterval(double.MaxValue, double.PositiveInfinity) : new ExactInterval(double.NegativeInfinity, -double.MaxValue);
            if (x == 0.0) {
                bool pos = (num.Sign > 0) == (den.Sign > 0);
                return pos ? new ExactInterval(0.0, double.Epsilon) : new ExactInterval(-double.Epsilon, 0.0);
            }
            return new ExactInterval(ExactInterval.Down(x), ExactInterval.Up(x));
        }

        static bool region_listed_before(ExactMeshArrangement arr, List<int> st, int ti)
        {
            int r = arr.RegionKey(ti);
            for (int k = 0; k < st.Count; ++k) {
                int x = st[k];
                if (x == ti)
                    return false;
                if (arr.RegionKey(x) == r)
                    return true;
            }
            return false;
        }

        bool fail(PartitionStatus status, string message)
        {
            Status = status;
            Error = message;
            RoundingClean = false;
            Complex = null;
            InterfaceMaterials = null;
            ResultProvenance = null;
            MaterialIds = new int[0];
            ExactMaterialVolumes = new Dictionary<int, MaterialVolumeInterval>();
            OccupancyMaskOfMaterial = new Dictionary<int, bool[]>();
            return false;
        }

        bool cancelled()
        {
            return fail(PartitionStatus.Cancelled, "operation was cancelled");
        }

        void reset_state()
        {
            Status = PartitionStatus.NotComputed;
            Error = null;
            RoundingClean = false;
            MaterialIds = new int[0];
            AbsorbedCells = new int[0];
            SharedThreeWitnesses = new SharedThreeWitness[0];
            Counts = new Dictionary<string, long>();
            PhaseMilliseconds = new Dictionary<string, long>();
            Complex = null;
            InterfaceMaterials = null;
            ResultProvenance = null;
            ExactMaterialVolumes = new Dictionary<int, MaterialVolumeInterval>();
            OccupancyMaskOfMaterial = new Dictionary<int, bool[]>();
            Arrangement = null;
            UnroundedPieceBackMat = null;
            UnroundedPieceFrontMat = null;
            UnroundedPieceFlipped = null;
            MaxRoundingBound = 0;
            lastStage1FailureReason = null;
            lastInvertedMaterials = null;
            lastInvertedShellBoxes = null;
            lastExactPtBound = null;
            lastDefectSheetBoxes = null;
        }

        /// <summary>
        /// Runs exact arrangement, multi-material cell classification, exact unrounded volume computation,
        /// per-sheet planar simplification, Sheet-Decomposed Coupled Rounding (Policy R2), and conformal
        /// <see cref="NTMesh3"/> complex construction.
        /// </summary>
        /// <returns>True iff <see cref="Status"/> is <see cref="PartitionStatus.Success"/>.</returns>
        [MethodImpl(JitHints.Optimize)]
        public bool Compute()
        {
            reset_state();

            // 1. Input & parameter validation (§3.2 step 1).
            if (Inputs == null || Inputs.Count == 0)
                return fail(PartitionStatus.InvalidInput, "Inputs must contain at least one mesh");
            if (MaxPieces < 0)
                return fail(PartitionStatus.InvalidInput, "MaxPieces must be >= 0");
            if (!is_finite(RoundingMaxDisplacement) || RoundingMaxDisplacement < 0)
                return fail(PartitionStatus.InvalidInput, "RoundingMaxDisplacement must be finite and >= 0");
            if (MaxRoundingCandidatesPerVertex < 0)
                return fail(PartitionStatus.InvalidInput, "MaxRoundingCandidatesPerVertex must be >= 0");
            if (Rule != PartitionMaterialRule.LowestIndexWins && Rule != PartitionMaterialRule.HighestIndexWins
                && Rule != PartitionMaterialRule.ExactOccupancyMask && Rule != PartitionMaterialRule.Custom)
                return fail(PartitionStatus.InvalidInput, "Rule is not a defined PartitionMaterialRule value");

            int nm = Inputs.Count;
            if (Rule == PartitionMaterialRule.Custom) {
                if (MaterialOf is null)
                    return fail(PartitionStatus.InvalidInput, "MaterialOf callback is required when Rule == PartitionMaterialRule.Custom");
                int voidMat = MaterialOf(new int[nm]);
                if (voidMat != 0)
                    return fail(PartitionStatus.InvalidInput,
                        string.Format(CultureInfo.InvariantCulture, "MaterialOf(zeros) must return 0 (void), got {0}", new object[] { voidMat }));
            } else if (!(MaterialOf is null)) {
                return fail(PartitionStatus.InvalidInput, "MaterialOf must be null unless Rule == PartitionMaterialRule.Custom");
            }

            bool anyTriangle = false;
            for (int m = 0; m < nm; ++m) {
                DMesh3 mesh = Inputs[m];
                if (mesh == null)
                    return fail(PartitionStatus.InvalidInput,
                        string.Format(CultureInfo.InvariantCulture, "input mesh {0} is null", new object[] { m }));
                int maxV = mesh.MaxVertexID;
                for (int vid = 0; vid < maxV; ++vid) {
                    if (!mesh.IsVertex(vid)) continue;
                    Vector3d p = mesh.GetVertex(vid);
                    if (!is_finite_vec(p))
                        return fail(PartitionStatus.InvalidInput,
                            string.Format(CultureInfo.InvariantCulture, "input mesh {0} has non-finite vertex {1}", new object[] { m, vid }));
                }
                if (mesh.TriangleCount > 0)
                    anyTriangle = true;
            }

            if (Cancellation.IsCancellationRequested)
                return cancelled();

            if (!anyTriangle) {
                return succeed_empty();
            }

            // 2. Input preparation, exact arrangement, and 4A-1 cell-graph classification via ExactMeshBoolean.
            var ebInputs = new List<DMesh3>(nm);
            for (int m = 0; m < nm; ++m) ebInputs.Add(Inputs[m]);
            var eb = new ExactMeshBoolean(ebInputs, ExactMeshBoolean.Operations.Union) {
                Orientation = Orientation,
                AllowOpenMeshes = false,
                MaxPieces = MaxPieces,
                RegionClipping = RegionClipping,
                ArrangementLinearCoplanarPairs = ArrangementLinearCoplanarPairs,
                RetainClassification = true,
                SkipMeshOutput = true,
                RecordCertificate = true,
                RecordStacks = true,
                DisableFilters = DisableFilters,
                ArrangementSingleShard = ArrangementSingleShard,
                Cancellation = Cancellation
            };
            bool ebOk = eb.Compute();
            Counts = eb.Counts;
            PhaseMilliseconds = eb.PhaseMilliseconds;

            if (!ebOk) {
                switch (eb.Status) {
                    case ExactMeshBoolean.BooleanStatus.Cancelled:
                        return cancelled();
                    case ExactMeshBoolean.BooleanStatus.BudgetExceeded:
                        return fail(PartitionStatus.BudgetExceeded, eb.Error);
                    case ExactMeshBoolean.BooleanStatus.OpenInput:
                        return fail(PartitionStatus.OpenInput, eb.Error);
                    case ExactMeshBoolean.BooleanStatus.InconsistentOrientation:
                        return fail(PartitionStatus.InconsistentOrientation, eb.Error);
                    case ExactMeshBoolean.BooleanStatus.SelfIntersectingInconsistent:
                        return fail(PartitionStatus.SelfIntersectingInconsistent, eb.Error);
                    default:
                        return fail(PartitionStatus.InvalidInput, eb.Error ?? "exact arrangement failed");
                }
            }

            ExactMeshArrangement arr = eb.Arrangement;
            Arrangement = arr;
            List<ExactMeshArrangement.OutputTriangle> output = arr.Output;
            int nPieces = output.Count;
            if (nPieces == 0)
                return succeed_empty();

            if (Cancellation.IsCancellationRequested)
                return cancelled();

            int[][] frontW = eb.CertificateFront;
            List<int>[] stacks = eb.StacksPerPiece;

            // 3. Evaluate front/back winding vectors and material IDs for every representative piece (§3.2 step 3).
            var repFrontMat = new int[nPieces];
            var repBackMat = new int[nPieces];
            for (int i = 0; i < nPieces; ++i) {
                repFrontMat[i] = -1;
                repBackMat[i] = -1;
            }

            if (Rule == PartitionMaterialRule.ExactOccupancyMask) {
                // Two passes: first discover and lexicographically sort all distinct non-zero boolean masks.
                var repFrontMasks = new bool[nPieces][];
                var repBackMasks = new bool[nPieces][];
                var uniqueMasks = new List<MaskEntry>();
                var maskBuckets = new Dictionary<int, List<int>>();
                var wBack = new int[nm];
                for (int i = 0; i < nPieces; ++i) {
                    if (Cancellation.IsCancellationRequested)
                        return cancelled();
                    int[] wf = frontW[i];
                    if (wf == null) continue;
                    compute_back_winding(arr, output[i], wf, stacks[i], wBack);
                    bool[] mf = winding_to_mask(wf);
                    bool[] mb = winding_to_mask(wBack);
                    repFrontMasks[i] = mf;
                    repBackMasks[i] = mb;
                    if (mf != null) add_unique_mask(uniqueMasks, maskBuckets, mf);
                    if (mb != null) add_unique_mask(uniqueMasks, maskBuckets, mb);
                }
                uniqueMasks.Sort();
                var maskMap = new Dictionary<int, bool[]>();
                for (int k = 0; k < uniqueMasks.Count; ++k)
                    maskMap[k + 1] = uniqueMasks[k].Mask;
                OccupancyMaskOfMaterial = maskMap;

                for (int i = 0; i < nPieces; ++i) {
                    if (frontW[i] == null) continue;
                    repFrontMat[i] = repFrontMasks[i] == null ? 0 : find_mask_id(uniqueMasks, repFrontMasks[i]);
                    repBackMat[i] = repBackMasks[i] == null ? 0 : find_mask_id(uniqueMasks, repBackMasks[i]);
                }
            } else {
                var wBack = new int[nm];
                for (int i = 0; i < nPieces; ++i) {
                    if (Cancellation.IsCancellationRequested)
                        return cancelled();
                    int[] wf = frontW[i];
                    if (wf == null) continue;
                    compute_back_winding(arr, output[i], wf, stacks[i], wBack);
                    int mf = eval_material_direct(wf);
                    int mb = eval_material_direct(wBack);
                    if (mf < 0 || mb < 0)
                        return fail(PartitionStatus.InvalidInput, "MaterialOf returned a negative material ID");
                    repFrontMat[i] = mf;
                    repBackMat[i] = mb;
                }
            }

            if (Cancellation.IsCancellationRequested)
                return cancelled();

            // Record initial unrounded piece classification and extract kept interface pieces (BackMat > FrontMat >= 0).
            var unroundedBack = new int[nPieces];
            var unroundedFront = new int[nPieces];
            var unroundedFlip = new bool[nPieces];
            var keptPieces = new List<KeptPiece>();
            for (int i = 0; i < nPieces; ++i) {
                unroundedBack[i] = -1;
                unroundedFront[i] = -1;
                if (repFrontMat[i] < 0 || repFrontMat[i] == repBackMat[i])
                    continue;
                var ot = output[i];
                int bm = repBackMat[i], fm = repFrontMat[i];
                bool flip = false;
                Index3i tri = new Index3i(ot.A, ot.B, ot.C);
                if (fm > bm) {
                    int tmp = bm; bm = fm; fm = tmp;
                    tri = new Index3i(ot.A, ot.C, ot.B);
                    flip = true;
                }
                unroundedBack[i] = bm;
                unroundedFront[i] = fm;
                unroundedFlip[i] = flip;
                keptPieces.Add(new KeptPiece {
                    OrigPieceIdx = i,
                    Tri = tri,
                    SourceArrTri = ot.Source,
                    Flipped = flip,
                    BackMat = bm,
                    FrontMat = fm
                });
            }
            UnroundedPieceBackMat = unroundedBack;
            UnroundedPieceFrontMat = unroundedFront;
            UnroundedPieceFlipped = unroundedFlip;

            if (keptPieces.Count == 0)
                return succeed_empty();

            // 4. Compute exact unrounded per-material volumes (§3.2 step 4).
            ExactMaterialVolumes = compute_exact_material_volumes(arr, keptPieces);

            // 5. Outer loop: per-sheet simplify -> Stage 1 -> Global audit -> Stage 2 Policy R2 -> optional shared=3 thin-cell absorption.
            PhaseMilliseconds["stage1"] = 0;
            PhaseMilliseconds["audit"] = 0;
            PhaseMilliseconds["policy_r2"] = 0;
            PhaseMilliseconds["absorption"] = 0;
            Counts["partition_r2_candidates"] = 0;
            Counts["partition_r2_work_cap_hits"] = 0;
            var lapMs = new Dictionary<string, long>();
            var lapBytes = new Dictionary<string, long>();
            var absorbedList = new List<int>();
            ExactMeshCells unroundedCells = null;
            int[] unroundedCellMat = null;
            List<KeptPiece> currentKept = keptPieces;

            int maxAbsorbIter = Math.Max(1, keptPieces.Count);
            for (int absorbIter = 0; ; ++absorbIter) {
                if (Cancellation.IsCancellationRequested)
                    return cancelled();

                if (currentKept.Count == 0) {
                    AbsorbedCells = absorbedList.ToArray();
                    ExactMaterialVolumes = new Dictionary<int, MaterialVolumeInterval>();
                    if (Rule == PartitionMaterialRule.ExactOccupancyMask)
                        OccupancyMaskOfMaterial = new Dictionary<int, bool[]>();
                    return succeed_empty();
                }

                // Run simplification, Stage 1, global audit, and Stage 2 Policy R2.
                List<Index2i> sheetKeys;
                Vector3d[] finalPos;
                Index3i[] finalTris;
                int[] finalSheets;
                TriangleProvenance[] finalProv;
                bool clean;
                List<SharedThreeHit> sharedThreeHits;
                double maxBound;

                bool okRound = run_rounding_pipeline(arr, currentKept,
                    out sheetKeys, out finalPos, out finalTris, out finalSheets, out finalProv,
                    out clean, out sharedThreeHits, out maxBound);
                if (!okRound)
                    return false; // Cancelled

                MaxRoundingBound = maxBound;

                if (clean) {
                    if (!build_complex_output(sheetKeys, finalPos, finalTris, finalSheets, finalProv))
                        return false;
                    AbsorbedCells = absorbedList.ToArray();
                    SharedThreeWitnesses = new SharedThreeWitness[0];
                    RoundingClean = true;
                    Counts["partition_sheets"] = sheetKeys.Count;
                    Counts["partition_triangles"] = Complex.TriangleCount;
                    Counts["partition_vertices"] = Complex.VertexCount;
                    Counts["partition_absorbed_cells"] = absorbedList.Count;
                    Status = PartitionStatus.Success;
                    return true;
                }

                // Not clean: if AbsorbThinCells is on and Stage 1 did not fail out-of-range, check certified 4-ulp
                // thin-cell absorption for shared=3 hits, inverted shells, or (when SafeRounding ran) remaining
                // degenerate/crossing defect sheets.
                bool hasInverted = lastInvertedMaterials != null && lastInvertedMaterials.Count > 0;
                bool hasDefectSheets = lastDefectSheetBoxes != null && lastDefectSheetBoxes.Count > 0;
                bool absorbedAny = false;
                if (AbsorbThinCells && (lastStage1FailureReason is null) && (sharedThreeHits.Count > 0 || hasInverted || hasDefectSheets) && absorbIter < maxAbsorbIter) {
                    var absorbClock = new PhaseClock(lapMs, lapBytes);
                    if (unroundedCells == null) {
                        // Build persistent cell topology once from the initial unrounded partition so AbsorbedCells IDs stay unique and stable.
                        var cellTris = new List<Index3i>(keptPieces.Count);
                        for (int k = 0; k < keptPieces.Count; ++k)
                            cellTris.Add(keptPieces[k].Tri);
                        unroundedCells = ExactMeshCells.Build(arr, cellTris, null, new bool[keptPieces.Count]);
                        unroundedCellMat = new int[unroundedCells.CellCount];
                        for (int c = 0; c < unroundedCellMat.Length; ++c)
                            unroundedCellMat[c] = -1;
                        for (int k = 0; k < keptPieces.Count; ++k) {
                            int cf = unroundedCells.Cell[2 * k];
                            int cb = unroundedCells.Cell[2 * k + 1];
                            unroundedCellMat[cf] = keptPieces[k].FrontMat;
                            unroundedCellMat[cb] = keptPieces[k].BackMat;
                        }
                    }

                    absorbedAny = try_absorb_thin_defect_cells(
                        arr, keptPieces, unroundedCells, unroundedCellMat, finalPos,
                        sharedThreeHits, lastInvertedMaterials, lastInvertedShellBoxes, lastDefectSheetBoxes,
                        absorbedList, out List<KeptPiece> nextKept);

                    if (absorbedAny) {
                        currentKept = nextKept;
                        // Synchronize ExactMaterialVolumes on the updated unrounded partition (§3.2 step 4, §3.3 req 5).
                        ExactMaterialVolumes = compute_exact_material_volumes(arr, currentKept);
                        // Also refresh unrounded piece tracking to stay synchronized with absorbed cells.
                        for (int i = 0; i < nPieces; ++i) {
                            unroundedBack[i] = -1;
                            unroundedFront[i] = -1;
                            unroundedFlip[i] = false;
                        }
                        for (int k = 0; k < currentKept.Count; ++k) {
                            var kp = currentKept[k];
                            unroundedBack[kp.OrigPieceIdx] = kp.BackMat;
                            unroundedFront[kp.OrigPieceIdx] = kp.FrontMat;
                            unroundedFlip[kp.OrigPieceIdx] = kp.Flipped;
                        }
                        absorbClock.Lap("absorption");
                        add_phase_ms("absorption", lapMs["absorption"]);
                        continue;
                    }
                    absorbClock.Lap("absorption");
                    add_phase_ms("absorption", lapMs["absorption"]);
                }

                // Unresolvable defects remain: build self-contained 3D SharedThreeWitnesses deterministically.
                SharedThreeWitness[] witnesses = build_shared_three_witnesses(finalPos, sharedThreeHits);
                Counts["partition_shared3_witnesses"] = witnesses.Length;
                Counts["partition_absorbed_cells"] = absorbedList.Count;
                if (hasInverted)
                    Counts["partition_inverted_shells"] = lastInvertedShellBoxes.Count;

                if (StrictRounding) {
                    string reason;
                    if (!(lastStage1FailureReason is null)) {
                        reason = string.Format(CultureInfo.InvariantCulture, "StrictRounding refused: {0}", new object[] { lastStage1FailureReason });
                    } else if (witnesses.Length > 0) {
                        reason = string.Format(CultureInfo.InvariantCulture,
                            "StrictRounding refused: {0} unresolvable shared=3 collapsed double face(s) remain", new object[] { witnesses.Length });
                    } else if (hasInverted) {
                        reason = string.Format(CultureInfo.InvariantCulture,
                            "StrictRounding refused: {0} inverted or zero-volume rounded material shell(s) remain", new object[] { lastInvertedShellBoxes.Count });
                    } else {
                        reason = "StrictRounding refused: rounding audit found remaining degeneracies or crossings";
                    }
                    fail(PartitionStatus.RoundingNotClean, reason);
                    AbsorbedCells = absorbedList.ToArray();
                    SharedThreeWitnesses = witnesses;
                    return false;
                }

                if (!build_complex_output(sheetKeys, finalPos, finalTris, finalSheets, finalProv))
                    return false;
                RoundingClean = false;
                AbsorbedCells = absorbedList.ToArray();
                SharedThreeWitnesses = witnesses;
                if (!(lastStage1FailureReason is null))
                    Error = lastStage1FailureReason;
                Counts["partition_sheets"] = sheetKeys.Count;
                Counts["partition_triangles"] = Complex.TriangleCount;
                Counts["partition_vertices"] = Complex.VertexCount;
                Status = PartitionStatus.Success;
                return true;
            }
        }

        bool succeed_empty()
        {
            var empty = new NTMesh3();
            empty.EnableTriangleGroups(0);
            Complex = empty;
            InterfaceMaterials = new Index2i[0];
            ResultProvenance = TrackFaceProvenance ? new TriangleProvenance[0] : null;
            MaterialIds = new int[0];
            RoundingClean = true;
            Status = PartitionStatus.Success;
            return true;
        }

        void compute_back_winding(ExactMeshArrangement arr, ExactMeshArrangement.OutputTriangle ot, int[] wFront, List<int> st, int[] wBack)
        {
            int nm = wFront.Length;
            for (int m = 0; m < nm; ++m)
                wBack[m] = wFront[m];
            if (st == null) {
                wBack[ot.Mesh] += 1;
                return;
            }
            var src = arr.Triangles[ot.Source];
            for (int k = 0; k < st.Count; ++k) {
                int ti = st[k];
                if (RegionClipping && region_listed_before(arr, st, ti))
                    continue;
                var U = arr.Triangles[ti];
                int dot = ExactLimbSigns.Dot(src.NX, src.NY, src.NZ, U.NX, U.NY, U.NZ);
                wBack[U.Mesh] += (dot > 0) ? 1 : -1;
            }
        }

        static bool[] winding_to_mask(int[] w)
        {
            int nm = w.Length;
            bool any = false;
            for (int m = 0; m < nm; ++m)
                if (w[m] > 0) { any = true; break; }
            if (!any) return null;
            var mask = new bool[nm];
            for (int m = 0; m < nm; ++m)
                mask[m] = w[m] > 0;
            return mask;
        }

        static void add_unique_mask(List<MaskEntry> list, Dictionary<int, List<int>> buckets, bool[] mask)
        {
            int h = 17;
            for (int m = 0; m < mask.Length; ++m)
                h = unchecked(h * 31 + (mask[m] ? 1 : 0));
            List<int> bucket;
            if (buckets.TryGetValue(h, out bucket)) {
                for (int bi = 0; bi < bucket.Count; ++bi) {
                    bool[] cur = list[bucket[bi]].Mask;
                    bool eq = true;
                    for (int m = 0; m < mask.Length; ++m)
                        if (cur[m] != mask[m]) { eq = false; break; }
                    if (eq) return;
                }
            } else {
                bucket = new List<int>(1);
                buckets[h] = bucket;
            }
            bucket.Add(list.Count);
            list.Add(new MaskEntry { Mask = mask });
        }

        static int find_mask_id(List<MaskEntry> sorted, bool[] mask)
        {
            int lo = 0, hi = sorted.Count - 1;
            var key = new MaskEntry { Mask = mask };
            while (lo <= hi) {
                int mid = (lo + hi) >> 1;
                int c = sorted[mid].CompareTo(key);
                if (c == 0) return mid + 1;
                if (c < 0) lo = mid + 1; else hi = mid - 1;
            }
            return 0;
        }

        int eval_material_direct(int[] w)
        {
            int nm = w.Length;
            if (Rule == PartitionMaterialRule.LowestIndexWins) {
                for (int m = 0; m < nm; ++m)
                    if (w[m] > 0) return m + 1;
                return 0;
            }
            if (Rule == PartitionMaterialRule.HighestIndexWins) {
                for (int m = nm - 1; m >= 0; --m)
                    if (w[m] > 0) return m + 1;
                return 0;
            }
            return MaterialOf((int[])w.Clone());
        }

        // Certified exact unrounded per-material volume enclosures via ExactInterval (§3.2 step 4).
        static Dictionary<int, MaterialVolumeInterval> compute_exact_material_volumes(ExactMeshArrangement arr, List<KeptPiece> pieces)
        {
            var result = new Dictionary<int, MaterialVolumeInterval>();
            if (pieces.Count == 0)
                return result;

            // Collect distinct non-zero material IDs in sorted order.
            var matList = new List<int>();
            for (int i = 0; i < pieces.Count; ++i) {
                add_sorted_unique(matList, pieces[i].BackMat);
                if (pieces[i].FrontMat > 0)
                    add_sorted_unique(matList, pieces[i].FrontMat);
            }

            // Group kept pieces into connected components by shared arrangement point IDs so each component uses its own exact origin.
            int nPts = arr.PointCount;
            var parent = new int[nPts];
            for (int p = 0; p < nPts; ++p) parent[p] = p;
            for (int i = 0; i < pieces.Count; ++i) {
                Index3i t = pieces[i].Tri;
                uf_union(parent, t.a, t.b);
                uf_union(parent, t.a, t.c);
            }

            // Deterministic component ordering by lowest piece index.
            var compRoots = new List<int>();
            var compPieces = new List<List<int>>();
            var rootToComp = new Dictionary<int, int>();
            for (int i = 0; i < pieces.Count; ++i) {
                int r = uf_find(parent, pieces[i].Tri.a);
                int cid;
                if (!rootToComp.TryGetValue(r, out cid)) {
                    cid = compRoots.Count;
                    rootToComp[r] = cid;
                    compRoots.Add(r);
                    compPieces.Add(new List<int>());
                }
                compPieces[cid].Add(i);
            }

            var matVol = new ExactInterval[matList.Count];
            for (int k = 0; k < matList.Count; ++k)
                matVol[k] = ExactInterval.Of(0);

            var matToIdx = new Dictionary<int, int>();
            for (int k = 0; k < matList.Count; ++k)
                matToIdx[matList[k]] = k;

            for (int cid = 0; cid < compPieces.Count; ++cid) {
                List<int> cList = compPieces[cid];
                // Pick canonical origin point (lowest ComparePoints among points in component).
                int originId = pieces[cList[0]].Tri.a;
                for (int k = 0; k < cList.Count; ++k) {
                    Index3i t = pieces[cList[k]].Tri;
                    if (arr.ComparePoints(t.a, originId) < 0) originId = t.a;
                    if (arr.ComparePoints(t.b, originId) < 0) originId = t.b;
                    if (arr.ComparePoints(t.c, originId) < 0) originId = t.c;
                }
                ExactPoint3 origin = arr.Exact(originId);

                // Find power-of-two normalization shift for exact differences (p - origin) in this component.
                long normExp = long.MinValue;
                var usedPts = new List<int>();
                var seenPt = new HashSet<int>();
                for (int k = 0; k < cList.Count; ++k) {
                    Index3i t = pieces[cList[k]].Tri;
                    if (seenPt.Add(t.a)) usedPts.Add(t.a);
                    if (seenPt.Add(t.b)) usedPts.Add(t.b);
                    if (seenPt.Add(t.c)) usedPts.Add(t.c);
                }
                var diffs = new Dictionary<int, (BigInteger dx, BigInteger dy, BigInteger dz, BigInteger den)>(usedPts.Count);
                for (int k = 0; k < usedPts.Count; ++k) {
                    int pid = usedPts[k];
                    ExactPoint3 ep = arr.Exact(pid);
                    BigInteger dx = ep.X * origin.W - origin.X * ep.W;
                    BigInteger dy = ep.Y * origin.W - origin.Y * ep.W;
                    BigInteger dz = ep.Z * origin.W - origin.Z * ep.W;
                    BigInteger den = ep.W * origin.W;
                    if (den.Sign < 0) { dx = -dx; dy = -dy; dz = -dz; den = -den; }
                    diffs[pid] = (dx, dy, dz, den);
                    long denBits = ExactPoint3.BitLength(den);
                    long mx = Math.Max(ExactPoint3.BitLength(BigInteger.Abs(dx)),
                              Math.Max(ExactPoint3.BitLength(BigInteger.Abs(dy)),
                                       ExactPoint3.BitLength(BigInteger.Abs(dz))));
                    if (mx > 0) {
                        long e = mx - denBits + 1;
                        if (e > normExp) normExp = e;
                    }
                }
                if (normExp == long.MinValue)
                    continue; // all points coincide with origin -> zero volume

                int shiftExp = clamp_exp(-normExp);
                var ptIv = new Dictionary<int, ExactInterval3>(usedPts.Count);
                for (int k = 0; k < usedPts.Count; ++k) {
                    int pid = usedPts[k];
                    var d = diffs[pid];
                    ptIv[pid] = new ExactInterval3(
                        enclose_rational(d.dx, d.den, shiftExp),
                        enclose_rational(d.dy, d.den, shiftExp),
                        enclose_rational(d.dz, d.den, shiftExp));
                }

                var compVol6 = new ExactInterval[matList.Count];
                for (int k = 0; k < matList.Count; ++k)
                    compVol6[k] = ExactInterval.Of(0);

                for (int k = 0; k < cList.Count; ++k) {
                    KeptPiece kp = pieces[cList[k]];
                    ExactInterval3 p0 = ptIv[kp.Tri.a], p1 = ptIv[kp.Tri.b], p2 = ptIv[kp.Tri.c];
                    ExactInterval v6 = p0.Dot((p1 - p0).Cross(p2 - p0));
                    int bi = matToIdx[kp.BackMat];
                    compVol6[bi] = compVol6[bi] + v6;
                    if (kp.FrontMat > 0) {
                        int fi = matToIdx[kp.FrontMat];
                        compVol6[fi] = compVol6[fi] - v6;
                    }
                }

                int volShift = clamp_exp(3L * (-(long)shiftExp + arr.ScaleExp));
                ExactInterval six = ExactInterval.Of(6.0);
                for (int k = 0; k < matList.Count; ++k) {
                    if (compVol6[k].Lo == 0 && compVol6[k].Hi == 0)
                        continue;
                    ExactInterval cv = scale_iv(compVol6[k] / six, volShift);
                    matVol[k] = matVol[k] + cv;
                }
            }

            for (int k = 0; k < matList.Count; ++k)
                result[matList[k]] = new MaterialVolumeInterval(matVol[k].Lo, matVol[k].Hi);
            return result;
        }

        // Certified exact unrounded volume and surface area enclosures for one closed 3D cell c.
        // volSign is the exact sign of the signed divergence volume (+1 for a bounded positive-volume cell,
        // -1 for the unbounded exterior void cell or an inward-facing cavity shell of a hollow cell, 0 for zero volume).
        static void compute_cell_exact_volume_and_area(ExactMeshArrangement arr, List<KeptPiece> pieces,
            List<int> cellPieceIndices, List<bool> cellPieceOutward,
            out ExactInterval volIv, out ExactInterval areaIv, out int volSign)
        {
            volIv = ExactInterval.Of(0);
            areaIv = ExactInterval.Of(0);
            volSign = 0;
            if (cellPieceIndices.Count == 0)
                return;

            int originId = pieces[cellPieceIndices[0]].Tri.a;
            var usedPts = new List<int>();
            var seenPt = new HashSet<int>();
            for (int k = 0; k < cellPieceIndices.Count; ++k) {
                Index3i t = pieces[cellPieceIndices[k]].Tri;
                if (arr.ComparePoints(t.a, originId) < 0) originId = t.a;
                if (arr.ComparePoints(t.b, originId) < 0) originId = t.b;
                if (arr.ComparePoints(t.c, originId) < 0) originId = t.c;
                if (seenPt.Add(t.a)) usedPts.Add(t.a);
                if (seenPt.Add(t.b)) usedPts.Add(t.b);
                if (seenPt.Add(t.c)) usedPts.Add(t.c);
            }
            ExactPoint3 origin = arr.Exact(originId);

            long normExp = long.MinValue;
            var diffs = new Dictionary<int, (BigInteger dx, BigInteger dy, BigInteger dz, BigInteger den)>(usedPts.Count);
            for (int k = 0; k < usedPts.Count; ++k) {
                int pid = usedPts[k];
                ExactPoint3 ep = arr.Exact(pid);
                BigInteger dx = ep.X * origin.W - origin.X * ep.W;
                BigInteger dy = ep.Y * origin.W - origin.Y * ep.W;
                BigInteger dz = ep.Z * origin.W - origin.Z * ep.W;
                BigInteger den = ep.W * origin.W;
                if (den.Sign < 0) { dx = -dx; dy = -dy; dz = -dz; den = -den; }
                diffs[pid] = (dx, dy, dz, den);
                long denBits = ExactPoint3.BitLength(den);
                long mx = Math.Max(ExactPoint3.BitLength(BigInteger.Abs(dx)),
                          Math.Max(ExactPoint3.BitLength(BigInteger.Abs(dy)),
                                   ExactPoint3.BitLength(BigInteger.Abs(dz))));
                if (mx > 0) {
                    long e = mx - denBits + 1;
                    if (e > normExp) normExp = e;
                }
            }
            if (normExp == long.MinValue)
                return;

            int shiftExp = clamp_exp(-normExp);
            var ptIv = new Dictionary<int, ExactInterval3>(usedPts.Count);
            for (int k = 0; k < usedPts.Count; ++k) {
                int pid = usedPts[k];
                var d = diffs[pid];
                ptIv[pid] = new ExactInterval3(
                    enclose_rational(d.dx, d.den, shiftExp),
                    enclose_rational(d.dy, d.den, shiftExp),
                    enclose_rational(d.dz, d.den, shiftExp));
            }

            // Exact BigInteger rational 6*V sum (zero cancellation error on sub-ulp wafers); non-negative ExactInterval area sum.
            BigInteger v6Num = BigInteger.Zero;
            BigInteger v6Den = BigInteger.One;
            ExactInterval a2 = ExactInterval.Of(0);
            for (int k = 0; k < cellPieceIndices.Count; ++k) {
                Index3i t = pieces[cellPieceIndices[k]].Tri;
                int id0 = t.a;
                int id1 = cellPieceOutward[k] ? t.b : t.c;
                int id2 = cellPieceOutward[k] ? t.c : t.b;

                var d0 = diffs[id0];
                var d1 = diffs[id1];
                var d2 = diffs[id2];
                BigInteger tNum =
                    d0.dx * (d1.dy * d2.dz - d1.dz * d2.dy)
                    - d0.dy * (d1.dx * d2.dz - d1.dz * d2.dx)
                    + d0.dz * (d1.dx * d2.dy - d1.dy * d2.dx);
                if (!tNum.IsZero) {
                    BigInteger tDen = d0.den * d1.den * d2.den;
                    BigInteger g0 = BigInteger.GreatestCommonDivisor(BigInteger.Abs(tNum), tDen);
                    if (g0 > BigInteger.One) { tNum /= g0; tDen /= g0; }
                    v6Num = v6Num * tDen + tNum * v6Den;
                    v6Den = v6Den * tDen;
                    BigInteger g1 = BigInteger.GreatestCommonDivisor(BigInteger.Abs(v6Num), v6Den);
                    if (g1 > BigInteger.One) { v6Num /= g1; v6Den /= g1; }
                }

                ExactInterval3 p0 = ptIv[id0], p1 = ptIv[id1], p2 = ptIv[id2];
                ExactInterval3 cross = (p1 - p0).Cross(p2 - p0);
                a2 = a2 + ExactInterval.Sqrt(ExactInterval.Square(cross.X) + ExactInterval.Square(cross.Y) + ExactInterval.Square(cross.Z));
            }
            volSign = v6Num.Sign;
            int vShift = clamp_exp(3L * arr.ScaleExp);
            int aShift = clamp_exp(2L * (-(long)shiftExp + arr.ScaleExp));
            volIv = enclose_rational(v6Num, v6Den * 6, vShift);
            ExactInterval rawA = scale_iv(a2 * ExactInterval.Of(0.5), aShift);
            areaIv = new ExactInterval(MathUtil.MaxExact(0.0, rawA.Lo), rawA.Hi);
        }

        static void add_sorted_unique(List<int> list, int val)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi) {
                int mid = (lo + hi) >> 1;
                if (list[mid] == val) return;
                if (list[mid] < val) lo = mid + 1; else hi = mid;
            }
            list.Add(0);
            for (int j = list.Count - 1; j > lo; --j)
                list[j] = list[j - 1];
            list[lo] = val;
        }

        TriangleProvenance provenance_of(ExactMeshArrangement arr, int arrTriIdx, bool isFlipped)
        {
            var it = arr.Triangles[arrTriIdx];
            int m = it.Mesh, tid = it.Tid;
            bool inputFlipped = false;
            if (arr.Meshes[m] != Inputs[m]) {
                Index3i orig = Inputs[m].GetTriangle(tid);
                Index3i used = arr.Meshes[m].GetTriangle(tid);
                inputFlipped = orig.a != used.a || orig.b != used.b || orig.c != used.c;
            }
            return new TriangleProvenance { MeshIndex = m, SourceTriangle = tid, Reversed = isFlipped ^ inputFlipped };
        }

        // Per-sheet simplification, Stage 1 manifold split + MeshRoundingRepair, global exact audit, and Stage 2 Policy R2.
        bool run_rounding_pipeline(
            ExactMeshArrangement arr,
            List<KeptPiece> keptPieces,
            out List<Index2i> sheetKeys,
            out Vector3d[] outPos,
            out Index3i[] outTris,
            out int[] outSheets,
            out TriangleProvenance[] outProv,
            out bool isClean,
            out List<SharedThreeHit> sharedThreeHits,
            out double maxBound)
        {
            sheetKeys = new List<Index2i>();
            outPos = new Vector3d[0];
            outTris = new Index3i[0];
            outSheets = new int[0];
            outProv = null;
            isClean = false;
            sharedThreeHits = new List<SharedThreeHit>();
            maxBound = 0;
            lastStage1FailureReason = null;
            lastInvertedMaterials = new List<int>();
            lastInvertedShellBoxes = new List<AxisAlignedBox3d>();
            lastExactPtBound = null;
            lastDefectSheetBoxes = new List<DefectSheetBox>();

            // Group kept pieces by sorted (BackMat, FrontMat) sheet keys.
            var sheetKeyMap = new Dictionary<long, int>(EdgeKeyComparer.Instance);
            for (int i = 0; i < keptPieces.Count; ++i) {
                long key = ((long)keptPieces[i].BackMat << 32) | (uint)keptPieces[i].FrontMat;
                if (!sheetKeyMap.ContainsKey(key)) {
                    sheetKeyMap[key] = 0;
                    sheetKeys.Add(new Index2i(keptPieces[i].BackMat, keptPieces[i].FrontMat));
                }
            }
            sheetKeys.Sort((a, b) => {
                int c = a.a.CompareTo(b.a);
                return c != 0 ? c : a.b.CompareTo(b.b);
            });
            for (int s = 0; s < sheetKeys.Count; ++s)
                sheetKeyMap[((long)sheetKeys[s].a << 32) | (uint)sheetKeys[s].b] = s;

            int numSheets = sheetKeys.Count;
            var sheetExactTris = new List<Index3i>[numSheets];
            var sheetSources = new List<int>[numSheets];
            var sheetFlipped = new List<bool>[numSheets];
            for (int s = 0; s < numSheets; ++s) {
                sheetExactTris[s] = new List<Index3i>();
                sheetSources[s] = new List<int>();
                sheetFlipped[s] = new List<bool>();
            }
            for (int i = 0; i < keptPieces.Count; ++i) {
                var kp = keptPieces[i];
                int s = sheetKeyMap[((long)kp.BackMat << 32) | (uint)kp.FrontMat];
                sheetExactTris[s].Add(kp.Tri);
                sheetSources[s].Add(kp.SourceArrTri);
                sheetFlipped[s].Add(kp.Flipped);
            }

            // Per-sheet exact planar simplification (§3.2 step 6).
            // Pin both original input vertices and any exact point shared across >= 2 sheets (including 0D pinch contacts)
            // so per-sheet simplification can never delete a shared vertex and introduce a T-junction.
            if (SimplifyFlatRegions) {
                int nExactPts = arr.PointCount;
                var keepPt = new bool[nExactPts];
                var ptFirstSheet = new int[nExactPts];
                for (int p = 0; p < nExactPts; ++p) {
                    keepPt[p] = arr.KindOf(p) == ExactMeshArrangement.PointKind.Input;
                    ptFirstSheet[p] = -1;
                }
                for (int s = 0; s < numSheets; ++s) {
                    var tris = sheetExactTris[s];
                    for (int i = 0; i < tris.Count; ++i) {
                        Index3i t = tris[i];
                        mark_vert_sheet(ptFirstSheet, keepPt, t.a, s);
                        mark_vert_sheet(ptFirstSheet, keepPt, t.b, s);
                        mark_vert_sheet(ptFirstSheet, keepPt, t.c, s);
                    }
                }
                for (int s = 0; s < numSheets; ++s) {
                    if (Cancellation.IsCancellationRequested)
                        return cancelled();
                    var simplify = new ExactPlanarSimplify(arr, sheetExactTris[s], sheetSources[s], sheetFlipped[s]);
                    if (TrackFaceProvenance) {
                        simplify.EnablePreserveSources();
                        simplify.Run(keepPt);
                        sheetExactTris[s] = simplify.Result(out sheetSources[s], out sheetFlipped[s]);
                    } else {
                        simplify.Run(keepPt);
                        sheetExactTris[s] = simplify.Result();
                    }
                }
            }

            // Collect all distinct exact arrangement point IDs used across all sheets and order canonically by ComparePoints.
            var usedPts = new List<int>();
            var usedSet = new HashSet<int>();
            for (int s = 0; s < numSheets; ++s) {
                var tris = sheetExactTris[s];
                for (int i = 0; i < tris.Count; ++i) {
                    Index3i t = tris[i];
                    if (usedSet.Add(t.a)) usedPts.Add(t.a);
                    if (usedSet.Add(t.b)) usedPts.Add(t.b);
                    if (usedSet.Add(t.c)) usedPts.Add(t.c);
                }
            }
            usedPts.Sort((a, b) => arr.ComparePoints(a, b));
            int nGlobal = usedPts.Count;
            var exactToGlobal = new Dictionary<int, int>(nGlobal);
            for (int g = 0; g < nGlobal; ++g)
                exactToGlobal[usedPts[g]] = g;

            Vector3d[] origPos = arr.PointsToVectors(usedPts);

            // Remap per-sheet triangles to canonical global vertex IDs and mark seam/junction vertices.
            var sheetGlobalTris = new List<Index3i>[numSheets];
            var vertSheetFirst = new int[nGlobal];
            var isSeam = new bool[nGlobal];
            for (int g = 0; g < nGlobal; ++g)
                vertSheetFirst[g] = -1;

            for (int s = 0; s < numSheets; ++s) {
                var srcTris = sheetExactTris[s];
                var gTris = new List<Index3i>(srcTris.Count);
                for (int i = 0; i < srcTris.Count; ++i) {
                    Index3i t = srcTris[i];
                    int ga = exactToGlobal[t.a], gb = exactToGlobal[t.b], gc = exactToGlobal[t.c];
                    gTris.Add(new Index3i(ga, gb, gc));
                    mark_vert_sheet(vertSheetFirst, isSeam, ga, s);
                    mark_vert_sheet(vertSheetFirst, isSeam, gb, s);
                    mark_vert_sheet(vertSheetFirst, isSeam, gc, s);
                }
                // Any open boundary edge (count == 1) or self-contact non-manifold edge (count > 2) marks its endpoints as seam vertices.
                long[] eKeys;
                int[] eTris;
                ExactMeshEdgeGroups.GroupEdges(gTris.Count, (ti) => gTris[ti], out eKeys, out eTris);
                for (int g0 = 0, g1; g0 < eKeys.Length; g0 = g1) {
                    long key = eKeys[g0];
                    g1 = g0 + 1;
                    while (g1 < eKeys.Length && eKeys[g1] == key) g1++;
                    if (g1 - g0 != 2) {
                        int u = (int)(key >> 32), v = (int)(key & 0xFFFFFFFFL);
                        isSeam[u] = true;
                        isSeam[v] = true;
                    }
                }
                sheetGlobalTris[s] = gTris;
            }

            // Compute connected components of the whole complex for per-component compDiag and compMaxAbs (§3.3 reqs 2 & 4).
            var compParent = new int[nGlobal];
            for (int g = 0; g < nGlobal; ++g) compParent[g] = g;
            for (int s = 0; s < numSheets; ++s) {
                var gTris = sheetGlobalTris[s];
                for (int i = 0; i < gTris.Count; ++i) {
                    Index3i t = gTris[i];
                    uf_union(compParent, t.a, t.b);
                    uf_union(compParent, t.a, t.c);
                }
            }
            var rootToComp = new int[nGlobal];
            for (int g = 0; g < nGlobal; ++g) rootToComp[g] = -1;
            var vertComp = new int[nGlobal];
            int numComps = 0;
            for (int g = 0; g < nGlobal; ++g) {
                int r = uf_find(compParent, g);
                if (rootToComp[r] < 0) rootToComp[r] = numComps++;
                vertComp[g] = rootToComp[r];
            }
            var compBox = new AxisAlignedBox3d[numComps];
            var compMaxAbs = new double[numComps];
            for (int c = 0; c < numComps; ++c)
                compBox[c] = AxisAlignedBox3d.Empty;
            for (int g = 0; g < nGlobal; ++g) {
                int c = vertComp[g];
                Vector3d p = origPos[g];
                compBox[c].Contain(p);
                double ma = MathUtil.MaxExact(Math.Abs(p.x), MathUtil.MaxExact(Math.Abs(p.y), Math.Abs(p.z)));
                if (ma > compMaxAbs[c]) compMaxAbs[c] = ma;
            }
            // Compute per-component bounding boxes, compMaxAbs, compDiag, and per-point D2 bounds (§3.3 reqs 2 & 4).
            var compDiag = new double[numComps];
            var compD2 = new double[numComps];
            for (int c = 0; c < numComps; ++c) {
                double d = box_diag(compBox[c]);
                compDiag[c] = d;
                double rel = is_finite(d) ? RoundingMaxDisplacement * d : 0.0;
                double d2 = MathUtil.MaxExact(rel, 256.0 * ulp_exact(compMaxAbs[c]));
                compD2[c] = d2;
                if (d2 > maxBound) maxBound = d2;
            }
            lastExactPtBound = new Dictionary<int, double>(nGlobal);
            for (int g = 0; g < nGlobal; ++g)
                lastExactPtBound[usedPts[g]] = compD2[vertComp[g]];

            // Build flat global triangle / vertex arrays (with Stage 1 per-sheet repair when SafeRounding == true).
            var workPosList = new List<Vector3d>(nGlobal);
            var origPosList = new List<Vector3d>(nGlobal);
            var vertCompList = new List<int>(nGlobal);
            var isSeamList = new List<bool>(nGlobal);
            for (int g = 0; g < nGlobal; ++g) {
                workPosList.Add(origPos[g]);
                origPosList.Add(origPos[g]);
                vertCompList.Add(vertComp[g]);
                isSeamList.Add(isSeam[g]);
            }
            var allTris = new List<Index3i>();
            var allSheets = new List<int>();
            var allProv = TrackFaceProvenance ? new List<TriangleProvenance>() : null;

            var phaseLapMs = new Dictionary<string, long>();
            var phaseLapBytes = new Dictionary<string, long>();
            var stageClock = new PhaseClock(phaseLapMs, phaseLapBytes);

            if (!SafeRounding) {
                for (int s = 0; s < numSheets; ++s) {
                    var gTris = sheetGlobalTris[s];
                    for (int i = 0; i < gTris.Count; ++i) {
                        allTris.Add(gTris[i]);
                        allSheets.Add(s);
                        if (TrackFaceProvenance)
                            allProv.Add(provenance_of(arr, sheetSources[s][i], sheetFlipped[s][i]));
                    }
                }
            } else {
                // Stage 1: Per-(sheet, component) manifold decomposition + MeshRoundingRepair with FixedHard = true (§3.3 req 2).
                var sheetComps = new List<int>();
                var compSlot = new int[numComps];
                for (int c = 0; c < numComps; ++c) compSlot[c] = -1;
                for (int s = 0; s < numSheets; ++s) {
                    if (Cancellation.IsCancellationRequested)
                        return cancelled();

                    var gTris = sheetGlobalTris[s];
                    if (gTris.Count == 0)
                        continue;

                    sheetComps.Clear();
                    for (int i = 0; i < gTris.Count; ++i) {
                        int c = vertComp[gTris[i].a];
                        if (compSlot[c] < 0) {
                            compSlot[c] = sheetComps.Count;
                            sheetComps.Add(c);
                        }
                    }
                    bool splitByComp = sheetComps.Count > 1;
                    List<Index3i>[] bucketExact = null;
                    List<Index3i>[] bucketGlobal = null;
                    List<int>[] bucketSrc = null;
                    if (splitByComp) {
                        int kComps = sheetComps.Count;
                        bucketExact = new List<Index3i>[kComps];
                        bucketGlobal = new List<Index3i>[kComps];
                        bucketSrc = new List<int>[kComps];
                        for (int ci = 0; ci < kComps; ++ci) {
                            bucketExact[ci] = new List<Index3i>();
                            bucketGlobal[ci] = new List<Index3i>();
                            bucketSrc[ci] = new List<int>();
                        }
                        var fullExact = sheetExactTris[s];
                        for (int i = 0; i < gTris.Count; ++i) {
                            int slot = compSlot[vertComp[gTris[i].a]];
                            bucketExact[slot].Add(fullExact[i]);
                            bucketGlobal[slot].Add(gTris[i]);
                            bucketSrc[slot].Add(i);
                        }
                    }
                    for (int ci = 0; ci < sheetComps.Count; ++ci)
                        compSlot[sheetComps[ci]] = -1;

                    bool sheetHadUnclean = false;
                    for (int ci = 0; ci < sheetComps.Count; ++ci) {
                        int compId = sheetComps[ci];
                        List<Index3i> subExactTris = splitByComp ? bucketExact[ci] : sheetExactTris[s];
                        List<Index3i> subGlobalTris = splitByComp ? bucketGlobal[ci] : gTris;
                        List<int> subSrcIdx = splitByComp ? bucketSrc[ci] : null;

                        DMesh3 sheetMesh = build_manifold_sheet_mesh(
                            arr, subExactTris, subGlobalTris, origPos, isSeam,
                            out List<int> localToGlobal, out bool[] localFixed, out int[] localTriToInputIdx);

                        // Compute sub-sheet's largest connected component diagonal for Stage 1 relative-term alignment.
                        double sheetDiag = largest_component_diag(sheetMesh);
                        double cDiag = compDiag[compId];

                        Index3i[] beforeTris = null;
                        TriangleProvenance[] beforeProv = null;
                        int maxSheetT = sheetMesh.MaxTriangleID;
                        if (TrackFaceProvenance) {
                            beforeTris = new Index3i[maxSheetT];
                            beforeProv = new TriangleProvenance[maxSheetT];
                            for (int tid = 0; tid < maxSheetT; ++tid) {
                                beforeTris[tid] = new Index3i(-1, -1, -1);
                                beforeProv[tid] = TriangleProvenance.None;
                            }
                            for (int tid = 0; tid < maxSheetT; ++tid) {
                                if (!sheetMesh.IsTriangle(tid)) continue;
                                beforeTris[tid] = sheetMesh.GetTriangle(tid);
                                int localIdx = localTriToInputIdx[tid];
                                int srcIdx = splitByComp ? subSrcIdx[localIdx] : localIdx;
                                beforeProv[tid] = provenance_of(arr, sheetSources[s][srcIdx], sheetFlipped[s][srcIdx]);
                            }
                        }

                        bool[] fixedArr = localFixed;
                        var repair = new MeshRoundingRepair(sheetMesh) {
                            SharedPositionsTouch = true,
                            FixedHard = true,
                            FixedVertexF = (lv) => lv >= 0 && lv < fixedArr.Length && fixedArr[lv],
                            UlpFactor = 256
                        };
                        if (RoundingMaxDisplacement == 0 || cDiag == 0) {
                            repair.MaxDisplacement = 0;
                            repair.AbsoluteTolerance = 0;
                        } else if (sheetDiag > 0 && is_finite(cDiag)) {
                            double scaledDisp = RoundingMaxDisplacement * (cDiag / sheetDiag);
                            if (is_finite(scaledDisp)) {
                                repair.MaxDisplacement = scaledDisp;
                                repair.AbsoluteTolerance = 0;
                            } else {
                                repair.MaxDisplacement = 0;
                                repair.AbsoluteTolerance = RoundingMaxDisplacement * cDiag;
                            }
                        } else {
                            repair.MaxDisplacement = 0;
                            repair.AbsoluteTolerance = is_finite(cDiag) ? RoundingMaxDisplacement * cDiag : 0;
                        }
                        bool repairOk = repair.Apply();
                        if (Cancellation.IsCancellationRequested)
                            return cancelled();
                        if (repair.OutsideRange) {
                            lastStage1FailureReason = "Stage 1 MeshRoundingRepair did not run: coordinates outside supported range [2^-200, 2^200]";
                            Counts["partition_outside_range"] = 1;
                        } else if (repair.ScaleNotFinite) {
                            lastStage1FailureReason = "Stage 1 MeshRoundingRepair did not run: non-finite component scale";
                            Counts["partition_scale_not_finite"] = 1;
                        } else if (!repairOk && !repair.IsClean) {
                            sheetHadUnclean = true;
                        }

                        TriangleProvenance[] sheetProv = null;
                        if (TrackFaceProvenance)
                            sheetProv = ExactMeshBoolean.RederiveProvenance(sheetMesh, Inputs, beforeTris, beforeProv, repair.MaxLength);

                        // Map repaired local vertices back to global vertex IDs (seam vertices keep exact shared globalVid;
                        // interior vertices update workPosList or append newly created vertices from Stage 1 splits).
                        var localToFinal = new int[sheetMesh.MaxVertexID];
                        for (int lv = 0; lv < localToFinal.Length; ++lv)
                            localToFinal[lv] = -1;

                        int afterMaxT = sheetMesh.MaxTriangleID;
                        for (int tid = 0; tid < afterMaxT; ++tid) {
                            if (!sheetMesh.IsTriangle(tid)) continue;
                            Index3i t = sheetMesh.GetTriangle(tid);
                            for (int k = 0; k < 3; ++k) {
                                int lv = k == 0 ? t.a : (k == 1 ? t.b : t.c);
                                if (localToFinal[lv] >= 0) continue;
                                Vector3d pos = sheetMesh.GetVertex(lv);
                                if (lv < localToGlobal.Count && localToGlobal[lv] >= 0) {
                                    int gv = localToGlobal[lv];
                                    if (lv < fixedArr.Length && fixedArr[lv]) {
                                        // Fixed seam vertex: stays shared across all incident sheets.
                                        localToFinal[lv] = gv;
                                    } else {
                                        // Strictly interior vertex of sheet s: update its position in place.
                                        workPosList[gv] = pos;
                                        localToFinal[lv] = gv;
                                    }
                                } else {
                                    // New interior vertex inserted by MeshRoundingRepair inside (sheet s, compId).
                                    int ngv = workPosList.Count;
                                    workPosList.Add(pos);
                                    origPosList.Add(pos);
                                    vertCompList.Add(compId);
                                    isSeamList.Add(false);
                                    localToFinal[lv] = ngv;
                                }
                            }
                            allTris.Add(new Index3i(localToFinal[t.a], localToFinal[t.b], localToFinal[t.c]));
                            allSheets.Add(s);
                            if (TrackFaceProvenance)
                                allProv.Add(sheetProv[tid]);
                        }
                    }
                    if (sheetHadUnclean && (lastStage1FailureReason is null))
                        Counts["partition_stage1_unclean_sheets"] = Counts.TryGetValue("partition_stage1_unclean_sheets", out long curUnclean) ? curUnclean + 1 : 1;
                }
            }
            stageClock.Lap("stage1");
            add_phase_ms("stage1", phaseLapMs["stage1"]);

            Vector3d[] workPos = workPosList.ToArray();
            Vector3d[] baseOrigPos = origPosList.ToArray();
            int[] vComp = vertCompList.ToArray();
            Index3i[] trisArr = allTris.ToArray();
            int[] sheetsArr = allSheets.ToArray();
            TriangleProvenance[] provArr = TrackFaceProvenance ? allProv.ToArray() : null;

            // Global Exact Audit (§3.3 req 3).
            List<int> degenTris;
            List<Index2i> crossingPairs;
            audit_global(workPos, trisArr, sheetsArr, sheetKeys, vComp, compDiag, out degenTris, out crossingPairs, out sharedThreeHits);
            stageClock.Lap("audit");
            add_phase_ms("audit", phaseLapMs["audit"]);

            // If Stage 1 could not run (OutsideRange / ScaleNotFinite), never report clean or run Policy R2 on out-of-range coordinates.
            if (!(lastStage1FailureReason is null)) {
                outPos = workPos;
                outTris = trisArr;
                outSheets = sheetsArr;
                outProv = provArr;
                isClean = false;
                return true;
            }

            // Stage 2: Policy R2 coupled seam-vertex moves + coupled junction-edge collapse (§3.3 req 4).
            if (SafeRounding && (degenTris.Count > 0 || crossingPairs.Count > 0)) {
                run_policy_r2(workPos, baseOrigPos, vComp, compMaxAbs, compDiag,
                    ref trisArr, ref sheetsArr, ref provArr, sheetKeys,
                    ref degenTris, ref crossingPairs, ref sharedThreeHits);
                stageClock.Lap("policy_r2");
                add_phase_ms("policy_r2", phaseLapMs["policy_r2"]);
                if (Cancellation.IsCancellationRequested)
                    return cancelled();
            }

            // Exact post-rounding orientation audit (B1) on the final rounded coordinates.
            audit_rounded_orientations(workPos, trisArr, sheetsArr, sheetKeys, out lastInvertedMaterials, out lastInvertedShellBoxes);
            stageClock.Lap("audit");
            add_phase_ms("audit", phaseLapMs["audit"]);

            // Collect sheet keys + bounding boxes for remaining degenerate triangles and crossing pairs (#2077).
            // Guarded by SafeRounding so SafeRounding=false never triggers Step 3 defect-sheet absorption even if
            // shared=3 or inverted shells also enter try_absorb_thin_defect_cells.
            if (SafeRounding) {
                for (int i = 0; i < degenTris.Count; ++i)
                    add_defect_tri_box(lastDefectSheetBoxes, sheetKeys, sheetsArr, trisArr, workPos, degenTris[i]);
                for (int i = 0; i < crossingPairs.Count; ++i) {
                    Index2i cp = crossingPairs[i];
                    add_defect_tri_box(lastDefectSheetBoxes, sheetKeys, sheetsArr, trisArr, workPos, cp.a);
                    add_defect_tri_box(lastDefectSheetBoxes, sheetKeys, sheetsArr, trisArr, workPos, cp.b);
                }
            }

            outPos = workPos;
            outTris = trisArr;
            outSheets = sheetsArr;
            outProv = provArr;
            isClean = degenTris.Count == 0 && crossingPairs.Count == 0 && sharedThreeHits.Count == 0 && lastInvertedMaterials.Count == 0;
            return true;
        }

        static void add_defect_tri_box(List<DefectSheetBox> list, List<Index2i> sheetKeys, int[] sheets, Index3i[] tris, Vector3d[] pos, int ti)
        {
            Index3i t = tris[ti];
            var box = new AxisAlignedBox3d(pos[t.a]);
            box.Contain(pos[t.b]);
            box.Contain(pos[t.c]);
            list.Add(new DefectSheetBox { Sheet = sheetKeys[sheets[ti]], Box = box });
        }

        void add_phase_ms(string name, long deltaMs)
        {
            long cur;
            PhaseMilliseconds.TryGetValue(name, out cur);
            PhaseMilliseconds[name] = cur + deltaMs;
        }

        void inc_count(string name, long delta = 1)
        {
            long cur;
            Counts.TryGetValue(name, out cur);
            Counts[name] = cur + delta;
        }

        static void mark_vert_sheet(int[] firstSheet, bool[] isSeam, int gv, int s)
        {
            if (firstSheet[gv] < 0) firstSheet[gv] = s;
            else if (firstSheet[gv] != s) isSeam[gv] = true;
        }

        static double largest_component_diag(DMesh3 mesh)
        {
            if (mesh.TriangleCount == 0)
                return 0;
            int maxV = mesh.MaxVertexID;
            int maxT = mesh.MaxTriangleID;
            var parent = new int[maxV];
            for (int v = 0; v < maxV; ++v) parent[v] = v;
            for (int tid = 0; tid < maxT; ++tid) {
                if (!mesh.IsTriangle(tid)) continue;
                Index3i t = mesh.GetTriangle(tid);
                uf_union(parent, t.a, t.b);
                uf_union(parent, t.a, t.c);
            }
            var rootToComp = new int[maxV];
            for (int v = 0; v < maxV; ++v) rootToComp[v] = -1;
            int nComp = 0;
            for (int tid = 0; tid < maxT; ++tid) {
                if (!mesh.IsTriangle(tid)) continue;
                int r = uf_find(parent, mesh.GetTriangle(tid).a);
                if (rootToComp[r] < 0) rootToComp[r] = nComp++;
            }
            var boxes = new AxisAlignedBox3d[nComp];
            for (int c = 0; c < nComp; ++c) boxes[c] = AxisAlignedBox3d.Empty;
            for (int tid = 0; tid < maxT; ++tid) {
                if (!mesh.IsTriangle(tid)) continue;
                Index3i t = mesh.GetTriangle(tid);
                int c = rootToComp[uf_find(parent, t.a)];
                boxes[c].Contain(mesh.GetVertex(t.a));
                boxes[c].Contain(mesh.GetVertex(t.b));
                boxes[c].Contain(mesh.GetVertex(t.c));
            }
            double best = 0;
            for (int c = 0; c < nComp; ++c) {
                double d = box_diag(boxes[c]);
                if (d > best) best = d;
            }
            return best;
        }

        // Builds a strictly 2-manifold DMesh3 for a single interface sheet, splitting any self-contact non-manifold
        // edges (paired via ExactMeshBoolean.radial_order) and bowtie pinch vertices deterministically.
        static DMesh3 build_manifold_sheet_mesh(
            ExactMeshArrangement arr,
            List<Index3i> exactTris,
            List<Index3i> globalTris,
            Vector3d[] origPos,
            bool[] isSeamGlobal,
            out List<int> localToGlobal,
            out bool[] localFixed,
            out int[] localTriToInputIdx)
        {
            int nT = globalTris.Count;
            var slotParent = new int[3 * nT];
            for (int i = 0; i < slotParent.Length; ++i) slotParent[i] = i;

            long[] edgeKeys;
            int[] edgeTri;
            ExactMeshEdgeGroups.GroupEdges(nT, (t) => globalTris[t], out edgeKeys, out edgeTri);

            var nmSelfSeam = new HashSet<int>();
            var groupList = new List<int>();
            for (int g0 = 0, g1; g0 < edgeKeys.Length; g0 = g1) {
                long key = edgeKeys[g0];
                g1 = g0 + 1;
                while (g1 < edgeKeys.Length && edgeKeys[g1] == key) g1++;
                int u = (int)(key >> 32), v = (int)(key & 0xFFFFFFFFL);
                groupList.Clear();
                for (int g = g0; g < g1; ++g)
                    if (groupList.Count == 0 || groupList[groupList.Count - 1] != edgeTri[g])
                        groupList.Add(edgeTri[g]);

                if (groupList.Count == 2) {
                    int ta = groupList[0], tb = groupList[1];
                    bool da = tri_runs(globalTris[ta], u, v);
                    bool db = tri_runs(globalTris[tb], u, v);
                    if (da != db) {
                        uf_union(slotParent, slot_of(globalTris[ta], ta, u), slot_of(globalTris[tb], tb, u));
                        uf_union(slotParent, slot_of(globalTris[ta], ta, v), slot_of(globalTris[tb], tb, v));
                    } else {
                        nmSelfSeam.Add(u); nmSelfSeam.Add(v);
                    }
                } else if (groupList.Count > 2) {
                    nmSelfSeam.Add(u); nmSelfSeam.Add(v);
                    // Pair opposing wedges around the exact edge using radial_order (matching ExactMeshBoolean.pair_around_edge).
                    int eu = exact_corner_for_global(exactTris[groupList[0]], globalTris[groupList[0]], u);
                    int ev = exact_corner_for_global(exactTris[groupList[0]], globalTris[groupList[0]], v);
                    var ro = ExactMeshBoolean.radial_order(arr, exactTris, groupList, eu, ev, false);
                    var used = new bool[ro.Pieces.Length];
                    int cLen = ro.Pieces.Length;
                    for (int k = 0; k < cLen; ++k) {
                        if (ro.Direction[k] <= 0 || used[k]) continue;
                        int prev = (k - 1 + cLen) % cLen;
                        if (ro.Direction[prev] < 0 && !used[prev]) {
                            int ta = ro.Pieces[k], tb = ro.Pieces[prev];
                            uf_union(slotParent, slot_of(globalTris[ta], ta, u), slot_of(globalTris[tb], tb, u));
                            uf_union(slotParent, slot_of(globalTris[ta], ta, v), slot_of(globalTris[tb], tb, v));
                            used[k] = true; used[prev] = true;
                        }
                    }
                }
            }

            var mesh = new DMesh3();
            var l2g = new List<int>();
            var rootToLocal = new int[3 * nT];
            for (int i = 0; i < rootToLocal.Length; ++i) rootToLocal[i] = -1;

            int GetLocal(int slot, int gv)
            {
                int r = uf_find(slotParent, slot);
                int lv = rootToLocal[r];
                if (lv < 0) {
                    lv = mesh.AppendVertex(origPos[gv]);
                    rootToLocal[r] = lv;
                    while (l2g.Count <= lv) l2g.Add(-1);
                    l2g[lv] = gv;
                }
                return lv;
            }

            var triToIdxList = new List<int>(nT);
            for (int t = 0; t < nT; ++t) {
                Index3i gt = globalTris[t];
                int la = GetLocal(3 * t, gt.a);
                int lb = GetLocal(3 * t + 1, gt.b);
                int lc = GetLocal(3 * t + 2, gt.c);
                int tid = mesh.AppendTriangle(la, lb, lc);
                if (tid < 0) {
                    // Fallback: duplicate fresh vertices for this triangle so AppendTriangle always succeeds.
                    la = mesh.AppendVertex(origPos[gt.a]); l2g.Add(gt.a);
                    lb = mesh.AppendVertex(origPos[gt.b]); l2g.Add(gt.b);
                    lc = mesh.AppendVertex(origPos[gt.c]); l2g.Add(gt.c);
                    nmSelfSeam.Add(gt.a); nmSelfSeam.Add(gt.b); nmSelfSeam.Add(gt.c);
                    tid = mesh.AppendTriangle(la, lb, lc);
                }
                while (triToIdxList.Count <= tid) triToIdxList.Add(-1);
                triToIdxList[tid] = t;
            }

            // Split any bowtie/pinch vertices cleanly (marking split vertices fixed so seam conformality is preserved).
            int beforeSplitV = mesh.MaxVertexID;
            ExactMeshBoolean.split_bowties(mesh, l2g);
            var globalUseCount = new Dictionary<int, int>(l2g.Count);
            for (int lv = 0; lv < l2g.Count; ++lv) {
                int gv = l2g[lv];
                if (gv < 0) continue;
                int cnt;
                globalUseCount.TryGetValue(gv, out cnt);
                globalUseCount[gv] = cnt + 1;
            }
            var bowtieGlobals = new HashSet<int>();
            for (int lv = beforeSplitV; lv < l2g.Count; ++lv)
                if (l2g[lv] >= 0) bowtieGlobals.Add(l2g[lv]);

            localToGlobal = l2g;
            localFixed = new bool[mesh.MaxVertexID];
            for (int lv = 0; lv < localFixed.Length; ++lv) {
                int gv = lv < l2g.Count ? l2g[lv] : -1;
                if (gv >= 0 && (isSeamGlobal[gv] || nmSelfSeam.Contains(gv) || bowtieGlobals.Contains(gv)
                    || (globalUseCount.TryGetValue(gv, out int useCnt) && useCnt > 1)))
                    localFixed[lv] = true;
            }
            localTriToInputIdx = triToIdxList.ToArray();
            return mesh;
        }

        static bool tri_runs(Index3i t, int u, int v)
        {
            return (t.a == u && t.b == v) || (t.b == u && t.c == v) || (t.c == u && t.a == v);
        }

        static int slot_of(Index3i t, int tid, int v)
        {
            return 3 * tid + (t.a == v ? 0 : (t.b == v ? 1 : 2));
        }

        static int exact_corner_for_global(Index3i et, Index3i gt, int gv)
        {
            return gt.a == gv ? et.a : (gt.b == gv ? et.b : et.c);
        }

        static TriangleBoxTree build_tri_tree(Vector3d[] pos, Index3i[] tris)
        {
            var boxes = new List<AxisAlignedBox3d>(tris.Length);
            for (int i = 0; i < tris.Length; ++i) {
                Index3i t = tris[i];
                var b = new AxisAlignedBox3d(pos[t.a]);
                b.Contain(pos[t.b]);
                b.Contain(pos[t.c]);
                boxes.Add(b);
            }
            return new TriangleBoxTree(boxes);
        }

        // Builds a TriangleBoxTree where each triangle's box around origPos (and current workPos) is padded by the
        // maximum Policy R2 displacement bound D2 of its three vertices so vertex moves within D2 need zero tree rebuilds.
        TriangleBoxTree build_padded_tri_tree(Vector3d[] workPos, Vector3d[] origPos, int[] vComp, double[] compMaxAbs, double[] compDiag, Index3i[] tris)
        {
            var boxes = new List<AxisAlignedBox3d>(tris.Length);
            for (int i = 0; i < tris.Length; ++i) {
                Index3i t = tris[i];
                var b = new AxisAlignedBox3d(origPos[t.a]);
                b.Contain(origPos[t.b]);
                b.Contain(origPos[t.c]);
                b.Contain(workPos[t.a]);
                b.Contain(workPos[t.b]);
                b.Contain(workPos[t.c]);
                double dA = vert_d2_bound(t.a, vComp, compMaxAbs, compDiag);
                double dB = vert_d2_bound(t.b, vComp, compMaxAbs, compDiag);
                double dC = vert_d2_bound(t.c, vComp, compMaxAbs, compDiag);
                double pad = MathUtil.MaxExact(dA, MathUtil.MaxExact(dB, dC));
                if (pad > 0 && is_finite(pad))
                    b = expand_box(b, pad);
                boxes.Add(b);
            }
            return new TriangleBoxTree(boxes);
        }

        static AxisAlignedBox3d expand_box(AxisAlignedBox3d b, double pad)
        {
            return new AxisAlignedBox3d(
                new Vector3d(b.Min.x - pad, b.Min.y - pad, b.Min.z - pad),
                new Vector3d(b.Max.x + pad, b.Max.y + pad, b.Max.z + pad));
        }

        static bool boxes_intersect(AxisAlignedBox3d a, AxisAlignedBox3d b)
        {
            return a.Min.x <= b.Max.x && a.Max.x >= b.Min.x
                && a.Min.y <= b.Max.y && a.Max.y >= b.Min.y
                && a.Min.z <= b.Max.z && a.Max.z >= b.Min.z;
        }

        static bool box_contains(AxisAlignedBox3d b, Vector3d p)
        {
            return p.x >= b.Min.x && p.x <= b.Max.x
                && p.y >= b.Min.y && p.y <= b.Max.y
                && p.z >= b.Min.z && p.z <= b.Max.z;
        }

        double vert_d2_bound(int v, int[] vComp, double[] compMaxAbs, double[] compDiag)
        {
            int c = vComp[v];
            double d = compDiag[c];
            double rel = (RoundingMaxDisplacement > 0 && d > 0 && is_finite(d))
                ? RoundingMaxDisplacement * d
                : 0.0;
            return MathUtil.MaxExact(rel, 256.0 * ulp_exact(compMaxAbs[c]));
        }

        // Certified hard cap ||cand - orig||_exact <= cap via outward-rounded ExactInterval (power-of-two rescaled on extreme scales).
        static bool within_hard_cap(Vector3d cand, Vector3d orig, double cap)
        {
            if (!(cap >= 0) || !is_finite(cap))
                return false;
            if (cand.x == orig.x && cand.y == orig.y && cand.z == orig.z)
                return true;
            if (cap == 0)
                return false;
            ExactInterval dx = ExactInterval.Of(cand.x) - ExactInterval.Of(orig.x);
            ExactInterval dy = ExactInterval.Of(cand.y) - ExactInterval.Of(orig.y);
            ExactInterval dz = ExactInterval.Of(cand.z) - ExactInterval.Of(orig.z);
            ExactInterval dist2 = dx * dx + dy * dy + dz * dz;
            ExactInterval cap2 = ExactInterval.Of(cap) * ExactInterval.Of(cap);
            if (!double.IsInfinity(dist2.Hi) && !double.IsInfinity(cap2.Lo) && dist2.Hi > 0 && cap2.Lo > 0)
                return dist2.Hi <= cap2.Lo;
            double m = MathUtil.MaxExact(Math.Abs(cand.x - orig.x), MathUtil.MaxExact(Math.Abs(cand.y - orig.y), Math.Abs(cand.z - orig.z)));
            if (!is_finite(m)) {
                ExactInterval mx = ExactInterval.Of(MathUtil.MaxExact(Math.Abs(dx.Lo), Math.Abs(dx.Hi)));
                ExactInterval my = ExactInterval.Of(MathUtil.MaxExact(Math.Abs(dy.Lo), Math.Abs(dy.Hi)));
                ExactInterval mz = ExactInterval.Of(MathUtil.MaxExact(Math.Abs(dz.Lo), Math.Abs(dz.Hi)));
                if (mx.Hi > cap || my.Hi > cap || mz.Hi > cap) return false;
            } else if (m > cap) {
                return false;
            }
            double scaleRef = is_finite(m) ? MathUtil.MaxExact(m, cap) : cap;
            if (!(scaleRef > 0) || !is_finite(scaleRef))
                return false;
            // Scaled fallback for extreme magnitudes where direct squaring overflows/underflows double.
            // Policy R2 never runs outside Stage 1's supported range [2^-200, 2^200] (early return above),
            // so ldexp_exact cannot underflow into subnormal rounding on reachable inputs.
            int shift = -ExactMeshBoolean.ilogb_pos(scaleRef);
            ExactInterval sdx = ExactInterval.Of(ExactMeshBoolean.ldexp_exact(cand.x, shift)) - ExactInterval.Of(ExactMeshBoolean.ldexp_exact(orig.x, shift));
            ExactInterval sdy = ExactInterval.Of(ExactMeshBoolean.ldexp_exact(cand.y, shift)) - ExactInterval.Of(ExactMeshBoolean.ldexp_exact(orig.y, shift));
            ExactInterval sdz = ExactInterval.Of(ExactMeshBoolean.ldexp_exact(cand.z, shift)) - ExactInterval.Of(ExactMeshBoolean.ldexp_exact(orig.z, shift));
            ExactInterval sdist2 = sdx * sdx + sdy * sdy + sdz * sdz;
            double scap = ExactMeshBoolean.ldexp_exact(cap, shift);
            ExactInterval scap2 = ExactInterval.Of(scap) * ExactInterval.Of(scap);
            return sdist2.Hi <= scap2.Lo;
        }

        bool within_orig_bounds(int v, Vector3d cand, Vector3d[] origPos, int[] vComp, double[] compMaxAbs, double[] compDiag, List<int>[] mergedVerts)
        {
            if (!within_hard_cap(cand, origPos[v], vert_d2_bound(v, vComp, compMaxAbs, compDiag)))
                return false;
            List<int> extras = mergedVerts[v];
            if (extras != null) {
                for (int i = 0; i < extras.Count; ++i) {
                    int u = extras[i];
                    if (!within_hard_cap(cand, origPos[u], vert_d2_bound(u, vComp, compMaxAbs, compDiag)))
                        return false;
                }
            }
            return true;
        }

        static void sort3(int a, int b, int c, out int s0, out int s1, out int s2)
        {
            if (a > b) { int t = a; a = b; b = t; }
            if (b > c) { int t = b; b = c; c = t; }
            if (a > b) { int t = a; a = b; b = t; }
            s0 = a; s1 = b; s2 = c;
        }

        static bool is_degenerate_tri(Vector3d a, Vector3d b, Vector3d c, double compDiag)
        {
            var tri = new Triangle3d(a, b, c);
            if (ExactTriangleIntersection.IsDegenerate(ref tri))
                return true;
            return is_area_degenerate_tri(a, b, c, compDiag);
        }

        static void audit_global(
            Vector3d[] pos, Index3i[] tris, int[] sheets, List<Index2i> sheetKeys, int[] vComp, double[] compDiag,
            out List<int> degenTris, out List<Index2i> crossingPairs, out List<SharedThreeHit> sharedThreeHits)
        {
            int nT = tris.Length;
            degenTris = new List<int>();
            crossingPairs = new List<Index2i>();
            sharedThreeHits = new List<SharedThreeHit>();
            if (nT == 0) return;

            var isExactDegen = new bool[nT];
            var triples = new TriTripleEntry[nT];
            for (int i = 0; i < nT; ++i) {
                Index3i t = tris[i];
                var tri = new Triangle3d(pos[t.a], pos[t.b], pos[t.c]);
                bool exactDeg = t.a == t.b || t.b == t.c || t.c == t.a || ExactTriangleIntersection.IsDegenerate(ref tri);
                isExactDegen[i] = exactDeg;
                if (exactDeg || is_degenerate_tri(pos[t.a], pos[t.b], pos[t.c], compDiag[vComp[t.a]]))
                    degenTris.Add(i);
                int s0, s1, s2;
                sort3(t.a, t.b, t.c, out s0, out s1, out s2);
                triples[i] = new TriTripleEntry { A = s0, B = s1, C = s2, TriIdx = i };
            }

            // Detect shared=3 collapsed double faces deterministically.
            Array.Sort(triples);
            for (int i = 0; i < nT; ) {
                int j = i + 1;
                while (j < nT && triples[j].A == triples[i].A && triples[j].B == triples[i].B && triples[j].C == triples[i].C)
                    j++;
                if (j - i >= 2) {
                    for (int p = i; p < j; ++p)
                        for (int q = p + 1; q < j; ++q) {
                            int t1 = triples[p].TriIdx, t2 = triples[q].TriIdx;
                            Index2i sk1 = sheetKeys[sheets[t1]], sk2 = sheetKeys[sheets[t2]];
                            if (compare_sheet_key(sk2, sk1) < 0) {
                                int tt = t1; t1 = t2; t2 = tt;
                                Index2i ts = sk1; sk1 = sk2; sk2 = ts;
                            }
                            sharedThreeHits.Add(new SharedThreeHit {
                                A = triples[i].A, B = triples[i].B, C = triples[i].C,
                                Tri1 = t1, Tri2 = t2, SheetA = sk1, SheetB = sk2
                            });
                        }
                }
                i = j;
            }

            // O(F log F) TriangleBoxTree exact crossing audit.
            TriangleBoxTree tree = build_tri_tree(pos, tris);
            var cands = new List<int>(32);
            for (int i = 0; i < nT; ++i) {
                if (isExactDegen[i]) continue;
                Index3i ti = tris[i];
                var triA = new Triangle3d(pos[ti.a], pos[ti.b], pos[ti.c]);
                var box = new AxisAlignedBox3d(triA.V0);
                box.Contain(triA.V1);
                box.Contain(triA.V2);
                cands.Clear();
                tree.Query(box, cands);
                for (int k = 0; k < cands.Count; ++k) {
                    int j = cands[k];
                    if (j <= i || isExactDegen[j]) continue;
                    Index3i tj = tris[j];
                    // Skip shared=3 pairs (already recorded in sharedThreeHits).
                    if (shares_all_three(ti, tj)) continue;
                    var triB = new Triangle3d(pos[tj.a], pos[tj.b], pos[tj.c]);
                    if (TriangleTriangleFilter.IntersectsBeyondShared(ti, ref triA, tj, ref triB))
                        crossingPairs.Add(new Index2i(i, j));
                }
            }
        }

        // Exact post-rounding orientation audit (B1): for every positive material m, splits its rounded boundary into
        // edge-connected 2-manifold shells and checks exact signed volume via ExactPredicates.VolumeSign against exact
        // nesting depth (ExactRayTriangle.RayHitPerturbedDirection). Any zero-volume shell, inverted outer shell,
        // inverted cavity shell, or non-positive total material volume is reported so an inside-out result is never clean.
        static void audit_rounded_orientations(
            Vector3d[] pos, Index3i[] tris, int[] sheets, List<Index2i> sheetKeys,
            out List<int> invertedMaterials, out List<AxisAlignedBox3d> invertedShellBoxes)
        {
            invertedMaterials = new List<int>();
            invertedShellBoxes = new List<AxisAlignedBox3d>();
            if (tris.Length == 0 || sheetKeys.Count == 0)
                return;

            var matList = new List<int>();
            for (int s = 0; s < sheetKeys.Count; ++s) {
                if (sheetKeys[s].a > 0) add_sorted_unique(matList, sheetKeys[s].a);
                if (sheetKeys[s].b > 0) add_sorted_unique(matList, sheetKeys[s].b);
            }

            var matToIdx = new Dictionary<int, int>(matList.Count);
            var matTrisAll = new List<Index3i>[matList.Count];
            for (int mi = 0; mi < matList.Count; ++mi) {
                matToIdx[matList[mi]] = mi;
                matTrisAll[mi] = new List<Index3i>();
            }
            for (int i = 0; i < tris.Length; ++i) {
                Index2i sk = sheetKeys[sheets[i]];
                Index3i t = tris[i];
                if (sk.a > 0)
                    matTrisAll[matToIdx[sk.a]].Add(t);
                if (sk.b > 0)
                    matTrisAll[matToIdx[sk.b]].Add(new Index3i(t.a, t.c, t.b));
            }

            for (int mi = 0; mi < matList.Count; ++mi) {
                int m = matList[mi];
                List<Index3i> matTris = matTrisAll[mi];
                int nT = matTris.Count;
                if (nT == 0) continue;

                // Split material m's triangles into closed 2-manifold shells by pairing opposite half-edges (exact radial pairing at valence > 2).
                var triParent = new int[nT];
                for (int i = 0; i < nT; ++i) triParent[i] = i;

                long[] edgeKeys;
                int[] edgeTri;
                ExactMeshEdgeGroups.GroupEdges(nT, (t) => matTris[t], out edgeKeys, out edgeTri);

                var groupList = new List<int>();
                for (int g0 = 0, g1; g0 < edgeKeys.Length; g0 = g1) {
                    long key = edgeKeys[g0];
                    g1 = g0 + 1;
                    while (g1 < edgeKeys.Length && edgeKeys[g1] == key) g1++;
                    int u = (int)(key >> 32), v = (int)(key & 0xFFFFFFFFL);
                    groupList.Clear();
                    for (int g = g0; g < g1; ++g)
                        if (groupList.Count == 0 || groupList[groupList.Count - 1] != edgeTri[g])
                            groupList.Add(edgeTri[g]);

                    if (groupList.Count == 2) {
                        int ta = groupList[0], tb = groupList[1];
                        if (tri_runs(matTris[ta], u, v) != tri_runs(matTris[tb], u, v))
                            uf_union(triParent, ta, tb);
                    } else if (groupList.Count > 2) {
                        pair_nonmanifold_shell_edge(pos, matTris, groupList, u, v, triParent);
                    }
                }

                var shellList = new List<List<Index3i>>();
                var rootToShell = new Dictionary<int, int>();
                for (int i = 0; i < nT; ++i) {
                    int r = uf_find(triParent, i);
                    int sid;
                    if (!rootToShell.TryGetValue(r, out sid)) {
                        sid = shellList.Count;
                        rootToShell[r] = sid;
                        shellList.Add(new List<Index3i>());
                    }
                    shellList[sid].Add(matTris[i]);
                }

                int nShells = shellList.Count;
                var shellSigns = new int[nShells];
                var shellBoxes = new AxisAlignedBox3d[nShells];
                for (int s = 0; s < nShells; ++s) {
                    shellSigns[s] = exact_volume_sign_of_tris(pos, shellList[s], out shellBoxes[s]);
                }

                bool matHasDefect = false;
                if (nShells == 1) {
                    if (shellSigns[0] <= 0) {
                        matHasDefect = true;
                        invertedShellBoxes.Add(shellBoxes[0]);
                    }
                } else {
                    for (int s = 0; s < nShells; ++s) {
                        if (shellSigns[s] == 0) {
                            matHasDefect = true;
                            invertedShellBoxes.Add(shellBoxes[s]);
                            continue;
                        }
                        int depth = 0;
                        for (int o = 0; o < nShells; ++o) {
                            if (o == s) continue;
                            if (!boxes_intersect(shellBoxes[o], shellBoxes[s])) continue;
                            if (shell_is_inside_other_exact(pos, shellList[s], shellList[o], shellBoxes[o]))
                                depth++;
                        }
                        bool expectedPositive = (depth & 1) == 0;
                        if (expectedPositive ? (shellSigns[s] < 0) : (shellSigns[s] > 0)) {
                            matHasDefect = true;
                            invertedShellBoxes.Add(shellBoxes[s]);
                        }
                    }
                    // Total exact signed volume of material m must also be strictly positive.
                    // (initialised: Stryker's mutants of the condition below would otherwise not compile, CS0165)
                    AxisAlignedBox3d matBox = AxisAlignedBox3d.Empty;
                    if (!matHasDefect && exact_volume_sign_of_tris(pos, matTris, out matBox) <= 0) {
                        matHasDefect = true;
                        invertedShellBoxes.Add(matBox);
                    }
                }

                if (matHasDefect)
                    add_sorted_unique(invertedMaterials, m);
            }
        }

        static int exact_volume_sign_of_tris(Vector3d[] pos, List<Index3i> tris, out AxisAlignedBox3d box)
        {
            box = AxisAlignedBox3d.Empty;
            int nT = tris.Count;
            if (nT == 0) return 0;

            var localMap = new Dictionary<int, int>(nT);
            var localVerts = new List<Vector3d>(nT);
            var corners = new int[3 * nT];
            for (int i = 0; i < nT; ++i) {
                Index3i t = tris[i];
                for (int k = 0; k < 3; ++k) {
                    int gv = k == 0 ? t.a : (k == 1 ? t.b : t.c);
                    int lv;
                    if (!localMap.TryGetValue(gv, out lv)) {
                        lv = localVerts.Count;
                        localMap[gv] = lv;
                        Vector3d p = pos[gv];
                        localVerts.Add(p);
                        box.Contain(p);
                    }
                    corners[3 * i + k] = lv;
                }
            }
            var xyz = new double[3 * localVerts.Count];
            for (int i = 0; i < localVerts.Count; ++i) {
                Vector3d p = localVerts[i];
                xyz[3 * i] = p.x;
                xyz[3 * i + 1] = p.y;
                xyz[3 * i + 2] = p.z;
            }
            return ExactPredicates.VolumeSign(xyz, corners);
        }

        // Exact nesting test: tests whether closed shell inner lies strictly inside closed shell outer using
        // ExactRayTriangle.RayHitPerturbedDirection from a sample point of inner disjoint from outer's surface.
        static bool shell_is_inside_other_exact(Vector3d[] pos, List<Index3i> inner, List<Index3i> outer, AxisAlignedBox3d outerBox)
        {
            var outerVerts = new HashSet<int>();
            for (int i = 0; i < outer.Count; ++i) {
                Index3i t = outer[i];
                outerVerts.Add(t.a); outerVerts.Add(t.b); outerVerts.Add(t.c);
            }

            // First try a vertex of inner not in outer; fallback to triangle centroids if all vertices of inner touch outer.
            var seen = new HashSet<int>();
            for (int i = 0; i < inner.Count; ++i) {
                Index3i t = inner[i];
                for (int k = 0; k < 3; ++k) {
                    int gv = k == 0 ? t.a : (k == 1 ? t.b : t.c);
                    if (!seen.Add(gv) || outerVerts.Contains(gv)) continue;
                    Vector3d p = pos[gv];
                    if (!box_contains(outerBox, p))
                        return false;
                    int parity;
                    if (try_exact_ray_parity(pos, p, outer, out parity))
                        return (parity & 1) == 1;
                }
            }
            for (int i = 0; i < inner.Count; ++i) {
                Index3i t = inner[i];
                Vector3d c = (pos[t.a] + pos[t.b] + pos[t.c]) * (1.0 / 3.0);
                if (!is_finite_vec(c)) continue;
                if (!box_contains(outerBox, c))
                    return false;
                int parity;
                if (try_exact_ray_parity(pos, c, outer, out parity))
                    return (parity & 1) == 1;
            }
            return false;
        }

        static bool try_exact_ray_parity(Vector3d[] pos, Vector3d origin, List<Index3i> shell, out int hits)
        {
            Vector3d dir = new Vector3d(1, 0, 0);
            hits = 0;
            for (int i = 0; i < shell.Count; ++i) {
                Index3i t = shell[i];
                int r = ExactRayTriangle.RayHitPerturbedDirection(origin, dir, pos[t.a], pos[t.b], pos[t.c]);
                if (r == ExactRayTriangle.AtOrigin)
                    return false;
                if (r == ExactRayTriangle.Ahead)
                    hits++;
            }
            return true;
        }

        // Exact radial edge pairing on rounded coordinates for audit_rounded_orientations (insertion sort avoids extra Array.Sort sites).
        static void pair_nonmanifold_shell_edge(Vector3d[] pos, List<Index3i> tris, List<int> list, int u, int v, int[] triParent)
        {
            Vector3d pu = pos[u], pv = pos[v];
            if (compare_vec(pu, pv) > 0) {
                int tmp = u; u = v; v = tmp;
                Vector3d tv = pu; pu = pv; pv = tv;
            }

            int n = list.Count;
            var opp = new Vector3d[n];
            var dir = new int[n];
            for (int i = 0; i < n; ++i) {
                Index3i t = tris[list[i]];
                int ov = t.a ^ t.b ^ t.c ^ u ^ v;
                opp[i] = pos[ov];
                dir[i] = tri_runs(t, u, v) ? 1 : -1;
            }

            int refIdx = 0, projAxis = 2, refSign2d = 0;
            for (int ri = 0; ri < n && refSign2d == 0; ++ri) {
                for (int ax = 0; ax < 3; ++ax) {
                    int s = ExactPredicates.Orient2d(proj_drop_axis(pu, ax), proj_drop_axis(pv, ax), proj_drop_axis(opp[ri], ax));
                    if (s != 0) { refIdx = ri; projAxis = ax; refSign2d = s; break; }
                }
            }
            Vector2d pu2 = proj_drop_axis(pu, projAxis);
            Vector2d pv2 = proj_drop_axis(pv, projAxis);

            var half = new int[n];
            for (int i = 0; i < n; ++i) {
                if (i == refIdx) { half[i] = 0; continue; }
                int o = ExactPredicates.Orient3d(pu, pv, opp[refIdx], opp[i]);
                if (o > 0) half[i] = 1;
                else if (o < 0) half[i] = 3;
                else {
                    int s = ExactPredicates.Orient2d(pu2, pv2, proj_drop_axis(opp[i], projAxis));
                    half[i] = (s * refSign2d >= 0) ? 0 : 2;
                }
            }

            var ord = new int[n];
            for (int i = 0; i < n; ++i) ord[i] = i;
            for (int i = 1; i < n; ++i) {
                int keyIdx = ord[i];
                int j = i - 1;
                while (j >= 0) {
                    int a = ord[j], b = keyIdx;
                    int cmp = half[a].CompareTo(half[b]);
                    if (cmp == 0 && (half[a] & 1) == 1) {
                        int o = ExactPredicates.Orient3d(pu, pv, opp[a], opp[b]);
                        if (o != 0) cmp = -o;
                    }
                    if (cmp == 0) cmp = list[a].CompareTo(list[b]);
                    if (cmp <= 0) break;
                    ord[j + 1] = ord[j];
                    j--;
                }
                ord[j + 1] = keyIdx;
            }

            var used = new bool[n];
            for (int k = 0; k < n; ++k) {
                int idx = ord[k];
                if (dir[idx] <= 0 || used[k]) continue;
                int prev = (k - 1 + n) % n;
                int pIdx = ord[prev];
                if (dir[pIdx] < 0 && !used[prev]) {
                    uf_union(triParent, list[idx], list[pIdx]);
                    used[k] = true; used[prev] = true;
                }
            }
        }

        static bool shares_all_three(Index3i a, Index3i b)
        {
            int a0, a1, a2, b0, b1, b2;
            sort3(a.a, a.b, a.c, out a0, out a1, out a2);
            sort3(b.a, b.b, b.c, out b0, out b1, out b2);
            return a0 == b0 && a1 == b1 && a2 == b2;
        }

        static int compare_sheet_key(Index2i a, Index2i b)
        {
            int c = a.a.CompareTo(b.a);
            return c != 0 ? c : a.b.CompareTo(b.b);
        }

        // Stage 2: Policy R2 coupled seam-vertex moves + coupled short junction-edge collapse (§3.3 req 4).
        void run_policy_r2(
            Vector3d[] workPos, Vector3d[] origPos, int[] vComp, double[] compMaxAbs, double[] compDiag,
            ref Index3i[] tris, ref int[] sheets, ref TriangleProvenance[] prov, List<Index2i> sheetKeys,
            ref List<int> degenTris, ref List<Index2i> crossingPairs, ref List<SharedThreeHit> sharedThreeHits)
        {
            int nV = workPos.Length;
            List<int>[] vertTris = build_vert_tris(nV, tris);
            var mergedVerts = new List<int>[nV];
            // Single O(F log F) padded tree covers all vertex moves within D2(v) with zero per-vertex rebuilds (§3.3 req 3).
            TriangleBoxTree tree = build_padded_tri_tree(workPos, origPos, vComp, compMaxAbs, compDiag, tris);
            var queryBuf = new List<int>(64);
            var defectVerts = new List<int>();
            var defectVertSet = new bool[nV];

            var nearbyIdxBuf = new List<Index3i>(64);
            var nearbyTriBuf = new List<Triangle3d>(64);
            var nearbyBoxBuf = new List<AxisAlignedBox3d>(64);
            var incTriBuf = new List<Triangle3d>(16);
            var incBoxBuf = new List<AxisAlignedBox3d>(16);
            var incExactDegBuf = new List<bool>(16);

            for (int pass = 0; pass < 4; ++pass) {
                if (Cancellation.IsCancellationRequested)
                    return;

                defectVerts.Clear();
                for (int i = 0; i < defectVertSet.Length; ++i) defectVertSet[i] = false;
                for (int i = 0; i < degenTris.Count; ++i) {
                    Index3i t = tris[degenTris[i]];
                    if (!defectVertSet[t.a]) { defectVertSet[t.a] = true; defectVerts.Add(t.a); }
                    if (!defectVertSet[t.b]) { defectVertSet[t.b] = true; defectVerts.Add(t.b); }
                    if (!defectVertSet[t.c]) { defectVertSet[t.c] = true; defectVerts.Add(t.c); }
                }
                for (int i = 0; i < crossingPairs.Count; ++i) {
                    Index3i t1 = tris[crossingPairs[i].a], t2 = tris[crossingPairs[i].b];
                    if (!defectVertSet[t1.a]) { defectVertSet[t1.a] = true; defectVerts.Add(t1.a); }
                    if (!defectVertSet[t1.b]) { defectVertSet[t1.b] = true; defectVerts.Add(t1.b); }
                    if (!defectVertSet[t1.c]) { defectVertSet[t1.c] = true; defectVerts.Add(t1.c); }
                    if (!defectVertSet[t2.a]) { defectVertSet[t2.a] = true; defectVerts.Add(t2.a); }
                    if (!defectVertSet[t2.b]) { defectVertSet[t2.b] = true; defectVerts.Add(t2.b); }
                    if (!defectVertSet[t2.c]) { defectVertSet[t2.c] = true; defectVerts.Add(t2.c); }
                }
                defectVerts.Sort();

                bool anyMoved = false;
                for (int vi = 0; vi < defectVerts.Count; ++vi) {
                    if (Cancellation.IsCancellationRequested)
                        return;
                    int v = defectVerts[vi];
                    List<int> incident = vertTris[v];
                    if (incident == null || incident.Count == 0)
                        continue;

                    double cDiag = compDiag[vComp[v]];
                    double d2 = vert_d2_bound(v, vComp, compMaxAbs, compDiag);
                    Vector3d oPos = origPos[v];
                    Vector3d curPos = workPos[v];

                    // Query the padded tree once for the full D2-expanded 1-ring box of v and precompute fixed
                    // non-incident triangle boxes/degeneracies (100% invariant while only v moves).
                    var maxRingBox = new AxisAlignedBox3d(curPos);
                    if (d2 > 0 && is_finite(d2)) {
                        AxisAlignedBox3d d2Box = expand_box(new AxisAlignedBox3d(oPos), d2);
                        maxRingBox.Contain(d2Box.Min);
                        maxRingBox.Contain(d2Box.Max);
                    }
                    for (int k = 0; k < incident.Count; ++k) {
                        Index3i t = tris[incident[k]];
                        maxRingBox.Contain(workPos[t.a]);
                        maxRingBox.Contain(workPos[t.b]);
                        maxRingBox.Contain(workPos[t.c]);
                    }
                    queryBuf.Clear();
                    tree.Query(maxRingBox, queryBuf);
                    nearbyIdxBuf.Clear();
                    nearbyTriBuf.Clear();
                    nearbyBoxBuf.Clear();
                    for (int q = 0; q < queryBuf.Count; ++q) {
                        Index3i tB = tris[queryBuf[q]];
                        if (tB.a == v || tB.b == v || tB.c == v)
                            continue;
                        var triB = new Triangle3d(workPos[tB.a], workPos[tB.b], workPos[tB.c]);
                        if (ExactTriangleIntersection.IsDegenerate(ref triB))
                            continue;
                        var boxB = new AxisAlignedBox3d(triB.V0);
                        boxB.Contain(triB.V1);
                        boxB.Contain(triB.V2);
                        nearbyIdxBuf.Add(tB);
                        nearbyTriBuf.Add(triB);
                        nearbyBoxBuf.Add(boxB);
                    }

                    // Exact lower bound on local defects at v: shared=3 face groups and duplicate-index triangles
                    // depend only on vertex IDs and cannot be eliminated by any move of v in R^3.
                    int defectFloor = compute_incident_defect_floor(incident, tris);

                    int curDef = count_local_defects(incident, workPos, tris, nearbyIdxBuf, nearbyTriBuf, nearbyBoxBuf,
                        incTriBuf, incBoxBuf, incExactDegBuf, cDiag, int.MaxValue);
                    if (curDef <= defectFloor)
                        continue;

                    double maxAbsCoord = MathUtil.MaxExact(Math.Abs(oPos.x), MathUtil.MaxExact(Math.Abs(oPos.y), Math.Abs(oPos.z)));
                    double baseStep = ulp_exact(maxAbsCoord);
                    if (cDiag > 0 && is_finite(cDiag)) {
                        double diagStep = ExactMeshBoolean.ldexp_exact(1.0, ExactMeshBoolean.ilogb_pos(cDiag) - 52);
                        if (diagStep > baseStep) baseStep = diagStep;
                    }
                    if (!(baseStep > 0) || !is_finite(baseStep))
                        continue;

                    int bestDef = curDef;
                    Vector3d bestPos = curPos;
                    int vertCandCount = 0;
                    int candCap = MaxRoundingCandidatesPerVertex;

                    // Power-of-two scale-invariant step ladder up to d2.
                    double step = baseStep;
                    for (int sIdx = 0; sIdx < 48 && step <= d2; ++sIdx) {
                        bool done = false;
                        for (int di = 0; di < Directions26.Length; ++di) {
                            Vector3d dir = Directions26[di];
                            Vector3d cand = new Vector3d(curPos.x + dir.x * step, curPos.y + dir.y * step, curPos.z + dir.z * step);
                            if (cand.x == curPos.x && cand.y == curPos.y && cand.z == curPos.z)
                                continue;
                            if (!is_finite_vec(cand) || !within_orig_bounds(v, cand, origPos, vComp, compMaxAbs, compDiag, mergedVerts))
                                continue;
                            if (candCap > 0 && vertCandCount >= candCap) {
                                inc_count("partition_r2_work_cap_hits");
                                done = true;
                                break;
                            }
                            vertCandCount++;
                            inc_count("partition_r2_candidates");
                            workPos[v] = cand;
                            int cDef = count_local_defects(incident, workPos, tris, nearbyIdxBuf, nearbyTriBuf, nearbyBoxBuf,
                                incTriBuf, incBoxBuf, incExactDegBuf, cDiag, bestDef);
                            if (cDef < bestDef) {
                                bestDef = cDef;
                                bestPos = cand;
                                if (bestDef <= defectFloor) {
                                    done = true;
                                    break;
                                }
                            }
                        }
                        if (done) break;
                        double nextStep = ExactMeshBoolean.ldexp_exact(step, 1);
                        if (nextStep <= step || !is_finite(nextStep)) break;
                        step = nextStep;
                    }

                    workPos[v] = bestPos;
                    if (bestDef < curDef)
                        anyMoved = true;
                }

                // If degenerate slivers still remain on short junction edges (<= d2), drain valid coupled junction-edge
                // collapses across all incident sheets via an in-place local worklist (strict per-sheet manifold link
                // condition + global exact non-intersection; O(deg) per collapse, single array/tree compaction at end).
                if (degenTris.Count > 0) {
                    if (try_coupled_edge_collapse(workPos, origPos, vComp, compMaxAbs, compDiag,
                        mergedVerts, ref tris, ref sheets, ref prov, degenTris, ref vertTris, ref tree, queryBuf))
                        anyMoved = true;
                }

                audit_global(workPos, tris, sheets, sheetKeys, vComp, compDiag, out degenTris, out crossingPairs, out sharedThreeHits);
                if (degenTris.Count == 0 && crossingPairs.Count == 0)
                    return;
                if (!anyMoved)
                    return;
            }
        }

        internal static int compute_incident_defect_floor(List<int> incident, Index3i[] tris)
        {
            int n = incident.Count;
            int floor = 0;
            var counted = new bool[n];
            for (int k = 0; k < n; ++k) {
                if (counted[k]) continue;
                Index3i tA = tris[incident[k]];
                if (tA.a == tA.b || tA.b == tA.c || tA.c == tA.a) {
                    counted[k] = true;
                    floor++;
                    continue;
                }
                int groupSize = 1;
                for (int k2 = k + 1; k2 < n; ++k2) {
                    if (counted[k2]) continue;
                    Index3i tB = tris[incident[k2]];
                    if (tB.a == tB.b || tB.b == tB.c || tB.c == tB.a) continue;
                    if (shares_all_three(tA, tB)) {
                        counted[k2] = true;
                        groupSize++;
                    }
                }
                if (groupSize >= 2) {
                    // For a group of m >= 2 incident triangles sharing the same 3 vertex IDs:
                    // if non-exact-degenerate they contribute >= m*(m-1)/2 shared=3 defects;
                    // if exact-degenerate they contribute m degenerate defects.
                    // min(m, m*(m-1)/2) == (m == 2 ? 1 : m) for all m >= 2.
                    floor += groupSize == 2 ? 1 : groupSize;
                }
            }
            return floor;
        }

        static List<int>[] build_vert_tris(int nV, Index3i[] tris)
        {
            var vt = new List<int>[nV];
            for (int i = 0; i < tris.Length; ++i) {
                Index3i t = tris[i];
                if (vt[t.a] == null) vt[t.a] = new List<int>();
                if (vt[t.b] == null) vt[t.b] = new List<int>();
                if (vt[t.c] == null) vt[t.c] = new List<int>();
                vt[t.a].Add(i);
                vt[t.b].Add(i);
                vt[t.c].Add(i);
            }
            return vt;
        }

        static int count_local_defects(
            List<int> incident, Vector3d[] pos, Index3i[] tris,
            List<Index3i> nearbyIdx, List<Triangle3d> nearbyTri, List<AxisAlignedBox3d> nearbyBox,
            List<Triangle3d> incTriBuf, List<AxisAlignedBox3d> incBoxBuf, List<bool> incExactDegBuf,
            double compDiag, int abortAt)
        {
            int incCount = incident.Count;
            incTriBuf.Clear();
            incBoxBuf.Clear();
            incExactDegBuf.Clear();

            int defects = 0;
            for (int k = 0; k < incCount; ++k) {
                Index3i t = tris[incident[k]];
                Vector3d pa = pos[t.a], pb = pos[t.b], pc = pos[t.c];
                var triA = new Triangle3d(pa, pb, pc);
                bool dupIdx = t.a == t.b || t.b == t.c || t.c == t.a;
                bool exactDeg = dupIdx || ExactTriangleIntersection.IsDegenerate(ref triA);
                if (exactDeg || is_area_degenerate_tri(pa, pb, pc, compDiag)) {
                    defects++;
                    if (defects >= abortAt) return defects;
                }
                var boxA = new AxisAlignedBox3d(pa);
                boxA.Contain(pb);
                boxA.Contain(pc);
                incTriBuf.Add(triA);
                incBoxBuf.Add(boxA);
                incExactDegBuf.Add(exactDeg);
            }

            // 1. Incident-vs-incident pairs (each unordered pair counted once; all shared=3 pairs live here).
            for (int k = 0; k < incCount; ++k) {
                if (incExactDegBuf[k]) continue;
                Index3i tA = tris[incident[k]];
                Triangle3d triA = incTriBuf[k];
                for (int k2 = k + 1; k2 < incCount; ++k2) {
                    Index3i tB = tris[incident[k2]];
                    if (shares_all_three(tA, tB)) {
                        defects++;
                        if (defects >= abortAt) return defects;
                        continue;
                    }
                    if (incExactDegBuf[k2]) continue;
                    Triangle3d triB = incTriBuf[k2];
                    if (TriangleTriangleFilter.IntersectsBeyondShared(tA, ref triA, tB, ref triB)) {
                        defects++;
                        if (defects >= abortAt) return defects;
                    }
                }
            }

            // 2. Incident-vs-nearby non-incident pairs (precomputed boxes, exact-degenerate nearby triangles already skipped).
            int nearbyCount = nearbyIdx.Count;
            for (int k = 0; k < incCount; ++k) {
                if (incExactDegBuf[k]) continue;
                Index3i tA = tris[incident[k]];
                Triangle3d triA = incTriBuf[k];
                AxisAlignedBox3d boxA = incBoxBuf[k];
                for (int q = 0; q < nearbyCount; ++q) {
                    if (!boxes_intersect(boxA, nearbyBox[q])) continue;
                    Triangle3d triB = nearbyTri[q];
                    if (TriangleTriangleFilter.IntersectsBeyondShared(tA, ref triA, nearbyIdx[q], ref triB)) {
                        defects++;
                        if (defects >= abortAt) return defects;
                    }
                }
            }
            return defects;
        }

        static bool is_area_degenerate_tri(Vector3d a, Vector3d b, Vector3d c, double compDiag)
        {
            if (compDiag > 0 && is_finite(compDiag)) {
                int shift = -ExactMeshBoolean.ilogb_pos(compDiag);
                Vector3d ab = scale_vec_pow2(b - a, shift);
                Vector3d ac = scale_vec_pow2(c - a, shift);
                double sDiag = ExactMeshBoolean.ldexp_exact(compDiag, shift);
                if (0.5 * ab.Cross(ac).Length < 1e-12 * sDiag * sDiag)
                    return true;
            }
            return false;
        }

        // Checks the strict per-sheet manifold link condition for collapsing dropV -> keepV across every sheet
        // incident to keepV or dropV (§3.3 req 4): on any sheet touching both keepV and dropV, (keepV, dropV) must
        // be an actual edge of that sheet and link_s(keepV) ∩ link_s(dropV) must equal the exact set of opposite
        // vertices of triangles in s sharing (keepV, dropV).
        static bool check_per_sheet_link_condition(int keepV, int dropV, List<int> combined, Index3i[] tris, int[] sheets)
        {
            var touchedSheets = new List<int>();
            for (int k = 0; k < combined.Count; ++k)
                add_sorted_unique(touchedSheets, sheets[combined[k]]);

            var linkKList = new List<int>();
            var linkDList = new List<int>();
            for (int si = 0; si < touchedSheets.Count; ++si) {
                int s = touchedSheets[si];
                bool hasK = false, hasD = false;
                var linkKCount = new Dictionary<int, int>();
                linkKList.Clear();
                var linkDCount = new Dictionary<int, int>();
                linkDList.Clear();
                var edgeOpp = new HashSet<int>();
                for (int k = 0; k < combined.Count; ++k) {
                    int ti = combined[k];
                    if (sheets[ti] != s) continue;
                    Index3i t = tris[ti];
                    bool tk = (t.a == keepV || t.b == keepV || t.c == keepV);
                    bool td = (t.a == dropV || t.b == dropV || t.c == dropV);
                    if (tk) hasK = true;
                    if (td) hasD = true;
                    if (tk && td) {
                        int opp = t.a ^ t.b ^ t.c ^ keepV ^ dropV;
                        edgeOpp.Add(opp);
                        inc_link_count(linkKCount, linkKList, opp);
                        inc_link_count(linkDCount, linkDList, opp);
                    } else if (tk) {
                        if (t.a != keepV) inc_link_count(linkKCount, linkKList, t.a);
                        if (t.b != keepV) inc_link_count(linkKCount, linkKList, t.b);
                        if (t.c != keepV) inc_link_count(linkKCount, linkKList, t.c);
                    } else if (td) {
                        if (t.a != dropV) inc_link_count(linkDCount, linkDList, t.a);
                        if (t.b != dropV) inc_link_count(linkDCount, linkDList, t.b);
                        if (t.c != dropV) inc_link_count(linkDCount, linkDList, t.c);
                    }
                }
                if (!hasK || !hasD)
                    continue;
                if (edgeOpp.Count == 0)
                    return false; // sheet touches keepV and dropV without an edge between them -> would pinch sheet
                bool keepOnBdry = false;
                for (int li = 0; li < linkKList.Count; ++li) {
                    int w = linkKList[li];
                    if (linkDCount.ContainsKey(w) && !edgeOpp.Contains(w))
                        return false; // common link neighbor not opposite (keepV, dropV) -> non-manifold fin/pinch
                    if (linkKCount[w] == 1)
                        keepOnBdry = true;
                }
                if (edgeOpp.Count == 2 && keepOnBdry) {
                    for (int li = 0; li < linkDList.Count; ++li) {
                        if (linkDCount[linkDList[li]] == 1)
                            return false; // interior chord connecting two sheet-boundary vertices -> would create boundary pinch
                    }
                }
            }
            return true;
        }

        static void inc_link_count(Dictionary<int, int> counts, List<int> keys, int v)
        {
            int c;
            if (!counts.TryGetValue(v, out c)) {
                counts[v] = 1;
                keys.Add(v);
            } else {
                counts[v] = c + 1;
            }
        }

        // Coupled junction-edge collapse across all incident sheets for short slivers (<= d2).
        // Drains all valid collapses in one pass via an in-place worklist (O(deg) per collapse, keeping the
        // D2-padded tree valid via within_orig_bounds) and compacts arrays/vertTris/tree once at the end.
        bool try_coupled_edge_collapse(
            Vector3d[] workPos, Vector3d[] origPos, int[] vComp, double[] compMaxAbs, double[] compDiag,
            List<int>[] mergedVerts,
            ref Index3i[] tris, ref int[] sheets, ref TriangleProvenance[] prov,
            List<int> degenTris, ref List<int>[] vertTris, ref TriangleBoxTree tree, List<int> queryBuf)
        {
            var workQueue = new List<int>(degenTris.Count);
            var inQueue = new bool[tris.Length];
            for (int di = 0; di < degenTris.Count; ++di) {
                int ti = degenTris[di];
                inQueue[ti] = true;
                workQueue.Add(ti);
            }

            bool anyCollapsed = false;

            for (int qi = 0; qi < workQueue.Count; ++qi) {
                int dtIdx = workQueue[qi];
                inQueue[dtIdx] = false;
                Index3i dt = tris[dtIdx];
                if (dt.a < 0)
                    continue;
                double cDiag = compDiag[vComp[dt.a]];
                if (!(cDiag > 0) || !is_finite(cDiag))
                    continue;
                if (!is_degenerate_tri(workPos[dt.a], workPos[dt.b], workPos[dt.c], cDiag))
                    continue;

                // Order all 3 edges of dt by ascending current length.
                int[] eu = { dt.a, dt.b, dt.c };
                int[] ev = { dt.b, dt.c, dt.a };
                double[] elen = {
                    dist_safe(workPos[eu[0]], workPos[ev[0]]),
                    dist_safe(workPos[eu[1]], workPos[ev[1]]),
                    dist_safe(workPos[eu[2]], workPos[ev[2]])
                };
                int[] eOrd = { 0, 1, 2 };
                if (elen[eOrd[0]] > elen[eOrd[1]]) { int tmp = eOrd[0]; eOrd[0] = eOrd[1]; eOrd[1] = tmp; }
                if (elen[eOrd[1]] > elen[eOrd[2]]) { int tmp = eOrd[1]; eOrd[1] = eOrd[2]; eOrd[2] = tmp; }
                if (elen[eOrd[0]] > elen[eOrd[1]]) { int tmp = eOrd[0]; eOrd[0] = eOrd[1]; eOrd[1] = tmp; }

                bool collapsedDt = false;
                for (int ei = 0; ei < 3 && !collapsedDt; ++ei) {
                    int e = eOrd[ei];
                    int u = eu[e], v = ev[e];
                    if (u == v) continue;
                    int lo = u < v ? u : v;
                    int hi = u < v ? v : u;

                    for (int dirTry = 0; dirTry < 2; ++dirTry) {
                        int keepV = dirTry == 0 ? lo : hi;
                        int dropV = dirTry == 0 ? hi : lo;
                        // Enforce cumulative original-position drift bound for dropV and any vertices previously merged into dropV.
                        if (!within_orig_bounds(dropV, workPos[keepV], origPos, vComp, compMaxAbs, compDiag, mergedVerts))
                            continue;

                        List<int> incK = vertTris[keepV];
                        List<int> incD = vertTris[dropV];
                        if (incK == null || incD == null) continue;

                        var combined = new List<int>(incK.Count + incD.Count);
                        var triSet = new HashSet<int>();
                        for (int k = 0; k < incK.Count; ++k) {
                            if (triSet.Add(incK[k])) combined.Add(incK[k]);
                        }
                        for (int k = 0; k < incD.Count; ++k) {
                            if (triSet.Add(incD[k])) combined.Add(incD[k]);
                        }

                        // Strict per-sheet manifold link condition across every incident sheet (§3.3 req 4).
                        if (!check_per_sheet_link_condition(keepV, dropV, combined, tris, sheets))
                            continue;

                        int beforeDeg = 0;
                        for (int k = 0; k < combined.Count; ++k) {
                            Index3i t = tris[combined[k]];
                            if (t.a == t.b || t.b == t.c || t.c == t.a || is_degenerate_tri(workPos[t.a], workPos[t.b], workPos[t.c], cDiag))
                                beforeDeg++;
                        }

                        var newTris = new List<Index3i>(combined.Count);
                        for (int k = 0; k < combined.Count; ++k) {
                            int ti = combined[k];
                            Index3i t = tris[ti];
                            int a = t.a == dropV ? keepV : t.a;
                            int b = t.b == dropV ? keepV : t.b;
                            int c = t.c == dropV ? keepV : t.c;
                            if (a == b || b == c || c == a)
                                continue;
                            newTris.Add(new Index3i(a, b, c));
                        }
                        // dtIdx is in combined and shares edge (keepV, dropV), so >= 1 triangle is always removed.

                        // Reject any collapse that creates a shared=3 double face (same-sheet or cross-sheet)
                        // or any exact-degenerate triangle, and require strict decrease in degenerate count.
                        bool linkOk = true;
                        int afterDeg = 0;
                        for (int p = 0; p < newTris.Count && linkOk; ++p) {
                            Index3i nt = newTris[p];
                            var triA = new Triangle3d(workPos[nt.a], workPos[nt.b], workPos[nt.c]);
                            if (ExactTriangleIntersection.IsDegenerate(ref triA)) {
                                linkOk = false;
                                break;
                            }
                            if (is_degenerate_tri(workPos[nt.a], workPos[nt.b], workPos[nt.c], cDiag))
                                afterDeg++;
                            for (int q = p + 1; q < newTris.Count; ++q) {
                                if (shares_all_three(nt, newTris[q])) {
                                    linkOk = false;
                                    break;
                                }
                            }
                        }
                        if (!linkOk || afterDeg >= beforeDeg) continue;

                        var ringBox = AxisAlignedBox3d.Empty;
                        for (int p = 0; p < newTris.Count; ++p) {
                            Index3i nt = newTris[p];
                            ringBox.Contain(workPos[nt.a]); ringBox.Contain(workPos[nt.b]); ringBox.Contain(workPos[nt.c]);
                        }
                        queryBuf.Clear();
                        if (newTris.Count > 0)
                            tree.Query(ringBox, queryBuf);
                        for (int p = 0; p < newTris.Count && linkOk; ++p) {
                            Index3i tA = newTris[p];
                            var triA = new Triangle3d(workPos[tA.a], workPos[tA.b], workPos[tA.c]);
                            var boxA = new AxisAlignedBox3d(triA.V0);
                            boxA.Contain(triA.V1); boxA.Contain(triA.V2);
                            for (int q = p + 1; q < newTris.Count; ++q) {
                                Index3i tB = newTris[q];
                                var triB = new Triangle3d(workPos[tB.a], workPos[tB.b], workPos[tB.c]);
                                if (TriangleTriangleFilter.IntersectsBeyondShared(tA, ref triA, tB, ref triB)) {
                                    linkOk = false; break;
                                }
                            }
                            for (int q = 0; q < queryBuf.Count && linkOk; ++q) {
                                int ext = queryBuf[q];
                                if (triSet.Contains(ext)) continue;
                                Index3i tB = tris[ext];
                                if (tB.a < 0) continue;
                                if (shares_all_three(tA, tB)) { linkOk = false; break; }
                                var triB = new Triangle3d(workPos[tB.a], workPos[tB.b], workPos[tB.c]);
                                var boxB = new AxisAlignedBox3d(triB.V0);
                                boxB.Contain(triB.V1); boxB.Contain(triB.V2);
                                if (!boxes_intersect(boxA, boxB)) continue;
                                if (ExactTriangleIntersection.IsDegenerate(ref triB)) continue;
                                if (TriangleTriangleFilter.IntersectsBeyondShared(tA, ref triA, tB, ref triB)) {
                                    linkOk = false; break;
                                }
                            }
                        }
                        if (!linkOk) continue;

                        // Commit coupled collapse in place across all incident sheets (O(deg)), merge original-position
                        // bounds onto keepV (keeping the D2-padded tree conservatively valid), and enqueue rewritten slivers.
                        if (mergedVerts[keepV] == null) mergedVerts[keepV] = new List<int>();
                        mergedVerts[keepV].Add(dropV);
                        if (mergedVerts[dropV] != null) {
                            for (int k = 0; k < mergedVerts[dropV].Count; ++k)
                                mergedVerts[keepV].Add(mergedVerts[dropV][k]);
                            mergedVerts[dropV] = null;
                        }

                        for (int k = 0; k < combined.Count; ++k) {
                            int ti = combined[k];
                            Index3i t = tris[ti];
                            int a = t.a == dropV ? keepV : t.a;
                            int b = t.b == dropV ? keepV : t.b;
                            int c = t.c == dropV ? keepV : t.c;
                            if (a == b || b == c || c == a) {
                                tris[ti] = new Index3i(-1, -1, -1);
                                if (t.a != dropV) vertTris[t.a].Remove(ti);
                                if (t.b != dropV) vertTris[t.b].Remove(ti);
                                if (t.c != dropV) vertTris[t.c].Remove(ti);
                            } else if (t.a == dropV || t.b == dropV || t.c == dropV) {
                                tris[ti] = new Index3i(a, b, c);
                                incK.Add(ti);
                                if (!inQueue[ti] && is_degenerate_tri(workPos[a], workPos[b], workPos[c], cDiag)) {
                                    inQueue[ti] = true;
                                    workQueue.Add(ti);
                                }
                            }
                        }
                        incD.Clear();
                        anyCollapsed = true;
                        collapsedDt = true;
                        break;
                    }
                }
            }

            if (!anyCollapsed)
                return false;

            var keptTris = new List<Index3i>(tris.Length);
            var keptSheets = new List<int>(tris.Length);
            var keptProv = prov != null ? new List<TriangleProvenance>(tris.Length) : null;
            for (int ti = 0; ti < tris.Length; ++ti) {
                Index3i t = tris[ti];
                if (t.a < 0) continue;
                keptTris.Add(t);
                keptSheets.Add(sheets[ti]);
                if (keptProv != null) keptProv.Add(prov[ti]);
            }
            tris = keptTris.ToArray();
            sheets = keptSheets.ToArray();
            if (keptProv != null) prov = keptProv.ToArray();
            vertTris = build_vert_tris(workPos.Length, tris);
            tree = build_padded_tri_tree(workPos, origPos, vComp, compMaxAbs, compDiag, tris);
            return true;
        }

        // Certified 4-ulp thin-cell absorption predicate (§3.3 req 5): requires strictly positive exact signed volume
        // (volSign > 0, excluding unbounded exterior void and inward cavity shells), strictly positive area lower bound,
        // and certified upper bound Hi(2 * |V| / A) <= 4 * ulp(cellMaxAbs).
        internal static bool IsCellThicknessAbsorbable(int volSign, ExactInterval volIv, ExactInterval areaIv, double cellMaxAbs)
        {
            if (volSign <= 0 || !(areaIv.Lo > 0))
                return false;
            double absVHi = MathUtil.MaxExact(Math.Abs(volIv.Lo), Math.Abs(volIv.Hi));
            ExactInterval absVIv = new ExactInterval(0.0, absVHi);
            ExactInterval thickIv = (ExactInterval.Of(2.0) * absVIv) / areaIv;
            double thresh = 4.0 * ulp_exact(cellMaxAbs);
            return !(double.IsNaN(thickIv.Hi) || double.IsInfinity(thickIv.Hi) || thickIv.Hi > thresh);
        }

        // Certified 4-ulp thin-cell absorption for shared=3 collapsed cells, inverted rounded shells, and remaining
        // degenerate/crossing defect sheets (§3.3 req 5, B1, #2077).
        // Operates on the persistent initial ExactMeshCells and mutates cellMat in place so AbsorbedCells IDs stay unique.
        bool try_absorb_thin_defect_cells(
            ExactMeshArrangement arr,
            List<KeptPiece> initialPieces,
            ExactMeshCells cells,
            int[] cellMat,
            Vector3d[] roundedPos,
            List<SharedThreeHit> hits,
            List<int> invertedMaterials,
            List<AxisAlignedBox3d> invertedShellBoxes,
            List<DefectSheetBox> defectSheetBoxes,
            List<int> absorbedList,
            out List<KeptPiece> nextKept)
        {
            nextKept = null;
            int numCells = cells.CellCount;

            // Union adjacent original cells that currently share the same material (from prior absorption passes)
            // so every active merged group has a strictly closed boundary for exact divergence volume integration.
            var cellGroup = new int[numCells];
            for (int c = 0; c < numCells; ++c)
                cellGroup[c] = c;
            for (int k = 0; k < initialPieces.Count; ++k) {
                int cf = cells.Cell[2 * k];
                int cb = cells.Cell[2 * k + 1];
                if (cellMat[cf] == cellMat[cb])
                    uf_union(cellGroup, cf, cb);
            }

            // Collect currently active boundary pieces per merged group root, plus indexed lookup by sheet key and material
            // so candidate discovery runs in O(cells + hits * local_degree) rather than O(hits * cells).
            var cellPieceIds = new List<int>[numCells];
            var cellPieceOutward = new List<bool>[numCells];
            var cellPieceSheet = new List<Index2i>[numCells];
            for (int c = 0; c < numCells; ++c) {
                cellPieceIds[c] = new List<int>();
                cellPieceOutward[c] = new List<bool>();
                cellPieceSheet[c] = new List<Index2i>();
            }
            var sheetToGroups = new Dictionary<long, List<int>>(EdgeKeyComparer.Instance);
            var matToGroups = new Dictionary<int, List<int>>();
            for (int k = 0; k < initialPieces.Count; ++k) {
                int cf = cells.Cell[2 * k];
                int cb = cells.Cell[2 * k + 1];
                int mf = cellMat[cf];
                int mb = cellMat[cb];
                if (mf == mb) continue;
                int gf = uf_find(cellGroup, cf);
                int gb = uf_find(cellGroup, cb);
                Index2i sheetKey = mb > mf ? new Index2i(mb, mf) : new Index2i(mf, mb);
                long skLong = ((long)sheetKey.a << 32) | (uint)sheetKey.b;
                // Initial piece normal points from cb into cf: outward from gb, inward to gf.
                cellPieceIds[gb].Add(k);
                cellPieceOutward[gb].Add(true);
                cellPieceSheet[gb].Add(sheetKey);
                cellPieceIds[gf].Add(k);
                cellPieceOutward[gf].Add(false);
                cellPieceSheet[gf].Add(sheetKey);

                List<int> sg;
                if (!sheetToGroups.TryGetValue(skLong, out sg))
                    sheetToGroups[skLong] = sg = new List<int>(4);
                add_sorted_unique(sg, gb);
                add_sorted_unique(sg, gf);

                List<int> mgB;
                if (!matToGroups.TryGetValue(mb, out mgB))
                    matToGroups[mb] = mgB = new List<int>(4);
                add_sorted_unique(mgB, gb);
                List<int> mgF;
                if (!matToGroups.TryGetValue(mf, out mgF))
                    matToGroups[mf] = mgF = new List<int>(4);
                add_sorted_unique(mgF, gf);
            }

            // Precompute rounded bounding boxes of merged cell groups on demand (padded by each cell's own component D2)
            // so only groups spatially incident to an actual colliding shared=3 face, inverted shell, or defect sheet are evaluated.
            var cellHasBox = new bool[numCells];
            var cellBoxes = new AxisAlignedBox3d[numCells];
            var cellMaxAbsCache = new double[numCells];

            void EnsureCellBox(int g)
            {
                if (cellHasBox[g]) return;
                cellHasBox[g] = true;
                var cellPts = new List<int>();
                var cellPtSet = new HashSet<int>();
                var cPieces = cellPieceIds[g];
                for (int k = 0; k < cPieces.Count; ++k) {
                    Index3i t = initialPieces[cPieces[k]].Tri;
                    if (cellPtSet.Add(t.a)) cellPts.Add(t.a);
                    if (cellPtSet.Add(t.b)) cellPts.Add(t.b);
                    if (cellPtSet.Add(t.c)) cellPts.Add(t.c);
                }
                Vector3d[] rPts = arr.PointsToVectors(cellPts);
                var box = AxisAlignedBox3d.Empty;
                double maxA = 0;
                double cellPad = 0;
                for (int k = 0; k < rPts.Length; ++k) {
                    Vector3d p = rPts[k];
                    box.Contain(p);
                    double ma = MathUtil.MaxExact(Math.Abs(p.x), MathUtil.MaxExact(Math.Abs(p.y), Math.Abs(p.z)));
                    if (ma > maxA) maxA = ma;
                    double pb;
                    if (lastExactPtBound.TryGetValue(cellPts[k], out pb) && is_finite(pb) && pb > cellPad)
                        cellPad = pb;
                }
                if (cellPad > 0 && is_finite(cellPad) && box.Min.x <= box.Max.x)
                    box = expand_box(box, cellPad);
                cellBoxes[g] = box;
                cellMaxAbsCache[g] = maxA;
            }

            // 1. Identify candidate merged group roots incident to colliding shared=3 (SheetA, SheetB) pairs.
            var candGroups = new List<int>();
            var candSheetPairs = new Dictionary<int, List<Index2i>>();
            for (int h = 0; h < hits.Count; ++h) {
                SharedThreeHit hit = hits[h];
                Index2i sA = hit.SheetA, sB = hit.SheetB;
                long skA = ((long)sA.a << 32) | (uint)sA.b;
                long skB = ((long)sB.a << 32) | (uint)sB.b;
                // (groupsB initialised: Stryker's mutants of the condition below would otherwise not compile, CS0165)
                List<int> groupsA, groupsB = null;
                if (!sheetToGroups.TryGetValue(skA, out groupsA) || !sheetToGroups.TryGetValue(skB, out groupsB))
                    continue;
                var hitBox = new AxisAlignedBox3d(roundedPos[hit.A]);
                hitBox.Contain(roundedPos[hit.B]);
                hitBox.Contain(roundedPos[hit.C]);

                var common = new List<int>(2);
                if (sA.a == sB.a || sA.a == sB.b) add_sorted_unique(common, sA.a);
                if (sA.b == sB.a || sA.b == sB.b) add_sorted_unique(common, sA.b);

                // Intersect sorted lists groupsA and groupsB in O(|groupsA| + |groupsB|).
                int ia = 0, ib = 0;
                while (ia < groupsA.Count && ib < groupsB.Count) {
                    int ga = groupsA[ia], gb = groupsB[ib];
                    if (ga < gb) { ia++; continue; }
                    if (gb < ga) { ib++; continue; }
                    ia++; ib++;
                    int g = ga;
                    int gm = cellMat[g];
                    bool matMatch = false;
                    for (int ci = 0; ci < common.Count; ++ci)
                        if (common[ci] == gm) { matMatch = true; break; }
                    if (!matMatch || cellPieceIds[g].Count == 0)
                        continue;
                    EnsureCellBox(g);
                    if (!boxes_intersect(cellBoxes[g], hitBox))
                        continue;
                    add_sorted_unique(candGroups, g);
                    List<Index2i> sp;
                    if (!candSheetPairs.TryGetValue(g, out sp))
                        candSheetPairs[g] = sp = new List<Index2i>();
                    sp.Add(sA);
                    sp.Add(sB);
                }
            }

            // 2. Also add candidate merged group roots for inverted / zero-volume rounded material shells (B1):
            // only cells whose exact thickness is <= 4 * ulp(cellMaxAbs) are ever absorbed.
            if (invertedMaterials != null && invertedShellBoxes != null && invertedMaterials.Count > 0) {
                for (int imi = 0; imi < invertedMaterials.Count; ++imi) {
                    int m = invertedMaterials[imi];
                    List<int> mGroups;
                    if (!matToGroups.TryGetValue(m, out mGroups))
                        continue;
                    for (int gi = 0; gi < mGroups.Count; ++gi) {
                        int g = mGroups[gi];
                        if (cellPieceIds[g].Count == 0) continue;
                        EnsureCellBox(g);
                        bool hitsInvBox = false;
                        for (int bi = 0; bi < invertedShellBoxes.Count; ++bi) {
                            if (boxes_intersect(cellBoxes[g], invertedShellBoxes[bi])) {
                                hitsInvBox = true;
                                break;
                            }
                        }
                        if (!hitsInvBox) continue;
                        add_sorted_unique(candGroups, g);
                        List<Index2i> sp;
                        if (!candSheetPairs.TryGetValue(g, out sp))
                            candSheetPairs[g] = sp = new List<Index2i>();
                        var cSheets = cellPieceSheet[g];
                        for (int k = 0; k < cSheets.Count; ++k)
                            sp.Add(cSheets[k]);
                    }
                }
            }

            // 3. Also add candidate merged group roots incident to sheets with remaining degenerate triangles or
            // crossing pairs (#2077); only cells whose exact thickness is <= 4 * ulp(cellMaxAbs) are ever absorbed.
            for (int di = 0; di < defectSheetBoxes.Count; ++di) {
                DefectSheetBox dsb = defectSheetBoxes[di];
                long skLong = ((long)dsb.Sheet.a << 32) | (uint)dsb.Sheet.b;
                List<int> sGroups;
                if (!sheetToGroups.TryGetValue(skLong, out sGroups))
                    continue;
                for (int gi = 0; gi < sGroups.Count; ++gi) {
                    int g = sGroups[gi];
                    EnsureCellBox(g);
                    if (!boxes_intersect(cellBoxes[g], dsb.Box))
                        continue;
                    add_sorted_unique(candGroups, g);
                    List<Index2i> sp;
                    if (!candSheetPairs.TryGetValue(g, out sp)) {
                        candSheetPairs[g] = sp = new List<Index2i>();
                        var cSheets = cellPieceSheet[g];
                        for (int k = 0; k < cSheets.Count; ++k)
                            sp.Add(cSheets[k]);
                    }
                }
            }

            bool absorbedAny = false;
            var newCellMat = (int[])cellMat.Clone();
            var absorbedGroups = new bool[numCells];
            var absorbedSet = new HashSet<int>();
            for (int i = 0; i < absorbedList.Count; ++i)
                absorbedSet.Add(absorbedList[i]);

            for (int ci = 0; ci < candGroups.Count; ++ci) {
                int g = candGroups[ci];
                int curMat = newCellMat[g];
                if (curMat < 0) continue;

                // Defer if an adjacent group was already absorbed in this pass so two touching sub-4-ulp cells
                // cannot swap materials in one pass without making progress (#2077).
                bool adjAbsorbed = false;
                var cPieces = cellPieceIds[g];
                for (int k = 0; k < cPieces.Count; ++k) {
                    int pk = cPieces[k];
                    int gf = uf_find(cellGroup, cells.Cell[2 * pk]);
                    int gb = uf_find(cellGroup, cells.Cell[2 * pk + 1]);
                    int otherG = (gf == g) ? gb : gf;
                    if (absorbedGroups[otherG]) {
                        adjAbsorbed = true;
                        break;
                    }
                }
                if (adjAbsorbed)
                    continue;

                // Compute certified exact signed volume & surface area enclosures for closed region group g.
                ExactInterval volIv, areaIv;
                int volSign;
                compute_cell_exact_volume_and_area(arr, initialPieces, cPieces, cellPieceOutward[g], out volIv, out areaIv, out volSign);
                EnsureCellBox(g);
                double cellMaxAbs = cellMaxAbsCache[g];
                if (!IsCellThicknessAbsorbable(volSign, volIv, areaIv, cellMaxAbs))
                    continue; // exterior/zero-volume, undecided, or exceeds 4-ulp threshold -> never absorb!

                // Collect N(g): distinct neighbor materials across candidate incident sheets (excluding curMat).
                var nbrMats = new List<int>();
                var sp = candSheetPairs[g];
                for (int k = 0; k < sp.Count; ++k) {
                    if (sp[k].a != curMat) add_sorted_unique(nbrMats, sp[k].a);
                    if (sp[k].b != curMat) add_sorted_unique(nbrMats, sp[k].b);
                }
                if (nbrMats.Count == 0)
                    continue;

                int targetMat = pick_absorption_target(arr, initialPieces, cPieces, cellPieceSheet[g], curMat, nbrMats, cellMaxAbs);
                for (int c = 0; c < numCells; ++c) {
                    if (uf_find(cellGroup, c) != g) continue;
                    newCellMat[c] = targetMat;
                    if (absorbedSet.Add(c))
                        absorbedList.Add(c);
                }
                absorbedGroups[g] = true;
                absorbedAny = true;
            }

            if (!absorbedAny)
                return false;

            // Commit updated cell materials into persistent cellMat and rebuild active kept pieces from initialPieces.
            for (int c = 0; c < numCells; ++c)
                cellMat[c] = newCellMat[c];

            nextKept = new List<KeptPiece>(initialPieces.Count);
            for (int k = 0; k < initialPieces.Count; ++k) {
                int fm = cellMat[cells.Cell[2 * k]];
                int bm = cellMat[cells.Cell[2 * k + 1]];
                if (fm == bm) continue;
                var kp = initialPieces[k];
                if (fm > bm) {
                    int tmp = bm; bm = fm; fm = tmp;
                    kp.Tri = new Index3i(kp.Tri.a, kp.Tri.c, kp.Tri.b);
                    kp.Flipped = !kp.Flipped;
                }
                kp.BackMat = bm;
                kp.FrontMat = fm;
                nextKept.Add(kp);
            }
            return true;
        }

        int pick_absorption_target(ExactMeshArrangement arr, List<KeptPiece> pieces, List<int> cPieces, List<Index2i> cSheets,
            int curMat, List<int> nbrMats, double cellMaxAbs)
        {
            if (Rule == PartitionMaterialRule.LowestIndexWins) {
                for (int i = 0; i < nbrMats.Count; ++i)
                    if (nbrMats[i] > 0) return nbrMats[i];
                return 0;
            }
            if (Rule == PartitionMaterialRule.HighestIndexWins) {
                for (int i = nbrMats.Count - 1; i >= 0; --i)
                    if (nbrMats[i] > 0) return nbrMats[i];
                return 0;
            }
            // ExactOccupancyMask / Custom: largest shared interface area in power-of-two normalized double frame;
            // equal-area ties broken by smallest non-zero material ID (0 only when all neighbors are 0).
            int normShift = (cellMaxAbs > 0 && is_finite(cellMaxAbs)) ? -ExactMeshBoolean.ilogb_pos(cellMaxAbs) : 0;
            var areaByMat = new double[nbrMats.Count];
            var triIds = new List<int>(3) { 0, 0, 0 };
            for (int k = 0; k < cPieces.Count; ++k) {
                Index2i sk = cSheets[k];
                int other = (sk.a == curMat) ? sk.b : sk.a;
                int idx = -1;
                for (int j = 0; j < nbrMats.Count; ++j)
                    if (nbrMats[j] == other) { idx = j; break; }
                if (idx < 0) continue;
                var kp = pieces[cPieces[k]];
                triIds[0] = kp.Tri.a; triIds[1] = kp.Tri.b; triIds[2] = kp.Tri.c;
                Vector3d[] pts = arr.PointsToVectors(triIds);
                Vector3d a = scale_vec_pow2(pts[0], normShift);
                Vector3d b = scale_vec_pow2(pts[1], normShift);
                Vector3d c = scale_vec_pow2(pts[2], normShift);
                areaByMat[idx] += 0.5 * (b - a).Cross(c - a).Length;
            }
            int bestMat = -1;
            double bestArea = -1.0;
            for (int i = 0; i < nbrMats.Count; ++i) {
                int m = nbrMats[i];
                if (m == 0) continue;
                if (bestMat < 0 || areaByMat[i] > bestArea || (areaByMat[i] == bestArea && m < bestMat)) {
                    bestMat = m;
                    bestArea = areaByMat[i];
                }
            }
            return bestMat >= 0 ? bestMat : 0;
        }

        static Vector3d scale_vec_pow2(Vector3d v, int shift)
        {
            if (shift == 0) return v;
            return new Vector3d(
                ExactMeshBoolean.ldexp_exact(v.x, shift),
                ExactMeshBoolean.ldexp_exact(v.y, shift),
                ExactMeshBoolean.ldexp_exact(v.z, shift));
        }

        static SharedThreeWitness[] build_shared_three_witnesses(Vector3d[] pos, List<SharedThreeHit> hits)
        {
            if (hits.Count == 0) return new SharedThreeWitness[0];
            var list = new List<SharedThreeWitness>(hits.Count);
            for (int i = 0; i < hits.Count; ++i) {
                var h = hits[i];
                list.Add(new SharedThreeWitness(pos[h.A], pos[h.B], pos[h.C], h.SheetA, h.SheetB));
            }
            list.Sort((x, y) => {
                int c = compare_sheet_key(x.SheetA, y.SheetA); if (c != 0) return c;
                c = compare_sheet_key(x.SheetB, y.SheetB); if (c != 0) return c;
                c = compare_vec(x.A, y.A); if (c != 0) return c;
                c = compare_vec(x.B, y.B); if (c != 0) return c;
                return compare_vec(x.C, y.C);
            });
            return list.ToArray();
        }

        static int compare_vec(Vector3d a, Vector3d b)
        {
            int c = a.x.CompareTo(b.x); if (c != 0) return c;
            c = a.y.CompareTo(b.y); if (c != 0) return c;
            return a.z.CompareTo(b.z);
        }

        bool build_complex_output(List<Index2i> sheetKeys, Vector3d[] pos, Index3i[] tris, int[] sheets, TriangleProvenance[] prov)
        {
            var complex = new NTMesh3();
            complex.EnableTriangleGroups(0);

            var gToC = new int[pos.Length];
            for (int i = 0; i < gToC.Length; ++i) gToC[i] = -1;

            // Mark referenced vertices and append in deterministic ascending global vertex ID order.
            var used = new bool[pos.Length];
            for (int i = 0; i < tris.Length; ++i) {
                used[tris[i].a] = true;
                used[tris[i].b] = true;
                used[tris[i].c] = true;
            }
            for (int g = 0; g < pos.Length; ++g)
                if (used[g]) gToC[g] = complex.AppendVertex(pos[g]);

            var ifaceList = new List<Index2i>(tris.Length);
            var provList = TrackFaceProvenance ? new List<TriangleProvenance>(tris.Length) : null;
            var matIds = new List<int>();

            for (int i = 0; i < tris.Length; ++i) {
                Index3i t = tris[i];
                int tid = complex.AppendTriangle(gToC[t.a], gToC[t.b], gToC[t.c], sheets[i]);
                if (tid < 0)
                    return fail(PartitionStatus.RoundingNotClean, "NTMesh3 failed to append complex triangle (degenerate face or vertex valence limit exceeded)");
                while (ifaceList.Count <= tid) ifaceList.Add(new Index2i(0, 0));
                Index2i sk = sheetKeys[sheets[i]];
                ifaceList[tid] = sk;
                if (sk.a > 0) add_sorted_unique(matIds, sk.a);
                if (sk.b > 0) add_sorted_unique(matIds, sk.b);
                if (provList != null) {
                    while (provList.Count <= tid) provList.Add(TriangleProvenance.None);
                    provList[tid] = prov[i];
                }
            }

            Complex = complex;
            InterfaceMaterials = ifaceList.ToArray();
            ResultProvenance = provList != null ? provList.ToArray() : null;
            MaterialIds = matIds.ToArray();
            if (Rule == PartitionMaterialRule.ExactOccupancyMask && OccupancyMaskOfMaterial != null) {
                var liveMasks = new Dictionary<int, bool[]>(matIds.Count);
                for (int i = 0; i < matIds.Count; ++i) {
                    int m = matIds[i];
                    bool[] mask;
                    if (OccupancyMaskOfMaterial.TryGetValue(m, out mask))
                        liveMasks[m] = mask;
                }
                OccupancyMaskOfMaterial = liveMasks;
            }
            return true;
        }

        /// <summary>
        /// Extracts the closed, 2-manifold <see cref="DMesh3"/> for a single material ID (<c>materialId &gt; 0</c>)
        /// with outward normals and bit-identical vertex coordinates on shared interfaces. Self-contacting non-manifold
        /// edges or pinch vertices of the same material are split deterministically so the returned mesh is always 2-manifold.
        /// </summary>
        /// <param name="materialId">Positive material ID to extract.</param>
        /// <returns>Closed 2-manifold <see cref="DMesh3"/> (empty if <see cref="Complex"/> is null or the material is absent).</returns>
        [MethodImpl(JitHints.Optimize)]
        public DMesh3 ExtractMaterial(int materialId)
        {
            var result = new DMesh3();
            if (Status != PartitionStatus.Success || Complex == null || InterfaceMaterials == null || materialId <= 0)
                return result;

            var matTris = new List<Index3i>();
            int maxCT = Complex.MaxTriangleID;
            for (int tid = 0; tid < maxCT; ++tid) {
                if (!Complex.IsTriangle(tid)) continue;
                Index2i im = InterfaceMaterials[tid];
                if (im.a == materialId) {
                    matTris.Add(Complex.GetTriangle(tid));
                } else if (im.b == materialId) {
                    Index3i t = Complex.GetTriangle(tid);
                    matTris.Add(new Index3i(t.a, t.c, t.b));
                }
            }
            if (matTris.Count == 0)
                return result;

            // Build strictly 2-manifold DMesh3 by pairing non-manifold self-contact edges via exact double Orient3d radial order.
            int nT = matTris.Count;
            var slotParent = new int[3 * nT];
            for (int i = 0; i < slotParent.Length; ++i) slotParent[i] = i;

            long[] edgeKeys;
            int[] edgeTri;
            ExactMeshEdgeGroups.GroupEdges(nT, (t) => matTris[t], out edgeKeys, out edgeTri);

            var nmEdgeUV = new List<Index2i>();
            var nmEdgePairs = new List<List<Index2i>>();
            var groupList = new List<int>();
            for (int g0 = 0, g1; g0 < edgeKeys.Length; g0 = g1) {
                long key = edgeKeys[g0];
                g1 = g0 + 1;
                while (g1 < edgeKeys.Length && edgeKeys[g1] == key) g1++;
                int u = (int)(key >> 32), v = (int)(key & 0xFFFFFFFFL);
                groupList.Clear();
                for (int g = g0; g < g1; ++g)
                    if (groupList.Count == 0 || groupList[groupList.Count - 1] != edgeTri[g])
                        groupList.Add(edgeTri[g]);

                if (groupList.Count == 2) {
                    int ta = groupList[0], tb = groupList[1];
                    if (tri_runs(matTris[ta], u, v) != tri_runs(matTris[tb], u, v)) {
                        uf_union(slotParent, slot_of(matTris[ta], ta, u), slot_of(matTris[tb], tb, u));
                        uf_union(slotParent, slot_of(matTris[ta], ta, v), slot_of(matTris[tb], tb, v));
                    }
                } else if (groupList.Count > 2) {
                    var pairs = new List<Index2i>(groupList.Count / 2);
                    pair_nonmanifold_rounded_edge(Complex, matTris, groupList, u, v, slotParent, pairs);
                    if (pairs.Count > 1) {
                        nmEdgeUV.Add(new Index2i(u, v));
                        nmEdgePairs.Add(pairs);
                    }
                }
            }

            // Assign deterministic vertex IDs to each corner slot class. Because slotParent starts per-corner (3 * nT)
            // and only unions corners across paired edges (with colliding pairs split at distinct midpoints below),
            // every vertex class of a closed extracted material forms a single connected umbrella (never a bowtie).
            int[] vids, rootSlot;
            int vertexCount = ExactMeshEdgeGroups.NumberClasses(slotParent, out vids, out rootSlot);
            for (int vid = 0; vid < vertexCount; ++vid) {
                int s0 = rootSlot[vid];
                int cVid = matTris[s0 / 3][s0 % 3];
                result.AppendVertex(Complex.GetVertex(cVid));
            }

            // Where a single material touches itself along an edge and its surface reconnects around both endpoints,
            // distinct pairs receive the same two DMesh3 vertex IDs. Split each colliding pair at its own midpoint vertex
            // (identical coordinates, matching ExactMeshBoolean.assemble) so every edge has valence 2 and the mesh stays closed.
            var splitAt = new Dictionary<int, int>();
            for (int ni = 0; ni < nmEdgeUV.Count; ++ni) {
                int nmU = nmEdgeUV[ni].a, nmV = nmEdgeUV[ni].b;
                List<Index2i> nmPairs = nmEdgePairs[ni];
                var byVertEdge = new Dictionary<long, List<Index2i>>(EdgeKeyComparer.Instance);
                var groups = new List<List<Index2i>>();
                for (int pi = 0; pi < nmPairs.Count; ++pi) {
                    Index2i pair = nmPairs[pi];
                    int va = vids[slot_of(matTris[pair.a], pair.a, nmU)];
                    int vb = vids[slot_of(matTris[pair.a], pair.a, nmV)];
                    long eKey = ExactMeshArrangement.EdgeKey(va, vb);
                    List<Index2i> grp;
                    if (!byVertEdge.TryGetValue(eKey, out grp)) {
                        byVertEdge[eKey] = grp = new List<Index2i>();
                        groups.Add(grp);
                    }
                    grp.Add(pair);
                }
                for (int gi = 0; gi < groups.Count; ++gi) {
                    var grp = groups[gi];
                    if (grp.Count < 2) continue;
                    Vector3d mid = 0.5 * Complex.GetVertex(nmU) + 0.5 * Complex.GetVertex(nmV);
                    for (int pi = 0; pi < grp.Count; ++pi) {
                        Index2i pair = grp[pi];
                        int mVid = result.AppendVertex(mid);
                        for (int side = 0; side < 2; ++side) {
                            int t = side == 0 ? pair.a : pair.b;
                            int ku = slot_of(matTris[t], t, nmU) - 3 * t;
                            int kv = slot_of(matTris[t], t, nmV) - 3 * t;
                            int k = ((ku + 1) % 3 == kv) ? ku : kv;
                            splitAt[3 * t + k] = mVid;
                        }
                    }
                }
            }

            var poly = new List<int>(6);
            for (int t = 0; t < nT; ++t) {
                poly.Clear();
                int first = -1;
                for (int k = 0; k < 3; ++k) {
                    poly.Add(vids[3 * t + k]);
                    int mVid;
                    if (splitAt.TryGetValue(3 * t + k, out mVid)) {
                        if (first < 0) first = poly.Count;
                        poly.Add(mVid);
                    }
                }
                if (first < 0) {
                    int tid = result.AppendTriangle(poly[0], poly[1], poly[2]);
                    if (tid < 0) {
                        Index3i mt = matTris[t];
                        int la = result.AppendVertex(Complex.GetVertex(mt.a));
                        int lb = result.AppendVertex(Complex.GetVertex(mt.b));
                        int lc = result.AppendVertex(Complex.GetVertex(mt.c));
                        result.AppendTriangle(la, lb, lc);
                    }
                } else {
                    int pn = poly.Count;
                    for (int j = 1; j + 1 < pn; ++j)
                        result.AppendTriangle(poly[first], poly[(first + j) % pn], poly[(first + j + 1) % pn]);
                }
            }

            return result;
        }

        static Vector2d proj_drop_axis(Vector3d p, int axis)
        {
            if (axis == 0) return new Vector2d(p.y, p.z);
            if (axis == 1) return new Vector2d(p.z, p.x);
            return new Vector2d(p.x, p.y);
        }

        // Exact radial pairing on rounded double coordinates using ExactPredicates.Orient3d / Orient2d for same-material non-manifold edges.
        static void pair_nonmanifold_rounded_edge(NTMesh3 complex, List<Index3i> tris, List<int> list, int u, int v, int[] slotParent, List<Index2i> outPairs)
        {
            Vector3d pu = complex.GetVertex(u), pv = complex.GetVertex(v);
            if (compare_vec(pu, pv) > 0) {
                int tmp = u; u = v; v = tmp;
                Vector3d tv = pu; pu = pv; pv = tv;
            }

            int n = list.Count;
            var opp = new Vector3d[n];
            var dir = new int[n];
            for (int i = 0; i < n; ++i) {
                Index3i t = tris[list[i]];
                int ov = t.a ^ t.b ^ t.c ^ u ^ v;
                opp[i] = complex.GetVertex(ov);
                dir[i] = tri_runs(t, u, v) ? 1 : -1;
            }

            // Pick first non-collinear opposite vertex and exact projection axis for exact coplanar half-plane classification.
            int refIdx = 0;
            int projAxis = 2;
            int refSign2d = 0;
            for (int ri = 0; ri < n && refSign2d == 0; ++ri) {
                for (int ax = 0; ax < 3; ++ax) {
                    int s = ExactPredicates.Orient2d(proj_drop_axis(pu, ax), proj_drop_axis(pv, ax), proj_drop_axis(opp[ri], ax));
                    if (s != 0) {
                        refIdx = ri;
                        projAxis = ax;
                        refSign2d = s;
                        break;
                    }
                }
            }
            Vector2d pu2 = proj_drop_axis(pu, projAxis);
            Vector2d pv2 = proj_drop_axis(pv, projAxis);

            // Sort indices 0..n-1 by exact CCW angular order around pu -> pv using ExactPredicates.Orient3d.
            // ExactPredicates.Orient3d(pu, pv, a, b) = sign(((pv - pu) x (a - pu)) . (b - pu)).
            // Reference ray is opp[refIdx]. Half-plane class relative to (pu, pv, opp[refIdx]):
            // 0: same half-plane as opp[refIdx], 1: (0, pi) [orient3d > 0], 2: opposite half-plane (pi), 3: (pi, 2pi) [orient3d < 0].
            var half = new int[n];
            for (int i = 0; i < n; ++i) {
                if (i == refIdx) {
                    half[i] = 0;
                    continue;
                }
                int o = ExactPredicates.Orient3d(pu, pv, opp[refIdx], opp[i]);
                if (o > 0) half[i] = 1;
                else if (o < 0) half[i] = 3;
                else {
                    // Coplanar with (pu, pv, opp[refIdx]): exact scale-invariant Orient2d sign on the chosen projection plane.
                    int s = ExactPredicates.Orient2d(pu2, pv2, proj_drop_axis(opp[i], projAxis));
                    half[i] = (s * refSign2d >= 0) ? 0 : 2;
                }
            }

            var ord = new int[n];
            for (int i = 0; i < n; ++i) ord[i] = i;
            Array.Sort(ord, (a, b) => {
                int c = half[a].CompareTo(half[b]);
                if (c != 0) return c;
                if ((half[a] & 1) == 1) {
                    // In open half-plane, a before b (smaller CCW angle) means Orient3d(pu, pv, opp[a], opp[b]) > 0 => return -o.
                    int o = ExactPredicates.Orient3d(pu, pv, opp[a], opp[b]);
                    if (o != 0) return -o;
                }
                return list[a].CompareTo(list[b]);
            });

            var used = new bool[n];
            for (int k = 0; k < n; ++k) {
                int idx = ord[k];
                if (dir[idx] <= 0 || used[k]) continue;
                int prev = (k - 1 + n) % n;
                int pIdx = ord[prev];
                if (dir[pIdx] < 0 && !used[prev]) {
                    int ta = list[idx], tb = list[pIdx];
                    uf_union(slotParent, slot_of(tris[ta], ta, u), slot_of(tris[tb], tb, u));
                    uf_union(slotParent, slot_of(tris[ta], ta, v), slot_of(tris[tb], tb, v));
                    outPairs.Add(new Index2i(ta, tb));
                    used[k] = true; used[prev] = true;
                }
            }
        }
    }
}
