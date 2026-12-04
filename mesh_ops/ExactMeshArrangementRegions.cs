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

        sealed class PlaneMeshEntry
        {
            public int Mesh;
            public List<int> Tris;
            public bool Embedded;
            public CoplanarRegionIndex Index;
            public AxisAlignedBox3d Box;
        }

        sealed class ActivePlaneState
        {
            public int LowestTri;
            public CoplanarPlaneRef Ref;
            public PlaneMeshEntry[] Entries;
            public List<int> Cuts;
        }

        sealed class LinearCoplanarState
        {
            public int[] CompParent;
            public bool[] TriCertified;
            public int[] LocalIdx;
            public List<AxisAlignedBox3d>[] Boxes;
            public ActivePlaneState[] ActivePlanes;
        }

        sealed class ActivePlaneLookup
        {
            public int[] CertifiedMeshes;
            public CoplanarTrapMap[] CertifiedMaps;
            public CoplanarEmbeddingResult[] CertifiedEmbs;
            public AxisAlignedBox3d[] CertifiedGridBoxes;
            public int[] CertifiedGridIndices;
            public TriangleBoxTree CertifiedGridTree;
            public int[] CertifiedFallback;
            public int[] NonEmbTris;
            public TriangleBoxTree NonEmbGridTree;
            public int[] NonEmbFallback;
        }

        sealed class ActiveCoplanarData
        {
            public int[] TriActivePlane; // -1 if not on an active Stage 5 plane; else index into Planes
            public ActivePlaneLookup[] Planes;
        }

        ActiveCoplanarData activeCoplanar;

        /// <summary>True if the last Compute() activated Stage 5 Passes 2A-2C on at least one coplanar plane.</summary>
        internal bool HasActiveCoplanarPlanes { get { return activeCoplanar != null; } }

        /// <summary>Number of active Stage 5 coplanar planes in the last Compute() (diagnostic for tests).</summary>
        internal int ActiveCoplanarPlaneCount { get { return activeCoplanar == null ? 0 : activeCoplanar.Planes.Length; } }

        internal bool IsOnActiveCoplanarPlane(int ti)
        {
            ActiveCoplanarData d = activeCoplanar;
            return d != null && d.TriActivePlane[ti] >= 0;
        }

        void locate_certified_partner(ActivePlaneLookup pl, int ci, int srcMesh, int centroidPointId, List<int> partners)
        {
            if (pl.CertifiedMeshes[ci] == srcMesh)
                return;
            TrapLocation loc = pl.CertifiedMaps[ci].Locate(this, centroidPointId);
            switch (loc.Kind) {
                case TrapLocationKind.Interior:
                    partners.Add(loc.Triangle);
                    break;
                case TrapLocationKind.Edge:
                    if (loc.TriA >= 0) partners.Add(loc.TriA);
                    if (loc.TriB >= 0) partners.Add(loc.TriB);
                    break;
                case TrapLocationKind.Vertex: {
                    IReadOnlyList<VertexWedge> fan = pl.CertifiedEmbs[ci].VertexFan(loc.VertexId);
                    for (int k = 0; k < fan.Count; ++k)
                        partners.Add(fan[k].TriIndex);
                    break;
                }
            }
        }

        // Thread-safe (read-only on TrapMap + [ThreadStatic] TriangleBoxTree.Query): appends candidate coplanar
        // partner triangle indices from other meshes on sourceTi's active Stage 5 plane (caller deduplicates & confirms).
        internal void QueryActiveCoplanarPartners(
            int sourceTi,
            int centroidPointId,
            double gx0, double gy0, double gz0,
            double gx1, double gy1, double gz1,
            List<int> partners)
        {
            ActiveCoplanarData d = activeCoplanar;
            int ap = d.TriActivePlane[sourceTi];
            ActivePlaneLookup pl = d.Planes[ap];
            int srcMesh = triMesh[sourceTi];

            bool validBox = double.IsNaN(gx0) == false && double.IsInfinity(gx0) == false
                && double.IsNaN(gy0) == false && double.IsInfinity(gy0) == false
                && double.IsNaN(gz0) == false && double.IsInfinity(gz0) == false
                && double.IsNaN(gx1) == false && double.IsInfinity(gx1) == false
                && double.IsNaN(gy1) == false && double.IsInfinity(gy1) == false
                && double.IsNaN(gz1) == false && double.IsInfinity(gz1) == false;
            AxisAlignedBox3d qbox = validBox
                ? new AxisAlignedBox3d(new Vector3d(gx0, gy0, gz0), new Vector3d(gx1, gy1, gz1))
                : AxisAlignedBox3d.Empty;
            List<int> hits = null;

            int[] cMeshes = pl.CertifiedMeshes;
            if (cMeshes.Length > 0) {
                if (validBox) {
                    if (pl.CertifiedGridTree != null) {
                        hits = new List<int>();
                        pl.CertifiedGridTree.Query(qbox, hits);
                        int[] cIdx = pl.CertifiedGridIndices;
                        for (int i = 0; i < hits.Count; ++i)
                            locate_certified_partner(pl, cIdx[hits[i]], srcMesh, centroidPointId, partners);
                    } else if (pl.CertifiedGridIndices != null) {
                        int[] cIdx = pl.CertifiedGridIndices;
                        AxisAlignedBox3d[] cBoxes = pl.CertifiedGridBoxes;
                        for (int i = 0; i < cIdx.Length; ++i) {
                            if (boxes_overlap_3d(in cBoxes[i], in qbox))
                                locate_certified_partner(pl, cIdx[i], srcMesh, centroidPointId, partners);
                        }
                    }
                    if (pl.CertifiedFallback != null) {
                        int[] cFb = pl.CertifiedFallback;
                        for (int i = 0; i < cFb.Length; ++i)
                            locate_certified_partner(pl, cFb[i], srcMesh, centroidPointId, partners);
                    }
                } else {
                    for (int i = 0; i < cMeshes.Length; ++i)
                        locate_certified_partner(pl, i, srcMesh, centroidPointId, partners);
                }
            }

            if (pl.NonEmbGridTree != null) {
                if (validBox) {
                    if (hits == null) hits = new List<int>();
                    else hits.Clear();
                    pl.NonEmbGridTree.Query(qbox, hits);
                    int[] ntris = pl.NonEmbTris;
                    for (int i = 0; i < hits.Count; ++i) {
                        int ui = ntris[hits[i]];
                        if (triMesh[ui] != srcMesh)
                            partners.Add(ui);
                    }
                } else {
                    int[] ntris = pl.NonEmbTris;
                    for (int i = 0; i < ntris.Length; ++i)
                        if (triMesh[ntris[i]] != srcMesh)
                            partners.Add(ntris[i]);
                }
            }
            if (pl.NonEmbFallback != null) {
                int[] fb = pl.NonEmbFallback;
                for (int i = 0; i < fb.Length; ++i)
                    if (triMesh[fb[i]] != srcMesh)
                        partners.Add(fb[i]);
            }
        }

        bool find_intersections_linear(
            List<AxisAlignedBox3d>[] boxes,
            TriangleBoxTree[] trees,
            List<long> pairs,
            out int selfCount,
            out bool[] extraNeeded,
            out List<Index2i> extraPoints,
            out int extraIntersecting,
            out LinearCoplanarState state)
        {
            selfCount = 0;
            extraNeeded = null;
            extraPoints = null;
            extraIntersecting = 0;
            state = null;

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

            static PlaneMeshEntry find_plane_mesh(List<PlaneMeshEntry> entries, int mesh)
            {
                int lo = 0, hi = entries.Count - 1;
                while (lo <= hi) {
                    int mid = lo + ((hi - lo) >> 1);
                    int cm = entries[mid].Mesh;
                    if (cm == mesh) return entries[mid];
                    if (cm < mesh) lo = mid + 1;
                    else hi = mid - 1;
                }
                return null;
            }

            var triPlane = new int[nT];
            var planeEntries = new List<PlaneMeshEntry>[nP];
            var planeLowestTri = new int[nP];
            for (int p = 0; p < nP; ++p) planeLowestTri[p] = int.MaxValue;
            var localIdx = new int[nT];
            var meshActiveTris = new int[nM];
            var meshBoxes = new List<AxisAlignedBox3d>(nM);

            for (int m = 0; m < nM; ++m) {
                List<int> mtris = MeshTriangles[m];
                int activeCnt = 0;
                for (int k = 0; k < mtris.Count; ++k) {
                    int ti = mtris[k];
                    localIdx[ti] = k;
                    if (triDegenerate[ti] || Culled[ti]) {
                        triPlane[ti] = -1;
                        continue;
                    }
                    activeCnt++;
                    int r = compParent[ti];
                    int p = compPlane[r];
                    triPlane[ti] = p;
                    if (p < 0)
                        continue;
                    if (ti < planeLowestTri[p])
                        planeLowestTri[p] = ti;
                    List<PlaneMeshEntry> entries = planeEntries[p];
                    if (entries == null)
                        planeEntries[p] = entries = new List<PlaneMeshEntry>(2);
                    PlaneMeshEntry entry;
                    if (entries.Count > 0 && entries[entries.Count - 1].Mesh == m) {
                        entry = entries[entries.Count - 1];
                    } else {
                        entry = new PlaneMeshEntry { Mesh = m, Tris = new List<int>() };
                        entries.Add(entry);
                    }
                    entry.Tris.Add(ti);
                }
                meshActiveTris[m] = activeCnt;
                AxisAlignedBox3d mb = AxisAlignedBox3d.Empty;
                for (int k = 0; k < boxes[m].Count; ++k)
                    mb.Contain(boxes[m][k]);
                meshBoxes.Add(mb);
            }

            var planeRefs = new CoplanarPlaneRef[nP];
            for (int p = 0; p < nP; ++p)
                planeRefs[p] = CoplanarPlaneRef.FromTriangle(this, planeLowestTri[p]);

            var meshTree = new TriangleBoxTree(meshBoxes);
            var near = new List<int>();
            var meshHasNeighbor = new bool[nM];
            for (int m = 0; m < nM; ++m) {
                if (boxes[m].Count == 0)
                    continue;
                near.Clear();
                meshTree.Query(meshBoxes[m], near);
                for (int ni = 0; ni < near.Count; ++ni) {
                    if (near[ni] != m) {
                        meshHasNeighbor[m] = true;
                        break;
                    }
                }
            }

            // Step 4: Theorem E1 + CoplanarRegionIndex for EVERY populated (m, p) on a candidate plane (all component sizes >= 1, B2).
            var isProxied = new bool[nT];
            var triCertified = new bool[nT];
            var proxyOfTri = new int[nT];
            for (int ti = 0; ti < nT; ++ti) proxyOfTri[ti] = -1;
            var meshIsolatedCertified = new bool[nM];
            bool anyCertified = false;
            var proxies = new List<ProxyComponent>();
            var meshProxies = new List<int>[nM];

            for (int p = 0; p < nP; ++p) {
                List<PlaneMeshEntry> entries = planeEntries[p];
                if (entries == null)
                    continue;
                for (int ei = 0; ei < entries.Count; ++ei) {
                    PlaneMeshEntry entry = entries[ei];
                    int m = entry.Mesh;
                    List<int> tris = entry.Tris;
                    AxisAlignedBox3d pbox = AxisAlignedBox3d.Empty;
                    for (int i = 0; i < tris.Count; ++i)
                        pbox.Contain(boxes[m][localIdx[tris[i]]]);
                    entry.Box = pbox;

                    CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(this, planeRefs[p], tris, PreserveTriangleGroups);
                    if (emb.IsEmbedded == false)
                        continue;

                    // An isolated single-plane mesh alone on plane p with a certified planar embedding has zero
                    // self-intersections (Theorem E1), zero triangles off plane p, zero overlapping other meshes,
                    // and plane p can never become active -> no 2D index or proxy needed.
                    if (entries.Count == 1 && meshHasNeighbor[m] == false && tris.Count == meshActiveTris[m]) {
                        entry.Embedded = true;
                        for (int i = 0; i < tris.Count; ++i)
                            triCertified[tris[i]] = true;
                        meshIsolatedCertified[m] = true;
                        anyCertified = true;
                        continue;
                    }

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
                    entry.Embedded = true;
                    entry.Index = idx;
                    anyCertified = true;
                    for (int i = 0; i < tris.Count; ++i)
                        triCertified[tris[i]] = true;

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
                            if (meshProxies[m] == null)
                                meshProxies[m] = new List<int>(4);
                            meshProxies[m].Add(pid);
                        }
                        ProxyComponent pc = proxies[pid];
                        pc.Triangles.Add(ti);
                        pc.Box.Contain(boxes[m][localIdx[ti]]);
                        proxyOfTri[ti] = pid;
                    }
                }
            }

            if (proxies.Count == 0 && anyCertified == false)
                return false;

            // Step 5: Region-Proxy 3D BVH per mesh (reuses Trees[m] when mesh m has no proxies; skips isolated certified sheets).
            var proxyTrees = new TriangleBoxTree[nM];
            var proxyBoxes = new List<AxisAlignedBox3d>[nM];
            var proxyLeafId = new int[nM][]; // >= 0: triangle index ti; < 0: ~proxyId

            for (int m = 0; m < nM; ++m) {
                if (meshIsolatedCertified[m])
                    continue;
                List<int> mp = meshProxies[m];
                if (mp == null || mp.Count == 0) {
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

            // Step 6: Proxy pair search (Commit 3: mark active coplanar planes & skip O(n^2) coplanar proxy pairs;
            // deduplicate non-coplanar walks and record non-coplanar cuts on every candidate plane).
            var neededExtra = new bool[nT];
            var planeActive = new bool[nP];
            var activePlaneCuts = new List<int>[nP];
            var activePlaneCutSets = new HashSet<int>[nP];
            var walkTriPlane = new List<TriPlaneKey>();
            var walkTriPlaneSet = new HashSet<TriPlaneKey>();
            var walkPlanePlane = new List<PlanePlaneTask>();
            var walkPlanePlaneMap = new Dictionary<PlanePlaneKey, int>();
            var tmpHits = new List<int>();
            int self = 0;

            void record_cut(int pIdx, int wi)
            {
                if (pIdx < 0)
                    return;
                HashSet<int> set = activePlaneCutSets[pIdx];
                if (set == null) {
                    activePlaneCutSets[pIdx] = set = new HashSet<int>();
                    activePlaneCuts[pIdx] = new List<int>();
                }
                if (set.Add(wi))
                    activePlaneCuts[pIdx].Add(wi);
            }

            int leaf_of(int m, int idx)
            {
                int[] ids = proxyLeafId[m];
                return ids == null ? MeshTriangles[m][idx] : ids[idx];
            }

            void handle_pair(int ma, int idA, int mb, int idB)
            {
                bool sameMesh = ma == mb;
                if (idA >= 0 && idB >= 0) {
                    // Leaf vs Leaf
                    if (triDegenerate[idA] || Culled[idA] || triDegenerate[idB] || Culled[idB])
                        return;
                    int pa = triPlane[idA], pb = triPlane[idB];
                    if (sameMesh) {
                        if (pa >= 0 && pa == pb && triCertified[idA])
                            return; // Theorem E1 certified: touch_only == true
                        if (touch_only(Triangles[idA], Triangles[idB]))
                            return;
                        int lo = idA < idB ? idA : idB, hi = idA < idB ? idB : idA;
                        pairs.Add(((long)lo << 32) | (uint)hi);
                        self++;
                        if (pa != pb) {
                            if (pa >= 0) record_cut(pa, idB);
                            if (pb >= 0) record_cut(pb, idA);
                        }
                    } else {
                        if (separated(Triangles[idA], Triangles[idB]))
                            return;
                        pairs.Add(((long)idA << 32) | (uint)idB);
                        if (pa != pb) {
                            if (pa >= 0) record_cut(pa, idB);
                            if (pb >= 0) record_cut(pb, idA);
                        }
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
                        // Commit 3: mark plane active and skip O(n^2) cross-mesh coplanar pairs (Passes 2A-2C + coplanar_stack).
                        planeActive[cA.PlaneIdx] = true;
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
                    // Commit 3: mark plane active, skip O(n) coplanar pairs, and preserve exact needed[wi] for S_nonemb(Pi).
                    planeActive[pc.PlaneIdx] = true;
                    if (triCertified[wi] == false && neededExtra[wi] == false) {
                        AxisAlignedBox3d boxW = boxes[mw][localIdx[wi]];
                        if (any_in_proxy_needed(mp, pid, wi, in boxW, false, trees[mp], proxyOfTri, tmpHits))
                            neededExtra[wi] = true;
                    }
                    return;
                }

                // Non-coplanar Proxy vs Leaf: N-B5 exact needed[wi] for non-certified wi, then deduplicate walk per (wi, mp, pc.PlaneIdx).
                if (triCertified[wi] == false && neededExtra[wi] == false) {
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
                if (proxyBoxes[m] == null)
                    continue;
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
            for (int ma = 0; ma < nM; ++ma) {
                if (proxyBoxes[ma] == null || proxyBoxes[ma].Count == 0)
                    continue;
                near.Clear();
                meshTree.Query(meshBoxes[ma], near);
                for (int ni = 0; ni < near.Count; ++ni) {
                    int mb = near[ni];
                    if (mb <= ma || proxyBoxes[mb] == null || proxyBoxes[mb].Count == 0)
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
            var walkScratchA = new CoplanarWalkScratch();
            var walkScratchB = new CoplanarWalkScratch();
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
                find_plane_mesh(planeEntries[pIdx], ma).Index.WalkSegmentInto(pa, pb, in boxW, walkScratchA, needVertexEvents: true);

                int wPlane = triPlane[wi];
                bool anyHitOnPlane = false;
                List<int> vis = walkScratchA.VisitedList;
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
                        anyHitOnPlane = true;
                        if (wPlane >= 0) record_cut(wPlane, ti);
                    } else {
                        pairs.Add(ma < W.Mesh ? (((long)ti << 32) | (uint)wi) : (((long)wi << 32) | (uint)ti));
                        anyHitOnPlane = true;
                        if (wPlane >= 0) record_cut(wPlane, ti);
                    }
                }
                if (anyHitOnPlane)
                    record_cut(pIdx, wi);

                List<CoplanarWalkVertexEvent> vevs = walkScratchA.Events;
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
                            record_cut(pIdx, wi);
                        }
                    } else {
                        extraInter += nCornerOnly;
                        if (isCornerOfW == false)
                            extraPts.Add(new Index2i(wi, v));
                        record_cut(pIdx, wi);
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

                find_plane_mesh(planeEntries[pAIdx], ma).Index.WalkSegmentInto(segA, segB, in task.QueryBox, walkScratchA, needVertexEvents: true);
                find_plane_mesh(planeEntries[pBIdx], mb).Index.WalkSegmentInto(segA, segB, in task.QueryBox, walkScratchB, needVertexEvents: true);
                List<int> visA = walkScratchA.VisitedList, visB = walkScratchB.VisitedList;
                List<CoplanarWalkVertexEvent> evA = walkScratchA.Events, evB = walkScratchB.Events;
                if ((visA.Count == 0 && evA.Count == 0)
                    || (visB.Count == 0 && evB.Count == 0))
                    continue;

                var evList = new List<LineSweepEvent>(visA.Count * 2 + visB.Count * 2 + evA.Count + evB.Count);
                InputTriangle refA = prA.RefTri, refB = prB.RefTri;
                Vector3d a0 = input_vertex(refA, 0), a1 = input_vertex(refA, 1), a2 = input_vertex(refA, 2);
                Vector3d b0 = input_vertex(refB, 0), b1 = input_vertex(refB, 1), b2 = input_vertex(refB, 2);

                for (int j = 0; j < visA.Count; ++j) {
                    int ti = visA[j];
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
                for (int j = 0; j < visB.Count; ++j) {
                    int ui = visB[j];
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
                for (int j = 0; j < evA.Count; ++j) {
                    CoplanarWalkVertexEvent ev = evA[j];
                    int cA = ev.DegreeProxied - ev.VisitedProxied;
                    if (cA > 0)
                        evList.Add(new LineSweepEvent { PointId = ev.Vertex, Kind = 2, Index = cA });
                }
                for (int j = 0; j < evB.Count; ++j) {
                    CoplanarWalkVertexEvent ev = evB[j];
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
                                record_cut(pAIdx, ui);
                                record_cut(pBIdx, ti);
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
                                record_cut(pAIdx, ui);
                                record_cut(pBIdx, ti);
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
                                        record_cut(pAIdx, ui);
                                    }
                                } else {
                                    extraInter += cA;
                                    if (isCornerOfU == false)
                                        extraPts.Add(new Index2i(ui, vA));
                                    record_cut(pAIdx, ui);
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
                                        record_cut(pBIdx, ti);
                                    }
                                } else {
                                    extraInter += cB;
                                    if (isCornerOfT == false)
                                        extraPts.Add(new Index2i(ti, vB));
                                    record_cut(pBIdx, ti);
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

            int activePlaneCount = 0;
            for (int p = 0; p < nP; ++p)
                if (planeActive[p]) activePlaneCount++;

            if (activePlaneCount > 0) {
                var activePlanes = new ActivePlaneState[activePlaneCount];
                int ap = 0;
                for (int p = 0; p < nP; ++p) {
                    if (planeActive[p] == false)
                        continue;
                    activePlanes[ap++] = new ActivePlaneState {
                        LowestTri = planeLowestTri[p],
                        Ref = planeRefs[p],
                        Entries = planeEntries[p].ToArray(),
                        Cuts = activePlaneCuts[p]
                    };
                }
                state = new LinearCoplanarState {
                    CompParent = compParent,
                    TriCertified = triCertified,
                    LocalIdx = localIdx,
                    Boxes = boxes,
                    ActivePlanes = activePlanes
                };
            }

            selfCount = self;
            extraNeeded = neededExtra;
            extraPoints = extraPts.Count > 0 ? extraPts : null;
            extraIntersecting = extraInter;
            return true;
        }

        // Unify planeRep for every triangle on an active coplanar plane so CanonicalPlane keys match across layers.
        void apply_active_plane_reps(LinearCoplanarState st, int[] rep)
        {
            ActivePlaneState[] planes = st.ActivePlanes;
            for (int ap = 0; ap < planes.Length; ++ap) {
                ActivePlaneState ps = planes[ap];
                int lo = ps.LowestTri;
                PlaneMeshEntry[] entries = ps.Entries;
                for (int ei = 0; ei < entries.Length; ++ei) {
                    List<int> tris = entries[ei].Tris;
                    for (int i = 0; i < tris.Count; ++i)
                        rep[tris[i]] = lo;
                }
            }
        }

        // Populate exact RegionOf, regionClipped = true, and flatMask for every certified (m, p) on an active plane.
        void apply_certified_regions(LinearCoplanarState st)
        {
            ActivePlaneState[] planes = st.ActivePlanes;
            for (int ap = 0; ap < planes.Length; ++ap) {
                PlaneMeshEntry[] entries = planes[ap].Entries;
                for (int ei = 0; ei < entries.Length; ++ei) {
                    PlaneMeshEntry entry = entries[ei];
                    if (entry.Embedded == false)
                        continue;
                    List<int> tris = entry.Tris;
                    CoplanarEmbeddingResult emb = entry.Index.Embedding;
                    var edgeFlatByKey = new Dictionary<long, bool>(emb.Edges.Count * 2, EdgeKeyComparer.Instance);
                    for (int e = 0; e < emb.Edges.Count; ++e) {
                        CoplanarEdge ce = emb.Edges[e];
                        edgeFlatByKey[EdgeKey(ce.P, ce.Q)] = ce.IsFlat;
                    }
                    for (int i = 0; i < tris.Count; ++i) {
                        int ti = tris[i];
                        int r = st.CompParent[ti];
                        RegionOf[ti] = r;
                        regionClipped[r] = true;
                        byte mask = 0;
                        Index3i c = triCorners[ti];
                        for (int k = 0; k < 3; ++k) {
                            if (edgeFlatByKey[EdgeKey(c[k], c[(k + 1) % 3])])
                                mask |= (byte)(1 << k);
                        }
                        flatMask[ti] = mask;
                    }
                }
            }
        }

        // ---- Stage 5 Commit 3: Step 8 Passes 2A, 2B, 2C and ActiveCoplanarData ----

        struct RealCoplanarSeg
        {
            public int P, Q;
            public int Line;
            public int OwnerTri;
            public int OwnerMesh;
            public bool IsNonCoplanar;
            public AxisAlignedBox3d Box;
        }

        struct SegCarrier
        {
            public int Tri;
            public int P, Q;
        }

        static AxisAlignedBox3d edge_input_box(InputTriangle t, int k)
        {
            Vector3d a = k == 0 ? t.V0 : (k == 1 ? t.V1 : t.V2);
            Vector3d b = k == 0 ? t.V1 : (k == 1 ? t.V2 : t.V0);
            return new AxisAlignedBox3d(
                new Vector3d(linear_min_d(a.x, b.x), linear_min_d(a.y, b.y), linear_min_d(a.z, b.z)),
                new Vector3d(linear_max_d(a.x, b.x), linear_max_d(a.y, b.y), linear_max_d(a.z, b.z)));
        }

        static bool boxes_overlap_3d(in AxisAlignedBox3d a, in AxisAlignedBox3d b)
        {
            return a.Min.x <= b.Max.x && b.Min.x <= a.Max.x
                && a.Min.y <= b.Max.y && b.Min.y <= a.Max.y
                && a.Min.z <= b.Max.z && b.Min.z <= a.Max.z;
        }

        internal static void MergeSortInts(List<int> a, int[] buf, int lo, int hi)
        {
            if (hi - lo <= 1)
                return;
            int mid = lo + ((hi - lo) >> 1);
            MergeSortInts(a, buf, lo, mid);
            MergeSortInts(a, buf, mid, hi);
            int i = lo, j = mid, k = lo;
            while (i < mid && j < hi) {
                if (a[i] <= a[j]) buf[k++] = a[i++];
                else buf[k++] = a[j++];
            }
            while (i < mid) buf[k++] = a[i++];
            while (j < hi) buf[k++] = a[j++];
            for (int p = lo; p < hi; ++p) a[p] = buf[p];
        }

        void merge_sort_points_along(int[] pts, int[] buf, int lo, int hi, in Direction d)
        {
            if (hi - lo <= 1)
                return;
            int mid = lo + ((hi - lo) >> 1);
            merge_sort_points_along(pts, buf, lo, mid, in d);
            merge_sort_points_along(pts, buf, mid, hi, in d);
            int i = lo, j = mid, k = lo;
            while (i < mid && j < hi) {
                int c = compare_along(in d, pts[i], pts[j]);
                if (c < 0 || (c == 0 && pts[i] <= pts[j]))
                    buf[k++] = pts[i++];
                else
                    buf[k++] = pts[j++];
            }
            while (i < mid) buf[k++] = pts[i++];
            while (j < hi) buf[k++] = pts[j++];
            for (int p = lo; p < hi; ++p) pts[p] = buf[p];
        }

        // Exact closed-triangle clip of segment [p, q] (on line) into triangle t (identical geometry to clip_into).
        bool clip_segment_to_tri(InputTriangle t, int p, int q, int line, bool isNonCoplanar, out int lo, out int hi, out bool isSeg)
        {
            lo = -1; hi = -1; isSeg = false;
            var cands = new List<int>(4);
            if (inside(t, p)) cands.Add(p);
            if (inside(t, q)) cands.Add(q);
            Direction d = line_direction(t, PlaneOf(line));
            for (int k = 0; k < 3; ++k) {
                int ci = t.Corners[k], cj = t.Corners[(k + 1) % 3];
                int o1 = Orient(t, p, q, ci), o2 = Orient(t, p, q, cj);
                if (o1 == 0 && between(in d, p, q, ci))
                    cands.Add(ci);
                if (o1 * o2 < 0) {
                    int o3 = Orient(t, ci, cj, p), o4 = Orient(t, ci, cj, q);
                    if (o3 * o4 < 0) {
                        cands.Add(isNonCoplanar
                            ? EdgePlanePointImplicit(ci, cj, line)
                            : SegmentsPointImplicit(p, q, ci, cj, t.Axis));
                    }
                }
            }
            if (cands.Count == 0)
                return false;
            min_max(cands, in d, out lo, out hi);
            isSeg = compare_along(in d, lo, hi) != 0;
            return true;
        }

        static bool axis_bounds_finite(double lo, double hi)
        {
            double s = lo + hi;
            return double.IsNaN(lo) == false && double.IsInfinity(lo) == false
                && double.IsNaN(hi) == false && double.IsInfinity(hi) == false
                && double.IsNaN(s) == false && double.IsInfinity(s) == false;
        }

        bool tri_grid_box(InputTriangle t, out AxisAlignedBox3d gbox)
        {
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, z0 = double.PositiveInfinity;
            double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity, z1 = double.NegativeInfinity;
            Index3i c = t.Corners;
            for (int k = 0; k < 3; ++k) {
                int id = c[k];
                Vector3d v = Approx(id);
                double e = ApproxError(id), lo, hi;
                ExactMeshBoolean.widened(v.x, e, out lo, out hi); x0 = linear_min_d(x0, lo); x1 = linear_max_d(x1, hi);
                ExactMeshBoolean.widened(v.y, e, out lo, out hi); y0 = linear_min_d(y0, lo); y1 = linear_max_d(y1, hi);
                ExactMeshBoolean.widened(v.z, e, out lo, out hi); z0 = linear_min_d(z0, lo); z1 = linear_max_d(z1, hi);
            }
            gbox = new AxisAlignedBox3d(new Vector3d(x0, y0, z0), new Vector3d(x1, y1, z1));
            return axis_bounds_finite(x0, x1) && axis_bounds_finite(y0, y1) && axis_bounds_finite(z0, z1);
        }

        // Defensive widening via ExactMeshBoolean.widened matches piece_box/tri_grid_box (input triangle corners
        // have ApproxError == 0, so an unwidened mutant on these corners is benign).
        bool tris_grid_box(List<int> tris, out AxisAlignedBox3d gbox)
        {
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, z0 = double.PositiveInfinity;
            double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity, z1 = double.NegativeInfinity;
            for (int i = 0; i < tris.Count; ++i) {
                Index3i c = triCorners[tris[i]];
                for (int k = 0; k < 3; ++k) {
                    int id = c[k];
                    Vector3d v = Approx(id);
                    double e = ApproxError(id), lo, hi;
                    ExactMeshBoolean.widened(v.x, e, out lo, out hi); x0 = linear_min_d(x0, lo); x1 = linear_max_d(x1, hi);
                    ExactMeshBoolean.widened(v.y, e, out lo, out hi); y0 = linear_min_d(y0, lo); y1 = linear_max_d(y1, hi);
                    ExactMeshBoolean.widened(v.z, e, out lo, out hi); z0 = linear_min_d(z0, lo); z1 = linear_max_d(z1, hi);
                }
            }
            gbox = new AxisAlignedBox3d(new Vector3d(x0, y0, z0), new Vector3d(x1, y1, z1));
            return axis_bounds_finite(x0, x1) && axis_bounds_finite(y0, y1) && axis_bounds_finite(z0, z1);
        }

        void run_active_coplanar_passes(LinearCoplanarState st)
        {
            int nT = Triangles.Count;
            var triActivePlane = new int[nT];
            for (int ti = 0; ti < nT; ++ti) triActivePlane[ti] = -1;
            ActivePlaneState[] activePlanes = st.ActivePlanes;
            var lookups = new ActivePlaneLookup[activePlanes.Length];
            var tmpHits = new List<int>();
            var certHits = new List<int>();
            int[] certHitsBuf = null;

            for (int apIdx = 0; apIdx < activePlanes.Length; ++apIdx) {
                ActivePlaneState ps = activePlanes[apIdx];
                CoplanarPlaneRef pr = ps.Ref;
                PlaneMeshEntry[] entries = ps.Entries;

                // Partition meshes on active plane into certified vs non-embedded (S_nonemb(p)).
                var certEntries = new List<PlaneMeshEntry>();
                var certMeshes = new List<int>();
                var certMaps = new List<CoplanarTrapMap>();
                var certEmbs = new List<CoplanarEmbeddingResult>();
                var certInputBoxes = new List<AxisAlignedBox3d>();
                var certGridBoxes = new List<AxisAlignedBox3d>();
                var certGridIndices = new List<int>();
                var certFallback = new List<int>();
                var nonEmbTris = new List<int>();
                var nonEmbInputBoxes = new List<AxisAlignedBox3d>();
                var nonEmbGridTris = new List<int>();
                var nonEmbGridBoxes = new List<AxisAlignedBox3d>();
                var nonEmbFallback = new List<int>();

                for (int ei = 0; ei < entries.Length; ++ei) {
                    PlaneMeshEntry entry = entries[ei];
                    int m = entry.Mesh;
                    List<int> tris = entry.Tris;
                    for (int i = 0; i < tris.Count; ++i)
                        triActivePlane[tris[i]] = apIdx;
                    if (entry.Embedded) {
                        int ci = certEntries.Count;
                        CoplanarRegionIndex idx = entry.Index;
                        certEntries.Add(entry);
                        certMeshes.Add(m);
                        certMaps.Add(idx.TrapMap);
                        certEmbs.Add(idx.Embedding);
                        certInputBoxes.Add(entry.Box);
                        AxisAlignedBox3d cgbox;
                        if (tris_grid_box(tris, out cgbox)) {
                            certGridBoxes.Add(cgbox);
                            certGridIndices.Add(ci);
                        } else {
                            certFallback.Add(ci);
                        }
                    } else {
                        for (int i = 0; i < tris.Count; ++i) {
                            int ti = tris[i];
                            nonEmbTris.Add(ti);
                            nonEmbInputBoxes.Add(st.Boxes[m][st.LocalIdx[ti]]);
                            AxisAlignedBox3d gbox;
                            if (tri_grid_box(Triangles[ti], out gbox)) {
                                nonEmbGridTris.Add(ti);
                                nonEmbGridBoxes.Add(gbox);
                            } else {
                                nonEmbFallback.Add(ti);
                            }
                        }
                    }
                }

                TriangleBoxTree certInputTree = certEntries.Count > 8 ? new TriangleBoxTree(certInputBoxes) : null;
                TriangleBoxTree certGridTree = certGridBoxes.Count > 8 ? new TriangleBoxTree(certGridBoxes) : null;
                TriangleBoxTree nonEmbInputTree = nonEmbTris.Count > 0 ? new TriangleBoxTree(nonEmbInputBoxes) : null;
                TriangleBoxTree nonEmbGridTree = nonEmbGridTris.Count > 0 ? new TriangleBoxTree(nonEmbGridBoxes) : null;
                lookups[apIdx] = new ActivePlaneLookup {
                    CertifiedMeshes = certMeshes.ToArray(),
                    CertifiedMaps = certMaps.ToArray(),
                    CertifiedEmbs = certEmbs.ToArray(),
                    CertifiedGridBoxes = certGridBoxes.Count > 0 ? certGridBoxes.ToArray() : null,
                    CertifiedGridIndices = certGridIndices.Count > 0 ? certGridIndices.ToArray() : null,
                    CertifiedGridTree = certGridTree,
                    CertifiedFallback = certFallback.Count > 0 ? certFallback.ToArray() : null,
                    NonEmbTris = nonEmbGridTris.ToArray(),
                    NonEmbGridTree = nonEmbGridTree,
                    NonEmbFallback = nonEmbFallback.Count > 0 ? nonEmbFallback.ToArray() : null
                };

                // Build B(p): per-owner-side real segments (non-flat sides of certified E(m,p), real sides of S_nonemb(p),
                // and deduplicated non-coplanar cuts W ∩ Pi including same-mesh self-cuts).
                var realSegs = new List<RealCoplanarSeg>();

                for (int ci = 0; ci < certEntries.Count; ++ci) {
                    PlaneMeshEntry entry = certEntries[ci];
                    int m = entry.Mesh;
                    List<int> tris = entry.Tris;
                    for (int i = 0; i < tris.Count; ++i) {
                        int ti = tris[i];
                        byte fm = flatMask[ti];
                        InputTriangle T = Triangles[ti];
                        Index3i c = T.Corners;
                        for (int k = 0; k < 3; ++k) {
                            if ((fm & (1 << k)) != 0)
                                continue; // flat edge: NEVER enters B(p) (B2)
                            realSegs.Add(new RealCoplanarSeg {
                                P = c[k], Q = c[(k + 1) % 3],
                                Line = 4 * ti + 1 + k,
                                OwnerTri = ti, OwnerMesh = m,
                                IsNonCoplanar = false,
                                Box = edge_input_box(T, k)
                            });
                        }
                    }
                }

                for (int i = 0; i < nonEmbTris.Count; ++i) {
                    int ui = nonEmbTris[i];
                    bool embSub = regionClipped[RegionOf[ui]];
                    byte fm = flatMask[ui];
                    InputTriangle U = Triangles[ui];
                    Index3i c = U.Corners;
                    int mu = triMesh[ui];
                    for (int k = 0; k < 3; ++k) {
                        if (embSub && (fm & (1 << k)) != 0)
                            continue;
                        realSegs.Add(new RealCoplanarSeg {
                            P = c[k], Q = c[(k + 1) % 3],
                            Line = 4 * ui + 1 + k,
                            OwnerTri = ui, OwnerMesh = mu,
                            IsNonCoplanar = false,
                            Box = edge_input_box(U, k)
                        });
                    }
                }

                List<int> cutList = ps.Cuts;
                if (cutList != null && cutList.Count > 0) {
                    if (cutList.Count > 1)
                        MergeSortInts(cutList, new int[cutList.Count], 0, cutList.Count);
                    InputTriangle refT = pr.RefTri;
                    Vector3d r0 = input_vertex(refT, 0), r1 = input_vertex(refT, 1), r2 = input_vertex(refT, 2);
                    for (int i = 0; i < cutList.Count; ++i) {
                        int wi = cutList[i];
                        InputTriangle W = Triangles[wi];
                        int[] sW = {
                            ExactPredicates.Orient3d(r0, r1, r2, input_vertex(W, 0)),
                            ExactPredicates.Orient3d(r0, r1, r2, input_vertex(W, 1)),
                            ExactPredicates.Orient3d(r0, r1, r2, input_vertex(W, 2))
                        };
                        if ((sW[0] > 0 && sW[1] > 0 && sW[2] > 0) || (sW[0] < 0 && sW[1] < 0 && sW[2] < 0))
                            continue;
                        if (sW[0] == 0 && sW[1] == 0 && sW[2] == 0)
                            continue;
                        List<int> pts = plane_points(W, sW, 4 * pr.RefTriIndex);
                        int pa = pts[0], pb = pts.Count > 1 ? pts[pts.Count - 1] : pa;
                        if (pr.LexCompare(this, pa, pb) == 0)
                            continue; // single-point non-coplanar touch already handled in Step 6
                        realSegs.Add(new RealCoplanarSeg {
                            P = pa, Q = pb,
                            Line = 4 * wi,
                            OwnerTri = wi, OwnerMesh = W.Mesh,
                            IsNonCoplanar = true,
                            Box = st.Boxes[W.Mesh][st.LocalIdx[wi]]
                        });
                    }
                }

                // Pass 2A + Pass 2B: walk each s in B(p), clip into other layers, collect splitPoints[s], distribute to all carriers.
                var splitPts = new List<int>(16);
                var carriers = new List<SegCarrier>(16);
                var passWalkScratch = new CoplanarWalkScratch();

                void walk_cert_entry(in RealCoplanarSeg seg, int ci)
                {
                    PlaneMeshEntry entry = certEntries[ci];
                    int m = entry.Mesh;
                    if (seg.IsNonCoplanar == false && m == seg.OwnerMesh)
                        return;
                    entry.Index.WalkSegmentInto(seg.P, seg.Q, in seg.Box, passWalkScratch, needVertexEvents: false);
                    List<int> vis = passWalkScratch.VisitedList;
                    for (int j = 0; j < vis.Count; ++j) {
                        int ti = vis[j];
                        InputTriangle T = Triangles[ti];
                        if (seg.IsNonCoplanar == false) {
                            if (PreDecideCoplanar && meets_only_at_shared(T, Triangles[seg.OwnerTri]))
                                continue;
                            int lo, hi; bool isSeg;
                            if (clip_segment_to_tri(T, seg.P, seg.Q, seg.Line, false, out lo, out hi, out isSeg) == false)
                                continue;
                            splitPts.Add(lo);
                            if (isSeg) {
                                splitPts.Add(hi);
                                T.AddSegment(new Segment(lo, hi, seg.Line));
                                carriers.Add(new SegCarrier { Tri = ti, P = lo, Q = hi });
                            } else {
                                T.AddPoint(lo);
                            }
                        } else {
                            bool sameMesh = m == seg.OwnerMesh;
                            if (sameMesh && touch_only(T, Triangles[seg.OwnerTri]))
                                continue;
                            int lo, hi; bool isSeg;
                            if (clip_segment_to_tri(T, seg.P, seg.Q, seg.Line, true, out lo, out hi, out isSeg) == false)
                                continue;
                            splitPts.Add(lo);
                            if (isSeg) {
                                splitPts.Add(hi);
                                carriers.Add(new SegCarrier { Tri = ti, P = lo, Q = hi });
                            }
                        }
                    }
                }

                for (int si = 0; si < realSegs.Count; ++si) {
                    RealCoplanarSeg s = realSegs[si];
                    splitPts.Clear();
                    carriers.Clear();

                    // N-S3: register owner coplanar triangle as carrier so it receives split points from other layers' flat edges.
                    if (s.IsNonCoplanar == false)
                        carriers.Add(new SegCarrier { Tri = s.OwnerTri, P = s.P, Q = s.Q });

                    // Walk s across every certified E(m, p) whose box meets s.Box (including m == OwnerMesh for non-coplanar cuts, B4).
                    if (certInputTree != null) {
                        certHits.Clear();
                        certInputTree.Query(s.Box, certHits);
                        if (certHits.Count > 1) {
                            if (certHitsBuf == null || certHitsBuf.Length < certHits.Count)
                                certHitsBuf = new int[certHits.Count];
                            MergeSortInts(certHits, certHitsBuf, 0, certHits.Count);
                        }
                        for (int h = 0; h < certHits.Count; ++h)
                            walk_cert_entry(in s, certHits[h]);
                    } else {
                        for (int ci = 0; ci < certEntries.Count; ++ci) {
                            if (boxes_overlap_3d(in certEntries[ci].Box, in s.Box))
                                walk_cert_entry(in s, ci);
                        }
                    }

                    // Against S_nonemb(p): clip coplanar sides from certified meshes into S_nonemb(p), and collect carriers/splitPts.
                    if (nonEmbInputTree != null) {
                        tmpHits.Clear();
                        nonEmbInputTree.Query(s.Box, tmpHits);
                        bool ownerCertified = s.IsNonCoplanar == false && st.TriCertified[s.OwnerTri];
                        for (int j = 0; j < tmpHits.Count; ++j) {
                            int ui = nonEmbTris[tmpHits[j]];
                            if (ui == s.OwnerTri)
                                continue;
                            InputTriangle U = Triangles[ui];
                            if (s.IsNonCoplanar == false) {
                                if (triMesh[ui] == s.OwnerMesh) {
                                    if (touch_only(U, Triangles[s.OwnerTri]))
                                        continue;
                                } else if (PreDecideCoplanar && meets_only_at_shared(U, Triangles[s.OwnerTri])) {
                                    continue;
                                }
                                int lo, hi; bool isSeg;
                                if (clip_segment_to_tri(U, s.P, s.Q, s.Line, false, out lo, out hi, out isSeg) == false)
                                    continue;
                                splitPts.Add(lo);
                                if (isSeg) {
                                    splitPts.Add(hi);
                                    if (ownerCertified)
                                        U.AddSegment(new Segment(lo, hi, s.Line));
                                    carriers.Add(new SegCarrier { Tri = ui, P = lo, Q = hi });
                                } else if (ownerCertified) {
                                    U.AddPoint(lo);
                                }
                            } else {
                                if (triMesh[ui] == s.OwnerMesh && touch_only(U, Triangles[s.OwnerTri]))
                                    continue;
                                int lo, hi; bool isSeg;
                                if (clip_segment_to_tri(U, s.P, s.Q, s.Line, true, out lo, out hi, out isSeg) == false)
                                    continue;
                                splitPts.Add(lo);
                                if (isSeg) {
                                    splitPts.Add(hi);
                                    carriers.Add(new SegCarrier { Tri = ui, P = lo, Q = hi });
                                }
                            }
                        }
                    }

                    // Pass 2B: sort & deduplicate splitPts along s's direction d, and distribute to all carriers of s.
                    if (splitPts.Count == 0 || carriers.Count == 0)
                        continue;
                    ExactPoint3 ep = Exact(s.P), eq = Exact(s.Q);
                    var ds = new Direction(
                        eq.X * ep.W - ep.X * eq.W,
                        eq.Y * ep.W - ep.Y * eq.W,
                        eq.Z * ep.W - ep.Z * eq.W);
                    int nSp = splitPts.Count;
                    var spArr = new int[nSp];
                    for (int j = 0; j < nSp; ++j) spArr[j] = splitPts[j];
                    if (nSp > 1)
                        merge_sort_points_along(spArr, new int[nSp], 0, nSp, in ds);
                    int uCount = 1;
                    for (int j = 1; j < nSp; ++j) {
                        if (compare_along(in ds, spArr[uCount - 1], spArr[j]) != 0)
                            spArr[uCount++] = spArr[j];
                    }
                    for (int j = 0; j < carriers.Count; ++j) {
                        SegCarrier c = carriers[j];
                        int cLo = c.P, cHi = c.Q;
                        if (compare_along(in ds, cLo, cHi) > 0) {
                            int tmp = cLo; cLo = cHi; cHi = tmp;
                        }
                        int loIdx = 0, hiIdx = uCount;
                        while (loIdx < hiIdx) {
                            int mid = loIdx + ((hiIdx - loIdx) >> 1);
                            if (compare_along(in ds, spArr[mid], cLo) < 0)
                                loIdx = mid + 1;
                            else
                                hiIdx = mid;
                        }
                        InputTriangle ct = Triangles[c.Tri];
                        while (loIdx < uCount && compare_along(in ds, spArr[loIdx], cHi) <= 0) {
                            ct.AddPoint(spArr[loIdx]);
                            loIdx++;
                        }
                    }
                }

                // Pass 2C: interior-vertex flat-edge touch pass (exact match to clip_into line 2899).
                // For every interior vertex v of an embedded mesh/sub-region on p, locate v in every other certified
                // TrapMap and every embedded S_nonemb sub-region; if v lies in the open interior of a flat edge, add v.
                bool is_shared_flat_edge(int ta, int tb)
                {
                    byte fma = flatMask[ta];
                    if (fma == 0)
                        return false;
                    Index3i ca = triCorners[ta];
                    Index3i cb = triCorners[tb];
                    for (int k = 0; k < 3; ++k) {
                        if ((fma & (1 << k)) == 0)
                            continue;
                        int ea = ca[k], eb = ca[(k + 1) % 3];
                        bool hasA = ea == cb.a || ea == cb.b || ea == cb.c;
                        bool hasB = eb == cb.a || eb == cb.b || eb == cb.c;
                        if (hasA && hasB)
                            return true;
                    }
                    return false;
                }

                void locate_vertex_in_cert(int v, int mB, in AxisAlignedBox3d vBox)
                {
                    if (certInputTree != null) {
                        certHits.Clear();
                        certInputTree.Query(vBox, certHits);
                        if (certHits.Count > 1) {
                            if (certHitsBuf == null || certHitsBuf.Length < certHits.Count)
                                certHitsBuf = new int[certHits.Count];
                            MergeSortInts(certHits, certHitsBuf, 0, certHits.Count);
                        }
                        for (int h = 0; h < certHits.Count; ++h) {
                            int ca = certHits[h];
                            if (certMeshes[ca] == mB)
                                continue;
                            TrapLocation loc = certMaps[ca].Locate(this, v);
                            if (loc.Kind == TrapLocationKind.Edge && loc.TriA >= 0 && loc.TriB >= 0 && is_shared_flat_edge(loc.TriA, loc.TriB)) {
                                Triangles[loc.TriA].AddPoint(v);
                                Triangles[loc.TriB].AddPoint(v);
                            }
                        }
                    } else {
                        for (int ca = 0; ca < certEntries.Count; ++ca) {
                            if (certMeshes[ca] == mB)
                                continue;
                            if (boxes_overlap_3d(in certEntries[ca].Box, in vBox) == false)
                                continue;
                            TrapLocation loc = certMaps[ca].Locate(this, v);
                            if (loc.Kind == TrapLocationKind.Edge && loc.TriA >= 0 && loc.TriB >= 0 && is_shared_flat_edge(loc.TriA, loc.TriB)) {
                                Triangles[loc.TriA].AddPoint(v);
                                Triangles[loc.TriB].AddPoint(v);
                            }
                        }
                    }
                }

                var vertList = new List<int>();
                for (int ci = 0; ci < certEntries.Count; ++ci) {
                    int mB = certMeshes[ci];
                    CoplanarEmbeddingResult embB = certEmbs[ci];
                    var nonFlatVerts = new HashSet<int>();
                    var allVerts = new HashSet<int>();
                    vertList.Clear();
                    for (int e = 0; e < embB.Edges.Count; ++e) {
                        CoplanarEdge ce = embB.Edges[e];
                        if (allVerts.Add(ce.P)) vertList.Add(ce.P);
                        if (allVerts.Add(ce.Q)) vertList.Add(ce.Q);
                        if (ce.IsFlat == false) {
                            nonFlatVerts.Add(ce.P);
                            nonFlatVerts.Add(ce.Q);
                        }
                    }
                    for (int vi = 0; vi < vertList.Count; ++vi) {
                        int v = vertList[vi];
                        if (nonFlatVerts.Contains(v))
                            continue; // boundary/non-flat vertex is already an endpoint of a segment in B(p)
                        Vector3d vp = inputCoords[v];
                        var vBox = new AxisAlignedBox3d(vp, vp);
                        locate_vertex_in_cert(v, mB, in vBox);
                        if (nonEmbInputTree != null) {
                            tmpHits.Clear();
                            nonEmbInputTree.Query(vBox, tmpHits);
                            for (int j = 0; j < tmpHits.Count; ++j) {
                                int ui = nonEmbTris[tmpHits[j]];
                                if (triMesh[ui] == mB || regionClipped[RegionOf[ui]] == false)
                                    continue;
                                byte fm = flatMask[ui];
                                if (fm == 0)
                                    continue;
                                InputTriangle U = Triangles[ui];
                                Index3i uc = U.Corners;
                                for (int k = 0; k < 3; ++k) {
                                    if ((fm & (1 << k)) == 0)
                                        continue;
                                    int a = uc[k], b = uc[(k + 1) % 3];
                                    if (v != a && v != b && Orient(U, a, b, v) == 0) {
                                        Direction de = line_direction(U, PlaneOf(4 * ui + 1 + k));
                                        if (between(in de, a, b, v))
                                            U.AddPoint(v);
                                    }
                                }
                            }
                        }
                    }
                }

                // Symmetrically, interior vertices of regionClipped == true sub-regions inside S_nonemb(p) against certified TrapMaps.
                if (nonEmbTris.Count > 0 && certEntries.Count > 0) {
                    var nonEmbMeshes = new HashSet<int>();
                    var nonEmbMeshList = new List<int>();
                    for (int i = 0; i < nonEmbTris.Count; ++i) {
                        int mB = triMesh[nonEmbTris[i]];
                        if (nonEmbMeshes.Add(mB))
                            nonEmbMeshList.Add(mB);
                    }
                    for (int mi = 0; mi < nonEmbMeshList.Count; ++mi) {
                        int mB = nonEmbMeshList[mi];
                        var nonFlatVerts = new HashSet<int>();
                        var allVerts = new HashSet<int>();
                        vertList.Clear();
                        for (int i = 0; i < nonEmbTris.Count; ++i) {
                            int ui = nonEmbTris[i];
                            if (triMesh[ui] != mB)
                                continue;
                            bool embSub = regionClipped[RegionOf[ui]];
                            byte fm = flatMask[ui];
                            Index3i uc = triCorners[ui];
                            for (int k = 0; k < 3; ++k) {
                                int a = uc[k], b = uc[(k + 1) % 3];
                                if (allVerts.Add(a)) vertList.Add(a);
                                if (embSub == false || (fm & (1 << k)) == 0) {
                                    nonFlatVerts.Add(a);
                                    nonFlatVerts.Add(b);
                                }
                            }
                        }
                        for (int vi = 0; vi < vertList.Count; ++vi) {
                            int v = vertList[vi];
                            if (nonFlatVerts.Contains(v))
                                continue;
                            Vector3d vp = inputCoords[v];
                            var vBox = new AxisAlignedBox3d(vp, vp);
                            locate_vertex_in_cert(v, mB, in vBox);
                        }
                    }
                }
            }

            if (lookups.Length > 0) {
                activeCoplanar = new ActiveCoplanarData {
                    TriActivePlane = triActivePlane,
                    Planes = lookups
                };
            }
        }
    }
}
