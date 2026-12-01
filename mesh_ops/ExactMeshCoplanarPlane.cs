using System;
using System.Collections.Generic;
using System.Numerics;

namespace g3
{
    // Stage 5 (4B-1) Commit 1 (docs/design/COPLANAR_REGION_CLIPPING.md section 10, #1630):
    // Standalone exact 2D helpers on a coplanar plane:
    //   1. CoplanarPlaneRef: one canonical 2D projection and orientation reference per exact plane
    //      (consistent even when triangles on the plane have opposite 3D normals).
    //   2. ExactMeshCoplanarPlane.CertifyEmbedding: Theorem E1 exact O(n log n) sufficient planar
    //      embedding certificate (conditions 0-4) plus O(log deg(v)) vertex angular-fan search.
    //   3. CoplanarTrapMap: deterministic Seidel (1991) / de Berg et al. Ch. 6 trapezoidal map with
    //      symbolic lexicographic shear (<_lex via ExactMeshArrangement.compare_along) and a
    //      deterministic SplitMix64 depth guard with seed rebuilds.
    //
    // Every geometric decision calls an existing exact predicate (ExactPredicates.Orient3d,
    // ExactMeshArrangement.Orient / compare_along / ComparePoints).
    // Zero new error bounds, zero float, zero FMA, zero parallel loops, zero public API.

    /// <summary>
    /// Canonical 2D projection and orientation reference for one exact plane Pi, derived from one
    /// non-degenerate reference triangle on Pi. All 2D orientations and lexicographic comparisons on Pi
    /// use this single reference so opposite-normal faces on Pi share one consistent 2D frame.
    /// </summary>
    internal readonly struct CoplanarPlaneRef
    {
        public readonly ExactMeshArrangement.InputTriangle RefTri;
        public readonly int RefTriIndex;
        public readonly int Axis;
        public readonly int Sign;
        public readonly int CoordI;
        public readonly int CoordJ;
        public readonly ExactMeshArrangement.Direction DirU;
        public readonly ExactMeshArrangement.Direction DirV;

        CoplanarPlaneRef(ExactMeshArrangement.InputTriangle refTri, int refTriIndex)
        {
            RefTri = refTri;
            RefTriIndex = refTriIndex;
            Axis = refTri.Axis;
            Sign = refTri.Sign;
            CoordI = (Axis + 1) % 3;
            CoordJ = (Axis + 2) % 3;
            DirU = axis_direction(CoordI);
            DirV = axis_direction(CoordJ);
        }

        public static CoplanarPlaneRef FromTriangle(ExactMeshArrangement arr, int refTriIndex)
        {
            if (arr == null)
                throw new ArgumentNullException(nameof(arr));
            if (refTriIndex < 0 || refTriIndex >= arr.Triangles.Count)
                throw new ArgumentOutOfRangeException(nameof(refTriIndex));
            ExactMeshArrangement.InputTriangle t = arr.Triangles[refTriIndex];
            if (t.Degenerate)
                throw new ArgumentException("Reference triangle must be non-degenerate.", nameof(refTriIndex));
            return new CoplanarPlaneRef(t, refTriIndex);
        }

        static ExactMeshArrangement.Direction axis_direction(int coord)
        {
            if (coord == 0) return new ExactMeshArrangement.Direction(BigInteger.One, BigInteger.Zero, BigInteger.Zero);
            if (coord == 1) return new ExactMeshArrangement.Direction(BigInteger.Zero, BigInteger.One, BigInteger.Zero);
            return new ExactMeshArrangement.Direction(BigInteger.Zero, BigInteger.Zero, BigInteger.One);
        }

        /// <summary>
        /// Exact 2D orientation sign in the canonical positively-oriented (CoordI, CoordJ) plane:
        /// +1 if (p, q, r) is CCW in (u, v), -1 if CW, 0 if collinear. Independent of RefTri's 3D normal sign.
        /// </summary>
        public int CanonicalOrient(ExactMeshArrangement arr, int p, int q, int r)
        {
            return arr.Orient(RefTri, p, q, r) * Sign;
        }

        /// <summary>
        /// Exact symbolic-shear lexicographic order &lt;_lex in (u, v): compares along DirU, breaking ties
        /// along DirV, using the existing ExactMeshArrangement.compare_along predicate (no new error bound).
        /// </summary>
        public int LexCompare(ExactMeshArrangement arr, int p, int q)
        {
            if (p == q)
                return 0;
            int cu = arr.compare_along(in DirU, p, q);
            if (cu != 0)
                return cu;
            return arr.compare_along(in DirV, p, q);
        }

        /// <summary>
        /// True iff triangle triIndex is non-degenerate and all three corners lie in RefTri's exact plane.
        /// </summary>
        public bool IsCoplanarTriangle(ExactMeshArrangement arr, int triIndex)
        {
            ExactMeshArrangement.InputTriangle t = arr.Triangles[triIndex];
            if (t.Degenerate)
                return false;
            Vector3d r0 = RefTri.V0, r1 = RefTri.V1, r2 = RefTri.V2;
            return ExactPredicates.Orient3d(r0, r1, r2, t.V0) == 0
                && ExactPredicates.Orient3d(r0, r1, r2, t.V1) == 0
                && ExactPredicates.Orient3d(r0, r1, r2, t.V2) == 0;
        }
    }

    internal enum CoplanarEmbeddingFailure
    {
        None = 0,
        DegenerateTriangle = 1,
        NotCoplanar = 2,
        NonManifoldEdge = 3,
        FoldedOrDuplicateEdge = 4,
        OverlappingWedges = 5,
        CollinearOverlapAtVertex = 6,
        InteriorVertexNotClosedCycle = 7,
        BoundaryEdgeIntersection = 8,
        CoveringDegreeExceedsOne = 9,
        DepthCapExceeded = 10
    }

    /// <summary>
    /// One undirected edge of a certified planar triangulation on Pi, oriented left-to-right under &lt;_lex
    /// (P &lt;_lex Q). AboveTri is the incident triangle on the CanonicalOrient(P, Q, *) &gt; 0 side (-1 if none),
    /// BelowTri on the &lt; 0 side (-1 if none).
    /// </summary>
    internal readonly struct CoplanarEdge
    {
        public readonly int P;
        public readonly int Q;
        public readonly int AboveTri;
        public readonly int BelowTri;
        public readonly bool IsFlat;

        public CoplanarEdge(int p, int q, int aboveTri, int belowTri, bool isFlat)
        {
            P = p;
            Q = q;
            AboveTri = aboveTri;
            BelowTri = belowTri;
            IsFlat = isFlat;
        }

        public bool IsBoundary { get { return AboveTri < 0 || BelowTri < 0; } }
    }

    /// <summary>
    /// One positively oriented open triangle wedge around a vertex v: sweeping CCW from ray (v -> StartVertex)
    /// to ray (v -> EndVertex) spans strictly less than pi and covers TriIndex.
    /// </summary>
    internal readonly struct VertexWedge
    {
        public readonly int StartVertex;
        public readonly int EndVertex;
        public readonly int TriIndex;

        public VertexWedge(int startVertex, int endVertex, int triIndex)
        {
            StartVertex = startVertex;
            EndVertex = endVertex;
            TriIndex = triIndex;
        }
    }

    internal enum RayHitKind
    {
        Outside = 0,
        Edge = 1,
        Interior = 2
    }

    internal readonly struct VertexRayHit
    {
        public readonly RayHitKind Kind;
        public readonly int TriA;
        public readonly int TriB;
        public readonly int EdgeEndpoint;

        public VertexRayHit(RayHitKind kind, int triA, int triB, int edgeEndpoint)
        {
            Kind = kind;
            TriA = triA;
            TriB = triB;
            EdgeEndpoint = edgeEndpoint;
        }
    }

    /// <summary>
    /// Result of Theorem E1 (ExactMeshCoplanarPlane.CertifyEmbedding). When IsEmbedded is true,
    /// holds the unique edges, boundary edges, and per-vertex CCW-sorted angular fans for O(log deg(v))
    /// ray location and CoplanarTrapMap construction.
    /// </summary>
    internal sealed class CoplanarEmbeddingResult
    {
        static readonly VertexWedge[] EmptyWedges = new VertexWedge[0];
        static readonly CoplanarEdge[] EmptyEdges = new CoplanarEdge[0];
        static readonly int[] EmptyInts = new int[0];

        readonly Dictionary<int, VertexWedge[]> vertexFans;

        public bool IsEmbedded { get; }
        public CoplanarEmbeddingFailure Failure { get; }
        public CoplanarPlaneRef PlaneRef { get; }
        public IReadOnlyList<CoplanarEdge> Edges { get; }
        public IReadOnlyList<int> BoundaryEdgeIndices { get; }
        public int BoundaryLoopCount { get; }

        internal CoplanarEmbeddingResult(
            bool isEmbedded,
            CoplanarEmbeddingFailure failure,
            CoplanarPlaneRef planeRef,
            IReadOnlyList<CoplanarEdge> edges,
            IReadOnlyList<int> boundaryEdgeIndices,
            int boundaryLoopCount,
            Dictionary<int, VertexWedge[]> vertexFans)
        {
            IsEmbedded = isEmbedded;
            Failure = failure;
            PlaneRef = planeRef;
            Edges = edges ?? EmptyEdges;
            BoundaryEdgeIndices = boundaryEdgeIndices ?? EmptyInts;
            BoundaryLoopCount = boundaryLoopCount;
            this.vertexFans = vertexFans;
        }

        internal static CoplanarEmbeddingResult Failed(CoplanarPlaneRef planeRef, CoplanarEmbeddingFailure failure)
        {
            return new CoplanarEmbeddingResult(false, failure, planeRef, EmptyEdges, EmptyInts, 0, null);
        }

        public IReadOnlyList<VertexWedge> VertexFan(int vertexId)
        {
            VertexWedge[] fan;
            if (vertexFans != null && vertexFans.TryGetValue(vertexId, out fan))
                return fan;
            return EmptyWedges;
        }

        /// <summary>
        /// Number of incident triangles of this certified planar subdivision at vertexId (0 if absent).
        /// Exposed for O(1) self-intersection pair accounting when a non-coplanar cut passes through a vertex (N-S1).
        /// </summary>
        public int VertexDegree(int vertexId)
        {
            VertexWedge[] fan;
            if (vertexFans != null && vertexFans.TryGetValue(vertexId, out fan))
                return fan.Length;
            return 0;
        }

        /// <summary>
        /// Exact O(log deg(v)) ray location in the sorted angular fan around vertexId toward targetPointId.
        /// Works for any point ID in arr (input or exact implicit).
        /// </summary>
        public VertexRayHit LocateRayAtVertex(ExactMeshArrangement arr, int vertexId, int targetPointId)
        {
            if (arr == null)
                throw new ArgumentNullException(nameof(arr));
            VertexWedge[] fan;
            if (vertexFans == null || vertexFans.TryGetValue(vertexId, out fan) == false || fan.Length == 0)
                return new VertexRayHit(RayHitKind.Outside, -1, -1, -1);
            if (PlaneRef.LexCompare(arr, vertexId, targetPointId) == 0)
                return new VertexRayHit(RayHitKind.Outside, -1, -1, -1);

            int k = fan.Length;
            // Binary search for the largest index i such that angle(fan[i].StartVertex) <= angle(targetPointId).
            int lo = 0, hi = k;
            while (lo < hi) {
                int mid = lo + ((hi - lo) >> 1);
                int cmp = ExactMeshCoplanarPlane.CompareRayAngle(arr, PlaneRef, vertexId, fan[mid].StartVertex, targetPointId);
                if (cmp <= 0)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            int idx = lo - 1;
            if (idx < 0)
                idx = k - 1;

            VertexWedge w = fan[idx];
            int cmpStart = ExactMeshCoplanarPlane.CompareRayAngle(arr, PlaneRef, vertexId, w.StartVertex, targetPointId);
            if (cmpStart == 0) {
                // Target ray coincides with w.StartVertex: check whether the previous wedge ends on the same ray.
                VertexWedge prev = fan[(idx + k - 1) % k];
                int triRight = (prev.EndVertex == w.StartVertex) ? prev.TriIndex : -1;
                return new VertexRayHit(RayHitKind.Edge, w.TriIndex, triRight, w.StartVertex);
            }
            int cmpEnd = ExactMeshCoplanarPlane.CompareRayAngle(arr, PlaneRef, vertexId, w.EndVertex, targetPointId);
            if (cmpEnd == 0) {
                VertexWedge next = fan[(idx + 1) % k];
                int triLeft = (next.StartVertex == w.EndVertex) ? next.TriIndex : -1;
                return new VertexRayHit(RayHitKind.Edge, triLeft, w.TriIndex, w.EndVertex);
            }
            // Target ray is strictly inside wedge w iff it is CCW from StartVertex and CW from EndVertex.
            if (PlaneRef.CanonicalOrient(arr, vertexId, w.StartVertex, targetPointId) > 0
                && PlaneRef.CanonicalOrient(arr, vertexId, w.EndVertex, targetPointId) < 0)
                return new VertexRayHit(RayHitKind.Interior, w.TriIndex, -1, -1);

            return new VertexRayHit(RayHitKind.Outside, -1, -1, -1);
        }
    }

    /// <summary>
    /// Exact Theorem E1 planar-embedding certificate and supporting 2D geometric utilities.
    /// </summary>
    internal static class ExactMeshCoplanarPlane
    {
        struct EdgeBuildRecord
        {
            public int A;
            public int B;
            public int Tri0;
            public int Third0;
            public bool Dir0IsAtoB;
            public int Tri1;
            public int Third1;
            public bool Dir1IsAtoB;
            public int Count;
        }

        struct DirectedBoundaryEdge
        {
            public int From;
            public int To;
            public int EdgeIndex;
        }

        struct Box2
        {
            public double MinU, MaxU, MinV, MaxV;
            public int Item;

            public bool Overlaps(in Box2 other)
            {
                return MaxU >= other.MinU && other.MaxU >= MinU
                    && MaxV >= other.MinV && other.MaxV >= MinV;
            }
        }

        sealed class BoxTree2
        {
            struct Node
            {
                public double MinU, MaxU, MinV, MaxV;
                public int Left;   // >= 0: left child node; < 0: leaf start = -(Left + 1)
                public int Right;  // >= 0: right child node; if leaf: leaf count
            }

            readonly Box2[] items;
            readonly Node[] nodes;
            readonly int root;

            public BoxTree2(Box2[] boxes)
            {
                items = boxes;
                if (boxes.Length == 0) {
                    nodes = new Node[0];
                    root = -1;
                    return;
                }
                var nodeList = new List<Node>(Math.Max(1, boxes.Length / 2));
                root = build(nodeList, 0, boxes.Length);
                nodes = nodeList.ToArray();
            }

            int build(List<Node> nodeList, int start, int count)
            {
                double minU = items[start].MinU, maxU = items[start].MaxU;
                double minV = items[start].MinV, maxV = items[start].MaxV;
                for (int i = start + 1; i < start + count; ++i) {
                    if (items[i].MinU < minU) minU = items[i].MinU;
                    if (items[i].MaxU > maxU) maxU = items[i].MaxU;
                    if (items[i].MinV < minV) minV = items[i].MinV;
                    if (items[i].MaxV > maxV) maxV = items[i].MaxV;
                }
                int nodeIdx = nodeList.Count;
                if (count <= 8) {
                    nodeList.Add(new Node {
                        MinU = minU, MaxU = maxU, MinV = minV, MaxV = maxV,
                        Left = -(start + 1), Right = count
                    });
                    return nodeIdx;
                }
                double spanU = maxU - minU;
                double spanV = maxV - minV;
                bool splitU = spanU >= spanV;
                Array.Sort(items, start, count, splitU ? ComparerU : ComparerV);
                int half = count >> 1;
                nodeList.Add(new Node());
                int left = build(nodeList, start, half);
                int right = build(nodeList, start + half, count - half);
                nodeList[nodeIdx] = new Node {
                    MinU = minU, MaxU = maxU, MinV = minV, MaxV = maxV,
                    Left = left, Right = right
                };
                return nodeIdx;
            }

            static readonly IComparer<Box2> ComparerU = new BoxAxisComparer(true);
            static readonly IComparer<Box2> ComparerV = new BoxAxisComparer(false);

            sealed class BoxAxisComparer : IComparer<Box2>
            {
                readonly bool byU;
                public BoxAxisComparer(bool byU) { this.byU = byU; }
                public int Compare(Box2 a, Box2 b)
                {
                    double ka = byU ? (0.5 * a.MinU + 0.5 * a.MaxU) : (0.5 * a.MinV + 0.5 * a.MaxV);
                    double kb = byU ? (0.5 * b.MinU + 0.5 * b.MaxU) : (0.5 * b.MinV + 0.5 * b.MaxV);
                    int c = ka < kb ? -1 : ka > kb ? 1 : 0;
                    if (c != 0) return c;
                    return a.Item.CompareTo(b.Item);
                }
            }

            public void Query(in Box2 queryBox, List<int> hits)
            {
                hits.Clear();
                if (root < 0)
                    return;
                var stack = new int[64];
                int sp = 0;
                stack[sp++] = root;
                while (sp > 0) {
                    Node n = nodes[stack[--sp]];
                    if (n.MaxU < queryBox.MinU || queryBox.MaxU < n.MinU
                        || n.MaxV < queryBox.MinV || queryBox.MaxV < n.MinV)
                        continue;
                    if (n.Left < 0) {
                        int start = -(n.Left + 1);
                        int end = start + n.Right;
                        for (int i = start; i < end; ++i)
                            if (items[i].Overlaps(in queryBox))
                                hits.Add(items[i].Item);
                    } else {
                        if (sp + 2 > stack.Length)
                            Array.Resize(ref stack, stack.Length * 2);
                        stack[sp++] = n.Right;
                        stack[sp++] = n.Left;
                    }
                }
            }
        }

        /// <summary>
        /// Exact angular comparator of rays (v -> p) and (v -> q) in CCW order starting from the +u ray [0, 2*pi).
        /// Returns -1 if ray(v -> p) precedes ray(v -> q), +1 if it follows, 0 if collinear on the same ray.
        /// Uses only ExactMeshArrangement.compare_along and CanonicalOrient (no floating-point atan2).
        /// </summary>
        internal static int CompareRayAngle(ExactMeshArrangement arr, in CoplanarPlaneRef planeRef, int v, int p, int q)
        {
            if (p == q)
                return 0;
            int hp = ray_half(arr, in planeRef, v, p);
            int hq = ray_half(arr, in planeRef, v, q);
            if (hp != hq)
                return hp < hq ? -1 : 1;
            int o = planeRef.CanonicalOrient(arr, v, p, q);
            if (o > 0) return -1;
            if (o < 0) return 1;
            return 0;
        }

        static int ray_half(ExactMeshArrangement arr, in CoplanarPlaneRef planeRef, int v, int p)
        {
            int dv = arr.compare_along(in planeRef.DirV, p, v);
            if (dv > 0) return 0;
            if (dv < 0) return 1;
            int du = arr.compare_along(in planeRef.DirU, p, v);
            return du > 0 ? 0 : 1;
        }

        static bool same_triangle_group(ExactMeshArrangement arr, int ti0, int ti1)
        {
            ExactMeshArrangement.InputTriangle t0 = arr.Triangles[ti0];
            ExactMeshArrangement.InputTriangle t1 = arr.Triangles[ti1];
            if (t0.Mesh != t1.Mesh)
                return false;
            DMesh3 m = arr.Meshes[t0.Mesh];
            if (m.HasTriangleGroups == false)
                return true;
            return m.GetTriangleGroup(t0.Tid) == m.GetTriangleGroup(t1.Tid);
        }

        /// <summary>
        /// Theorem E1: Exact O(n log n) sufficient planar-embedding certificate for a set of triangles
        /// on plane planeRef (docs/design/COPLANAR_REGION_CLIPPING.md section 10.3).
        /// Checks conditions (0)-(4):
        ///   (0) No welded edge key shared by >= 3 triangles; 2-triangle edges have strictly opposite sides.
        ///   (1) Every interior vertex forms a single closed cycle with link winding number +1.
        ///   (2) Every boundary vertex has pairwise-disjoint open wedges (and no collinear ray overlap).
        ///   (3) Boundary edges E_bd+ are pairwise interior-disjoint and T-junction-free.
        ///   (4) Unsigned covering degree d_right(e) == 0 for every elementary right-face boundary loop of E_bd+.
        /// </summary>
        public static CoplanarEmbeddingResult CertifyEmbedding(
            ExactMeshArrangement arr,
            CoplanarPlaneRef planeRef,
            IReadOnlyList<int> triangles,
            bool preserveTriangleGroups = false)
        {
            if (arr == null)
                throw new ArgumentNullException(nameof(arr));
            if (triangles == null)
                throw new ArgumentNullException(nameof(triangles));
            if (triangles.Count == 0)
                return new CoplanarEmbeddingResult(true, CoplanarEmbeddingFailure.None, planeRef, null, null, 0, null);

            int triCount = triangles.Count;
            var edgeIndexByKey = new Dictionary<long, int>(triCount * 2);
            var edgeRecords = new List<EdgeBuildRecord>(triCount * 2);

            // Track per-vertex wedges and exact unshifted input coordinates in deterministic order
            // (never iterate Dictionary keys; never rely on grid-shifted arr.Approx which can round on mixed scales).
            var vertexIndexById = new Dictionary<int, int>(triCount);
            var vertexIds = new List<int>(triCount);
            var vertexCoords = new List<Vector3d>(triCount);
            var vertexWedgeLists = new List<List<VertexWedge>>(triCount);

            // Condition (0): validate triangles, orient positively in (u, v), count welded edge incidences.
            for (int i = 0; i < triCount; ++i) {
                int ti = triangles[i];
                ExactMeshArrangement.InputTriangle t = arr.Triangles[ti];
                if (t.Degenerate)
                    return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.DegenerateTriangle);
                if (planeRef.IsCoplanarTriangle(arr, ti) == false)
                    return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.NotCoplanar);

                Index3i raw = t.Corners;
                int orient = planeRef.CanonicalOrient(arr, raw.a, raw.b, raw.c);
                if (orient == 0)
                    return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.DegenerateTriangle);

                // Positively oriented corners (p0, p1, p2) in (u, v): CanonicalOrient(p0, p1, p2) == +1.
                int p0 = raw.a;
                int p1 = orient > 0 ? raw.b : raw.c;
                int p2 = orient > 0 ? raw.c : raw.b;
                Vector3d v0 = t.V0;
                Vector3d v1 = orient > 0 ? t.V1 : t.V2;
                Vector3d v2 = orient > 0 ? t.V2 : t.V1;

                // Record the 3 positively oriented wedges around each corner.
                add_wedge(vertexIndexById, vertexIds, vertexCoords, vertexWedgeLists, p0, v0, p1, p2, ti);
                add_wedge(vertexIndexById, vertexIds, vertexCoords, vertexWedgeLists, p1, v1, p2, p0, ti);
                add_wedge(vertexIndexById, vertexIds, vertexCoords, vertexWedgeLists, p2, v2, p0, p1, ti);

                // Record the 3 undirected welded edges (using raw 3D winding for flat-edge check).
                for (int k = 0; k < 3; ++k) {
                    int a = raw[k];
                    int b = raw[(k + 1) % 3];
                    int third = raw[(k + 2) % 3];
                    long key = ExactMeshArrangement.EdgeKey(a, b);
                    int minP = a < b ? a : b;
                    int maxP = a < b ? b : a;
                    bool dirIsMinToMax = (a == minP);

                    int recIdx;
                    if (edgeIndexByKey.TryGetValue(key, out recIdx) == false) {
                        recIdx = edgeRecords.Count;
                        edgeIndexByKey[key] = recIdx;
                        edgeRecords.Add(new EdgeBuildRecord {
                            A = minP,
                            B = maxP,
                            Tri0 = ti,
                            Third0 = third,
                            Dir0IsAtoB = dirIsMinToMax,
                            Tri1 = -1,
                            Third1 = -1,
                            Dir1IsAtoB = false,
                            Count = 1
                        });
                    } else {
                        EdgeBuildRecord rec = edgeRecords[recIdx];
                        if (rec.Count >= 2)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.NonManifoldEdge);
                        rec.Tri1 = ti;
                        rec.Third1 = third;
                        rec.Dir1IsAtoB = dirIsMinToMax;
                        rec.Count = 2;
                        edgeRecords[recIdx] = rec;
                    }
                }
            }

            // Build canonical left-to-right edges and positively oriented geometric boundary E_bd+.
            var edges = new CoplanarEdge[edgeRecords.Count];
            var boundaryEdgeIndices = new List<int>();
            var boundaryDirected = new List<DirectedBoundaryEdge>();
            var vertexHasBoundary = new bool[vertexIds.Count];

            for (int e = 0; e < edgeRecords.Count; ++e) {
                EdgeBuildRecord rec = edgeRecords[e];
                int p = planeRef.LexCompare(arr, rec.A, rec.B) < 0 ? rec.A : rec.B;
                int q = (p == rec.A) ? rec.B : rec.A;

                int o0 = planeRef.CanonicalOrient(arr, p, q, rec.Third0);
                if (o0 == 0)
                    return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.DegenerateTriangle);

                if (rec.Count == 1) {
                    int above = o0 > 0 ? rec.Tri0 : -1;
                    int below = o0 < 0 ? rec.Tri0 : -1;
                    edges[e] = new CoplanarEdge(p, q, above, below, false);
                    boundaryEdgeIndices.Add(e);
                    // Positively oriented in (u, v): interior triangle lies strictly to the LEFT of From -> To.
                    int from = o0 > 0 ? p : q;
                    int to = o0 > 0 ? q : p;
                    boundaryDirected.Add(new DirectedBoundaryEdge { From = from, To = to, EdgeIndex = e });
                    vertexHasBoundary[vertexIndexById[from]] = true;
                    vertexHasBoundary[vertexIndexById[to]] = true;
                } else {
                    int o1 = planeRef.CanonicalOrient(arr, p, q, rec.Third1);
                    if (o1 == 0)
                        return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.DegenerateTriangle);
                    // Both triangles on the same side of the shared edge => folded edge or identical-corner duplicate.
                    if ((o0 > 0 && o1 > 0) || (o0 < 0 && o1 < 0))
                        return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.FoldedOrDuplicateEdge);

                    int above = o0 > 0 ? rec.Tri0 : rec.Tri1;
                    int below = o0 < 0 ? rec.Tri0 : rec.Tri1;
                    bool consistent3d = rec.Dir0IsAtoB != rec.Dir1IsAtoB;
                    bool isFlat = consistent3d && (preserveTriangleGroups == false || same_triangle_group(arr, rec.Tri0, rec.Tri1));
                    edges[e] = new CoplanarEdge(p, q, above, below, isFlat);
                }
            }

            // Conditions (1) & (2): sort incident wedges around every vertex in exact CCW order and verify
            // strict non-overlap, no collinear ray overlap, and single-cycle winding +1 at interior vertices.
            var vertexFans = new Dictionary<int, VertexWedge[]>(vertexIds.Count);
            for (int vi = 0; vi < vertexIds.Count; ++vi) {
                int v = vertexIds[vi];
                List<VertexWedge> wList = vertexWedgeLists[vi];
                int k = wList.Count;
                VertexWedge[] fan = wList.ToArray();
                if (k > 1) {
                    Array.Sort(fan, (w1, w2) => {
                        int c = CompareRayAngle(arr, in planeRef, v, w1.StartVertex, w2.StartVertex);
                        if (c != 0) return c;
                        return w1.TriIndex.CompareTo(w2.TriIndex);
                    });

                    // Strict start-ray uniqueness (equal start rays => overlapping open wedges).
                    for (int j = 0; j < k - 1; ++j) {
                        if (CompareRayAngle(arr, in planeRef, v, fan[j].StartVertex, fan[j + 1].StartVertex) == 0)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.OverlappingWedges);
                    }

                    // For j = 0..k-2: wedge j must not wrap past 2*pi, and EndVertex must not pass StartVertex[j+1].
                    for (int j = 0; j < k - 1; ++j) {
                        if (CompareRayAngle(arr, in planeRef, v, fan[j].StartVertex, fan[j].EndVertex) >= 0)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.OverlappingWedges);
                        int gap = CompareRayAngle(arr, in planeRef, v, fan[j].EndVertex, fan[j + 1].StartVertex);
                        if (gap > 0)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.OverlappingWedges);
                        if (gap == 0 && fan[j].EndVertex != fan[j + 1].StartVertex)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.CollinearOverlapAtVertex);
                    }

                    // Last wedge k-1: if it wraps past 2*pi, its EndVertex must not pass StartVertex[0].
                    int lastSpan = CompareRayAngle(arr, in planeRef, v, fan[k - 1].StartVertex, fan[k - 1].EndVertex);
                    if (lastSpan == 0)
                        return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.OverlappingWedges);
                    if (lastSpan > 0) {
                        int wrapGap = CompareRayAngle(arr, in planeRef, v, fan[k - 1].EndVertex, fan[0].StartVertex);
                        if (wrapGap > 0)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.OverlappingWedges);
                        if (wrapGap == 0 && fan[k - 1].EndVertex != fan[0].StartVertex)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.CollinearOverlapAtVertex);
                    }
                }

                // Condition (1): an interior vertex (no incident boundary edge) must form a single closed
                // cycle around v (every wedge's EndVertex == next wedge's StartVertex, which together with
                // strict monotone start rays and single 2*pi wrap certifies winding number == +1).
                if (vertexHasBoundary[vi] == false) {
                    if (k < 3)
                        return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.InteriorVertexNotClosedCycle);
                    for (int j = 0; j < k; ++j) {
                        if (fan[j].EndVertex != fan[(j + 1) % k].StartVertex)
                            return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.InteriorVertexNotClosedCycle);
                    }
                }

                vertexFans[v] = fan;
            }

            // Condition (3): boundary edges E_bd+ are pairwise interior-disjoint and T-junction-free.
            int bdCount = boundaryDirected.Count;
            if (bdCount == 0)
                return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.CoveringDegreeExceedsOne);

            var bdBoxes = new Box2[bdCount];
            var bdBoxesForTree = new Box2[bdCount];
            int ci = planeRef.CoordI, cj = planeRef.CoordJ;
            for (int b = 0; b < bdCount; ++b) {
                Vector3d pa = vertexCoords[vertexIndexById[boundaryDirected[b].From]];
                Vector3d pb = vertexCoords[vertexIndexById[boundaryDirected[b].To]];
                double u0 = pa[ci], v0 = pa[cj];
                double u1 = pb[ci], v1 = pb[cj];
                Box2 bx = new Box2 {
                    MinU = u0 < u1 ? u0 : u1,
                    MaxU = u0 > u1 ? u0 : u1,
                    MinV = v0 < v1 ? v0 : v1,
                    MaxV = v0 > v1 ? v0 : v1,
                    Item = b
                };
                bdBoxes[b] = bx;
                bdBoxesForTree[b] = bx;
            }
            var bdTree = new BoxTree2(bdBoxesForTree);
            var hits = new List<int>();

            for (int i = 0; i < bdCount; ++i) {
                DirectedBoundaryEdge e1 = boundaryDirected[i];
                bdTree.Query(in bdBoxes[i], hits);
                for (int h = 0; h < hits.Count; ++h) {
                    int j = hits[h];
                    if (j <= i)
                        continue;
                    DirectedBoundaryEdge e2 = boundaryDirected[j];
                    if (boundary_edges_conflict(arr, in planeRef, e1.From, e1.To, e2.From, e2.To))
                        return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.BoundaryEdgeIntersection);
                }
            }

            // Condition (4) (N-S4, expected O(|E_bd+| log |E_bd+|)):
            // 4a. Trace elementary right-face boundary loops in O(|E_bd+| log deg) to verify every loop closes cleanly.
            var edgeByDirectedKey = new Dictionary<long, int>(bdCount);
            for (int b = 0; b < bdCount; ++b)
                edgeByDirectedKey[directed_key(boundaryDirected[b].From, boundaryDirected[b].To)] = b;

            var visited = new bool[bdCount];
            int loopCount = 0;
            for (int start = 0; start < bdCount; ++start) {
                if (visited[start])
                    continue;
                loopCount++;

                int cur = start;
                int steps = 0;
                while (visited[cur] == false) {
                    visited[cur] = true;
                    if (++steps > bdCount)
                        return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.CoveringDegreeExceedsOne);

                    DirectedBoundaryEdge de = boundaryDirected[cur];
                    int nextOutgoingTo = next_right_face_vertex(arr, in planeRef, de.To, vertexFans[de.To], de.From);
                    int nextEdge;
                    if (nextOutgoingTo < 0 || edgeByDirectedKey.TryGetValue(directed_key(de.To, nextOutgoingTo), out nextEdge) == false)
                        return CoplanarEmbeddingResult.Failed(planeRef, CoplanarEmbeddingFailure.CoveringDegreeExceedsOne);
                    cur = nextEdge;
                }
            }

            // 4b. Build a trapezoidal decomposition of the interior-disjoint boundary edges E_bd+ in expected
            // O(|E_bd+| log |E_bd+|) and propagate unsigned covering degree d(tau) across the trapezoid dual graph
            // in O(|E_bd+|), checking d(tau) in {0, 1} for every trapezoid (handles Theta(n) small tiles without O(n^2)).
            var bdTrapEdges = new CoplanarEdge[bdCount];
            for (int b = 0; b < bdCount; ++b) {
                DirectedBoundaryEdge de = boundaryDirected[b];
                CoplanarEdge ce = edges[de.EdgeIndex];
                // Encode upward delta (+1 when From == ce.P so U lies above P->Q, -1 when From == ce.Q so U lies below).
                int dirAbove = (de.From == ce.P) ? 1 : 0;
                bdTrapEdges[b] = new CoplanarEdge(ce.P, ce.Q, dirAbove, 1 - dirAbove, false);
            }
            CoplanarEmbeddingFailure cond4Failure;
            if (CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, bdTrapEdges, out cond4Failure) == false)
                return CoplanarEmbeddingResult.Failed(planeRef, cond4Failure);

            return new CoplanarEmbeddingResult(
                true,
                CoplanarEmbeddingFailure.None,
                planeRef,
                edges,
                boundaryEdgeIndices,
                loopCount,
                vertexFans);
        }

        static void add_wedge(
            Dictionary<int, int> vertexIndexById,
            List<int> vertexIds,
            List<Vector3d> vertexCoords,
            List<List<VertexWedge>> vertexWedgeLists,
            int v, Vector3d coord, int startV, int endV, int triIndex)
        {
            int vi;
            if (vertexIndexById.TryGetValue(v, out vi) == false) {
                vi = vertexIds.Count;
                vertexIndexById[v] = vi;
                vertexIds.Add(v);
                vertexCoords.Add(coord);
                vertexWedgeLists.Add(new List<VertexWedge>(4));
            }
            vertexWedgeLists[vi].Add(new VertexWedge(startV, endV, triIndex));
        }

        static long directed_key(int from, int to)
        {
            return ((long)from << 32) | (uint)to;
        }

        // O(log deg(v)): incoming boundary edge (from -> v) has U on its left (wedge ending at 'from')
        // and the exterior right-face on its right (the gap CCW from 'from' to the next wedge's StartVertex).
        static int next_right_face_vertex(
            ExactMeshArrangement arr, in CoplanarPlaneRef planeRef,
            int v, VertexWedge[] fanAtV, int from)
        {
            int k = fanAtV.Length;
            if (k == 0)
                return -1;
            int lo = 0, hi = k;
            while (lo < hi) {
                int mid = lo + ((hi - lo) >> 1);
                if (CompareRayAngle(arr, in planeRef, v, fanAtV[mid].StartVertex, from) <= 0)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            int idx = lo - 1;
            if (idx < 0)
                idx = k - 1;
            if (fanAtV[idx].EndVertex == from)
                return fanAtV[(idx + 1) % k].StartVertex;
            int prevIdx = (idx + k - 1) % k;
            if (fanAtV[prevIdx].EndVertex == from)
                return fanAtV[idx].StartVertex;
            return -1;
        }

        static bool boundary_edges_conflict(
            ExactMeshArrangement arr, in CoplanarPlaneRef planeRef,
            int a, int b, int c, int d)
        {
            bool aEqC = a == c, aEqD = a == d, bEqC = b == c, bEqD = b == d;
            int shared = (aEqC || aEqD ? 1 : 0) + (bEqC || bEqD ? 1 : 0);
            if (shared >= 2)
                return true;
            if (shared == 1) {
                int v = (aEqC || aEqD) ? a : b;
                int u1 = (v == a) ? b : a;
                int u2 = (v == c) ? d : c;
                if (planeRef.CanonicalOrient(arr, v, u1, u2) != 0)
                    return false;
                // Collinear segments sharing v conflict iff they point along the same ray from v.
                bool s1 = planeRef.LexCompare(arr, v, u1) < 0;
                bool s2 = planeRef.LexCompare(arr, v, u2) < 0;
                return s1 == s2;
            }

            int o1 = planeRef.CanonicalOrient(arr, a, b, c);
            int o2 = planeRef.CanonicalOrient(arr, a, b, d);
            int o3 = planeRef.CanonicalOrient(arr, c, d, a);
            int o4 = planeRef.CanonicalOrient(arr, c, d, b);

            if (((o1 > 0 && o2 < 0) || (o1 < 0 && o2 > 0))
                && ((o3 > 0 && o4 < 0) || (o3 < 0 && o4 > 0)))
                return true;

            if (o1 == 0 && on_closed_segment(arr, in planeRef, a, b, c)) return true;
            if (o2 == 0 && on_closed_segment(arr, in planeRef, a, b, d)) return true;
            if (o3 == 0 && on_closed_segment(arr, in planeRef, c, d, a)) return true;
            if (o4 == 0 && on_closed_segment(arr, in planeRef, c, d, b)) return true;
            return false;
        }

        static bool on_closed_segment(ExactMeshArrangement arr, in CoplanarPlaneRef planeRef, int p, int q, int r)
        {
            int lo = planeRef.LexCompare(arr, p, q) < 0 ? p : q;
            int hi = (lo == p) ? q : p;
            return planeRef.LexCompare(arr, lo, r) <= 0 && planeRef.LexCompare(arr, r, hi) <= 0;
        }
    }

    internal enum TrapLocationKind
    {
        Outside = 0,
        Interior = 1,
        Edge = 2,
        Vertex = 3
    }

    internal readonly struct TrapLocation
    {
        public readonly TrapLocationKind Kind;
        public readonly int Triangle;
        public readonly int EdgeIndex;
        public readonly int VertexId;
        public readonly int TriA;
        public readonly int TriB;

        TrapLocation(TrapLocationKind kind, int triangle, int edgeIndex, int vertexId, int triA, int triB)
        {
            Kind = kind;
            Triangle = triangle;
            EdgeIndex = edgeIndex;
            VertexId = vertexId;
            TriA = triA;
            TriB = triB;
        }

        public static TrapLocation Outside() { return new TrapLocation(TrapLocationKind.Outside, -1, -1, -1, -1, -1); }
        public static TrapLocation Interior(int tri) { return new TrapLocation(TrapLocationKind.Interior, tri, -1, -1, tri, -1); }
        public static TrapLocation Edge(int edgeIdx, int aboveTri, int belowTri) { return new TrapLocation(TrapLocationKind.Edge, -1, edgeIdx, -1, aboveTri, belowTri); }
        public static TrapLocation Vertex(int vertexId) { return new TrapLocation(TrapLocationKind.Vertex, -1, -1, vertexId, -1, -1); }
    }

    /// <summary>
    /// Deterministic exact 2D trapezoidal map (Seidel 1991; de Berg et al. Ch. 6) over a certified
    /// planar triangulation on Pi.
    ///   - Symbolic lexicographic shear (&lt;_lex via ExactMeshArrangement.compare_along(DirU/DirV))
    ///     handles equal-x vertices and vertical edges without any geometric perturbation.
    ///   - One canonical CoplanarPlaneRef per plane handles faces whose 3D normals point opposite ways.
    ///   - Pure-integer SplitMix64 insertion order over canonically sorted edges with a deterministic
    ///     worst-case DAG depth guard and seed rebuilds (seeds 0 .. maxAttempts - 1).
    /// </summary>
    internal sealed class CoplanarTrapMap
    {
        public const int DefaultMaxSeedAttempts = 4;

        const byte KindLeaf = 0;
        const byte KindX = 1;
        const byte KindY = 2;

        struct DagNode
        {
            public byte Kind;
            public int Ref;      // Leaf: trapezoid id; X: point id; Y: edge index
            public int Left;     // X: x < v; Y: above edge (CanonicalOrient > 0)
            public int Right;    // X: x > v; Y: below edge (CanonicalOrient < 0)
            public int MaxDepth; // exact longest path length from root to this node
        }

        struct Trapezoid
        {
            public int TopEdge;    // edge index, or -1 (+inf)
            public int BottomEdge; // edge index, or -1 (-inf)
            public int LeftP;      // point id, or -1 (-inf)
            public int RightP;     // point id, or -1 (+inf)
            public int UpperLeft;
            public int LowerLeft;
            public int UpperRight;
            public int LowerRight;
            public int LeafNode;
            public int TriangleId; // -1 if outside E(m, Pi)
            public bool Active;
        }

        readonly CoplanarEdge[] edges;
        readonly DagNode[] nodes;
        readonly Trapezoid[] traps;

        public CoplanarPlaneRef PlaneRef { get; }
        public bool BuildSucceeded { get; }
        public int MaxDepth { get; }
        public int SeedUsed { get; }
        public int Attempts { get; }
        public int NodeCount { get { return nodes.Length; } }
        public int TrapezoidCount { get; }
        public IReadOnlyList<CoplanarEdge> Edges { get { return edges; } }

        CoplanarTrapMap(
            CoplanarPlaneRef planeRef,
            CoplanarEdge[] edges,
            DagNode[] nodes,
            Trapezoid[] traps,
            int activeTrapCount,
            bool buildSucceeded,
            int maxDepth,
            int seedUsed,
            int attempts)
        {
            PlaneRef = planeRef;
            this.edges = edges;
            this.nodes = nodes;
            this.traps = traps;
            TrapezoidCount = activeTrapCount;
            BuildSucceeded = buildSucceeded;
            MaxDepth = maxDepth;
            SeedUsed = seedUsed;
            Attempts = attempts;
        }

        public static int DefaultDepthCap(int edgeCount)
        {
            int n = edgeCount + 2;
            int log2 = 0;
            int p = 1;
            while (p < n) {
                p <<= 1;
                log2++;
            }
            return Math.Max(24, 8 * log2);
        }

        static ulong splitmix64(ref ulong state)
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        static int next_bounded(ref ulong state, int bound)
        {
            ulong ub = (ulong)bound;
            ulong threshold = (0UL - ub) % ub;
            while (true) {
                ulong r = splitmix64(ref state);
                if (r >= threshold)
                    return (int)(r % ub);
            }
        }

        public static CoplanarTrapMap Build(
            ExactMeshArrangement arr,
            CoplanarEmbeddingResult embedding,
            int depthCap = -1,
            int maxAttempts = DefaultMaxSeedAttempts)
        {
            if (arr == null)
                throw new ArgumentNullException(nameof(arr));
            if (embedding == null)
                throw new ArgumentNullException(nameof(embedding));
            if (embedding.IsEmbedded == false)
                throw new ArgumentException("CoplanarTrapMap requires a certified embedded CoplanarEmbeddingResult.", nameof(embedding));
            if (maxAttempts < 1)
                throw new ArgumentOutOfRangeException(nameof(maxAttempts));

            int m = embedding.Edges.Count;
            int cap = depthCap > 0 ? depthCap : DefaultDepthCap(m);
            CoplanarPlaneRef planeRef = embedding.PlaneRef;

            if (m == 0) {
                var emptyTraps = new[] {
                    new Trapezoid {
                        TopEdge = -1, BottomEdge = -1, LeftP = -1, RightP = -1,
                        UpperLeft = -1, LowerLeft = -1, UpperRight = -1, LowerRight = -1,
                        LeafNode = 0, TriangleId = -1, Active = true
                    }
                };
                var emptyNodes = new[] {
                    new DagNode { Kind = KindLeaf, Ref = 0, Left = -1, Right = -1, MaxDepth = 0 }
                };
                return new CoplanarTrapMap(planeRef, new CoplanarEdge[0], emptyNodes, emptyTraps, 1, true, 0, 0, 1);
            }

            // Canonical input-order-independent edge list before deterministic permutation.
            var canonicalEdges = new CoplanarEdge[m];
            for (int i = 0; i < m; ++i)
                canonicalEdges[i] = embedding.Edges[i];
            Array.Sort(canonicalEdges, (e1, e2) => {
                int c = arr.ComparePoints(e1.P, e2.P);
                if (c != 0) return c;
                return arr.ComparePoints(e1.Q, e2.Q);
            });

            var order = new int[m];
            int bestDepth = int.MaxValue;
            for (int attempt = 0; attempt < maxAttempts; ++attempt) {
                for (int i = 0; i < m; ++i)
                    order[i] = i;
                ulong rng = (ulong)attempt;
                for (int i = m - 1; i > 0; --i) {
                    int j = next_bounded(ref rng, i + 1);
                    int tmp = order[i];
                    order[i] = order[j];
                    order[j] = tmp;
                }

                var builder = new Builder(arr, planeRef, canonicalEdges, cap);
                if (builder.TryBuild(order)) {
                    return builder.ToMap(attempt, attempt + 1);
                }
                if (builder.MaxDepth < bestDepth)
                    bestDepth = builder.MaxDepth;
            }

            return new CoplanarTrapMap(planeRef, canonicalEdges, new DagNode[0], new Trapezoid[0], 0, false, bestDepth, -1, maxAttempts);
        }

        /// <summary>
        /// Theorem E1 Condition (4) in expected O(b log b) time (N-S4): builds a trapezoidal decomposition
        /// over the interior-disjoint positively-oriented boundary edges E_bd+ (where AboveTri == 1 encodes
        /// upward covering-degree delta +1 and AboveTri == 0 encodes -1) and propagates the unsigned covering
        /// degree d(tau) across the trapezoid dual graph in O(b), returning true iff every trapezoid has
        /// d(tau) in {0, 1} and every boundary edge jumps by +1 from right to left.
        /// </summary>
        internal static bool VerifyBoundaryCoveringDegree(
            ExactMeshArrangement arr,
            in CoplanarPlaneRef planeRef,
            CoplanarEdge[] boundaryEdges,
            out CoplanarEmbeddingFailure failure,
            int depthCap = -1,
            int maxAttempts = DefaultMaxSeedAttempts)
        {
            failure = CoplanarEmbeddingFailure.None;
            int b = boundaryEdges.Length;
            if (b == 0)
                return true;

            Array.Sort(boundaryEdges, (e1, e2) => {
                int c = arr.ComparePoints(e1.P, e2.P);
                if (c != 0) return c;
                return arr.ComparePoints(e1.Q, e2.Q);
            });

            int cap = depthCap > 0 ? depthCap : DefaultDepthCap(b);
            var order = new int[b];
            for (int attempt = 0; attempt < maxAttempts; ++attempt) {
                for (int i = 0; i < b; ++i)
                    order[i] = i;
                ulong rng = (ulong)attempt;
                for (int i = b - 1; i > 0; --i) {
                    int j = next_bounded(ref rng, i + 1);
                    int tmp = order[i];
                    order[i] = order[j];
                    order[j] = tmp;
                }

                var builder = new Builder(arr, planeRef, boundaryEdges, cap);
                if (builder.TryBuild(order)) {
                    if (builder.VerifyCoveringDegree())
                        return true;
                    failure = CoplanarEmbeddingFailure.CoveringDegreeExceedsOne;
                    return false;
                }
            }

            failure = CoplanarEmbeddingFailure.DepthCapExceeded;
            return false;
        }

        /// <summary>
        /// Exact point location for any point ID in arr (input vertex or exact implicit/rational point).
        /// Handles query points on vertices, on edges (including vertical edges), on vertical walls,
        /// strictly inside triangles, and outside the subdivision.
        /// </summary>
        public TrapLocation Locate(ExactMeshArrangement arr, int pointId)
        {
            if (BuildSucceeded == false)
                throw new InvalidOperationException("Cannot query a CoplanarTrapMap whose build exceeded the depth cap.");
            if (arr == null)
                throw new ArgumentNullException(nameof(arr));

            int nodeIdx = 0;
            while (true) {
                DagNode n = nodes[nodeIdx];
                if (n.Kind == KindLeaf) {
                    int tri = traps[n.Ref].TriangleId;
                    return tri >= 0 ? TrapLocation.Interior(tri) : TrapLocation.Outside();
                }
                if (n.Kind == KindX) {
                    int c = PlaneRef.LexCompare(arr, pointId, n.Ref);
                    if (c == 0)
                        return TrapLocation.Vertex(n.Ref);
                    nodeIdx = c < 0 ? n.Left : n.Right;
                } else {
                    CoplanarEdge e = edges[n.Ref];
                    int o = PlaneRef.CanonicalOrient(arr, e.P, e.Q, pointId);
                    if (o > 0)
                        nodeIdx = n.Left;
                    else if (o < 0)
                        nodeIdx = n.Right;
                    else {
                        if (PlaneRef.LexCompare(arr, pointId, e.P) == 0)
                            return TrapLocation.Vertex(e.P);
                        if (PlaneRef.LexCompare(arr, pointId, e.Q) == 0)
                            return TrapLocation.Vertex(e.Q);
                        return TrapLocation.Edge(n.Ref, e.AboveTri, e.BelowTri);
                    }
                }
            }
        }

        /// <summary>
        /// Verifies internal topological and DAG-depth invariants of the built trapezoidal map (used by tests).
        /// </summary>
        internal bool VerifyIntegrity(ExactMeshArrangement arr, out string error)
        {
            error = null;
            if (BuildSucceeded == false)
                return true;

            int activeCount = 0;
            for (int t = 0; t < traps.Length; ++t) {
                Trapezoid tr = traps[t];
                if (tr.Active == false)
                    continue;
                activeCount++;
                if (tr.LeftP >= 0 && tr.RightP >= 0 && PlaneRef.LexCompare(arr, tr.LeftP, tr.RightP) >= 0) {
                    error = "Trapezoid " + t + " does not satisfy LeftP <_lex RightP.";
                    return false;
                }
                int triFromBottom = tr.BottomEdge >= 0 ? edges[tr.BottomEdge].AboveTri : -1;
                int triFromTop = tr.TopEdge >= 0 ? edges[tr.TopEdge].BelowTri : -1;
                if (triFromBottom != triFromTop || tr.TriangleId != triFromBottom) {
                    error = "Trapezoid " + t + " has mismatched top/bottom triangle ownership (" + triFromBottom + " vs " + triFromTop + ").";
                    return false;
                }
                if (tr.LeafNode < 0 || tr.LeafNode >= nodes.Length || nodes[tr.LeafNode].Kind != KindLeaf || nodes[tr.LeafNode].Ref != t) {
                    error = "Trapezoid " + t + " leaf back-pointer is invalid.";
                    return false;
                }
                if (check_right_neighbor(t, tr.UpperRight, out error) == false) return false;
                if (check_right_neighbor(t, tr.LowerRight, out error) == false) return false;
                if (check_left_neighbor(t, tr.UpperLeft, out error) == false) return false;
                if (check_left_neighbor(t, tr.LowerLeft, out error) == false) return false;
            }
            if (activeCount != TrapezoidCount) {
                error = "Active trapezoid count mismatch (" + activeCount + " vs " + TrapezoidCount + ").";
                return false;
            }

            // Recompute exact longest path depth in DAG from root and compare with MaxDepth.
            var depth = new int[nodes.Length];
            for (int i = 0; i < depth.Length; ++i) depth[i] = -1;
            int recomputedMax = verify_dag_depth(0, 0, depth);
            if (recomputedMax != MaxDepth) {
                error = "DAG MaxDepth mismatch (" + recomputedMax + " vs " + MaxDepth + ").";
                return false;
            }
            return true;
        }

        bool check_right_neighbor(int t, int nb, out string error)
        {
            error = null;
            if (nb < 0) return true;
            if (nb >= traps.Length || traps[nb].Active == false) {
                error = "Trapezoid " + t + " references inactive right neighbor " + nb + ".";
                return false;
            }
            if (traps[nb].UpperLeft != t && traps[nb].LowerLeft != t) {
                error = "Trapezoid " + t + " right neighbor " + nb + " does not point back.";
                return false;
            }
            return true;
        }

        bool check_left_neighbor(int t, int nb, out string error)
        {
            error = null;
            if (nb < 0) return true;
            if (nb >= traps.Length || traps[nb].Active == false) {
                error = "Trapezoid " + t + " references inactive left neighbor " + nb + ".";
                return false;
            }
            if (traps[nb].UpperRight != t && traps[nb].LowerRight != t) {
                error = "Trapezoid " + t + " left neighbor " + nb + " does not point back.";
                return false;
            }
            return true;
        }

        int verify_dag_depth(int nodeIdx, int curDepth, int[] best)
        {
            if (curDepth <= best[nodeIdx])
                return best[nodeIdx];
            best[nodeIdx] = curDepth;
            DagNode n = nodes[nodeIdx];
            if (n.Kind == KindLeaf)
                return curDepth;
            int dl = verify_dag_depth(n.Left, curDepth + 1, best);
            int dr = verify_dag_depth(n.Right, curDepth + 1, best);
            return dl > dr ? dl : dr;
        }

        sealed class Builder
        {
            readonly ExactMeshArrangement arr;
            readonly CoplanarPlaneRef planeRef;
            readonly CoplanarEdge[] edges;
            readonly int depthCap;
            readonly List<DagNode> nodes;
            readonly List<Trapezoid> traps;
            readonly List<int> crossed = new List<int>(16);
            readonly List<int> topOf = new List<int>(16);
            readonly List<int> botOf = new List<int>(16);
            public int MaxDepth;

            public Builder(ExactMeshArrangement arr, CoplanarPlaneRef planeRef, CoplanarEdge[] edges, int depthCap)
            {
                this.arr = arr;
                this.planeRef = planeRef;
                this.edges = edges;
                this.depthCap = depthCap;
                nodes = new List<DagNode>(edges.Length * 4 + 4);
                traps = new List<Trapezoid>(edges.Length * 3 + 4);
                int rootTrap = add_trapezoid(-1, -1, -1, -1);
                int rootNode = add_leaf_node(rootTrap, 0);
                set_leaf_node(rootTrap, rootNode);
                MaxDepth = 0;
            }

            public bool TryBuild(int[] order)
            {
                for (int i = 0; i < order.Length; ++i) {
                    insert_segment(order[i]);
                    if (MaxDepth > depthCap)
                        return false;
                }
                // Assign exact triangle ownership to every active trapezoid in O(1) each.
                for (int t = 0; t < traps.Count; ++t) {
                    Trapezoid tr = traps[t];
                    if (tr.Active == false)
                        continue;
                    tr.TriangleId = tr.BottomEdge >= 0 ? edges[tr.BottomEdge].AboveTri : -1;
                    traps[t] = tr;
                }
                return true;
            }

            public CoplanarTrapMap ToMap(int seedUsed, int attempts)
            {
                int active = 0;
                for (int t = 0; t < traps.Count; ++t)
                    if (traps[t].Active)
                        active++;
                return new CoplanarTrapMap(planeRef, edges, nodes.ToArray(), traps.ToArray(), active, true, MaxDepth, seedUsed, attempts);
            }

            // O(|traps| + |edges|) dual-graph BFS over Pi \ E_bd+ verifying unsigned covering degree d(tau) in {0, 1}.
            public bool VerifyCoveringDegree()
            {
                int nT = traps.Count;
                int b = edges.Length;
                var headAbove = new int[b];
                var headBelow = new int[b];
                for (int e = 0; e < b; ++e) {
                    headAbove[e] = -1;
                    headBelow[e] = -1;
                }
                var nextSameBottom = new int[nT];
                var nextSameTop = new int[nT];
                var deg = new int[nT];
                var queue = new int[nT];
                int qh = 0, qt = 0;

                for (int t = 0; t < nT; ++t) {
                    deg[t] = int.MinValue;
                    Trapezoid tr = traps[t];
                    if (tr.Active == false)
                        continue;
                    if (tr.BottomEdge >= 0) {
                        nextSameBottom[t] = headAbove[tr.BottomEdge];
                        headAbove[tr.BottomEdge] = t;
                    }
                    if (tr.TopEdge >= 0) {
                        nextSameTop[t] = headBelow[tr.TopEdge];
                        headBelow[tr.TopEdge] = t;
                    }
                    if (tr.BottomEdge < 0 || tr.TopEdge < 0) {
                        deg[t] = 0;
                        queue[qt++] = t;
                    }
                }

                for (int e = 0; e < b; ++e) {
                    if (headAbove[e] < 0 || headBelow[e] < 0)
                        return false;
                }

                var aboveDone = new bool[b];
                var belowDone = new bool[b];

                while (qh < qt) {
                    int t = queue[qh++];
                    int d = deg[t];
                    Trapezoid tr = traps[t];

                    if (try_visit(tr.UpperLeft, d, deg, queue, ref qt) == false) return false;
                    if (try_visit(tr.LowerLeft, d, deg, queue, ref qt) == false) return false;
                    if (try_visit(tr.UpperRight, d, deg, queue, ref qt) == false) return false;
                    if (try_visit(tr.LowerRight, d, deg, queue, ref qt) == false) return false;

                    if (tr.BottomEdge >= 0) {
                        int e = tr.BottomEdge;
                        if (aboveDone[e] == false) {
                            aboveDone[e] = true;
                            for (int u = headAbove[e]; u >= 0; u = nextSameBottom[u])
                                if (try_visit(u, d, deg, queue, ref qt) == false) return false;
                            int deltaUp = edges[e].AboveTri == 1 ? 1 : -1;
                            if (try_visit(headBelow[e], d - deltaUp, deg, queue, ref qt) == false) return false;
                        }
                    }

                    if (tr.TopEdge >= 0) {
                        int e = tr.TopEdge;
                        if (belowDone[e] == false) {
                            belowDone[e] = true;
                            for (int u = headBelow[e]; u >= 0; u = nextSameTop[u])
                                if (try_visit(u, d, deg, queue, ref qt) == false) return false;
                            int deltaUp = edges[e].AboveTri == 1 ? 1 : -1;
                            if (try_visit(headAbove[e], d + deltaUp, deg, queue, ref qt) == false) return false;
                        }
                    }
                }

                for (int t = 0; t < nT; ++t) {
                    if (traps[t].Active == false)
                        continue;
                    if (deg[t] != 0 && deg[t] != 1)
                        return false;
                }
                for (int e = 0; e < b; ++e) {
                    int deltaUp = edges[e].AboveTri == 1 ? 1 : -1;
                    if (deg[headAbove[e]] - deg[headBelow[e]] != deltaUp)
                        return false;
                }
                return true;
            }

            static bool try_visit(int nb, int expected, int[] deg, int[] queue, ref int qt)
            {
                if (nb < 0)
                    return true;
                if (expected < 0 || expected > 1)
                    return false;
                if (deg[nb] == int.MinValue) {
                    deg[nb] = expected;
                    queue[qt++] = nb;
                    return true;
                }
                return deg[nb] == expected;
            }

            int add_trapezoid(int topEdge, int bottomEdge, int leftP, int rightP)
            {
                int id = traps.Count;
                traps.Add(new Trapezoid {
                    TopEdge = topEdge,
                    BottomEdge = bottomEdge,
                    LeftP = leftP,
                    RightP = rightP,
                    UpperLeft = -1,
                    LowerLeft = -1,
                    UpperRight = -1,
                    LowerRight = -1,
                    LeafNode = -1,
                    TriangleId = -1,
                    Active = true
                });
                return id;
            }

            void set_leaf_node(int trapId, int nodeId)
            {
                Trapezoid t = traps[trapId];
                t.LeafNode = nodeId;
                traps[trapId] = t;
            }

            int add_leaf_node(int trapId, int depth)
            {
                int id = nodes.Count;
                nodes.Add(new DagNode { Kind = KindLeaf, Ref = trapId, Left = -1, Right = -1, MaxDepth = depth });
                if (depth > MaxDepth)
                    MaxDepth = depth;
                return id;
            }

            int add_internal_node(byte kind, int refId, int left, int right, int depth)
            {
                int id = nodes.Count;
                nodes.Add(new DagNode { Kind = kind, Ref = refId, Left = left, Right = right, MaxDepth = depth });
                if (depth > MaxDepth)
                    MaxDepth = depth;
                return id;
            }

            void bump_leaf_depth(int leafNodeId, int incomingDepth)
            {
                DagNode n = nodes[leafNodeId];
                if (incomingDepth > n.MaxDepth) {
                    n.MaxDepth = incomingDepth;
                    nodes[leafNodeId] = n;
                    if (incomingDepth > MaxDepth)
                        MaxDepth = incomingDepth;
                }
            }

            void redirect_left_to_right(int neighborId, int oldT, int newT)
            {
                if (neighborId < 0) return;
                Trapezoid n = traps[neighborId];
                if (n.UpperRight == oldT) n.UpperRight = newT;
                if (n.LowerRight == oldT) n.LowerRight = newT;
                traps[neighborId] = n;
            }

            void redirect_right_to_left(int neighborId, int oldT, int newT)
            {
                if (neighborId < 0) return;
                Trapezoid n = traps[neighborId];
                if (n.UpperLeft == oldT) n.UpperLeft = newT;
                if (n.LowerLeft == oldT) n.LowerLeft = newT;
                traps[neighborId] = n;
            }

            // Locate the unique trapezoid immediately to the right of p along segment (p, q) (p <_lex q).
            int locate_start_trapezoid(int p, int q)
            {
                int nodeIdx = 0;
                while (true) {
                    DagNode n = nodes[nodeIdx];
                    if (n.Kind == KindLeaf)
                        return n.Ref;
                    if (n.Kind == KindX) {
                        int c = planeRef.LexCompare(arr, p, n.Ref);
                        // When p == n.Ref, segment (p, q) moves strictly into the right half-plane (p <_lex q).
                        nodeIdx = c < 0 ? n.Left : n.Right;
                    } else {
                        CoplanarEdge e = edges[n.Ref];
                        int o = planeRef.CanonicalOrient(arr, e.P, e.Q, p);
                        if (o == 0)
                            o = planeRef.CanonicalOrient(arr, e.P, e.Q, q);
                        nodeIdx = o > 0 ? n.Left : n.Right;
                    }
                }
            }

            void follow_segment(int p, int q)
            {
                crossed.Clear();
                int cur = locate_start_trapezoid(p, q);
                crossed.Add(cur);
                while (true) {
                    Trapezoid tr = traps[cur];
                    if (tr.RightP < 0 || planeRef.LexCompare(arr, tr.RightP, q) >= 0)
                        break;
                    int next;
                    if (tr.UpperRight < 0)
                        next = tr.LowerRight;
                    else if (tr.LowerRight < 0)
                        next = tr.UpperRight;
                    else {
                        int o = planeRef.CanonicalOrient(arr, p, q, tr.RightP);
                        next = o > 0 ? tr.LowerRight : tr.UpperRight;
                    }
                    crossed.Add(next);
                    cur = next;
                }
            }

            void insert_segment(int segIdx)
            {
                CoplanarEdge seg = edges[segIdx];
                int p = seg.P, q = seg.Q;
                follow_segment(p, q);
                int k = crossed.Count;

                if (k == 1) {
                    insert_single(segIdx, p, q, crossed[0]);
                } else {
                    insert_multiple(segIdx, p, q, k);
                }
            }

            void insert_single(int segIdx, int p, int q, int d0Id)
            {
                Trapezoid d0 = traps[d0Id];
                d0.Active = false;
                traps[d0Id] = d0;

                bool leftExists = d0.LeftP != p;
                bool rightExists = d0.RightP != q;

                int leftT = leftExists ? add_trapezoid(d0.TopEdge, d0.BottomEdge, d0.LeftP, p) : -1;
                int rightT = rightExists ? add_trapezoid(d0.TopEdge, d0.BottomEdge, q, d0.RightP) : -1;
                int topT = add_trapezoid(d0.TopEdge, segIdx, p, q);
                int botT = add_trapezoid(segIdx, d0.BottomEdge, p, q);

                // Wire left side.
                if (leftExists) {
                    Trapezoid lt = traps[leftT];
                    lt.UpperLeft = d0.UpperLeft;
                    lt.LowerLeft = d0.LowerLeft;
                    lt.UpperRight = topT;
                    lt.LowerRight = botT;
                    traps[leftT] = lt;
                    redirect_left_to_right(d0.UpperLeft, d0Id, leftT);
                    redirect_left_to_right(d0.LowerLeft, d0Id, leftT);

                    Trapezoid tt = traps[topT];
                    tt.UpperLeft = leftT;
                    tt.LowerLeft = -1;
                    traps[topT] = tt;

                    Trapezoid bt = traps[botT];
                    bt.UpperLeft = -1;
                    bt.LowerLeft = leftT;
                    traps[botT] = bt;
                } else {
                    Trapezoid tt = traps[topT];
                    tt.UpperLeft = d0.UpperLeft;
                    tt.LowerLeft = -1;
                    traps[topT] = tt;
                    redirect_left_to_right(d0.UpperLeft, d0Id, topT);

                    Trapezoid bt = traps[botT];
                    bt.UpperLeft = -1;
                    bt.LowerLeft = d0.LowerLeft;
                    traps[botT] = bt;
                    redirect_left_to_right(d0.LowerLeft, d0Id, botT);
                }

                // Wire right side.
                if (rightExists) {
                    Trapezoid rt = traps[rightT];
                    rt.UpperLeft = topT;
                    rt.LowerLeft = botT;
                    rt.UpperRight = d0.UpperRight;
                    rt.LowerRight = d0.LowerRight;
                    traps[rightT] = rt;
                    redirect_right_to_left(d0.UpperRight, d0Id, rightT);
                    redirect_right_to_left(d0.LowerRight, d0Id, rightT);

                    Trapezoid tt = traps[topT];
                    tt.UpperRight = rightT;
                    tt.LowerRight = -1;
                    traps[topT] = tt;

                    Trapezoid bt = traps[botT];
                    bt.UpperRight = -1;
                    bt.LowerRight = rightT;
                    traps[botT] = bt;
                } else {
                    Trapezoid tt = traps[topT];
                    tt.UpperRight = d0.UpperRight;
                    tt.LowerRight = -1;
                    traps[topT] = tt;
                    redirect_right_to_left(d0.UpperRight, d0Id, topT);

                    Trapezoid bt = traps[botT];
                    bt.UpperRight = -1;
                    bt.LowerRight = d0.LowerRight;
                    traps[botT] = bt;
                    redirect_right_to_left(d0.LowerRight, d0Id, botT);
                }

                // Replace d0.LeafNode in-place with the exact subtree of depth 1..3.
                int rootNode = d0.LeafNode;
                int baseDepth = nodes[rootNode].MaxDepth;
                int yDepth = baseDepth + (leftExists ? 1 : 0) + (rightExists ? 1 : 0);

                int topLeaf = add_leaf_node(topT, yDepth + 1);
                int botLeaf = add_leaf_node(botT, yDepth + 1);
                set_leaf_node(topT, topLeaf);
                set_leaf_node(botT, botLeaf);

                if (leftExists && rightExists) {
                    int leftLeaf = add_leaf_node(leftT, baseDepth + 1);
                    set_leaf_node(leftT, leftLeaf);
                    int rightLeaf = add_leaf_node(rightT, baseDepth + 2);
                    set_leaf_node(rightT, rightLeaf);
                    int yNode = add_internal_node(KindY, segIdx, topLeaf, botLeaf, yDepth);
                    int xRight = add_internal_node(KindX, q, yNode, rightLeaf, baseDepth + 1);
                    nodes[rootNode] = new DagNode { Kind = KindX, Ref = p, Left = leftLeaf, Right = xRight, MaxDepth = baseDepth };
                } else if (leftExists) {
                    int leftLeaf = add_leaf_node(leftT, baseDepth + 1);
                    set_leaf_node(leftT, leftLeaf);
                    int yNode = add_internal_node(KindY, segIdx, topLeaf, botLeaf, yDepth);
                    nodes[rootNode] = new DagNode { Kind = KindX, Ref = p, Left = leftLeaf, Right = yNode, MaxDepth = baseDepth };
                } else if (rightExists) {
                    int rightLeaf = add_leaf_node(rightT, baseDepth + 1);
                    set_leaf_node(rightT, rightLeaf);
                    int yNode = add_internal_node(KindY, segIdx, topLeaf, botLeaf, yDepth);
                    nodes[rootNode] = new DagNode { Kind = KindX, Ref = q, Left = yNode, Right = rightLeaf, MaxDepth = baseDepth };
                } else {
                    nodes[rootNode] = new DagNode { Kind = KindY, Ref = segIdx, Left = topLeaf, Right = botLeaf, MaxDepth = baseDepth };
                }
            }

            void insert_multiple(int segIdx, int p, int q, int k)
            {
                topOf.Clear();
                botOf.Clear();

                int d0Id = crossed[0];
                int dkId = crossed[k - 1];
                Trapezoid d0 = traps[d0Id];
                Trapezoid dk = traps[dkId];

                for (int i = 0; i < k; ++i) {
                    Trapezoid di = traps[crossed[i]];
                    di.Active = false;
                    traps[crossed[i]] = di;
                }

                bool leftExists = d0.LeftP != p;
                bool rightExists = dk.RightP != q;

                int leftT = leftExists ? add_trapezoid(d0.TopEdge, d0.BottomEdge, d0.LeftP, p) : -1;
                int rightT = rightExists ? add_trapezoid(dk.TopEdge, dk.BottomEdge, q, dk.RightP) : -1;

                int curTop = add_trapezoid(d0.TopEdge, segIdx, p, -1);
                int curBot = add_trapezoid(segIdx, d0.BottomEdge, p, -1);

                // Wire left side of d0.
                if (leftExists) {
                    Trapezoid lt = traps[leftT];
                    lt.UpperLeft = d0.UpperLeft;
                    lt.LowerLeft = d0.LowerLeft;
                    lt.UpperRight = curTop;
                    lt.LowerRight = curBot;
                    traps[leftT] = lt;
                    redirect_left_to_right(d0.UpperLeft, d0Id, leftT);
                    redirect_left_to_right(d0.LowerLeft, d0Id, leftT);

                    Trapezoid tt = traps[curTop];
                    tt.UpperLeft = leftT;
                    tt.LowerLeft = -1;
                    traps[curTop] = tt;

                    Trapezoid bt = traps[curBot];
                    bt.UpperLeft = -1;
                    bt.LowerLeft = leftT;
                    traps[curBot] = bt;
                } else {
                    Trapezoid tt = traps[curTop];
                    tt.UpperLeft = d0.UpperLeft;
                    tt.LowerLeft = -1;
                    traps[curTop] = tt;
                    redirect_left_to_right(d0.UpperLeft, d0Id, curTop);

                    Trapezoid bt = traps[curBot];
                    bt.UpperLeft = -1;
                    bt.LowerLeft = d0.LowerLeft;
                    traps[curBot] = bt;
                    redirect_left_to_right(d0.LowerLeft, d0Id, curBot);
                }

                topOf.Add(curTop);
                botOf.Add(curBot);

                // Sweep across internal walls between crossed[i-1] and crossed[i], merging the uninterrupted side.
                for (int i = 1; i < k; ++i) {
                    int prevId = crossed[i - 1];
                    int curId = crossed[i];
                    Trapezoid dPrev = traps[prevId];
                    Trapezoid dCur = traps[curId];
                    int v = dPrev.RightP;
                    int o = planeRef.CanonicalOrient(arr, p, q, v);
                    if (o > 0) {
                        // Wall vertex v is above s: close curTop at v, curBot continues uninterrupted.
                        int nextTop = add_trapezoid(dCur.TopEdge, segIdx, v, -1);
                        int prevUpperRight = (dPrev.UpperRight == curId) ? -1 : dPrev.UpperRight;
                        int curUpperLeft = (dCur.UpperLeft == prevId) ? -1 : dCur.UpperLeft;

                        Trapezoid ct = traps[curTop];
                        ct.RightP = v;
                        ct.UpperRight = prevUpperRight;
                        ct.LowerRight = nextTop;
                        traps[curTop] = ct;
                        redirect_right_to_left(prevUpperRight, prevId, curTop);

                        Trapezoid nt = traps[nextTop];
                        nt.UpperLeft = curUpperLeft;
                        nt.LowerLeft = curTop;
                        traps[nextTop] = nt;
                        redirect_left_to_right(curUpperLeft, curId, nextTop);

                        curTop = nextTop;
                    } else {
                        // Wall vertex v is below s: close curBot at v, curTop continues uninterrupted.
                        int nextBot = add_trapezoid(segIdx, dCur.BottomEdge, v, -1);
                        int prevLowerRight = (dPrev.LowerRight == curId) ? -1 : dPrev.LowerRight;
                        int curLowerLeft = (dCur.LowerLeft == prevId) ? -1 : dCur.LowerLeft;

                        Trapezoid cb = traps[curBot];
                        cb.RightP = v;
                        cb.UpperRight = nextBot;
                        cb.LowerRight = prevLowerRight;
                        traps[curBot] = cb;
                        redirect_right_to_left(prevLowerRight, prevId, curBot);

                        Trapezoid nb = traps[nextBot];
                        nb.UpperLeft = curBot;
                        nb.LowerLeft = curLowerLeft;
                        traps[nextBot] = nb;
                        redirect_left_to_right(curLowerLeft, curId, nextBot);

                        curBot = nextBot;
                    }
                    topOf.Add(curTop);
                    botOf.Add(curBot);
                }

                // Close curTop and curBot at q and wire right side of dk.
                {
                    Trapezoid tt = traps[curTop];
                    tt.RightP = q;
                    traps[curTop] = tt;
                    Trapezoid bt = traps[curBot];
                    bt.RightP = q;
                    traps[curBot] = bt;
                }
                if (rightExists) {
                    Trapezoid rt = traps[rightT];
                    rt.UpperLeft = curTop;
                    rt.LowerLeft = curBot;
                    rt.UpperRight = dk.UpperRight;
                    rt.LowerRight = dk.LowerRight;
                    traps[rightT] = rt;
                    redirect_right_to_left(dk.UpperRight, dkId, rightT);
                    redirect_right_to_left(dk.LowerRight, dkId, rightT);

                    Trapezoid tt = traps[curTop];
                    tt.UpperRight = rightT;
                    tt.LowerRight = -1;
                    traps[curTop] = tt;

                    Trapezoid bt = traps[curBot];
                    bt.UpperRight = -1;
                    bt.LowerRight = rightT;
                    traps[curBot] = bt;
                } else {
                    Trapezoid tt = traps[curTop];
                    tt.UpperRight = dk.UpperRight;
                    tt.LowerRight = -1;
                    traps[curTop] = tt;
                    redirect_right_to_left(dk.UpperRight, dkId, curTop);

                    Trapezoid bt = traps[curBot];
                    bt.UpperRight = -1;
                    bt.LowerRight = dk.LowerRight;
                    traps[curBot] = bt;
                    redirect_right_to_left(dk.LowerRight, dkId, curBot);
                }

                // Create shared leaf nodes for all newly created top/bottom trapezoids and replace DAG leaves.
                for (int i = 0; i < k; ++i) {
                    int tId = topOf[i];
                    if (traps[tId].LeafNode < 0) {
                        int lf = add_leaf_node(tId, 0);
                        set_leaf_node(tId, lf);
                    }
                    int bId = botOf[i];
                    if (traps[bId].LeafNode < 0) {
                        int lf = add_leaf_node(bId, 0);
                        set_leaf_node(bId, lf);
                    }
                }

                // Replace crossed[0].LeafNode.
                {
                    int node0 = d0.LeafNode;
                    int baseDepth = nodes[node0].MaxDepth;
                    int topLeaf = traps[topOf[0]].LeafNode;
                    int botLeaf = traps[botOf[0]].LeafNode;
                    if (leftExists) {
                        int leftLeaf = add_leaf_node(leftT, baseDepth + 1);
                        set_leaf_node(leftT, leftLeaf);
                        int yNode = add_internal_node(KindY, segIdx, topLeaf, botLeaf, baseDepth + 1);
                        bump_leaf_depth(topLeaf, baseDepth + 2);
                        bump_leaf_depth(botLeaf, baseDepth + 2);
                        nodes[node0] = new DagNode { Kind = KindX, Ref = p, Left = leftLeaf, Right = yNode, MaxDepth = baseDepth };
                    } else {
                        bump_leaf_depth(topLeaf, baseDepth + 1);
                        bump_leaf_depth(botLeaf, baseDepth + 1);
                        nodes[node0] = new DagNode { Kind = KindY, Ref = segIdx, Left = topLeaf, Right = botLeaf, MaxDepth = baseDepth };
                    }
                }

                // Replace crossed[1 .. k-2].LeafNode.
                for (int i = 1; i < k - 1; ++i) {
                    int nodeI = traps[crossed[i]].LeafNode;
                    int baseDepth = nodes[nodeI].MaxDepth;
                    int topLeaf = traps[topOf[i]].LeafNode;
                    int botLeaf = traps[botOf[i]].LeafNode;
                    bump_leaf_depth(topLeaf, baseDepth + 1);
                    bump_leaf_depth(botLeaf, baseDepth + 1);
                    nodes[nodeI] = new DagNode { Kind = KindY, Ref = segIdx, Left = topLeaf, Right = botLeaf, MaxDepth = baseDepth };
                }

                // Replace crossed[k-1].LeafNode.
                {
                    int nodeK = dk.LeafNode;
                    int baseDepth = nodes[nodeK].MaxDepth;
                    int topLeaf = traps[topOf[k - 1]].LeafNode;
                    int botLeaf = traps[botOf[k - 1]].LeafNode;
                    if (rightExists) {
                        int rightLeaf = add_leaf_node(rightT, baseDepth + 1);
                        set_leaf_node(rightT, rightLeaf);
                        int yNode = add_internal_node(KindY, segIdx, topLeaf, botLeaf, baseDepth + 1);
                        bump_leaf_depth(topLeaf, baseDepth + 2);
                        bump_leaf_depth(botLeaf, baseDepth + 2);
                        nodes[nodeK] = new DagNode { Kind = KindX, Ref = q, Left = yNode, Right = rightLeaf, MaxDepth = baseDepth };
                    } else {
                        bump_leaf_depth(topLeaf, baseDepth + 1);
                        bump_leaf_depth(botLeaf, baseDepth + 1);
                        nodes[nodeK] = new DagNode { Kind = KindY, Ref = segIdx, Left = topLeaf, Right = botLeaf, MaxDepth = baseDepth };
                    }
                }
            }
        }
    }
}
