// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using g3;

namespace gs
{
    /// <summary>
    /// Shared deterministic independent-set round machinery for the vertex-move passes on an alpha wrap
    /// (AlphaWrapSnapPass and AlphaWrapFeaturePass):
    ///   - BoxConflictSet pre-selects a batch of up to W vertices whose closed move boxes (old 1-ring plus all
    ///     trial positions) are pairwise disjoint, using the TriangleHashGrid's base cells (2^k scale invariant).
    ///   - Because closed move boxes are pairwise disjoint, admitted vertices share no 1-ring triangles or vertices
    ///     and no trial triangle of one vertex can overlap any old or new triangle of another; therefore concurrent
    ///     read-only evaluation against the sub-round-start state serializes identically to sequential execution of
    ///     the batch in order, and the result is bit-identical across MaxThreads = 1..N.
    ///   - ClearReadOnly runs the exact mesh self-intersection check with a single union-box QueryReadOnly per
    ///     move and zero per-call heap allocations.
    /// </summary>
    internal static class AlphaWrapVertexRounds
    {
        internal const int DefaultRoundWindow = 256;
        internal const int MinParallelBatch = 8;
        /// <summary>
        /// Maximum consecutive BoxConflictSet rejections allowed in a sub-round before flushing the current batch
        /// (reset to 0 on every admission). Guarantees O(N) total conflict probes even if all N vertices cluster into
        /// a single grid cell (at most 256 probes per admission/sub-round), while allowing normal wraps to fill full
        /// 256-vertex parallel batches without premature breaks.
        /// </summary>
        internal const int MaxConsecutiveConflicts = 256;

        internal static int ResolveThreads(int maxThreads)
        {
            if (maxThreads > 0) return maxThreads;
            return (gParallel.SerialOnThisThread || System.Threading.Thread.CurrentThread.IsThreadPoolThread) ? 1 : Environment.ProcessorCount;
        }

        internal static void Run(WorkerTeam team, int count, Action<int> body)
        {
            if (team != null && count >= MinParallelBatch) {
                team.For(count, body);
            } else {
                for (int i = 0; i < count; ++i)
                    body(i);
            }
        }

        internal static void Run(WorkerTeam team, int count, Action<int, int> body)
        {
            if (team != null && count >= MinParallelBatch) {
                team.For(count, body);
            } else {
                for (int i = 0; i < count; ++i)
                    body(i, 0);
            }
        }

        internal static AxisAlignedBox3d TriBox(Vector3d a, Vector3d b, Vector3d c)
        {
            var bx = new AxisAlignedBox3d(a);
            bx.Contain(b);
            bx.Contain(c);
            return bx;
        }

        /// <summary>
        /// Closed bounding box of a vertex's 1-ring triangles plus one target position.
        /// </summary>
        internal static AxisAlignedBox3d MoveBox(DMesh3 mesh, int vid, Vector3d target)
        {
            AxisAlignedBox3d bx = mesh.GetVtxOneRingBounds(vid);
            bx.Contain(target);
            return bx;
        }

        /// <summary>
        /// Closed-box conflict tracker on a uniform cell grid matching TriangleHashGrid's origin and base cell size.
        /// Disjoint cell ranges imply strictly disjoint closed boxes (subtraction of a constant and division by a
        /// positive cell size are monotone in IEEE-754 arithmetic). Wide, out-of-range or non-finite boxes run alone
        /// as a 1-vertex serial sub-round so they never collide with fast-path reservations.
        /// </summary>
        internal sealed class BoxConflictSet
        {
            const long Bias = 1L << 20;
            const long MaxCellsPerBox = 27;

            readonly Vector3d origin;
            readonly double h;
            readonly bool validH;
            long[] keys = new long[4096];
            int[] stamps = new int[4096];
            int mask = 4095;
            int used;
            int stamp = 1;
            int admitted;
            bool hasWide;

            internal BoxConflictSet(Vector3d origin, double cellSize)
            {
                this.origin = origin;
                this.h = cellSize;
                this.validH = cellSize > 0 && !double.IsInfinity(cellSize);
            }

            internal bool HasWide { get { return hasWide; } }

            internal void BeginRound()
            {
                admitted = 0;
                hasWide = false;
                used = 0;
                if (++stamp == int.MaxValue) {
                    Array.Clear(stamps, 0, stamps.Length);
                    stamp = 1;
                }
            }

            static long key(int i, int j, int k)
            {
                return (i + Bias) | ((j + Bias) << 21) | ((k + Bias) << 42);
            }

            static int slot_for(long k, int mask)
            {
                ulong h = (ulong)k * 11400714819323198485UL;
                return (int)(h ^ (h >> 32)) & mask;
            }

            void grow()
            {
                int oldCap = keys.Length;
                int newCap = oldCap * 2;
                int newMask = newCap - 1;
                var newKeys = new long[newCap];
                var newStamps = new int[newCap];
                int s = stamp;
                for (int i = 0; i < oldCap; ++i) {
                    if (stamps[i] != s) continue;
                    long k = keys[i];
                    int slot = slot_for(k, newMask);
                    while (newStamps[slot] == s)
                        slot = (slot + 1) & newMask;
                    newKeys[slot] = k;
                    newStamps[slot] = s;
                }
                keys = newKeys;
                stamps = newStamps;
                mask = newMask;
            }

            bool cell_range(ref AxisAlignedBox3d b, out int x0, out int y0, out int z0, out int x1, out int y1, out int z1, out int cellCount)
            {
                x0 = y0 = z0 = x1 = y1 = z1 = cellCount = 0;
                if (!validH) return false;
                double fx0 = Math.Floor((b.Min.x - origin.x) / h), fx1 = Math.Floor((b.Max.x - origin.x) / h);
                double fy0 = Math.Floor((b.Min.y - origin.y) / h), fy1 = Math.Floor((b.Max.y - origin.y) / h);
                double fz0 = Math.Floor((b.Min.z - origin.z) / h), fz1 = Math.Floor((b.Max.z - origin.z) / h);
                if (!(fx0 >= -Bias + 1 && fx1 < Bias - 1 && fx0 <= fx1
                    && fy0 >= -Bias + 1 && fy1 < Bias - 1 && fy0 <= fy1
                    && fz0 >= -Bias + 1 && fz1 < Bias - 1 && fz0 <= fz1))
                    return false;
                x0 = (int)fx0; x1 = (int)fx1;
                y0 = (int)fy0; y1 = (int)fy1;
                z0 = (int)fz0; z1 = (int)fz1;
                long count = (long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
                if (count > MaxCellsPerBox) return false;
                cellCount = (int)count;
                return true;
            }

            internal bool TryReserve(ref AxisAlignedBox3d b)
            {
                if (hasWide) return false;
                if (!cell_range(ref b, out int x0, out int y0, out int z0, out int x1, out int y1, out int z1, out int cellCount)) {
                    if (admitted > 0) return false;
                    hasWide = true;
                    admitted = 1;
                    return true;
                }
                if ((used + cellCount) * 2 >= keys.Length)
                    grow();
                int s = stamp;
                int m = mask;
                long[] ks = keys;
                int[] st = stamps;
                for (int k = z0; k <= z1; ++k)
                    for (int j = y0; j <= y1; ++j)
                        for (int i = x0; i <= x1; ++i) {
                            long ck = key(i, j, k);
                            int slot = slot_for(ck, m);
                            while (st[slot] == s) {
                                if (ks[slot] == ck) return false;
                                slot = (slot + 1) & m;
                            }
                        }
                for (int k = z0; k <= z1; ++k)
                    for (int j = y0; j <= y1; ++j)
                        for (int i = x0; i <= x1; ++i) {
                            long ck = key(i, j, k);
                            int slot = slot_for(ck, m);
                            while (st[slot] == s)
                                slot = (slot + 1) & m;
                            ks[slot] = ck;
                            st[slot] = s;
                            used++;
                        }
                admitted++;
                return true;
            }
        }

        static bool contains(List<int> list, int value)
        {
            for (int i = 0; i < list.Count; ++i)
                if (list[i] == value) return true;
            return false;
        }

        /// <summary>
        /// Thread-safe exact self-intersection check for a moved 1-ring against itself and against the rest of the mesh
        /// via a single union-box TriangleHashGrid.QueryReadOnly. Semantically identical to querying each ring
        /// triangle's box separately (refuses next to any degenerate rest triangle whose box overlaps a ring triangle).
        /// </summary>
        internal static bool ClearReadOnly(
            DMesh3 mesh, TriangleHashGrid grid, TriangleHashGrid.QueryBuffer buf,
            List<Index3i> ids, List<Triangle3d> tris, List<AxisAlignedBox3d> triBoxes, List<int> ring)
        {
            int n = tris.Count;
            if (n == 0) return true;
            triBoxes.Clear();
            AxisAlignedBox3d union = AxisAlignedBox3d.Empty;
            for (int i = 0; i < n; ++i) {
                Triangle3d A = tris[i];
                Index3i ia = ids[i];
                for (int j = i + 1; j < n; ++j) {
                    Triangle3d B = tris[j];
                    if (TriangleTriangleFilter.IntersectsBeyondShared(ia, ref A, ids[j], ref B))
                        return false;
                }
                AxisAlignedBox3d ba = TriBox(A.V0, A.V1, A.V2);
                triBoxes.Add(ba);
                union.Contain(ba);
            }
            grid.QueryReadOnly(union, buf);
            List<int> cands = buf.Results;
            for (int c = 0; c < cands.Count; ++c) {
                int tc = cands[c];
                if (contains(ring, tc) || !mesh.IsTriangle(tc))
                    continue;
                int firstHit = -1;
                for (int i = 0; i < n; ++i) {
                    AxisAlignedBox3d ba = triBoxes[i];
                    if (grid.QueryMatches(tc, ref ba)) { firstHit = i; break; }
                }
                if (firstHit < 0) continue;
                Index3i ic = mesh.GetTriangle(tc);
                Triangle3d C = new Triangle3d(mesh.GetVertex(ic.a), mesh.GetVertex(ic.b), mesh.GetVertex(ic.c));
                if (ExactTriangleIntersection.IsDegenerate(ref C))
                    return false;
                for (int i = firstHit; i < n; ++i) {
                    if (i > firstHit) {
                        AxisAlignedBox3d ba = triBoxes[i];
                        if (!grid.QueryMatches(tc, ref ba)) continue;
                    }
                    Triangle3d A = tris[i];
                    if (TriangleTriangleFilter.IntersectsBeyondShared(ids[i], ref A, ic, ref C))
                        return false;
                }
            }
            return true;
        }
    }
}
