// Distributed under the Boost Software License, Version 1.0. http://www.boost.org/LICENSE_1_0.txt
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace g3
{
    /// <summary>
    /// Removes the vertices of a boolean result that the shape does not need: new points (not input vertices)
    /// that lie inside a flat region, or on a straight edge between two flat regions, and retriangulates the
    /// region around each one. Such points come from the arrangement splitting coplanar overlapping triangles
    /// along each other's edges and diagonals (for example the faces of overlapping boxes); rounded to double,
    /// they lie slightly off the faces and edges, and repeated booleans split at them again and again.
    ///
    /// All decisions are exact: the triangles of a region lie in the same plane (their source triangles have the
    /// same plane, compared as normalized integer planes) with the same orientation, and the retriangulation uses
    /// the arrangement's exact orientation and incircle predicates in the plane's coordinate projection. A point
    /// is removed only if its triangles form one closed fan whose edges are all used by exactly two triangles,
    /// and either all of them are in one region, or exactly two of its edges separate two regions of different
    /// planes (then both edges lie on the line where the planes meet, on opposite sides of the point). The hole
    /// (a star-shaped polygon) is triangulated by ear clipping, then edges inside regions are flipped towards the
    /// Delaunay triangulation of the projection (Lawson), for better shaped triangles. The surface covers the same set, so it stays closed
    /// and keeps its exact volume; the remaining vertices keep their exact coordinates.
    ///
    /// Whether a point can be removed does not depend on the other removals (a removal keeps the regions and the
    /// lines between them), and the points are removed in a deterministic order (ComparePoints).
    /// </summary>
    internal class ExactPlanarSimplify
    {
        readonly ExactMeshArrangement arr;
        // triangles (point ids, counter-clockwise seen from the solid's outside) and their region (oriented plane)
        public readonly List<Index3i> Tris;
        readonly List<int> group;
        readonly List<bool> alive;
        // per group: the unoriented plane, an input triangle in the plane for the projection, the sign of the
        // group's orientation relative to that triangle
        readonly List<int> groupPlane = new List<int>();
        readonly List<ExactMeshArrangement.InputTriangle> groupTri = new List<ExactMeshArrangement.InputTriangle>();
        readonly List<int> groupSign = new List<int>();
        // triangles at each point (by point id): from arrays of the initial triangles (start, tris; built by Run), as a
        // list once the point's triangles change; removed: points removed (no triangles, like points without any)
        int[] vtStart, vtTris;
        List<int>[] vtList;
        bool[] vtRemoved;

        /// <summary> number of points removed </summary>
        public int Removed;
        /// <summary> number of edge flips </summary>
        public int Flips;

        /// <summary> minimum removable candidates before decomposing into independent connected components for parallel execution </summary>
        internal const int DefaultParallelFrom = 16;
        /// <summary> minimum unique source triangles before normalizing planes in parallel during candidate discovery </summary>
        internal const int DefaultParallelPlanesFrom = 64;
        /// <summary> enable parallel component and plane-normalization execution (still obeys gParallel.SerialOnThisThread) </summary>
        internal bool Parallel = true;
        /// <summary> candidate threshold for parallel component execution (per-instance hook for tests) </summary>
        internal int ParallelFrom = DefaultParallelFrom;
        /// <summary> source-triangle threshold for parallel plane normalization (per-instance hook for tests) </summary>
        internal int ParallelPlanesFrom = DefaultParallelPlanesFrom;
        /// <summary> number of connected components dispatched in parallel in Run() (0 if the direct serial path ran) </summary>
        internal int ParallelComponents;
        /// <summary> true if the parallel component pass detected a cross-component border-edge conflict and fell back to serial </summary>
        internal bool ParallelConflictFallback;

        readonly List<int> source;
        readonly List<bool> flipped;
        int[] triGroupKeys;
        bool preserveSources;
        List<int> groupSource;
        List<bool> groupFlipped;
        List<int> groupKey;
        readonly Dictionary<int, int> srcGroup = new Dictionary<int, int>();
        readonly Dictionary<(BigInteger, BigInteger, BigInteger, BigInteger), int> groups = new Dictionary<(BigInteger, BigInteger, BigInteger, BigInteger), int>();
        Dictionary<(long, int), int> keyedGroups;
        readonly Dictionary<(BigInteger, BigInteger, BigInteger, BigInteger), int> planes = new Dictionary<(BigInteger, BigInteger, BigInteger, BigInteger), int>();

        /// <summary> tris: triangles of point ids; source: input triangle (arr.Triangles) of each; flipped: oriented opposite to it </summary>
        [MethodImpl(JitHints.Optimize)]
        public ExactPlanarSimplify(ExactMeshArrangement arr, List<Index3i> tris, List<int> source, List<bool> flipped)
        {
            this.arr = arr;
            this.source = source;
            this.flipped = flipped;
            Tris = new List<Index3i>(tris);
            group = new List<int>(tris.Count);
            alive = new List<bool>(tris.Count);
            for (int i = 0; i < tris.Count; ++i) {
                group.Add(-1);
                alive.Add(true);
            }
        }

        /// <summary>
        /// Opt-in before Run(): keep each (source, flipped) input triangle in its own simplification group so vertices
        /// are never removed across input-triangle seams and every output triangle retains its exact source triangle.
        /// </summary>
        internal void EnablePreserveSources()
        {
            preserveSources = true;
            triGroupKeys = null;
            groupSource = new List<int>();
            groupFlipped = new List<bool>();
        }

        /// <summary>
        /// Opt-in before Run(): partition coplanar regions by (orientedPlane, keys[source]) so group/material seams are
        /// never merged across. Ignored if EnablePreserveSources() is also called.
        /// </summary>
        internal void SetGroupKeys(int[] keys)
        {
            if (preserveSources || keys == null)
                return;
            triGroupKeys = keys;
            groupKey = new List<int>();
            keyedGroups = new Dictionary<(long, int), int>();
        }

        struct NormalizedPlane
        {
            public BigInteger A, B, C, E;
            public int Sign;
        }

        // normalized: divided by the gcd, first non-zero normal component positive (unoriented plane)
        // (one component after the other: the gcd of the first two is mostly small, then the others are cheap)
        [MethodImpl(JitHints.Optimize)]
        static NormalizedPlane normalize_plane(ExactMeshArrangement.Plane P)
        {
            BigInteger d = BigInteger.GreatestCommonDivisor(BigInteger.GreatestCommonDivisor(BigInteger.GreatestCommonDivisor(P.A, P.B), P.C), P.D);
            BigInteger a = P.A, b = P.B, c = P.C, e = P.D;
            if (d.IsOne == false) {
                a /= d; b /= d; c /= d; e /= d;
            }
            int s = (a.Sign != 0) ? a.Sign : (b.Sign != 0) ? b.Sign : c.Sign;
            if (s < 0) { a = -a; b = -b; c = -c; e = -e; }
            return new NormalizedPlane { A = a, B = b, C = c, E = e, Sign = s };
        }

        [MethodImpl(JitHints.Optimize)]
        int register_source_group(int srcIdx, bool flp, ExactMeshArrangement.InputTriangle t, ref NormalizedPlane np)
        {
            int key = 2 * srcIdx + (flp ? 1 : 0);
            int g;
            if (srcGroup.TryGetValue(key, out g))
                return g;
            var plane = (np.A, np.B, np.C, np.E);
            int pid;
            if (planes.TryGetValue(plane, out pid) == false) {
                pid = planes.Count;
                planes[plane] = pid;
            }
            if (preserveSources) {
                g = groupPlane.Count;
                groupPlane.Add(pid);
                groupTri.Add(t);
                groupSign.Add(flp ? -1 : 1);
                groupSource.Add(srcIdx);
                groupFlipped.Add(flp);
            } else if (triGroupKeys != null) {
                int orient = np.Sign * (flp ? -1 : 1);
                long orientedPlane = ((long)pid << 1) | (orient > 0 ? 1L : 0L);
                int gk = triGroupKeys[srcIdx];
                var k = (orientedPlane, gk);
                if (keyedGroups.TryGetValue(k, out g) == false) {
                    g = groupPlane.Count;
                    keyedGroups[k] = g;
                    groupPlane.Add(pid);
                    groupTri.Add(t);
                    groupSign.Add(flp ? -1 : 1);
                    groupKey.Add(gk);
                }
            } else {
                int orient = np.Sign * (flp ? -1 : 1);
                var oriented = orient > 0 ? plane : (-np.A, -np.B, -np.C, -np.E);
                if (groups.TryGetValue(oriented, out g) == false) {
                    g = groupPlane.Count;
                    groups[oriented] = g;
                    groupPlane.Add(pid);
                    groupTri.Add(t);
                    groupSign.Add(flp ? -1 : 1);
                }
            }
            srcGroup[key] = g;
            return g;
        }

        // the group of triangle i (computed when first needed: most triangles are far from removable points)
        [MethodImpl(JitHints.Optimize)]
        internal int group_of(int i)
        {
            int g = group[i];
            if (g >= 0)
                return g;
            int srcIdx = source[i];
            bool flp = flipped[i];
            int key = 2 * srcIdx + (flp ? 1 : 0);
            if (srcGroup.TryGetValue(key, out g) == false) {
                var t = arr.Triangles[srcIdx];
                NormalizedPlane np = normalize_plane(t.P);
                g = register_source_group(srcIdx, flp, t, ref np);
            }
            group[i] = g;
            return g;
        }

        // pre-normalize the distinct source triangles touched by closed-fan candidate discovery in parallel
        [MethodImpl(JitHints.Optimize)]
        void pre_normalize_sources(List<int> uniqueSources, List<int> uniqueKeys)
        {
            var norm = new NormalizedPlane[uniqueSources.Count];
            gParallel.ForRange(uniqueSources.Count, (k) => {
                norm[k] = normalize_plane(arr.Triangles[uniqueSources[k]].P);
            });
            var srcToPos = new Dictionary<int, int>(uniqueSources.Count);
            for (int k = 0; k < uniqueSources.Count; ++k)
                srcToPos[uniqueSources[k]] = k;
            for (int k = 0; k < uniqueKeys.Count; ++k) {
                int key = uniqueKeys[k];
                int srcIdx = key >> 1;
                bool flp = (key & 1) != 0;
                int pos = srcToPos[srcIdx];
                register_source_group(srcIdx, flp, arr.Triangles[srcIdx], ref norm[pos]);
            }
        }

        // the triangles at p, as a list that can be changed
        [MethodImpl(JitHints.Optimize)]
        List<int> incident(int p)
        {
            List<int> l = vtList[p];
            if (l == null) {
                l = new List<int>(Math.Max(6, vtStart[p + 1] - vtStart[p]));
                if (vtRemoved[p])
                    vtRemoved[p] = false;       // (a removed point gets triangles again: none of the old ones)
                else
                    for (int k = vtStart[p]; k < vtStart[p + 1]; ++k)
                        l.Add(vtTris[k]);
                vtList[p] = l;
            }
            return l;
        }

        // p has triangles, or had some (a list, also when it became empty), and is not removed
        bool has_incidence(int p)
        {
            return vtRemoved[p] == false && (vtList[p] != null || vtStart[p + 1] > vtStart[p]);
        }

        // +1 if p, q, r are counter-clockwise in the oriented plane of group g
        internal int orient(int g, int p, int q, int r)
        {
            return groupSign[g] * arr.Orient(groupTri[g], p, q, r);
        }

        // check whether v's initial triangles in vtTris form one closed manifold cycle of length n >= 3 (no vtList
        // allocation and no ComparePoints: the cyclic order alone decides removability)
        [MethodImpl(JitHints.Optimize)]
        bool try_initial_closed_fan(int v, List<int> cycleTris, int[] sb, int[] sc, int[] st)
        {
            int s = vtStart[v], e = vtStart[v + 1];
            int n = e - s;
            if (n < 3)
                return false;
            cycleTris.Clear();
            if (n <= sb.Length) {
                for (int i = 0; i < n; ++i) {
                    int t = vtTris[s + i];
                    Index3i f = at(t, v);
                    for (int j = 0; j < i; ++j)
                        if (sb[j] == f.b || sc[j] == f.c)
                            return false;
                    sb[i] = f.b;
                    sc[i] = f.c;
                    st[i] = t;
                }
                int startB = sb[0];
                int cur = startB;
                for (int step = 0; step < n; ++step) {
                    int found = -1;
                    for (int j = 0; j < n; ++j)
                        if (sb[j] == cur) { found = j; break; }
                    if (found < 0)
                        return false;
                    cycleTris.Add(st[found]);
                    cur = sc[found];
                    if (cur == startB)
                        return step + 1 == n;
                }
                return false;
            }
            var next = new Dictionary<int, int>(n);
            var ends = new HashSet<int>();
            for (int k = s; k < e; ++k) {
                int t = vtTris[k];
                Index3i f = at(t, v);
                if (next.ContainsKey(f.b) || ends.Add(f.c) == false)
                    return false;
                next[f.b] = t;
            }
            int x0 = at(vtTris[s], v).b;
            int x = x0;
            for (int step = 0; step < n; ++step) {
                int t;
                if (next.TryGetValue(x, out t) == false)
                    return false;
                cycleTris.Add(t);
                x = at(t, v).c;
                if (x == x0)
                    return step + 1 == n;
            }
            return false;
        }

        // true if triangle t2 has the same oriented group g as triangle u (assigning group[t2] if needed, avoiding
        // BigInteger plane normalization on obvious same-source / preserveSources / mismatched-groupKey fast paths)
        [MethodImpl(JitHints.Optimize)]
        bool same_group_as(int u, int g, int t2)
        {
            int g2 = group[t2];
            if (g2 >= 0)
                return g2 == g;
            if (source[t2] == source[u] && flipped[t2] == flipped[u]) {
                group[t2] = g;
                return true;
            }
            if (preserveSources)
                return false;
            if (triGroupKeys != null && triGroupKeys[source[t2]] != groupKey[g])
                return false;
            return group_of(t2) == g;
        }

        static int uf_find(int[] parent, int x)
        {
            while (parent[x] != x) {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        static void uf_union(int[] parent, int a, int b)
        {
            a = uf_find(parent, a);
            b = uf_find(parent, b);
            if (a != b) {
                if (a < b) parent[b] = a;
                else parent[a] = b;
            }
        }

        /// <summary> removes the points that are not input vertices where possible; the triangles are in Result() </summary>
        [MethodImpl(JitHints.Optimize)]
        public void Run(bool[] keep)
        {
            ParallelComponents = 0;
            ParallelConflictFallback = false;
            bool any = false;
            for (int i = 0; i < Tris.Count; ++i) {
                Index3i f = Tris[i];
                if (keep[f.a] == false || keep[f.b] == false || keep[f.c] == false) {
                    any = true;
                    break;
                }
            }
            if (any == false)
                return;
            // (the triangles of each point in increasing order, as lists filled in the order of the triangles)
            int np = keep.Length;
            vtStart = new int[np + 1];
            for (int i = 0; i < Tris.Count; ++i) {
                Index3i f = Tris[i];
                vtStart[f.a + 1]++; vtStart[f.b + 1]++; vtStart[f.c + 1]++;
            }
            for (int p = 0; p < np; ++p)
                vtStart[p + 1] += vtStart[p];
            vtTris = new int[vtStart[np]];
            var fill = (int[])vtStart.Clone();
            for (int i = 0; i < Tris.Count; ++i) {
                Index3i f = Tris[i];
                vtTris[fill[f.a]++] = i;
                vtTris[fill[f.b]++] = i;
                vtTris[fill[f.c]++] = i;
            }
            // collect non-input points with valence >= 3 in the order of their first triangle (independent of point ids)
            var nonInput = new List<int>();
            var seen = new bool[np];
            for (int i = 0; i < Tris.Count; ++i) {
                Index3i f = Tris[i];
                int p = f.a;
                if (seen[p] == false) { seen[p] = true; if (keep[p] == false && vtStart[p + 1] - vtStart[p] >= 3) nonInput.Add(p); }
                p = f.b;
                if (seen[p] == false) { seen[p] = true; if (keep[p] == false && vtStart[p + 1] - vtStart[p] >= 3) nonInput.Add(p); }
                p = f.c;
                if (seen[p] == false) { seen[p] = true; if (keep[p] == false && vtStart[p + 1] - vtStart[p] >= 3) nonInput.Add(p); }
            }
            if (nonInput.Count == 0)
                return;

            // filter to closed manifold fans (read-only over vtTris) and optionally pre-normalize their planes in parallel
            var closedVerts = new List<int>(nonInput.Count);
            var closedFanStart = new List<int>(nonInput.Count + 1);
            var closedFanTris = new List<int>();
            var cycleTmp = new List<int>(16);
            var sb = new int[16];
            var sc = new int[16];
            var st = new int[16];
            var uniqueSources = new List<int>();
            var uniqueKeys = new List<int>();
            HashSet<int> seenSrc = null;
            HashSet<int> seenKey = null;
            bool preNorm = Parallel && nonInput.Count >= ParallelPlanesFrom;
            if (preNorm) {
                seenSrc = new HashSet<int>();
                seenKey = new HashSet<int>();
            }
            for (int i = 0; i < nonInput.Count; ++i) {
                int p = nonInput[i];
                if (try_initial_closed_fan(p, cycleTmp, sb, sc, st) == false)
                    continue;
                closedVerts.Add(p);
                closedFanStart.Add(closedFanTris.Count);
                for (int j = 0; j < cycleTmp.Count; ++j) {
                    int t = cycleTmp[j];
                    closedFanTris.Add(t);
                    if (preNorm && group[t] < 0) {
                        int srcIdx = source[t];
                        int key = 2 * srcIdx + (flipped[t] ? 1 : 0);
                        if (srcGroup.ContainsKey(key) == false && seenKey.Add(key)) {
                            uniqueKeys.Add(key);
                            if (seenSrc.Add(srcIdx))
                                uniqueSources.Add(srcIdx);
                        }
                    }
                }
            }
            closedFanStart.Add(closedFanTris.Count);
            if (closedVerts.Count == 0)
                return;
            if (preNorm && uniqueSources.Count >= ParallelPlanesFrom)
                pre_normalize_sources(uniqueSources, uniqueKeys);

            var candidates = new List<int>(closedVerts.Count);
            for (int ci = 0; ci < closedVerts.Count; ++ci) {
                int fs = closedFanStart[ci], fe = closedFanStart[ci + 1];
                int n = fe - fs;
                int f0 = -1, f1 = -1, fCount = 0;
                int prevG = group_of(closedFanTris[fe - 1]);
                for (int j = 0; j < n; ++j) {
                    int curG = group_of(closedFanTris[fs + j]);
                    if (curG != prevG) {
                        if (fCount == 0) f0 = j;
                        else if (fCount == 1) f1 = j;
                        fCount++;
                        if (fCount > 2)
                            break;
                    }
                    prevG = curG;
                }
                if (fCount == 0) {
                    candidates.Add(closedVerts[ci]);
                } else if (fCount == 2) {
                    int g0 = group_of(closedFanTris[fs + f0]);
                    int g1 = group_of(closedFanTris[fs + f1]);
                    if (groupPlane[g0] != groupPlane[g1])
                        candidates.Add(closedVerts[ci]);
                }
            }
            if (candidates.Count == 0)
                return;
            candidates.Sort(arr.ComparePoints);

            if (Parallel && candidates.Count >= ParallelFrom && try_run_parallel(candidates))
                return;
            run_serial(np, candidates);
        }

        [MethodImpl(JitHints.Optimize)]
        void run_serial(int np, List<int> candidates)
        {
            vtList = new List<int>[np];
            vtRemoved = new bool[np];
            int first = Tris.Count;
            foreach (int v in candidates)
                remove(v);
            // the edges of the new triangles that remain (directed as in their first triangle: an EdgeKey puts the
            // smaller point id first, and point ids depend on the thread schedule)
            var flipQueue = new List<long>();
            var queued = new HashSet<long>(EdgeKeyComparer.Instance);
            for (int i = first; i < Tris.Count; ++i)
                if (alive[i])
                    for (int k = 0; k < 3; ++k) {
                        int a = Tris[i][k], b = Tris[i][(k + 1) % 3];
                        if (queued.Add(ExactMeshArrangement.EdgeKey(a, b)))
                            flipQueue.Add(directed(a, b));
                    }
            delaunay(flipQueue);
        }

        // Partition active planar regions into edge-connected same-group patches, union patches coupled by any crease
        // candidate, and run independent components in parallel (each executing removals in exact ComparePoints order
        // followed by its own Lawson flips). Every cross-component border-edge query/write is tracked; if any pair of
        // components touches the same border edge (e.g., overlapping double-sided sheets), returns false so Run()
        // falls back to the untouched serial path. Otherwise merges in exact original and (candIdx, localAddIdx) order,
        // producing output bit-identical to run_serial.
        [MethodImpl(JitHints.Optimize)]
        bool try_run_parallel(List<int> candidates)
        {
            int first = Tris.Count;
            int candCount = candidates.Count;
            var triPatch = new int[first];
            for (int i = 0; i < first; ++i)
                triPatch[i] = -1;
            var patchTris = new List<List<int>>();
            var bfs = new Queue<int>();

            // flood-fill same-group edge-connected patches starting from all candidate fans
            for (int ci = 0; ci < candCount; ++ci) {
                int v = candidates[ci];
                int vs = vtStart[v], ve = vtStart[v + 1];
                for (int k = vs; k < ve; ++k) {
                    int seed = vtTris[k];
                    if (triPatch[seed] >= 0)
                        continue;
                    int pid = patchTris.Count;
                    var pList = new List<int>();
                    patchTris.Add(pList);
                    int g = group_of(seed);
                    triPatch[seed] = pid;
                    bfs.Enqueue(seed);
                    while (bfs.Count > 0) {
                        int u = bfs.Dequeue();
                        pList.Add(u);
                        Index3i f = Tris[u];
                        for (int ek = 0; ek < 3; ++ek) {
                            int a = f[ek], b = f[(ek + 1) % 3];
                            int da = vtStart[a + 1] - vtStart[a];
                            int db = vtStart[b + 1] - vtStart[b];
                            int scan = (da <= db) ? a : b;
                            int other = (da <= db) ? b : a;
                            int ss = vtStart[scan], se = vtStart[scan + 1];
                            for (int j = ss; j < se; ++j) {
                                int t2 = vtTris[j];
                                if (triPatch[t2] >= 0)
                                    continue;
                                Index3i f2 = Tris[t2];
                                if (f2.a != other && f2.b != other && f2.c != other)
                                    continue;
                                if (same_group_as(u, g, t2)) {
                                    triPatch[t2] = pid;
                                    bfs.Enqueue(t2);
                                }
                            }
                        }
                    }
                }
            }

            int numPatches = patchTris.Count;
            if (numPatches < 2)
                return false;

            // union patches that share a crease candidate
            var parent = new int[numPatches];
            for (int p = 0; p < numPatches; ++p)
                parent[p] = p;
            for (int ci = 0; ci < candCount; ++ci) {
                int v = candidates[ci];
                int vs = vtStart[v], ve = vtStart[v + 1];
                int p0 = triPatch[vtTris[vs]];
                for (int k = vs + 1; k < ve; ++k) {
                    int pk = triPatch[vtTris[k]];
                    if (pk != p0)
                        uf_union(parent, p0, pk);
                }
            }

            // number connected components 0 .. numComps - 1
            var rootToComp = new int[numPatches];
            for (int p = 0; p < numPatches; ++p)
                rootToComp[p] = -1;
            int numComps = 0;
            for (int p = 0; p < numPatches; ++p) {
                int r = uf_find(parent, p);
                if (rootToComp[r] < 0)
                    rootToComp[r] = numComps++;
            }
            if (numComps < 2)
                return false;

            var compOrigTris = new List<int>[numComps];
            var compCands = new List<int>[numComps];
            for (int m = 0; m < numComps; ++m) {
                compOrigTris[m] = new List<int>();
                compCands[m] = new List<int>();
            }

            // reuse triPatch as triComp[t] in place and precompute read-only triLocalIdx[t]
            int[] triComp = triPatch;
            var triLocalIdx = new int[first];
            for (int p = 0; p < numPatches; ++p) {
                int m = rootToComp[uf_find(parent, p)];
                List<int> src = patchTris[p];
                List<int> dst = compOrigTris[m];
                for (int i = 0; i < src.Count; ++i) {
                    int t = src[i];
                    triComp[t] = m;
                    triLocalIdx[t] = dst.Count;
                    dst.Add(t);
                }
            }

            var candComp = new int[candCount];
            var candLocalPos = new int[candCount];
            for (int ci = 0; ci < candCount; ++ci) {
                int v = candidates[ci];
                int m = triComp[vtTris[vtStart[v]]];
                candComp[ci] = m;
                candLocalPos[ci] = compCands[m].Count;
                compCands[m].Add(v);
            }

            ParallelComponents = numComps;
            var results = new ComponentResult[numComps];
            gParallel.ForRange(numComps, (m) => {
                var worker = new ComponentWorker(this, m, compOrigTris[m], compCands[m], triComp, triLocalIdx);
                results[m] = worker.Run();
            });

            // check for any cross-component border-edge conflict (W_{m1} intersects W_{m2} U Q_{m2} for m1 != m2)
            bool conflict = false;
            var writerComp = new Dictionary<long, int>(EdgeKeyComparer.Instance);
            for (int m = 0; m < numComps && conflict == false; ++m) {
                List<long> written = results[m].ChangedBorder;
                for (int i = 0; i < written.Count; ++i) {
                    long k = written[i];
                    int prev;
                    if (writerComp.TryGetValue(k, out prev)) {
                        if (prev != m) {
                            conflict = true;
                            break;
                        }
                    } else {
                        writerComp[k] = m;
                    }
                }
            }
            if (conflict == false && writerComp.Count > 0) {
                for (int m = 0; m < numComps && conflict == false; ++m) {
                    List<long> queried = results[m].QueriedBorder;
                    for (int i = 0; i < queried.Count; ++i) {
                        int w;
                        if (writerComp.TryGetValue(queried[i], out w) && w != m) {
                            conflict = true;
                            break;
                        }
                    }
                }
            }
            if (conflict) {
                ParallelComponents = 0;
                ParallelConflictFallback = true;
                return false;
            }

            // merge original triangle slots back (disjoint across components)
            for (int m = 0; m < numComps; ++m) {
                ComponentResult res = results[m];
                List<int> orig = compOrigTris[m];
                for (int lt = 0; lt < orig.Count; ++lt) {
                    int t = orig[lt];
                    Tris[t] = res.Tris[lt];
                    alive[t] = res.Alive[lt];
                }
                Removed += res.Removed;
                Flips += res.Flips;
                EarTests += res.EarTests;
                EarExactOrients += res.EarExactOrients;
            }
            // append new triangles in exact global candidate order (candIdx, localAddIdx)
            for (int ci = 0; ci < candCount; ++ci) {
                int m = candComp[ci];
                int lp = candLocalPos[ci];
                ComponentResult res = results[m];
                int ns = res.CandNewStart[lp];
                int nc = res.CandNewCount[lp];
                for (int i = 0; i < nc; ++i) {
                    int lt = ns + i;
                    Tris.Add(res.Tris[lt]);
                    group.Add(res.Grp[lt]);
                    alive.Add(res.Alive[lt]);
                }
            }
            return true;
        }

        sealed class ComponentResult
        {
            public List<Index3i> Tris;
            public List<int> Grp;
            public List<bool> Alive;
            public int[] CandNewStart;
            public int[] CandNewCount;
            public List<long> QueriedBorder;
            public List<long> ChangedBorder;
            public int Removed;
            public int Flips;
            public long EarTests;
            public long EarExactOrients;
        }

        sealed class ComponentWorker
        {
            readonly ExactPlanarSimplify owner;
            readonly int compId;
            readonly int nOrig;
            readonly List<int> candVerts;
            readonly int[] triComp;
            readonly int[] triLocalIdx;

            readonly List<Index3i> tris;
            readonly List<int> grp;
            readonly List<bool> alive;

            readonly Dictionary<int, int> ptMap = new Dictionary<int, int>();
            readonly List<List<int>> lvTris = new List<List<int>>();
            readonly List<bool> lvBorder = new List<bool>();
            readonly List<bool> lvRemoved = new List<bool>();

            readonly HashSet<long> queriedSet = new HashSet<long>(EdgeKeyComparer.Instance);
            readonly List<long> queriedList = new List<long>();
            readonly HashSet<long> changedSet = new HashSet<long>(EdgeKeyComparer.Instance);
            readonly List<long> changedList = new List<long>();

            int removed;
            int flips;
            long earTests;
            long earExactOrients;

            public ComponentWorker(ExactPlanarSimplify owner, int compId, List<int> origTris, List<int> candVerts, int[] triComp, int[] triLocalIdx)
            {
                this.owner = owner;
                this.compId = compId;
                this.nOrig = origTris.Count;
                this.candVerts = candVerts;
                this.triComp = triComp;
                this.triLocalIdx = triLocalIdx;
                tris = new List<Index3i>(nOrig + candVerts.Count * 4);
                grp = new List<int>(nOrig + candVerts.Count * 4);
                alive = new List<bool>(nOrig + candVerts.Count * 4);
                for (int i = 0; i < nOrig; ++i) {
                    int t = origTris[i];
                    tris.Add(owner.Tris[t]);
                    grp.Add(owner.group[t]);
                    alive.Add(true);
                }
            }

            [MethodImpl(JitHints.Optimize)]
            int local_vert(int p)
            {
                int lv;
                if (ptMap.TryGetValue(p, out lv))
                    return lv;
                lv = lvTris.Count;
                ptMap[p] = lv;
                int s = owner.vtStart[p], e = owner.vtStart[p + 1];
                var list = new List<int>(Math.Max(6, e - s));
                bool border = false;
                for (int k = s; k < e; ++k) {
                    int t = owner.vtTris[k];
                    if (triComp[t] == compId)
                        list.Add(triLocalIdx[t]);
                    else
                        border = true;
                }
                lvTris.Add(list);
                lvBorder.Add(border);
                lvRemoved.Add(false);
                return lv;
            }

            [MethodImpl(JitHints.Optimize)]
            List<int> local_incident(int p)
            {
                int lv = local_vert(p);
                List<int> l = lvTris[lv];
                if (l == null) {
                    l = new List<int>(6);
                    lvRemoved[lv] = false;
                    lvTris[lv] = l;
                }
                return l;
            }

            [MethodImpl(JitHints.Optimize)]
            bool is_border(int p)
            {
                return lvBorder[local_vert(p)];
            }

            [MethodImpl(JitHints.Optimize)]
            void record_queried_border(long edgeKey)
            {
                if (queriedSet.Add(edgeKey))
                    queriedList.Add(edgeKey);
            }

            [MethodImpl(JitHints.Optimize)]
            void record_changed_border(long edgeKey)
            {
                if (changedSet.Add(edgeKey))
                    changedList.Add(edgeKey);
            }

            [MethodImpl(JitHints.Optimize)]
            Index3i local_at(int lt, int v)
            {
                Index3i f = tris[lt];
                return (f.a == v) ? f : (f.b == v) ? new Index3i(f.b, f.c, f.a) : new Index3i(f.c, f.a, f.b);
            }

            [MethodImpl(JitHints.Optimize)]
            bool has_external_edge(int a, int b)
            {
                int sa = owner.vtStart[a], ea = owner.vtStart[a + 1];
                for (int k = sa; k < ea; ++k) {
                    int t = owner.vtTris[k];
                    if (triComp[t] == compId)
                        continue;
                    Index3i f = owner.Tris[t];
                    if (f.a == b || f.b == b || f.c == b)
                        return true;
                }
                return false;
            }

            [MethodImpl(JitHints.Optimize)]
            bool local_has_edge(int a, int b)
            {
                int lva = local_vert(a);
                if (lvRemoved[lva])
                    return false;
                List<int> la = lvTris[lva];
                if (la != null) {
                    for (int i = 0; i < la.Count; ++i) {
                        Index3i f = tris[la[i]];
                        if (f.a == b || f.b == b || f.c == b)
                            return true;
                    }
                }
                if (lvBorder[lva] == false)
                    return false;
                int lvb = local_vert(b);
                if (lvBorder[lvb] == false)
                    return false;
                // Defensive read-set record: on a valid arrangement, an absent border chord (a, b) cannot be created
                // by another component unless the open segment lies inside both components' regions (in which case the
                // arrangement already contains edges along it), and concurrent creation by two components already collides
                // in changed-border sets.
                // Stryker disable once Statement: defensive read-set guard (equivalent on arrangement inputs)
                record_queried_border(ExactMeshArrangement.EdgeKey(a, b));
                return has_external_edge(a, b);
            }

            [MethodImpl(JitHints.Optimize)]
            bool local_is_link_edge(int v, int a, int b)
            {
                List<int> lv = local_incident(v);
                for (int i = 0; i < lv.Count; ++i) {
                    Index3i f = local_at(lv[i], v);
                    if ((f.b == a && f.c == b) || (f.b == b && f.c == a))
                        return true;
                }
                return false;
            }

            [MethodImpl(JitHints.Optimize)]
            List<List<int>> local_fan(int v)
            {
                List<int> list = local_incident(v);
                int n = list.Count;
                if (n < 3)
                    return null;
                var next = new Dictionary<int, int>(n);
                var ends = new HashSet<int>();
                for (int i = 0; i < n; ++i) {
                    int lt = list[i];
                    Index3i f = local_at(lt, v);
                    if (next.ContainsKey(f.b) || ends.Add(f.c) == false)
                        return null;
                    next[f.b] = lt;
                }
                int start = local_at(list[0], v).b;
                for (int i = 1; i < n; ++i) {
                    int b = local_at(list[i], v).b;
                    if (owner.arr.ComparePoints(b, start) < 0)
                        start = b;
                }
                var cycle = new List<int>(n);
                var tri = new List<int>(n);
                int x = start;
                for (int step = 0; step < n; ++step) {
                    int lt;
                    if (next.TryGetValue(x, out lt) == false)
                        return null;
                    cycle.Add(x);
                    tri.Add(lt);
                    x = local_at(lt, v).c;
                    if (x == start) {
                        if (step + 1 != n)
                            return null;
                        break;
                    }
                }
                if (cycle.Count != n || x != start)
                    return null;
                var features = new List<int>(2);
                for (int i = 0; i < n; ++i)
                    if (grp[tri[i]] != grp[tri[(i + n - 1) % n]]) {
                        if (features.Count == 2)
                            return null;
                        features.Add(i);
                    }
                var polys = new List<List<int>>();
                if (features.Count == 0) {
                    cycle.Add(grp[tri[0]]);
                    polys.Add(cycle);
                    return polys;
                }
                if (features.Count != 2)
                    return null;
                int i0 = features[0], i1 = features[1];
                int g0 = grp[tri[i0]], g1 = grp[tri[i1]];
                if (owner.groupPlane[g0] == owner.groupPlane[g1])
                    return null;
                var p0 = new List<int>();
                for (int i = i0; ; i = (i + 1) % n) {
                    p0.Add(cycle[i]);
                    if (i == i1) break;
                }
                var p1 = new List<int>();
                for (int i = i1; ; i = (i + 1) % n) {
                    p1.Add(cycle[i]);
                    if (i == i0) break;
                }
                p0.Add(g0);
                p1.Add(g1);
                polys.Add(p0);
                polys.Add(p1);
                return polys;
            }

            [MethodImpl(JitHints.Optimize)]
            int local_remove(int v)
            {
                List<List<int>> polys = local_fan(v);
                if (polys == null)
                    return 0;
                var add = new List<Index3i>();
                var addGroup = new List<int>();
                for (int pi = 0; pi < polys.Count; ++pi) {
                    List<int> poly = polys[pi];
                    int g = poly[poly.Count - 1];
                    poly.RemoveAt(poly.Count - 1);
                    if (owner.ear_clip(g, poly, add, ref earTests, ref earExactOrients) == false)
                        return 0;
                    while (addGroup.Count < add.Count)
                        addGroup.Add(g);
                }
                for (int i = 0; i < add.Count; ++i) {
                    Index3i f = add[i];
                    for (int k = 0; k < 3; ++k) {
                        int a = f[k], b = f[(k + 1) % 3];
                        if (local_has_edge(a, b) && local_is_link_edge(v, a, b) == false)
                            return 0;
                    }
                }
                for (int i = 0; i < add.Count; ++i) {
                    Index3i f = add[i];
                    for (int k = 0; k < 3; ++k) {
                        int a = f[k], b = f[(k + 1) % 3];
                        if (is_border(a) && is_border(b) && local_is_link_edge(v, a, b) == false)
                            record_changed_border(ExactMeshArrangement.EdgeKey(a, b));
                    }
                }
                int lvv = local_vert(v);
                int[] oldFan = local_incident(v).ToArray();
                for (int i = 0; i < oldFan.Length; ++i) {
                    int lt = oldFan[i];
                    alive[lt] = false;
                    Index3i f = tris[lt];
                    for (int k = 0; k < 3; ++k)
                        if (f[k] != v)
                            local_incident(f[k]).Remove(lt);
                }
                lvTris[lvv] = null;
                lvRemoved[lvv] = true;
                for (int i = 0; i < add.Count; ++i) {
                    int lt = tris.Count;
                    tris.Add(add[i]);
                    grp.Add(addGroup[i]);
                    alive.Add(true);
                    Index3i f = add[i];
                    for (int k = 0; k < 3; ++k)
                        local_incident(f[k]).Add(lt);
                }
                removed++;
                return add.Count;
            }

            [MethodImpl(JitHints.Optimize)]
            void local_delaunay()
            {
                var flipQueue = new List<long>();
                var queued = new HashSet<long>(EdgeKeyComparer.Instance);
                for (int lt = nOrig; lt < tris.Count; ++lt)
                    if (alive[lt])
                        for (int k = 0; k < 3; ++k) {
                            int a = tris[lt][k], b = tris[lt][(k + 1) % 3];
                            if (queued.Add(ExactMeshArrangement.EdgeKey(a, b)))
                                flipQueue.Add(directed(a, b));
                        }
                var pending = new HashSet<long>(EdgeKeyComparer.Instance);
                for (int i = 0; i < flipQueue.Count; ++i) {
                    long d = flipQueue[i];
                    pending.Add(ExactMeshArrangement.EdgeKey((int)(d >> 32), (int)(d & 0xFFFFFFFF)));
                }
                var work = new Queue<long>(flipQueue);
                var two = new List<int>(2);
                while (work.Count > 0) {
                    long e = work.Dequeue();
                    int x = (int)(e >> 32), y = (int)(e & 0xFFFFFFFF);
                    pending.Remove(ExactMeshArrangement.EdgeKey(x, y));
                    int lvx = local_vert(x);
                    if (lvRemoved[lvx])
                        continue;
                    List<int> lx = local_incident(x);
                    two.Clear();
                    for (int i = 0; i < lx.Count; ++i) {
                        int lt = lx[i];
                        Index3i f = tris[lt];
                        if (f.a == y || f.b == y || f.c == y)
                            two.Add(lt);
                    }
                    if (two.Count != 2 || grp[two[0]] != grp[two[1]])
                        continue;
                    bool xyBorder = lvBorder[lvx] && is_border(y);
                    if (xyBorder) {
                        // Defensive read-set record: if has_external_edge(x, y) is true, another component also holds
                        // border edge (x, y) and cannot remove it (neither border endpoint can be removed, and
                        // local_delaunay skips any edge with an external copy). If it is false and this component
                        // flips (x, y), record_changed_border below already records the write.
                        // Stryker disable once Statement: defensive read-set guard (equivalent on arrangement inputs)
                        record_queried_border(ExactMeshArrangement.EdgeKey(x, y));
                        if (has_external_edge(x, y))
                            continue;
                    }
                    int g = grp[two[0]];
                    Index3i t1 = local_at(two[0], x), t2 = local_at(two[1], x);
                    if (t1.b != y) { Index3i tmp = t1; t1 = t2; t2 = tmp; }
                    if (t1.b != y || t2.c != y)
                        continue;
                    int p = t1.c, q = t2.b;
                    if (p == q || owner.groupSign[g] * owner.arr.InCircle(owner.groupTri[g], x, y, p, q) <= 0)
                        continue;
                    if (owner.orient(g, p, x, q) <= 0 || owner.orient(g, q, y, p) <= 0 || local_has_edge(p, q))
                        continue;
                    if (xyBorder)
                        record_changed_border(ExactMeshArrangement.EdgeKey(x, y));
                    if (is_border(p) && is_border(q))
                        record_changed_border(ExactMeshArrangement.EdgeKey(p, q));
                    int ia = two[0], ib = two[1];
                    Index3i fa = tris[ia], fb = tris[ib];
                    for (int k = 0; k < 3; ++k) local_incident(fa[k]).Remove(ia);
                    for (int k = 0; k < 3; ++k) local_incident(fb[k]).Remove(ib);
                    tris[ia] = new Index3i(p, x, q);
                    tris[ib] = new Index3i(q, y, p);
                    fa = tris[ia]; fb = tris[ib];
                    for (int k = 0; k < 3; ++k) local_incident(fa[k]).Add(ia);
                    for (int k = 0; k < 3; ++k) local_incident(fb[k]).Add(ib);
                    flips++;
                    long e0 = directed(x, q), e1 = directed(q, y), e2 = directed(y, p), e3 = directed(p, x);
                    if (pending.Add(ExactMeshArrangement.EdgeKey(x, q))) work.Enqueue(e0);
                    if (pending.Add(ExactMeshArrangement.EdgeKey(q, y))) work.Enqueue(e1);
                    if (pending.Add(ExactMeshArrangement.EdgeKey(y, p))) work.Enqueue(e2);
                    if (pending.Add(ExactMeshArrangement.EdgeKey(p, x))) work.Enqueue(e3);
                }
            }

            [MethodImpl(JitHints.Optimize)]
            public ComponentResult Run()
            {
                var candNewStart = new int[candVerts.Count];
                var candNewCount = new int[candVerts.Count];
                for (int i = 0; i < candVerts.Count; ++i) {
                    candNewStart[i] = tris.Count;
                    candNewCount[i] = local_remove(candVerts[i]);
                }
                local_delaunay();
                return new ComponentResult {
                    Tris = tris,
                    Grp = grp,
                    Alive = alive,
                    CandNewStart = candNewStart,
                    CandNewCount = candNewCount,
                    QueriedBorder = queriedList,
                    ChangedBorder = changedList,
                    Removed = removed,
                    Flips = flips,
                    EarTests = earTests,
                    EarExactOrients = earExactOrients
                };
            }
        }

        /// <summary> the remaining triangles, in a deterministic order </summary>
        [MethodImpl(JitHints.Optimize)]
        public List<Index3i> Result()
        {
            var r = new List<Index3i>();
            for (int i = 0; i < Tris.Count; ++i)
                if (alive[i])
                    r.Add(Tris[i]);
            return r;
        }

        /// <summary>
        /// The remaining triangles together with their exact (source, flipped) provenance (only when constructed with
        /// preserveSources = true, where every group corresponds to one input triangle and orientation).
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal List<Index3i> Result(out List<int> outSource, out List<bool> outFlipped)
        {
            if (preserveSources == false)
                throw new InvalidOperationException("ExactPlanarSimplify.Result(outSource, outFlipped) requires EnablePreserveSources() before Run().");
            var r = new List<Index3i>();
            outSource = new List<int>();
            outFlipped = new List<bool>();
            for (int i = 0; i < Tris.Count; ++i) {
                if (alive[i] == false)
                    continue;
                r.Add(Tris[i]);
                int g = group[i];
                if (g >= 0) {
                    outSource.Add(groupSource[g]);
                    outFlipped.Add(groupFlipped[g]);
                } else {
                    outSource.Add(source[i]);
                    outFlipped.Add(flipped[i]);
                }
            }
            return r;
        }

        /// <summary>
        /// The remaining triangles together with their preserved group key (only when constructed with non-null
        /// triGroupKeys and preserveSources = false).
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        internal List<Index3i> Result(out List<int> outGroups)
        {
            if (triGroupKeys == null)
                throw new InvalidOperationException("ExactPlanarSimplify.Result(outGroups) requires SetGroupKeys() before Run().");
            var r = new List<Index3i>();
            outGroups = new List<int>();
            for (int i = 0; i < Tris.Count; ++i) {
                if (alive[i] == false)
                    continue;
                r.Add(Tris[i]);
                int g = group[i];
                outGroups.Add(g >= 0 ? groupKey[g] : triGroupKeys[source[i]]);
            }
            return r;
        }

        // the triangle rotated to start at v: (v, p, q)
        [MethodImpl(JitHints.Optimize)]
        Index3i at(int t, int v)
        {
            Index3i f = Tris[t];
            return (f.a == v) ? f : (f.b == v) ? new Index3i(f.b, f.c, f.a) : new Index3i(f.c, f.a, f.b);
        }

        /// <summary>
        /// The polygons around v to retriangulate (each counter-clockwise in its group's plane, with the group as
        /// the last element), or null if v cannot be removed.
        /// </summary>
        [MethodImpl(JitHints.Optimize)]
        List<List<int>> fan(int v)
        {
            List<int> list = incident(v);
            int n = list.Count;
            if (n < 3)
                return null;
            // link edges p -> q of the triangles (v, p, q); every link vertex starts and ends one of them exactly
            // once (each edge v-x has two triangles, in opposite directions)
            var next = new Dictionary<int, int>(n);     // p -> triangle
            var ends = new HashSet<int>();
            foreach (int t in list) {
                Index3i f = at(t, v);
                if (next.ContainsKey(f.b) || ends.Add(f.c) == false)
                    return null;
                next[f.b] = t;
            }
            foreach (int q in ends)
                if (next.ContainsKey(q) == false)
                    return null;
            // one cycle; feature edges: where the group changes. It starts at the smallest link point (ComparePoints), not at
            // a corner of v's first triangle: the hole of a flat region is clipped from the start of its cycle, and the flips
            // towards Delaunay leave the choice where the filter does not decide (points on a circle), so a start that
            // follows the order of the triangles made the triangulation depend on the order of the input (#1464)
            int start = at(list[0], v).b;
            for (int i = 1; i < n; ++i) {
                int b = at(list[i], v).b;
                if (arr.ComparePoints(b, start) < 0)
                    start = b;
            }
            var cycle = new List<int>(n);       // link vertices in order
            var tri = new List<int>(n);         // triangle (v, cycle[i], cycle[i+1])
            int x = start;
            do {
                int t = next[x];
                cycle.Add(x);
                tri.Add(t);
                x = at(t, v).c;
            } while (x != start && cycle.Count <= n);
            if (cycle.Count != n)
                return null;
            var features = new List<int>(2);    // i: edge v-cycle[i] separates tri[i-1] and tri[i]
            for (int i = 0; i < n; ++i)
                if (group_of(tri[i]) != group_of(tri[(i + n - 1) % n])) {
                    if (features.Count == 2)
                        return null;
                    features.Add(i);
                }
            var polys = new List<List<int>>();
            if (features.Count == 0) {
                cycle.Add(group_of(tri[0]));
                polys.Add(cycle);
                return polys;
            }
            if (features.Count != 2)
                return null;
            int i0 = features[0], i1 = features[1];
            int g0 = group_of(tri[i0]), g1 = group_of(tri[i1]);
            if (groupPlane[g0] == groupPlane[g1])
                return null;
            // the two edges lie on the line where the planes meet, on opposite sides of v (they do not overlap):
            // each side is a polygon cycle[i0..i1] (resp. cycle[i1..i0]) closed by a straight edge through v
            var p0 = new List<int>();
            for (int i = i0; ; i = (i + 1) % n) {
                p0.Add(cycle[i]);
                if (i == i1) break;
            }
            var p1 = new List<int>();
            for (int i = i1; ; i = (i + 1) % n) {
                p1.Add(cycle[i]);
                if (i == i0) break;
            }
            p0.Add(g0);
            p1.Add(g1);
            polys.Add(p0);
            polys.Add(p1);
            return polys;
        }

        [MethodImpl(JitHints.Optimize)]
        bool has_edge(int a, int b)
        {
            if (has_incidence(a) == false)
                return false;
            List<int> l = vtList[a];
            if (l == null) {
                for (int k = vtStart[a]; k < vtStart[a + 1]; ++k) {
                    Index3i f = Tris[vtTris[k]];
                    if (f.a == b || f.b == b || f.c == b)
                        return true;
                }
                return false;
            }
            foreach (int t in l) {
                Index3i f = Tris[t];
                if (f.a == b || f.b == b || f.c == b)
                    return true;
            }
            return false;
        }

        [MethodImpl(JitHints.Optimize)]
        void remove(int v)
        {
            List<List<int>> polys = fan(v);
            if (polys == null)
                return;
            var add = new List<Index3i>();
            var addGroup = new List<int>();
            foreach (List<int> poly in polys) {
                int g = poly[poly.Count - 1];
                poly.RemoveAt(poly.Count - 1);
                if (ear_clip(g, poly, add) == false)
                    return;
                while (addGroup.Count < add.Count)
                    addGroup.Add(g);
            }
            // the new edges must not exist elsewhere (they cannot in a valid arrangement; checked for safety)
            foreach (Index3i f in add)
                for (int k = 0; k < 3; ++k) {
                    int a = f[k], b = f[(k + 1) % 3];
                    if (has_edge(a, b) && is_link_edge(v, a, b) == false)
                        return;
                }
            foreach (int t in incident(v).ToArray()) {
                alive[t] = false;
                Index3i f = Tris[t];
                for (int k = 0; k < 3; ++k)
                    if (f[k] != v)
                        incident(f[k]).Remove(t);
            }
            vtList[v] = null;
            vtRemoved[v] = true;
            for (int i = 0; i < add.Count; ++i) {
                int t = Tris.Count;
                Tris.Add(add[i]);
                group.Add(addGroup[i]);
                alive.Add(true);
                for (int k = 0; k < 3; ++k)
                    incident(add[i][k]).Add(t);
            }
            Removed++;
        }

        // a-b is an edge of a triangle around v that is not incident to v (it stays)
        [MethodImpl(JitHints.Optimize)]
        bool is_link_edge(int v, int a, int b)
        {
            foreach (int t in incident(v)) {
                Index3i f = at(t, v);
                if ((f.b == a && f.c == b) || (f.b == b && f.c == a))
                    return true;
            }
            return false;
        }

        /// <summary> orient() calls of ear_clip made because the floating-point filter left the sign open (for tests: the exact calls the filter saves) </summary>
        internal long EarExactOrients;
        /// <summary> points x that ear_clip tested against a triangle </summary>
        internal long EarTests;

        // x lies in the closed counter-clockwise triangle (a, b, c): orient(a, b, x), orient(b, c, x) and orient(c, a, x) are all
        // >= 0. Any one of them that the floating-point filter shows to be negative decides the answer false (the exact sign has the
        // sign of the filter's, see ExactMeshArrangement.EdgeSign), so the exact orient (which for x on a line of the triangle is 0 and always
        // runs the exact stage) is called only for the signs the filter left open, and only if none is negative. The value is the
        // AND of the same three exact signs as before.
        [MethodImpl(JitHints.Optimize)]
        internal bool in_closed_triangle(int g, int a, int b, int c, int x)
        {
            var f = arr.BeginTriangleFilter(groupTri[g], a, b, c);
            return in_closed_triangle(g, a, b, c, x, ref f, ref EarTests, ref EarExactOrients);
        }

        [MethodImpl(JitHints.Optimize)]
        bool in_closed_triangle(int g, int a, int b, int c, int x, ref ExactMeshArrangement.TriangleFilter f, ref long earTests, ref long earExactOrients)
        {
            earTests++;
            int sg = groupSign[g];
            int s1 = sg * arr.EdgeSign(ref f, 0, x);
            if (s1 < 0) return false;
            int s2 = sg * arr.EdgeSign(ref f, 1, x);
            if (s2 < 0) return false;
            int s3 = sg * arr.EdgeSign(ref f, 2, x);
            if (s3 < 0) return false;
            if (s1 == 0) { earExactOrients++; if (orient(g, a, b, x) < 0) return false; }
            if (s2 == 0) { earExactOrients++; if (orient(g, b, c, x) < 0) return false; }
            if (s3 == 0) { earExactOrients++; if (orient(g, c, a, x) < 0) return false; }
            return true;
        }

        // triangulates a simple counter-clockwise polygon (no repeated vertices) without new vertices
        [MethodImpl(JitHints.Optimize)]
        internal bool ear_clip(int g, List<int> poly, List<Index3i> add)
        {
            return ear_clip(g, poly, add, ref EarTests, ref EarExactOrients);
        }

        [MethodImpl(JitHints.Optimize)]
        bool ear_clip(int g, List<int> poly, List<Index3i> add, ref long earTests, ref long earExactOrients)
        {
            var p = new List<int>(poly);
            while (p.Count > 3) {
                int n = p.Count;
                bool found = false;
                for (int i = 0; i < n && found == false; ++i) {
                    int a = p[(i + n - 1) % n], b = p[i], c = p[(i + 1) % n];
                    if (orient(g, a, b, c) <= 0)
                        continue;
                    bool empty = true;
                    var filter = arr.BeginTriangleFilter(groupTri[g], a, b, c);
                    for (int j = 0; j < n && empty; ++j) {
                        int x = p[j];
                        if (x == a || x == b || x == c)
                            continue;
                        if (in_closed_triangle(g, a, b, c, x, ref filter, ref earTests, ref earExactOrients))
                            empty = false;
                    }
                    if (empty == false)
                        continue;
                    add.Add(new Index3i(a, b, c));
                    p.RemoveAt(i);
                    found = true;
                }
                if (found == false)
                    return false;
            }
            if (orient(g, p[0], p[1], p[2]) <= 0)
                return false;
            add.Add(new Index3i(p[0], p[1], p[2]));
            return true;
        }

        static long directed(int a, int b)
        {
            return ((long)a << 32) | (uint)b;
        }

        // Lawson flips of the edges inside regions, starting from the given edges, towards the Delaunay
        // triangulation of the projection. Only for the shape of the triangles: an edge is flipped only if the
        // opposite point is strictly inside the circumcircle, by the exact sign (so it terminates: every flip is a
        // strict step towards Delaunay; and does not depend on DisableFilters); points exactly on the circle are left
        // as they are. Until #1464 the floating-point filter alone decided, and what it did not decide was left: its
        // verdict follows the stored approximation of a point, which depends on how the arrangement computed the
        // point, so the same flat region got other diagonals for another order of the input. The
        // new triangles are checked exactly (strictly convex quad). The queue holds directed edges (directed());
        // pending, their EdgeKeys.
        [MethodImpl(JitHints.Optimize)]
        void delaunay(List<long> queue)
        {
            var pending = new HashSet<long>(EdgeKeyComparer.Instance);
            foreach (long d in queue)
                pending.Add(ExactMeshArrangement.EdgeKey((int)(d >> 32), (int)(d & 0xFFFFFFFF)));
            var work = new Queue<long>(queue);
            var two = new List<int>(2);
            while (work.Count > 0) {
                long e = work.Dequeue();
                int x = (int)(e >> 32), y = (int)(e & 0xFFFFFFFF);
                pending.Remove(ExactMeshArrangement.EdgeKey(x, y));
                if (has_incidence(x) == false)
                    continue;
                List<int> lx = incident(x);
                two.Clear();
                foreach (int t in lx) {
                    Index3i f = Tris[t];
                    if (f.a == y || f.b == y || f.c == y)
                        two.Add(t);
                }
                if (two.Count != 2 || group_of(two[0]) != group_of(two[1]))
                    continue;
                int g = group_of(two[0]);
                // t1 = (x, y, p), t2 = (y, x, q)
                Index3i t1 = at(two[0], x), t2 = at(two[1], x);
                if (t1.b != y) { Index3i tmp = t1; t1 = t2; t2 = tmp; }
                if (t1.b != y || t2.c != y)
                    continue;
                int p = t1.c, q = t2.b;
                if (p == q || groupSign[g] * arr.InCircle(groupTri[g], x, y, p, q) <= 0)
                    continue;
                // the quad x, q, y, p must be strictly convex at x and y
                if (orient(g, p, x, q) <= 0 || orient(g, q, y, p) <= 0 || has_edge(p, q))
                    continue;
                int ia = two[0], ib = two[1];
                foreach (int t in new[] { ia, ib }) {
                    Index3i f = Tris[t];
                    for (int k = 0; k < 3; ++k)
                        incident(f[k]).Remove(t);
                }
                Tris[ia] = new Index3i(p, x, q);
                Tris[ib] = new Index3i(q, y, p);
                foreach (int t in new[] { ia, ib }) {
                    Index3i f = Tris[t];
                    for (int k = 0; k < 3; ++k)
                        incident(f[k]).Add(t);
                }
                Flips++;
                foreach (long k in new[] { directed(x, q), directed(q, y), directed(y, p), directed(p, x) })
                    if (pending.Add(ExactMeshArrangement.EdgeKey((int)(k >> 32), (int)(k & 0xFFFFFFFF))))
                        work.Enqueue(k);
            }
        }
    }
}
