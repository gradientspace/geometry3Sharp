// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
#if NETCOREAPP3_0_OR_GREATER
using System.Numerics;
#endif
using System.Runtime.CompilerServices;
using System.Threading;

namespace g3
{
    /// <summary>
    /// The incremental Delaunay kernel of the 2D mesher: Bowyer-Watson insertion (Bowyer 1981, Watson 1981) into a
    /// triangulation closed by ghost triangles with one vertex at infinity (Cheng, Dey, Shewchuk, "Delaunay Mesh
    /// Generation", 2012, chapter 3), points ordered by biased randomized insertion rounds (Amenta, Choi, Rote 2003)
    /// along a Hilbert curve, located by a visibility walk (Devillers, Pion, Teillaud 2002) from the last insertion.
    /// All decisions use the exact predicates; no coordinate is invented (no supertriangle).
    /// </summary>
    /// <remarks>
    /// Storage: triangle t has vertices V[3t..3t+2], counter-clockwise for a real triangle. Half-edge 3t+k runs from
    /// V[3t+k] to V[3t+(k+1)%3]; H[e] is its twin. Ghost triangles carry the vertex <see cref="Infinite"/>; a ghost
    /// (a, b, inf) lies on the outer side of the hull edge from a to b (the interior is to its right). The number of
    /// triangles, ghosts included, is 2 (vertices) - 2 at all times, so a cavity of k triangles is replaced by k + 2; only
    /// a vertex deletion (DelaunayKernel2.Deletion.cs) frees slots, two, by moving the last slots into them.
    /// </remarks>
    internal sealed partial class DelaunayKernel2
    {
        /// <summary> coordinates per vertex; vertices are numbered in insertion order </summary>
        internal double[] X, Y;
        /// <summary> per vertex: its input index </summary>
        internal readonly int[] Input;
        internal readonly int N;
        /// <summary> the vertex at infinity: N </summary>
        internal readonly int Infinite;
        internal int[] V, H;
        internal int TriangleSlots;
        /// <summary> per vertex: the vertex it became (itself, or the first inserted one with equal coordinates); -1 if not inserted </summary>
        internal readonly int[] Vertex;
        /// <summary> per vertex: the smallest input index with its coordinates (the identity reported to the caller) </summary>
        internal readonly int[] Representative;

        int[] mark, reject, startAt, stack, cavity;
        int stamp, hint = -1;

        /// <summary> the triangle the next point location starts from (a live triangle near the point, eg the one that holds it): the
        /// walk is then short. A ghost is replaced by the real triangle across its hull edge (LocatePoint would start a ghost hint far
        /// away, at the first real slot). For a point strictly inside a triangle the walk ends there whatever the start; on an edge or a
        /// vertex, or outside the hull, the triangle (or ghost) reached depends on the start, and the insertion's slot layout with it </summary>
        internal void LocateHint(int t)
        {
            if (t < 0 || t >= TriangleSlots) return;
            if (IsGhost(t)) {
                for (int j = 0; j < 3; ++j) {
                    int e = 3 * t + j;
                    if (V[e] != Infinite && V[Next(e)] != Infinite) { t = H[e] / 3; break; }
                }
                if (IsGhost(t)) return;
            }
            hint = t;
        }
        /// <summary> on a failure: a vertex where it was found (the point being inserted, or a vertex of the defect) </summary>
        internal int FailureVertex = -1;
        uint walkState = 2463534242;
        /// <summary> triangles visited by the location walks (of the input points and of InsertPoint): a measure of locality </summary>
        internal long WalkSteps;

        /// <param name="x">coordinates in insertion order</param>
        /// <param name="y">coordinates in insertion order</param>
        /// <param name="input">the input index of each point</param>
        internal DelaunayKernel2(double[] x, double[] y, int[] input)
        {
            X = x; Y = y; Input = input; N = x.Length; Infinite = N;
            Vertex = new int[N];
            Representative = new int[N];
            for (int i = 0; i < N; ++i) { Vertex[i] = -1; Representative[i] = input[i]; }
            int capacity = Math.Max(4, 2 * N);
            V = new int[3 * capacity];
            H = new int[3 * capacity];
            mark = new int[capacity];
            reject = new int[capacity];
            startAt = new int[N + 1];
            stack = new int[64];
            cavity = new int[64];
        }

        internal bool IsGhost(int t) => V[3 * t] == Infinite || V[3 * t + 1] == Infinite || V[3 * t + 2] == Infinite;

        int Orient(int a, int b, int c) => ExactPredicates.Orient2d(new Vector2d(X[a], Y[a]), new Vector2d(X[b], Y[b]), new Vector2d(X[c], Y[c]));

        static int Orient(double ax, double ay, double bx, double by, double px, double py)
            => ExactPredicates.Orient2d(new Vector2d(ax, ay), new Vector2d(bx, by), new Vector2d(px, py));

        // ---------------------------------------------------------------- insertion order

        const int RadixThreshold = 128;

        /// <summary>
        /// The insertion order: rounds of geometrically growing size chosen by a hash of the index (BRIO), each round sorted
        /// along a Hilbert curve on a 2^16 grid over the coordinate ranks. The order only affects speed, never the result
        /// (ties are canonicalized afterwards), so floating-point rounding in the keys decides nothing.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int[] InsertionOrder(double[] x, double[] y)
        {
            int n = x.Length;
            if (n == 0) return new int[0];
            if (n == 1) return new int[] { 0 };
            if (n >= RadixThreshold) return InsertionOrderRadix(x, y);
            return InsertionOrderSmall(x, y);
        }

        /// <summary>
        /// Overload for callers that already hold a <see cref="Vector2d"/> array (avoids allocating temporary x/y arrays).
        /// Produces the exact same element-for-element order as <see cref="InsertionOrder(double[], double[])"/>.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int[] InsertionOrder(Vector2d[] points)
        {
            int n = points.Length;
            if (n == 0) return new int[0];
            if (n == 1) return new int[] { 0 };
            if (n >= RadixThreshold) return InsertionOrderRadix(points);
            var x = new double[n];
            var y = new double[n];
            for (int i = 0; i < n; ++i) { x[i] = points[i].x; y[i] = points[i].y; }
            return InsertionOrderSmall(x, y);
        }

        [MethodImpl(JitHints.Optimize)]
        static int[] InsertionOrderSmall(double[] x, double[] y)
        {
            int n = x.Length;
            var order = new int[n];
            // The curve runs over the ranks of the coordinates, not the coordinates: every column and row of the grid then holds
            // about as many points, whatever the distribution (clusters, outliers, many scales), and no floating-point division
            // can overflow. Equal coordinates get equal ranks, so the keys do not depend on how a sort breaks ties.
            var gx = GridRanksSmall(x);
            var gy = GridRanksSmall(y);
            int levels = 0;
            while ((1 << levels) < n && levels < 30) ++levels;
            var keys = new long[n];
            for (int i = 0; i < n; ++i) {
                long hilbert = HilbertIndex(gx[i], gy[i]);
                // round: the number of trailing zeros of a hash, so round r holds about n / 2^(r+1) points; larger rounds go last
                int r = TrailingZeroCap(Mix((ulong)i), levels);
                keys[i] = ((long)(levels - r) << 32) | hilbert;
                order[i] = i;
            }
            Array.Sort(keys, order);
            SortTies(keys, order);
            return order;
        }

        /// <summary>
        /// Linear-time LSB radix implementation of <see cref="InsertionOrder(double[], double[])"/>, element-for-element
        /// identical to <see cref="InsertionOrderSmall"/> (internal so tests verify small edge cases directly through the
        /// radix path). Reuses a single pair of ping-pong buffers across both coordinate rank passes and the final key sort.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal static int[] InsertionOrderRadix(double[] x, double[] y)
        {
            int n = x.Length;
            if (n == 0) return new int[0];
            if (n == 1) return new int[] { 0 };
            var keysA = new ulong[n];
            var keysB = new ulong[n];
            var idxA = new int[n];
            var idxB = new int[n];
            var hist = new int[8 * 256];
            var gx = new ushort[n];
            var gy = new ushort[n];
            GridRanksRadix(x, gx, keysA, keysB, idxA, idxB, hist);
            GridRanksRadix(y, gy, keysA, keysB, idxA, idxB, hist);
            return InsertionOrderFromRanks(n, gx, gy, keysA, keysB, idxA, idxB, hist);
        }

        [MethodImpl(JitHints.Optimize)]
        static int[] InsertionOrderRadix(Vector2d[] points)
        {
            int n = points.Length;
            var keysA = new ulong[n];
            var keysB = new ulong[n];
            var idxA = new int[n];
            var idxB = new int[n];
            var hist = new int[8 * 256];
            var gx = new ushort[n];
            var gy = new ushort[n];
            GridRanksRadix(points, true, gx, keysA, keysB, idxA, idxB, hist);
            GridRanksRadix(points, false, gy, keysA, keysB, idxA, idxB, hist);
            return InsertionOrderFromRanks(n, gx, gy, keysA, keysB, idxA, idxB, hist);
        }

        [MethodImpl(JitHints.Optimize)]
        static int[] InsertionOrderFromRanks(int n, ushort[] gx, ushort[] gy, ulong[] keysA, ulong[] keysB, int[] idxA, int[] idxB, int[] hist)
        {
            int levels = 0;
            while ((1 << levels) < n && levels < 30) ++levels;

            // Build the 37-bit BRIO + Hilbert keys and all 5 active byte histograms in one pass.
            Array.Clear(hist, 0, 5 * 256);
            var lut = HilbertLut;
            for (int i = 0; i < n; ++i) {
                int vx = gx[i], vy = gy[i];
                int e0 = lut[((vx >> 12) << 4) | (vy >> 12)];
                int e1 = lut[(e0 & 0x300) | (((vx >> 8) & 15) << 4) | ((vy >> 8) & 15)];
                int e2 = lut[(e1 & 0x300) | (((vx >> 4) & 15) << 4) | ((vy >> 4) & 15)];
                int e3 = lut[(e2 & 0x300) | ((vx & 15) << 4) | (vy & 15)];
                ulong hilbert = ((ulong)(e0 & 0xFF) << 24) | ((ulong)(e1 & 0xFF) << 16) | ((ulong)(e2 & 0xFF) << 8) | (uint)(e3 & 0xFF);
                int r = TrailingZeroCap(Mix((ulong)i), levels);
                ulong key = ((ulong)(levels - r) << 32) | hilbert;
                keysA[i] = key;
                idxA[i] = i;
                ++hist[(int)(key & 0xFF)];
                ++hist[256 + (int)((key >> 8) & 0xFF)];
                ++hist[512 + (int)((key >> 16) & 0xFF)];
                ++hist[768 + (int)((key >> 24) & 0xFF)];
                ++hist[1024 + (int)(key >> 32)];
            }
            // Stable 5-byte LSB radix sort preserves initial ascending index order on equal keys, matching SortTies.
            RadixSortPasses(n, 5, ref keysA, ref keysB, ref idxA, ref idxB, hist);
            return idxA;
        }

        /// <summary>
        /// Order-preserving IEEE-754 double to unsigned 64-bit radix key. Maps -0.0 to +0.0 so they share the exact
        /// same key and rank (matching Array.Sort on double), and maps NaN to 0 (before -Infinity).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong DoubleToSortableKey(double d)
        {
            if (d == 0.0) return 0x8000_0000_0000_0000UL;
            if (double.IsNaN(d)) return 0UL;
            ulong bits = (ulong)BitConverter.DoubleToInt64Bits(d);
            ulong mask = (ulong)((long)bits >> 63) | 0x8000_0000_0000_0000UL;
            return bits ^ mask;
        }

        [MethodImpl(JitHints.Optimize)]
        static void GridRanksRadix(double[] v, ushort[] grid, ulong[] keysA, ulong[] keysB, int[] idxA, int[] idxB, int[] hist)
        {
            int n = v.Length;
            Array.Clear(hist, 0, 8 * 256);
            for (int i = 0; i < n; ++i) {
                ulong k = DoubleToSortableKey(v[i]);
                keysA[i] = k;
                idxA[i] = i;
                ++hist[(int)(k & 0xFF)];
                ++hist[256 + (int)((k >> 8) & 0xFF)];
                ++hist[512 + (int)((k >> 16) & 0xFF)];
                ++hist[768 + (int)((k >> 24) & 0xFF)];
                ++hist[1024 + (int)((k >> 32) & 0xFF)];
                ++hist[1280 + (int)((k >> 40) & 0xFF)];
                ++hist[1536 + (int)((k >> 48) & 0xFF)];
                ++hist[1792 + (int)(k >> 56)];
            }
            RadixSortAndRank(n, grid, keysA, keysB, idxA, idxB, hist);
        }

        [MethodImpl(JitHints.Optimize)]
        static void GridRanksRadix(Vector2d[] pts, bool useX, ushort[] grid, ulong[] keysA, ulong[] keysB, int[] idxA, int[] idxB, int[] hist)
        {
            int n = pts.Length;
            Array.Clear(hist, 0, 8 * 256);
            if (useX) {
                for (int i = 0; i < n; ++i) {
                    ulong k = DoubleToSortableKey(pts[i].x);
                    keysA[i] = k;
                    idxA[i] = i;
                    ++hist[(int)(k & 0xFF)];
                    ++hist[256 + (int)((k >> 8) & 0xFF)];
                    ++hist[512 + (int)((k >> 16) & 0xFF)];
                    ++hist[768 + (int)((k >> 24) & 0xFF)];
                    ++hist[1024 + (int)((k >> 32) & 0xFF)];
                    ++hist[1280 + (int)((k >> 40) & 0xFF)];
                    ++hist[1536 + (int)((k >> 48) & 0xFF)];
                    ++hist[1792 + (int)(k >> 56)];
                }
            } else {
                for (int i = 0; i < n; ++i) {
                    ulong k = DoubleToSortableKey(pts[i].y);
                    keysA[i] = k;
                    idxA[i] = i;
                    ++hist[(int)(k & 0xFF)];
                    ++hist[256 + (int)((k >> 8) & 0xFF)];
                    ++hist[512 + (int)((k >> 16) & 0xFF)];
                    ++hist[768 + (int)((k >> 24) & 0xFF)];
                    ++hist[1024 + (int)((k >> 32) & 0xFF)];
                    ++hist[1280 + (int)((k >> 40) & 0xFF)];
                    ++hist[1536 + (int)((k >> 48) & 0xFF)];
                    ++hist[1792 + (int)(k >> 56)];
                }
            }
            RadixSortAndRank(n, grid, keysA, keysB, idxA, idxB, hist);
        }

        [MethodImpl(JitHints.Optimize)]
        static void RadixSortAndRank(int n, ushort[] grid, ulong[] keysA, ulong[] keysB, int[] idxA, int[] idxB, int[] hist)
        {
            var srcK = keysA; var dstK = keysB;
            var srcI = idxA; var dstI = idxB;
            RadixSortPasses(n, 8, ref srcK, ref dstK, ref srcI, ref dstI, hist);
            int first = 0;
            ulong prev = srcK[0];
            grid[srcI[0]] = 0;
            for (int i = 1; i < n; ++i) {
                ulong cur = srcK[i];
                if (cur != prev) { first = i; prev = cur; }
                grid[srcI[i]] = (ushort)((long)first * 65536 / n);
            }
        }

        [MethodImpl(JitHints.Optimize)]
        static void RadixSortPasses(int n, int bytes, ref ulong[] srcK, ref ulong[] dstK, ref int[] srcI, ref int[] dstI, int[] hist)
        {
            for (int pass = 0; pass < bytes; ++pass) {
                int shift = pass << 3;
                int hBase = pass << 8;
                // O(1) check: if all keys share the same byte in this position, that byte must equal srcK[0]'s byte.
                if (hist[hBase + (int)((srcK[0] >> shift) & 0xFF)] == n) continue;
                int sum = 0;
                for (int b = 0; b < 256; ++b) {
                    int c = hist[hBase + b];
                    hist[hBase + b] = sum;
                    sum += c;
                }
                for (int i = 0; i < n; ++i) {
                    ulong k = srcK[i];
                    int pos = hist[hBase + (int)((k >> shift) & 0xFF)]++;
                    dstK[pos] = k;
                    dstI[pos] = srcI[i];
                }
                var tk = srcK; srcK = dstK; dstK = tk;
                var ti = srcI; srcI = dstI; dstI = ti;
            }
        }

        /// <summary> per value: its rank among the values (equal values share the smallest), scaled to [0, 65535] </summary>
        static int[] GridRanksSmall(double[] v)
        {
            int n = v.Length;
            var sorted = (double[])v.Clone();
            var index = new int[n];
            for (int i = 0; i < n; ++i) index[i] = i;
            Array.Sort(sorted, index);
            var grid = new int[n];
            int first = 0;
            for (int i = 0; i < n; ++i) {
                if (i > 0 && sorted[i] != sorted[i - 1]) first = i;
                grid[index[i]] = (int)((long)first * 65536 / n);
            }
            return grid;
        }

        /// <summary> orders each run of equal keys by index: Array.Sort is not stable, and runtimes may break ties differently </summary>
        static void SortTies(long[] keys, int[] items)
        {
            int n = keys.Length;
            for (int i = 0; i < n; ) {
                int j = i + 1;
                while (j < n && keys[j] == keys[i]) ++j;
                if (j - i > 1) Array.Sort(items, i, j - i);
                i = j;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int TrailingZeroCap(ulong h, int levels)
        {
#if NETCOREAPP3_0_OR_GREATER
            int tz = BitOperations.TrailingZeroCount(h);
            return tz < levels ? tz : levels;
#else
            int r = 0;
            while (r < levels && (h & 1) == 0) { h >>= 1; ++r; }
            return r;
#endif
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong Mix(ulong z)
        {
            // splitmix64 finalizer
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        // 4-bit-per-axis Hilbert lookup table: index = (state << 8) | (x4 << 4) | y4,
        // value = (nextState << 8) | outByte (2 KB total, fits in L1 cache).
        static readonly ushort[] HilbertLut = BuildHilbertLut();

        static ushort[] BuildHilbertLut()
        {
            var lut = new ushort[1024];
            for (int st = 0; st < 4; ++st) {
                for (int x4 = 0; x4 < 16; ++x4) {
                    for (int y4 = 0; y4 < 16; ++y4) {
                        int s = st, d = 0;
                        for (int b = 3; b >= 0; --b) {
                            int bx = (x4 >> b) & 1, by = (y4 >> b) & 1;
                            if ((s & 1) != 0) { int t = bx; bx = by; by = t; }
                            if ((s & 2) != 0) { bx ^= 1; by ^= 1; }
                            d = (d << 2) | ((3 * bx) ^ by);
                            if (by == 0) s ^= bx == 1 ? 3 : 1;
                        }
                        lut[(st << 8) | (x4 << 4) | y4] = (ushort)((s << 8) | d);
                    }
                }
            }
            return lut;
        }

        /// <summary> position of (x, y) on the Hilbert curve of the 2^16 x 2^16 grid </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static long HilbertIndex(int x, int y)
        {
            var lut = HilbertLut;
            int e0 = lut[((x >> 12) << 4) | (y >> 12)];
            int e1 = lut[(e0 & 0x300) | (((x >> 8) & 15) << 4) | ((y >> 8) & 15)];
            int e2 = lut[(e1 & 0x300) | (((x >> 4) & 15) << 4) | ((y >> 4) & 15)];
            int e3 = lut[(e2 & 0x300) | ((x & 15) << 4) | (y & 15)];
            return ((long)(e0 & 0xFF) << 24) | ((long)(e1 & 0xFF) << 16) | ((long)(e2 & 0xFF) << 8) | (uint)(e3 & 0xFF);
        }

        // ---------------------------------------------------------------- construction

        /// <summary>
        /// Inserts all points in their order. Returns false if they span no area (fewer than three distinct points, or
        /// all collinear): no triangle exists then.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal bool Build(CancellationToken cancellationToken)
        {
            int n = N;
            if (n < 3) return false;
            // the first triangle: the first point, the first one distinct from it, the first one off their line
            int a = 0, b = -1, c = -1, ib = -1, ic = -1;
            for (int p = 1; p < n; ++p) {
                if (X[p] != X[a] || Y[p] != Y[a]) { b = p; ib = p; break; }
            }
            if (b < 0) return false;
            for (int p = ib + 1; p < n; ++p) {
                if (Orient(a, b, p) != 0) { c = p; ic = p; break; }
            }
            if (c < 0) return false;
            if (Orient(a, b, c) < 0) { int t = b; b = c; c = t; }
            CreateFirst(a, b, c);
            for (int i = 1; i < n; ++i) {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (i == ib || i == ic) continue;
                Insert(i);
            }
            return true;
        }

        void CreateFirst(int a, int b, int c)
        {
            // triangle 0 = (a, b, c); ghosts 1, 2, 3 on edges a-b, b-c, c-a
            int inf = Infinite;
            SetTriangle(0, a, b, c);
            SetTriangle(1, b, a, inf);
            SetTriangle(2, c, b, inf);
            SetTriangle(3, a, c, inf);
            Link(0, 3);     // a->b with b->a
            Link(1, 6);     // b->c with c->b
            Link(2, 9);     // c->a with a->c
            Link(4, 11);    // ghost1 a->inf with ghost3 inf->a
            Link(5, 7);     // ghost1 inf->b with ghost2 b->inf
            Link(8, 10);    // ghost2 inf->c with ghost3 c->inf
            TriangleSlots = 4;
            Vertex[a] = a; Vertex[b] = b; Vertex[c] = c;
            hint = 0;
        }

        void SetTriangle(int t, int a, int b, int c) { V[3 * t] = a; V[3 * t + 1] = b; V[3 * t + 2] = c; }
        void Link(int e, int f) { H[e] = f; H[f] = e; }

        static int Next(int e) => e % 3 == 2 ? e - 2 : e + 1;

        /// <summary>
        /// Inserts point p. An exact duplicate of a vertex is mapped to it (and the vertex's representative becomes the
        /// smaller input index).
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal void Insert(int p)
        {
            FailureVertex = p;
            int t = Locate(p, out int duplicate);
            if (duplicate >= 0) {
                Vertex[p] = duplicate;
                if (Input[p] < Representative[duplicate]) Representative[duplicate] = Input[p];
                return;
            }
            Vertex[p] = p;
            Cavity(t, p);
        }

        /// <summary>
        /// A triangle in conflict with p: the real triangle that contains it (closed), or the ghost of a hull edge that sees
        /// it strictly. Sets duplicate to the vertex with p's coordinates if there is one.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        int Locate(int p, out int duplicate)
        {
            duplicate = -1;
            var X = this.X; var Y = this.Y; var V = this.V; var H = this.H;
            int inf = Infinite;
            double px = X[p], py = Y[p];
            var pp = new Vector2d(px, py);
            int t = hint, entry = -1;
            uint ws = walkState;
            long steps = 0;
            long limit = 16L * TriangleSlots + 64;
            for (long step = 0; step < limit; ++step) {
                ws ^= ws << 13; ws ^= ws >> 17; ws ^= ws << 5;
                int start = (int)(ws % 3);
                int b0 = 3 * t;
                int v0 = V[b0], v1 = V[b0 + 1], v2 = V[b0 + 2];
                int moved = -1;
                if (start == 0) {
                    if (b0 != entry && ExactPredicates.Orient2d(new Vector2d(X[v0], Y[v0]), new Vector2d(X[v1], Y[v1]), pp) < 0) moved = b0;
                    else if (b0 + 1 != entry && ExactPredicates.Orient2d(new Vector2d(X[v1], Y[v1]), new Vector2d(X[v2], Y[v2]), pp) < 0) moved = b0 + 1;
                    else if (b0 + 2 != entry && ExactPredicates.Orient2d(new Vector2d(X[v2], Y[v2]), new Vector2d(X[v0], Y[v0]), pp) < 0) moved = b0 + 2;
                } else if (start == 1) {
                    if (b0 + 1 != entry && ExactPredicates.Orient2d(new Vector2d(X[v1], Y[v1]), new Vector2d(X[v2], Y[v2]), pp) < 0) moved = b0 + 1;
                    else if (b0 + 2 != entry && ExactPredicates.Orient2d(new Vector2d(X[v2], Y[v2]), new Vector2d(X[v0], Y[v0]), pp) < 0) moved = b0 + 2;
                    else if (b0 != entry && ExactPredicates.Orient2d(new Vector2d(X[v0], Y[v0]), new Vector2d(X[v1], Y[v1]), pp) < 0) moved = b0;
                } else {
                    if (b0 + 2 != entry && ExactPredicates.Orient2d(new Vector2d(X[v2], Y[v2]), new Vector2d(X[v0], Y[v0]), pp) < 0) moved = b0 + 2;
                    else if (b0 != entry && ExactPredicates.Orient2d(new Vector2d(X[v0], Y[v0]), new Vector2d(X[v1], Y[v1]), pp) < 0) moved = b0;
                    else if (b0 + 1 != entry && ExactPredicates.Orient2d(new Vector2d(X[v1], Y[v1]), new Vector2d(X[v2], Y[v2]), pp) < 0) moved = b0 + 1;
                }
                if (moved < 0) {
                    walkState = ws;
                    WalkSteps += steps;
                    if (X[v0] == px && Y[v0] == py) { duplicate = v0; return t; }
                    if (X[v1] == px && Y[v1] == py) { duplicate = v1; return t; }
                    if (X[v2] == px && Y[v2] == py) { duplicate = v2; return t; }
                    return t;
                }
                ++steps;
                entry = H[moved];
                t = entry / 3;
                int tb = 3 * t;
                if (V[tb] == inf || V[tb + 1] == inf || V[tb + 2] == inf) { walkState = ws; WalkSteps += steps; return t; }   // stepped over a hull edge that sees p strictly
            }
            walkState = ws;
            WalkSteps += steps;
            // not reached in a Delaunay triangulation; a linear search is still correct
            return LocateByScan(p, out duplicate);
        }

        int LocateByScan(int p, out int duplicate)
        {
            duplicate = -1;
            for (int t = 0; t < TriangleSlots; ++t) {
                if (IsGhost(t)) continue;
                bool inside = true;
                for (int k = 0; k < 3 && inside; ++k)
                    if (Orient(V[3 * t + k], V[3 * t + (k + 1) % 3], p) < 0) inside = false;
                if (!inside) continue;
                for (int k = 0; k < 3; ++k) {
                    int u = V[3 * t + k];
                    if (X[u] == X[p] && Y[u] == Y[p]) { duplicate = u; break; }
                }
                return t;
            }
            for (int t = 0; t < TriangleSlots; ++t)
                if (IsGhost(t) && Conflict(t, p)) return t;
            throw new InvalidOperationException("DelaunayKernel2: no triangle in conflict with a point");
        }

        /// <summary>
        /// p lies strictly inside the circumcircle of real triangle t; for a ghost (a, b, inf): p lies strictly on the outer
        /// side of a-b, or in the open segment a-b (the limit of the circles through a, b).
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        bool Conflict(int t, int p)
        {
            int i = 3 * t;
            int a = V[i], b = V[i + 1], c = V[i + 2];
            var pp = new Vector2d(X[p], Y[p]);
            if (c == Infinite) return GhostConflict(a, b, pp);
            if (a == Infinite) return GhostConflict(b, c, pp);
            if (b == Infinite) return GhostConflict(c, a, pp);
            return ExactPredicates.InCircle(new Vector2d(X[a], Y[a]), new Vector2d(X[b], Y[b]), new Vector2d(X[c], Y[c]), pp) > 0;
        }

        bool GhostConflict(int a, int b, Vector2d p)
        {
            int o = ExactPredicates.Orient2d(new Vector2d(X[a], Y[a]), new Vector2d(X[b], Y[b]), p);
            if (o != 0) return o > 0;
            return X[a] != X[b] ? Between(X[a], X[b], p.x) : Between(Y[a], Y[b], p.y);
        }

        static bool Between(double a, double b, double v) => a < b ? a < v && v < b : b < v && v < a;

        /// <summary> Removes the triangles in conflict with p (a star-shaped region around it) and connects p to its boundary. </summary>
        [MethodImpl(JitHints.Optimize)]
        void Cavity(int t0, int p)
        {
            if (++stamp == int.MaxValue) { Array.Clear(mark, 0, mark.Length); Array.Clear(reject, 0, reject.Length); stamp = 1; }
            int st = stamp;
            var X = this.X; var Y = this.Y; var V = this.V; var H = this.H;
            var markArr = this.mark; var rejectArr = this.reject;
            var tU = tmpU; var tV = tmpV; var tOut = tmpOut;
            int inf = Infinite;
            var pp = new Vector2d(X[p], Y[p]);
            int sp = 0, nc = 0, nb = 0;
            markArr[t0] = st;
            stack[sp++] = t0;
            while (sp > 0) {
                int t = stack[--sp];
                if (nc == cavity.Length) Array.Resize(ref cavity, 2 * nc);
                cavity[nc++] = t;
                int b0 = 3 * t;
                for (int k = 0; k < 3; ++k) {
                    int e = b0 + k, outside = H[e], t2 = outside / 3;
                    if (markArr[t2] == st) continue;
                    if (rejectArr[t2] != st) {
                        int i2 = 3 * t2;
                        int a = V[i2], b = V[i2 + 1], c = V[i2 + 2];
                        bool inConf;
                        if (c == inf) inConf = GhostConflict(a, b, pp);
                        else if (a == inf) inConf = GhostConflict(b, c, pp);
                        else if (b == inf) inConf = GhostConflict(c, a, pp);
                        else inConf = ExactPredicates.InCircle(new Vector2d(X[a], Y[a]), new Vector2d(X[b], Y[b]), new Vector2d(X[c], Y[c]), pp) > 0;
                        if (inConf) {
                            markArr[t2] = st;
                            if (sp == stack.Length) Array.Resize(ref stack, 2 * sp);
                            stack[sp++] = t2;
                            continue;
                        }
                        rejectArr[t2] = st;
                    }
                    if (nb == tU.Length) { EnsureTemp(2 * nb); tU = tmpU; tV = tmpV; tOut = tmpOut; }
                    // snapshot boundary vertices and outside half-edge while V and H are still read-only
                    tU[nb] = V[e];
                    tV[nb] = V[k == 2 ? b0 : e + 1];
                    tOut[nb] = outside;
                    ++nb;
                }
            }
            if (nb != nc + 2) throw new InvalidOperationException("DelaunayKernel2: the cavity is not a disk");
            if (cavity.Length < nb) Array.Resize(ref cavity, Math.Max(nb, 2 * cavity.Length));
            // new triangles: the cavity's slots, then two new ones
            int slots = TriangleSlots;
            if (slots + 2 > V.Length / 3) { Grow(); V = this.V; H = this.H; }
            var cav = cavity;
            cav[nc] = slots;
            cav[nc + 1] = slots + 1;
            var sAt = startAt;
            int real = -1;
            for (int i = 0; i < nb; ++i) {
                int u = tU[i], v = tV[i], o = tOut[i];
                int s = cav[i];
                sAt[u] = s;
                if (u != inf && v != inf) real = s;
                int sb = 3 * s;
                V[sb] = u; V[sb + 1] = v; V[sb + 2] = p;
                H[sb] = o; H[o] = sb;
            }
            for (int i = 0; i < nb; ++i) {
                int s = cav[i];
                int e1 = 3 * s + 1, e2 = 3 * sAt[tV[i]] + 2;
                H[e1] = e2; H[e2] = e1;
            }
            TriangleSlots = slots + 2;
            if (real >= 0) hint = real;
        }

        int[] tmpU = new int[64], tmpV = new int[64], tmpOut = new int[64];

        void Grow()
        {
            int capacity = 2 * (V.Length / 3);
            Array.Resize(ref V, 3 * capacity);
            Array.Resize(ref H, 3 * capacity);
            Array.Resize(ref mark, capacity);
            Array.Resize(ref reject, capacity);
        }

        // keeps tmp arrays large enough for the cavity boundary
        void EnsureTemp(int size)
        {
            if (tmpU.Length >= size) return;
            Array.Resize(ref tmpU, size); Array.Resize(ref tmpV, size); Array.Resize(ref tmpOut, size);
        }

        // ---------------------------------------------------------------- ties

        /// <summary>
        /// Makes the result independent of the insertion order (decision D18): every Delaunay cell with more than three
        /// vertices (cocircular points, the triangles joined by edges whose four points are cocircular) is re-triangulated as
        /// a fan from its vertex with the smallest representative index. Also verifies the local Delaunay property of every
        /// interior edge and the orientation of every triangle. Returns the number of edges with four cocircular points
        /// before the fan, or -1 if the verification failed.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal int CanonicalizeTies(out string failure)
        {
            failure = null;
            FailureVertex = -1;
            int slots = TriangleSlots;
            var X = this.X; var Y = this.Y; var V = this.V; var H = this.H;
            int inf = Infinite;
            int[] parent = null;
            int ties = 0;
            for (int t = 0, i = 0; t < slots; ++t, i += 3) {
                int va = V[i], vb = V[i + 1], vc = V[i + 2];
                if (va == inf || vb == inf || vc == inf) continue;
                var a = new Vector2d(X[va], Y[va]);
                var b = new Vector2d(X[vb], Y[vb]);
                var c = new Vector2d(X[vc], Y[vc]);
                if (ExactPredicates.Orient2d(a, b, c) <= 0) { failure = "triangle " + t + " is not counter-clockwise"; FailureVertex = va; return -1; }
                for (int k = 0; k < 3; ++k) {
                    int e = i + k, f = H[e];
                    int ve = k == 0 ? va : k == 1 ? vb : vc;
                    int vn = k == 0 ? vb : k == 1 ? vc : va;
                    int t2 = f / 3;
                    int fBase = 3 * t2;
                    int fNext = f - fBase == 2 ? fBase : f + 1;
                    if (H[f] != e || V[f] != vn || V[fNext] != ve) { failure = "half-edge " + e + " has no matching twin"; FailureVertex = ve; return -1; }
                    if (f < e) continue;
                    int v2a = V[fBase], v2b = V[fBase + 1], v2c = V[fBase + 2];
                    if (v2a == inf || v2b == inf || v2c == inf) continue;
                    int vd = V[fNext == fBase + 2 ? fBase : fNext + 1];
                    int s = ExactPredicates.InCircle(a, b, c, new Vector2d(X[vd], Y[vd]));
                    if (s > 0) { failure = "edge " + ve + "-" + vn + " is not locally Delaunay"; FailureVertex = ve; return -1; }
                    if (s == 0) {
                        if (parent == null) { parent = new int[slots]; for (int j = 0; j < slots; ++j) parent[j] = j; }
                        Union(parent, t, t2);
                        ++ties;
                    }
                }
            }
            if (!HullIsConvex(out failure)) return -1;
            if (ties == 0) return 0;
            // flatten union-find roots once so member grouping and Fan read parent[t] directly in O(1)
            var count = new int[slots + 1];
            for (int t = 0, i = 0; t < slots; ++t, i += 3) {
                if (V[i] == inf || V[i + 1] == inf || V[i + 2] == inf) { parent[t] = -1; continue; }
                int r = Find(parent, t);
                parent[t] = r;
                count[r + 1]++;
            }
            for (int t = 0; t < slots; ++t) count[t + 1] += count[t];
            var members = new int[count[slots]];
            var fill = (int[])count.Clone();
            for (int t = 0; t < slots; ++t) {
                int r = parent[t];
                if (r >= 0) members[fill[r]++] = t;
            }
            var nextVertex = new int[N + 1];
            var nextOutside = new int[N + 1];
            for (int root = 0; root < slots; ++root) {
                int from = count[root], to = count[root + 1];
                if (to - from < 2) continue;
                Fan(parent, root, members, from, to, nextVertex, nextOutside);
            }
            return ties;
        }

        Vector2d P(int v) => new Vector2d(X[v], Y[v]);

        static int Find(int[] parent, int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }

        static void Union(int[] parent, int a, int b)
        {
            a = Find(parent, a); b = Find(parent, b);
            if (a == b) return;
            if (a < b) parent[b] = a; else parent[a] = b;
        }

        void Fan(int[] parent, int root, int[] members, int from, int to, int[] nextVertex, int[] nextOutside)
        {
            var V = this.V; var H = this.H; var rep = Representative;
            int start = -1, startRep = int.MaxValue, nb = 0;
            for (int m = from; m < to; ++m) {
                int b0 = 3 * members[m];
                for (int k = 0; k < 3; ++k) {
                    int e = b0 + k, f = H[e];
                    int t2 = f / 3;
                    if (parent[t2] == root) continue;
                    int u = V[e];
                    nextVertex[u] = V[k == 2 ? b0 : e + 1];
                    nextOutside[u] = f;
                    int ru = rep[u];
                    if (start < 0 || ru < startRep) { start = u; startRep = ru; }
                    ++nb;
                }
            }
            int cells = to - from;
            if (nb != cells + 2) throw new InvalidOperationException("DelaunayKernel2: a cocircular cell is not a disk");
            // polygon w[0] = start, w[1], ... counter-clockwise; triangles (start, w[i], w[i+1]) for i = 1 .. nb-2
            int prevSlot = -1;
            int w1 = nextVertex[start];
            int firstOutside = nextOutside[start];
            int cur = w1;
            for (int i = 0; i < cells; ++i) {
                int s = members[from + i];
                int nxt = nextVertex[cur];
                int sb = 3 * s;
                V[sb] = start; V[sb + 1] = cur; V[sb + 2] = nxt;
                int o1 = nextOutside[cur];
                H[sb + 1] = o1; H[o1] = sb + 1;
                if (i == 0) { H[sb] = firstOutside; H[firstOutside] = sb; }
                else { int pe = 3 * prevSlot + 2; H[sb] = pe; H[pe] = sb; }
                if (i == cells - 1) { int o2 = nextOutside[nxt]; H[sb + 2] = o2; H[o2] = sb + 2; }
                prevSlot = s;
                cur = nxt;
            }
        }

        /// <summary>
        /// The ghosts form one cycle around the vertex at infinity, the hull turns left or goes straight at every vertex,
        /// and it winds once (exactly one lexicographically smallest local minimum).
        /// </summary>
        bool HullIsConvex(out string failure)
        {
            failure = null;
            int g = -1, total = 0;
            var V = this.V; int inf = Infinite;
            for (int t = 0, i = 0; t < TriangleSlots; ++t, i += 3) {
                if (V[i] == inf || V[i + 1] == inf || V[i + 2] == inf) {
                    if (g < 0) g = t;
                    ++total;
                }
            }
            if (g < 0) { failure = "no hull"; return false; }
            // walk the hull: from ghost (a, b, inf), the next ghost is across the edge b -> inf... rotate around inf
            int count = 0, minima = 0;
            int cur = g;
            do {
                HullEdge(cur, out int a, out int b, out int eInfToA);
                // next ghost: the one sharing edge b - inf
                int next = NextGhost(cur);
                HullEdge(next, out int b2, out int c, out _);
                if (b2 != b) { failure = "hull ghosts are not linked"; FailureVertex = b; return false; }
                if (Orient(a, b, c) > 0) { failure = "hull is not convex at vertex " + b; FailureVertex = b; return false; }
                if (Less(b, a) && Less(b, c)) ++minima;
                cur = next;
                if (++count > total) { failure = "hull cycle too long"; return false; }
            } while (cur != g);
            if (count != total) { failure = "hull ghosts form several cycles"; return false; }
            if (minima != 1) { failure = "hull winds " + minima + " times"; return false; }
            return true;
        }

        bool Less(int u, int v) => X[u] < X[v] || (X[u] == X[v] && Y[u] < Y[v]);

        /// <summary> the hull edge (a, b) of a ghost, in the ghost's order (interior to the right of a -> b) </summary>
        void HullEdge(int g, out int a, out int b, out int infEdge)
        {
            int i = 3 * g;
            int k = V[i] == Infinite ? 0 : V[i + 1] == Infinite ? 1 : 2;
            a = V[i + (k + 1) % 3]; b = V[i + (k + 2) % 3];
            infEdge = i + k;   // inf -> a
        }

        /// <summary> the ghost after g along the hull: across g's half-edge b -> inf </summary>
        int NextGhost(int g)
        {
            int i = 3 * g;
            int k = V[i] == Infinite ? 0 : V[i + 1] == Infinite ? 1 : 2;
            int bToInf = i + (k + 2) % 3;
            return H[bToInf] / 3;
        }
    }
}
