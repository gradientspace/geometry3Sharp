using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace g3
{
    // Stage 1 of docs/design/COPLANAR_REGION_CLIPPING.md (#1630): the regions of the input triangles. Nothing in the arrangement uses them yet.
    internal partial class ExactMeshArrangement
    {
        /// <summary> compute RegionOf in find_intersections (off by default; no effect on any result) </summary>
        internal bool BuildRegions;

        /// <summary>
        /// #1630 (stage 2 of docs/design/COPLANAR_REGION_CLIPPING.md, off by default): the edges of a triangle that are flat edges of its region are not
        /// clipped into the coplanar triangles of the other meshes as constraints (the pair is still clipped, so the coplanar relation is recorded).
        /// The pieces then follow the boundaries of the regions, not every input edge; the output triangulation of coplanar clusters changes (same
        /// surface). Implies the regions. ExactMeshBoolean pairs it with the region rank of its stacks; alone it leaves the stacks to the caller.
        /// </summary>
        internal bool RegionClipping;

        /// <summary>
        /// When true (opt-in from ExactMeshBoolean.PreserveTriangleGroups), edges between two coplanar triangles
        /// of the same mesh that have different TriangleGroup ids are treated as region boundary edges instead of
        /// flat edges, so RegionClipping never merges across group/material seams. Off by default (zero effect).
        /// </summary>
        internal bool PreserveTriangleGroups;

        // bit k of flatMask[t]: the edge from corner k to corner k+1 of triangle t is a flat edge (RegionClipping only)
        byte[] flatMask;

        static bool same_corners(InputTriangle t, InputTriangle u)
        {
            for (int k = 0; k < 3; ++k)
                if (u.Corners[k] != t.Corners[0] && u.Corners[k] != t.Corners[1] && u.Corners[k] != t.Corners[2])
                    return false;
            return true;
        }

        // RegionClipping: per region (by its lowest triangle): true while the region is embedded, i.e. no triangle of the mesh in its plane meets another one that is not its
        // neighbour (the pairs that meet are found in the pair loop, which only ever writes false). A region that is not embedded (it overlaps itself or another region of
        // its mesh) is clipped as before and counted per triangle; written by the pair loop, read after it.
        bool[] regionClipped;

        /// <summary> RegionClipping: the key of a triangle's region for the windings of a stack: its region if embedded, else the triangle itself (valid after the pair stage) </summary>
        internal int RegionKey(int t)
        {
            int r = RegionOf[t];
            return regionClipped != null && regionClipped[r] == false ? t : r;
        }

        // RegionClipping: a clip of a flat edge of an embedded region was added to t as a constraint (the pair loop adds every clip, as before). Its crossings with the
        // constraints of t, and its ends where they are on a constraint or on a side of t that is not a flat edge of t's own region, are vertices of t: the same points
        // that every other triangle carrying that constraint segment or that side gets from its pair with the triangle that carries the flat edge (a function of the
        // constraint segment, whatever the number of coplanar layers). Crossings with other ghosts are not needed: neither is a constraint.
        void ghost_points(InputTriangle t, int ti, Segment g, BoxGrid2 grid, List<Segment> real)
        {
            // (a triangle of a region that is not embedded takes every side as a side to keep points on: its flat neighbours may be culled, and the fallback is the old rule)
            int flat = regionClipped[RegionOf[ti]] ? flatMask[ti] : 0;
            for (int e = 0; e < 2; ++e) {
                int y = e == 0 ? g.P : g.Q;
                for (int k = 0; k < 3; ++k)
                    if ((flat & (1 << k)) == 0 && Orient(t, t.Corners[k], t.Corners[(k + 1) % 3], y) == 0) {
                        t.Points.Add(y);
                        break;
                    }
            }
            grid.Query(g.P, g.Q, (k) => {
                Segment a = real[k];
                if (a.P == g.P || a.P == g.Q || a.Q == g.P || a.Q == g.Q)
                    return;
                int o1 = Orient(t, a.P, a.Q, g.P), o2 = Orient(t, a.P, a.Q, g.Q);
                if (o1 * o2 < 0) {
                    int o3 = Orient(t, g.P, g.Q, a.P), o4 = Orient(t, g.P, g.Q, a.Q);
                    if (o3 * o4 < 0)
                        t.Points.Add(PlanesPointImplicit(4 * ti, a.Line, g.Line));
                }
                for (int e = 0; e < 2; ++e) {
                    int y = e == 0 ? g.P : g.Q;
                    if (Orient(t, a.P, a.Q, y) != 0)
                        continue;
                    Direction d = line_direction(t, PlaneOf(a.Line));
                    if (compare_along(d, a.P, y) * compare_along(d, y, a.Q) > 0)
                        t.Points.Add(y);
                }
            });
        }

        /// <summary>
        /// per input triangle, its region: the lowest triangle index of the set of triangles of one mesh that lie in one exact plane and are joined
        /// through flat edges. A flat edge is an edge of two triangles of the mesh (an edge has at most two: DMesh3 holds no third triangle on an edge) that traverse it in opposite directions (consistent
        /// orientation; not "opposite normals"), lie in the same exact plane, and have their third corners strictly on opposite sides of it
        /// (exact in-plane Orient of input points, as meets_only_at_shared). A triangle with no flat edge is a region of its own. Null unless
        /// BuildRegions is set, and before the pair stage. Serial, a function of the triangles alone.
        /// </summary>
        internal int[] RegionOf { get; private set; }

        // eligible (RegionClipping, from find_intersections): the triangles that are in a candidate pair; only they can have
        // a coplanar partner, so only they are put into regions (the others are regions of their own, their edges are boundary
        // edges and clipped as before, and no exact planes are computed for triangles far from every other mesh).
        // null: every triangle (BuildRegions alone, the tests).
        void build_regions(bool[] eligible = null)
        {
            var parent = new int[Triangles.Count];
            for (int i = 0; i < parent.Length; ++i) parent[i] = i;
            flatMask = RegionClipping ? new byte[Triangles.Count] : null;
            regionClipped = null;
            for (int mi = 0; mi < Meshes.Count; ++mi) {
                // the (at most) two triangles of each edge, in the order of the mesh's triangles (DMesh3 holds no edge of three)
                var first = new Dictionary<long, int>(EdgeKeyComparer.Instance);
                foreach (int ti in MeshTriangles[mi]) {
                    if (triDegenerate[ti] || (eligible != null && eligible[ti] == false)) continue;
                    for (int k = 0; k < 3; ++k) {
                        int a = triCorners[ti][k], b = triCorners[ti][(k + 1) % 3];
                        long e = EdgeKey(a, b);
                        int other, oj;
                        if (first.TryGetValue(e, out other) == false)
                            first[e] = ti;
                        else if (flat_edge(other, ti, a, b, triCorners[ti][(k + 2) % 3], out oj)) {
                            join(parent, other, ti);
                            if (flatMask != null) {
                                flatMask[ti] |= (byte)(1 << k);
                                flatMask[other] |= (byte)(1 << oj);
                            }
                        }
                    }
                }
            }
            for (int i = 0; i < parent.Length; ++i) {
                int r = i;
                while (parent[r] != r) r = parent[r];
                parent[i] = r;
            }
            RegionOf = parent;
            if (RegionClipping) {
                regionClipped = new bool[parent.Length];
                for (int i = 0; i < parent.Length; ++i) regionClipped[i] = true;
                // a region with a culled triangle is not embedded for this purpose: its boundary edges on culled triangles are never paired, so a piece of another
                // triangle could cross its real boundary (the early-out of CullOutsideA, the default)
                if (Culled != null)
                    for (int i = 0; i < parent.Length; ++i)
                        if (Culled[i])
                            regionClipped[parent[i]] = false;
            }
        }

        // the edge a->b (opposite corner c) of non-degenerate triangle ti is a flat edge shared with non-degenerate triangle oi;
        // sets oj to the edge index of b->a in oi when flat
        bool flat_edge(int oi, int ti, int a, int b, int c, out int oj)
        {
            Index3i oc = triCorners[oi];
            oj = oc[0] == b ? 0 : oc[1] == b ? 1 : 2;
            int d = oc[(oj + 2) % 3];
            // exact coplanarity of two non-degenerate triangles sharing edge a-b: Orient3d(a, b, c, d) == 0
            // (filtered double on non-coplanar edges, exact adaptive fallback; independent of plane_bucket / round_key / MaxPlaneCandidates
            // and does no BigInteger work in flat_edge on non-coplanar edges)
            if (ExactPredicates.Orient3d(inputCoords[a], inputCoords[b], inputCoords[c], inputCoords[d]) != 0) return false;
            return flat_edge_coplanar(oi, ti, a, b, d);
        }

        // coplanar-already half of flat_edge: checks group preservation and opposite-side orientation for corner d of oi
        bool flat_edge_coplanar(int oi, int ti, int a, int b, int d)
        {
            if (PreserveTriangleGroups) {
                InputTriangle T = Triangles[ti], O = Triangles[oi];
                DMesh3 gm = Meshes[T.Mesh];
                if (gm.HasTriangleGroups && gm.GetTriangleGroup(T.Tid) != gm.GetTriangleGroup(O.Tid))
                    return false;
            }
            // (a, b, c) is a cyclic permutation of T's corners, so Orient(T, a, b, c) == +1; d lies strictly on the opposite side iff Orient == -1
            // (for a flipped neighbour traversing a->b, d == a so Orient(T, a, b, a) == 0 != -1)
            return Orient(Triangles[ti], a, b, d) == -1;
        }

        // union by the lowest index as the root
        static void join(int[] parent, int a, int b)
        {
            while (parent[a] != a) a = parent[a] = parent[parent[a]];
            while (parent[b] != b) b = parent[b] = parent[parent[b]];
            if (a < b) parent[b] = a;
            else if (b < a) parent[a] = b;
        }

        // ---- Stage 5 (4B-1) Commit 2b: Region-Proxy 3D BVH & deduplicated non-coplanar walks ----
        // Spec: docs/design/COPLANAR_REGION_CLIPPING.md section 10 (10.2, 10.4, Commit 2 scope clarification).
        // In Commit 2b, all cross-mesh coplanar pairs stay legacy; proxies and walks replace only non-coplanar
        // proxy pair discovery and same-mesh certified-plane skipping, preserving bit-identical Result,
        // SelfIntersectingPairs, and IntersectingPairs.

        const int LinearProxyMinSize = 4;

        readonly struct NormalizedPlaneKey : IEquatable<NormalizedPlaneKey>
        {
            public readonly BigInteger A, B, C, D;

            public NormalizedPlaneKey(BigInteger a, BigInteger b, BigInteger c, BigInteger d)
            {
                A = a; B = b; C = c; D = d;
            }

            public static NormalizedPlaneKey FromPlane(Plane p)
            {
                BigInteger g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(p.A), BigInteger.Abs(p.B));
                g = BigInteger.GreatestCommonDivisor(g, BigInteger.Abs(p.C));
                g = BigInteger.GreatestCommonDivisor(g, BigInteger.Abs(p.D));
                BigInteger a = p.A, b = p.B, c = p.C, d = p.D;
                if (g.IsZero == false && g.IsOne == false) {
                    a /= g; b /= g; c /= g; d /= g;
                }
                int s = a.IsZero == false ? a.CompareTo(BigInteger.Zero)
                    : (b.IsZero == false ? b.CompareTo(BigInteger.Zero) : c.CompareTo(BigInteger.Zero));
                if (s < 0) {
                    a = -a; b = -b; c = -c; d = -d;
                }
                return new NormalizedPlaneKey(a, b, c, d);
            }

            public bool Equals(NormalizedPlaneKey o) { return A == o.A && B == o.B && C == o.C && D == o.D; }
            public override bool Equals(object obj) { return obj is NormalizedPlaneKey o && Equals(o); }
            public override int GetHashCode()
            {
                ulong h = (ulong)(int)(A & int.MaxValue);
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(int)(B & int.MaxValue);
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(int)(C & int.MaxValue);
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(int)(D & int.MaxValue);
                h ^= h >> 33;
                return (int)h ^ (int)(h >> 32);
            }
        }

        readonly struct TriPlaneKey : IEquatable<TriPlaneKey>
        {
            public readonly int Tri;
            public readonly int Mesh;
            public readonly int Plane;

            public TriPlaneKey(int tri, int mesh, int plane) { Tri = tri; Mesh = mesh; Plane = plane; }
            public bool Equals(TriPlaneKey o) { return Tri == o.Tri && Mesh == o.Mesh && Plane == o.Plane; }
            public override bool Equals(object obj) { return obj is TriPlaneKey o && Equals(o); }
            public override int GetHashCode()
            {
                ulong h = (ulong)(uint)Tri;
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)Mesh;
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)Plane;
                h ^= h >> 33;
                return (int)h ^ (int)(h >> 32);
            }
        }

        readonly struct PlanePlaneKey : IEquatable<PlanePlaneKey>
        {
            public readonly int MeshA, PlaneA, MeshB, PlaneB;

            public PlanePlaneKey(int ma, int pa, int mb, int pb)
            {
                MeshA = ma; PlaneA = pa; MeshB = mb; PlaneB = pb;
            }
            public bool Equals(PlanePlaneKey o) { return MeshA == o.MeshA && PlaneA == o.PlaneA && MeshB == o.MeshB && PlaneB == o.PlaneB; }
            public override bool Equals(object obj) { return obj is PlanePlaneKey o && Equals(o); }
            public override int GetHashCode()
            {
                ulong h = (ulong)(uint)MeshA;
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)PlaneA;
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)MeshB;
                h = h * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)PlaneB;
                h ^= h >> 33;
                return (int)h ^ (int)(h >> 32);
            }
        }

        sealed class ProxyComponent
        {
            public int Mesh;
            public int PlaneIdx;
            public int Root;
            public List<int> Triangles;
            public AxisAlignedBox3d Box;
        }

        struct PlanePlaneTask
        {
            public PlanePlaneKey Key;
            public AxisAlignedBox3d QueryBox;
        }

        struct LineSweepEvent
        {
            public int PointId;
            public byte Kind; // 0=StartA, 1=StartB, 2=PointA, 3=PointB, 4=EndA, 5=EndB
            public int Index; // triangle index for Start/End; corner-only count for PointA/PointB
        }

        static double linear_min_d(double a, double b) { return a < b ? a : b; }
        static double linear_max_d(double a, double b) { return a > b ? a : b; }

        static AxisAlignedBox3d intersect_box(in AxisAlignedBox3d a, in AxisAlignedBox3d b)
        {
            return new AxisAlignedBox3d(
                new Vector3d(linear_max_d(a.Min.x, b.Min.x), linear_max_d(a.Min.y, b.Min.y), linear_max_d(a.Min.z, b.Min.z)),
                new Vector3d(linear_min_d(a.Max.x, b.Max.x), linear_min_d(a.Max.y, b.Max.y), linear_min_d(a.Max.z, b.Max.z)));
        }

        static bool box_nonempty(in AxisAlignedBox3d b)
        {
            return b.Min.x <= b.Max.x && b.Min.y <= b.Max.y && b.Min.z <= b.Max.z;
        }

        bool coplanar_with_ref(int refTi, int ti)
        {
            InputTriangle r = Triangles[refTi], t = Triangles[ti];
            Vector3d r0 = input_vertex(r, 0), r1 = input_vertex(r, 1), r2 = input_vertex(r, 2);
            return ExactPredicates.Orient3d(r0, r1, r2, input_vertex(t, 0)) == 0
                && ExactPredicates.Orient3d(r0, r1, r2, input_vertex(t, 1)) == 0
                && ExactPredicates.Orient3d(r0, r1, r2, input_vertex(t, 2)) == 0;
        }

        // Exact clip of line L = Pi_A ∩ Pi_B (direction d = N_A x N_B != 0) to closed 3D AABB box in grid coordinates.
        // Returns false iff L ∩ box is empty; otherwise sets idA, idB to exact point IDs of the closed segment L ∩ box.
        bool clip_line_to_box(in Plane pA, in Plane pB, in Direction d, in AxisAlignedBox3d box, out int idA, out int idB)
        {
            idA = -1;
            idB = -1;
            BigInteger dx = d.X, dy = d.Y, dz = d.Z;
            BigInteger adx = BigInteger.Abs(dx), ady = BigInteger.Abs(dy), adz = BigInteger.Abs(dz);
            BigInteger p0x, p0y, p0z, p0w;
            if (adz.CompareTo(adx) >= 0 && adz.CompareTo(ady) >= 0) {
                // dz != 0: z = 0, A1*x + B1*y = D1, A2*x + B2*y = D2
                p0x = pA.D * pB.B - pA.B * pB.D;
                p0y = pA.A * pB.D - pA.D * pB.A;
                p0z = BigInteger.Zero;
                p0w = dz;
            } else if (adx.CompareTo(ady) >= 0) {
                // dx != 0: x = 0, B1*y + C1*z = D1, B2*y + C2*z = D2
                p0x = BigInteger.Zero;
                p0y = pA.D * pB.C - pA.C * pB.D;
                p0z = pA.B * pB.D - pA.D * pB.B;
                p0w = dx;
            } else {
                // dy != 0: y = 0, C1*z + A1*x = D1, C2*z + A2*x = D2
                p0x = pA.C * pB.D - pA.D * pB.C;
                p0y = BigInteger.Zero;
                p0z = pA.D * pB.A - pA.A * pB.D;
                p0w = dy;
            }
            if (p0w.CompareTo(BigInteger.Zero) < 0) {
                p0x = -p0x; p0y = -p0y; p0z = -p0z; p0w = -p0w;
            }

            bool hasLo = false, hasHi = false;
            BigInteger loNum = BigInteger.Zero, loDen = BigInteger.One;
            BigInteger hiNum = BigInteger.Zero, hiDen = BigInteger.One;

            for (int k = 0; k < 3; ++k) {
                BigInteger minG = GridValue(box.Min[k], k) * p0w;
                BigInteger maxG = GridValue(box.Max[k], k) * p0w;
                BigInteger pk = k == 0 ? p0x : (k == 1 ? p0y : p0z);
                BigInteger dk = k == 0 ? dx : (k == 1 ? dy : dz);
                if (dk.IsZero) {
                    if (pk.CompareTo(minG) < 0 || pk.CompareTo(maxG) > 0)
                        return false;
                    continue;
                }
                BigInteger den = dk * p0w;
                BigInteger nLo = minG - pk;
                BigInteger nHi = maxG - pk;
                if (den.CompareTo(BigInteger.Zero) < 0) {
                    den = -den;
                    BigInteger tmp = nLo;
                    nLo = -nHi;
                    nHi = -tmp;
                }
                if (hasLo == false || (nLo * loDen).CompareTo(loNum * den) > 0) {
                    loNum = nLo; loDen = den; hasLo = true;
                }
                if (hasHi == false || (nHi * hiDen).CompareTo(hiNum * den) < 0) {
                    hiNum = nHi; hiDen = den; hasHi = true;
                }
            }

            if (hasLo == false || hasHi == false || (loNum * hiDen).CompareTo(hiNum * loDen) > 0)
                return false;

            ExactPoint3 sA = ExactPoint3.Create(
                p0x * loDen + dx * p0w * loNum,
                p0y * loDen + dy * p0w * loNum,
                p0z * loDen + dz * p0w * loNum,
                p0w * loDen);
            ExactPoint3 sB = ExactPoint3.Create(
                p0x * hiDen + dx * p0w * hiNum,
                p0y * hiDen + dy * p0w * hiNum,
                p0z * hiDen + dz * p0w * hiNum,
                p0w * hiDen);
            idA = AddPoint(sA);
            idB = AddPoint(sB);
            return true;
        }

        int cmp_line_event(in Direction d, in LineSweepEvent a, in LineSweepEvent b)
        {
            int c = compare_along(in d, a.PointId, b.PointId);
            if (c != 0) return c;
            if (a.Kind != b.Kind) return a.Kind < b.Kind ? -1 : 1;
            return a.Index.CompareTo(b.Index);
        }

        void merge_sort_line_events(LineSweepEvent[] evs, LineSweepEvent[] buf, int lo, int hi, in Direction d)
        {
            if (hi - lo <= 1)
                return;
            int mid = lo + ((hi - lo) >> 1);
            merge_sort_line_events(evs, buf, lo, mid, in d);
            merge_sort_line_events(evs, buf, mid, hi, in d);
            int i = lo, j = mid, k = lo;
            while (i < mid && j < hi) {
                if (cmp_line_event(in d, in evs[i], in evs[j]) <= 0)
                    buf[k++] = evs[i++];
                else
                    buf[k++] = evs[j++];
            }
            while (i < mid) buf[k++] = evs[i++];
            while (j < hi) buf[k++] = evs[j++];
            for (int p = lo; p < hi; ++p) evs[p] = buf[p];
        }

        static bool has_corner(InputTriangle t, int pointId)
        {
            Index3i c = t.Corners;
            return c.a == pointId || c.b == pointId || c.c == pointId;
        }

        bool any_in_proxy_needed(int ma, int proxyId, int wi, in AxisAlignedBox3d boxW, bool sameMesh,
            TriangleBoxTree treeA, int[] proxyOfTri, List<int> hits)
        {
            InputTriangle W = Triangles[wi];
            List<int> trisA = MeshTriangles[ma];
            hits.Clear();
            treeA.Query(boxW, hits);
            for (int i = 0; i < hits.Count; ++i) {
                int ti = trisA[hits[i]];
                if (proxyOfTri[ti] != proxyId)
                    continue;
                InputTriangle T = Triangles[ti];
                if (sameMesh ? (touch_only(T, W) == false) : (separated(T, W) == false))
                    return true;
            }
            return false;
        }

        [MethodImpl(JitHints.Optimize)]
        List<int> scan_edge_chunk(DMesh3 mesh, int[] vp, int triBase, int[] tidToTri, int start, int end)
        {
            List<int> hits = null;
            int va = 0, vb = 0, et0 = 0, et1 = 0;
            for (int eid = start; eid < end; ++eid) {
                if (mesh.IsEdge(eid) == false)
                    continue;
                mesh.GetEdge(eid, ref va, ref vb, ref et0, ref et1);
                if (et1 == DMesh3.InvalidID)
                    continue;
                int t0, t1;
                if (tidToTri != null) {
                    t0 = tidToTri[et0];
                    t1 = tidToTri[et1];
                    if (t0 < 0 || t1 < 0)
                        continue;
                } else {
                    t0 = triBase + et0;
                    t1 = triBase + et1;
                    if (triDegenerate[t0] || triDegenerate[t1] || Culled[t0] || Culled[t1])
                        continue;
                }
                Index3i c0 = triCorners[t0];
                Index3i c1 = triCorners[t1];
                int pa = vp[va], pb = vp[vb];
                int pc = c0.a ^ c0.b ^ c0.c ^ pa ^ pb;
                int pd = c1.a ^ c1.b ^ c1.c ^ pa ^ pb;
                if (ExactPredicates.Orient3d(inputCoords[pa], inputCoords[pb], inputCoords[pc], inputCoords[pd]) != 0)
                    continue;
                if (hits == null)
                    hits = new List<int>();
                hits.Add(eid);
            }
            return hits;
        }

        void scan_mesh_flat_edges_manifold(int mi, int triBase, int[] tidToTri, ref int[] compParent)
        {
            DMesh3 mesh = Meshes[mi];
            int[] vp = VertexPoints[mi];
            int nT = Triangles.Count;
            int maxEid = mesh.MaxEdgeID;
            const int ChunkSize = 4096;
            int nChunks = (maxEid + ChunkSize - 1) / ChunkSize;
            var chunkHits = new List<int>[nChunks];
            gParallel.ForRange(nChunks, (c) => {
                int start = c * ChunkSize;
                int end = start + ChunkSize;
                if (end > maxEid) end = maxEid;
                chunkHits[c] = scan_edge_chunk(mesh, vp, triBase, tidToTri, start, end);
            });
            int sva = 0, svb = 0, set0 = 0, set1 = 0;
            for (int c = 0; c < nChunks; ++c) {
                List<int> hits = chunkHits[c];
                if (hits == null)
                    continue;
                for (int i = 0; i < hits.Count; ++i) {
                    mesh.GetEdge(hits[i], ref sva, ref svb, ref set0, ref set1);
                    int t0 = tidToTri != null ? tidToTri[set0] : triBase + set0;
                    int t1 = tidToTri != null ? tidToTri[set1] : triBase + set1;
                    int pa = vp[sva], pb = vp[svb];
                    Index3i c1 = triCorners[t1];
                    bool forward = (c1.a == pa && c1.b == pb) || (c1.b == pa && c1.c == pb) || (c1.c == pa && c1.a == pb);
                    int ea = forward ? pa : pb;
                    int eb = forward ? pb : pa;
                    Index3i c0 = triCorners[t0];
                    int oj = c0[0] == eb ? 0 : c0[1] == eb ? 1 : 2;
                    int d = c0[(oj + 2) % 3];
                    if (flat_edge_coplanar(t0, t1, ea, eb, d)) {
                        if (compParent == null) {
                            compParent = new int[nT];
                            for (int j = 0; j < nT; ++j) compParent[j] = j;
                        }
                        join(compParent, t0, t1);
                    }
                }
            }
        }

        bool find_intersections_linear(
            List<AxisAlignedBox3d>[] boxes,
            TriangleBoxTree[] trees,
            List<long> pairs,
            out int selfCount,
            out bool[] extraNeeded,
            out List<Index2i> extraPoints,
            out int extraIntersecting)
        {
            selfCount = 0;
            extraNeeded = null;
            extraPoints = null;
            extraIntersecting = 0;

            int nT = Triangles.Count;
            int nM = Meshes.Count;
            if (nT < LinearProxyMinSize)
                return false;

            // Step 2: coarse coplanar components per mesh over non-culled, non-degenerate triangles.
            // Fast path: when mesh mi has no two distinct DMesh3 vertices welded to the same position, every
            // geometric shared edge is a DMesh3 edge -> parallel chunked GetEdge scan with zero hash allocation.
            // Unwelded/duplicate-vertex meshes fall back to a pre-sized Dictionary.
            int[] compParent = null;
            uint[] posBits = null;
            for (int mi = 0; mi < nM; ++mi) {
                List<int> mtris = MeshTriangles[mi];
                int mCount = mtris.Count;
                if (mCount < LinearProxyMinSize)
                    continue;
                DMesh3 mesh = Meshes[mi];
                if (posBits == null)
                    posBits = new uint[(inputCoords.Count + 31) >> 5];
                else
                    Array.Clear(posBits, 0, posBits.Length);
                int[] vp = VertexPoints[mi];
                int maxVid = mesh.MaxVertexID;
                bool hasUnweldedDuplicate = false;
                for (int vid = 0; vid < maxVid; ++vid) {
                    if (mesh.IsVertex(vid) == false)
                        continue;
                    int pid = vp[vid];
                    uint mask = 1u << (pid & 31);
                    int word = pid >> 5;
                    if ((posBits[word] & mask) != 0) {
                        hasUnweldedDuplicate = true;
                        break;
                    }
                    posBits[word] |= mask;
                }

                if (hasUnweldedDuplicate == false) {
                    int maxTid = mesh.MaxTriangleID;
                    int[] tidToTri = null;
                    int triBase = mtris[0];
                    if (maxTid != mCount) {
                        tidToTri = new int[maxTid];
                        for (int t = 0; t < maxTid; ++t) tidToTri[t] = -1;
                        int activeCount = 0;
                        for (int k = 0; k < mCount; ++k) {
                            int ti = mtris[k];
                            if (triDegenerate[ti] || Culled[ti])
                                continue;
                            activeCount++;
                            tidToTri[triTid[ti]] = ti;
                        }
                        if (activeCount < LinearProxyMinSize)
                            continue;
                    }
                    scan_mesh_flat_edges_manifold(mi, triBase, tidToTri, ref compParent);
                } else {
                    int activeCount = 0;
                    for (int k = 0; k < mCount; ++k) {
                        int ti = mtris[k];
                        if (triDegenerate[ti] == false && Culled[ti] == false)
                            activeCount++;
                    }
                    if (activeCount < LinearProxyMinSize)
                        continue;
                    var first = new Dictionary<long, int>(activeCount * 2, EdgeKeyComparer.Instance);
                    for (int k = 0; k < mCount; ++k) {
                        int ti = mtris[k];
                        if (triDegenerate[ti] || Culled[ti])
                            continue;
                        Index3i c = triCorners[ti];
                        for (int e = 0; e < 3; ++e) {
                            int a = c[e], b = c[(e + 1) % 3];
                            long key = EdgeKey(a, b);
                            int other, oj;
                            if (first.TryGetValue(key, out other) == false)
                                first[key] = ti;
                            else if (flat_edge(other, ti, a, b, c[(e + 2) % 3], out oj)) {
                                if (compParent == null) {
                                    compParent = new int[nT];
                                    for (int j = 0; j < nT; ++j) compParent[j] = j;
                                }
                                join(compParent, other, ti);
                            }
                        }
                    }
                }
            }

            if (compParent == null)
                return false;

            var compSize = new int[nT];
            bool anyLarge = false;
            for (int ti = 0; ti < nT; ++ti) {
                if (triDegenerate[ti] || Culled[ti])
                    continue;
                int r = ti;
                while (compParent[r] != r) r = compParent[r];
                compParent[ti] = r;
                if (++compSize[r] >= LinearProxyMinSize)
                    anyLarge = true;
            }
            if (anyLarge == false)
                return false;

            // Step 3: exact plane grouping for every plane carrying at least one component with |R| >= LinearProxyMinSize.
            var planeByKey = new Dictionary<NormalizedPlaneKey, int>();
            var planeRepTri = new List<int>();
            var compPlane = new int[nT];
            for (int ti = 0; ti < nT; ++ti) compPlane[ti] = -1;

            for (int r = 0; r < nT; ++r) {
                if (compSize[r] < LinearProxyMinSize)
                    continue;
                NormalizedPlaneKey key = NormalizedPlaneKey.FromPlane(Triangles[r].P);
                int pid;
                if (planeByKey.TryGetValue(key, out pid) == false) {
                    pid = planeRepTri.Count;
                    planeByKey[key] = pid;
                    planeRepTri.Add(r);
                }
                compPlane[r] = pid;
            }

            int nP = planeRepTri.Count;
            // Assign smaller components (including singletons) to candidate planes so Theorem E1 sees ALL triangles of (m, Pi).
            for (int r = 0; r < nT; ++r) {
                if (compSize[r] == 0 || compPlane[r] >= 0)
                    continue;
                if (nP <= 32) {
                    for (int p = 0; p < nP; ++p) {
                        if (coplanar_with_ref(planeRepTri[p], r)) {
                            compPlane[r] = p;
                            break;
                        }
                    }
                } else {
                    int pid;
                    if (planeByKey.TryGetValue(NormalizedPlaneKey.FromPlane(Triangles[r].P), out pid))
                        compPlane[r] = pid;
                }
            }

            var triPlane = new int[nT];
            var planeMeshTris = new List<int>[nM, nP];
            var hasLargeComp = new bool[nM, nP];
            var planeLowestTri = new int[nP];
            for (int p = 0; p < nP; ++p) planeLowestTri[p] = int.MaxValue;

            for (int ti = 0; ti < nT; ++ti) {
                if (triDegenerate[ti] || Culled[ti]) {
                    triPlane[ti] = -1;
                    continue;
                }
                int r = compParent[ti];
                int p = compPlane[r];
                triPlane[ti] = p;
                if (p < 0)
                    continue;
                if (ti < planeLowestTri[p])
                    planeLowestTri[p] = ti;
                int m = triMesh[ti];
                List<int> list = planeMeshTris[m, p];
                if (list == null)
                    planeMeshTris[m, p] = list = new List<int>();
                list.Add(ti);
                if (compSize[r] >= LinearProxyMinSize)
                    hasLargeComp[m, p] = true;
            }

            var planeRefs = new CoplanarPlaneRef[nP];
            for (int p = 0; p < nP; ++p)
                planeRefs[p] = CoplanarPlaneRef.FromTriangle(this, planeLowestTri[p]);

            // Map triangle index -> local index inside MeshTriangles[m] (for O(1) box lookup).
            var localIdx = new int[nT];
            for (int m = 0; m < nM; ++m) {
                List<int> mtris = MeshTriangles[m];
                for (int k = 0; k < mtris.Count; ++k)
                    localIdx[mtris[k]] = k;
            }

            // Step 4: Theorem E1 + CoplanarRegionIndex for each (m, p) with a large component.
            var isProxied = new bool[nT];
            var proxyOfTri = new int[nT];
            for (int ti = 0; ti < nT; ++ti) proxyOfTri[ti] = -1;
            var planeEmbedded = new bool[nM, nP];
            var planeIndex = new CoplanarRegionIndex[nM, nP];
            var proxies = new List<ProxyComponent>();
            var meshProxies = new List<int>[nM];
            for (int m = 0; m < nM; ++m) meshProxies[m] = new List<int>();

            for (int p = 0; p < nP; ++p) {
                for (int m = 0; m < nM; ++m) {
                    if (hasLargeComp[m, p] == false)
                        continue;
                    List<int> tris = planeMeshTris[m, p];
                    CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(this, planeRefs[p], tris, PreserveTriangleGroups);
                    if (emb.IsEmbedded == false)
                        continue;
                    for (int i = 0; i < tris.Count; ++i) {
                        int ti = tris[i];
                        if (compSize[compParent[ti]] >= LinearProxyMinSize)
                            isProxied[ti] = true;
                    }
                    CoplanarRegionIndex idx = CoplanarRegionIndex.TryBuild(this, emb, isProxied);
                    if (idx == null) {
                        for (int i = 0; i < tris.Count; ++i)
                            isProxied[tris[i]] = false;
                        continue;
                    }
                    planeEmbedded[m, p] = true;
                    planeIndex[m, p] = idx;

                    // Create one ProxyComponent per large component (|R| >= LinearProxyMinSize) in ascending root order.
                    var proxyByRoot = new Dictionary<int, int>();
                    for (int i = 0; i < tris.Count; ++i) {
                        int ti = tris[i];
                        if (isProxied[ti] == false)
                            continue;
                        int r = compParent[ti];
                        int pid;
                        if (proxyByRoot.TryGetValue(r, out pid) == false) {
                            pid = proxies.Count;
                            proxyByRoot[r] = pid;
                            proxies.Add(new ProxyComponent {
                                Mesh = m, PlaneIdx = p, Root = r,
                                Triangles = new List<int>(compSize[r]),
                                Box = AxisAlignedBox3d.Empty
                            });
                            meshProxies[m].Add(pid);
                        }
                        ProxyComponent pc = proxies[pid];
                        pc.Triangles.Add(ti);
                        pc.Box.Contain(boxes[m][localIdx[ti]]);
                        proxyOfTri[ti] = pid;
                    }
                }
            }

            if (proxies.Count == 0)
                return false;

            // Step 5: Region-Proxy 3D BVH per mesh (reuses Trees[m] when mesh m has no proxies).
            var proxyTrees = new TriangleBoxTree[nM];
            var proxyBoxes = new List<AxisAlignedBox3d>[nM];
            var proxyLeafId = new int[nM][]; // >= 0: triangle index ti; < 0: ~proxyId
            var meshBoxes = new List<AxisAlignedBox3d>(nM);

            for (int m = 0; m < nM; ++m) {
                AxisAlignedBox3d mb = AxisAlignedBox3d.Empty;
                for (int k = 0; k < boxes[m].Count; ++k)
                    mb.Contain(boxes[m][k]);
                meshBoxes.Add(mb);

                if (meshProxies[m].Count == 0) {
                    proxyTrees[m] = trees[m];
                    proxyBoxes[m] = boxes[m];
                    proxyLeafId[m] = null;
                } else {
                    List<int> mtris = MeshTriangles[m];
                    var pboxes = new List<AxisAlignedBox3d>(mtris.Count);
                    var pids = new List<int>(mtris.Count);
                    for (int k = 0; k < mtris.Count; ++k) {
                        int ti = mtris[k];
                        if (triDegenerate[ti] || Culled[ti] || isProxied[ti])
                            continue;
                        pboxes.Add(boxes[m][k]);
                        pids.Add(ti);
                    }
                    List<int> mp = meshProxies[m];
                    for (int i = 0; i < mp.Count; ++i) {
                        int pid = mp[i];
                        pboxes.Add(proxies[pid].Box);
                        pids.Add(~pid);
                    }
                    proxyBoxes[m] = pboxes;
                    proxyLeafId[m] = pids.ToArray();
                    proxyTrees[m] = new TriangleBoxTree(pboxes);
                }
            }

            // Step 6: Proxy pair search (Commit 2b: cross-mesh coplanar pairs kept legacy; non-coplanar proxy pairs deduplicated + walked).
            var neededExtra = new bool[nT];
            var walkTriPlane = new List<TriPlaneKey>();
            var walkTriPlaneSet = new HashSet<TriPlaneKey>();
            var walkPlanePlane = new List<PlanePlaneTask>();
            var walkPlanePlaneMap = new Dictionary<PlanePlaneKey, int>();
            var tmpHits = new List<int>();
            int self = 0;

            int leaf_of(int m, int idx)
            {
                int[] ids = proxyLeafId[m];
                return ids == null ? MeshTriangles[m][idx] : ids[idx];
            }

            bool is_certified_tri(int ti)
            {
                int p = triPlane[ti];
                return p >= 0 && planeEmbedded[triMesh[ti], p];
            }

            void handle_pair(int ma, int idA, int mb, int idB)
            {
                bool sameMesh = ma == mb;
                if (idA >= 0 && idB >= 0) {
                    // Leaf vs Leaf
                    if (triDegenerate[idA] || Culled[idA] || triDegenerate[idB] || Culled[idB])
                        return;
                    if (sameMesh) {
                        int pa = triPlane[idA];
                        if (pa >= 0 && pa == triPlane[idB] && planeEmbedded[ma, pa])
                            return; // Theorem E1 certified: touch_only == true
                        if (touch_only(Triangles[idA], Triangles[idB]))
                            return;
                        int lo = idA < idB ? idA : idB, hi = idA < idB ? idB : idA;
                        pairs.Add(((long)lo << 32) | (uint)hi);
                        self++;
                    } else {
                        if (separated(Triangles[idA], Triangles[idB]))
                            return;
                        pairs.Add(((long)idA << 32) | (uint)idB);
                    }
                    return;
                }

                if (idA < 0 && idB < 0) {
                    // Proxy vs Proxy
                    int pA = ~idA, pB = ~idB;
                    ProxyComponent cA = proxies[pA], cB = proxies[pB];
                    if (cA.PlaneIdx == cB.PlaneIdx) {
                        if (sameMesh)
                            return; // same certified (m, Pi): Theorem E1 certified touch_only == true
                        // Commit 2b: keep cross-mesh coplanar pairs legacy (ma < mb).
                        List<int> trisA = cA.Triangles;
                        List<int> trisBAll = MeshTriangles[mb];
                        for (int i = 0; i < trisA.Count; ++i) {
                            int ti = trisA[i];
                            tmpHits.Clear();
                            trees[mb].Query(boxes[ma][localIdx[ti]], tmpHits);
                            for (int j = 0; j < tmpHits.Count; ++j) {
                                int ui = trisBAll[tmpHits[j]];
                                if (proxyOfTri[ui] == pB)
                                    pairs.Add(((long)ti << 32) | (uint)ui);
                            }
                        }
                        return;
                    }
                    // Non-coplanar Proxy vs Proxy: deduplicate per (ma, planeA, mb, planeB).
                    AxisAlignedBox3d inter = intersect_box(in cA.Box, in cB.Box);
                    if (box_nonempty(in inter) == false)
                        return;
                    int rma = ma, rpa = cA.PlaneIdx, rmb = mb, rpb = cB.PlaneIdx;
                    if (sameMesh && rpa > rpb) {
                        int tmp = rpa; rpa = rpb; rpb = tmp;
                    }
                    var ppKey = new PlanePlaneKey(rma, rpa, rmb, rpb);
                    int idx;
                    if (walkPlanePlaneMap.TryGetValue(ppKey, out idx) == false) {
                        walkPlanePlaneMap[ppKey] = walkPlanePlane.Count;
                        walkPlanePlane.Add(new PlanePlaneTask { Key = ppKey, QueryBox = inter });
                    } else {
                        PlanePlaneTask task = walkPlanePlane[idx];
                        task.QueryBox.Contain(inter);
                        walkPlanePlane[idx] = task;
                    }
                    return;
                }

                // Proxy vs Leaf: normalize so proxy is (mp, pid) and leaf is (mw, wi).
                int mp, pid, mw, wi;
                if (idA < 0) {
                    mp = ma; pid = ~idA; mw = mb; wi = idB;
                } else {
                    mp = mb; pid = ~idB; mw = ma; wi = idA;
                }
                if (triDegenerate[wi] || Culled[wi])
                    return;
                ProxyComponent pc = proxies[pid];
                if (triPlane[wi] == pc.PlaneIdx) {
                    if (sameMesh)
                        return; // same certified (m, Pi): Theorem E1 certified touch_only == true
                    // Commit 2b: keep cross-mesh coplanar pairs legacy.
                    tmpHits.Clear();
                    trees[mp].Query(boxes[mw][localIdx[wi]], tmpHits);
                    List<int> trisPAll = MeshTriangles[mp];
                    for (int i = 0; i < tmpHits.Count; ++i) {
                        int ti = trisPAll[tmpHits[i]];
                        if (proxyOfTri[ti] != pid)
                            continue;
                        if (mp < mw)
                            pairs.Add(((long)ti << 32) | (uint)wi);
                        else
                            pairs.Add(((long)wi << 32) | (uint)ti);
                    }
                    return;
                }

                // Non-coplanar Proxy vs Leaf: N-B5 exact needed[wi] for non-certified wi, then deduplicate walk per (wi, mp, pc.PlaneIdx).
                if (is_certified_tri(wi) == false && neededExtra[wi] == false) {
                    AxisAlignedBox3d boxW = boxes[mw][localIdx[wi]];
                    if (any_in_proxy_needed(mp, pid, wi, in boxW, sameMesh, trees[mp], proxyOfTri, tmpHits))
                        neededExtra[wi] = true;
                }
                var tpKey = new TriPlaneKey(wi, mp, pc.PlaneIdx);
                if (walkTriPlaneSet.Add(tpKey))
                    walkTriPlane.Add(tpKey);
            }

            // Same-mesh proxy pairs
            var selfBoxPairs = new List<Index2i>();
            var queryHits = new List<int>();
            for (int m = 0; m < nM; ++m) {
                int count = proxyBoxes[m].Count;
                if (count < 2)
                    continue;
                if (SelfJoin) {
                    List<Index2i> tasks = proxyTrees[m].SelfPairTasks(SelfJoinTasks);
                    for (int t = 0; t < tasks.Count; ++t) {
                        selfBoxPairs.Clear();
                        proxyTrees[m].SelfPairs(tasks[t], selfBoxPairs);
                        for (int i = 0; i < selfBoxPairs.Count; ++i) {
                            Index2i bp = selfBoxPairs[i];
                            int la = bp.a < bp.b ? bp.a : bp.b;
                            int lb = bp.a < bp.b ? bp.b : bp.a;
                            handle_pair(m, leaf_of(m, la), m, leaf_of(m, lb));
                        }
                    }
                } else {
                    for (int ka = 0; ka < count; ++ka) {
                        queryHits.Clear();
                        proxyTrees[m].Query(proxyBoxes[m][ka], queryHits);
                        for (int i = 0; i < queryHits.Count; ++i) {
                            int kb = queryHits[i];
                            if (kb <= ka)
                                continue;
                            handle_pair(m, leaf_of(m, ka), m, leaf_of(m, kb));
                        }
                    }
                }
            }

            // Cross-mesh proxy pairs (ma < mb)
            var meshTree = new TriangleBoxTree(meshBoxes);
            var near = new List<int>();
            for (int ma = 0; ma < nM; ++ma) {
                if (proxyBoxes[ma].Count == 0)
                    continue;
                near.Clear();
                meshTree.Query(meshBoxes[ma], near);
                for (int ni = 0; ni < near.Count; ++ni) {
                    int mb = near[ni];
                    if (mb <= ma || proxyBoxes[mb].Count == 0)
                        continue;
                    List<AxisAlignedBox3d> boxesA = proxyBoxes[ma];
                    TriangleBoxTree treeB = proxyTrees[mb];
                    for (int ka = 0; ka < boxesA.Count; ++ka) {
                        int idA = leaf_of(ma, ka);
                        queryHits.Clear();
                        treeB.Query(boxesA[ka], queryHits);
                        for (int j = 0; j < queryHits.Count; ++j)
                            handle_pair(ma, idA, mb, leaf_of(mb, queryHits[j]));
                    }
                }
            }

            // Execute deduplicated non-coplanar walks: (W, ma, planeIdx)
            var extraPts = new List<Index2i>();
            int extraInter = 0;
            for (int i = 0; i < walkTriPlane.Count; ++i) {
                TriPlaneKey k = walkTriPlane[i];
                int wi = k.Tri, ma = k.Mesh, pIdx = k.Plane;
                InputTriangle W = Triangles[wi];
                bool sameMesh = W.Mesh == ma;
                CoplanarPlaneRef pr = planeRefs[pIdx];
                InputTriangle refT = pr.RefTri;
                Vector3d r0 = input_vertex(refT, 0), r1 = input_vertex(refT, 1), r2 = input_vertex(refT, 2);
                int[] sW = {
                    ExactPredicates.Orient3d(r0, r1, r2, input_vertex(W, 0)),
                    ExactPredicates.Orient3d(r0, r1, r2, input_vertex(W, 1)),
                    ExactPredicates.Orient3d(r0, r1, r2, input_vertex(W, 2))
                };
                if ((sW[0] > 0 && sW[1] > 0 && sW[2] > 0) || (sW[0] < 0 && sW[1] < 0 && sW[2] < 0))
                    continue;
                List<int> pts = plane_points(W, sW, 4 * pr.RefTriIndex);
                int pa = pts[0], pb = pts.Count > 1 ? pts[pts.Count - 1] : pa;
                AxisAlignedBox3d boxW = boxes[W.Mesh][localIdx[wi]];
                CoplanarWalkResult res = planeIndex[ma, pIdx].WalkSegment(pa, pb, in boxW);

                IReadOnlyList<int> vis = res.Visited;
                for (int j = 0; j < vis.Count; ++j) {
                    int ti = vis[j];
                    if (isProxied[ti] == false)
                        continue;
                    if (sameMesh) {
                        if (touch_only(Triangles[ti], W))
                            continue;
                        int lo = ti < wi ? ti : wi, hi = ti < wi ? wi : ti;
                        pairs.Add(((long)lo << 32) | (uint)hi);
                        self++;
                    } else {
                        pairs.Add(ma < W.Mesh ? (((long)ti << 32) | (uint)wi) : (((long)wi << 32) | (uint)ti));
                    }
                }

                IReadOnlyList<CoplanarWalkVertexEvent> vevs = res.VertexEvents;
                for (int j = 0; j < vevs.Count; ++j) {
                    CoplanarWalkVertexEvent ev = vevs[j];
                    int nCornerOnly = ev.DegreeProxied - ev.VisitedProxied;
                    if (nCornerOnly <= 0)
                        continue;
                    int v = ev.Vertex;
                    bool isCornerOfW = has_corner(W, v);
                    if (sameMesh) {
                        if (isCornerOfW == false) {
                            self += nCornerOnly;
                            extraInter += nCornerOnly;
                            extraPts.Add(new Index2i(wi, v));
                        }
                    } else {
                        extraInter += nCornerOnly;
                        if (isCornerOfW == false)
                            extraPts.Add(new Index2i(wi, v));
                    }
                }
            }

            // Execute deduplicated non-coplanar proxy-proxy walks: (ma, planeA, mb, planeB)
            var activeA = new List<int>(8);
            var activeB = new List<int>(8);
            for (int i = 0; i < walkPlanePlane.Count; ++i) {
                PlanePlaneTask task = walkPlanePlane[i];
                int ma = task.Key.MeshA, pAIdx = task.Key.PlaneA, mb = task.Key.MeshB, pBIdx = task.Key.PlaneB;
                bool sameMesh = ma == mb;
                CoplanarPlaneRef prA = planeRefs[pAIdx], prB = planeRefs[pBIdx];
                Plane pA = prA.RefTri.P, pB = prB.RefTri.P;
                var d = new Direction(pA.B * pB.C - pA.C * pB.B, pA.C * pB.A - pA.A * pB.C, pA.A * pB.B - pA.B * pB.A);
                if (d.X.IsZero && d.Y.IsZero && d.Z.IsZero)
                    continue;
                int segA, segB;
                if (clip_line_to_box(in pA, in pB, in d, in task.QueryBox, out segA, out segB) == false)
                    continue;

                CoplanarWalkResult resA = planeIndex[ma, pAIdx].WalkSegment(segA, segB, in task.QueryBox);
                CoplanarWalkResult resB = planeIndex[mb, pBIdx].WalkSegment(segA, segB, in task.QueryBox);
                if ((resA.Visited.Count == 0 && resA.VertexEvents.Count == 0)
                    || (resB.Visited.Count == 0 && resB.VertexEvents.Count == 0))
                    continue;

                var evList = new List<LineSweepEvent>(resA.Visited.Count * 2 + resB.Visited.Count * 2 + resA.VertexEvents.Count + resB.VertexEvents.Count);
                InputTriangle refA = prA.RefTri, refB = prB.RefTri;
                Vector3d a0 = input_vertex(refA, 0), a1 = input_vertex(refA, 1), a2 = input_vertex(refA, 2);
                Vector3d b0 = input_vertex(refB, 0), b1 = input_vertex(refB, 1), b2 = input_vertex(refB, 2);

                for (int j = 0; j < resA.Visited.Count; ++j) {
                    int ti = resA.Visited[j];
                    if (isProxied[ti] == false)
                        continue;
                    InputTriangle T = Triangles[ti];
                    int[] sT = {
                        ExactPredicates.Orient3d(b0, b1, b2, input_vertex(T, 0)),
                        ExactPredicates.Orient3d(b0, b1, b2, input_vertex(T, 1)),
                        ExactPredicates.Orient3d(b0, b1, b2, input_vertex(T, 2))
                    };
                    List<int> pts = plane_points(T, sT, 4 * prB.RefTriIndex);
                    int lo, hi;
                    min_max(pts, in d, out lo, out hi);
                    evList.Add(new LineSweepEvent { PointId = lo, Kind = 0, Index = ti });
                    evList.Add(new LineSweepEvent { PointId = hi, Kind = 4, Index = ti });
                }
                for (int j = 0; j < resB.Visited.Count; ++j) {
                    int ui = resB.Visited[j];
                    if (isProxied[ui] == false)
                        continue;
                    InputTriangle U = Triangles[ui];
                    int[] sU = {
                        ExactPredicates.Orient3d(a0, a1, a2, input_vertex(U, 0)),
                        ExactPredicates.Orient3d(a0, a1, a2, input_vertex(U, 1)),
                        ExactPredicates.Orient3d(a0, a1, a2, input_vertex(U, 2))
                    };
                    List<int> pts = plane_points(U, sU, 4 * prA.RefTriIndex);
                    int lo, hi;
                    min_max(pts, in d, out lo, out hi);
                    evList.Add(new LineSweepEvent { PointId = lo, Kind = 1, Index = ui });
                    evList.Add(new LineSweepEvent { PointId = hi, Kind = 5, Index = ui });
                }
                for (int j = 0; j < resA.VertexEvents.Count; ++j) {
                    CoplanarWalkVertexEvent ev = resA.VertexEvents[j];
                    int cA = ev.DegreeProxied - ev.VisitedProxied;
                    if (cA > 0)
                        evList.Add(new LineSweepEvent { PointId = ev.Vertex, Kind = 2, Index = cA });
                }
                for (int j = 0; j < resB.VertexEvents.Count; ++j) {
                    CoplanarWalkVertexEvent ev = resB.VertexEvents[j];
                    int cB = ev.DegreeProxied - ev.VisitedProxied;
                    if (cB > 0)
                        evList.Add(new LineSweepEvent { PointId = ev.Vertex, Kind = 3, Index = cB });
                }

                if (evList.Count < 2)
                    continue;
                LineSweepEvent[] evArr = evList.ToArray();
                merge_sort_line_events(evArr, new LineSweepEvent[evArr.Length], 0, evArr.Length, in d);

                activeA.Clear();
                activeB.Clear();
                int lastPointA = -1, lastCountA = 0;

                for (int j = 0; j < evArr.Length; ++j) {
                    LineSweepEvent ev = evArr[j];
                    switch (ev.Kind) {
                        case 0: {
                            int ti = ev.Index;
                            for (int b = 0; b < activeB.Count; ++b) {
                                int ui = activeB[b];
                                if (sameMesh) {
                                    if (touch_only(Triangles[ti], Triangles[ui]))
                                        continue;
                                    int lo = ti < ui ? ti : ui, hi = ti < ui ? ui : ti;
                                    pairs.Add(((long)lo << 32) | (uint)hi);
                                    self++;
                                } else {
                                    pairs.Add(((long)ti << 32) | (uint)ui);
                                }
                            }
                            activeA.Add(ti);
                            break;
                        }
                        case 1: {
                            int ui = ev.Index;
                            for (int a = 0; a < activeA.Count; ++a) {
                                int ti = activeA[a];
                                if (sameMesh) {
                                    if (touch_only(Triangles[ti], Triangles[ui]))
                                        continue;
                                    int lo = ti < ui ? ti : ui, hi = ti < ui ? ui : ti;
                                    pairs.Add(((long)lo << 32) | (uint)hi);
                                    self++;
                                } else {
                                    pairs.Add(((long)ti << 32) | (uint)ui);
                                }
                            }
                            activeB.Add(ui);
                            break;
                        }
                        case 2: {
                            int vA = ev.PointId, cA = ev.Index;
                            lastPointA = vA;
                            lastCountA = cA;
                            for (int b = 0; b < activeB.Count; ++b) {
                                int ui = activeB[b];
                                bool isCornerOfU = has_corner(Triangles[ui], vA);
                                if (sameMesh) {
                                    if (isCornerOfU == false) {
                                        self += cA;
                                        extraInter += cA;
                                        extraPts.Add(new Index2i(ui, vA));
                                    }
                                } else {
                                    extraInter += cA;
                                    if (isCornerOfU == false)
                                        extraPts.Add(new Index2i(ui, vA));
                                }
                            }
                            break;
                        }
                        case 3: {
                            int vB = ev.PointId, cB = ev.Index;
                            for (int a = 0; a < activeA.Count; ++a) {
                                int ti = activeA[a];
                                bool isCornerOfT = has_corner(Triangles[ti], vB);
                                if (sameMesh) {
                                    if (isCornerOfT == false) {
                                        self += cB;
                                        extraInter += cB;
                                        extraPts.Add(new Index2i(ti, vB));
                                    }
                                } else {
                                    extraInter += cB;
                                    if (isCornerOfT == false)
                                        extraPts.Add(new Index2i(ti, vB));
                                }
                            }
                            if (lastCountA > 0 && compare_along(in d, lastPointA, vB) == 0 && sameMesh == false)
                                extraInter += lastCountA * cB;
                            break;
                        }
                        case 4:
                            activeA.Remove(ev.Index);
                            break;
                        case 5:
                            activeB.Remove(ev.Index);
                            break;
                    }
                }
            }

            selfCount = self;
            extraNeeded = neededExtra;
            extraPoints = extraPts.Count > 0 ? extraPts : null;
            extraIntersecting = extraInter;
            return true;
        }
    }
}
