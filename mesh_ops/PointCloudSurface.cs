using System;
using System.Collections.Generic;
using System.Linq;
using g3;

namespace gs
{
    /// <summary>
    /// A surface through an unoriented point cloud with more detail than the alpha wrap (docs/design/POINT_CLOUD_RECONSTRUCTION.md,
    /// step C1). The normals come from <see cref="PointCloudNormals"/> (PCA axes oriented with an alpha wrap); the surface is
    /// the 0.5 iso-surface of the fast winding number of the oriented points (Barill et al. 2018: PointAABBTree3.FastWindingNumber),
    /// each point weighted with the area it stands for (PointCloudNormals.PointArea, from the density of its neighbours), extracted
    /// by marching cubes on a grid of CubeSize.
    ///
    /// Where the cloud has no data the alpha wrap is used instead of the winding number: a grid node whose nearest point is
    /// farther than HoleFactor times the local spacing of that point (a hole, a gap in the sampling, or the empty space far from the
    /// cloud) takes the signed distance to the wrap, blended over half that distance into the winding number field. So a hole is
    /// bridged by the wrap and not by the sagging winding number field, and the winding number is evaluated only within
    /// about 1.5 * HoleFactor local spacings of the points (the narrow band). The result is therefore not guaranteed to enclose the
    /// points (the guarantee of the wrap): it is the iso-surface of a blended field.
    ///
    /// The result is cleaned of small closed components (bubbles of the winding number field of noisy data): components with less
    /// than MinComponentAreaFraction of the area of the largest are removed, and the number removed and their share of the area are
    /// reported (ComponentsRemoved, RemovedAreaFraction). Nothing is removed silently, and a removal must not take data with it: if more
    /// than MaxUncoveredFraction of the points are then farther than CoverFactor local spacings from the result (a small separate object
    /// is not a bubble), the status is DataDropped. The Status is Success only for a single closed, manifold component that covers the data.
    ///
    /// Limits: the surface follows the data to about CubeSize; sharp features are rounded; the normals are only as good as
    /// PointCloudNormals (an open sheet or thin walls have no orientation, the status says so); the cost is that of the grid
    /// (about (extent / CubeSize)^3 nodes with a nearest-point query and, near the data, a winding number evaluation each; the
    /// grid is evaluated in parallel). Compute() can be called again; parallel and serial runs give the same mesh.
    /// </summary>
    public class PointCloudSurface
    {
        public enum SurfaceStatus
        {
            Success = 0,
            /// <summary> the normals stage failed or is not reliable (see NormalsStatus): no surface is built </summary>
            NormalsFailed = 1,
            /// <summary> the iso-surface is empty </summary>
            EmptyResult = 2,
            /// <summary> the result is not a single clean component (closed, manifold, finite, no bowtie, consistently oriented, not inside out: MeshRobustRepair.FindDefects without the self-intersection and degenerate-triangle tests; see Error); Result is set for diagnostics </summary>
            NotClean = 3,
            /// <summary> the grid would have more nodes than MaxGridNodes </summary>
            GridTooLarge = 4,
            /// <summary> more than MaxUncoveredFraction of the points are farther than CoverFactor local spacings from the result: a part of the input is not in it (a small separate object was removed as a bubble, or the field lost a part); Result is set </summary>
            DataDropped = 5,
            /// <summary> an option is out of range (see Error) </summary>
            InvalidOptions = 6
        }

        public IList<Vector3d> Points;

        /// <summary> grid cell size; not positive: Spacing / 2.5 </summary>
        public double CubeSize = 0;
        /// <summary>
        /// the data zone around a point is HoleFactor local spacings; beyond it (blended over the next half) the wrap is used.
        /// Measured on a torus with a removed patch (6000 points): 2.5 let the winding number sag into the hole (max deviation
        /// 0.242 against 0.141 of the wrap), 1.5 gave 0.171, 1.0 gave 0.141 but 4 % of the surface of a clean cloud then comes from
        /// the wrap and 2-3 times as many bubble components appear on noisy data
        /// </summary>
        public double HoleFactor = 1.5;
        /// <summary> components with less than this fraction of the area of the largest are removed (and reported) </summary>
        public double MinComponentAreaFraction = 0.05;
        /// <summary>
        /// stop (GridTooLarge) if the grid has more nodes. The value of every node of the grid is remembered in a dense array of 8 bytes per
        /// node (#1842: marching cubes asks for each node up to four times), allocated for the grid of the run only: 8 bytes times the nodes
        /// with a margin of one layer on each axis, about 162 MB for a cubic grid at the default limit of 20 million nodes and up to 1.5 times
        /// that for a flat one (the remembered winding numbers of the band took about 50 bytes per band node before, so a grid with less than
        /// about 16 % of its nodes in the band needs more memory now; a sphere of 8000 points, 23 % in the band: 23 MB against 32 MB). Above
        /// 2^27 nodes (a raised limit), or if the array cannot be allocated, only the band is remembered, as before: slower, the same result
        /// </summary>
        public long MaxGridNodes = 20000000;
        /// <summary> Success needs at most this fraction of the points farther than CoverFactor local spacings from the result (else DataDropped) </summary>
        public double MaxUncoveredFraction = 0.01;
        public double CoverFactor = 4;
        /// <summary> options of the normals stage (0: chosen by it) </summary>
        public double Alpha = 0, Offset = 0;
        public bool Parallel = true;

        // results
        public SurfaceStatus Status;
        public string Error = "";
        public DMesh3 Result;
        /// <summary> the normals stage with its results (Normals, Confident, Wrap, Spacing, ...) </summary>
        public PointCloudNormals NormalsStage;
        public double Spacing, UsedCubeSize;
        public long GridNodes;
        /// <summary> evaluations of the winding number (the narrow band; marching cubes asks for a node up to 4 times, the evaluations are remembered). Approximate: two threads may evaluate the same node, so it differs a little from run to run (the mesh does not) </summary>
        public long BandNodes;
        /// <summary> the fraction of the points farther than CoverFactor local spacings from the result </summary>
        public double UncoveredFraction;
        public int ComponentsRemoved;
        /// <summary> removed area as a fraction of the area before the cleanup </summary>
        public double RemovedAreaFraction;
        /// <summary> the part of the result area that lies in the no-data zone (where the wrap decides): holes, gaps </summary>
        public double WrapAreaFraction;
        /// <summary> time of the phases in milliseconds: normals, trees, grid, cleanup </summary>
        public Dictionary<string, long> PhaseMilliseconds = new Dictionary<string, long>();

        public PointCloudSurface(IList<Vector3d> points)
        {
            Points = points;
        }

        public bool Compute()
        {
            Result = null; NormalsStage = null; Spacing = UsedCubeSize = 0; GridNodes = 0; BandNodes = 0; DenseNodeCache = false; LatticeNodes = LatticeEvaluations = 0;
            ComponentsRemoved = 0; RemovedAreaFraction = 0; WrapAreaFraction = 0; Error = "";
            PhaseMilliseconds = new Dictionary<string, long>();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            UncoveredFraction = 0;
            Status = SurfaceStatus.NotClean;          // (an exception leaves a status that is not Success)
            string invalid = InvalidOption();
            if (invalid != null) {
                Status = SurfaceStatus.InvalidOptions;
                Error = invalid;        // (one message for all options named only four of the six, #1786)
                return false;
            }

            NormalsStage = new PointCloudNormals(Points) { Alpha = Alpha, Offset = Offset, Parallel = Parallel };
            bool ok = NormalsStage.Compute();
            Spacing = NormalsStage.Spacing;
            PhaseMilliseconds["normals"] = timer.ElapsedMilliseconds; timer.Restart();
            if (!ok) {
                Status = SurfaceStatus.NormalsFailed;
                Error = "normals: " + NormalsStage.Status + " " + NormalsStage.Error;
                return false;
            }

            // unique points with their oriented normals and areas (exact duplicates are one point)
            int n = Points.Count;
            var seen = new Dictionary<Vector3d, int>();
            var ps = new DMesh3(true, false, false, false);
            var area = new List<double>();
            for (int i = 0; i < n; ++i) {
                Vector3d p = Points[i];
                Vector3d key = new Vector3d(p.x + 0.0, p.y + 0.0, p.z + 0.0);        // (-0.0 + 0.0 is +0.0: the same point as PointCloudNormals merges)
                if (seen.ContainsKey(key)) continue;
                seen[key] = i;
                ps.AppendVertex(new NewVertexInfo(p, new Vector3f(NormalsStage.Normals[i])));
                area.Add(NormalsStage.PointArea[i]);
            }
            int m = ps.VertexCount;
            double[] pointSpacing = new double[m];
            for (int i = 0; i < m; ++i) pointSpacing[i] = Math.Sqrt(area[i]);
            var pointTree = new PointAABBTree3(ps, true);
            pointTree.FWNAreaEstimateF = (vid) => area[vid];
            pointTree.FastWindingNumber(ps.GetVertex(0));         // (build the cache before the parallel part)
            DMesh3 wrap = NormalsStage.Wrap;
            var wrapTree = new DMeshAABBTree3(wrap, true);
            wrapTree.FindNearestTriangle(ps.GetVertex(0));

            PhaseMilliseconds["trees"] = timer.ElapsedMilliseconds; timer.Restart();
            UsedCubeSize = CubeSize > 0 ? CubeSize : Spacing / 2.5;
            AxisAlignedBox3d bounds = wrap.CachedBounds;
            bounds.Expand(2 * UsedCubeSize);
            double cells = (Math.Floor(bounds.Width / UsedCubeSize) + 2) * (Math.Floor(bounds.Height / UsedCubeSize) + 2) * (Math.Floor(bounds.Depth / UsedCubeSize) + 2);
            if (!(cells <= MaxGridNodes)) {
                Status = SurfaceStatus.GridTooLarge;
                Error = "the grid has about " + cells.ToString("0") + " nodes";
                return false;
            }

            long band = 0, latticeEvaluations = 0;
            double hole = HoleFactor;
            // marching cubes asks for every node up to four times (once per cell around it): remember the values of all nodes, those in the
            // band and those the wrap decides (#1842: the wrap-only nodes were evaluated four times, 70 % of the time). A value is a pure function
            // of the node, so the order of the queries does not matter and two threads that compute the same node store the same bits. The
            // values are stored as their bits in a long, written and read with Volatile (atomic for a long also on 32-bit runtimes, where a double store is not);
            // the bits of a value that is not yet known are a NaN with a payload that arithmetic does not make (a field value with these bits would
            // only be computed again at each query, never be wrong). A grid of more than DenseNodeLimit nodes (raised MaxGridNodes), or one whose
            // array cannot be allocated, keeps the band-only memo of before (the same values: slower, less memory)
            double ox = bounds.Min.x, oy = bounds.Min.y, oz = bounds.Min.z, cs = UsedCubeSize;
            long nodesX = MathUtil.FloorToLongSaturating(bounds.Width / cs) + 3, nodesY = MathUtil.FloorToLongSaturating(bounds.Height / cs) + 3;
            long nodesZ = MathUtil.FloorToLongSaturating(bounds.Depth / cs) + 3;
            long[] memo = null;
            double denseNodes = (double)nodesX * nodesY * nodesZ;             // (in double: the product of a raised MaxGridNodes can overflow a long)
            if (denseNodes <= DenseNodeLimit) {
                try { memo = new long[(long)denseNodes]; } catch (OutOfMemoryException) { memo = null; }
                if (memo != null)
                    for (long i = 0; i < memo.LongLength; ++i) memo[i] = UnknownNodeBits;
            }
            DenseNodeCache = memo != null;
            var bandMemo = memo == null ? new System.Collections.Concurrent.ConcurrentDictionary<long, double>() : null;
            RawFieldF rawField = null;
            Func<Vector3d, double> field = (p) => {
                // (the root finder of marching cubes also asks for points between the nodes: those are not remembered)
                double fx = (p.x - ox) / cs, fy = (p.y - oy) / cs, fz = (p.z - oz) / cs;
                double rx = Math.Round(fx), ry = Math.Round(fy), rz = Math.Round(fz);
                // a lattice node is Min + cs * index, so it is off by the rounding of the coordinate only; the points of the root finder
                // are at least 1e-5 of an edge away from a node
                double tx = Math.Min(1e-6, 1e-9 + 8 * 2.3e-16 * Math.Max(Math.Abs(p.x), Math.Abs(ox)) / cs);
                double ty = Math.Min(1e-6, 1e-9 + 8 * 2.3e-16 * Math.Max(Math.Abs(p.y), Math.Abs(oy)) / cs);
                double tz = Math.Min(1e-6, 1e-9 + 8 * 2.3e-16 * Math.Max(Math.Abs(p.z), Math.Abs(oz)) / cs);
                if (Math.Abs(fx - rx) > tx || Math.Abs(fy - ry) > ty || Math.Abs(fz - rz) > tz)
                    return rawField(p, out bool offLattice);
                long ix = MathUtil.ToLongSaturating(rx), iy = MathUtil.ToLongSaturating(ry), iz = MathUtil.ToLongSaturating(rz);
                if (ix < 0 || iy < 0 || iz < 0 || ix >= nodesX || iy >= nodesY || iz >= nodesZ)
                    return rawField(p, out bool outside);          // (not a node of the grid: not remembered)
                long key = (iz * nodesY + iy) * nodesX + ix;
                double v;
                if (memo == null) {
                    // the band-only memo (a wrap-only node is not remembered)
                    if (bandMemo.TryGetValue(key, out v)) return v;
                    System.Threading.Interlocked.Increment(ref latticeEvaluations);
                    v = rawField(p, out bool inBandOnly);
                    if (inBandOnly) bandMemo[key] = v;
                    return v;
                }
                long bits = System.Threading.Volatile.Read(ref memo[key]);         // (atomic for a long also on 32-bit runtimes)
                if (bits != UnknownNodeBits) return BitConverter.Int64BitsToDouble(bits);
                System.Threading.Interlocked.Increment(ref latticeEvaluations);
                v = rawField(p, out bool inBand);
                System.Threading.Volatile.Write(ref memo[key], BitConverter.DoubleToInt64Bits(v));
                return v;
            };
            rawField = (Vector3d p, out bool inBand) => {
                inBand = false;
                int j = pointTree.FindNearestPoint(p);
                double s = pointSpacing[j];
                double d = ps.GetVertex(j).Distance(p);
                double r = hole * s;
                double mask = d <= r ? 0 : (d >= 1.5 * r ? 1 : Smooth((d - r) / (0.5 * r)));
                double wrapField = 0;
                if (mask > 0) {
                    double sqr;
                    int t = wrapTree.FindNearestTriangle(p, out sqr);
                    double dist = t == DMesh3.InvalidID ? double.MaxValue : Math.Sqrt(sqr);
                    wrapField = wrapTree.IsInside(p) ? -dist : dist;
                    if (mask >= 1) return wrapField;
                }
                inBand = true;
                System.Threading.Interlocked.Increment(ref band);
                double w = pointTree.FastWindingNumber(p);
                double windField = (0.5 - w) * s;
                return mask > 0 ? (1 - mask) * windField + mask * wrapField : windField;
            };

            var mc = new MarchingCubes() {
                Implicit = new FuncImplicit(field), Bounds = bounds, CubeSize = UsedCubeSize, IsoValue = 0,
                RootMode = MarchingCubes.RootfindingModes.LerpSteps, ParallelCompute = Parallel
            };
            mc.Generate();
            GridNodes = (long)mc.CellDimensions.x * mc.CellDimensions.y * mc.CellDimensions.z;
            LatticeNodes = (long)(mc.CellDimensions.x + 1) * (mc.CellDimensions.y + 1) * (mc.CellDimensions.z + 1);
            LatticeEvaluations = latticeEvaluations;
            BandNodes = band;
            PhaseMilliseconds["grid"] = timer.ElapsedMilliseconds; timer.Restart();
            DMesh3 mesh = mc.Mesh;
            if (mesh == null || mesh.TriangleCount == 0) {
                Status = SurfaceStatus.EmptyResult; Error = "the iso-surface is empty"; return false;
            }

            // small closed components (bubbles of the winding number field): removed, counted, reported
            var comps = new MeshConnectedComponents(mesh);
            comps.FindConnectedT();
            double[] areas = comps.Components.Select(c => c.Indices.Sum(t => mesh.GetTriArea(t))).ToArray();
            double total = areas.Sum(), biggest = areas.Max();
            double removed = 0;
            int removedCount = 0;
            for (int i = 0; i < areas.Length; ++i) {
                if (areas[i] >= MinComponentAreaFraction * biggest) continue;
                foreach (int t in comps.Components[i].Indices) mesh.RemoveTriangle(t, true);
                removed += areas[i]; removedCount++;
            }
            ComponentsRemoved = removedCount;
            RemovedAreaFraction = total > 0 ? removed / total : 0;
            Result = mesh;

            // the share of the surface in the no-data zone
            double wrapArea = 0, all = 0;
            foreach (int t in mesh.TriangleIndices()) {
                double a = mesh.GetTriArea(t);
                all += a;
                Vector3d c = mesh.GetTriCentroid(t);
                int j = pointTree.FindNearestPoint(c);
                if (ps.GetVertex(j).Distance(c) > hole * pointSpacing[j]) wrapArea += a;
            }
            WrapAreaFraction = all > 0 ? wrapArea / all : 0;

            PhaseMilliseconds["cleanup"] = timer.ElapsedMilliseconds;
            // every point should be near the result: a component removed as a bubble that holds data (a small separate object) is not a bubble
            var resultTree = new DMeshAABBTree3(mesh, true);
            int uncovered = 0;
            for (int i = 0; i < m; ++i) {
                double sqr;
                int tid = resultTree.FindNearestTriangle(ps.GetVertex(i), out sqr);
                if (tid == DMesh3.InvalidID || Math.Sqrt(sqr) > CoverFactor * pointSpacing[i]) uncovered++;
            }
            UncoveredFraction = (double)uncovered / m;
            // closed, finite, valid, and clean as MeshRobustRepair.FindDefects (no bowtie, consistently oriented, not inside out), one
            // component (the custom check did not test the orientation, #1786). Left out: the self-intersection test (its cost is that of a
            // Boolean) and the degenerate-triangle test (marching cubes makes slivers below 1e-12 of the squared diagonal where the surface
            // passes near a grid node; they are not a defect of the surface, and refusing them failed clean clouds)
            string reason = "";
            if (!mesh.IsClosed()) reason = "not closed";
            else if (mesh.Vertices().Any(v => !v.IsFinite)) reason = "non-finite vertices";
            else if (!mesh.CheckValidity(false, FailMode.ReturnOnly)) reason = "invalid mesh";
            else if ((reason = MeshRobustRepair.DescribeDefects(MeshRobustRepair.FindDefects(mesh, false) & ~MeshRobustRepair.Defects.DegenerateTriangles)) != "") { }
            else {
                var left = new MeshConnectedComponents(mesh);
                left.FindConnectedT();
                if (left.Count != 1) reason = left.Count + " components";
            }
            if (reason != "") {
                Status = SurfaceStatus.NotClean; Error = reason; return false;
            }
            if (UncoveredFraction > MaxUncoveredFraction) {
                Status = SurfaceStatus.DataDropped;
                Error = (100 * UncoveredFraction).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " % of the points are farther than "
                    + CoverFactor + " local spacings from the result (" + ComponentsRemoved + " components removed)";
                return false;
            }
            Status = SurfaceStatus.Success;
            return true;
        }

        // the first option out of range, or null
        string InvalidOption()
        {
            if (!(HoleFactor > 0) || double.IsInfinity(HoleFactor)) return "HoleFactor must be positive and finite";
            if (!(MinComponentAreaFraction >= 0 && MinComponentAreaFraction <= 1)) return "MinComponentAreaFraction must be in [0, 1]";
            if (!(CubeSize >= 0) || double.IsInfinity(CubeSize)) return "CubeSize must be finite and not negative";
            if (!(MaxGridNodes > 0)) return "MaxGridNodes must be positive";
            if (!(MaxUncoveredFraction >= 0)) return "MaxUncoveredFraction must not be negative";
            if (!(CoverFactor > 0)) return "CoverFactor must be positive";
            return null;
        }

        delegate double RawFieldF(Vector3d p, out bool inBand);

        // the bits of a node value that is not yet known: a NaN with a payload that no arithmetic makes (a computed NaN is the default quiet NaN)
        const long UnknownNodeBits = 0x7FF4C0FFEE15BAD0L;

        /// <summary>
        /// a grid with more nodes keeps the band-only memo (2^27 nodes, 1 GB of the dense array; on .NET Framework an array is limited to 2 GB).
        /// Internal so that a test can compare the dense cache with the band-only memo on the same input
        /// </summary>
        internal long DenseNodeLimit = 1L << 27;
        /// <summary> of the last Compute(): the grid values were remembered in the dense array (false: the band-only memo) </summary>
        internal bool DenseNodeCache;
        /// <summary>
        /// of the last Compute(): the lattice nodes of marching cubes (cells + 1 per axis), and the evaluations of the field at lattice nodes
        /// (the root finder's points between the nodes are not counted): about one per node with the dense cache (two threads can evaluate the
        /// same node), up to four per wrap-only node with the band-only memo
        /// </summary>
        internal long LatticeNodes, LatticeEvaluations;

        static double Smooth(double t)
        {
            t = Math.Min(1, Math.Max(0, t));
            return t * t * (3 - 2 * t);
        }

        class FuncImplicit : ImplicitFunction3d
        {
            readonly Func<Vector3d, double> f;
            public FuncImplicit(Func<Vector3d, double> f) { this.f = f; }
            public double Value(ref Vector3d pt) { return f(pt); }
        }
    }
}
