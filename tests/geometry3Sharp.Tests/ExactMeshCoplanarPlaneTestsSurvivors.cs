using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Mutation-survivor tests for ExactMeshCoplanarPlane.cs covering:
    ///   - CoplanarPlaneRef.FromTriangle argument and degeneracy guards
    ///   - CoplanarEmbeddingResult.LocateRayAtVertex (null, missing vertex, self-ray, gaps, Start/End hits)
    ///   - BoundaryCrossingSweep (0/1 edges, AVL height balance under LL/RR/LR/RL rotations & deletions, nSeg == 0)
    ///   - CompareRayAngle / ray_half, same_triangle_group (preserveTriangleGroups), CertifyEmbedding guards
    ///   - boundary_edges_conflict & on_closed_segment (every branch and sign combination)
    ///   - TrapLocation factories, CoplanarTrapMap.Build / Locate / VerifyBoundaryCoveringDegree / SplitMix64
    ///   - Every failure branch and diagnostic message of CoplanarTrapMap.VerifyIntegrity
    /// </summary>
    public class ExactMeshCoplanarPlaneTestsSurvivors
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        static ExactMeshArrangement BuildArrangement(params DMesh3[] meshes)
        {
            var arr = new ExactMeshArrangement(new List<DMesh3>(meshes));
            arr.SelfIntersections = false;
            arr.Compute();
            return arr;
        }

        static DMesh3 Grid2()
        {
            var m = new DMesh3();
            for (int y = 0; y <= 2; ++y)
                for (int x = 0; x <= 2; ++x)
                    m.AppendVertex(new Vector3d(x, y, 0));
            for (int y = 0; y < 2; ++y)
                for (int x = 0; x < 2; ++x) {
                    int a = y * 3 + x, b = a + 1, c = a + 3, d = c + 1;
                    m.AppendTriangle(a, b, d);
                    m.AppendTriangle(a, d, c);
                }
            return m;
        }

        static void Setup(out ExactMeshArrangement arr, out CoplanarEmbeddingResult emb)
        {
            arr = BuildArrangement(Grid2());
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, new List<int>(arr.MeshTriangles[0]));
            Assert.True(emb.IsEmbedded);
        }

        static void SetTrapField(CoplanarTrapMap map, int trap, string field, object value)
        {
            Array traps = (Array)typeof(CoplanarTrapMap).GetField("traps", Inst).GetValue(map);
            object boxed = traps.GetValue(trap);
            boxed.GetType().GetField(field, Inst).SetValue(boxed, value);
            traps.SetValue(boxed, trap);
        }

        static object GetTrapField(CoplanarTrapMap map, int trap, string field)
        {
            Array traps = (Array)typeof(CoplanarTrapMap).GetField("traps", Inst).GetValue(map);
            object boxed = traps.GetValue(trap);
            return boxed.GetType().GetField(field, Inst).GetValue(boxed);
        }

        static int TrapCount(CoplanarTrapMap map)
        {
            return ((Array)typeof(CoplanarTrapMap).GetField("traps", Inst).GetValue(map)).Length;
        }

        static List<int> ActiveTraps(CoplanarTrapMap map)
        {
            var r = new List<int>();
            for (int t = 0; t < TrapCount(map); ++t)
                if ((bool)GetTrapField(map, t, "Active"))
                    r.Add(t);
            return r;
        }

        static void SetBacking(CoplanarTrapMap map, string prop, int value)
        {
            typeof(CoplanarTrapMap).GetField("<" + prop + ">k__BackingField", Inst).SetValue(map, value);
        }

        static int AddPoint(ExactMeshArrangement arr, double x, double y, double z = 0.0)
        {
            return arr.AddPoint(ExactPoint3.Create(
                (BigInteger)Math.Round(x * 100.0),
                (BigInteger)Math.Round(y * 100.0),
                (BigInteger)Math.Round(z * 100.0),
                100));
        }

        static CoplanarEdge MakeLexEdge(ExactMeshArrangement arr, in CoplanarPlaneRef planeRef, int a, int b, int above = 1, int below = 0)
        {
            return planeRef.LexCompare(arr, a, b) < 0
                ? new CoplanarEdge(a, b, above, below, false)
                : new CoplanarEdge(b, a, above, below, false);
        }

        // ---- CoplanarPlaneRef.FromTriangle guards ----

        [Fact]
        public void FromTriangle_ArgumentAndDegeneracyGuards_ThrowExpectedExceptions()
        {
            Setup(out ExactMeshArrangement arr, out _);
            Assert.Equal("arr", Assert.Throws<ArgumentNullException>(() => CoplanarPlaneRef.FromTriangle(null, 0)).ParamName);
            Assert.Equal("refTriIndex", Assert.Throws<ArgumentOutOfRangeException>(() => CoplanarPlaneRef.FromTriangle(arr, -1)).ParamName);
            Assert.Equal("refTriIndex", Assert.Throws<ArgumentOutOfRangeException>(() => CoplanarPlaneRef.FromTriangle(arr, arr.Triangles.Count)).ParamName);

            var degen = new DMesh3();
            int a = degen.AppendVertex(new Vector3d(0, 0, 0));
            int b = degen.AppendVertex(new Vector3d(1, 0, 0));
            int c = degen.AppendVertex(new Vector3d(2, 0, 0));
            degen.AppendTriangle(a, b, c);
            ExactMeshArrangement arrD = BuildArrangement(degen);
            Assert.True(arrD.Triangles[0].Degenerate);
            ArgumentException ex = Assert.Throws<ArgumentException>(() => CoplanarPlaneRef.FromTriangle(arrD, 0));
            Assert.Equal("refTriIndex", ex.ParamName);
            Assert.Contains("non-degenerate", ex.Message);
        }

        // ---- LocateRayAtVertex ----

        [Fact]
        public void LocateRayAtVertex_NullMissingSelfGapSharedAndUnsharedEdges()
        {
            // 3-wedge fan at origin: [0, 45 deg] (t0), [45, 90 deg] (t1), [135, 170 deg] (t2) with gaps (90, 135) and (170, 360).
            var m = new DMesh3();
            int o = m.AppendVertex(new Vector3d(0, 0, 0));
            int p0 = m.AppendVertex(new Vector3d(2, 0, 0));    // 0 deg
            int p45 = m.AppendVertex(new Vector3d(2, 2, 0));   // 45 deg
            int p90 = m.AppendVertex(new Vector3d(0, 2, 0));   // 90 deg
            int p135 = m.AppendVertex(new Vector3d(-2, 2, 0)); // 135 deg
            int p170 = m.AppendVertex(new Vector3d(-4, 1, 0)); // ~166 deg
            m.AppendTriangle(o, p0, p45);
            m.AppendTriangle(o, p45, p90);
            m.AppendTriangle(o, p135, p170);

            ExactMeshArrangement arr = BuildArrangement(m);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            CoplanarEmbeddingResult emb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, new List<int>(arr.MeshTriangles[0]));
            Assert.True(emb.IsEmbedded);

            int vO = arr.Triangles[0].Corners.a;
            int vP0 = arr.Triangles[0].Corners.b;
            int vP45 = arr.Triangles[0].Corners.c;
            int vP90 = arr.Triangles[1].Corners.c;
            int vP135 = arr.Triangles[2].Corners.b;
            int vP170 = arr.Triangles[2].Corners.c;

            // Null arr guard
            Assert.Equal("arr", Assert.Throws<ArgumentNullException>(() => emb.LocateRayAtVertex(null, vO, vP0)).ParamName);

            // Missing vertex & self-ray -> Outside with all -1 fields
            VertexRayHit miss = emb.LocateRayAtVertex(arr, 999999, vP0);
            Assert.Equal((RayHitKind.Outside, -1, -1, -1), (miss.Kind, miss.TriA, miss.TriB, miss.EdgeEndpoint));
            VertexRayHit self = emb.LocateRayAtVertex(arr, vO, vO);
            Assert.Equal((RayHitKind.Outside, -1, -1, -1), (self.Kind, self.TriA, self.TriB, self.EdgeEndpoint));

            // Exact StartVertex hits for all 3 wedges (exercises binary search exact match + prev shared/unshared)
            VertexRayHit h0 = emb.LocateRayAtVertex(arr, vO, vP0);
            Assert.Equal((RayHitKind.Edge, 0, -1, vP0), (h0.Kind, h0.TriA, h0.TriB, h0.EdgeEndpoint));
            VertexRayHit h45 = emb.LocateRayAtVertex(arr, vO, vP45);
            Assert.Equal((RayHitKind.Edge, 1, 0, vP45), (h45.Kind, h45.TriA, h45.TriB, h45.EdgeEndpoint));
            VertexRayHit h135 = emb.LocateRayAtVertex(arr, vO, vP135);
            Assert.Equal((RayHitKind.Edge, 2, -1, vP135), (h135.Kind, h135.TriA, h135.TriB, h135.EdgeEndpoint));

            // Exact EndVertex hit on unshared wedge 1 (next = wedge 2, does not share vP90; prev = wedge 0, does not share vP90)
            VertexRayHit h90 = emb.LocateRayAtVertex(arr, vO, vP90);
            Assert.Equal((RayHitKind.Edge, -1, 1, vP90), (h90.Kind, h90.TriA, h90.TriB, h90.EdgeEndpoint));
            // Exact EndVertex hit on last wedge 2 wrapping to wedge 0
            VertexRayHit h170 = emb.LocateRayAtVertex(arr, vO, vP170);
            Assert.Equal((RayHitKind.Edge, -1, 2, vP170), (h170.Kind, h170.TriA, h170.TriB, h170.EdgeEndpoint));

            // Strict interior ray -> Interior with TriB == -1, EdgeEndpoint == -1
            ExactPoint3 eO = arr.Exact(vO);
            ExactPoint3 eP0 = arr.Exact(vP0);
            BigInteger unit = (eP0.X - eO.X) / 2;
            int AddRel(long dx, long dy) => arr.AddPoint(ExactPoint3.Create(
                eO.X + unit * dx, eO.Y + unit * dy, eO.Z, eO.W));

            int ptIn0 = AddRel(2, 1);
            VertexRayHit hIn = emb.LocateRayAtVertex(arr, vO, ptIn0);
            Assert.Equal((RayHitKind.Interior, 0, -1, -1), (hIn.Kind, hIn.TriA, hIn.TriB, hIn.EdgeEndpoint));

            // Gap rays, including 180 deg opposite StartVertex (315 deg) and 180 deg opposite EndVertex (225 deg)
            foreach (var p in new[] { (dx: -1L, dy: 2L), (dx: 0L, dy: -2L), (dx: 2L, dy: -2L), (dx: -2L, dy: -2L), (dx: -2L, dy: 0L) }) {
                int ptGap = AddRel(p.dx, p.dy);
                VertexRayHit hGap = emb.LocateRayAtVertex(arr, vO, ptGap);
                Assert.Equal((RayHitKind.Outside, -1, -1, -1), (hGap.Kind, hGap.TriA, hGap.TriB, hGap.EdgeEndpoint));
            }

            // Also verify VertexFan / VertexDegree for both present and absent vertices
            Assert.Equal(3, emb.VertexDegree(vO));
            Assert.Equal(3, emb.VertexFan(vO).Count);
            Assert.Equal(0, emb.VertexDegree(999999));
            Assert.Empty(emb.VertexFan(999999));
        }

        // ---- BoundaryCrossingSweep: 0/1 edges, AVL rotations/balance, deletion crossing with seg 0 ----

        [Fact]
        public void BoundaryCrossingSweep_EmptySingleAvlBalanceAndDeletionCrossingSeg0()
        {
            Setup(out ExactMeshArrangement arr, out _);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);

            // 0 and 1 segments
            Assert.False(ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, new CoplanarEdge[0], out int h0));
            Assert.Equal(0, h0);
            int pA = AddPoint(arr, 0, 10), pB = AddPoint(arr, 5, 10);
            Assert.False(ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, new[] { MakeLexEdge(arr, in planeRef, pA, pB) }, out int h1));
            Assert.Equal(0, h1);

            // 31 parallel non-crossing segments inserted in ascending, descending, and zigzag orders to force LL, RR, LR, RL rotations and 2-child deletions.
            const int N = 31;
            int[] orders = new int[3];
            for (int mode = 0; mode < 3; ++mode) {
                var segs = new CoplanarEdge[N];
                for (int i = 0; i < N; ++i) {
                    int yIdx;
                    if (mode == 0) yIdx = i;                                // ascending -> RR rotations
                    else if (mode == 1) yIdx = N - 1 - i;                   // descending -> LL rotations
                    else yIdx = (i % 2 == 0) ? (i / 2) : (N - 1 - i / 2);   // alternating -> LR & RL double rotations
                    double x0 = 10.0 + i * 0.1;
                    double x1 = 50.0 + ((i * 7) % N) * 0.1;                 // varied end times -> internal 2-child deletions
                    int a = AddPoint(arr, x0, 20.0 + yIdx);
                    int b = AddPoint(arr, x1, 20.0 + yIdx);
                    segs[i] = MakeLexEdge(arr, in planeRef, a, b);
                }
                Assert.False(ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, segs, out int maxH));
                // Strict AVL bound for 31 nodes is <= 6 (unbalanced chain would reach 31).
                Assert.InRange(maxH, 5, 7);
            }

            // Crossing revealed on deletion where upper neighbor is segment 0 (node 0, nSeg == 0):
            // seg 0: (0, 10) -> (10, 0) [starts earliest so seg 0 gets node 0]
            // seg 1: (1, 0)  -> (10, 10) [crosses seg 0 at x ~ 5]
            // seg 2: (0.5, 5) -> (2, 5) [separates seg 0 and seg 1 at insertion, deleted at x = 2 revealing conflict(1, 0)]
            var delCross = new[] {
                MakeLexEdge(arr, in planeRef, AddPoint(arr, 0, 10), AddPoint(arr, 10, 0)),
                MakeLexEdge(arr, in planeRef, AddPoint(arr, 1, 0), AddPoint(arr, 10, 10)),
                MakeLexEdge(arr, in planeRef, AddPoint(arr, 0.5, 5), AddPoint(arr, 2, 5))
            };
            Assert.True(ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, delCross, out _));

            // Multiple non-crossing segments starting at the exact same point (exercises slope sort at shared start vertex)
            int hub = AddPoint(arr, 100, 100);
            var fanSegs = new[] {
                MakeLexEdge(arr, in planeRef, hub, AddPoint(arr, 110, 105)),
                MakeLexEdge(arr, in planeRef, hub, AddPoint(arr, 110, 95)),
                MakeLexEdge(arr, in planeRef, hub, AddPoint(arr, 110, 100)),
                MakeLexEdge(arr, in planeRef, hub, AddPoint(arr, 100, 110))
            };
            Assert.False(ExactMeshCoplanarPlane.HasSegmentConflict(arr, in planeRef, fanSegs, out _));
        }

        // ---- CompareRayAngle, ray_half, same_triangle_group, CertifyEmbedding guards ----

        [Fact]
        public void CompareRayAngle_AllAxesAndQuadrants_IsExact()
        {
            Setup(out ExactMeshArrangement arr, out _);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            int o = AddPoint(arr, 0, 0);
            int px = AddPoint(arr, 2, 0);   // 0 deg (dv == 0, du > 0 -> half 0)
            int q1 = AddPoint(arr, 1, 1);   // 45 deg (half 0)
            int py = AddPoint(arr, 0, 2);   // 90 deg (half 0)
            int nx = AddPoint(arr, -2, 0);  // 180 deg (dv == 0, du < 0 -> half 1)
            int ny = AddPoint(arr, 0, -2);  // 270 deg (half 1)
            int pxFar = AddPoint(arr, 5, 0);

            Assert.Equal(0, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, px, px));
            Assert.Equal(0, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, px, pxFar));
            Assert.Equal(-1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, px, q1));
            Assert.Equal(1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, q1, px));
            Assert.Equal(-1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, px, nx));
            Assert.Equal(1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, nx, px));
            Assert.Equal(-1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, py, ny));
            Assert.Equal(1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, ny, py));
            Assert.Equal(-1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, nx, ny));
            Assert.Equal(1, ExactMeshCoplanarPlane.CompareRayAngle(arr, in planeRef, o, ny, nx));
        }

        [Fact]
        public void CertifyEmbedding_GuardsAndPreserveTriangleGroups()
        {
            Setup(out ExactMeshArrangement arr, out _);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            Assert.Equal("arr", Assert.Throws<ArgumentNullException>(() => ExactMeshCoplanarPlane.CertifyEmbedding(null, planeRef, new int[0])).ParamName);
            Assert.Equal("triangles", Assert.Throws<ArgumentNullException>(() => ExactMeshCoplanarPlane.CertifyEmbedding(arr, planeRef, null)).ParamName);

            // 1. Single mesh WITHOUT triangle groups: preserveTriangleGroups=true still marks shared interior edge as IsFlat
            CoplanarEmbeddingResult noGroups = ExactMeshCoplanarPlane.CertifyEmbedding(
                arr, planeRef, new List<int>(arr.MeshTriangles[0]), preserveTriangleGroups: true);
            Assert.True(noGroups.IsEmbedded);
            int flatNoGroups = 0;
            foreach (CoplanarEdge e in noGroups.Edges)
                if (e.IsFlat) flatNoGroups++;
            Assert.True(flatNoGroups > 0);

            // 2. Single mesh WITH triangle groups: same group -> IsFlat == true, different group -> IsFlat == false
            var gm = new DMesh3(MeshComponents.FaceGroups);
            int v0 = gm.AppendVertex(new Vector3d(0, 0, 0));
            int v1 = gm.AppendVertex(new Vector3d(2, 0, 0));
            int v2 = gm.AppendVertex(new Vector3d(2, 2, 0));
            int v3 = gm.AppendVertex(new Vector3d(0, 2, 0));
            int v4 = gm.AppendVertex(new Vector3d(4, 0, 0));
            gm.AppendTriangle(v0, v1, v2, 10);
            gm.AppendTriangle(v0, v2, v3, 10); // same group 10 across (v0, v2)
            gm.AppendTriangle(v1, v4, v2, 20); // different group 20 across (v1, v2)
            ExactMeshArrangement arrG = BuildArrangement(gm);
            CoplanarPlaneRef refG = CoplanarPlaneRef.FromTriangle(arrG, 0);
            CoplanarEmbeddingResult embG = ExactMeshCoplanarPlane.CertifyEmbedding(
                arrG, refG, new List<int>(arrG.MeshTriangles[0]), preserveTriangleGroups: true);
            Assert.True(embG.IsEmbedded);
            int flatG = 0, nonFlatInteriorG = 0;
            foreach (CoplanarEdge e in embG.Edges) {
                if (e.AboveTri >= 0 && e.BelowTri >= 0) {
                    if (e.IsFlat) flatG++;
                    else nonFlatInteriorG++;
                }
            }
            Assert.Equal(1, flatG);
            Assert.Equal(1, nonFlatInteriorG);

            // 3. Two different meshes sharing a welded coplanar edge: preserveTriangleGroups=true => IsFlat == false
            var mA = new DMesh3();
            mA.AppendTriangle(mA.AppendVertex(new Vector3d(0, 0, 0)), mA.AppendVertex(new Vector3d(2, 0, 0)), mA.AppendVertex(new Vector3d(1, 2, 0)));
            var mB = new DMesh3();
            mB.AppendTriangle(mB.AppendVertex(new Vector3d(2, 0, 0)), mB.AppendVertex(new Vector3d(0, 0, 0)), mB.AppendVertex(new Vector3d(1, -2, 0)));
            ExactMeshArrangement arr2 = BuildArrangement(mA, mB);
            CoplanarPlaneRef ref2 = CoplanarPlaneRef.FromTriangle(arr2, 0);
            var bothTris = new List<int>();
            bothTris.AddRange(arr2.MeshTriangles[0]);
            bothTris.AddRange(arr2.MeshTriangles[1]);
            CoplanarEmbeddingResult emb2 = ExactMeshCoplanarPlane.CertifyEmbedding(arr2, ref2, bothTris, preserveTriangleGroups: true);
            Assert.True(emb2.IsEmbedded);
            int sharedNonFlat = 0;
            foreach (CoplanarEdge e in emb2.Edges)
                if (e.AboveTri >= 0 && e.BelowTri >= 0) {
                    Assert.False(e.IsFlat);
                    sharedNonFlat++;
                }
            Assert.Equal(1, sharedNonFlat);
        }

        // ---- boundary_edges_conflict & on_closed_segment ----

        [Fact]
        public void BoundaryEdgesConflict_AllBranchesAndSignCombinations()
        {
            Setup(out ExactMeshArrangement arr, out _);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);
            MethodInfo conflict = typeof(ExactMeshCoplanarPlane).GetMethod("boundary_edges_conflict", Stat);
            bool Call(int a, int b, int c, int d) => (bool)conflict.Invoke(null, new object[] { arr, planeRef, a, b, c, d });

            int p0 = AddPoint(arr, 0, 0);
            int p1 = AddPoint(arr, 1, 0);
            int p2 = AddPoint(arr, 2, 0);
            int p3 = AddPoint(arr, 3, 0);
            int pUp = AddPoint(arr, 1, 2);
            int pDn = AddPoint(arr, 1, -2);
            int pL = AddPoint(arr, -1, 0);
            int pR = AddPoint(arr, 4, 0);
            int pFarUp = AddPoint(arr, 3, 2);
            int pFarDn = AddPoint(arr, 3, -2);

            // shared >= 2 (identical and reversed)
            Assert.True(Call(p0, p2, p0, p2));
            Assert.True(Call(p0, p2, p2, p0));

            // shared == 1: collinear overlapping vs opposite rays for all 4 endpoint pairings (a==c, a==d, b==c, b==d)
            Assert.True(Call(p0, p2, p0, p1));   // a==c, both > v
            Assert.True(Call(p0, p2, p1, p0));   // a==d, both > v
            Assert.True(Call(p2, p0, p0, p1));   // b==c, both > v
            Assert.True(Call(p2, p0, p1, p0));   // b==d, both > v
            Assert.True(Call(p2, p0, p2, p1));   // a==c, both < v
            Assert.False(Call(p1, p0, p1, p2));  // a==c, opposite rays
            Assert.False(Call(p1, p0, p2, p1));  // a==d, opposite rays
            Assert.False(Call(p0, p1, p1, p2));  // b==c, opposite rays
            Assert.False(Call(p0, p1, p2, p1));  // b==d, opposite rays
            Assert.False(Call(p0, p2, p0, pUp)); // non-collinear shared vertex

            // Proper crossings: all 4 orientation sign combinations of (o1, o2) and (o3, o4)
            Assert.True(Call(p0, p2, pUp, pDn)); // o1>0, o2<0, o3>0, o4<0
            Assert.True(Call(p0, p2, pDn, pUp)); // o1<0, o2>0, o3<0, o4>0
            Assert.True(Call(p2, p0, pUp, pDn)); // o1<0, o2>0, o3>0, o4<0
            Assert.True(Call(p2, p0, pDn, pUp)); // o1>0, o2<0, o3<0, o4>0

            // Non-crossing where one endpoint is collinear with the other segment's line, outside the closed segment
            Assert.False(Call(p0, p2, p3, pFarUp));   // o1 == 0, c outside [p0, p2]
            Assert.False(Call(p0, p2, pFarUp, p3));   // o2 == 0, d outside [p0, p2]
            Assert.False(Call(p3, pFarUp, p0, p2));   // o3 == 0, a outside [p3, pFarUp]
            Assert.False(Call(pFarUp, p3, p0, p2));   // o4 == 0, b outside [p3, pFarUp]
            Assert.False(Call(p0, p1, p2, p3));       // collinear disjoint
            Assert.False(Call(p0, p1, pFarUp, pFarDn)); // straddles line of (p0,p1) but misses segment

            // T-junctions for all 4 endpoint checks (o1..o4 == 0) in both p <_lex q and q <_lex p orders
            Assert.True(Call(p0, p2, p1, pUp));       // o1 == 0, c on (a,b)
            Assert.True(Call(p2, p0, p1, pUp));       // o1 == 0, reversed (a,b)
            Assert.True(Call(p0, p2, pUp, p1));       // o2 == 0, d on (a,b)
            Assert.True(Call(p2, p0, pUp, p1));       // o2 == 0, reversed
            Assert.True(Call(p1, pUp, p0, p2));       // o3 == 0, a on (c,d)
            Assert.True(Call(p1, pUp, p2, p0));       // o3 == 0, reversed (c,d)
            Assert.True(Call(pUp, p1, p0, p2));       // o4 == 0, b on (c,d)
            Assert.True(Call(pUp, p1, p2, p0));       // o4 == 0, reversed (c,d)
            Assert.False(Call(pL, p0, p2, pR));       // collinear disjoint with reversed endpoints
        }

        // ---- TrapLocation factories ----

        [Fact]
        public void TrapLocation_Factories_SetExactFields()
        {
            TrapLocation o = TrapLocation.Outside();
            Assert.Equal((TrapLocationKind.Outside, -1, -1, -1, -1, -1), (o.Kind, o.Triangle, o.EdgeIndex, o.VertexId, o.TriA, o.TriB));
            TrapLocation i = TrapLocation.Interior(7);
            Assert.Equal((TrapLocationKind.Interior, 7, -1, -1, 7, -1), (i.Kind, i.Triangle, i.EdgeIndex, i.VertexId, i.TriA, i.TriB));
            TrapLocation e = TrapLocation.Edge(3, 4, 5);
            Assert.Equal((TrapLocationKind.Edge, -1, 3, -1, 4, 5), (e.Kind, e.Triangle, e.EdgeIndex, e.VertexId, e.TriA, e.TriB));
            TrapLocation v = TrapLocation.Vertex(9);
            Assert.Equal((TrapLocationKind.Vertex, -1, -1, 9, -1, -1), (v.Kind, v.Triangle, v.EdgeIndex, v.VertexId, v.TriA, v.TriB));
        }

        // ---- Build & Locate guards + depthCap fallback ----

        [Fact]
        public void BuildAndLocate_ArgumentGuardsAndDepthCapFailure()
        {
            Setup(out ExactMeshArrangement arr, out CoplanarEmbeddingResult emb);
            Assert.Equal("arr", Assert.Throws<ArgumentNullException>(() => CoplanarTrapMap.Build(null, emb)).ParamName);
            Assert.Equal("embedding", Assert.Throws<ArgumentNullException>(() => CoplanarTrapMap.Build(arr, null)).ParamName);
            Assert.Equal("maxAttempts", Assert.Throws<ArgumentOutOfRangeException>(() => CoplanarTrapMap.Build(arr, emb, -1, 0)).ParamName);

            // Uncertified embedding guard
            var dup = new DMesh3();
            for (int k = 0; k < 2; ++k) {
                int a = dup.AppendVertex(new Vector3d(0, 0, 0));
                int b = dup.AppendVertex(new Vector3d(2, 0, 0));
                int c = dup.AppendVertex(new Vector3d(1, 2, 0));
                dup.AppendTriangle(a, b, c);
            }
            ExactMeshArrangement arrBad = BuildArrangement(dup);
            CoplanarEmbeddingResult bad = ExactMeshCoplanarPlane.CertifyEmbedding(
                arrBad, CoplanarPlaneRef.FromTriangle(arrBad, 0), new List<int>(arrBad.MeshTriangles[0]));
            Assert.False(bad.IsEmbedded);
            ArgumentException ex = Assert.Throws<ArgumentException>(() => CoplanarTrapMap.Build(arrBad, bad));
            Assert.Equal("embedding", ex.ParamName);
            Assert.Contains("certified embedded", ex.Message);

            // Empty embedding: NodeCount == 1, Edges empty, VerifyIntegrity true
            CoplanarEmbeddingResult emptyEmb = ExactMeshCoplanarPlane.CertifyEmbedding(arr, emb.PlaneRef, new int[0]);
            CoplanarTrapMap emptyMap = CoplanarTrapMap.Build(arr, emptyEmb);
            Assert.True(emptyMap.BuildSucceeded);
            Assert.Equal(1, emptyMap.NodeCount);
            Assert.Empty(emptyMap.Edges);
            Assert.True(emptyMap.VerifyIntegrity(arr, out _));

            // Normal succeeded map: NodeCount > 1, Edges populated, Locate(null) throws
            CoplanarTrapMap dflt = CoplanarTrapMap.Build(arr, emb);
            CoplanarTrapMap one = CoplanarTrapMap.Build(arr, emb, -1, 1);
            CoplanarTrapMap zero = CoplanarTrapMap.Build(arr, emb, 0);
            Assert.True(one.BuildSucceeded);
            Assert.Equal(1, one.Attempts);
            Assert.True(zero.BuildSucceeded);
            Assert.True(dflt.NodeCount > 1);
            Assert.Equal(emb.Edges.Count, dflt.Edges.Count);
            Assert.Equal(dflt.MaxDepth, zero.MaxDepth);
            Assert.Equal(dflt.NodeCount, zero.NodeCount);
            Assert.Equal("arr", Assert.Throws<ArgumentNullException>(() => dflt.Locate(null, 0)).ParamName);

            // Depth-cap failure across multiple attempts: tracks bestDepth, VerifyIntegrity returns true, Locate throws
            CoplanarTrapMap failed = CoplanarTrapMap.Build(arr, emb, depthCap: 1, maxAttempts: 4);
            Assert.False(failed.BuildSucceeded);
            Assert.Equal(4, failed.Attempts);
            Assert.Equal(-1, failed.SeedUsed);
            Assert.InRange(failed.MaxDepth, 2, int.MaxValue - 1);
            Assert.True(failed.VerifyIntegrity(arr, out string failErr));
            Assert.Null(failErr);
            InvalidOperationException ioe = Assert.Throws<InvalidOperationException>(() => failed.Locate(arr, 0));
            Assert.Contains("Cannot query", ioe.Message);
        }

        // ---- VerifyBoundaryCoveringDegree & VerifyCoveringDegree ----

        static CoplanarEdge[] MakeSquareBoundary(ExactMeshArrangement arr, in CoplanarPlaneRef planeRef, double x0, double y0, double x1, double y1, bool ccw)
        {
            int p00 = AddPoint(arr, x0, y0);
            int p10 = AddPoint(arr, x1, y0);
            int p11 = AddPoint(arr, x1, y1);
            int p01 = AddPoint(arr, x0, y1);
            // Bottom edge (p00->p10): CCW interior is above (AboveTri=1); CW interior is below (AboveTri=0).
            // Top edge (p01->p11): CCW interior is below (AboveTri=0); CW interior is above (AboveTri=1).
            // Left vertical (p00->p01): lex p00 < p01, interior to right => below in (u,v) for CCW (AboveTri=0).
            // Right vertical (p10->p11): lex p10 < p11, interior to left => above in (u,v) for CCW (AboveTri=1).
            int botUp = ccw ? 1 : 0;
            int topUp = ccw ? 0 : 1;
            int leftUp = ccw ? 0 : 1;
            int rightUp = ccw ? 1 : 0;
            return new[] {
                MakeLexEdge(arr, in planeRef, p00, p10, botUp, 1 - botUp),
                MakeLexEdge(arr, in planeRef, p01, p11, topUp, 1 - topUp),
                MakeLexEdge(arr, in planeRef, p00, p01, leftUp, 1 - leftUp),
                MakeLexEdge(arr, in planeRef, p10, p11, rightUp, 1 - rightUp)
            };
        }

        [Fact]
        public void VerifyBoundaryCoveringDegree_EmptyDepthCapNestedAndInvertedLoops()
        {
            Setup(out ExactMeshArrangement arr, out _);
            CoplanarPlaneRef planeRef = CoplanarPlaneRef.FromTriangle(arr, 0);

            // Empty boundary -> true
            Assert.True(CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, new CoplanarEdge[0], out CoplanarEmbeddingFailure fEmpty));
            Assert.Equal(CoplanarEmbeddingFailure.None, fEmpty);

            // Single CCW square with depthCap: 0 -> true
            CoplanarEdge[] sq = MakeSquareBoundary(arr, in planeRef, 0, 0, 4, 4, ccw: true);
            Assert.True(CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, sq, out CoplanarEmbeddingFailure fOk, depthCap: 0, maxAttempts: 1));
            Assert.Equal(CoplanarEmbeddingFailure.None, fOk);

            // Single CCW square with depthCap: 1 -> DepthCapExceeded
            Assert.False(CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, sq, out CoplanarEmbeddingFailure fCap, depthCap: 1, maxAttempts: 1));
            Assert.Equal(CoplanarEmbeddingFailure.DepthCapExceeded, fCap);

            // Single CW (inverted) square -> covering degree -1 -> CoveringDegreeExceedsOne
            CoplanarEdge[] sqCw = MakeSquareBoundary(arr, in planeRef, 0, 0, 4, 4, ccw: false);
            Assert.False(CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, sqCw, out CoplanarEmbeddingFailure fCw));
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, fCw);

            // Nested SAME-orientation squares -> covering degree 2 inside inner square -> CoveringDegreeExceedsOne
            var nestedSame = new List<CoplanarEdge>();
            nestedSame.AddRange(MakeSquareBoundary(arr, in planeRef, 0, 0, 6, 6, ccw: true));
            nestedSame.AddRange(MakeSquareBoundary(arr, in planeRef, 1, 1, 5, 5, ccw: true));
            Assert.False(CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, nestedSame.ToArray(), out CoplanarEmbeddingFailure fDeg2));
            Assert.Equal(CoplanarEmbeddingFailure.CoveringDegreeExceedsOne, fDeg2);

            // Nested CCW outer + CW hole + CCW island + staggered sibling square -> all covering degrees in {0, 1}, multiple trapezoids per edge
            var nestedValid = new List<CoplanarEdge>();
            nestedValid.AddRange(MakeSquareBoundary(arr, in planeRef, 0, 0, 10, 10, ccw: true));
            nestedValid.AddRange(MakeSquareBoundary(arr, in planeRef, 1, 1, 9, 9, ccw: false));
            nestedValid.AddRange(MakeSquareBoundary(arr, in planeRef, 2, 2, 4, 4, ccw: true));
            nestedValid.AddRange(MakeSquareBoundary(arr, in planeRef, 6, 2, 8, 8, ccw: true));
            Assert.True(CoplanarTrapMap.VerifyBoundaryCoveringDegree(arr, in planeRef, nestedValid.ToArray(), out CoplanarEmbeddingFailure fValid));
            Assert.Equal(CoplanarEmbeddingFailure.None, fValid);
        }

        // ---- SplitMix64 ----

        [Fact]
        public void SplitMix64_MatchesReferenceVectors()
        {
            MethodInfo sm = typeof(CoplanarTrapMap).GetMethod("splitmix64", Stat);
            object[] args = { 0UL };
            Assert.Equal(0xE220A8397B1DCDAFUL, (ulong)sm.Invoke(null, args));
            Assert.Equal(0x6E789E6AA1B965F4UL, (ulong)sm.Invoke(null, args));
            Assert.Equal(0x06C45D188009454FUL, (ulong)sm.Invoke(null, args));

            MethodInfo nb = typeof(CoplanarTrapMap).GetMethod("next_bounded", Stat);
            object[] a2 = { 0UL, 10 };
            Assert.Equal((int)(0xE220A8397B1DCDAFUL % 10UL), (int)nb.Invoke(null, a2));
            Assert.Equal((int)(0x6E789E6AA1B965F4UL % 10UL), (int)nb.Invoke(null, a2));
        }

        // ---- VerifyIntegrity failure branches & exact diagnostic messages ----

        [Fact]
        public void VerifyIntegrity_CleanMap_IsTrue()
        {
            Setup(out ExactMeshArrangement arr, out CoplanarEmbeddingResult emb);
            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            Assert.True(map.VerifyIntegrity(arr, out string err));
            Assert.Null(err);
        }

        static string Fails(Action<CoplanarTrapMap, List<int>> corrupt, out bool result)
        {
            Setup(out ExactMeshArrangement arr, out CoplanarEmbeddingResult emb);
            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            corrupt(map, ActiveTraps(map));
            result = map.VerifyIntegrity(arr, out string err);
            return err;
        }

        [Fact]
        public void VerifyIntegrity_LeftPNotLexBeforeRightP_IncludingPointZero_FailsWithExactMessage()
        {
            int badTrap = -1;
            string err = Fails((map, act) => {
                badTrap = act[0];
                // Force both LeftP == 0 and RightP == 0 (point ID 0) so LeftP >= 0 and RightP >= 0 boundaries are both exercised
                SetTrapField(map, badTrap, "LeftP", 0);
                SetTrapField(map, badTrap, "RightP", 0);
            }, out bool ok);
            Assert.False(ok);
            Assert.Equal("Trapezoid " + badTrap + " does not satisfy LeftP <_lex RightP.", err);
        }

        [Fact]
        public void VerifyIntegrity_TriangleOwnershipMismatch_FailsWithExactMessage()
        {
            int badTrap = -1;
            int expectedTri = -1;
            string err = Fails((map, act) => {
                badTrap = act[0];
                expectedTri = (int)GetTrapField(map, badTrap, "TriangleId");
                SetTrapField(map, badTrap, "TriangleId", 987654);
            }, out bool ok);
            Assert.False(ok);
            Assert.Equal("Trapezoid " + badTrap + " has mismatched top/bottom triangle ownership (" + expectedTri + " vs " + expectedTri + ").", err);
        }

        [Theory]
        [InlineData(0)]   // negative
        [InlineData(1)]   // == nodes.Length
        [InlineData(2)]   // root (internal node), not a leaf
        [InlineData(3)]   // another trapezoid's leaf (wrong Ref)
        public void VerifyIntegrity_BadLeafBackPointer_FailsWithExactMessage(int variant)
        {
            int badTrap = -1;
            string err = Fails((map, act) => {
                badTrap = act[0];
                int v;
                if (variant == 0) v = -1;
                else if (variant == 1) v = map.NodeCount;
                else if (variant == 2) v = 0;
                else v = (int)GetTrapField(map, act[1], "LeafNode");
                SetTrapField(map, badTrap, "LeafNode", v);
            }, out bool ok);
            Assert.False(ok);
            Assert.Equal("Trapezoid " + badTrap + " leaf back-pointer is invalid.", err);
        }

        [Theory]
        [InlineData("UpperRight", true, 0)]
        [InlineData("LowerRight", true, 0)]
        [InlineData("UpperLeft", false, 0)]
        [InlineData("LowerLeft", false, 0)]
        [InlineData("UpperRight", true, 1)]
        [InlineData("LowerRight", true, 1)]
        [InlineData("UpperLeft", false, 1)]
        [InlineData("LowerLeft", false, 1)]
        public void VerifyIntegrity_BadInactiveOrOutOfRangeNeighbor_FailsWithExactMessage(string field, bool right, int variant)
        {
            int badTrap = -1;
            int badNb = -1;
            string err = Fails((map, act) => {
                // Find an active trapezoid whose target slot is currently -1 so overwriting it does not break an earlier trapezoid's back-pointer.
                foreach (int t in act) {
                    if ((int)GetTrapField(map, t, field) == -1) {
                        badTrap = t;
                        break;
                    }
                }
                Assert.True(badTrap >= 0);
                badNb = variant == 0 ? TrapCount(map) : 0; // trap 0 is always split/inactive on Grid2
                SetTrapField(map, badTrap, field, badNb);
            }, out bool ok);
            Assert.False(ok);
            Assert.Equal(
                "Trapezoid " + badTrap + (right ? " references inactive right neighbor " : " references inactive left neighbor ") + badNb + ".",
                err);
        }

        [Theory]
        [InlineData("UpperRight", true)]
        [InlineData("LowerRight", true)]
        [InlineData("UpperLeft", false)]
        [InlineData("LowerLeft", false)]
        public void VerifyIntegrity_NeighborDoesNotPointBack_FailsWithExactMessage(string field, bool right)
        {
            int badTrap = -1;
            int badNb = -1;
            string err = Fails((map, act) => {
                // Choose an active trapezoid a whose target slot is currently -1, and an active trapezoid b != a that does not link back to a.
                foreach (int a in act) {
                    if ((int)GetTrapField(map, a, field) != -1)
                        continue;
                    foreach (int b in act) {
                        if (a == b) continue;
                        bool back = right
                            ? ((int)GetTrapField(map, b, "UpperLeft") == a || (int)GetTrapField(map, b, "LowerLeft") == a)
                            : ((int)GetTrapField(map, b, "UpperRight") == a || (int)GetTrapField(map, b, "LowerRight") == a);
                        if (back) continue;
                        badTrap = a;
                        badNb = b;
                        SetTrapField(map, a, field, b);
                        return;
                    }
                }
                throw new InvalidOperationException("no candidate");
            }, out bool ok);
            Assert.False(ok);
            Assert.Equal(
                "Trapezoid " + badTrap + (right ? " right neighbor " : " left neighbor ") + badNb + " does not point back.",
                err);
        }

        [Fact]
        public void VerifyIntegrity_ActiveCountMismatch_FailsWithExactMessage()
        {
            Setup(out ExactMeshArrangement arr, out CoplanarEmbeddingResult emb);
            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            int actual = map.TrapezoidCount;
            SetBacking(map, "TrapezoidCount", actual + 1);
            Assert.False(map.VerifyIntegrity(arr, out string err));
            Assert.Equal("Active trapezoid count mismatch (" + actual + " vs " + (actual + 1) + ").", err);
        }

        [Fact]
        public void VerifyIntegrity_MaxDepthMismatch_FailsWithExactMessage()
        {
            Setup(out ExactMeshArrangement arr, out CoplanarEmbeddingResult emb);
            CoplanarTrapMap map = CoplanarTrapMap.Build(arr, emb);
            int actual = map.MaxDepth;
            SetBacking(map, "MaxDepth", actual + 1);
            Assert.False(map.VerifyIntegrity(arr, out string err));
            Assert.Equal("DAG MaxDepth mismatch (" + actual + " vs " + (actual + 1) + ").", err);
        }
    }
}
