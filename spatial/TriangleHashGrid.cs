// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;

namespace g3
{
    /// <summary>
    /// Grid of triangle ids (non-negative, eg DMesh3 triangle ids) by the cells their bounding boxes overlap,
    /// with insert and remove, for meshes that change (eg during a reduction). Hierarchical: level 0 has the
    /// given cell size, each further level LevelFactor times larger cells; a triangle is stored on the
    /// finest level where its box overlaps at most MaxCellsPerTriangle cells, a query visits every level. So
    /// triangles that grow (late in a reduction) or a few large ones among many small ones cost neither a
    /// long list that every query visits nor a rebuild with coarser cells for all.
    /// Not thread-safe, also not for concurrent queries (Query marks the triangles it has seen).
    /// </summary>
    public class TriangleHashGrid
    {
        /// <summary> a triangle is stored on the finest level where its box overlaps at most this many cells </summary>
        public int MaxCellsPerTriangle = 16;
        /// <summary> cell size ratio of consecutive levels </summary>
        public const int LevelFactor = 4;

        Vector3d origin;
        double cellSize;
        // per level: cell key -> triangles
        List<Dictionary<long, List<int>>> levels = new List<Dictionary<long, List<int>>>();
        struct Entry
        {
            public bool Present;
            public int Level;       // -1: not on a level (non-finite box, or out of the range of all levels), in `unplaced`
            public long[] Keys;
            public AxisAlignedBox3d Box;
            public int Stamp;       // the last query that saw it
        }
        Entry[] entries = new Entry[0];
        int count_present;
        int stamp;
        HashSet<int> unplaced = new HashSet<int>();

        const int MaxLevels = 20;
        const long Bias = 1 << 20;

        public TriangleHashGrid(Vector3d origin, double cellSize)
        {
            this.origin = origin;
            this.cellSize = cellSize;
        }

        /// <summary> number of levels in use (diagnostics) </summary>
        public int LevelCount { get { return levels.Count; } }
        /// <summary> number of triangles in the grid </summary>
        public int Count { get { return count_present; } }

        double level_size(int level)
        {
            return level == 0 ? cellSize : cellSize * Math.Pow(LevelFactor, level);
        }

        // cell range of the box on the level; false if out of the key range (or not finite)
        bool cell_range(ref AxisAlignedBox3d box, int level, out Vector3i lo, out Vector3i hi)
        {
            double s = level_size(level);
            double ax = Math.Floor((box.Min.x - origin.x) / s), bx = Math.Floor((box.Max.x - origin.x) / s);
            if (!(ax >= -Bias + 1 && bx < Bias - 1 && ax <= bx)) { lo = hi = Vector3i.Zero; return false; }
            double ay = Math.Floor((box.Min.y - origin.y) / s), by = Math.Floor((box.Max.y - origin.y) / s);
            if (!(ay >= -Bias + 1 && by < Bias - 1 && ay <= by)) { lo = hi = Vector3i.Zero; return false; }
            double az = Math.Floor((box.Min.z - origin.z) / s), bz = Math.Floor((box.Max.z - origin.z) / s);
            if (!(az >= -Bias + 1 && bz < Bias - 1 && az <= bz)) { lo = hi = Vector3i.Zero; return false; }
            lo = new Vector3i((int)ax, (int)ay, (int)az);
            hi = new Vector3i((int)bx, (int)by, (int)bz);
            return true;
        }

        static long count(Vector3i lo, Vector3i hi)
        {
            return (long)(hi.x - lo.x + 1) * (hi.y - lo.y + 1) * (hi.z - lo.z + 1);
        }

        static long key(int i, int j, int k)
        {
            return (i + Bias) | ((j + Bias) << 21) | ((k + Bias) << 42);
        }

        static Vector3i unkey(long kk)
        {
            const long mask = (1 << 21) - 1;
            return new Vector3i((int)((kk & mask) - Bias), (int)(((kk >> 21) & mask) - Bias), (int)(((kk >> 42) & mask) - Bias));
        }

        public void Insert(int tid, AxisAlignedBox3d box)
        {
            if (tid < 0)
                throw new ArgumentOutOfRangeException("tid");
            Remove(tid);
            if (tid >= entries.Length)
                Array.Resize(ref entries, Math.Max(tid + 1, 2 * entries.Length));
            Entry e = new Entry() { Present = true, Level = -1, Box = box, Stamp = entries[tid].Stamp };
            for (int level = 0; level < MaxLevels; ++level) {
                Vector3i lo, hi;
                // out of the key range far from the origin: coarser levels have a larger range
                if (cell_range(ref box, level, out lo, out hi) == false)
                    continue;
                if (count(lo, hi) > MaxCellsPerTriangle)
                    continue;
                while (levels.Count <= level)
                    levels.Add(new Dictionary<long, List<int>>());
                var cells = levels[level];
                long[] keys = new long[count(lo, hi)];
                int idx = 0;
                for (int k = lo.z; k <= hi.z; ++k)
                    for (int j = lo.y; j <= hi.y; ++j)
                        for (int i = lo.x; i <= hi.x; ++i) {
                            long kk = key(i, j, k);
                            List<int> list;
                            if (cells.TryGetValue(kk, out list) == false) {
                                list = new List<int>();
                                cells[kk] = list;
                            }
                            list.Add(tid);
                            keys[idx++] = kk;
                        }
                e.Level = level;
                e.Keys = keys;
                break;
            }
            if (e.Level < 0)
                unplaced.Add(tid);
            entries[tid] = e;
            count_present++;
        }

        /// <summary>
        /// (internal) updates the box of an existing triangle tid in place. When tid remains on level 0 with the exact
        /// same cell set (the common case for small vertex moves), only entries[tid].Box is updated with zero dictionary
        /// mutations or array allocations; otherwise falls back to Insert(tid, box).
        /// </summary>
        internal void Update(int tid, AxisAlignedBox3d box)
        {
            if (tid >= 0 && tid < entries.Length) {
                ref Entry e = ref entries[tid];
                if (e.Present && e.Level == 0 && e.Keys != null
                    && cell_range(ref box, 0, out Vector3i lo, out Vector3i hi)
                    && count(lo, hi) == e.Keys.Length) {
                    long[] keys = e.Keys;
                    int idx = 0;
                    bool same = true;
                    for (int k = lo.z; k <= hi.z && same; ++k)
                        for (int j = lo.y; j <= hi.y && same; ++j)
                            for (int i = lo.x; i <= hi.x; ++i) {
                                if (keys[idx++] != key(i, j, k)) { same = false; break; }
                            }
                    if (same) {
                        e.Box = box;
                        return;
                    }
                }
            }
            Insert(tid, box);
        }

        public void Remove(int tid)
        {
            if (tid < 0 || tid >= entries.Length || entries[tid].Present == false)
                return;
            Entry e = entries[tid];
            entries[tid] = new Entry() { Stamp = e.Stamp };
            count_present--;
            if (e.Level < 0) {
                unplaced.Remove(tid);
                return;
            }
            var cells = levels[e.Level];
            foreach (long kk in e.Keys) {
                List<int> list;
                if (cells.TryGetValue(kk, out list)) {
                    // swap-remove: the order within a cell does not matter
                    int i = list.IndexOf(tid);
                    if (i >= 0) {
                        list[i] = list[list.Count - 1];
                        list.RemoveAt(list.Count - 1);
                    }
                    if (list.Count == 0) cells.Remove(kk);
                }
            }
        }

        /// <summary> the box stored for the triangle </summary>
        public bool TryGetBox(int tid, out AxisAlignedBox3d box)
        {
            if (tid < 0 || tid >= entries.Length || entries[tid].Present == false) {
                box = AxisAlignedBox3d.Empty;
                return false;
            }
            box = entries[tid].Box;
            return true;
        }

        /// <summary>
        /// calls f once for every triangle whose (closed) box intersects the given box, and for every triangle with a
        /// non-finite box; f must not insert or remove triangles
        /// </summary>
        public void Query(AxisAlignedBox3d box, Action<int> f)
        {
            if (++stamp == int.MaxValue) {
                for (int i = 0; i < entries.Length; ++i) entries[i].Stamp = 0;
                stamp = 1;
            }
            for (int level = 0; level < levels.Count; ++level) {
                var cells = levels[level];
                if (cells.Count == 0)
                    continue;
                Vector3i lo, hi;
                bool inRange = cell_range(ref box, level, out lo, out hi);
                if (inRange == false || count(lo, hi) > cells.Count) {
                    // the box overlaps more cells than are occupied (or leaves the key range): go through
                    // the occupied ones
                    foreach (var kv in cells) {
                        Vector3i c = unkey(kv.Key);
                        if (inRange == false || (c.x >= lo.x && c.x <= hi.x && c.y >= lo.y && c.y <= hi.y && c.z >= lo.z && c.z <= hi.z))
                            visit(kv.Value, ref box, f);
                    }
                    continue;
                }
                for (int k = lo.z; k <= hi.z; ++k)
                    for (int j = lo.y; j <= hi.y; ++j)
                        for (int i = lo.x; i <= hi.x; ++i) {
                            List<int> list;
                            if (cells.TryGetValue(key(i, j, k), out list))
                                visit(list, ref box, f);
                        }
            }
            foreach (int tid in unplaced)
                if (is_finite(ref entries[tid].Box) == false || overlap(ref entries[tid].Box, ref box))
                    f(tid);
        }

        void visit(List<int> list, ref AxisAlignedBox3d box, Action<int> f)
        {
            for (int q = 0; q < list.Count; ++q) {
                int tid = list[q];
                if (entries[tid].Stamp == stamp)
                    continue;
                entries[tid].Stamp = stamp;
                if (overlap(ref entries[tid].Box, ref box))
                    f(tid);
            }
        }

        /// <summary> (internal) grid origin and base cell size (for spatial independent-set selection on the same grid) </summary>
        internal Vector3d Origin { get { return origin; } }
        internal double CellSize { get { return cellSize; } }

        /// <summary>
        /// (internal) caller-owned deduplication and output buffer for concurrent read-only queries (QueryReadOnly).
        /// Uses a compact generation-stamped open-addressed table so Clear() is O(1) without touching large per-mesh arrays.
        /// </summary>
        internal sealed class QueryBuffer
        {
            int[] keys = new int[256];
            int[] gens = new int[256];
            int gen = 1;
            int mask = 255;
            public readonly List<int> Results = new List<int>(64);

            public void Clear()
            {
                Results.Clear();
                if (++gen == int.MaxValue) {
                    Array.Clear(gens, 0, gens.Length);
                    gen = 1;
                }
            }

            public void Add(int tid)
            {
                if ((Results.Count + 1) * 2 > keys.Length)
                    grow();
                int slot = (int)(((uint)tid * 2654435761u) & (uint)mask);
                while (gens[slot] == gen) {
                    if (keys[slot] == tid) return;
                    slot = (slot + 1) & mask;
                }
                keys[slot] = tid;
                gens[slot] = gen;
                Results.Add(tid);
            }

            void grow()
            {
                int newLen = keys.Length * 2;
                int newMask = newLen - 1;
                int[] newKeys = new int[newLen];
                int[] newGens = new int[newLen];
                int g = gen;
                for (int i = 0; i < Results.Count; ++i) {
                    int tid = Results[i];
                    int slot = (int)(((uint)tid * 2654435761u) & (uint)newMask);
                    while (newGens[slot] == g)
                        slot = (slot + 1) & newMask;
                    newKeys[slot] = tid;
                    newGens[slot] = g;
                }
                keys = newKeys;
                gens = newGens;
                mask = newMask;
            }
        }

        /// <summary>
        /// (internal) thread-safe read-only query while no thread mutates the grid: collects every triangle id whose
        /// (closed) box intersects the given box (or whose box is non-finite) into buf.Results, each id at most once.
        /// </summary>
        internal void QueryReadOnly(AxisAlignedBox3d box, QueryBuffer buf)
        {
            buf.Clear();
            for (int level = 0; level < levels.Count; ++level) {
                var cells = levels[level];
                if (cells.Count == 0)
                    continue;
                Vector3i lo, hi;
                bool inRange = cell_range(ref box, level, out lo, out hi);
                if (inRange == false || count(lo, hi) > cells.Count) {
                    foreach (var kv in cells) {
                        Vector3i c = unkey(kv.Key);
                        if (inRange == false || (c.x >= lo.x && c.x <= hi.x && c.y >= lo.y && c.y <= hi.y && c.z >= lo.z && c.z <= hi.z))
                            visit_readonly(kv.Value, ref box, buf);
                    }
                    continue;
                }
                for (int k = lo.z; k <= hi.z; ++k)
                    for (int j = lo.y; j <= hi.y; ++j)
                        for (int i = lo.x; i <= hi.x; ++i) {
                            List<int> list;
                            if (cells.TryGetValue(key(i, j, k), out list))
                                visit_readonly(list, ref box, buf);
                        }
            }
            foreach (int tid in unplaced)
                if (is_finite(ref entries[tid].Box) == false || overlap(ref entries[tid].Box, ref box))
                    buf.Add(tid);
        }

        void visit_readonly(List<int> list, ref AxisAlignedBox3d box, QueryBuffer buf)
        {
            for (int q = 0; q < list.Count; ++q) {
                int tid = list[q];
                if (overlap(ref entries[tid].Box, ref box))
                    buf.Add(tid);
            }
        }

        /// <summary>
        /// (internal) would Query(box) call f for the present triangle tid? Exactly its test: the closed boxes overlap,
        /// or the triangle is not on a level and its box is not finite
        /// </summary>
        internal bool QueryMatches(int tid, ref AxisAlignedBox3d box)
        {
            if (tid < 0 || tid >= entries.Length || entries[tid].Present == false)
                return false;
            if (entries[tid].Level < 0 && is_finite(ref entries[tid].Box) == false)
                return true;
            return overlap(ref entries[tid].Box, ref box);
        }

        static bool is_finite(ref AxisAlignedBox3d b)
        {
            double s = b.Min.x + b.Min.y + b.Min.z + b.Max.x + b.Max.y + b.Max.z;
            return !(double.IsNaN(s) || double.IsInfinity(s));
        }

        // closed boxes (touching counts, also flat boxes of axis-aligned triangles)
        static bool overlap(ref AxisAlignedBox3d a, ref AxisAlignedBox3d b)
        {
            return a.Min.x <= b.Max.x && b.Min.x <= a.Max.x && a.Min.y <= b.Max.y && b.Min.y <= a.Max.y
                && a.Min.z <= b.Max.z && b.Min.z <= a.Max.z;
        }
    }
}
