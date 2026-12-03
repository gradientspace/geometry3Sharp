using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using g3;
using gs;
using Xunit;
using Ops = g3.ExactMeshBoolean.Operations;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Stage 5 (4B-1) Commit 3 (docs/design/COPLANAR_REGION_CLIPPING.md section 10.6):
    /// Passes 2A-2C exact 2D coplanar arrangement + coplanar_stack 2D point location (all sources on active planes).
    /// Covers every mandatory #2052 review / re-check regression case (B1-B4, N-B5, same-mesh touch_only rim strip,
    /// CoplanarBoxFilter with empty T.Coplanar, N-S3 owner carriers, S4/N-S6 Partition/Stacks/VolumeGradient,
    /// N-S7 PreserveTriangleGroups &amp; welded sides with PreDecideCoplanar true/false, flipped-neighbour seam,
    /// S5 N-ary cull, Case R Cylinder(16)+0.25, N4 provenance independence, and all existing RegionClipping cases).
    /// </summary>
    public class ExactMeshArrangementRegionTestsStage5Passes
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

        static string ComplexHash(NTMesh3 mesh)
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

        static DMesh3 Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            return new TrivialBox3Generator() {
                Box = new Box3d(new AxisAlignedBox3d(new Vector3d(x0, y0, z0), new Vector3d(x1, y1, z1)))
            }.Generate().MakeDMesh();
        }

        static DMesh3 FineBox(double x0, double y0, double z0, double x1, double y1, double z1, int n)
        {
            return new GridBox3Generator() {
                Box = new Box3d(
                    new Vector3d((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2),
                    new Vector3d((x1 - x0) / 2, (y1 - y0) / 2, (z1 - z0) / 2)),
                EdgeVertices = n
            }.Generate().MakeDMesh();
        }

        static DMesh3 Appended(DMesh3 a, DMesh3 b)
        {
            var r = new DMesh3(a);
            new MeshEditor(r).AppendMesh(b);
            return r;
        }

        static DMesh3 Spiral()
        {
            var m = new DMesh3();
            double[] cx = { 1, 0, -1, 0, 1, 0 }, cy = { 0, 1, 0, -1, 0, 1 };
            int[] pb = new int[6], pt = new int[6], qb = new int[6], qt = new int[6];
            for (int j = 0; j < 6; ++j) {
                pb[j] = m.AppendVertex(new Vector3d(cx[j], cy[j], 0)); pt[j] = m.AppendVertex(new Vector3d(cx[j], cy[j], 1));
                qb[j] = m.AppendVertex(new Vector3d(2 * cx[j], 2 * cy[j], 0)); qt[j] = m.AppendVertex(new Vector3d(2 * cx[j], 2 * cy[j], 1));
            }
            void Quad(int a, int b, int c, int d) { m.AppendTriangle(a, b, c); m.AppendTriangle(a, c, d); }
            for (int j = 0; j < 5; ++j) {
                Quad(pt[j], qt[j], qt[j + 1], pt[j + 1]);
                Quad(pb[j], pb[j + 1], qb[j + 1], qb[j]);
                Quad(qb[j], qb[j + 1], qt[j + 1], qt[j]);
                Quad(pb[j], pt[j], pt[j + 1], pb[j + 1]);
            }
            Quad(pb[0], qb[0], qt[0], pt[0]);
            Quad(pb[5], pt[5], qt[5], qb[5]);
            return m;
        }

        static DMesh3 ZCappedCylinder(int n, double r, double z0, double z1)
        {
            var m = new DMesh3();
            int cBot = m.AppendVertex(new Vector3d(0, 0, z0));
            int cTop = m.AppendVertex(new Vector3d(0, 0, z1));
            var bot = new int[n];
            var top = new int[n];
            for (int i = 0; i < n; ++i) {
                double ang = 2.0 * Math.PI * i / n;
                double x = r * Math.Cos(ang);
                double y = r * Math.Sin(ang);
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

        static DMesh3 ExtrudedPolygon(IReadOnlyList<Vector2d> poly, double z0, double z1)
        {
            int n = poly.Count;
            var m = new DMesh3();
            var bot = new int[n];
            var top = new int[n];
            for (int i = 0; i < n; ++i) {
                bot[i] = m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, z0));
                top[i] = m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, z1));
            }
            for (int i = 1; i + 1 < n; ++i) {
                m.AppendTriangle(bot[0], bot[i + 1], bot[i]);
                m.AppendTriangle(top[0], top[i], top[i + 1]);
            }
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                m.AppendTriangle(bot[i], bot[j], top[j]);
                m.AppendTriangle(bot[i], top[j], top[i]);
            }
            return m;
        }

        static ExactMeshBoolean AssertBitIdentical(
            List<DMesh3> meshes,
            Ops op,
            bool expectActive = true,
            bool allowOpen = false,
            bool checkClean = true,
            bool checkStacks = false,
            Action<ExactMeshBoolean> configure = null,
            string label = "")
        {
            var leg = new ExactMeshBoolean(meshes, op) {
                AllowOpenMeshes = allowOpen,
                ArrangementLinearCoplanarPairs = false,
                RecordStacks = checkStacks
            };
            var lin = new ExactMeshBoolean(meshes, op) {
                AllowOpenMeshes = allowOpen,
                ArrangementLinearCoplanarPairs = true,
                RecordStacks = checkStacks
            };
            configure?.Invoke(leg);
            configure?.Invoke(lin);

            bool okLeg = leg.Compute();
            bool okLin = lin.Compute();
            Assert.Equal(okLeg, okLin);
            Assert.Equal(leg.Status, lin.Status);
            Assert.Equal(leg.SelfIntersectingPairs, lin.SelfIntersectingPairs);
            Assert.Equal(leg.RoundingClean, lin.RoundingClean);
            Assert.True(lin.IntersectingPairs >= 0, $"{label}: IntersectingPairs negative ({lin.IntersectingPairs})");
            Assert.True(lin.IntersectingPairs <= leg.IntersectingPairs,
                $"{label}: linear IntersectingPairs={lin.IntersectingPairs} > legacy={leg.IntersectingPairs}");
            if (expectActive && lin.Arrangement != null)
                Assert.True(lin.Arrangement.HasActiveCoplanarPlanes, $"{label}: expected active Stage 5 coplanar plane");
            Assert.Equal(MeshHash(leg.Result), MeshHash(lin.Result));

            if (okLin && lin.Result != null && !allowOpen && lin.Result.TriangleCount > 0) {
                string reasonLeg = MeshRobustRepair.NotCleanReason(leg.Result) ?? "";
                string reasonLin = MeshRobustRepair.NotCleanReason(lin.Result) ?? "";
                Assert.Equal(reasonLeg, reasonLin);
                if (checkClean)
                    Assert.Equal("", reasonLin);
            }

            if (checkStacks && leg.StacksPerPiece != null) {
                Assert.NotNull(lin.StacksPerPiece);
                Assert.Equal(leg.StacksPerPiece.Length, lin.StacksPerPiece.Length);
                for (int i = 0; i < leg.StacksPerPiece.Length; ++i) {
                    List<int> ls = leg.StacksPerPiece[i];
                    List<int> rs = lin.StacksPerPiece[i];
                    if (ls == null) {
                        Assert.Null(rs);
                    } else {
                        Assert.NotNull(rs);
                        Assert.Equal(ls, rs);
                    }
                }
            }

            return lin;
        }

        [Fact]
        public void B1_SpiralWithSmallBoxOnMiddleOfTopFace_WholePlaneFallback_BitIdentical()
        {
            // B1: Spiral() self-overlaps in quadrant (+x,+y) so planeEmbedded[0, z=1] == false;
            // a certified FineBox rests on the middle of Spiral()'s top face far from the self-overlap
            // (so planeEmbedded[1, z=1] == true and z=1 is an active Stage 5 coplanar plane!).
            DMesh3 spiral = Spiral();
            DMesh3 midBox = FineBox(-1.75, 0.25, 0.5, -1.25, 0.75, 1.0, 4);
            var inputs = new List<DMesh3> { spiral, midBox };

            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                AssertBitIdentical(inputs, op, expectActive: true, checkClean: false, checkStacks: true, label: $"B1 mid {op}");
            }

            // Also cover the review case where the box overlaps the self-overlapping region too.
            var overlapInputs = new List<DMesh3> { spiral, FineBox(-1.5, -0.5, 0.5, 0.5, 1.5, 1.0, 4) };
            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                AssertBitIdentical(overlapInputs, op, expectActive: true, checkClean: false, checkStacks: true, label: $"B1 overlap {op}");
            }
        }

        [Fact]
        public void B2_FanCappedCylinderPlusTwoTriangleBox_SmallComponentKeepsFlatEdge()
        {
            // B2: fan-capped cylinder (K=16 >= K_min on z=1) + box with a 2-triangle coplanar top face (|R| = 2 < K_min).
            // Step 4 certifies ALL component sizes >= 1 on candidate plane z=1 so the 2-triangle face keeps its diagonal flat.
            DMesh3 cyl = ZCappedCylinder(16, 1.0, 0.0, 1.0);
            DMesh3 smallBox = Box(-0.4, -0.4, 0.5, 0.4, 0.4, 1.0);
            var inputs = new List<DMesh3> { cyl, smallBox };

            var arrLeg = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = false };
            var arrLin = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = true };
            arrLeg.Compute();
            arrLin.Compute();
            Assert.True(arrLin.HasActiveCoplanarPlanes);
            Assert.Equal(arrLeg.Output.Count, arrLin.Output.Count);

            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                AssertBitIdentical(inputs, op, expectActive: true, checkStacks: true, label: $"B2 {op}");
            }
        }

        [Fact]
        public void B3_BoundaryVertexOnFlatSpoke_OneHalfPlane_AndNonCoplanarCutEndingOnFlatSpoke()
        {
            // ZCappedCylinder(16, r=1, z=0..1) has top cap on z=1 with center (0,0,1) and spoke along +x axis y=0 from (0,0,1) to (1,0,1).
            DMesh3 cyl = ZCappedCylinder(16, 1.0, 0.0, 1.0);

            // (a) Coplanar prism whose boundary vertex (0.5, 0, 1) lies strictly inside the flat spoke (0,0)-(1,0),
            // with BOTH incident boundary edges entering strictly into the y > 0 half-plane.
            DMesh3 wedgeOneSide = ExtrudedPolygon(new[] {
                new Vector2d(0.5, 0.0),
                new Vector2d(0.85, 0.35),
                new Vector2d(0.15, 0.35)
            }, 0.5, 1.0);
            var oneSideInputs = new List<DMesh3> { cyl, wedgeOneSide };
            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                AssertBitIdentical(oneSideInputs, op, expectActive: true, checkStacks: true, label: $"B3 one-half-plane {op}");
            }

            // (b) Non-coplanar tilted prism whose vertical edge terminates at (0.5, 0, 1) on the flat spoke,
            // together with a third coplanar layer covering (0.5, 0, 1).
            DMesh3 cutter = ExtrudedPolygon(new[] {
                new Vector2d(0.5, 0.0),
                new Vector2d(0.85, 0.35),
                new Vector2d(0.15, 0.35)
            }, 0.5, 1.5);
            DMesh3 topPlate = FineBox(-0.8, -0.8, 1.0, 0.8, 0.8, 1.5, 4);
            var nonCoplanarInputs = new List<DMesh3> { cyl, cutter, topPlate };
            foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                AssertBitIdentical(nonCoplanarInputs, op, expectActive: true, checkStacks: true, label: $"B3 non-coplanar end-on-spoke {op}");
            }
        }

        [Fact]
        public void B4_SelfIntersectingMeshPiercingOwnEmbeddedRegionUnderMeshA_BitIdentical()
        {
            // B4: Mesh C has a certified 3x3 embedded grid on z=0 PLUS a same-mesh non-coplanar fin piercing C's own
            // flat interior edges on z=0; Mesh A is a certified coplanar box resting on z=0 over the self-cut.
            var meshC = FineBox(0, 0, -1, 3, 3, 0, 4);
            // Add a closed self-intersecting spike inside mesh C that pierces C's top face z=0 across flat grid edges.
            DMesh3 spike = Box(0.5, 1.25, -0.5, 2.5, 1.75, 0.5);
            DMesh3 selfC = Appended(meshC, spike);
            DMesh3 meshA = FineBox(-0.5, -0.5, 0, 3.5, 3.5, 1, 4);

            var inputs = new List<DMesh3> { selfC, meshA };
            var arrLeg = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = false };
            var arrLin = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = true };
            arrLeg.Compute();
            arrLin.Compute();

            Assert.True(arrLin.HasActiveCoplanarPlanes);
            Assert.True(arrLeg.SelfIntersectingPairs > 0);
            Assert.Equal(arrLeg.SelfIntersectingPairs, arrLin.SelfIntersectingPairs);
            Assert.Equal(arrLeg.Output.Count, arrLin.Output.Count);

            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                AssertBitIdentical(inputs, op, expectActive: true, checkStacks: true, label: $"B4 {op}");
            }
        }

        [Fact]
        public void NB5_ActiveCoplanarPlane_NonEmbeddedBridge_ExactRegionOf()
        {
            // Certified triangular cap on z=0 (4 triangles >= K_min covering x>=0, y>=0, x+y<=2).
            var cap = new DMesh3();
            int v00 = cap.AppendVertex(new Vector3d(0, 0, 0));
            int v10 = cap.AppendVertex(new Vector3d(1, 0, 0));
            int v20 = cap.AppendVertex(new Vector3d(2, 0, 0));
            int v01 = cap.AppendVertex(new Vector3d(0, 1, 0));
            int v11 = cap.AppendVertex(new Vector3d(1, 1, 0));
            int v02 = cap.AppendVertex(new Vector3d(0, 2, 0));
            cap.AppendTriangle(v00, v10, v01);
            cap.AppendTriangle(v10, v11, v01);
            cap.AppendTriangle(v10, v20, v11);
            cap.AppendTriangle(v01, v11, v02);

            // Non-embedded mesh B on z=0 (two overlapping triangles far away force E1 failure on (B, z=0)):
            //   - U_bridge lies strictly in x + y >= 2.25 (disjoint from cap), yet its AABB [1.5,1.75]x[0.75,1.0]
            //     overlaps cap triangle (v10,v20,v11) with !separated (coplanar);
            //   - U_hit shares a flat edge with U_bridge and enters cap.
            // Without proxy-leaf neededExtra for S_nonemb(Pi), U_bridge and U_hit split into two regions.
            var meshB = new DMesh3();
            int b0 = meshB.AppendVertex(new Vector3d(1.5, 0.75, 0));
            int b1 = meshB.AppendVertex(new Vector3d(1.75, 0.75, 0));
            int b2 = meshB.AppendVertex(new Vector3d(1.5, 1.0, 0));
            int b3 = meshB.AppendVertex(new Vector3d(0.5, 0.5, 0));
            meshB.AppendTriangle(b0, b1, b2); // U_bridge
            meshB.AppendTriangle(b0, b2, b3); // U_hit
            // Far self-overlapping pair on z=0 so planeEmbedded[1, z=0] == false
            int f0 = meshB.AppendVertex(new Vector3d(5, 0, 0));
            int f1 = meshB.AppendVertex(new Vector3d(6, 0, 0));
            int f2 = meshB.AppendVertex(new Vector3d(5, 1, 0));
            int f3 = meshB.AppendVertex(new Vector3d(5.25, 0.25, 0));
            int f4 = meshB.AppendVertex(new Vector3d(5.75, 0.25, 0));
            int f5 = meshB.AppendVertex(new Vector3d(5.25, 0.75, 0));
            meshB.AppendTriangle(f0, f1, f2);
            meshB.AppendTriangle(f3, f4, f5);

            var inputs = new List<DMesh3> { cap, meshB };
            var leg = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = false };
            var lin = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = true };
            leg.Compute();
            lin.Compute();

            Assert.True(lin.HasActiveCoplanarPlanes);
            Assert.Equal(leg.SelfIntersectingPairs, lin.SelfIntersectingPairs);
            Assert.Equal(leg.Output.Count, lin.Output.Count);
            int uBridge = leg.MeshTriangles[1][0], uHit = leg.MeshTriangles[1][1];
            Assert.Equal(leg.RegionOf[uBridge], leg.RegionOf[uHit]);
            Assert.Equal(leg.RegionOf[uBridge], lin.RegionOf[uBridge]);
            Assert.Equal(leg.RegionOf[uHit], lin.RegionOf[uHit]);
        }

        [Fact]
        public void CoplanarBoxFilter_EmptyLegacyCoplanar_ActivePlaneStacksAndResultsExact()
        {
            // Two certified flush FineBoxes (so legacy T.Coplanar.Count == 0 on certified cap triangles) plus a non-embedded
            // Spiral on z=1: exercises CoplanarBoxFilter = true and false with empty T.Coplanar and NaN boxes bypassed.
            DMesh3 a = FineBox(-2, -2, 0, 2, 2, 1, 4);
            DMesh3 b = FineBox(-1.5, -1.5, 1, 1.5, 1.5, 2, 4);

            var twoInputs = new List<DMesh3> { a, b };
            ExactMeshBoolean linOn = AssertBitIdentical(twoInputs, Ops.Union, expectActive: true, checkStacks: true,
                configure: eb => eb.CoplanarBoxFilter = true, label: "CoplanarBoxFilter=true 2-mesh");
            AssertBitIdentical(twoInputs, Ops.Union, expectActive: true, checkStacks: true,
                configure: eb => eb.CoplanarBoxFilter = false, label: "CoplanarBoxFilter=false 2-mesh");

            // Confirm at least one triangle on the active z=1 plane really has empty legacy Coplanar!
            bool sawEmptyCoplanarOnActive = false;
            ExactMeshArrangement arr = linOn.Arrangement;
            for (int ti = 0; ti < arr.Triangles.Count; ++ti) {
                if (arr.IsOnActiveCoplanarPlane(ti) && arr.Triangles[ti].Coplanar.Count == 0) {
                    sawEmptyCoplanarOnActive = true;
                    break;
                }
            }
            Assert.True(sawEmptyCoplanarOnActive);

            // Also with a 3rd non-embedded mesh (Spiral) sharing z=1: exercises TrapMap + NonEmbGridTree + legacy src.Coplanar together.
            var threeInputs = new List<DMesh3> { a, b, Spiral() };
            AssertBitIdentical(threeInputs, Ops.Union, expectActive: true, checkClean: false, checkStacks: true,
                configure: eb => eb.CoplanarBoxFilter = true, label: "CoplanarBoxFilter=true 3-mesh");
            AssertBitIdentical(threeInputs, Ops.Difference, expectActive: true, checkClean: false, checkStacks: true,
                configure: eb => eb.CoplanarBoxFilter = false, label: "CoplanarBoxFilter=false 3-mesh");
        }

        [Fact]
        public void NS3_OwnerNonFlatSideReceivesSplitPointsFromOtherFlatEdges_ZeroTJunctions()
        {
            // Mesh A has a 2-triangle top face [0,2]x[0,2] on z=1 whose boundary sides cross the interior flat grid
            // edges of Mesh B's 5x5 FineBox [-1,3]x[-1,3] on z=1. Without owner-carrier registration (N-S3),
            // Mesh A's top triangles miss the split points from Mesh B's flat edges.
            DMesh3 ownerSmall = Box(0, 0, 0, 2, 2, 1);
            DMesh3 gridBig = FineBox(-1, -1, 1, 3, 3, 2, 5);
            var inputs = new List<DMesh3> { ownerSmall, gridBig };

            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                AssertBitIdentical(inputs, op, expectActive: true, checkStacks: true, label: $"NS3 {op}");
            }
        }

        [Fact]
        public void S4_NS6_Partition_Stacks_VolumeGradient_AndNonNegativePairs_BitIdentical()
        {
            // Three flush subdivided boxes + a small 2-tri-face box sharing z=1: verifies ExactMeshPartition,
            // StacksPerPiece, BooleanVolumeGradient, and ExactMeshBoolean.IntersectingPairs >= 0.
            DMesh3 a = FineBox(0, 0, 0, 2, 2, 1, 4);
            DMesh3 b = FineBox(0.5, 0.25, 0.5, 2.5, 2.25, 1, 4);
            DMesh3 c = Box(0.75, 0.5, 0.25, 1.75, 1.5, 1);
            var inputs = new List<DMesh3> { a, b, c };

            // 1. ExactMeshPartition bit-identical Complex & MaterialIds
            var partLeg = new ExactMeshPartition(inputs) { ArrangementLinearCoplanarPairs = false };
            var partLin = new ExactMeshPartition(inputs) { ArrangementLinearCoplanarPairs = true };
            Assert.True(partLeg.Compute(), partLeg.Error);
            Assert.True(partLin.Compute(), partLin.Error);
            Assert.Equal(partLeg.Status, partLin.Status);
            Assert.Equal(partLeg.RoundingClean, partLin.RoundingClean);
            Assert.Equal(partLeg.MaterialIds, partLin.MaterialIds);
            Assert.Equal(ComplexHash(partLeg.Complex), ComplexHash(partLin.Complex));

            // 2. BooleanVolumeGradient bit-identical Volume, FirstMoment, SecondMoment, and vertex Gradients
            var ebLeg = new ExactMeshBoolean(new List<DMesh3> { a, b }, Ops.Union) {
                RetainClassification = true,
                ArrangementLinearCoplanarPairs = false
            };
            var ebLin = new ExactMeshBoolean(new List<DMesh3> { a, b }, Ops.Union) {
                RetainClassification = true,
                ArrangementLinearCoplanarPairs = true
            };
            Assert.True(ebLeg.Compute(), ebLeg.Error);
            Assert.True(ebLin.Compute(), ebLin.Error);
            Assert.True(ebLin.Arrangement.HasActiveCoplanarPlanes);
            Assert.True(ebLin.IntersectingPairs >= 0);

            var gLeg = new BooleanVolumeGradient(ebLeg) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            var gLin = new BooleanVolumeGradient(ebLin) { ComputeFirstMoment = true, ComputeSecondMoment = true };
            Assert.True(gLeg.Compute(), gLeg.Error);
            Assert.True(gLin.Compute(), gLin.Error);
            Assert.Equal(BitConverter.DoubleToInt64Bits(gLeg.Volume), BitConverter.DoubleToInt64Bits(gLin.Volume));
            Assert.Equal(gLeg.FirstMoment, gLin.FirstMoment);
            for (int k = 0; k < 6; ++k)
                Assert.Equal(BitConverter.DoubleToInt64Bits(gLeg.SecondMoment[k]), BitConverter.DoubleToInt64Bits(gLin.SecondMoment[k]));
            Assert.Equal(gLeg.Gradient.Length, gLin.Gradient.Length);
            for (int m = 0; m < gLeg.Gradient.Length; ++m) {
                Assert.Equal(gLeg.Gradient[m].Length, gLin.Gradient[m].Length);
                for (int v = 0; v < gLeg.Gradient[m].Length; ++v)
                    Assert.Equal(gLeg.Gradient[m][v], gLin.Gradient[m][v]);
            }

            // 3. StacksPerPiece with non-embedded Spiral + certified FineBox + small Box
            var stackInputs = new List<DMesh3> { Spiral(), FineBox(-2, -2, 1, 2, 2, 2, 4), Box(-1.5, -0.5, 0.5, 0.5, 1.5, 1) };
            AssertBitIdentical(stackInputs, Ops.Union, expectActive: true, checkClean: false, checkStacks: true, label: "S4 3-layer stacks");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void NS7_PreserveTriangleGroupsSeam_AndWeldedCoincidentSides_BitIdentical(bool preDecide)
        {
            // Box A has two distinct triangle groups across its z=1 face (creating an interior IsFlat == false seam);
            // Box B is flush on z=1 and shares exact coincident boundary sides with Box A (welded cross-mesh sides).
            DMesh3 a = FineBox(0, 0, 0, 2, 2, 1, 4);
            a.EnableTriangleGroups(1);
            foreach (int tid in a.TriangleIndices()) {
                Vector3d c = a.GetTriCentroid(tid);
                a.SetTriangleGroup(tid, c.x < 1.0 ? 10 : 20);
            }
            DMesh3 b = FineBox(0, 0, 1, 2, 2, 2, 4);
            b.EnableTriangleGroups(30);

            var inputs = new List<DMesh3> { a, b };
            foreach (Ops op in new[] { Ops.Union, Ops.Difference }) {
                var leg = new ExactMeshBoolean(inputs, op) {
                    PreserveTriangleGroups = true,
                    ArrangementPreDecideCoplanar = preDecide,
                    ArrangementLinearCoplanarPairs = false
                };
                var lin = new ExactMeshBoolean(inputs, op) {
                    PreserveTriangleGroups = true,
                    ArrangementPreDecideCoplanar = preDecide,
                    ArrangementLinearCoplanarPairs = true
                };
                Assert.True(leg.Compute(), leg.Error);
                Assert.True(lin.Compute(), lin.Error);
                Assert.True(lin.Arrangement.HasActiveCoplanarPlanes);
                Assert.Equal(MeshHash(leg.Result), MeshHash(lin.Result));
                Assert.True(lin.Result.HasTriangleGroups);
                foreach (int tid in leg.Result.TriangleIndices())
                    Assert.Equal(leg.Result.GetTriangleGroup(tid), lin.Result.GetTriangleGroup(tid));
            }
        }

        [Fact]
        public void FlippedNeighbourSeam_OppositeNormalCoplanarPair_CrossedAndPreserved()
        {
            // Mesh A has a 3x3 grid on z=0 where the right half has flipped normals (rejected by flat_edge,
            // accepted by E1 Condition 0 as an interior IsFlat == false seam); Mesh B is a certified grid on z=0
            // crossing the seam.
            var meshA = new DMesh3();
            int[,] g = new int[5, 3];
            for (int y = 0; y <= 2; ++y)
                for (int x = 0; x <= 4; ++x)
                    g[x, y] = meshA.AppendVertex(new Vector3d(x, y, 0));
            for (int y = 0; y < 2; ++y) {
                for (int x = 0; x < 4; ++x) {
                    if (x < 2) {
                        meshA.AppendTriangle(g[x, y], g[x + 1, y], g[x + 1, y + 1]);
                        meshA.AppendTriangle(g[x, y], g[x + 1, y + 1], g[x, y + 1]);
                    } else {
                        // Opposite normal across the x=2 interior seam
                        meshA.AppendTriangle(g[x, y], g[x + 1, y + 1], g[x + 1, y]);
                        meshA.AppendTriangle(g[x, y], g[x, y + 1], g[x + 1, y + 1]);
                    }
                }
            }

            DMesh3 meshB = FineBox(0.5, 0.25, 0, 3.5, 1.75, 1, 4);
            var inputs = new List<DMesh3> { meshA, meshB };

            var arrLeg = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = false };
            var arrLin = new ExactMeshArrangement(inputs) { SelfIntersections = true, RegionClipping = true, LinearCoplanarPairs = true };
            arrLeg.Compute();
            arrLin.Compute();
            Assert.True(arrLin.HasActiveCoplanarPlanes);
            Assert.Equal(arrLeg.SelfIntersectingPairs, arrLin.SelfIntersectingPairs);
            Assert.Equal(arrLeg.Output.Count, arrLin.Output.Count);

            AssertBitIdentical(inputs, Ops.Union, expectActive: true, allowOpen: true, checkClean: false, checkStacks: true, label: "FlippedNeighbourSeam");
        }

        [Fact]
        public void S5_NaryCull_CulledCoplanarMeshOverKeptCoplanarMesh_BitIdentical()
        {
            // S5: 3-way Intersection A ∩ B ∩ C where B has a face outside A (culled by CullOutsideA)
            // yet coplanar over a kept face of C, plus another coplanar overlap inside A.
            DMesh3 a = FineBox(0, 0, 0, 2, 2, 1, 4);
            DMesh3 b = Appended(FineBox(0.5, 0.5, 0, 1.5, 1.5, 1, 4), FineBox(5, 5, 0, 7, 7, 1, 4));
            DMesh3 c = FineBox(0.25, 0.25, 0, 8, 8, 1, 4);
            var inputs = new List<DMesh3> { a, b, c };

            AssertBitIdentical(inputs, Ops.Intersection, expectActive: true, checkStacks: true, label: "S5 N-ary cull");
        }

        [Fact]
        public void CaseR_Cylinder16_Shift025_Pass2C_524Tris_BitIdentical()
        {
            // P2 / Case R: Cylinder(16) + Shifted(0.25) puts cB strictly in the open interior of a flat spoke of A.
            // Kills disabling Pass 2C!
            DMesh3 a = ExactMeshBooleanCoplanarWalkTests.Cylinder(16);
            DMesh3 b = ExactMeshBooleanCoplanarWalkTests.Shifted(a, 0.25);
            var inputs = new List<DMesh3> { a, b };

            ExactMeshBoolean unionLin = AssertBitIdentical(inputs, Ops.Union, expectActive: true, checkStacks: true, label: "Case R Union");
            Assert.Equal(524, unionLin.Result.TriangleCount);
            AssertBitIdentical(inputs, Ops.Intersection, expectActive: true, checkStacks: true, label: "Case R Intersection");
            AssertBitIdentical(inputs, Ops.Difference, expectActive: true, checkStacks: true, label: "Case R Difference");

            BooleanCertificate cert = BooleanCertificate.Run(a, b, Ops.Union, out _, x => {
                x.RegionClipping = true;
                x.ArrangementLinearCoplanarPairs = true;
            });
            Assert.Equal("", cert.Check());
            Assert.Equal(0, cert.Uncovered);
        }

        [Fact]
        public void N4_CanonicalPlaneAndPointKeyProvenanceIndependence()
        {
            // Permuting mesh order changes planeRep and PointKey provenance; Stage 5 matches legacy bit-identically
            // for every ordering AND produces the exact same surface across orderings.
            DMesh3 a = FineBox(0, 0, 0, 2, 2, 1, 4);
            DMesh3 b = FineBox(0.5, 0.25, 0.5, 2.5, 2.25, 1, 3);
            DMesh3 c = FineBox(-0.5, 0.5, 0, 1.5, 1.75, 1, 4);

            ExactMeshBoolean r1 = AssertBitIdentical(new List<DMesh3> { a, b, c }, Ops.Union, expectActive: true, label: "N4 abc");
            ExactMeshBoolean r2 = AssertBitIdentical(new List<DMesh3> { c, b, a }, Ops.Union, expectActive: true, label: "N4 cba");

            // Exact symmetric difference between orderings is empty both ways.
            var d12 = new ExactMeshBoolean(new List<DMesh3> { new DMesh3(r1.Result), new DMesh3(r2.Result) }, Ops.Difference) {
                ArrangementLinearCoplanarPairs = true
            };
            var d21 = new ExactMeshBoolean(new List<DMesh3> { new DMesh3(r2.Result), new DMesh3(r1.Result) }, Ops.Difference) {
                ArrangementLinearCoplanarPairs = true
            };
            Assert.True(d12.Compute() && d21.Compute());
            Assert.Equal(0, d12.Result.TriangleCount);
            Assert.Equal(0, d21.Result.TriangleCount);
        }

        [Theory]
        [InlineData("cylinders 2 ulps")]
        [InlineData("cylinders 0.25")]
        [InlineData("cylinders 1e-9")]
        [InlineData("identical fine boxes")]
        [InlineData("fine boxes offset")]
        [InlineData("fine box inside fine box face")]
        [InlineData("three fine boxes")]
        [InlineData("two fine boxes plus one")]
        [InlineData("spiral and box")]
        public void ExistingRegionClippingCasesAndReviewCases_BitIdentical(string name)
        {
            DMesh3 c = ExactMeshBooleanCoplanarWalkTests.Cylinder(6);
            List<DMesh3> inputs;
            switch (name) {
                case "cylinders 2 ulps": inputs = new List<DMesh3> { c, ExactMeshBooleanCoplanarWalkTests.Shifted(c, 0) }; break;
                case "cylinders 0.25": inputs = new List<DMesh3> { c, ExactMeshBooleanCoplanarWalkTests.Shifted(c, 0.25) }; break;
                case "cylinders 1e-9": inputs = new List<DMesh3> { c, ExactMeshBooleanCoplanarWalkTests.Shifted(c, 1e-9) }; break;
                case "identical fine boxes": inputs = new List<DMesh3> { FineBox(0, 0, 0, 1, 1, 1, 4), FineBox(0, 0, 0, 1, 1, 1, 4) }; break;
                case "fine boxes offset": inputs = new List<DMesh3> { FineBox(0, 0, 0, 1, 1, 1, 5), FineBox(0.25, 0.25, 0.5, 1.25, 1.25, 1, 4) }; break;
                case "fine box inside fine box face": inputs = new List<DMesh3> { FineBox(0, 0, 0, 2, 2, 1, 5), FineBox(0.5, 0.5, 0.5, 1.5, 1.5, 1, 3) }; break;
                case "three fine boxes": inputs = new List<DMesh3> { FineBox(0, 0, 0, 1, 1, 1, 4), FineBox(0.25, 0.1, 0.5, 1.25, 1.2, 1, 4), FineBox(-0.3, 0.2, 0.2, 0.6, 0.9, 1, 3) }; break;
                case "two fine boxes plus one": inputs = new List<DMesh3> { Appended(FineBox(0, 0, 0, 1, 1, 1, 4), FineBox(0.25, 0.1, 0.5, 1.25, 1.2, 1, 3)), FineBox(0.1, 0.3, 0.2, 0.9, 0.8, 1, 3) }; break;
                default: inputs = new List<DMesh3> { Spiral(), Box(-1.5, -0.5, 0.5, 0.5, 1.5, 1) }; break;
            }
            bool expectAct = name != "spiral and box";
            bool clean = name != "spiral and box" && name != "two fine boxes plus one";
            foreach (Ops op in new[] { Ops.Union, Ops.Intersection, Ops.Difference }) {
                AssertBitIdentical(inputs, op, expectActive: expectAct, checkClean: clean, checkStacks: true, label: $"{name} {op}");
            }
        }

        static List<DMesh3> MakeDisjointSheets(int count)
        {
            var list = new List<DMesh3>(count);
            for (int i = 0; i < count; ++i) {
                var m = new DMesh3();
                double z = i * 2.0;
                int v0 = m.AppendVertex(new Vector3d(0, 0, z));
                int v1 = m.AppendVertex(new Vector3d(1, 0, z));
                int v2 = m.AppendVertex(new Vector3d(1, 1, z));
                int v3 = m.AppendVertex(new Vector3d(0, 1, z));
                int vc = m.AppendVertex(new Vector3d(0.5, 0.5, z));
                m.AppendTriangle(v0, v1, vc);
                m.AppendTriangle(v1, v2, vc);
                m.AppendTriangle(v2, v3, vc);
                m.AppendTriangle(v3, v0, vc);
                list.Add(m);
            }
            return list;
        }

        [Fact]
        public void DisjointSheets1024_SparsePerPlaneStorage_BoundedAllocationAndSelfOverlapFallback()
        {
            // 512 and 1,024 disjoint 4-triangle sheets on distinct planes (zero candidate pairs).
            // Dense [nM, nP] tables grow quadratically (~4x from 512 to 1024 and > 65 MiB at 1024);
            // sparse per-plane storage grows linearly (~2x) and stays well below 28 MiB.
            List<DMesh3> sheets512 = MakeDisjointSheets(512);
            List<DMesh3> sheets1024 = MakeDisjointSheets(1024);
            bool prevSerial = gParallel.SerialOnThisThread;
            gParallel.SerialOnThisThread = true;
            try {
                // Warmup JIT on a small instance so measurements reflect arrangement allocations only.
                var warm = new ExactMeshArrangement(MakeDisjointSheets(16)) {
                    SelfIntersections = true,
                    RegionClipping = true,
                    LinearCoplanarPairs = true
                };
                warm.Compute();

                long before512 = GC.GetAllocatedBytesForCurrentThread();
                var arr512 = new ExactMeshArrangement(sheets512) {
                    SelfIntersections = true,
                    RegionClipping = true,
                    LinearCoplanarPairs = true
                };
                arr512.Compute();
                long alloc512 = GC.GetAllocatedBytesForCurrentThread() - before512;

                long before1024 = GC.GetAllocatedBytesForCurrentThread();
                var arr1024 = new ExactMeshArrangement(sheets1024) {
                    SelfIntersections = true,
                    RegionClipping = true,
                    LinearCoplanarPairs = true
                };
                arr1024.Compute();
                long alloc1024 = GC.GetAllocatedBytesForCurrentThread() - before1024;

                Assert.True(arr512.UsedLinearCoplanarPairs);
                Assert.True(arr1024.UsedLinearCoplanarPairs);
                Assert.False(arr1024.HasActiveCoplanarPlanes);
                Assert.Equal(0, arr1024.CandidatePairs);
                Assert.Equal(0, arr1024.SelfIntersectingPairs);
                Assert.Equal(1024 * 4, arr1024.Output.Count);
                Assert.True(alloc512 > 0);
                double growth = (double)alloc1024 / alloc512;
                Assert.True(growth < 2.5,
                    $"Expected near-linear allocation growth alloc(1024)/alloc(512) < 2.5, got {growth:F2} ({alloc512 / (1024.0 * 1024.0):F2} -> {alloc1024 / (1024.0 * 1024.0):F2} MiB)");
                Assert.True(alloc1024 < 28L * 1024 * 1024,
                    $"Expected sparse per-plane allocation < 28 MiB for 1024 disjoint sheets, got {alloc1024 / (1024.0 * 1024.0):F2} MiB");
            } finally {
                gParallel.SerialOnThisThread = prevSerial;
            }

            // Isolated single-plane mesh WITH a planar self-overlap must still detect self-intersections bit-identically.
            var selfOverlap = new DMesh3();
            int a0 = selfOverlap.AppendVertex(new Vector3d(0, 0, 0));
            int a1 = selfOverlap.AppendVertex(new Vector3d(2, 0, 0));
            int a2 = selfOverlap.AppendVertex(new Vector3d(2, 2, 0));
            int a3 = selfOverlap.AppendVertex(new Vector3d(0, 2, 0));
            int ac = selfOverlap.AppendVertex(new Vector3d(1, 1, 0));
            selfOverlap.AppendTriangle(a0, a1, ac);
            selfOverlap.AppendTriangle(a1, a2, ac);
            selfOverlap.AppendTriangle(a2, a3, ac);
            selfOverlap.AppendTriangle(a3, a0, ac);
            int o0 = selfOverlap.AppendVertex(new Vector3d(0.25, 0.25, 0));
            int o1 = selfOverlap.AppendVertex(new Vector3d(1.75, 0.25, 0));
            int o2 = selfOverlap.AppendVertex(new Vector3d(0.25, 1.75, 0));
            selfOverlap.AppendTriangle(o0, o1, o2);

            var legSelf = new ExactMeshArrangement(new List<DMesh3> { selfOverlap }) {
                SelfIntersections = true,
                RegionClipping = true,
                LinearCoplanarPairs = false
            };
            var linSelf = new ExactMeshArrangement(new List<DMesh3> { selfOverlap }) {
                SelfIntersections = true,
                RegionClipping = true,
                LinearCoplanarPairs = true
            };
            legSelf.Compute();
            linSelf.Compute();
            Assert.True(legSelf.SelfIntersectingPairs > 0);
            Assert.Equal(legSelf.SelfIntersectingPairs, linSelf.SelfIntersectingPairs);
            Assert.Equal(legSelf.Output.Count, linSelf.Output.Count);

            // Far-away disjoint 4-triangle sheet lying on the SAME active plane (z = 0) as two overlapping boxes
            // must not take the isolated-plane shortcut (entries.Count > 1 -> plane becomes active and needs its Index).
            DMesh3 boxA = FineBox(0, 0, 0, 2, 2, 1, 3);
            DMesh3 boxB = FineBox(1, 0, 0, 3, 2, 1, 3);
            DMesh3 farSheet = new DMesh3();
            int fs0 = farSheet.AppendVertex(new Vector3d(100, 100, 0));
            int fs1 = farSheet.AppendVertex(new Vector3d(101, 100, 0));
            int fs2 = farSheet.AppendVertex(new Vector3d(101, 101, 0));
            int fs3 = farSheet.AppendVertex(new Vector3d(100, 101, 0));
            int fsc = farSheet.AppendVertex(new Vector3d(100.5, 100.5, 0));
            farSheet.AppendTriangle(fs0, fs1, fsc);
            farSheet.AppendTriangle(fs1, fs2, fsc);
            farSheet.AppendTriangle(fs2, fs3, fsc);
            farSheet.AppendTriangle(fs3, fs0, fsc);
            AssertBitIdentical(new List<DMesh3> { boxA, boxB, farSheet }, Ops.Union,
                allowOpen: true, expectActive: true, checkStacks: true, label: "far disjoint sheet on active plane");
        }

        [Fact]
        public void ManyMeshesOnOnePlane_4x4TouchingFineBoxesPlusSlab_BitIdenticalAndUsesCertifiedGridTree()
        {
            // 16 touching FineBoxes (n = 3) plus 1 covering slab = 17 certified meshes on z = 1 (> 8 threshold,
            // exercising CertifiedGridTree in QueryActiveCoplanarPartners and certInputTree in Passes 2A/2C).
            const int K = 4;
            var inputs = new List<DMesh3>(K * K + 1);
            for (int ix = 0; ix < K; ++ix)
                for (int iy = 0; iy < K; ++iy)
                    inputs.Add(FineBox(ix, iy, 0, ix + 1, iy + 1, 1, 3));
            inputs.Add(FineBox(-0.5, -0.5, 1, K + 0.5, K + 0.5, 2, 3));

            ExactMeshBoolean res = AssertBitIdentical(inputs, Ops.Union, expectActive: true, checkStacks: true, label: "4x4 grid + slab Union");
            Assert.True(res.Result.IsClosed());
        }

        [Fact]
        public void NonFiniteGridBox_CertifiedFallbackAndInvalidQueryBox_BitIdentical()
        {
            // Case (a): small box near origin with one top vertex nudged to x = double.Epsilon (sets grid unit = 2^-1074
            // so its own z = 0 pieces have finite grid boxes ~1e223, validBox == true), paired with a larger box on z = 0
            // whose grid coordinates overflow to +/-Infinity (tris_grid_box returns false -> CertifiedFallback).
            // Kills skipping CertifiedFallback and treating a non-finite grid box as finite.
            DMesh3 smallBox = FineBox(0, 0, 0, 1e-100, 1e-100, 1e-100, 3);
            bool nudged = false;
            foreach (int vid in smallBox.VertexIndices()) {
                Vector3d p = smallBox.GetVertex(vid);
                if (p.x == 0 && p.y == 0 && p.z > 0) {
                    smallBox.SetVertex(vid, new Vector3d(double.Epsilon, p.y, p.z));
                    nudged = true;
                    break;
                }
            }
            Assert.True(nudged);
            DMesh3 largeBox = FineBox(-1, -1, 0, 1, 1, 1, 3);
            var inputsA = new List<DMesh3> { smallBox, largeBox };
            AssertBitIdentical(inputsA, Ops.Union, expectActive: true, checkStacks: true, label: "non-finite case (a) Union");
            AssertBitIdentical(inputsA, Ops.Difference, expectActive: true, checkStacks: true, label: "non-finite case (a) Difference");

            // Case (b): two unit-scale boxes overlapping on z = 0 plus a disjoint unit-scale tetrahedron with one vertex at
            // x = double.Epsilon (grid unit = 2^-1074 -> both boxes' grid boxes and piece boxes overflow -> validBox == false).
            // Kills skipping certified meshes when validBox == false.
            var tet = new DMesh3();
            int t0 = tet.AppendVertex(new Vector3d(double.Epsilon, 0, -2));
            int t1 = tet.AppendVertex(new Vector3d(1, 0, -2));
            int t2 = tet.AppendVertex(new Vector3d(0, 1, -2));
            int t3 = tet.AppendVertex(new Vector3d(0, 0, -1));
            tet.AppendTriangle(t0, t2, t1);
            tet.AppendTriangle(t0, t1, t3);
            tet.AppendTriangle(t1, t2, t3);
            tet.AppendTriangle(t2, t0, t3);
            Assert.True(tet.IsClosed());

            DMesh3 bigA = FineBox(0, 0, 0, 2, 2, 1, 3);
            DMesh3 bigB = FineBox(1, 0, 0, 3, 2, 1, 3);
            var inputsB = new List<DMesh3> { bigA, bigB, tet };
            AssertBitIdentical(inputsB, Ops.Union, expectActive: true, checkStacks: true, label: "non-finite case (b) Union");
            AssertBitIdentical(inputsB, Ops.Difference, expectActive: true, checkStacks: true, label: "non-finite case (b) Difference");
        }
    }
}
