// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Linq;
using g3;

namespace gs
{
    /// <summary>
    /// Stratified samples for the volume IoU of meshes with more than MeshRepairMetrics.MaxSampledComponents connected components (#1985).
    /// There sample_region gives up the boxes around the components and samples the whole box of both meshes; for parts far apart that box
    /// is mostly empty space (the #1930 plate scene with 32 parts: a box of volume 961k around solids of about 8), no sample hits the input,
    /// the IoU is NaN and the closed-parts fallback, which does not judge extra volume, accepted a blob of 10 times the volume with 1.
    /// <para>
    /// The box is split on a uniform grid into two strata: the core, the cells that the box of any connected component of either mesh meets
    /// (the triangles' bounds, so a closed component's solid lies in it), and the rest. Both are sampled, the core with 7/8 of the samples, the
    /// rest with 1/8 (each from its own list of cells: a cell picked uniformly, a point in it), so the estimate stays unbiased wherever the solids are (an open component's winding solid
    /// can reach beyond its box). With V1, V2 the strata's volumes, n_s the samples of stratum s and b_s, u_s, o_s its samples in both
    /// solids, in their union and in only one,
    ///   IoU = (V1 b1 / n1 + V2 b2 / n2) / (V1 u1 / n1 + V2 u2 / n2),
    /// the Horvitz-Thompson estimate of each volume (stratified random sampling: Cochran, Sampling Techniques, 3rd ed., 1977, ch. 5) and their
    /// ratio. The cells are marked with a 3D difference array (8 updates per box, one prefix sum over the grid), so the cost is the number
    /// of boxes plus the number of cells, at most MaxCells; V1 is a count of cells, exact.
    /// </para>
    /// Deterministic: one Random(seed) draws the points in a fixed order, the inside tests run in parallel into arrays by index, and the counts
    /// are summed serially. 2^k scale invariant: the cell is a power of two (rounded up from the parts' median extent), so a 2^k scaled scene
    /// has the same grid, the same points scaled and the same counts. Cost on an input without a solid (the estimators come here only after
    /// the region found none): the build and a pilot of PilotSamples samples of both strata, which find none either (the full pass runs only after a hit).
    /// <para>
    /// Residual limit of the pilot: a solid below about 1/3000 of the core's volume (7/8 of 4096 samples in the core: hit with probability
    /// about 1 - e^-1 at 1/3584) is often missed by it; the estimate is then NaN as before #1985, and the closed-parts fallback of #1932 decides,
    /// which does not judge extra volume and can read 1. Accepted for the pilot's cost (coordinator, #1993 review).
    /// </para>
    /// </summary>
    internal sealed class SampleStrata
    {
        /// <summary> the grid has at most this many cells (the cells are at least as large as the box's volume divided by it) </summary>
        internal const int MaxCells = 1 << 21;
        /// <summary> the share of the samples drawn from the rest (outside the core) </summary>
        internal const double RestShare = 1.0 / 8;
        /// <summary> samples drawn first (core and rest as in the full pass); only if one of them is in the reference's solid do the full stratified samples follow </summary>
        internal const int PilotSamples = 4096;

        readonly AxisAlignedBox3d box;
        readonly int nx, ny, nz;
        readonly double cx, cy, cz;
        readonly bool[] core;               // the dense grid (null when the core is sparse)
        readonly HashSet<long> coreSet;     // the sparse core: cell keys x | y << 21 | z << 42 (null when the grid is dense)
        readonly long[] coreCells;          // the core's cells, in index order: dense (z ny + y) nx + x, sparse the key
        readonly int[] restCells;           // the dense rest; sparse: not stored, a cell is drawn uniformly and drawn again if it is in the core
        /// <summary> the volumes of the core and of the rest (the box minus the core) </summary>
        internal readonly double CoreVolume, RestVolume;
        /// <summary>
        /// the same as the numbers of cells (the weights of the estimates): the volumes are the cell volume times these, which underflows for a scene of 2^-900
        /// (cx cy cz is 2^-2700) and rounds differently from one scale to the next, so the estimates use the counts, which a 2^k scaled scene has the same
        /// </summary>
        readonly double coreWeight, restWeight;
        /// <summary> strata built on this thread (Build runs on the caller's thread, in the Lazy of SampleRegion): for tests of the sharing in has_solid </summary>
        [ThreadStatic] internal static int BuildsOnThisThread;

        SampleStrata(AxisAlignedBox3d box, List<AxisAlignedBox3d> parts)
        {
            this.box = box;
            // the cell: the median of the parts' largest extents (a part meets a few cells), rounded up to a power of two (exact under 2^k
            // scales), doubled until the grid has at most MaxCells cells
            var sizes = new List<double>();
            foreach (var b in parts) sizes.Add(Math.Max(b.Width, Math.Max(b.Height, b.Depth)));
            sizes.Sort();
            double cell = sizes.Count > 0 ? sizes[sizes.Count / 2] : 0;
            if (!(cell > 0)) cell = Math.Max(box.Width, Math.Max(box.Height, box.Depth));
            cell = pow2_at_least(cell);
            nx = dims(box.Width, cell); ny = dims(box.Height, cell); nz = dims(box.Depth, cell);
            // (the product in double: each factor is at most MaxCells = 2^21, so a long product could reach 2^63 and wrap; in double it is
            // exact up to 2^53 and rounds, never wraps, above)
            // A grid of more than MaxCells cells (a box far larger than its parts, #2005: 100 unit boxes and a far sheet in a box of 6000 x 120 x 120) is not
            // made coarser until it fits: its core, the cells the parts meet, is kept as a set (at most MaxCells cells: the sum of the parts' cell ranges
            // bounds it, the cell is doubled until it does, and until the core is at most half of the grid, so that the rest, drawn by rejection, needs two
            // draws on average), the cells stay as small as the parts and the core's share of the samples hits their solids
            // as densely as the parts fill their cells
            HashSet<long> sparse = null;
            while ((double)nx * ny * nz > MaxCells) {
                double ranges = 0;
                foreach (var b in parts)
                    ranges += (double)(index(b.Max.x, box.Min.x, box.Width / nx, nx) - index(b.Min.x, box.Min.x, box.Width / nx, nx) + 1)
                        * (index(b.Max.y, box.Min.y, box.Height / ny, ny) - index(b.Min.y, box.Min.y, box.Height / ny, ny) + 1)
                        * (index(b.Max.z, box.Min.z, box.Depth / nz, nz) - index(b.Min.z, box.Min.z, box.Depth / nz, nz) + 1);
                if (ranges <= MaxCells) {
                    sparse = sparse_core(parts, nx, ny, nz);
                    if (2.0 * sparse.Count <= (double)nx * ny * nz)
                        break;
                    sparse = null;
                }
                cell *= 2;
                nx = dims(box.Width, cell); ny = dims(box.Height, cell); nz = dims(box.Depth, cell);
            }
            cx = box.Width / nx; cy = box.Height / ny; cz = box.Depth / nz;
            if (sparse != null) {
                coreSet = sparse;
                var keys = new List<long>(sparse);
                keys.Sort();
                coreCells = keys.ToArray();
                restCells = null;
                double cellVol = cx * cy * cz;
                CoreVolume = coreCells.Length * cellVol;
                RestVolume = Math.Max(0, ((double)nx * ny * nz - coreCells.Length) * cellVol);
                coreWeight = coreCells.Length;
                restWeight = Math.Max(0, (double)nx * ny * nz - coreCells.Length);
                return;
            }
            // the cells each part meets: +1 / -1 at the corners of its cell range (a 3D difference array), then the prefix sums
            int sx = nx + 1, sy = ny + 1, sz = nz + 1;
            var diff = new int[(long)sx * sy * sz];
            foreach (var b in parts) {
                int x0 = index(b.Min.x, box.Min.x, cx, nx), x1 = index(b.Max.x, box.Min.x, cx, nx) + 1;
                int y0 = index(b.Min.y, box.Min.y, cy, ny), y1 = index(b.Max.y, box.Min.y, cy, ny) + 1;
                int z0 = index(b.Min.z, box.Min.z, cz, nz), z1 = index(b.Max.z, box.Min.z, cz, nz) + 1;
                for (int c = 0; c < 8; ++c) {
                    int x = (c & 1) == 0 ? x0 : x1, y = (c & 2) == 0 ? y0 : y1, z = (c & 4) == 0 ? z0 : z1;
                    int sign = (((c & 1) ^ ((c >> 1) & 1) ^ ((c >> 2) & 1)) == 0) ? 1 : -1;
                    diff[((long)z * sy + y) * sx + x] += sign;
                }
            }
            for (int z = 0; z < sz; ++z)
                for (int y = 0; y < sy; ++y)
                    for (int x = 0; x < sx; ++x) {
                        long i = ((long)z * sy + y) * sx + x;
                        if (x > 0) diff[i] += diff[i - 1];
                        if (y > 0) diff[i] += diff[i - sx];
                        if (z > 0) diff[i] += diff[i - (long)sx * sy];
                        if (x > 0 && y > 0) diff[i] -= diff[i - sx - 1];
                        if (x > 0 && z > 0) diff[i] -= diff[i - (long)sx * sy - 1];
                        if (y > 0 && z > 0) diff[i] -= diff[i - (long)sx * sy - sx];
                        if (x > 0 && y > 0 && z > 0) diff[i] += diff[i - (long)sx * sy - sx - 1];
                    }
            core = new bool[nx * ny * nz];
            var list = new List<int>();
            var rest = new List<int>();
            for (int z = 0; z < nz; ++z)
                for (int y = 0; y < ny; ++y)
                    for (int x = 0; x < nx; ++x) {
                        int c = (z * ny + y) * nx + x;
                        if (diff[((long)z * sy + y) * sx + x] > 0) {
                            core[c] = true;
                            list.Add(c);
                        } else {
                            rest.Add(c);
                        }
                    }
            coreCells = list.Select(i => (long)i).ToArray();
            restCells = rest.ToArray();
            double cellVolume = cx * cy * cz;
            CoreVolume = coreCells.Length * cellVolume;
            RestVolume = Math.Max(0, (double)(core.Length - coreCells.Length) * cellVolume);
            coreWeight = coreCells.Length;
            restWeight = Math.Max(0, (double)(core.Length - coreCells.Length));
        }

        // the cells the parts meet, as keys (the ranges are those of index() on the grid nx x ny x nz)
        HashSet<long> sparse_core(List<AxisAlignedBox3d> parts, int gx, int gy, int gz)
        {
            double sx = box.Width / gx, sy = box.Height / gy, sz = box.Depth / gz;
            var set = new HashSet<long>();
            foreach (var b in parts) {
                int x0 = index(b.Min.x, box.Min.x, sx, gx), x1 = index(b.Max.x, box.Min.x, sx, gx);
                int y0 = index(b.Min.y, box.Min.y, sy, gy), y1 = index(b.Max.y, box.Min.y, sy, gy);
                int z0 = index(b.Min.z, box.Min.z, sz, gz), z1 = index(b.Max.z, box.Min.z, sz, gz);
                for (int z = z0; z <= z1; ++z)
                    for (int y = y0; y <= y1; ++y)
                        for (int x = x0; x <= x1; ++x)
                            set.Add(key(x, y, z));
            }
            return set;
        }

        static long key(int x, int y, int z) { return ((long)z << 42) | ((long)y << 21) | (long)x; }

        // the smallest power of two at least x > 0 (exact: from the exponent bits)
        static double pow2_at_least(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int e = (int)((bits >> 52) & 0x7FF);
            if (e == 0 || e == 0x7FF)
                return x;       // (subnormal or not finite: left as it is; the doubling loop and dims bound the grid)
            double p = BitConverter.Int64BitsToDouble((long)e << 52);       // 2^(e - 1023) <= x
            return p == x ? p : 2 * p;
        }

        static int dims(double extent, double cell)
        {
            double n = Math.Ceiling(extent / cell);
            return (int)Math.Max(1, Math.Min(MaxCells, n));
        }

        static int index(double v, double min, double cell, int n)
        {
            int i = (int)Math.Floor((v - min) / cell);
            return Math.Max(0, Math.Min(n - 1, i));
        }

        /// <summary> the strata of box for the connected components of a and b (b may be null); null if there is no component with area </summary>
        internal static SampleStrata Build(AxisAlignedBox3d box, DMesh3 a, DMesh3 b)
        {
            var parts = new List<AxisAlignedBox3d>();
            add_components(a, box, parts);
            if (b != null && b.TriangleCount > 0)
                add_components(b, box, parts);
            if (parts.Count == 0 || !(box.Width > 0 && box.Height > 0 && box.Depth > 0))
                return null;
            BuildsOnThisThread++;
            return new SampleStrata(box, parts);
        }

        static void add_components(DMesh3 mesh, AxisAlignedBox3d clip, List<AxisAlignedBox3d> parts)
        {
            var comps = new MeshConnectedComponents(mesh);
            comps.FindConnectedT();
            foreach (var comp in comps.Components) {
                // (no test of the area: the area of a part of extent 2^-300 underflows to 0 and the part would be left out at that scale and kept at unit size; a
                // part of zero area is a degenerate triangle, one more cell of the core)
                var b = AxisAlignedBox3d.Empty;
                foreach (int tid in comp.Indices)
                    b.Contain(mesh.GetTriBounds(tid));
                // (clipped by hand: AxisAlignedBox3d.Intersect returns the empty box for a flat part, a sheet, which would leave it out of the core)
                b = new AxisAlignedBox3d(Math.Max(b.Min.x, clip.Min.x), Math.Max(b.Min.y, clip.Min.y), Math.Max(b.Min.z, clip.Min.z),
                    Math.Min(b.Max.x, clip.Max.x), Math.Min(b.Max.y, clip.Max.y), Math.Min(b.Max.z, clip.Max.z));
                if (b.Max.x - b.Min.x >= 0 && b.Max.y - b.Min.y >= 0 && b.Max.z - b.Min.z >= 0)
                    parts.Add(b);
            }
        }

        /// <summary> the core has a cell </summary>
        internal bool HasCore { get { return coreWeight > 0; } }

        internal bool InCore(Vector3d p) { return in_core(p); }

        bool in_core(Vector3d p)
        {
            int x = index(p.x, box.Min.x, cx, nx), y = index(p.y, box.Min.y, cy, ny), z = index(p.z, box.Min.z, cz, nz);
            return coreSet != null ? coreSet.Contains(key(x, y, z)) : core[(z * ny + y) * nx + x];
        }

        /// <summary> a uniform point of the core (a cell picked uniformly, a point in it) </summary>
        internal Vector3d NextCore(Random rnd)
        {
            long c = coreCells[Math.Min(coreCells.Length - 1, (int)(rnd.NextDouble() * coreCells.Length))];
            int x, y, z;
            if (coreSet != null) { x = (int)(c & 0x1FFFFF); y = (int)((c >> 21) & 0x1FFFFF); z = (int)(c >> 42); }
            else { x = (int)(c % nx); y = (int)((c / nx) % ny); z = (int)(c / ((long)nx * ny)); }
            return new Vector3d(box.Min.x + (x + rnd.NextDouble()) * cx, box.Min.y + (y + rnd.NextDouble()) * cy, box.Min.z + (z + rnd.NextDouble()) * cz);
        }

        /// <summary> a uniform point of the rest (a cell of the rest picked uniformly, a point in it: no rejection, so no unbounded loop) </summary>
        internal Vector3d NextRest(Random rnd)
        {
            int x, y, z;
            if (coreSet != null) {
                // (a cell of the grid drawn uniformly, drawn again if it is in the core: the core is at most half of the grid, two draws on average; after 64 draws,
                // which has a probability of 2^-64, the first cell of the rest from the last draw on, so that the loop is bounded)
                x = y = z = 0;
                for (int tries = 0; ; ++tries) {
                    x = Math.Min(nx - 1, (int)(rnd.NextDouble() * nx)); y = Math.Min(ny - 1, (int)(rnd.NextDouble() * ny)); z = Math.Min(nz - 1, (int)(rnd.NextDouble() * nz));
                    if (coreSet.Contains(key(x, y, z)) == false)
                        break;
                    if (tries >= 64) {
                        while (coreSet.Contains(key(x, y, z))) {
                            if (++x == nx) { x = 0; if (++y == ny) { y = 0; z = (z + 1) % nz; } }
                        }
                        break;
                    }
                }
            } else {
                int c = restCells[Math.Min(restCells.Length - 1, (int)(rnd.NextDouble() * restCells.Length))];
                x = c % nx; y = (c / nx) % ny; z = c / (nx * ny);
            }
            return new Vector3d(box.Min.x + (x + rnd.NextDouble()) * cx, box.Min.y + (y + rnd.NextDouble()) * cy, box.Min.z + (z + rnd.NextDouble()) * cz);
        }

        // a pilot of PilotSamples points of both strata, split as the full pass (Random(seed ^ 0x5bd1e995)): how many are in the reference's solid?
        // (if none, the full pass is not run: an input without a solid costs the build and the pilot only)
        int pilot_hit_count(Func<Vector3d, bool> referenceInside, int seed)
        {
            var rnd = new Random(seed ^ 0x5bd1e995);
            split(PilotSamples, out int n1, out int n2);
            var pts = new Vector3d[n1 + n2];
            for (int k = 0; k < n1; ++k) pts[k] = NextCore(rnd);
            for (int k = n1; k < pts.Length; ++k) pts[k] = NextRest(rnd);
            int hit = 0;
            gParallel.BlockStartEnd(0, pts.Length - 1, (start, end) => {
                int mine = 0;
                for (int k = start; k <= end; ++k)
                    if (referenceInside(pts[k])) ++mine;
                if (mine > 0) System.Threading.Interlocked.Add(ref hit, mine);
            }, 256, false);
            return hit;
        }

        bool pilot_hits(Func<Vector3d, bool> referenceInside, int seed) { return pilot_hit_count(referenceInside, seed) > 0; }

        /// <summary> the share of the pilot's samples (drawn as the full pass draws them) that are in the reference's solid: the strata's hits per sample </summary>
        internal double PilotHitRate(Func<Vector3d, bool> referenceInside, int seed)
        {
            return (double)pilot_hit_count(referenceInside, seed) / PilotSamples;
        }

        // the counts of one stratum: samples, in both solids, in only the input's, in only the result's
        internal struct Counts
        {
            public int N, Both, OnlyIn, OnlyOut;
            public int Union => Both + OnlyIn + OnlyOut;
            public int OnlyOne => OnlyIn + OnlyOut;
            public int Input => Both + OnlyIn;
        }

        // draws n1 core and n2 rest points (in this order, from rnd) and classifies them; adds to the counts
        void sample(Random rnd, int n1, int n2, Func<Vector3d, bool> a, Func<Vector3d, bool> b, bool serial, ref Counts c1, ref Counts c2)
        {
            int n = n1 + n2;
            var pts = new Vector3d[n];
            for (int k = 0; k < n1; ++k) pts[k] = NextCore(rnd);
            for (int k = n1; k < n; ++k) pts[k] = NextRest(rnd);
            var cls = new byte[n];
            if (n > 0)
                gParallel.BlockStartEnd(0, n - 1, (start, end) => {
                    for (int k = start; k <= end; ++k)
                        cls[k] = (byte)((a(pts[k]) ? 1 : 0) | (b(pts[k]) ? 2 : 0));
                }, 256, serial);
            for (int k = 0; k < n; ++k) {
                if (k < n1) add(ref c1, cls[k]); else add(ref c2, cls[k]);
            }
        }

        static void add(ref Counts c, byte cls)
        {
            c.N++;
            if (cls == 3) c.Both++; else if (cls == 1) c.OnlyIn++; else if (cls == 2) c.OnlyOut++;
        }

        // the samples of each stratum for a total of n (the rest gets RestShare, the core the remainder; one stratum all if the other is empty)
        void split(int n, out int n1, out int n2)
        {
            if (!(restWeight > 0)) { n1 = n; n2 = 0; return; }
            if (!(coreWeight > 0)) { n1 = 0; n2 = n; return; }
            n2 = (int)Math.Round(n * RestShare);
            n1 = n - n2;
        }

        // the estimated volume of count k of stratum c (V k / n)
        static double vol(double V, int k, int n) { return n > 0 ? V * k / n : 0; }

        /// <summary> the volume IoU (missing, extra as MeshRepairMetrics.VolumeIoU); NaN if no sample is in the reference's solid </summary>
        internal double VolumeIoU(Func<Vector3d, bool> referenceInside, Func<Vector3d, bool> resultInside, out double missing, out double extra,
            int samples, int seed, bool serial)
        {
            missing = extra = 0;
            if (pilot_hits(referenceInside, seed) == false)
                return double.NaN;
            var c1 = new Counts(); var c2 = new Counts();
            split(samples, out int n1, out int n2);
            sample(new Random(seed), n1, n2, referenceInside, resultInside, serial, ref c1, ref c2);
            double input = vol(coreWeight, c1.Input, c1.N) + vol(restWeight, c2.Input, c2.N);
            if (c1.Input + c2.Input == 0)
                return double.NaN;
            missing = (vol(coreWeight, c1.OnlyIn, c1.N) + vol(restWeight, c2.OnlyIn, c2.N)) / input;
            extra = (vol(coreWeight, c1.OnlyOut, c1.N) + vol(restWeight, c2.OnlyOut, c2.N)) / input;
            return iou(c1, c2);
        }

        double iou(Counts c1, Counts c2)
        {
            double both = vol(coreWeight, c1.Both, c1.N) + vol(restWeight, c2.Both, c2.N);
            double union = vol(coreWeight, c1.Union, c1.N) + vol(restWeight, c2.Union, c2.N);
            return union > 0 ? both / union : double.NaN;
        }

        /// <summary>
        /// MeshRepairMetrics.VolumeIoUAtLeast on the strata: rounds of samples (samples / 32, then doubling), each split between the strata as
        /// above; after each round the share p = 1 - IoU of the union in only one solid gets an interval from four Wilson intervals (per stratum
        /// the share a_s of its samples in the union and the share q_s of those in only one solid, each at BonferroniZ(z, 4), so that together
        /// they miss at most as often as one interval at z). p = (w1 a1 q1 + w2 a2 q2) / (w1 a1 + w2 a2) with w_s = V_s is monotone in each
        /// variable on its own (a weighted mean of q1 and q2, increasing in both; in a_s increasing or decreasing as q_s is above or below the
        /// other), so its bounds are at the 16 corners of the intervals. The answer is given as soon as they lie on one side of 1 - minIoU and
        /// a sample has been in the input's solid. iou is the estimate from the samples used; NaN (and true) if none was in the input's solid.
        /// </summary>
        internal bool VolumeIoUAtLeast(Func<Vector3d, bool> referenceInside, Func<Vector3d, bool> resultInside, double minIoU, out double iou_,
            int samples, int seed, double z, MeshRepairMetrics.VolumeCheckStats stats)
        {
            if (pilot_hits(referenceInside, seed) == false) {
                iou_ = double.NaN;
                return true;
            }
            var rnd = new Random(seed);
            var c1 = new Counts(); var c2 = new Counts();
            int done = 0, round = Math.Max(1, samples / 32);
            double maxShare = 1 - minIoU, pLow = 0, pHigh = 1;
            double zEach = MeshRepairMetrics.BonferroniZ(z, 4);
            while (done < samples) {
                int count = Math.Min(samples, done + round) - done;
                split(count, out int n1, out int n2);
                sample(rnd, n1, n2, referenceInside, resultInside, false, ref c1, ref c2);
                done += count;
                round = done;
                bool decidable = c1.Input + c2.Input > 0;
                if (decidable)
                    interval(c1, c2, zEach, out pLow, out pHigh);
                if (done < samples && decidable && (pHigh < maxShare || pLow > maxShare))
                    break;
            }
            if (stats != null) {
                // (added to the region's samples of the first pass, which found no point in the input's solid)
                stats.Samples += done;
                stats.UnionSamples += c1.Union + c2.Union;
                stats.IoULow = 1 - pHigh;
                stats.IoUHigh = 1 - pLow;
            }
            if (c1.Input + c2.Input == 0) {
                iou_ = double.NaN;
                return true;
            }
            iou_ = iou(c1, c2);
            return iou_ >= minIoU;
        }

        // the interval of p = 1 - IoU (see VolumeIoUAtLeast)
        internal void interval(Counts c1, Counts c2, double zEach, out double pLow, out double pHigh)
        {
            stratum_intervals(c1, zEach, out double a1Lo, out double a1Hi, out double q1Lo, out double q1Hi);
            stratum_intervals(c2, zEach, out double a2Lo, out double a2Hi, out double q2Lo, out double q2Hi);
            pLow = double.MaxValue; pHigh = double.MinValue;
            foreach (double a1 in new[] { a1Lo, a1Hi })
                foreach (double a2 in new[] { a2Lo, a2Hi })
                    foreach (double q1 in new[] { q1Lo, q1Hi })
                        foreach (double q2 in new[] { q2Lo, q2Hi }) {
                            // (a stratum without samples yet has a in [0, 1] and q in [0, 1]: it widens the interval, as it should)
                            double w1 = coreWeight * a1, w2 = restWeight * a2;
                            if (!(w1 + w2 > 0)) { pLow = Math.Min(pLow, 0); pHigh = Math.Max(pHigh, 1); continue; }
                            double p = (w1 * q1 + w2 * q2) / (w1 + w2);
                            pLow = Math.Min(pLow, p);
                            pHigh = Math.Max(pHigh, p);
                        }
        }

        internal static void stratum_intervals(Counts c, double z, out double aLo, out double aHi, out double qLo, out double qHi)
        {
            aLo = 0; aHi = 1; qLo = 0; qHi = 1;
            if (c.N > 0) {
                MeshRepairMetrics.wilson(c.Union, c.N, z, out aLo, out aHi);
                aLo = Math.Max(0, aLo); aHi = Math.Min(1, aHi);
            }
            if (c.Union > 0) {
                MeshRepairMetrics.wilson(c.OnlyOne, c.Union, z, out qLo, out qHi);
                qLo = Math.Max(0, qLo); qHi = Math.Min(1, qHi);
            }
        }
    }
}
