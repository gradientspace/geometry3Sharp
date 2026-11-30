using System;
using System.Collections.Generic;
using System.Linq;
using g3;
using gs;
using Xunit;
using Xunit.Abstractions;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// #1882 (and the blob case of #1930): the solidify grid and the wrap's alpha are sized from the box of all triangles, so where the parts of a
    /// scene lie far apart a small part could be replaced by a blob or a speck with Apply() true and an empty ResultReason. Such a result is now
    /// refused per part (the part's volume is not kept, or it is merged with another), and the next stage runs or Apply() is false.
    /// These tests use no member that is new with the fix (they run against the base library in CI); the reasons are pinned in
    /// MeshRobustRepairFarPartSolidifyReasonTests.
    /// </summary>
    public class MeshRobustRepairFarPartSolidifyTests
    {
        readonly ITestOutputHelper o;
        public MeshRobustRepairFarPartSolidifyTests(ITestOutputHelper output) { o = output; }

        // the scene of #1882: an open sphere of radius 1 (triangle 5 removed) and a closed cube of half size 0.5 centred at x = d
        internal static DMesh3 SphereAndCube(double d)
        {
            DMesh3 m = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh();
            m.RemoveTriangle(5, true, false);
            new MeshEditor(m).AppendMesh(MeshRobustRepairCoarseWrapGuardTests.Box(new Vector3d(d, 0, 0), 0.5));
            return m;
        }

        internal static MeshRobustRepair Rr(DMesh3 m, int resolution) =>
            new MeshRobustRepair(m) { RepairF = x => new DMesh3(x), ExactResolve = false, SolidifyResolution = resolution };

        // the volume of the sphere's solid (the open sphere closed over its missing triangle) and of the cube
        static double SphereVolume() { DMesh3 s = new Sphere3Generator_NormalizedCube() { Radius = 1, EdgeVertices = 12 }.Generate().MakeDMesh(); return ResultChecks.Volume(s); }

        // a result that keeps both parts: closed, clean, two components, each within 15 % of its part's volume
        void AssertKeepsSphereAndCube(DMesh3 mesh, double d)
        {
            ResultChecks.AssertClosed(mesh);
            Assert.Equal("", MeshRobustRepair.NotCleanReason(mesh));
            DMesh3[] comps = MeshConnectedComponents.Separate(mesh);
            Assert.Equal(2, comps.Length);
            DMesh3 sphere = comps.Single(c => c.CachedBounds.Center.x < 0.5 * d), cube = comps.Single(c => c.CachedBounds.Center.x > 0.5 * d);
            double vs = ResultChecks.Volume(sphere), vc = ResultChecks.Volume(cube), own = SphereVolume();
            o.WriteLine($"sphere {vs:R} (own {own:R}), cube {vc:R}");
            Assert.InRange(vs, 0.85 * own, 1.15 * own);
            Assert.InRange(vc, 0.85, 1.15);
        }

        [Fact]
        public void D150_Resolution128_BlobIsNotAccepted()
        {
            // master: Apply() true, the sphere a blob of 18 triangles and volume 6.35 (its own 4.15), ResultReason empty
            var rr = Rr(SphereAndCube(150), 128);
            bool ok = rr.Apply();
            o.WriteLine($"ok={ok} reason='{rr.ResultReason}' solidify='{rr.SolidifyReason}' wrap='{rr.WrapReason}' tris={rr.Mesh.TriangleCount}");
            if (ok)
                AssertKeepsSphereAndCube(rr.Mesh, 150);
            // the wrap at alpha = diagonal / 300 is too coarse here as well (WrapTooCoarse): refused with a reason, the solidify result in Mesh
            Assert.False(ok);
            Assert.NotEqual("", rr.ResultReason);
            Assert.True(rr.UsedSolidify);
            Assert.False(rr.UsedAlphaWrap);
        }

        [Fact]
        public void D30_Resolution16_SpeckIsNotAccepted_TheWrapRepairs()
        {
            // master: Apply() true, the sphere a speck of 12 triangles and volume 0.99, ResultReason empty
            var rr = Rr(SphereAndCube(30), 16);
            bool ok = rr.Apply();
            o.WriteLine($"ok={ok} reason='{rr.ResultReason}' solidify='{rr.SolidifyReason}' wrap='{rr.WrapReason}' tris={rr.Mesh.TriangleCount}");
            Assert.True(ok);
            Assert.Equal("", rr.ResultReason);
            Assert.True(rr.UsedAlphaWrap);
            Assert.Equal(MeshRobustRepair.ResultPaths.AlphaWrap, rr.ResultPath);
            AssertKeepsSphereAndCube(rr.Mesh, 30);
        }

        [Fact]
        public void D10_Resolution16_ResolvedEnough_SolidifyKept()
        {
            // the sphere spans 4.7 cells and keeps its volume within 8 %: the solidify result of master (60 triangles) is unchanged
            var rr = Rr(SphereAndCube(10), 16);
            Assert.True(rr.Apply());
            Assert.True(rr.UsedSolidify);
            Assert.Equal(60, rr.Mesh.TriangleCount);
            Assert.Equal(5.482757427314497, ResultChecks.Volume(rr.Mesh), 9);
            ResultChecks.AssertClosed(rr.Mesh);
        }

        [Fact]
        public void D5_Resolution128_Unchanged()
        {
            var rr = Rr(SphereAndCube(5), 128);
            Assert.True(rr.Apply());
            Assert.True(rr.UsedSolidify);
            Assert.Equal("", rr.ResultReason);
            AssertKeepsSphereAndCube(rr.Mesh, 5);
        }

        [Fact]
        public void Defaults_Unchanged()
        {
            var rr = new MeshRobustRepair(SphereAndCube(150));
            Assert.True(rr.Apply());
            AssertKeepsSphereAndCube(rr.Mesh, 150);
        }

        [Theory]
        [InlineData(150, 128)]
        [InlineData(30, 16)]
        public void Decision_InvariantOverSimilarities(double d, int resolution)
        {
            DMesh3 scene = SphereAndCube(d);
            var refRr = Rr(new DMesh3(scene), resolution);
            bool refOk = refRr.Apply();
            foreach (Similarity s in Similarity.All()) {
                var rr = Rr(Invariance.Transformed(scene, s), resolution);
                bool ok = rr.Apply();
                Assert.True(ok == refOk, s.Name + ": Apply");
                Assert.True(rr.ResultPath == refRr.ResultPath, s.Name + ": ResultPath " + rr.ResultPath);
                Assert.True(rr.ResultReason == refRr.ResultReason, s.Name + ": ResultReason " + rr.ResultReason);
                Assert.True(rr.WrapReason == refRr.WrapReason, s.Name + ": WrapReason " + rr.WrapReason);
                // 2^k scales: the same result bit for bit
                if (s.IsExact)
                    Assert.Equal("", Invariance.Difference(refRr.Mesh, Invariance.MappedBack(rr.Mesh, s)));
            }
        }

        [Fact]
        public void Reuse_TwiceGivesTheSameResult()
        {
            var rr = Rr(SphereAndCube(30), 16);
            DMesh3 input = new DMesh3(rr.Mesh);
            bool a = rr.Apply();
            DMesh3 first = rr.Mesh;
            string sa = rr.SolidifyReason;
            rr.Mesh = new DMesh3(input);
            bool b = rr.Apply();
            Assert.Equal(a, b);
            Assert.Equal(sa, rr.SolidifyReason);
            Assert.Equal("", Invariance.Difference(first, rr.Mesh));
            Assert.True(b);
            Assert.True(rr.UsedAlphaWrap);
        }

        // the scenes of #1930: each part 4 rotated thin boxes (one of them open), the parts 40 apart along x
        internal static DMesh3 PlatePart(int seed, Vector3d at)
        {
            var rnd = new Random(seed);
            DMesh3 m = new DMesh3();
            for (int i = 0; i < 4; ++i) {
                var c = new Vector3d(rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble());
                var e = new Vector3d(0.3 + 0.2 * rnd.NextDouble(), 0.02 + 0.03 * rnd.NextDouble(), 0.3);
                var b = new TrivialBox3Generator() { Box = new Box3d(c, e) }.Generate().MakeDMesh();
                var axis = new Vector3d(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5).Normalized;
                MeshTransforms.Rotate(b, c, PortableMath.AxisAngleD(axis, 360 * rnd.NextDouble()));
                if (i == 0)
                    b.RemoveTriangle(3, true, false);
                MeshTransforms.Translate(b, at);
                MeshEditor.Append(m, b);
            }
            return m;
        }

        internal static DMesh3 PlateScene(int parts)
        {
            DMesh3 m = new DMesh3();
            for (int p = 0; p < parts; ++p)
                MeshEditor.Append(m, PlatePart(100 + p, new Vector3d(40 * p, 0, 0)));
            return m;
        }

        static MeshRobustRepair PlateRr(DMesh3 m) => new MeshRobustRepair(m) { ExactResolve = false, SolidifyResolution = 16 };

        // the summed volume of the plates (each box on its own; the open one taken closed)
        static double PlatesVolume(int parts)
        {
            double v = 0;
            for (int p = 0; p < parts; ++p) {
                var rnd = new Random(100 + p);
                for (int i = 0; i < 4; ++i) {
                    rnd.NextDouble(); rnd.NextDouble(); rnd.NextDouble();
                    double ex = 0.3 + 0.2 * rnd.NextDouble(), ey = 0.02 + 0.03 * rnd.NextDouble();
                    v += 8 * ex * ey * 0.3;
                    rnd.NextDouble(); rnd.NextDouble(); rnd.NextDouble(); rnd.NextDouble();
                }
            }
            return v;
        }

        [Theory]
        [InlineData(2)]
        [InlineData(8)]
        public void PlateScenes_2And8Parts_StillRefused(int parts)
        {
            // #1930: the whole-scene solidify fails and the wrap is too coarse; refused as on master (the per-part repair is a follow-up)
            var rr = PlateRr(PlateScene(parts));
            bool ok = rr.Apply();
            o.WriteLine($"ok={ok} reason='{rr.ResultReason}' solidify='{rr.SolidifyReason}' wrap='{rr.WrapReason}'");
            Assert.False(ok);
            Assert.False(rr.UsedAlphaWrap);
        }

        [Fact]
        public void PlateScene_17Parts_68Components_BlobIsNotAccepted()
        {
            // #1930, above 64 components (where WrapTooCoarse does not run): master took the wrap at alpha = diagonal / 300 (about 2.2 here), a blob
            // per part with Apply() true. Now refused, the input kept
            DMesh3 scene = PlateScene(17);
            Assert.Equal(68, MeshConnectedComponents.Separate(scene).Length);
            var rr = PlateRr(scene);
            bool ok = rr.Apply();
            double vol = ResultChecks.Volume(rr.Mesh), plates = PlatesVolume(17);
            o.WriteLine($"ok={ok} reason='{rr.ResultReason}' solidify='{rr.SolidifyReason}' wrap='{rr.WrapReason}' tris={rr.Mesh.TriangleCount} vol={vol:R} plates={plates:R}");
            if (ok) {
                Assert.Equal("", MeshRobustRepair.NotCleanReason(rr.Mesh));
                Assert.True(MeshConnectedComponents.Separate(rr.Mesh).Length >= 17);
                Assert.InRange(vol, 0.75 * plates, 1.25 * plates);
            }
            Assert.False(ok);
            Assert.False(rr.UsedAlphaWrap);
        }
    }
}
