using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    public class MeshMiteredOffsetTests
    {
        readonly ITestOutputHelper output;
        public MeshMiteredOffsetTests(ITestOutputHelper output) { this.output = output; }

        static DMesh3 Box(Vector3d min, Vector3d max) => DegenerateFamilies.Box(min, max);

        static double Volume(DMesh3 m) => Invariance.Volume(m);

        static double AxisAlignedAreaShare(DMesh3 m)
        {
            double total = 0, aligned = 0;
            foreach (int tid in m.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                m.GetTriVertices(tid, ref a, ref b, ref c);
                Vector3d n = (b - a).Cross(c - a);
                double len = n.Length;
                if (len <= 0) continue;
                Vector3d u = n / len;
                double area = 0.5 * len;
                total += area;
                if (Math.Max(Math.Abs(u.x), Math.Max(Math.Abs(u.y), Math.Abs(u.z))) > 1.0 - 1e-9)
                    aligned += area;
            }
            return total > 0 ? aligned / total : 0;
        }

        static void AssertClean(DMesh3 m, string label)
        {
            Assert.NotNull(m);
            Assert.True(m.TriangleCount > 0, label + ": empty");
            foreach (int vid in m.VertexIndices())
                Assert.True(m.GetVertex(vid).IsFinite, label + ": non-finite vertex");
            string reason = MeshRobustRepair.NotCleanReason(m, checkSelfIntersections: true);
            if (reason != "") {
                var pairs = MeshRepairMetrics.SelfIntersectionPairs(m);
                var crossings = SolidBooleanPipeline.CrossingTrianglesOfAll(m);
                Assert.Fail($"{label}: not clean: {reason} (tris={m.TriangleCount}, verts={m.VertexCount}, pairs={pairs.Count}, crossings={crossings.Count})");
            }
        }

        static DMesh3 LShapeSolid()
        {
            var poly = new List<Vector2d> {
                new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 5),
                new Vector2d(5, 5), new Vector2d(5, 10), new Vector2d(0, 10)
            };
            var m = new DMesh3();
            int n = poly.Count;
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 0));
            for (int i = 0; i < n; ++i) m.AppendVertex(new Vector3d(poly[i].x, poly[i].y, 4));
            int[][] quads = { new[] { 0, 1, 2, 3 }, new[] { 0, 3, 4, 5 } };
            foreach (int[] q in quads) {
                m.AppendTriangle(q[0], q[2], q[1]);
                m.AppendTriangle(q[0], q[3], q[2]);
                m.AppendTriangle(n + q[0], n + q[1], n + q[2]);
                m.AppendTriangle(n + q[0], n + q[2], n + q[3]);
            }
            for (int i = 0; i < n; ++i) {
                int j = (i + 1) % n;
                m.AppendTriangle(i, j, n + j);
                m.AppendTriangle(i, n + j, n + i);
            }
            return m;
        }

        static DMesh3 OpenFlatPlate(double x0, double x1, double y0, double y1, double z)
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(x0, y0, z));
            int v1 = m.AppendVertex(new Vector3d(x1, y0, z));
            int v2 = m.AppendVertex(new Vector3d(x1, y1, z));
            int v3 = m.AppendVertex(new Vector3d(x0, y1, z));
            m.AppendTriangle(v0, v1, v2);
            m.AppendTriangle(v0, v2, v3);
            return m;
        }

        // Open 90-degree CAD L-bracket: horizontal plate [0, lenX] x [0, lenY] at z = 0 + vertical wall at x = 0, z in [0, lenZ].
        // Consistent normals: horizontal faces -z (down/out), vertical faces -x (left/out) so crease along x=0, z=0 is convex on +.
        static DMesh3 OpenLBracket(double lenX = 2.0, double lenY = 1.0, double lenZ = 2.0)
        {
            var m = new DMesh3();
            int v00 = m.AppendVertex(new Vector3d(0, 0, 0));
            int v01 = m.AppendVertex(new Vector3d(0, lenY, 0));
            int vx0 = m.AppendVertex(new Vector3d(lenX, 0, 0));
            int vx1 = m.AppendVertex(new Vector3d(lenX, lenY, 0));
            int vz0 = m.AppendVertex(new Vector3d(0, 0, lenZ));
            int vz1 = m.AppendVertex(new Vector3d(0, lenY, lenZ));
            // Horizontal plate normal = (0, 0, -1): (v01 - v00) x (vx0 - v00) = (0,1,0) x (1,0,0) = (0,0,-1)
            m.AppendTriangle(v00, v01, vx1);
            m.AppendTriangle(v00, vx1, vx0);
            // Vertical wall normal = (-1, 0, 0): (vz0 - v00) x (v01 - v00) = (0,0,1) x (0,1,0) = (-1,0,0)
            m.AppendTriangle(v00, vz0, vz1);
            m.AppendTriangle(v00, vz1, v01);
            return m;
        }

        // Open-top 5-face box [0, s]^3 (missing z = s top face), outward normals.
        static DMesh3 OpenTopBox(double s = 2.0)
        {
            DMesh3 b = Box(Vector3d.Zero, new Vector3d(s, s, s));
            var remove = new List<int>();
            foreach (int tid in b.TriangleIndices()) {
                Vector3d a = Vector3d.Zero, c = Vector3d.Zero, d = Vector3d.Zero;
                b.GetTriVertices(tid, ref a, ref c, ref d);
                if (Math.Abs(a.z - s) < 1e-12 && Math.Abs(c.z - s) < 1e-12 && Math.Abs(d.z - s) < 1e-12)
                    remove.Add(tid);
            }
            foreach (int tid in remove)
                b.RemoveTriangle(tid, bRemoveIsolatedVertices: false, bPreserveManifold: false);
            return b;
        }

        // Triangular prism wedge with an acute apex angle at x = 0 (angleDeg degrees between upper and lower sloped faces).
        static DMesh3 AcuteWedge(double angleDeg, double length = 2.0, double depth = 1.0)
        {
            double halfRad = 0.5 * angleDeg * Math.PI / 180.0;
            double halfH = length * Math.Tan(halfRad);
            var m = new DMesh3();
            int a0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int b0 = m.AppendVertex(new Vector3d(length, 0, -halfH));
            int c0 = m.AppendVertex(new Vector3d(length, 0, halfH));
            int a1 = m.AppendVertex(new Vector3d(0, depth, 0));
            int b1 = m.AppendVertex(new Vector3d(length, depth, -halfH));
            int c1 = m.AppendVertex(new Vector3d(length, depth, halfH));
            // y = 0 front (-y normal) and y = depth back (+y normal)
            m.AppendTriangle(a0, b0, c0);
            m.AppendTriangle(a1, c1, b1);
            // bottom sloped face
            m.AppendTriangle(a0, a1, b1);
            m.AppendTriangle(a0, b1, b0);
            // top sloped face
            m.AppendTriangle(a0, c0, c1);
            m.AppendTriangle(a0, c1, a1);
            // vertical back face at x = length (+x normal)
            m.AppendTriangle(b0, b1, c1);
            m.AppendTriangle(b0, c1, c0);
            return m;
        }

        // Guide claim: contouring-and-offsets#mitered
        [Fact]
        public void Outward_UnitCube_PreservesSharp90DegreeCornersAndExactVolume()
        {
            var op = new MeshMiteredOffset {
                Mesh = Box(Vector3d.Zero, Vector3d.One),
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = 0.25
            };
            Assert.True(op.Compute(), op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            AssertClean(op.Result, "outward cube");

            AxisAlignedBox3d bb = op.Result.CachedBounds;
            Assert.Equal(-0.25, bb.Min.x, 9); Assert.Equal(-0.25, bb.Min.y, 9); Assert.Equal(-0.25, bb.Min.z, 9);
            Assert.Equal(1.25, bb.Max.x, 9); Assert.Equal(1.25, bb.Max.y, 9); Assert.Equal(1.25, bb.Max.z, 9);
            Assert.Equal(3.375, Volume(op.Result), 8); // (1 + 2*0.25)^3 = 1.5^3
            Assert.True(AxisAlignedAreaShare(op.Result) > 1.0 - 1e-9, "all cube offset faces must remain planar axis-aligned");
        }

        [Fact]
        public void Inward_UnitCube_ShrinksCrisply_AndDeepInsetReturnsEmpty()
        {
            var op = new MeshMiteredOffset {
                Mesh = Box(Vector3d.Zero, Vector3d.One),
                Mode = MeshMiteredOffset.OffsetModes.Inward,
                Distance = 0.2
            };
            Assert.True(op.Compute(), op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            AssertClean(op.Result, "inward cube");

            AxisAlignedBox3d bb = op.Result.CachedBounds;
            Assert.Equal(0.2, bb.Min.x, 9); Assert.Equal(0.2, bb.Min.y, 9); Assert.Equal(0.2, bb.Min.z, 9);
            Assert.Equal(0.8, bb.Max.x, 9); Assert.Equal(0.8, bb.Max.y, 9); Assert.Equal(0.8, bb.Max.z, 9);
            Assert.Equal(0.216, Volume(op.Result), 8); // 0.6^3
            Assert.True(AxisAlignedAreaShare(op.Result) > 1.0 - 1e-9);

            // Deep inset past half thickness cleanly consumes the solid
            op.Distance = 0.6;
            Assert.True(op.Compute(), op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Empty, op.Status);
            Assert.Equal(0, op.Result.TriangleCount);
        }

        [Fact]
        public void Outward_And_Inward_NonConvexLShape_PreservesConvexAndConcaveCreases()
        {
            DMesh3 lshape = LShapeSolid();

            var outOp = new MeshMiteredOffset { Mesh = lshape, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.5 };
            Assert.True(outOp.Compute(), outOp.Error);
            AssertClean(outOp.Result, "outward L-shape");
            // Outer [-0.5, 10.5]^2 (11x11) minus notch [5.5, 10.5]^2 (5x5), height 5 => (121 - 25) * 5 = 480
            Assert.Equal(480.0, Volume(outOp.Result), 6);
            Assert.True(AxisAlignedAreaShare(outOp.Result) > 1.0 - 1e-9);

            var inOp = new MeshMiteredOffset { Mesh = lshape, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.5 };
            Assert.True(inOp.Compute(), inOp.Error);
            AssertClean(inOp.Result, "inward L-shape");
            // Outer [0.5, 9.5]^2 (9x9) minus notch [4.5, 9.5]^2 (5x5), height 3 => (81 - 25) * 3 = 168
            Assert.Equal(168.0, Volume(inOp.Result), 6);
            Assert.True(AxisAlignedAreaShare(inOp.Result) > 1.0 - 1e-9);
        }

        // Guide claim: contouring-and-offsets#mitered
        [Fact]
        public void DoubleSided_OpenCADSheets_FlatPlate_LBracket_And_OpenTopBox()
        {
            // 1. Flat plate [0,1]^2 at z=0 thickened by +-0.1 => exact slab volume 0.2
            var plateOp = new MeshMiteredOffset {
                Mesh = OpenFlatPlate(0, 1, 0, 1, 0),
                Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                Distance = 0.1
            };
            Assert.True(plateOp.Compute(), plateOp.Error);
            AssertClean(plateOp.Result, "flat plate");
            Assert.Equal(0.2, Volume(plateOp.Result), 8);
            Assert.Equal(-0.1, plateOp.Result.CachedBounds.Min.z, 9);
            Assert.Equal(0.1, plateOp.Result.CachedBounds.Max.z, 9);

            // 2. Open 90-degree CAD L-bracket thickened by +-0.1 => exact mitered volume 0.80
            var lOp = new MeshMiteredOffset {
                Mesh = OpenLBracket(2.0, 1.0, 2.0),
                Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                Distance = 0.1
            };
            Assert.True(lOp.Compute(), lOp.Error);
            AssertClean(lOp.Result, "open L-bracket");
            Assert.Equal(0.80, Volume(lOp.Result), 7);
            AxisAlignedBox3d lb = lOp.Result.CachedBounds;
            Assert.Equal(-0.1, lb.Min.x, 9); Assert.Equal(2.0, lb.Max.x, 9);
            Assert.Equal(-0.1, lb.Min.z, 9); Assert.Equal(2.0, lb.Max.z, 9);
            Assert.True(AxisAlignedAreaShare(lOp.Result) > 1.0 - 1e-9);

            // 3. Open-top 5-face box [0,2]^3 thickened by +-0.1 => exact mitered shell volume 4.008
            var uOp = new MeshMiteredOffset {
                Mesh = OpenTopBox(2.0),
                Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                Distance = 0.1
            };
            Assert.True(uOp.Compute(), uOp.Error);
            AssertClean(uOp.Result, "open-top box");
            Assert.Equal(4.008, Volume(uOp.Result), 6);
            Assert.True(AxisAlignedAreaShare(uOp.Result) > 1.0 - 1e-9);

            // 4. Large self-overlapping thickening: d = 0.5 leaves crisp [0.5, 1.5]^2 x [0.5, 2.0] cavity (volume 3*3*2.5 - 1*1*1.5 = 21.0)
            uOp.Distance = 0.5;
            Assert.True(uOp.Compute(), uOp.Error);
            AssertClean(uOp.Result, "open-top box d=0.5");
            Assert.Equal(21.0, Volume(uOp.Result), 5);
            Assert.True(AxisAlignedAreaShare(uOp.Result) > 1.0 - 1e-9);

            // 5. Very large thickening d = 1.2 closes inner cavity completely into [-1.2, 3.2]^2 x [-1.2, 2.0] (volume 4.4^2 * 3.2 = 61.952)
            uOp.Distance = 1.2;
            Assert.True(uOp.Compute(), uOp.Error);
            AssertClean(uOp.Result, "open-top box d=1.2");
            Assert.Equal(61.952, Volume(uOp.Result), 5);
            Assert.True(AxisAlignedAreaShare(uOp.Result) > 1.0 - 1e-9);
        }

        static DMesh3 RegularTetrahedron()
        {
            var m = new DMesh3();
            int v0 = m.AppendVertex(new Vector3d(1, 1, 1));
            int v1 = m.AppendVertex(new Vector3d(1, -1, -1));
            int v2 = m.AppendVertex(new Vector3d(-1, 1, -1));
            int v3 = m.AppendVertex(new Vector3d(-1, -1, 1));
            m.AppendTriangle(v0, v1, v2);
            m.AppendTriangle(v0, v3, v1);
            m.AppendTriangle(v0, v2, v3);
            m.AppendTriangle(v1, v3, v2);
            return m;
        }

        // Guide claim: contouring-and-offsets#mitered
        [Fact]
        public void AcuteWedge_And_Tetrahedron_MiterLimit_BevelClampsSpike()
        {
            DMesh3 wedge = AcuteWedge(15.0);
            double d = 0.1;

            var clamped = new MeshMiteredOffset {
                Mesh = wedge,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = d,
                MiterLimit = 2.0
            };
            Assert.True(clamped.Compute(), clamped.Error);
            AssertClean(clamped.Result, "clamped acute wedge");
            // Bevel cap restricts apex extrusion in -x to MiterLimit * d = 0.2
            Assert.True(clamped.Result.CachedBounds.Min.x >= -2.0 * d - 1e-6,
                $"expected bevel clamp >= -0.2, got {clamped.Result.CachedBounds.Min.x}");

            var sharp = new MeshMiteredOffset {
                Mesh = wedge,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = d,
                MiterLimit = 10.0
            };
            Assert.True(sharp.Compute(), sharp.Error);
            AssertClean(sharp.Result, "sharp acute wedge");
            // Exact miter reaches -d / sin(7.5 deg) ~= -0.766
            Assert.True(sharp.Result.CachedBounds.Min.x < -0.7,
                $"expected sharp miter < -0.7, got {sharp.Result.CachedBounds.Min.x}");

            // Regular tetrahedron: edge miter ratio is sqrt(3) ~= 1.732 < 2.0, while 3-face corner ratio is 3.0 > 2.0.
            // Tests corner-only bevel half-space clamping when no edge is individually bevelled.
            DMesh3 tet = RegularTetrahedron();
            double r0 = Math.Sqrt(3.0);
            var tetSharp = new MeshMiteredOffset { Mesh = tet, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.2, MiterLimit = 4.0 };
            Assert.True(tetSharp.Compute(), tetSharp.Error);
            AssertClean(tetSharp.Result, "sharp tet");
            double maxRSharp = 0;
            foreach (int vid in tetSharp.Result.VertexIndices())
                maxRSharp = Math.Max(maxRSharp, tetSharp.Result.GetVertex(vid).Length);
            Assert.Equal(r0 + 3.0 * 0.2, maxRSharp, 6);

            var tetBevel = new MeshMiteredOffset { Mesh = tet, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.2, MiterLimit = 2.0 };
            Assert.True(tetBevel.Compute(), tetBevel.Error);
            AssertClean(tetBevel.Result, "bevelled tet");
            double maxRBevel = 0;
            foreach (int vid in tetBevel.Result.VertexIndices())
                maxRBevel = Math.Max(maxRBevel, tetBevel.Result.GetVertex(vid).Length);
            Assert.True(maxRBevel < maxRSharp - 0.1, $"expected corner bevel to truncate tet tip: bevel={maxRBevel}, sharp={maxRSharp}");
            Assert.True(Volume(tetBevel.Result) < Volume(tetSharp.Result));
        }

        [Fact]
        public void CompareWithAlphaWrap_OpenCADBracket_CrisperFeaturesAndFarFewerTriangles()
        {
            DMesh3 bracket = OpenLBracket(2.0, 1.0, 2.0);
            double d = 0.05;

            var miter = new MeshMiteredOffset {
                Mesh = bracket,
                Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                Distance = d
            };
            Assert.True(miter.Compute(), miter.Error);
            AssertClean(miter.Result, "miter L-bracket");

            var wrap = new MeshAlphaWrap(bracket) { Offset = d, Alpha = 3.0 * d };
            Assert.True(wrap.Compute(), wrap.Error);
            AssertClean(wrap.Result, "alpha wrap L-bracket");

            double miterPlanar = AxisAlignedAreaShare(miter.Result);
            double wrapPlanar = AxisAlignedAreaShare(wrap.Result);
            double miterVol = Volume(miter.Result);
            double wrapVol = Volume(wrap.Result);
            output.WriteLine($"[Standalone Bracket d={d}] MiteredOffset: tris={miter.Result.TriangleCount}, planar={miterPlanar:P2}, vol={miterVol:F6} | AlphaWrap: tris={wrap.Result.TriangleCount}, planar={wrapPlanar:P2}, vol={wrapVol:F6}");

            // Exact volume of thickened L-bracket at d=0.05: (2.05 * 0.1 + 1.95 * 0.1) * 1.0 = 0.40
            Assert.Equal(0.40, miterVol, 7);
            Assert.True(miterPlanar > 1.0 - 1e-9, $"miter planar share={miterPlanar}");
            Assert.True(wrapPlanar < 0.90, $"expected alpha wrap rounding on edges/corners, got planar share={wrapPlanar}");
            Assert.True(miter.Result.TriangleCount * 5 < wrap.Result.TriangleCount,
                $"expected far fewer triangles than AlphaWrap: miter={miter.Result.TriangleCount}, wrap={wrap.Result.TriangleCount}");

            // End-to-end SolidBooleanPipeline comparison: Union of closed base block with open CAD L-bracket
            DMesh3 baseBlock = Box(new Vector3d(0, 0, -0.5), new Vector3d(2, 1, 0));
            var miterPipe = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = d
            };
            Assert.True(miterPipe.Compute(), miterPipe.Error);
            Assert.True(miterPipe.Report.Clean, miterPipe.Report.NotCleanReason);

            // Compare against AlphaWrap-wrapped bracket unioned with the same base block
            var wrapPipe = new SolidBooleanPipeline(baseBlock, wrap.Result, ExactMeshBoolean.Operations.Union);
            Assert.True(wrapPipe.Compute(), wrapPipe.Error);
            Assert.True(wrapPipe.Report.Clean, wrapPipe.Report.NotCleanReason);

            double miterPipePlanar = AxisAlignedAreaShare(miterPipe.Result);
            double wrapPipePlanar = AxisAlignedAreaShare(wrapPipe.Result);
            output.WriteLine($"[Pipeline Union d={d}] ThickenOpenSheet: tris={miterPipe.Result.TriangleCount}, planar={miterPipePlanar:P2}, vol={Volume(miterPipe.Result):F6} | AlphaWrap+Bool: tris={wrapPipe.Result.TriangleCount}, planar={wrapPipePlanar:P2}, vol={Volume(wrapPipe.Result):F6}");

            Assert.True(miterPipePlanar > 1.0 - 1e-9);
            Assert.True(wrapPipePlanar < 0.96);
            Assert.True(miterPipe.Result.TriangleCount * 5 < wrapPipe.Result.TriangleCount,
                $"pipeline union tris: miter={miterPipe.Result.TriangleCount}, wrap={wrapPipe.Result.TriangleCount}");
        }

        [Fact]
        public void SolidBooleanPipeline_ThickenOpenSheet_Union_Intersection_Difference()
        {
            // Base CAD solid block [0, 2] x [0, 1] x [-0.5, 0] (volume 1.0)
            DMesh3 baseBlock = Box(new Vector3d(0, 0, -0.5), new Vector3d(2, 1, 0));
            // Open L-bracket sitting at z = 0 and rising along x = 0 to z = 1.5
            DMesh3 bracket = OpenLBracket(2.0, 1.0, 1.5);

            // 0. Default InputRepair = Refuse still fails with OpenInput
            var refused = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union);
            Assert.False(refused.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.OpenInput, refused.Status);

            // 1. Union: base block + thickened L-bracket (half-thickness 0.1 => exact total volume 1.50)
            var unionPipe = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = 0.1
            };
            Assert.True(unionPipe.Compute(), unionPipe.Error);
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.Success, unionPipe.Status);
            Assert.True(unionPipe.Report.Clean, unionPipe.Report.NotCleanReason);
            Assert.Single(unionPipe.Report.RepairedInputs);
            Assert.Equal("MeshMiteredOffset", unionPipe.Report.RepairedInputs[0].Method);
            Assert.Equal(1.50, Volume(unionPipe.Result), 6);
            Assert.True(AxisAlignedAreaShare(unionPipe.Result) > 1.0 - 1e-9);

            // 2. Intersection: box [-0.5, 1.0] x [0, 1] x [-0.5, 1.0] intersect thickened L-bracket (half-thickness 0.1 => exact 0.40)
            var interPipe = new SolidBooleanPipeline(Box(new Vector3d(-0.5, 0, -0.5), new Vector3d(1.0, 1.0, 1.0)), bracket, ExactMeshBoolean.Operations.Intersection) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = 0.1
            };
            Assert.True(interPipe.Compute(), interPipe.Error);
            Assert.True(interPipe.Report.Clean, interPipe.Report.NotCleanReason);
            Assert.Equal("MeshMiteredOffset", interPipe.Report.RepairedInputs[0].Method);
            Assert.Equal(0.40, Volume(interPipe.Result), 6);

            // 3. Difference: block [-0.5, 2.5] x [0, 1] x [-0.5, 1.5] (volume 6.0) minus open vertical fin plate at x = 1, z in [0, 2]
            //    thickened by +-0.1 => cuts crisp slot x in [0.9, 1.1], y in [0, 1], z in [0, 1.5] (volume 0.30) => remaining 5.70
            var fin = new DMesh3();
            int f0 = fin.AppendVertex(new Vector3d(1.0, -0.2, 0.0));
            int f1 = fin.AppendVertex(new Vector3d(1.0, 1.2, 0.0));
            int f2 = fin.AppendVertex(new Vector3d(1.0, 1.2, 2.0));
            int f3 = fin.AppendVertex(new Vector3d(1.0, -0.2, 2.0));
            fin.AppendTriangle(f0, f1, f2);
            fin.AppendTriangle(f0, f2, f3);
            var diffPipe = new SolidBooleanPipeline(Box(new Vector3d(-0.5, 0, -0.5), new Vector3d(2.5, 1.0, 1.5)), fin, ExactMeshBoolean.Operations.Difference) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = 0.1
            };
            Assert.True(diffPipe.Compute(), diffPipe.Error);
            Assert.True(diffPipe.Report.Clean, diffPipe.Report.NotCleanReason);
            Assert.Single(diffPipe.Report.RepairedInputs);
            Assert.Equal("MeshMiteredOffset", diffPipe.Report.RepairedInputs[0].Method);
            Assert.Equal(5.70, Volume(diffPipe.Result), 6);
            Assert.True(AxisAlignedAreaShare(diffPipe.Result) > 1.0 - 1e-9);

            // 4. Explicit InputRole.Sheet is still respected even when InputRepair = ThickenOpenSheet (cuts half-space, not a slot)
            var cuttingSheet = new DMesh3();
            int s0 = cuttingSheet.AppendVertex(new Vector3d(1.0, -0.2, -1.0));
            int s1 = cuttingSheet.AppendVertex(new Vector3d(1.0, 1.2, -1.0));
            int s2 = cuttingSheet.AppendVertex(new Vector3d(1.0, 1.2, 2.0));
            int s3 = cuttingSheet.AppendVertex(new Vector3d(1.0, -0.2, 2.0));
            // Normal points -x: (s1-s0)x(s2-s0) = (0,1.4,0)x(0,1.4,3) = (+4.2,0,0) -> reverse so normal is -x (keeps x < 1)
            cuttingSheet.AppendTriangle(s0, s2, s1);
            cuttingSheet.AppendTriangle(s0, s3, s2);
            var sheetPipe = new SolidBooleanPipeline(Box(new Vector3d(-0.5, 0, -0.5), new Vector3d(2.5, 1.0, 1.5)), cuttingSheet, ExactMeshBoolean.Operations.Difference) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = 0.1,
                InputRoles = new List<ExactMeshBoolean.InputRole> { ExactMeshBoolean.InputRole.Solid, ExactMeshBoolean.InputRole.Sheet }
            };
            Assert.True(sheetPipe.Compute(), sheetPipe.Error);
            Assert.Empty(sheetPipe.Report.RepairedInputs);
            Assert.Equal(3.0, Volume(sheetPipe.Result), 6); // keeps [-0.5, 1.0] x [0, 1] x [-0.5, 1.5] = 1.5 * 1 * 2 = 3.0

            // 5. Relative default thickness (OpenSheetHalfThickness = 0) works cleanly
            var relPipe = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                RelativeOpenSheetHalfThickness = 0.02
            };
            Assert.True(relPipe.Compute(), relPipe.Error);
            Assert.True(relPipe.Report.Clean, relPipe.Report.NotCleanReason);
            Assert.Equal("MeshMiteredOffset", relPipe.Report.RepairedInputs[0].Method);

            // 6. Invalid ThickenOpenSheet parameters fail upfront with InvalidInput (also on closed inputs)
            var badThick = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = -0.1
            };
            Assert.False(badThick.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, badThick.Status);

            var badMiterClosed = new SolidBooleanPipeline(Box(Vector3d.Zero, Vector3d.One), Box(new Vector3d(0.5, 0, 0), new Vector3d(1.5, 1, 1)), ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetMiterLimit = 0.5
            };
            Assert.False(badMiterClosed.Compute());
            Assert.Equal(SolidBooleanPipeline.PipelineStatus.InvalidInput, badMiterClosed.Status);

            // 7. Closed inputs are never altered by ThickenOpenSheet
            var closedPipe = new SolidBooleanPipeline(Box(Vector3d.Zero, Vector3d.One), Box(new Vector3d(0.5, 0, 0), new Vector3d(1.5, 1, 1)), ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = 0.1
            };
            Assert.True(closedPipe.Compute(), closedPipe.Error);
            Assert.Empty(closedPipe.Report.RepairedInputs);
            Assert.Equal(1.5, Volume(closedPipe.Result), 7);
        }

        static DMesh3 Unweld(DMesh3 src)
        {
            var dst = new DMesh3();
            foreach (int tid in src.TriangleIndices()) {
                Index3i t = src.GetTriangle(tid);
                int a = dst.AppendVertex(src.GetVertex(t.a));
                int b = dst.AppendVertex(src.GetVertex(t.b));
                int c = dst.AppendVertex(src.GetVertex(t.c));
                dst.AppendTriangle(a, b, c);
            }
            return dst;
        }

        static DMesh3 AcuteCone(int segments, double halfAngleDeg, double height = 2.0)
        {
            double r = height * Math.Tan(halfAngleDeg * Math.PI / 180.0);
            var m = new DMesh3();
            int apex = m.AppendVertex(new Vector3d(0, 0, height));
            int center = m.AppendVertex(new Vector3d(0, 0, 0));
            var ring = new int[segments];
            for (int i = 0; i < segments; ++i) {
                double ang = 2.0 * Math.PI * i / segments;
                ring[i] = m.AppendVertex(new Vector3d(r * Math.Cos(ang), r * Math.Sin(ang), 0));
            }
            for (int i = 0; i < segments; ++i) {
                int j = (i + 1) % segments;
                // Side face outward: (ring[i] -> ring[j] -> apex)
                m.AppendTriangle(ring[i], ring[j], apex);
                // Bottom face outward (-z): (center -> ring[j] -> ring[i])
                m.AppendTriangle(center, ring[j], ring[i]);
            }
            return m;
        }

        static DMesh3 HollowBox(double outer = 2.0, double inner = 1.0)
        {
            DMesh3 m = Box(new Vector3d(-outer, -outer, -outer), new Vector3d(outer, outer, outer));
            DMesh3 cav = Box(new Vector3d(-inner, -inner, -inner), new Vector3d(inner, inner, inner));
            cav.ReverseOrientation();
            var vmap = new Dictionary<int, int>();
            foreach (int vid in cav.VertexIndices())
                vmap[vid] = m.AppendVertex(cav.GetVertex(vid));
            foreach (int tid in cav.TriangleIndices()) {
                Index3i t = cav.GetTriangle(tid);
                m.AppendTriangle(vmap[t.a], vmap[t.b], vmap[t.c]);
            }
            return m;
        }

        [Fact]
        public void UnweldedSoups_And_InconsistentOpenSheets_MatchWeldedConsistentResults()
        {
            // 1. Unwelded STL-like closed cube produces exact outward offset (no missing edge/corner notches)
            DMesh3 cube = Box(Vector3d.Zero, Vector3d.One);
            var opWelded = new MeshMiteredOffset { Mesh = cube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            var opSoup = new MeshMiteredOffset { Mesh = Unweld(cube), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            Assert.True(opWelded.Compute(), opWelded.Error);
            Assert.True(opSoup.Compute(), opSoup.Error);
            AssertClean(opSoup.Result, "unwelded outward cube");
            Assert.Equal(3.375, Volume(opSoup.Result), 8);
            Assert.Equal("", Invariance.Difference(opWelded.Result, opSoup.Result));

            // 2. Unwelded open CAD L-bracket produces exact DoubleSided mitered shell
            DMesh3 bracket = OpenLBracket(2.0, 1.0, 2.0);
            var bWelded = new MeshMiteredOffset { Mesh = bracket, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1 };
            var bSoup = new MeshMiteredOffset { Mesh = Unweld(bracket), Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1 };
            Assert.True(bWelded.Compute(), bWelded.Error);
            Assert.True(bSoup.Compute(), bSoup.Error);
            AssertClean(bSoup.Result, "unwelded L-bracket");
            Assert.Equal(0.80, Volume(bSoup.Result), 7);
            Assert.Equal("", Invariance.Difference(bWelded.Result, bSoup.Result));

            // 3. Inconsistently oriented open CAD L-bracket (one plate flipped) produces identical DoubleSided result
            DMesh3 flippedSheet = new DMesh3(bracket);
            // Reverse the vertical wall triangles (tids 2 and 3)
            Index3i t2 = flippedSheet.GetTriangle(2);
            Index3i t3 = flippedSheet.GetTriangle(3);
            flippedSheet.RemoveTriangle(2, false, false);
            flippedSheet.RemoveTriangle(3, false, false);
            flippedSheet.AppendTriangle(t2.a, t2.c, t2.b);
            flippedSheet.AppendTriangle(t3.a, t3.c, t3.b);
            var bInconsistent = new MeshMiteredOffset { Mesh = flippedSheet, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1 };
            Assert.True(bInconsistent.Compute(), bInconsistent.Error);
            AssertClean(bInconsistent.Result, "inconsistent L-bracket");
            Assert.Equal(0.80, Volume(bInconsistent.Result), 7);
            Assert.True(AxisAlignedAreaShare(bInconsistent.Result) > 1.0 - 1e-9);
        }

        [Fact]
        public void HighValenceCone_MiterLimit_BevelClampsArbitraryValence()
        {
            // 18-sided acute pyramid/cone (valence 18 > old 12/16 cutoffs, circum-half-angle 15 deg):
            // face apothem half-angle has tan(theta) = tan(15 deg) * cos(pi/18) => exact tip = 2.0 + d / sin(theta)
            double d = 0.1;
            const int Segments = 18;
            DMesh3 cone = AcuteCone(Segments, 15.0, height: 2.0);
            var coneSharp = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 5.0 };
            Assert.True(coneSharp.Compute(), coneSharp.Error);
            AssertClean(coneSharp.Result, "18-sided sharp cone");
            double tanFace = Math.Tan(15.0 * Math.PI / 180.0) * Math.Cos(Math.PI / Segments);
            double sinFace = tanFace / Math.Sqrt(1.0 + tanFace * tanFace);
            double expectedTipZ = 2.0 + d / sinFace;
            Assert.True(Math.Abs(coneSharp.Result.CachedBounds.Max.z - expectedTipZ) < 1e-6,
                $"expected 18-sided cone sharp tip {expectedTipZ:F6}, got {coneSharp.Result.CachedBounds.Max.z:F6}");

            var coneBevel = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 2.0 };
            Assert.True(coneBevel.Compute(), coneBevel.Error);
            AssertClean(coneBevel.Result, "18-sided bevelled cone");
            // Bevel cap clamps tip cleanly at 2.0 + MiterLimit * d = 2.2 (must NOT collapse below 2.0 + d = 2.1)
            Assert.Equal(2.2, coneBevel.Result.CachedBounds.Max.z, 3);
            Assert.True(Volume(coneBevel.Result) < Volume(coneSharp.Result));
        }

        [Fact]
        public void BowtieVertex_RazorFold_And_MiterLimitOne()
        {
            // 1. Bowtie vertex: two cubes sharing (0,0,0) with second cube rotated 45 deg around Z
            DMesh3 bowtie = Box(new Vector3d(-1, -1, -1), Vector3d.Zero);
            DMesh3 c2 = Box(Vector3d.Zero, Vector3d.One);
            double ang = Math.PI / 4.0;
            double ca = Math.Cos(ang), sa = Math.Sin(ang);
            var vmap = new Dictionary<int, int>();
            foreach (int vid in c2.VertexIndices()) {
                Vector3d p = c2.GetVertex(vid);
                Vector3d rp = new Vector3d(ca * p.x - sa * p.y, sa * p.x + ca * p.y, p.z);
                vmap[vid] = bowtie.AppendVertex(rp);
            }
            foreach (int tid in c2.TriangleIndices()) {
                Index3i t = c2.GetTriangle(tid);
                bowtie.AppendTriangle(vmap[t.a], vmap[t.b], vmap[t.c]);
            }
            var bowtieOp = new MeshMiteredOffset { Mesh = bowtie, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.True(bowtieOp.Compute(), bowtieOp.Error);
            AssertClean(bowtieOp.Result, "bowtie cubes");
            // First cube [-1.1, 0.1]^3 and second rotated cube must both extend cleanly to their full offset bounds
            Assert.True(bowtieOp.Result.CachedBounds.Min.z <= -1.1 + 1e-6);
            Assert.True(bowtieOp.Result.CachedBounds.Max.z >= 1.1 - 1e-6);

            // 2. Exact 180-degree razor fold (z = 0 opposing coplanar sheets sharing edge x = 0, y in [0, 1])
            var exactFold = new DMesh3();
            int e0 = exactFold.AppendVertex(new Vector3d(0, 0, 0));
            int e1 = exactFold.AppendVertex(new Vector3d(0, 1, 0));
            int e2 = exactFold.AppendVertex(new Vector3d(1, 0, 0));
            int e3 = exactFold.AppendVertex(new Vector3d(1, 1, 0));
            int e4 = exactFold.AppendVertex(new Vector3d(0.8, 0, 0));
            int e5 = exactFold.AppendVertex(new Vector3d(0.8, 1, 0));
            exactFold.AppendTriangle(e0, e1, e3);
            exactFold.AppendTriangle(e0, e3, e2);
            exactFold.AppendTriangle(e1, e0, e4);
            exactFold.AppendTriangle(e1, e4, e5);
            var foldM1 = new MeshMiteredOffset { Mesh = exactFold, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1, MiterLimit = 1.0 };
            Assert.True(foldM1.Compute(), foldM1.Error);
            AssertClean(foldM1.Result, "exact 180-deg razor fold MiterLimit=1");
            Assert.Equal(-0.1, foldM1.Result.CachedBounds.Min.x, 5);

            var foldM2 = new MeshMiteredOffset { Mesh = exactFold, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1, MiterLimit = 2.0 };
            Assert.True(foldM2.Compute(), foldM2.Error);
            AssertClean(foldM2.Result, "exact 180-deg razor fold MiterLimit=2");
            Assert.Equal(-0.2, foldM2.Result.CachedBounds.Min.x, 5);

            // 3. MiterLimit = 1.0 on unit cube chamfers all edges & corners cleanly
            var chamfer = new MeshMiteredOffset {
                Mesh = Box(Vector3d.Zero, Vector3d.One),
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = 0.2,
                MiterLimit = 1.0
            };
            Assert.True(chamfer.Compute(), chamfer.Error);
            AssertClean(chamfer.Result, "MiterLimit=1 cube");
            // Volume strictly between un-chamfered sharp offset 1.4^3 = 2.744 and input + 6 face prisms = 1 + 1.2 = 2.2
            double vChamfer = Volume(chamfer.Result);
            Assert.True(vChamfer > 2.2 && vChamfer < 2.744, $"unexpected chamfered cube volume {vChamfer}");
        }

        static DMesh3 ShallowOpenDome(double slope)
        {
            var m = new DMesh3();
            int c = m.AppendVertex(new Vector3d(0, 0, 0));
            int px = m.AppendVertex(new Vector3d(1, 0, -slope));
            int py = m.AppendVertex(new Vector3d(0, 1, -slope));
            int nx = m.AppendVertex(new Vector3d(-1, 0, -slope));
            int ny = m.AppendVertex(new Vector3d(0, -1, -slope));
            m.AppendTriangle(c, px, py);
            m.AppendTriangle(c, py, nx);
            m.AppendTriangle(c, nx, ny);
            m.AppendTriangle(c, ny, px);
            return m;
        }

        [Fact]
        public void GentlyCurvedSurfaces_NoBackwardSpikes()
        {
            // 1. Shallow open domes (s = 0.03 and s = 0.01): thickened by +-0.1 must stay tightly within [-slope - d, +d] (no backward spike!)
            foreach (double slope in new[] { 0.03, 0.01 }) {
                double d = 0.1;
                var domeOp = new MeshMiteredOffset {
                    Mesh = ShallowOpenDome(slope),
                    Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                    Distance = d,
                    MiterLimit = 4.0
                };
                Assert.True(domeOp.Compute(), $"dome s={slope}: {domeOp.Error}");
                AssertClean(domeOp.Result, $"dome s={slope}");
                AxisAlignedBox3d bb = domeOp.Result.CachedBounds;
                // Must not shoot backward below (-slope - d) or upward past +d * (1 + slope)
                Assert.True(bb.Min.z >= -slope - d - 1e-4, $"dome s={slope} backward spike: Min.z={bb.Min.z}");
                Assert.True(bb.Max.z <= d + 1e-3, $"dome s={slope} apex overshoot: Max.z={bb.Max.z}");
                Assert.True(bb.Max.z >= d - 1e-4, $"dome s={slope} missing corner cap: Max.z={bb.Max.z}");
            }

            // 2. Smooth subdivided sphere (normalized cube, EdgeVertices=3): Outward and Inward stay clean and close to analytic radii
            DMesh3 sphere = new Sphere3Generator_NormalizedCube { Radius = 1.0, EdgeVertices = 3 }.Generate().MakeDMesh();
            var spOut = new MeshMiteredOffset { Mesh = sphere, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.True(spOut.Compute(), spOut.Error);
            AssertClean(spOut.Result, "sphere outward");
            Assert.True(spOut.Result.CachedBounds.Max.x <= 1.15 && spOut.Result.CachedBounds.Max.x >= 1.09);

            var spIn = new MeshMiteredOffset { Mesh = sphere, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1 };
            Assert.True(spIn.Compute(), spIn.Error);
            AssertClean(spIn.Result, "sphere inward");
            Assert.True(spIn.Result.CachedBounds.Max.x <= 0.92 && spIn.Result.CachedBounds.Max.x >= 0.85);
        }

        [Fact]
        public void TouchingEdgeSolids_AttachedFin_And_Contacts()
        {
            // 1. Two closed cubes touching along a shared non-manifold edge ([0,1]^3 and [1,2]x[1,2]x[0,1])
            DMesh3 edgeTouch = Box(Vector3d.Zero, Vector3d.One);
            DMesh3 secondCube = Box(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1));
            var vmap = new Dictionary<int, int>();
            foreach (int vid in secondCube.VertexIndices())
                vmap[vid] = edgeTouch.AppendVertex(secondCube.GetVertex(vid));
            foreach (int tid in secondCube.TriangleIndices()) {
                Index3i t = secondCube.GetTriangle(tid);
                edgeTouch.AppendTriangle(vmap[t.a], vmap[t.b], vmap[t.c]);
            }
            var etOut = new MeshMiteredOffset { Mesh = edgeTouch, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.True(etOut.Compute(), etOut.Error);
            AssertClean(etOut.Result, "edge-touching cubes outward");
            // Two overlapping [-0.1, 1.1]^3 and [0.9, 2.1]^2 x [-0.1, 1.1]: overlap is [0.9,1.1]^2 x [-0.1,1.1] = 0.2*0.2*1.2 = 0.048
            // Total volume = 2 * 1.2^3 - 0.048 = 3.456 - 0.048 = 3.408
            Assert.Equal(3.408, Volume(etOut.Result), 5);

            var etIn = new MeshMiteredOffset { Mesh = edgeTouch, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1 };
            Assert.True(etIn.Compute(), etIn.Error);
            AssertClean(etIn.Result, "edge-touching cubes inward");
            // Two disjoint shrunk cubes 0.8^3 each => total volume 2 * 0.512 = 1.024
            Assert.Equal(1.024, Volume(etIn.Result), 5);

            // 4. Closed cube + attached open fin sharing a cube edge (via duplicated vertices) must be rejected as NotClosed
            DMesh3 cubePlusFin = Box(Vector3d.Zero, Vector3d.One);
            int fa = cubePlusFin.AppendVertex(new Vector3d(1, 0, 0));
            int fb = cubePlusFin.AppendVertex(new Vector3d(1, 1, 0));
            int fc = cubePlusFin.AppendVertex(new Vector3d(2, 0.5, 0));
            cubePlusFin.AppendTriangle(fa, fb, fc);
            var finOp = new MeshMiteredOffset { Mesh = cubePlusFin, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.False(finOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.NotClosed, finOp.Status);

            // 5. Exact touching contact: two disjoint cubes [0,1]^3 and [1.5, 2.5] x [1.5, 2.5] x [0, 1]
            //    offset outward by d = 0.25 => [-0.25, 1.25]^3 and [1.25, 2.75]^2 x [-0.25, 1.25] meet along the exact edge x=1.25, y=1.25
            DMesh3 contactCubes = Box(Vector3d.Zero, Vector3d.One);
            DMesh3 cOther = Box(new Vector3d(1.5, 1.5, 0), new Vector3d(2.5, 2.5, 1));
            var cmap = new Dictionary<int, int>();
            foreach (int vid in cOther.VertexIndices()) cmap[vid] = contactCubes.AppendVertex(cOther.GetVertex(vid));
            foreach (int tid in cOther.TriangleIndices()) {
                Index3i t = cOther.GetTriangle(tid);
                contactCubes.AppendTriangle(cmap[t.a], cmap[t.b], cmap[t.c]);
            }
            var contactOp = new MeshMiteredOffset { Mesh = contactCubes, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            Assert.True(contactOp.Compute(), contactOp.Error);
            Assert.True(contactOp.RoundingClean);
            Assert.True(contactOp.Contacts > 0, $"expected exact edge contact Contacts > 0, got {contactOp.Contacts}");
            Assert.Equal(2.0 * 3.375, Volume(contactOp.Result), 6);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(contactOp.Result, checkSelfIntersections: false));
            Assert.Empty(SolidBooleanPipeline.CrossingTrianglesOfAll(contactOp.Result));
        }

        [Fact]
        public void HollowSolid_MultiComponentInsideOut_SliverTriangle_And_TinyDistance()
        {
            // 1. Hollow cube (outer [-2,2]^3 minus cavity [-1,1]^3, volume 64 - 8 = 56):
            //    Outward d=0.25 => outer [-2.25,2.25]^3 (4.5^3 = 91.125) minus shrunk cavity [-0.75,0.75]^3 (1.5^3 = 3.375) = 87.75
            //    Inward  d=0.25 => outer [-1.75,1.75]^3 (3.5^3 = 42.875) minus grown cavity [-1.25,1.25]^3 (2.5^3 = 15.625) = 27.25
            DMesh3 hollow = HollowBox(2.0, 1.0);
            var hollowOut = new MeshMiteredOffset { Mesh = hollow, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            Assert.True(hollowOut.Compute(), hollowOut.Error);
            AssertClean(hollowOut.Result, "hollow outward");
            Assert.Equal(87.75, Volume(hollowOut.Result), 5);

            var hollowIn = new MeshMiteredOffset { Mesh = hollow, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.25 };
            Assert.True(hollowIn.Compute(), hollowIn.Error);
            AssertClean(hollowIn.Result, "hollow inward");
            Assert.Equal(27.25, Volume(hollowIn.Result), 5);

            // 2. Multi-component mesh with a large positive cube (+1000) and a separate inside-out cube (-8) => InsideOut
            DMesh3 multi = Box(Vector3d.Zero, new Vector3d(10, 10, 10));
            DMesh3 badCube = Box(new Vector3d(20, 0, 0), new Vector3d(22, 2, 2));
            badCube.ReverseOrientation();
            var vmap = new Dictionary<int, int>();
            foreach (int vid in badCube.VertexIndices()) vmap[vid] = multi.AppendVertex(badCube.GetVertex(vid));
            foreach (int tid in badCube.TriangleIndices()) {
                Index3i t = badCube.GetTriangle(tid);
                multi.AppendTriangle(vmap[t.a], vmap[t.b], vmap[t.c]);
            }
            var multiOp = new MeshMiteredOffset { Mesh = multi, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.False(multiOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InsideOut, multiOp.Status);

            // 3. Collinear sliver triangle sharing an edge with an open flat plate is refused with InvalidInput (never silently dropped)
            DMesh3 plateWithSliver = OpenFlatPlate(0, 1, 0, 1, 0);
            int mid = plateWithSliver.AppendVertex(new Vector3d(0.5, 0, 0));
            plateWithSliver.AppendTriangle(0, mid, 1); // exact collinear sliver along edge (0, 1)
            var sliverOp = new MeshMiteredOffset { Mesh = plateWithSliver, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1 };
            Assert.False(sliverOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, sliverOp.Status);

            // 4. Stray coincident-vertex triangle far away at (1e10, 0, 0) does not pollute box extent
            DMesh3 cubeWithStray = Box(Vector3d.Zero, Vector3d.One);
            int sp0 = cubeWithStray.AppendVertex(new Vector3d(1e10, 0, 0));
            int sp1 = cubeWithStray.AppendVertex(new Vector3d(1e10, 0, 0));
            int sp2 = cubeWithStray.AppendVertex(new Vector3d(1e10, 0, 0));
            cubeWithStray.AppendTriangle(sp0, sp1, sp2);
            var strayOp = new MeshMiteredOffset { Mesh = cubeWithStray, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            Assert.True(strayOp.Compute(), strayOp.Error);
            AssertClean(strayOp.Result, "cube with far coincident triangle");
            Assert.Equal(3.375, Volume(strayOp.Result), 7);

            // 5. Closed cube whose edge is broken by a zero-area collinear bridge triangle fails with InvalidInput (never silently notches)
            DMesh3 bridgeCube = Box(Vector3d.Zero, Vector3d.One);
            // Find edge (0,0,0)-(1,0,0) on z=0 face and replace one triangle with two triangles + collinear bridge
            int vOrigin = -1, vX = -1, splitTid = -1, vOpp = -1;
            foreach (int vid in bridgeCube.VertexIndices()) {
                Vector3d p = bridgeCube.GetVertex(vid);
                if (p == new Vector3d(0, 0, 0)) vOrigin = vid;
                if (p == new Vector3d(1, 0, 0)) vX = vid;
            }
            foreach (int tid in bridgeCube.TriangleIndices()) {
                Index3i t = bridgeCube.GetTriangle(tid);
                if ((t.a == vOrigin && t.b == vX) || (t.b == vOrigin && t.c == vX) || (t.c == vOrigin && t.a == vX)) {
                    splitTid = tid;
                    vOpp = (t.a != vOrigin && t.a != vX) ? t.a : (t.b != vOrigin && t.b != vX) ? t.b : t.c;
                    break;
                }
            }
            Assert.True(splitTid >= 0);
            bridgeCube.RemoveTriangle(splitTid, false, false);
            int vm = bridgeCube.AppendVertex(new Vector3d(0.5, 0, 0));
            bridgeCube.AppendTriangle(vOrigin, vm, vOpp);
            bridgeCube.AppendTriangle(vm, vX, vOpp);
            bridgeCube.AppendTriangle(vOrigin, vX, vm); // collinear bridge restoring winding closure
            var bridgeOp = new MeshMiteredOffset { Mesh = bridgeCube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.2 };
            Assert.False(bridgeOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, bridgeOp.Status);

            // 6. Extremely small Distance (1e-20 * extent) is refused as InvalidParameters (never silently returns un-offset input)
            var tinyIn = new MeshMiteredOffset { Mesh = Box(Vector3d.Zero, Vector3d.One), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 1e-20 };
            Assert.False(tinyIn.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, tinyIn.Status);
            Assert.Null(tinyIn.Result);

            var tinyOut = new MeshMiteredOffset { Mesh = Box(Vector3d.Zero, Vector3d.One), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 1e-20 };
            Assert.False(tinyOut.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, tinyOut.Status);
            Assert.Null(tinyOut.Result);

            // 7. Sub-ulp Distance at UTM coordinates (1e-11 at 5.7e6) is refused as InvalidParameters (never silently drops X/Y offsets)
            DMesh3 utmCube = Box(new Vector3d(632000, 5712000, 0), new Vector3d(632001, 5712001, 1));
            var utmTiny = new MeshMiteredOffset { Mesh = utmCube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 1e-11 };
            Assert.False(utmTiny.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, utmTiny.Status);

            // 8. Closed mesh with a disjoint closed ultra-thin sliver box component refuses with InvalidInput (never leaves component un-offset)
            DMesh3 withSliverComp = Box(Vector3d.Zero, Vector3d.One);
            DMesh3 sliverBox = Box(new Vector3d(2, 0, 0), new Vector3d(3, 1e-13, 1e-13));
            var smap = new Dictionary<int, int>();
            foreach (int vid in sliverBox.VertexIndices()) smap[vid] = withSliverComp.AppendVertex(sliverBox.GetVertex(vid));
            foreach (int tid in sliverBox.TriangleIndices()) {
                Index3i t = sliverBox.GetTriangle(tid);
                withSliverComp.AppendTriangle(smap[t.a], smap[t.b], smap[t.c]);
            }
            var sliverCompOp = new MeshMiteredOffset { Mesh = withSliverComp, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.False(sliverCompOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, sliverCompOp.Status);

            // 9. SolidBooleanPipeline ThickenOpenSheet with relative thickness ignores stray coincident-vertex triangles
            DMesh3 plateWithStray = OpenFlatPlate(0, 1, 0, 1, 0);
            int st0 = plateWithStray.AppendVertex(new Vector3d(1e10, 0, 0));
            int st1 = plateWithStray.AppendVertex(new Vector3d(1e10, 0, 0));
            int st2 = plateWithStray.AppendVertex(new Vector3d(1e10, 0, 0));
            plateWithStray.AppendTriangle(st0, st1, st2);
            var strayPipe = new SolidBooleanPipeline(Box(new Vector3d(0, 0, -0.5), new Vector3d(1, 1, 0)), plateWithStray, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                RelativeOpenSheetHalfThickness = 0.05
            };
            Assert.True(strayPipe.Compute(), strayPipe.Error);
            Assert.True(strayPipe.Report.Clean, strayPipe.Report.NotCleanReason);
            Assert.True(strayPipe.Result.CachedBounds.Max.z < 0.2, $"stray triangle inflated relative thickness: Max.z={strayPipe.Result.CachedBounds.Max.z}");
        }

        // Convex hip roof solid: base rectangle [-2, 4] x [-1, 1] at z = -sqrt(3), ridge from (0, 0, 0) to (2, 0, 0).
        // Two 60-deg side faces (nA, nB = (0, +-sqrt(3)/2, 1/2)) meet 30-deg hip faces at x < 0 (nC = (-1/2, 0, sqrt(3)/2)) and x > 2.
        static DMesh3 ConvexHipRoof()
        {
            double s3 = Math.Sqrt(3.0);
            // Ridge endpoints (0, 0, 0) and (2, 0, 0). At z = -s3:
            //   nA . (x, y, -s3) = 0 => y = 1; nB => y = -1
            //   nC . (x, y, -s3) = 0 => -0.5 x + 0.5*s3*(-s3) = 0 => x = -3; right hip => x = +5
            var m = new DMesh3();
            int r0 = m.AppendVertex(new Vector3d(0, 0, 0));
            int r1 = m.AppendVertex(new Vector3d(2, 0, 0));
            int b0 = m.AppendVertex(new Vector3d(-3, -1, -s3));
            int b1 = m.AppendVertex(new Vector3d(5, -1, -s3));
            int b2 = m.AppendVertex(new Vector3d(5, 1, -s3));
            int b3 = m.AppendVertex(new Vector3d(-3, 1, -s3));
            // Bottom (-z)
            m.AppendTriangle(b0, b3, b2);
            m.AppendTriangle(b0, b2, b1);
            // Side -y (outward normal (0, -s3/2, 1/2))
            m.AppendTriangle(b0, b1, r1);
            m.AppendTriangle(b0, r1, r0);
            // Side +y (outward normal (0, +s3/2, 1/2))
            m.AppendTriangle(b2, b3, r0);
            m.AppendTriangle(b2, r0, r1);
            // Left hip -x (outward normal (-1/2, 0, s3/2))
            m.AppendTriangle(b3, b0, r0);
            // Right hip +x (outward normal (+1/2, 0, s3/2))
            m.AppendTriangle(b1, b2, r1);
            return m;
        }

        [Fact]
        public void VeryAcuteCones_And_AsymmetricHipRoof()
        {
            // 1. Very acute cones whose exact apex exceeds boundLimit = 8.0 must bevel-clamp cleanly (never silently drop corner!)
            double d = 0.1;
            DMesh3 needleCone = AcuteCone(18, 7.0, height: 2.0);
            var needleOp = new MeshMiteredOffset { Mesh = needleCone, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 4.0 };
            Assert.True(needleOp.Compute(), needleOp.Error);
            AssertClean(needleOp.Result, "7-deg needle cone");
            Assert.Equal(2.0 + 4.0 * d, needleOp.Result.CachedBounds.Max.z, 3);

            DMesh3 sharpPyr = AcuteCone(4, 10.0, height: 2.0);
            var pyrOp = new MeshMiteredOffset { Mesh = sharpPyr, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 2.0 };
            Assert.True(pyrOp.Compute(), pyrOp.Error);
            AssertClean(pyrOp.Result, "10-deg 4-sided pyramid");
            Assert.Equal(2.0 + 2.0 * d, pyrOp.Result.CachedBounds.Max.z, 3);

            // 2. Asymmetric convex hip roof: ridge miter (0, 0, 2*d) would protrude 73% above 30-deg hip plane nC unless clipped
            DMesh3 roof = ConvexHipRoof();
            var roofOp = new MeshMiteredOffset { Mesh = roof, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 4.0 };
            Assert.True(roofOp.Compute(), roofOp.Error);
            AssertClean(roofOp.Result, "asymmetric hip roof");
            // Every output vertex must satisfy the shifted left hip plane (-0.5*x + sqrt(3)/2*z <= d) and right hip plane
            Vector3d nLeftHip = new Vector3d(-0.5, 0, 0.5 * Math.Sqrt(3.0));
            Vector3d nRightHip = new Vector3d(0.5, 0, 0.5 * Math.Sqrt(3.0));
            foreach (int vid in roofOp.Result.VertexIndices()) {
                Vector3d p = roofOp.Result.GetVertex(vid);
                Assert.True(nLeftHip.Dot(p) <= d + 1e-5, $"hip roof protrusion above left hip plane: {nLeftHip.Dot(p)} > {d}");
                Assert.True(nRightHip.Dot(p - new Vector3d(2, 0, 0)) <= d + 1e-5, $"hip roof protrusion above right hip plane");
            }
            // Exact ridge height must still reach 2*d = 0.2
            Assert.Equal(2.0 * d, roofOp.Result.CachedBounds.Max.z, 5);
        }

        [Fact]
        public void ExtremeHollowScales_And_OpenHemisphereRim()
        {
            // 1. Extreme scales 2^-500 and 2^500 on HollowBox(2, 1) stay clean and bit-exact under 2^k scaling
            DMesh3 hollow = HollowBox(2.0, 1.0);
            var hBase = new MeshMiteredOffset { Mesh = hollow, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            Assert.True(hBase.Compute(), hBase.Error);
            foreach (int exp in new[] { -500, 500 }) {
                var scaled = new DMesh3(hollow);
                foreach (int vid in scaled.VertexIndices()) {
                    Vector3d p = scaled.GetVertex(vid);
                    scaled.SetVertex(vid, new Vector3d(ExactPoint3.ScaleB(p.x, exp), ExactPoint3.ScaleB(p.y, exp), ExactPoint3.ScaleB(p.z, exp)));
                }
                var hOp = new MeshMiteredOffset { Mesh = scaled, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = ExactPoint3.ScaleB(0.25, exp) };
                Assert.True(hOp.Compute(), $"hollow 2^{exp}: {hOp.Error}");
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, hOp.Status);
                Assert.True(hOp.RoundingClean);
                // Scale result back by 2^-exp and verify bit-for-bit identity with hBase
                var back = new DMesh3(hOp.Result);
                foreach (int vid in back.VertexIndices()) {
                    Vector3d p = back.GetVertex(vid);
                    back.SetVertex(vid, new Vector3d(ExactPoint3.ScaleB(p.x, -exp), ExactPoint3.ScaleB(p.y, -exp), ExactPoint3.ScaleB(p.z, -exp)));
                }
                Assert.Equal("", Invariance.Difference(hBase.Result, back));
            }

            // 4. Open curved hemisphere cut at z = 0 thickened DoubleSided: flush rim (no downward spikes past -d)
            DMesh3 fullSphere = new Sphere3Generator_NormalizedCube { Radius = 1.0, EdgeVertices = 3 }.Generate().MakeDMesh();
            var hemi = new DMesh3();
            var hmap = new Dictionary<int, int>();
            foreach (int tid in fullSphere.TriangleIndices()) {
                Index3i t = fullSphere.GetTriangle(tid);
                Vector3d a = fullSphere.GetVertex(t.a), b = fullSphere.GetVertex(t.b), c = fullSphere.GetVertex(t.c);
                if (a.z < -1e-9 || b.z < -1e-9 || c.z < -1e-9) continue;
                int ia = hmap.TryGetValue(t.a, out int ma) ? ma : (hmap[t.a] = hemi.AppendVertex(a));
                int ib = hmap.TryGetValue(t.b, out int mb) ? mb : (hmap[t.b] = hemi.AppendVertex(b));
                int ic = hmap.TryGetValue(t.c, out int mc) ? mc : (hmap[t.c] = hemi.AppendVertex(c));
                hemi.AppendTriangle(ia, ib, ic);
            }
            var hemiOp = new MeshMiteredOffset { Mesh = hemi, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.05 };
            Assert.True(hemiOp.Compute(), hemiOp.Error);
            AssertClean(hemiOp.Result, "open hemisphere");
            Assert.True(hemiOp.Result.CachedBounds.Min.z >= -0.05 - 1e-3,
                $"open hemisphere rim spike below z=-0.05: Min.z={hemiOp.Result.CachedBounds.Min.z}");
        }

        [Fact]
        public void Round4EdgeCases_BevelledHipRoof_UltraAcutePyramid_SignedZero_HighValenceSaddle_And_ReflexRim()
        {
            // 1. Bevelled oblique asymmetric corner: ConvexHipRoof at MiterLimit = 2.2 (nAvg . p = 1.553 <= 2.2 < |p| = 2.479)
            //    must bevel cleanly without slicing the corner at edgePlanes rhs = 0.05.
            double dRoof = 0.1;
            DMesh3 roof = ConvexHipRoof();
            var roofBevel = new MeshMiteredOffset { Mesh = roof, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = dRoof, MiterLimit = 2.2 };
            Assert.True(roofBevel.Compute(), roofBevel.Error);
            AssertClean(roofBevel.Result, "bevelled hip roof");
            Vector3d nLeftHip = new Vector3d(-0.5, 0, 0.5 * Math.Sqrt(3.0));
            Vector3d nRightHip = new Vector3d(0.5, 0, 0.5 * Math.Sqrt(3.0));
            foreach (int vid in roofBevel.Result.VertexIndices()) {
                Vector3d p = roofBevel.Result.GetVertex(vid);
                Assert.True(nLeftHip.Dot(p) <= dRoof + 1e-5, $"bevelled hip roof protrusion above left hip: {nLeftHip.Dot(p)}");
                Assert.True(nRightHip.Dot(p - new Vector3d(2, 0, 0)) <= dRoof + 1e-5, "bevelled hip roof protrusion above right hip");
            }
            Assert.Equal(2.0 * dRoof, roofBevel.Result.CachedBounds.Max.z, 4);

            // 2. Ultra-acute 0.05-deg 4-sided pyramid (sin(0.05 deg) = 8.7e-4 < 1e-3): must bevel-clamp apex, never drop corner!
            DMesh3 ultraAcute = AcuteCone(4, 0.05, height: 2.0);
            var ultraOp = new MeshMiteredOffset { Mesh = ultraAcute, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.05, MiterLimit = 2.0 };
            Assert.True(ultraOp.Compute(), ultraOp.Error);
            AssertClean(ultraOp.Result, "0.05-deg ultra-acute pyramid");
            Assert.Equal(2.0 + 2.0 * 0.05, ultraOp.Result.CachedBounds.Max.z, 3);

            // 3. Unwelded STL soup with mixed IEEE-754 -0.0 and +0.0 coordinates welds identically to +0.0 box
            DMesh3 box = Box(Vector3d.Zero, Vector3d.One);
            var negZeroSoup = new DMesh3();
            int triIdx = 0;
            foreach (int tid in box.TriangleIndices()) {
                Index3i t = box.GetTriangle(tid);
                bool flipZero = (triIdx++ & 1) == 1;
                Vector3d[] pts = { box.GetVertex(t.a), box.GetVertex(t.b), box.GetVertex(t.c) };
                if (flipZero) {
                    for (int k = 0; k < 3; ++k) {
                        pts[k] = new Vector3d(
                            pts[k].x == 0.0 ? -0.0 : pts[k].x,
                            pts[k].y == 0.0 ? -0.0 : pts[k].y,
                            pts[k].z == 0.0 ? -0.0 : pts[k].z);
                    }
                }
                int ia = negZeroSoup.AppendVertex(pts[0]);
                int ib = negZeroSoup.AppendVertex(pts[1]);
                int ic = negZeroSoup.AppendVertex(pts[2]);
                negZeroSoup.AppendTriangle(ia, ib, ic);
            }
            var boxRef = new MeshMiteredOffset { Mesh = box, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            var negZeroOp = new MeshMiteredOffset { Mesh = negZeroSoup, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.25 };
            Assert.True(boxRef.Compute(), boxRef.Error);
            Assert.True(negZeroOp.Compute(), negZeroOp.Error);
            AssertClean(negZeroOp.Result, "signed-zero soup");
            Assert.Equal(3.375, Volume(negZeroOp.Result), 7);
            Assert.Equal("", Invariance.Difference(boxRef.Result, negZeroOp.Result));

            // 4. Non-convex star/saddle sheet (12 alternating pleats, no strict cone axis) exercises the dual-cone fallback cleanly & fast
            var saddle = new DMesh3();
            int center = saddle.AppendVertex(Vector3d.Zero);
            int nPleats = 12;
            var ring = new int[nPleats];
            for (int i = 0; i < nPleats; ++i) {
                double ang = 2.0 * Math.PI * i / nPleats;
                double z = (i % 2 == 0) ? 0.15 : -0.15;
                ring[i] = saddle.AppendVertex(new Vector3d(Math.Cos(ang), Math.Sin(ang), z));
            }
            for (int i = 0; i < nPleats; ++i)
                saddle.AppendTriangle(center, ring[i], ring[(i + 1) % nPleats]);
            var saddleOp = new MeshMiteredOffset { Mesh = saddle, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.02 };
            Assert.True(saddleOp.Compute(), saddleOp.Error);
            AssertClean(saddleOp.Result, "12-valence saddle sheet");

            // 5. Open reflex boundary corner (3 of 4 faces of a 4-sided pyramid meeting at apex (0,0,1)):
            //    must stay clean and preserve sharp apex height 1 + sqrt(2) * d without a V-cleft from rim planes.
            var openPyr = new DMesh3();
            int ap = openPyr.AppendVertex(new Vector3d(0, 0, 1));
            int c0 = openPyr.AppendVertex(new Vector3d(-1, -1, 0));
            int c1 = openPyr.AppendVertex(new Vector3d( 1, -1, 0));
            int c2 = openPyr.AppendVertex(new Vector3d( 1,  1, 0));
            int c3 = openPyr.AppendVertex(new Vector3d(-1,  1, 0));
            openPyr.AppendTriangle(c0, c1, ap);
            openPyr.AppendTriangle(c1, c2, ap);
            openPyr.AppendTriangle(c2, c3, ap);
            double dPyr = 0.05;
            var openPyrOp = new MeshMiteredOffset { Mesh = openPyr, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = dPyr };
            Assert.True(openPyrOp.Compute(), openPyrOp.Error);
            AssertClean(openPyrOp.Result, "reflex open pyramid apex");
            Assert.Equal(1.0 + Math.Sqrt(2.0) * dPyr, openPyrOp.Result.CachedBounds.Max.z, 4);
        }

        [Fact]
        public void Round5EdgeCases_BevelSymmetry_NearThresholdEdgeBevel_And_BowtieSliverShell()
        {
            // 1. Symmetric bevelled corners must be permutation- and rotation-invariant (no arbitrary single-corner chip)
            DMesh3 tet = RegularTetrahedron();
            var tetBase = new MeshMiteredOffset { Mesh = tet, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.2, MiterLimit = 2.0 };
            Assert.True(tetBase.Compute(), tetBase.Error);
            AssertClean(tetBase.Result, "bevelled tet baseline");
            double vTet = Volume(tetBase.Result);

            DMesh3 tetPerm = Invariance.Permuted(tet, seed: 42);
            var tetPermOp = new MeshMiteredOffset { Mesh = tetPerm, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.2, MiterLimit = 2.0 };
            Assert.True(tetPermOp.Compute(), tetPermOp.Error);
            AssertClean(tetPermOp.Result, "bevelled tet permuted");
            Assert.Equal(vTet, Volume(tetPermOp.Result), 6);
            Assert.True(MaxSurfaceDistance(tetBase.Result, tetPermOp.Result) < 1e-6, "bevelled tet permutation drift");

            Similarity rot = new Similarity("rot_bevel", 1.0, new Quaterniond(new Vector3d(1, 2, 3).Normalized, 37.0).ToRotationMatrix(), Vector3d.Zero);
            var tetRotOp = new MeshMiteredOffset { Mesh = Invariance.Transformed(tet, rot), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.2, MiterLimit = 2.0 };
            Assert.True(tetRotOp.Compute(), tetRotOp.Error);
            AssertClean(tetRotOp.Result, "bevelled tet rotated");
            Assert.Equal(vTet, Volume(tetRotOp.Result), 5);
            Assert.True(MaxSurfaceDistance(tetBase.Result, Invariance.MappedBack(tetRotOp.Result, rot)) < 1e-5, "bevelled tet rotation drift");

            DMesh3 pyr4 = AcuteCone(4, 10.0, height: 2.0);
            var pyrBase = new MeshMiteredOffset { Mesh = pyr4, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1, MiterLimit = 2.0 };
            var pyrPerm = new MeshMiteredOffset { Mesh = Invariance.Permuted(pyr4, seed: 7), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1, MiterLimit = 2.0 };
            Assert.True(pyrBase.Compute(), pyrBase.Error);
            Assert.True(pyrPerm.Compute(), pyrPerm.Error);
            AssertClean(pyrBase.Result, "bevelled 4-pyramid baseline");
            AssertClean(pyrPerm.Result, "bevelled 4-pyramid permuted");
            Assert.Equal(Volume(pyrBase.Result), Volume(pyrPerm.Result), 6);
            Assert.True(MaxSurfaceDistance(pyrBase.Result, pyrPerm.Result) < 1e-6, "bevelled 4-pyramid permutation drift");

            // 2. Near-threshold edge bevel (miterRatio = 2.0 vs MiterLimit = 2.0 - 1e-15, and rotated cube at MiterLimit = sqrt(2)):
            //    must never collapse b1 == b2 and silently drop the edge wedge.
            double s3 = Math.Sqrt(3.0);
            var prism = new DMesh3();
            int p0 = prism.AppendVertex(new Vector3d(0, 0, 0));
            int p1 = prism.AppendVertex(new Vector3d(1, 0, 0));
            int p2 = prism.AppendVertex(new Vector3d(0.5, 0.5 * s3, 0));
            int p3 = prism.AppendVertex(new Vector3d(0, 0, 1));
            int p4 = prism.AppendVertex(new Vector3d(1, 0, 1));
            int p5 = prism.AppendVertex(new Vector3d(0.5, 0.5 * s3, 1));
            prism.AppendTriangle(p0, p2, p1);
            prism.AppendTriangle(p3, p4, p5);
            prism.AppendTriangle(p0, p1, p4); prism.AppendTriangle(p0, p4, p3);
            prism.AppendTriangle(p1, p2, p5); prism.AppendTriangle(p1, p5, p4);
            prism.AppendTriangle(p2, p0, p3); prism.AppendTriangle(p2, p3, p5);

            // Exact outward mitered prism with side length a = 1 + 2*sqrt(3)*d, height h = 1 + 2*d:
            // vol = (sqrt(3)/4) * a^2 * h.
            double dPrism = 0.05;
            double aOut = 1.0 + 2.0 * s3 * dPrism;
            double expectedPrismVol = (0.25 * s3) * aOut * aOut * (1.0 + 2.0 * dPrism);
            foreach (double ml in new[] { 2.0, 2.0 - 1e-15, 2.0 - 1e-12 }) {
                var pOp = new MeshMiteredOffset { Mesh = prism, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = dPrism, MiterLimit = ml };
                Assert.True(pOp.Compute(), $"60-deg prism ml={ml}: {pOp.Error}");
                AssertClean(pOp.Result, $"60-deg prism ml={ml}");
                Assert.Equal(expectedPrismVol, Volume(pOp.Result), 5);
            }

            DMesh3 rotCube = Invariance.Transformed(Box(Vector3d.Zero, Vector3d.One), rot);
            var rotCubeSqrt2 = new MeshMiteredOffset { Mesh = rotCube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1, MiterLimit = Math.Sqrt(2.0) };
            Assert.True(rotCubeSqrt2.Compute(), rotCubeSqrt2.Error);
            AssertClean(rotCubeSqrt2.Result, "rotated cube at MiterLimit=sqrt(2)");
            double cornerLeg = (3.0 - Math.Sqrt(6.0)) * 0.1;
            double expectedBevelCubeVol = 1.2 * 1.2 * 1.2 - 8.0 * (cornerLeg * cornerLeg * cornerLeg) / 6.0;
            Assert.Equal(expectedBevelCubeVol, Volume(rotCubeSqrt2.Result), 6);

            // 3. Closed sliver box sharing a bowtie vertex (1,0,0) with a valid closed cube is rejected as InvalidInput
            DMesh3 bowtieSliver = Box(Vector3d.Zero, Vector3d.One);
            DMesh3 needle = Box(new Vector3d(1, 0, 0), new Vector3d(2, 1e-13, 1e-13));
            var nmap = new Dictionary<int, int>();
            foreach (int vid in needle.VertexIndices()) nmap[vid] = bowtieSliver.AppendVertex(needle.GetVertex(vid));
            foreach (int tid in needle.TriangleIndices()) {
                Index3i t = needle.GetTriangle(tid);
                bowtieSliver.AppendTriangle(nmap[t.a], nmap[t.b], nmap[t.c]);
            }
            var bowtieSliverOp = new MeshMiteredOffset { Mesh = bowtieSliver, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.False(bowtieSliverOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, bowtieSliverOp.Status);
        }

        static double MaxSurfaceDistance(DMesh3 a, DMesh3 b)
        {
            var treeA = new DMeshAABBTree3(a, autoBuild: true);
            var treeB = new DMeshAABBTree3(b, autoBuild: true);
            double maxD = 0;
            foreach (int vid in a.VertexIndices()) {
                double d2;
                int tid = treeB.FindNearestTriangle(a.GetVertex(vid), out d2);
                if (tid >= 0) maxD = Math.Max(maxD, Math.Sqrt(d2));
            }
            foreach (int vid in b.VertexIndices()) {
                double d2;
                int tid = treeA.FindNearestTriangle(b.GetVertex(vid), out d2);
                if (tid >= 0) maxD = Math.Max(maxD, Math.Sqrt(d2));
            }
            return maxD;
        }

        // Guide claim: contouring-and-offsets#mitered
        [Fact]
        public void Invariance_AllSimilarities_And_Reuse_And_Determinism()
        {
            // 1. DoubleSided open L-bracket across Similarity.All()
            DMesh3 bracket = OpenLBracket(2.0, 1.0, 2.0);
            double d = 0.1;
            var baseline = new MeshMiteredOffset { Mesh = bracket, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = d };
            Assert.True(baseline.Compute(), baseline.Error);
            AssertClean(baseline.Result, "baseline");
            double v0 = Volume(baseline.Result);

            foreach (Similarity sim in Similarity.All()) {
                var op = new MeshMiteredOffset {
                    Mesh = Invariance.Transformed(bracket, sim),
                    Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                    Distance = sim.ApplyLength(d)
                };
                Assert.True(op.Compute(), sim.Name + ": " + op.Error);
                AssertClean(op.Result, sim.Name);
                DMesh3 back = Invariance.MappedBack(op.Result, sim);
                double vs = Volume(op.Result) / (sim.Scale * sim.Scale * sim.Scale);
                Assert.True(Math.Abs(vs - v0) <= 1e-5 * v0, $"{sim.Name}: scaled volume {vs} vs {v0}");
                double surfDist = MaxSurfaceDistance(baseline.Result, back);
                Assert.True(surfDist < 1e-5, $"{sim.Name}: surface drift {surfDist}");
                if (sim.IsExact)
                    Assert.Equal("", Invariance.Difference(baseline.Result, back));
            }

            // 1b. Vertex/triangle permutation invariance (Invariance.Permuted)
            var permOp = new MeshMiteredOffset { Mesh = Invariance.Permuted(bracket, seed: 42), Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = d };
            Assert.True(permOp.Compute(), permOp.Error);
            AssertClean(permOp.Result, "permuted L-bracket");
            Assert.Equal(v0, Volume(permOp.Result), 7);
            Assert.True(MaxSurfaceDistance(baseline.Result, permOp.Result) < 1e-9);

            // 2. Outward and Inward closed cube across Similarity.All()
            DMesh3 cube = Box(Vector3d.Zero, Vector3d.One);
            foreach (var mode in new[] { MeshMiteredOffset.OffsetModes.Outward, MeshMiteredOffset.OffsetModes.Inward }) {
                double cd = 0.2;
                var cBase = new MeshMiteredOffset { Mesh = cube, Mode = mode, Distance = cd };
                Assert.True(cBase.Compute(), mode + " base: " + cBase.Error);
                AssertClean(cBase.Result, mode + " base");
                double cv0 = Volume(cBase.Result);
                foreach (Similarity sim in Similarity.All()) {
                    var op = new MeshMiteredOffset {
                        Mesh = Invariance.Transformed(cube, sim),
                        Mode = mode,
                        Distance = sim.ApplyLength(cd)
                    };
                    Assert.True(op.Compute(), $"{mode} {sim.Name}: {op.Error}");
                    AssertClean(op.Result, $"{mode} {sim.Name}");
                    DMesh3 back = Invariance.MappedBack(op.Result, sim);
                    double cvs = Volume(op.Result) / (sim.Scale * sim.Scale * sim.Scale);
                    Assert.True(Math.Abs(cvs - cv0) <= 1e-5 * cv0, $"{mode} {sim.Name}: scaled volume {cvs} vs {cv0}");
                    double surfDist = MaxSurfaceDistance(cBase.Result, back);
                    Assert.True(surfDist < 1e-5, $"{mode} {sim.Name}: surface drift {surfDist}");
                    if (sim.IsExact)
                        Assert.Equal("", Invariance.Difference(cBase.Result, back));
                }
            }

            // 3. SolidBooleanPipeline with ThickenOpenSheet across Similarity.All() (explicit thickness is rotation-invariant)
            DMesh3 baseBlock = Box(new Vector3d(0, 0, -0.5), new Vector3d(2, 1, 0));
            double pipeThick = 0.06;
            var pipeBase = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                OpenSheetHalfThickness = pipeThick
            };
            Assert.True(pipeBase.Compute(), pipeBase.Error);
            Assert.True(pipeBase.Report.Clean, pipeBase.Report.NotCleanReason);
            double pv0 = Volume(pipeBase.Result);
            foreach (Similarity sim in Similarity.All()) {
                var pipeSim = new SolidBooleanPipeline(Invariance.Transformed(baseBlock, sim), Invariance.Transformed(bracket, sim), ExactMeshBoolean.Operations.Union) {
                    InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                    OpenSheetHalfThickness = sim.ApplyLength(pipeThick)
                };
                Assert.True(pipeSim.Compute(), "pipeline " + sim.Name + ": " + pipeSim.Error);
                Assert.True(pipeSim.Report.Clean, "pipeline " + sim.Name + ": " + pipeSim.Report.NotCleanReason);
                double pvs = Volume(pipeSim.Result) / (sim.Scale * sim.Scale * sim.Scale);
                Assert.True(Math.Abs(pvs - pv0) <= 1e-5 * pv0, $"pipeline {sim.Name}: scaled volume {pvs} vs {pv0}");
                if (sim.IsExact)
                    Assert.Equal("", Invariance.Difference(pipeBase.Result, Invariance.MappedBack(pipeSim.Result, sim)));
            }

            // RelativeOpenSheetHalfThickness is 2^k bit-exact invariant on exact scaling frames
            var relBase = new SolidBooleanPipeline(baseBlock, bracket, ExactMeshBoolean.Operations.Union) {
                InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                RelativeOpenSheetHalfThickness = 0.02
            };
            Assert.True(relBase.Compute(), relBase.Error);
            foreach (Similarity sim in Similarity.All()) {
                if (!sim.IsExact) continue;
                var relSim = new SolidBooleanPipeline(Invariance.Transformed(baseBlock, sim), Invariance.Transformed(bracket, sim), ExactMeshBoolean.Operations.Union) {
                    InputRepair = SolidBooleanPipeline.InputRepairModes.ThickenOpenSheet,
                    RelativeOpenSheetHalfThickness = 0.02
                };
                Assert.True(relSim.Compute(), "rel " + sim.Name + ": " + relSim.Error);
                Assert.Equal("", Invariance.Difference(relBase.Result, Invariance.MappedBack(relSim.Result, sim)));
            }

            // 4. Reuse across failure -> success, different meshes, and different modes matches fresh instances bit-for-bit
            var reuse = new MeshMiteredOffset { Mesh = null, Distance = -1.0 };
            Assert.False(reuse.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, reuse.Status);

            reuse.Mesh = cube;
            reuse.Mode = MeshMiteredOffset.OffsetModes.Outward;
            reuse.Distance = 0.25;
            Assert.True(reuse.Compute(), reuse.Error);
            DMesh3 firstOut = new DMesh3(reuse.Result);

            reuse.Mesh = bracket;
            reuse.Mode = MeshMiteredOffset.OffsetModes.DoubleSided;
            reuse.Distance = d;
            Assert.True(reuse.Compute(), reuse.Error);
            Assert.Equal("", Invariance.Difference(baseline.Result, reuse.Result));

            reuse.Mesh = cube;
            reuse.Mode = MeshMiteredOffset.OffsetModes.Inward;
            reuse.Distance = 0.2;
            Assert.True(reuse.Compute(), reuse.Error);
            Assert.Equal(0.216, Volume(reuse.Result), 8);

            reuse.Mode = MeshMiteredOffset.OffsetModes.Outward;
            reuse.Distance = 0.25;
            Assert.True(reuse.Compute(), reuse.Error);
            Assert.Equal("", Invariance.Difference(firstOut, reuse.Result));

            // 5. Determinism across repeated runs on the 5-face open-top box
            DMesh3 openBox = OpenTopBox(2.0);
            var det1 = new MeshMiteredOffset { Mesh = openBox, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1 };
            var det2 = new MeshMiteredOffset { Mesh = openBox, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1 };
            Assert.True(det1.Compute(), det1.Error);
            Assert.True(det2.Compute(), det2.Error);
            Assert.Equal("", Invariance.Difference(det1.Result, det2.Result));
        }

        // Guide claim: contouring-and-offsets#mitered
        [Fact]
        public void ErrorAndValidationPaths()
        {
            // Null / empty
            var op = new MeshMiteredOffset { Mesh = null, Distance = 0.1 };
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, op.Status);

            op.Mesh = new DMesh3();
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, op.Status);

            // Invalid Mode / Distance / MiterLimit
            op.Mesh = Box(Vector3d.Zero, Vector3d.One);
            op.Mode = (MeshMiteredOffset.OffsetModes)99;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, op.Status);
            op.Mode = MeshMiteredOffset.OffsetModes.Outward;

            op.Distance = 0;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, op.Status);

            op.Distance = -0.1;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, op.Status);

            op.Distance = double.NaN;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, op.Status);

            op.Distance = 0.1;
            op.MiterLimit = 0.5;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, op.Status);

            op.MiterLimit = 1e5;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, op.Status);
            op.MiterLimit = 4.0;

            // Open mesh in Outward / Inward => NotClosed
            op.Mesh = OpenLBracket();
            op.Mode = MeshMiteredOffset.OffsetModes.Outward;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.NotClosed, op.Status);

            op.Mode = MeshMiteredOffset.OffsetModes.Inward;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.NotClosed, op.Status);

            // Inside-out closed mesh => InsideOut
            DMesh3 flipped = Box(Vector3d.Zero, Vector3d.One);
            flipped.ReverseOrientation();
            op.Mesh = flipped;
            op.Mode = MeshMiteredOffset.OffsetModes.Outward;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InsideOut, op.Status);

            // Non-finite vertex => InvalidInput
            DMesh3 bad = Box(Vector3d.Zero, Vector3d.One);
            bad.SetVertex(0, new Vector3d(double.NaN, 0, 0));
            op.Mesh = bad;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, op.Status);

            // Pre-cancelled token => Cancelled
            using (var cts = new CancellationTokenSource()) {
                cts.Cancel();
                op.Mesh = Box(Vector3d.Zero, Vector3d.One);
                op.Cancellation = cts.Token;
                Assert.False(op.Compute());
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Cancelled, op.Status);
            }
        }

        // the cone of #1806: radius 1, height 3, tip radius 0.01; an Inward inset by 0.05 makes all lateral face prisms overlap
        // around the tip, so the pieces of the boolean grow as slices^3 (8 slices: about 25 thousand, 32: about 1.5 million)
        static DMesh3 NeedleCone(int slices) =>
            new CappedCylinderGenerator { BaseRadius = 1.0f, TopRadius = 0.01f, Height = 3.0f, Slices = slices }.Generate().MakeDMesh();

        [Fact]
        public void MaxPieces_RefusesTheNeedleConeInset_BeforeTheTriangulation()
        {
            // (the budget is the general path's: the exactly convex cone takes the convex fast path since #1806, switched off here)
            var op = new MeshMiteredOffset { Mesh = NeedleCone(32), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05, MaxPieces = 300000, ConvexInsetEnabled = false };
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.BudgetExceeded, op.Status);
            Assert.Null(op.Result);
            Assert.Contains("MaxPieces = 300000", op.Error);
            // the predicted count is named, and it is far above the budget
            var m = System.Text.RegularExpressions.Regex.Match(op.Error, @"would have (\d+) pieces");
            Assert.True(m.Success, op.Error);
            Assert.True(long.Parse(m.Groups[1].Value) > 1000000, op.Error);

            op.MaxPieces = -1;
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, op.Status);
            Assert.Contains("MaxPieces", op.Error);

            // the budget applies to the boolean of every mode
            var outward = new MeshMiteredOffset { Mesh = Box(Vector3d.Zero, Vector3d.One), Distance = 0.1, MaxPieces = 10 };
            Assert.False(outward.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.BudgetExceeded, outward.Status);
            Assert.Null(outward.Result);
            outward.MaxPieces = 100000;
            Assert.True(outward.Compute(), outward.Error);
            var sheet = new MeshMiteredOffset { Mesh = OpenLBracket(), Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.1, MaxPieces = 10 };
            Assert.False(sheet.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.BudgetExceeded, sheet.Status);
            Assert.Null(sheet.Result);
        }

        [Fact]
        public void MaxPieces_AboveTheCount_OrZero_LeavesTheResultUnchanged_AndReuse()
        {
            DMesh3 cone = NeedleCone(8);
            var plain = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05, ConvexInsetEnabled = false };
            Assert.True(plain.Compute(), plain.Error);
            AssertClean(plain.Result, "plain");
            Assert.True(plain.RoundingClean);

            // one instance: refused, then with a budget above the count (the result of no budget, bit for bit), then refused again
            var op = new MeshMiteredOffset { Mesh = cone, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.05, MaxPieces = 12000, ConvexInsetEnabled = false };
            Assert.False(op.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.BudgetExceeded, op.Status);
            Assert.Null(op.Result);
            string refusal = op.Error;
            op.MaxPieces = 1000000;
            Assert.True(op.Compute(), op.Error);
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, op.Status);
            Assert.Equal("", Invariance.Difference(plain.Result, op.Result));
            Assert.Equal("", op.Error);
            Assert.Equal(plain.PolyhedraCount, op.PolyhedraCount);
            op.MaxPieces = 12000;
            Assert.False(op.Compute());
            Assert.Null(op.Result);
            Assert.Equal(refusal, op.Error);
        }

        [Fact]
        public void MaxPieces_RefusalIsTheSameAcrossSimilarities()
        {
            // the boolean runs in the power-of-two normalized frame: the 2^k scales predict the same count, and every
            // similarity refuses a budget far below it
            DMesh3 cone = NeedleCone(8);
            string reference = null;
            foreach (Similarity sim in Similarity.All()) {
                var op = new MeshMiteredOffset {
                    Mesh = Invariance.Transformed(cone, sim), Mode = MeshMiteredOffset.OffsetModes.Inward,
                    Distance = sim.ApplyLength(0.05), MaxPieces = 12000, ConvexInsetEnabled = false
                };
                Assert.False(op.Compute(), sim.Name);
                Assert.Equal(MeshMiteredOffset.OffsetStatus.BudgetExceeded, op.Status);
                Assert.Null(op.Result);
                if (sim == Similarity.Identity) reference = op.Error;
                if (sim == Similarity.Pow2Small || sim == Similarity.Pow2Large)
                    Assert.Equal(reference, op.Error);
            }
        }

        [Fact]
        public void ValidationMessages_DegenerateAndOutOfRangeInputs_And_RoundingCleanFlag()
        {
            // Each refusal names its reason (mutation shard mitered-offset-1: the messages were unchecked).
            void refused(MeshMiteredOffset o, MeshMiteredOffset.OffsetStatus status, string phrase)
            {
                Assert.False(o.Compute());
                Assert.Equal(status, o.Status);
                Assert.Null(o.Result);
                Assert.Contains(phrase, o.Error);
            }
            var op = new MeshMiteredOffset { Mesh = null, Distance = 0.1 };
            refused(op, MeshMiteredOffset.OffsetStatus.InvalidInput, "null or empty");
            op.Mesh = Box(Vector3d.Zero, Vector3d.One);
            op.Mode = (MeshMiteredOffset.OffsetModes)99;
            refused(op, MeshMiteredOffset.OffsetStatus.InvalidParameters, "Mode");
            op.Mode = MeshMiteredOffset.OffsetModes.Outward;
            op.Distance = 0;
            refused(op, MeshMiteredOffset.OffsetStatus.InvalidParameters, "Distance must be finite and positive");
            op.Distance = 0.1;
            op.MiterLimit = 0.5;
            refused(op, MeshMiteredOffset.OffsetStatus.InvalidParameters, "MiterLimit");
            op.MiterLimit = 4.0;
            DMesh3 bad = Box(Vector3d.Zero, Vector3d.One);
            bad.SetVertex(0, new Vector3d(0, double.PositiveInfinity, 0));
            op.Mesh = bad;
            refused(op, MeshMiteredOffset.OffsetStatus.InvalidInput, "non-finite");
            using (var cts = new CancellationTokenSource()) {
                cts.Cancel();
                var c = new MeshMiteredOffset { Mesh = Box(Vector3d.Zero, Vector3d.One), Distance = 0.1, Cancellation = cts.Token };
                refused(c, MeshMiteredOffset.OffsetStatus.Cancelled, "cancelled");
            }

            // Only degenerate triangles (coincident vertices): nothing to offset
            var degen = new DMesh3();
            int v0 = degen.AppendVertex(Vector3d.Zero), v1 = degen.AppendVertex(Vector3d.AxisX), v2 = degen.AppendVertex(Vector3d.AxisX);
            degen.AppendTriangle(v0, v1, v2);
            refused(new MeshMiteredOffset { Mesh = degen, Distance = 0.1 }, MeshMiteredOffset.OffsetStatus.InvalidInput, "no non-degenerate triangles");

            // Extent below 2^-900 and above 2^900
            double tiny = Math.Pow(2, -950), huge = Math.Pow(2, 950);
            refused(new MeshMiteredOffset { Mesh = Box(Vector3d.Zero, new Vector3d(tiny, tiny, tiny)), Distance = tiny * 0.1 },
                MeshMiteredOffset.OffsetStatus.InvalidInput, "extent");
            refused(new MeshMiteredOffset { Mesh = Box(Vector3d.Zero, new Vector3d(huge, huge, huge)), Distance = huge * 0.1 },
                MeshMiteredOffset.OffsetStatus.InvalidInput, "extent");

            // A Distance below the resolution of the world coordinates (unit cube at 2^20)
            double w = Math.Pow(2, 20);
            refused(new MeshMiteredOffset { Mesh = Box(new Vector3d(w, w, w), new Vector3d(w + 1, w + 1, w + 1)), Distance = Math.Pow(2, -30) },
                MeshMiteredOffset.OffsetStatus.InvalidParameters, "below floating-point resolution");

            // RoundingClean: true after the strict check, false without it; both on a cube centred at the origin
            // (the verification in normalized coordinates) and off it (the world-coordinate verification), and for the
            // empty result of a deep inset
            foreach (Vector3d lo in new[] { new Vector3d(-0.5, -0.5, -0.5), Vector3d.Zero }) {
                foreach (bool safe in new[] { true, false }) {
                    var r = new MeshMiteredOffset { Mesh = Box(lo, lo + Vector3d.One), Distance = 0.1, SafeRounding = safe };
                    Assert.True(r.Compute(), r.Error);
                    Assert.Equal(MeshMiteredOffset.OffsetStatus.Success, r.Status);
                    Assert.Equal(safe, r.RoundingClean);
                    Assert.Equal(0, r.Contacts);
                    Assert.Equal(1.2 * 1.2 * 1.2, Volume(r.Result), 8);
                    r.Mode = MeshMiteredOffset.OffsetModes.Inward;
                    r.Distance = 0.6;
                    Assert.True(r.Compute(), r.Error);
                    Assert.Equal(MeshMiteredOffset.OffsetStatus.Empty, r.Status);
                    Assert.Equal(safe, r.RoundingClean);
                }
            }
        }

        // ---- convex polytope oracle: the unclamped mitered offset of a convex polytope is the intersection of its face
        //      half-spaces shifted by +d (Outward) or -d (Inward); ConvexPolytopeOracle builds it independently. SafeRounding
        //      may move a vertex by its bound (1e-5 in the frame of the extent normalized to [1, 2), about 2e-5 here), so the
        //      checks use 1e-4: every result vertex lies on the oracle's boundary, every oracle corner is in the result, and
        //      the volumes agree to the rounding bound times the area ----

        // A random polytope whose shortest edge is at least minEdge. The mitered offset is the union of per-face, per-edge
        // and per-corner polyhedra; it equals the shifted half-space intersection only while the offset keeps the polytope's
        // combinatorics (no face or edge vanishes), i.e. for d well below the shortest edge. (On a polytope with an edge shorter
        // than d the corner polyhedra reach past the shifted plane of a nearby face, within the verified distance bound.)
        static (DMesh3 mesh, List<(Vector3d n, double b)> planes) RandomPolytope(int seed, int k, double minEdge)
        {
            var rnd = new Random(seed);
            for (int attempt = 0; attempt < 2000; ++attempt) {
                var hs = ConvexPolytopeOracle.Random(rnd, k);
                var faces = ConvexPolytopeOracle.Faces(hs);
                if (!ConvexPolytopeOracle.Vertices(faces).All(v => Math.Abs(v.x) < 50 && Math.Abs(v.y) < 50 && Math.Abs(v.z) < 50))
                    continue;
                double shortest = faces.Min(f => Enumerable.Range(0, f.Count).Min(i => (f[i] - f[(i + 1) % f.Count]).Length));
                if (shortest >= minEdge)
                    return (ConvexPolytopeOracle.Mesh(faces), ConvexPolytopeOracle.Active(hs, faces));
            }
            throw new InvalidOperationException("no polytope with edges >= " + minEdge);
        }

        static void AssertMatchesOracle(DMesh3 result, List<(Vector3d n, double b)> oraclePlanes, string label, double tol = 1e-4)
        {
            AssertClean(result, label);
            var oracle = ConvexPolytopeOracle.Faces(oraclePlanes);
            double vo = ConvexPolytopeOracle.Volume(oracle), area = Invariance.Area(result);
            Assert.True(Math.Abs(Volume(result) - vo) <= tol * area, $"{label}: volume {Volume(result):R}, oracle {vo:R}");
            var rv = result.Vertices().ToList();
            foreach (var q in rv) {
                double s = oraclePlanes.Max(h => h.n.Dot(q) - h.b);
                Assert.True(Math.Abs(s) <= tol, $"{label}: result vertex {q} is {s:G3} off the oracle's boundary");
            }
            foreach (var p in ConvexPolytopeOracle.Vertices(oracle))
                Assert.True(rv.Any(q => (q - p).Length <= tol), $"{label}: oracle corner {p} missing");
        }

        [Theory]
        [InlineData(1, 8)] [InlineData(2, 9)] [InlineData(3, 10)] [InlineData(4, 8)]
        public void ConvexPolytopes_UnclampedOutwardAndInward_MatchTheShiftedHalfSpaces(int seed, int k)
        {
            var (mesh, planes) = RandomPolytope(seed, k, 0.5);
            foreach (double d in new[] { 0.04, 0.09 }) {
                var outward = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 1e4 };
                Assert.True(outward.Compute(), outward.Error);
                AssertMatchesOracle(outward.Result, ConvexPolytopeOracle.Shifted(planes, d), $"seed {seed} outward {d}");
                var inward = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d };
                Assert.True(inward.Compute(), inward.Error);
                AssertMatchesOracle(inward.Result, ConvexPolytopeOracle.Shifted(planes, -d), $"seed {seed} inward {d}");
            }
        }

        [Theory]
        [InlineData(0)] [InlineData(4)] [InlineData(5)] [InlineData(9)] [InlineData(14)] [InlineData(15)] [InlineData(22)] [InlineData(26)] [InlineData(30)]
        public void ConvexPolytopesWithShortEdges_UnclampedOutward_StillMatchTheShiftedHalfSpaces(int attempt)
        {
            // Edges from 0.26 d to 4 d: the miter of a wedge reaches past its endpoints' other faces, which the wedge is clipped
            // against (the violated endpoint planes, mutation shard mitered-offset-5). The combinatorics of the offset stay the
            // same (every face keeps a face), and the result is the shifted half-spaces to 1e-6. (Some inputs of the same
            // generator do not match: their corner polyhedra reach up to 0.12 d past a nearby face's shifted plane, within the
            // verified distance bound, #1951; they are not among these.)
            var rnd = new Random(99);
            List<(Vector3d n, double b)> planes = null;
            DMesh3 mesh = null;
            for (int a = 0; a <= attempt; ++a) {
                var hs = ConvexPolytopeOracle.Random(rnd, 8 + a % 4);
                if (a < attempt) continue;
                var faces = ConvexPolytopeOracle.Faces(hs);
                Assert.True(ConvexPolytopeOracle.Vertices(faces).All(v => v.Length < 50));
                double shortest = faces.Min(f => Enumerable.Range(0, f.Count).Min(i => (f[i] - f[(i + 1) % f.Count]).Length));
                Assert.InRange(shortest, 0.02, 0.45);
                planes = ConvexPolytopeOracle.Active(hs, faces);
                mesh = ConvexPolytopeOracle.Mesh(faces);
            }
            double d = 0.09;
            var shifted = ConvexPolytopeOracle.Shifted(planes, d);
            Assert.Equal(shifted.Count, ConvexPolytopeOracle.Active(shifted, ConvexPolytopeOracle.Faces(shifted)).Count);
            var op = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 1e4 };
            Assert.True(op.Compute(), op.Error);
            AssertMatchesOracle(op.Result, shifted, "short edges, attempt " + attempt, 1e-6);
        }

        [Theory]
        [InlineData(5, 9, 1.0)] [InlineData(6, 10, 1.3)] [InlineData(7, 8, 2.0)]
        public void ConvexPolytopes_ClampedOutward_LiesBetweenTheEuclideanAndTheUnclampedOffset(int seed, int k, double miterLimit)
        {
            // a clamped corner or crease is cut by a bevel: the result lies inside the unclamped oracle, contains every point
            // within (slightly less than) d of the polytope, and lacks every oracle corner whose miter (its distance from the
            // input vertex it comes from) is longer than the limit; each case has such corners
            var (mesh, planes) = RandomPolytope(seed, k, 0.5);
            double d = 0.09;
            var op = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = miterLimit };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "clamped");
            var oracle = ConvexPolytopeOracle.Faces(ConvexPolytopeOracle.Shifted(planes, d));
            foreach (var v in op.Result.Vertices())
                foreach (var (n, b) in planes)
                    Assert.True(n.Dot(v) <= b + d + 1e-4, $"vertex {v} outside the unclamped offset");
            var input = mesh.Vertices().ToList();
            var tree = new DMeshAABBTree3(op.Result, true);
            var rnd = new Random(seed);
            for (int i = 0; i < 300; ++i) {
                Vector3d u = new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1);
                if (u.Length < 0.1) continue;
                u = u.Normalized;
                Vector3d s = input.OrderByDescending(p => p.Dot(u)).First();
                Assert.True(tree.WindingNumber(s + 0.99 * d * u) > 0.5, $"point at 0.99 d beside vertex {s} is outside");
            }
            double vr = Volume(op.Result), vo = ConvexPolytopeOracle.Volume(oracle);
            Assert.True(vr <= vo + 1e-4 * Invariance.Area(op.Result));
            var rv = op.Result.Vertices().ToList();
            int clamped = 0;
            foreach (var p in ConvexPolytopeOracle.Vertices(oracle)) {
                double miter = input.Min(v => (p - v).Length) / d;
                if (miter > miterLimit * 1.01) {
                    clamped++;
                    Assert.False(rv.Any(q => (q - p).Length <= 1e-4), $"corner {p} with miter {miter:F3} d is not bevelled at the limit {miterLimit}");
                }
            }
            Assert.True(clamped > 0, "no corner exceeds the limit " + miterLimit);
        }

        [Theory]
        [InlineData("0 50 110 175 230 300")]     // three solids, all gaps below 180 degrees
        [InlineData("0 30 40 70 200 240")]       // three solids, gaps of 10, 130 and 120 degrees
        [InlineData("0 50 110 175")]             // two solids, an exterior gap of 185 degrees
        [InlineData("20 60 75 120")]             // two solids with a narrow gap and one of 260 degrees
        public void WedgesAroundOneEdge_NonManifoldEdge_MatchTheUnionOfThePerWedgeOracles(string angles)
        {
            // convex wedge solids meet only along the z axis edge (0,0,0)-(0,0,1), at uneven angles: the edge has two faces
            // per solid, so the umbrellas, the radial order of its faces and the sectors over 180 degrees decide the result.
            // The offset is the union of the per-wedge offsets, also with an exterior gap over 180 degrees (#1956).
            double[] a = angles.Split(' ').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var sectors = Enumerable.Range(0, a.Length / 2).Select(i => new[] { a[2 * i], a[2 * i + 1] }).ToArray();
            var wedgePlanes = new List<List<(Vector3d n, double b)>>();
            var all = new DMesh3();
            var editor = new MeshEditor(all);
            foreach (var s in sectors) {
                double a0 = s[0] * Math.PI / 180, a1 = s[1] * Math.PI / 180, am = 0.5 * (a0 + a1);
                var hs = new List<(Vector3d n, double b)> {
                    (new Vector3d(Math.Sin(a0), -Math.Cos(a0), 0), 0),          // the side plane at angle a0 (wedge on its left)
                    (new Vector3d(-Math.Sin(a1), Math.Cos(a1), 0), 0),          // the side plane at a1
                    (new Vector3d(Math.Cos(am), Math.Sin(am), 0), 1.0),         // the outer cut
                    (-Vector3d.AxisZ, 0), (Vector3d.AxisZ, 1) };
                wedgePlanes.Add(hs);
                // (each wedge with its own vertices: DMesh3 holds no non-manifold edge; MeshMiteredOffset welds them by exact
                // position, so the points on the axis are snapped to it exactly)
                DMesh3 w = ConvexPolytopeOracle.Mesh(ConvexPolytopeOracle.Faces(hs));
                foreach (int vid in w.VertexIndices()) {
                    Vector3d p = w.GetVertex(vid);
                    w.SetVertex(vid, new Vector3d(Math.Abs(p.x) < 1e-12 ? 0 : p.x, Math.Abs(p.y) < 1e-12 ? 0 : p.y, Math.Round(p.z)));
                }
                editor.AppendMesh(w);
            }
            double d = 0.1;
            // Inward: the insets are disjoint
            var inward = new MeshMiteredOffset { Mesh = all, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d };
            Assert.True(inward.Compute(), inward.Error);
            AssertClean(inward.Result, "wedges inward");
            double vin = wedgePlanes.Sum(hs => ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(ConvexPolytopeOracle.Shifted(hs, -d))));
            Assert.True(Math.Abs(Volume(inward.Result) - vin) <= 1e-4 * Invariance.Area(inward.Result), $"inward {Volume(inward.Result):R} vs {vin:R}");
            // Outward: the union of the three unclamped offsets (inclusion-exclusion over their intersections)
            var outward = new MeshMiteredOffset { Mesh = all, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 1e4 };
            Assert.True(outward.Compute(), outward.Error);
            AssertClean(outward.Result, "wedges outward");
            var o = wedgePlanes.Select(hs => ConvexPolytopeOracle.Shifted(hs, d)).ToList();
            double vol(params List<(Vector3d n, double b)>[] sets) => ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(sets.SelectMany(x => x)));
            // inclusion-exclusion over the subsets of the wedges
            double vout = 0;
            for (int mask = 1; mask < (1 << o.Count); ++mask) {
                var sets = Enumerable.Range(0, o.Count).Where(i => (mask & (1 << i)) != 0).Select(i => o[i]).ToArray();
                vout += (sets.Length % 2 == 1 ? 1 : -1) * vol(sets);
            }
            double vr = Volume(outward.Result), tolV = 1e-4 * Invariance.Area(outward.Result);
            // (the union of the per-wedge offsets for every row, also with a gap over 180 degrees: #1956; before, that gap was mitered between the
            // two faces that bound it, 0.15 to 1.7 % below the union)
            Assert.True(Math.Abs(vr - vout) <= tolV, $"outward {vr:R} vs {vout:R}");
            // sampled: every point within 0.98 d of the input is in the result, and the result lies in the union
            var inputTree = new DMeshAABBTree3(all, true);
            var resultTree = new DMeshAABBTree3(outward.Result, true);
            var rnd = new Random(7);
            for (int i = 0; i < 4000; ++i) {
                var p = new Vector3d(rnd.NextDouble() * 0.8 - 0.4, rnd.NextDouble() * 0.8 - 0.4, rnd.NextDouble() * 1.4 - 0.2);
                bool inside = resultTree.WindingNumber(p) > 0.5;
                inputTree.FindNearestTriangleByClosestPoint(p, out double dist);
                if (dist < 0.98 * d || inputTree.WindingNumber(p) > 0.5) Assert.True(inside, $"{p}: within d of the input, not in the result");
                if (!o.Any(hs => hs.All(h => h.n.Dot(p) <= h.b + 1e-4))) Assert.False(inside, $"{p}: in the result, outside every wedge offset");
            }
        }

        [Fact]
        public void PolyhedraCount_CountsEveryEmittedPolyhedron_AndRefusalsNameTheirReason()
        {
            // (mutation shard mitered-offset-2: the count and these messages were unchecked)
            int count(DMesh3 m, MeshMiteredOffset.OffsetModes mode)
            {
                var op = new MeshMiteredOffset { Mesh = m, Mode = mode, Distance = 0.1 };
                Assert.True(op.Compute(), mode + ": " + op.Error);
                AssertClean(op.Result, mode + " count");
                return op.PolyhedraCount;
            }
            DMesh3 cube = Box(Vector3d.Zero, Vector3d.One);
            Assert.Equal(12 + 12 + 8, count(cube, MeshMiteredOffset.OffsetModes.Outward));      // a prism per triangle, a wedge per convex edge, a corner per vertex
            Assert.Equal(12, count(cube, MeshMiteredOffset.OffsetModes.Inward));               // the inward prisms only (no reflex edge)
            Assert.Equal(24 + 12 + 8, count(cube, MeshMiteredOffset.OffsetModes.DoubleSided));  // prisms on both sides, outer wedges and corners
            Assert.Equal(20 + 17 + 12, count(LShapeSolid(), MeshMiteredOffset.OffsetModes.Outward)); // 17 convex edges, 12 vertices
            Assert.Equal(20 + 1, count(LShapeSolid(), MeshMiteredOffset.OffsetModes.Inward));        // the one concave edge gets an inward wedge
            Assert.Equal(4, count(OpenFlatPlate(0, 1, 0, 1, 0), MeshMiteredOffset.OffsetModes.DoubleSided));
            Assert.Equal(8 + 1, count(OpenLBracket(), MeshMiteredOffset.OffsetModes.DoubleSided));   // the wedge on the outer side of the fold
            Assert.Equal(20 + 8 + 4, count(OpenTopBox(), MeshMiteredOffset.OffsetModes.DoubleSided)); // 8 creases, 4 closed corners
            DMesh3 touching = Box(Vector3d.Zero, Vector3d.One);
            new MeshEditor(touching).AppendMesh(Box(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1)));
            Assert.Equal(2 * 32, count(touching, MeshMiteredOffset.OffsetModes.Outward));   // the shared edge: a wedge for each cube's own convex edge (#1956; the union of the offsets of the cubes)
            Assert.Equal(24, count(touching, MeshMiteredOffset.OffsetModes.Inward));

            void refused(DMesh3 m, MeshMiteredOffset.OffsetModes mode, MeshMiteredOffset.OffsetStatus status, string phrase)
            {
                var op = new MeshMiteredOffset { Mesh = m, Mode = mode, Distance = 0.1 };
                Assert.False(op.Compute());
                Assert.Equal(status, op.Status);
                Assert.Contains(phrase, op.Error);
                Assert.Equal(0, op.PolyhedraCount);
            }
            refused(OpenLBracket(), MeshMiteredOffset.OffsetModes.Outward, MeshMiteredOffset.OffsetStatus.NotClosed, "closed in the winding sense");
            DMesh3 flipped = Box(Vector3d.Zero, Vector3d.One);
            flipped.ReverseOrientation();
            refused(flipped, MeshMiteredOffset.OffsetModes.Inward, MeshMiteredOffset.OffsetStatus.InsideOut, "negative signed volume");
            var needle = new DMesh3();
            needle.AppendTriangle(needle.AppendVertex(Vector3d.Zero), needle.AppendVertex(new Vector3d(1, 0, 0)), needle.AppendVertex(new Vector3d(0.5, 1e-14, 0)));
            refused(needle, MeshMiteredOffset.OffsetModes.DoubleSided, MeshMiteredOffset.OffsetStatus.InvalidInput, "all triangles are degenerate or too thin");
        }

        [Theory]
        [InlineData(1.0)] [InlineData(1.2)] [InlineData(1.4142135623730951)] [InlineData(1.5)] [InlineData(1.7320421473148394)] [InlineData(1.7320508075688772)] [InlineData(4.0)]
        public void ClampedBoxes_MatchTheShiftedFacesCutByEdgeAndCornerBevels(double miterLimit)
        {
            // The bevel of a box: an edge whose miter (sqrt 2 d) exceeds MiterLimit * d is cut by the plane along the bisector of
            // its two face normals at MiterLimit * d from the edge; a corner (miter sqrt 3 d) by the plane along its mean normal at
            // MiterLimit * d from the vertex. So the clamped offset is one convex polytope: the shifted faces cut by those 12 + 8
            // planes. At the boundary (MiterLimit = sqrt 2 for the edges, sqrt 3 for the corners) nothing is cut: the corners
            // stay exact (the volume alone would not show a cap of a few 1e-5 d). (mutation shards mitered-offset-4 and -5)
            // The tolerance is 1e-9 although SafeRounding is on: the rounding only edits a result that is not clean as rounded
            // (near-degenerate features), and these boxes have none, so the vertices are the exact intersections rounded to
            // doubles (they agree with the oracle to about 1e-14); an edit would make the check fail, not pass wrongly.
            // The oracle's clipper needs generic planes: boxes of unequal sides (a cube puts bevel planes through vertices), and a
            // bevel plane only where it cuts (edges below sqrt 2, corners below sqrt 3; at the limit it would only touch). A corner
            // within 1e-5 of the limit is not capped (sqrt 3 (1 - 5e-6) keeps its exact corners).
            double d = 0.1;
            foreach (var (lo, hi) in new[] { (Vector3d.Zero, new Vector3d(1, 0.7, 1.3)), (new Vector3d(-0.3, 0.2, 0.5), new Vector3d(0.9, 0.75, 1.4)) }) {
                var op = new MeshMiteredOffset { Mesh = Box(lo, hi), Distance = d, MiterLimit = miterLimit };
                Assert.True(op.Compute(), op.Error);
                AssertClean(op.Result, "box " + miterLimit);
                Vector3d corner(Vector3d n) => new Vector3d(n.x > 0 ? hi.x : lo.x, n.y > 0 ? hi.y : lo.y, n.z > 0 ? hi.z : lo.z);
                Vector3d[] ns = { Vector3d.AxisX, -Vector3d.AxisX, Vector3d.AxisY, -Vector3d.AxisY, Vector3d.AxisZ, -Vector3d.AxisZ };
                var hs = ns.Select(n => (n, n.Dot(corner(n)) + d)).ToList();
                for (int i = 0; i < 6; ++i)
                    for (int j = i + 1; j < 6; ++j)
                        if (ns[i].Dot(ns[j]) == 0 && miterLimit < Math.Sqrt(2) - 1e-12) {
                            Vector3d m = (ns[i] + ns[j]).Normalized;
                            hs.Add((m, m.Dot(corner(ns[i] + ns[j])) + miterLimit * d));
                        }
                foreach (int sx in new[] { 1, -1 })
                    foreach (int sy in new[] { 1, -1 })
                        foreach (int sz in new[] { 1, -1 })
                            if (miterLimit * (1 + 1e-5) < Math.Sqrt(3)) {
                                Vector3d m = new Vector3d(sx, sy, sz).Normalized;
                                hs.Add((m, m.Dot(corner(m)) + miterLimit * d));
                            }
                var oracle = ConvexPolytopeOracle.Faces(hs);
                double vo = ConvexPolytopeOracle.Volume(oracle);
                Assert.True(Math.Abs(Volume(op.Result) - vo) <= 1e-9 * vo, $"MiterLimit {miterLimit}: volume {Volume(op.Result):R}, oracle {vo:R}");
                var rv = op.Result.Vertices().ToList();
                foreach (var q in rv)
                    Assert.True(Math.Abs(hs.Max(h => h.Item1.Dot(q) - h.Item2)) <= 1e-9, $"MiterLimit {miterLimit}: {q} off the oracle's boundary");
                foreach (var p in ConvexPolytopeOracle.Vertices(oracle))
                    Assert.True(rv.Any(q => (q - p).Length <= 1e-9), $"MiterLimit {miterLimit}: oracle corner {p} missing");
            }
        }

        // The clamped offset of a convex polytope as one convex polytope, where no corner needs an oblique cap: the shifted
        // faces, a bevel on the bisector of the two face normals at MiterLimit * d for every edge whose miter
        // sqrt(2 / (1 + n1 . n2)) exceeds the limit, and a cap on the corner's mean normal (the normalized sum of its face
        // normals) at MiterLimit * d where the apex a (n_i . a = 1 for its three faces, in units of d) has nAvg . a above
        // the limit (with the code's 1e-5 slack). A corner whose apex exceeds the limit only off the mean normal is capped
        // along its own direction inside its corner polyhedron, which is no global plane: such cases are excluded.
        static List<(Vector3d n, double b)> ClampedPolytopeOracle(List<(Vector3d n, double b)> planes, double d, double miterLimit,
            out int edgeCaps, out int axisCaps, out int obliqueCorners)
        {
            var verts = ConvexPolytopeOracle.Vertices(ConvexPolytopeOracle.Faces(planes));
            var hs = ConvexPolytopeOracle.Shifted(planes, d);
            edgeCaps = axisCaps = obliqueCorners = 0;
            for (int i = 0; i < planes.Count; ++i)
                for (int j = i + 1; j < planes.Count; ++j) {
                    var on = verts.Where(v => Math.Abs(planes[i].n.Dot(v) - planes[i].b) < 1e-9 && Math.Abs(planes[j].n.Dot(v) - planes[j].b) < 1e-9).ToList();
                    if (on.Count != 2)
                        continue;                                   // (not an edge)
                    if (Math.Sqrt(2 / (1 + planes[i].n.Dot(planes[j].n))) > miterLimit) {
                        Vector3d m = (planes[i].n + planes[j].n).Normalized;
                        hs.Add((m, m.Dot(on[0]) + miterLimit * d));
                        edgeCaps++;
                    }
                }
            foreach (var v in verts) {
                var at = planes.Where(h => Math.Abs(h.n.Dot(v) - h.b) < 1e-9).ToList();
                Assert.Equal(3, at.Count);
                Vector3d a = new Matrix3d(at[0].n, at[1].n, at[2].n, true).Inverse() * Vector3d.One;
                Vector3d nAvg = (at[0].n + at[1].n + at[2].n).Normalized;
                if (nAvg.Dot(a) > miterLimit * (1 + 1e-5)) {
                    hs.Add((nAvg, nAvg.Dot(v) + miterLimit * d));
                    axisCaps++;
                } else if (a.Length > miterLimit * (1 + 1e-5))
                    obliqueCorners++;
            }
            return hs;
        }

        [Theory]
        [InlineData(5, 9, 1.1)] [InlineData(5, 9, 2.0)] [InlineData(6, 10, 1.1)] [InlineData(6, 10, 2.0)] [InlineData(7, 8, 1.1)] [InlineData(11, 9, 1.1)]
        public void ClampedConvexPolytopes_WithoutObliqueCorners_MatchTheBevelOracle(int seed, int k, double miterLimit)
        {
            // (mutation shards mitered-offset-4 and -5: the mean-normal corner cap and the edge bevels on general corners)
            var (mesh, planes) = RandomPolytope(seed, k, 0.5);
            double d = 0.09;
            var hs = ClampedPolytopeOracle(planes, d, miterLimit, out int edgeCaps, out int axisCaps, out int oblique);
            Assert.Equal(0, oblique);
            Assert.True(axisCaps > 0, "no corner is capped");
            var op = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = miterLimit };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "clamped polytope");
            double vo = ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(hs)), vr = Volume(op.Result);
            Assert.True(Math.Abs(vr - vo) <= 1e-6 * vo, $"seed {seed}, limit {miterLimit} ({edgeCaps} edge bevels, {axisCaps} corner caps): volume {vr:R}, oracle {vo:R}");
        }

        [Fact]
        public void InsideOutInputs_NameWhichCheckRefusedThem()
        {
            // (mutation shard mitered-offset-2: the two inside-out paths after the boolean)
            DMesh3 combine(params DMesh3[] ms) { var r = new DMesh3(); var e = new MeshEditor(r); foreach (var m in ms) e.AppendMesh(m); return r; }
            DMesh3 reversed(DMesh3 m) { var c = new DMesh3(m); c.ReverseOrientation(); return c; }
            DMesh3 big = Box(Vector3d.Zero, new Vector3d(2, 2, 2));
            void refused(DMesh3 m, string phrase)
            {
                foreach (var mode in new[] { MeshMiteredOffset.OffsetModes.Outward, MeshMiteredOffset.OffsetModes.Inward }) {
                    var op = new MeshMiteredOffset { Mesh = m, Mode = mode, Distance = 0.1 };
                    Assert.False(op.Compute());
                    Assert.Equal(MeshMiteredOffset.OffsetStatus.InsideOut, op.Status);
                    Assert.Contains(phrase, op.Error);
                    Assert.Null(op.Result);
                }
            }
            // a reversed shell apart from the solid (the total signed volume is still positive): the boolean counts its cells
            refused(combine(big, reversed(Box(new Vector3d(3, 0, 0), new Vector3d(3.5, 0.5, 0.5)))), "contains an inside-out shell");
            // a reversed shell overlapping the solid's boundary: cells of winding -1 outside it
            refused(combine(big, reversed(Box(new Vector3d(1.5, 0.5, 0.5), new Vector3d(2.5, 1.5, 1.5)))), "negative-winding (inside-out) region");
            // a same-orientation shell inside the solid (winding 2) is resolved by the self-union: the inset of the outer box
            var nested = new MeshMiteredOffset { Mesh = combine(big, Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 1.5))), Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1 };
            Assert.True(nested.Compute(), nested.Error);
            Assert.Equal(1.8 * 1.8 * 1.8, Volume(nested.Result), 9);
        }

        [Theory]
        [InlineData(0.1)] [InlineData(0.25)]
        public void DoubleSided_OpenFanAroundOneVertex_IsTheUnionOfSlabsAndCreaseMiters(double d)
        {
            // An open fan around the origin: the floor z = 0 (unit square), a wall x = 0 (unit square) and a triangle in y = 0
            // over the floor's edge, (0,0,0) (1,0,0) (1,0,1); the wall and the triangle meet only at the origin, so it is a
            // boundary vertex with three face normals and two creases convex on the same side (below): its corner polyhedron
            // (the cube [-d,0]^3) is cut away by the rim plane of the wall's free edge (mutation shards mitered-offset-2 and -5,
            // the boundary edges and rim planes). Thickened by +/-d it is the union of the three slabs and the two 90 degree
            // crease miters (d x d squares below the creases); the corner octant stays empty. The oracle volume by
            // inclusion-exclusion over these convex pieces.
            var m = new DMesh3();
            void quad(Vector3d a, Vector3d b, Vector3d c, Vector3d e)
            {
                int ia = m.AppendVertex(a), ib = m.AppendVertex(b), ic = m.AppendVertex(c), id = m.AppendVertex(e);
                m.AppendTriangle(ia, ib, ic);
                m.AppendTriangle(ia, ic, id);
            }
            quad(Vector3d.Zero, new Vector3d(1, 0, 0), new Vector3d(1, 1, 0), new Vector3d(0, 1, 0));
            quad(Vector3d.Zero, new Vector3d(0, 1, 0), new Vector3d(0, 1, 1), new Vector3d(0, 0, 1));
            m.AppendTriangle(m.AppendVertex(Vector3d.Zero), m.AppendVertex(new Vector3d(1, 0, 1)), m.AppendVertex(new Vector3d(1, 0, 0)));
            var op = new MeshMiteredOffset { Mesh = m, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = d };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "fan");
            Assert.Equal(10 + 2 + 1, op.PolyhedraCount);    // two prisms per triangle, the two crease wedges and the corner (cut by the rims)
            List<(Vector3d n, double b)> box(Vector3d lo, Vector3d hi) => new List<(Vector3d n, double b)> {
                (Vector3d.AxisX, hi.x), (-Vector3d.AxisX, -lo.x), (Vector3d.AxisY, hi.y), (-Vector3d.AxisY, -lo.y), (Vector3d.AxisZ, hi.z), (-Vector3d.AxisZ, -lo.z) };
            var pieces = new List<List<(Vector3d n, double b)>> {
                box(new Vector3d(0, 0, -d), new Vector3d(1, 1, d)), box(new Vector3d(-d, 0, 0), new Vector3d(d, 1, 1)),
                new List<(Vector3d n, double b)> { (Vector3d.AxisY, d), (-Vector3d.AxisY, d), (-Vector3d.AxisZ, 0), (Vector3d.AxisX, 1), (new Vector3d(-1, 0, 1).Normalized, 0) },
                box(new Vector3d(-d, 0, -d), new Vector3d(0, 1, 0)), box(new Vector3d(0, -d, -d), new Vector3d(1, 0, 0)) };
            double vo = 0;
            for (int mask = 1; mask < (1 << pieces.Count); ++mask) {
                var sets = Enumerable.Range(0, pieces.Count).Where(i => (mask & (1 << i)) != 0).ToList();
                vo += (sets.Count % 2 == 1 ? 1 : -1) * ConvexPolytopeOracle.Volume(ConvexPolytopeOracle.Faces(sets.SelectMany(i => pieces[i])));
            }
            Assert.Equal(vo, Volume(op.Result), 9);
            var tree = new DMeshAABBTree3(op.Result, true);
            Assert.True(tree.WindingNumber(new Vector3d(-0.5 * d, -0.5 * d, -0.5 * d)) < 0.5, "the corner octant outside the fan is filled");
        }

        [Theory]
        [InlineData(600)] [InlineData(400)] [InlineData(120)] [InlineData(-120)] [InlineData(-400)] [InlineData(-600)]
        public void FarFromOrigin_PowerOfTwoScales_GiveTheScaledResultBitForBit(int exponent)
        {
            // A box at (1,1,1) of edge 1/32 and its copy scaled by 2^exponent (translation included, so the whole input is
            // scaled exactly): the result is the scaled result, bit for bit (the class contract). Beyond 2^+-100 the
            // world-coordinate cleanliness check runs on an exponent-shifted copy (extreme_world_shift: squares of 2^+-400
            // coordinates would overflow or underflow; mutation shard mitered-offset-2).
            DMesh3 unit = Box(Vector3d.One, Vector3d.One + new Vector3d(1.0 / 32, 1.0 / 32, 1.0 / 32));
            double s = Math.Pow(2, exponent);
            DMesh3 scaled = new DMesh3(unit);
            foreach (int vid in scaled.VertexIndices())
                scaled.SetVertex(vid, s * scaled.GetVertex(vid));
            foreach (var mode in new[] { MeshMiteredOffset.OffsetModes.Outward, MeshMiteredOffset.OffsetModes.Inward }) {
                var a = new MeshMiteredOffset { Mesh = unit, Mode = mode, Distance = 1.0 / 320 };
                var b = new MeshMiteredOffset { Mesh = scaled, Mode = mode, Distance = s / 320 };
                Assert.True(a.Compute(), a.Error);
                Assert.True(b.Compute(), mode + " at 2^" + exponent + ": " + b.Error);
                Assert.True(b.RoundingClean);
                DMesh3 back = new DMesh3(b.Result);
                foreach (int vid in back.VertexIndices())
                    back.SetVertex(vid, back.GetVertex(vid) / s);
                Assert.Equal("", Invariance.Difference(a.Result, back));
            }
        }

        [Fact]
        public void SliverRefusals_NameTheirReason_InEveryMode()
        {
            // (mutation shard mitered-offset-2: the sliver checks of Outward / Inward and of DoubleSided)
            // A closed degenerate sliver tetrahedron on a cube edge breaks the surface adjacency: refused in both solid modes
            DMesh3 edgeSliver = Box(Vector3d.Zero, Vector3d.One);
            int sa = edgeSliver.AppendVertex(new Vector3d(1, 0, 0)), sb = edgeSliver.AppendVertex(new Vector3d(1, 1, 0));
            int sc = edgeSliver.AppendVertex(new Vector3d(1 + 1e-13, 0.5, 0)), sd = edgeSliver.AppendVertex(new Vector3d(1 + 1e-13, 0.5, 1e-13));
            edgeSliver.AppendTriangle(sa, sb, sc);
            edgeSliver.AppendTriangle(sa, sd, sb);
            edgeSliver.AppendTriangle(sb, sd, sc);
            edgeSliver.AppendTriangle(sa, sc, sd);
            // An exactly cancelling invalid pair is accepted in both: the offset and the inset of the cube
            DMesh3 cancelled = Box(Vector3d.Zero, Vector3d.One);
            int p0 = cancelled.AppendVertex(new Vector3d(0, 0, 0)), p1 = cancelled.AppendVertex(new Vector3d(0.5, 0, 0)), p2 = cancelled.AppendVertex(new Vector3d(1, 0, 0));
            cancelled.AppendTriangle(p0, p1, p2);
            cancelled.AppendTriangle(p0, p2, p1);
            foreach (var (mode, volume) in new[] { (MeshMiteredOffset.OffsetModes.Outward, 1.2 * 1.2 * 1.2), (MeshMiteredOffset.OffsetModes.Inward, 0.8 * 0.8 * 0.8) }) {
                var rejected = new MeshMiteredOffset { Mesh = edgeSliver, Mode = mode, Distance = 0.1 };
                Assert.False(rejected.Compute());
                Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, rejected.Status);
                Assert.Contains("degenerate or sliver triangles that break surface adjacency", rejected.Error);
                var accepted = new MeshMiteredOffset { Mesh = cancelled, Mode = mode, Distance = 0.1 };
                Assert.True(accepted.Compute(), mode + ": " + accepted.Error);
                AssertClean(accepted.Result, mode + " cancelled pair");
                Assert.Equal(volume, Volume(accepted.Result), 9);
            }
            // An open sheet with a sliver sharing edges with valid faces: refused in DoubleSided with its own reason
            var sheet = new DMesh3();
            int a = sheet.AppendVertex(new Vector3d(0, 0, 0)), b = sheet.AppendVertex(new Vector3d(1, 0, 0)), c = sheet.AppendVertex(new Vector3d(1, 1, 0));
            int dd = sheet.AppendVertex(new Vector3d(0, 1, 0)), p = sheet.AppendVertex(new Vector3d(0.5, 0.5 - 1e-13, 0));
            sheet.AppendTriangle(a, b, p);
            sheet.AppendTriangle(b, c, p);
            sheet.AppendTriangle(a, p, c);
            sheet.AppendTriangle(a, c, dd);
            var ds = new MeshMiteredOffset { Mesh = sheet, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = 0.05 };
            Assert.False(ds.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, ds.Status);
            Assert.Contains("open sheet contains uncancelled degenerate or sliver triangles", ds.Error);
        }

        [Theory]
        [InlineData(1.0, 0.1)] [InlineData(2.0, 0.05)] [InlineData(3.5, 0.1)]
        public void RazorFold_DoubleSided_IsTheSlabExtendedByTheClampedMiter(double miterLimit, double d)
        {
            // A sheet folded back by exactly 180 degrees along x = 0 (the unit square and the strip [0, 0.8] x [0, 1] on top of
            // it, coplanar): thickened it is the slab x in [0, 1], z in [-d, d], extended past the fold by the miter, which is
            // infinite at 180 degrees and clamped at MiterLimit * d: the box x in [-MiterLimit d, 1]. (mutation shard
            // mitered-offset-2: the razor-fold wedge)
            var fold = new DMesh3();
            int e0 = fold.AppendVertex(new Vector3d(0, 0, 0)), e1 = fold.AppendVertex(new Vector3d(0, 1, 0)), e2 = fold.AppendVertex(new Vector3d(1, 0, 0));
            int e3 = fold.AppendVertex(new Vector3d(1, 1, 0)), e4 = fold.AppendVertex(new Vector3d(0.8, 0, 0)), e5 = fold.AppendVertex(new Vector3d(0.8, 1, 0));
            fold.AppendTriangle(e0, e1, e3);
            fold.AppendTriangle(e0, e3, e2);
            fold.AppendTriangle(e1, e0, e4);
            fold.AppendTriangle(e1, e4, e5);
            var op = new MeshMiteredOffset { Mesh = fold, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = d, MiterLimit = miterLimit };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "razor fold");
            Assert.Equal(8 + 1, op.PolyhedraCount);      // two prisms per triangle and the razor-fold wedge
            Assert.Equal((1 + miterLimit * d) * 2 * d, Volume(op.Result), 12);
            AxisAlignedBox3d bb = op.Result.CachedBounds;
            Assert.Equal(-miterLimit * d, bb.Min.x, 12);
            Assert.Equal(1.0, bb.Max.x, 12);
            Assert.Equal(-d, bb.Min.z, 12);
            Assert.Equal(d, bb.Max.z, 12);
        }

        [Theory]
        [InlineData(4.0, 70.0)] [InlineData(10.0, 0.0)] [InlineData(10.0, 30.0)] [InlineData(20.0, 50.0)] [InlineData(30.0, 75.0)]
        public void KnifeWedges_UnclampedOutward_MatchTheShiftedHalfSpaces(double dihedral, double tilt)
        {
            // A wedge with a knife edge of a 4 to 30 degree dihedral along x and an end cap tilted by up to 75 degrees: miters of
            // up to 1 / sin 2 deg (29 d) at the edge and longer at its corners. With MiterLimit 1e4 nothing is clamped, and the
            // result is the shifted half-spaces. (mutation shard mitered-offset-5: acute corners)
            double h = 0.5 * dihedral * Math.PI / 180, t = tilt * Math.PI / 180;
            var hs = new List<(Vector3d n, double b)> {
                (new Vector3d(0, Math.Cos(h), Math.Sin(h)), 0), (new Vector3d(0, -Math.Cos(h), Math.Sin(h)), 0),
                (-Vector3d.AxisZ, 1), (new Vector3d(Math.Cos(t), 0, Math.Sin(t)), 1), (-Vector3d.AxisX, 1) };
            var faces = ConvexPolytopeOracle.Faces(hs);
            var planes = ConvexPolytopeOracle.Active(hs, faces);
            double d = 0.02;
            var op = new MeshMiteredOffset { Mesh = ConvexPolytopeOracle.Mesh(faces), Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 1e4 };
            Assert.True(op.Compute(), op.Error);
            AssertMatchesOracle(op.Result, ConvexPolytopeOracle.Shifted(planes, d), $"knife {dihedral} / {tilt}", 1e-6);
        }

        [Theory]
        [InlineData(2.0, 80.0, 3.0)] [InlineData(4.0, 85.0, 1.5)] [InlineData(10.0, 70.0, 1.5)]
        public void ClampedKnifeCorners_WithoutANormalAxis_AreCappedAcrossTheNegatedEdgeSum(double dihedral, double tilt, double miterLimit)
        {
            // The corners of a knife edge (2 to 10 degrees) at an end cap tilted by 70 to 85 degrees: the sum of their face normals
            // is no strict axis of the normal cone (some normal makes an angle of 90 degrees or more with it), so the clamp axis is
            // the negated sum of the incident edge directions (step 3a, the second axis; the triangulation's edges count). A
            // clamped corner is capped across that axis at MiterLimit d, so the result reaches exactly that far along it.
            // (mutation shard mitered-offset-5: with the edge sum added instead of subtracted, the dual cone's axis caps it
            // 5 to 8 % farther)
            double h = 0.5 * dihedral * Math.PI / 180, t = tilt * Math.PI / 180;
            var hs = new List<(Vector3d n, double b)> {
                (new Vector3d(0, Math.Cos(h), Math.Sin(h)), 0), (new Vector3d(0, -Math.Cos(h), Math.Sin(h)), 0),
                (-Vector3d.AxisZ, 1), (new Vector3d(Math.Cos(t), 0, Math.Sin(t)), 1), (-Vector3d.AxisX, 1) };
            DMesh3 mesh = ConvexPolytopeOracle.Mesh(ConvexPolytopeOracle.Faces(hs));
            double d = 0.02;
            var op = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = miterLimit };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "clamped knife");
            int corners = 0;
            foreach (int v in mesh.VertexIndices()) {
                Vector3d p0 = mesh.GetVertex(v);
                var normals = new List<Vector3d>();
                var dirs = new List<Vector3d>();
                foreach (int tri in mesh.VtxTrianglesItr(v)) {
                    Vector3d n = mesh.GetTriNormal(tri);
                    if (!normals.Any(m => m.Dot(n) > 1 - 1e-10)) normals.Add(n);
                    Index3i tv = mesh.GetTriangle(tri);
                    foreach (int w in new[] { tv.a, tv.b, tv.c }) {
                        if (w == v) continue;
                        Vector3d e = (mesh.GetVertex(w) - p0).Normalized;
                        if (!dirs.Any(q => q.Dot(e) > 1 - 1e-10)) dirs.Add(e);
                    }
                }
                Vector3d sum = Vector3d.Zero;
                foreach (var n in normals) sum += n;
                if (normals.All(n => sum.Normalized.Dot(n) > 1e-9))
                    continue;       // (the normal sum is an axis: not one of these corners)
                Vector3d axis = Vector3d.Zero;
                foreach (var e in dirs) axis -= e;
                axis = axis.Normalized;
                Assert.True(normals.All(n => axis.Dot(n) > 1e-9), "the negated edge sum is a strict axis");
                double reach = op.Result.Vertices().Where(p => (p - p0).Length < (miterLimit + 2) * d).Max(p => axis.Dot(p - p0));
                Assert.True(Math.Abs(reach - miterLimit * d) <= 1e-9 * d, $"corner {p0}: reach {reach / d} d along the edge-sum axis, limit {miterLimit}");
                corners++;
            }
            Assert.Equal(2, corners);
        }

        [Theory]
        [InlineData(2.0, 1.5)] [InlineData(2.0, 3.0)] [InlineData(6.0, 2.0)]
        public void ClampedKnifeEdgeEnd_CornerIsCutAcrossItsProtrudingVertex(double dihedral, double miterLimit)
        {
            // A knife edge along x (dihedral 2 to 6 degrees) ends at the face x = -1. Its edge wedge is bevel-clamped at MiterLimit d
            // above the edge (z); its corner piece at v = (-1, 0, 0), before the final clamp (step 6), reaches past the end face to
            // the vertices p = (-d, +-y, MiterLimit d) - v: the end face's offset plane, a knife face's offset plane and the bevel
            // (y = (d - MiterLimit d sin h) / cos h). The corner's apex lies far outside the clipping box (miter about 1 / sin h),
            // so neither the axis cap nor the oblique caps (steps 3a, 3b) apply, and step 6 cuts the corner at MiterLimit d across
            // the direction u of p. Along u the result then reaches max(MiterLimit d, u . w), w = (0, +-y, MiterLimit d) the end
            // corner of the edge's own bevel, not |p|. (mutation shard mitered-offset-5: without step 6 the corner keeps p, up to
            // 0.43 d farther)
            double h = 0.5 * dihedral * Math.PI / 180;
            var hs = new List<(Vector3d n, double b)> {
                (new Vector3d(0, Math.Cos(h), Math.Sin(h)), 0), (new Vector3d(0, -Math.Cos(h), Math.Sin(h)), 0),
                (-Vector3d.AxisZ, 1), (Vector3d.AxisX, 1), (-Vector3d.AxisX, 1) };
            DMesh3 mesh = ConvexPolytopeOracle.Mesh(ConvexPolytopeOracle.Faces(hs));
            double d = 0.02;
            var op = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = miterLimit };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "clamped knife end");
            Vector3d v = new Vector3d(-1, 0, 0);
            double y = (d - miterLimit * d * Math.Sin(h)) / Math.Cos(h);
            foreach (double s in new[] { 1.0, -1.0 }) {
                Vector3d p = new Vector3d(-d, s * y, miterLimit * d), w = new Vector3d(0, s * y, miterLimit * d);
                Assert.True(p.Length > miterLimit * d * 1.1, "the corner protrudes past the limit before step 6");
                Vector3d u = p.Normalized;
                double expected = Math.Max(miterLimit * d, u.Dot(w));
                double reach = op.Result.Vertices().Where(q => (q - v).Length < 4 * miterLimit * d).Max(q => u.Dot(q - v));
                Assert.True(Math.Abs(reach - expected) <= 1e-9 * d, $"side {s}: reach {reach / d} d along u, expected {expected / d} d (|p| = {p.Length / d} d)");
            }
        }

        [Fact]
        public void BoxWithSplitEdges_MidEdgeVertices_GetNoCornerPiece()
        {
            // Every edge of the box [-1, 1]^3 split at its midpoint: the new vertex has four triangles and two convex edges, but only
            // two face planes, so it gets no corner piece. PolyhedraCount counts a prism per triangle, a wedge per convex edge and a
            // corner piece per vertex with three or more face planes, and the result is the cube of side 2 + 2 d (miter sqrt 3 below
            // the limit). (mutation shard mitered-offset-5: a corner reported as emitted for two face planes counts 12 more)
            var hs = new List<(Vector3d n, double b)> {
                (Vector3d.AxisX, 1), (-Vector3d.AxisX, 1), (Vector3d.AxisY, 1), (-Vector3d.AxisY, 1), (Vector3d.AxisZ, 1), (-Vector3d.AxisZ, 1) };
            DMesh3 mesh = ConvexPolytopeOracle.Mesh(ConvexPolytopeOracle.Faces(hs));
            bool convex(int e) { Index2i t = mesh.GetEdgeT(e); return mesh.GetTriNormal(t.a).Dot(mesh.GetTriNormal(t.b)) < 0.5; }
            foreach (int e in mesh.EdgeIndices().Where(convex).ToList())
                Assert.Equal(MeshResult.Ok, mesh.SplitEdge(e, out _));
            int convexEdges = mesh.EdgeIndices().Count(convex);
            int corners = mesh.VertexIndices().Count(v => {
                var normals = new List<Vector3d>();
                foreach (int t in mesh.VtxTrianglesItr(v)) {
                    Vector3d n = mesh.GetTriNormal(t);
                    if (!normals.Any(m => m.Dot(n) > 1 - 1e-10)) normals.Add(n);
                }
                return normals.Count >= 3;
            });
            Assert.Equal((36, 24, 8), (mesh.TriangleCount, convexEdges, corners));
            double d = 0.1;
            var op = new MeshMiteredOffset { Mesh = mesh, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = d, MiterLimit = 4 };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "split box");
            Assert.Equal(mesh.TriangleCount + convexEdges + corners, op.PolyhedraCount);
            Assert.Equal(Math.Pow(2 + 2 * d, 3), Volume(op.Result), 9);
        }

        [Fact]
        public void ReflexSolidAndWedgeAroundOneEdge_Inward_IsTheSumOfTheInsets()
        {
            // Two prisms of height 1 meet only along the z axis edge: L, the square [-1,1]^2 cut to the sector 0 to 240 degrees
            // (reflex at the edge), and W, the sector 270 to 330 degrees of it (convex). L's sector over 180 degrees gets an
            // inward wedge at the non-manifold edge (mutation shard mitered-offset-2). The insets are disjoint, so the result is
            // their sum: W's is its half-spaces shifted by -d; L is the union of two convex pieces, the square cut to the
            // half-plane y >= 0 and to the half-plane on the interior side of the 240 degree ray, so its mitered inset is the
            // union of those pieces' insets (inclusion-exclusion).
            DMesh3 prism(Vector2d[] poly, int[][] capTris)
            {
                var m = new DMesh3();
                int[] lo = poly.Select(q => m.AppendVertex(new Vector3d(q.x, q.y, 0))).ToArray();
                int[] hi = poly.Select(q => m.AppendVertex(new Vector3d(q.x, q.y, 1))).ToArray();
                foreach (var tri in capTris) {
                    m.AppendTriangle(lo[tri[0]], lo[tri[2]], lo[tri[1]]);
                    m.AppendTriangle(hi[tri[0]], hi[tri[1]], hi[tri[2]]);
                }
                for (int i = 0; i < poly.Length; ++i) {
                    int j = (i + 1) % poly.Length;
                    m.AppendTriangle(lo[i], lo[j], hi[j]);
                    m.AppendTriangle(lo[i], hi[j], hi[i]);
                }
                return m;
            }
            Vector3d ray(double deg) => new Vector3d(Math.Cos(deg * Math.PI / 180), Math.Sin(deg * Math.PI / 180), 0);
            // the outward normal of the face through the edge along the ray at deg, for a solid on the side of the angle inside
            Vector3d sideNormal(double deg, double inside) { Vector3d r = ray(deg), n = new Vector3d(-r.y, r.x, 0); return n.Dot(ray(inside)) > 0 ? -n : n; }
            Vector3d r240 = ray(240), r330 = ray(330);
            DMesh3 L = prism(new[] { new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(1, 1), new Vector2d(-1, 1), new Vector2d(-1, -1), new Vector2d(-r240.x / r240.y, -1) },
                new[] { new[] { 3, 4, 5 }, new[] { 3, 5, 0 }, new[] { 3, 0, 1 }, new[] { 3, 1, 2 } });
            DMesh3 W = prism(new[] { new Vector2d(0, 0), new Vector2d(0, -1), new Vector2d(1, -1), new Vector2d(1, r330.y / r330.x) }, new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 3 } });
            var both = new DMesh3();
            var editor = new MeshEditor(both);
            editor.AppendMesh(L);
            editor.AppendMesh(W);
            double d = 0.1;
            var op = new MeshMiteredOffset { Mesh = both, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = d };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "reflex + wedge inward");
            double vol(IEnumerable<(Vector3d n, double b)> h) { var f = ConvexPolytopeOracle.Faces(h); return f.Count > 0 ? ConvexPolytopeOracle.Volume(f) : 0; }
            var square = new List<(Vector3d n, double b)> { (Vector3d.AxisX, 1 - d), (-Vector3d.AxisX, 1 - d), (Vector3d.AxisY, 1 - d), (-Vector3d.AxisY, 1 - d), (Vector3d.AxisZ, 1 - d), (-Vector3d.AxisZ, -d) };
            var ha = new[] { (-Vector3d.AxisY, -d) };
            var hb = new[] { (sideNormal(240, 150), -d) };
            double vL = vol(square.Concat(ha)) + vol(square.Concat(hb)) - vol(square.Concat(ha).Concat(hb));
            var wPlanes = new List<(Vector3d n, double b)> { (Vector3d.AxisX, 1), (-Vector3d.AxisY, 1), (-Vector3d.AxisX, 0), (sideNormal(330, 300), 0), (Vector3d.AxisZ, 1), (-Vector3d.AxisZ, 0) };
            Assert.Equal(Volume(W), vol(wPlanes), 12);
            double vW = vol(ConvexPolytopeOracle.Shifted(wPlanes, -d));
            Assert.Equal(vL + vW, Volume(op.Result), 9);
        }

        [Fact]
        public void SimultaneousSpikeClamp_AsymmetricTwoSpikePyramid_BoundsAllObliqueApices()
        {
            // Strictly convex 5-sided pyramid whose apex has two unequal oblique dual apices
            // (|p1| ~= 1.8336, |p2| ~= 1.5988) both exceeding MiterLimit = 1.50 while all 5 incident edges
            // have miterRatio <= 1.4628 < 1.50, min(n_i . nAvg) ~= 0.0656 > 0, and max(nAvg . p) ~= 1.4145 <= 1.50.
            // Both spikes must be clamped simultaneously so no secondary spike protrudes beyond MiterLimit * d.
            Vector3d apex = new Vector3d(0.0, 0.0, 1.84);
            Vector3d[] basePts = new[] {
                new Vector3d(-0.49, 1.62, 0.0),
                new Vector3d(-0.60, 1.52, 0.0),
                new Vector3d(-1.01, -0.58, 0.0),
                new Vector3d(-1.15, -1.80, 0.0),
                new Vector3d(1.42, -0.86, 0.0)
            };
            var pyr = new DMesh3();
            int vApex = pyr.AppendVertex(apex);
            int[] vBase = new int[basePts.Length];
            for (int i = 0; i < basePts.Length; ++i)
                vBase[i] = pyr.AppendVertex(basePts[i]);
            for (int i = 0; i < basePts.Length; ++i)
                pyr.AppendTriangle(vApex, vBase[i], vBase[(i + 1) % basePts.Length]);
            for (int i = 1; i < basePts.Length - 1; ++i)
                pyr.AppendTriangle(vBase[0], vBase[i + 1], vBase[i]);
            Assert.True(Volume(pyr) > 0, "pyramid must be positively oriented");

            double d = 0.05;
            double ml = 1.50;
            var op = new MeshMiteredOffset {
                Mesh = pyr,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = d,
                MiterLimit = ml
            };
            Assert.True(op.Compute(), op.Error);
            AssertClean(op.Result, "asymmetric two-spike pyramid");

            // Compute the exact directions of both oblique dual apices p1, p2 (|p| > MiterLimit)
            // and verify EVERY apex-cap vertex satisfies u . (v - apex) <= MiterLimit * d for both spikes.
            Vector3d[] sideNormals = new Vector3d[basePts.Length];
            for (int i = 0; i < basePts.Length; ++i) {
                Vector3d n = (basePts[i] - apex).Cross(basePts[(i + 1) % basePts.Length] - apex).Normalized;
                if (n.z < 0) n = -n;
                sideNormals[i] = n;
            }
            var spikeDirs = new List<Vector3d>();
            for (int i = 0; i < sideNormals.Length; ++i) {
                for (int j = i + 1; j < sideNormals.Length; ++j) {
                    for (int k = j + 1; k < sideNormals.Length; ++k) {
                        Vector3d c23 = sideNormals[j].Cross(sideNormals[k]);
                        double det = sideNormals[i].Dot(c23);
                        if (Math.Abs(det) < 1e-12) continue;
                        Vector3d p = (c23 + sideNormals[k].Cross(sideNormals[i]) + sideNormals[i].Cross(sideNormals[j])) / det;
                        bool feasible = true;
                        for (int q = 0; q < sideNormals.Length; ++q) {
                            double dp = sideNormals[q].Dot(p);
                            if (dp > 1.0 + 1e-9 || dp <= 1e-6) { feasible = false; break; }
                        }
                        if (feasible && p.Length > ml)
                            spikeDirs.Add(p.Normalized);
                    }
                }
            }
            Assert.Equal(2, spikeDirs.Count);

            foreach (Vector3d u in spikeDirs) {
                double maxProj = double.NegativeInfinity;
                foreach (int vid in op.Result.VertexIndices()) {
                    Vector3d v = op.Result.GetVertex(vid);
                    if (v.z > apex.z)
                        maxProj = Math.Max(maxProj, u.Dot(v - apex));
                }
                Assert.True(maxProj >= ml * d * (1.0 - 1e-4) && maxProj <= ml * d * (1.0 + 1e-4),
                    $"oblique spike along ({u.x:F3},{u.y:F3},{u.z:F3}) expected bevel cap at {ml}, got proj/d = {maxProj / d:F6}");
            }

            // Permutation invariance on the multi-spike corner.
            var permOp = new MeshMiteredOffset {
                Mesh = Invariance.Permuted(pyr, seed: 7),
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = d,
                MiterLimit = ml
            };
            Assert.True(permOp.Compute(), permOp.Error);
            AssertClean(permOp.Result, "permuted asymmetric two-spike pyramid");
            Assert.Equal(Volume(op.Result), Volume(permOp.Result), 7);
            double permDist = MaxSurfaceDistance(op.Result, permOp.Result);
            Assert.True(permDist < 1e-6, $"perm surface drift = {permDist:E3}");
        }

        [Fact]
        public void LargeMiterLimit_And_TinyDistanceBevelCollapse_PreservesEdgeWedge()
        {
            // Construct a sharp symmetric triangular prism along Z in [0, 1] whose acute apex edge at (0, 0, z)
            // has half-angle alpha with cos(alpha) = (1 - s * sin(alpha)) / MiterLimit.
            // (a) Large MiterLimit = 1e4 with s = 5e-4 in (1e-6, 1e-7 * MiterLimit = 1e-3):
            //     must emit a two-point flat bevel strip (non-zero area on x = -MiterLimit * d across z in [0, 1]),
            //     not collapse to a single-vertex ridge; and SafeRounding = true must stay clean and reach -MiterLimit * d.
            // (b) Tiny distance d = 1e-11 with MiterLimit = 1e4 and s ~= 2e-6:
            //     d * s = 2e-17 < 0.5 * ulp(0.495) collapses pa + b1 == pa + b2 in double; emit_edge_wedge must fall back
            //     to the single-vertex bevel apex (d * MiterLimit) * u instead of silently dropping the edge wedge.
            static DMesh3 MakeSharpPrism(double halfTan)
            {
                var m = new DMesh3();
                int a0 = m.AppendVertex(new Vector3d(0.0, 0.0, 0.0));
                int b0 = m.AppendVertex(new Vector3d(1.0, -halfTan, 0.0));
                int c0 = m.AppendVertex(new Vector3d(1.0, halfTan, 0.0));
                int a1 = m.AppendVertex(new Vector3d(0.0, 0.0, 1.0));
                int b1 = m.AppendVertex(new Vector3d(1.0, -halfTan, 1.0));
                int c1 = m.AppendVertex(new Vector3d(1.0, halfTan, 1.0));
                // Bottom (z=0, normal -Z) and top (z=1, normal +Z)
                m.AppendTriangle(a0, c0, b0);
                m.AppendTriangle(a1, b1, c1);
                // Side AB (y < 0, outward normal (-sin, -cos, 0))
                m.AppendTriangle(a0, b0, b1);
                m.AppendTriangle(a0, b1, a1);
                // Side BC (x = 1, outward normal (+1, 0, 0))
                m.AppendTriangle(b0, c0, c1);
                m.AppendTriangle(b0, c1, b1);
                // Side CA (y > 0, outward normal (-sin, +cos, 0))
                m.AppendTriangle(c0, a0, a1);
                m.AppendTriangle(c0, a1, c1);
                return m;
            }

            // (a) Large MiterLimit = 1e4, s ~= 5e-4 (inside (1e-6, 1e-7 * MiterLimit = 1e-3)).
            // Outward normal of sides AB/CA has x-component -sin(halfAngle) where halfAngle = atan(halfTan).
            // So cosAlpha = sin(halfAngle) = halfTan / sqrt(1 + halfTan^2).
            double ml = 1e4;
            double cosA = (1.0 - 5e-4) / ml;
            double halfTanA = cosA / Math.Sqrt(1.0 - cosA * cosA);
            DMesh3 prismA = MakeSharpPrism(halfTanA);
            double dA = 1e-3;
            double bevelX = -ml * dA;

            // Exact boolean output (SafeRounding = false) verifies the 1.0 x 1e-6 flat bevel strip is emitted
            // by emit_edge_wedge (before MeshRoundingRepair collapses sub-bound 1e-7-aspect strips).
            var opAExact = new MeshMiteredOffset {
                Mesh = prismA,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = dA,
                MiterLimit = ml,
                SafeRounding = false
            };
            Assert.True(opAExact.Compute(), "large MiterLimit exact bevel: " + opAExact.Error);
            double bevelArea = 0.0;
            foreach (int tid in opAExact.Result.TriangleIndices()) {
                Index3i t = opAExact.Result.GetTriangle(tid);
                Vector3d va = opAExact.Result.GetVertex(t.a), vb = opAExact.Result.GetVertex(t.b), vc = opAExact.Result.GetVertex(t.c);
                if (Math.Abs(va.x - bevelX) < 1e-6 && Math.Abs(vb.x - bevelX) < 1e-6 && Math.Abs(vc.x - bevelX) < 1e-6)
                    bevelArea += 0.5 * (vb - va).Cross(vc - va).Length;
            }
            Assert.True(bevelArea > 5e-7,
                $"expected flat bevel strip area > 5e-7 on x={bevelX}, got {bevelArea:E3}");

            // Default SafeRounding = true must still produce a clean closed manifold offset reaching -ml * dA.
            var opA = new MeshMiteredOffset {
                Mesh = prismA,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = dA,
                MiterLimit = ml
            };
            Assert.True(opA.Compute(), "large MiterLimit bevel: " + opA.Error);
            AssertClean(opA.Result, "large MiterLimit bevel");
            Assert.InRange(opA.Result.CachedBounds.Min.x, bevelX - 1e-7, bevelX + 1e-7);

            // (b) Tiny d = 1e-11, MiterLimit = 1e4, s ~= 2e-6 on prismB paired with a disjoint cube at y in [0.5, 0.99]:
            //     scale = 1.0 and work origin.y ~= 0.495 so work pa.y ~= -0.495 (ulp ~= 5.55e-17), while d * s = 2e-17
            //     rounds pa + b1 == pa + b2 bit-for-bit in binary64. emit_edge_wedge must fall back to the
            //     single-vertex bevel apex (d * MiterLimit) * u instead of silently dropping the edge wedge.
            double cosB = (1.0 - 2e-6) / ml;
            double halfTanB = cosB / Math.Sqrt(1.0 - cosB * cosB);
            DMesh3 prismB = MakeSharpPrism(halfTanB);
            DMesh3 yShiftBox = Box(new Vector3d(0.5, 0.5, 0.0), new Vector3d(1.0, 0.99, 1.0));
            var bmap = new Dictionary<int, int>();
            foreach (int vid in yShiftBox.VertexIndices()) bmap[vid] = prismB.AppendVertex(yShiftBox.GetVertex(vid));
            foreach (int tid in yShiftBox.TriangleIndices()) {
                Index3i t = yShiftBox.GetTriangle(tid);
                prismB.AppendTriangle(bmap[t.a], bmap[t.b], bmap[t.c]);
            }
            double dB = 1e-11;
            // Exact boolean (SafeRounding = false) verifies emit_edge_wedge's bevel-collapse fallback directly
            // (SafeRounding = true caps rounding drift to 0.05*dB = 5e-13 and refuses to distort the surface).
            var opB = new MeshMiteredOffset {
                Mesh = prismB,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = dB,
                MiterLimit = ml,
                SafeRounding = false
            };
            Assert.True(opB.Compute(), "tiny-d bevel collapse fallback: " + opB.Error);
            // Check specifically at the mid-edge slice z = 0.5 (away from the z = 0 / z = 1 corner polyhedra):
            // if emit_edge_wedge dropped the edge wedge on pa + b1 == pa + b2 collapse, min.x at z = 0.5 stops at ~-dB = -1e-11
            // instead of reaching -ml * dB = -1e-7.
            double minMidX = double.PositiveInfinity;
            foreach (int eid in opB.Result.EdgeIndices()) {
                Index2i ev = opB.Result.GetEdgeV(eid);
                Vector3d p0 = opB.Result.GetVertex(ev.a), p1 = opB.Result.GetVertex(ev.b);
                if ((p0.z <= 0.5 && p1.z >= 0.5) || (p1.z <= 0.5 && p0.z >= 0.5)) {
                    double dz = p1.z - p0.z;
                    Vector3d mid = Math.Abs(dz) > 1e-12 ? p0 + ((0.5 - p0.z) / dz) * (p1 - p0) : 0.5 * (p0 + p1);
                    minMidX = Math.Min(minMidX, mid.x);
                }
            }
            Assert.True(minMidX < -0.5 * ml * dB,
                $"edge wedge was dropped on bevel collapse at z=0.5: min x = {minMidX:E3}, expected ~= {-ml * dB:E3}");
        }

        [Fact]
        public void ClosedSliverShellSharingNonManifoldEdge_Rejected_WhileCancelingInvalidPair_Accepted()
        {
            // 1. A closed degenerate sliver tetrahedron sharing an entire non-manifold edge (1,0,0)-(1,1,0)
            //    with a valid unit cube must be rejected as InvalidInput (cannot silently drop the sliver shell).
            DMesh3 edgeSliver = Box(Vector3d.Zero, Vector3d.One);
            int sa = edgeSliver.AppendVertex(new Vector3d(1.0, 0.0, 0.0));
            int sb = edgeSliver.AppendVertex(new Vector3d(1.0, 1.0, 0.0));
            int sc = edgeSliver.AppendVertex(new Vector3d(1.0 + 1e-13, 0.5, 0.0));
            int sd = edgeSliver.AppendVertex(new Vector3d(1.0 + 1e-13, 0.5, 1e-13));
            // Outwardly oriented closed tetrahedron (all 4 faces have aspect ratio < 1e-12 -> invalid)
            edgeSliver.AppendTriangle(sa, sb, sc);
            edgeSliver.AppendTriangle(sa, sd, sb);
            edgeSliver.AppendTriangle(sb, sd, sc);
            edgeSliver.AppendTriangle(sa, sc, sd);

            var rejectOp = new MeshMiteredOffset {
                Mesh = edgeSliver,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = 0.1
            };
            Assert.False(rejectOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, rejectOp.Status);

            // 2. Exact opposite-winding canceling invalid triangle pair on identical vertices is still accepted cleanly.
            DMesh3 canceledPair = Box(Vector3d.Zero, Vector3d.One);
            int p0 = canceledPair.AppendVertex(new Vector3d(0.0, 0.0, 0.0));
            int p1 = canceledPair.AppendVertex(new Vector3d(0.5, 0.0, 0.0));
            int p2 = canceledPair.AppendVertex(new Vector3d(1.0, 0.0, 0.0));
            canceledPair.AppendTriangle(p0, p1, p2);
            canceledPair.AppendTriangle(p0, p2, p1);

            var acceptOp = new MeshMiteredOffset {
                Mesh = canceledPair,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = 0.1
            };
            Assert.True(acceptOp.Compute(), acceptOp.Error);
            AssertClean(acceptOp.Result, "canceled invalid pair");
            Assert.Equal(Math.Pow(1.2, 3), Volume(acceptOp.Result), 6);
        }

        [Fact]
        public void ExtremeWorldShift_NonOriginShiftedSolid_PreservesCleanSurfaceAndTinyOrthogonalCoordinate()
        {
            // 1. Exercise origin != Vector3d.Zero combined with extreme_world_shift != 0 (both +500 and -500)
            //    and verify surface, exact bounds, and volume match the unit-scale origin reference after mapping back.
            var originOp = new MeshMiteredOffset {
                Mesh = Box(Vector3d.Zero, Vector3d.One),
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = 0.25
            };
            Assert.True(originOp.Compute(), originOp.Error);
            AssertClean(originOp.Result, "origin reference box");

            foreach (int shiftExp in new[] { 500, -500 }) {
                double shift = ExactPoint3.ScaleB(1.0, shiftExp);
                double size = ExactPoint3.ScaleB(1.0, shiftExp - 20);
                double d = ExactPoint3.ScaleB(1.0, shiftExp - 22);
                Vector3d originShift = new Vector3d(shift, shift, shift);

                DMesh3 shiftedBox = Box(originShift, originShift + new Vector3d(size, size, size));
                var op = new MeshMiteredOffset {
                    Mesh = shiftedBox,
                    Mode = MeshMiteredOffset.OffsetModes.Outward,
                    Distance = d
                };
                Assert.True(op.Compute(), $"shiftExp={shiftExp}: {op.Error}");
                Assert.True(op.RoundingClean, $"shiftExp={shiftExp}: RoundingClean");
                Assert.True(op.Result.TriangleCount > 0);
                foreach (int vid in op.Result.VertexIndices()) {
                    Vector3d p = op.Result.GetVertex(vid);
                    Assert.True(MathUtil.IsFinite(p.x) && MathUtil.IsFinite(p.y) && MathUtil.IsFinite(p.z));
                }
                var b = op.Result.CachedBounds;
                double expectedMin = shift - d;
                double expectedMax = shift + size + d;
                Assert.Equal(expectedMin, b.Min.x);
                Assert.Equal(expectedMax, b.Max.x);
                Assert.Equal(expectedMin, b.Min.y);
                Assert.Equal(expectedMax, b.Max.y);
                Assert.Equal(expectedMin, b.Min.z);
                Assert.Equal(expectedMax, b.Max.z);

                DMesh3 norm = new DMesh3(op.Result);
                foreach (int vid in norm.VertexIndices()) {
                    Vector3d p = norm.GetVertex(vid) - originShift;
                    norm.SetVertex(vid, new Vector3d(ExactPoint3.ScaleB(p.x, -(shiftExp - 20)),
                        ExactPoint3.ScaleB(p.y, -(shiftExp - 20)), ExactPoint3.ScaleB(p.z, -(shiftExp - 20))));
                }
                AssertClean(norm, $"normalized shiftExp={shiftExp}");
                Assert.Equal(Volume(originOp.Result), Volume(norm), 6);
                Assert.True(MaxSurfaceDistance(originOp.Result, norm) < 1e-8,
                    $"shiftExp={shiftExp}: surface drift {MaxSurfaceDistance(originOp.Result, norm):E3}");
            }

            // 2. Non-mutating checkMesh regression (fails when res is scaled in-place by -checkShift):
            //    Octahedron centered at (2^600, 0, 0) with radius r = 2^559, d = 2^558 (scale = 2^560, checkShift = 600),
            //    and equatorial y = (1 + 2^-30) * 2^-460. In work space y/scale = (1 + 2^-30) * 2^-1020 is strictly normal
            //    and unscales back to exact tinyY, whereas scaling res in-place by -600 shifts tinyY to 2^-1060 (subnormal
            //    with only 14 mantissa bits), permanently losing the 2^-30 bit.
            double shiftX = ExactPoint3.ScaleB(1.0, 600);
            double tinyY = ExactPoint3.ScaleB(1.0 + ExactPoint3.ScaleB(1.0, -30), -460);
            double r = ExactPoint3.ScaleB(1.0, 559);
            double dOct = ExactPoint3.ScaleB(1.0, 558);

            var oct = new DMesh3();
            int px = oct.AppendVertex(new Vector3d(shiftX + r, tinyY, 0.0));
            int nx = oct.AppendVertex(new Vector3d(shiftX - r, tinyY, 0.0));
            int py = oct.AppendVertex(new Vector3d(shiftX, r, 0.0));
            int ny = oct.AppendVertex(new Vector3d(shiftX, -r, 0.0));
            int pz = oct.AppendVertex(new Vector3d(shiftX, tinyY, r));
            int nz = oct.AppendVertex(new Vector3d(shiftX, tinyY, -r));
            oct.AppendTriangle(px, py, pz);
            oct.AppendTriangle(py, nx, pz);
            oct.AppendTriangle(nx, ny, pz);
            oct.AppendTriangle(ny, px, pz);
            oct.AppendTriangle(py, px, nz);
            oct.AppendTriangle(nx, py, nz);
            oct.AppendTriangle(ny, nx, nz);
            oct.AppendTriangle(px, ny, nz);

            var octOp = new MeshMiteredOffset {
                Mesh = oct,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = dOct
            };
            Assert.True(octOp.Compute(), "shifted octahedron: " + octOp.Error);
            Assert.True(octOp.RoundingClean);
            int exactTinyYCount = 0;
            foreach (int vid in octOp.Result.VertexIndices()) {
                Vector3d p = octOp.Result.GetVertex(vid);
                Assert.True(MathUtil.IsFinite(p.x) && MathUtil.IsFinite(p.y) && MathUtil.IsFinite(p.z));
                if (p.y == tinyY)
                    exactTinyYCount++;
            }
            Assert.True(exactTinyYCount >= 4,
                $"in-place checkShift mutated clean output mesh: expected >= 4 vertices with exact y={tinyY:R}, got {exactTinyYCount}");
        }

        static DMesh3 CombineMeshes(DMesh3 a, DMesh3 b)
        {
            var m = new DMesh3(a);
            var map = new Dictionary<int, int>(b.VertexCount);
            foreach (int vid in b.VertexIndices())
                map[vid] = m.AppendVertex(b.GetVertex(vid));
            foreach (int tid in b.TriangleIndices()) {
                Index3i t = b.GetTriangle(tid);
                m.AppendTriangle(map[t.a], map[t.b], map[t.c]);
            }
            return m;
        }

        static void VertexDistanceRange(DMesh3 result, DMesh3 input, out double minDist, out double maxDist)
        {
            minDist = double.PositiveInfinity;
            maxDist = 0.0;
            foreach (int vid in result.VertexIndices()) {
                Vector3d v = result.GetVertex(vid);
                double dist = double.PositiveInfinity;
                foreach (int tid in input.TriangleIndices()) {
                    Vector3d a = Vector3d.Zero, b = Vector3d.Zero, c = Vector3d.Zero;
                    input.GetTriVertices(tid, ref a, ref b, ref c);
                    var tri = new Triangle3d(a, b, c);
                    DistPoint3Triangle3.DistanceSqr(ref v, ref tri, out Vector3d cp, out _);
                    double d = (v - cp).Length;
                    if (d < dist) dist = d;
                }
                if (dist < minDist) minDist = dist;
                if (dist > maxDist) maxDist = dist;
            }
        }

        [Fact]
        public void Inward_SelfOverlappingAndNestedSameOrientation_ResolvesBeforeInset()
        {
            // B1 (a): Two overlapping unit cubes in one soup, Inward d=0.1.
            // Must resolve via self-union first -> 1 component, exact union-then-inset volume (~0.997, not 0.923).
            DMesh3 cubeA = Box(Vector3d.Zero, Vector3d.One);
            DMesh3 cubeB = Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 1.5));
            DMesh3 overlapSoup = CombineMeshes(cubeA, cubeB);

            var unionRef = new ExactMeshBoolean(cubeA, cubeB, ExactMeshBoolean.Operations.Union) { StrictRounding = true };
            Assert.True(unionRef.Compute(), unionRef.Error);
            var insetRef = new MeshMiteredOffset { Mesh = unionRef.Result, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1 };
            Assert.True(insetRef.Compute(), insetRef.Error);
            AssertClean(insetRef.Result, "union-then-inset reference");

            var opOverlap = new MeshMiteredOffset { Mesh = overlapSoup, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1 };
            Assert.True(opOverlap.Compute(), opOverlap.Error);
            Assert.True(opOverlap.RoundingClean);
            AssertClean(opOverlap.Result, "overlapping cubes inward");
            var ccOverlap = new MeshConnectedComponents(opOverlap.Result);
            ccOverlap.FindConnectedT();
            Assert.Equal(1, ccOverlap.Count);
            Assert.Equal(Volume(insetRef.Result), Volume(opOverlap.Result), 5);
            Assert.True(MaxSurfaceDistance(insetRef.Result, opOverlap.Result) < 1e-6);

            // B1 (b): Positively oriented [1,2]^3 cube nested inside [0,3]^3 cube, Inward d=0.1.
            // Must resolve to outer cube -> 1 component, volume 2.8^3 = 21.952 (no hidden cavity).
            DMesh3 outer3 = Box(Vector3d.Zero, new Vector3d(3, 3, 3));
            DMesh3 innerPos = Box(new Vector3d(1, 1, 1), new Vector3d(2, 2, 2));
            DMesh3 nestedPos = CombineMeshes(outer3, innerPos);

            var opNested = new MeshMiteredOffset { Mesh = nestedPos, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1 };
            Assert.True(opNested.Compute(), opNested.Error);
            Assert.True(opNested.RoundingClean);
            AssertClean(opNested.Result, "nested same-orientation cubes inward");
            var ccNested = new MeshConnectedComponents(opNested.Result);
            ccNested.FindConnectedT();
            Assert.Equal(1, ccNested.Count);
            Assert.Equal(2.8 * 2.8 * 2.8, Volume(opNested.Result), 5);

            // B1 (c): Legitimate hollow cube (inner shell reversed = cavity) must still preserve the cavity.
            DMesh3 innerNeg = Box(new Vector3d(1, 1, 1), new Vector3d(2, 2, 2));
            innerNeg.ReverseOrientation();
            DMesh3 hollow = CombineMeshes(outer3, innerNeg);
            var opHollow = new MeshMiteredOffset { Mesh = hollow, Mode = MeshMiteredOffset.OffsetModes.Inward, Distance = 0.1 };
            Assert.True(opHollow.Compute(), opHollow.Error);
            AssertClean(opHollow.Result, "legitimate hollow cube inward");
            var ccHollow = new MeshConnectedComponents(opHollow.Result);
            ccHollow.FindConnectedT();
            Assert.Equal(2, ccHollow.Count);
            Assert.Equal(2.8 * 2.8 * 2.8 - 1.2 * 1.2 * 1.2, Volume(opHollow.Result), 5);
        }

        static DMesh3 MakeIcosahedron()
        {
            double phi = (1.0 + Math.Sqrt(5.0)) * 0.5;
            Vector3d[] v = {
                new Vector3d(-1,  phi, 0), new Vector3d( 1,  phi, 0), new Vector3d(-1, -phi, 0), new Vector3d( 1, -phi, 0),
                new Vector3d(0, -1,  phi), new Vector3d(0,  1,  phi), new Vector3d(0, -1, -phi), new Vector3d(0,  1, -phi),
                new Vector3d( phi, 0, -1), new Vector3d( phi, 0,  1), new Vector3d(-phi, 0, -1), new Vector3d(-phi, 0,  1)
            };
            int[,] f = {
                {0,11,5},{0,5,1},{0,1,7},{0,7,10},{0,10,11},
                {1,5,9},{5,11,4},{11,10,2},{10,7,6},{7,1,8},
                {3,9,4},{3,4,2},{3,2,6},{3,6,8},{3,8,9},
                {4,9,5},{2,4,11},{6,2,10},{8,6,7},{9,8,1}
            };
            var m = new DMesh3();
            for (int i = 0; i < v.Length; ++i) m.AppendVertex(v[i].Normalized);
            for (int i = 0; i < f.GetLength(0); ++i) m.AppendTriangle(f[i, 0], f[i, 1], f[i, 2]);
            return m;
        }

        [Fact]
        public void SmallDistance_RotatedCube_NeverExceedsOffsetDistanceBound()
        {
            // B2 + M2: At tiny d, SafeRounding's displacement bound is tied to d and post-verification
            // rejects any vertex outside [0.90*d, MiterLimit*sqrt(3)*1.05*d].
            Quaterniond rot1 = Quaterniond.AxisAngleD(new Vector3d(1, 2, 3).Normalized, 37.0);
            DMesh3 rotCube = Box(Vector3d.Zero, Vector3d.One);
            MeshTransforms.Rotate(rotCube, Vector3d.Zero, rot1);

            // 1. Rotated unit cube at d = 1e-11:
            //    SafeRounding = true fails closed (kills M2: StrictRounding = SafeRounding must reject unclean tiny-d rounding);
            //    SafeRounding = false succeeds cleanly within exact miter bound [0.90*d, sqrt(3)*1.06*d].
            double dTiny = 1e-11;
            var opTinySafe = new MeshMiteredOffset { Mesh = rotCube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = dTiny, SafeRounding = true };
            Assert.False(opTinySafe.Compute(), "expected strict SafeRounding to refuse d=1e-11 on rotated cube rather than spiking");
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, opTinySafe.Status);
            Assert.False(opTinySafe.RoundingClean);
            Assert.Null(opTinySafe.Result);

            var opTinyExact = new MeshMiteredOffset { Mesh = rotCube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = dTiny, SafeRounding = false };
            Assert.True(opTinyExact.Compute(), opTinyExact.Error);
            VertexDistanceRange(opTinyExact.Result, rotCube, out double minExact, out double maxExact);
            Assert.True(minExact >= 0.89 * dTiny, $"exact minD={minExact:E3}");
            Assert.True(maxExact <= Math.Sqrt(3.0) * 1.06 * dTiny, $"exact maxD={maxExact:E3}");

            // 2. Rotated unit cube at d = 1e-7: must either fail closed or stay within bound (never spike);
            //    at d = 1e-4 (above sqrt(1e-12) corner-facet area floor): SafeRounding = true succeeds cleanly within [0.90*d, sqrt(3)*1.06*d].
            double dMid = 1e-7;
            var opMid = new MeshMiteredOffset { Mesh = rotCube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = dMid, SafeRounding = true };
            if (opMid.Compute()) {
                Assert.True(opMid.RoundingClean);
                AssertClean(opMid.Result, "rotated cube d=1e-7");
                VertexDistanceRange(opMid.Result, rotCube, out double minMid, out double maxMid);
                Assert.True(minMid >= 0.89 * dMid, $"d=1e-7 minD={minMid:E3}");
                Assert.True(maxMid <= 4.0 * Math.Sqrt(3.0) * 1.06 * dMid, $"d=1e-7 maxD={maxMid:E3}");
            } else {
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, opMid.Status);
                Assert.False(opMid.RoundingClean);
                Assert.Null(opMid.Result);
            }

            double dClean = 1e-4;
            var opClean = new MeshMiteredOffset { Mesh = rotCube, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = dClean, SafeRounding = true };
            Assert.True(opClean.Compute(), opClean.Error);
            Assert.True(opClean.RoundingClean);
            AssertClean(opClean.Result, "rotated cube d=1e-4");
            VertexDistanceRange(opClean.Result, rotCube, out double minClean, out double maxClean);
            Assert.True(minClean >= 0.89 * dClean, $"d=1e-4 minD={minClean:E3}");
            Assert.True(maxClean <= Math.Sqrt(3.0) * 1.06 * dClean, $"d=1e-4 maxD={maxClean:E3}");
        }

        [Fact]
        public void SmallDistance_RotatedIcosahedron_NeverSpikesOnOutwardOrDoubleSided()
        {
            // B2: Rotated closed curved polyhedron (20-tri icosahedron) at d = 2e-9 (Outward) and d = 2e-7 (DoubleSided):
            // must never return Success with rounding spikes beyond MiterLimit*sqrt(3)*1.05*d.
            Quaterniond rot = Quaterniond.AxisAngleD(new Vector3d(1, 2, 3).Normalized, 37.0);
            DMesh3 ico = MakeIcosahedron();
            MeshTransforms.Rotate(ico, Vector3d.Zero, rot);

            double dOut = 2e-9;
            var opOut = new MeshMiteredOffset { Mesh = ico, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = dOut, SafeRounding = true };
            if (opOut.Compute()) {
                Assert.True(opOut.RoundingClean);
                AssertClean(opOut.Result, "rotated icosahedron Outward d=2e-9");
                VertexDistanceRange(opOut.Result, ico, out double mn, out double mx);
                Assert.True(mn >= 0.89 * dOut, $"Outward minD={mn:E3}");
                Assert.True(mx <= 4.0 * Math.Sqrt(3.0) * 1.06 * dOut, $"Outward maxD={mx:E3}");
            } else {
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, opOut.Status);
                Assert.False(opOut.RoundingClean);
                Assert.Null(opOut.Result);
            }

            double dDs = 2e-7;
            var opDs = new MeshMiteredOffset { Mesh = ico, Mode = MeshMiteredOffset.OffsetModes.DoubleSided, Distance = dDs, SafeRounding = true };
            if (opDs.Compute()) {
                Assert.True(opDs.RoundingClean);
                AssertClean(opDs.Result, "rotated icosahedron DoubleSided d=2e-7");
                VertexDistanceRange(opDs.Result, ico, out double mn, out double mx);
                Assert.True(mn >= 0.89 * dDs, $"DoubleSided minD={mn:E3}");
                Assert.True(mx <= 4.0 * Math.Sqrt(3.0) * 1.06 * dDs, $"DoubleSided maxD={mx:E3}");
            } else {
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, opDs.Status);
                Assert.False(opDs.RoundingClean);
                Assert.Null(opDs.Result);
            }
        }

        [Fact]
        public void DoubleSided_SliverTriangleSharingEdge_RefusedWithInvalidInput()
        {
            // B3: Unit square split as (A,B,P), (B,C,P), (A,P,C), (A,C,D) with P = (0.5, 0.5 - eps, 0).
            static DMesh3 MakeSliverSquare(double eps)
            {
                var m = new DMesh3();
                int a = m.AppendVertex(new Vector3d(0, 0, 0));
                int b = m.AppendVertex(new Vector3d(1, 0, 0));
                int c = m.AppendVertex(new Vector3d(1, 1, 0));
                int d = m.AppendVertex(new Vector3d(0, 1, 0));
                int p = m.AppendVertex(new Vector3d(0.5, 0.5 - eps, 0));
                m.AppendTriangle(a, b, p);
                m.AppendTriangle(b, c, p);
                m.AppendTriangle(a, p, c);
                m.AppendTriangle(a, c, d);
                return m;
            }

            // For eps in {1e-14, 1e-13, 1e-12}, (A,P,C) is a sliver sharing edges with valid faces -> must refuse with InvalidInput.
            foreach (double eps in new[] { 1e-14, 1e-13, 1e-12 }) {
                var op = new MeshMiteredOffset {
                    Mesh = MakeSliverSquare(eps),
                    Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                    Distance = 0.05
                };
                Assert.False(op.Compute(), $"expected InvalidInput for eps={eps:E1}");
                Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, op.Status);
                Assert.Null(op.Result);
            }

            // For eps = 1e-11, all 4 triangles are valid -> clean 1-component thickened plate, exact winding 1 at center.
            var opValid = new MeshMiteredOffset {
                Mesh = MakeSliverSquare(1e-11),
                Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                Distance = 0.05
            };
            Assert.True(opValid.Compute(), opValid.Error);
            AssertClean(opValid.Result, "sliver square eps=1e-11");
            var cc = new MeshConnectedComponents(opValid.Result);
            cc.FindConnectedT();
            Assert.Equal(1, cc.Count);
            Assert.Equal(0.1, Volume(opValid.Result), 6);
            var tree = new DMeshAABBTree3(opValid.Result, autoBuild: true);
            Assert.Equal(1.0, tree.WindingNumber(new Vector3d(0.5, 0.5, 0.0)), 6);
        }

        [Fact]
        public void IsPureContactsOnly_RespectsCrossingsAndPairCap()
        {
            // Two cubes sharing only the vertical edge x=1, y=1, z in [0,1] -> pure contacts (no crossings).
            DMesh3 c1 = Box(Vector3d.Zero, Vector3d.One);
            DMesh3 c2 = Box(new Vector3d(1, 1, 0), new Vector3d(2, 2, 1));
            DMesh3 pureContacts = CombineMeshes(c1, c2);
            string pureReason = MeshRobustRepair.NotCleanReason(pureContacts, checkSelfIntersections: true);
            Assert.Equal("self-intersections", pureReason);
            Assert.True(MeshMiteredOffset.is_pure_contacts_only(pureContacts, pureReason));

            // S2 cap: when pairCap is below the mesh's self-intersection pair count, must return false (refuse without uncapped scan).
            Assert.False(MeshMiteredOffset.is_pure_contacts_only(pureContacts, pureReason, pairCap: 1));

            // M1: adding a third cube that genuinely crosses c1 produces both contacts AND real crossings -> must return false.
            DMesh3 crossingBox = Box(new Vector3d(0.25, 0.25, -0.5), new Vector3d(0.75, 0.75, 0.5));
            DMesh3 mixed = CombineMeshes(pureContacts, crossingBox);
            string mixedReason = MeshRobustRepair.NotCleanReason(mixed, checkSelfIntersections: true);
            Assert.Equal("self-intersections", mixedReason);
            Assert.False(MeshMiteredOffset.is_pure_contacts_only(mixed, mixedReason));

            // Non-self-intersection reason or open mesh must also return false.
            Assert.False(MeshMiteredOffset.is_pure_contacts_only(pureContacts, "degenerate triangles"));
            Assert.False(MeshMiteredOffset.is_pure_contacts_only(pureContacts, ""));
            Assert.False(MeshMiteredOffset.is_pure_contacts_only(OpenFlatPlate(0, 1, 0, 1, 0), "self-intersections"));
        }

        [Fact]
        public void MinRelativeDistance_And_UtmFalseContactRepair_Enforced()
        {
            // M5: Unit cube [0,1]^3 has extent = 1 and 1024 * ulp(1) = 2^-42 ~= 2.27e-13.
            // d = 5e-13 is strictly above the world-ulp floor but strictly below MinRelativeDistance (1e-12) * extent.
            DMesh3 unitCube = Box(Vector3d.Zero, Vector3d.One);
            var opBelowMinRel = new MeshMiteredOffset {
                Mesh = unitCube,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = 5e-13
            };
            Assert.False(opBelowMinRel.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidParameters, opBelowMinRel.Status);
            Assert.Contains("working scale", opBelowMinRel.Error, StringComparison.OrdinalIgnoreCase);

            // M7: Far-shifted UTM pair of cubes whose offset edges are separated by 0.25 * ulp(1e7) in work space
            // (distinct prePointIds, zero contacts) and collapse onto the same double after unscaling (hasNewFalseContact = true).
            // World-coordinate repair must either separate the false contact cleanly (Contacts == 0) or fail closed;
            // it must never return Success with a false contact.
            double utm = 1e7;
            double ulpUtm = ExactPoint3.ScaleB(1.0, -29); // ulp(1e7) = 2^23 * 2^-52 = 2^-29
            Vector3d originShift = new Vector3d(utm, utm, 0.0);
            DMesh3 utmPair = CombineMeshes(
                Box(originShift, originShift + Vector3d.One),
                Box(originShift + new Vector3d(1.2, 1.2, 0.0), originShift + new Vector3d(2.2, 2.2, 1.0)));
            double dFalseContact = 0.1 - 0.25 * ulpUtm;
            var opUtm = new MeshMiteredOffset {
                Mesh = utmPair,
                Mode = MeshMiteredOffset.OffsetModes.Outward,
                Distance = dFalseContact,
                SafeRounding = true
            };
            if (opUtm.Compute()) {
                Assert.True(opUtm.RoundingClean);
                Assert.Equal(0, opUtm.Contacts);
                AssertClean(opUtm.Result, "UTM false contact separated");
            } else {
                Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, opUtm.Status);
                Assert.False(opUtm.RoundingClean);
                Assert.Null(opUtm.Result);
            }
        }

        [Fact]
        public void NegativeWindingRegions_And_OutwardSelfOverlap_And_DisjointDoubleSidedSliver()
        {
            // 1. Overlapping reversed shell whose smallest corner sits inside the positive cube
            //    (protruding region has winding -1, InsideOutCellsOfInput[0] == 0): MUST return InsideOut, never Success.
            DMesh3 bigCube = Box(Vector3d.Zero, new Vector3d(5, 5, 5));
            DMesh3 revOverlap = Box(new Vector3d(1, 1, 1), new Vector3d(6, 2, 2));
            revOverlap.ReverseOrientation();
            DMesh3 negOverlapMesh = CombineMeshes(bigCube, revOverlap);
            foreach (var mode in new[] { MeshMiteredOffset.OffsetModes.Inward, MeshMiteredOffset.OffsetModes.Outward }) {
                var op = new MeshMiteredOffset { Mesh = negOverlapMesh, Mode = mode, Distance = 0.1 };
                Assert.False(op.Compute(), $"expected InsideOut for overlapping reversed shell ({mode})");
                Assert.Equal(MeshMiteredOffset.OffsetStatus.InsideOut, op.Status);
                Assert.Null(op.Result);
            }

            // 2. Two identical reversed cubes next to a larger positive cube (winding == -2, even parity so InsideOutCellsOfInput[0] == 0):
            //    MUST return InsideOut, never silently delete the inside-out cubes.
            DMesh3 revA = Box(new Vector3d(10, 10, 10), new Vector3d(11, 11, 11));
            revA.ReverseOrientation();
            DMesh3 revB = Box(new Vector3d(10, 10, 10), new Vector3d(11, 11, 11));
            revB.ReverseOrientation();
            DMesh3 doubleRevMesh = CombineMeshes(CombineMeshes(bigCube, revA), revB);
            foreach (var mode in new[] { MeshMiteredOffset.OffsetModes.Inward, MeshMiteredOffset.OffsetModes.Outward }) {
                var op = new MeshMiteredOffset { Mesh = doubleRevMesh, Mode = mode, Distance = 0.1 };
                Assert.False(op.Compute(), $"expected InsideOut for doubly-overlapping reversed shells ({mode})");
                Assert.Equal(MeshMiteredOffset.OffsetStatus.InsideOut, op.Status);
                Assert.Null(op.Result);
            }

            // 3. Outward self-overlap (two overlapping cubes [0,1]^3 + [0.5,1.5]^3): resolves via self-union and matches union-then-offset.
            DMesh3 cA = Box(Vector3d.Zero, Vector3d.One);
            DMesh3 cB = Box(new Vector3d(0.5, 0.5, 0.5), new Vector3d(1.5, 1.5, 1.5));
            DMesh3 overlapOut = CombineMeshes(cA, cB);
            var unionRef = new ExactMeshBoolean(cA, cB, ExactMeshBoolean.Operations.Union) { StrictRounding = true };
            Assert.True(unionRef.Compute(), unionRef.Error);
            var offRef = new MeshMiteredOffset { Mesh = unionRef.Result, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.True(offRef.Compute(), offRef.Error);
            var opOut = new MeshMiteredOffset { Mesh = overlapOut, Mode = MeshMiteredOffset.OffsetModes.Outward, Distance = 0.1 };
            Assert.True(opOut.Compute(), opOut.Error);
            Assert.True(opOut.RoundingClean);
            AssertClean(opOut.Result, "outward overlapping cubes");
            Assert.Equal(Volume(offRef.Result), Volume(opOut.Result), 5);

            // 4. DoubleSided mode with a disconnected sliver strip [2,3] x [0,1e-13] x {0} beside a valid flat plate:
            //    must refuse with InvalidInput rather than silently dropping the sliver component.
            DMesh3 plateWithDisjointSliver = OpenFlatPlate(0, 1, 0, 1, 0);
            int s0 = plateWithDisjointSliver.AppendVertex(new Vector3d(2.0, 0.0, 0.0));
            int s1 = plateWithDisjointSliver.AppendVertex(new Vector3d(3.0, 0.0, 0.0));
            int s2 = plateWithDisjointSliver.AppendVertex(new Vector3d(2.5, 1e-13, 0.0));
            plateWithDisjointSliver.AppendTriangle(s0, s1, s2);
            var disjointSliverOp = new MeshMiteredOffset {
                Mesh = plateWithDisjointSliver,
                Mode = MeshMiteredOffset.OffsetModes.DoubleSided,
                Distance = 0.05
            };
            Assert.False(disjointSliverOp.Compute());
            Assert.Equal(MeshMiteredOffset.OffsetStatus.InvalidInput, disjointSliverOp.Status);
            Assert.Null(disjointSliverOp.Result);
        }

        [Fact]
        public void VerifyResultDistances_RimExemption_MatchesBruteForceSegmentDistance()
        {
            // The DoubleSided rim exemption asks the boundary-edge BVH for the nearest rim edge (mutation shard
            // mitered-offset-3: the box distance, the split and the pruning of SegmentBvh). Each query is one result
            // vertex lying on the input (distance 0 < 0.9 d), so it passes exactly when the nearest of 65 boundary edges
            // in general 3D position (a random walk, plus one zero-length edge) is within 1.1 d; the expected answer is
            // the brute-force minimum over all edges.
            var rnd = new Random(20261129);
            double d = 0.1, rim = 1.1 * d;
            var segs = new List<(Vector3d a, Vector3d b)>();
            Vector3d cur = Vector3d.Zero;
            Vector3d rdir() => new Vector3d(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1);
            for (int i = 0; i < 64; ++i) {
                Vector3d next = cur + 0.35 * rdir();
                segs.Add((cur, next));
                cur = next;
            }
            segs.Add((new Vector3d(2, -1, 0.5), new Vector3d(2, -1, 0.5)));
            double segDist(Vector3d a, Vector3d b, Vector3d q)
            {
                Vector3d ab = b - a;
                double l2 = ab.LengthSquared;
                double s = l2 > 0 ? MathUtil.Clamp((q - a).Dot(ab) / l2, 0, 1) : 0;
                return (q - (a + s * ab)).Length;
            }
            int accepted = 0, rejected = 0;
            for (int k = 0; k < 400; ++k) {
                var (a, b) = segs[k % segs.Count];
                Vector3d dir = rdir();
                if (dir.Length < 1e-3) continue;
                Vector3d q = Vector3d.Lerp(a, b, rnd.NextDouble()) + (rnd.NextDouble() * 2.5 * d) * dir.Normalized;
                double best = double.MaxValue;
                foreach (var s in segs) best = Math.Min(best, segDist(s.a, s.b, q));
                if (Math.Abs(best - rim) < 1e-3 * d) continue;
                var input = new DMesh3();
                input.AppendTriangle(input.AppendVertex(q), input.AppendVertex(q + new Vector3d(1e-3, 0, 0)), input.AppendVertex(q + new Vector3d(0, 1e-3, 0)));
                var res = new DMesh3();
                res.AppendVertex(q);
                bool ok = MeshMiteredOffset.verify_result_distances_core(res, input, segs, d, MeshMiteredOffset.OffsetModes.DoubleSided, 4.0,
                    CancellationToken.None, out var st, out var msg);
                Assert.True(ok == (best <= rim), $"query {k} at {q}: nearest rim edge {best / d:G6} d, accepted {ok} ({msg})");
                if (ok) accepted++; else { rejected++; Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, st); }
            }
            Assert.True(accepted > 100 && rejected > 100, accepted + " accepted, " + rejected + " rejected");
        }

        [Fact]
        public void SplitClosedAndOpenComponents_WeldsSoups_AndRoutesDegenerateTrianglesToTheOpenPart()
        {
            // (mutation shard mitered-offset-3: the split was only reached through SolidBooleanPipeline)
            static void appendSoup(DMesh3 dst, DMesh3 src, Vector3d shift)
            {
                foreach (int tid in src.TriangleIndices()) {
                    Index3i f = src.GetTriangle(tid);
                    dst.AppendTriangle(dst.AppendVertex(src.GetVertex(f.a) + shift), dst.AppendVertex(src.GetVertex(f.b) + shift),
                        dst.AppendVertex(src.GetVertex(f.c) + shift));
                }
            }
            var input = new DMesh3();
            appendSoup(input, Box(Vector3d.Zero, Vector3d.One), Vector3d.Zero);                        // closed, unwelded
            appendSoup(input, Box(Vector3d.Zero, Vector3d.One), new Vector3d(3, 0, 0));                // a second closed body
            appendSoup(input, OpenFlatPlate(0, 1, 0, 1, 0), new Vector3d(0, 3, 0));                     // open sheet
            input.AppendTriangle(input.AppendVertex(new Vector3d(5, 5, 5)), input.AppendVertex(new Vector3d(5, 5, 5)), input.AppendVertex(new Vector3d(6, 5, 5)));
            input.AppendTriangle(input.AppendVertex(new Vector3d(7, 5, 5)), input.AppendVertex(new Vector3d(8, 5, 5)), input.AppendVertex(new Vector3d(8, 6, 5)));
            input.AppendTriangle(input.AppendVertex(new Vector3d(9, 5, 5)), input.AppendVertex(new Vector3d(10, 5, 5)), input.AppendVertex(new Vector3d(10, 5, 5)));
            int plateTris = OpenFlatPlate(0, 1, 0, 1, 0).TriangleCount;

            MeshMiteredOffset.SplitClosedAndOpenComponents(input, out DMesh3 closedPart, out DMesh3 openPart);
            Assert.Equal(24, closedPart.TriangleCount);
            Assert.True(ExactMeshBoolean.IsWindingClosed(closedPart));
            Assert.Equal(2.0, Volume(closedPart), 12);
            // the open sheet, the free triangle and the two degenerate ones (kept as they are)
            Assert.Equal(plateTris + 3, openPart.TriangleCount);
            Assert.False(ExactMeshBoolean.IsWindingClosed(openPart));
            AxisAlignedBox3d ob = openPart.CachedBounds;
            Assert.Equal(0, ob.Min.x);
            Assert.Equal(10, ob.Max.x);
            Assert.Equal(3, ob.Min.y);

            // a non-finite triangle goes to the open part as well, and does not touch the closed part
            var bad = new DMesh3(input);
            bad.AppendTriangle(bad.AppendVertex(new Vector3d(double.NaN, 0, 0)), bad.AppendVertex(new Vector3d(1, 0, 0)), bad.AppendVertex(new Vector3d(0, 1, 0)));
            MeshMiteredOffset.SplitClosedAndOpenComponents(bad, out DMesh3 closed2, out DMesh3 open2);
            Assert.Equal(24, closed2.TriangleCount);
            Assert.Equal(plateTris + 4, open2.TriangleCount);

            MeshMiteredOffset.SplitClosedAndOpenComponents(null, out DMesh3 cn, out DMesh3 on);
            Assert.Equal(0, cn.TriangleCount + on.TriangleCount);

            DMesh3 all = MeshMiteredOffset.CombinePreservingAll(closedPart, openPart);
            Assert.Equal(closedPart.TriangleCount + openPart.TriangleCount, all.TriangleCount);
            Assert.Equal(closedPart.TriangleCount, MeshMiteredOffset.CombinePreservingAll(closedPart, null).TriangleCount);
            Assert.Equal(openPart.TriangleCount, MeshMiteredOffset.CombinePreservingAll(new DMesh3(), openPart).TriangleCount);
        }

        [Fact]
        public void VerifyResultDistancesOracle_ChecksUpperLowerRimAndNonFiniteBounds()
        {
            // Direct oracle boundary & mutant-kill tests for verify_result_distances_core + SegmentBvh (>8 edges splitting).
            DMesh3 cube = Box(Vector3d.Zero, Vector3d.One);
            double d = 0.1;
            double ml = 4.0;
            double maxBound = ml * Math.Sqrt(3.0) * 1.05 * d; // ~0.7275

            // 1. Valid offset cube [-0.1, 1.1]^3 passes Outward check.
            DMesh3 goodOut = Box(new Vector3d(-d, -d, -d), new Vector3d(1 + d, 1 + d, 1 + d));
            Assert.True(MeshMiteredOffset.verify_result_distances_core(
                goodOut, cube, null, d, MeshMiteredOffset.OffsetModes.Outward, ml, CancellationToken.None, out var st, out var msg), msg);

            // 2. Vertex just ABOVE upper bound (maxBound + 0.01) is rejected as Failed.
            DMesh3 tooFar = new DMesh3(goodOut);
            tooFar.SetVertex(0, new Vector3d(-(maxBound + 0.01), 0.5, 0.5));
            Assert.False(MeshMiteredOffset.verify_result_distances_core(
                tooFar, cube, null, d, MeshMiteredOffset.OffsetModes.Outward, ml, CancellationToken.None, out st, out msg));
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, st);
            Assert.Contains("exceeds", msg);
            // the message gives the distance in units of d: (maxBound + 0.01) / 0.1
            Assert.Contains(((maxBound + 0.01) / d).ToString("G4", System.Globalization.CultureInfo.InvariantCulture) + "*d", msg);
            // just inside the upper bound is accepted
            DMesh3 nearFar = new DMesh3(goodOut);
            nearFar.SetVertex(0, new Vector3d(-0.99 * maxBound, 0.5, 0.5));
            Assert.True(MeshMiteredOffset.verify_result_distances_core(
                nearFar, cube, null, d, MeshMiteredOffset.OffsetModes.Outward, ml, CancellationToken.None, out st, out msg), msg);

            // 3. Vertex just BELOW lower bound (0.85 * d < 0.90 * d) is rejected as Failed.
            DMesh3 tooClose = new DMesh3(goodOut);
            tooClose.SetVertex(0, new Vector3d(-0.85 * d, 0.5, 0.5));
            Assert.False(MeshMiteredOffset.verify_result_distances_core(
                tooClose, cube, null, d, MeshMiteredOffset.OffsetModes.Outward, ml, CancellationToken.None, out st, out msg));
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, st);
            Assert.Contains("below", msg);
            Assert.Contains("(0.85*d)", msg);

            // 4. Non-finite vertex is rejected as Failed.
            DMesh3 nanRes = new DMesh3(goodOut);
            nanRes.SetVertex(0, new Vector3d(double.NaN, 0.5, 0.5));
            Assert.False(MeshMiteredOffset.verify_result_distances_core(
                nanRes, cube, null, d, MeshMiteredOffset.OffsetModes.Outward, ml, CancellationToken.None, out st, out msg));
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, st);
            Assert.Contains("non-finite", msg);

            // 5. DoubleSided rim exemption with 20 boundary edges (exercises SegmentBvh splitting past leaf threshold 8):
            //    - Rim vertex at (0, 0.5, 0) (dist 0 to plate, dist 0 to boundary edge) is ACCEPTED.
            //    - Interior vertex at (0.5, 0.5, 0.05) (dist 0.5*d < 0.9*d, dist 0.5 >> 1.1*d to rim) is REJECTED.
            DMesh3 plate = OpenFlatPlate(0, 1, 0, 1, 0);
            var bndSegs = new List<(Vector3d a, Vector3d b)>(20);
            for (int k = 0; k < 5; ++k) {
                double t0 = k / 5.0, t1 = (k + 1) / 5.0;
                bndSegs.Add((new Vector3d(t0, 0, 0), new Vector3d(t1, 0, 0)));
                bndSegs.Add((new Vector3d(1, t0, 0), new Vector3d(1, t1, 0)));
                bndSegs.Add((new Vector3d(1 - t0, 1, 0), new Vector3d(1 - t1, 1, 0)));
                bndSegs.Add((new Vector3d(0, 1 - t0, 0), new Vector3d(0, 1 - t1, 0)));
            }
            DMesh3 rimRes = new DMesh3();
            int rv0 = rimRes.AppendVertex(new Vector3d(0.0, 0.5, 0.0));
            int rv1 = rimRes.AppendVertex(new Vector3d(0.5, 0.5, d));
            int rv2 = rimRes.AppendVertex(new Vector3d(0.5, 0.5, -d));
            rimRes.AppendTriangle(rv0, rv1, rv2);
            Assert.True(MeshMiteredOffset.verify_result_distances_core(
                rimRes, plate, bndSegs, d, MeshMiteredOffset.OffsetModes.DoubleSided, ml, CancellationToken.None, out st, out msg), msg);

            DMesh3 interiorGapRes = new DMesh3(rimRes);
            interiorGapRes.SetVertex(rv0, new Vector3d(0.5, 0.5, 0.05)); // dist 0.5*d < 0.9*d, far from boundary rim
            Assert.False(MeshMiteredOffset.verify_result_distances_core(
                interiorGapRes, plate, bndSegs, d, MeshMiteredOffset.OffsetModes.DoubleSided, ml, CancellationToken.None, out st, out msg));
            Assert.Equal(MeshMiteredOffset.OffsetStatus.Failed, st);
            Assert.Contains("below", msg);
        }
    }
}
