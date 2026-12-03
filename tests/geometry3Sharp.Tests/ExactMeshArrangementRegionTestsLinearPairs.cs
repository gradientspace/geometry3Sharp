using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using g3;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 5 (4B-1) Commit 2b (docs/design/COPLANAR_REGION_CLIPPING.md section 10):
    /// Region-Proxy 3D BVH + deduplicated non-coplanar walks with LinearCoplanarPairs = true vs false.
    /// Verifies bit-identical SHA-256 ExactMeshBoolean.Result, exact SelfIntersectingPairs and IntersectingPairs,
    /// N-B5 needed flags, N-S1 vertex-shortcut and two-plane apex counts, small-component no-double-count,
    /// non-embedded fallback, SelfIntersections = false fallback, culling, invariance, reuse, and determinism.
    /// </summary>
    public class ExactMeshArrangementRegionTestsLinearPairs
    {
        static string MeshHash(DMesh3 mesh)
        {
            if (mesh == null)
                return "null";
            using (var sha = SHA256.Create()) {
                var buf = new List<byte>(mesh.VertexCount * 24 + mesh.TriangleCount * 12 + 16);
                void PutInt(int v)
                {
                    buf.Add((byte)v); buf.Add((byte)(v >> 8)); buf.Add((byte)(v >> 16)); buf.Add((byte)(v >> 24));
                }
                void PutDouble(double d)
                {
                    long bits = BitConverter.DoubleToInt64Bits(d);
                    for (int s = 0; s < 64; s += 8)
                        buf.Add((byte)(bits >> s));
                }
                PutInt(mesh.VertexCount);
                PutInt(mesh.TriangleCount);
                foreach (int vid in mesh.VertexIndices()) {
                    PutInt(vid);
                    Vector3d p = mesh.GetVertex(vid);
                    PutDouble(p.x); PutDouble(p.y); PutDouble(p.z);
                }
                foreach (int tid in mesh.TriangleIndices()) {
                    PutInt(tid);
                    Index3i t = mesh.GetTriangle(tid);
                    PutInt(t.a); PutInt(t.b); PutInt(t.c);
                }
                byte[] hash = sha.ComputeHash(buf.ToArray());
                return BitConverter.ToString(hash).Replace("-", "");
            }
        }

        // Procedural subdivided box [x0,x1]x[y0,y1]x[z0,z1] with n x n quads per face (2*n*n triangles per face).
        static DMesh3 GridBox(double x0, double y0, double z0, double x1, double y1, double z1, int n, bool flipDiagonals = false)
        {
            var m = new DMesh3();
            var key = new Dictionary<(int, int, int), int>();
            int V(int i, int j, int k)
            {
                if (key.TryGetValue((i, j, k), out int id)) return id;
                double x = x0 + (x1 - x0) * i / n;
                double y = y0 + (y1 - y0) * j / n;
                double z = z0 + (z1 - z0) * k / n;
                return key[(i, j, k)] = m.AppendVertex(new Vector3d(x, y, z));
            }
            void Quad(int a, int b, int c, int d, int idx)
            {
                bool alt = ((idx & 1) == 1) ^ flipDiagonals;
                if (!alt) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
                else { m.AppendTriangle(a, b, d); m.AppendTriangle(b, c, d); }
            }
            for (int i = 0; i < n; ++i)
                for (int j = 0; j < n; ++j) {
                    Quad(V(i, j, 0), V(i, j + 1, 0), V(i + 1, j + 1, 0), V(i + 1, j, 0), i + j);
                    Quad(V(i, j, n), V(i + 1, j, n), V(i + 1, j + 1, n), V(i, j + 1, n), i + j);
                    Quad(V(0, i, j), V(0, i, j + 1), V(0, i + 1, j + 1), V(0, i + 1, j), i + j);
                    Quad(V(n, i, j), V(n, i + 1, j), V(n, i + 1, j + 1), V(n, i, j + 1), i + j);
                    Quad(V(i, 0, j), V(i + 1, 0, j), V(i + 1, 0, j + 1), V(i, 0, j + 1), i + j);
                    Quad(V(i, n, j), V(i, n, j + 1), V(i + 1, n, j + 1), V(i + 1, n, j), i + j);
                }
            return m;
        }

        // Closed cylinder with n-gon fan caps (each cap is a high-degree vertex fan >= K_min).
        static DMesh3 CappedCylinder(double cx, double cy, double z0, double z1, double radius, int n)
        {
            var m = new DMesh3();
            int cBot = m.AppendVertex(new Vector3d(cx, cy, z0));
            int cTop = m.AppendVertex(new Vector3d(cx, cy, z1));
            var bot = new int[n];
            var top = new int[n];
            for (int i = 0; i < n; ++i) {
                double ang = 2.0 * Math.PI * i / n;
                double x = cx + radius * Math.Cos(ang);
                double y = cy + radius * Math.Sin(ang);
                bot[i] = m.AppendVertex(new Vector3d(x, y, z0));
                top[i] = m.AppendVertex(new Vector3d(x, y, z1));
            }
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                m.AppendTriangle(cBot, bot[j], bot[i]);
                m.AppendTriangle(cTop, top[i], top[j]);
                m.AppendTriangle(bot[i], bot[j], top[j]);
                m.AppendTriangle(bot[i], top[j], top[i]);
            }
            return m;
        }

        static DMesh3 FanSheet(int wedges, Func<double, double, Vector3d> map, double radius = 4.0)
        {
            var m = new DMesh3();
            int c = m.AppendVertex(map(0, 0));
            var ring = new int[wedges];
            for (int i = 0; i < wedges; ++i) {
                double ang = 2.0 * Math.PI * i / wedges;
                ring[i] = m.AppendVertex(map(radius * Math.Cos(ang), radius * Math.Sin(ang)));
            }
            for (int i = 0; i < wedges; ++i)
                m.AppendTriangle(c, ring[i], ring[(i + 1) % wedges]);
            return m;
        }

        static bool AssertArrangementMatchesLegacy(List<DMesh3> meshes, bool selfIntersections = true, bool selfJoin = true,
            bool? expectLinear = null, string label = "")
        {
            var leg = new ExactMeshArrangement(meshes) {
                SelfIntersections = selfIntersections,
                RegionClipping = true,
                LinearCoplanarPairs = false,
                SelfJoin = selfJoin
            };
            var lin = new ExactMeshArrangement(meshes) {
                SelfIntersections = selfIntersections,
                RegionClipping = true,
                LinearCoplanarPairs = true,
                SelfJoin = selfJoin
            };
            leg.Compute();
            lin.Compute();

            if (expectLinear.HasValue)
                Assert.Equal(expectLinear.Value, lin.UsedLinearCoplanarPairs);
            Assert.True(leg.SelfIntersectingPairs == lin.SelfIntersectingPairs,
                $"{label}: SelfIntersectingPairs legacy={leg.SelfIntersectingPairs} linear={lin.SelfIntersectingPairs}");
            if (lin.HasActiveCoplanarPlanes) {
                Assert.True(lin.IntersectingPairs <= leg.IntersectingPairs && lin.IntersectingPairs >= lin.SelfIntersectingPairs,
                    $"{label}: active coplanar IntersectingPairs legacy={leg.IntersectingPairs} linear={lin.IntersectingPairs} self={lin.SelfIntersectingPairs}");
            } else {
                Assert.True(leg.IntersectingPairs == lin.IntersectingPairs,
                    $"{label}: IntersectingPairs legacy={leg.IntersectingPairs} linear={lin.IntersectingPairs}");
            }
            Assert.True(leg.Output.Count == lin.Output.Count,
                $"{label}: Output.Count legacy={leg.Output.Count} linear={lin.Output.Count}");
            return lin.UsedLinearCoplanarPairs;
        }

        static ExactMeshBoolean AssertBooleanBitIdentical(List<DMesh3> meshes, ExactMeshBoolean.Operations op,
            bool allowOpen = false, bool? expectLinear = null, string label = "")
        {
            var leg = new ExactMeshBoolean(meshes, op) {
                AllowOpenMeshes = allowOpen,
                ArrangementLinearCoplanarPairs = false
            };
            var lin = new ExactMeshBoolean(meshes, op) {
                AllowOpenMeshes = allowOpen,
                ArrangementLinearCoplanarPairs = true
            };
            bool okLeg = leg.Compute();
            bool okLin = lin.Compute();
            Assert.Equal(okLeg, okLin);
            Assert.Equal(leg.Status, lin.Status);
            if (expectLinear.HasValue)
                Assert.True(lin.Arrangement != null && lin.Arrangement.UsedLinearCoplanarPairs == expectLinear.Value,
                    $"{label}: expected UsedLinearCoplanarPairs={expectLinear.Value}, got {lin.Arrangement?.UsedLinearCoplanarPairs}");
            Assert.Equal(leg.SelfIntersectingPairs, lin.SelfIntersectingPairs);
            Assert.Equal(leg.RoundingClean, lin.RoundingClean);
            Assert.True(lin.IntersectingPairs >= 0 && lin.IntersectingPairs <= leg.IntersectingPairs,
                $"{label}: Boolean.IntersectingPairs legacy={leg.IntersectingPairs} linear={lin.IntersectingPairs}");
            Assert.Equal(MeshHash(leg.Result), MeshHash(lin.Result));
            if (okLin && lin.Result != null && allowOpen == false && lin.Result.TriangleCount > 0) {
                Assert.True(lin.Result.IsClosed(), $"{label}: result not closed");
            }
            return lin;
        }

        [Theory]
        [InlineData(0, 4)]
        [InlineData(4, 8)]
        [InlineData(8, 12)]
        public void GridBoxPairs_AllOperations_BitIdenticalAndExactCounts(int seedFrom, int seedTo)
        {
            for (int seed = seedFrom; seed < seedTo; ++seed) {
                ulong s = 0x9E3779B97F4A7C15UL * (ulong)(seed + 1);
                int Next(int bound) { s ^= s << 13; s ^= s >> 7; s ^= s << 17; return (int)(s % (ulong)bound); }
                int na = 2 + Next(3);
                int nb = 2 + Next(3);
                double ox = Next(3) - 1, oy = Next(3) - 1, oz = Next(3) - 1;
                DMesh3 a = GridBox(0, 0, 0, 2, 2, 2, na, false);
                DMesh3 b = GridBox(ox, oy, oz, 2 + ox, 2 + oy, 2 + oz, nb, Next(2) == 1);
                var inputs = new List<DMesh3> { a, b };

                AssertArrangementMatchesLegacy(inputs, expectLinear: true, label: $"seed {seed}");
                AssertBooleanBitIdentical(inputs, ExactMeshBoolean.Operations.Union, expectLinear: true, label: $"seed {seed} Union");
                AssertBooleanBitIdentical(inputs, ExactMeshBoolean.Operations.Intersection, expectLinear: true, label: $"seed {seed} Intersection");
                AssertBooleanBitIdentical(inputs, ExactMeshBoolean.Operations.Difference, expectLinear: true, label: $"seed {seed} Difference");
            }
        }

        [Fact]
        public void NB5_BoxOverlapWithoutIntersection_AndSameMeshRimStrip_ExactRegionOf()
        {
            // (1) Cross-mesh N-B5 (kills disabling any_in_proxy_needed):
            // Certified L-shaped cap on z=0 (6 tris >= K_min) covering [0,2]x[0,1] U [0,1]x[1,2] (empty notch [1,2]x[1,2]).
            var cap = new DMesh3();
            int[,] g = new int[3, 3];
            for (int y = 0; y <= 2; ++y)
                for (int x = 0; x <= 2; ++x)
                    g[x, y] = cap.AppendVertex(new Vector3d(x, y, 0));
            void Cell(int x, int y)
            {
                cap.AppendTriangle(g[x, y], g[x + 1, y], g[x + 1, y + 1]);
                cap.AppendTriangle(g[x, y], g[x + 1, y + 1], g[x, y + 1]);
            }
            Cell(0, 0); Cell(1, 0); Cell(0, 1);

            // Non-certified mesh B has 2 exact-coplanar triangles (< K_min=4) on the dyadic slanted plane x + y - z = 2.5:
            //   - T_bridge = (b0, b1, b2) misses cap in 3D (T_bridge ∩ {z=0} is [(1.375,1.125),(1.0625,1.4375)] strictly in notch x>1,y>1),
            //     yet its AABB [0.875,1.625]x[1.125,1.75]x[-0.125,0.25] overlaps cell (0,1) with !separated(cell(0,1), T_bridge).
            //   - T_hit = (b0, b2, b3) crosses cell (0,1) at z=0 and shares flat edge (b0, b2) with T_bridge.
            // Without N-B5, needed[T_bridge] stays false and T_bridge / T_hit split into two regions instead of one.
            Vector3d OnSlant(double x, double y) => new Vector3d(x, y, x + y - 2.5);
            var bMesh = new DMesh3();
            int b0 = bMesh.AppendVertex(OnSlant(1.25, 1.125));  // z = -0.125
            int b1 = bMesh.AppendVertex(OnSlant(1.625, 1.125)); // z = +0.25
            int b2 = bMesh.AppendVertex(OnSlant(0.875, 1.75));  // z = +0.125
            int b3 = bMesh.AppendVertex(OnSlant(0.5, 1.75));    // z = -0.25
            bMesh.AppendTriangle(b0, b1, b2);
            bMesh.AppendTriangle(b0, b2, b3);

            var leg = new ExactMeshArrangement(new List<DMesh3> { cap, bMesh }) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = false };
            var lin = new ExactMeshArrangement(new List<DMesh3> { cap, bMesh }) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = true };
            leg.Compute();
            lin.Compute();
            Assert.True(lin.UsedLinearCoplanarPairs);
            Assert.Equal(leg.SelfIntersectingPairs, lin.SelfIntersectingPairs);
            Assert.Equal(leg.IntersectingPairs, lin.IntersectingPairs);
            int tb0 = leg.MeshTriangles[1][0], tb1 = leg.MeshTriangles[1][1];
            Assert.Equal(leg.RegionOf[tb0], leg.RegionOf[tb1]); // legacy joins T_bridge & T_hit into ONE region!
            Assert.Equal(leg.RegionOf[tb0], lin.RegionOf[tb0]);
            Assert.Equal(leg.RegionOf[tb1], lin.RegionOf[tb1]);

            // (2) Same-mesh rim strip (kills replacing !touch_only with !separated in any_in_proxy_needed):
            // Only 2 coplanar side triangles (< K_min=4, so non-certified!) sharing ONLY a rim edge with the certified cap.
            // Legacy has touch_only == true => needed[S0]=needed[S1]=false => S0 and S1 stay TWO singleton regions!
            var rimMesh = new DMesh3(cap);
            int s0 = rimMesh.AppendVertex(new Vector3d(0, 0, -1));
            int s1 = rimMesh.AppendVertex(new Vector3d(1, 0, -1));
            rimMesh.AppendTriangle(g[0, 0], s0, s1);
            rimMesh.AppendTriangle(g[0, 0], s1, g[1, 0]);
            var legRim = new ExactMeshArrangement(new List<DMesh3> { rimMesh }) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = false };
            var linRim = new ExactMeshArrangement(new List<DMesh3> { rimMesh }) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = true };
            legRim.Compute();
            linRim.Compute();
            Assert.True(linRim.UsedLinearCoplanarPairs);
            Assert.Equal(0, linRim.SelfIntersectingPairs);
            Assert.Equal(legRim.IntersectingPairs, linRim.IntersectingPairs);
            int ts0 = legRim.MeshTriangles[0][6], ts1 = legRim.MeshTriangles[0][7];
            Assert.NotEqual(legRim.RegionOf[ts0], legRim.RegionOf[ts1]); // legacy leaves S0, S1 un-merged (needed == false)!
            Assert.Equal(legRim.RegionOf[ts0], linRim.RegionOf[ts0]);
            Assert.Equal(legRim.RegionOf[ts1], linRim.RegionOf[ts1]);
        }

        [Fact]
        public void ThreeMeshCoplanarStack_AndInteriorBoxPiercingLargeCap_BitIdentical()
        {
            // Huge subdivided cap (10x10) pierced strictly in its interior by a tiny subdivided box (tests clip_line_to_box
            // where the cut misses all outer boundary edges of the large cap) plus a third coplanar flush box.
            DMesh3 big = GridBox(0, 0, 0, 10, 10, 2, 5, false);
            DMesh3 tinyPiercer = GridBox(4.5, 4.5, 1.0, 5.5, 5.5, 3.0, 2, true);
            DMesh3 flushTop = GridBox(1.0, 1.0, 2.0, 8.0, 8.0, 4.0, 3, false);

            var pair = new List<DMesh3> { big, tinyPiercer };
            AssertArrangementMatchesLegacy(pair, expectLinear: true, label: "big+tinyPiercer");
            AssertBooleanBitIdentical(pair, ExactMeshBoolean.Operations.Union, label: "big+tinyPiercer Union");
            AssertBooleanBitIdentical(pair, ExactMeshBoolean.Operations.Difference, label: "big+tinyPiercer Difference");

            var triple = new List<DMesh3> { big, tinyPiercer, flushTop };
            AssertArrangementMatchesLegacy(triple, expectLinear: true, label: "triple");
            AssertBooleanBitIdentical(triple, ExactMeshBoolean.Operations.Union, label: "triple Union");
        }

        [Fact]
        public void HighDegreeFanApex_CrossMeshAndSameMesh_ExactNS1PairCounts()
        {
            // Cross-mesh: a 24-wedge certified fan on z=0 touched at its apex (0,0,0) by a non-coplanar triangle
            // (a) with the apex as a corner of W, and (b) with the apex strictly inside an edge of W (not a corner of W).
            DMesh3 fan = FanSheet(24, (u, v) => new Vector3d(u, v, 0));

            var wCorner = new DMesh3();
            int a0 = wCorner.AppendVertex(new Vector3d(0, 0, 0));
            int a1 = wCorner.AppendVertex(new Vector3d(1, 0, 2));
            int a2 = wCorner.AppendVertex(new Vector3d(0, 1, 2));
            wCorner.AppendTriangle(a0, a1, a2);
            AssertArrangementMatchesLegacy(new List<DMesh3> { fan, wCorner }, expectLinear: true, label: "cross fan apex corner");

            var wMidEdge = new DMesh3();
            int b0 = wMidEdge.AppendVertex(new Vector3d(-1, 0, 0));
            int b1 = wMidEdge.AppendVertex(new Vector3d(1, 0, 0));
            int b2 = wMidEdge.AppendVertex(new Vector3d(0, 0, 2));
            wMidEdge.AppendTriangle(b0, b1, b2);
            AssertArrangementMatchesLegacy(new List<DMesh3> { fan, wMidEdge }, expectLinear: true, label: "cross fan apex mid-edge");

            // Same-mesh: fan + non-coplanar triangle in ONE mesh touching the apex (not a corner of W -> SelfIntersectingPairs += degree!)
            var sameMid = new DMesh3(fan);
            int s0 = sameMid.AppendVertex(new Vector3d(-0.5, -0.5, 0));
            int s1 = sameMid.AppendVertex(new Vector3d(0.5, 0.5, 0));
            int s2 = sameMid.AppendVertex(new Vector3d(0, 0, 3));
            sameMid.AppendTriangle(s0, s1, s2);
            AssertArrangementMatchesLegacy(new List<DMesh3> { sameMid }, expectLinear: true, label: "same-mesh fan apex mid-edge");

            // Same-mesh: fan + non-coplanar triangle sharing the apex corner only (touch_only == true -> 0 self pairs!)
            var sameCorner = new DMesh3(fan);
            int c0 = sameCorner.AppendVertex(new Vector3d(0, 0, 0));
            int c1 = sameCorner.AppendVertex(new Vector3d(1, 0, 2));
            int c2 = sameCorner.AppendVertex(new Vector3d(0, 1, 2));
            sameCorner.AppendTriangle(c0, c1, c2);
            AssertArrangementMatchesLegacy(new List<DMesh3> { sameCorner }, expectLinear: true, label: "same-mesh fan apex shared corner");
        }

        [Fact]
        public void TwoPerpendicularFansMeetingAtSharedApex_CrossMeshAndSameMesh_ExactNS1PairCounts()
        {
            // Two certified high-degree fans on z=0 and y=0 meeting at their shared apex (0,0,0):
            // exercises the 1D line sweep PointA x PointB, PointA x ActiveB, ActiveA x PointB, ActiveA x ActiveB.
            DMesh3 fanZ = FanSheet(20, (u, v) => new Vector3d(u, v, 0), radius: 3.0);
            DMesh3 fanY = FanSheet(16, (u, v) => new Vector3d(u, 0, v), radius: 3.0);
            AssertArrangementMatchesLegacy(new List<DMesh3> { fanZ, fanY }, expectLinear: true, label: "cross two fans");

            // Same mesh: both fans in one mesh (shared apex + crossing along x-axis).
            var both = new DMesh3(fanZ);
            int[] map = new int[fanY.MaxVertexID];
            foreach (int vid in fanY.VertexIndices())
                map[vid] = both.AppendVertex(fanY.GetVertex(vid));
            foreach (int tid in fanY.TriangleIndices()) {
                Index3i t = fanY.GetTriangle(tid);
                both.AppendTriangle(map[t.a], map[t.b], map[t.c]);
            }
            AssertArrangementMatchesLegacy(new List<DMesh3> { both }, expectLinear: true, label: "same-mesh two fans");

            // Two fans touching ONLY at their shared apex (fanZ in y <= 0? Use shifted triangle cones on z=0 and z=x).
            DMesh3 capA = CappedCylinder(0, 0, 0, 2, 2.0, 24);
            DMesh3 capB = CappedCylinder(0.25, 0.0, 0, 2, 2.0, 24);
            AssertArrangementMatchesLegacy(new List<DMesh3> { capA, capB }, expectLinear: true, label: "shifted cylinders");
            AssertBooleanBitIdentical(new List<DMesh3> { capA, capB }, ExactMeshBoolean.Operations.Union, label: "shifted cylinders Union");
            AssertBooleanBitIdentical(new List<DMesh3> { capA, capB }, ExactMeshBoolean.Operations.Difference, label: "shifted cylinders Diff");
        }

        [Fact]
        public void SmallCertifiedComponentNextToLargeProxy_NoDoubleCounting()
        {
            // One mesh has a large certified component (>= 4 tris) AND a small 2-triangle component (< 4 tris) on z=0,
            // plus a non-coplanar cutter slicing across BOTH components (same-mesh and cross-mesh).
            var m = new DMesh3();
            // Large component: 2x2 grid (8 tris) on [0,2]x[0,2]x{0}
            int[,] g = new int[3, 3];
            for (int y = 0; y <= 2; ++y)
                for (int x = 0; x <= 2; ++x)
                    g[x, y] = m.AppendVertex(new Vector3d(x, y, 0));
            for (int y = 0; y < 2; ++y)
                for (int x = 0; x < 2; ++x) {
                    m.AppendTriangle(g[x, y], g[x + 1, y], g[x + 1, y + 1]);
                    m.AppendTriangle(g[x, y], g[x + 1, y + 1], g[x, y + 1]);
                }
            // Small component: 2 triangles (< K_min=4) on [3,4]x[0,1]x{0}
            int s0 = m.AppendVertex(new Vector3d(3, 0, 0));
            int s1 = m.AppendVertex(new Vector3d(4, 0, 0));
            int s2 = m.AppendVertex(new Vector3d(4, 1, 0));
            int s3 = m.AppendVertex(new Vector3d(3, 1, 0));
            m.AppendTriangle(s0, s1, s2);
            m.AppendTriangle(s0, s2, s3);

            // Non-coplanar cutter slicing from (-1, 0.5, -1) to (5, 0.5, 1) across both components.
            var cutter = new DMesh3();
            int c0 = cutter.AppendVertex(new Vector3d(-1, 0.5, -1));
            int c1 = cutter.AppendVertex(new Vector3d(5, 0.5, -1));
            int c2 = cutter.AppendVertex(new Vector3d(5, 0.5, 1));
            int c3 = cutter.AppendVertex(new Vector3d(-1, 0.5, 1));
            cutter.AppendTriangle(c0, c1, c2);
            cutter.AppendTriangle(c0, c2, c3);

            AssertArrangementMatchesLegacy(new List<DMesh3> { m, cutter }, expectLinear: true, label: "cross small+large");

            // Also test same-mesh: add the cutter triangles into m itself.
            var same = new DMesh3(m);
            int sc0 = same.AppendVertex(new Vector3d(-1, 0.5, -1));
            int sc1 = same.AppendVertex(new Vector3d(5, 0.5, -1));
            int sc2 = same.AppendVertex(new Vector3d(5, 0.5, 1));
            int sc3 = same.AppendVertex(new Vector3d(-1, 0.5, 1));
            same.AppendTriangle(sc0, sc1, sc2);
            same.AppendTriangle(sc0, sc2, sc3);
            AssertArrangementMatchesLegacy(new List<DMesh3> { same }, expectLinear: true, label: "same small+large");
        }

        [Fact]
        public void NonEmbeddedPlaneAndSelfIntersectionsFalse_FallBackBitIdentically()
        {
            // Self-overlapping planar triangles on z=0: E1 rejects, falls back to legacy.
            DMesh3 box = GridBox(0, 0, 0, 2, 2, 2, 2, false);
            var overlap = new DMesh3(box);
            int v0 = overlap.AppendVertex(new Vector3d(0.2, 0.2, 2.0));
            int v1 = overlap.AppendVertex(new Vector3d(1.8, 0.2, 2.0));
            int v2 = overlap.AppendVertex(new Vector3d(0.2, 1.8, 2.0));
            overlap.AppendTriangle(v0, v1, v2);
            DMesh3 other = GridBox(0.5, 0.5, 1.0, 2.5, 2.5, 3.0, 2, true);

            AssertArrangementMatchesLegacy(new List<DMesh3> { overlap, other }, selfIntersections: true, expectLinear: true, label: "partial non-embedded E1 fail");
            AssertArrangementMatchesLegacy(new List<DMesh3> { box, other }, selfIntersections: false, expectLinear: false, label: "SelfIntersections=false");
            AssertArrangementMatchesLegacy(new List<DMesh3> { box, other }, selfIntersections: true, selfJoin: false, expectLinear: true, label: "SelfJoin=false");
        }

        static DMesh3 SubdivideTriangles(DMesh3 src)
        {
            var dst = new DMesh3();
            var vmap = new Dictionary<int, int>();
            foreach (int vid in src.VertexIndices())
                vmap[vid] = dst.AppendVertex(src.GetVertex(vid));
            var mid = new Dictionary<long, int>();
            int Mid(int a, int b)
            {
                int lo = a < b ? a : b, hi = a < b ? b : a;
                long k = ((long)lo << 32) | (uint)hi;
                if (mid.TryGetValue(k, out int m)) return m;
                Vector3d p = 0.5 * (dst.GetVertex(lo) + dst.GetVertex(hi));
                return mid[k] = dst.AppendVertex(p);
            }
            foreach (int tid in src.TriangleIndices()) {
                Index3i t = src.GetTriangle(tid);
                int a = vmap[t.a], b = vmap[t.b], c = vmap[t.c];
                int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                dst.AppendTriangle(a, ab, ca);
                dst.AppendTriangle(ab, b, bc);
                dst.AppendTriangle(ca, bc, c);
                dst.AppendTriangle(ab, bc, ca);
            }
            return dst;
        }

        [Fact]
        public void BooleanFuzzCases_AllFamilies_BitIdenticalHashAndCounts()
        {
            var families = BooleanFuzzCases.ClosedFamilies
                .Append(BooleanFuzzCases.OpenFamily)
                .Append(BooleanFuzzCases.FlatEdgeFamily)
                .ToList();
            int checkedCases = 0;
            int linearSubdivArr = 0, linearSubdivBool = 0;
            foreach (string family in families) {
                for (int seed = 0; seed < 3; ++seed) {
                    FuzzCase c = BooleanFuzzCases.Make(family, seed);
                    var inputs = new List<DMesh3> { c.A, c.B };
                    AssertArrangementMatchesLegacy(inputs, label: $"{family}#{seed}");
                    AssertBooleanBitIdentical(inputs, ExactMeshBoolean.Operations.Union, allowOpen: c.Open, label: $"{family}#{seed} Union");
                    AssertBooleanBitIdentical(inputs, ExactMeshBoolean.Operations.Difference, allowOpen: c.Open, label: $"{family}#{seed} Diff");
                    checkedCases++;

                    // Raw box fuzz cases have 2 triangles per face (< LinearProxyMinSize = 4); midpoint-subdividing
                    // turns axis-aligned faces into 8-triangle coplanar regions so the linear path actually runs.
                    if (seed == 0 && family != "rotated" && family != "generic") {
                        var subInputs = new List<DMesh3> { SubdivideTriangles(c.A), SubdivideTriangles(c.B) };
                        bool expectLin = family == "coplanar" || family == "shared" || family == "slab" || family == BooleanFuzzCases.FlatEdgeFamily;
                        if (AssertArrangementMatchesLegacy(subInputs, expectLinear: expectLin ? (bool?)true : null, label: $"{family}#0 subdiv"))
                            linearSubdivArr++;
                        ExactMeshBoolean subU = AssertBooleanBitIdentical(subInputs, ExactMeshBoolean.Operations.Union, allowOpen: c.Open,
                            expectLinear: expectLin ? (bool?)true : null, label: $"{family}#0 subdiv Union");
                        if (subU.Arrangement != null && subU.Arrangement.UsedLinearCoplanarPairs)
                            linearSubdivBool++;
                    }
                }
            }
            Assert.True(checkedCases >= 15);
            Assert.True(linearSubdivArr >= 4, $"expected >= 4 subdivided fuzz families to run linear path in arrangement, got {linearSubdivArr}");
            Assert.True(linearSubdivBool >= 4, $"expected >= 4 subdivided fuzz families to run linear path in boolean, got {linearSubdivBool}");
        }

        [Fact]
        public void LinearCoplanarPairs_SimilarityAll_Reuse_AndSerialEqualsParallel()
        {
            DMesh3 a0 = GridBox(0, 0, 0, 2, 2, 2, 3, false);
            DMesh3 b0 = GridBox(1, 0, 0, 3, 2, 2, 2, true);

            // Similarity.All() plus RotatedZ / RotatedZUtmMillimetre (which preserve horizontal z-face coplanarity under rotation).
            var framesToTest = Similarity.All()
                .Append(Similarity.RotatedZ)
                .Append(Similarity.RotatedZUtmMillimetre)
                .ToList();
            string identityHash = null;
            int linearFrames = 0;
            int activeFrames = 0;
            int exactScaledChecked = 0;
            foreach (Similarity s in framesToTest) {
                DMesh3 a = Invariance.Transformed(a0, s);
                DMesh3 b = Invariance.Transformed(b0, s);
                bool mustUseLinear = !s.IsRotated || s == Similarity.RotatedZ || s == Similarity.RotatedZUtmMillimetre;
                ExactMeshBoolean res = AssertBooleanBitIdentical(new List<DMesh3> { a, b }, ExactMeshBoolean.Operations.Difference,
                    expectLinear: mustUseLinear ? (bool?)true : null, label: s.Name);
                if (mustUseLinear)
                    Assert.True(res.Arrangement != null && res.Arrangement.HasActiveCoplanarPlanes,
                        $"{s.Name}: expected HasActiveCoplanarPlanes == true");
                if (res.Arrangement != null && res.Arrangement.UsedLinearCoplanarPairs)
                    linearFrames++;
                if (res.Arrangement != null && res.Arrangement.HasActiveCoplanarPlanes)
                    activeFrames++;
                if (s == Similarity.Identity) {
                    identityHash = MeshHash(res.Result);
                } else if (s.IsExact) {
                    // CLAUDE.md 2^k bit-identity rule: Pow2Small and Pow2Large mapped back must match Identity bit for bit.
                    DMesh3 mappedBack = Invariance.MappedBack(res.Result, s);
                    Assert.Equal(identityHash, MeshHash(mappedBack));
                    exactScaledChecked++;
                }
            }
            Assert.NotNull(identityHash);
            Assert.True(linearFrames >= 8, $"expected >= 8 similarity frames to run linear path, got {linearFrames}");
            Assert.True(activeFrames >= 8, $"expected >= 8 similarity frames to run active coplanar planes, got {activeFrames}");
            Assert.True(exactScaledChecked >= 2, $"expected >= 2 non-identity 2^k scale frames, got {exactScaledChecked}");

            // Reuse: two Compute() calls on one ExactMeshBoolean instance produce identical hashes.
            var eb = new ExactMeshBoolean(a0, b0, ExactMeshBoolean.Operations.Union) {
                ArrangementLinearCoplanarPairs = true
            };
            Assert.True(eb.Compute());
            Assert.True(eb.Arrangement.UsedLinearCoplanarPairs);
            Assert.True(eb.Arrangement.HasActiveCoplanarPlanes);
            string h1 = MeshHash(eb.Result);
            Assert.True(eb.Compute());
            Assert.True(eb.Arrangement.UsedLinearCoplanarPairs);
            Assert.True(eb.Arrangement.HasActiveCoplanarPlanes);
            string h2 = MeshHash(eb.Result);
            Assert.Equal(h1, h2);

            // Determinism: SerialOnThisThread == parallel (including a >4096-edge mesh so multiple chunks run in parallel).
            DMesh3 bigA = GridBox(0, 0, 0, 2, 2, 2, 18, false); // 3888 tris, 5832 edges -> 2 chunks
            DMesh3 bigB = GridBox(1, 0, 0, 3, 2, 2, 2, true);
            Assert.True(bigA.MaxEdgeID > 4096);
            var ebBigPar = new ExactMeshBoolean(bigA, bigB, ExactMeshBoolean.Operations.Union) {
                ArrangementLinearCoplanarPairs = true
            };
            Assert.True(ebBigPar.Compute());
            Assert.True(ebBigPar.Arrangement.UsedLinearCoplanarPairs);
            Assert.True(ebBigPar.Arrangement.HasActiveCoplanarPlanes);
            string hBigPar = MeshHash(ebBigPar.Result);

            bool prevSerial = gParallel.SerialOnThisThread;
            try {
                gParallel.SerialOnThisThread = true;
                var ebSerial = new ExactMeshBoolean(a0, b0, ExactMeshBoolean.Operations.Union) {
                    ArrangementLinearCoplanarPairs = true
                };
                Assert.True(ebSerial.Compute());
                Assert.True(ebSerial.Arrangement.UsedLinearCoplanarPairs);
                Assert.True(ebSerial.Arrangement.HasActiveCoplanarPlanes);
                Assert.Equal(h1, MeshHash(ebSerial.Result));

                var ebBigSer = new ExactMeshBoolean(bigA, bigB, ExactMeshBoolean.Operations.Union) {
                    ArrangementLinearCoplanarPairs = true
                };
                Assert.True(ebBigSer.Compute());
                Assert.True(ebBigSer.Arrangement.UsedLinearCoplanarPairs);
                Assert.True(ebBigSer.Arrangement.HasActiveCoplanarPlanes);
                Assert.Equal(hBigPar, MeshHash(ebBigSer.Result));
            } finally {
                gParallel.SerialOnThisThread = prevSerial;
            }
        }

        [Fact]
        public void NB5_CertifiedBoundaryTriangle_BoxOverlapWithoutIntersection_BitIdenticalBoolean()
        {
            // Direct Lemma B1(2) test: a certified 2x2 top face (z = 2) on GridBox A has a boundary triangle T_bd
            // whose AABB overlaps a non-coplanar slanted wedge W (disjoint from A in 3D, !separated(T_bd, W)).
            // A third box C is coplanar with A's top face on [0, 0.75] x [0, 0.75] (disjoint from T_bd).
            // Even though legacy's false-positive AABB candidate (T_bd, W) marks T_bd needed (merging T_bd into
            // RegionOf while linear leaves untouched T_bd unmerged), Lemma B1(2) guarantees identical Output,
            // pair counts, and bit-identical ExactMeshBoolean.Result.
            DMesh3 boxA = GridBox(0, 0, 0, 2, 2, 2, 2, false);

            // Slanted thin closed tetrahedron W passing outside x > 2 at z = 2 (zero intersection with boxA),
            // yet its AABB [1.5, 2.5] x [0.25, 1.75] x [1.75, 2.25] overlaps boxA's boundary column x in [1, 2].
            var wedgeW = new DMesh3();
            int w0 = wedgeW.AppendVertex(new Vector3d(2.5, 0.25, 1.75));
            int w1 = wedgeW.AppendVertex(new Vector3d(2.5, 1.75, 1.75));
            int w2 = wedgeW.AppendVertex(new Vector3d(2.25, 1.0, 2.25));
            int w3 = wedgeW.AppendVertex(new Vector3d(1.75, 1.0, 2.25));
            wedgeW.AppendTriangle(w0, w1, w2);
            wedgeW.AppendTriangle(w0, w2, w3);
            wedgeW.AppendTriangle(w1, w3, w2);
            wedgeW.AppendTriangle(w0, w3, w1);
            Assert.True(wedgeW.IsClosed());

            // Coplanar partner C sharing z = 2 on [0, 0.75] x [0, 0.75].
            DMesh3 boxC = GridBox(0, 0, 1, 0.75, 0.75, 2, 2, true);

            var inputs = new List<DMesh3> { boxA, wedgeW, boxC };
            AssertArrangementMatchesLegacy(inputs, expectLinear: true, label: "Lemma B1(2) arrangement");
            AssertBooleanBitIdentical(inputs, ExactMeshBoolean.Operations.Union, expectLinear: true, label: "Lemma B1(2) Union");
            AssertBooleanBitIdentical(inputs, ExactMeshBoolean.Operations.Difference, expectLinear: true, label: "Lemma B1(2) Difference");
        }

        [Fact]
        public void Step2_UnweldedDuplicateVertices_DictionaryFallback_MatchesLegacy()
        {
            // Two 2x1 coplanar strips in ONE DMesh3 whose shared seam vertices have identical coordinates
            // but distinct DMesh3 vertex IDs -> triggers hasUnweldedDuplicate == true (Dictionary fallback).
            var m = new DMesh3();
            void AddStrip(double x0, double x1)
            {
                int[,] v = new int[2, 3];
                for (int y = 0; y <= 2; ++y) {
                    v[0, y] = m.AppendVertex(new Vector3d(x0, y, 0));
                    v[1, y] = m.AppendVertex(new Vector3d(x1, y, 0));
                }
                for (int y = 0; y < 2; ++y) {
                    m.AppendTriangle(v[0, y], v[1, y], v[1, y + 1]);
                    m.AppendTriangle(v[0, y], v[1, y + 1], v[0, y + 1]);
                }
            }
            AddStrip(0, 1);
            AddStrip(1, 2); // duplicate vertex positions along x = 1

            DMesh3 cutter = GridBox(0.5, 0.5, -1, 1.5, 1.5, 1, 2, false);
            AssertArrangementMatchesLegacy(new List<DMesh3> { m, cutter }, expectLinear: true, label: "unwelded duplicate vertices");
        }

        [Fact]
        public void Step2_NonCompactMeshWithRemovedTriangleAndDegenerate_MatchesLegacy()
        {
            // Non-compact DMesh3 (removed triangle leaves holes in both MaxTriangleID and MaxEdgeID)
            // plus a collinear degenerate triangle -> exercises tidToTri != null, IsEdge == false, and t0/t1 < 0.
            DMesh3 a = GridBox(0, 0, 0, 2, 2, 2, 2, false);
            int d0 = a.AppendVertex(new Vector3d(5, 0, 0));
            int d1 = a.AppendVertex(new Vector3d(6, 0, 0));
            int d2 = a.AppendVertex(new Vector3d(5, 1, 0));
            int removedTid = a.AppendTriangle(d0, d1, d2);
            // Collinear degenerate triangle attached to a fresh edge so tidToTri[et] == -1 on an existing edge.
            int g0 = a.AppendVertex(new Vector3d(0, 0, 5));
            int g1 = a.AppendVertex(new Vector3d(1, 0, 5));
            int g2 = a.AppendVertex(new Vector3d(2, 0, 5));
            int g3 = a.AppendVertex(new Vector3d(1, 1, 5));
            a.AppendTriangle(g0, g1, g2); // degenerate
            a.AppendTriangle(g1, g0, g3); // non-degenerate sharing edge (g0, g1) with degenerate
            Assert.Equal(MeshResult.Ok, a.RemoveTriangle(removedTid, bRemoveIsolatedVertices: true));
            Assert.NotEqual(a.TriangleCount, a.MaxTriangleID);

            DMesh3 b = GridBox(1, 0, 0, 3, 2, 2, 2, true);
            AssertArrangementMatchesLegacy(new List<DMesh3> { a, b }, expectLinear: true, label: "non-compact + degenerate");
        }

        [Fact]
        public void Step2_CompactMeshWithDegenerateCulledAndGroups_MatchesLegacy()
        {
            // 1. Compact mesh with a degenerate triangle sharing an edge with a valid triangle on the fast path.
            DMesh3 a = GridBox(0, 0, 0, 2, 2, 2, 2, false);
            int g0 = a.AppendVertex(new Vector3d(0, 0, 5));
            int g1 = a.AppendVertex(new Vector3d(1, 0, 5));
            int g2 = a.AppendVertex(new Vector3d(2, 0, 5));
            int g3 = a.AppendVertex(new Vector3d(1, 1, 5));
            a.AppendTriangle(g0, g1, g2); // degenerate
            a.AppendTriangle(g1, g0, g3);
            Assert.Equal(a.TriangleCount, a.MaxTriangleID);
            DMesh3 b = GridBox(1, 0, 0, 3, 2, 2, 2, true);
            AssertArrangementMatchesLegacy(new List<DMesh3> { a, b }, expectLinear: true, label: "compact + degenerate");

            // 2. PreserveTriangleGroups splits a coplanar grid along group boundary (manifold fast path).
            DMesh3 ga = GridBox(0, 0, 0, 2, 2, 2, 2, false);
            ga.EnableTriangleGroups(1);
            int half = ga.TriangleCount / 2;
            for (int tid = half; tid < ga.MaxTriangleID; ++tid)
                if (ga.IsTriangle(tid)) ga.SetTriangleGroup(tid, 2);
            DMesh3 gb = GridBox(1, 0, 0, 3, 2, 2, 2, true);
            var ebLeg = new ExactMeshBoolean(ga, gb, ExactMeshBoolean.Operations.Difference) {
                PreserveTriangleGroups = true,
                ArrangementLinearCoplanarPairs = false
            };
            var ebLin = new ExactMeshBoolean(ga, gb, ExactMeshBoolean.Operations.Difference) {
                PreserveTriangleGroups = true,
                ArrangementLinearCoplanarPairs = true
            };
            Assert.True(ebLeg.Compute());
            Assert.True(ebLin.Compute());
            Assert.True(ebLin.Arrangement.UsedLinearCoplanarPairs);
            Assert.Equal(MeshHash(ebLeg.Result), MeshHash(ebLin.Result));

            // 3. Difference with far-away island exercises Culled[ti] on compact manifold fast path.
            DMesh3 mainBox = GridBox(0, 0, 0, 2, 2, 2, 2, false);
            DMesh3 cutter = GridBox(1, 0, 0, 3, 2, 2, 2, true);
            DMesh3 farIsland = GridBox(20, 20, 20, 22, 22, 22, 2, false);
            MeshEditor.Append(cutter, farIsland);
            AssertBooleanBitIdentical(new List<DMesh3> { mainBox, cutter }, ExactMeshBoolean.Operations.Difference,
                expectLinear: true, label: "culled island compact");
        }
    }
}
